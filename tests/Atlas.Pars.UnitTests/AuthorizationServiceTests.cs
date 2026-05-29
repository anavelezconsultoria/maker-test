using Atlas.Pars.Core;
using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Exceptions;
using Atlas.Pars.Core.Ports;
using Atlas.Pars.Infrastructure.Crypto;
using Atlas.Pars.Infrastructure.Hashing;
using Atlas.Pars.Infrastructure.Local;
using Atlas.Pars.Infrastructure.Policies;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Atlas.Pars.UnitTests;

public sealed class AuthorizationServiceTests
{
    private static AuthorizationService BuildService(
        IDecisionRepository? repository = null,
        IEventPublisher? eventPublisher = null)
    {
        var idem = new InMemoryIdempotencyStore();
        var repo = repository ?? new InMemoryDecisionRepository(idem);
        return new AuthorizationService(
            new Sha256RequestDigester(),
            idem,
            new StaticDemoPolicyEvaluator(),
            new JwsDecisionSigner(new LocalEcdsaKeyProvider()),
            repo,
            eventPublisher ?? new NoopEventPublisher(),
            new FixedClock(DateTimeOffset.UnixEpoch),
            NullLogger<AuthorizationService>.Instance);
    }

    private static AuthorizationRequest Request(Guid tenant, string key, long amount) => new()
    {
        TenantId = tenant,
        IdempotencyKey = key,
        CorrelationId = Guid.NewGuid(),
        Action = "transfer",
        Actor = new Actor { Id = "u1", Attributes = new Dictionary<string, object> { ["country"] = "CO" } },
        Resource = new Resource { Type = "transfer", Id = "t1" },
        Context = new Dictionary<string, object> { ["amountCop"] = amount, ["localHour"] = 14 },
    };

    [Fact]
    public async Task New_request_returns_signed_decision()
    {
        var service = BuildService();

        var decision = await service.AuthorizeAsync(Request(Guid.NewGuid(), "k1", 1000), CancellationToken.None);

        Assert.False(string.IsNullOrEmpty(decision.Jws));
        Assert.Equal(Decision.Permit, decision.Decision);
    }

    [Fact]
    public async Task Duplicate_same_request_returns_cached_decision()
    {
        var service = BuildService();
        var tenant = Guid.NewGuid();
        var req = Request(tenant, "k-dup", 1000);

        var first = await service.AuthorizeAsync(req, CancellationToken.None);
        var second = await service.AuthorizeAsync(req, CancellationToken.None);

        Assert.Equal(first.DecisionId, second.DecisionId);
    }

    [Fact]
    public async Task Same_key_different_request_throws_conflict()
    {
        var service = BuildService();
        var tenant = Guid.NewGuid();

        await service.AuthorizeAsync(Request(tenant, "k-conflict", 1000), CancellationToken.None);

        await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
            service.AuthorizeAsync(Request(tenant, "k-conflict", 9999), CancellationToken.None));
    }

    [Fact]
    public async Task Persistence_failure_propagates_and_returns_no_decision()
    {
        // Fail closed: si no se puede persistir (auditar), NO se devuelve decisión.
        var service = BuildService(new ThrowingRepository());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AuthorizeAsync(Request(Guid.NewGuid(), "k-fail", 1000), CancellationToken.None));
    }

    [Fact]
    public async Task Downstream_publish_failure_does_not_fail_the_decision()
    {
        // El límite de consistencia fuerte termina en el COMMIT (ADR-0005). La publicación a
        // downstream es eventual y best-effort: si falla, la decisión ya persistida se devuelve igual.
        var service = BuildService(eventPublisher: new ThrowingEventPublisher());

        var decision = await service.AuthorizeAsync(
            Request(Guid.NewGuid(), "k-pub-fail", 1000),
            CancellationToken.None);

        Assert.False(string.IsNullOrEmpty(decision.Jws));
        Assert.Equal(Decision.Permit, decision.Decision);
    }

    private sealed class NoopEventPublisher : IEventPublisher
    {
        public Task PublishDecisionAsync(SignedDecision decision, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ThrowingEventPublisher : IEventPublisher
    {
        public Task PublishDecisionAsync(SignedDecision decision, CancellationToken ct) =>
            throw new InvalidOperationException("downstream sink unavailable");
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed class ThrowingRepository : IDecisionRepository
    {
        public Task PersistAsync(PersistDecisionCommand command, CancellationToken ct) =>
            throw new InvalidOperationException("db down");
    }
}
