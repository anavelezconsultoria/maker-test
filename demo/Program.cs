// Atlas-PARS — demo standalone para el pitch (cross-platform, .NET 8).
// Recorre los 9 pasos del guion del video con pausas Enter entre cada uno.
//
// Prerequisitos:
//   1. ./up.ps1 -Full   o   make up-full   (con compose arriba)
//   2. Docker corriendo (para psql al container atlas-postgres)
//   3. Node + npm (para el cross-language verify; el script auto-instala jose si falta)
//
// Uso:
//   dotnet run --project demo

using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

const string ApiBase = "http://localhost:8080";
const string TenantA = "11111111-1111-1111-1111-111111111111";
const string TenantB = "22222222-2222-2222-2222-222222222222";

string repoRoot = FindRepoRoot();
using var http = new HttpClient { BaseAddress = new Uri(ApiBase), Timeout = TimeSpan.FromSeconds(30) };

string? jwsPermit = null;

try
{
    await Section1_Healthz();
    await Section2_Permit();
    await Section3_Deny();
    await Section4_Challenge();
    await Section5_Explain();
    Section6_NodeVerify();
    await Section7_Metrics();
    Section8_AuditTrail();
    await Section9_MultiTenant();
    Done();
}
catch (HttpRequestException ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"\nNo se pudo conectar a {ApiBase}. ¿Ya corriste ./up.ps1 -Full?");
    Console.WriteLine($"Detalle: {ex.Message}");
    Console.ResetColor();
    Environment.Exit(1);
}

// -----------------------------------------------------------------------------
// Secciones
// -----------------------------------------------------------------------------

async Task Section1_Healthz()
{
    Section("1. /healthz — no es 200 trivial, cada check ejercita su dependencia");
    Pause();
    var json = await http.GetStringAsync("/healthz");
    PrettyJson(json);
}

async Task Section2_Permit()
{
    Section("2. Caso PERMIT (CO + monto bajo + dia)");
    Pause("Esperamos PERMIT con JWS firmado. Mira los claims del payload: no trae exp.");
    var body = """
        {"actor":{"id":"u1","attributes":{"country":"CO"}},
         "resource":{"type":"transfer","id":"t1"},
         "action":"transfer",
         "context":{"amountCop":1000000,"localHour":14}}
        """;
    var resp = await Authorize(body, TenantA);
    jwsPermit = resp.GetProperty("jws").GetString();
    PrintDecision(resp);
}

async Task Section3_Deny()
{
    Section("3. Caso DENY — el ejemplo del enunciado (VE + 6M COP + 3am)");
    Pause("Foreign + night + high value -> DENY");
    var body = """
        {"actor":{"id":"u-ve","attributes":{"country":"VE"}},
         "resource":{"type":"transfer","id":"t2"},
         "action":"transfer",
         "context":{"amountCop":6000000,"localHour":3}}
        """;
    PrintDecision(await Authorize(body, TenantA));
}

async Task Section4_Challenge()
{
    Section("4. Caso CHALLENGE (CO + monto alto + madrugada -> step-up MFA)");
    Pause();
    var body = """
        {"actor":{"id":"u-co","attributes":{"country":"CO"}},
         "resource":{"type":"transfer","id":"t3"},
         "action":"transfer",
         "context":{"amountCop":9000000,"localHour":3}}
        """;
    PrintDecision(await Authorize(body, TenantA));
}

async Task Section5_Explain()
{
    Section("5. /authorize/explain — bonus D con matchedRules + decisiveInputs");
    Pause("Mismo input del CHALLENGE, esta vez con trace de las reglas");
    var body = """
        {"actor":{"id":"u-co","attributes":{"country":"CO"}},
         "resource":{"type":"transfer","id":"t3"},
         "action":"transfer",
         "context":{"amountCop":9000000,"localHour":3}}
        """;
    var req = new HttpRequestMessage(HttpMethod.Post, "/authorize/explain")
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
    req.Headers.Add("X-Tenant-Id", TenantA);
    var resp = await http.SendAsync(req);
    var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
    Console.WriteLine($"  decision: {json.RootElement.GetProperty("decision").GetString()}");
    Console.WriteLine();
    Console.WriteLine("  explanation:");
    PrettyJson(json.RootElement.GetProperty("explanation").GetRawText(), indent: "    ");
}

void Section6_NodeVerify()
{
    Section("6. Verificacion cross-language — Node + jose (auditor offline)");
    Pause("Asi es como un auditor verifica la decision dentro de 5 anos");

    var interopDir = Path.Combine(repoRoot, "tests", "interop");
    if (!Directory.Exists(Path.Combine(interopDir, "node_modules")))
    {
        Console.WriteLine("  (instalando jose una vez...)");
        Run("npm", "install --no-audit --no-fund", interopDir, quiet: true);
    }
    var output = Run("node", $"verify.mjs \"{jwsPermit}\"", interopDir);
    Console.WriteLine(output);
}

async Task Section7_Metrics()
{
    Section("7. /metrics — Prometheus, cardinalidad controlada (3 series por decision)");
    Pause("atlas_decisions_total taggeado SOLO por decision. tenant_id va en spans.");
    var raw = await http.GetStringAsync("/metrics");
    var lines = raw.Split('\n')
        .Where(l => l.StartsWith("atlas_decisions_total", StringComparison.Ordinal))
        .Take(6);
    foreach (var l in lines)
    {
        Console.WriteLine($"  {l}");
    }
}

