namespace Atlas.Pars.Core.Domain;

/// <summary>
/// Decisión firmada y persistida en el audit trail. El <see cref="Jws"/> es un JWS ES256
/// (ADR-0002) verificable offline con la clave pública del JWKS — el verificador necesita
/// solo la clave pública, no acceso a Atlas.
///
/// El JWS NO trae <c>exp</c> deliberadamente: la decisión es un artefacto de auditoría, no un
/// token de sesión. Si se necesita freshness, el cliente la controla via <see cref="DecidedAt"/>
/// y <see cref="DecisionId"/>.
/// </summary>
public sealed record SignedDecision
{
    /// <summary>Identificador único de esta decisión específica.</summary>
    public required Guid DecisionId { get; init; }

    /// <summary>Tenant que originó la solicitud (también va dentro del payload firmado del JWS — T6).</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Resultado: PERMIT, DENY o CHALLENGE.</summary>
    public required Decision Decision { get; init; }

    /// <summary>Versión del bundle de políticas que produjo esta decisión, parte del audit (ADR-0001).</summary>
    public required string PolicyVersion { get; init; }

    /// <summary>
    /// JWS ES256 con el payload de decisión firmado. Verificable offline con la clave pública del
    /// JWKS. No caduca (no trae <c>exp</c>) — es artefacto de auditoría, no token de sesión.
    /// </summary>
    public required string Jws { get; init; }

    /// <summary>Timestamp UTC en el que se tomó la decisión, parte del payload firmado.</summary>
    public required DateTimeOffset DecidedAt { get; init; }

    /// <summary>Reglas Rego que matchearon, base del bonus /authorize/explain (ADR-0004).</summary>
    public IReadOnlyList<MatchedRule> MatchedRules { get; init; } = [];

    /// <summary>Si la decisión es CHALLENGE, descripción del step-up requerido.</summary>
    public ChallengeRequirement? Challenge { get; init; }
}
