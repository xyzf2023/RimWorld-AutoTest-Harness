@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo Building NonActivatingProcessLauncher...
dotnet build "NonActivatingProcessLauncher.csproj" --configuration Release --verbosity normal
if errorlevel 1 (
    echo [FAIL] NonActivatingProcessLauncher build failed.
    exit /b 1
)

echo [OK] NonActivatingProcessLauncher build succeeded.
exit /b 0
