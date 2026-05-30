# Threat Model — Atlas-PARS (STRIDE)

Modelo de amenazas estilo STRIDE sobre el servicio de autorización. Cada amenaza incluye
vector, impacto y mitigación concreta (no genérica).

> Alcance: el núcleo de autorización (`POST /authorize`), la firma de decisiones, el audit
> trail y el aislamiento multi-tenant. Fuera de alcance: seguridad del IdP, seguridad física AWS.

---

## Activos a proteger

1. **La clave privada de firma** — si se compromete, un atacante fabrica decisiones PERMIT válidas.
2. **El audit trail** — debe ser íntegro e inmutable para investigación forense.
3. **El aislamiento entre tenants** — una squad no debe ver ni afectar a otra.
4. **La integridad de las políticas** — una política manipulada autoriza lo que no debe.

---

## Diagrama de confianza (trust boundaries)

```mermaid
flowchart LR
    subgraph Internet["Zona no confiable"]
        attacker[Atacante]
        client[Servicio Squad]
    end
    subgraph Edge["Trust boundary: Edge"]
        alb[ALB + WAF]
    end
    subgraph App["Trust boundary: App"]
        api[Atlas API]
    end
    subgraph Data["Trust boundary: Data"]
        pg[(PostgreSQL RLS)]
        kms[KMS]
    end
    client -->|JWT| alb --> api
    attacker -.ataca.-> alb
    api --> pg
    api --> kms
```

---

## Amenazas STRIDE

### T1 — Spoofing: suplantación de tenant (forjar `tenant_id`)

- **Categoría**: Spoofing
- **Vector**: un caller con JWT válido para Tenant A modifica el body o un header para pedir autorización como Tenant B, intentando acceder a políticas/recursos de otro tenant.
- **Impacto**: acceso cross-tenant, escalación horizontal. Alto.
- **Mitigación**:
  - El `tenant_id` se extrae **exclusivamente del JWT firmado por el IdP**, nunca del body ni de la URL.
  - El JWT se valida (firma, issuer, audience, expiración) antes de procesar.
  - RLS en PostgreSQL fuerza aislamiento aunque la app tuviera un bug (defense in depth).
- **Test**: `MultiTenantIsolationTests` + validación de JWT en `TenantContextMiddleware`.

### T2 — Tampering: manipulación del orden/contenido de políticas

- **Categoría**: Tampering
- **Vector**: un atacante con acceso de escritura a S3 o a la tabla `policy_bundle_registry` sustituye un bundle por uno que cuela un `PERMIT` indebido, o reordena reglas para que un allow preceda a un deny.
- **Impacto**: autorización indebida sistemática. Crítico.
- **Mitigación**:
  - `policy_version = sha256(bundle)`. La app valida el hash al cargar; un bundle alterado no coincide con la versión registrada.
  - Solo el rol `bundle_publisher` puede insertar en la registry; el rol de la app solo lee.
  - El pipeline firma el bundle al publicar; transición a `active` pasa por stored procedure auditada.
  - **(Endurecimiento futuro)**: hash Merkle del policy-set firmado al deploy, verificado al cargar.
- **Test**: `BundleLoadFailureTests` (hash mismatch → no carga, fail closed).

### T3 — Repudiation: negar que una decisión fue emitida

- **Categoría**: Repudiation
- **Vector**: un tenant afirma "Atlas nunca autorizó esa transferencia" para evadir responsabilidad, o un insider borra una decisión del audit.
- **Impacto**: pérdida de trazabilidad legal, disputa irresoluble. Alto.
- **Mitigación**:
  - Cada decisión se firma con JWS ES256; la clave privada nunca sale de KMS → no-repudio criptográfico.
  - Audit trail **append-only**: `REVOKE UPDATE, DELETE` al rol de aplicación.
  - **Hash chain por tenant**: borrar o alterar una decisión rompe la cadena → detectable.
  - CloudTrail registra cada uso de KMS `Sign` (quién, cuándo, qué key).
- **Test**: `HashChainPerTenantTests` + `HashChainConcurrencyTests`.

### T4 — Information Disclosure: fuga del audit o de claves

- **Categoría**: Information Disclosure
- **Vector**: (a) una query mal escrita filtra decisiones de otro tenant; (b) la clave privada se expone en logs o memoria.
- **Impacto**: violación de confidencialidad cross-tenant; compromiso total si fuga la clave. Crítico.
- **Mitigación**:
  - (a) RLS fail-closed: sin `SET LOCAL app.tenant_id`, las queries devuelven 0 filas. pgbouncer `transaction` mode + `DISCARD ALL` evita state leak entre requests.
  - (b) La clave privada nunca está en el proceso: KMS la custodia, solo se invoca `Sign`. Logs nunca registran payloads de firma ni material de clave.
  - Secrets vía Secrets Manager + IAM role, nunca en código ni env vars planas.
- **Test**: `MissingTenantContextFailsClosed` + revisión de logging (no secrets).

### T5 — Denial of Service: agotar KMS o la DB

