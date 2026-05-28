#!/usr/bin/env bash
# Levanta Atlas-PARS localmente con un solo comando (Linux/Mac).
set -euo pipefail

COMPOSE="deploy/docker-compose.yml"

echo "Construyendo y levantando Atlas-PARS..."
docker compose -f "$COMPOSE" up --build -d

echo "Esperando a que /healthz responda..."
ready=false
for _ in $(seq 1 20); do
  if curl -fsS http://localhost:8080/healthz >/dev/null 2>&1; then
    ready=true
    break
  fi
  sleep 2
done

if [ "$ready" != "true" ]; then
  echo "El servicio no respondio a tiempo. Revisa: docker compose -f $COMPOSE logs" >&2
  exit 1
fi

cat <<'EOF'
Atlas-PARS listo en http://localhost:8080

Swagger:  http://localhost:8080/swagger
JWKS:     http://localhost:8080/.well-known/jwks.json

Ejemplo:
  curl -X POST http://localhost:8080/authorize \
    -H "Content-Type: application/json" \
    -H "X-Tenant-Id: 11111111-1111-1111-1111-111111111111" \
    -d '{"actor":{"id":"u1","attributes":{"country":"CO"}},"resource":{"type":"transfer","id":"t1"},"action":"transfer","context":{"amountCop":1000000,"localHour":14}}'

Detener: docker compose -f deploy/docker-compose.yml down
EOF
