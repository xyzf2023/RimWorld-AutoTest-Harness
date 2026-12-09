param([switch]$ObservePoolJob,[string]$ObserverPoolRoot,[ValidateRange(1,16)][int]$ObserverSlot=1,[string]$ObserverToken)
. (Join-Path $PSScriptRoot 'PoolBaseline.ps1')
. (Join-Path $PSScriptRoot 'PoolBootProof.ps1')
. (Join-Path $PSScriptRoot 'PoolRecovery.ps1')
. (Join-Path $PSScriptRoot 'PoolForceRelease.ps1')
. (Join-Path $PSScriptRoot 'PoolLocalLease.ps1')

# 使用系统作业对象跟踪进程树，供正常归还和维护时核对身份。
function Initialize-PoolWindowsApi {
    Initialize-HarnessNative
}

function Assert-PoolLeasePath([string]$Path) {
    $absolute = [IO.Path]::GetFullPath($Path)
    foreach ($component in @($absolute) + @(
        $directory = [IO.Directory]::GetParent($absolute)
        while ($null -ne $directory) { $directory.FullName; $directory = $directory.Parent }
    )) {
        try { $attr = [IO.File]::GetAttributes($component) }
        catch [IO.FileNotFoundException] { continue }
        catch [IO.DirectoryNotFoundException] { continue }
        if ($attr -band [IO.FileAttributes]::ReparsePoint) { throw "[ResetFailure] Reparse point: $component" }
    }
}

function Resolve-PoolLeaseRoot([string]$PoolRoot) {
    $path = [IO.Path]::GetFullPath($PoolRoot).TrimEnd('\')
    if ($path -ne (Get-PoolLegacyRoot) -and $path -ne (Get-PoolFixtureRoot $path)) {
        if ($path -ne (Join-Path (Get-HarnessRunsRoot -ReadOnly) 'game-pool')) {
            throw "[ResetFailure] Unexpected pool root: $path"
        }
    }
    Assert-PoolLeasePath $path
    return $path
}

function Open-PoolLeaseLock([string]$Path,[switch]$ExistingOnly) {
    Assert-PoolLeasePath $Path
    $mode = if ($ExistingOnly) { 'Open' } else { 'OpenOrCreate' }
    try { return [IO.File]::Open($Path,$mode,'ReadWrite','None') }
    catch [IO.IOException] {
        if (($_.Exception.GetBaseException().HResult -band 65535) -in @(32,33)) { return $null }
        throw
    }
}

function Write-PoolLeaseRecord([string]$Path,$Record) {
    Assert-PoolLeasePath $Path
    $temp = "$Path.$([guid]::NewGuid().ToString('N')).partial"
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Record | ConvertTo-Json -Depth 8))
    $stream = [IO.File]::Open($temp,'CreateNew','Write','None')
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) }
    finally { $stream.Dispose() }
    if ([IO.File]::Exists($Path)) { [IO.File]::Replace($temp,$Path,[NullString]::Value) }
    else { [IO.File]::Move($temp,$Path) }
}

function Read-PoolLeaseRecord([string]$Path) {
    Assert-PoolLeasePath $Path
    $s = [IO.File]::Open($Path,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try {
        $reader = [IO.StreamReader]::new($s,[Text.Encoding]::UTF8)
        try { return ($reader.ReadToEnd() | ConvertFrom-Json -ErrorAction Stop) }
        finally { $reader.Dispose() }
    } finally { $s.Dispose() }
}

function Get-PoolSlotRecord([string]$SlotRoot) {
    try { $record = Read-PoolLeaseRecord (Join-Path $SlotRoot 'lease.json') }
    catch { throw "[ResetFailure] Unreadable slot record at ${SlotRoot}: $($_.Exception.Message)" }
    foreach ($key in 'Owner','SlotRoot','Status','JobName','GamePid','RunId','WorkerPid','WorkerStartTicks','DiskReserve') {
        if ($null -eq $record -or -not $record.PSObject.Properties[$key] -or $null -eq $record.$key) {
            throw "[ResetFailure] Missing $key in $SlotRoot"
        }
    }
    if ($record.Owner -ne 'RathGamePool/v1' -or $record.SlotRoot -ne $SlotRoot -or
        $record.Status -notin @('Ready','Active','Quarantined','Maintenance')) {
        throw "[ResetFailure] Unknown slot identity or state: $SlotRoot"
    }
    if ($record.GamePid -notmatch '^\d+$' -or ($record.Status -eq 'Ready' -and $record.JobName) -or
        ([string]$record.JobName -and $record.JobName -notmatch '^Global\\RathPool-[a-f0-9]{32}$')) {
        throw "[ResetFailure] Unknown job identity: $SlotRoot"
    }
    if ($record.DiskReserve -notmatch '^\d+$' -or ($record.Status -eq 'Active' -and [long]$record.DiskReserve -le 0)) {
        throw "[ResetFailure] Invalid DiskReserve in $SlotRoot"
    }
    if ($record.Status -eq 'Active' -and ($record.WorkerPid -lt 1 -or $record.WorkerStartTicks -notmatch '^\d+$' -or
        $record.RunId -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]{0,120}$')) {
        throw "[ResetFailure] Active slot identity is incomplete: $SlotRoot"
    }
    return $record
}

function Get-PoolResourceSnapshot([string]$PoolRoot) {
    return [pscustomobject]@{
        FreeDiskBytes = ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($PoolRoot))).AvailableFreeSpace
    }
}

function Get-PoolAvailableDiskBytes([string]$PoolRoot) {
    try {
        $snapshot = Get-PoolResourceSnapshot -PoolRoot $PoolRoot
        $value = $snapshot.FreeDiskBytes
        $bytes = 0L
        if (($value -isnot [long] -and $value -isnot [int] -and $value -isnot [string]) -or
            [string]$value -notmatch '^[0-9]{1,19}$' -or -not [long]::TryParse([string]$value,[ref]$bytes)) {
            throw 'Invalid FreeDiskBytes.'
        }
        return $bytes
    } catch { throw "[Measurement] Cannot measure pool disk space: $($_.Exception.Message)" }
}

