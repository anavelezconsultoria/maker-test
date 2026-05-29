# Cookbook de Políticas (Rego) — Atlas-PARS

Guía corta para autores de políticas. Las políticas se escriben en Rego (OPA), se prueban con
`opa test`, se compilan a WASM y se cargan en el servicio (ADR-0001).

## Estructura del input

El motor recibe este `input` (derivado de la request, ver `OpaWasmPolicyEvaluator`):

```json
{
  "action": "transfer",
  "actor":   { "attributes": { "country": "CO" } },
  "resource":{ "type": "transfer", "id": "t1" },
  "context": { "amountCop": 1000000, "localHour": 14 }
}
```

## Contrato de salida

El paquete `atlas.authz` debe exponer dos entrypoints:

- `decision` → string: `"PERMIT" | "DENY" | "CHALLENGE"` (con `default decision := "DENY"` — fail-closed).
- `reasons` → set de strings: reglas que matchearon (alimenta `/authorize/explain`).

## Regla de oro: fail-closed

- Siempre `default decision := "DENY"`.
- `PERMIT` debe exigir que los atributos requeridos existan (si faltan datos, NO permitir).
- Acciones no cubiertas → DENY explícito.

Ejemplo (de [../policies/authz.rego](../policies/authz.rego)):

```rego
package atlas.authz
import rego.v1

night_limit := 5000000

is_night if input.context.localHour < 6
is_night if input.context.localHour >= 22
is_high_value if input.context.amountCop > night_limit
is_foreign if input.actor.attributes.country != "CO"

has_required_inputs if {
  input.actor.attributes.country
  input.context.amountCop
  input.context.localHour
}

default decision := "DENY"

decision := "DENY" if {
  input.action == "transfer"; is_high_value; is_night; is_foreign
}
decision := "CHALLENGE" if {
  input.action == "transfer"; is_high_value; is_night; not is_foreign
}
decision := "PERMIT" if {
  input.action == "transfer"; has_required_inputs; not (is_high_value; is_night)
}
```

## Flujo de trabajo

```bash
# 1. Escribir la politica + sus tests (*_test.rego)
# 2. Validar sintaxis
opa check policies/
# 3. Correr los tests de politica
opa test policies/ -v
# 4. Compilar el bundle WASM (lo hace el CI; manual para probar)
opa build -t wasm -e atlas/authz/decision -e atlas/authz/reasons policies/ -o policy-bundle.tar.gz
```

## Versionado

Cada bundle se identifica por el hash de su contenido (`policy_version`). Toda decisión registra
la `policy_version` con la que se evaluó, así el audit es inequívoco sobre qué política aplicó
(ADR-0005). En producción el CI publica el bundle a S3 y la `policy_bundle_registry` marca cuál
está `active` por tenant.

## Pruebas

Cada política debe tener tests que cubran PERMIT, DENY, CHALLENGE y los caminos fail-closed
(datos faltantes, acción no cubierta). Ver [../policies/authz_test.rego](../policies/authz_test.rego).
El paquete .NET valida además la **paridad** entre OPA y el evaluador de referencia C#
(`OpaEvaluatorParityTests`).
