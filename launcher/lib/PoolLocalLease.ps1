# 正式池的槽位租约留一份本机记录，外接盘断开时仍能定位当轮并阻止越界重新签发。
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
        throw "[ResetFailure] 本机租约 $($Record.RunId) 需要原测试盘和原游戏池。"
    }
}

function Set-PoolLocalRecovery([string]$Root,$Record,[string]$State,[string]$Reason='', [string]$LastJobName) {
    if ($Root -eq (Get-PoolLegacyRoot) -or (Get-PoolFixtureRoot $Root)) { return }
    $config = Get-HarnessStorageConfiguration
    if ($Root -ine (Join-Path $config.RunsRoot 'game-pool')) { throw '[ResetFailure] 本机槽位记录须绑定已配置的游戏池。' }
    $dir = Join-Path (Get-HarnessRecordsRoot) 'pool-leases'
    $issued = Join-Path $dir 'issued'
    Assert-PoolLeasePath $issued
    [void][IO.Directory]::CreateDirectory($issued)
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
    Write-PoolLeaseRecord (Join-Path $issued "$($Record.RunId).json") $receipt
    Write-PoolLeaseRecord (Join-Path $dir "slot-$number.json") $receipt
    Write-PoolLeaseRecord (Join-Path $dir 'current.json') $receipt
}

function Assert-PoolLocalRecoveryMatchesSlot([string]$Root,$Pending,$Record) {
    if ($Pending.RunId -cne $Record.RunId) {
        # 先写本机记录再签发。中途失败可能留下一次尚未开始进程跟踪的申请。
        if ($Record.Status -cne 'Ready' -or $Pending.JobName -or $Pending.GamePid -gt 0) {
            throw "[ResetFailure] 槽位租约与本机记录的运行 $($Pending.RunId) 不符。"
        }
        $path = Join-Path $Root "issued\$($Pending.RunId).json"
        if ([IO.File]::Exists($path)) {
            $issued = Read-PoolLeaseRecord $path
            if ($issued.RunId -cne $Pending.RunId -or $issued.SlotRoot -ne $Record.SlotRoot -or
                $issued.WorkerPid -ne $Pending.WorkerPid -or $issued.WorkerStartTicks -cne $Pending.WorkerStartTicks -or
                $issued.JobName -or $issued.GamePid -gt 0) { throw '[ResetFailure] 未完成签发的回执与本机记录不符。' }
        }
        return
    }
    if ($Record.WorkerPid -ne $Pending.WorkerPid -or $Record.WorkerStartTicks -cne $Pending.WorkerStartTicks -or
        ($Record.JobName -and $Record.JobName -cne $Pending.JobName) -or
        ($Record.GamePid -gt 0 -and ($Record.GamePid -ne $Pending.GamePid -or $Record.GameStartTicks -cne $Pending.GameStartTicks))) {
        throw '[ResetFailure] 槽位租约的进程身份与本机记录不符。'
    }
}

function Write-PoolLocalObserverReceipt([string]$Root,$Record,[ValidateSet('job-ready','job-exited')][string]$Kind,$Proof) {
    if ($Root -eq (Get-PoolLegacyRoot) -or (Get-PoolFixtureRoot $Root)) { return }
    $issued = Join-Path (Get-HarnessRecordsRoot) 'pool-leases\issued'
    $binding = Read-PoolLeaseRecord (Join-Path $issued "$($Record.RunId).json")
    Assert-PoolLocalRecoveryBinding $Root $binding
    if ($binding.RunId -cne $Record.RunId -or $binding.JobName -cne $Record.JobName -or
        $binding.WorkerPid -ne $Record.WorkerPid -or $binding.WorkerStartTicks -cne $Record.WorkerStartTicks) {
        throw '[ResetFailure] 观察器身份与本机签发记录不符。'
    }
    Write-PoolLeaseRecord (Join-Path $issued "$($Record.RunId).$Kind") @{
        Owner='RathLocalObserver/v1'; Kind=$Kind; RunId=$binding.RunId; PoolRoot=$binding.PoolRoot
        VolumeId=$binding.VolumeId; StoreId=$binding.StoreId; SlotNumber=$binding.SlotNumber
        WorkerStartTicks=$binding.WorkerStartTicks; Proof=$Proof
    }
}

