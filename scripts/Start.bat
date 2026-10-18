@echo off
rem Starts MetaXtract - Database Metadata & Snapshot Generator (single .NET process serving API + UI)
rem Usage: scripts\Start.bat           build UI only if it has never been built
rem        scripts\Start.bat rebuild   always rebuild the UI first
setlocal
cd /d "%~dp0.."

set "PORT=5277"
set "URL=http://localhost:%PORT%"
set "API=src\MetaXtract.Api"
set "WEB=src\metaxtract-ui"
set "LOG=backend.log"

call :is_up
if %errorlevel%==0 (
  echo MetaXtract is already running at %URL%
  start "" "%URL%"
  exit /b 0
)

if /i "%~1"=="rebuild" goto build_ui
if exist "%API%\wwwroot\index.html" goto build_api

:build_ui
where npm >nul 2>nul || (echo [ERROR] npm was not found. Install Node.js 20+ to build the UI. & goto fail)
echo Building UI...
pushd "%WEB%"
if not exist node_modules (
  call npm install --no-audit --no-fund || (popd & goto fail)
)
call npm run build || (popd & goto fail)
popd

:build_api
where dotnet >nul 2>nul || (echo [ERROR] dotnet was not found. Install the .NET 9 SDK. & goto fail)
echo Building backend...
dotnet build "%API%" -nologo -v q || goto fail

echo Starting MetaXtract on %URL% (log: %LOG%)...
rem --urls makes the server listen on PORT (the same port the health check below uses), as Start.ps1 does.
start "MetaXtract" /min cmd /c "dotnet run --project %API% --no-build --launch-profile http -- --urls %URL% > %LOG% 2>&1"

echo Waiting for the backend to become ready...
powershell -NoProfile -Command "for ($i = 0; $i -lt 90; $i++) { try { Invoke-WebRequest '%URL%/api/database/status' -UseBasicParsing -TimeoutSec 2 | Out-Null; exit 0 } catch { Start-Sleep -Seconds 1 } }; exit 1"
if errorlevel 1 (
  echo [ERROR] Backend did not respond within 90 seconds. See %LOG%.
  goto fail
)

echo Ready. Opening %URL%
start "" "%URL%"
exit /b 0

:is_up
powershell -NoProfile -Command "try { Invoke-WebRequest '%URL%/api/database/status' -UseBasicParsing -TimeoutSec 2 | Out-Null; exit 0 } catch { exit 1 }"
exit /b %errorlevel%

:fail
echo.
echo Start failed.
pause
exit /b 1
