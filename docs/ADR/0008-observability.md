# ADR-0008 — Observabilidad: tres pilares con cardinalidad pensada y pull-based metrics

- **Estado**: Aceptada
- **Fecha**: 2026-05-29
- **Contexto**: La rúbrica pide "logs estructurados, métricas (OpenTelemetry), health check no trivial". El núcleo tenía trazas (Jaeger) y un health check simple. Faltaba decidir cómo cerrar métricas y logs sin caer en scope creep.

## Decisión

Cerrar los tres pilares en el núcleo .NET y dejar la agregación/visualización fuera del PoC, con el path productivo documentado:

| Pilar | Camino en el núcleo | Backend (PoC) | Backend (prod) |
|---|---|---|---|
| **Trazas** | OpenTelemetry SDK + `AddOtlpExporter` con `OTEL_EXPORTER_OTLP_ENDPOINT` | Jaeger all-in-one en `docker-compose.full.yml` (`http://jaeger:4317`) | AWS X-Ray o un OTel Collector que reenvía a Tempo/AppDynamics/Datadog |
| **Métricas** | OpenTelemetry SDK + `AddPrometheusExporter` (pull) + opcionalmente `AddOtlpExporter` (push) | Endpoint `/metrics` scrapeable con `curl` o un Prom local | Amazon Managed Prometheus (AMP) scrapea el ALB; o un OTel Collector empuja a la plataforma corporativa |
| **Logs** | `AddJsonConsole` con `IncludeScopes=true` + UTC + middleware que inicia un scope `correlation_id` por request | stdout del contenedor — `docker logs atlas-api` muestra JSON | CloudWatch Logs (driver `awslogs` del task ECS) o Loki si la org ya lo usa |

## Trade-offs explícitos

### Por qué Prometheus exporter (pull) en vez de OTLP-only push

- **Independencia del colector**: `/metrics` siempre está disponible (curl manual, kubelet/Prom autodiscovery, debugging en producción incidente). No queda huérfano si el OTel Collector cae.
- **Cardinalidad la controla el productor, no el colector**: las métricas custom (`atlas.decisions`, `atlas.authorize.duration`) están etiquetadas SOLO por `decision` (PERMIT/DENY/CHALLENGE — 3 series). El `tenant_id` va en spans (alta cardinalidad ok en trazas), NUNCA en métricas. Esto evita el clásico bug de "explosión de series por tenant" que es la causa #1 de costos de observabilidad fuera de control.
- **OTLP queda como camino adicional, no único**: si la plataforma de la org consume OTLP nativo, también está cableado (`AddOtlpExporter` condicional al endpoint). No es exclusivo.

### Por qué logs JSON a stdout y no un agregador embebido

- **El runtime de contenedores ya captura stdout** (Docker, containerd, ECS). Empaquetar un agregador (Fluentd/Vector) dentro de la app es responsabilidad del entorno, no del servicio.
- **`IncludeScopes=true` enriquece automáticamente** con `TraceId`, `SpanId`, `RequestPath`, `RequestId` que vienen del pipeline ASP.NET + OTel. Un middleware propio añade `correlation_id` por request. El operador hace `docker logs | jq '.Scopes[] | select(.correlation_id == "X")'` para reconstruir el camino.
- **No hay PII en los formatos de log estándar**: el body de la request NO se loguea íntegro. Solo `decision_id`, `tenant_id`, `policy_version`, `correlation_id`. Auditable sin filtrar PII del actor.

### Por qué NO Prometheus/Grafana/Loki en `docker-compose.full.yml`

- **La rúbrica pide "métricas (OpenTelemetry)", no "dashboard funcionando"**. Levantar Prom + Grafana + Loki en local agrega 3 contenedores, 2 datasources, dashboards a mantener — sin aporte real a la decisión arquitectónica que se está evaluando.
- **El demo de sustentación es más fuerte con `curl /metrics`** y mostrando los samples reales (`atlas_decisions_total{decision="PERMIT"} 1`) que con un dashboard prefabricado que no muestra criterio.
- **Path prod ya documentado**: AMP scrapea, CloudWatch Logs Insights consulta, X-Ray indexa trazas. No requiere stack auto-hospedado.

## Reglas operativas (RUNBOOK)

1. **Cardinalidad**: cualquier nueva métrica custom debe documentar sus tags y su cardinalidad estimada. Tag con tenant → BLOQUEADO. Tag con `action` (set chico) → OK.
2. **Logs**: las líneas que entran al evaluador o a la firma NO deben loguear el body de la request. Solo IDs y versiones.
3. **Correlación**: el cliente puede mandar `X-Correlation-Id`; si no, el middleware genera uno y lo devuelve en `response.headers`. Esto se propaga al span de OTel y al scope del logger.
4. **Alertas (a definir cuando exista el agregador)**: P95 de `atlas.authorize.duration` > 150ms 5min sostenidos; ratio DENY/total > 30% 10min sostenidos (señal de policy bug); `kms_sign` errors > 0.

## Alternativas consideradas

| Alternativa | Por qué descartada |
|---|---|
| **Solo OTLP push, sin Prometheus exporter** | Acopla la observabilidad al colector. Si el colector cae, no hay forma de scrape-ar en incidente. |
| **Levantar Grafana LGTM stack en docker-compose** | Scope creep. 3 contenedores extra + dashboards que mantener + no aporta a la decisión arquitectónica. |
| **Logs vía OTLP-logs (no JSON-stdout)** | Más moderno pero menos portable; el contenedor de Jaeger no recibe logs OTLP, y meter un Collector solo para logs locales es desproporcionado. |
| **Estructurar logs con Serilog en vez del JsonConsole built-in** | Serilog es más expresivo pero añade dependencia. El `Microsoft.Extensions.Logging.Console` JSON formatter cubre el PoC sin agregar paquetes. |

## Cómo verificamos esta decisión

- `curl http://localhost:8080/metrics` devuelve formato Prometheus con `atlas_decisions_total{decision=...}`, `atlas_authorize_duration_milliseconds_bucket{decision=...}`, métricas runtime de .NET y HTTP de ASP.NET.
- `docker logs atlas-api | jq` cada línea es JSON parseable con `Scopes[].correlation_id` propagado.
- Jaeger UI en `http://localhost:16686` muestra spans con `atlas-pars` como servicio y operaciones por endpoint.
- En la sustentación, lanzo un `/authorize` y muestro el counter incrementándose, el span en Jaeger y el log JSON con su `correlation_id` — los tres pilares se reconcilian por el mismo `trace_id` / `correlation_id`.

## Referencias

- [OpenTelemetry .NET — metrics SDK](https://opentelemetry.io/docs/languages/net/instrumentation/#metrics)
- [Prometheus exporter for OpenTelemetry .NET](https://www.nuget.org/packages/OpenTelemetry.Exporter.Prometheus.AspNetCore)
- [.NET 8 — JSON console logger](https://learn.microsoft.com/dotnet/core/extensions/console-log-formatter#json-formatter)
- [RUNBOOK §0](../RUNBOOK.md) — diagnóstico rápido vía `/healthz` enriquecido
- [BACKLOG.md](../../BACKLOG.md) — items conscientemente fuera de scope (auth OIDC, JWKS multi-key, dashboards)
