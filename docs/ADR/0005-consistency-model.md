# ADR-0005: Modelo de Consistencia, Fronteras Transaccionales y Contrato HTTP

- **Status**: Accepted
- **Date**: 2026-05-27
- **Authors**: Ana Karina Velez Jurado
- **Relacionado**: [ADR-0002](0002-decision-signing.md) (firma), [ADR-0003](0003-multi-tenant.md) (multi-tenant)

## Contexto

Atlas-PARS expone una API **HTTP síncrona** (`POST /authorize`) pero internamente combina
operaciones con distintas necesidades de consistencia: evaluación in-memory, firma vía KMS (red),
persistencia transaccional, y propagación a sistemas downstream.

Surge una pregunta de arquitectura que debe responderse explícitamente, no por accidente:

> **¿Qué partes del sistema son fuertemente consistentes y cuáles eventualmente consistentes?
> ¿Cómo concilia eso con un contrato HTTP request/response y con el requisito de que cada
> decisión sea auditable?**

Una respuesta descuidada produce el peor bug de este dominio: una **autorización fantasma** — el
cliente recibe `PERMIT` por HTTP, ejecuta la operación, pero la decisión nunca se registró (porque
la escritura del audit era asíncrona y falló). Eso viola el requisito central del enunciado:
"cada decisión firmada y **auditable**".

Este ADR fija las fronteras de consistencia, los límites transaccionales y el contrato de estados HTTP.

## Decisión

### 1. Mapa de consistencia (qué es fuerte y qué es eventual)

| Dato / operación | Modelo | Mecanismo | Justificación |
|---|---|---|---|
| **Decisión + audit record** | **Fuerte** | Transacción PostgreSQL, `COMMIT` antes de responder | Es el system of record. No puede existir una decisión actuable sin su registro. |
| **Hash chain del audit** | **Fuerte** (por tenant) | `pg_advisory_xact_lock` por tenant | Integridad de orden y completitud del audit |
| **Idempotencia** | **Fuerte** | Inbox `(tenant_id, idem-key)` + `request_digest`, en la misma transacción | Reintentos seguros, sin doble decisión |
| **Distribución de políticas** | **Eventual acotada** (≤60s) | Polling de `policy_bundle_registry` + emergency push | Cada decisión graba su `policy_version` exacta; la ventana es aceptable y observable |
| **Publicación a downstream** (SIEM, analytics) | **Eventual** | Outbox real (fire-and-forget vía `Channel<T>` + BackgroundService) | No crítico para la decisión; tolera retraso/reintento |

**Regla de oro**: lo que el cliente puede *actuar* (la decisión) es fuertemente consistente. Lo que
es *observación posterior* (analytics, SIEM) es eventual. Nunca al revés.

### 2. Frontera transaccional de `POST /authorize`

Orden exacto de operaciones (ver secuencia en [ARCHITECTURE.md](../ARCHITECTURE.md)):

```text
1. Validar JWT, extraer tenant_id, correlation_id      (sin estado)
2. Calcular request_digest = sha256(canonical_request)
3. Consultar inbox (tenant_id, idem-key):
     - existe + digest igual  → devolver decisión cacheada (idempotente)   [FIN]
     - existe + digest distinto → 409 Conflict                              [FIN]
     - no existe → continuar
4. Evaluar política con OPA (in-memory)                 → decision + trace
5. Firmar JWS con KMS                                    → jws   [FUERA de la transacción/lock]
   ── inicio TRANSACCIÓN ───────────────────────────────────────────────
6. SET LOCAL app.tenant_id
7. pg_advisory_xact_lock(tenant)                        [sección crítica corta]
8. leer previous_decision_hash del tenant
9. decision_hash = sha256(jws ‖ previous_decision_hash)
10. INSERT en policy_decisions (append-only)
11. INSERT en inbox (tenant_id, idem-key, request_digest, decision_id)
12. COMMIT                                              → la decisión YA es auditable
   ── fin TRANSACCIÓN ──────────────────────────────────────────────────
13. (async, fuera de la respuesta) publicar evento a downstream
14. Responder 200 con { decision, jws, policyVersion, decisionId }
```

