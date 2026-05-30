COMPOSE := deploy/docker-compose.yml
COMPOSE_FULL := -f deploy/docker-compose.yml -f deploy/docker-compose.full.yml

.PHONY: up up-full down down-full logs build test

## up: construye y levanta el servicio (perfil InMemory)
up:
	./up.sh

## up-full: levanta con Postgres real (RLS). Secrets vienen de deploy/.env (ADR-0009).
up-full:
	@test -f deploy/.env || (cp deploy/.env.example deploy/.env && \
		echo "deploy/.env creado desde .env.example (valores de dev). Cambialos antes de exponerlo.")
	docker compose $(COMPOSE_FULL) --env-file deploy/.env up --build -d

## down: detiene y limpia (InMemory)
down:
	docker compose -f $(COMPOSE) down

## down-full: detiene y limpia (Postgres)
down-full:
	docker compose $(COMPOSE_FULL) down -v

## logs: sigue los logs del servicio
logs:
	docker compose -f $(COMPOSE) logs -f

## build: construye la imagen
build:
	docker build -f src/Atlas.Pars.Api/Dockerfile -t atlas-pars:dev .

## test: corre las pruebas en un contenedor SDK (sin .NET SDK local)
test:
	docker run --rm -v "$(CURDIR)":/src -w /src mcr.microsoft.com/dotnet/sdk:8.0 \
		dotnet test -c Release
