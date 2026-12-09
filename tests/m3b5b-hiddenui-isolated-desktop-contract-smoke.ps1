[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$launcher = Join-Path $repoRoot 'launcher\run-tests.ps1'
$helperProject = Join-Path $repoRoot 'tools\NonActivatingProcessLauncher\Program.cs'
$build = Join-Path $repoRoot 'build.bat'

$pass = 0
$fail = 0
function Check([bool]$Condition, [string]$Name) {
    if ($Condition) { $script:pass++; Write-Host "[PASS] $Name" }
    else { $script:fail++; Write-Host "[FAIL] $Name" }
}
function Parse-PowerShell([string]$Path) {
    $tokens = $null
    $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    return @($errors)
}

Check (Test-Path -LiteralPath $launcher -PathType Leaf) 'launcher exists'
Check (Test-Path -LiteralPath $helperProject -PathType Leaf) 'helper source exists'
$parseErrors = @(Parse-PowerShell $launcher)
Check ($parseErrors.Count -eq 0) 'PowerShell parser accepts launcher' (($parseErrors | ForEach-Object Message) -join "`n")

$launcherText = Get-Content -LiteralPath $launcher -Raw
$helperText = Get-Content -LiteralPath $helperProject -Raw

# --- Production HiddenUI = isolated Windows Desktop backend ----------------
Check ($launcherText -match 'if \(\$isHiddenUi\)[\s\S]*CreateDesktopW|if \(\$isHiddenUi\)[\s\S]*--desktop-name-base64') 'production HiddenUI launches through the isolated-desktop helper'
Check ($launcherText -match 'desktop-name-base64') 'production HiddenUI passes a desktop name to the helper'
Check ($launcherText -match 'RimWorldAutoTestHarness\.' -and $launcherText -match 'isolated desktop=') 'production HiddenUI generates a Harness-owned unique desktop name'
Check ($launcherText -match 'hiddenUiDesktopName') 'production launcher tracks the isolated desktop name'
Check ($launcherText -match 'HiddenUiProcessLaunch\.json') 'production launcher writes immutable launch evidence'
Check ($launcherText -match 'HiddenUiDesktopSupervisorFinal\.json') 'production launcher writes final supervisor cleanup evidence'
Check ($launcherText -match 'launchSupervisorPid') 'ProcessOwnership records the supervisor PID'
Check ($launcherText -match 'launchSupervisorStartTimeUtc') 'ProcessOwnership records the supervisor start time'
Check ($launcherText -match 'launchIsolation') 'ProcessOwnership records the launch isolation mode'
Check ($launcherText -match 'WindowsDesktop') 'launchIsolation value is WindowsDesktop'
Check ($launcherText -match 'supervisor identity mismatch') 'launcher verifies supervisor PID + startTime identity'
Check ($launcherText -match 'child identity mismatch') 'launcher verifies child PID + startTime identity'
Check ($launcherText -match 'Verify-SupervisorCleanup') 'launcher verifies supervisor lifecycle on exit'
Check ($launcherText -match 'SUPERVISOR_EXITED_WHILE_RIMWORLD_ALIVE') 'supervisor exit while RimWorld alive is a hard failure (fail closed)'
Check ($launcherText -match 'SUPERVISOR_CLEANUP_FAILED') 'supervisor cleanup failure is recorded'

# --- Production HiddenUI must NOT start HiddenWindowHost / use parentHWND ---
Check ($launcherText -notmatch 'Start-HiddenHost\s+-HiddenHostExe') 'production HiddenUI does NOT start HiddenWindowHost'
Check ($launcherText -notmatch '\-parentHWND \$\(') 'production HiddenUI does NOT append -parentHWND'
Check ($launcherText -notmatch 'HiddenHostWatchIdentity') 'production launcher does not write hidden-host watch identity'
Check ($launcherText -notmatch 'hiddenHost\.hwnd') 'production launcher does not reference a host HWND'
Check ($launcherText -notmatch 'SetForegroundWindow\s*\(') 'launcher never calls SetForegroundWindow (no focus restoration)'
Check ($launcherText -notmatch 'SwitchDesktop') 'launcher never calls SwitchDesktop'
Check ($launcherText -notmatch 'SetThreadDesktop') 'launcher never moves itself onto the isolated desktop'
Check ($launcherText -notmatch 'MoveWindow') 'launcher never manipulates RimWorld window geometry'
Check ($launcherText -notmatch '(?m)^[^#\r\n]*\bSW_HIDE\b') 'launcher never executes an SW_HIDE path'

# 前台与后台共用离线启动辅助程序，只有 HiddenUI 附加独立桌面。
Check ($launcherText -match "else \{ 'OfflineProcessLaunch.json' \}" -and
    $launcherText.Contains('[Diagnostics.Process]::Start($info)') -and
    $launcherText.Contains('$hiddenUiLaunchEvidence.isolatedDesktop -ne $isHiddenUi')) 'Foreground uses the offline helper without an isolated desktop'

# --- Legacy parentHWND retained as source only ------------------------------
$legacyHost = Join-Path $repoRoot 'tools\HiddenWindowHost\Program.cs'
Check (Test-Path -LiteralPath $legacyHost -PathType Leaf) 'legacy HiddenWindowHost source still exists'
Check ($launcherText -match 'function Start-HiddenHost') 'legacy Start-HiddenHost function retained'
Check ($launcherText -match 'function Stop-HiddenHost') 'legacy Stop-HiddenHost function retained'

# --- Helper supervisor + handoff contract -----------------------------------
Check ($helperText -match 'CreateDesktopW') 'helper uses CreateDesktopW'
Check ($helperText -match 'WaitForSingleObject') 'helper supervises the child (waits for exit)'
Check ($helperText -match 'desktopHandleHeldByHelper') 'helper holds the desktop handle while the child runs'
Check ($helperText -match 'HarnessIsolatedDesktopSupervisorFinal') 'helper writes final supervisor evidence schema'
Check ($helperText -match 'childExited') 'final evidence records childExited'
Check ($helperText -match 'desktopClosed') 'final evidence records desktopClosed'
Check ($helperText -match 'desktopCloseWin32Error') 'final evidence records desktop close error'
Check ($helperText -match 'TerminateProcess') 'helper can terminate the exact native child handle on pre-handoff failure'
Check ($helperText -match 'launchEvidenceCommitted') 'helper has an explicit immutable-evidence ownership handoff state'
Check ($helperText -match 'TerminateAndConfirmExactChild') 'helper centralizes exact-handle fail-closed cleanup'
Check ($helperText -match 'waitResult == WAIT_OBJECT_0') 'helper only claims normal child exit after WAIT_OBJECT_0'
Check ($helperText -match 'childWaitResult') 'final evidence records native child wait result'
Check ($helperText -match 'childWaitFallbackTerminateUsed') 'final evidence records abnormal wait fallback termination'
Check ($helperText -notmatch 'SwitchDesktop') 'helper never switches the user input desktop'
Check ($helperText -notmatch '(?m)^[^/]*\bSetThreadDesktop\b') 'helper never moves itself onto the isolated desktop'
Check ($helperText -notmatch 'SetForegroundWindow\s*\(') 'helper never performs focus restoration'
Check ($helperText -notmatch 'MoveWindow') 'helper does not manipulate window geometry'

# --- Build integration -------------------------------------------------------
$buildText = Get-Content -LiteralPath (Join-Path $repoRoot 'tools/build-full.slnf') -Raw
Check ($buildText -match 'NonActivatingProcessLauncher\.csproj') 'build.bat builds NonActivatingProcessLauncher'
Check ($buildText -match 'HiddenWindowHost\.csproj') 'build.bat still builds legacy HiddenWindowHost'

# --- Spike wrapper retained for history but NOT used by production -----------
$spikeWrapper = Join-Path $repoRoot 'launcher\run-tests-isolated-desktop-spike.ps1'
Check (Test-Path -LiteralPath $spikeWrapper -PathType Leaf) 'spike wrapper retained for history/diagnostics'
Check ($launcherText -notmatch 'isolatedLaunchIntercepted') 'production launcher does not use the spike interception'

Write-Host "M3-B5B HiddenUI isolated-desktop contract smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B5B HiddenUI isolated-desktop contract smoke: PASS"
exit 0