**Invariante**: si el paso 12 (COMMIT) no ocurre, NO se llega al paso 14. El cliente nunca recibe
`PERMIT` para una decisión no persistida. **Fail closed**: cualquier error entre 4 y 12 → rollback +
respuesta de error (no decisión).

La firma KMS (paso 5) ocurre **antes** de la transacción para no mantener abierto el advisory lock
durante la llamada de red lenta a KMS. Esto exige que el JWS NO incluya `previous_decision_hash`
(ver [ADR-0002](0002-decision-signing.md)).

### 3. Contrato de estados HTTP (control de estatus explícito)

Las decisiones de autorización **no son errores HTTP**. `PERMIT`, `DENY` y `CHALLENGE` son
resultados válidos → todos `200 OK` con la decisión en el body. Los códigos de error se reservan
para fallas de protocolo/sistema:

| HTTP | Cuándo | Body |
|---|---|---|
| `200 OK` | Decisión emitida (PERMIT/DENY/CHALLENGE) | `{ decision, jws, policyVersion, decisionId }` |
| `400 Bad Request` | Request malformado (DTO inválido) | problema (RFC 7807) |
| `401 Unauthorized` | JWT ausente, expirado o inválido | problema |
| `403 Forbidden` | JWT válido pero sin scope (ej. `/explain` sin `atlas:explain`) | problema |
| `409 Conflict` | Idempotency-Key reusada con request distinto | problema |
| `422 Unprocessable` | No hay bundle de política activo para el tenant (fail closed, no PERMIT) | problema |
| `429 Too Many Requests` | Rate limit por tenant excedido | `Retry-After` |
| `503 Service Unavailable` | KMS throttled / downstream crítico no disponible | `Retry-After` |

`DENY` por política devuelve `200`, no `403`. La distinción importa: `403` significa "no pude
decidir por falta de permiso del caller"; `200 + DENY` significa "decidí, y la respuesta es no".

### 4. Semántica de `CHALLENGE` (stateless)

`CHALLENGE` significa "requiere verificación adicional (step-up) antes de poder decidir PERMIT/DENY".
Lo modelamos **sin estado de servidor**:

```text
1. POST /authorize → 200 { decision: "CHALLENGE",
                            challenge: { id, type: "mfa|stepup", reason, expiresAt },
                            jws }
2. El cliente realiza el step-up (MFA) contra su IdP.
3. El cliente RE-LLAMA POST /authorize con el mismo request + context.challengeProof
   (token firmado por el IdP que prueba el step-up).
4. Atlas evalúa de nuevo; la política ahora ve challengeProof presente → PERMIT/DENY.
```

**Por qué stateless**: Atlas no guarda sesiones de challenge → escala horizontalmente sin estado
compartido, sin TTLs en memoria, sin sticky sessions. El `challenge.id` es trazable en el audit
(la decisión CHALLENGE también se firma y registra), pero la "prueba" vive en el JWT del IdP, no en
Atlas. La re-autorización es una request nueva e idempotente con su propia idem-key.

### 5. Consistencia eventual de políticas + emergency revoke

La distribución de bundles es eventual (polling cada 60s desde la registry). Implicaciones:

- Durante ≤60s tras publicar una política nueva, distintas instancias pueden evaluar versiones
  distintas. **Aceptable** porque cada decisión registra su `policy_version` exacta — el audit es
  inequívoco sobre qué versión aplicó.
- **Para cambios críticos** (revocar una política que autoriza algo peligroso) 60s puede ser mucho.
  Path de **emergency revoke**: marcar la versión como `revoked` en la registry dispara una
  invalidación inmediata (SNS → las instancias recargan al instante, no esperan el polling).
  Documentado en [RUNBOOK.md](../RUNBOOK.md).

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| **Audit asíncrono (fire-and-forget)** para minimizar latencia | Produce autorizaciones fantasma: decisión actuada sin registro. Viola "auditable". Rechazado. |
| **Two-phase commit** entre DB y KMS | Sobreingeniería. KMS no participa en 2PC; resolvemos firmando antes del COMMIT y haciendo fail-closed si la persistencia falla. |
| **Saga / compensación** para la decisión | No aplica: la decisión es una sola escritura transaccional local, no un flujo distribuido. |
| **`CHALLENGE` con estado de sesión en servidor** | Rompe el statelessness, exige store de sesiones + TTLs + sticky sessions. El modelo stateless con prueba en JWT es más simple y escala mejor. |

