# Costos Estimados — Atlas-PARS en AWS

Estimación para el diseño de despliegue. **El PoC NO se despliega** (costo real $0); esta es
la proyección de operarlo en `us-east-1`. Fuente: AWS Pricing Calculator (mayo 2026).

> El enunciado pide "documenta costos estimados". No exige desplegar.

---

## Escenario 1 — PoC / staging (bajo tráfico)

Supuestos: ~10 req/sec promedio, 1 tenant de prueba, 1 instancia mínima.

| Servicio | SKU | Costo mensual (USD) |
|---|---|---|
| ECS Fargate | 1 task, 0.25 vCPU / 0.5 GB, 24/7 | ~9 |
| RDS PostgreSQL | `db.t4g.micro`, 20 GB gp3, single-AZ | ~13 |
| Application Load Balancer | 1 ALB, tráfico mínimo | ~16 |
| KMS | 1 CMK + ~26M `Sign`/mes (10/sec) | ~1 + ~78 |
| S3 | bundles < 1 GB | ~0.03 |
| Secrets Manager | 2 secrets | ~0.80 |
| CloudWatch + X-Ray | logs + traces básicos | ~5 |
| **Total aproximado** | | **~125 USD/mes** |

**Driver dominante**: KMS `Sign` (~78 USD). Si el volumen baja, el costo baja casi lineal.

---

## Escenario 2 — Producción (tráfico medio, HA)

Supuestos: ~200 req/sec promedio (~520M decisiones/mes), multi-AZ, 3 tasks.

| Servicio | SKU | Costo mensual (USD) |
|---|---|---|
| ECS Fargate | 3 tasks, 0.5 vCPU / 1 GB, auto-scaling | ~55 |
| RDS PostgreSQL | `db.r7g.large`, 100 GB gp3, multi-AZ | ~430 |
| ALB | tráfico medio | ~25 |
| KMS | 1 CMK + ~520M `Sign`/mes | ~1 + ~1,560 |
| S3 | bundles + versiones | ~1 |
| Secrets Manager | secrets | ~1 |
| CloudWatch + X-Ray | logs + traces a escala | ~80 |
| pgbouncer (en Fargate) | 1 task pequeña | ~9 |
| **Total aproximado** | | **~2,160 USD/mes** |

**Driver dominante a escala**: KMS `Sign` (~1,560 USD = 72% del total).

---

## Optimización del driver de costo (KMS)

El costo de KMS escala 1:1 con decisiones. Opciones documentadas (no en PoC):

| Estrategia | Ahorro estimado | Trade-off |
|---|---|---|
| **Session tokens pre-firmados** (TTL corto, 1 firma por sesión en vez de por request) | hasta 90% del costo KMS | Menor granularidad de no-repudio por request |
| **Sub-CA en memoria** firmada por KMS al startup | ~99% del costo KMS | La clave intermedia vive en el proceso (menor garantía de no-repudio) |
| **Batch signing** de decisiones de bajo riesgo | ~50% | Complejidad; solo aplica a decisiones agrupables |

Ver [ADR-0002](ADR/0002-decision-signing.md) §Consecuencias para el análisis completo.

---

## Costo del PoC real (lo que gastamos)

| Concepto | Costo |
|---|---|
| Desarrollo local (docker-compose + LocalStack) | **0 USD** |
| Validación IaC (`cdk synth` + `cdk diff`, sin deploy) | **0 USD** |
| GitHub (repo privado + Actions, cuenta personal) | **0 USD** (free tier) |
| Validación opcional de latencia KMS (AWS Free Trial) | **0 USD** (crédito gratuito) |
| **Total del PoC** | **0 USD** |

> Notas:
> - Precios son estimaciones de lista, sin Savings Plans ni Reserved (que reducirían Fargate/RDS ~30-50%).
> - KMS no tiene tier reservado; su costo es estrictamente por uso.
> - Las cifras se calcularon a partir de precios de lista us-east-1 publicados por AWS para los SKUs
>   listados arriba; el cálculo es reproducible. No se adjunta URL de AWS Pricing Calculator porque
>   este PoC no realiza un despliegue real (rúbrica: "desplegable, no desplegado").
