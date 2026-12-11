[CmdletBinding()]
param(
    [ValidateSet('Status','InspectSource','Sync','Reset','Configure')]
    [string]$Action = 'Status',
    [ValidateRange(1,16)]
    [int]$SlotNumber = 1,
    [ValidateRange(0,16)]
    [int]$SlotCount = 0,
    [ValidateRange(0,16)]
    [int]$MaxConcurrency = 0,
    [ValidateSet('','Manual','AutoRecover')]
    [string]$StaleSlotRecovery = '',
    [string]$RimWorldPath = $env:RIMWORLD_DIR,
    [switch]$Force,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_-]{0,120}$')]
    [string]$ExpectedRunId
)

$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0
Set-StrictMode -Version 2
. (Join-Path $PSScriptRoot 'lib/PoolLease.ps1')
. (Join-Path $PSScriptRoot 'lib/LauncherResult.ps1')

if ($Force -and $Action -ne 'Reset') {
    throw '[-Force] 仅可用于 Reset 动作。'
}
if ($Force -ne $PSBoundParameters.ContainsKey('ExpectedRunId')) {
    throw '[-Force] 必须与已确认的 -ExpectedRunId 一起用于 Reset。'
}
if (-not [string]::IsNullOrWhiteSpace($StaleSlotRecovery) -and $Action -ne 'Configure') {
    throw '[-StaleSlotRecovery] 仅可用于 Configure 动作。'
}
if ($Action -notin 'Status','Configure') {
    if ([string]::IsNullOrWhiteSpace($RimWorldPath)) { throw 'Specify -RimWorldPath or RIMWORLD_DIR for the current Steam installation.' }
    $RimWorldPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($RimWorldPath)
}
if ($Action -eq 'InspectSource') {
    $baseline = Get-PoolSteamBaseline -SteamGamePath $RimWorldPath
    [pscustomobject]@{
        Source=$baseline.SteamGamePath; BuildId=$baseline.BuildId; Version=$baseline.Version
        Fingerprint=$baseline.Fingerprint; ExeSha256=$baseline.ExeSha256
        Bytes=$baseline.Bytes; Files=@($baseline.Files).Count
    } | ConvertTo-Json
    return
}

$localRecovery = $null
try {
    $localRecovery = Get-PoolLocalRecovery
    $readOnly = $Action -eq 'Status'
    $runs = Get-HarnessRunsRoot -ReadOnly:$readOnly
    $pool = Resolve-PoolLeaseRoot (Join-Path $runs 'game-pool')
} catch {
    if ($Action -ne 'Status') { throw }
    $reason = $_.Exception.Message
    $configuredPool = $null
    try { $configuredPool = Join-Path (Get-HarnessStorageConfiguration).RunsRoot 'game-pool' } catch { }
    $capOffline = Get-PoolCapacityPolicy $configuredPool
    [pscustomobject]@{
        Root=$configuredPool; StorageStatus='Unavailable'; Reason=$reason
        Capacity=$capOffline.SlotCount; TrialConcurrencyLimit=$capOffline.MaxConcurrency
        StaleSlotRecovery=$capOffline.StaleSlotRecovery; Slots=@(); LocalRecovery=$localRecovery
    } | ConvertTo-Json -Depth 6
    return
}

$capacity = Get-PoolCapacityPolicy $pool
if ($Action -eq 'Configure') {
    $targetSlots = if ($SlotCount -gt 0) { $SlotCount } else { $capacity.SlotCount }
    $targetConc = if ($MaxConcurrency -gt 0) { $MaxConcurrency } else { [Math]::Min($capacity.MaxConcurrency, $targetSlots) }
    $updated = Set-PoolCapacityPolicy -PoolRoot $pool -SlotCount $targetSlots -MaxConcurrency $targetConc -StaleSlotRecovery $StaleSlotRecovery
    [pscustomobject]@{
        Action='Configure'; Root=$pool; Capacity=$updated.SlotCount
        TrialConcurrencyLimit=$updated.MaxConcurrency; StaleSlotRecovery=$updated.StaleSlotRecovery
    } | ConvertTo-Json
    return
}

if ($Action -eq 'Status') {
    $slots = foreach ($n in 1..($capacity.SlotCount)) {
        $root = Join-Path $pool "slot-$n"
        try {
            Assert-PoolLeasePath $root
            if (-not (Test-Path -LiteralPath $root)) {
                [pscustomobject]@{ SlotRoot=$root; Status='Uninitialized' }
                continue
            }
            $lease = Get-PoolSlotRecord $root
            $manifestPath = Join-Path $root 'baseline.json'
            $manifest = Read-PoolLeaseRecord $manifestPath
            if (-not $manifest.BuildId -or -not $manifest.Version -or -not $manifest.Fingerprint) {
                throw "Incomplete slot baseline: $manifestPath"
            }
            $slotLock = Join-Path $root 'slot.lock'
            Assert-PoolLeasePath $slotLock
            if (-not [IO.File]::Exists($slotLock)) { throw "Missing slot lock: $slotLock" }
            [pscustomobject]@{
                SlotRoot=$root; Status=$lease.Status; Reason=$lease.Reason; RunId=$lease.RunId
                BuildId=$manifest.BuildId; Version=$manifest.Version
                Fingerprint=$manifest.Fingerprint; GamePid=$lease.GamePid
                SyncPending=[IO.File]::Exists((Join-Path $root 'sync-pending.json'))
            }
        } catch {
            [pscustomobject]@{ SlotRoot=$root; Status='MaintenanceRequired'; Reason=$_.Exception.Message }
        }
    }
    [pscustomobject]@{
        Root=$pool; StorageStatus='Online'
        Capacity=$capacity.SlotCount; TrialConcurrencyLimit=$capacity.MaxConcurrency
        StaleSlotRecovery=$capacity.StaleSlotRecovery
        Slots=@($slots); LocalRecovery=$localRecovery
        Resources=(Get-PoolResourceSnapshot $pool); Policy=(Get-PoolResourcePolicy $pool)
    } | ConvertTo-Json -Depth 6
    return
}

Assert-PoolBaselineSlotPath (Join-Path $pool "slot-$SlotNumber") $RimWorldPath
$baseline = Get-PoolSteamBaseline -SteamGamePath $RimWorldPath

if ($SlotNumber -gt $capacity.SlotCount) {
    throw "[PoolConfig] 槽号 $SlotNumber 超出当前配置的槽位上限（$($capacity.SlotCount)）。"
}
$slot = Join-Path $pool "slot-$SlotNumber"
if ($Action -eq 'Reset' -and -not [IO.File]::Exists((Join-Path $slot 'lease.json'))) {
    throw '[ResetFailure] No managed slot to reset. Use Sync to initialize a slot.'
}
$doReset = $Action -eq 'Reset'
$maintenance = {
    param($slotRoot, $reservedDiskBytes)
    Sync-PoolSlotBaseline -SlotRoot $slotRoot -Baseline $baseline -ReserveBytes $reservedDiskBytes -QuarantineUnexpected:($doReset)
    Assert-PoolSlotBaseline -SlotRoot $slotRoot -Baseline $baseline
}
Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber $SlotNumber -Action $maintenance -Force:$Force -ExpectedRunId $ExpectedRunId
[pscustomobject]@{
    Action=$Action; Slot=$SlotNumber; Forced=[bool]$Force; GameRoot=(Join-Path $slot 'game')
    VerifiedBuildId=$baseline.BuildId; Fingerprint=$baseline.Fingerprint
} | ConvertTo-Json
