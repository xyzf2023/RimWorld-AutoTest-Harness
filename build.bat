@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion
cd /d "%~dp0"
set "NO_PAUSE=0"
set "BUILD_VERBOSE="

:parseArguments
if "%~1"=="" goto argumentsReady
if /I "%~1"=="--no-pause" (
    set "NO_PAUSE=1"
) else if /I "%~1"=="--verbose" (
    set "BUILD_VERBOSE=-BuildVerbose"
) else (
    echo ERROR: Unknown argument: %~1
    exit /b 1
)
shift
goto parseArguments

:argumentsReady
REM 优先复用 PowerShell 7，不修改执行策略。
set "BUILD_POWERSHELL=pwsh.exe"
where pwsh.exe >nul 2>nul
if errorlevel 1 set "BUILD_POWERSHELL=powershell.exe"
where !BUILD_POWERSHELL! >nul 2>nul
if errorlevel 1 (
    echo ERROR: PowerShell is required for transactional artifact publishing.
    exit /b 1
)
REM 独立构建始终由存储入口设置临时目录，不信任继承的阶段路径标记。
if defined RATH_BUILD_STAGE_ID (
    !BUILD_POWERSHELL! -NoProfile -File "tools\InvokeIsolatedBuild.ps1" !BUILD_VERBOSE!
) else (
    !BUILD_POWERSHELL! -NoProfile -File "tools\InvokeBuild.ps1" !BUILD_VERBOSE!
)
set "BUILD_EXIT=!ERRORLEVEL!"
if "!NO_PAUSE!"=="0" (
    echo.
    echo Press any key to close this window...
    pause >nul
)
exit /b !BUILD_EXIT!
