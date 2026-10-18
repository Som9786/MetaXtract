<#
.SYNOPSIS
    Starts MetaXtract from the package folder (one level up) and opens the browser. No .NET SDK or Node.js needed.
    Package script (scripts\Deploy-Start.ps1 in the repository; Publish copies it to the package's scripts\ as Start.ps1).
.EXAMPLE
    .\scripts\Start.ps1
.EXAMPLE
    .\scripts\Start.ps1 -Port 5300 -NoBrowser
#>
[CmdletBinding()]
param(
    [int]$Port = $(if ($env:METAXTRACT_PORT) { [int]$env:METAXTRACT_PORT } else { 5277 }),
    [switch]$NoBrowser,
    [switch]$NoPause,
    [int]$TimeoutSeconds = 60
)

$ErrorActionPreference = 'Stop'
# The package folder: this script is in its scripts\ subfolder.
$root = Split-Path $PSScriptRoot -Parent
$url = "http://localhost:$Port"
$exe = Join-Path $root 'MetaXtract.Api.exe'
$log = Join-Path $root 'metaxtract.log'

function Test-Backend {
    try {
        Invoke-WebRequest "$url/api/database/status" -UseBasicParsing -TimeoutSec 2 | Out-Null
        return $true
    }
    catch { return $false }
}

try {
    if (-not (Test-Path $exe)) { throw "MetaXtract.Api.exe was not found in the package folder ($root)." }

    if (Test-Backend) {
        Write-Host "MetaXtract is already running at $url"
        if (-not $NoBrowser) { Start-Process $url }
        return
    }

    Write-Host "Starting MetaXtract on $url (log: metaxtract.log)..."
    Start-Process cmd -WorkingDirectory $root -WindowStyle Minimized -ArgumentList @(
        '/c', "title MetaXtract && `"$exe`" --urls $url > `"$log`" 2>&1")

    Write-Host 'Waiting for MetaXtract to become ready...'
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while (-not (Test-Backend)) {
        if ((Get-Date) -gt $deadline) {
            $tail = if (Test-Path $log) { (Get-Content $log -Tail 15) -join [Environment]::NewLine } else { '(no log yet)' }
            throw "MetaXtract did not respond within $TimeoutSeconds seconds. Last log lines:$([Environment]::NewLine)$tail"
        }
        Start-Sleep -Seconds 1
    }

    Write-Host "Ready: $url" -ForegroundColor Green
    if (-not $NoBrowser) { Start-Process $url }
}
catch {
    Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
    Write-Host 'Start failed.'
    if (-not $NoPause) { Read-Host 'Press Enter to close' | Out-Null }
    exit 1
}
