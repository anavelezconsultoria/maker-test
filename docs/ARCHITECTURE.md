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
        Container(api, "Atlas.Pars.Api", ".NET 8 Minimal API", "Endpoints /authorize, /explain, /healthz, /jwks, /metrics. Firma y orquesta.")
        Container(opa, "OPA WASM Runtime", "WebAssembly in-process", "Evalúa políticas Rego")
        ContainerDb(pg, "PostgreSQL", "RDS PostgreSQL 16", "Audit append-only, inbox idempotencia, FORCE RLS multi-tenant")
    }

    System_Ext(kms, "AWS KMS")
    System_Ext(s3, "S3 policy bundles", "Versioned, signed bundle distribuido por la IaC (BucketDeployment)")
    System_Ext(sm, "AWS Secrets Manager", "DB credentials + secrets de aplicación (ADR-0009)")
    System_Ext(otel, "OTel backend", "Trazas (Jaeger/X-Ray), métricas (Prometheus scrape de /metrics)")

    Rel(squad_service, api, "POST /authorize", "HTTPS + JWT")
    Rel(api, opa, "Evalúa", "in-process")
    Rel(api, pg, "Lee/escribe", "Npgsql + Dapper, SET LOCAL tenant_id")
    Rel(api, kms, "Sign / GetPublicKey", "AWS SDK")
    Rel(api, s3, "Lee bundle al startup", "AWSSDK.S3 (IPolicyBundleSource = S3)")
    Rel(api, sm, "Lee credenciales DB", "ECS inyecta como env var antes de arrancar")
    Rel(api, otel, "Exporta trazas (OTLP) + métricas (pull /metrics)", "OpenTelemetry")
```

> **Nota de scope honesta**: el hot-reload del bundle (background polling a S3) está en
> [BACKLOG.md](../BACKLOG.md) — el núcleo PoC lee el bundle al startup y lo mantiene en memoria
> hasta el próximo arranque. El seam de distribución (S3 → puerto → adapter) está implementado;
> la rotación in-process sin restart es la siguiente iteración. La tabla `policy_bundle_registry`
> que aparece en ADR-0001 también es diseño completo aspirante para multi-tenant + multi-version;
> el PoC asume "un bundle global por entorno".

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

## Vista de despliegue (AWS) — 4 stacks por entorno separados por lifecycle (ADR-0007)

```mermaid
flowchart TB
    Client[Servicio Squad] -->|HTTPS+JWT| ALB

    subgraph AWS["AWS us-east-1 (1 cuenta por entorno, ADR-0006)"]

        subgraph NetworkStack["atlas-pars-stage-network (VPC) — lifecycle bajo"]
            VPC[VPC + subnets pub/priv-egress + NAT]
        end

        subgraph DataStack["atlas-pars-stage-data — lifecycle bajo, blast radius alto"]
            KMS[KMS CMK ES256]
            S3B[S3 policy bundles<br/>versioned + BucketDeployment]
            RDS[(RDS PostgreSQL<br/>FORCE RLS multi-tenant)]
            SM[Secrets Manager<br/>RDS-generated]
        end

        subgraph ObsStack["atlas-pars-stage-observability — lifecycle medio"]
            CW[CloudWatch Log Group<br/>retention por entorno]
        end

        subgraph AppStack["atlas-pars-stage-app — lifecycle alto"]
            ALB[Application Load Balancer]
            subgraph ECS["ECS Fargate"]
                T1[Atlas.Pars.Api task 1]
                T2[Atlas.Pars.Api task N]
            end
            ECR[ECR repo]
        end
    end

    ALB --> T1 & T2
    T1 & T2 -->|menor privilegio: kms:Sign| KMS
    T1 & T2 -->|s3:GetObject sobre bucket| S3B
    T1 & T2 -->|conn string via ecs.Secret<br/>NO plaintext en task def| SM
    T1 & T2 -->|tenant_id en SET LOCAL| RDS
    T1 & T2 -->|stdout JSON| CW
    T1 & T2 -.->|OTLP gRPC| OTEL[OTel Collector<br/>fuera de scope PoC]

    classDef strong fill:#dde7ff,stroke:#3355aa;
    class DataStack strong;
