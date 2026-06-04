using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Persistencia SÍNCRONA y transaccional del audit trail (ADR-0005). El COMMIT ocurre antes de
/// que <see cref="AuthorizationService"/> devuelva al cliente: no hay autorizaciones fantasma
/// (decisión devuelta sin estar persistida).
///
/// Las garantías son:
/// <list type="bullet">
///   <item><description>Append-only: REVOKE UPDATE/DELETE al rol app a nivel de schema.</description></item>
///   <item><description>Hash chain por tenant: cada fila referencia el hash anterior (tamper-evident).</description></item>
///   <item><description>Aislamiento multi-tenant: FORCE RLS con NULLIF fail-closed (ADR-0003).</description></item>
///   <item><description>Idempotencia: la dupla (tenant, idem-key) se registra en la misma transacción.</description></item>
/// </list>
/// </summary>
public interface IDecisionRepository
{
    /// <summary>
    /// Persiste la decisión dentro de una transacción que: hace SET LOCAL app.tenant_id,
    /// toma un pg_advisory_xact_lock por tenant, lee el hash de la última fila, calcula el
    /// nuevo decision_hash = sha256(jws ‖ prev_hash), inserta en policy_decisions y registra
    /// la idempotencia. Falla cerrado: si algo falla, propaga la excepción y el cliente NO
    /// recibe la decisión (rollback).
    /// </summary>
    Task PersistAsync(PersistDecisionCommand command, CancellationToken ct);
}

/// <summary>Comando que agrupa toda la información necesaria para persistir una decisión.</summary>
public sealed record PersistDecisionCommand
{
    /// <summary>Decisión ya firmada — el JWS es lo que se mete en el hash chain.</summary>
    public required SignedDecision Decision { get; init; }

    /// <summary>Clave del header Idempotency-Key del cliente, almacenada en el inbox.</summary>
    public required string IdempotencyKey { get; init; }

    /// <summary>sha256 del body canonicalizado, almacenado para detectar reuso indebido.</summary>
    public required string RequestDigest { get; init; }

    /// <summary>ID propagado para reconciliar logs/trazas/métricas (ADR-0008).</summary>
    public required Guid CorrelationId { get; init; }
}
