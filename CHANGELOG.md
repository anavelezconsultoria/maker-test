# Changelog

## [1.1.1](https://github.com/anavelezconsultoria/maker-test/compare/v1.1.0...v1.1.1) (2026-05-30)


### Bug Fixes

* **docker:** copiar policies/build/ al contexto del build ([bd50dc9](https://github.com/anavelezconsultoria/maker-test/commit/bd50dc913b9c13463d52df439edb0c52e0a4974f))

## [1.1.0](https://github.com/anavelezconsultoria/maker-test/compare/v1.0.1...v1.1.0) (2026-05-30)


### Features

* **healthz:** JSON enriquecido con kms-sign / policy-cache / postgres ([9ea8f01](https://github.com/anavelezconsultoria/maker-test/commit/9ea8f01de04ce7dc7e1189935ef65fa739df25a3))
* **infra:** AppStack inyecta el password de DB via ecs.Secret.fromSe… ([ed675ca](https://github.com/anavelezconsultoria/maker-test/commit/ed675caddbab0420049e59c46313a54546b9bb29))
* **infra:** AppStack inyecta el password de DB via ecs.Secret.fromSecretsManager ([a06e93b](https://github.com/anavelezconsultoria/maker-test/commit/a06e93bd78d73f1ba5a3957bb0883d19302c0e79))
* **infra:** split monolitico en 4 stacks por lifecycle (Network/Data/Observability/App) ([8e02e45](https://github.com/anavelezconsultoria/maker-test/commit/8e02e45e0c57dbf2567282b1e9a057f83a2a86ce))
* **observability:** cerrar 3 pilares (logs JSON, metricas Prom, /healthz) ([ebf9956](https://github.com/anavelezconsultoria/maker-test/commit/ebf99562bfa841087cb54ed4df1ce80be58f67c5))
* **policies:** wire del bundle al runtime desde S3 con fallback embedded ([aeb4ede](https://github.com/anavelezconsultoria/maker-test/commit/aeb4ede7ec2dbd8d8ff6a33474b2d8e1dd1544c5))
* **secrets:** cero credenciales en el repo, mismo contrato dev/prod ([a2006f5](https://github.com/anavelezconsultoria/maker-test/commit/a2006f54ebbbb376d066d73edd0a6efe1073c809))

## [1.0.1](https://github.com/anavelezconsultoria/maker-test/compare/v1.0.0...v1.0.1) (2026-05-29)


### Bug Fixes

* **core:** la publicacion a downstream es best-effort y no rompe la decision ([5409c41](https://github.com/anavelezconsultoria/maker-test/commit/5409c41afbbe63a0196de95ec5d7f0bdb812ffbc))
* **crypto:** la decision JWS no caduca para verificarse offline indefinidamente ([85c086d](https://github.com/anavelezconsultoria/maker-test/commit/85c086db1e23d34477886b2a8e906057df1853a3))

## 1.0.0 (2026-05-29)


### Features

* adaptador Postgres real con RLS multi-tenant (perfil full) ([97972ae](https://github.com/anavelezconsultoria/maker-test/commit/97972ae56aa165eef66cf1d868809d4e5c76d41c))
* autenticacion JWT bearer (tenant desde el claim firmado) ([285bbf4](https://github.com/anavelezconsultoria/maker-test/commit/285bbf481771d417091265e444368da1c5a93ef5))
* despliegue local de un comando (docker-compose + up scripts) ([7a32807](https://github.com/anavelezconsultoria/maker-test/commit/7a3280759bc2d1039ad6a0f2eb8c5d616130bdf8))
* IaC con AWS CDK (validado con cdk synth en dev/staging/prod) ([a973317](https://github.com/anavelezconsultoria/maker-test/commit/a97331777898b3f02ade4be66500768645e912cb))
* motor OPA WASM real (cierra brecha ADR-0001) ([2854eb7](https://github.com/anavelezconsultoria/maker-test/commit/2854eb743ce2575d50a7f9d7798dea9d617290f3))
* nucleo .NET 8 con vertical slice de autorizacion ([2fba4c4](https://github.com/anavelezconsultoria/maker-test/commit/2fba4c472939531551f7399ec60fa37729d0f051))
* observabilidad con OpenTelemetry (trazas + metricas) ([8ab55bb](https://github.com/anavelezconsultoria/maker-test/commit/8ab55bb605a4d6175097bce7ee3bf5475a1cd9b1))


### Bug Fixes

* **docker:** parchar OS del runtime para cerrar CVEs CRITICAL del base image ([c7c2f85](https://github.com/anavelezconsultoria/maker-test/commit/c7c2f85dd8849838a9af5c8b34c8370d4403a6de))
* editorconfig quitaba severidad global de analyzers (convertia cada ([39f5f84](https://github.com/anavelezconsultoria/maker-test/commit/39f5f843a2c0db9e16a223c6e1d601ee0de1e498))
