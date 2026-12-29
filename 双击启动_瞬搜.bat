@echo off
cd /d "%~dp0"
start "" /B powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -STA -File "%~dp0launch.ps1"
