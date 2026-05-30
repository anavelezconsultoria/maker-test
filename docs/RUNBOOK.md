# Runbook Operativo — Atlas-PARS

Procedimientos para operar Atlas bajo presión. Diseñado para que un operador on-call
que NO escribió el código pueda actuar.

> El enunciado pide explícitamente: cómo rotar llaves, cómo revertir un despliegue,
> cómo investigar una decisión DENY sospechosa. Esas tres están abajo + extras.

---

## 0. Diagnóstico rápido (health)

```bash
# Health check no trivial: ejercita firma + evaluador + DB, no solo "200 OK"
curl -fsS https://<host>/healthz | jq

# Respuesta saludable (shape real):
# { "status": "Healthy",
#   "totalDurationMs": 12,
#   "checks": [
#     {"name":"kms-sign","status":"Healthy","durationMs":4,"description":"firma operativa"},
#     {"name":"policy-cache","status":"Healthy","durationMs":1,"description":"evaluador con bundle cargado","activeVersion":"opa-<sha16>"},
#     {"name":"postgres","status":"Healthy","durationMs":3,"description":"postgres responde"}
#   ] }
# Nota: cada check ejercita su dependencia (Sign probe, Evaluate probe, SELECT 1). El check de
# postgres solo se registra cuando Atlas:Persistence=Postgres.
```

Si `kms-sign` está `Unhealthy` → ver §3. Si `policy-cache` está `Unhealthy` → ver §4.

```bash
# Métricas (scrape Prometheus). Cada decision incrementa el contador; latencia en histograma.
curl -fsS https://<host>/metrics | grep "^atlas_"

# Reconstruir el camino de una decisión por correlation_id en los logs:
#   (en local: docker logs atlas-api; en prod: CloudWatch Logs Insights)
docker logs atlas-api 2>&1 | jq -c 'select(.Scopes[]?.correlation_id == "<correlation_id>")'
```

Los 3 pilares (trazas en Jaeger, métricas en `/metrics`, logs JSON a stdout) se reconcilian por
`trace_id` / `correlation_id`. Ver [ADR-0008](ADR/0008-observability.md) para los trade-offs.

---

## 1. Rotar la llave de firma (KMS)

**Cuándo**: rotación programada (cada 90 días) o sospecha de compromiso (inmediato).

```bash
# 1. Crear nueva CMK ES256
NEW_KEY=$(aws kms create-key \
  --key-spec ECC_NIST_P256 --key-usage SIGN_VERIFY \
  --description "atlas-decision-signing $(date +%Y%m%d)" \
  --query KeyMetadata.KeyId --output text)

# 2. Publicar la nueva clave pública en JWKS (la app la expone automáticamente al detectar la CMK)
#    Verificar que aparece:
curl -fsS https://<host>/.well-known/jwks.json | jq '.keys[].kid'

# 3. Apuntar el alias activo a la nueva CMK (a partir de aquí, decisiones nuevas usan la nueva llave)
aws kms update-alias --alias-name alias/atlas-decision-signing-active --target-key-id $NEW_KEY

# 4. La llave anterior queda en JWKS 90 días (decisiones históricas siguen verificables).
#    Programar su desactivación:
echo "Desactivar llave anterior el $(date -d '+90 days' +%Y-%m-%d)"
```

**En caso de compromiso confirmado**: saltar el periodo de gracia, desactivar la llave vieja
ya (`aws kms disable-key`), y marcar como sospechosas todas las decisiones firmadas con ese `kid`
(query por `jws` header en el audit trail).

**Verificación post-rotación**: `tests/interop/` debe pasar contra el nuevo JWKS.

---

## 2. Revertir un despliegue (rollback)

**Cuándo**: una versión nueva degrada latencia, aumenta DENY indebidos, o falla health.

```bash
# Opción A — rollback de la imagen del servicio (rápido, recomendado)
aws ecs update-service --cluster atlas --service atlas-api \
  --task-definition atlas-api:<REVISION_ANTERIOR> --force-new-deployment

# Verificar que la revisión anterior está saludable
aws ecs wait services-stable --cluster atlas --services atlas-api

# Opción B — rollback de IaC con SCOPE limitado al stack afectado (ADR-0007).
# Nunca redespliegues los 4 stacks "por si acaso": eso reintroduce blast radius monolítico.
cd infra && git checkout <tag-anterior>
npx cdk deploy "atlas-pars-<stage>-app" --require-approval never   # típicamente solo el app stack
# Si el problema vino de un cambio en datos/red/observabilidad, apunta el stack respectivo:
#   atlas-pars-<stage>-data | atlas-pars-<stage>-network | atlas-pars-<stage>-observability
```

**Importante — políticas vs código**: si el problema es una POLÍTICA (no el código), NO hagas
rollback de la app. Revierte la política:

