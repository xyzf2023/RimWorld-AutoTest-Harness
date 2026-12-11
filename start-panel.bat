@echo off
chcp 65001 >nul
setlocal

set "SCRIPT_DIR=%~dp0"
set "REPO_DIR=%SCRIPT_DIR:~0,-1%"
set "PANEL_EXE=%REPO_DIR%\bin\panel\RimWorldAutoTestHarness.Panel.exe"

if not exist "%PANEL_EXE%" (
    echo ============================================================
    echo   RimWorld AutoTest Harness Control Panel / 本地控制面板
    echo ============================================================
    echo.
    echo [提示 / Notice] 尚未检测到控制面板程序（未构建或下载不完整）。
    echo 请先双击根目录的 build.bat 完成构建，或前往 GitHub 下载完整发布包。
    echo Panel binary not found. Please run build.bat first.
    echo.
    pause
    exit /b 1
)

dotnet --list-runtimes 2>nul | findstr /i /c:"Microsoft.AspNetCore.App 10." >nul
if errorlevel 1 (
    echo ============================================================
    echo   缺少 .NET 10 运行时 / Missing .NET 10 Runtime
    echo ============================================================
    echo.
    echo [提示] 运行本地控制面板需要免费的 ASP.NET Core 10 运行时（无需安装庞大 SDK）。
    echo [Info] The local Web Panel requires the free ASP.NET Core 10 Runtime.
    echo.
    echo 请前往微软官网下载并安装（Windows x64 Hosting Bundle 或 ASP.NET Core Runtime 10）：
    echo Download from Microsoft:
    echo   https://dotnet.microsoft.com/download/dotnet/10.0
    echo.
    echo 安装完成后，重新双击 start-panel.bat 即可使用。
    echo.
    pause
    exit /b 1
)

if not "%~1"=="" (
    "%PANEL_EXE%" --repo "%REPO_DIR%" %*
    exit /b %ERRORLEVEL%
)

powershell.exe -NoProfile -WindowStyle Hidden -Command "Start-Process -FilePath $env:PANEL_EXE -ArgumentList '--repo',('\"' + $env:REPO_DIR + '\"'),'--open-browser','--exit-on-idle' -WindowStyle Hidden"
exit /b 0
