param(
    [switch]$ObservePoolJob,
    [string]$ObserverPoolRoot,
    [ValidateRange(1,16)][int]$ObserverSlot = 1,
    [string]$ObserverToken
)

. (Join-Path $PSScriptRoot 'PoolBaseline.ps1')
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
    if ($path -ne (Get-PoolFixtureRoot $path)) {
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
    $values = [ordered]@{DiskReserve=1GB; DiskFloor=3GB}
    $path = Join-Path $PoolRoot 'resource-policy.json'
    if ([IO.File]::Exists($path)) {
        $custom = Read-PoolLeaseRecord $path
        foreach ($p in $custom.PSObject.Properties) {
            if ($p.Name -in 'PhysicalReserve','CommitReserve','StableSeconds') { continue }
            if (-not $values.Contains($p.Name) -or $p.Value -notmatch '^[1-9][0-9]*$') {
                throw "[Measurement] Invalid resource-policy.json value: $($p.Name)"
            }
            $values[$p.Name] = [long]$p.Value
        }
    }
    return [pscustomobject]$values
}

function Assert-PoolResources([string]$PoolRoot,$Policy,$Records) {
    $freeDisk = Get-PoolAvailableDiskBytes $PoolRoot
    $disk = [long]$Policy.DiskReserve + $Policy.DiskFloor
    foreach ($r in $Records) {
        if ($r.Status -in 'Active','Quarantined') { $disk += [long]$r.DiskReserve }
    }
    if ($freeDisk -lt $disk) {
        throw "[DiskSpace] Free=$freeDisk required=$disk"
    }
    return [pscustomobject]@{FreeDiskBytes=$freeDisk}
}

function New-PoolSlotRecord([string]$SlotRoot) {
    [pscustomobject][ordered]@{
        Owner='RathGamePool/v1'; SlotRoot=$SlotRoot; Status='Maintenance'; Reason=''
        RunId=''; WorkerPid=0; WorkerStartTicks=''; JobName=''; GamePid=0; GameStartTicks=''; GameExe=''
        DiskReserve=0; BuildId=''; Fingerprint=''
        LastValidatedRunId=''; LastValidatedFingerprint=''; ResourceSnapshot=$null
    }
}

# 按 PID 与启动时间核对单个进程是否仍然存活，避免 PID 复用造成误判。
function Test-PoolPidAlive([int]$ProcessId, [string]$ExpectedStartTicks) {
    if ($ProcessId -le 0 -or $ProcessId -eq $PID) { return $false }
    try { $proc = [Diagnostics.Process]::GetProcessById($ProcessId) }
    catch [ArgumentException] { return $false }
    try {
        if ($proc.HasExited) { return $false }
        if ([string]::IsNullOrWhiteSpace($ExpectedStartTicks)) { return $true }
        try {
            $actual = [string]$proc.StartTime.ToUniversalTime().Ticks
            return ($actual -eq $ExpectedStartTicks)
        } catch {
            # 无法读取启动时间时保守视为存活，交由调用方阻断或人工确认。
            return $true
        }
    } finally { $proc.Dispose() }
}

function Assert-PoolGameStopped([string]$SlotRoot) {
    $exe = Join-Path $SlotRoot 'game\RimWorld.exe'
    foreach ($candidate in [Diagnostics.Process]::GetProcessesByName('RimWorld')) {
        try {
            if ($candidate.HasExited) { continue }
            $path = ''
            try { $path = $candidate.MainModule.FileName } catch { $path = '' }
            if (-not $path -or $path -eq $exe) { throw "Live or unidentified RimWorld PID $($candidate.Id)." }
        } finally { $candidate.Dispose() }
    }
}

