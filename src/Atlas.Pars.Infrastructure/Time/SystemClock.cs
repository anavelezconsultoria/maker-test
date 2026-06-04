using Atlas.Pars.Core.Ports;

namespace Atlas.Pars.Infrastructure.Time;

/// <summary>
/// Implementación productiva de <see cref="IClock"/> — devuelve <c>DateTimeOffset.UtcNow</c>.
/// Se registra como Singleton en la DI; los tests inyectan un <c>FixedClock</c> propio para
/// obtener resultados deterministas.
/// </summary>
public sealed class SystemClock : IClock
{
    /// <inheritdoc/>
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
