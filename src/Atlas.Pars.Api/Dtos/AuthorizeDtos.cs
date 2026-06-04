using System.Text.Json.Serialization;

namespace Atlas.Pars.Api.Dtos;

/// <summary>
/// Cuerpo de <c>POST /authorize</c>. El <c>tenant_id</c> NO viaja en el body — se deriva del
/// claim firmado del JWT bearer (mitiga T6 confused deputy, ver THREAT-MODEL).
/// El header <c>Idempotency-Key</c> viaja por separado (cap de 128 chars).
/// </summary>
public sealed record AuthorizeRequestDto
{
    /// <summary>Sujeto que solicita la operación.</summary>
    [JsonPropertyName("actor")]
    public ActorDto Actor { get; init; } = new();

    /// <summary>Recurso afectado.</summary>
    [JsonPropertyName("resource")]
    public ResourceDto Resource { get; init; } = new();

    /// <summary>Acción solicitada (transfer, change-pii, admin-access, etc.).</summary>
    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    /// <summary>Atributos de contexto que la política Rego puede leer (amountCop, localHour, etc.).</summary>
    [JsonPropertyName("context")]
    public Dictionary<string, object> Context { get; init; } = [];
}

/// <summary>DTO del actor solicitante.</summary>
public sealed record ActorDto
{
    /// <summary>Identificador único del actor.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    /// <summary>Roles asignados (RBAC complementario a ABAC).</summary>
    [JsonPropertyName("roles")]
    public List<string> Roles { get; init; } = [];

    /// <summary>Atributos para evaluación ABAC (country, department, riskScore, etc.).</summary>
    [JsonPropertyName("attributes")]
    public Dictionary<string, object> Attributes { get; init; } = [];
}

/// <summary>DTO del recurso afectado.</summary>
public sealed record ResourceDto
{
    /// <summary>Tipo de recurso (transfer, account, document, etc.).</summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    /// <summary>Identificador único dentro del tipo.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    /// <summary>Atributos del recurso (owner, sensitivity, classification, etc.).</summary>
    [JsonPropertyName("attributes")]
    public Dictionary<string, object> Attributes { get; init; } = [];
}

/// <summary>
/// Cuerpo de respuesta de <c>POST /authorize</c>. La <c>decision</c> es PERMIT, DENY o CHALLENGE;
/// el <c>jws</c> es la firma ES256 verificable offline contra el JWKS del servicio.
/// </summary>
public sealed record AuthorizeResponseDto
{
    /// <summary>PERMIT, DENY o CHALLENGE.</summary>
    [JsonPropertyName("decision")]
    public required string Decision { get; init; }

    /// <summary>Identificador único de esta decisión.</summary>
    [JsonPropertyName("decisionId")]
    public required string DecisionId { get; init; }

    /// <summary>Versión del bundle de políticas que produjo la decisión (ADR-0001).</summary>
    [JsonPropertyName("policyVersion")]
    public required string PolicyVersion { get; init; }

    /// <summary>JWS ES256 con el payload firmado. Verificable offline con la clave pública del JWKS.</summary>
    [JsonPropertyName("jws")]
    public required string Jws { get; init; }

    /// <summary>Timestamp ISO-8601 UTC en el que se tomó la decisión.</summary>
    [JsonPropertyName("decidedAt")]
    public required string DecidedAt { get; init; }

    /// <summary>Solo poblado si <c>decision</c> es CHALLENGE — describe el step-up requerido.</summary>
    [JsonPropertyName("challenge")]
    public ChallengeDto? Challenge { get; init; }
}

/// <summary>Información del step-up MFA cuando la decisión es CHALLENGE.</summary>
public sealed record ChallengeDto
{
    /// <summary>Identificador del challenge para que el cliente lo correlacione con su flujo de MFA.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Tipo de verificación requerida (mfa, kyc, captcha, etc.).</summary>
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    /// <summary>Razón legible por humanos del porqué se pide step-up.</summary>
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}

/// <summary>
/// Cuerpo del endpoint de desarrollo <c>POST /token</c>. Solo se mapea si
/// <c>Atlas:Auth:DevMode = true</c>; en producción este endpoint NO existe y los tokens los
/// emite el IdP corporativo (BACKLOG #7: migración a OIDC).
/// </summary>
public sealed record TokenRequestDto
{
    /// <summary>Tenant que viajará como claim firmado en el JWT de prueba.</summary>
    [JsonPropertyName("tenantId")]
    public string TenantId { get; init; } = string.Empty;
}
