<#
.SYNOPSIS
    Starts MetaXtract - Database Metadata & Snapshot Generator - and opens it in the browser.
.DESCRIPTION
    PowerShell equivalent of Start.bat. Builds the UI if it has never been built (or with -Rebuild),
    builds the backend, starts it as one process (API + UI) on http://localhost:5277, waits until it
    responds and opens the browser. Server output goes to backend.log.
.EXAMPLE
    .\scripts\Start.ps1
.EXAMPLE
    .\scripts\Start.ps1 -Rebuild
#>
[CmdletBinding()]
param(
    # Always rebuild the UI before starting.
    [switch]$Rebuild,
    # Do not open the browser when ready.
    [switch]$NoBrowser,
    # Do not wait for Enter when an error occurs.
    [switch]$NoPause,
    [int]$Port = 5277,
    [int]$TimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$url = "http://localhost:$Port"
$api = Join-Path $root 'src\MetaXtract.Api'
$web = Join-Path $root 'src\metaxtract-ui'
$log = Join-Path $root 'backend.log'

function Test-Backend {
    try {
        Invoke-WebRequest "$url/api/database/status" -UseBasicParsing -TimeoutSec 2 | Out-Null
        return $true
    }
    catch { return $false }
}

function Assert-Command([string]$Name, [string]$Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) { throw "$Name was not found. $Hint" }
}

function Invoke-Step([string]$Description, [scriptblock]$Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Description failed (exit code $LASTEXITCODE)." }
}

try {
    if (Test-Backend) {
        Write-Host "MetaXtract is already running at $url"
        if (-not $NoBrowser) { Start-Process $url }
        return
    }

    if ($Rebuild -or -not (Test-Path (Join-Path $api 'wwwroot\index.html'))) {
        Assert-Command npm 'Install Node.js 20+ to build the UI.'
        Write-Host 'Building UI...'
        Push-Location $web
        try {
            if (-not (Test-Path 'node_modules')) { Invoke-Step 'npm install' { npm install --no-audit --no-fund } }
            Invoke-Step 'UI build' { npm run build }
        }
        finally { Pop-Location }
    }

    Assert-Command dotnet 'Install the .NET 9 SDK.'
    Write-Host 'Building backend...'
    Invoke-Step 'Backend build' { dotnet build $api -nologo -v q }

    Write-Host "Starting MetaXtract on $url (log: backend.log)..."
    # Same launch as Start.bat, so Stop.bat and Stop.ps1 can stop either one.
    Start-Process cmd -WorkingDirectory $root -WindowStyle Minimized -ArgumentList @(
        '/c', "title MetaXtract && dotnet run --project `"$api`" --no-build --launch-profile http -- --urls $url > `"$log`" 2>&1")

    Write-Host 'Waiting for the backend to become ready...'
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while (-not (Test-Backend)) {
        if ((Get-Date) -gt $deadline) {
            $tail = if (Test-Path $log) { (Get-Content $log -Tail 15) -join [Environment]::NewLine } else { '(no log yet)' }
            throw "Backend did not respond within $TimeoutSeconds seconds. Last log lines:$([Environment]::NewLine)$tail"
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
