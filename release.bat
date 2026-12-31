@echo off
rem Publishes a release: asks for the version, builds and checks both apps, writes the notes, commits,
rem pushes and makes the GitHub release. Or give the number: release.bat 1.0.0
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\release.ps1" %*
if errorlevel 1 (echo. & echo RELEASE FAILED. & pause & exit /b 1)
pause
