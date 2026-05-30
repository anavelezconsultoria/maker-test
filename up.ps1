#requires -Version 5.1
<#
.SYNOPSIS
  Levanta Atlas-PARS localmente con un solo comando (Windows).
.DESCRIPTION
  Construye la imagen y arranca el servicio vía docker-compose. Espera a /healthz
  y muestra ejemplos de uso. Detener: docker compose -f deploy/docker-compose.yml down
#>
param(
    [switch]$Full
)

$ErrorActionPreference = "Stop"
$composeArgs = @("-f", "deploy/docker-compose.yml")
if ($Full) {
    $composeArgs += @("-f", "deploy/docker-compose.full.yml")
    Write-Host "Perfil: Postgres (RLS real)" -ForegroundColor Cyan

    # Secrets para el compose: viven en deploy/.env (gitignored, ADR-0009). Si no existe lo creamos
    # desde el template. En prod este archivo NO se usa; la IaC inyecta los mismos env vars desde
    # AWS Secrets Manager. NUNCA se commitean credenciales al repo.
    $envFile = Join-Path $PSScriptRoot "deploy/.env"
    $envExample = Join-Path $PSScriptRoot "deploy/.env.example"
    if (-not (Test-Path $envFile)) {
        Copy-Item $envExample $envFile
        Write-Host "deploy/.env creado desde .env.example (valores de dev). Cambialos antes de exponerlo." -ForegroundColor Yellow
    }
    $composeArgs += @("--env-file", "deploy/.env")
} else {
    Write-Host "Perfil: InMemory (usa -Full para Postgres)" -ForegroundColor Cyan
}

Write-Host "Construyendo y levantando Atlas-PARS..." -ForegroundColor Cyan
docker compose @composeArgs up --build -d

Write-Host "Esperando a que /healthz responda..." -ForegroundColor Cyan
$ready = $false
for ($i = 0; $i -lt 20; $i++) {
    try {
        Invoke-RestMethod -Uri "http://localhost:8080/healthz" -TimeoutSec 2 | Out-Null
        $ready = $true
        break
    } catch {
        Start-Sleep -Seconds 2
    }
}

if (-not $ready) {
    Write-Host "El servicio no respondio a tiempo. Revisa: docker compose -f $compose logs" -ForegroundColor Red
    exit 1
}

Write-Host "Atlas-PARS listo en http://localhost:8080" -ForegroundColor Green
Write-Host ""
Write-Host "Swagger:  http://localhost:8080/swagger"
Write-Host "JWKS:     http://localhost:8080/.well-known/jwks.json"
Write-Host ""
Write-Host "Ejemplo (PowerShell):"
Write-Host '  $body = ''{"actor":{"id":"u1","attributes":{"country":"CO"}},"resource":{"type":"transfer","id":"t1"},"action":"transfer","context":{"amountCop":1000000,"localHour":14}}'''
Write-Host '  Invoke-RestMethod -Method Post http://localhost:8080/authorize -ContentType application/json -Headers @{ "X-Tenant-Id" = "11111111-1111-1111-1111-111111111111" } -Body $body'
Write-Host ""
if ($Full) {
    Write-Host "Detener: docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.full.yml down"
} else {
    Write-Host "Detener: docker compose -f deploy/docker-compose.yml down"
}
