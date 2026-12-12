@echo off
setlocal
cd /d "%~dp0"
if not exist ".local\app\Cove.exe" (
  powershell.exe -NoProfile -File "%~dp0build.ps1" -Publish
  if errorlevel 1 (pause & exit /b 1)
)
start "" "%~dp0.local\app\Cove.exe"
