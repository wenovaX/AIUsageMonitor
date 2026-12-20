@echo off
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0build.ps1" -Target Device
exit /b %errorlevel%
