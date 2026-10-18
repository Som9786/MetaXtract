@echo off
rem Package script (scripts\Deploy-Start.bat in the repository; Publish copies it to the package's scripts\ as Start.bat).
rem Starts MetaXtract from the package folder (one level up) and opens the browser.
rem No .NET SDK or Node.js is needed. Port: 5277, or set METAXTRACT_PORT.
setlocal
cd /d "%~dp0.."

if "%METAXTRACT_PORT%"=="" (set "PORT=5277") else (set "PORT=%METAXTRACT_PORT%")
set "URL=http://localhost:%PORT%"
set "LOG=metaxtract.log"

if not exist "MetaXtract.Api.exe" (
  echo [ERROR] MetaXtract.Api.exe was not found in the package folder ^(one level above scripts\Start.bat^).
  goto fail
)

call :is_up
if %errorlevel%==0 (
  echo MetaXtract is already running at %URL%
  start "" "%URL%"
  exit /b 0
)

echo Starting MetaXtract on %URL% (log: %LOG%)...
start "MetaXtract" /min cmd /c ".\MetaXtract.Api.exe --urls %URL% > %LOG% 2>&1"

echo Waiting for MetaXtract to become ready...
powershell -NoProfile -Command "for ($i = 0; $i -lt 60; $i++) { try { Invoke-WebRequest '%URL%/api/database/status' -UseBasicParsing -TimeoutSec 2 | Out-Null; exit 0 } catch { Start-Sleep -Seconds 1 } }; exit 1"
if errorlevel 1 (
  echo [ERROR] MetaXtract did not respond within 60 seconds. See %LOG%.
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