function Get-PoolObserverReceipt([string]$Root,$Record,[ValidateSet('job-ready','job-exited')][string]$Kind) {
    $token = $Record.JobName.Split('-')[-1]
    $path = Join-Path $Root "issued\$token.$Kind"
    Assert-PoolLeasePath $path
    if ([IO.File]::Exists($path)) { return [pscustomobject]@{ Path=$path; Proof=(Read-PoolLeaseRecord $path) } }
    if ($Root -eq (Get-PoolLegacyRoot) -or (Get-PoolFixtureRoot $Root)) { return }
    $path = Join-Path (Get-HarnessRecordsRoot) "pool-leases\issued\$($Record.RunId).$Kind"
    Assert-PoolLeasePath $path
    if (-not [IO.File]::Exists($path)) { return }
    $recorded = Read-PoolLeaseRecord $path
    Assert-PoolLocalRecoveryBinding $Root $recorded
    # 同版早期镜像以扩展名区分就绪和退出，其余身份仍需完整匹配。
    $recordedKind = $recorded.PSObject.Properties['Kind']
    if ($recorded.Owner -cne 'RathLocalObserver/v1' -or ($recordedKind -and $recordedKind.Value -cne $Kind) -or
        $recorded.RunId -cne $Record.RunId -or
        (Join-Path $Root "slot-$($recorded.SlotNumber)") -ne $Record.SlotRoot -or
        $recorded.WorkerStartTicks -cne $Record.WorkerStartTicks -or $recorded.Proof.JobName -cne $Record.JobName -or
        $recorded.Proof.WorkerPid -ne $Record.WorkerPid -or $recorded.Proof.ObserverPid -lt 1 -or
        $recorded.Proof.ObserverStartTicks -notmatch '^[1-9][0-9]+$') {
        throw "[ResetFailure] 本机观察器回执身份不符：$path"
    }
    return [pscustomobject]@{ Path=$path; Proof=$recorded.Proof }
}

function Assert-PoolLocalAdmission([string]$Root) {
    if ($Root -eq (Get-PoolLegacyRoot)) { throw '[ResetFailure] 原仓库游戏池已停用签发，只支持核对和恢复。' }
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
                if ($rec -and $rec.State -ne 'Ready') { $pendingList += $rec }
            }
        } else {
            $single = Get-PoolLocalRecovery
            if ($single -and $single.State -ne 'Ready') { $pendingList += $single }
        }
    }
    $activeCount = 0
    foreach ($pending in $pendingList) {
        Assert-PoolLocalRecoveryBinding $Root $pending
        if ($pending.State -eq 'Active') {
            $slotLock = Join-Path $Root "slot-$($pending.SlotNumber)\slot.lock"
            if ([IO.File]::Exists($slotLock)) {
                $lock = Open-PoolLeaseLock $slotLock -ExistingOnly
                if (-not $lock) {
                    $activeCount++
                    if ($activeCount -ge $capacity.MaxConcurrency) {
                        throw "[Occupied] 当前已有 $activeCount 个活动任务（并发上限 $($capacity.MaxConcurrency)），槽 $($pending.SlotNumber) 正在处理 $($pending.RunId)。"
                    }
                    continue
                }
                $lock.Dispose()
            }
        }
        throw "[ResetFailure] 槽 $($pending.SlotNumber) 的运行 $($pending.RunId) 未完成复位，请先 Reset。"
    }
}

function Open-PoolLegacyGuard {
    $root = Get-PoolLegacyRoot
    Assert-PoolLeasePath $root
    if ([IO.File]::Exists($root)) { throw "[ResetFailure] 原仓库游戏池不是目录：$root" }
    if (-not [IO.Directory]::Exists($root)) { return }
    $gatePath = Join-Path $root 'pool.lock'
    Assert-PoolLeasePath $gatePath
    if (-not [IO.File]::Exists($gatePath)) { throw "[ResetFailure] 原仓库游戏池缺少管理锁：$gatePath" }
    $gate = Open-PoolLeaseLock $gatePath -ExistingOnly
    if (-not $gate) { throw '[Occupied] 原仓库游戏池仍在使用或维护。' }
    $keep = $false
    try {
        $missing = @(Get-PoolMissingIssuedSlots $root)
        if ($missing.Count) { throw "[ResetFailure] 原仓库游戏池缺少已签发槽：$($missing -join ', ')" }
        foreach ($record in @(Get-PoolRecordedReservations $root)) {
            $path = Join-Path $record.SlotRoot 'slot.lock'
            Assert-PoolLeasePath $path
            if (-not [IO.File]::Exists($path)) { throw "[ResetFailure] 原仓库槽缺少槽锁：$path" }
            $lock = Open-PoolLeaseLock $path -ExistingOnly
            if (-not $lock) { throw "[Occupied] 原仓库槽仍在使用：$($record.SlotRoot)" }
            try {
                $record = Get-PoolSlotRecord $record.SlotRoot
                if ($record.Status -ne 'Ready') { throw "[ResetFailure] 原仓库槽需维护：$($record.SlotRoot) $($record.Status) $($record.RunId)" }
                if ([IO.File]::Exists((Join-Path $record.SlotRoot 'sync-pending.json'))) {
                    throw "[ResetFailure] 原仓库槽有未完成的同步：$($record.SlotRoot)"
                }
                Assert-PoolGameStopped $record.SlotRoot
            } finally { $lock.Dispose() }
        }
        $keep = $true
        return $gate
    } finally {
        if (-not $keep) { $gate.Dispose() }
    }
}
