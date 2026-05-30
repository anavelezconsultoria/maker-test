# Atlas-PARS — Política de Acceso a Recursos Sensibles

> Servicio de autorización multi-tenant que evalúa políticas declarativas y devuelve
> `PERMIT | DENY | CHALLENGE` con **trazabilidad criptográfica** de cada decisión.
>
> Prueba técnica "Atlas Forge" — Especialista Técnico. Núcleo industrializable (PoC), no monolito completo.

---

## TL;DR

```bash
# Levantar todo localmente con un solo comando (Windows)
./up.ps1            # perfil InMemory  |  ./up.ps1 -Full  para Postgres real
# o en Linux/Mac
make up             # make up-full para Postgres + Jaeger

# Secrets: el perfil Full lee de deploy/.env (gitignored). El comando lo crea desde
# deploy/.env.example si no existe. En prod la IaC inyecta los mismos env vars desde
# AWS Secrets Manager (ADR-0009). Ningún secreto vive en el repo.

# Opción dev (DevMode): el tenant va por header X-Tenant-Id
curl -X POST http://localhost:8080/authorize \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: 11111111-1111-1111-1111-111111111111" \
  -d '{"actor":{"id":"u1","attributes":{"country":"CO"}},"resource":{"type":"transfer","id":"t1"},"action":"transfer","context":{"amountCop":1000000,"localHour":14}}'

# Opción JWT (path de producción): mintea un token de dev y úsalo como Bearer
TOKEN=$(curl -s -X POST http://localhost:8080/token -H "Content-Type: application/json" \
  -d '{"tenantId":"11111111-1111-1111-1111-111111111111"}' | jq -r .token)
curl -X POST http://localhost:8080/authorize -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" -d '{ ...mismo body... }'
```

Respuesta: una decisión firmada (JWS) verificable offline con la clave pública de `GET /.well-known/jwks.json`
(ver el verificador cross-language en [tests/interop/verify.mjs](tests/interop/verify.mjs)).

---

## Qué SÍ construyo (alcance del PoC)

- **API REST** con `POST /authorize`, `POST /authorize/explain` (bonus), `GET /healthz`, `GET /.well-known/jwks.json`.
- **Motor de políticas declarativas** OPA (Rego) embebido vía WASM — evaluación in-process. Ver [ADR-0001](docs/ADR/0001-policy-engine.md).
- **Firma criptográfica** de cada decisión con JWS ES256 + AWS KMS (simulado en local). Ver [ADR-0002](docs/ADR/0002-decision-signing.md).
- **Audit trail append-only** en PostgreSQL con hash chain por tenant. Inmutable y verificable.
- **Multi-tenant** con Row Level Security + aislamiento criptográfico. Ver [ADR-0003](docs/ADR/0003-multi-tenant.md).
- **Autenticación** JWT bearer: el `tenant_id` se deriva del claim firmado; token inválido → 401 (header dev gated por `DevMode`). Ver THREAT-MODEL T1.
- **IaC real** (AWS CDK) — desplegable, no desplegado. Costo $0 en PoC.
- **CI/CD declarativo** con gates de seguridad shift-left (SAST, SCA, image scan, IaC scan).
- **Observabilidad**: logs estructurados + OpenTelemetry (trazas + métricas → Jaeger), health check no trivial.

## Qué NO construyo (y por qué)

> La rúbrica premia "saber decir no a lo innecesario". Estas son decisiones conscientes, no omisiones.

| No hago | Por qué |
|---|---|
| **Frontend / UI** | El enunciado dice explícito que no se evalúa. Costo de oportunidad cero. |
| **Mensajería (Kafka/SNS/SQS)** | El flujo es sync request/response. Añadir un broker sería complejidad sin caso de uso. |
| **gRPC** | REST + OpenAPI cubre el caso y el evaluador lo prueba sin setup de `.proto`. Migration path documentado. |
| **Multi-region** | Single region (`us-east-1`) en PoC. ADR documenta el path a multi-region. |
| **Deploy real a la nube** | `cdk synth` + `cdk diff` como evidencia. El enunciado pide "desplegable, no desplegado". Costo $0. |
| **Cobertura 70% global** | Solo en la lógica de evaluación + firma (donde importa). El plumbing trivial no se persigue. Documentado abajo. |
| **Cedar como motor** | Evaluado seriamente (42-80× más rápido, AWS-native). Descartado para este PoC por el bonus `/explain`. Ver ADR-0001. |
| **Bonus A/B/C** | Solo el bonus D (`/authorize/explain`). Una idea bien hecha > tres a medias. |

