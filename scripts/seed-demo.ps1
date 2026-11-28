[CmdletBinding()]
param()

# Loads the synthetic demo catalogue and stock into the local Docker PostgreSQL. Apply the
# Catalogue and Inventory migrations first. Safe to run repeatedly.

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

foreach ($seed in Get-ChildItem infrastructure/local/seed/*.sql | Sort-Object Name)
{
    Write-Host "Applying $($seed.Name)"

    Get-Content -Raw $seed.FullName |
        docker compose -f infrastructure/local/compose.yml exec -T postgres `
            psql -v ON_ERROR_STOP=1 -U switchyard -d switchyard

    if ($LASTEXITCODE -ne 0)
    {
        throw "Demo seed $($seed.Name) failed with exit code $LASTEXITCODE."
    }
}
