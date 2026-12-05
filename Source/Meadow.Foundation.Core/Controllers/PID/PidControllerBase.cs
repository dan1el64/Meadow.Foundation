using Meadow.Peripherals.Controllers.PID;
using System;

namespace Meadow.Foundation.Controllers.Pid
{
    /// <summary>
    /// Represents a PID controller
    /// </summary>
    public abstract class PidControllerBase : IPidController
    {
        // state vars
        /// <summary>
        /// Last update time
        /// </summary>
        protected DateTime _lastUpdateTime;

        /// <summary>
        /// Last error value
        /// </summary>
        protected float _lastError = 0.0f;

        /// <summary>
        /// Integral
        /// </summary>
        protected float _integral = 0.0f;

        /// <summary>
        /// Last control output value
        /// </summary>
        protected float _lastControlOutputValue = 0.0f;

        /// <summary>
        /// Represents the ProcessVariable (PV), or the actual signal
        /// reading of the system in its current state. For example, 
        /// when heating a cup of coffee to 75°, if the temp sensor
        /// says the coffee is currently at 40°, the 40� is the 
        /// actual input value.
        /// </summary>
        public float ActualInput { get; set; }
        /// <summary>
        /// Represents the SetPoint (SP), or the reference target signal
        /// to achieve. For example, when heating a cup of coffee to 
        /// 75°, 75° is the target input value.
        /// </summary>
        public float TargetInput { get; set; }

        /// <summary>
        /// Output minimum value
        /// </summary>
        public float OutputMin { get; set; } = -1;

        /// <summary>
        /// Output maximum value
        /// </summary>
        public float OutputMax { get; set; } = 1;

        /// <summary>
        /// Proportional gain
        /// </summary>
        public virtual float ProportionalComponent { get; set; } = 1;
        /// <summary>
        /// Integral gain
        /// </summary>
        public virtual float IntegralComponent { get; set; } = 0;
        /// <summary>
        /// Derivative gain
        /// </summary>
        public virtual float DerivativeComponent { get; set; } = 0;
        /// <summary>
        /// Whether or not to print the calculation information to the
        /// output console in an comma-delimited form. Useful for 
        /// pasting into a spreadsheet to graph the system control 
        /// performance when tuning the PID controller corrective
        /// action gains.
        /// </summary>
        public bool OutputTuningInformation { get; set; } = false;

        /// <summary>
        /// Create a new PID controller
        /// </summary>
        public PidControllerBase()
        {
            _lastUpdateTime = DateTime.UtcNow;
            _lastError = 0;
            _integral = 0;
        }

        /// <summary>
        /// Reset integral
        /// </summary>
        public void ResetIntegrator()
        {
            _integral = 0;
        }

        /// <summary>
        /// A gap between updates longer than this many times the previous step is treated
        /// as a pause (for example, stale feedback) and is not integrated or differentiated
        /// </summary>
        protected const float MaxStepGrowth = 10f;

        private bool _hasUpdated;
        private float _lastStepSeconds;

        /// <summary>
        /// Works out the time step for this update. The time before the first update and
        /// pauses much longer than the usual step do not count as elapsed control time.
        /// </summary>
        /// <param name="now">Current time</param>
        /// <param name="seconds">Seconds to integrate and differentiate over; 0 on the first update</param>
        /// <returns>False if no time has passed since the last update</returns>
        protected bool TryGetTimeStep(DateTime now, out float seconds)
        {
            if (!_hasUpdated)
            {
                seconds = 0;
                return true;
            }

            var raw = (float)(now - _lastUpdateTime).TotalSeconds;
            if (raw <= 0)
            {
                seconds = 0;
                return false;
            }

            seconds = _lastStepSeconds > 0 && raw > _lastStepSeconds * MaxStepGrowth
                ? _lastStepSeconds
                : raw;
            return true;
        }

        /// <summary>
        /// Integrates the error with conditional integration (anti-windup): the integral does
        /// not grow while the output is held at a limit by an error pushing further into it.
        /// </summary>
        /// <param name="error">Current error</param>
        /// <param name="seconds">Time step</param>
        /// <param name="outputFor">Computes the unclamped output for a given integral value</param>
        /// <returns>The unclamped output using the integral that was kept</returns>
        protected float IntegrateWithAntiWindup(float error, float seconds, Func<float, float> outputFor)
        {
            var candidate = _integral + error * seconds;
            var output = outputFor(candidate);

            var pushingHigh = output > OutputMax && error > 0;
            var pushingLow = output < OutputMin && error < 0;
            if (pushingHigh || pushingLow || !IsFinite(candidate))
            {
                return outputFor(_integral);
            }

            _integral = candidate;
            return output;
        }

        /// <summary>
        /// Clamps the output to [OutputMin, OutputMax], never returning NaN or infinity,
        /// and stores the state for the next update
        /// </summary>
        protected float FinishUpdate(float control, float error, DateTime now, float seconds)
        {
            if (float.IsNaN(control)) { control = _lastControlOutputValue; }
            if (control > OutputMax) { control = OutputMax; }
            if (control < OutputMin) { control = OutputMin; }
            if (!IsFinite(control)) { control = 0; }

            _lastControlOutputValue = control;
            _lastError = error;
            _lastUpdateTime = now;
            if (seconds > 0) { _lastStepSeconds = seconds; }
            else if (_hasUpdated == false) { _lastStepSeconds = 0; }
            _hasUpdated = true;

            return control;
        }

        /// <summary>
        /// netstandard2.1 friendly finite check
        /// </summary>
        protected static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        /// <summary>
        /// Calculates the control output based on the Target and Actual, using the current PID values
        /// 
        /// </summary>
        /// <returns></returns>
        public abstract float CalculateControlOutput();
    }
}