# Demo: sensores que se cuelgan y PID sin windup en Meadow.Foundation

Repositorio base: `WildernessLabs/Meadow.Foundation` @ `0a83c8cc90fd435ff7946296293f3bc39b64e516` (Apache-2.0).

Ramas de la demo:

| Rama | Qué tiene |
|---|---|
| `demo/antes` | Código original + las 18 pruebas de la demo. Fallan 13 y pasan 5. |
| `demo/hardening` | Lo mismo + los arreglos en `Meadow.Foundation.Core`. Pasan las 18. |

## Cómo correrlo

Las dependencias van como carpetas hermanas, al mismo nivel que `Meadow.Foundation`:

```
meadow-demo/
  Meadow.Foundation   (este repo)
  Meadow.Contracts    @ e148cf728604404822455abeae34cb66bdc0de92
  Meadow.Logging      @ 2805c7a0972acad51b403395f220736d0e0fc28f
  Meadow.Units        @ 6ced4ae25a11d35e000958c412e62948e10ceb61
```

Requiere el .NET 8 SDK.

```bash
cd Meadow.Foundation

# 1) Antes: así está el repo hoy
git checkout demo/antes
dotnet test Demo/Meadow.Foundation.Core.Hardening.Tests

# 2) Después: con los arreglos
git checkout demo/hardening
dotnet test Demo/Meadow.Foundation.Core.Hardening.Tests

# Ver exactamente qué cambió
git diff demo/antes demo/hardening -- Source
```

## Qué demuestra cada prueba

| # | Prueba | Antes | Después |
|---|---|---|---|
| 01 | Un sensor sano publica lecturas y nunca queda stale (no existía `IsStale`) | falla | pasa |
| 02 | Lectura colgada → un único `TimeoutException`, `IsStale = true`, sin valores viejos | falla | pasa |
| 03 | Se recupera solo, sin llamar `StartUpdating` | falla | pasa |
| 04 | `StartUpdating` dos veces → un solo ciclo, nunca dos lecturas a la vez | falla (quedan 2 ciclos) | pasa |
| 05 | `StopUpdating` con lectura colgada → no publica nada después | falla | pasa |
| 06 | `Conditions` sin muestrear → `TimeoutException`, no se bloquea para siempre | falla | pasa |
| 07 | 20 sensores colgados no retrasan a uno sano | pasa | pasa |
| 08 | Un sensor colgado no sigue creando hilos | pasa | pasa |
| 09 | PID estándar con `IntegralComponent = 0` → sin Infinity/NaN | falla | pasa |
| 10 | Salida del PID siempre finita y acotada (2 casos) | pasa | pasa |
| 11 | Anti-windup (estándar e ideal) | falla | pasa |
| 12 | La integral sigue funcionando sin saturación | pasa | pasa |
| 13 | Una pausa larga no cambia la salida (2 casos) | falla | pasa |
| 14 | El tiempo antes de la primera llamada no cuenta (2 casos) | falla | pasa |

Las pruebas 07, 08, 10 y 12 pasan también antes: son las "pares sanas". Sirven para que una solución
tramposa (por ejemplo, desactivar la integral o crear un hilo por lectura) no pase.

## Qué se cambió (Source/Meadow.Foundation.Core)

- `PollingSensorBase.cs`
  - Un hilo dedicado por sensor: un `ReadSensor` que se bloquea de forma sincrónica solo bloquea a su sensor.
  - `ReadTimeout` (por defecto 3 × `UpdateInterval`) e `IsStale`. Un watchdog dispara un único
    `CommunicationError` con `TimeoutException` y marca stale hasta la siguiente lectura buena.
  - Un semáforo garantiza una sola lectura en curso por sensor, incluso tras Stop/Start.
  - `StartUpdating` con otro intervalo cambia el ritmo y no crea un segundo ciclo (antes quedaban dos).
  - `StopUpdating` retorna al instante; una lectura que termina después se descarta (contador de generación).
  - `Resolver.Log?.Warn`: antes, sin logger registrado, el `catch` lanzaba `NullReferenceException`.
- `SamplingSensorBase.cs`: `Conditions` sin muestrear usa `ReadConditionsOnDemand()` (virtual), que en los
  sensores con polling espera como máximo `ReadTimeout`.
- `Controllers/PID/*`
  - Integración condicional (anti-windup): la integral no crece mientras la salida está en el límite.
  - `IntegralComponent = 0` en el estándar significa "sin integral" (antes `1 / (0 * 60)` daba Infinity/NaN).
  - La primera llamada y las pausas de más de 10 veces el paso normal no cuentan como tiempo de control.
  - La salida siempre es finita y está dentro de `[OutputMin, OutputMax]`.

Los drivers de `Meadow.Foundation.Peripherals` no se tocaron. Se compilaron varios como muestra
(Ens160, CurrentTransducer, Bmx280, Mcp960x, Dhtxx) y compilan sin cambios.
