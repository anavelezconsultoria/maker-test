# ADR-0003: Estrategia Multi-Tenant — Shared Schema con tenant_id, RLS y hash chain por tenant

- **Status**: Accepted
- **Date**: 2026-05-27
- **Authors**: Ana Karina Velez Jurado
- **Supersedes**: —
- **Superseded by**: —

## Contexto

El enunciado define dos requisitos multi-tenant en distintas secciones:

> Sección 1: *"Ser multi-tenant y desplegable de forma autónoma por cada squad."*
> Rúbrica Infra (#1): *"multi-tenant viable"*

Atlas-PARS servirá decisiones de autorización a N squads simultáneamente. Cada squad opera su propia base de políticas, su propio audit log y debe estar aislado del resto:

- **Aislamiento de datos**: una squad NO debe ver decisiones, políticas ni configuración de otra.
- **Aislamiento criptográfico**: la firma de una decisión debe ser inválida si se intenta presentar en otro tenant.
- **Aislamiento operativo**: idealmente, fallos o picos de carga en un tenant no degradan a otros (objetivo aspiracional para PoC; documentamos path).
- **Integridad por tenant**: el hash chain del audit log debe ser verificable independientemente por cada tenant.

Se evaluaron tres patrones canónicos:

| Patrón | Aislamiento | Costo | Complejidad operativa | Noisy neighbor |
|---|---|---|---|---|
| **Database-per-tenant** | Máximo (instancia DB separada) | Alto (N × precio RDS) | Alta (N migraciones, N backups) | Eliminado |
| **Schema-per-tenant** (1 DB, N schemas) | Alto (DB ACLs) | Medio (1 instancia, N schemas) | Media (N migraciones en paralelo) | Mitigado |
| **Shared schema + tenant_id + RLS** | Lógico (DB engine) | Bajo (1 instancia, 1 schema) | Baja (1 migración) | Presente |

Adicionalmente, debemos decidir cómo el `tenant_id` participa en la firma de decisiones (ver ADR-0002) y cómo se mantiene la integridad del audit log por tenant.

## Decisión

**Adoptamos shared schema con columna `tenant_id` + Row Level Security (RLS) en PostgreSQL + hash chain segmentado por tenant en `policy_decisions`.**

### Decisiones derivadas

1. **Columna `tenant_id UUID NOT NULL`** en toda tabla que contenga datos multi-tenant (`policy_decisions`, `policies`, `authorization_requests_inbox`).

2. **RLS habilitada y forzada** a nivel DB:

   ```sql
   ALTER TABLE policy_decisions ENABLE ROW LEVEL SECURITY;
   ALTER TABLE policy_decisions FORCE ROW LEVEL SECURITY;

   CREATE POLICY tenant_isolation ON policy_decisions
     USING (tenant_id = current_setting('app.tenant_id', true)::uuid);
   ```

3. **Rol de aplicación sin BYPASSRLS** + ownership separado:

   ```sql
   -- Owner es un rol distinto al rol de aplicación. CRÍTICO: FORCE RLS solo afecta a owners.
   CREATE ROLE atlas_owner;
   CREATE ROLE atlas_app LOGIN PASSWORD '...' NOBYPASSRLS;
   ALTER TABLE policy_decisions OWNER TO atlas_owner;
   GRANT SELECT, INSERT ON policy_decisions TO atlas_app;
   REVOKE UPDATE, DELETE ON policy_decisions FROM atlas_app;  -- append-only
   ```

4. **Composite indexes con `tenant_id` como columna LÍDER** (regla operativa explícita — gap #1 en performance RLS multi-tenant):

   ```sql
   -- BIEN: tenant_id PRIMERO, después columnas de filtro/orden
   CREATE INDEX idx_decisions_tenant_decided ON policy_decisions(tenant_id, decided_at DESC);
   CREATE INDEX idx_decisions_tenant_corr    ON policy_decisions(tenant_id, correlation_id);
   CREATE INDEX idx_decisions_tenant_chain   ON policy_decisions(tenant_id, decided_at) INCLUDE (previous_decision_hash);

   -- MAL: sin tenant_id líder, RLS hace full scan
   -- CREATE INDEX idx_decisions_decided ON policy_decisions(decided_at);  -- ANTI-PATTERN
   ```

   Justificación: PostgreSQL RLS añade `WHERE tenant_id = ?` a toda query. Sin índice con `tenant_id` líder, el planner hace full scan + filter. La consultoría recurrente reporta este como el **#1 performance killer en RLS multi-tenant** ([TechBuddies RLS guide](https://www.techbuddies.io/2026/02/04/how-to-implement-postgresql-row-level-security-for-multi-tenant-saas-2/)).

5. **pgbouncer en `transaction` mode — REQUISITO DURO de día 1, NO mejora futura**:

   ```ini
   ; pgbouncer.ini
   pool_mode = transaction   ; NO 'session'. NO 'statement'.
   ```

   **Por qué es crítico**: nuestro mecanismo de aislamiento depende de `SET LOCAL app.tenant_id` al inicio de cada transacción. `SET LOCAL` solo vive durante la transacción. En modo `session`, la misma conexión sirve a múltiples requests; si una request olvida `SET LOCAL`, la siguiente request **ve el contexto del tenant anterior** = data leak silencioso.

   **Hardening adicional**: middleware `TenantContextMiddleware` aborta el request (HTTP 500) si la transacción no se inicia o si `SET LOCAL` falla. No hay path de código que ejecute queries sin tenant_id establecido.

6. **Set tenant context per request** vía `SET LOCAL app.tenant_id = '<uuid>'` al inicio de cada transacción HTTP. Implementado en `TenantContextMiddleware` antes de cualquier query. La transacción muere → el contexto muere. Si el middleware no se ejecutó, RLS evalúa `current_setting('app.tenant_id', true)::uuid` como NULL → ninguna fila coincide → fail closed.

7. **`tenant_id` dentro del JWS firmado** (ver ADR-0002). Una decisión de Tenant A presentada para verificación en Tenant B falla porque el verificador valida que `payload.tenant_id == requested_tenant_id`.

8. **Hash chain segmentado por tenant + serialización contra race condition**:

   ```sql
   previous_decision_hash TEXT NOT NULL DEFAULT '0000000000000000000000000000000000000000000000000000000000000000'
   ```

   **Race condition documentada**: dos inserciones concurrentes para el mismo tenant leen `last_decision_hash = H5`, ambas insertan con `previous_decision_hash = H5`. La cadena bifurca → verificación falla → falso positivo de "tampering".

   **Mitigación obligatoria**: la firma KMS se computa **ANTES** de la transacción (fuera del lock — el JWS no depende del `previous_decision_hash`, ver [ADR-0002](0002-decision-signing.md)). El lock solo cubre la sección crítica rápida:

   ```sql
   -- (Fuera de la transacción y del lock: ya tenemos el JWS firmado por KMS)
   BEGIN;
   SET LOCAL app.tenant_id = '<tenant_uuid>';
   -- Lock pesimista al "tail" del chain por tenant. pg_advisory_xact_lock se libera al COMMIT.
   -- Es un XACT lock (no session): compatible con pgbouncer transaction mode.
   SELECT pg_advisory_xact_lock(hashtext('decision_chain:' || current_setting('app.tenant_id')));
   -- Lee el último hash de forma serializada:
   SELECT decision_hash
     FROM policy_decisions
     WHERE tenant_id = current_setting('app.tenant_id')::uuid
     ORDER BY decided_at DESC, decision_id DESC
     LIMIT 1;
   -- decision_hash = sha256(jws ‖ previous_decision_hash). Inserta append-only.
   INSERT INTO policy_decisions (...) VALUES (...);
   COMMIT;
   ```

   **Alcance del lock (crítico para throughput)**: el `pg_advisory_xact_lock` serializa SOLO el INSERT del mismo tenant (~3 ms), NO la firma KMS (~30–100 ms) que ocurre antes y fuera del lock. Sin este desacople, el throughput por tenant sería ~10–30 req/s (limitado por KMS dentro del lock); con él, ~200–500 req/s. Tenants distintos nunca se bloquean entre sí. Documentado en `RUNBOOK.md` y [ADR-0005](0005-consistency-model.md).

9. **`Idempotency-Key` namespaced por tenant + validación de request_digest**: la PK del inbox es `(tenant_id, idempotency_key)`, no solo `idempotency_key`. Dos tenants pueden reutilizar el mismo idempotency key sin colisión.

   **Protección contra reuso indebido**: el inbox guarda `request_digest = sha256(canonical_request)`. Al recibir un request con una key ya vista:
   - Si `request_digest` coincide → devuelve la decisión firmada cacheada (idempotencia correcta, seguro ante reintentos).
   - Si `request_digest` **difiere** → `409 Conflict`. La misma key con cuerpo distinto es un bug del cliente o un ataque; NO devolvemos una decisión que no corresponde al request.

   ```sql
   CREATE TABLE authorization_requests_inbox (
     tenant_id UUID NOT NULL,
     idempotency_key TEXT NOT NULL,
     request_digest TEXT NOT NULL,
     decision_id UUID NOT NULL,
     created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
     PRIMARY KEY (tenant_id, idempotency_key)
   );
   ```

## Razones para descartar las alternativas

### Database-per-tenant
**Máximo aislamiento, costo prohibitivo**. Para Atlas-PARS con N squads internas:
- Costo RDS: ~USD 15/mes por tenant en `db.t4g.micro` × N tenants. A 20 squads → USD 300/mes solo en DB para un servicio interno.
- Operativamente: cada migración debe ejecutarse N veces. Pipeline CI/CD se complica con state per-tenant.
- Recuperación de desastre: N backups que coordinar.

Pertinente solo si: un cliente externo regulado (banca, salud) exige aislamiento físico. No es el caso en PoC.

### Schema-per-tenant
**Buen aislamiento, complejidad operativa media**. Patrón usado en multi-tenant SaaS clásico.
- Migraciones: cada nueva tabla/columna debe aplicarse a N schemas. Riesgo de drift.
- Connection pooling: el `search_path` debe cambiar por request, similar overhead a RLS pero menos auditable.
- Aislamiento: schemas separados son DB-engine-enforced, similar a RLS pero más rígido.
- Crece linealmente con tenants: con 200 squads, 200 schemas son un dolor de mantenimiento.

Lo descartamos para PoC pero **documentamos el path**: si alguna squad regulada exige aislamiento físico mayor, podemos migrar específicamente ese tenant a su propio schema o DB, manteniendo el resto en shared. La columna `tenant_id` no se va; solo cambia el routing.

### Shared schema sin RLS
La opción "barata": tenant_id en cada query, validado en código. **Descartada por defense-in-depth**:
- Un bug en una query (olvido del `WHERE tenant_id = X`) → leak cross-tenant inmediato.
- Un endpoint nuevo con auth defectuoso → leak.
- Un junior dev que no conoce el patrón → leak.
- Auditoría requiere revisar 100% del código.

RLS pone la verificación en el DB engine. **El DB engine no olvida `WHERE tenant_id`**. Si la app olvida `SET LOCAL app.tenant_id`, la query devuelve cero filas — falla cerrada, no abierta.

## Consecuencias

### Positivas

- **Costo mínimo**: 1 instancia RDS, 1 schema, 1 migración. PoC barato, escalable.
- **Defense-in-depth**: aislamiento enforced por DB engine. Bugs de aplicación no rompen aislamiento.
- **Cross-validation criptográfica**: `tenant_id` firmado + verificación contextual previene reuso de decisiones entre tenants.
- **Audit verificable por tenant**: hash chain segmentado. Cada squad puede validar la integridad de su propio audit log sin acceder al de otros.
- **Migration path documentado**: shared → schema-per-tenant → database-per-tenant es una progresión, no un rewrite. La columna `tenant_id` queda; solo cambia el routing.

### Negativas

- **Noisy neighbor**: una squad con 10M decisiones/día puede degradar latencia para una squad con 100/día. **Mitigaciones**:
  - pgbouncer en `transaction` mode con `max_client_conn` global y `default_pool_size` per database (documentado en `deploy/pgbouncer.ini`).
  - Particionamiento declarativo de `policy_decisions` por `tenant_id` cuando volumen lo justifique. Documentado en runbook.
  - `statement_timeout = '500ms'` a nivel de rol `atlas_app` para que queries patológicas de un tenant no acumulen locks.
  - Métricas per-tenant en OpenTelemetry: P95 etiquetado por `tenant_id` para detectar degradación.
- **RLS performance overhead**: típicamente 3–10% en queries con índices correctos; hasta 100× sin composite index con `tenant_id` líder. Mitigación: ver decisión derivada #4. Tests de performance con tenant simulado validan el costo.
- **Connection pool checkout state leaks**: aunque usamos `SET LOCAL`, defense-in-depth adicional vía `server_reset_query = DISCARD ALL` en pgbouncer asegura limpieza al return-to-pool. Si `SET LOCAL` no se aplicó → query falla cerrada (RLS sin tenant_id = 0 rows). Falla aceptable, documentada y testeada.
- **Setup más sutil**: el `SET LOCAL` debe estar en middleware. Bug ahí = problema visible inmediatamente (no leak, sino "no veo nada"). Test E2E lo cubre.
- **Backup/restore granular más complejo**: restaurar solo un tenant requiere `pg_dump --table` con filtros o procedimientos. Documentado en runbook.
- **Compliance / data residency**: shared schema implica que datos de tenants de jurisdicciones distintas viven en la misma instancia/región. Si un tenant futuro exige residencia en UE, no podemos servirlo con esta arquitectura sin extender. ADR documenta el migration path; PoC no cubre este escenario.

## Cómo verificamos esta decisión

- **Test E2E `MultiTenantIsolationTests`**:
  1. Inserta decisión en Tenant A.
  2. Configura contexto de Tenant B.
  3. Verifica que `SELECT * FROM policy_decisions` devuelve 0 filas (RLS funciona).
  4. Verifica que la decisión firmada de A presentada con `tenant_id=B` para verificación es rechazada.
- **Test E2E `MissingTenantContextFailsClosed`**:
  1. Ejecuta query sin `SET LOCAL app.tenant_id` (simulando middleware que falla).
  2. Verifica que la respuesta es 0 filas, NUNCA filas de otro tenant.
  3. Verifica que la inserción sin contexto falla (no inserta con `tenant_id = NULL`).
- **Test E2E `HashChainConcurrencyTests`** (cubre el race condition):
  1. Lanza 100 inserciones concurrentes para el mismo tenant.
  2. Verifica que las 100 quedan en cadena correcta (cada `previous_decision_hash` apunta a una decisión que existe).
  3. Verifica que NO hay duplicación de `previous_decision_hash` (la serialización funciona).
- **Test E2E `HashChainPerTenantTests`**:
  1. Inserta 3 decisiones en Tenant A y 3 en Tenant B intercaladas.
  2. Verifica cada cadena por separado.
  3. Manipula una decisión en la BD → verificación de cadena falla con error específico.
- **Tests con `pgTAP`** (en `tests/db/`) — gap recomendado por la industria para validar RLS:
  - `01_rls_enabled.sql`: toda tabla multi-tenant tiene RLS habilitada Y forzada.
  - `02_owner_is_separate.sql`: el owner de tablas multi-tenant NO es `atlas_app`.
  - `03_atlas_app_has_no_bypass.sql`: rol `atlas_app` no tiene `BYPASSRLS`.
  - `04_indexes_lead_with_tenant.sql`: todos los índices en tablas multi-tenant comienzan por `tenant_id`.
- **Test unitario `TenantContextMiddlewareTests`**: valida que el middleware rechaza requests sin `tenant_id` válido en el JWT y aborta antes de cualquier query.
- **Audit periódico** (documentado en runbook): script CI ejecuta los pgTAP semanalmente contra production-snapshot. Regresiones se notifican al canal `#sec-data-isolation`.

## Lo que NO hacemos (y por qué)

- **No usamos schema-per-tenant**: documentado arriba.
- **No usamos `pg_namespace` tricks** para aislar conexiones: añade complejidad sin beneficio sobre RLS.
- **No usamos un encryption key per tenant** para audit logs: el JWS único firmado por Atlas (con `tenant_id` dentro del payload) ya da no-repudio y aislamiento criptográfico. KMS per-tenant agregaría USD/mes por tenant sin ganancia clara en PoC.
- **No exponemos `tenant_id` en la URL** (`/tenants/{tenantId}/authorize`): el `tenant_id` viene del JWT del caller (Cognito custom claim o equivalente). Esto previene que un caller fabrique requests cross-tenant aunque su token sea para otro tenant.

## Referencias

- [PostgreSQL Row Security Policies](https://www.postgresql.org/docs/16/ddl-rowsecurity.html)
- [AWS RDS — Multi-tenant data isolation with PostgreSQL RLS](https://aws.amazon.com/blogs/database/multi-tenant-data-isolation-with-postgresql-row-level-security/)
- [How to Implement PostgreSQL Row Level Security for Multi-tenant SaaS — TechBuddies 2026](https://www.techbuddies.io/2026/02/04/how-to-implement-postgresql-row-level-security-for-multi-tenant-saas-2/) — fuente del "composite index con tenant_id líder" como #1 performance killer
- [PgBouncer at Scale: 10K+ Connections Multi-Tenant Postgres — DZone](https://dzone.com/articles/database-connection-pooling-at-scale-pgbouncer-mul) — patrones de pooling
- [pgTAP](https://pgtap.org/) — framework de testing dentro de PostgreSQL para validar RLS en CI
- [Building Multi-Tenant Row-Level Security in PostgreSQL — DEV Community](https://dev.to/uaslimcreate/building-multi-tenant-row-level-security-in-postgresql-a-production-pattern-4n2k) — patrón de production
- ADR-0002 (Decision Signing) — cómo `tenant_id` participa en la firma