# 综合核验槽位关联的 Windows Job、工作进程、游戏进程以及同路径 RimWorld.exe 是否仍存活。
function Test-PoolTrackedProcessAlive([string]$SlotRoot, $Record) {
    if ($Record -and $Record.PSObject.Properties['JobName'] -and -not [string]::IsNullOrWhiteSpace([string]$Record.JobName)) {
        Initialize-PoolWindowsApi
        $job = [RathPool.WindowsJob]::Find([string]$Record.JobName)
        if ($job) {
            try {
                if ($job.ActiveCount() -gt 0) {
                    return [pscustomobject]@{ Alive=$true; Reason="Tracked Windows Job $($Record.JobName) still has active process(es)." }
                }
            } finally { $job.Dispose() }
        } elseif ($Record.PSObject.Properties['RequireJobExitProof'] -and $Record.RequireJobExitProof) {
            $pool = [IO.Path]::GetDirectoryName($SlotRoot)
            $token = $Record.JobName.Substring('Global\RathPool-'.Length)
            $proofPath = Join-Path $pool "issued\$token.job-exited"
            $proof = if ([IO.File]::Exists($proofPath)) { Read-PoolLeaseRecord $proofPath }
            if (-not $proof -or $proof.JobName -cne $Record.JobName -or $proof.RunId -cne $Record.RunId -or
                $proof.WorkerPid -ne $Record.WorkerPid -or $proof.WorkerStartTicks -cne $Record.WorkerStartTicks) {
                return [pscustomobject]@{ Alive=$true; Reason="无法核实 Windows Job $($Record.JobName) 已退出。" }
            }
        }
    }
    if ($Record -and $Record.PSObject.Properties['WorkerPid'] -and [int]$Record.WorkerPid -gt 0) {
        $wt = if ($Record.PSObject.Properties['WorkerStartTicks']) { [string]$Record.WorkerStartTicks } else { '' }
        if (Test-PoolPidAlive ([int]$Record.WorkerPid) $wt) {
            return [pscustomobject]@{ Alive=$true; Reason="Tracked worker PID $($Record.WorkerPid) is still alive." }
        }
    }
    if ($Record -and $Record.PSObject.Properties['GamePid'] -and [int]$Record.GamePid -gt 0) {
        $gt = if ($Record.PSObject.Properties['GameStartTicks']) { [string]$Record.GameStartTicks } else { '' }
        if (Test-PoolPidAlive ([int]$Record.GamePid) $gt) {
            return [pscustomobject]@{ Alive=$true; Reason="Tracked game PID $($Record.GamePid) is still alive." }
        }
    }
    try { Assert-PoolGameStopped $SlotRoot }
    catch {
        return [pscustomobject]@{ Alive=$true; Reason=$_.Exception.Message }
    }
    return [pscustomobject]@{ Alive=$false; Reason='' }
}

# 仅在显式强制复位（-Force）时终止槽位关联的 Windows Job 与残留游戏/工作进程。
function Stop-PoolSlotTrackedProcesses([string]$SlotRoot, $Record) {
    if ($Record -and $Record.PSObject.Properties['JobName'] -and -not [string]::IsNullOrWhiteSpace([string]$Record.JobName)) {
        Initialize-PoolWindowsApi
        $job = [RathPool.WindowsJob]::OpenForTermination([string]$Record.JobName)
        if ($job) {
            try {
                $job.Terminate()
                $timer = [Diagnostics.Stopwatch]::StartNew()
                while ($job.ActiveCount() -gt 0 -and $timer.Elapsed.TotalSeconds -lt 5) {
                    Start-Sleep -Milliseconds 100
                }
            } finally { $job.Dispose() }
        }
    }
    $exe = Join-Path $SlotRoot 'game\RimWorld.exe'
    foreach ($candidate in [Diagnostics.Process]::GetProcessesByName('RimWorld')) {
        try {
            if ($candidate.HasExited) { continue }
            $path = ''
            try { $path = $candidate.MainModule.FileName } catch { $path = '' }
            if ($path -eq $exe) {
                try { $candidate.Kill(); $null = $candidate.WaitForExit(3000) } catch { }
            }
        } finally { $candidate.Dispose() }
    }
    foreach ($role in 'Game','Worker') {
        $pidField = $Record.PSObject.Properties["${role}Pid"]
        $ticksField = $Record.PSObject.Properties["${role}StartTicks"]
        if (-not $pidField -or -not $ticksField -or $ticksField.Value -notmatch '^\d+$') { continue }
        $processId = [int]$pidField.Value
        if ($processId -le 0 -or $processId -eq $PID) { continue }
        try {
            $p = [Diagnostics.Process]::GetProcessById($processId)
            try {
                if (-not $p.HasExited -and [string]$p.StartTime.ToUniversalTime().Ticks -ceq [string]$ticksField.Value) {
                    $p.Kill()
                    $null = $p.WaitForExit(3000)
                }
            } finally { $p.Dispose() }
        } catch { }
    }
}