function Get-PoolResourcePolicy([string]$PoolRoot) {
    $values = [ordered]@{DiskReserve=1GB; DiskFloor=3GB; StableSeconds=5}
    $path = Join-Path $PoolRoot 'resource-policy.json'
    if ([IO.File]::Exists($path)) {
        $custom = Read-PoolLeaseRecord $path
        foreach ($p in $custom.PSObject.Properties) {
            if ($p.Name -in 'PhysicalReserve','CommitReserve') { continue }
            if (-not $values.Contains($p.Name) -or $p.Value -notmatch '^[1-9][0-9]*$') {
                throw "[Measurement] Invalid resource-policy.json value: $($p.Name)"
            }
            $values[$p.Name] = [long]$p.Value
        }
    }
    return [pscustomobject]$values
}

function Assert-PoolResources([string]$PoolRoot,$Policy,$Records) {
    $marker = Join-Path $PoolRoot 'pressure.json'
    $pressure = if ([IO.File]::Exists($marker)) { Read-PoolLeaseRecord $marker } else { $null }
    if ($null -ne $pressure -and $pressure.Owner -ne 'RathPoolPressure/v1') {
        throw '[Measurement] Unknown pressure record.'
    }
    # 旧记录混用了不同资源的压力标记，仅延续有明确磁盘依据的稳定期。
    if ($null -ne $pressure -and -not ($pressure.PSObject.Properties['Scope'] -and $pressure.Scope -eq 'Disk') -and
        (-not $pressure.PSObject.Properties['LastFailure'] -or
         $pressure.LastFailure -notmatch '^\[DiskSpace\]|^\[Measurement\] Missing or invalid FreeDiskBytes\.$')) {
        $pressure = $null
    }
    $reason = ''
    try {
        $freeDisk = Get-PoolAvailableDiskBytes $PoolRoot
    } catch { $reason = $_.Exception.Message }
    $disk = [long]$Policy.DiskReserve + $Policy.DiskFloor
    foreach ($r in $Records) {
        if ($r.Status -in 'Active','Quarantined') { $disk += [long]$r.DiskReserve }
    }
    if (-not $reason -and $freeDisk -lt $disk) { $reason = "[DiskSpace] Free=$freeDisk required=$disk" }
    if ($reason) {
        Write-PoolLeaseRecord $marker ([ordered]@{Owner='RathPoolPressure/v1'; Scope='Disk'; HealthySince=0; LastHealthy=0; Recovered=$false; LastFailure=$reason})
        throw $reason
    }
    if ($null -ne $pressure -and -not ($pressure.PSObject.Properties['Recovered'] -and $pressure.Recovered -is [bool] -and $pressure.Recovered)) {
        $now = [DateTime]::UtcNow.Ticks
        $since = [long]$pressure.HealthySince
        $last = if ($pressure.PSObject.Properties['LastHealthy']) { [long]$pressure.LastHealthy } else { 0L }
        # 两轮采样间隔过长或系统时钟回拨时，空窗内的资源状态无法证明，重新累计。
        if ($since -le 0 -or $last -lt $since -or $now -lt $last -or ($now - $last) -gt [TimeSpan]::FromSeconds(2).Ticks) {
            $since = $now
        }
        $recovered = ($now - $since) -ge [TimeSpan]::FromSeconds($Policy.StableSeconds).Ticks
        Write-PoolLeaseRecord $marker ([ordered]@{Owner='RathPoolPressure/v1'; Scope='Disk'; HealthySince=$since; LastHealthy=$now; Recovered=$recovered; LastFailure=$pressure.LastFailure})
        if (-not $recovered) {
            throw "[RecoveryDelay] Waiting for $($Policy.StableSeconds)s of disk space stability."
        }
    }
    return [pscustomobject]@{FreeDiskBytes=$freeDisk}
}

function New-PoolSlotRecord([string]$SlotRoot) {
    [pscustomobject][ordered]@{
        Owner='RathGamePool/v1'; SlotRoot=$SlotRoot; Status='Maintenance'; Reason=''
        RunId=''; WorkerPid=0; WorkerStartTicks=''; JobName=''; BootId=''; GamePid=0; GameStartTicks=''; GameExe=''
        DiskReserve=0; BuildId=''; Fingerprint=''
        LastValidatedRunId=''; LastValidatedFingerprint=''; ResourceSnapshot=$null
    }
}

function Assert-PoolGameStopped([string]$SlotRoot) {
    $exe = Join-Path $SlotRoot 'game\RimWorld.exe'
    foreach ($candidate in [Diagnostics.Process]::GetProcessesByName('RimWorld')) {
        try {
            if ($candidate.HasExited) { continue }
            $path = $candidate.MainModule.FileName
            if (-not $path -or $path -eq $exe) { throw "Live or unidentified RimWorld PID $($candidate.Id)." }
        } finally { $candidate.Dispose() }
    }
}

