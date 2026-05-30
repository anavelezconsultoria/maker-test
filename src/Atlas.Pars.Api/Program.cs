using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Atlas.Pars.Api.Dtos;
using Atlas.Pars.Api.HealthChecks;
using Atlas.Pars.Api.Telemetry;
using Atlas.Pars.Core;
using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Exceptions;
using Atlas.Pars.Infrastructure;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Atlas.Pars.Infrastructure.Crypto;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// Logs estructurados (JSON) para observabilidad.
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();

builder.Services.AddAtlasPars(builder.Configuration);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
// Health checks no triviales (RUNBOOK §0): kms-sign ejercita la firma, policy-cache valida que el
// bundle activo esté cargado, y postgres prueba el data source cuando ese perfil está activo.
var healthChecks = builder.Services.AddHealthChecks()
    .AddCheck<SigningReadinessCheck>("kms-sign", tags: ["ready"])
    .AddCheck<PolicyEvaluatorHealthCheck>("policy-cache", tags: ["ready"]);

if (string.Equals(builder.Configuration["Atlas:Persistence"], "Postgres", StringComparison.OrdinalIgnoreCase))
{
    healthChecks.AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"]);
}

// Observabilidad: OpenTelemetry (trazas + métricas). El exportador OTLP se activa solo si hay
// endpoint configurado (OTEL_EXPORTER_OTLP_ENDPOINT), para no generar ruido de conexión en local.
var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(AtlasTelemetry.ServiceName))
    .WithTracing(t =>
    {
        t.AddSource(AtlasTelemetry.ServiceName)
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation();
        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            t.AddOtlpExporter();
        }
    })
    .WithMetrics(m =>
    {
        m.AddMeter(AtlasTelemetry.ServiceName)
            .AddAspNetCoreInstrumentation()
            .AddRuntimeInstrumentation()
            // Scrape pull-based (ADR-0008): expone /metrics en formato Prometheus, siempre disponible
            // sin acoplarse a un colector. El OTLP push queda como camino opcional para una collector real.
            .AddPrometheusExporter();
        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            m.AddOtlpExporter();
        }
    });

// Logs estructurados como JSON a stdout (ADR-0008). Docker captura stdout; en producción la
// agregación es responsabilidad del entorno (CloudWatch Logs / Loki), no de la app. IncludeScopes
// hace que el correlation_id y demás contexto aparezcan en cada línea de log de la request.
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.IncludeScopes = true;
    o.UseUtcTimestamp = true;
    o.JsonWriterOptions = new System.Text.Json.JsonWriterOptions { Indented = false };
});

// Autenticación JWT. El tenant_id se deriva del token validado (THREAT-MODEL T1). En dev se admite
// una clave simétrica (HS256) y un endpoint /token para emitir tokens de prueba; en producción se
// apunta a un IdP (OIDC authority + claves asimétricas) — solo cambia la configuración del esquema.
var auth = builder.Configuration.GetSection("Atlas:Auth");
// Fallback bien marcado como dev-only. Si esta string sobrevive a producción, el HS256 queda con
// una key pública → cualquiera con el código del repo puede forjar tokens. El guard de startup
// abajo refuerza esto: en modo NO-dev, rechazamos el fallback (defense in depth).
const string DevSigningKeyFallback = "atlas-dev-only-signing-key-change-me-in-prod-0001";
var devSigningKey = auth["DevSigningKey"] ?? DevSigningKeyFallback;
var devMode = builder.Configuration.GetValue<bool>("Atlas:Auth:DevMode");

