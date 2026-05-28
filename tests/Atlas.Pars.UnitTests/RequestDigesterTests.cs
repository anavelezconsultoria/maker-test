using Atlas.Pars.Core.Domain;
using Atlas.Pars.Infrastructure.Hashing;
using Xunit;

namespace Atlas.Pars.UnitTests;

public sealed class RequestDigesterTests
{
    private readonly Sha256RequestDigester _digester = new();

    private static AuthorizationRequest Build(long amount, IReadOnlyDictionary<string, object>? attrs = null) => new()
    {
        TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        IdempotencyKey = "ignored-for-digest",
        CorrelationId = Guid.NewGuid(),
        Action = "transfer",
        Actor = new Actor { Id = "u1", Attributes = attrs ?? new Dictionary<string, object> { ["country"] = "CO" } },
        Resource = new Resource { Type = "transfer", Id = "t1" },
        Context = new Dictionary<string, object> { ["amountCop"] = amount },
    };

    [Fact]
    public void Same_content_produces_same_digest()
    {
        var a = _digester.Digest(Build(1000));
        var b = _digester.Digest(Build(1000));

        Assert.Equal(a, b);
        Assert.StartsWith("sha256:", a);
    }

    [Fact]
    public void Different_content_produces_different_digest()
    {
        var a = _digester.Digest(Build(1000));
        var b = _digester.Digest(Build(2000));

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Attribute_order_does_not_change_digest()
    {
        var a = _digester.Digest(Build(1000, new Dictionary<string, object> { ["country"] = "CO", ["tier"] = "gold" }));
        var b = _digester.Digest(Build(1000, new Dictionary<string, object> { ["tier"] = "gold", ["country"] = "CO" }));

        Assert.Equal(a, b);
    }

    [Fact]
    public void Idempotency_key_does_not_affect_digest()
    {
        var r1 = Build(1000) with { IdempotencyKey = "key-A" };
        var r2 = Build(1000) with { IdempotencyKey = "key-B" };

        Assert.Equal(_digester.Digest(r1), _digester.Digest(r2));
    }
}
