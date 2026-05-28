using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Inbox de idempotencia con namespace por tenant (ADR-0003). Detecta reuso indebido:
/// misma key con request_digest distinto debe resolverse como conflicto (409), no como hit.
/// </summary>
public interface IIdempotencyStore
{
    Task<IdempotencyLookup> LookupAsync(
        Guid tenantId,
        string idempotencyKey,
        string requestDigest,
        CancellationToken ct);
}

public sealed record IdempotencyLookup
{
    public required IdempotencyStatus Status { get; init; }

    public SignedDecision? CachedDecision { get; init; }
}

public enum IdempotencyStatus
{
    New,
    DuplicateSameRequest,
    ConflictDifferentRequest,
}
