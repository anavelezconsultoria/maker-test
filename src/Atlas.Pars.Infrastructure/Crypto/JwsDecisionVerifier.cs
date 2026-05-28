using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Atlas.Pars.Infrastructure.Crypto;

/// <summary>
/// Verifica un JWS de decisión. Mitiga algorithm confusion (ADR-0002): SOLO acepta ES256;
/// cualquier otro alg (none, HS256) se rechaza. Valida también el typ y el kid contra el JWKS.
/// </summary>
public sealed class JwsDecisionVerifier(IKeyProvider keyProvider)
{
    private readonly JsonWebTokenHandler _handler = new();

    public async Task<VerificationResult> VerifyAsync(string jws, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(jws))
        {
            return VerificationResult.Invalid("jws vacío");
        }

        var keys = keyProvider
            .GetVerificationKeys()
            .Select(k => (SecurityKey)new ECDsaSecurityKey(k.PublicKey) { KeyId = k.KeyId })
            .ToList();

        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = false,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = keys,

            // Mitigación central de algorithm confusion: lista blanca con SOLO ES256.
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
        };

        var result = await _handler.ValidateTokenAsync(jws, parameters).ConfigureAwait(false);

        if (!result.IsValid)
        {
            return VerificationResult.Invalid(result.Exception?.Message ?? "firma inválida");
        }

        if (result.TokenType != JwsDecisionSigner.TokenType)
        {
            return VerificationResult.Invalid($"typ inesperado: {result.TokenType}");
        }

        return VerificationResult.Valid();
    }
}

public sealed record VerificationResult
{
    public required bool IsValid { get; init; }

    public string? Reason { get; init; }

    public static VerificationResult Valid() => new() { IsValid = true };

    public static VerificationResult Invalid(string reason) => new() { IsValid = false, Reason = reason };
}
