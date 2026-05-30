using Atlas.Pars.Core.Domain;
using Atlas.Pars.Infrastructure.Policies;
using Xunit;

namespace Atlas.Pars.UnitTests;

/// <summary>
/// Verifica que el motor OPA (bundle WASM real) produce las mismas decisiones que el evaluador
/// de referencia en C#. Esto valida (a) que el runtime WASM corre y (b) que el Rego es fiel al
/// oráculo C# (ADR-0001).
/// </summary>
public sealed class OpaEvaluatorParityTests
{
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

    [Theory]
    [InlineData("VE", 6_000_000, 3, "DENY")]
    [InlineData("CO", 1_000_000, 14, "PERMIT")]
    [InlineData("CO", 9_000_000, 3, "CHALLENGE")]
    public async Task Opa_wasm_matches_reference_decisions(string country, long amount, long hour, string expected)
    {
        using var opa = new OpaWasmPolicyEvaluator(new EmbeddedPolicyBundleSource());
        var reference = new StaticDemoPolicyEvaluator();
        var request = Build(country, amount, hour);

        var opaResult = await opa.EvaluateAsync(request, CancellationToken.None);
        var refResult = await reference.EvaluateAsync(request, CancellationToken.None);

        Assert.Equal(expected, opaResult.Decision.ToCode());
        Assert.Equal(refResult.Decision, opaResult.Decision); // paridad con el oráculo C#
    }

    [Fact]
    public async Task Opa_wasm_fails_closed_on_uncovered_action()
    {
        using var opa = new OpaWasmPolicyEvaluator(new EmbeddedPolicyBundleSource());
        var result = await opa.EvaluateAsync(Build("CO", 100, 14, action: "delete"), CancellationToken.None);
        Assert.Equal(Decision.Deny, result.Decision);
    }

    [Fact]
    public async Task Opa_wasm_reports_policy_version()
    {
        using var opa = new OpaWasmPolicyEvaluator(new EmbeddedPolicyBundleSource());
        var result = await opa.EvaluateAsync(Build("CO", 1000, 14), CancellationToken.None);
        Assert.StartsWith("opa-", result.PolicyVersion);
    }
}
