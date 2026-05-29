using System.Security.Cryptography;
using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Ports;
using Atlas.Pars.Infrastructure.Crypto;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Atlas.Pars.UnitTests;

public sealed class SigningTests
{
    private static DecisionPayload SamplePayload() => new()
    {
        DecisionId = Guid.NewGuid(),
        TenantId = Guid.NewGuid(),
        Decision = Decision.Permit,
        PolicyVersion = "test-v1",
        RequestDigest = "sha256:abc",
        DecidedAt = DateTimeOffset.UnixEpoch,
    };

    [Fact]
    public async Task Valid_es256_signature_roundtrips()
    {
        using var provider = new LocalEcdsaKeyProvider();
        var signer = new JwsDecisionSigner(provider);
        var verifier = new JwsDecisionVerifier(provider);

        var jws = await signer.SignAsync(SamplePayload(), CancellationToken.None);
        var result = await verifier.VerifyAsync(jws, CancellationToken.None);

        Assert.True(result.IsValid, result.Reason);
    }

    [Fact]
    public async Task Decision_jws_has_no_expiry_so_it_verifies_indefinitely()
    {
        using var provider = new LocalEcdsaKeyProvider();
        var signer = new JwsDecisionSigner(provider);

        var jws = await signer.SignAsync(SamplePayload(), CancellationToken.None);
        var token = new JsonWebTokenHandler().ReadJsonWebToken(jws);

        // Una decisión es un artefacto de auditoría: no debe caducar. Sin exp/iat/nbf,
        // cualquier verificador JOSE (jose, etc.) la valida offline para siempre.
        Assert.False(token.TryGetClaim("exp", out _));
        Assert.False(token.TryGetClaim("iat", out _));
        Assert.False(token.TryGetClaim("nbf", out _));
        Assert.Equal(DateTimeOffset.UnixEpoch.ToUnixTimeSeconds(), token.GetPayloadValue<long>("decided_at"));
    }

    [Fact]
    public async Task Rejects_alg_none()
    {
        using var provider = new LocalEcdsaKeyProvider();
        var verifier = new JwsDecisionVerifier(provider);

        // JWS forjado con alg=none (sin firma): header.payload. (tercer segmento vacío)
        var header = Base64Url("""{"alg":"none","typ":"atlas-decision+jwt"}""");
        var payload = Base64Url("""{"decision":"PERMIT"}""");
        var forged = $"{header}.{payload}.";

        var result = await verifier.VerifyAsync(forged, CancellationToken.None);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task Rejects_alg_hs256()
    {
        using var provider = new LocalEcdsaKeyProvider();
        var verifier = new JwsDecisionVerifier(provider);

        // JWS firmado con HMAC (alg=HS256) por un atacante con una clave simétrica.
        var hmacKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var handler = new JsonWebTokenHandler();
        var forged = handler.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = JwsDecisionSigner.TokenType,
            SigningCredentials = new SigningCredentials(hmacKey, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object> { ["decision"] = "PERMIT" },
        });

        var result = await verifier.VerifyAsync(forged, CancellationToken.None);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task Rejects_signature_from_different_key()
    {
        using var signingProvider = new LocalEcdsaKeyProvider();
        using var otherProvider = new LocalEcdsaKeyProvider();
        var signer = new JwsDecisionSigner(signingProvider);
        var verifier = new JwsDecisionVerifier(otherProvider);

        var jws = await signer.SignAsync(SamplePayload(), CancellationToken.None);
        var result = await verifier.VerifyAsync(jws, CancellationToken.None);

        Assert.False(result.IsValid);
    }

    private static string Base64Url(string s) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
