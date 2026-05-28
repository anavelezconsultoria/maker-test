using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Atlas.Pars.Core.Ports;

namespace Atlas.Pars.Infrastructure.Local;

/// <summary>
/// Audit store en memoria para desarrollo local y tests. Reproduce el hash chain por tenant
/// (sha256 del jws encadenado con el hash anterior). En el perfil real lo reemplaza el repo Postgres
/// con RLS y advisory lock; aquí un lock por tenant serializa de forma equivalente.
/// </summary>
public sealed class InMemoryDecisionRepository(InMemoryIdempotencyStore idempotencyStore) : IDecisionRepository
{
    private const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";

    private readonly ConcurrentDictionary<Guid, List<StoredDecision>> _byTenant = new();
    private readonly ConcurrentDictionary<Guid, object> _locks = new();

    public Task PersistAsync(PersistDecisionCommand command, CancellationToken ct)
    {
        var tenantId = command.Decision.TenantId;
        var tenantLock = _locks.GetOrAdd(tenantId, _ => new object());

        // El lock por tenant emula el pg_advisory_xact_lock: serializa el chain del mismo tenant.
        lock (tenantLock)
        {
            var chain = _byTenant.GetOrAdd(tenantId, _ => []);
            var previousHash = chain.Count > 0 ? chain[^1].DecisionHash : GenesisHash;
            var decisionHash = ComputeChainHash(command.Decision.Jws, previousHash);

            chain.Add(new StoredDecision(
                command.Decision.DecisionId,
                command.Decision.Jws,
                previousHash,
                decisionHash));
        }

        idempotencyStore.Record(
            tenantId,
            command.IdempotencyKey,
            command.RequestDigest,
            command.Decision);

        return Task.CompletedTask;
    }

    /// <summary>Hash chain: sha256(jws ‖ previous_hash). Mismo cálculo que el repo Postgres.</summary>
    public static string ComputeChainHash(string jws, string previousHash)
    {
        var bytes = Encoding.UTF8.GetBytes(jws + "‖" + previousHash);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>Verifica la integridad de la cadena de un tenant (para tests).</summary>
    public bool VerifyChain(Guid tenantId)
    {
        if (!_byTenant.TryGetValue(tenantId, out var chain))
        {
            return true;
        }

        var previous = GenesisHash;
        foreach (var entry in chain)
        {
            if (entry.PreviousHash != previous)
            {
                return false;
            }

            if (entry.DecisionHash != ComputeChainHash(entry.Jws, previous))
            {
                return false;
            }

            previous = entry.DecisionHash;
        }

        return true;
    }

    private sealed record StoredDecision(Guid DecisionId, string Jws, string PreviousHash, string DecisionHash);
}
