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

function Write-HarnessModeStatus($Config) {
    $lw = $null
    $active = $null
    $storageReason = ''
    try {
        $lw = Get-HarnessLightweightStorageConfiguration
        Assert-HarnessModeStorageOnline $lw
        $active = Get-LightweightActiveRecord -ActivePath $lw.ActivePath -RequireReadable
    } catch { $storageReason = $_.Exception.Message }
    [pscustomobject]@{
        ExecutionMode       = $Config.ExecutionMode
        IsConfigured        = $Config.IsConfigured
        RimWorldPath        = $Config.RimWorldPath
        LightweightDataRoot = if ($lw) { $lw.DataRoot } else { '' }
        LightweightRunsRoot = if ($lw) { $lw.RunsRoot } else { '' }
        LightweightStorageOnline = -not $storageReason
        LightweightStorageReason = $storageReason
        MaxRetainedRuns     = $Config.MaxRetainedRuns
        LightweightActive   = ($null -ne $active -and $active.IsAlive)
        LightweightActiveRunId = if ($null -ne $active -and $active.IsAlive) { [string]$active.Record.runId } else { '' }
        ConfigPath          = $Config.ConfigPath
        UpdatedAtUtc        = $Config.UpdatedAtUtc
    } | ConvertTo-Json -Depth 4
}

if ($Status -or (-not $PSBoundParameters.ContainsKey('Mode'))) {
    Write-HarnessModeStatus (Get-HarnessRuntimeModeConfiguration)
    return
}

$updated = Set-HarnessRuntimeModeConfiguration `
    -Mode $Mode `
    -RimWorldPath $RimWorldPath `
    -LightweightDataRoot $DataRoot `
    -MaxRetainedRuns $MaxRetainedRuns `
    -ClearRimWorldPath:$ClearRimWorldPath `
    -ClearLightweightDataRoot:$ClearDataRoot

Write-HarnessModeStatus $updated
