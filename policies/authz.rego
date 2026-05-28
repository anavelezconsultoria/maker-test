# Política de autorización Atlas (demo) — espejo en Rego del evaluador de referencia C#.
# Implementa el ejemplo del enunciado: "nadie de fuera de Colombia puede aprobar montos
# > 5M COP de madrugada". Fail-closed: ante datos faltantes o acción no cubierta -> DENY.
package atlas.authz

import rego.v1

night_limit := 5000000

# --- Atributos derivados del input ---
is_night if input.context.localHour < 6
is_night if input.context.localHour >= 22

is_high_value if input.context.amountCop > night_limit

is_foreign if input.actor.attributes.country != "CO"

high_risk if {
	is_high_value
	is_night
}

# Todos los atributos requeridos deben estar presentes. Sin esto, PERMIT sería fail-open
# (not high_risk es verdadero cuando high_risk es indefinido por datos faltantes).
has_required_inputs if {
	input.actor.attributes.country
	input.context.amountCop
	input.context.localHour
}

# --- Decisión (fail-closed por defecto) ---
default decision := "DENY"

decision := "DENY" if {
	input.action == "transfer"
	is_high_value
	is_night
	is_foreign
}

decision := "CHALLENGE" if {
	input.action == "transfer"
	is_high_value
	is_night
	not is_foreign
}

decision := "PERMIT" if {
	input.action == "transfer"
	has_required_inputs
	not high_risk
}

# --- Trace para el endpoint /authorize/explain (bonus) ---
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
