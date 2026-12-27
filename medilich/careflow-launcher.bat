@echo off
setlocal EnableExtensions EnableDelayedExpansion
chcp 65001 >nul
title CareFlow - Bang dieu khien khoi chay nhanh

set "ROOT_DIR=%~dp0"
if "%ROOT_DIR:~-1%"=="\" set "ROOT_DIR=%ROOT_DIR:~0,-1%"

:menu
cls
echo ==============================================================
echo     CareFlow v2 - Intelligent Scheduling Launcher (Windows)
echo ==============================================================
echo.
echo   [1] Chay CareFlow tren Windows (Web App - http://localhost:5080)
echo   [2] Chay CareFlow tren Android Emulator (Mobile PWA + ADB)
echo   [3] Bien dich lai toan bo Solution (Debug - 0 canh bao)
echo   [4] Chay bo kiem thu tu dong (CareFlow.Checks + CareFlow.Tests)
echo   [0] Thoat
echo.
set "CHOICE="
set /p "CHOICE=Nhap lua chon cua ban (0-4): "

if "%CHOICE%"=="1" goto :opt_win
if "%CHOICE%"=="2" goto :opt_android
if "%CHOICE%"=="3" goto :opt_build
if "%CHOICE%"=="4" goto :opt_test
if "%CHOICE%"=="0" exit /b 0

echo Lua chon khong hop le. Vui long thu lai.
timeout /t 1 /nobreak >nul
goto :menu

:opt_win
call "%ROOT_DIR%\run-windows.bat"
goto :menu

:opt_android
call "%ROOT_DIR%\run-android-emu.bat"
goto :menu

:opt_build
echo.
dotnet build "%ROOT_DIR%\CareFlow.slnx" -c Debug -m:1
echo.
pause
goto :menu

:opt_test
echo.
echo === CareFlow.Checks ===
dotnet run --project "%ROOT_DIR%\tests\CareFlow.Checks"
echo.
echo === CareFlow.Tests (xUnit) ===
dotnet test "%ROOT_DIR%\tests\CareFlow.Tests\CareFlow.Tests.csproj"
echo.
pause
goto :menu
