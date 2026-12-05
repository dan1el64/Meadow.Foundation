﻿using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Meadow.Foundation
{
    /// <summary>
    /// Base class that represents a sampling sensor to support the observable pattern
    /// </summary>
    /// <remarks>
    /// Each sampling sensor polls on its own dedicated thread, so a driver that blocks
    /// synchronously inside <c>ReadSensor</c> (for example on a stuck bus) only blocks itself.
    /// A watchdog reports reads that take longer than <see cref="ReadTimeout"/> and marks the
    /// sensor as stale until it answers again. Only one read is ever in progress per sensor.
    /// </remarks>
    /// <typeparam name="UNIT"></typeparam>
    public abstract class PollingSensorBase<UNIT>
        : SamplingSensorBase<UNIT>
        where UNIT : struct
    {
        private readonly SemaphoreSlim readGate = new SemaphoreSlim(1, 1);
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private Timer? watchdog;
        private TimeSpan? readTimeout;
        private long readStartedAt;          // Stopwatch timestamp of the read in progress, 0 when idle
        private int generation;              // bumped on every start/stop; a superseded loop raises nothing
        private volatile bool timeoutReported;
        private volatile bool isStale;

        /// <summary>
        /// Event raised when a bus communication error occurs, including a
        /// <see cref="TimeoutException"/> when a read takes longer than <see cref="ReadTimeout"/>
        /// </summary>
        public event EventHandler<Exception>? CommunicationError;

        /// <summary>
        /// Maximum time a single read may take before the sensor is reported as stale.
        /// Defaults to three times <see cref="SamplingSensorBase{UNIT}.UpdateInterval"/>.
        /// </summary>
        public TimeSpan ReadTimeout
        {
            get => readTimeout ?? TimeSpan.FromTicks(UpdateInterval.Ticks * 3);
            set
            {
                if (value <= TimeSpan.Zero) { throw new ArgumentOutOfRangeException(nameof(value), "ReadTimeout must be positive"); }
                readTimeout = value;
            }
        }

        /// <summary>
        /// True while a read has been pending for longer than <see cref="ReadTimeout"/>;
        /// false again after the next successful read
        /// </summary>
        public bool IsStale => isStale;

        /// <summary>
        /// Starts updating the sensor on the updateInterval frequency specified.
        ///
        /// This method also starts raising `Updated` events and notifying
        /// IObservable subscribers. Use the `updateInterval` parameter
        /// to specify how often events and notifications are raised/sent.
        /// Calling it again while sampling only changes the interval: there is
        /// never more than one polling loop per sensor.
        /// </summary>
        /// <param name="updateInterval">A `TimeSpan` that specifies how long to
        /// wait between readings. This value influences how often `*Updated`
        /// events are raised and `IObservable` consumers are notified.
        /// The default is 5 seconds.</param>
        public override void StartUpdating(TimeSpan? updateInterval = null)
        {
            lock (samplingLock)
            {
                if (updateInterval is { } ui) { base.UpdateInterval = ui; }

                if (IsSampling)
                {
                    // the running loop picks up the new interval on its next wait
                    RestartWatchdog();
                    wake.Set();
                    return;
                }

                IsSampling = true;
                base.SamplingTokenSource = new CancellationTokenSource();
                var ct = SamplingTokenSource!.Token;
                var myGeneration = Interlocked.Increment(ref generation);

                var thread = new Thread(() => PollLoop(myGeneration, ct))
                {
                    IsBackground = true,
                    Name = $"{GetType().Name} polling"
                };
                thread.Start();

                RestartWatchdog();
            }
        }

        /// <summary>
        /// Stops sampling the sensor. Returns immediately, even if a read is stuck;
        /// nothing is raised for a read that completes after this call.
        /// </summary>
        public override void StopUpdating()
        {
            lock (samplingLock)
            {
                if (!IsSampling) { return; }

                Interlocked.Increment(ref generation);
                SamplingTokenSource?.Cancel();
                IsSampling = false;
                wake.Set();

                watchdog?.Dispose();
                watchdog = null;
            }

            foreach (var observer in observers.ToArray())
            {
                observer.OnCompleted();
            }
        }

        /// <summary>
        /// Reads the sensor on demand, waiting at most <see cref="ReadTimeout"/>
        /// </summary>
        /// <exception cref="TimeoutException">The device did not answer in time</exception>
        protected override UNIT ReadConditionsOnDemand()
        {
            var timeout = ReadTimeout;
            var clock = Stopwatch.StartNew();

            if (!readGate.Wait(timeout))
            {
                throw new TimeoutException($"{GetType().Name}: a previous read is still pending");
            }

            var read = Task.Factory.StartNew(
                () => Read().GetAwaiter().GetResult(),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            read.ContinueWith(_ => readGate.Release(), TaskScheduler.Default);

            var remaining = timeout - clock.Elapsed;
            try
            {
                if (remaining <= TimeSpan.Zero || !read.Wait(remaining))
                {
                    throw new TimeoutException($"{GetType().Name}: read did not complete within {timeout.TotalMilliseconds} ms");
                }
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            }

            return read.Result;
        }

        private void PollLoop(int myGeneration, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                // never start a read while a previous one (maybe from an earlier loop) is pending
                while (!readGate.Wait(50))
                {
                    if (ct.IsCancellationRequested) { return; }
                }

                UNIT value = default;
                Exception? error = null;
                try
                {
                    timeoutReported = false;
                    Interlocked.Exchange(ref readStartedAt, Stopwatch.GetTimestamp());
                    value = Read().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    Interlocked.Exchange(ref readStartedAt, 0);
                    readGate.Release();
                }

                // a stopped or superseded loop must not publish anything
                if (ct.IsCancellationRequested || myGeneration != Volatile.Read(ref generation)) { return; }

                if (error == null)
                {
                    isStale = false;
                    try
                    {
                        var oldConditions = Conditions;
                        Conditions = value;
                        RaiseEventsAndNotify(new ChangeResult<UNIT>(value, oldConditions));
                    }
                    catch (Exception ex)
                    {
                        Report(ex);
                    }
                }
                else
                {
                    Report(error);
                }

                WaitHandle.WaitAny(new[] { ct.WaitHandle, wake }, UpdateInterval);
            }
        }

        private void RestartWatchdog()
        {
            var smallest = ReadTimeout < UpdateInterval ? ReadTimeout : UpdateInterval;
            var period = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMilliseconds(10).Ticks, smallest.Ticks / 4));

            watchdog?.Dispose();
            watchdog = new Timer(_ => CheckForStuckRead(), null, period, period);
        }

        private void CheckForStuckRead()
        {
            var started = Interlocked.Read(ref readStartedAt);
            if (started == 0 || !IsSampling || timeoutReported) { return; }

            var elapsed = TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency);
            if (elapsed <= ReadTimeout) { return; }

            timeoutReported = true;
            isStale = true;
            Report(new TimeoutException($"{GetType().Name}: read has not completed after {elapsed.TotalMilliseconds:N0} ms (ReadTimeout {ReadTimeout.TotalMilliseconds:N0} ms)"));
        }

        private void Report(Exception ex)
        {
            Resolver.Log?.Warn($"{GetType().Name} threw {ex.Message}");
            CommunicationError?.Invoke(this, ex);
        }
    }
}
