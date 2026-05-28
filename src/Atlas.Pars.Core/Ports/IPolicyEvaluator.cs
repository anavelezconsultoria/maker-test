using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Puerto del motor de políticas. La implementación (OPA WASM) se inyecta; el dominio no la conoce.
/// Contrato fail-closed: ante error interno, la implementación debe devolver DENY, nunca PERMIT.
/// </summary>
public interface IPolicyEvaluator
{
    Task<PolicyResult> EvaluateAsync(AuthorizationRequest request, CancellationToken ct);
}
