[CmdletBinding()]
param(
    [string]$RimWorldPath = $env:RIMWORLD_DIR,
    [string]$Case = 'Harness.SelfTest.Basic',
    [string]$Profile = 'default',
    [string]$ProfilePath = '',
    [ValidateSet('FullVanilla', 'LeanLocal')]
    [string]$EnvironmentProfile = 'FullVanilla',
    [switch]$All,
    [switch]$BuildHarness,
    [switch]$NoDeploy,
    [switch]$NoAutoExit,
    [switch]$Bridge,
    [string]$AgentToken = '',
    [int]$StartupTimeoutSeconds = 240,
    [int]$RunTimeoutSeconds = 900,
    [string]$DesktopName = '',
    [string]$EvidencePath = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'lib/PoolLease.ps1')
. (Join-Path $PSScriptRoot 'lib/LauncherProfile.ps1')
Assert-LauncherProfileArguments $Profile ($PSBoundParameters.ContainsKey('Profile')) $ProfilePath ($PSBoundParameters.ContainsKey('ProfilePath'))
if ($DesktopName) { throw 'The pooled HiddenUI launcher assigns a dedicated desktop per run.' }
if ($Bridge) { throw 'This launcher uses RuntimeAgent. Use -AgentToken for an explicit token.' }

# 兼容原实验入口，桌面、进程树和证据由同一个持锁 worker 管理。
$launchArgs = @{ LaunchMode = 'HiddenUI' }
foreach ($key in $PSBoundParameters.Keys) {
    if ($key -notin @('DesktopName','EvidencePath','Bridge')) { $launchArgs[$key] = $PSBoundParameters[$key] }
}
. (Join-Path $PSScriptRoot 'lib/HarnessStorage.ps1')
$runs = Get-HarnessRunsRoot
if ($EvidencePath) {
    $EvidencePath = [IO.Path]::GetFullPath($EvidencePath)
    $allowed = @('IsolatedDesktopSpike','IsolatedDesktopSpikeGate') | Where-Object {
        $EvidencePath.StartsWith((Join-Path $runs $_) + '\',[StringComparison]::OrdinalIgnoreCase)
    }
    if (!$allowed -or [IO.Path]::GetExtension($EvidencePath) -ne '.json' -or [IO.File]::Exists($EvidencePath)) {
        throw 'Spike evidence export requires a new JSON path inside runs/IsolatedDesktopSpike or runs/IsolatedDesktopSpikeGate.'
    }
    Assert-PoolLeasePath $EvidencePath
}

$runDirectory = ''
& (Join-Path $PSScriptRoot 'run-tests.ps1') @launchArgs 6>&1 | ForEach-Object {
    $line = [string]$_
    if ($line -match '^\[Harness Launcher\] Run directory:\s*(.+)$') { $runDirectory = $Matches[1].Trim() }
    Write-Host $line
}
$code = $LASTEXITCODE
if ($runDirectory) {
    if ([IO.Directory]::GetParent([IO.Path]::GetFullPath($runDirectory)).FullName -ne $runs) { throw 'Unexpected pool run directory.' }
    $source = Join-Path $runDirectory 'HiddenUiProcessLaunch.json'
    Write-Host "[IsolatedDesktop Spike] launchEvidence=$source"
    if ($EvidencePath -and [IO.File]::Exists($source)) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($EvidencePath))
        [IO.File]::Copy($source,$EvidencePath,$false)
    }
}
exit $code
