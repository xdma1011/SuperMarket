@echo off
rem ===================================================================
rem run\13-mobile-apps.bat - the phone apps in the "mobile" folder.
rem   1 = cashier in Chrome (http://localhost:5301)
rem   2 = admin in Chrome (http://localhost:5302)
rem   3 = cashier on an Android phone (USB)   4 = admin on an Android phone (USB)
rem   5 = tests for both apps (no server needed)
rem   6 = build the cashier PWA for a web server (asks for the API address)
rem   8 = cashier as a Windows program   9 = build SupermarketCashier.exe (needs Visual Studio C++ with ATL)
rem   7 = build both APKs (the app asks for the server address on first run)
rem The API (run\1-api.bat) must be running on port 5000 for 1-4.
rem Flutter: from PATH, else %USERPROFILE%\flutter.
rem ===================================================================
setlocal enabledelayedexpansion
chcp 65001 >nul
title Supermarket - Phone Apps
call "%~dp0_find.bat"
if not defined CASHIER_MOBILE_DIR goto :end_fail
if not defined ADMIN_MOBILE_DIR goto :end_fail
where flutter >nul 2>&1
if errorlevel 1 if exist "%USERPROFILE%\flutter\bin\flutter.bat" set "PATH=%USERPROFILE%\flutter\bin;%PATH%"
where flutter >nul 2>&1
if errorlevel 1 (
    echo [FAILED] Flutter SDK not found: %USERPROFILE%\flutter
    goto :end_fail
)
set "TARGET=%~1"
if not defined TARGET (
    echo   1 = Cashier, Chrome - الكاشير بالمتصفح
    echo   2 = Admin, Chrome - المدير بالمتصفح
    echo   3 = Cashier, Android phone - الكاشير على تلفون
    echo   4 = Admin, Android phone - المدير على تلفون
    echo   5 = Tests - الاختبارات
    echo   6 = Build cashier PWA - تجهيز الكاشير PWA
    echo   7 = Build APKs - ملفات تثبيت الكاشير والمدير
    echo   8 = Cashier, Windows - الكاشير برنامج ويندوز
    echo   9 = Build SupermarketCashier.exe - تجهيز برنامج ويندوز
    set /p "TARGET=1-9: "
)
set "API_URL=http://localhost:5000/api/v1"
if "!TARGET!"=="1" ( cd /d "!CASHIER_MOBILE_DIR!" & set "ARGS=-d chrome --web-port 5301" & goto :chrome )
if "!TARGET!"=="2" ( cd /d "!ADMIN_MOBILE_DIR!" & set "ARGS=-d chrome --web-port 5302" & goto :chrome )
if "!TARGET!"=="3" ( cd /d "!CASHIER_MOBILE_DIR!" & set "ARGS=" & goto :phone )
if "!TARGET!"=="4" ( cd /d "!ADMIN_MOBILE_DIR!" & set "ARGS=" & goto :phone )
if "!TARGET!"=="5" goto :tests
if "!TARGET!"=="6" goto :pwa
if "!TARGET!"=="7" goto :apk
if "!TARGET!"=="8" ( cd /d "!CASHIER_MOBILE_DIR!" & call flutter run -d windows --release & goto :end_ok )
if "!TARGET!"=="9" goto :exe
echo [FAILED] Choose 1 to 9.
goto :end_fail

:chrome
echo The API must allow this address. Before run\1-api.bat:
echo   set Cors__AdditionalOrigins__0=http://localhost:5301
echo   set Cors__AdditionalOrigins__1=http://localhost:5302
goto :run

:phone
set "ADB=adb"
if exist "%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe" set "ADB=%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe"
"!ADB!" reverse tcp:5000 tcp:5000
if errorlevel 1 (
    echo [FAILED] No phone found - وصّل التلفون بالكيبل وشغّل USB debugging.
    goto :end_fail
)

:run
call flutter run !ARGS! --dart-define=API_BASE_URL=!API_URL!
if errorlevel 1 goto :end_fail
goto :end_ok

:tests
for %%d in ("!CASHIER_MOBILE_DIR!\..\core" "!CASHIER_MOBILE_DIR!" "!ADMIN_MOBILE_DIR!") do (
    cd /d "%%~d"
    call flutter analyze
    if errorlevel 1 goto :end_fail
    call flutter test
    if errorlevel 1 goto :end_fail
)
goto :end_ok

:exe
cd /d "!CASHIER_MOBILE_DIR!"
call flutter build windows --release
if errorlevel 1 goto :end_fail
echo Ready: !CASHIER_MOBILE_DIR!\build\windows\x64\runner\Release\SupermarketCashier.exe
goto :end_ok

:apk
for %%d in ("!CASHIER_MOBILE_DIR!" "!ADMIN_MOBILE_DIR!") do (
    cd /d "%%~d"
    call flutter build apk --release
    if errorlevel 1 goto :end_fail
    echo Ready: %%~d\build\app\outputs\flutter-apk\app-release.apk
)
goto :end_ok

:pwa
set "API_URL="
set /p "API_URL=API address (https://...../api/v1): "
if not defined API_URL goto :end_fail
cd /d "!CASHIER_MOBILE_DIR!"
call flutter build web --release --no-web-resources-cdn --dart-define=API_BASE_URL=!API_URL!
if errorlevel 1 goto :end_fail
echo Ready: !CASHIER_MOBILE_DIR!\build\web

:end_ok
echo.
echo [OK]
pause >nul
exit /b 0

:end_fail
echo.
echo [FAILED] See messages above.
pause >nul
exit /b 1
