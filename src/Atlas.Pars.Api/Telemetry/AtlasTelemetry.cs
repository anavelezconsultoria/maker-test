using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Atlas.Pars.Api.Telemetry;

/// <summary>
/// Fuentes de telemetría de Atlas (OpenTelemetry). El ActivitySource emite trazas; el Meter,
/// métricas. Regla de cardinalidad: las métricas se etiquetan SOLO por tipo de decisión
/// (PERMIT/DENY/CHALLENGE, baja cardinalidad). El tenant_id va en el span de la traza, nunca
/// en una métrica (evita explosión de series por tenant).
/// </summary>
public static class AtlasTelemetry
{
    public const string ServiceName = "atlas-pars";

    public static readonly ActivitySource ActivitySource = new(ServiceName);

    private static readonly Meter Meter = new(ServiceName);

    public static readonly Counter<long> Decisions = Meter.CreateCounter<long>(
        name: "atlas.decisions",
        unit: "{decision}",
        description: "Número de decisiones de autorización, etiquetadas por tipo");

    public static readonly Histogram<double> AuthorizeDuration = Meter.CreateHistogram<double>(
        name: "atlas.authorize.duration",
        unit: "ms",
        description: "Latencia de POST /authorize, etiquetada por tipo de decisión");
}
