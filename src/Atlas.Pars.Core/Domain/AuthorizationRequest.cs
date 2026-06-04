namespace Atlas.Pars.Core.Domain;

/// <summary>
/// Solicitud de autorización entrante. El <see cref="TenantId"/> se deriva del JWT firmado por
/// el IdP (nunca del body — mitiga T6 confused deputy, ver THREAT-MODEL); el
/// <see cref="IdempotencyKey"/> permite reintentos seguros (ADR-0005); el <see cref="Context"/>
/// es abierto para soportar políticas ABAC arbitrarias (ADR-0001).
/// </summary>
public sealed record AuthorizationRequest
{
    /// <summary>Tenant que origina la solicitud, derivado del claim del JWT.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>
    /// Clave que identifica esta operación lógica. Con el mismo body produce la misma decisión
    /// cacheada (200); con body distinto produce 409 Conflict (ADR-0005).
    /// </summary>
    public required string IdempotencyKey { get; init; }

    /// <summary>ID propagado por el cliente para reconciliar logs/trazas/métricas (ADR-0008).</summary>
    public required Guid CorrelationId { get; init; }

    /// <summary>Sujeto que ejecuta la acción (usuario, servicio, etc.) con sus atributos para ABAC.</summary>
    public required Actor Actor { get; init; }

    /// <summary>Recurso afectado por la operación con sus atributos.</summary>
    public required Resource Resource { get; init; }

    /// <summary>Acción solicitada (transfer, change-pii, admin-access, etc.).</summary>
    public required string Action { get; init; }

    /// <summary>
    /// Contexto abierto: atributos arbitrarios que la política Rego puede leer
    /// (amountCop, localHour, geoIp, etc.).
    /// </summary>
    public IReadOnlyDictionary<string, object> Context { get; init; } =
        new Dictionary<string, object>();
}

/// <summary>Sujeto que solicita la operación. Atributos abiertos para soportar políticas ABAC.</summary>
public sealed record Actor
{
    /// <summary>Identificador único del actor dentro del tenant.</summary>
    public required string Id { get; init; }

    /// <summary>Roles asignados al actor (RBAC complementario a ABAC).</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>Atributos arbitrarios para evaluación ABAC (country, department, riskScore, etc.).</summary>
    public IReadOnlyDictionary<string, object> Attributes { get; init; } =
        new Dictionary<string, object>();
}

/// <summary>Recurso afectado por la solicitud. Atributos abiertos para evaluación ABAC.</summary>
public sealed record Resource
{
    /// <summary>Tipo de recurso (transfer, account, document, etc.).</summary>
    public required string Type { get; init; }

    /// <summary>Identificador único del recurso dentro del tipo.</summary>
    public required string Id { get; init; }

    /// <summary>Atributos del recurso (owner, sensitivity, classification, etc.).</summary>
    public IReadOnlyDictionary<string, object> Attributes { get; init; } =
        new Dictionary<string, object>();
}
