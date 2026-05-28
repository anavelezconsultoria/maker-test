# Backlog Priorizado — Atlas-PARS

Qué está hecho, qué queda, y por qué quedó fuera. Saber priorizar es parte de la evaluación.

> Estado a la fecha del commit. Este PoC prioriza decisiones argumentadas + infra + seguridad
> sobre cantidad de features, alineado con la rúbrica (Infra 20 + Seguridad 18 + Arq 15 = 53%).

---

## Hecho — Diseño

- [x] 6 ADRs Nygard con trade-offs y consecuencias reales (motor, firma, multi-tenant, bonus, modelo de consistencia, entornos)
- [x] C4 niveles 1-3 (Mermaid) en ARCHITECTURE.md + diagrama de flujo en README
- [x] Threat model STRIDE con 6 amenazas (incluye 1 no obvia: confused deputy cross-tenant)
- [x] Runbook operativo (rotar llaves, rollback, investigar DENY, emergency revoke, bundle no carga, throttling KMS)
- [x] Costos AWS estimados (PoC + producción + optimización del driver KMS)
- [x] Separación de entornos (ADR-0006: cuenta AWS por entorno, IaC parametrizado)
- [x] Branch protection + gates + conventional commits (CONTRIBUTING.md)
- [x] README con "qué SÍ / qué NO hago" explícito

## Hecho — Implementación (validada)

- [x] Núcleo .NET 8 hexagonal (Core/Infrastructure/Api), `POST /authorize` + `/authorize/explain` (bonus) + `/healthz` no trivial + `/.well-known/jwks.json`
- [x] Firma JWS ES256 (clave local dev) + verificador con lista blanca de alg (mitiga algorithm confusion)
- [x] Hash chain por tenant + idempotencia con request_digest (409 en conflicto)
- [x] Evaluador de referencia en C# + políticas Rego (6/6 tests en OPA), fail-closed
- [x] 26 pruebas (20 unit + 6 integración E2E con WebApplicationFactory), todas verdes, cobertura recolectada
- [x] Despliegue local de un comando (docker-compose + up.ps1/up.sh), validado
- [x] IaC AWS CDK (VPC, ECS Fargate+ALB, RDS, KMS ECC_NIST_P256, S3, Secrets Manager) synth-validado en dev/staging/prod, menor privilegio
- [x] Pipeline GH Actions (build+test+cov, CodeQL, Trivy fs+imagen, Checkov) + dependabot + release-please

---

## Pendiente — Profundizar adaptadores (la arquitectura ya los soporta vía puertos/perfiles)

| Item | Estado actual | Estimación |
|---|---|---|
| `OpaWasmAdapter` (cargar el bundle Rego en .NET vía OpaDotNet.Wasm) | Evaluador estático C# (espejo del Rego ya validado) | 2h |
| Adaptador Postgres (Npgsql/Dapper + DbUp + RLS + advisory lock) | Stores en memoria con hash chain equivalente | 2h |
| `JwsKmsSigner` (AWSSDK.KMS) | Clave local ECDSA (puerto IKeyProvider listo para swap) | 1.5h |
| OpenTelemetry export de trazas | Logs estructurados JSON | 1h |
| Tenant desde JWT (hoy header `X-Tenant-Id` en dev) | Header dev gated | 1h |
| pgTAP para RLS + índices | Requiere el adaptador Postgres primero | 0.5h |

> Nota: el `DependencyInjection` ya selecciona perfil por configuración
> (`Atlas:Persistence|PolicyEngine|Signing`). Cambiar de InMemory/Static/Local a
> Postgres/Opa/Kms es añadir el adaptador y la cadena de conexión, sin tocar el dominio.

---

## Fuera de alcance (decisiones conscientes — ver README §"Qué NO construyo")

| No hago | Por qué |
|---|---|
| Frontend | No se evalúa (enunciado explícito) |
| Mensajería (Kafka/SNS) | Flujo sync, no hay caso de uso |
| gRPC | REST cubre el caso; migration path documentado |
| Multi-region | Single-region en PoC; path en ADR |
| Deploy real | `cdk synth/diff` como evidencia; costo $0 |
| Bonus A/B/C | Solo D; una idea bien hecha > tres a medias |
| Cobertura 70% global | Solo donde importa (evaluador + firma) |

---

## Deuda técnica conocida (si esto fuera a producción)

1. **Optimización del costo KMS** (driver dominante, 72% del costo a escala) — session tokens o sub-CA. Ver COSTS.md.
2. **Multi-region keys** para resiliencia de firma ante outage regional de KMS.
3. **Particionamiento de `policy_decisions`** por tenant cuando el volumen lo justifique.
4. **Data residency** para tenants regulados (UE) — requiere schema/DB-per-tenant para esos casos.
5. **SDK de verificación** empaquetado para consumidores (hoy documentado, no empaquetado).
6. **pKYC / monitoreo continuo** de patrones de decisión anómalos por tenant.

---

## Si me quedara sin tiempo (orden de recorte)

Recortaría de abajo hacia arriba: primero el bonus (P4), luego industrialización avanzada (parte de
P3, dejando IaC mínima + un gate de seguridad), nunca el núcleo (P1) ni la seguridad básica (P2).
Un chatbot brillante sobre una API insegura pierde — el enunciado lo dice y lo comparto.
