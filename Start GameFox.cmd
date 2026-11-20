@echo off
cd /d "%~dp0"
if not exist "%~dp0artifacts\app\GameFox.exe" (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build.ps1"
  if errorlevel 1 exit /b 1
)
start "" "%~dp0artifacts\app\GameFox.exe"
