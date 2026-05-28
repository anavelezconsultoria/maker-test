using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Atlas.Pars.Infrastructure.Crypto;

/// <summary>
/// Firma decisiones como JWS compacto con ES256 (ADR-0002). El payload NO incluye el hash chain
/// (eso es un mecanismo de integridad separado, a nivel DB). Interoperable: cualquier librería JOSE
/// puede verificar con la clave pública del JWKS.
/// </summary>
public sealed class JwsDecisionSigner(IKeyProvider keyProvider) : IDecisionSigner
{
    public const string TokenType = "atlas-decision+jwt";

    private readonly JsonWebTokenHandler _handler = new();

    public Task<string> SignAsync(DecisionPayload payload, CancellationToken ct)
    {
        var securityKey = new ECDsaSecurityKey(keyProvider.GetSigningKey())
        {
            KeyId = keyProvider.ActiveKeyId,
        };

        var descriptor = new SecurityTokenDescriptor
        {
            TokenType = TokenType,
            SigningCredentials = new SigningCredentials(securityKey, SecurityAlgorithms.EcdsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["decision_id"] = payload.DecisionId.ToString(),
                ["tenant_id"] = payload.TenantId.ToString(),
                ["decision"] = ToWire(payload.Decision),
                ["policy_version"] = payload.PolicyVersion,
                ["request_digest"] = payload.RequestDigest,
                ["decided_at"] = payload.DecidedAt.ToUnixTimeSeconds(),
            },
        };

        return Task.FromResult(_handler.CreateToken(descriptor));
    }

    internal static string ToWire(Decision decision) => decision switch
    {
        Decision.Permit => "PERMIT",
        Decision.Deny => "DENY",
        Decision.Challenge => "CHALLENGE",
        _ => "DENY",
    };
}
