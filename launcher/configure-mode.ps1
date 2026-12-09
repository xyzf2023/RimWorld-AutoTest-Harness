[CmdletBinding()]
param(
    [ValidateSet('Standard', 'Lightweight')]
    [string]$Mode,
    [string]$RimWorldPath = '',
    [string]$DataRoot = '',
    [ValidateRange(0, 500)]
    [int]$MaxRetainedRuns = 0,
    [switch]$Status,
    [switch]$ClearRimWorldPath,
    [switch]$ClearDataRoot
)

$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0
Set-StrictMode -Version 2.0
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Text.UTF8Encoding]::new($false)

. (Join-Path $PSScriptRoot 'lib/HarnessStorage.ps1')
. (Join-Path $PSScriptRoot 'lib/RuntimeMode.ps1')

if ($Status -or (-not $PSBoundParameters.ContainsKey('Mode'))) {
    $cfg = Get-HarnessRuntimeModeConfiguration
    $lw = Get-HarnessLightweightStorageConfiguration
    $active = Get-LightweightActiveRecord -ActivePath $lw.ActivePath
    [pscustomobject]@{
        ExecutionMode       = $cfg.ExecutionMode
        IsConfigured        = $cfg.IsConfigured
        RimWorldPath        = $cfg.RimWorldPath
        LightweightDataRoot = $lw.DataRoot
        LightweightRunsRoot = $lw.RunsRoot
        MaxRetainedRuns     = $cfg.MaxRetainedRuns
        LightweightActive   = ($null -ne $active -and $active.IsAlive)
        LightweightActiveRunId = if ($null -ne $active -and $active.IsAlive) { [string]$active.Record.runId } else { '' }
        ConfigPath          = $cfg.ConfigPath
        UpdatedAtUtc        = $cfg.UpdatedAtUtc
    } | ConvertTo-Json -Depth 4
    return
}

$updated = Set-HarnessRuntimeModeConfiguration `
    -Mode $Mode `
    -RimWorldPath $RimWorldPath `
    -LightweightDataRoot $DataRoot `
    -MaxRetainedRuns $MaxRetainedRuns `
    -ClearRimWorldPath:$ClearRimWorldPath `
    -ClearLightweightDataRoot:$ClearDataRoot

$lwAfter = Get-HarnessLightweightStorageConfiguration
[pscustomobject]@{
    ExecutionMode       = $updated.ExecutionMode
    RimWorldPath        = $updated.RimWorldPath
    LightweightDataRoot = $lwAfter.DataRoot
    LightweightRunsRoot = $lwAfter.RunsRoot
    MaxRetainedRuns     = $updated.MaxRetainedRuns
    ConfigPath          = $updated.ConfigPath
    UpdatedAtUtc        = $updated.UpdatedAtUtc
} | ConvertTo-Json -Depth 4
