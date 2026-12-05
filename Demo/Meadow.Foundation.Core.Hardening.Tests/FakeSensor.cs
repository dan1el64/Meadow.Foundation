using Meadow.Foundation;
using System.Reflection;

namespace Meadow.Foundation.Core.Hardening.Tests;

/// <summary>
/// Sensor falso para la demo. Se comporta como un driver real de Meadow:
/// ReadSensor bloquea de forma sincrónica (como una lectura I2C colgada)
/// cuando el test lo pide. Devuelve números de secuencia y cuenta
/// cuántas lecturas hay en curso al mismo tiempo.
/// </summary>
public sealed class FakeSensor : PollingSensorBase<double>
{
    private readonly ManualResetEventSlim _released = new(true);
    private int _sequence;
    private int _inFlight;

    public int MaxConcurrentReads { get; private set; }
    public int ReadCalls;
    public bool Throw { get; set; }

    /// <summary>Hace que las próximas lecturas se queden colgadas.</summary>
    public void Hang() => _released.Reset();

    /// <summary>Libera la lectura colgada (el dispositivo vuelve a responder).</summary>
    public void Release() => _released.Set();

    protected override Task<double> ReadSensor()
    {
        Interlocked.Increment(ref ReadCalls);
        var now = Interlocked.Increment(ref _inFlight);
        lock (_released) { if (now > MaxConcurrentReads) MaxConcurrentReads = now; }
        try
        {
            _released.Wait();                       // bloqueo sincrónico, como un bus colgado
            if (Throw) throw new IOException("bus error");
            return Task.FromResult((double)Interlocked.Increment(ref _sequence));
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }
}

/// <summary>
/// Acceso por reflexión a la API nueva (ReadTimeout, IsStale) para que las
/// pruebas compilen también contra el código original y se vea el "antes".
/// </summary>
public static class Api
{
    public static bool SetReadTimeout(object sensor, TimeSpan timeout)
    {
        var p = sensor.GetType().GetProperty("ReadTimeout", BindingFlags.Public | BindingFlags.Instance);
        if (p is null || !p.CanWrite) return false;
        p.SetValue(sensor, timeout);
        return true;
    }

    public static bool? IsStale(object sensor)
    {
        var p = sensor.GetType().GetProperty("IsStale", BindingFlags.Public | BindingFlags.Instance);
        return p is null ? null : (bool?)p.GetValue(sensor);
    }
}

public static class Setup
{
    private static int _done;

    /// <summary>Registra un logger en Resolver: el catch de PollingSensorBase usa Resolver.Log.</summary>
    public static void Logging()
    {
        if (Interlocked.Exchange(ref _done, 1) == 1) return;
        if (Meadow.Resolver.Log is null) Meadow.Resolver.Services.Add(new Meadow.Logging.Logger());
    }
}