function Invoke-PoolMaintenance {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$PoolRoot,
        [Parameter(Mandatory)][ValidateRange(1,16)][int]$SlotNumber,
        [Parameter(Mandatory)][scriptblock]$Action,
        [switch]$Force,
        [string]$ExpectedRunId = ''
    )
    $ErrorActionPreference = 'Stop'
    if ($Force -and $ExpectedRunId -cnotmatch '^[A-Za-z0-9][A-Za-z0-9_-]{0,120}$') {
        throw '[ResetFailure] 强制复位需要提供已确认的 RunId。'
    }
    $root = Resolve-PoolLeaseRoot $PoolRoot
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
    try {
        $slotDir = Join-Path $root "slot-$SlotNumber"
        $path = Join-Path $slotDir 'lease.json'
        Assert-PoolLeasePath $path
        if (-not [IO.File]::Exists($path) -and [IO.Directory]::Exists($slotDir) -and
            @(Get-ChildItem -LiteralPath $slotDir -Force).Count -gt 0) {
            throw "[ResetFailure] Nonempty slot without ownership record: $slotDir"
        }
        [void][IO.Directory]::CreateDirectory($slotDir)
        # 池锁阻止新的租约接手槽位。核对已授权的运行后才可终止其进程。
        if ($Force) {
            $forceRecord = Get-PoolSlotRecord $slotDir
            if ($forceRecord.RunId -cne $ExpectedRunId) {
                throw "[ResetFailure] 槽位 $SlotNumber 的当前 RunId 为 $($forceRecord.RunId)，与已确认的 $ExpectedRunId 不符。"
            }
            if ($forceRecord.Status -notin 'Active','Quarantined') {
                throw "[ResetFailure] 已确认的运行 $ExpectedRunId 当前状态为 $($forceRecord.Status)，无需强制复位。"
            }
            Stop-PoolSlotTrackedProcesses $slotDir $forceRecord
        }
        $lock = Open-PoolLeaseLock (Join-Path $slotDir 'slot.lock')
        if ($Force -and $null -eq $lock) {
            $timer = [Diagnostics.Stopwatch]::StartNew()
            while (-not $lock -and $timer.Elapsed.TotalSeconds -lt 5) {
                $lock = Open-PoolLeaseLock (Join-Path $slotDir 'slot.lock')
                if (-not $lock) { Start-Sleep -Milliseconds 100 }
            }
        }
        if ($null -eq $lock) { throw "[Occupied] Slot $SlotNumber is locked." }
        $r = if ([IO.File]::Exists($path)) { Get-PoolSlotRecord $slotDir } else { New-PoolSlotRecord $slotDir }
        $pending = if (-not (Get-PoolFixtureRoot $root)) { Get-PoolLocalRecovery -SlotNumber $SlotNumber } else { $null }
        if ($pending -and $pending.State -eq 'Ready') { $pending = $null }
        $startedMaintenance = $false
        try {
            $alive = Test-PoolTrackedProcessAlive $slotDir $r
            if ($alive.Alive) {
                if ($Force) {
                    throw "$($alive.Reason) 强制复位后仍有存活进程。"
                }
                throw "$($alive.Reason) 可在核对 RunId 后使用 Reset -Force -ExpectedRunId。"
            }
            $r.Status = 'Maintenance'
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
            $r.GamePid = 0
            $r.GameStartTicks = ''
            $r.GameExe = ''
            $null = Resolve-PoolLeaseRoot $root
            Write-PoolLeaseRecord $path $r
            if ($pending) { Set-PoolLocalRecovery $root $pending Ready }
        } catch {
            $reason = $_.Exception.Message
            if ($startedMaintenance -or $r.Status -eq 'Active') {
                $r.Status = 'Quarantined'
                $r.Reason = $reason
                $null = Resolve-PoolLeaseRoot $root
                Write-PoolLeaseRecord $path $r
                if ($r.RunId) { try { Set-PoolLocalRecovery $root $r Quarantined $reason } catch { } }
            }
            throw "[ResetFailure] $reason"
        }
    } finally {
        if ($lock) { $lock.Dispose() }
        $gate.Dispose()
    }
}

function Open-PoolTrialSlotLock([string]$SlotRoot) {
    $lockPath = Join-Path $SlotRoot 'slot.lock'
    if (-not [IO.File]::Exists($lockPath)) { throw "[ResetFailure] Missing slot lock: $lockPath" }
    return Open-PoolLeaseLock $lockPath -ExistingOnly
}

