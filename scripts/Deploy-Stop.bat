@echo off
rem Package script (scripts\Deploy-Stop.bat in the repository; Publish copies it to the package's scripts\ as Stop.bat).
rem Stops MetaXtract started from this package; other copies and other programs are not affected.
setlocal
if "%METAXTRACT_PORT%"=="" (set "PORT=5277") else (set "PORT=%METAXTRACT_PORT%")
rem In the package the script is Stop.ps1; in the repository it is still Deploy-Stop.ps1.
set "PS1=%~dp0Stop.ps1"
if exist "%~dp0Deploy-Stop.ps1" set "PS1=%~dp0Deploy-Stop.ps1"
powershell -NoProfile -ExecutionPolicy Bypass -File "%PS1%" -Port %PORT%
exit /b %errorlevel%
