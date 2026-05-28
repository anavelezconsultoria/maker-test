namespace Atlas.Pars.Core.Domain;

/// <summary>
/// Solicitud de autorización. El tenant se deriva del JWT (no del body); el idempotencyKey
/// permite reintentos seguros. El contexto es abierto (atributos arbitrarios para ABAC).
/// </summary>
public sealed record AuthorizationRequest
{
    public required Guid TenantId { get; init; }

    public required string IdempotencyKey { get; init; }

    public required Guid CorrelationId { get; init; }

    public required Actor Actor { get; init; }

    public required Resource Resource { get; init; }

    public required string Action { get; init; }

    public IReadOnlyDictionary<string, object> Context { get; init; } =
        new Dictionary<string, object>();
}

public sealed record Actor
{
    public required string Id { get; init; }

    public IReadOnlyList<string> Roles { get; init; } = [];

    public IReadOnlyDictionary<string, object> Attributes { get; init; } =
        new Dictionary<string, object>();
}

public sealed record Resource
{
    public required string Type { get; init; }

    public required string Id { get; init; }

    public IReadOnlyDictionary<string, object> Attributes { get; init; } =
        new Dictionary<string, object>();
}
