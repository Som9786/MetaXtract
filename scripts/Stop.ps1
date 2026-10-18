<#
.SYNOPSIS
    Stops MetaXtract started by Start.ps1 or Start.bat from this repository.
.DESCRIPTION
    Only stops MetaXtract processes that belong to this repository: MetaXtract.Api.exe under the
    repository folder, and the "dotnet run" host and console window that launched it. A different
    program listening on the port is reported, never stopped. Packages deployed elsewhere are not affected.
.EXAMPLE
    .\Stop.ps1
#>
[CmdletBinding()]
param([int]$Port = 5277)

$ErrorActionPreference = 'Stop'
$root = (Split-Path $PSScriptRoot -Parent).TrimEnd('\')

function Test-UnderRoot([string]$Path) {
    $Path -and $Path.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase)
}

# MetaXtract from this repository: the API exe under the repository, or a dotnet/cmd host whose
# command line runs MetaXtract.Api from this repository (absolute path under it, or relative as Start.bat does).
function Test-OurProcess($Process) {
    if (-not $Process) { return $false }
    $cmd = [string]$Process.CommandLine
    switch ($Process.Name) {
        'MetaXtract.Api.exe' { return (Test-UnderRoot $Process.ExecutablePath) }
        { $_ -in 'dotnet.exe', 'cmd.exe' } {
            if ($cmd -notmatch 'MetaXtract\.Api' -or $cmd -notmatch '\brun\b|MetaXtract\.Api\.dll') { return $false }
            if ($cmd.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true }
            # Relative project path (Start.bat): accept only if no absolute MetaXtract.Api path points elsewhere.
            return ($cmd -notmatch '[A-Za-z]:\\[^"]*MetaXtract\.Api')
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

    # The API process, then the "dotnet run" host and console window that launched it.
    $all = @(Get-CimInstance Win32_Process -Filter "Name='MetaXtract.Api.exe' OR Name='dotnet.exe' OR Name='cmd.exe'" -ErrorAction Stop)
    $all | Where-Object { $_.Name -eq 'MetaXtract.Api.exe' -and (Test-OurProcess $_) } | ForEach-Object { Stop-Id $_.ProcessId }
    $all | Where-Object { $_.Name -ne 'MetaXtract.Api.exe' -and (Test-OurProcess $_) } | ForEach-Object { Stop-Id $_.ProcessId }

    # Fallback: the port owner, but only when it is MetaXtract from this repository.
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
