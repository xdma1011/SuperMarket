@echo off
rem ===================================================================
rem upload-github.bat - saves all changes on the current branch and
rem uploads it to GitHub. Shows the files and asks before doing anything.
rem Never touches main, never forces, refuses keys/settings/backups.
rem The work is done in scripts\upload-github.ps1.
rem ===================================================================
setlocal
title Supermarket - Upload to GitHub
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\upload-github.ps1" %*
set "RESULT=%ERRORLEVEL%"
echo.
echo Press any key to close this window . . .
pause >nul
exit /b %RESULT%
