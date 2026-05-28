using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;

namespace Atlas.Pars.Infrastructure.Hashing;

/// <summary>
/// Digest determinista de la request: JSON canónico (claves ordenadas recursivamente) + sha256.
/// Determinista para que dos requests equivalentes produzcan el mismo digest (idempotencia + binding del JWS).
/// </summary>
public sealed class Sha256RequestDigester : IRequestDigester
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    public string Digest(AuthorizationRequest request)
    {
        // Solo el contenido de autorización entra al digest (no el idempotencyKey ni correlationId).
        var canonicalSource = new
        {
            request.TenantId,
            request.Action,
            actor = new { request.Actor.Id, request.Actor.Roles, request.Actor.Attributes },
            resource = new { request.Resource.Type, request.Resource.Id, request.Resource.Attributes },
            request.Context,
        };

        var node = JsonSerializer.SerializeToNode(canonicalSource, SerializerOptions);
        var canonicalJson = Canonicalize(node);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson));
        return "sha256:" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string Canonicalize(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return "null";

            case JsonObject obj:
                var members = obj
                    .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
                    .Select(kvp => $"{JsonSerializer.Serialize(kvp.Key)}:{Canonicalize(kvp.Value)}");
                return "{" + string.Join(",", members) + "}";

            case JsonArray arr:
                return "[" + string.Join(",", arr.Select(Canonicalize)) + "]";

            default:
                return node.ToJsonString();
        }
    }
}
