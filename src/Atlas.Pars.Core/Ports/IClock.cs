namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Reloj inyectable. Permite que las pruebas fijen el tiempo (<c>FixedClock</c>) en vez de usar
/// <c>DateTimeOffset.UtcNow</c> directamente, que rompe los tests deterministas.
///
/// La implementación de producción <c>Atlas.Pars.Infrastructure.Time.SystemClock</c>
/// simplemente devuelve <c>DateTimeOffset.UtcNow</c>.
/// </summary>
public interface IClock
{
    /// <summary>El instante UTC actual según el reloj inyectado.</summary>
    DateTimeOffset UtcNow { get; }
}
