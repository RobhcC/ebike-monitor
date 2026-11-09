@echo off
cd /d "%~dp0"

echo.
echo  ==========================================
echo   电动车卫士 上位机
echo  ==========================================
echo.
echo  正在启动，首次运行需要先编译（约 1 分钟）...
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-app.ps1" -Run

if errorlevel 1 (
    echo.
    echo  启动失败。上面有报错信息，把它发给我。
    pause
)
