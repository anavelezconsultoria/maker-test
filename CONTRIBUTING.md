# Contribución y Gobernanza del Repositorio — Atlas-PARS

Estrategia de branches, política de aprobación y gates de calidad. Documentado aquí (el enunciado
acepta "branch protection declarativa o documentada"); la configuración declarativa vive en
`pipelines/` y en la configuración de GitHub del repo.

## Estrategia de branches: trunk-based

- `main` es la única rama de larga vida. Siempre desplegable.
- El trabajo ocurre en ramas cortas `feat/*`, `fix/*`, `docs/*`, `chore/*` (horas o días, no semanas).
- Integración vía Pull Request a `main`. No hay `develop` ni release branches: para un servicio
  con CI/CD y versionado semántico, trunk-based reduce drift y merge hell.

## Protección de `main` (branch protection)

Reglas aplicadas sobre `main` (configurables en GitHub > Settings > Branches, o declarativas vía
Terraform `github_branch_protection` en `infra/`):

| Regla | Valor | Por qué |
|---|---|---|
| Require pull request before merging | Sí | Nada entra a main sin revisión |
| Required approvals | 1 mínimo (2 para cambios en `src/`, `infra/`, `policies/`) | Cuatro ojos en código sensible |
| Dismiss stale approvals on new commits | Sí | Una aprobación vieja no cubre código nuevo |
| Require status checks to pass | Sí (todos los gates abajo) | No se mergea con CI roja |
| Require branches up to date before merge | Sí | Evita integraciones contra base obsoleta |
| Require conversation resolution | Sí | No quedan comentarios sin atender |
| Require signed commits | Sí | Integridad de autoría |
| Require linear history | Sí | Historia legible (squash o rebase) |
| Include administrators | Sí | La regla aplica a todos, sin excepción |
| Restrict who can push | Solo vía PR | Cero push directo a main |

## Gates de calidad que bloquean el merge (status checks)

Estos jobs del pipeline (`pipelines/`) deben pasar antes de poder mergear. Shift-left: corren en
cada PR, no al final.

| Gate | Herramienta | Bloquea si |
|---|---|---|
| Build | `dotnet build` (warnings as errors) | No compila o hay warnings |
| Tests + cobertura | `dotnet test` + Coverlet | Falla un test o cobertura < umbral en lógica de evaluación/firma |
| SAST | Semgrep (reglas `p/csharp`, `p/secrets`) | Hallazgo de severidad ERROR |
| SCA (dependencias) | Trivy fs | CVE CRITICAL/HIGH en dependencias |
| Escaneo de imagen | Trivy image | CVE CRITICAL en la imagen Docker |
| IaC scanning | Checkov sobre `cdk synth` | Misconfiguración (reporta; soft-fail en PoC) |
| Lint Rego | `opa check` + `opa test` | Política inválida o test de política falla |

> **Nota de entorno (repo privado)**: se usa **Semgrep** como SAST en vez de CodeQL porque
> CodeQL y la subida de SARIF a la pestaña Security requieren **GitHub Advanced Security**, que
> es de pago en repos privados. Los escáneres corren igual y fallan por severidad, sin depender
> de GHAS. En un repo público, se puede reactivar CodeQL + `upload-sarif` sin costo.

## Convención de commits (habilita versionado semántico)

Conventional Commits. El tipo del commit determina el bump de versión automático (release-please):

| Prefijo | Efecto en versión | Ejemplo |
|---|---|---|
| `feat:` | minor (0.x.0) | `feat: agregar endpoint /authorize/explain` |
| `fix:` | patch (0.0.x) | `fix: corregir validacion de alg en verificador JWS` |
| `docs:`, `chore:`, `test:`, `refactor:` | sin bump | `docs: actualizar runbook de rotacion` |
| `feat!:` o `BREAKING CHANGE:` | major (x.0.0) | `feat!: cambiar contrato de respuesta de /authorize` |

`commitlint` valida el formato en cada PR. Sin commit válido, no hay merge.

## Versionado y releases

- `release-please` (workflow `.github/workflows/release.yml`) abre automáticamente un PR de release
  agregando los commits desde el último tag, calcula la nueva versión SemVer, y genera el CHANGELOG.
- Al mergear el PR de release, se crea el tag `vX.Y.Z` y se publica la imagen Docker etiquetada.
- La versión se inyecta en el build vía `ATLAS_VERSION` (ver `Directory.Build.props`).

> **Setup único requerido**: release-please crea un PR, así que el repo debe tener habilitado
> Settings → Actions → General → **"Allow GitHub Actions to create and approve pull requests"**.
> Sin ese toggle, el job de release falla al intentar abrir el PR. Solo corre en `push` a `main`.

## Flujo de un cambio (resumen)

```text
1. Crear rama feat/mi-cambio desde main actualizado
2. Commits con formato conventional
3. Abrir PR -> CI corre todos los gates
4. Revisión (1-2 aprobaciones segun el área tocada)
5. Resolver conversaciones + CI verde
6. Squash merge a main (historia lineal)
7. release-please acumula; al mergear el PR de release -> tag + imagen
```
