[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$programPath = Join-Path $repoRoot 'tools\NonActivatingProcessLauncher\Program.cs'
$wrapperPath = Join-Path $repoRoot 'launcher\run-tests-isolated-desktop-spike.ps1'
$program = Get-Content -LiteralPath $programPath -Raw
$wrapper = Get-Content -LiteralPath $wrapperPath -Raw

$pass = 0
$fail = 0
function Check([bool]$Condition, [string]$Name) {
    if ($Condition) { $script:pass++; Write-Host "[PASS] $Name" }
    else { $script:fail++; Write-Host "[FAIL] $Name" }
}

Check ($program -match 'CreateDesktopW') 'helper uses CreateDesktopW'
Check ($program -match 'lpDesktop\s*=\s*isolatedDesktop\s*\?\s*desktopName') 'helper assigns STARTUPINFO.lpDesktop only for isolated launch'
Check ($program -match 'CreateProcessW') 'helper launches child with CreateProcessW'
Check ($program -match 'WaitForSingleObject') 'helper supervises the child process (waits for child exit)'
Check ($program -match 'desktopHandleHeldByHelper') 'helper holds the desktop handle while the child runs'
Check ($program -match 'GetThreadDesktop') 'helper records its own desktop identity'
Check ($program -match 'GetUserObjectInformationW') 'helper resolves desktop UOI_NAME'
Check ($program -match 'isolatedDesktop') 'helper writes isolatedDesktop evidence'
Check ($program -match 'desktopName') 'helper writes desktopName evidence'
Check ($program -match 'desktopClosedAtExit') 'helper records final desktop close state'
Check ($program -notmatch 'SwitchDesktop') 'helper never switches user input desktop'
Check ($program -notmatch '(?m)^[^/]*\bSetThreadDesktop\b') 'helper never moves itself onto isolated desktop'
Check ($program -notmatch 'SetForegroundWindow') 'helper never performs focus restoration'
Check ($program -notmatch 'MoveWindow') 'helper does not manipulate RimWorld window geometry'

Check ($wrapper -match "LaunchMode\s*=\s*'HiddenUI'") 'spike requests pooled HiddenUI'
Check ($wrapper -match "Join-Path .PSScriptRoot 'run-tests\.ps1'") 'spike uses the common launcher'
Check ($wrapper -notmatch 'function Start-Process|--desktop-name-base64') 'spike delegates process creation to the pool worker'
Check ($wrapper -notmatch 'HiddenWindowHost') 'spike does not require HiddenWindowHost'
Check ($wrapper -notmatch 'parentHWND') 'spike does not use Unity parentHWND'
Check ($wrapper -notmatch 'SetForegroundWindow') 'spike does not restore foreground after a steal'
Check ($wrapper -match 'HiddenUiProcessLaunch\.json') 'spike exports evidence from the reported run'

Write-Host "M3-B5B Isolated Desktop Spike contract smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
exit 0