function Invoke-PoolMaintenance {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$PoolRoot,[Parameter(Mandatory)][ValidateRange(1,16)][int]$SlotNumber,
        [Parameter(Mandatory)][scriptblock]$Action,[switch]$Checkpoint,[switch]$AllowRestartProof,
        [switch]$ForceRelease,[string]$ExpectedRunId,[string]$UserAuthorization,$TargetBaseline)
    $ErrorActionPreference = 'Stop'
    $root = Resolve-PoolLeaseRoot $PoolRoot
    if (($Checkpoint -and $AllowRestartProof) -or ($ForceRelease -and ($Checkpoint -or $AllowRestartProof))) {
        throw '[ResetFailure] Choose one maintenance operation.'
    }
    if ($ForceRelease) {
        if ([string]::IsNullOrWhiteSpace($UserAuthorization)) { Assert-PoolForceReleaseAdministrator }
        if (-not $ExpectedRunId -or -not [IO.File]::Exists((Join-Path $root "slot-$SlotNumber\lease.json"))) {
            throw '[ForceRelease] Specify the run ID of an existing leased slot.'
        }
    }
    if ($Checkpoint -and -not [IO.File]::Exists((Join-Path $root "slot-$SlotNumber\lease.json"))) {
        throw '[ResetFailure] No existing lease for a recovery checkpoint.'
    }
    $targetPath = Join-Path $root "slot-$SlotNumber"
    if ([IO.File]::Exists((Join-Path $targetPath 'lease.json'))) {
        foreach ($existingLock in @((Join-Path $root 'pool.lock'),(Join-Path $targetPath 'slot.lock'))) {
            Assert-PoolLeasePath $existingLock
            if (-not [IO.File]::Exists($existingLock)) { throw "[ResetFailure] Missing maintenance lock: $existingLock" }
        }
    }
    [void][IO.Directory]::CreateDirectory($root)
    $gate = Open-PoolLeaseLock (Join-Path $root 'pool.lock')
    if ($null -eq $gate) { throw '[Occupied] Pool administration is busy.' }
    $lock = $null
    $forceJob = $null
    $forceIntent = $null
    $forceProof = $null
    try {
        $slotDir = Join-Path $root "slot-$SlotNumber"
        $path = Join-Path $slotDir 'lease.json'
        Assert-PoolLeasePath $path
        if ($slotDir -in @(Get-PoolMissingIssuedSlots $root)) {
            throw "[ResetFailure] Previously leased slot directory missing: $slotDir"
        }
        $pending = if ($root -ne (Get-PoolLegacyRoot) -and -not (Get-PoolFixtureRoot $root)) { Get-PoolLocalRecovery }
        if ($pending -and $pending.State -eq 'Ready') { $pending = $null }
        if ($pending) {
            Assert-PoolLocalRecoveryBinding $root $pending
            if ($pending.SlotNumber -ne $SlotNumber -or -not ($AllowRestartProof -or $Checkpoint -or $ForceRelease)) {
                throw "[ResetFailure] 先核对槽 $($pending.SlotNumber) 的运行 $($pending.RunId) 并执行 Reset。"
            }
            if ($ForceRelease -and $ExpectedRunId -cne $pending.RunId) {
                throw '[ForceRelease] 本机未完成租约与授权运行不符。'
            }
        }
        if (-not [IO.File]::Exists($path) -and [IO.Directory]::Exists($slotDir) -and
            @(Get-ChildItem -LiteralPath $slotDir -Force).Count -gt 0) {
            throw "[ResetFailure] Nonempty slot without ownership record: $slotDir"
        }
        [void][IO.Directory]::CreateDirectory($slotDir)
        $lock = Open-PoolLeaseLock (Join-Path $slotDir 'slot.lock')
        if ($ForceRelease) {
            $bound = Get-PoolForceReleaseRecord $root $slotDir $ExpectedRunId
            Initialize-PoolWindowsApi
            $forceJob = [RathPool.WindowsJob]::OpenForTermination($bound.JobName)
            if ($forceJob) {
                $forceIntent = Stop-PoolForceReleaseJob $forceJob $bound $root $UserAuthorization
                # worker 自己持有槽锁。只在确认它所属的 Job 清空后等待该锁。
                $timer = [Diagnostics.Stopwatch]::StartNew()
                while (-not $lock -and $timer.Elapsed.TotalSeconds -lt 5) {
                    $lock = Open-PoolLeaseLock (Join-Path $slotDir 'slot.lock')
                    if (-not $lock) { Start-Sleep -Milliseconds 100 }
                }
            }
        }
        if ($null -eq $lock) { throw "[Occupied] Slot $SlotNumber is locked." }
        $r = if ($ForceRelease) {
            $locked = Get-PoolForceReleaseRecord $root $slotDir $ExpectedRunId
            if ($locked.JobName -cne $bound.JobName -or $locked.WorkerPid -ne $bound.WorkerPid -or
                $locked.WorkerStartTicks -cne $bound.WorkerStartTicks) { throw '[ForceRelease] Tracked instance changed.' }
            $locked
        } elseif ([IO.File]::Exists($path)) { Get-PoolSlotRecord $slotDir } else { New-PoolSlotRecord $slotDir }
        $wasQuarantined = $r.Status -eq 'Quarantined'
        $startedMaintenance = $false
        if ($pending) { Assert-PoolLocalRecoveryMatchesSlot $root $pending $r }
        try {
            if ($Checkpoint -and (-not $wasQuarantined -or -not $r.JobName)) {
                throw 'A recovery checkpoint requires a quarantined tracked job.'
            }
            if (-not $r.JobName -and $r.Status -in @('Active','Quarantined') -and $r.RunId) {
                # 防止丢失 Job 名称的租约落入“从未启动进程跟踪”的维护分支。
                if ($r.RunId -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]{0,120}$') { throw 'Invalid run identity.' }
                $issuedLease = Read-PoolLeaseRecord (Join-Path $root "issued\$($r.RunId).json")
                if ($issuedLease.RunId -cne $r.RunId -or $issuedLease.SlotRoot -ne $slotDir -or
                    ($issuedLease.Status -ne 'Ready' -and ($issuedLease.JobName -or $r.GamePid -gt 0))) {
                    throw 'Lease tracking identity is incomplete or contradicts issuance.'
                }
            }
            if ($r.JobName) {
                Initialize-PoolWindowsApi
                $job = [RathPool.WindowsJob]::Find($r.JobName)
                if ($job) {
                    try {
                        if ($job.ActiveCount() -ne 0) { throw 'Previous tracked worker or descendant is alive.' }
                        if ($Checkpoint) { throw 'Job exit can be verified directly. Use normal Reset.' }
                        if ($ForceRelease) {
                            $forceProof = Write-PoolForceReleaseProof -Root $root -Record $r -Basis 'NamedJobEmpty' -Details @{IntentPath=$forceIntent} -UserAuthorization $UserAuthorization
                        }
                    }
                    finally { $job.Dispose() }
                } else {
                    # Windows 在最后一个外部句柄关闭时可能移除名称，此时不能据此推断进程树已退出。
                    $done = Get-PoolObserverReceipt $root $r 'job-exited'
                    if ($done) {
                        $exitRecord = $done.Proof
                        $ready = Get-PoolObserverReceipt $root $r 'job-ready'
                        if (-not $ready) { throw 'Missing matching job observer readiness receipt.' }
                        $readyRecord = $ready.Proof
                        $readyTicks = $readyRecord.PSObject.Properties['ObserverStartTicks']
                        $exitTicks = $exitRecord.PSObject.Properties['ObserverStartTicks']
                        if ($exitRecord.JobName -cne $r.JobName -or $readyRecord.JobName -cne $r.JobName -or
                            [string]$r.WorkerPid -notmatch '^[1-9][0-9]*$' -or
                            $exitRecord.WorkerPid -ne $r.WorkerPid -or $readyRecord.WorkerPid -ne $r.WorkerPid -or
                            [string]$readyRecord.ObserverPid -notmatch '^[1-9][0-9]*$' -or
                            $exitRecord.ObserverPid -ne $readyRecord.ObserverPid -or
                            (($readyTicks -or $exitTicks) -and (-not $readyTicks -or -not $exitTicks -or $readyTicks.Value -cne $exitTicks.Value))) {
                            throw 'Mismatched job exit receipt.'
                        }
                        if ($Checkpoint) { throw 'Job exit receipt is available. Use normal Reset.' }
                        if ($ForceRelease) {
                            $forceProof = Write-PoolForceReleaseProof -Root $root -Record $r -Basis 'ObserverExitReceipt' -Details @{Receipt=$done.Path} -UserAuthorization $UserAuthorization
                        }
                    } elseif ($ForceRelease) {
                        $decision = Invoke-PoolRecoveryProof -PoolRoot $root -SlotNumber $SlotNumber -Gate $gate -SlotLock $lock -Mode ForceRelease -UserAuthorization $UserAuthorization -TargetBaseline $TargetBaseline
                        $forceProof = $decision.EvidencePath
                    } elseif ($Checkpoint) {
                        Assert-PoolGameStopped $slotDir
                        return Invoke-PoolRecoveryProof -PoolRoot $root -SlotNumber $SlotNumber -Gate $gate -SlotLock $lock -Mode Checkpoint
                    } elseif ($AllowRestartProof) {
                        Assert-PoolGameStopped $slotDir
                        $null = Invoke-PoolRecoveryProof -PoolRoot $root -SlotNumber $SlotNumber -Gate $gate -SlotLock $lock -Mode Reset
                    } else {
                        throw 'Missing definitive job exit receipt. Restart evidence requires normal Reset.'
                    }
                }
            }
            Assert-PoolGameStopped $slotDir
            if ($pending -and $pending.GamePid -gt 0) {
                Assert-PoolRecoveryPidAbsent $pending.GamePid $pending.GameStartTicks
            }
            $r.Status = if ($ForceRelease) { 'Quarantined' } else { 'Maintenance' }
            $null = Resolve-PoolLeaseRoot $root
            Write-PoolLeaseRecord $path $r
            $startedMaintenance = $true
            $reservedDisk = (Get-PoolResourcePolicy $root).DiskFloor
            $capacity = Get-PoolCapacityPolicy $root
            foreach ($otherNumber in 1..($capacity.SlotCount)) {
                if ($otherNumber -eq $SlotNumber) { continue }
                $otherSlot = Join-Path $root "slot-$otherNumber"
                if ([IO.File]::Exists((Join-Path $otherSlot 'lease.json'))) {
                    $other = Get-PoolSlotRecord $otherSlot
                    if ($other.Status -in 'Active','Quarantined') { $reservedDisk += [long]$other.DiskReserve }
                }
            }
            & $Action $slotDir $reservedDisk
            if (-not [IO.File]::Exists((Join-Path $slotDir 'baseline.json')) -or
                [IO.File]::Exists((Join-Path $slotDir 'sync-pending.json'))) { throw 'Slot sync is incomplete.' }
            $r.Status = 'Ready'
            $r.Reason = ''
            $r.JobName = ''
            $null = Resolve-PoolLeaseRoot $root
            Write-PoolLeaseRecord $path $r
            if ($pending) { Set-PoolLocalRecovery $root $pending Ready }
            if ($ForceRelease) {
                [pscustomobject]@{Action='ForceRelease'; Slot=$SlotNumber; RunId=$ExpectedRunId; Status=$r.Status; EvidencePath=$forceProof}
            }
        } catch {
            $reason = $_.Exception.Message
            # 在证明退出之前，已隔离租约是历史证据，核验失败时保持其原始字节。
            if (-not $Checkpoint -and ($startedMaintenance -or (-not $ForceRelease -and -not $wasQuarantined))) {
                $r.Status = 'Quarantined'
                $r.Reason = $reason
                $null = Resolve-PoolLeaseRoot $root
                Write-PoolLeaseRecord $path $r
            }
            throw "[ResetFailure] $reason"
        }
    } finally {
        if ($forceJob) { $forceJob.Dispose() }
        if ($lock) { $lock.Dispose() }
        $gate.Dispose()
    }
}

