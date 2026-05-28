# Backlog Priorizado — Atlas-PARS

Qué está hecho, qué queda, y por qué quedó fuera. Saber priorizar es parte de la evaluación.

> Estado a la fecha del commit. Este PoC prioriza decisiones argumentadas + infra + seguridad
> sobre cantidad de features, alineado con la rúbrica (Infra 20 + Seguridad 18 + Arq 15 = 53%).

---

## Hecho

- [x] 6 ADRs Nygard con trade-offs y consecuencias reales (motor, firma, multi-tenant, bonus, modelo de consistencia, entornos)
- [x] C4 niveles 1-3 (Mermaid) en ARCHITECTURE.md + diagrama de flujo en README
- [x] Threat model STRIDE con 6 amenazas (incluye 1 no obvia: confused deputy cross-tenant)
- [x] Runbook operativo (rotar llaves, rollback, investigar DENY, emergency revoke, bundle no carga, throttling KMS)
- [x] Costos AWS estimados (PoC + producción + optimización del driver KMS)
- [x] Separación de entornos (ADR-0006: cuenta AWS por entorno, IaC parametrizado)
- [x] Branch protection + gates + conventional commits (CONTRIBUTING.md)
- [x] Estructura completa del repo + config base (.gitignore, .editorconfig, .gitattributes, Directory.Build.props)
- [x] README con "qué SÍ / qué NO hago" explícito

---

## Prioridad 1 — Núcleo funcional (sin esto no hay PoC)

| Item | Por qué P1 | Estimación |
|---|---|---|
| `POST /authorize` con Minimal API + DI hexagonal | Es el corazón del enunciado | 2h |
| `OpaWasmAdapter` evaluando 2-3 políticas Rego demo | Motor de decisión | 2h |
| `JwsKmsSigner` + `LocalEcdsaKeyProvider` para dev | Trazabilidad criptográfica | 1.5h |
| Schema Postgres + RLS + append-only + hash chain | Audit + multi-tenant | 1.5h |
| `docker-compose` + `up.ps1` un comando | Reproducibilidad (bandera roja si falta) | 1h |

## Prioridad 2 — Calidad y pruebas (rúbrica 10pts)

| Item | Por qué P2 | Estimación |
|---|---|---|
| Unit tests ≥70% en evaluador + signer | Requisito explícito | 1.5h |
| Test E2E aislamiento multi-tenant (Testcontainers) | Verifica RLS real | 1h |
| Tests algorithm-confusion (alg=none, HS256) | Cierra la vuln clásica de JWS | 0.5h |
| pgTAP para RLS + índices | Defense-in-depth de aislamiento | 0.5h |

## Prioridad 3 — Industrialización (rúbrica: Infra 20 + CI/CD 12)

| Item | Por qué P3 | Estimación |
|---|---|---|
| AWS CDK: ECS Fargate + RDS + KMS + S3 + SM | IaC real (peso alto) | 2h |
| Pipeline GH Actions: build+test+cov+Semgrep+Trivy+Checkov | Gates shift-left | 1.5h |
| OpenTelemetry + health check no trivial | Observabilidad mínima | 1h |
| Versionado semántico (release-please) | Requisito CI/CD | 0.5h |

## Prioridad 4 — Bonus (solo si P1-P3 están sólidos)

| Item | Por qué P4 | Estimación |
|---|---|---|
| `POST /authorize/explain` con trace OPA | Bonus opción D, 8pts creatividad | 1.5h |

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
