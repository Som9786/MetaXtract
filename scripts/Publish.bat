@echo off
rem Builds the ready-to-run MetaXtract package (publish\MetaXtract and publish\MetaXtract.zip).
rem Options are passed to Publish.ps1, e.g.: Publish.bat -FrameworkDependent -IncludeData
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Publish.ps1" %*
if errorlevel 1 (
  echo.
  echo Publish failed.
  pause
  exit /b 1
)
