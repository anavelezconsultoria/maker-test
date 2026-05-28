using Atlas.Pars.Core.Domain;
using Atlas.Pars.Infrastructure.Policies;
using Xunit;

namespace Atlas.Pars.UnitTests;

public sealed class PolicyEvaluatorTests
{
    private readonly StaticDemoPolicyEvaluator _evaluator = new();

    private static AuthorizationRequest Build(string country, long amount, long hour, string action = "transfer") => new()
    {
        TenantId = Guid.NewGuid(),
        IdempotencyKey = Guid.NewGuid().ToString(),
        CorrelationId = Guid.NewGuid(),
        Action = action,
        Actor = new Actor { Id = "u1", Attributes = new Dictionary<string, object> { ["country"] = country } },
        Resource = new Resource { Type = "transfer", Id = "t1" },
        Context = new Dictionary<string, object> { ["amountCop"] = amount, ["localHour"] = hour },
    };

    [Fact]
    public async Task Foreign_night_high_value_is_denied()
    {
        var result = await _evaluator.EvaluateAsync(Build("VE", 6_000_000, 3), CancellationToken.None);

        Assert.Equal(Decision.Deny, result.Decision);
        Assert.Contains(result.MatchedRules, r => r.Rule == "deny.night_foreign_high_value");
    }

    [Fact]
    public async Task Domestic_daytime_low_value_is_permitted()
    {
        var result = await _evaluator.EvaluateAsync(Build("CO", 1_000_000, 14), CancellationToken.None);

        Assert.Equal(Decision.Permit, result.Decision);
    }

    [Fact]
    public async Task Domestic_night_high_value_requires_challenge()
    {
        var result = await _evaluator.EvaluateAsync(Build("CO", 9_000_000, 3), CancellationToken.None);

        Assert.Equal(Decision.Challenge, result.Decision);
        Assert.NotNull(result.Challenge);
    }

    [Fact]
    public async Task Missing_attributes_fail_closed_to_deny()
    {
        var request = new AuthorizationRequest
        {
            TenantId = Guid.NewGuid(),
            IdempotencyKey = "k",
            CorrelationId = Guid.NewGuid(),
            Action = "transfer",
            Actor = new Actor { Id = "u1" },
            Resource = new Resource { Type = "transfer", Id = "t1" },
            Context = new Dictionary<string, object>(),
        };

        var result = await _evaluator.EvaluateAsync(request, CancellationToken.None);

        Assert.Equal(Decision.Deny, result.Decision);
    }

    [Fact]
    public async Task Uncovered_action_fails_closed_to_deny()
    {
        var result = await _evaluator.EvaluateAsync(Build("CO", 100, 14, action: "delete"), CancellationToken.None);

        Assert.Equal(Decision.Deny, result.Decision);
    }
}