function Get-PoolIdleTrialSlots($Records, [int]$MaxConcurrency = 1) {
    # 调用方已持有全池锁。统计正在运行的槽位数，允许在未达并发上限时分配其余空闲 Ready 槽；任何异常/丢锁槽仍严格拦截。
    $activeCount = 0
    $idleReady = New-Object System.Collections.Generic.List[object]
    foreach ($r in $records) {
        $lockPath = Join-Path $r.SlotRoot 'slot.lock'
        if (-not [IO.File]::Exists($lockPath)) { throw "[ResetFailure] Missing slot lock: $lockPath" }
        $lock = Open-PoolLeaseLock $lockPath
        if ($null -eq $lock) {
            $activeCount++
            continue
        }
        try {
            $r = Get-PoolSlotRecord $r.SlotRoot
            if ($r.Status -eq 'Active') {
                $r.Status = 'Quarantined'
                $r.Reason = 'Ownership lock lost before reset verification.'
                Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
            }
            if ($r.Status -ne 'Ready') { throw "[ResetFailure] Slot requires maintenance: $($r.SlotRoot) ($($r.Status))." }
            try { Assert-PoolGameStopped $r.SlotRoot }
            catch {
                $r.Status = 'Quarantined'; $r.Reason = $_.Exception.Message
                Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
                throw "[ResetFailure] $($r.Reason)"
            }
            $idleReady.Add($r)
        } finally { $lock.Dispose() }
    }
    if ($activeCount -ge $MaxConcurrency) {
        throw "[Occupied] Concurrency limit reached ($activeCount/$MaxConcurrency active slots in use)."
    }
    if ($idleReady.Count -eq 0 -and $activeCount -gt 0) {
        throw "[Occupied] All initialized slots are currently in use ($activeCount active)."
    }
    return @($idleReady.ToArray())
}

