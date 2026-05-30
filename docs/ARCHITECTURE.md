# Arquitectura — Atlas-PARS

Modelo C4 (Context, Container, Component). Diagramas en Mermaid (renderizan en GitHub).

> Decisiones que sustentan esta arquitectura: ver [ADR/](ADR/).

---

## C4 Nivel 1 — Contexto

Quién usa Atlas-PARS y con qué sistemas externos habla.

```mermaid
C4Context
    title Atlas-PARS — Contexto del sistema

    Person(squad_service, "Servicio de una Squad", "Cualquier microservicio que necesita autorizar una operación sensible")
    Person(policy_author, "Autor de Políticas", "Define políticas ABAC en Rego por tenant")
    Person(auditor, "Auditor / Compliance", "Investiga decisiones, verifica integridad del audit trail")

    System(atlas, "Atlas-PARS", "Servicio de autorización: evalúa políticas y firma decisiones PERMIT/DENY/CHALLENGE")

    System_Ext(kms, "AWS KMS", "Custodia de la clave privada de firma (ES256)")
    System_Ext(idp, "Identity Provider", "Emite JWT con tenant_id (Cognito u OIDC equivalente)")

    Rel(squad_service, atlas, "POST /authorize", "HTTPS + JWT")
    Rel(policy_author, atlas, "Publica bundles Rego", "CI/CD")
    Rel(auditor, atlas, "Consulta + verifica audit", "HTTPS")
    Rel(atlas, kms, "Sign / GetPublicKey", "AWS SDK")
    Rel(squad_service, idp, "Obtiene JWT", "OIDC")
```

---

## C4 Nivel 2 — Contenedores

```mermaid
C4Container
    title Atlas-PARS — Contenedores

    Person(squad_service, "Servicio de una Squad")

    System_Boundary(atlas, "Atlas-PARS") {
        Container(api, "Atlas.Pars.Api", ".NET 8 Minimal API", "Endpoints /authorize, /explain, /healthz, /jwks. Firma y orquesta.")
        Container(opa, "OPA WASM Runtime", "WebAssembly embebido", "Evalúa políticas Rego in-process")
        ContainerDb(pg, "PostgreSQL", "Aurora / RDS", "Audit append-only, inbox idempotencia, policy registry. RLS multi-tenant.")
        Container(bgsvc, "Policy Reloader", "BackgroundService", "Hot-reload de bundles cada 60s desde S3")
    }

    System_Ext(kms, "AWS KMS")
    System_Ext(s3, "S3", "Bundles Rego versionados")

    Rel(squad_service, api, "POST /authorize", "HTTPS + JWT")
    Rel(api, opa, "Evalúa", "in-process")
    Rel(api, pg, "Lee/escribe", "Npgsql + Dapper, SET LOCAL tenant_id")
    Rel(api, kms, "Sign", "AWS SDK")
    Rel(bgsvc, s3, "Descarga bundles", "AWS SDK")
    Rel(bgsvc, pg, "Lee policy_bundle_registry", "Dapper")
```

---

## C4 Nivel 3 — Componentes (dentro de Atlas.Pars.Api/Core)

Arquitectura hexagonal: el dominio depende de puertos (interfaces), no de adaptadores.

```mermaid
C4Component
    title Atlas.Pars — Componentes (hexagonal)

    Container_Boundary(api, "Atlas.Pars.Api") {
        Component(endpoint, "AuthorizeEndpoint", "Minimal API handler", "Valida DTO, extrae tenant_id del JWT, traza correlation_id")
        Component(mw, "TenantContextMiddleware", "Middleware", "SET LOCAL app.tenant_id por transacción")
    }

    Container_Boundary(core, "Atlas.Pars.Core") {
        Component(appsvc, "AuthorizationService", "Application Service", "Orquesta el caso de uso")
        Component(ports, "Puertos (interfaces)", "IPolicyEvaluator, IDecisionSigner, IDecisionRepository, IEventPublisher, IIdempotencyStore", "Contratos del dominio")
        Component(domain, "Decision, PolicyResult, Trace", "Domain models", "Tipos del dominio")
    }

    Container_Boundary(infra, "Atlas.Pars.Infrastructure") {
        Component(opaAdapter, "OpaWasmAdapter", "implements IPolicyEvaluator", "Evalúa Rego en WASM")
        Component(signer, "JwsKmsSigner", "implements IDecisionSigner", "Firma JWS ES256 vía KMS")
        Component(store, "DecisionStore", "implements IDecisionRepository", "Persiste decisión SÍNCRONA: append-only + hash chain")
        Component(publisher, "OutboxPublisher", "implements IEventPublisher", "Outbox REAL: publica evento a downstream (async, eventual)")
        Component(inbox, "InboxStore", "implements IIdempotencyStore", "Dedupe por tenant+idem-key + request_digest")
    }

    Rel(endpoint, mw, "pasa por")
    Rel(endpoint, appsvc, "invoca")
    Rel(appsvc, ports, "depende de")
    Rel(opaAdapter, ports, "implementa")
    Rel(signer, ports, "implementa")
    Rel(store, ports, "implementa")
    Rel(publisher, ports, "implementa")
    Rel(inbox, ports, "implementa")
```

