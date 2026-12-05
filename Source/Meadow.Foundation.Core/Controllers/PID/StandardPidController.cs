using System;

namespace Meadow.Foundation.Controllers.Pid
{
    /// <summary>
    /// Represents a standard PID controller
    /// </summary>
    public class StandardPidController : PidControllerBase
    {
        /// <summary>
        /// Integral time in minutes
        /// </summary>
        public override float IntegralComponent { get; set; } = 0;

        /// <summary>
        /// Derivative time in minutes
        /// </summary>
        public override float DerivativeComponent { get; set; } = 0;

        /// <summary>
        /// Calculate control output of PID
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

            // an integral time of 0 (the default) means no integral action
            var hasIntegral = IntegralComponent > 0;
            var integralGain = hasIntegral ? 1f / (IntegralComponent * 60) : 0f;

            // calculate the derivative (rate of change, slope of line) term
            var diff = seconds > 0 ? (error - _lastError) / seconds : 0f;
            var derivative = (DerivativeComponent * 60) * diff;

            float integral = 0;
            float control;
            if (hasIntegral)
            {
                control = IntegrateWithAntiWindup(error, seconds,
                    i => ProportionalComponent * (error + integralGain * i + derivative));
                integral = integralGain * _integral;
            }
            else
            {
                control = ProportionalComponent * (error + derivative);
            }

            if (OutputTuningInformation)
            {
                Resolver.Log?.Info("SP+PV+PID+O," + target.ToString() + "," + input.ToString() + "," +
                    ProportionalComponent.ToString() + "," + integral.ToString() + "," +
                    derivative.ToString() + "," + control.ToString());
            }

            // clamp, keep the output finite and persist our state variables
            return FinishUpdate(control, error, now, seconds);
        }
    }
}
