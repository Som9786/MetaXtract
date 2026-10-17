@echo off
rem Stops MetaXtract started by Start.bat.
setlocal
set "PORT=5277"

echo Stopping MetaXtract...
taskkill /FI "WINDOWTITLE eq MetaXtract*" /T /F >nul 2>nul
taskkill /IM MetaXtract.Api.exe /F >nul 2>nul

rem Fallback: whatever still listens on the port.
powershell -NoProfile -Command "Get-NetTCPConnection -LocalPort %PORT% -State Listen -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue }"

powershell -NoProfile -Command "if (Get-NetTCPConnection -LocalPort %PORT% -State Listen -ErrorAction SilentlyContinue) { exit 1 } else { exit 0 }"
if errorlevel 1 (
  echo [WARN] Port %PORT% is still in use.
  exit /b 1
)
echo Stopped.
exit /b 0