> **Nota de naming**: `DecisionStore` (system of record, escritura **síncrona**) y `OutboxPublisher`
> (publicación a downstream, **eventual**) son dos componentes distintos. El audit NO es un outbox:
> es el registro primario. El outbox real solo aplica a la propagación a sistemas externos (SIEM,
> analytics). Ver [ADR-0005](ADR/0005-consistency-model.md).

---

## Flujo de una autorización (secuencia)

```mermaid
sequenceDiagram
    participant C as Servicio Squad
    participant A as AuthorizeEndpoint
    participant S as AuthorizationService
    participant I as InboxStore
    participant O as OpaWasmAdapter
    participant K as JwsKmsSigner
    participant DB as DecisionStore (Postgres, SÍNCRONO)
    participant E as OutboxPublisher (downstream, async)

    C->>A: POST /authorize (JWT + body)
    A->>A: valida DTO, extrae tenant_id del JWT, correlation_id
    A->>S: Authorize(request)
    S->>I: ¿(tenant_id, idem-key) visto?
    alt ya procesado, mismo request_digest
        I-->>S: decisión firmada cacheada
        S-->>C: 200 (misma decisión, idempotente)
    else key reusada con request distinto
        I-->>S: digest mismatch
        S-->>C: 409 Conflict
    else nuevo
        S->>O: Evaluate(input) → PERMIT|DENY|CHALLENGE + trace
        S->>K: Sign(contenido de decisión) → JWS ES256
        Note over S,DB: TRANSACCIÓN (commit antes de responder)
        S->>DB: BEGIN; SET LOCAL tenant_id; advisory_lock(tenant)
        S->>DB: read previous_hash; decision_hash = sha256(jws‖prev)
        S->>DB: INSERT decisión (append-only); COMMIT
        DB-->>S: committed (la decisión YA es auditable)
        S-->>C: 200 { decision, jws, policyVersion, decisionId }
        S--)E: publicar evento a downstream (async, eventual)
    end
```

**Nota de latencia y consistencia** (corregido — ver [ADR-0005](ADR/0005-consistency-model.md)):

- La persistencia de la decisión es **SÍNCRONA y transaccional**: hacemos `COMMIT` **antes** de devolver `200`. Una decisión nunca se devuelve sin estar durablemente registrada. No existen "autorizaciones fantasma".
- El **driver de latencia es KMS Sign** (~30–100 ms P99), NO el DB write (~3–8 ms). La firma se hace **fuera** del advisory lock (el JWS no depende del hash chain), por lo que el lock solo cubre el INSERT rápido y no serializa la firma lenta.
- Lo único **eventualmente consistente** es la publicación del evento a downstream (`OutboxPublisher` → SIEM/analytics): fire-and-forget, no crítico para la decisión.
- Budget P95 ≈ KMS (~80 ms) + OPA (~5 ms) + DB tx (~8 ms) + red (~10 ms) ≈ **~103 ms**, dentro de 150 ms.

---

## Vista de despliegue (AWS)

```mermaid
flowchart TB
    subgraph AWS["AWS us-east-1"]
        ALB[Application Load Balancer]
        subgraph ECS["ECS Fargate"]
            T1[Atlas.Pars.Api task 1]
            T2[Atlas.Pars.Api task N]
        end
        RDS[(RDS PostgreSQL<br/>RLS multi-tenant)]
        KMS[KMS CMK ES256]
        S3B[S3 policy bundles]
        SM[Secrets Manager]
        CW[CloudWatch + X-Ray]
    end
    Client[Servicio Squad] -->|HTTPS+JWT| ALB
    ALB --> T1 & T2
    T1 & T2 --> RDS
    T1 & T2 --> KMS
    T1 & T2 --> S3B
    T1 & T2 --> SM
    T1 & T2 --> CW
```

Detalle de costos: [COSTS.md](COSTS.md). IaC: [../infra/](../infra/).

La IaC se separa en **4 stacks por entorno** ordenados por lifecycle (ver [ADR-0007](ADR/0007-stack-split.md)):
`network` (VPC) → `data` (KMS + S3 PolicyBundles + RDS) → `observability` (log groups) → `app`
(ECR + ECS Fargate + ALB + IAM). El bundle de políticas se publica al bucket via `BucketDeployment`
de CDK y el runtime lo lee desde S3 (`Atlas:PolicyBundle:Source=S3`); cambio de política = subir
bundle, **no** redeploy de la app.

---

## Principios de diseño aplicados

- **Hexagonal / Ports & Adapters**: el dominio (`Core`) no conoce OPA, KMS ni Postgres. Cambiar de OPA a Cedar = nuevo adaptador, cero cambios en `AuthorizationService`.
- **Fail closed**: ante cualquier error (bundle no carga, evaluación falla, contexto tenant ausente) → DENY o error, nunca PERMIT.
- **Append-only audit**: las decisiones no se modifican ni borran. Hash chain por tenant da integridad verificable.
- **Defense in depth multi-tenant**: aislamiento en 3 capas — RLS en DB, tenant_id firmado en JWS, validación en aplicación.

> Fuera del alcance del PoC (rúbrica: "desplegable, no desplegado"): pruebas de carga formales
> (NBomber/k6) y capturas de `cdk diff` contra una cuenta real. La IaC se valida por `cdk synth` +
> Checkov en CI; el rendimiento se valida con los tests de integración y perfilado local.