function Get-PoolMissingIssuedSlots([string]$Root) {
    # 已签发过租约的槽若整个目录缺失，仍可通过槽外的签发回执发现它。
    $capacity = Get-PoolCapacityPolicy $Root
    $missing = @{}
    foreach ($number in 1..($capacity.SlotCount)) {
        $path = Join-Path $Root "slot-$number"
        if (-not [IO.Directory]::Exists($path)) { $missing[$path] = $true }
    }
    $issued = Join-Path $Root 'issued'
    if (-not $missing.Count -or -not [IO.Directory]::Exists($issued)) { return }
    Assert-PoolLeasePath $issued
    foreach ($path in [IO.Directory]::EnumerateFiles($issued, '*.json')) {
        $receipt = Read-PoolLeaseRecord $path
        if ($receipt.Owner -ne 'RathGamePool/v1' -or -not $receipt.SlotRoot -or $receipt.RunId -cne [IO.Path]::GetFileNameWithoutExtension($path)) {
            throw "[ResetFailure] Unknown issued lease: $path"
        }
        if ($missing.ContainsKey($receipt.SlotRoot)) {
            $receipt.SlotRoot
            $missing.Remove($receipt.SlotRoot)
            if (-not $missing.Count) { return }
        }
    }
}

function Assert-PoolTrialBaselines([string]$Root,$Records,$Baseline) {
    $missing = @(Get-PoolMissingIssuedSlots $Root)
    if ($missing.Count) { throw "[ResetFailure] Previously leased slot directory missing: $($missing -join ', ')" }
    foreach ($r in $Records) {
        $manifest = Join-Path $r.SlotRoot 'baseline.json'
        $saved = if ([IO.File]::Exists($manifest)) { Read-PoolLeaseRecord $manifest } else { $null }
        if ([IO.File]::Exists((Join-Path $r.SlotRoot 'sync-pending.json')) -or -not $saved -or
            $saved.SteamGamePath -ne $Baseline.SteamGamePath -or $saved.Fingerprint -ne $Baseline.Fingerprint -or
            $saved.BuildId -ne $Baseline.BuildId -or $saved.ExeSha256 -ne $Baseline.ExeSha256) {
            throw "[Updating] Pool sync required for Steam build $($Baseline.BuildId) at $($r.SlotRoot)."
        }
    }
}

function Get-PoolGrant {
    param([string]$Root,[string]$SteamGamePath,[string]$RunId,[long]$AdditionalDiskBytes,[string]$CancelFile,[IO.FileStream]$Gate)
    $root = Resolve-PoolLeaseRoot $Root
    if (-not $Gate -or -not $Gate.CanWrite -or $Gate.Name -ne (Join-Path $root 'pool.lock')) {
        throw '[Occupied] Pool lock is required for issuing a lease.'
    }
    Assert-PoolLocalAdmission $root
    $capacity = Get-PoolCapacityPolicy $Root
    $records = @(Get-PoolIdleTrialSlots @(Get-PoolRecordedReservations $Root) -MaxConcurrency $capacity.MaxConcurrency)
    if (-not $records.Count) { throw '[Updating] Initialize at least one slot first.' }
    $policy = Get-PoolResourcePolicy $Root
    $policy.DiskReserve = [long]$policy.DiskReserve + $AdditionalDiskBytes
    $null = Assert-PoolResources -PoolRoot $Root -Policy $policy -Records $records
    try { $snapshot = Get-PoolSteamBaseline -SteamGamePath $SteamGamePath }
    catch { throw "[Updating] $($_.Exception.Message)" }
    Assert-PoolTrialBaselines $Root $records $snapshot
    $r = $records[0]
    $slotLock = Open-PoolLeaseLock (Join-Path $r.SlotRoot 'slot.lock')
    if (-not $slotLock) { throw '[Occupied] Slot lock busy.' }
    $keep = $false
    $legacyGuard = $null
    try {
        if (-not (Get-PoolFixtureRoot $root)) { $legacyGuard = Open-PoolLegacyGuard }
        try {
            $null = Assert-PoolSlotBaseline -SlotRoot $r.SlotRoot -Baseline $snapshot
        } catch {
            $r.Status = 'Quarantined'
            $r.Reason = $_.Exception.Message
            Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
            throw "[ResetFailure] $($r.Reason)"
        }
        try { $null = Assert-PoolSteamBaselineCurrent -Baseline $snapshot }
        catch { throw "[Updating] $($_.Exception.Message)" }
        $m = Assert-PoolResources -PoolRoot $Root -Policy $policy -Records $records
        if ($CancelFile -and [IO.File]::Exists($CancelFile)) { throw '[Cancelled] Lease request cancelled.' }
        $issued = Join-Path $Root 'issued'
        Assert-PoolLeasePath $issued
        [void][IO.Directory]::CreateDirectory($issued)
        $receipt = Join-Path $issued "$RunId.json"
        Assert-PoolLeasePath $receipt
        if ([IO.File]::Exists($receipt)) { throw "[DuplicateRun] Already issued: $RunId" }
        # 签发前实测，并让本轮租约和签发记录引用同一个启动样本。
        $bootSample = Get-PoolBootSample
        $priorIssues = Get-PoolPriorIssuanceDigest -Root $Root -SlotRoot $r.SlotRoot -RunId $RunId
        $r | Add-Member -MemberType NoteProperty -Name BootSample -Value $bootSample -Force
        $r | Add-Member -MemberType NoteProperty -Name PriorIssuanceSha256 -Value $priorIssues -Force
        $r | Add-Member -MemberType NoteProperty -Name BootId -Value $bootSample.BootId -Force
        $r.Status = 'Active'; $r.RunId = $RunId; $r.Reason = ''
        $r.WorkerPid = $PID; $r.WorkerStartTicks = [string][Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks
        $r.BuildId = $snapshot.BuildId; $r.Fingerprint = $snapshot.Fingerprint
        $r.JobName = ''; $r.GamePid = 0; $r.GameStartTicks = ''; $r.GameExe = ''
        # 新租约只签发磁盘预留；旧签发回执保留原样。
        $r.PSObject.Properties.Remove('PhysicalReserve')
        $r.PSObject.Properties.Remove('CommitReserve')
        $r.DiskReserve = $policy.DiskReserve; $r.ResourceSnapshot = $m
        Set-PoolLocalRecovery $root $r Active
        $null = Resolve-PoolLeaseRoot $root
        Write-PoolLeaseRecord $receipt $r
        Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
        $lease = [pscustomobject]@{
            SlotRoot=$r.SlotRoot; GameRoot=(Join-Path $r.SlotRoot 'game')
            SlotNumber=[int]([IO.Path]::GetFileName($r.SlotRoot).Substring(5))
            RunId=$RunId; Baseline=$snapshot; Lock=$slotLock; Job=$null; Record=$r
            PoolRoot=$Root; Receipt=$receipt; LegacyGuard=$legacyGuard
        }
        $keep = $true
        return $lease
    } finally {
        if (-not $keep) {
            if ($legacyGuard) { $legacyGuard.Dispose() }
            $slotLock.Dispose()
        }
    }
}

function Enter-PoolLease {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$PoolRoot,[Parameter(Mandatory)][string]$SteamGamePath,
        [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,120}$')][string]$RunId,
        [ValidateRange(0,86400)][int]$TimeoutSeconds=0,[string]$CancelFile,
        [ValidateRange(0,9223372036854775807)][long]$AdditionalDiskBytes=0)
    $ErrorActionPreference = 'Stop'
    $root = Resolve-PoolLeaseRoot $PoolRoot
    if ($root -eq (Get-PoolLegacyRoot)) { throw '[ResetFailure] 原仓库游戏池已停用签发，只支持核对和恢复。' }
    $SteamGamePath = [IO.DirectoryInfo]::new($SteamGamePath).FullName
    try { Assert-PoolBaselineSlotPath (Join-Path $root 'slot-1') $SteamGamePath }
    catch { throw "[Updating] $($_.Exception.Message)" }
    if (-not [IO.Directory]::Exists($root)) { throw '[Updating] Initialize the pool before requesting a lease.' }
    if ($RunId -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$') { throw '[DuplicateRun] Invalid Windows runId.' }
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($CancelFile -and [IO.File]::Exists($CancelFile)) { throw '[Cancelled] Lease request cancelled.' }
        $lastReason = '[Occupied] Pool administration is busy.'
        $gate = Open-PoolLeaseLock (Join-Path $root 'pool.lock')
        if ($gate) {
            try { return Get-PoolGrant $root $SteamGamePath $RunId $AdditionalDiskBytes $CancelFile $gate }
            catch {
                $lastReason = $_.Exception.Message
                if ($lastReason -notmatch '^\[(Occupied|Updating|RecoveryDelay|DiskSpace)\]') { throw }
            } finally { $gate.Dispose() }
        }
        if ($elapsed.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw $lastReason }
        Start-Sleep -Milliseconds 200
    } while ($true)
}

