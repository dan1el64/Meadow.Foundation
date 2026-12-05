using System;

namespace Meadow.Foundation.Controllers.Pid
{
    /// <summary>
    /// IDealPidController class
    /// </summary>
    public class IdealPidController : PidControllerBase
    {
        /// <summary>
        /// Calculate control output for PID controller
        /// </summary>
        /// <returns></returns>
        public override float CalculateControlOutput()
        {
            var now = DateTime.UtcNow;

            // time step: the first update and long pauses (stale feedback) don't count as elapsed time
            if (!TryGetTimeStep(now, out var seconds)) return _lastControlOutputValue;

            // copy vars
            var input = ActualInput;
            var target = TargetInput;

            // calculate the error (how far we are from target)
            var error = target - input;

            // calculate the proportional term
            var proportional = ProportionalComponent * error;

            // calculate the derivative (rate of change, slope of line) term
            var diff = seconds > 0 ? (error - _lastError) / seconds : 0f;
            var derivative = DerivativeComponent * diff;

            // calculate the integral with anti-windup
            var control = IntegrateWithAntiWindup(error, seconds,
                i => proportional + IntegralComponent * i + derivative);
            var integral = IntegralComponent * _integral;

            if (OutputTuningInformation)
            {
                Resolver.Log?.Info("SP+PV+PID+O," + target.ToString() + "," + input.ToString() + "," +
                    proportional.ToString() + "," + integral.ToString() + "," +
                    derivative.ToString() + "," + control.ToString());
            }

            // clamp, keep the output finite and persist our state variables
            return FinishUpdate(control, error, now, seconds);
        }
    }
}
