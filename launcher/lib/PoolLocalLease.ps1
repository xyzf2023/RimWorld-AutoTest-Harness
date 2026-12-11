# 正式池的槽位租约留一份极简本机快照，测试盘断开时仍能定位最后一轮运行。
function Get-PoolLocalRecovery([int]$SlotNumber = 0) {
    $dir = Join-Path (Get-HarnessRecordsRoot) 'pool-leases'
    $path = if ($SlotNumber -gt 0) {
        $slotFile = Join-Path $dir "slot-$SlotNumber.json"
        if ([IO.File]::Exists($slotFile)) { $slotFile } else { Join-Path $dir 'current.json' }
    } else {
        Join-Path $dir 'current.json'
    }
    Assert-PoolLeasePath $path
    if (-not [IO.File]::Exists($path)) { return }
    $record = Read-PoolLeaseRecord $path
    if ($record.Owner -cne 'RathLocalLease/v1' -or $record.State -cnotin @('Active','Quarantined','Ready') -or
        $record.RunId -cnotmatch '^[A-Za-z0-9][A-Za-z0-9_-]{0,120}$' -or $record.SlotNumber -notin 1..16) {
        throw "[ResetFailure] 本机槽位记录无效：$path"
    }
    if ($SlotNumber -gt 0 -and $record.SlotNumber -ne $SlotNumber) { return }
    return $record
}

function Assert-PoolLocalRecoveryBinding([string]$Root,$Record) {
    $config = Get-HarnessStorageConfiguration
    if ($Record.PoolRoot -ine $Root -or $Record.VolumeId -cne $config.VolumeId -or $Record.StoreId -cne $config.StoreId) {
        throw "[ResetFailure] 本机租约 $($Record.RunId) 需要原数据卷和原游戏池。"
    }
}

function Set-PoolLocalRecovery([string]$Root,$Record,[string]$State,[string]$Reason='', [string]$LastJobName) {
    if (Get-PoolFixtureRoot $Root) { return }
    $config = Get-HarnessStorageConfiguration
    if ($Root -ine (Join-Path $config.RunsRoot 'game-pool')) { throw '[ResetFailure] 本机槽位记录须绑定已配置的游戏池。' }
    $dir = Join-Path (Get-HarnessRecordsRoot) 'pool-leases'
    Assert-PoolLeasePath $dir
    [void][IO.Directory]::CreateDirectory($dir)
    $number = if ($Record.PSObject.Properties['SlotNumber']) { $Record.SlotNumber }
        else { [int]([IO.Path]::GetFileName($Record.SlotRoot).Substring(5)) }
    $receipt = [ordered]@{
        Owner='RathLocalLease/v1'; State=$State; Reason=$Reason; RunId=$Record.RunId
        PoolRoot=$Root; SlotNumber=$number
        VolumeId=$config.VolumeId; StoreId=$config.StoreId; WorkerPid=$Record.WorkerPid
        WorkerStartTicks=$Record.WorkerStartTicks; GamePid=$Record.GamePid; GameStartTicks=$Record.GameStartTicks
        JobName=$Record.JobName; BuildId=$Record.BuildId; Fingerprint=$Record.Fingerprint
        UpdatedAtUtc=[DateTime]::UtcNow.ToString('o')
    }
    if ($LastJobName) { $receipt.JobName = $LastJobName }
    Write-PoolLeaseRecord (Join-Path $dir "slot-$number.json") $receipt
    Write-PoolLeaseRecord (Join-Path $dir 'current.json') $receipt
}

function Assert-PoolLocalAdmission([string]$Root) {
    if (Get-PoolFixtureRoot $Root) { return }
    $null = Get-HarnessRunsRoot
    $capacity = Get-PoolCapacityPolicy $Root
    $dir = Join-Path (Get-HarnessRecordsRoot) 'pool-leases'
    $pendingList = @()
    if ([IO.Directory]::Exists($dir)) {
        $slotFiles = @([IO.Directory]::EnumerateFiles($dir, 'slot-*.json'))
        if ($slotFiles.Count -gt 0) {
            foreach ($sf in $slotFiles) {
                $rec = Read-PoolLeaseRecord $sf
                if ($null -eq $rec -or
                    -not $rec.PSObject.Properties['Owner'] -or [string]::IsNullOrWhiteSpace([string]$rec.Owner) -or
                    -not $rec.PSObject.Properties['State'] -or [string]::IsNullOrWhiteSpace([string]$rec.State) -or
                    -not $rec.PSObject.Properties['RunId'] -or [string]::IsNullOrWhiteSpace([string]$rec.RunId) -or
                    -not $rec.PSObject.Properties['SlotNumber'] -or $null -eq $rec.SlotNumber) {
                    throw "[ResetFailure] Unreadable or incomplete local recovery record: $sf"
                }
                if ($rec.State -ne 'Ready') { $pendingList += $rec }
            }
        } else {
            $single = Get-PoolLocalRecovery
            if ($single -and $single.State -ne 'Ready') { $pendingList += $single }
        }
    }
    $activeCount = 0
    foreach ($pending in $pendingList) {
        Assert-PoolLocalRecoveryBinding $Root $pending
        $slotRoot = Join-Path $Root "slot-$($pending.SlotNumber)"
        $slotLock = Join-Path $slotRoot 'slot.lock'
        if (-not [IO.File]::Exists((Join-Path $slotRoot 'lease.json')) -or -not [IO.File]::Exists($slotLock)) {
            throw "[ResetFailure] 槽 $($pending.SlotNumber) 的运行 $($pending.RunId) 未完成复位，槽位租约或锁缺失，需人工核验。"
        }
        $lock = Open-PoolLeaseLock $slotLock -ExistingOnly
        if (-not $lock) {
            $activeCount++
            if ($activeCount -ge $capacity.MaxConcurrency) {
                throw "[Occupied] 当前已有 $activeCount 个活动任务（并发上限 $($capacity.MaxConcurrency)），槽 $($pending.SlotNumber) 正在处理 $($pending.RunId)。"
            }
            continue
        }
        try {
            # 工作进程可能在取锁前刚完成复位，读取锁内的最终记录。
            $current = Get-PoolLocalRecovery -SlotNumber $pending.SlotNumber
            $slotRecord = Get-PoolSlotRecord $slotRoot
            if (-not $current -or $slotRecord.RunId -cne $current.RunId) {
                throw "[ResetFailure] 槽 $($pending.SlotNumber) 的槽位租约与本机 RunId 不一致，需人工核验。"
            }
            if ($current.State -eq 'Ready' -and $slotRecord.Status -eq 'Ready') { continue }
            if ($capacity.StaleSlotRecovery -eq 'AutoRecover') {
                if ($pending.SlotNumber -le $capacity.SlotCount -and $slotRecord.Status -ne 'Ready') { continue }
                throw "[ResetFailure] 槽 $($pending.SlotNumber) 的运行 $($pending.RunId) 无法进入自动复位，需人工核验槽位状态和配置。"
            }
            throw "[ResetFailure] 槽 $($pending.SlotNumber) 的运行 $($pending.RunId) 未完成复位（当前恢复策略为 Manual），请先执行 game-pool.ps1 -Action Reset -SlotNumber $($pending.SlotNumber)。"
        } finally {
            $lock.Dispose()
        }
    }
}
