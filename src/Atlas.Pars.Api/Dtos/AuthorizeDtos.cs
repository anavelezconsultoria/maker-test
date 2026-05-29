using System.Text.Json.Serialization;

namespace Atlas.Pars.Api.Dtos;

/// <summary>Cuerpo de POST /authorize. El tenant NO viaja aquí: se deriva del contexto autenticado.</summary>
public sealed record AuthorizeRequestDto
{
    [JsonPropertyName("actor")]
    public ActorDto Actor { get; init; } = new();

    [JsonPropertyName("resource")]
    public ResourceDto Resource { get; init; } = new();

    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    [JsonPropertyName("context")]
    public Dictionary<string, object> Context { get; init; } = [];
}

public sealed record ActorDto
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("roles")]
    public List<string> Roles { get; init; } = [];

    [JsonPropertyName("attributes")]
    public Dictionary<string, object> Attributes { get; init; } = [];
}

public sealed record ResourceDto
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("attributes")]
    public Dictionary<string, object> Attributes { get; init; } = [];
}

public sealed record AuthorizeResponseDto
{
    [JsonPropertyName("decision")]
    public required string Decision { get; init; }

    [JsonPropertyName("decisionId")]
    public required string DecisionId { get; init; }

    [JsonPropertyName("policyVersion")]
    public required string PolicyVersion { get; init; }

    [JsonPropertyName("jws")]
    public required string Jws { get; init; }

    [JsonPropertyName("decidedAt")]
    public required string DecidedAt { get; init; }

    [JsonPropertyName("challenge")]
    public ChallengeDto? Challenge { get; init; }
}

public sealed record ChallengeDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("type")]
    public required string Type { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}

/// <summary>Cuerpo del endpoint de desarrollo POST /token (emite un JWT de prueba).</summary>
public sealed record TokenRequestDto
{
    [JsonPropertyName("tenantId")]
    public string TenantId { get; init; } = string.Empty;
}
