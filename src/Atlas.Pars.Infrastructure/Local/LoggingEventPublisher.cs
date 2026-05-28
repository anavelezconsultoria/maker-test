using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Microsoft.Extensions.Logging;

namespace Atlas.Pars.Infrastructure.Local;

/// <summary>
/// Publicador de eventos a downstream para PoC: registra el evento (eventualmente consistente).
/// En producción se reemplaza por un outbox real hacia SIEM/analytics (ADR-0005). Fire-and-forget:
/// un fallo aquí NO afecta la decisión ya persistida.
/// </summary>
public sealed class LoggingEventPublisher(ILogger<LoggingEventPublisher> logger) : IEventPublisher
{
    public Task PublishDecisionAsync(SignedDecision decision, CancellationToken ct)
    {
        logger.LogInformation(
            "decision_event tenant={TenantId} decision={Decision} policy={PolicyVersion} id={DecisionId}",
            decision.TenantId,
            decision.Decision,
            decision.PolicyVersion,
            decision.DecisionId);

        return Task.CompletedTask;
    }
}
