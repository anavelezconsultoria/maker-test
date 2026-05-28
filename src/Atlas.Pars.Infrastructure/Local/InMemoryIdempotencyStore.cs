using System.Collections.Concurrent;
using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;

namespace Atlas.Pars.Infrastructure.Local;

/// <summary>
/// Inbox de idempotencia en memoria para desarrollo local y tests. En el perfil real lo reemplaza
/// la implementación Postgres (misma semántica: hit por digest igual, conflicto por digest distinto).
/// </summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly ConcurrentDictionary<(Guid, string), Entry> _entries = new();

    public Task<IdempotencyLookup> LookupAsync(
        Guid tenantId,
        string idempotencyKey,
        string requestDigest,
        CancellationToken ct)
    {
        if (_entries.TryGetValue((tenantId, idempotencyKey), out var existing))
        {
            var status = existing.RequestDigest == requestDigest
                ? IdempotencyStatus.DuplicateSameRequest
                : IdempotencyStatus.ConflictDifferentRequest;

            return Task.FromResult(new IdempotencyLookup
            {
                Status = status,
                CachedDecision = status == IdempotencyStatus.DuplicateSameRequest ? existing.Decision : null,
            });
        }

        return Task.FromResult(new IdempotencyLookup { Status = IdempotencyStatus.New });
    }

    /// <summary>Registra la decisión tras persistir (lo invoca el repo en memoria).</summary>
    public void Record(Guid tenantId, string idempotencyKey, string requestDigest, SignedDecision decision) =>
        _entries.TryAdd((tenantId, idempotencyKey), new Entry(requestDigest, decision));

    private sealed record Entry(string RequestDigest, SignedDecision Decision);
}
