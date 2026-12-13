@echo off
rem Builds a fresh signed PhoneSync.apk into the dist folder (replaces the old one).
rem Optional: create-apk.bat -Install   (also installs on a USB-connected phone with adb)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0create-apk.ps1" %*
set ERR=%ERRORLEVEL%
if not "%ERR%"=="0" echo. & echo BUILD FAILED (code %ERR%)
if "%PHONESYNC_NOPAUSE%"=="" pause
exit /b %ERR%
