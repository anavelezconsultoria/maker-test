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

    // Una decisión es un artefacto de auditoría: atestigua "en decided_at la decisión fue X".
    // No caduca como hecho. Suprimimos exp/iat/nbf (que JsonWebTokenHandler añade por defecto con
    // vida de ~1h) para que cualquier verificador JOSE estándar la valide indefinidamente offline.
    private readonly JsonWebTokenHandler _handler = new() { SetDefaultTimesOnTokenCreation = false };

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
                ["decision"] = payload.Decision.ToCode(),
                ["policy_version"] = payload.PolicyVersion,
                ["request_digest"] = payload.RequestDigest,
                ["decided_at"] = payload.DecidedAt.ToUnixTimeSeconds(),
            },
        };

        return Task.FromResult(_handler.CreateToken(descriptor));
    }
}
