# ADR-0001: Motor de Políticas — OPA embebido vía WASM

- **Status**: Accepted (con monitoreo de transición de gobernanza OPA — ver "Riesgos vigentes")
- **Date**: 2026-05-27
- **Authors**: Ana Karina Velez Jurado
- **Supersedes**: —
- **Superseded by**: —
- **Re-evaluation trigger**: si en 12 meses (1) `OpaDotNet.Wasm` no recibe releases mantenidos, o (2) Cedar.NET local-eval alcanza paridad de "evaluation trace", o (3) AWS Verified Permissions baja su latencia por debajo de 30 ms P99, este ADR se revisita.

## Contexto

Atlas-PARS debe evaluar políticas declarativas (ABAC) y devolver `PERMIT | DENY | CHALLENGE` con tres restricciones duras:

1. **Latencia**: P95 < 150 ms bajo alta concurrencia. Un round-trip de red al evaluador es inaceptable.
2. **Versionado**: las políticas evolucionan y cada decisión debe referenciar la versión que la produjo.
3. **Expresividad**: el modelo ABAC requiere combinar atributos del actor, recurso, acción y contexto (hora, ubicación, monto, tenant) con operadores booleanos y de comparación arbitrarios.

Adicionalmente, el enunciado de la prueba menciona explícitamente "estilo ABAC/OPA-like" y lista OPA como recurso permitido en la FAQ. La rúbrica penaliza reinventar ruedas sin justificación.

**Contexto de industria a Mayo 2026** (datos que pesan en la decisión):

