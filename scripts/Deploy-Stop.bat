@echo off
rem Package script (scripts\Deploy-Stop.bat in the repository; Publish copies it here as Stop.bat).
rem Stops MetaXtract started from this folder (by port, so other copies are not affected).
setlocal
if "%METAXTRACT_PORT%"=="" (set "PORT=5277") else (set "PORT=%METAXTRACT_PORT%")

echo Stopping MetaXtract...
powershell -NoProfile -Command "Get-NetTCPConnection -LocalPort %PORT% -State Listen -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue }; Start-Sleep -Milliseconds 500; if (Get-NetTCPConnection -LocalPort %PORT% -State Listen -ErrorAction SilentlyContinue) { exit 1 } else { exit 0 }"
if errorlevel 1 (
  echo [WARN] Port %PORT% is still in use.
  exit /b 1
)
echo Stopped.
exit /b 0
