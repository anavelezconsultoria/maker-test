namespace Atlas.Pars.Core.Exceptions;

/// <summary>
/// Se lanza cuando una Idempotency-Key ya vista se reusa con un request distinto.
/// El endpoint la mapea a HTTP 409 Conflict (ADR-0005, contrato de estados).
/// </summary>
public sealed class IdempotencyConflictException(Guid tenantId, string idempotencyKey)
    : Exception($"Idempotency-Key reusada con un request distinto (tenant {tenantId}).")
{
    public Guid TenantId { get; } = tenantId;

    public string IdempotencyKey { get; } = idempotencyKey;
}
