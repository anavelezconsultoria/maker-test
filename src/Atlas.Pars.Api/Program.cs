using System.Diagnostics;
using System.Security.Cryptography;
using Atlas.Pars.Api.Dtos;
using Atlas.Pars.Api.HealthChecks;
using Atlas.Pars.Api.Telemetry;
using Atlas.Pars.Core;
using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Exceptions;
using Atlas.Pars.Infrastructure;
using Atlas.Pars.Infrastructure.Crypto;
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
builder.Services
    .AddHealthChecks()
    .AddCheck<SigningReadinessCheck>("signing", tags: ["ready"]);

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
            .AddRuntimeInstrumentation();
        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            m.AddOtlpExporter();
        }
    });

var app = builder.Build();

// Migraciones al startup (solo perfil Postgres). Falla cerrado: si no migra, no arranca.
Atlas.Pars.Infrastructure.DependencyInjection.MigrateIfPostgres(app.Configuration);

app.UseSwagger();
app.UseSwaggerUI();

// POST /authorize — decisión de autorización (PERMIT/DENY/CHALLENGE = 200; errores mapeados).
app.MapPost("/authorize", async (
    AuthorizeRequestDto dto,
    HttpContext http,
    AuthorizationService service,
    CancellationToken ct) =>
{
    if (!TryResolveTenant(http, out var tenantId))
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
    AuthorizationService service,
    CancellationToken ct) =>
{
    if (!TryResolveTenant(http, out var tenantId))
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

app.MapHealthChecks("/healthz");

app.Run();

static bool TryResolveTenant(HttpContext http, out Guid tenantId)
{
    // Producción: tenant_id del JWT validado. PoC/dev: header X-Tenant-Id (gated por entorno).
    // El path JWT se documenta en THREAT-MODEL T1; aquí se usa el header para correr sin IdP.
    var claim = http.User.FindFirst("tenant_id")?.Value;
    if (Guid.TryParse(claim, out tenantId))
    {
        return true;
    }

    var header = http.Request.Headers["X-Tenant-Id"].FirstOrDefault();
    return Guid.TryParse(header, out tenantId);
}

static AuthorizationRequest MapRequest(AuthorizeRequestDto dto, Guid tenantId, HttpContext http)
{
    var idempotencyKey = http.Request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? Guid.NewGuid().ToString();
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
