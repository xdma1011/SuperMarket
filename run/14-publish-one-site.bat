@echo off
rem ===================================================================
rem run\14-publish-one-site.bat - builds the admin panel and the API into
rem ONE folder (and a .zip next to it), ready to upload to a Windows/IIS
rem host such as Somee: one site, one address, no CORS.
rem Does not touch any database. Every run writes a NEW folder.
rem   14-publish-one-site.bat            the host must have .NET 10
rem   14-publish-one-site.bat full       carries .NET 10 inside (64-bit, bigger)
rem The folder contains appsettings.json (database password) - do not share it.
rem ===================================================================

setlocal enabledelayedexpansion
title Supermarket - Publish
call "%~dp0_find.bat"
if not defined API_PROJECT (
    echo [FAILED] API project not found.
    goto :end_fail
)
if not defined ADMINWEB_DIR (
    echo [FAILED] Admin web project not found ^(no folder with angular.json^).
    goto :end_fail
)
where dotnet >nul 2>&1
if errorlevel 1 (
    echo [FAILED] .NET SDK 10 not found. https://dotnet.microsoft.com/download
    goto :end_fail
)
where npm >nul 2>&1
if errorlevel 1 (
    echo [FAILED] Node.js / npm not found. https://nodejs.org
    goto :end_fail
)
for /f %%t in ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd-HHmmss"') do set "STAMP=%%t"
set "OUT=!REPO_ROOT!\publish\site-!STAMP!"
set "WEB_OUT=!REPO_ROOT!\publish\web-!STAMP!"
set "MODE="
if /i "%~1"=="full" set "MODE=-r win-x64 --self-contained true"

echo === 1/3 Admin panel ===
cd /d "!ADMINWEB_DIR!"
if not exist "node_modules\" (
    call npm ci
    if errorlevel 1 goto :step_fail
)
call npx ng build --configuration production --output-path "!WEB_OUT!"
if errorlevel 1 goto :step_fail

echo === 2/3 API ===
dotnet publish "!API_PROJECT!" -c Release !MODE! -o "!OUT!"
if errorlevel 1 goto :step_fail
xcopy "!WEB_OUT!\browser" "!OUT!\wwwroot\" /e /i /q /y
if errorlevel 1 goto :step_fail
if not exist "!OUT!\wwwroot\index.html" goto :step_fail

echo === 3/3 Zip ===
powershell -NoProfile -Command "Compress-Archive -Path '!OUT!\*' -DestinationPath '!OUT!.zip'"
if errorlevel 1 goto :step_fail

echo.
echo Done: !OUT!.zip
echo Upload its CONTENTS to the root folder of the site.
echo Press any key to close this window . . .
pause >nul
exit /b 0

:step_fail
echo [FAILED] See the messages above.
:end_fail
echo.
echo Press any key to close this window . . .
pause >nul
exit /b 1
