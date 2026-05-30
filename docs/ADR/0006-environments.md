# ADR-0006: Estrategia de Entornos y Separación (dev / staging / prod)

- **Status**: Accepted
- **Date**: 2026-05-27
- **Authors**: Ana Karina Velez Jurado
- **Relacionado**: [ADR-0003](0003-multi-tenant.md) (multi-tenant), [ADR-0002](0002-decision-signing.md) (KMS)

## Contexto

La rúbrica de Infraestructura (peso 20, el más alto) evalúa explícitamente "separación de entornos".
Además, un servicio de autorización es de alta sensibilidad: un cambio probado en dev no debe poder
afectar decisiones reales en prod, ni compartir llaves de firma, ni mezclar audit trails.

Hay que decidir dos ejes ortogonales que se suelen confundir:

1. **Separación de entornos** (dev / staging / prod): aísla *etapas del ciclo de vida* del software.
2. **Separación multi-tenant** (squad A / squad B): aísla *consumidores* dentro de un mismo entorno.

Son independientes: prod tiene N tenants; dev tiene N tenants. La separación de entornos NO se hace
con el mecanismo multi-tenant (RLS), y viceversa.

## Decisión

### Eje 1 — Entornos: cuenta AWS por entorno

**Una cuenta AWS separada por entorno** (`atlas-dev`, `atlas-staging`, `atlas-prod`), bajo una
AWS Organization. Es el límite de aislamiento más fuerte que ofrece AWS y el recomendado para cargas
sensibles.

| Recurso | dev | staging | prod | Aislamiento |
|---|---|---|---|---|
| Cuenta AWS | `atlas-dev` | `atlas-staging` | `atlas-prod` | Límite duro (IAM, billing, blast radius) |
| KMS CMK de firma | CMK dev | CMK staging | CMK prod | **Llaves distintas**: una decisión de dev NO valida en prod |
| RDS PostgreSQL | instancia dev | instancia staging | instancia prod | Audit trails separados físicamente |
| S3 bundles | bucket dev | bucket staging | bucket prod | Políticas no se filtran entre entornos |
| Secrets Manager | path `/atlas/dev/*` | `/atlas/staging/*` | `/atlas/prod/*` | Sin secrets compartidos |
| Observabilidad | log group dev | staging | prod | Trazas no se mezclan |

**Por qué cuenta-por-entorno y no una sola cuenta con stacks separados**: el blast radius. Una
credencial dev comprometida o un `cdk destroy` mal apuntado no puede tocar prod si están en cuentas
distintas. Para un servicio que firma autorizaciones, ese aislamiento vale el overhead de manejar
una Organization.

### Cómo lo expresa el IaC (CDK)

Un solo código CDK parametrizado por entorno (DRY) — y, dentro de cada entorno, **cuatro stacks
separados por lifecycle** (network/data/observability/app, ver [ADR-0007](0007-stack-split.md)).
El entorno define cuenta, región y sizing; el lifecycle define qué se redespliega y con qué cadencia:

```typescript
// infra/bin/atlas.ts (esquema)
const cfg = config[stage]; // { region, rdsInstanceClass, multiAz, desiredCount }
const env = { account: process.env.CDK_DEFAULT_ACCOUNT, region: cfg.region };

const network = new NetworkStack(app, `atlas-pars-${stage}-network`, { env, stage, multiAz: cfg.multiAz });
const observability = new ObservabilityStack(app, `atlas-pars-${stage}-observability`, { env, stage });
const data = new DataStack(app, `atlas-pars-${stage}-data`, { env, stage, vpc: network.vpc, ... });
new AppStack(app, `atlas-pars-${stage}-app`, { env, stage, vpc: network.vpc, signingKey: data.signingKey,
    policyBucket: data.policyBucket, db: data.db, apiLogGroup: observability.apiLogGroup, ... });
```

No hay "clics en consola" ni recursos creados a mano: cada entorno son los mismos 4 stacks aplicados
con parámetros distintos. Reproducible, auditable, y el blast radius de un deploy queda contenido
al lifecycle que se está tocando.

### Promoción entre entornos

```text
PR merge a main
   -> deploy automático a dev (cualquier merge)
   -> deploy a staging (tras smoke tests verdes en dev)
   -> deploy a prod (MANUAL approval gate en el pipeline + tag de release)
```

El gate manual a prod es deliberado: ninguna automatización despliega a producción sin aprobación
humana explícita (alineado con la política de `CONTRIBUTING.md`).

### Eje 2 — Multi-tenant: dentro de cada entorno

La separación entre squads (tenants) se hace con el mecanismo de [ADR-0003](0003-multi-tenant.md)
(shared schema + RLS + tenant_id firmado), **dentro** de cada entorno. Es ortogonal a los entornos.

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| **Una cuenta AWS, separación por stacks/tags** | Más barato y simple, pero blast radius compartido: una credencial comprometida ve todo. Inaceptable para un firmante de autorizaciones. Válido solo si la Organization no fuera viable. |
| **Separación de entornos vía schemas (como tenants)** | Confunde los dos ejes. Un schema `prod` en la misma instancia que `dev` comparte CPU, conexiones y superficie de ataque. Las llaves de firma seguirían compartidas. Rechazado. |
| **Branch-per-environment (GitFlow)** | Acopla deploy a ramas de larga vida. Trunk-based + promoción por pipeline es más simple y evita drift (ver CONTRIBUTING.md). |

## Consecuencias

### Positivas

- **Blast radius mínimo**: un incidente en dev no puede tocar prod (límite de cuenta AWS).
- **Llaves de firma aisladas**: una decisión firmada en dev es criptográficamente inválida en prod (CMK distinta). Imposible "colar" decisiones de prueba.
- **Audit trails separados físicamente**: cumplimiento y forense por entorno sin riesgo de mezcla.
- **IaC DRY**: un código, N entornos. Sin deriva manual.
- **Gate humano a prod**: ninguna decisión de producción se despliega sin aprobación.

### Negativas

- **Overhead operativo**: manejar una AWS Organization + 3 cuentas + roles cross-account para el pipeline. Mitigación: el CDK y el pipeline encapsulan la complejidad; el operador no la ve día a día.
- **Costo x3 de baseline**: cada entorno tiene su RDS/KMS/etc. Mitigación: dev y staging usan SKUs mínimos (ver COSTS.md); el costo dominante (prod) es uno solo.
- **PoC no despliega los 3**: para esta entrega, el IaC está parametrizado para los 3 entornos pero solo se valida (`cdk synth`/`diff`) contra dev. Documentado; costo real cero.

## Cómo verificamos esta decisión

- `cdk synth --context stage=dev|staging|prod` produce 3 stacks distintos con cuentas/SKUs correctos.
- Test: una decisión firmada con la CMK de dev FALLA verificación contra el JWKS de prod (aislamiento criptográfico de entornos).
- El pipeline tiene un job de deploy a prod con `environment: production` protegido (required reviewers), no automático.

## Referencias

- [AWS Organizations — multi-account strategy](https://docs.aws.amazon.com/organizations/latest/userguide/orgs_introduction.html)
- [AWS — Organizing environments using multiple accounts](https://docs.aws.amazon.com/whitepapers/latest/organizing-your-aws-environment/organizing-your-aws-environment.html)
- [ADR-0003](0003-multi-tenant.md) — separación multi-tenant (eje ortogonal)
- [CONTRIBUTING.md](../../CONTRIBUTING.md) — gate de aprobación a prod
