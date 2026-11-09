@echo off
cd /d "%~dp0"

echo.
echo  ==========================================
echo   一键演示：Broker + 模拟终端 + 上位机
echo  ==========================================
echo.
echo  会打开 4 个窗口，请按顺序等待它们启动。
echo.

set "EXE=src\EbikeMonitor.App\bin\Debug\net9.0-windows10.0.19041.0\win10-x64\EbikeMonitor.App.exe"

if not exist "%EXE%" (
    echo  [0/4] 首次运行，先编译上位机...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-app.ps1" -Target windows
    if errorlevel 1 (
        echo.
        echo  编译失败，把上面的报错发给我。
        pause
        exit /b 1
    )
)

echo  [1/4] 启动本地 MQTT Broker...
start "EbikeMonitor-Broker" cmd /k dotnet run --project src\EbikeMonitor.TestBroker
timeout /t 5 /nobreak >nul

echo  [2/4] 启动终端模拟器（推车场景，4 倍速，循环播放）...
start "EbikeMonitor-Simulator" cmd /k dotnet run --project src\EbikeMonitor.Simulator -- --scenario push --speed 4 --loop
timeout /t 4 /nobreak >nul

echo  [3/4] 启动上位机...
start "" "%EXE%"
timeout /t 6 /nobreak >nul

echo  [4/4] 启动控制台监控（看原始报文用）...
start "EbikeMonitor-Probe" cmd /k dotnet run --project src\EbikeMonitor.Probe

echo.
echo  ==========================================
echo   全部启动完毕。在上位机窗口里：
echo     服务器地址  127.0.0.1
echo     端口        1883
echo     点「连接」
echo  ==========================================
echo.
echo  关掉本窗口不会关闭其他窗口。
pause
