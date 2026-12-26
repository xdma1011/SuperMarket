@echo off
rem choose-database.bat - first install of a shop: pick SQL Server or PostgreSQL (once).
setlocal
cd /d "%~dp0"
call "%~dp0scripts\_discover.bat"
if errorlevel 1 goto :end
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\choose-database.ps1" -ApiProject "%API_PROJECT%" -DbProject "%DB_PROJECT%"
:end
echo.
echo Press any key to close this window . . .
pause >nul