- En agosto 2025, los maintainers principales de OPA fueron contratados por Apple y se anunció el sunset de las ofertas enterprise de Styra. La fundación CNCF mantiene el proyecto OSS como graduated, pero la velocidad de releases y el roadmap futuro tienen incertidumbre.
- AWS publicó en 2025 una [guía oficial de migración de OPA a Amazon Verified Permissions (Cedar)](https://aws.amazon.com/blogs/security/migrating-from-open-policy-agent-to-amazon-verified-permissions/), señalizando una apuesta institucional por Cedar.
- Benchmarks publicados ([Cedar paper, arxiv.org](https://arxiv.org/pdf/2403.04651)) reportan Cedar 42.8×–80.8× más rápido que Rego en inputs aleatorios. Esto no es marginal: redefine el cálculo de latencia.
- Cedar es application-level authorization (ABAC limitado y type-safe); OPA es policy enforcement general (más expresivo, menos analizable estáticamente).

Se evaluaron cuatro opciones:

| Opción | Madurez | Adopción .NET local | Latencia eval | Expresividad | Curva | Riesgo de gobernanza |
|---|---|---|---|---|---|---|
| **OPA (Rego) via WASM embebido** | CNCF Graduated, 8 años | Activa: `OpaDotNet.Wasm` v3.1.0, `Opa.Wasm` v0.91.0 | Sub-ms in-process (baseline) | Alta (Rego es declarativo expresivo) | Media (sintaxis Rego) | **Medio**: transición Apple 2025 |
| **OPA via sidecar HTTP** | Igual | Trivial | 5–20 ms por hop (rompe budget) | Igual | Baja | Igual |
| **Cedar via Amazon Verified Permissions (cloud)** | GA 2023 | SDK oficial AWS | 10–40 ms (red) | Media-alta, type-safe | Baja | **Bajo**: AWS invierte activamente |
| **Cedar local-eval (.NET)** | GA 2023, ecosistema .NET local 18 meses | Limitada (paquetes comunidad) | 42–80× más rápido que Rego | Media-alta, type-safe | Baja | **Bajo** |
| **DSL propio (expression trees C#)** | N/A | Nativo | Sub-ms | La que construyas | Alta (lo escribes y mantienes) | **Alto**: tú eres el único maintainer |

## Decisión

**Adoptamos OPA compilando políticas Rego a módulos WASM y embebiéndolos en el proceso .NET vía `OpaDotNet.Wasm` (v3.1.0).** Aceptamos conscientemente el riesgo de gobernanza de OPA descrito en la sección "Riesgos vigentes" y documentamos un re-evaluation trigger explícito en el header.

El pipeline de políticas es:

1. Autor escribe `policies/*.rego` con tests en `policies/*_test.rego`.
2. CI ejecuta `opa test policies/` — falla bloquea merge.
3. CI ejecuta `opa build -t wasm policies/` → produce `bundle.tar.gz` con `policy.wasm` interno.
4. CI publica a S3 con clave `policies/{tenant_id}/{policy_version}.tar.gz` donde `policy_version = sha256(bundle.tar.gz)` (primeros 16 chars).
5. **Registry de versiones**: tabla `policy_bundle_registry(tenant_id, policy_version, s3_key, published_at, published_by, status)` en PostgreSQL. Solo el rol `bundle_publisher` puede insertar; la app solo lee. La versión `status='active'` es la que se sirve; transiciones pasan por una stored procedure que valida atomicidad.
6. **App side**: al startup carga la versión `active` por tenant. Background service consulta cada 60s la registry. Cuando detecta cambio, descarga nuevo bundle, valida hash, instancia nuevo `OpaPolicy`, hace swap atómico en memoria. Versión vieja queda hot para evaluación de requests en vuelo durante 30s, luego se libera.
7. **Failure mode** (regla operativa explícita):
   - Bundle no cargable al startup → app no arranca (healthcheck FAIL). NO arranca con políticas zero.
   - Bundle no cargable en hot-reload → mantiene versión activa anterior + alerta `policy_reload_failed`. NO degrada a "permitir todo".
   - Evaluación lanza excepción → respuesta `DENY` con razón `evaluator_internal_error` + log + métrica. **Fail closed**, nunca fail open.
8. Cada decisión registra `policy_version` en el audit log (ver ADR-0003).

## Razones para descartar las alternativas

### OPA sidecar HTTP
Cumple expresividad y madurez, pero **añade 5–20 ms por evaluación**. Con un budget de 150 ms P95 y posibles fan-outs (políticas compuestas), gasta la mitad del presupuesto en transport. Descartado.

### Cedar (Amazon Verified Permissions cloud o Cedar local-eval)
Más simple que Rego, SDK oficial AWS, y benchmark publicado 42-80× más rápido que Rego. Tentador especialmente dado que nuestro cloud es AWS. **Descartado para este PoC por tres razones operativas concretas:**

1. **Bonus depende de "explain" rico**: nuestro endpoint bonus `POST /authorize/explain` requiere el árbol completo de evaluación (qué reglas matchearon, qué atributos del contexto fueron decisivos, en qué orden). OPA expone esto vía `opa eval --explain=full`. Cedar expone `determining_policies` pero no llega a la granularidad de Rego. Si renunciamos al bonus, Cedar se vuelve más competitivo.
2. **Latencia real de Verified Permissions**: la opción AWS Verified Permissions cloud incurre 10-40 ms por evaluación por red. Con budget P95<150 ms y posibles fan-outs, gasta el 25% del presupuesto en transport. Solo Cedar local-eval mantiene paridad de latencia con OPA-WASM, y su ecosystem .NET local es joven (18 meses) — mayor riesgo de bugs en plazo de 15h del PoC.
3. **Tracing rico en Cedar local-eval**: mientras los paquetes .NET de Cedar maduran, su soporte de evaluation trace detallado es inferior. En 12-18 meses esto se cierra; hoy no.

**Esta NO es una decisión de "OPA es mejor que Cedar".** Es una decisión de "OPA encaja mejor con nuestras restricciones de PoC (bonus + 15h + local docker-compose)". Cuando esas restricciones cambien, el ADR se reevalúa (trigger en el header).

La abstracción `IPolicyEvaluator` permite reemplazar `OpaWasmAdapter` por `CedarLocalAdapter` o `VerifiedPermissionsAdapter` sin tocar `AuthorizationService` ni los endpoints. El cambio es localizado.

### DSL propio
Bandera roja explícita en la rúbrica ("no reinventes ruedas, salvo que justifiques por qué la rueda existente no sirve"). No tenemos esa justificación. Mantener un evaluador propio cuesta años de bugs ajenos por delante. Descartado sin debate.

## Consecuencias

### Positivas

- **Latencia mínima de evaluación**: evaluación in-process, sin red (~1–5 ms). El driver del P95 del servicio es **KMS Sign** (~30–100 ms), no la evaluación de políticas ni el DB write. Ver el modelo de latencia en [ADR-0005](0005-consistency-model.md).
- **Madurez del ecosistema**: 8 años de bugs descubiertos y arreglados por la comunidad.
- **Versionado natural**: el hash del bundle WASM es la versión inmutable de la política.
- **Hot-reload sin deploy**: actualizar políticas no requiere redeploy de la aplicación; solo subir nuevo bundle a S3 + bump de versión.
- **Soporte de `explain` rico**: OPA puede devolver el trace completo de evaluación (qué reglas matchearon, qué atributos fueron decisivos). Base del endpoint `/authorize/explain` (bonus).

### Negativas

- **Curva de Rego**: cualquier autor de políticas debe aprender Rego. Mitigación: la prueba solo requiere 2–3 políticas demo; documentamos un cookbook en `docs/POLICIES.md`.
- **Binary size**: el runtime WASM + bundle añade ~3 MB a la imagen Docker. Aceptable.
- **Tooling .NET es comunitario**: `OpaDotNet.Wasm` no es mantenido oficialmente por la fundación OPA. Mitigación: el paquete tiene release activa (v3.1.0), es delgado (~1000 LOC), y el bundle WASM es el contrato real; si el paquete se abandona, podemos forkearlo o invocar el runtime WASM directamente vía `Wasmtime.NET`.
- **Debug de Rego es opaco**: errores en políticas son menos legibles que en C#. Mitigación: tests unitarios de cada política usando `opa test` en el pipeline.
- **Cold start de WASM con AOT**: cargar `OpaPolicy` por primera vez tarda 80–150 ms en cold. Mitigación: precarga al startup ANTES de marcar healthcheck como `Ready`. Container Apps / Fargate hace warm pool, no penalizamos requests.

## Riesgos vigentes (revisar mensualmente)

| Riesgo | Probabilidad | Impacto | Mitigación / re-evaluación |
|---|---|---|---|
| OPA OSS pierde maintainers post-transición Apple 2025 | Media | Alto (medio plazo) | Monitor releases trimestral. Si pasan 6 meses sin release de OPA core, pivotar a Cedar local-eval o fork de OPA |
| `OpaDotNet.Wasm` se abandona | Baja-Media | Medio | Fork interno + invocación directa `Wasmtime.NET`. Plan B documentado. |
| Cedar.NET local-eval madura y cierra el gap de "explain" | Alta (12-18 meses) | Positivo | Trigger documentado en header del ADR |
| Latencia de evaluación supera budget bajo carga | Baja | Alto | Tests NBomber en CI. Si P95 evaluación > 30 ms, ADR-0001 se reevalúa |

## Cómo verificamos esta decisión

- Test de carga local con [NBomber](https://nbomber.com) en `tests/load/`: objetivo 500 RPS sostenidos con P95 evaluación < 30 ms (numero a validar empíricamente, no asumido).
- Test unitario `PolicyEvaluatorFailClosedTests` valida que excepciones en evaluación → `DENY`, nunca `PERMIT`.
- Test unitario `BundleLoadFailureTests` valida que app no arranca con bundle no cargable, y que hot-reload fallido mantiene versión anterior + log + métrica.
- `opa test policies/` corre en CI y bloquea merge si alguna política no pasa sus tests.

## Referencias

- [OPA documentation — WASM](https://www.openpolicyagent.org/docs/latest/wasm/)
- [Rego language](https://www.openpolicyagent.org/docs/latest/policy-language/)
- [OpaDotNet.Wasm NuGet](https://www.nuget.org/packages/OpaDotNet.Wasm/) — paquete .NET elegido
- [AWS: Migrating from OPA to Amazon Verified Permissions](https://aws.amazon.com/blogs/security/migrating-from-open-policy-agent-to-amazon-verified-permissions/) — referencia institucional que motivó la re-evaluación
- [Cedar paper — Expressive, Fast, Safe, Analyzable Authorization (arxiv 2024)](https://arxiv.org/pdf/2403.04651) — fuente del benchmark 42-80× vs Rego
- [Cedar language](https://www.cedarpolicy.com/) — alternativa descartada para PoC, candidata futura
- [OPA vs Cedar vs Zanzibar — Oso Hub 2025](https://www.osohq.com/learn/opa-vs-cedar-vs-zanzibar) — análisis comparativo
- Enunciado de la prueba, Sección 9: "¿Puedo usar Floci, OPA, Dapr, Aspire, etc.? Sí."

## Estado de implementación (PoC)

El runtime ya implementa el seam de distribución, no solo el motor:

- **Puerto**: `IPolicyBundleSource` (en `Atlas.Pars.Infrastructure.Policies`) separa el origen del bundle
  del evaluador. `OpaWasmPolicyEvaluator` consume ese puerto, no conoce S3 ni assemblies.
- **Adaptadores**: `S3PolicyBundleSource` (camino de producción, AWSSDK.S3) y
  `EmbeddedPolicyBundleSource` (fallback para dev/tests, lee `EmbeddedResource` del ensamblado).
- **Selección por config**: `Atlas:PolicyBundle:Source = S3 | Embedded`. La IaC del entorno
  productivo (`AppStack`, ver [ADR-0007](0007-stack-split.md)) inyecta `S3` + `BucketName` + `Key`.
  En tests no se setea nada → cae al `Embedded` por defecto.
- **Artefacto canónico (un solo source of truth)**: `policies/build/policy-bundle.tar.gz` — output
  reproducible de `opa build -t wasm policies/`. El proyecto .NET lo embebe vía `Link` (preserva
  el nombre de recurso para el `EmbeddedPolicyBundleSource`); la CDK lo lee del mismo path para
  el `BucketDeployment`. Mover el bundle a `policies/` saca la mezcla `src/.NET/Rego/` y deja la
  semántica clara: las policies son código fuente con su propia carpeta de build, paralela a `src/`.
- **Publicación**: `DataStack` sube el bundle al bucket via `BucketDeployment` en cada deploy del
  stack de datos. Cambio de política = `opa build` + subir bundle, NO redeploy de la app — el
  bundle se vuelve a leer en el siguiente arranque (hot-reload por polling sigue siendo BACKLOG).
- **Versionado**: el bucket S3 está `versioned: true`; la versión activa vive en
  `bundles/policy-bundle.tar.gz`. La tabla `policy_bundle_registry` por tenant + hot-swap en memoria
  sin restart (descritos arriba como diseño completo) son los siguientes pasos del BACKLOG; el
  núcleo PoC asume "un bundle global por entorno" como simplificación honesta de scope.
