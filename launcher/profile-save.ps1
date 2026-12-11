[CmdletBinding()]
param(
    [string]$RimWorldPath = $env:RIMWORLD_DIR,
    [string]$SavePath,
    [string]$ProfilePath = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) '..\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios'),
    [string]$WorkshopPath = '',
    [string[]]$ModSource = @(),
    [bool]$AllowLinkedModSource = $true,
    [ValidateSet('NoWindow', 'Foreground')]
    [string]$LaunchMode = 'NoWindow',
    [ValidateSet('','Standard','Lightweight')]
    [string]$ExecutionMode = '',
    [switch]$BuildHarness,
    [switch]$Deep
)

$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Text.UTF8Encoding]::new($false)
. (Join-Path $PSScriptRoot 'lib/PoolLaunchInputs.ps1')
$effectiveExecutionMode = Resolve-HarnessExecutionMode -RequestedMode $ExecutionMode
$null = Get-HarnessModeRunsRoot -ExecutionMode $effectiveExecutionMode -ReadOnly
$ProfilePath = Resolve-LauncherProfileFileSystemPath $ProfilePath
if (-not $SavePath) {
    $saves = Join-Path $ProfilePath 'Saves'
    Assert-PoolInputDirectory $saves
    $latest = Get-ChildItem -LiteralPath $saves -File -Filter '*.rws' |
        Sort-Object -Property @{ Expression='LastWriteTimeUtc'; Descending=$true }, Name | Select-Object -First 1
    if ($null -eq $latest) { throw "No .rws save was found in $saves. Pass -SavePath to select one." }
    $SavePath = $latest.FullName
}
$SavePath = Resolve-LauncherProfileFileSystemPath $SavePath
Assert-LauncherProfileFile $SavePath -Required

& (Join-Path $PSScriptRoot 'run-tests.ps1') -RimWorldPath $RimWorldPath -ProfilePath $ProfilePath -SavePath $SavePath `
    -WorkshopPath $WorkshopPath -ModSource $ModSource -AllowLinkedModSource:$AllowLinkedModSource -BuildHarness:$BuildHarness -DeepSaveProfile:$Deep `
    -ExecutionMode $effectiveExecutionMode -LaunchMode $LaunchMode -Offline -StartupTimeoutSeconds 300
$code = Get-Variable -Name LASTEXITCODE -ErrorAction SilentlyContinue
exit $(if ($null -ne $code -and $null -ne $code.Value) { [int]$code.Value } else { 0 })
