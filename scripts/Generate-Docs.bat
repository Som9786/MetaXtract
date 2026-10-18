@echo off
rem Generates data\{database}\catalog from data\{database}\extracted with an AI agent installed on this machine.
rem Options are passed to Generate-Docs.ps1, e.g.: Generate-Docs.bat -List   or   Generate-Docs.bat -Database MyDb -Agent claude
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Generate-Docs.ps1" %*
exit /b %errorlevel%