function Assert-PoolTrialCapacity([int]$ActiveCount, [int]$IdleCount, [int]$MaxConcurrency, [switch]$AllowNoIdle) {
    if (($AllowNoIdle -and $ActiveCount -gt $MaxConcurrency) -or (-not $AllowNoIdle -and $ActiveCount -ge $MaxConcurrency)) {
        throw "[Occupied] Concurrency limit reached ($ActiveCount/$MaxConcurrency active slots in use)."
    }
    if (-not $AllowNoIdle -and $IdleCount -eq 0 -and $ActiveCount -gt 0) {
        throw "[Occupied] All initialized slots are currently in use ($ActiveCount active)."
    }
}

function Get-PoolIdleTrialSlots {
    param(
        $Records,
        [int]$MaxConcurrency = 1,
        [string]$PoolRoot = '',
        [string]$StaleSlotRecovery = 'Manual',
        $AutoRecoverBaseline = $null,
        [long]$ReserveDiskBytes = 3GB,
        [switch]$AllowNoIdle,
        [int]$CurrentActiveCount = 0
    )
    # 调用方已持有全池锁。统计正在运行的槽位数；对异常中断但旧进程已退出的槽位，按 StaleSlotRecovery 决定拦截或自动自愈。
    $activeCount = 0
    $idleReady = New-Object System.Collections.Generic.List[object]
    foreach ($r in $Records) {
        $lock = Open-PoolTrialSlotLock $r.SlotRoot
        if ($null -eq $lock) {
            $activeCount++
            continue
        }
        try {
            $r = Get-PoolSlotRecord $r.SlotRoot
            $slotNumber = [int]([IO.Path]::GetFileName($r.SlotRoot).Substring(5))
            if ($r.Status -ne 'Ready') {
                $alive = Test-PoolTrackedProcessAlive $r.SlotRoot $r
                if ($alive.Alive) {
                    $r.Status = 'Quarantined'
                    $r.Reason = $alive.Reason
                    Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
                    if ($PoolRoot -and $r.RunId) { Set-PoolLocalRecovery $PoolRoot $r Quarantined $r.Reason }
                    throw "[ResetFailure] $($r.Reason)"
                }
                if ($StaleSlotRecovery -eq 'AutoRecover' -and $null -ne $AutoRecoverBaseline) {
                    $staleRun = if ($r.RunId) { $r.RunId } else { '<unknown>' }
                    Write-Warning "[AutoRecover] 槽位 slot-$slotNumber 的旧运行 $staleRun 已异常中断且进程已退出，正在自动复位回基线..."
                    $autoReserve = $ReserveDiskBytes
                    foreach ($otherRec in $Records) {
                        if ($otherRec.SlotRoot -ne $r.SlotRoot -and $otherRec.Status -in 'Active','Quarantined') {
                            $autoReserve += [long]$otherRec.DiskReserve
                        }
                    }
                    try {
                        Sync-PoolSlotBaseline -SlotRoot $r.SlotRoot -Baseline $AutoRecoverBaseline -ReserveBytes $autoReserve -QuarantineUnexpected
                        Assert-PoolSlotBaseline -SlotRoot $r.SlotRoot -Baseline $AutoRecoverBaseline
                        $r.Status = 'Ready'
                        $r.Reason = "AutoRecovered from stale run $staleRun"
                        $r.JobName = ''
                        $r.GamePid = 0
                        $r.GameStartTicks = ''
                        $r.GameExe = ''
                        Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
                        if ($PoolRoot -and $r.RunId) { Set-PoolLocalRecovery $PoolRoot $r Ready $r.Reason }
                    } catch {
                        $r.Status = 'Quarantined'
                        $r.Reason = "AutoRecover failed: $($_.Exception.Message)"
                        Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
                        if ($PoolRoot -and $r.RunId) { Set-PoolLocalRecovery $PoolRoot $r Quarantined $r.Reason }
                        throw "[ResetFailure] $($r.Reason)"
                    }
                } else {
                    if ($r.Status -eq 'Active') {
                        $r.Status = 'Quarantined'
                        $r.Reason = 'Ownership lock lost before reset verification.'
                        Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
                        if ($PoolRoot -and $r.RunId) { Set-PoolLocalRecovery $PoolRoot $r Quarantined $r.Reason }
                    }
                    throw "[ResetFailure] Slot requires maintenance: $($r.SlotRoot) ($($r.Status)). 当前恢复策略为 Manual，请执行 game-pool.ps1 -Action Reset -SlotNumber $slotNumber。"
                }
            }
            try { Assert-PoolGameStopped $r.SlotRoot }
            catch {
                $r.Status = 'Quarantined'; $r.Reason = $_.Exception.Message
                Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
                if ($PoolRoot -and $r.RunId) { try { Set-PoolLocalRecovery $PoolRoot $r Quarantined $r.Reason } catch { } }
                throw "[ResetFailure] $($r.Reason)"
            }
            $idleReady.Add($r)
        } finally { $lock.Dispose() }
    }
    Assert-PoolTrialCapacity -ActiveCount ($activeCount + $CurrentActiveCount) -IdleCount $idleReady.Count `
        -MaxConcurrency $MaxConcurrency -AllowNoIdle:$AllowNoIdle
    return @($idleReady.ToArray())
}

function Assert-PoolTrialBaselines([string]$Root,$Records,$Baseline) {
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
    # 持有全池锁期间先探测槽位锁，满员或全部已初始化槽位被占用时跳过 Steam 全量哈希。
    $initialized = @(Get-PoolRecordedReservations $root)
    if (-not $initialized.Count) { throw '[Updating] Initialize at least one slot first.' }
    $activeCount = 0
    foreach ($record in $initialized) {
        $probe = Open-PoolTrialSlotLock $record.SlotRoot
        if ($probe) { $probe.Dispose() }
        else { $activeCount++ }
    }
    Assert-PoolTrialCapacity -ActiveCount $activeCount -IdleCount ($initialized.Count - $activeCount) `
        -MaxConcurrency $capacity.MaxConcurrency

    $policy = Get-PoolResourcePolicy $Root
    try { $snapshot = Get-PoolSteamBaseline -SteamGamePath $SteamGamePath }
    catch { throw "[Updating] $($_.Exception.Message)" }
    # 哈希期间已有轮次可能完成复位，继续按锁内的最新状态执行完整校验。
    $records = @(Get-PoolIdleTrialSlots -Records @(Get-PoolRecordedReservations $Root) `
        -MaxConcurrency $capacity.MaxConcurrency -PoolRoot $root `
        -StaleSlotRecovery $capacity.StaleSlotRecovery -AutoRecoverBaseline $snapshot `
        -ReserveDiskBytes ([long]$policy.DiskFloor))
    if (-not $records.Count) { throw '[Updating] Initialize at least one slot first.' }
    $policy.DiskReserve = [long]$policy.DiskReserve + $AdditionalDiskBytes
    $allReservations = @(Get-PoolRecordedReservations $Root)
    $null = Assert-PoolResources -PoolRoot $Root -Policy $policy -Records $allReservations
    Assert-PoolTrialBaselines $Root $records $snapshot
    $r = $records[0]
    $slotLock = Open-PoolLeaseLock (Join-Path $r.SlotRoot 'slot.lock')
    if (-not $slotLock) { throw '[Occupied] Slot lock busy.' }
    $keep = $false
    try {
        try {
            $null = Assert-PoolSlotBaseline -SlotRoot $r.SlotRoot -Baseline $snapshot
        } catch {
            $r.Status = 'Quarantined'
            $r.Reason = $_.Exception.Message
            Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
            if ($r.RunId) { try { Set-PoolLocalRecovery $root $r Quarantined $r.Reason } catch { } }
            throw "[ResetFailure] $($r.Reason)"
        }
        try { $null = Assert-PoolSteamBaselineCurrent -Baseline $snapshot }
        catch { throw "[Updating] $($_.Exception.Message)" }
        $m = Assert-PoolResources -PoolRoot $Root -Policy $policy -Records $allReservations
        if ($CancelFile -and [IO.File]::Exists($CancelFile)) { throw '[Cancelled] Lease request cancelled.' }
        $issued = Join-Path $root 'issued'
        $receipt = Join-Path $issued "$RunId.json"
        Assert-PoolLeasePath $receipt
        [void][IO.Directory]::CreateDirectory($issued)
        if ([IO.File]::Exists($receipt)) { throw "[DuplicateRun] Already issued: $RunId" }
        $r.Status = 'Active'; $r.RunId = $RunId; $r.Reason = ''
        $r.WorkerPid = $PID; $r.WorkerStartTicks = [string][Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks
        $r.BuildId = $snapshot.BuildId; $r.Fingerprint = $snapshot.Fingerprint
        $r.JobName = ''; $r.GamePid = 0; $r.GameStartTicks = ''; $r.GameExe = ''
        $r | Add-Member -NotePropertyName RequireJobExitProof -NotePropertyValue $false -Force
        $r.PSObject.Properties.Remove('PhysicalReserve')
        $r.PSObject.Properties.Remove('CommitReserve')
        $r.DiskReserve = $policy.DiskReserve; $r.ResourceSnapshot = $m
        $null = Resolve-PoolLeaseRoot $root
        Write-PoolLeaseRecord $receipt $r
        Set-PoolLocalRecovery $root $r Active
        Write-PoolLeaseRecord (Join-Path $r.SlotRoot 'lease.json') $r
        $lease = [pscustomobject]@{
            SlotRoot=$r.SlotRoot; GameRoot=(Join-Path $r.SlotRoot 'game')
            SlotNumber=[int]([IO.Path]::GetFileName($r.SlotRoot).Substring(5))
            RunId=$RunId; Baseline=$snapshot; Lock=$slotLock; Job=$null; Record=$r
            PoolRoot=$Root; Receipt=$receipt
        }
        $keep = $true
        return $lease
    } finally {
        if (-not $keep) {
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
                if ($lastReason -notmatch '^\[(Occupied|Updating|DiskSpace)\]') { throw }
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
        $pending = Get-PoolLocalRecovery -SlotNumber $Lease.SlotNumber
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
        $capacity = Get-PoolCapacityPolicy $Lease.PoolRoot
        $policy = Get-PoolResourcePolicy $Lease.PoolRoot
        $others = @(Get-PoolRecordedReservations $Lease.PoolRoot | Where-Object { $_.SlotRoot -ne $Lease.SlotRoot })
        $idleOthers = @(Get-PoolIdleTrialSlots -Records $others -MaxConcurrency $capacity.MaxConcurrency `
            -PoolRoot $Lease.PoolRoot -StaleSlotRecovery $capacity.StaleSlotRecovery `
            -AutoRecoverBaseline $Lease.Baseline -ReserveDiskBytes ([long]$policy.DiskFloor) `
            -AllowNoIdle -CurrentActiveCount 1)
        Assert-PoolTrialBaselines $Lease.PoolRoot (@($mine) + $idleOthers) $Lease.Baseline
        $policy.DiskReserve = [Math]::Max([long]$policy.DiskReserve,[long]$mine.DiskReserve)
        $latestOthers = @(Get-PoolRecordedReservations $Lease.PoolRoot | Where-Object { $_.SlotRoot -ne $Lease.SlotRoot })
        $Lease.Record.ResourceSnapshot = Assert-PoolResources $Lease.PoolRoot $policy $latestOthers
        $Lease.Record.DiskReserve = $policy.DiskReserve
        Write-PoolLeaseRecord (Join-Path $Lease.SlotRoot 'lease.json') $Lease.Record
    } finally { $gate.Dispose() }
}