---

## Arquitectura (resumen)

Arquitectura hexagonal. El flujo de una autorización, con la frontera de consistencia explícita
(fuerte hasta el commit; eventual solo para downstream):

```mermaid
flowchart TD
    C[Servicio Squad] -->|POST /authorize, JWT| EP[AuthorizeEndpoint]
    EP -->|tenant_id del JWT, correlation_id| AS[AuthorizationService]

    AS --> IDEM{Inbox: idem-key visto?}
    IDEM -->|igual digest| CACHE[Devolver decision cacheada]
    IDEM -->|digest distinto| C409[409 Conflict]
    IDEM -->|nuevo| OPA[OPA WASM: evaluar politica]

    OPA --> KMS[JwsKmsSigner: firmar JWS ES256<br/>FUERA del lock]

    subgraph TX["Transaccion - consistencia FUERTE - commit antes de responder"]
        KMS --> LOCK[advisory_lock por tenant]
        LOCK --> CHAIN[hash chain: sha256 jws + prev]
        CHAIN --> INS[INSERT append-only en policy_decisions]
        INS --> COMMIT[(COMMIT - la decision YA es auditable)]
    end

    COMMIT --> RESP[200: decision, jws, policyVersion, decisionId]
    COMMIT -.->|async, consistencia EVENTUAL| EVT[OutboxPublisher -> SIEM / analytics]

    KMS -.firma con.-> KMSAWS[(AWS KMS<br/>clave privada ES256)]
    INS -.RLS multi-tenant.-> PG[(PostgreSQL<br/>append-only + RLS)]

    classDef strong fill:#dde7ff,stroke:#3355aa;
    classDef eventual fill:#f0f0f0,stroke:#999,stroke-dasharray: 4 3;
    class TX,COMMIT strong;
    class EVT eventual;
```

Lectura del diagrama:

- Todo lo dentro de la transacción (firma ya hecha, lock por tenant, hash chain, INSERT, COMMIT) es
  **fuertemente consistente**: la respuesta `200` solo sale despues del COMMIT. No hay autorizaciones fantasma.
- La firma KMS ocurre **fuera** del lock para no serializar la llamada lenta a KMS por tenant.
- Lo único **eventualmente consistente** es la publicación a downstream (línea punteada): no crítico para la decisión.

