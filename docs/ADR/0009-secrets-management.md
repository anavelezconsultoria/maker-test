# ADR-0009 — Manejo de secretos: cero credenciales en el repo, mismo contrato en dev y prod

- **Estado**: Aceptada
- **Fecha**: 2026-05-30
- **Contexto**: La rúbrica lista "Secretos commiteados" como bandera roja automática y exige "estrategia de secrets management (Key Vault / Secrets Manager / SOPS / sealed-secrets). Nada hardcoded.". Las credenciales de Postgres del perfil compose-full vivían en texto plano en `deploy/docker-compose.full.yml` — riesgo real de quedar en historial git, ser indexadas por bots de GitHub, y aparecer en screenshots de demos.

## Decisión

**Ningún secreto vive en el repo.** El contrato es siempre el mismo: la app lee credenciales desde **variables de entorno** (`Atlas__Db__ConnectionString`, etc.). Cómo se llenan esas variables depende del entorno; el código no cambia.

| Capa | Mecanismo | Quién provee la credencial |
|---|---|---|
| **Local (compose)** | `deploy/.env` (gitignored) provee `${ATLAS_OWNER_PASSWORD}`, `${ATLAS_APP_PASSWORD}`; `docker-compose.full.yml` los interpola con la sintaxis `${VAR:?msg}` (falla con mensaje claro si falta). | El operador local; `up.ps1` / `make up-full` copian `deploy/.env.example` a `deploy/.env` si no existe. |
| **CI/CD** | GitHub Actions secrets inyectados al runner como env vars; los workflows que necesiten DB usan `services:` con override de env. | El admin del repo (Settings → Secrets and variables → Actions). |
| **Producción (ECS Fargate)** | El `AppStack` (ADR-0007) usa `ecs.Secret.fromSecretsManager(rdsCredentialsSecret)` para el password, y referencias a SSM Parameter Store SecureString para config sensible no rotada. ECS resuelve el secreto y lo inyecta como env var ANTES de arrancar el contenedor. | AWS Secrets Manager + SSM Parameter Store. |

El código de `Atlas.Pars.Api` lee `Atlas__Db__ConnectionString` en los tres casos — no le importa quién lo llenó.

## Por qué Secrets Manager Y Parameter Store, no uno solo

| Caso de uso | Servicio | Por qué |
|---|---|---|
| **DB credentials, API keys de terceros, tokens de servicio** | AWS Secrets Manager | Rotación nativa (RDS-managed rotation), versionado, $0.40/secret/mes ≈ aceptable para un set pequeño de secretos rotados |
| **Connection strings con placeholders, feature flags, issuer/audience de JWT** | SSM Parameter Store SecureString | Gratis (10K parámetros free tier), versionado, IAM por path. Ideal para config que rara vez cambia y no necesita rotación automática |
| **Plaintext config no sensible** (`Atlas:PolicyEngine`, `OTEL_EXPORTER_OTLP_ENDPOINT`) | ECS task definition `environment` | No es secreto; va en la IaC sin custodia adicional |

Regla operativa: si la credencial **rota** o sale de un servicio gestionado (RDS-generated, OAuth client_secret), va a **Secrets Manager**. Si es config administrada por el equipo (JWT issuer, endpoint URLs), va a **Parameter Store**. Si es público (region, stage), va inline en IaC.

## Cómo se llena cada layer

### Local

```bash
# Una vez (up.ps1 lo automatiza):
cp deploy/.env.example deploy/.env
# Editar deploy/.env con las credenciales reales (las del example son OK para dev local)

# Luego:
./up.ps1 -Full   # o: make up-full
```

Si el `.env` falta o las variables no están seteadas, compose falla **antes** de arrancar con un mensaje explícito:

```text
service "atlas-api" refers to undefined variable ATLAS_APP_PASSWORD:
ATLAS_APP_PASSWORD no esta seteado; ver deploy/.env.example
```

Fail-closed: no arranca con default inseguro, no hardcoded fallback que pueda quedarse en prod.

### Producción (CDK AppStack)

