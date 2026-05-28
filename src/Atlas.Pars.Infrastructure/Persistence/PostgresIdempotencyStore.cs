using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Dapper;
using Npgsql;

namespace Atlas.Pars.Infrastructure.Persistence;

/// <summary>
/// Lookup de idempotencia contra Postgres con RLS (ADR-0003). Misma key + mismo digest = hit;
/// misma key + digest distinto = conflicto (409). La consulta corre con el tenant fijado para RLS.
/// </summary>
public sealed class PostgresIdempotencyStore(NpgsqlDataSource dataSource) : IIdempotencyStore
{
    public async Task<IdempotencyLookup> LookupAsync(
        Guid tenantId,
        string idempotencyKey,
        string requestDigest,
        CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await TenantContext.SetAsync(conn, tx, tenantId, ct);

        var row = await conn.QuerySingleOrDefaultAsync<InboxRow>(new CommandDefinition(
            """
            SELECT i.request_digest AS RequestDigest,
                   d.decision_id    AS DecisionId,
                   d.decision       AS Decision,
                   d.policy_version AS PolicyVersion,
                   d.jws            AS Jws,
                   d.decided_at     AS DecidedAt
            FROM authorization_requests_inbox i
            JOIN policy_decisions d ON d.decision_id = i.decision_id
            WHERE i.tenant_id = @tenantId AND i.idempotency_key = @idempotencyKey
            """,
            new { tenantId, idempotencyKey },
            transaction: tx,
            cancellationToken: ct));

        await tx.CommitAsync(ct);

        if (row is null)
        {
            return new IdempotencyLookup { Status = IdempotencyStatus.New };
        }

        if (row.RequestDigest != requestDigest)
        {
            return new IdempotencyLookup { Status = IdempotencyStatus.ConflictDifferentRequest };
        }

        return new IdempotencyLookup
        {
            Status = IdempotencyStatus.DuplicateSameRequest,
            CachedDecision = new SignedDecision
            {
                DecisionId = row.DecisionId,
                TenantId = tenantId,
                Decision = DecisionWire.FromCode(row.Decision),
                PolicyVersion = row.PolicyVersion,
                Jws = row.Jws,
                DecidedAt = row.DecidedAt,
            },
        };
    }

    private sealed class InboxRow
    {
        public string RequestDigest { get; init; } = string.Empty;
        public Guid DecisionId { get; init; }
        public string Decision { get; init; } = string.Empty;
        public string PolicyVersion { get; init; } = string.Empty;
        public string Jws { get; init; } = string.Empty;
        public DateTimeOffset DecidedAt { get; init; }
    }
}