```

Lectura: cualquier deploy de `AppStack` (ECS task definition + ALB) NO toca `DataStack` (RDS,
KMS, S3). El blast radius del ciclo de release queda contenido al `app`. Una credencial dev
comprometida solo ve recursos del entorno dev (cuenta separada, ADR-0006). Cero credenciales
viajan por el repo (ADR-0009): el bloque `secrets:` del task definition referencia el ARN del
secret de Secrets Manager, que ECS resuelve antes de arrancar el contenedor.

Detalle de costos: [COSTS.md](COSTS.md). IaC: [../infra/](../infra/).

---

## Observabilidad — 3 pilares reconciliables (ADR-0008)

```mermaid
flowchart LR
    APP[Atlas.Pars.Api<br/>contenedor]

    APP -->|"ActivitySource<br/>OpenTelemetry SDK"| TRACES[Trazas OTLP<br/>local: Jaeger<br/>prod: X-Ray / Tempo]
    APP -->|"Meter atlas-pars<br/>+ ASP.NET + Runtime"| METRICS["Métricas pull (Prometheus)<br/>/metrics endpoint<br/>cardinalidad: solo por decision"]
    APP -->|"AddJsonConsole<br/>+ scope correlation_id"| LOGS[Logs JSON a stdout<br/>local: docker logs<br/>prod: CloudWatch Logs]

    TRACES -.->|"trace_id"| RECONCILE((Reconciliación<br/>operador en incidente))
    METRICS -.->|"decision, RED-style"| RECONCILE
    LOGS -.->|"correlation_id + trace_id"| RECONCILE

    classDef pillar fill:#dde7ff,stroke:#3355aa;
    class TRACES,METRICS,LOGS pillar;
```

- **Trazas**: `ActivitySource("atlas-pars")` + auto-instrumentación ASP.NET/HttpClient → OTLP. El operador entra a Jaeger y busca por `correlation_id` (atributo del span).
- **Métricas**: `Meter("atlas-pars")` expone `atlas.decisions` (counter por `decision`) y `atlas.authorize.duration` (histograma por `decision`). Cardinalidad controlada en el productor: **el `tenant_id` va en spans, NUNCA en métricas** (evita explosión de series). `/metrics` siempre disponible (pull, no acoplado al colector).
- **Logs**: `AddJsonConsole(IncludeScopes=true)` + middleware que inicia un scope con `correlation_id` (del header `X-Correlation-Id` o generado). El runtime de contenedor captura stdout; en prod el driver `awslogs` envía a CloudWatch Logs. Cada línea trae `TraceId`, `SpanId`, `RequestPath`, `correlation_id` — reconciliable con los otros dos pilares.

Por qué no llevamos Grafana/Loki/Prometheus a `docker-compose.full.yml`: la rúbrica pide "métricas (OpenTelemetry)", no "dashboard funcionando". El demo es más fuerte con `curl /metrics` mostrando samples reales que con un dashboard prefabricado. Ver ADR-0008 §"Por qué NO Prometheus/Grafana/Loki en docker-compose".

---

## Secrets — cero credenciales en el repo (ADR-0009)

```mermaid
flowchart LR
    subgraph Local["Local (docker-compose)"]
        ENV[deploy/.env<br/>gitignored]
        EXAMPLE[deploy/.env.example<br/>template committed]
        COMPOSE["docker-compose.full.yml<br/>Password=${ATLAS_APP_PASSWORD:?msg}"]
        EXAMPLE -.->|up.ps1 copia si falta| ENV
        ENV -->|--env-file| COMPOSE
    end

    subgraph Prod["Producción (ECS)"]
        SM_PROD[AWS Secrets Manager<br/>RDS-generated secret]
        TASK[Task Definition<br/>'Secrets:' bloque con ValueFrom]
        SM_PROD -->|"ecs.Secret.fromSecretsManager"| TASK
    end

    COMPOSE -->|"Atlas__Db__AppRolePassword"| APPCODE[Atlas.Pars.Api<br/>lee env var igual en dev y prod]
    TASK -->|"Atlas__Db__AppRolePassword"| APPCODE

    classDef leaf fill:#fff,stroke:#666;
    class APPCODE leaf;
```

El código de la app lee `Atlas__Db__AppRolePassword` con el mismo nombre en dev y prod. La
migración pasa el password al `CREATE ROLE atlas_app` vía variable de DbUp (`$AtlasAppPassword$`)
en vez de hardcodearlo en el `.sql`. Sin `.env` el compose falla cerrado con mensaje claro
apuntando al `.env.example`. En prod la task definition referencia el ARN del secret —
`cdk synth` muestra el bloque `Secrets` con `ValueFrom`, cero plaintext en CloudFormation.

---

## Principios de diseño aplicados

- **Hexagonal / Ports & Adapters**: el dominio (`Core`) no conoce OPA, KMS ni Postgres. Cambiar de OPA a Cedar = nuevo adaptador, cero cambios en `AuthorizationService`.
- **Fail closed**: ante cualquier error (bundle no carga, evaluación falla, contexto tenant ausente) → DENY o error, nunca PERMIT.
- **Append-only audit**: las decisiones no se modifican ni borran. Hash chain por tenant da integridad verificable.
- **Defense in depth multi-tenant**: aislamiento en 3 capas — RLS en DB, tenant_id firmado en JWS, validación en aplicación.

> Fuera del alcance del PoC (rúbrica: "desplegable, no desplegado"): pruebas de carga formales
> (NBomber/k6) y capturas de `cdk diff` contra una cuenta real. La IaC se valida por `cdk synth` +
> Checkov en CI; el rendimiento se valida con los tests de integración y perfilado local.
