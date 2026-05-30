# syntax=docker/dockerfile:1
# Multi-stage: build con el SDK, runtime con la imagen mínima. No requiere .NET SDK local.

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copiar manifiestos primero para cachear el restore.
COPY Directory.Build.props .editorconfig ./
COPY src/Atlas.Pars.Core/Atlas.Pars.Core.csproj src/Atlas.Pars.Core/
COPY src/Atlas.Pars.Infrastructure/Atlas.Pars.Infrastructure.csproj src/Atlas.Pars.Infrastructure/
COPY src/Atlas.Pars.Api/Atlas.Pars.Api.csproj src/Atlas.Pars.Api/
RUN dotnet restore src/Atlas.Pars.Api/Atlas.Pars.Api.csproj

# Copiar el resto del código y el bundle de policies (artefacto canónico fuera de src/, ADR-0001).
COPY src/ src/
COPY policies/build/ policies/build/
RUN dotnet publish src/Atlas.Pars.Api/Atlas.Pars.Api.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# Parchar paquetes del SO para cerrar CVEs del base image (ej. libgnutls30).
RUN apt-get update \
 && apt-get upgrade -y \
 && rm -rf /var/lib/apt/lists/*

# Usuario no-root (principio de menor privilegio).
RUN adduser --disabled-password --gecos "" --uid 64198 atlas \
 && chown -R atlas:atlas /app
USER atlas

COPY --from=build /app/publish ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Atlas.Pars.Api.dll"]
