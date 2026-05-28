using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Atlas.Pars.Infrastructure.Local;
using Xunit;

namespace Atlas.Pars.UnitTests;

public sealed class HashChainTests
{
    private static SignedDecision Decision(Guid tenantId, int n) => new()
    {
        DecisionId = Guid.NewGuid(),
        TenantId = tenantId,
        Decision = Atlas.Pars.Core.Domain.Decision.Permit,
        PolicyVersion = "v1",
        Jws = $"jws-{n}",
        DecidedAt = DateTimeOffset.UnixEpoch.AddSeconds(n),
    };

    private static PersistDecisionCommand Cmd(SignedDecision d) => new()
    {
        Decision = d,
        IdempotencyKey = Guid.NewGuid().ToString(),
        RequestDigest = "sha256:x",
        CorrelationId = Guid.NewGuid(),
    };

    [Fact]
    public async Task Sequential_inserts_keep_chain_valid()
    {
        var idem = new InMemoryIdempotencyStore();
        var repo = new InMemoryDecisionRepository(idem);
        var tenant = Guid.NewGuid();

        for (var i = 0; i < 10; i++)
        {
            await repo.PersistAsync(Cmd(Decision(tenant, i)), CancellationToken.None);
        }

        Assert.True(repo.VerifyChain(tenant));
    }

    [Fact]
    public async Task Concurrent_inserts_same_tenant_keep_chain_valid()
    {
        var idem = new InMemoryIdempotencyStore();
        var repo = new InMemoryDecisionRepository(idem);
        var tenant = Guid.NewGuid();

        // 100 inserciones concurrentes del mismo tenant: el lock por tenant debe serializar el chain.
        var tasks = Enumerable.Range(0, 100)
            .Select(i => repo.PersistAsync(Cmd(Decision(tenant, i)), CancellationToken.None));
        await Task.WhenAll(tasks);

        Assert.True(repo.VerifyChain(tenant));
    }

    [Fact]
    public void Chain_hash_is_deterministic()
    {
        var h1 = InMemoryDecisionRepository.ComputeChainHash("jws-A", "prev");
        var h2 = InMemoryDecisionRepository.ComputeChainHash("jws-A", "prev");
        var h3 = InMemoryDecisionRepository.ComputeChainHash("jws-B", "prev");

        Assert.Equal(h1, h2);
        Assert.NotEqual(h1, h3);
    }
}
