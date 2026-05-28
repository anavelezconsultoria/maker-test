using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;

namespace Atlas.Pars.Infrastructure.Policies;

/// <summary>
/// Evaluador de referencia que implementa la política de ejemplo del enunciado en C#:
/// "nadie de fuera de Colombia puede aprobar montos > 5M COP de madrugada".
/// Sirve como fallback y como oráculo de tests; en el perfil real lo reemplaza OpaWasmEvaluator
/// con la misma regla en Rego (ADR-0001). Fail-closed: ante datos faltantes/ambiguos, no permite.
/// </summary>
public sealed class StaticDemoPolicyEvaluator : IPolicyEvaluator
{
    public const string Version = "static-demo-v1";

    private const long NightLimitCop = 5_000_000;

    public Task<PolicyResult> EvaluateAsync(AuthorizationRequest request, CancellationToken ct)
    {
        if (!string.Equals(request.Action, "transfer", StringComparison.OrdinalIgnoreCase))
        {
            // Política demo solo cubre 'transfer'. Otras acciones: fail-closed (DENY explícito).
            return Task.FromResult(Deny("action.not_covered", "acción fuera del alcance de la política demo"));
        }

        var country = GetString(request.Actor.Attributes, "country");
        var amount = GetLong(request.Context, "amountCop") ?? GetLong(request.Resource.Attributes, "amountCop");
        var localHour = GetLong(request.Context, "localHour");

        if (country is null || amount is null || localHour is null)
        {
            return Task.FromResult(Deny("input.incomplete", "faltan atributos requeridos (country, amountCop, localHour)"));
        }

        var isNight = localHour is < 6 or >= 22;
        var isHighValue = amount > NightLimitCop;
        var isForeign = !string.Equals(country, "CO", StringComparison.OrdinalIgnoreCase);

        if (isHighValue && isNight && isForeign)
        {
            return Task.FromResult(Deny(
                "deny.night_foreign_high_value",
                $"monto {amount} COP supera el límite nocturno {NightLimitCop} para actor fuera de Colombia",
                new Dictionary<string, object>
                {
                    ["actor.country"] = country,
                    ["context.localHour"] = localHour,
                    ["amountCop"] = amount,
                }));
        }

        if (isHighValue && isNight)
        {
            // Alto valor de madrugada dentro de CO: requiere step-up (CHALLENGE).
            return Task.FromResult(new PolicyResult
            {
                Decision = Decision.Challenge,
                PolicyVersion = Version,
                Challenge = new ChallengeRequirement
                {
                    Id = Guid.NewGuid().ToString(),
                    Type = "mfa",
                    Reason = "monto alto en horario nocturno requiere verificación adicional",
                },
                MatchedRules =
                [
                    new MatchedRule
                    {
                        Rule = "challenge.night_high_value",
                        Message = "step-up requerido por monto alto nocturno",
                        DecisiveInputs = new Dictionary<string, object>
                        {
                            ["context.localHour"] = localHour,
                            ["amountCop"] = amount,
                        },
                    },
                ],
            });
        }

        return Task.FromResult(new PolicyResult
        {
            Decision = Decision.Permit,
            PolicyVersion = Version,
            MatchedRules =
            [
                new MatchedRule
                {
                    Rule = "permit.default",
                    Message = "ninguna regla de denegación matcheó",
                },
            ],
        });
    }

    private static PolicyResult Deny(
        string rule,
        string message,
        IReadOnlyDictionary<string, object>? inputs = null) => new()
    {
        Decision = Decision.Deny,
        PolicyVersion = Version,
        MatchedRules =
        [
            new MatchedRule
            {
                Rule = rule,
                Message = message,
                DecisiveInputs = inputs ?? new Dictionary<string, object>(),
            },
        ],
    };

    private static string? GetString(IReadOnlyDictionary<string, object> dict, string key) =>
        dict.TryGetValue(key, out var v) ? v?.ToString() : null;

    private static long? GetLong(IReadOnlyDictionary<string, object> dict, string key)
    {
        if (!dict.TryGetValue(key, out var v) || v is null)
        {
            return null;
        }

        return v switch
        {
            long l => l,
            int i => i,
            System.Text.Json.JsonElement je when je.ValueKind == System.Text.Json.JsonValueKind.Number
                && je.TryGetInt64(out var jl) => jl,
            string s when long.TryParse(s, out var parsed) => parsed,
            _ => null,
        };
    }
}
