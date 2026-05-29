using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Atlas.Pars.Infrastructure.Crypto;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Xunit;

namespace Atlas.Pars.IntegrationTests;

public sealed class AuthorizeEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private const string TenantA = "11111111-1111-1111-1111-111111111111";
    private const string TenantB = "22222222-2222-2222-2222-222222222222";

    private static object PermitBody() => new
    {
        actor = new { id = "u1", attributes = new { country = "CO" } },
        resource = new { type = "transfer", id = "t1" },
        action = "transfer",
        context = new { amountCop = 1_000_000, localHour = 14 },
    };

    private HttpClient Client() => factory.CreateClient();

    [Fact]
    public async Task Authorize_returns_signed_permit_and_jws_is_verifiable()
    {
        var client = Client();
        var req = new HttpRequestMessage(HttpMethod.Post, "/authorize")
        {
            Content = JsonContent.Create(PermitBody()),
        };
        req.Headers.Add("X-Tenant-Id", TenantA);

        var response = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("PERMIT", body.GetProperty("decision").GetString());

        var jws = body.GetProperty("jws").GetString()!;

        // El JWS se verifica offline con la clave pública del propio servicio.
        var keyProvider = factory.Services.GetRequiredService<IKeyProvider>();
        var verifier = new JwsDecisionVerifier(keyProvider);
        var verification = await verifier.VerifyAsync(jws, CancellationToken.None);
        Assert.True(verification.IsValid, verification.Reason);

        // El tenant_id va dentro del payload firmado (mitiga confused deputy, T6).
        var token = new JsonWebTokenHandler().ReadJsonWebToken(jws);
        Assert.Equal(TenantA, token.GetClaim("tenant_id").Value);
    }

    [Fact]
    public async Task Missing_tenant_returns_401()
    {
        var client = Client();
        var response = await client.PostAsJsonAsync("/authorize", PermitBody());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Same_idempotency_key_different_body_returns_409()
    {
        var client = Client();

        var first = new HttpRequestMessage(HttpMethod.Post, "/authorize")
        {
            Content = JsonContent.Create(PermitBody()),
        };
        first.Headers.Add("X-Tenant-Id", TenantA);
        first.Headers.Add("Idempotency-Key", "shared-key-1");
        var firstResp = await client.SendAsync(first);
        Assert.Equal(HttpStatusCode.OK, firstResp.StatusCode);

        var second = new HttpRequestMessage(HttpMethod.Post, "/authorize")
        {
            Content = JsonContent.Create(new
            {
                actor = new { id = "u1", attributes = new { country = "CO" } },
                resource = new { type = "transfer", id = "t1" },
                action = "transfer",
                context = new { amountCop = 9_999_999, localHour = 14 },
            }),
        };
        second.Headers.Add("X-Tenant-Id", TenantA);
        second.Headers.Add("Idempotency-Key", "shared-key-1");
        var secondResp = await client.SendAsync(second);

        Assert.Equal(HttpStatusCode.Conflict, secondResp.StatusCode);
    }

    [Fact]
    public async Task Two_tenants_get_decisions_bound_to_their_own_tenant_id()
    {
        var client = Client();
        var handler = new JsonWebTokenHandler();

        var jwsA = await PostAndGetJws(client, TenantA);
        var jwsB = await PostAndGetJws(client, TenantB);

        Assert.Equal(TenantA, handler.ReadJsonWebToken(jwsA).GetClaim("tenant_id").Value);
        Assert.Equal(TenantB, handler.ReadJsonWebToken(jwsB).GetClaim("tenant_id").Value);
        Assert.NotEqual(jwsA, jwsB);
    }

    [Fact]
    public async Task Jwks_exposes_key_matching_the_jws_kid()
    {
        var client = Client();

        var jws = await PostAndGetJws(client, TenantA);
        var kid = new JsonWebTokenHandler().ReadJsonWebToken(jws).Kid;

        var jwks = await client.GetFromJsonAsync<JsonElement>("/.well-known/jwks.json");
        var keys = jwks.GetProperty("keys").EnumerateArray()
            .Select(k => k.GetProperty("kid").GetString())
            .ToList();

        Assert.Contains(kid, keys);
    }

    [Fact]
    public async Task Healthz_is_healthy()
    {
        var client = Client();
        var response = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Valid_jwt_authorizes_with_tenant_from_claim()
    {
        var client = Client();

        // Emite un token de dev para Tenant A vía el endpoint /token.
        var tokenResp = await client.PostAsJsonAsync("/token", new { tenantId = TenantA });
        Assert.Equal(HttpStatusCode.OK, tokenResp.StatusCode);
        var token = (await tokenResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;

        // Usa el token (sin header X-Tenant-Id): el tenant sale del claim firmado.
        var req = new HttpRequestMessage(HttpMethod.Post, "/authorize") { Content = JsonContent.Create(PermitBody()) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var jws = (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jws").GetString()!;
        Assert.Equal(TenantA, new JsonWebTokenHandler().ReadJsonWebToken(jws).GetClaim("tenant_id").Value);
    }

    [Fact]
    public async Task Invalid_jwt_is_rejected_with_401()
    {
        var client = Client();
        var req = new HttpRequestMessage(HttpMethod.Post, "/authorize") { Content = JsonContent.Create(PermitBody()) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not.a.valid.token");

        var resp = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    private static async Task<string> PostAndGetJws(HttpClient client, string tenant)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/authorize")
        {
            Content = JsonContent.Create(PermitBody()),
        };
        req.Headers.Add("X-Tenant-Id", tenant);
        var resp = await client.SendAsync(req);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("jws").GetString()!;
    }
}