function Start-PoolLeaseProcessTracking($Lease) {
    Assert-PoolLeaseHeld $Lease
    if ($Lease.Job -or $Lease.Record.JobName) { throw '[ResetFailure] Job tracking already started.' }
    Initialize-PoolWindowsApi
    $token = [guid]::NewGuid().ToString('N')
    $Lease.Record.JobName = 'Global\RathPool-' + $token
    # 先从 Job 外启动观察进程，由它持有句柄直到整棵进程树退出。
    $hostExe = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh.exe' } else { 'powershell.exe' }
    $scriptPath = Join-Path $PSScriptRoot 'PoolLease.ps1'
    $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME $hostExe))
    $info.Arguments = '-NoProfile -NonInteractive -File "' + $scriptPath + '" -ObservePoolJob -ObserverPoolRoot "' +
        $Lease.PoolRoot + '" -ObserverSlot ' + $Lease.SlotNumber + ' -ObserverToken ' + $token
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $observer = [Diagnostics.Process]::Start($info)
    $handshakeConfirmed = $false
    try {
        $Lease.Job = [RathPool.WindowsJob]::Begin($Lease.Record.JobName)
        $ready = $observer.StandardOutput.ReadLineAsync()
        if (-not $ready.Wait(15000) -or $ready.GetAwaiter().GetResult() -cne "$($Lease.RunId) $($Lease.Record.JobName)" -or $observer.HasExited) {
            throw '[ResetFailure] Job 观察进程未确认持有本轮句柄。'
        }
        $handshakeConfirmed = $true
        # 游戏启动前持久化跟踪状态，Job 句柄消失时仍须核验退出回执。
        $Lease.Record.RequireJobExitProof = $true
        Set-PoolLocalRecovery $Lease.PoolRoot $Lease.Record Active
        $null = Resolve-PoolLeaseRoot $Lease.PoolRoot
        Write-PoolLeaseRecord (Join-Path $Lease.SlotRoot 'lease.json') $Lease.Record
        Write-PoolLeaseRecord $Lease.Receipt $Lease.Record
    } finally {
        if (-not $handshakeConfirmed) {
            try { if (-not $observer.HasExited) { $observer.Kill() } } catch { }
        }
        $observer.Dispose()
    }
}

