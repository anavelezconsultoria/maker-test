# =============================================================================
# Política de autorización Atlas — implementación de referencia
# =============================================================================
#
# ADR-0001: motor OPA compilado a WASM, embebido in-process en .NET.
# El archivo se compila con `opa build -t wasm policies/` → policy-bundle.tar.gz
# que vive en policies/build/ (source of truth canónico).
#
# Caso del enunciado que implementa:
#   "Nadie de fuera de Colombia puede aprobar montos > 5M COP de madrugada."
#
# Decisiones de diseño (fail-closed por construcción):
#   1. `default decision := "DENY"`           → si ninguna regla matchea, DENY
#   2. `has_required_inputs`                  → evita fail-open por datos faltantes
#                                                (sin esto, `not high_risk` es TRUE
#                                                 cuando high_risk es UNDEFINED → PERMIT)
#   3. Reglas DENY/CHALLENGE explícitas       → contexto preciso, no negación de PERMIT
#
# Tests: policies/authz_test.rego ejecuta `opa test` en CI (bloquea merge si falla).
# Espejo C#: src/Atlas.Pars.Infrastructure/Policies/StaticDemoPolicyEvaluator.cs
#            con tests de paridad en tests/Atlas.Pars.UnitTests/OpaEvaluatorParityTests.cs.
# =============================================================================

package atlas.authz

import rego.v1

# -----------------------------------------------------------------------------
# Constantes
# -----------------------------------------------------------------------------

# Umbral de monto alto en pesos colombianos. Sobre este, la operación es high_value
# y requiere evaluación adicional (combinada con noche / actor extranjero).
night_limit := 5000000


# -----------------------------------------------------------------------------
# Atributos derivados — calculados a partir del input
# -----------------------------------------------------------------------------

# Horario nocturno: antes de las 6 AM o desde las 10 PM
is_night if input.context.localHour < 6
is_night if input.context.localHour >= 22

# Monto alto: estrictamente mayor al umbral (5.000.000 COP exactos NO es high_value)
is_high_value if input.context.amountCop > night_limit

# Actor de fuera de Colombia (cualquier country distinto de "CO")
is_foreign if input.actor.attributes.country != "CO"

# High risk combina dos condiciones: monto alto Y horario nocturno
high_risk if {
	is_high_value
	is_night
}


# -----------------------------------------------------------------------------
# Guard fail-closed: todos los atributos requeridos deben estar presentes
# -----------------------------------------------------------------------------
# CRÍTICO: sin este guard la regla PERMIT sería fail-OPEN. Por ejemplo, si
# input.context.localHour está ausente, is_night es UNDEFINED, high_risk es
# UNDEFINED, y `not high_risk` evalúa a TRUE — la regla PERMIT matchearía con
# datos faltantes. Este guard fuerza que TODOS los atributos requeridos existan
# antes de permitir.
has_required_inputs if {
	input.actor.attributes.country
	input.context.amountCop
	input.context.localHour
}


# -----------------------------------------------------------------------------
# Decisión — entrypoint principal evaluado por OpaWasmPolicyEvaluator
# -----------------------------------------------------------------------------

# Default fail-closed: ante cualquier escenario no cubierto explícitamente, DENY.
default decision := "DENY"

# DENY explícito: transferencia + monto alto + noche + actor extranjero
# (caso literal del enunciado de la prueba técnica)
decision := "DENY" if {
	input.action == "transfer"
	is_high_value
	is_night
	is_foreign
}

# CHALLENGE: transferencia + monto alto + noche + actor doméstico
# Pide step-up MFA en vez de rechazar directamente — mejor conversión legítima.
decision := "CHALLENGE" if {
	input.action == "transfer"
	is_high_value
	is_night
	not is_foreign
}

# PERMIT: transferencia + atributos completos + no high risk
# El `has_required_inputs` es el guard que evita fail-open por datos faltantes.
decision := "PERMIT" if {
	input.action == "transfer"
	has_required_inputs
	not high_risk
}


# -----------------------------------------------------------------------------
# Trace de razones — entrypoint para el endpoint POST /authorize/explain (bonus D, ADR-0004)
# -----------------------------------------------------------------------------
# El conjunto `reasons` se evalúa por separado vía evaluator.Evaluate<object, string[]>
# en OpaWasmPolicyEvaluator.EvaluateReasons. Cada entry es un código de regla; el
# adapter los mapea a MatchedRule { Rule, Message, DecisiveInputs } en la respuesta JSON.

reasons contains "deny.night_foreign_high_value" if {
	input.action == "transfer"
	is_high_value
	is_night
	is_foreign
}

reasons contains "challenge.night_high_value" if {
	input.action == "transfer"
	is_high_value
	is_night
	not is_foreign
}

reasons contains "action.not_covered" if {
	input.action != "transfer"
}