## Consecuencias

### Positivas

- **No hay autorizaciones fantasma**: toda decisión devuelta está auditada (commit antes de responder).
- **Contrato HTTP sin ambigüedad**: PERMIT/DENY/CHALLENGE = 200; errores mapeados explícitamente.
- **Stateless**: sin estado de sesión, escala horizontal trivial.
- **Fronteras de consistencia explícitas**: defendibles y verificables, no accidentales.
- **Throughput**: firma fuera del lock → ~200–500 req/s por tenant (vs ~10–30 si KMS estuviera dentro del lock).

### Negativas

- **Latencia incluye el DB write**: el COMMIT está en el hot path (~3–8 ms). Aceptable: el driver real es KMS (~30–100 ms), no el DB. Budget P95 ≈ 103 ms, dentro de 150 ms.
- **Ventana de inconsistencia de políticas (≤60s)**: mitigada con emergency revoke para lo crítico.
- **El cliente debe manejar 409 y reintentos con la misma idem-key**: se documenta en la guía de integración.
- **Acoplamiento DB-en-el-path**: si Postgres está caído, `/authorize` falla (503). Es correcto: sin poder auditar, NO debemos autorizar (fail closed). La disponibilidad de la decisión está atada a la disponibilidad del audit, por diseño.

## Modelo de latencia (presupuesto P95 < 150 ms)

| Etapa | Latencia típica | ¿En hot path? |
|---|---|---|
| Validación JWT + digest | <1 ms | Sí |
| Lookup inbox | ~2 ms | Sí |
| Evaluación OPA (WASM) | 1–5 ms | Sí |
| **Firma KMS (ES256)** | **30–100 ms** | Sí (driver dominante) |
| Transacción DB (lock + insert + commit) | 3–8 ms | Sí |
| Red (cliente↔ALB↔app) | ~10 ms | Sí |
| Publicación downstream | n/a | **No** (async) |
| **Total P95 estimado** | **~103 ms** | dentro de budget |

> El número de KMS debe validarse empíricamente con NBomber (ver [ADR-0002](0002-decision-signing.md)).
> Si KMS supera lo estimado, el budget se renegocia hacia ~200 ms o se aplican las optimizaciones de
> firma documentadas en ADR-0002 (session tokens / sub-CA). No inflamos el número para que "quepa".

## Cómo verificamos esta decisión

- **Test `NoPhantomAuthorizationTests`**: si el INSERT en `policy_decisions` falla (simulado), la
  respuesta es error (503/500), NUNCA 200+PERMIT.
- **Test `IdempotencyConflictTests`**: misma idem-key con body distinto → 409.
- **Test `HttpStatusContractTests`**: cada condición mapea al código correcto; DENY = 200, no 403.
- **Test `ChallengeRoundTripTests`**: CHALLENGE → step-up → re-authorize con challengeProof → PERMIT.
- **Test `EmergencyRevokeTests`**: marcar versión `revoked` invalida el bundle en <1s (no espera 60s).
- **Test de carga (NBomber)**: valida el modelo de latencia con KMS real (Free Trial) o LocalStack.

## Referencias

- [RFC 7807 — Problem Details for HTTP APIs](https://datatracker.ietf.org/doc/html/rfc7807)
- [ADR-0002](0002-decision-signing.md) — firma fuera del lock, JWS sin previous_hash
- [ADR-0003](0003-multi-tenant.md) §8 — hash chain y advisory lock por tenant
- [ARCHITECTURE.md](../ARCHITECTURE.md) — diagrama de secuencia actualizado
- Patrón Inbox/Outbox: el audit es system-of-record (síncrono); el outbox real es solo para downstream
