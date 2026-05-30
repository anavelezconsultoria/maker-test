# ADR-0007 — Separación de stacks de CDK por lifecycle

- **Estado**: Aceptada
- **Fecha**: 2026-05-29
- **Contexto**: Atlas-PARS — la IaC vivía en un único `AtlasStack` monolítico que mezclaba VPC, KMS, S3, RDS, ECR, ECS Fargate, ALB y logs. Un deploy de la app tocaba la misma plantilla CloudFormation que la red y la base de datos.

## Decisión

Reemplazar el `AtlasStack` único por **cuatro stacks por entorno**, separados por **lifecycle** y **blast radius**:

| Stack | Recursos | Cadencia de cambio | Blast radius |
|---|---|---|---|
| `atlas-pars-${stage}-network` | VPC (subnets públicas y privadas-con-egress, NAT) | Muy baja (anual) | Foundation: todo lo demás depende |
| `atlas-pars-${stage}-data` | KMS (ES256), S3 PolicyBundles + `BucketDeployment`, RDS PostgreSQL + secret | Baja (semanas/meses) | Alto: clave de firma + audit append-only |
| `atlas-pars-${stage}-app` | ECR, ECS Cluster, ALB Fargate Service, IAM al task role, ingress al DB | Alta (cada release) | Contenido: el blast radius queda dentro de la app |
| `atlas-pars-${stage}-observability` | CloudWatch log groups con retención por entorno | Media (cambio de retención por compliance) | Bajo |

Cross-stack vía **construct references pasados por props**, no via `ssm.StringParameter` ni
`Fn.ImportValue` manual. CDK genera los `Export`/`ImportValue` automáticamente y mantiene
las dependencias del grafo correctas.

## Trade-offs

### Por qué split

- **Blast radius**: un push de imagen no puede mover RDS ni la CMK por accidente. La RDS solo se
  toca cuando explícitamente se deploya `data`. La CMK de firma vive en `data` con `removalPolicy
  RETAIN` en prod — un cambio en `app` no la puede destruir.
- **Lifecycle mismatch**: ECS Fargate se redespliega varias veces por día; RDS y KMS se tocan en
  ventanas planificadas. Mezclarlos en una sola plantilla obliga a hacer `cdk diff` completo en
  cada deploy de app, ralentiza el ciclo y aumenta el riesgo.
- **Drift independiente**: si un recurso queda en drift (e.g. RDS con un cambio manual de
  parámetros), solo bloquea `data`, no impide deployar la app.
- **Permisos del pipeline**: el pipeline de CI/CD puede recibir permisos diferenciados por stack
  (la cuenta que deploya `app` no necesita poder crear/destruir RDS ni la CMK).

### Costo de la separación

- **Cross-stack exports**: aparecen `Output`/`ImportValue` en CloudFormation. Lock-in: una vez
  exportado un valor que otra stack importa, no se puede quitar sin coordinar deploys. Manejable
  en CDK porque los refs se pasan por props (no por nombres mágicos).
- **Más comandos**: deploy ahora requiere 4 stacks por entorno (`cdk deploy --all` o por nombre).
  El `bin/atlas.ts` lo orquesta declarativo.
- **Una sutileza importante**: el SG ingress del Fargate al RDS NO se declara con
  `db.connections.allowDefaultPortFrom(service.service)` (helper convencional), porque el helper
  coloca la regla en el stack donde vive el SG protegido (DataStack), produciendo el ciclo
  `DataStack → AppStack`. Se declara explícitamente con `CfnSecurityGroupIngress` en `AppStack`
  apuntando al SG del DB por id. Trade-off honesto del split: hay que romper el ciclo a mano.

## Alternativas consideradas

| Alternativa | Por qué descartada |
|---|---|
| **Mantener un solo stack** | Lo que había. Blast radius completo en cada deploy. Inaceptable para un servicio que firma autorizaciones. |
| **Split más fino (6+ stacks)**: NetworkStack + SecurityStack (KMS + Secrets) + StorageStack (S3 + RDS) + ComputeStack + AlbStack + ObservabilityStack | Más granular, pero el grafo de dependencias crece (y los `Export`/`Import` también). Para el PoC, 4 stacks dan el 80% del beneficio con el 30% de la complejidad. |
| **Stacks por cuenta AWS (separation por blast radius máximo)** | Ya está cubierto por [ADR-0006](0006-environments.md) (Organization multi-cuenta dev/staging/prod). El split por lifecycle es ortogonal y vive dentro de cada cuenta. |
| **Stack único con `Aspects` para separar permisos** | No resuelve blast radius; un fallo del CFN sigue afectando todo. Inaceptable. |

## Consecuencias

- **Operacionales**: ahora el RUNBOOK distingue "rollback de app" (solo `app`) de "rollback de
  datos" (`data`); sin riesgo de tocar la otra dimensión.
- **CI/CD**: el pipeline necesita poder deployar 4 stacks en orden. CDK resuelve el orden
  automáticamente con `cdk deploy --all` gracias a las dependencias del grafo.
- **Permisos**: el role de deploy del pipeline puede ser dos: `deploy-data` (menos uso, más
  privilegios) y `deploy-app` (uso frecuente, menos privilegios). No se hace en este PoC pero
  el split lo habilita.

## Verificación

- `cdk synth --context stage=dev|staging|prod` produce 12 plantillas (4 stacks × 3 stages), todas
  válidas y sin ciclos cruzados.
- `cdk diff` en `app` no muestra cambios en VPC, RDS ni KMS — confirmado por inspección del
  template.

## Referencias

- [AWS CDK best practices: organizing constructs in stacks](https://docs.aws.amazon.com/cdk/v2/guide/best-practices.html#best-practices-apps-stages)
- [ADR-0006 — Separación por entornos (multi-cuenta)](0006-environments.md) — ortogonal a este split
- [infra/lib/](../../infra/lib/) — implementación de los 4 stacks
- [infra/bin/atlas.ts](../../infra/bin/atlas.ts) — orquestación