function Assert-PoolLeaseHeld($Lease) {
    if ($null -eq $Lease.Lock -or -not $Lease.Lock.CanWrite -or $Lease.Record.WorkerPid -ne $PID) {
        throw '[ResetFailure] Lease is no longer owned by this worker.'
    }
}

function Get-PoolRecordedReservations([string]$Root) {
    $capacity = Get-PoolCapacityPolicy $Root
    foreach ($n in 1..($capacity.SlotCount)) {
        $dir = Join-Path $Root "slot-$n"
        Assert-PoolLeasePath $dir
        if ([IO.File]::Exists($dir)) { throw "[ResetFailure] Expected a slot directory at $dir" }
        if ([IO.Directory]::Exists($dir)) { Get-PoolSlotRecord $dir }
    }
}

function Invoke-PoolDiskPreparation {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$PoolRoot,
        [Parameter(Mandatory)][ValidateRange(0,9223372036854775807)][long]$RequiredBytes,
        [Parameter(Mandatory)][scriptblock]$Action,
        [ValidateRange(0,86400)][int]$TimeoutSeconds=0,[string]$CancelFile)
    $ErrorActionPreference = 'Stop'
    $root = Resolve-PoolLeaseRoot $PoolRoot
    if ($root -eq (Get-PoolLegacyRoot)) { throw '[ResetFailure] 原仓库游戏池已停用启动准备。' }
    if (-not [IO.Directory]::Exists($root)) { throw '[Updating] Initialize the pool before preparing a launch.' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $nextBeat = 10
    do {
        if ($CancelFile -and [IO.File]::Exists($CancelFile)) { throw '[Cancelled] Preparation cancelled.' }
        $reason = '[Occupied] Pool administration is busy. (上一轮任务仍在后台进行 MOD 复制或槽位维护，请等待其完成后重试)'
        $gate = Open-PoolLeaseLock (Join-Path $root 'pool.lock')
        if ($gate) {
            try {
                $policy = Get-PoolResourcePolicy $root
                $needed = $RequiredBytes + [long]$policy.DiskFloor
                foreach ($r in @(Get-PoolRecordedReservations $root)) {
                    if ($r.Status -in 'Active','Quarantined') { $needed += [long]$r.DiskReserve }
                }
                $freeDisk = Get-PoolAvailableDiskBytes $root
                if ($freeDisk -ge $needed) { return (& $Action) }
                $reason = "[DiskSpace] Preparation requires $needed bytes; available=$freeDisk"
            } finally { $gate.Dispose() }
        }
        if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw $reason }
        if ($TimeoutSeconds -ge 15 -and $timer.Elapsed.TotalSeconds -ge $nextBeat) {
            Write-Host "[等待排队] 上一轮任务正在后台准备副本或维护槽位，已等待 $([int]$timer.Elapsed.TotalSeconds)s / ${TimeoutSeconds}s..."
            $nextBeat += 10
        }
        Start-Sleep -Milliseconds 200
    } while ($true)
}