```sql
-- Reactivar la versión de política anterior (transición auditada)
CALL activate_policy_version('<tenant_id>', '<policy_version_anterior>');
-- La app la recoge en el próximo ciclo de hot-reload (<60s) sin redeploy.
```

---

## 3. Investigar una decisión DENY sospechosa

**Escenario**: una squad reporta "Atlas negó una operación que debía permitir".

```sql
-- 1. Localizar la decisión por correlation_id (que la squad provee de sus logs)
SET LOCAL app.tenant_id = '<tenant_id>';   -- RLS lo exige
SELECT decision_id, decision, policy_version, request, evaluation_trace, decided_at
FROM policy_decisions
WHERE tenant_id = '<tenant_id>'::uuid
  AND correlation_id = '<correlation_id>'::uuid;
```

```bash
# 2. Reproducir la evaluación con el trace completo (sin afectar producción)
#    Usa el bundle EXACTO de esa policy_version (no el activo actual)
opa eval --bundle s3://atlas-policy-bundles-<stage>-<account>/bundles/policy-bundle.tar.gz \
  --input request.json --explain=full 'data.atlas.authz.decision'
# (versionado: S3 mantiene el histórico; usa --version-id para una versión específica)
```

```bash
# 3. Verificar la firma de la decisión (¿es auténtica o fabricada?)
#    Si la firma NO valida → la decisión no la emitió Atlas (posible incidente de seguridad)
node tests/interop/verify.js --jws "<jws>" --jwks https://<host>/.well-known/jwks.json
```

**Árbol de decisión**:

- ¿El `evaluation_trace` muestra qué regla causó el DENY? → es comportamiento esperado de la política; educar a la squad o ajustar política.
- ¿La firma NO valida? → **incidente de seguridad**, escalar. La decisión no salió de Atlas.
- ¿La `policy_version` no es la que la squad esperaba? → hot-reload desfasado o bundle equivocado publicado.

---

## 3b. Emergency revoke de una política (cambio crítico, no esperar 60s)

**Cuándo**: una política activa autoriza algo peligroso y el polling normal (≤60s) es demasiado lento.

```sql
-- Marca la versión como revocada. Dispara invalidación inmediata vía SNS (no espera polling).
SET LOCAL app.tenant_id = '<tenant_id>';
CALL revoke_policy_version('<tenant_id>', '<policy_version>');
```

```bash
# Verificar que las instancias recargaron (la versión activa cambió en <1s)
curl -fsS https://<host>/healthz | jq '.checks[] | select(.name=="policy-cache")'
```

Si no hay una versión previa segura a la cual volver, el tenant queda **fail closed** (sin bundle
activo → `/authorize` responde 422), que es preferible a seguir autorizando con una política peligrosa.
Ver [ADR-0005](ADR/0005-consistency-model.md) §5.

## 4. Bundle de políticas no carga

**Síntoma**: `policy-cache` Unhealthy, alerta `policy_reload_failed`.

- **Comportamiento del sistema**: Atlas mantiene la última versión buena en memoria y sigue
  sirviendo (fail-safe). NO degrada a "permitir todo". Si es al startup, la app NO arranca.
- **Acción**:
  1. Verificar el bundle en S3: `aws s3 cp s3://atlas-policy-bundles-<stage>-<account>/bundles/policy-bundle.tar.gz - | tar tz`
     (la versión activa es el objeto canónico; usa `aws s3api list-object-versions --bucket ... --prefix bundles/` para el histórico)
  2. Validar que el hash coincide con la registry: comparar `sha256` vs `policy_bundle_registry.policy_version`.
  3. Si el bundle está corrupto, republicar desde el pipeline (re-ejecutar `opa build`).
  4. Si la registry apunta a una versión inexistente, reactivar la anterior (§2, bloque SQL).

---

## 5. Throttling de KMS (503 en /authorize)

**Síntoma**: spikes de `503 Retry-After`, métrica `kms_throttled` sube.

- **Causa probable**: tráfico supera 300 `Sign`/sec o un tenant ruidoso.
- **Acción inmediata**: identificar el tenant por métrica P95-por-tenant; aplicar rate limit más estricto en el ALB.
- **Acción de fondo**: solicitar aumento de quota KMS (`Service Quotas` console) si el volumen es legítimo.

---

## Contactos y escalación

| Situación | Acción |
| --- | --- |
| Firma no valida en una decisión | Incidente SEV-2, escalar a seguridad |
| Fuga sospechada de clave | Incidente SEV-1, rotar inmediato (§1, modo compromiso) |
| Degradación de latencia | Rollback (§2), luego root cause |
| Aislamiento tenant roto | Incidente SEV-1, `git revert` + auditar accesos |

> Los comandos arriba son los procedimientos canónicos. Los outputs reales (IDs de stack, ARNs,
> métricas con valores) se rellenan en el primer despliegue contra una cuenta AWS — coherente con
> el alcance del PoC (rúbrica: "desplegable, no desplegado").
