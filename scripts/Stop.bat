@echo off
rem Stops MetaXtract started by Start.bat or Start.ps1 from this repository.
rem Only MetaXtract processes from this folder are stopped (see Stop.ps1); other programs are never killed.
setlocal
set "PORT=5277"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Stop.ps1" -Port %PORT%
exit /b %errorlevel%