function Assert-PoolLaunchAllowed {
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Lease,[ValidateRange(0,86400)][int]$TimeoutSeconds=30,[string]$CancelFile)
    $ErrorActionPreference = 'Stop'
    Assert-PoolLeaseHeld $Lease
    if (-not (Get-PoolFixtureRoot $Lease.PoolRoot)) {
        $null = Get-HarnessRunsRoot
        $pending = Get-PoolLocalRecovery
        if (-not $pending -or $pending.State -cne 'Active' -or $pending.RunId -cne $Lease.RunId -or
            $pending.SlotNumber -ne $Lease.SlotNumber) { throw '[ResetFailure] 本机活动租约与启动请求不符。' }
        Assert-PoolLocalRecoveryBinding $Lease.PoolRoot $pending
    }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($CancelFile -and [IO.File]::Exists($CancelFile)) { throw '[Cancelled] Launch cancelled.' }
        $gate = Open-PoolLeaseLock (Join-Path $Lease.PoolRoot 'pool.lock')
        if ($gate) { break }
        if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw '[Occupied] Launch recheck timed out at pool lock.' }
        Start-Sleep -Milliseconds 200
    } while ($true)
    try {
        $mine = Get-PoolSlotRecord $Lease.SlotRoot
        if ($mine.Status -ne 'Active' -or $mine.RunId -cne $Lease.RunId -or $mine.WorkerPid -ne $PID -or
            $mine.WorkerStartTicks -ne $Lease.Record.WorkerStartTicks -or $mine.JobName -cne $Lease.Record.JobName -or
            $mine.GamePid -ne 0 -or $mine.BuildId -ne $Lease.Baseline.BuildId -or $mine.Fingerprint -ne $Lease.Baseline.Fingerprint) {
            throw '[ResetFailure] Active lease identity changed before launch.'
        }
        try { $null = Assert-PoolSteamBaselineCurrent -Baseline $Lease.Baseline }
        catch { throw "[Updating] $($_.Exception.Message)" }
        $others = @(Get-PoolRecordedReservations $Lease.PoolRoot | Where-Object { $_.SlotRoot -ne $Lease.SlotRoot })
        $others = @(Get-PoolIdleTrialSlots $others)
        Assert-PoolTrialBaselines $Lease.PoolRoot (@($mine) + $others) $Lease.Baseline
        $policy = Get-PoolResourcePolicy $Lease.PoolRoot
        $policy.DiskReserve = [Math]::Max([long]$policy.DiskReserve,[long]$mine.DiskReserve)
        $Lease.Record.ResourceSnapshot = Assert-PoolResources $Lease.PoolRoot $policy $others
        $Lease.Record.DiskReserve = $policy.DiskReserve
        Write-PoolLeaseRecord (Join-Path $Lease.SlotRoot 'lease.json') $Lease.Record
        Write-PoolLeaseRecord $Lease.Receipt $Lease.Record
    } finally { $gate.Dispose() }
}

function Start-PoolLeaseProcessTracking($Lease) {
    Assert-PoolLeaseHeld $Lease
    if ($Lease.Job -or $Lease.Record.JobName) { throw '[ResetFailure] Job tracking already started.' }
    Initialize-PoolWindowsApi
    $token = [guid]::NewGuid().ToString('N')
    $Lease.Record.JobName = 'Global\RathPool-' + $token
    Set-PoolLocalRecovery $Lease.PoolRoot $Lease.Record Active
    $null = Resolve-PoolLeaseRoot $Lease.PoolRoot
    Write-PoolLeaseRecord (Join-Path $Lease.SlotRoot 'lease.json') $Lease.Record
    Write-PoolLeaseRecord $Lease.Receipt $Lease.Record
    # 在宿主入组前建立独立观察进程，使子树在宿主崩溃后仍有一个内核句柄可查询。
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $scriptPath = Join-Path $PSScriptRoot 'PoolLease.ps1'
    $info.Arguments = '-NoProfile -NonInteractive -File "' + $scriptPath + '" -ObservePoolJob -ObserverPoolRoot "' + $Lease.PoolRoot + '" -ObserverSlot ' + $Lease.SlotNumber + ' -ObserverToken ' + $token
    $observer = [Diagnostics.Process]::Start($info)
    try {
        $Lease.Job = [RathPool.WindowsJob]::Begin($Lease.Record.JobName)
        $ready = Join-Path $Lease.PoolRoot "issued\$token.job-ready"
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (-not [IO.File]::Exists($ready)) {
            if ($observer.HasExited -or $timer.Elapsed.TotalSeconds -gt 30) { throw '[ResetFailure] Job observer failed to acknowledge ownership.' }
            Start-Sleep -Milliseconds 100
        }
        if ((Read-PoolLeaseRecord $ready).JobName -cne $Lease.Record.JobName) { throw '[ResetFailure] Unknown observer receipt.' }
    } finally { $observer.Dispose() }
}

function Register-PoolLeaseProcess($Lease,[Diagnostics.Process]$Process) {
    Assert-PoolLeaseHeld $Lease
    $expectedExe = Join-Path $Lease.GameRoot 'RimWorld.exe'
    if (-not $Lease.Job -or $Process.MainModule.FileName -ne $expectedExe) {
        throw '[ResetFailure] Game executable or job identity mismatch.'
    }
    if (-not $Lease.Job.ContainsProcess($Process)) {
        # 宿主（如 AI 代理执行器或终端）本身已处于外层 Job 时，子进程可能未自动继承内层 Job；
        # 仅在已确认可执行文件路径与槽位基线完全一致后显式拉入，并二次核验入组成功。
        try {
            $Lease.Job.AssignProcess($Process)
        } catch {
            throw "[ResetFailure] Game executable or job identity mismatch. (AssignProcess failed: $($_.Exception.Message))"
        }
        if (-not $Lease.Job.ContainsProcess($Process)) {
            throw '[ResetFailure] Game executable or job identity mismatch.'
        }
    }
    $Lease.Record.GamePid = $Process.Id
    $Lease.Record.GameStartTicks = [string]$Process.StartTime.ToUniversalTime().Ticks
    $Lease.Record.GameExe = $Process.MainModule.FileName
    Set-PoolLocalRecovery $Lease.PoolRoot $Lease.Record Active
    $null = Resolve-PoolLeaseRoot $Lease.PoolRoot
    Write-PoolLeaseRecord (Join-Path $Lease.SlotRoot 'lease.json') $Lease.Record
    Write-PoolLeaseRecord $Lease.Receipt $Lease.Record
}

