using Atlas.Pars.Core.Ports;

namespace Atlas.Pars.Infrastructure.Time;

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
