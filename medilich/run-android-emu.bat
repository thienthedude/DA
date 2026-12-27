@echo off
setlocal EnableExtensions EnableDelayedExpansion
chcp 65001 >nul
title CareFlow - Android Emulator Launcher

set "ROOT_DIR=%~dp0"
if "%ROOT_DIR:~-1%"=="\" set "ROOT_DIR=%ROOT_DIR:~0,-1%"
set "SLN_PATH=%ROOT_DIR%\CareFlow.slnx"
set "WEB_PROJ=%ROOT_DIR%\src\CareFlow.Web\CareFlow.Web.csproj"
set "WEB_DLL=%ROOT_DIR%\src\CareFlow.Web\bin\Debug\net10.0\CareFlow.Web.dll"
set "PORT=5080"
set "APP_URL=http://localhost:%PORT%"

echo ==============================================================
echo   CareFlow - Mo truc tiep tren Android Emulator (Mobile PWA)
echo ==============================================================
echo.

where dotnet >nul 2>&1
if errorlevel 1 goto :no_dotnet

rem 1. Tu dong tim Android SDK (adb.exe va emulator.exe)
set "SDK_DIR="
if defined ANDROID_HOME if exist "%ANDROID_HOME%\platform-tools\adb.exe" set "SDK_DIR=%ANDROID_HOME%"
if not defined SDK_DIR if defined ANDROID_SDK_ROOT if exist "%ANDROID_SDK_ROOT%\platform-tools\adb.exe" set "SDK_DIR=%ANDROID_SDK_ROOT%"
if not defined SDK_DIR if exist "%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe" set "SDK_DIR=%LOCALAPPDATA%\Android\Sdk"
if not defined SDK_DIR if exist "C:\Android\Sdk\platform-tools\adb.exe" set "SDK_DIR=C:\Android\Sdk"

set "ADB_EXE="
set "EMU_EXE="
if defined SDK_DIR (
    if exist "%SDK_DIR%\platform-tools\adb.exe" set "ADB_EXE=%SDK_DIR%\platform-tools\adb.exe"
    if exist "%SDK_DIR%\emulator\emulator.exe" set "EMU_EXE=%SDK_DIR%\emulator\emulator.exe"
)
if not defined ADB_EXE (
    for /f "delims=" %%I in ('where adb 2^>nul') do if not defined ADB_EXE set "ADB_EXE=%%I"
)
if not defined EMU_EXE (
    for /f "delims=" %%I in ('where emulator 2^>nul') do if not defined EMU_EXE set "EMU_EXE=%%I"
)

if not defined ADB_EXE goto :no_android_sdk

echo [OK] Tim thay ADB: "%ADB_EXE%"

rem 2. Kiem tra xem da co thiet bi / Emulator nao dang online chua
set "ONLINE_DEVICE="
for /f "skip=1 tokens=1,2" %%A in ('"%ADB_EXE%" devices 2^>nul') do (
    if /I "%%B"=="device" if not defined ONLINE_DEVICE set "ONLINE_DEVICE=%%A"
)

if defined ONLINE_DEVICE (
    echo [OK] Phat hien thiet bi/Emulator dang chay: !ONLINE_DEVICE!
    goto :start_backend
)

rem Chua co emulator online -> liet ke va khoi dong AVD
set "AVD_NAME=%~1"
if defined AVD_NAME goto :boot_avd
if not defined EMU_EXE goto :no_emu_exe

echo [INFO] Chua co Emulator dang chay. Dang tim danh sach AVD...
set /a AVD_COUNT=0
for /f "delims=" %%A in ('"%EMU_EXE%" -list-avds 2^>nul') do (
    set /a AVD_COUNT+=1
    set "AVD_!AVD_COUNT!=%%A"
    echo    [!AVD_COUNT!] %%A
)
if !AVD_COUNT! EQU 0 goto :no_avd
if !AVD_COUNT! EQU 1 (
    set "AVD_NAME=!AVD_1!"
    goto :boot_avd
)
set /p "AVD_PICK=Chon so thu tu AVD muon mo [Mac dinh 1]: "
if "!AVD_PICK!"=="" set "AVD_PICK=1"
for %%N in (!AVD_PICK!) do set "AVD_NAME=!AVD_%%N!"

:boot_avd
echo [1/4] Dang khoi dong Android Emulator: !AVD_NAME! ...
start "Android Emulator - !AVD_NAME!" "%EMU_EXE%" -avd "!AVD_NAME!" -netdelay none -netspeed full

echo [INFO] Dang cho Emulator khoi dong hoan tat (co the mat 15-45 giay)...
"%ADB_EXE%" wait-for-device >nul 2>&1
:wait_boot
for /f "delims=" %%B in ('"%ADB_EXE%" shell getprop sys.boot_completed 2^>nul') do set "BOOTED=%%B"
if not "!BOOTED!"=="1" (
    timeout /t 2 /nobreak >nul
    goto :wait_boot
)
echo [OK] Android Emulator da khoi dong xong!

