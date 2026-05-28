using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Publicación a downstream (SIEM, analytics) — outbox REAL, eventualmente consistente (ADR-0005).
/// Fire-and-forget: NO bloquea la respuesta ni la consistencia de la decisión.
/// </summary>
public interface IEventPublisher
{
    Task PublishDecisionAsync(SignedDecision decision, CancellationToken ct);
}