function Wait-PoolJobDescendants($Lease) {
    $identity = "job=$($Lease.Record.JobName) workerPid=$PID"
    if (-not $Lease.Job) { throw "Cannot verify worker membership: missing Windows Job handle ($identity)." }

    $graceMilliseconds = 5000
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $worker = [Diagnostics.Process]::GetCurrentProcess()
    try {
        while ($true) {
            try {
                $workerInJob = $Lease.Job.ContainsProcess($worker)
                $activeProcesses = $Lease.Job.ActiveCount()
                if ($workerInJob -and $activeProcesses -eq 1) { return }
                $observation = "activeProcesses=$activeProcesses workerInJob=$workerInJob"
            } catch {
                $observation = "Job query failed: $($_.Exception.GetBaseException().Message)"
            }

            $remaining = $graceMilliseconds - $timer.ElapsedMilliseconds
            if ($remaining -le 0) {
                throw "Timed out after ${graceMilliseconds}ms waiting for the worker to be the only active process ($identity, $observation)."
            }
            Start-Sleep -Milliseconds ([Math]::Min(100L, $remaining))
        }
    } finally { $worker.Dispose() }
}

function Complete-PoolLease {
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Lease,[string]$Failure,[scriptblock]$ResetAction,[switch]$SkipValidationCredit)
    $ErrorActionPreference = 'Stop'
    Assert-PoolLeaseHeld $Lease
    $r = $Lease.Record
    $path = Join-Path $r.SlotRoot 'lease.json'
    $jobName = $r.JobName
    try {
        $null = Resolve-PoolLeaseRoot $Lease.PoolRoot
        if ($Failure) { throw $Failure }
        if ($r.JobName) { Wait-PoolJobDescendants $Lease }
        Assert-PoolGameStopped $Lease.SlotRoot
        if ($ResetAction) { $null = & $ResetAction $Lease }
        $null = Assert-PoolSlotBaseline -SlotRoot $Lease.SlotRoot -Baseline $Lease.Baseline
        if ($r.GamePid -gt 0 -and -not $SkipValidationCredit) {
            $r.LastValidatedRunId = $Lease.RunId
            $r.LastValidatedFingerprint = $Lease.Baseline.Fingerprint
        }
        $r.Status = 'Ready'; $r.Reason = ''
        Write-PoolLeaseRecord $Lease.Receipt $r
        $r.JobName = ''
        Write-PoolLeaseRecord $path $r
        Set-PoolLocalRecovery $Lease.PoolRoot $r Ready -LastJobName $jobName
    } catch {
        $r.Status = 'Quarantined'; $r.Reason = $_.Exception.Message
        $r.JobName = $jobName
        try { Set-PoolLocalRecovery $Lease.PoolRoot $r Quarantined $r.Reason }
        catch { Write-Warning "无法更新本机槽位恢复记录：$($_.Exception.Message)" }
        try {
            $null = Resolve-PoolLeaseRoot $Lease.PoolRoot
            Write-PoolLeaseRecord $path $r
            Write-PoolLeaseRecord $Lease.Receipt $r
        } catch { Write-Warning "无法更新游戏池回执：$($_.Exception.Message)" }
        throw "[ResetFailure] $($r.Reason)"
    } finally {
        if ($Lease.Job) { $Lease.Job.Dispose() }
        $Lease.Lock.Dispose()
        if ($Lease.PSObject.Properties['LegacyGuard'] -and $Lease.LegacyGuard) { $Lease.LegacyGuard.Dispose() }
    }
}

if ($ObservePoolJob) {
    $ErrorActionPreference = 'Stop'
    if ($ObserverToken -cnotmatch '^[0-9a-f]{32}$') { throw 'Invalid observer token.' }
    $observerRoot = Resolve-PoolLeaseRoot $ObserverPoolRoot
    $record = Get-PoolSlotRecord (Join-Path $observerRoot "slot-$ObserverSlot")
    if ($record.Status -ne 'Active' -or $record.JobName -cne ('Global\RathPool-' + $ObserverToken)) { throw 'Observer lease mismatch.' }
    Initialize-PoolWindowsApi
    $worker = [Diagnostics.Process]::GetProcessById($record.WorkerPid)
    $tracked = $null
    try {
        if ([string]$worker.StartTime.ToUniversalTime().Ticks -ne $record.WorkerStartTicks) { throw 'Observer worker mismatch.' }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            if (-not $tracked) { $tracked = [RathPool.WindowsJob]::Find($record.JobName) }
            if ($tracked -and $tracked.ContainsProcess($worker)) { break }
            if ($worker.HasExited -or $timer.Elapsed.TotalSeconds -gt 30) { throw 'Job was never armed.' }
            Start-Sleep -Milliseconds 100
        } while ($true)
        $proof = @{JobName=$record.JobName; WorkerPid=$record.WorkerPid; ObserverPid=$PID
            ObserverStartTicks=[string][Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks}
        Write-PoolLocalObserverReceipt $observerRoot $record 'job-ready' $proof
        $null = Resolve-PoolLeaseRoot $observerRoot
        Write-PoolLeaseRecord (Join-Path $observerRoot "issued\$ObserverToken.job-ready") $proof
        while ($tracked.ActiveCount() -gt 0) { Start-Sleep -Milliseconds 200 }
        Write-PoolLocalObserverReceipt $observerRoot $record 'job-exited' $proof
        $null = Resolve-PoolLeaseRoot $observerRoot
        Write-PoolLeaseRecord (Join-Path $observerRoot "issued\$ObserverToken.job-exited") $proof
    } finally {
        if ($tracked) { $tracked.Dispose() }
        $worker.Dispose()
    }
}
