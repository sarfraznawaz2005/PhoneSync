@echo off
rem Commits and pushes: Claude writes the commit message from the changes. It does not ask first.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\push.ps1"
if errorlevel 1 (echo. & echo NOT PUSHED. & pause & exit /b 1)
pause
