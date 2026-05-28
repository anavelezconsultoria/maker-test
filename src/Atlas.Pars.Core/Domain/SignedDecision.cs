namespace Atlas.Pars.Core.Domain;

/// <summary>
/// Decisión firmada y persistida. El JWS es verificable offline con la clave pública del JWKS.
/// Es lo que se devuelve al cliente y lo que queda en el audit trail append-only.
/// </summary>
public sealed record SignedDecision
{
    public required Guid DecisionId { get; init; }

    public required Guid TenantId { get; init; }

    public required Decision Decision { get; init; }

    public required string PolicyVersion { get; init; }

    public required string Jws { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }

    public IReadOnlyList<MatchedRule> MatchedRules { get; init; } = [];

    public ChallengeRequirement? Challenge { get; init; }
}
