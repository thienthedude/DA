@echo off
setlocal EnableExtensions EnableDelayedExpansion
chcp 65001 >nul
title CareFlow - Windows Web Launcher

set "ROOT_DIR=%~dp0"
if "%ROOT_DIR:~-1%"=="\" set "ROOT_DIR=%ROOT_DIR:~0,-1%"
set "SLN_PATH=%ROOT_DIR%\CareFlow.slnx"
set "WEB_PROJ=%ROOT_DIR%\src\CareFlow.Web\CareFlow.Web.csproj"
set "WEB_DLL=%ROOT_DIR%\src\CareFlow.Web\bin\Debug\net10.0\CareFlow.Web.dll"
set "URL=http://localhost:5080"

echo ==============================================================
echo   CareFlow - He thong Quan ly Benh nhan ^& Dat lich Thong minh
echo   Che do: Windows Web App (%URL%)
echo ==============================================================
echo.

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [LOI] Khong tim thay .NET SDK trong PATH.
    echo Hay cai dat .NET 10 SDK tai: https://dotnet.microsoft.com/download
    pause
    exit /b 1
)

rem Kiem tra xem cong 5080 da dang chay chua
powershell -NoProfile -Command "try { $r = Invoke-WebRequest -UseBasicParsing -Uri '%URL%/api/v1/time' -TimeoutSec 2; if ($r.StatusCode -eq 200) { exit 0 } else { exit 1 } } catch { exit 1 }" >nul 2>&1
if not errorlevel 1 (
    echo [INFO] CareFlow dang chay san tai %URL%. Dang mo trinh duyet...
    start "" "%URL%"
    exit /b 0
)

if /I "%~1"=="--build" goto :do_build
if not exist "%WEB_DLL%" goto :do_build
goto :run_app

:do_build
echo [1/2] Dang bien dich giai phap CareFlow...
dotnet build "%SLN_PATH%" -c Debug -m:1
if errorlevel 1 (
    echo [LOI] Bien dich that bai. Vui long kiem tra thong bao loi phia tren.
    pause
    exit /b 1
)

:run_app
echo [2/2] Dang khoi dong may chu CareFlow tai %URL% ...
echo       Nhan Ctrl+C trong cua so nay de dung may chu.
echo.

rem Cho may chu san sang roi tu dong mo trinh duyet
start "" /b powershell -NoProfile -WindowStyle Hidden -Command "for ($i=0; $i -lt 30; $i++) { Start-Sleep -Milliseconds 700; try { $r = Invoke-WebRequest -UseBasicParsing -Uri '%URL%/api/v1/time' -TimeoutSec 2; if ($r.StatusCode -eq 200) { Start-Process '%URL%'; break } } catch {} }"

dotnet run --no-build --project "%WEB_PROJ%" --launch-profile http
if errorlevel 1 (
    echo.
    echo [INFO] Thu chay lai co tu dong build...
    dotnet run --project "%WEB_PROJ%" --launch-profile http
)

endlocal