if (!devMode && string.Equals(devSigningKey, DevSigningKeyFallback, StringComparison.Ordinal))
{
    throw new InvalidOperationException(
        "Atlas:Auth:DevSigningKey no puede ser el fallback de dev en modo producción. " +
        "Configurar una clave fuerte desde Secrets Manager o cambiar a OIDC authority " +
        "(ver THREAT-MODEL T1 y BACKLOG: 'auth path: HS256 -> OIDC IdP').");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = auth["Issuer"],
            ValidateAudience = true,
            ValidAudience = auth["Audience"],
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(devSigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();

// Migraciones al startup (solo perfil Postgres). Falla cerrado: si no migra, no arranca.
Atlas.Pars.Infrastructure.DependencyInjection.MigrateIfPostgres(app.Configuration);

// Correlación de logs: cada request entra con un correlation_id (header X-Correlation-Id si viene,
// si no se genera) que se propaga vía logger scope a cada línea del request. Permite reconstruir
// el camino completo de una decisión sospechosa en los logs (RUNBOOK §3).
app.Use(async (ctx, next) =>
{
    var correlationId = ctx.Request.Headers.TryGetValue("X-Correlation-Id", out var hdr) && !string.IsNullOrWhiteSpace(hdr)
        ? hdr.ToString()
        : Guid.NewGuid().ToString();

    ctx.Items["correlation_id"] = correlationId;
    ctx.Response.Headers["X-Correlation-Id"] = correlationId;

    var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Atlas.Pars.Request");
    using (logger.BeginScope(new Dictionary<string, object> { ["correlation_id"] = correlationId }))
    {
        await next();
    }
});

app.UseAuthentication();
app.UseAuthorization();

app.UseSwagger();
app.UseSwaggerUI();

// POST /authorize — decisión de autorización (PERMIT/DENY/CHALLENGE = 200; errores mapeados).
app.MapPost("/authorize", async (
    AuthorizeRequestDto dto,
    HttpContext http,
    IConfiguration config,
    AuthorizationService service,
    CancellationToken ct) =>
{
    if (!TryResolveTenant(http, config, out var tenantId))
    {
        return Results.Problem(statusCode: 401, title: "tenant no resuelto",
            detail: "falta el tenant autenticado (JWT claim tenant_id o, en dev, header X-Tenant-Id)");
    }

    var request = MapRequest(dto, tenantId, http);

    using var activity = AtlasTelemetry.ActivitySource.StartActivity("authorize");
    activity?.SetTag("atlas.tenant_id", tenantId.ToString());
    activity?.SetTag("atlas.correlation_id", request.CorrelationId.ToString());
    var sw = Stopwatch.StartNew();

    try
    {
        var decision = await service.AuthorizeAsync(request, ct);
        sw.Stop();

        var code = decision.Decision.ToCode();
        activity?.SetTag("atlas.decision", code);
        AtlasTelemetry.Decisions.Add(1, new KeyValuePair<string, object?>("decision", code));
        AtlasTelemetry.AuthorizeDuration.Record(
            sw.Elapsed.TotalMilliseconds,
            new KeyValuePair<string, object?>("decision", code));

        return Results.Ok(ToResponse(decision));
    }
    catch (IdempotencyConflictException)
    {
        activity?.SetStatus(ActivityStatusCode.Error, "idempotency conflict");
        return Results.Problem(statusCode: 409, title: "idempotency conflict",
            detail: "la Idempotency-Key fue reusada con un request distinto");
    }
});

// POST /authorize/explain — bonus (ADR-0004): devuelve el trace de evaluación.
app.MapPost("/authorize/explain", async (
    AuthorizeRequestDto dto,
    HttpContext http,
    IConfiguration config,
    AuthorizationService service,
    CancellationToken ct) =>
{
    if (!TryResolveTenant(http, config, out var tenantId))
    {
        return Results.Problem(statusCode: 401, title: "tenant no resuelto");
    }

    var request = MapRequest(dto, tenantId, http);

    try
    {
        var decision = await service.AuthorizeAsync(request, ct);
        return Results.Ok(new
        {
            decision = ToWire(decision.Decision),
            decisionId = decision.DecisionId,
            policyVersion = decision.PolicyVersion,
            explanation = new
            {
                matchedRules = decision.MatchedRules.Select(r => new
                {
                    rule = r.Rule,
                    message = r.Message,
                    decisiveInputs = r.DecisiveInputs,
                }),
            },
            jws = decision.Jws,
        });
    }
    catch (IdempotencyConflictException)
    {
        return Results.Problem(statusCode: 409, title: "idempotency conflict");
    }
});

// GET /.well-known/jwks.json — claves públicas para verificación offline (ADR-0002).
app.MapGet("/.well-known/jwks.json", (IKeyProvider keyProvider) =>
{
    var keys = keyProvider.GetVerificationKeys().Select(entry =>
    {
        var p = entry.PublicKey.ExportParameters(includePrivateParameters: false);
        return new
        {
            kty = "EC",
            crv = "P-256",
            use = "sig",
            alg = "ES256",
            kid = entry.KeyId,
            x = Base64Url(p.Q.X!),
            y = Base64Url(p.Q.Y!),
        };
    });

    return Results.Ok(new { keys });
});

app.MapHealthChecks("/healthz", new HealthCheckOptions
{
    ResponseWriter = HealthCheckJsonResponseWriter.WriteAsync,
});

// Métricas en formato Prometheus (ADR-0008): pull-based, sin acoplarse a un colector específico.
// El operador o un Prometheus server scrapea este endpoint; en local se puede curl-ear directamente.
app.MapPrometheusScrapingEndpoint();

// Endpoint de desarrollo para emitir tokens de prueba. Solo se mapea si Atlas:Auth:DevMode = true.
if (app.Configuration.GetValue<bool>("Atlas:Auth:DevMode"))
{
    app.MapPost("/token", (TokenRequestDto req, IConfiguration config) =>
        Results.Ok(new { token = MintDevToken(req.TenantId, config) }));
}

app.Run();

static bool TryResolveTenant(HttpContext http, IConfiguration config, out Guid tenantId)
{
    tenantId = Guid.Empty;

    // 1. JWT validado: el tenant_id sale del claim firmado (THREAT-MODEL T1).
    if (http.User.Identity?.IsAuthenticated == true)
    {
        return Guid.TryParse(http.User.FindFirst("tenant_id")?.Value, out tenantId);
    }

    // 2. Llegó un Bearer pero no autenticó -> token inválido/expirado -> rechazar (no caer al header).
    if (http.Request.Headers.ContainsKey("Authorization"))
    {
        return false;
    }

    // 3. Solo en DevMode: fallback al header X-Tenant-Id (para curl/demo sin IdP). En prod = false.
    if (config.GetValue<bool>("Atlas:Auth:DevMode"))
    {
        return Guid.TryParse(http.Request.Headers["X-Tenant-Id"].FirstOrDefault(), out tenantId);
    }

    return false;
}

static string MintDevToken(string tenantId, IConfiguration config)
{
    var auth = config.GetSection("Atlas:Auth");
    var key = auth["DevSigningKey"] ?? "atlas-dev-only-signing-key-change-me-in-prod-0001";
    var descriptor = new SecurityTokenDescriptor
    {
        Issuer = auth["Issuer"],
        Audience = auth["Audience"],
        Expires = DateTime.UtcNow.AddHours(1),
        SigningCredentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            SecurityAlgorithms.HmacSha256),
        Claims = new Dictionary<string, object> { ["tenant_id"] = tenantId },
    };
    return new JsonWebTokenHandler().CreateToken(descriptor);
}

static AuthorizationRequest MapRequest(AuthorizeRequestDto dto, Guid tenantId, HttpContext http)
{
    const int MaxIdempotencyKeyLength = 128; // RFC-style: caps DoS por keys gigantes; el inbox indexa este valor.
    var rawIdempotencyKey = http.Request.Headers["Idempotency-Key"].FirstOrDefault();
    if (rawIdempotencyKey is not null && rawIdempotencyKey.Length > MaxIdempotencyKeyLength)
    {
        throw new BadHttpRequestException(
            $"Idempotency-Key supera el máximo de {MaxIdempotencyKeyLength} caracteres.");
    }
    var idempotencyKey = rawIdempotencyKey ?? Guid.NewGuid().ToString();
    var correlationId = Guid.TryParse(
        http.Request.Headers["X-Correlation-Id"].FirstOrDefault(), out var cid)
        ? cid
        : Guid.NewGuid();

    return new AuthorizationRequest
    {
        TenantId = tenantId,
        IdempotencyKey = idempotencyKey,
        CorrelationId = correlationId,
        Action = dto.Action,
        Actor = new Actor
        {
            Id = dto.Actor.Id,
            Roles = dto.Actor.Roles,
            Attributes = dto.Actor.Attributes,
        },
        Resource = new Atlas.Pars.Core.Domain.Resource
        {
            Type = dto.Resource.Type,
            Id = dto.Resource.Id,
            Attributes = dto.Resource.Attributes,
        },
        Context = dto.Context,
    };
}

static AuthorizeResponseDto ToResponse(SignedDecision d) => new()
{
    Decision = ToWire(d.Decision),
    DecisionId = d.DecisionId.ToString(),
    PolicyVersion = d.PolicyVersion,
    Jws = d.Jws,
    DecidedAt = d.DecidedAt.ToString("O"),
    Challenge = d.Challenge is null ? null : new ChallengeDto
    {
        Id = d.Challenge.Id,
        Type = d.Challenge.Type,
        Reason = d.Challenge.Reason,
    },
};

static string ToWire(Decision decision) => decision.ToCode();

static string Base64Url(byte[] bytes) =>
    Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

// Necesario para WebApplicationFactory en tests de integración.
public partial class Program;
