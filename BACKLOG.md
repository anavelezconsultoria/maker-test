# Backlog Priorizado — Atlas-PARS

Qué está hecho, qué queda, y por qué quedó fuera. Saber priorizar es parte de la evaluación.

> Estado a la fecha del commit. Este PoC prioriza decisiones argumentadas + infra + seguridad
> sobre cantidad de features, alineado con la rúbrica.

---

## Hecho — Diseño

- [x] 9 ADRs Nygard con trade-offs y consecuencias reales (motor, firma, multi-tenant, bonus, modelo de consistencia, entornos, split de stacks, observabilidad 3 pilares, secrets management)
- [x] C4 niveles 1-3 (Mermaid) en ARCHITECTURE.md + diagrama de flujo en README
- [x] Threat model STRIDE con 6 amenazas (incluye 1 no obvia: confused deputy cross-tenant)
- [x] Runbook operativo (rotar llaves, rollback, investigar DENY, emergency revoke, bundle no carga, throttling KMS)
- [x] Costos AWS estimados (PoC + producción + optimización del driver KMS)
- [x] Separación de entornos (ADR-0006: cuenta AWS por entorno, IaC parametrizado)
- [x] Branch protection + gates + conventional commits (CONTRIBUTING.md)
- [x] README con "qué SÍ / qué NO hago" explícito

## Hecho — Implementación (validada)

- [x] Núcleo .NET 8 hexagonal (Core/Infrastructure/Api), `POST /authorize` + `/authorize/explain` (bonus) + `/healthz` JSON enriquecido + `/.well-known/jwks.json` + `/metrics` Prometheus
- [x] Firma JWS ES256 (clave local dev) + verificador con whitelist explícito + `typ` check (algorithm confusion mitigado). La decisión NO trae `exp`/`iat`/`nbf` — artefacto de auditoría verificable offline indefinido por jose/cualquier verificador
- [x] Publish del evento downstream best-effort en el orquestador (try/catch + LogWarning): un outbox que falle NO rompe una decisión ya commiteada (respeta el límite de ADR-0005)
- [x] Hash chain por tenant + idempotencia con request_digest (409 en conflicto)
- [x] Motor OPA WASM real (bundle compilado del Rego, embebido) + evaluador C# de referencia + 5 tests de paridad; Rego 6/6 en OPA, fail-closed
- [x] Persistencia Postgres real: RLS `FORCE` + `NULLIF` fail-closed, append-only (REVOKE UPDATE/DELETE), advisory lock por tenant, índices tenant-leading; 5 tests con Testcontainers
- [x] Autenticación JWT bearer (tenant_id del claim firmado) + endpoint dev `/token`; token inválido -> 401
- [x] Guards de cripto (defense in depth): startup rechaza el fallback HS256 si `DevMode=false`; `Idempotency-Key` cap a 128 chars (anti DoS)
- [x] Observabilidad 3 pilares (ADR-0008): trazas OTel → Jaeger via OTLP; métricas Prometheus en `/metrics` con cardinalidad controlada (3 series por decision); logs JSON a stdout con `correlation_id` propagado en scope. Reconciliables por `trace_id`
- [x] Health checks NO triviales: cada check ejercita su dependencia (kms-sign hace una probe-Sign, policy-cache evalúa, postgres `SELECT 1`)
- [x] **Secrets management end-to-end** (ADR-0009): cero credenciales en el repo. Compose lee de `deploy/.env` (gitignored, fail-closed sin él); migración usa DbUp `WithVariable` (no hardcoded en el .sql); prod inyecta vía `ecs.Secret.fromSecretsManager` — mismo contrato de env vars dev/prod
- [x] 40 pruebas (27 unit + 8 integración E2E + 5 Postgres Testcontainers), todas verdes, cobertura ≥70% en la lógica que importa
- [x] Despliegue local de un comando (docker-compose; perfil `full` con Postgres + Jaeger), validado end-to-end
- [x] IaC AWS CDK separada en 4 stacks por lifecycle (Network/Data/Observability/App, ADR-0007): VPC, ECS Fargate+ALB, RDS, KMS ECC_NIST_P256, S3 PolicyBundles + BucketDeployment, Secrets Manager con `ecs.Secret.fromSecretsManager`. 12 templates (4 stacks × 3 stages) synth-validados; menor privilegio en grants
- [x] Distribución real del bundle de políticas: puerto `IPolicyBundleSource` con adaptadores `S3PolicyBundleSource` (prod, AWSSDK.S3) y `EmbeddedPolicyBundleSource` (dev/tests fallback). Cambio de policy = subir bundle, no redeploy de la app (ADR-0001 §"Estado de implementación")
- [x] Pipeline GH Actions compatible con repo privado (build+test+cov, Semgrep, Trivy fs+imagen vía CLI, Checkov) + release-please

---

## Pendiente (no crítico — la arquitectura ya lo soporta vía puertos/perfiles)

| Item | Estado actual | Estimación |
|---|---|---|
| `JwsKmsSigner` (AWSSDK.KMS) | Clave local ECDSA. El enunciado acepta "KMS-simulado"; el puerto `IKeyProvider` está listo para el swap | 1.5h |
| Test de carga NBomber | P95 estimado en ADR-0005 (~103 ms); falta validarlo empíricamente | 1h |
| pgTAP para RLS | Hoy el aislamiento RLS se valida vía 5 tests Testcontainers en C# (equivalente) | 0.5h |

> Nota: el `DependencyInjection` selecciona perfil por configuración
> (`Atlas:Persistence|PolicyEngine|Signing`). El núcleo corre con OPA WASM + Postgres + JWT reales;
> lo único simulado es la firma (clave local vs KMS), explícitamente permitido por el enunciado.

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
7. **Auth: HS256 dev → OIDC IdP en prod**. Hoy el `JwtBearer` está cableado HS256 con un fallback de dev claramente marcado. El startup tiene un guard que rechaza el fallback en modo no-dev (defense in depth, ver THREAT-MODEL T1), pero el camino productivo correcto es OIDC contra un IdP corporativo (Cognito JWKS, RS256/ES256) — symmetric keys en prod = key leak ≡ token forgery. Cambio localizado: `AddJwtBearer(options => options.Authority = ..., options.Audience = ...)` + retirar el path HS256. Estimación 2h.
8. **JWKS multi-key para rotación con grace**. El RUNBOOK §1 documenta rotación con 90 días de gracia, pero `LocalEcdsaKeyProvider` retorna 1 sola key. El puerto `IKeyProvider.GetVerificationKeys()` ya devuelve `IReadOnlyList` (preparado); un `KmsKeyProvider` futuro retorna `[activeKey, gracePeriodKey]`. Sin esto, una rotación invalida las decisiones históricas firmadas con la key anterior. Estimación 1.5h.

---

## Si me quedara sin tiempo (orden de recorte)

Recortaría de abajo hacia arriba: primero el bonus (P4), luego industrialización avanzada (parte de
P3, dejando IaC mínima + un gate de seguridad), nunca el núcleo (P1) ni la seguridad básica (P2).
Un chatbot brillante sobre una API insegura pierde — el enunciado lo dice y lo comparto.