:start_backend
rem 3. Khoi dong CareFlow.Web lang nghe 0.0.0.0:5080 (neu chua chay)
powershell -NoProfile -Command "try { $r = Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:%PORT%/api/v1/time' -TimeoutSec 2; if ($r.StatusCode -eq 200) { exit 0 } else { exit 1 } } catch { exit 1 }" >nul 2>&1
if not errorlevel 1 (
    echo [2/4] May chu CareFlow da dang chay tren cong %PORT%.
    goto :connect_adb
)

if exist "%WEB_DLL%" goto :launch_server
echo [2/4] Dang bien dich CareFlow...
dotnet build "%SLN_PATH%" -c Debug -m:1
if errorlevel 1 goto :build_failed

:launch_server
echo [2/4] Dang khoi dong may chu CareFlow tren 0.0.0.0:%PORT% ...
start "CareFlow Server Android :%PORT%" cmd /k "chcp 65001 >nul & dotnet run --no-build --project ""%WEB_PROJ%"" --launch-profile android-emu"
echo [INFO] Dang cho may chu CareFlow san sang...
powershell -NoProfile -Command "for ($i=0; $i -lt 35; $i++) { Start-Sleep -Milliseconds 700; try { $r = Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:%PORT%/api/v1/time' -TimeoutSec 2; if ($r.StatusCode -eq 200) { exit 0 } } catch {} }; exit 1" >nul 2>&1
if errorlevel 1 goto :server_timeout

:connect_adb
rem 4. Chuyen tiep cong ADB Reverse va mo CareFlow PWA tren Emulator
echo [3/4] Dang noi cong ADB Reverse (tcp:%PORT% -^> tcp:%PORT%)...
"%ADB_EXE%" reverse tcp:%PORT% tcp:%PORT%
if errorlevel 1 (
    echo [CANH BAO] Khong chay duoc adb reverse, chuyen sang dia chi http://10.0.2.2:%PORT%
    set "APP_URL=http://10.0.2.2:%PORT%"
)

echo [4/4] Dang mo CareFlow Mobile App tai !APP_URL! tren Android Emulator...
"%ADB_EXE%" shell am start -a android.intent.action.VIEW -d "!APP_URL!" >nul 2>&1

echo.
echo ==============================================================
echo   DA MO THANH CONG CAREFLOW TREN ANDROID EMULATOR!
echo   - URL trong Emulator : !APP_URL!
echo   - URL tren Windows   : http://localhost:%PORT%
echo   - Meo cai nhu App    : Trong Chrome tren Emulator, bam dau 3 cham
echo                          -^> "Add to Home screen / Install app" de
echo                          ghim CareFlow thanh icon ung dung rieng!
echo ==============================================================
echo.
pause
exit /b 0

:no_dotnet
echo [LOI] Khong tim thay .NET SDK trong PATH.
pause
exit /b 1

:no_android_sdk
echo [CANH BAO] Chua tim thay Android SDK / adb.exe tren may.
echo.
echo De chay tren Android Emulator, ban chi can lam 1 trong 2 cach sau:
echo   Cach A - Dung Android CLI (nhanh nhat):
echo     1. Mo PowerShell va cai Android CLI:
echo        curl -fsSL https://dl.google.com/android/cli/latest/windows_x86_64/install.cmd -o "%%TEMP%%\i.cmd" ^&^& "%%TEMP%%\i.cmd"
echo     2. Tao may ao:  android emulator create
echo     3. Hoac mo bang "Android Device Hub" trong IDE.
echo.
echo   Cach B - Dung Android Studio:
echo     Cai Android Studio -^> Device Manager -^> Create Virtual Device (AVD).
echo.
set /p "FALLBACK=Ban co muon mo tam CareFlow tren trinh duyet Windows ngay bay gio khong? (Y/N): "
if /I "!FALLBACK!"=="Y" call "%ROOT_DIR%\run-windows.bat"
exit /b 1

:no_emu_exe
echo [CANH BAO] Khong tim thay emulator.exe va chua co thiet bi nao noi ADB.
echo Hay bat san Android Emulator hoac cam dien thoai bat USB Debugging roi chay lai.
pause
exit /b 1

:no_avd
echo [CANH BAO] Chua co may ao Android (AVD) nao duoc tao.
echo Hay mo Android Studio Device Manager hoac Android Device Hub de tao 1 AVD roi chay lai script nay.
pause
exit /b 1

:build_failed
echo [LOI] Bien dich that bai.
pause
exit /b 1

:server_timeout
echo [LOI] May chu chua phan hoi kip tren cong %PORT%. Kiem tra cua so CareFlow Server.
pause
exit /b 1
