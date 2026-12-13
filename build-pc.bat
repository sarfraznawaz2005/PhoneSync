@echo off
rem Builds the PC app into dist\PhoneSync.exe (needs the .NET 8 SDK; users need the .NET 8 Desktop Runtime).
rem If PhoneSync is running, exit it from the tray first.
cd /d "%~dp0"
dotnet publish PhoneSync.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
set ERR=%ERRORLEVEL%
if "%ERR%"=="0" (echo. & echo DONE: %~dp0dist\PhoneSync.exe) else (echo. & echo BUILD FAILED)
if "%PHONESYNC_NOPAUSE%"=="" pause
exit /b %ERR%
