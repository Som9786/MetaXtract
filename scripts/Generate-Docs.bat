@echo off
rem Generates data\catalog from data\extracted with an AI agent installed on this machine.
rem Options are passed to Generate-Docs.ps1, e.g.: Generate-Docs.bat -List   or   Generate-Docs.bat -Agent claude
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Generate-Docs.ps1" %*
exit /b %errorlevel%