function Register-PoolLeaseProcess($Lease,[Diagnostics.Process]$Process) {
    Assert-PoolLeaseHeld $Lease
    $expectedExe = Join-Path $Lease.GameRoot 'RimWorld.exe'
    if (-not $Lease.Job -or $Process.MainModule.FileName -ne $expectedExe) {
        throw '[ResetFailure] Game executable or job identity mismatch.'
    }
    if (-not $Lease.Job.ContainsProcess($Process)) {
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
        if ($r.JobName) { Wait-HarnessJobDescendants -Job $Lease.Job -JobName $r.JobName }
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
        $r.GamePid = 0; $r.GameStartTicks = ''; $r.GameExe = ''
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
        } catch { Write-Warning "无法更新游戏池租约：$($_.Exception.Message)" }
        try {
            $null = Resolve-PoolLeaseRoot $Lease.PoolRoot
            Write-PoolLeaseRecord $Lease.Receipt $r
        } catch { Write-Warning "无法更新本轮签发回执：$($_.Exception.Message)" }
        throw "[ResetFailure] $($r.Reason)"
    } finally {
        if ($Lease.Job) { $Lease.Job.Dispose() }
        $Lease.Lock.Dispose()
    }
}

if ($ObservePoolJob) {
    $ErrorActionPreference = 'Stop'
    if ($ObserverToken -cnotmatch '^[0-9a-f]{32}$') { throw 'Job 观察标识无效。' }
    $root = Resolve-PoolLeaseRoot $ObserverPoolRoot
    $record = Get-PoolSlotRecord (Join-Path $root "slot-$ObserverSlot")
    if ($record.Status -ne 'Active') { throw 'Job 观察进程接到的租约未激活。' }
    $jobName = 'Global\RathPool-' + $ObserverToken
    Initialize-PoolWindowsApi
    $worker = [Diagnostics.Process]::GetProcessById($record.WorkerPid)
    $tracked = $null
    try {
        if ([string]$worker.StartTime.ToUniversalTime().Ticks -cne $record.WorkerStartTicks) { throw 'Job 的工作进程身份不符。' }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            if (-not $tracked) { $tracked = [RathPool.WindowsJob]::Find($jobName) }
            if ($tracked -and $tracked.ContainsProcess($worker)) { break }
            if ($worker.HasExited -or $timer.Elapsed.TotalSeconds -ge 15) { throw 'Job 未完成初始化。' }
            Start-Sleep -Milliseconds 100
        } while ($true)
        [Console]::Out.WriteLine("$($record.RunId) $jobName")
        [Console]::Out.Flush()
        while ($tracked.ActiveCount() -gt 0) { Start-Sleep -Milliseconds 200 }
        $null = Resolve-PoolLeaseRoot $root
        $proof = @{JobName=$jobName; RunId=$record.RunId; WorkerPid=$record.WorkerPid
            WorkerStartTicks=$record.WorkerStartTicks; ObserverPid=$PID}
        Write-PoolLeaseRecord (Join-Path $root "issued\$ObserverToken.job-exited") $proof
    } finally {
        if ($tracked) { $tracked.Dispose() }
        $worker.Dispose()
    }
}
