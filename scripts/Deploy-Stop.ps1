<#
.SYNOPSIS
    Stops MetaXtract started from this package. Other copies and other programs are not affected.
    Package script (scripts\Deploy-Stop.ps1 in the repository; Publish copies it to the package's scripts\ as Stop.ps1).
.DESCRIPTION
    Stops MetaXtract.Api.exe processes whose path is the package folder (one level up) and the console
    window that started them. A different program listening on the port is reported, never stopped.
#>
[CmdletBinding()]
param([int]$Port = $(if ($env:METAXTRACT_PORT) { [int]$env:METAXTRACT_PORT } else { 5277 }))

$ErrorActionPreference = 'Stop'
# The package folder: this script is in its scripts\ subfolder.
$root = (Split-Path $PSScriptRoot -Parent).TrimEnd('\')
$exe = Join-Path $root 'MetaXtract.Api.exe'

# MetaXtract from this folder: its exe, or the cmd window that runs it (Start.bat / Start.ps1).
function Test-OurProcess($Process) {
    if (-not $Process) { return $false }
    switch ($Process.Name) {
        'MetaXtract.Api.exe' { return ([string]$Process.ExecutablePath -ieq $exe) }
        'cmd.exe' {
            $cmd = [string]$Process.CommandLine
            # Start.bat runs .\MetaXtract.Api.exe from this folder; Start.ps1 uses the full path.
            if ($cmd.IndexOf($exe, [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true }
            return ($cmd -match '\.\\MetaXtract\.Api\.exe' -and $Process.ParentProcessId -and
                @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($Process.ProcessId) AND Name='MetaXtract.Api.exe'" |
                    Where-Object { [string]$_.ExecutablePath -ieq $exe }).Count -gt 0)
        }
    }
    $false
}

function Get-ProcessInfo([int]$Id) {
    try { Get-CimInstance Win32_Process -Filter "ProcessId=$Id" -ErrorAction Stop } catch { $null }
}

# Process ids listening on the port. Uses netstat when Get-NetTCPConnection is not available.
function Get-PortOwners {
    if (Get-Command Get-NetTCPConnection -ErrorAction SilentlyContinue) {
        try { return @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction Stop | ForEach-Object OwningProcess | Sort-Object -Unique) }
        catch { return @() }  # no listener (or the cmdlet failed): nothing to stop
    }
    try {
        @(netstat -ano -p TCP | Where-Object { $_ -match "^\s*TCP\s+\S+:$Port\s+\S+\s+LISTENING\s+(\d+)" } |
            ForEach-Object { [int]($_ -replace '.*\s(\d+)\s*$', '$1') } | Sort-Object -Unique)
    } catch { @() }
}

function Stop-Id([int]$Id) {
    try { Stop-Process -Id $Id -Force -ErrorAction Stop } catch { Write-Verbose "Process ${Id}: $($_.Exception.Message)" }
}

try {
    Write-Host 'Stopping MetaXtract...'

    # Console windows first (decided while their MetaXtract child still runs), then the exe itself.
    $all = @(Get-CimInstance Win32_Process -Filter "Name='MetaXtract.Api.exe' OR Name='cmd.exe'" -ErrorAction Stop)
    $ours = @($all | Where-Object { Test-OurProcess $_ })
    $ours | Where-Object { $_.Name -eq 'MetaXtract.Api.exe' } | ForEach-Object { Stop-Id $_.ProcessId }
    $ours | Where-Object { $_.Name -eq 'cmd.exe' } | ForEach-Object { Stop-Id $_.ProcessId }

    # Fallback: the port owner, but only when it is MetaXtract from this folder.
    foreach ($id in Get-PortOwners) {
        $p = Get-ProcessInfo $id
        if (Test-OurProcess $p) { Stop-Id $id }
        else {
            $name = if ($p) { "$($p.Name) (PID $id$(if ($p.ExecutablePath) { ", $($p.ExecutablePath)" }))" } else { "PID $id" }
            Write-Host "[WARN] Port $Port is used by $name, which is not MetaXtract from this folder. Not stopped." -ForegroundColor Yellow
        }
    }

    Start-Sleep -Milliseconds 500
    if (@(Get-PortOwners).Count) {
        Write-Host "[WARN] Port $Port is still in use." -ForegroundColor Yellow
        exit 1
    }
    Write-Host 'Stopped.' -ForegroundColor Green
}
catch {
    Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
