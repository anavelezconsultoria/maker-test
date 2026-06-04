using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Publicación a downstream (SIEM, analytics, data lake) — eventualmente consistente (ADR-0005).
///
/// CONTRATO: el orquestador llama a este puerto DESPUÉS del COMMIT de la decisión. Un fallo
/// aquí NO debe invalidar la respuesta al cliente — la decisión ya está commiteada y es auditable.
/// El <see cref="AuthorizationService"/> envuelve la llamada en try/catch + LogWarning
/// (PublishBestEffortAsync) para garantizar este contrato sin importar la implementación.
///
/// Implementaciones recomendadas: outbox pattern con dispatcher background (transactional outbox)
/// para garantizar at-least-once delivery sin acoplar el SLA del request al broker.
/// </summary>
public interface IEventPublisher
{
    /// <summary>Publica la decisión a downstream. Best-effort por contrato del llamador.</summary>
    Task PublishDecisionAsync(SignedDecision decision, CancellationToken ct);
}
