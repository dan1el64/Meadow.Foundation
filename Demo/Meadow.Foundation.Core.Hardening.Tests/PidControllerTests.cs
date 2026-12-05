using Meadow.Foundation.Controllers.Pid;

namespace Meadow.Foundation.Core.Hardening.Tests;

/// <summary>
/// PID: salida siempre acotada y finita, sin windup, y sin que el tiempo "a ciegas"
/// entre actualizaciones cambie la salida.
/// </summary>
public class PidControllerTests
{
    private const int StepMs = 50;

    private static PidControllerBase NewController(string kind, float kp, float ki, float kd, float min = -1, float max = 1)
    {
        PidControllerBase c = kind == "standard"
            ? new StandardPidController { ProportionalComponent = kp, IntegralComponent = ki, DerivativeComponent = kd }
            : new IdealPidController { ProportionalComponent = kp, IntegralComponent = ki, DerivativeComponent = kd };
        c.OutputMin = min;
        c.OutputMax = max;
        return c;
    }

    private static float Step(PidControllerBase c, float target, float actual, int sleepMs = StepMs)
    {
        Thread.Sleep(sleepMs);
        c.TargetInput = target;
        c.ActualInput = actual;
        return c.CalculateControlOutput();
    }

    [Fact(DisplayName = "09 IntegralComponent = 0 significa sin accion integral (no Infinity ni NaN)")]
    public void Standard_IntegralZero_IsPureProportional()
    {
        var c = new StandardPidController { ProportionalComponent = 0.05f };   // IntegralComponent = 0 por defecto
        var outputs = Enumerable.Range(0, 5).Select(_ => Step(c, 10, 0)).ToList();
        outputs.Add(Step(c, 10, 10));   // error 0

        Assert.All(outputs, o => Assert.True(float.IsFinite(o), $"salida no finita: {o}"));
        Assert.All(outputs.Take(5), o => Assert.Equal(0.5f, o, 3));   // 0.05 * 10
        Assert.Equal(0f, outputs[^1], 3);
    }

    [Theory(DisplayName = "10 Salida siempre finita y dentro de [OutputMin, OutputMax]")]
    [InlineData("standard")]
    [InlineData("ideal")]
    public void Output_IsAlwaysFiniteAndBounded(string kind)
    {
        var rnd = new Random(42);
        for (int run = 0; run < 40; run++)
        {
            var c = NewController(kind,
                kp: (float)(rnd.NextDouble() * 5),
                ki: run % 4 == 0 ? 0 : (float)(rnd.NextDouble() * 2),
                kd: run % 3 == 0 ? 0 : (float)(rnd.NextDouble()),
                min: -2, max: 3);
            for (int i = 0; i < 25; i++)
            {
                var o = Step(c, (float)(rnd.NextDouble() * 200 - 100), (float)(rnd.NextDouble() * 200 - 100), sleepMs: 1);
                Assert.True(float.IsFinite(o) && o >= -2 && o <= 3, $"{kind} run {run}: salida {o}");
            }
        }
    }

    private static int UpdatesToLeaveMax(string kind, int saturatedMs)
    {
        var c = kind == "standard"
            ? NewController(kind, kp: 0.01f, ki: 0.01f, kd: 0)   // Ti = 0.6 s
            : NewController(kind, kp: 0.01f, ki: 1f, kd: 0);
        for (int t = 0; t < saturatedMs; t += StepMs) Step(c, 100, 0);   // error +100: salida pegada en el maximo
        for (int i = 1; i <= 40; i++)
            if (Step(c, 100, 105) < c.OutputMax) return i;                // error -5: deberia soltar el maximo
        return int.MaxValue;
    }

    [Theory(DisplayName = "11 Anti-windup: estar mas tiempo saturado no retrasa la salida del limite")]
    [InlineData("standard")]
    [InlineData("ideal")]
    public void Saturation_Time_DoesNotDelayRecovery(string kind)
    {
        var shortRun = UpdatesToLeaveMax(kind, 500);
        var longRun = UpdatesToLeaveMax(kind, 3000);
        Assert.True(shortRun <= 40 && longRun <= 40, $"{kind}: no salio del maximo en 40 pasos (corto={shortRun}, largo={longRun})");
        Assert.InRange(Math.Abs(longRun - shortRun), 0, 1);
    }

    [Fact(DisplayName = "12 La accion integral sigue funcionando cuando no hay saturacion")]
    public void Integral_StillAccumulates_WhenNotSaturated()
    {
        var c = NewController("ideal", kp: 0, ki: 0.1f, kd: 0, min: -100, max: 100);
        var early = Step(c, 1, 0);
        for (int i = 0; i < 10; i++) Step(c, 1, 0);
        var late = Step(c, 1, 0);
        Assert.True(late > early && late > 0, $"la integral no crece: {early} -> {late}");
    }

    [Theory(DisplayName = "13 Una pausa larga entre actualizaciones no cambia la salida")]
    [InlineData("standard")]
    [InlineData("ideal")]
    public void LongPause_DoesNotChangeNextOutput(string kind)
    {
        float ki = kind == "standard" ? 0.05f : 0.5f;
        var a = NewController(kind, kp: 0.1f, ki: ki, kd: 0, min: -100, max: 100);
        var b = NewController(kind, kp: 0.1f, ki: ki, kd: 0, min: -100, max: 100);
        float oa = 0, ob = 0;
        for (int i = 0; i < 10; i++) oa = Step(a, 10, 7);
        for (int i = 0; i < 10; i++) ob = Step(b, 10, 7, sleepMs: i == 6 ? 2000 : StepMs);   // b se queda "a ciegas" 2 s (40 veces el intervalo)
        Assert.Equal(oa, ob, 1);   // misma salida (tolerancia por el jitter del reloj real)
    }

    [Theory(DisplayName = "14 El tiempo entre el constructor y la primera llamada no cuenta")]
    [InlineData("standard")]
    [InlineData("ideal")]
    public void TimeBeforeFirstCall_DoesNotCount(string kind)
    {
        float ki = kind == "standard" ? 0.05f : 0.5f;
        var now = NewController(kind, kp: 0.1f, ki: ki, kd: 0.05f, min: -100, max: 100);
        var later = NewController(kind, kp: 0.1f, ki: ki, kd: 0.05f, min: -100, max: 100);
        var o1 = Step(now, 10, 7, sleepMs: 0);
        var o2 = Step(later, 10, 7, sleepMs: 1500);
        Assert.Equal(o1, o2, 2);
    }
}