- **Categoría**: Denial of Service
- **Vector**: un atacante (o un tenant ruidoso) satura `/authorize`, agotando la quota de KMS `Sign` (300/sec) o los locks de hash chain, degradando a todos los tenants.
- **Impacto**: indisponibilidad del servicio de autorización. Alto.
- **Mitigación**:
  - Rate limiting per-tenant en el ALB/API (token bucket por `tenant_id`).
  - Idempotencia: requests repetidos no re-firman ni re-evalúan (inbox dedupe).
  - Circuit breaker hacia KMS: bajo throttling, responde `503 Retry-After`, no encola indefinidamente.
  - `statement_timeout` per-rol + advisory locks por tenant (no globales) evitan que un tenant bloquee a otros.
  - Métricas P95 etiquetadas por tenant detectan al ruidoso.
- **Test**: `tests/load/` con NBomber simulando un tenant agresivo.

### T6 (la no obvia) — Elevation of Privilege: confused deputy entre tenants vía decisión firmada reutilizada

- **Categoría**: Elevation of Privilege / Spoofing
- **Vector**: Atlas firma una decisión PERMIT para Tenant A. Un atacante captura ese JWS (válido, firmado por Atlas) y lo presenta al verificador de un servicio de Tenant B, que confía en "cualquier decisión firmada por Atlas". El servicio de B trata la decisión de A como propia → autorización cruzada con una firma legítima.
- **Impacto**: escalación cross-tenant usando material **criptográficamente válido**. La firma no basta; sin binding al tenant, es un confused deputy. Crítico y sutil.
- **Mitigación**:
  - El `tenant_id` va **dentro del payload firmado** del JWS, no solo en metadata.
  - El verificador (lado consumidor) valida `jws.payload.tenant_id == su_propio_tenant_id` antes de confiar.
  - El payload incluye `request_digest = sha256(canonical_request)`: la decisión está atada a la request específica, no es reutilizable para otra operación.
  - Documentado en el SDK de verificación que entregamos a los consumidores (ver RUNBOOK).
- **Test**: `tests/interop/` — una decisión de Tenant A presentada con `tenant_id=B` es rechazada por el verificador.

---

## Cobertura OWASP Top 10 (donde aplica)

| OWASP 2021 | Aplica | Mitigación en Atlas |
|---|---|---|
| A01 Broken Access Control | Sí (es el core) | RLS + tenant_id firmado + fail-closed |
| A02 Cryptographic Failures | Sí | JWS ES256, KMS, no rolled-your-own, alg hardcoded |
| A03 Injection | Sí | Queries parametrizadas (Dapper), inputs validados, schema-qualified |
| A04 Insecure Design | Sí | Threat model (este doc), ADRs, fail-closed by design |
| A05 Security Misconfiguration | Sí | IaC escaneada (Checkov), **cero secretos en el repo** (ADR-0009: Secrets Manager prod + .env local gitignored), least privilege IAM, guard de startup contra fallback HS256 en no-dev |
| A06 Vulnerable Components | Sí | SCA (Trivy) en pipeline |
| A07 Auth Failures | Parcial | JWT validado; la emisión es responsabilidad del IdP (fuera de alcance) |
| A08 Software/Data Integrity | Sí | Hash de bundles, hash chain de decisiones, image scan |
| A09 Logging/Monitoring Failures | Sí | Logs estructurados, OTEL, CloudTrail KMS |
| A10 SSRF | No directo | Atlas no hace requests salientes a URLs controladas por el usuario |

---

## Principio de menor privilegio (IaC)

- Rol `atlas_app` en Postgres: `SELECT, INSERT` en tablas de audit; **sin** `UPDATE/DELETE`, **sin** `BYPASSRLS`. Password generado por RDS y rotado vía Secrets Manager (ADR-0009).
- IAM role de la task ECS: solo `kms:Sign` + `kms:GetPublicKey` sobre la CMK específica, `s3:GetObject` sobre el bucket de bundles, `secretsmanager:GetSecretValue` sobre el secret específico. Nada de `*`.
- Verificado por Checkov en el job `iac-scan` de [`.github/workflows/ci.yml`](../.github/workflows/ci.yml)
  sobre el output de `cdk synth`. Las capturas de findings resueltos se generan en la corrida de CI
  contra una cuenta real; en este PoC el gate es la ejecución de Checkov en el pipeline.

## Manejo de secretos (ADR-0009)

- **Cero credenciales en el repo**: el `docker-compose.full.yml` interpola `${VAR:?msg}` desde `deploy/.env` (gitignored). Sin `.env`, compose falla con mensaje claro — no hay arranque con default inseguro.
- **Migración parametrizada**: el `CREATE ROLE atlas_app` usa `$AtlasAppPassword$` (variable de DbUp), no un literal en el `.sql` embebido en la DLL.
- **Path prod**: AppStack inyecta el password desde Secrets Manager vía `ecs.Secret.fromSecretsManager(props.db.secret!, 'password')`. El task definition CloudFormation muestra `ValueFrom: <ARN>:password::`, cero plaintext.
- **Defense in depth**: en `DevMode=false`, la app rechaza el fallback HS256 hardcoded (`atlas-dev-only-...`) y se niega a arrancar. Un deploy a prod sin Secrets Manager configurado falla rápido, no deja la app validando tokens con una key pública del código.
- **Verificación**: `git grep -lE "dev-only-change-me|atlas_app_dev_pwd"` retorna solo el `.env.example` (template documentado).
