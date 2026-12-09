[CmdletBinding()]
param(
    [ValidateSet('Status','InspectSource','Sync','Reset','Checkpoint','ForceRelease','Configure')]
    [string]$Action = 'Status',
    [ValidateRange(1,16)]
    [int]$SlotNumber = 1,
    [ValidateRange(0,16)]
    [int]$SlotCount = 0,
    [ValidateRange(0,16)]
    [int]$MaxConcurrency = 0,
    [string]$RimWorldPath = $env:RIMWORLD_DIR,
    [string]$RunId,
    [string]$UserAuthorization,
    [switch]$Legacy
)

$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0
Set-StrictMode -Version 2
. (Join-Path $PSScriptRoot 'lib/PoolLease.ps1')
. (Join-Path $PSScriptRoot 'lib/LauncherResult.ps1')
if ($Action -eq 'ForceRelease') {
    if (-not $PSBoundParameters.ContainsKey('SlotNumber') -or [string]::IsNullOrWhiteSpace($RunId)) {
        throw '[ForceRelease] Specify both -SlotNumber and -RunId from Status.'
    }
    if ($PSBoundParameters.ContainsKey('UserAuthorization') -and [string]::IsNullOrWhiteSpace($UserAuthorization)) {
        throw '[ForceRelease] Supply the explicit user authorization text.'
    }
} elseif ($PSBoundParameters.ContainsKey('RunId') -or $PSBoundParameters.ContainsKey('UserAuthorization')) {
    throw 'RunId and UserAuthorization apply only to ForceRelease.'
}
if ($Action -notin 'Status','Checkpoint','Configure') {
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
if ($Legacy) {
    if ($Action -eq 'Sync') { throw '原仓库游戏池已停用同步，现有槽只支持 Reset、Checkpoint 和 ForceRelease。' }
    $pool = Resolve-PoolLeaseRoot (Get-PoolLegacyRoot)
    $runs = [IO.Path]::GetDirectoryName($pool)
} else {
    try {
        $localRecovery = Get-PoolLocalRecovery
        $readOnly = $Action -in 'Status','Checkpoint'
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
            Capacity=$capOffline.SlotCount; TrialConcurrencyLimit=$capOffline.MaxConcurrency; Slots=@(); LocalRecovery=$localRecovery
        } | ConvertTo-Json -Depth 6
        return
    }
}
$capacity = Get-PoolCapacityPolicy $pool
if ($Action -eq 'Configure') {
    if ($Legacy) { throw '原仓库游戏池不支持修改容量配置。' }
    $targetSlots = if ($SlotCount -gt 0) { $SlotCount } else { $capacity.SlotCount }
    $targetConc = if ($MaxConcurrency -gt 0) { $MaxConcurrency } else { [Math]::Min($capacity.MaxConcurrency, $targetSlots) }
    $updated = Set-PoolCapacityPolicy -PoolRoot $pool -SlotCount $targetSlots -MaxConcurrency $targetConc
    [pscustomobject]@{
        Action='Configure'; Root=$pool; Capacity=$updated.SlotCount; TrialConcurrencyLimit=$updated.MaxConcurrency
    } | ConvertTo-Json
    return
}
if ($Action -eq 'Status') {
    $missingIssued = @(Get-PoolMissingIssuedSlots $pool)
    $slots = foreach ($n in 1..($capacity.SlotCount)) {
        $root = Join-Path $pool "slot-$n"
        try {
            Assert-PoolLeasePath $root
            if (-not (Test-Path -LiteralPath $root)) {
                if ($root -in $missingIssued) { throw "Previously leased slot directory missing: $root" }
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
        Root=$pool; StorageStatus=if ($Legacy) { 'Legacy' } else { 'Online' }
        Capacity=$capacity.SlotCount; TrialConcurrencyLimit=$capacity.MaxConcurrency; Slots=@($slots); LocalRecovery=$localRecovery
        Resources=(Get-PoolResourceSnapshot $pool); Policy=(Get-PoolResourcePolicy $pool)
    } | ConvertTo-Json -Depth 6
    return
}
if ($Action -eq 'Checkpoint') {
    # 只建立绑定当前隔离租约的证据锚点，不调用同步，也不给槽位签发成功回执。
    Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber $SlotNumber -Checkpoint -Action { throw 'Unexpected checkpoint action.' } |
        ConvertTo-Json -Depth 8
    return
}
Assert-PoolBaselineSlotPath (Join-Path $pool "slot-$SlotNumber") $RimWorldPath
$baseline = Get-PoolSteamBaseline -SteamGamePath $RimWorldPath

function Assert-FirstStageValidated {
    # 首次开放第三槽前，核对同一基线的一次实际运行、退出复位与加载保护证据。
    foreach ($n in 1,2) {
        $root = Join-Path $pool "slot-$n"
        if (-not [IO.File]::Exists((Join-Path $root 'lease.json'))) { continue }
        $record = Get-PoolSlotRecord $root
        if (-not $record.PSObject.Properties['LastValidatedFingerprint'] -or
            $record.LastValidatedFingerprint -ne $baseline.Fingerprint -or
            -not $record.PSObject.Properties['LastValidatedRunId']) { continue }
        $id = [string]$record.LastValidatedRunId
        if ($id -notmatch '^[a-zA-Z0-9_-]+$') { continue }
        $run = Join-Path $runs $id
        $issued = Read-PoolLeaseRecord (Join-Path $pool "issued\$id.json")
        if ($issued.Status -ne 'Ready' -or $issued.RunId -ne $id -or $issued.SlotRoot -ne $root -or
            $issued.GamePid -le 0 -or $issued.Fingerprint -ne $baseline.Fingerprint) { continue }
        $proof = Read-PoolLeaseRecord (Join-Path $run 'OfflineStartup.json')
        $completion = Read-HarnessCompletion -RunDirectory $run -ExpectedRunId $id
        if ($completion.ExitCode -eq 0 -and $completion.Result.summary.pass -gt 0 -and
            $proof.processId -eq $issued.GamePid -and $proof.status -eq 'steam-init-skipped' -and $proof.steamInitialized -is [bool] -and
            -not $proof.steamInitialized -and $proof.modsPath -eq (Join-Path $run 'OfflineMods')) { return }
    }
    throw '[FirstStage] Complete a successful current-build run with normal reset on slot 1 or 2 before enabling slot 3.'
}
if ($SlotNumber -gt $capacity.SlotCount) {
    throw "[PoolConfig] 槽号 $SlotNumber 超出当前配置的槽位上限（$($capacity.SlotCount)）。"
}
$slot = Join-Path $pool "slot-$SlotNumber"
if ($Action -in 'Reset','ForceRelease' -and -not [IO.File]::Exists((Join-Path $slot 'lease.json'))) {
    throw '[ResetFailure] No managed slot to reset. Use Sync to initialize a slot.'
}
if ($SlotNumber -ge 3 -and -not [IO.File]::Exists((Join-Path $slot 'baseline.json'))) { Assert-FirstStageValidated }
$doReset = $Action -in 'Reset','ForceRelease'
$maintenance = {
    param($slotRoot, $reservedDiskBytes)
    Sync-PoolSlotBaseline -SlotRoot $slotRoot -Baseline $baseline -ReserveBytes $reservedDiskBytes -QuarantineUnexpected:($doReset)
    Assert-PoolSlotBaseline -SlotRoot $slotRoot -Baseline $baseline
}
if ($Action -eq 'ForceRelease') {
    Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber $SlotNumber -Action $maintenance -ForceRelease -ExpectedRunId $RunId -UserAuthorization $UserAuthorization -TargetBaseline $baseline |
        ConvertTo-Json
    return
}
Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber $SlotNumber -Action $maintenance -AllowRestartProof:$doReset
[pscustomobject]@{
    Action=$Action; Slot=$SlotNumber; GameRoot=(Join-Path $slot 'game')
    VerifiedBuildId=$baseline.BuildId; Fingerprint=$baseline.Fingerprint
} | ConvertTo-Json
