# ADR-0004: Componente disruptivo — Decisiones explicables (`POST /authorize/explain`)

- **Status**: Accepted
- **Date**: 2026-05-27
- **Authors**: Ana Karina Velez Jurado
- **Bonus**: Opción D del enunciado (idea propia)

## Contexto

El enunciado ofrece un componente disruptivo opcional. Las opciones predefinidas (A: policy-as-code
conversacional, B: time-travel audit, C: chaos drill) tienen un denominador común: o añaden una
superficie de ataque (chatbot → alucinación + latencia), o reconstruyen estado complejo (event
sourcing real), o son ortogonales al valor central del servicio.

Elijo la **opción D (idea propia)** porque resuelve un dolor real y específico del dominio de
autorización en fintech: **cuando una operación sensible se niega, el equipo de soporte/compliance
necesita reconstruir POR QUÉ, rápido y con evidencia.**

Un `DENY` opaco genera tickets, disputas y desconfianza. Un `DENY` explicable es auto-servicio.

## Decisión

**Exponemos `POST /authorize/explain`: mismo input que `/authorize`, pero la respuesta incluye el
árbol completo de evaluación** — qué reglas se evaluaron, cuáles matchearon, qué atributos del
contexto (actor, recurso, acción, hora, monto, tenant) fueron decisivos, y en qué orden.

Aprovecha que OPA expone evaluación con explicación (`--explain=full` / partial evaluation), que es
una de las razones por las que elegimos OPA sobre Cedar (ver [ADR-0001](0001-policy-engine.md)).

### Forma de la respuesta

```json
{
  "decision": "DENY",
  "decisionId": "uuid",
  "policyVersion": "sha256:a1b2...",
  "explanation": {
    "matchedRules": [
      {
        "rule": "data.atlas.authz.deny[msg]",
        "file": "transfers.rego:42",
        "result": true,
        "message": "transfer amount 6,000,000 COP exceeds night-time limit 5,000,000 COP",
        "decisiveInputs": {
          "context.localTime": "03:14",
          "resource.amountCop": 6000000,
          "actor.country": "VE"
        }
      }
    ],
    "evaluatedRules": 7,
    "evaluationOrder": ["allow_business_hours", "deny[night_limit]", "..."],
    "trace": "<opa full trace, opcional, flag ?verbose=true>"
  },
  "jws": "eyJ..."
}
```

### Seguridad del endpoint (no es gratis)

`/explain` revela lógica de políticas. Eso es información sensible. Controles:

- **Mismo modelo de auth** que `/authorize`: requiere JWT con `tenant_id`; solo explica decisiones
  del propio tenant.
- **Scope adicional**: el JWT debe portar el scope `atlas:explain` (no todos los callers lo tienen;
  típicamente soporte/compliance, no el servicio que solo necesita PERMIT/DENY).
- **Rate limit más estricto** que `/authorize` (es más costoso de computar).
- **Audit del explain**: cada llamada a `/explain` también se registra (quién pidió explicación de qué).
- **Redacción**: los `decisiveInputs` se filtran contra una allowlist por tenant para no exponer PII
  innecesaria en la explicación.

## Alternativas (las otras opciones del bonus) y por qué no

| Opción | Por qué no |
|---|---|
| **A — Policy-as-code conversacional** | Un chatbot que traduce lenguaje natural a política añade alucinación + latencia + una superficie nueva que defender. El enunciado advierte: "un chatbot brillante sobre una API insegura, perdiste". El riesgo/recompensa no compensa en 15h. |
| **B — Time-travel audit** | Valioso, pero requiere event sourcing real para hacerlo bien. Nuestro audit append-only + `policy_version` por decisión ya permite reconstruir qué política aplicó (RUNBOOK §3 lo documenta), sin el costo de un event store completo. Cubrimos el 80% del valor sin el 100% del costo. |
| **C — Chaos drill** | Excelente para madurez operativa, pero ortogonal al núcleo de autorización. En un PoC, invertir en matar componentes aleatorios resta tiempo al core que la rúbrica pondera (53% en infra+seguridad+arq). |

## Consecuencias

### Positivas

- **Resuelve un dolor real de dominio**: investigación de DENY pasa de ticket a auto-servicio.
- **Costo marginal bajo**: OPA ya computa el trace; exponerlo son ~1.5h de trabajo (ver BACKLOG P4).
- **Refuerza la elección de OPA**: justifica el ADR-0001 (el trace rico fue una razón de peso).
- **Defendible**: "en fintech, un DENY sin explicación es un ticket de soporte y una disputa. Esto lo elimina."

### Negativas

- **Superficie de divulgación de lógica**: mitigada con scope `atlas:explain` + redacción de PII + audit.
- **Costo computacional mayor**: el trace completo es más caro; mitigado con rate limit y flag `?verbose`.
- **Acoplamiento a OPA**: el formato del trace depende de OPA. Si migramos a Cedar (ver ADR-0001), el
  `/explain` debe re-implementarse con el modelo de Cedar (`determining_policies`), con menor granularidad.
  Aceptado: es deuda documentada, no oculta.

## Cómo verificamos esta decisión

- Test E2E: un `DENY` por política de límite nocturno devuelve `matchedRules` con la regla correcta y los `decisiveInputs` esperados.
- Test de seguridad: un JWT sin scope `atlas:explain` recibe 403 en `/explain` pero 200 en `/authorize`.
- Test de aislamiento: `/explain` de un tenant no revela reglas de otro.

## Referencias

- [OPA — Policy Reference: explain](https://www.openpolicyagent.org/docs/latest/policy-reference/)
- [ADR-0001](0001-policy-engine.md) — el trace rico de OPA es premisa de este bonus
- Enunciado de la prueba, Sección 7, Opción D: "Tu propia idea: sorpréndenos. Una sola, bien hecha. Defiéndela en un ADR."