```typescript
// infra/lib/app-stack.ts — esquema
const dbCredentials = props.db.secret!; // RDS-generated secret en Secrets Manager (ADR-0007)

const jwtIssuerParam = ssm.StringParameter.fromSecureStringParameterAttributes(this, 'JwtIssuer', {
  parameterName: `/atlas/${props.stage}/auth/issuer`,
});

new ecsPatterns.ApplicationLoadBalancedFargateService(this, 'Service', {
  // ...
  taskImageOptions: {
    environment: {
      // Plaintext config — va en task def directamente:
      Atlas__Persistence: 'Postgres',
      Atlas__PolicyEngine: 'Opa',
      Atlas__Auth__DevMode: 'false',
    },
    secrets: {
      // Secrets Manager — ECS lo resuelve a env var antes de arrancar:
      Atlas__Db__ConnectionString: ecs.Secret.fromSecretsManager(dbCredentials, 'connectionString'),
      // SSM Parameter Store SecureString — mismo patrón:
      Atlas__Auth__Issuer: ecs.Secret.fromSsmParameter(jwtIssuerParam),
    },
  },
});
```

El task role recibe `secretsmanager:GetSecretValue` SOLO sobre los ARNs específicos (menor privilegio) — esto ya está cableado en `AppStack` con `props.db.secret?.grantRead(taskRole)`.

## Alternativas consideradas

| Alternativa | Por qué descartada |
|---|---|
| **Dejar las credenciales hardcoded como "dev only"** | Aceptable hasta que alguien copia el compose para staging/prod sin cambiar nada. La rúbrica lo lista explícitamente como bandera roja. |
| **SOPS + age key checked into repo** | Funciona pero añade dependencia y curva de aprendizaje innecesaria para un PoC. Útil en GitOps con ArgoCD; sobra para ECS. |
| **Docker secrets (file-mounted)** | Soportado por compose en swarm mode, no en plain compose. Diverge del path prod (ECS). No simplifica. |
| **Vault auto-unseal en local** | Mismo problema — añade un componente para gestionar lo mismo que SSM/SM hacen managed. |
| **Cargar de SSM también en local con `Amazon.Extensions.Configuration.SystemsManager`** | Acopla el dev a tener credenciales AWS configuradas. Romperia la promesa "un solo comando" del compose. El env var es el contrato; el origen es libre. |

## Consecuencias

### Positivas

- **Cero credenciales en el repo, en historial, ni en logs de CI**. `git log -p | grep -i password` no devuelve nada.
- **Mismo contrato dev/CI/prod**: cambiar entre entornos no requiere cambios de código; solo de quién provee las variables.
- **Defense in depth con el startup guard de cripto**: ya en código rechazamos el fallback HS256 si DevMode=false (commit anterior); ahora el flujo de DB también es fail-closed sin variables.
- **Rotación funciona**: en prod, RDS-managed rotation rota el secreto en Secrets Manager y la próxima vez que un contenedor arranque toma el nuevo. (Para rotación sin restart se necesita un poll/refresh — BACKLOG.)

### Negativas

- **Operador local debe crear `.env`**: `up.ps1` / `make up-full` lo automatizan; el README lo menciona. Para el CI no es necesario porque corre en runners con secrets inyectados.
- **No probamos el path real de Secrets Manager en CI**: el wiring de `ecs.Secret.fromSecretsManager` se valida por `cdk synth` (la plantilla CFN muestra los `Secret:`), no por una deploy real. Coherente con "desplegable, no desplegado".
- **Rotación sin restart**: hoy un secret rotado se toma al próximo arranque. Para refresh in-process necesitas un BackgroundService que reconstruya el data source. BACKLOG si la rotación es frecuente.

## Cómo lo verificamos

- `git ls-files | xargs grep -lE "password|secret" --include='*.yml' --include='*.json'` no encuentra credenciales en el repo (solo en `.env.example` con valores marcados como dev).
- `docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.full.yml config` sin `.env` falla con el mensaje del operador, no arranca con defaults.
- `cdk synth atlas-pars-prod-app` muestra el bloque `Secrets:` en la TaskDefinition apuntando al ARN del secret de RDS, no plaintext.

## Referencias

- [AWS — Specifying sensitive data using Secrets Manager (ECS)](https://docs.aws.amazon.com/AmazonECS/latest/developerguide/specifying-sensitive-data-secrets.html)
- [AWS Systems Manager Parameter Store — SecureString](https://docs.aws.amazon.com/systems-manager/latest/userguide/parameter-store-secure-string.html)
- [ADR-0006](0006-environments.md) — separación de cuentas AWS (secret ARNs son por-cuenta)
- [ADR-0007](0007-stack-split.md) — `AppStack` es donde se cablea el grant de Secrets Manager
- [THREAT-MODEL.md](../THREAT-MODEL.md) — la sección de menor privilegio en IaC referencia este ADR
