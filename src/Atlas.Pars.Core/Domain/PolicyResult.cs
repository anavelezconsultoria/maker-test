namespace Atlas.Pars.Core.Domain;

/// <summary>
/// Salida del motor de políticas: la decisión más el trace de evaluación (qué reglas matchearon).
/// El trace alimenta el endpoint /authorize/explain (bonus, ADR-0004).
/// </summary>
public sealed record PolicyResult
{
    public required Decision Decision { get; init; }

    public required string PolicyVersion { get; init; }

    public IReadOnlyList<MatchedRule> MatchedRules { get; init; } = [];

    public ChallengeRequirement? Challenge { get; init; }
}

public sealed record MatchedRule
{
    public required string Rule { get; init; }

    public required string Message { get; init; }

    public IReadOnlyDictionary<string, object> DecisiveInputs { get; init; } =
        new Dictionary<string, object>();
}

/// <summary>
/// Requisito de step-up cuando la decisión es CHALLENGE. Stateless: el cliente completa el
/// challenge contra su IdP y re-llama /authorize con la prueba en el contexto (ADR-0005).
/// </summary>
public sealed record ChallengeRequirement
{
    public required string Id { get; init; }

    public required string Type { get; init; }

    public required string Reason { get; init; }
}
