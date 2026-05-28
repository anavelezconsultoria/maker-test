namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Reloj inyectable para testabilidad (las pruebas fijan el tiempo en vez de usar DateTimeOffset.Now).
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
