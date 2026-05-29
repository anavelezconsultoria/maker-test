# Pipelines (CI/CD as code)

El enunciado sugiere un directorio `pipelines/`. Los pipelines de Atlas-PARS están escritos como
**GitHub Actions**, que **solo se ejecutan desde `.github/workflows/`** — por eso viven ahí, no
aquí. Este README documenta la decisión y apunta a los archivos reales.

## Workflows

| Archivo | Qué hace |
|---|---|
| [`.github/workflows/ci.yml`](../.github/workflows/ci.yml) | Build + test + cobertura, SAST (Semgrep), SCA (Trivy fs), escaneo de imagen (Trivy), IaC scan (Checkov sobre `cdk synth`). Corre en cada PR y push (shift-left). |
| [`.github/workflows/release.yml`](../.github/workflows/release.yml) | Versionado semántico con release-please (solo en push a `main`). |

## Gates de calidad

Ver la tabla completa de gates y la política de branch protection en
[`../CONTRIBUTING.md`](../CONTRIBUTING.md).

## Nota sobre repo privado

CodeQL y la subida de SARIF a la pestaña Security requieren GitHub Advanced Security (de pago en
repos privados). Por eso el pipeline usa Semgrep para SAST y los escáneres fallan por severidad
sin subir SARIF. En un repo público se puede reactivar CodeQL + `upload-sarif` sin costo. Detalle
en `CONTRIBUTING.md`.
