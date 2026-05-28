# ADR-0002: Firma criptográfica de decisiones — JWS ES256 con AWS KMS

- **Status**: Accepted
- **Date**: 2026-05-27
- **Authors**: Ana Karina Velez Jurado
- **Supersedes**: —
- **Superseded by**: —

## Contexto

El enunciado exige "trazabilidad criptográfica (cada decisión firmada y auditable)". Cualquier consumidor de una decisión Atlas debe poder verificar criptográficamente que:

1. **Autenticidad**: la decisión fue emitida por Atlas y no fabricada por un atacante.
2. **Integridad**: la decisión no fue modificada después de la emisión.
3. **No-repudio**: Atlas no puede negar haber emitido una decisión específica.

Restricciones adicionales:

- **Latencia**: la firma debe caber en el budget de P95 < 150 ms. **Realidad documentada**: AWS KMS `Sign` con `ECC_NIST_P256` reporta latencias de 30–100+ ms en P99 según [AWS re:Post](https://repost.aws/questions/QUPEubdAqrSnSLm-38Vjyqpw/kms-signing-performance-with-asymmetric-ecc-nist-p256-key-is-slow). Esto es un constraint duro, no un detalle.
- **Throughput**: AWS KMS impone quota por defecto de 300 req/sec para operaciones `Sign` asimétricas en `us-east-1`. Superable con quota request, pero hay que diseñar para esto.
- **Verificación a escala**: terceros que verifican decisiones NO deben llamar a KMS (latencia + quota + permisos). Patrón AWS-recomendado: [verificar offline con clave pública cacheada](https://aws.amazon.com/blogs/security/how-to-verify-aws-kms-signatures-in-decoupled-architectures-at-scale/).
- **Rotación de llaves**: la prueba pide un runbook que describa cómo rotar llaves.
- **KMS simulado**: el enunciado lo permite explícitamente; no se requiere KMS real para PoC, pero el diseño debe ser desplegable a KMS real.
- **Rúbrica**: bandera roja explícita contra "criptografía rolled-your-own sin justificación extraordinaria".

Se evaluaron cuatro mecanismos de firma:

| Mecanismo | Estándar | Tipo | Verificación 3rd party | .NET ecosystem | Vulnerabilidades conocidas |
|---|---|---|---|---|---|
| **JWS (RFC 7515) con ES256** | IETF JOSE | Asimétrico (ECDSA P-256) | Sí (clave pública) | Maduro (`Microsoft.IdentityModel.JsonWebTokens`) | Algorithm confusion (mitigable) |
| **JWS con RS256** | Igual | Asimétrico (RSA-2048) | Sí | Maduro | Igual + firmas 4x más grandes |
| **PASETO v4** | IETF draft / paragonie | Asimétrico (Ed25519) | Sí | Comunidad (`Paseto.NET`) | Diseño elimina algorithm confusion |
| **HMAC-SHA256** | RFC 2104 | Simétrico | No (clave compartida) | Trivial | Compromiso de cualquier verificador compromete todos |

## Decisión

**Adoptamos JWS detached payload con `alg=ES256` (ECDSA sobre curva P-256). La clave privada vive en AWS KMS (Customer Managed Key, `KeySpec=ECC_NIST_P256`, `KeyUsage=SIGN_VERIFY`). La librería de firma/verificación es `Microsoft.IdentityModel.JsonWebTokens`.**

Detalles operativos:

- **Payload firmado** (`JWS Payload`):
  ```json
  {
    "decision_id": "uuid",
    "tenant_id": "uuid",
    "policy_version": "sha256:abc...",
    "decision": "PERMIT|DENY|CHALLENGE",
    "request_digest": "sha256(canonical_request_json)",
    "decided_at": "2026-05-27T15:30:00Z"
  }
  ```
- **Separación firma vs hash chain** (decisión de diseño deliberada): el JWS firma **el contenido de la decisión**, NO el `previous_decision_hash`. Son dos garantías ortogonales:
  - **Firma JWS** = autenticidad e integridad de *cada* decisión individual (¿la emitió Atlas? ¿fue alterada?).
  - **Hash chain** (`decision_hash = sha256(jws ‖ previous_decision_hash)`, ver ADR-0003) = integridad del *orden y completitud* del audit (¿se borró, insertó o reordenó alguna decisión?).

  **Por qué se separan**: si firmáramos `previous_decision_hash` dentro del JWS, la firma (KMS, ~30–100 ms) tendría que ejecutarse *dentro* del advisory lock por tenant que serializa el hash chain → throughput por tenant de ~10–30 req/s. Al desacoplar, la firma KMS ocurre **fuera** del lock; el lock solo cubre el INSERT rápido (~3 ms) → throughput por tenant ~200–500 req/s. Ver el análisis de concurrencia en [ADR-0003](0003-multi-tenant.md) §8 y el modelo de latencia en [ADR-0005](0005-consistency-model.md).
- **Header fijo**: `{"alg":"ES256","typ":"atlas-decision+jws","kid":"<kms-key-id>"}`
- **Verificación**: rechaza cualquier `alg ≠ ES256`, valida `kid` contra una allowlist explícita, valida `typ`.
- **KMS local (PoC)**: abstracción `IKeyProvider` con dos implementaciones:
  - `KmsKeyProvider`: usa AWS KMS `Sign` API en prod
  - `LocalEcdsaKeyProvider`: genera clave en `System.Security.Cryptography.ECDsa` al startup, guarda PEM en `./local/keys/` (gitignored)
- **Distribución de clave pública (JWKS)**: la app expone `GET /.well-known/jwks.json` que devuelve la clave pública en formato JWK Set, incluyendo claves rotadas con expiración aún válida. Patrón estándar (Auth0, Cognito, Okta). Permite verificación offline a terceros sin llamar a KMS — alineado con el [patrón AWS recomendado](https://aws.amazon.com/blogs/security/how-to-verify-aws-kms-signatures-in-decoupled-architectures-at-scale/).
  - **Caching del lado cliente**: los consumidores cachean el JWKS (TTL recomendado 1h vía `Cache-Control`). Ante una rotación, un cliente con JWKS stale verá un `kid` desconocido en una decisión nueva → **debe refrescar el JWKS y reintentar la verificación** antes de rechazar la firma. Esta regla se documenta en el SDK/guía de verificación entregada a consumidores (ver RUNBOOK).
- **Quota y throttling**: AWS KMS impone 300 req/sec por defecto en `Sign` asimétrico (`us-east-1`). Estrategia:
  - PoC: 300/sec es ~25M decisiones/día, suficiente para el alcance.
  - Producción: ticket de quota request a AWS si volumen real lo justifica (documentado en runbook).
  - Cliente KMS con backoff exponencial + circuit breaker. Bajo throttling sostenido, el endpoint `/authorize` responde `503 Retry-After`. NO firma con clave alternativa silenciosamente.
- **Fallback ante outage KMS regional**: KMS no es multi-region por defecto. Plan:
  - PoC: ninguno (acepta dependencia single-region, documentado).
  - Producción: KMS multi-region keys (replica en `us-west-2`) + lógica de failover documentada en runbook. Las decisiones firmadas en una región son verificables en la otra (mismo `kid`).
- **Rotación**: KMS soporta alias (`alias/atlas-decision-signing-active`). Operación de rotación:
  1. Crear nueva CMK con nuevo `kid` (timestamp-based).
  2. Publicar nueva clave pública en JWKS endpoint con `expires_at: never`. Clientes ya pueden verificar firmas nuevas.
  3. Swap del alias `alias/atlas-decision-signing-active` a la nueva CMK. A partir de aquí toda decisión nueva usa la nueva clave.
  4. La clave anterior queda en JWKS con `expires_at = now + 90 días`. Decisiones históricas siguen verificables.
  5. Después de 90 días, la clave vieja se elimina del JWKS pero la CMK queda en KMS con `KeyState=Disabled` para audit forense.
  Runbook documenta el procedimiento con simulacro mensual.

## Razones para descartar las alternativas

### JWS con RS256
Equivalente en seguridad a ES256 cuando se usa RSA-2048+. **Descartado porque**:
- Firma de 256 bytes vs 64 bytes (ES256). El audit log crece 4x.
- Verificación ~4x más lenta. En endpoint de verificación de terceros, ES256 escala mejor.
- KMS cobra igual por `Sign` independiente del algoritmo, pero el tamaño de payload en S3/Postgres importa a escala.

### PASETO v4
**Crypto superior**: por diseño elimina algorithm confusion (no hay campo `alg` cuestionable; la versión del token define el algoritmo). Si arrancáramos un proyecto greenfield sin restricciones de ecosistema, sería mi primera elección.

**Descartado porque**:
- Ecosistema .NET: 2 librerías mantenidas, una con último commit hace 14 meses. JWS tiene ~15 librerías mantenidas con releases mensuales.
- Adopción industrial: JWS es lo que Stripe, Auth0, Okta firman. Un cliente que verifica decisiones Atlas ya tiene una librería JWS — no tendrá una PASETO.
- Riesgo de "biblioteca abandonada" durante el ciclo de vida de Atlas-PARS.

Mitigamos el principal defecto de JWS (algorithm confusion) con validación estricta en código + test unitario explícito (`PolicyEvaluatorAlgConfusionTests`).

### HMAC-SHA256
Simétrico. Quien verifica también puede firmar. **Descartado por modelo de confianza**:
- Multi-tenant: cada squad que consume Atlas tendría que recibir la clave compartida. Una compromiso → todo Atlas comprometido.
- Sin no-repudio: Atlas no puede demostrar criptográficamente que emitió una decisión si comparte la clave de verificación.
- Único caso de uso aceptable de HMAC sería sesión efímera entre dos componentes confiables. No es el caso.

## Consecuencias

### Positivas

- **Estándar universal**: cualquier cliente puede verificar con su librería JWS preferida. No exigimos al consumidor instalar nada de Atlas.
- **No-repudio**: la clave privada nunca sale de KMS. Atlas no puede negar haber firmado.
- **Tamaño compacto**: firma de 64 bytes + header/payload base64 → JWS típico < 600 bytes.
- **Rotación auditable**: KMS log de uso (CloudTrail) permite responder "¿quién firmó qué cuándo?".
- **KMS real ≈ KMS local**: la abstracción `IKeyProvider` mantiene el dev loop rápido sin pagar KMS.

### Negativas

- **Algorithm confusion**: la vulnerabilidad clásica de JWS es aceptar `alg: none` o `alg: HS256` cuando esperabas `ES256`. **Mitigaciones obligatorias** (documentadas y testeadas):
  1. Verificador hardcodea `alg = ES256`. Cualquier otro valor → rechazo.
  2. Test unitario `Rejects_alg_none.cs` que falsifica un JWS con `alg=none` y verifica que el verificador lo rechaza.
  3. Test unitario `Rejects_alg_HS256.cs` que falsifica con HMAC y verifica rechazo.
- **Latencia real de KMS `Sign` con ECC_NIST_P256**: documentada en 30–100+ ms P99 (ver [AWS re:Post](https://repost.aws/questions/QUPEubdAqrSnSLm-38Vjyqpw/kms-signing-performance-with-asymmetric-ecc-nist-p256-key-is-slow)). Esto consume gran parte del budget P95<150 ms. **Mitigaciones honestas, no cosméticas**:
  - **PoC**: aceptamos el costo. Budget P95 efectivo se redistribuye: red ~10 ms + OPA eval ~5 ms + KMS sign ~80 ms + DB write async (no cuenta) = ~95 ms P95, todavía dentro del budget. Documentado.
  - **Producción a escala**: opciones documentadas para reevaluación, no incorporadas en PoC:
    - (a) Pre-firmar batches de "session tokens" con TTL corto, evitando KMS por request.
    - (b) Sub-CA con clave intermedia en memoria del proceso, firmada por KMS al startup (sub-firma sin red en el hot path).
    - (c) Migrar a ECC_NIST_P384 que reportes anecdóticos sugieren más rápido en KMS (validar empíricamente).
  - **Lo que NO hacemos**: mover la clave privada a memoria del proceso permanente. Defensa: no-repudio depende de que la clave nunca salga de KMS.
- **Costo KMS**: USD 0.03 por 10,000 llamadas `Sign` asimétrico + USD 1/mes por CMK. A 1M decisiones/día → USD 3/día = USD 90/mes. Aceptable.
- **PASETO sería más limpio**: aceptamos el trade-off por madurez de ecosistema.

## Cómo verificamos esta decisión

- Test unit: cobertura ≥ 95% en `JwsDecisionSigner` y `JwsDecisionVerifier`.
- Test unit explícito: rechazo de `alg=none`, `alg=HS256`, `kid` desconocido, `typ` incorrecto.
- Test E2E: una decisión firmada localmente se verifica con `jose-jwt` (Python) y `jsonwebtoken` (Node) en `tests/interop/` — demuestra interoperabilidad.
- Test integración: `/.well-known/jwks.json` devuelve clave pública válida + clave rotada vigente.
- Test integración: KMS throttling simulado → endpoint responde `503` (no firma con clave alternativa silenciosamente).
- Benchmark NBomber: latencia real de firma con KMS (LocalStack en local + cuenta personal AWS Free Trial para validación). Sin este numero empírico, el budget P95 es aspiracional.
- Runbook documenta procedimiento de rotación + simulacro mensual.

## Referencias

- [RFC 7515 — JSON Web Signature (JWS)](https://datatracker.ietf.org/doc/html/rfc7515)
- [RFC 7518 — JSON Web Algorithms](https://datatracker.ietf.org/doc/html/rfc7518) — sección sobre ES256
- [AWS KMS — Asymmetric keys for signing](https://docs.aws.amazon.com/kms/latest/developerguide/asymmetric-key-specs.html)
- [Critical vulnerabilities in JSON Web Token libraries (Auth0, 2015)](https://auth0.com/blog/critical-vulnerabilities-in-json-web-token-libraries/) — origen del algorithm confusion
- [PASETO specification](https://paseto.io/) — descartado por ecosistema .NET inmaduro
- Stripe firma sus webhooks con HMAC + secret per-endpoint (modelo distinto, válido para su caso de comunicación 1:1 entre Stripe y customer; no aplica a Atlas multi-tenant)
