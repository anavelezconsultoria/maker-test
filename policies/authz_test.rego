package atlas.authz_test

import data.atlas.authz
import rego.v1

transfer(country, amount, hour) := {
	"action": "transfer",
	"actor": {"attributes": {"country": country}},
	"context": {"amountCop": amount, "localHour": hour},
}

test_foreign_night_high_value_is_denied if {
	authz.decision == "DENY" with input as transfer("VE", 6000000, 3)
}

test_domestic_daytime_low_value_is_permitted if {
	authz.decision == "PERMIT" with input as transfer("CO", 1000000, 14)
}

test_domestic_night_high_value_is_challenge if {
	authz.decision == "CHALLENGE" with input as transfer("CO", 9000000, 3)
}

test_uncovered_action_fails_closed if {
	authz.decision == "DENY" with input as {"action": "delete"}
}

test_missing_inputs_fail_closed if {
	authz.decision == "DENY" with input as {"action": "transfer"}
}

test_reason_present_on_deny if {
	authz.reasons["deny.night_foreign_high_value"] with input as transfer("VE", 6000000, 3)
}
