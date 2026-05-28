COMPOSE := deploy/docker-compose.yml

.PHONY: up down logs build test

## up: construye y levanta el servicio localmente
up:
	./up.sh

## down: detiene y limpia
down:
	docker compose -f $(COMPOSE) down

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
