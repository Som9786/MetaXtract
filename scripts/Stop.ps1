<#
.SYNOPSIS
    Stops MetaXtract started by Start.ps1 or Start.bat.
.EXAMPLE
    .\Stop.ps1
#>
[CmdletBinding()]
param([int]$Port = 5277)

Write-Host 'Stopping MetaXtract...'

# The API process, then the "dotnet run" host and console window that launched it.
Get-Process -Name 'MetaXtract.Api' -ErrorAction SilentlyContinue | Stop-Process -Force
Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='cmd.exe'" |
    Where-Object { $_.CommandLine -match 'dotnet run' -and $_.CommandLine -match 'MetaXtract\.Api' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

# Fallback: whatever still listens on the port.
Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
    ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue }

Start-Sleep -Milliseconds 500
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
    Write-Host "[WARN] Port $Port is still in use." -ForegroundColor Yellow
    exit 1
}
Write-Host 'Stopped.' -ForegroundColor Green