Diagrama C4 completo (niveles 1-3), secuencia y vista de despliegue en [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
Modelo de consistencia completo en [ADR-0005](docs/ADR/0005-consistency-model.md).

---

## Stack y decisiones

| Componente | Elección | ADR |
|---|---|---|
| Lenguaje | C# / .NET 8, Minimal API | — (obligatorio por enunciado) |
| Cloud | AWS (`us-east-1`) | [ADR-0003](docs/ADR/0003-multi-tenant.md) discute infra |
| IaC | AWS CDK v2 (TypeScript), 4 stacks por entorno (Network/Data/Observability/App) | [ADR-0007](docs/ADR/0007-stack-split.md) |
| Motor de políticas | OPA (Rego) via WASM, bundle distribuido desde S3 (con fallback embedded en dev/tests) | [ADR-0001](docs/ADR/0001-policy-engine.md) |
| Firma | JWS ES256 + AWS KMS | [ADR-0002](docs/ADR/0002-decision-signing.md) |
| Persistencia audit | PostgreSQL append-only + hash chain | [ADR-0003](docs/ADR/0003-multi-tenant.md) |
| Multi-tenant | Shared schema + RLS + tenant_id firmado | [ADR-0003](docs/ADR/0003-multi-tenant.md) |
| Consistencia | Decisión+audit fuerte (síncrono); downstream eventual | [ADR-0005](docs/ADR/0005-consistency-model.md) |
| Runtime local | docker-compose | — |

---

## Estructura del repositorio

```text
atlas-pars/
├── src/
│   ├── Atlas.Pars.Api/             # Minimal API (endpoints, middleware, DI)
│   ├── Atlas.Pars.Core/            # Dominio + application services + puertos (interfaces)
│   └── Atlas.Pars.Infrastructure/  # Adaptadores: OPA, KMS, Postgres
├── tests/
│   ├── Atlas.Pars.UnitTests/       # Evaluación + firma + hash chain + paridad OPA (cobertura ≥70%)
│   ├── Atlas.Pars.IntegrationTests/# E2E con WebApplicationFactory (authorize, JWT, JWKS, 409)
│   ├── Atlas.Pars.PostgresTests/   # Testcontainers: RLS, hash chain, append-only, fail-closed
│   └── interop/                    # Verificación JWS cross-language (Node + jose)
├── policies/                       # Políticas Rego + tests (opa test)
├── infra/                          # AWS CDK (TypeScript)
├── deploy/                         # docker-compose.yml + docker-compose.full.yml (Postgres + Jaeger)
├── .github/workflows/              # CI/CD as code (ci.yml, release.yml)
├── pipelines/                      # README → los workflows viven en .github/workflows
├── docs/
│   ├── ARCHITECTURE.md             # C4
│   ├── ADR/                        # Architecture Decision Records (7)
│   ├── THREAT-MODEL.md             # STRIDE
│   ├── RUNBOOK.md                  # Operación: rotar llaves, rollback, investigar DENY
│   └── COSTS.md                    # Estimación de costos AWS
├── CONTRIBUTING.md                 # Branch protection, gates, conventional commits
├── AI-JOURNAL.md                   # Uso profesional de IA en esta prueba
├── BACKLOG.md                      # Lo que quedó fuera, priorizado
└── README.md
```

---

**38 pruebas** en 3 proyectos: unitarias, integración E2E (WebApplicationFactory) y Postgres real (Testcontainers). Cobertura ≥ 70% **en la lógica que importa**, no en el plumbing:

- **Alta cobertura** (≥90%): evaluador, `JwsDecisionSigner`/`Verifier`, digester, hash chain, `AuthorizationService`.
- **No perseguimos cobertura**: DTOs, mappers triviales, configuración de DI. Verificarlos es testear el compilador.
- **Tests de comportamiento, no de implementación**: aislamiento multi-tenant real con RLS (Testcontainers), algorithm-confusion (rechazo de `alg=none`/HS256), paridad OPA vs evaluador de referencia, concurrencia del hash chain.

---

## Seguridad

- **Firma**: JWS ES256, clave en KMS, nunca rolled-your-own. Mitigación explícita de algorithm confusion.
- **Multi-tenant**: RLS fail-closed, aislamiento criptográfico, hash chain por tenant.
- **Secrets**: ninguno hardcoded. KMS + `dotnet user-secrets` local. `.gitignore` cubre llaves/PEM/.env.
- **Threat model STRIDE**: ver [docs/THREAT-MODEL.md](docs/THREAT-MODEL.md).
- **Pipeline**: SAST (Semgrep), SCA (Trivy), image scan (Trivy), IaC scan (Checkov).

---

## Documentación

- [Arquitectura C4](docs/ARCHITECTURE.md)
- [ADRs](docs/ADR/) — 7 decisiones con trade-offs y consecuencias reales (motor, firma, multi-tenant, bonus explain, modelo de consistencia, entornos, split de stacks por lifecycle)
- [CONTRIBUTING](CONTRIBUTING.md) — branch protection, gates de calidad, conventional commits
- [Threat Model STRIDE](docs/THREAT-MODEL.md)
- [Runbook operativo](docs/RUNBOOK.md)
- [Costos AWS estimados](docs/COSTS.md)
- [Cookbook de políticas (Rego)](docs/POLICIES.md)
- [AI-JOURNAL](AI-JOURNAL.md) — cómo usé IA en esta prueba
- [Backlog priorizado](BACKLOG.md) — lo que haría a continuación

---

## Estado de implementación

Ver [BACKLOG.md](BACKLOG.md) para el detalle de qué está hecho y qué queda. Este repo prioriza
**decisiones argumentadas + infra real + seguridad** sobre cantidad de features, alineado con la rúbrica.
