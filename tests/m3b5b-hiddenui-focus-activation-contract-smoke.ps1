[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$programPath = Join-Path $repoRoot 'tools\NonActivatingProcessLauncher\Program.cs'
$projectPath = Join-Path $repoRoot 'tools\NonActivatingProcessLauncher\NonActivatingProcessLauncher.csproj'
$launcherPath = Join-Path $repoRoot 'launcher\run-tests.ps1'
$buildPath = Join-Path $repoRoot 'build.bat'

$pass = 0
$fail = 0
function Check([bool]$Condition, [string]$Name) {
    if ($Condition) {
        $script:pass++
        Write-Host "[PASS] $Name"
    }
    else {
        $script:fail++
        Write-Host "[FAIL] $Name"
    }
}

Check (Test-Path -LiteralPath $programPath) 'NonActivatingProcessLauncher Program.cs exists'
Check (Test-Path -LiteralPath $projectPath) 'NonActivatingProcessLauncher csproj exists'
Check (Test-Path -LiteralPath $launcherPath) 'run-tests.ps1 exists'
Check (Test-Path -LiteralPath $buildPath) 'build.bat exists'

$program = if (Test-Path -LiteralPath $programPath) { Get-Content -LiteralPath $programPath -Raw } else { '' }
$project = if (Test-Path -LiteralPath $projectPath) { Get-Content -LiteralPath $projectPath -Raw } else { '' }
$launcher = if (Test-Path -LiteralPath $launcherPath) { Get-Content -LiteralPath $launcherPath -Raw } else { '' }
$build = (Get-Content -LiteralPath (Join-Path $repoRoot 'tools/build-full.slnf') -Raw) +
    (Get-Content -LiteralPath (Join-Path $repoRoot 'tools/InvokeBuild.ps1') -Raw)

Check ($program -match 'CreateProcessW') 'helper launches through CreateProcessW'
Check ($program -match 'STARTF_USESHOWWINDOW') 'helper sets STARTF_USESHOWWINDOW'
Check ($program -match 'SW_SHOWNOACTIVATE') 'helper requests SW_SHOWNOACTIVATE'
Check ($program -notmatch 'SetForegroundWindow\s*\(') 'helper never calls SetForegroundWindow (no focus restoration hack)'
Check ($program -notmatch 'ShowWindow\s*\(') 'helper never post-processes the child window with ShowWindow'
Check ($program -match 'foregroundPidBefore') 'helper records foreground PID before CreateProcessW'
Check ($program -match 'foregroundPidAfterCreate') 'helper records foreground PID immediately after CreateProcessW'
Check ($project -match '<TargetFramework>net472</TargetFramework>') 'helper targets net472'
Check ($project -match 'bin\\nonactivatinglauncher') 'helper output goes to bin\nonactivatinglauncher'

Check ($build -match 'NonActivatingProcessLauncher\.csproj') 'root build includes NonActivatingProcessLauncher'
Check ($build -match "nonactivatinglauncher = 'NonActivatingProcessLauncher'") 'root build reports NonActivatingProcessLauncher status'

Check ($launcher -match 'NonActivatingLauncherExe') 'launcher exposes/uses NonActivatingLauncherExe'
Check ($launcher -match 'HiddenUiProcessLaunch\.json') 'HiddenUI writes structured launch evidence'
Check ($launcher -match 'startupShowCommand.*SW_SHOWNOACTIVATE|SW_SHOWNOACTIVATE.*startupShowCommand') 'launcher verifies SW_SHOWNOACTIVATE launch evidence'
Check ($launcher -match 'HarnessNonActivatingProcessLaunch') 'launcher verifies helper evidence schema'
Check ($launcher -match 'if \(\$isHiddenUi\)[\s\S]*NonActivatingProcessLauncher') 'HiddenUI path uses non-activating helper'
Check ($launcher -match "else \{ 'OfflineProcessLaunch.json' \}" -and
    $launcher.Contains('[Diagnostics.Process]::Start($info)') -and
    $launcher.Contains('$hiddenUiLaunchEvidence.isolatedDesktop -ne $isHiddenUi')) 'Foreground uses the offline helper without an isolated desktop'
Check ($launcher -notmatch 'SetForegroundWindow\s*\(') 'production launcher never calls SetForegroundWindow to steal focus back'
Check ($launcher -notmatch 'ShowWindow\s*\(') 'production launcher never post-processes RimWorld with ShowWindow'
Check ($launcher -notmatch '(?m)^[^#\r\n]*SW_HIDE') 'production launcher does not execute an SW_HIDE path'

Write-Host "M3-B5B HiddenUI focus-activation contract smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
exit 0
