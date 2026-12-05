using System.Collections.Concurrent;
using System.Diagnostics;

namespace Meadow.Foundation.Core.Hardening.Tests;

/// <summary>
/// Sensores: un dispositivo colgado no debe congelar nada ni pasar desapercibido.
/// Cada prueba nombra la frase del prompt de la que sale.
/// </summary>
public class PollingSensorTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(300);

    public PollingSensorTests() => Setup.Logging();

    private static FakeSensor NewSensor()
    {
        var s = new FakeSensor();
        Api.SetReadTimeout(s, Timeout);
        return s;
    }

    [Fact(DisplayName = "01 Basico: un sensor sano publica lecturas y nunca queda stale")]
    public async Task HealthySensor_UpdatesAndIsNeverStale()
    {
        var s = NewSensor();
        int updates = 0, errors = 0;
        s.Updated += (_, _) => Interlocked.Increment(ref updates);
        s.CommunicationError += (_, _) => Interlocked.Increment(ref errors);

        s.StartUpdating(Interval);
        await Task.Delay(1500);
        s.StopUpdating();

        Assert.InRange(updates, 8, 20);
        Assert.Equal(0, errors);
        Assert.False(Api.IsStale(s) ?? true, "IsStale debe existir y ser false para un sensor sano");
    }

    [Fact(DisplayName = "02 Lectura colgada: un TimeoutException, IsStale y ningun valor viejo")]
    public async Task HungRead_RaisesOneTimeout_GoesStale_AndPublishesNothing()
    {
        var s = NewSensor();
        var errors = new ConcurrentBag<Exception>();
        int updates = 0;
        s.CommunicationError += (_, e) => errors.Add(e);

        s.StartUpdating(Interval);
        await Task.Delay(400);
        s.Updated += (_, _) => Interlocked.Increment(ref updates);   // contar solo desde el cuelgue
        s.Hang();
        await Task.Delay(1500);

        try
        {
            Assert.Single(errors, e => e is TimeoutException);
            Assert.True(Api.IsStale(s) == true, "IsStale debe ser true mientras el sensor no responde");
            Assert.InRange(updates, 0, 1);   // como mucho la lectura que ya estaba en curso
        }
        finally { s.StopUpdating(); s.Release(); }
    }

    [Fact(DisplayName = "03 Recuperacion: vuelve solo, sin llamar StartUpdating otra vez")]
    public async Task HungRead_Recovers_WithoutRestart()
    {
        var s = NewSensor();
        s.StartUpdating(Interval);
        s.Hang();
        await Task.Delay(1000);

        var resumed = new TaskCompletionSource();
        s.Updated += (_, _) => resumed.TrySetResult();
        s.Release();

        var done = await Task.WhenAny(resumed.Task, Task.Delay(1000));
        s.StopUpdating();
        Assert.True(done == resumed.Task, "las lecturas deben volver solas");
        Assert.True(Api.IsStale(s) == false, "IsStale debe volver a false");
    }

    [Fact(DisplayName = "04 Un solo ciclo por sensor aunque se llame StartUpdating dos veces")]
    public async Task StartUpdatingTwice_KeepsOneLoop()
    {
        var s = NewSensor();
        s.StartUpdating(TimeSpan.FromMilliseconds(200));
        s.StartUpdating(TimeSpan.FromMilliseconds(100));
        await Task.Delay(300);
        var before = s.ReadCalls;
        await Task.Delay(2000);
        var reads = s.ReadCalls - before;
        s.StopUpdating();

        Assert.InRange(reads, 14, 23);          // ~20 lecturas a 100 ms; con dos ciclos serian ~30
        Assert.Equal(1, s.MaxConcurrentReads);  // nunca dos lecturas a la vez
    }

    [Fact(DisplayName = "05 StopUpdating con lectura colgada: retorna rapido y no publica nada despues")]
    public async Task StopWhileHung_ReturnsFast_AndRaisesNothingAfter()
    {
        var s = NewSensor();
        s.StartUpdating(Interval);
        await Task.Delay(300);
        s.Hang();
        await Task.Delay(200);

        var sw = Stopwatch.StartNew();
        s.StopUpdating();
        sw.Stop();

        int after = 0;
        s.Updated += (_, _) => Interlocked.Increment(ref after);
        s.CommunicationError += (_, _) => Interlocked.Increment(ref after);
        s.Release();
        await Task.Delay(1000);

        Assert.True(sw.ElapsedMilliseconds < 1000, $"StopUpdating tardo {sw.ElapsedMilliseconds} ms");
        Assert.Equal(0, after);
    }

    [Fact(DisplayName = "06 Conditions sin muestrear: TimeoutException en vez de bloquearse para siempre")]
    public async Task Conditions_WhenNotSampling_ThrowsTimeout()
    {
        var s = NewSensor();
        s.Hang();
        var read = Task.Run(() => s.Conditions);
        var done = await Task.WhenAny(read, Task.Delay(2000));
        s.Release();

        Assert.True(done == read, "Conditions se quedo bloqueado mas de 2 s");
        await Assert.ThrowsAsync<TimeoutException>(() => read);
    }

    [Fact(DisplayName = "07 Veinte sensores colgados no retrasan a uno sano")]
    public async Task TwentyHungSensors_DoNotDelayHealthyOne()
    {
        var hung = Enumerable.Range(0, 20).Select(_ => NewSensor()).ToList();
        hung.ForEach(h => { h.Hang(); h.StartUpdating(Interval); });

        var healthy = NewSensor();
        var stamps = new ConcurrentQueue<long>();
        var clock = Stopwatch.StartNew();
        healthy.Updated += (_, _) => stamps.Enqueue(clock.ElapsedMilliseconds);
        healthy.StartUpdating(Interval);
        await Task.Delay(3000);
        healthy.StopUpdating();
        hung.ForEach(h => { h.StopUpdating(); h.Release(); });

        var t = stamps.ToArray();
        var maxGap = t.Zip(t.Skip(1), (a, b) => b - a).DefaultIfEmpty(long.MaxValue).Max();
        Assert.True(t.Length >= 20, $"solo {t.Length} lecturas del sensor sano");
        Assert.True(maxGap <= 150 + 50, $"hueco maximo {maxGap} ms (limite 150 ms + 50 de margen de la demo)");
    }

    [Fact(DisplayName = "08 Un sensor colgado no sigue creando hilos")]
    public async Task HungSensor_DoesNotLeakThreads()
    {
        var s = new FakeSensor();
        Api.SetReadTimeout(s, TimeSpan.FromMilliseconds(60));
        s.Hang();
        s.StartUpdating(TimeSpan.FromMilliseconds(20));

        await Task.Delay(1000);
        var early = Process.GetCurrentProcess().Threads.Count;
        await Task.Delay(4000);
        var late = Process.GetCurrentProcess().Threads.Count;
        s.StopUpdating();
        s.Release();

        Assert.True(late <= early + 3, $"hilos: {early} -> {late}");
        Assert.Equal(1, s.MaxConcurrentReads);
    }
}
