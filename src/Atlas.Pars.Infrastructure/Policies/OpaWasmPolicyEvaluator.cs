using System.Reflection;
using System.Security.Cryptography;
using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using OpaDotNet.Wasm;

namespace Atlas.Pars.Infrastructure.Policies;

/// <summary>
/// Motor de políticas OPA: evalúa el bundle WASM (compilado del Rego, ADR-0001) embebido en el
/// ensamblado. Producción: el bundle lo construye el CI y se sirve desde S3; aquí va embebido para
/// que el PoC corra sin paso de compilación en runtime. Fail-closed: cualquier error -> DENY.
/// </summary>
public sealed class OpaWasmPolicyEvaluator : IPolicyEvaluator, IDisposable
{
    private const string BundleResource =
        "Atlas.Pars.Infrastructure.Policies.Rego.policy-bundle.tar.gz";
    private const string DecisionEntrypoint = "atlas/authz/decision";
    private const string ReasonsEntrypoint = "atlas/authz/reasons";

    private readonly byte[] _bundle;

    public OpaWasmPolicyEvaluator()
    {
        _bundle = ReadEmbeddedBundle();
        PolicyVersion = "opa-" + Convert.ToHexString(SHA256.HashData(_bundle))[..16].ToLowerInvariant();
    }

    public string PolicyVersion { get; }

    public Task<PolicyResult> EvaluateAsync(AuthorizationRequest request, CancellationToken ct)
    {
        try
        {
            using var stream = new MemoryStream(_bundle, writable: false);
            using var factory = new OpaBundleEvaluatorFactory(stream);
            using var evaluator = factory.Create();

            var input = new
            {
                action = request.Action,
                actor = new { attributes = request.Actor.Attributes },
                context = request.Context,
            };

            var decisionResult = evaluator.Evaluate<object, string>(input, DecisionEntrypoint);
            var decision = DecisionWire.FromCode(decisionResult.Result ?? "DENY");

            var matchedRules = EvaluateReasons(evaluator, input);

            return Task.FromResult(new PolicyResult
            {
                Decision = decision,
                PolicyVersion = PolicyVersion,
                MatchedRules = matchedRules,
                Challenge = decision == Decision.Challenge
                    ? new ChallengeRequirement
                    {
                        Id = Guid.NewGuid().ToString(),
                        Type = "mfa",
                        Reason = "step-up requerido por la política",
                    }
                    : null,
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed: si el motor falla, denegamos (nunca permitir por error).
            return Task.FromResult(new PolicyResult
            {
                Decision = Decision.Deny,
                PolicyVersion = PolicyVersion,
                MatchedRules =
                [
                    new MatchedRule
                    {
                        Rule = "evaluator_internal_error",
                        Message = ex.Message,
                    },
                ],
            });
        }
    }

    private static List<MatchedRule> EvaluateReasons(IOpaEvaluator evaluator, object input)
    {
        try
        {
            var reasons = evaluator.Evaluate<object, string[]>(input, ReasonsEntrypoint).Result ?? [];
            return reasons
                .Select(r => new MatchedRule { Rule = r, Message = r })
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static byte[] ReadEmbeddedBundle()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(BundleResource)
            ?? throw new InvalidOperationException($"No se encontró el bundle embebido: {BundleResource}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public void Dispose()
    {
        // El bundle es solo bytes; nada que liberar aquí. Los evaluadores se liberan por uso.
    }
}
