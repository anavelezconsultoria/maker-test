using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Puerto del motor de políticas (ADR-0001). El dominio no conoce OPA, Cedar ni ningún motor
/// concreto — solo este contrato. Permite swap de adapter (OPA WASM, Cedar, motor custom) sin
/// tocar el orquestador <see cref="AuthorizationService"/>.
///
/// CONTRATO FAIL-CLOSED: ante cualquier error interno (bundle no carga, evaluación lanza
/// excepción, datos faltantes), la implementación DEBE devolver <see cref="Decision.Deny"/>,
/// nunca <see cref="Decision.Permit"/>. Nunca fail-open en autorización.
/// </summary>
public interface IPolicyEvaluator
{
    /// <summary>Evalúa la solicitud contra la política activa y devuelve la decisión con trace.</summary>
    Task<PolicyResult> EvaluateAsync(AuthorizationRequest request, CancellationToken ct);
}
