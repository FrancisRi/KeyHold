@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\Build.ps1" -ForLaunch
if errorlevel 1 (
    pause
    exit /b 1
)
start "" "%~dp0.build\desktop\KeyHold.exe"
