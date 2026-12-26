@echo off
rem ===================================================================
rem run\4-customer-app.bat - runs the Flutter customer app.
rem   1 = Chrome on this computer (http://localhost:5300)
rem   2 = Android emulator (reaches this computer as 10.0.2.2)
rem   3 = Android phone on a USB cable (adb reverse, no Wi-Fi setup)
rem Can also be started with the choice: 4-customer-app.bat 1
rem The API (run\1-api.bat) must be running on port 5000.
rem Flutter: from PATH, else %USERPROFILE%\flutter.
rem No absolute path, no assumed folder/project name - see _find.bat.
rem The window stays open at the end (success or failure).
rem ===================================================================

setlocal enabledelayedexpansion
chcp 65001 >nul
title Supermarket - Customer App
call "%~dp0_find.bat"
if not defined CUSTOMER_DIR (
    echo [FAILED] Customer app not found ^(no folder with pubspec.yaml^).
    goto :end_fail
)
where flutter >nul 2>&1
if errorlevel 1 if exist "%USERPROFILE%\flutter\bin\flutter.bat" set "PATH=%USERPROFILE%\flutter\bin;%PATH%"
where flutter >nul 2>&1
if errorlevel 1 goto :no_flutter
cd /d "!CUSTOMER_DIR!"
echo === Customer app: !CUSTOMER_DIR! ===

set "TARGET=%~1"
if not defined TARGET (
    echo.
    echo   1 = Chrome - المتصفح على هالكمبيوتر
    echo   2 = Emulator - محاكي أندرويد
    echo   3 = Phone - تلفون أندرويد موصول USB
    echo.
    set /p "TARGET=1 / 2 / 3: "
)
set "API_URL=http://localhost:5000/api/v1"
set "DEVICE_ARGS="
if "!TARGET!"=="1" goto :chrome
if "!TARGET!"=="2" goto :emulator
if "!TARGET!"=="3" goto :phone
echo [FAILED] Choose 1, 2 or 3 - اختار 1 أو 2 أو 3.
goto :end_fail

:chrome
set "DEVICE_ARGS=-d chrome --web-port 5300"
echo Chrome: the API must allow it - set Cors__AdditionalOrigins__0=http://localhost:5300 before run\1-api.bat
goto :run

:emulator
set "API_URL=http://10.0.2.2:5000/api/v1"
goto :run

:phone
set "ADB=adb"
if exist "%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe" set "ADB=%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe"
"!ADB!" reverse tcp:5000 tcp:5000
if errorlevel 1 (
    echo [FAILED] No phone found - وصّل التلفون بالكيبل وشغّل USB debugging ووافق على الرسالة عليه.
    goto :end_fail
)

:run
call flutter pub get
if errorlevel 1 (
    echo [FAILED] flutter pub get failed - see messages above.
    goto :end_fail
)
call flutter run !DEVICE_ARGS! --dart-define=API_BASE_URL=!API_URL!
if errorlevel 1 (
    echo [FAILED] flutter run exited with an error - see messages above.
    goto :end_fail
)
echo.
echo Press any key to close this window . . .
pause >nul
exit /b 0

:no_flutter
echo.
echo [FAILED] Flutter SDK not found - Flutter مش موجود على هالجهاز.
echo نزّله من https://docs.flutter.dev/get-started/install وفكّه بمجلد:
echo   %USERPROFILE%\flutter
echo وبعدين شغّل هالملف مرة تانية.

:end_fail
echo.
echo Press any key to close this window . . .
pause >nul
exit /b 1
