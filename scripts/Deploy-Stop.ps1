<#
.SYNOPSIS
    Stops MetaXtract started from this folder (by port, so other copies are not affected).
    Package script (scripts\Deploy-Stop.ps1 in the repository; Publish copies it here as Stop.ps1).
#>
[CmdletBinding()]
param([int]$Port = $(if ($env:METAXTRACT_PORT) { [int]$env:METAXTRACT_PORT } else { 5277 }))

Write-Host 'Stopping MetaXtract...'
Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
    ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue }

Start-Sleep -Milliseconds 500
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
    Write-Host "[WARN] Port $Port is still in use." -ForegroundColor Yellow
    exit 1
}
Write-Host 'Stopped.' -ForegroundColor Green
