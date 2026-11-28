[CmdletBinding()]
param()

# Loads the synthetic demo catalogue into the local Docker PostgreSQL. Run the Catalogue
# migrations first. Safe to run repeatedly.

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

Get-Content -Raw infrastructure/local/seed/catalogue-demo.sql |
    docker compose -f infrastructure/local/compose.yml exec -T postgres `
        psql -v ON_ERROR_STOP=1 -U switchyard -d switchyard

if ($LASTEXITCODE -ne 0)
{
    throw "Demo catalogue seed failed with exit code $LASTEXITCODE."
}
