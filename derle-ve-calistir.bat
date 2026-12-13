@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo WinMaster Pro derleniyor...
dotnet build WinMasterPro.csproj -c Release
if errorlevel 1 (
    echo.
    echo Derleme basarisiz oldu. .NET 8 SDK kurulu mu?  https://dotnet.microsoft.com/download/dotnet/8.0
    pause
    exit /b 1
)
echo.
echo Baslatiliyor (yonetici izni istenecek)...
start "" "bin\Release\net8.0-windows\WinMasterPro.exe"