void Section8_AuditTrail()
{
    Section("8. Audit append-only + hash chain + RLS (Postgres real)");

    Pause("Hash chain: cada decision_hash referencia el previous_decision_hash");
    var sql = $@"SELECT decision, substr(decision_hash,1,16) AS hash16, substr(previous_decision_hash,1,16) AS prev16 FROM policy_decisions WHERE tenant_id = '{TenantA}'::uuid ORDER BY decided_at DESC LIMIT 5;";
    Console.WriteLine(Run("docker", $"exec atlas-postgres psql -U atlas_owner -d atlas -c \"{sql}\""));

    Pause("El rol atlas_app NO tiene UPDATE -> permission denied (append-only enforced)");
    var update = $"SET app.tenant_id = '{TenantA}'; UPDATE policy_decisions SET decision = 'DENY' WHERE tenant_id = '{TenantA}'::uuid;";
    Console.WriteLine(Run("docker", $"exec atlas-postgres psql -U atlas_app -d atlas -c \"{update}\""));

    Pause("Sin SET app.tenant_id -> RLS bloquea con NULLIF fail-closed (0 filas)");
    Console.WriteLine(Run("docker", "exec atlas-postgres psql -U atlas_app -d atlas -c \"SELECT COUNT(*) FROM policy_decisions;\""));
}

async Task Section9_MultiTenant()
{
    Section("9. Aislamiento multi-tenant criptografico (tenant_id en payload firmado)");
    Pause("Mismo body, dos tenants -> JWS distintos, mitiga confused deputy T6");
    var body = """
        {"actor":{"id":"u1","attributes":{"country":"CO"}},
         "resource":{"type":"transfer","id":"t-mt"},
         "action":"transfer",
         "context":{"amountCop":1000,"localHour":12}}
        """;
    var a = (await Authorize(body, TenantA)).GetProperty("jws").GetString()!;
    var b = (await Authorize(body, TenantB)).GetProperty("jws").GetString()!;
    Console.WriteLine($"  JWS distintos: {a != b}");
    Console.WriteLine($"  tenant A JWS: {a[..40]}...");
    Console.WriteLine($"  tenant B JWS: {b[..40]}...");
}

void Done()
{
    Section("Done.");
    Console.WriteLine();
    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine("  Jaeger:    http://localhost:16686 (servicio 'atlas-pars')");
    Console.WriteLine("  Swagger:   http://localhost:8080/swagger");
    Console.WriteLine("  JWKS:      http://localhost:8080/.well-known/jwks.json");
    Console.ResetColor();
    Console.WriteLine();
    Console.WriteLine("  Detener: docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.full.yml down -v");
}

// -----------------------------------------------------------------------------
// Helpers
// -----------------------------------------------------------------------------

async Task<JsonElement> Authorize(string body, string tenant)
{
    var req = new HttpRequestMessage(HttpMethod.Post, "/authorize")
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
    req.Headers.Add("X-Tenant-Id", tenant);
    var resp = await http.SendAsync(req);
    resp.EnsureSuccessStatusCode();
    return JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement.Clone();
}

void PrintDecision(JsonElement resp)
{
    Console.WriteLine($"  decision:      {resp.GetProperty("decision").GetString()}");
    Console.WriteLine($"  decisionId:    {resp.GetProperty("decisionId").GetString()}");
    Console.WriteLine($"  policyVersion: {resp.GetProperty("policyVersion").GetString()}");
    var jws = resp.GetProperty("jws").GetString()!;
    Console.WriteLine($"  jws:           {jws[..60]}... ({jws.Length} chars)");
    if (resp.TryGetProperty("challenge", out var ch) && ch.ValueKind != JsonValueKind.Null)
    {
        Console.WriteLine($"  challenge:     {ch}");
    }
}

void PrettyJson(string json, string indent = "  ")
{
    using var doc = JsonDocument.Parse(json);
    using var ms = new MemoryStream();
    using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
    {
        doc.WriteTo(writer);
    }
    var pretty = Encoding.UTF8.GetString(ms.ToArray());
    foreach (var line in pretty.Split('\n'))
    {
        Console.WriteLine(indent + line.TrimEnd());
    }
}

string Run(string cmd, string args, string? cwd = null, bool quiet = false)
{
    var psi = new ProcessStartInfo(cmd, args)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
        WorkingDirectory = cwd ?? Environment.CurrentDirectory,
    };
    using var p = Process.Start(psi)
        ?? throw new InvalidOperationException($"No se pudo iniciar {cmd}");
    var stdout = p.StandardOutput.ReadToEnd();
    var stderr = p.StandardError.ReadToEnd();
    p.WaitForExit();
    var combined = stdout + (string.IsNullOrWhiteSpace(stderr) ? "" : "\n" + stderr);
    return quiet ? "" : combined.TrimEnd();
}

void Section(string title)
{
    Console.WriteLine();
    Console.ForegroundColor = ConsoleColor.Cyan;
    Console.WriteLine("==========================================================");
    Console.WriteLine($" {title}");
    Console.WriteLine("==========================================================");
    Console.ResetColor();
}

void Pause(string? msg = null)
{
    if (!string.IsNullOrEmpty(msg))
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"\n>>> {msg}");
        Console.ResetColor();
    }
    Console.ForegroundColor = ConsoleColor.DarkGray;
    Console.Write("    (Enter para continuar) ");
    Console.ResetColor();
    Console.ReadLine();
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(Environment.CurrentDirectory);
    while (dir != null)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, "tests", "interop")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    throw new InvalidOperationException("No se pudo localizar la raiz del repo (busque 'tests/interop'). Corra desde la raiz del repo.");
}
