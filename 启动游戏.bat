@echo off
setlocal
cd /d "%~dp0DotNETPvZ_DX_PC\bin\Release\net10.0-windows" || exit /b 1
if not exist "LAWN.exe" exit /b 1
if not exist "Assets.zip" (
    echo Missing Assets.zip in %CD%
    exit /b 1
)
start "" "LAWN.exe"
