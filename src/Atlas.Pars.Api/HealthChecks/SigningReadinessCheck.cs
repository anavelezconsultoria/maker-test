using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Atlas.Pars.Api.HealthChecks;

/// <summary>
/// Health check no trivial: ejercita la firma (no solo devuelve 200). Si el proveedor de clave
/// no puede firmar, el servicio NO está listo para autorizar — fail closed también en readiness.
/// </summary>
public sealed class SigningReadinessCheck(IDecisionSigner signer) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var probe = new DecisionPayload
            {
                DecisionId = Guid.Empty,
                TenantId = Guid.Empty,
                Decision = Decision.Deny,
                PolicyVersion = "healthcheck",
                RequestDigest = "sha256:probe",
                DecidedAt = DateTimeOffset.UnixEpoch,
            };

            var jws = await signer.SignAsync(probe, cancellationToken).ConfigureAwait(false);

            return string.IsNullOrEmpty(jws)
                ? HealthCheckResult.Unhealthy("el firmante devolvió un JWS vacío")
                : HealthCheckResult.Healthy("firma operativa");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("la firma falló", ex);
        }
    }
}
