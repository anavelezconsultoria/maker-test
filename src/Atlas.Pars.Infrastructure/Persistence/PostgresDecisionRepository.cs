using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Atlas.Pars.Infrastructure.Hashing;
using Dapper;
using Npgsql;

namespace Atlas.Pars.Infrastructure.Persistence;

/// <summary>
/// Persistencia transaccional del audit (ADR-0003 §8, ADR-0005). Una transacción:
/// fija el tenant (RLS), toma advisory lock por tenant, lee el hash anterior, calcula el
/// hash chain, inserta la decisión (append-only) y registra la idempotencia. COMMIT antes de
/// que el servicio responda — sin autorizaciones fantasma. La firma KMS ocurrió fuera de aquí.
/// </summary>
public sealed class PostgresDecisionRepository(NpgsqlDataSource dataSource) : IDecisionRepository
{
    public async Task PersistAsync(PersistDecisionCommand command, CancellationToken ct)
    {
        var d = command.Decision;

        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await TenantContext.SetAsync(conn, tx, d.TenantId, ct);

        // Advisory lock XACT por tenant: serializa el chain del mismo tenant, sin bloquear otros.
        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(hashtext(@key))",
            new { key = $"decision_chain:{d.TenantId}" },
            transaction: tx,
            cancellationToken: ct));

        var previousHash = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            """
            SELECT decision_hash FROM policy_decisions
            WHERE tenant_id = @TenantId
            ORDER BY decided_at DESC, decision_id DESC
            LIMIT 1
            """,
            new { d.TenantId },
            transaction: tx,
            cancellationToken: ct)) ?? DecisionChainHash.Genesis;

        var decisionHash = DecisionChainHash.Compute(d.Jws, previousHash);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO policy_decisions
              (decision_id, tenant_id, correlation_id, policy_version, decision,
               request_digest, jws, previous_decision_hash, decision_hash, decided_at)
            VALUES
              (@DecisionId, @TenantId, @CorrelationId, @PolicyVersion, @Decision,
               @RequestDigest, @Jws, @PreviousHash, @DecisionHash, @DecidedAt)
            """,
            new
            {
                d.DecisionId,
                d.TenantId,
                command.CorrelationId,
                d.PolicyVersion,
                Decision = d.Decision.ToCode(),
                command.RequestDigest,
                d.Jws,
                PreviousHash = previousHash,
                DecisionHash = decisionHash,
                d.DecidedAt,
            },
            transaction: tx,
            cancellationToken: ct));

        // ON CONFLICT: dos requests concurrentes con la misma key nueva — el segundo no duplica.
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO authorization_requests_inbox
              (tenant_id, idempotency_key, request_digest, decision_id)
            VALUES (@TenantId, @IdempotencyKey, @RequestDigest, @DecisionId)
            ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
            """,
            new
            {
                d.TenantId,
                command.IdempotencyKey,
                command.RequestDigest,
                d.DecisionId,
            },
            transaction: tx,
            cancellationToken: ct));

        await tx.CommitAsync(ct);
    }
}
