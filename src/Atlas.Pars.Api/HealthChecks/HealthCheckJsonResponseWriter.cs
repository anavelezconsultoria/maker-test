using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Atlas.Pars.Api.HealthChecks;

/// <summary>
/// Serializa el resultado de los health checks como JSON enriquecido (RUNBOOK §0), no como el
/// "Healthy" en plain text por defecto. Cada check publica su nombre, estado y data
/// (p. ej. <c>activeVersion</c> del policy-cache) para que el operador pueda diagnosticar sin SSH.
/// </summary>
public static class HealthCheckJsonResponseWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";

        var payload = new
        {
            status = report.Status.ToString(),
            totalDurationMs = (long)report.TotalDuration.TotalMilliseconds,
            checks = report.Entries
                .Select(kv => SerializeEntry(kv.Key, kv.Value))
                .ToArray(),
        };

        return context.Response.WriteAsync(JsonSerializer.Serialize(payload, JsonOptions));
    }

    private static Dictionary<string, object?> SerializeEntry(string name, HealthReportEntry entry)
    {
        var record = new Dictionary<string, object?>
        {
            ["name"] = name,
            ["status"] = entry.Status.ToString(),
            ["durationMs"] = (long)entry.Duration.TotalMilliseconds,
        };

        if (!string.IsNullOrWhiteSpace(entry.Description))
        {
            record["description"] = entry.Description;
        }

        if (entry.Data is { Count: > 0 })
        {
            foreach (var (key, value) in entry.Data)
            {
                record[key] = value;
            }
        }

        if (entry.Exception is not null)
        {
            record["error"] = entry.Exception.Message;
        }

        return record;
    }
}
