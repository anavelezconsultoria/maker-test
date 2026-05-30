using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Atlas.Pars.Infrastructure.Persistence;
using Dapper;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Atlas.Pars.PostgresTests;

/// <summary>
/// Pruebas contra un PostgreSQL real (Testcontainers): validan RLS multi-tenant, hash chain,
/// append-only e idempotencia con el rol no-superuser atlas_app (donde RLS se aplica de verdad).
/// </summary>
public sealed class PostgresPersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("atlas")
        .WithUsername("atlas_owner")
        .WithPassword("owner_pwd")
        .Build();

    private NpgsqlDataSource _appDataSource = null!;
    private PostgresDecisionRepository _repo = null!;
    private PostgresIdempotencyStore _idem = null!;

    public async Task InitializeAsync()
    {
        await _pg.StartAsync();

        // Password ephemeral del rol atlas_app — vive solo para este Testcontainer y muere con él.
        // No es un secreto del repo (el container es destruido al final del test).
        var atlasAppPassword = $"test-{Guid.NewGuid():N}";

        // El migrador corre como owner (superuser del contenedor) y crea el rol atlas_app + RLS.
        DatabaseMigrator.Migrate(_pg.GetConnectionString(), atlasAppPassword);

        // La app se conecta como atlas_app (NOSUPERUSER, NOBYPASSRLS) -> RLS se aplica.
        var appCs = new NpgsqlConnectionStringBuilder(_pg.GetConnectionString())
        {
            Username = "atlas_app",
            Password = atlasAppPassword,
        }.ConnectionString;

        _appDataSource = NpgsqlDataSource.Create(appCs);
        _repo = new PostgresDecisionRepository(_appDataSource);
        _idem = new PostgresIdempotencyStore(_appDataSource);
    }

    public async Task DisposeAsync()
    {
        await _appDataSource.DisposeAsync();
        await _pg.DisposeAsync();
    }

    private static SignedDecision Decision(Guid tenant, string jws) => new()
    {
        DecisionId = Guid.NewGuid(),
        TenantId = tenant,
        Decision = Atlas.Pars.Core.Domain.Decision.Permit,
        PolicyVersion = "v1",
        Jws = jws,
        DecidedAt = DateTimeOffset.UtcNow,
    };

    private static PersistDecisionCommand Cmd(SignedDecision d, string key, string digest = "sha256:x") => new()
    {
        Decision = d,
        IdempotencyKey = key,
        RequestDigest = digest,
        CorrelationId = Guid.NewGuid(),
    };

    private async Task<int> CountDecisionsAs(Guid tenant)
    {
        await using var conn = await _appDataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT set_config('app.tenant_id', @t, true)", new { t = tenant.ToString() }, tx));
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*) FROM policy_decisions", transaction: tx));
    }

    [Fact]
    public async Task Rls_hides_decisions_from_other_tenants()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        await _repo.PersistAsync(Cmd(Decision(tenantA, "jws-a"), "kA"), CancellationToken.None);

        Assert.Equal(1, await CountDecisionsAs(tenantA));
        Assert.Equal(0, await CountDecisionsAs(tenantB)); // RLS aísla
    }

    [Fact]
    public async Task Fail_closed_without_tenant_context_returns_zero_rows()
    {
        var tenantA = Guid.NewGuid();
        await _repo.PersistAsync(Cmd(Decision(tenantA, "jws-fc"), "kFC"), CancellationToken.None);

        await using var conn = await _appDataSource.OpenConnectionAsync();
        // Sin set_config('app.tenant_id', ...): RLS no encuentra filas (fail closed).
        var count = await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM policy_decisions");
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Append_only_update_is_denied_for_app_role()
    {
        var tenantA = Guid.NewGuid();
        await _repo.PersistAsync(Cmd(Decision(tenantA, "jws-ao"), "kAO"), CancellationToken.None);

        await using var conn = await _appDataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT set_config('app.tenant_id', @t, true)", new { t = tenantA.ToString() }, tx));

        // El rol atlas_app no tiene UPDATE -> debe fallar (audit inmutable).
        await Assert.ThrowsAsync<PostgresException>(async () =>
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE policy_decisions SET decision = 'PERMIT'", transaction: tx)));
    }

    [Fact]
    public async Task Hash_chain_is_consistent_for_tenant()
    {
        var tenant = Guid.NewGuid();
        for (var i = 0; i < 5; i++)
        {
            await _repo.PersistAsync(Cmd(Decision(tenant, $"jws-{i}"), $"k{i}"), CancellationToken.None);
        }

        await using var conn = await _appDataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT set_config('app.tenant_id', @t, true)", new { t = tenant.ToString() }, tx));

        var rows = (await conn.QueryAsync<(string Jws, string PreviousDecisionHash, string DecisionHash)>(
            new CommandDefinition(
                "SELECT jws AS Jws, previous_decision_hash AS PreviousDecisionHash, decision_hash AS DecisionHash " +
                "FROM policy_decisions ORDER BY decided_at, decision_id", transaction: tx))).ToList();

        Assert.Equal(5, rows.Count);
        var previous = Atlas.Pars.Infrastructure.Hashing.DecisionChainHash.Genesis;
        foreach (var r in rows)
        {
            Assert.Equal(previous, r.PreviousDecisionHash);
            Assert.Equal(Atlas.Pars.Infrastructure.Hashing.DecisionChainHash.Compute(r.Jws, previous), r.DecisionHash);
            previous = r.DecisionHash;
        }
    }

    [Fact]
    public async Task Idempotency_new_then_duplicate_then_conflict()
    {
        var tenant = Guid.NewGuid();
        var key = "idem-1";

        var first = await _idem.LookupAsync(tenant, key, "sha256:aaa", CancellationToken.None);
        Assert.Equal(IdempotencyStatus.New, first.Status);

        await _repo.PersistAsync(Cmd(Decision(tenant, "jws-idem"), key, "sha256:aaa"), CancellationToken.None);

        var duplicate = await _idem.LookupAsync(tenant, key, "sha256:aaa", CancellationToken.None);
        Assert.Equal(IdempotencyStatus.DuplicateSameRequest, duplicate.Status);
        Assert.NotNull(duplicate.CachedDecision);

        var conflict = await _idem.LookupAsync(tenant, key, "sha256:DIFFERENT", CancellationToken.None);
        Assert.Equal(IdempotencyStatus.ConflictDifferentRequest, conflict.Status);
    }
}
