using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Atlas.Pars.Api.HealthChecks;

/// <summary>
/// Health check del motor de políticas: ejercita un evaluate-probe (no solo "el bundle se cargó")
/// y publica la <c>policy_version</c> activa en <c>Data</c>. Si el motor no devuelve versión, el
/// servicio NO está listo para autorizar (fail-closed en readiness).
/// </summary>
public sealed class PolicyEvaluatorHealthCheck(IPolicyEvaluator evaluator) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var probe = new AuthorizationRequest
            {
                TenantId = Guid.Empty,
                IdempotencyKey = "healthcheck",
                CorrelationId = Guid.Empty,
                Action = "healthcheck",
                Actor = new Actor { Id = "probe", Attributes = new Dictionary<string, object>() },
                Resource = new Resource { Type = "healthcheck", Id = "probe" },
                Context = new Dictionary<string, object>(),
            };

            var result = await evaluator.EvaluateAsync(probe, cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(result.PolicyVersion))
            {
                return HealthCheckResult.Unhealthy("policy evaluator sin versión activa");
            }

            var data = new Dictionary<string, object> { ["activeVersion"] = result.PolicyVersion };
            return HealthCheckResult.Healthy("evaluador con bundle cargado", data);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("policy evaluator falló al ejercitar", ex);
        }
    }
}
