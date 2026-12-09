# 此模块只供持有池锁与槽锁的维护入口查询；所有证据路径均由固定槽号推导。
function Get-PoolRecoveryDocument([string]$Path) {
    Assert-PoolLeasePath $Path
    $stream = [IO.File]::Open($Path,'Open','Read','Read')
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $digest = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
        finally { $sha.Dispose() }
        $stream.Position = 0
        $reader = [IO.StreamReader]::new($stream,[Text.UTF8Encoding]::new($false,$true),$true)
        try { $value = $reader.ReadToEnd() | ConvertFrom-Json -ErrorAction Stop }
        finally { $reader.Dispose() }
        if ($null -eq $value -or $value -isnot [pscustomobject]) { throw "Invalid JSON object: $Path" }
        return [pscustomobject]@{ Path=$Path; Sha256=$digest; Value=$value }
    } finally { $stream.Dispose() }
}

function Write-PoolNewProof([string]$Path,$Value) {
    Assert-PoolLeasePath $Path
    $partial = "$Path.$([guid]::NewGuid().ToString('N')).partial"
    $stream = [IO.File]::Open($partial,'CreateNew','Write','None')
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Value -Depth 14))
        $stream.Write($bytes,0,$bytes.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
    # 同卷发布；目标已存在或留下部分写入时不覆盖，保留证据供排查。
    [IO.File]::Move($partial,$Path)
}

function Write-PoolForceReleaseProof([string]$Root,$Record,[string]$Basis,$Details,[string]$UserAuthorization,[switch]$Intent) {
    $root = Resolve-PoolLeaseRoot $Root
    $slotNumber = @(1..16 | Where-Object { (Join-Path $root "slot-$_") -ceq $Record.SlotRoot })
    if ($slotNumber.Count -ne 1 -or $Record.JobName -cnotmatch '^Global\\RathPool-[0-9a-f]{32}$') {
        throw '[RecoveryProof] Invalid force-release audit scope.'
    }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $sid = $identity.User.Value }
    finally { $identity.Dispose() }
    if (-not $sid) { throw '[RecoveryProof] Cannot identify force-release operator.' }
    $token = $Record.JobName.Substring('Global\RathPool-'.Length)
    $suffix = if ($Intent) { 'intent' } else { 'proof' }
    $authorizationMode = if ([string]::IsNullOrWhiteSpace($UserAuthorization)) { 'Administrator' } else { 'UserAuthorizedAgent' }
    $audit = Join-Path $root "issued\$token.$([guid]::NewGuid().ToString('N')).force-release.$suffix"
    Write-PoolNewProof $audit ([ordered]@{
        Owner='RathPoolForceRelease/v1'; Mode='ForceRelease'; OperatorSid=$sid; RecordedAtUtc=[datetime]::UtcNow.ToString('o')
        AuthorizationMode=$authorizationMode; UserAuthorization=$UserAuthorization
        PoolRoot=$root; SlotNumber=$slotNumber[0]; RunId=$Record.RunId; JobName=$Record.JobName; Basis=$Basis; Details=$Details
    })
    return $audit
}

function Assert-PoolRecoveryFields($Object,[string[]]$Names) {
    foreach ($name in $Names) {
        if ($null -eq $Object -or -not $Object.PSObject.Properties[$name] -or $null -eq $Object.$name) {
            throw "[RecoveryProof] Missing $name."
        }
    }
}

function Assert-PoolRecoveryRecordsAgree($Left,$Right,[string[]]$Except=@()) {
    $names = @(@($Left.PSObject.Properties.Name) + @($Right.PSObject.Properties.Name) | Sort-Object -Unique)
    foreach ($name in $names) {
        if ($name -cin $Except) { continue }
        if (-not $Left.PSObject.Properties[$name] -or -not $Right.PSObject.Properties[$name] -or
            (ConvertTo-Json -InputObject $Left.$name -Depth 14 -Compress) -cne (ConvertTo-Json -InputObject $Right.$name -Depth 14 -Compress)) {
            throw "[RecoveryProof] Evidence differs for $name."
        }
    }
}

function Assert-PoolRecoveryPidAbsent([int]$ProcessId,[long]$StartTicks) {
    if ($ProcessId -lt 1) { throw '[RecoveryProof] Invalid process identity.' }
    try { $process = [Diagnostics.Process]::GetProcessById($ProcessId) }
    catch {
        if ($_.Exception.GetBaseException() -is [ArgumentException]) { return }
        throw
    }
    try {
        if ($process.HasExited) { return }
        if ($StartTicks) {
            try { $currentTicks = $process.StartTime.ToUniversalTime().Ticks }
            catch {
                if ($process.HasExited) { return }
                throw
            }
            if ($currentTicks -ne $StartTicks) { return }
        }
        throw "[RecoveryProof] Recorded PID $ProcessId is live."
    } finally { $process.Dispose() }
}

function Get-PoolOwnershipUtcTicks($Value) {
    if ($Value -is [datetime]) {
        if ($Value.Kind -ne [DateTimeKind]::Utc) { throw '[RecoveryProof] Ownership timestamp lacks UTC identity.' }
        return $Value.Ticks
    }
    if ($Value -isnot [string] -or $Value -cnotmatch 'Z$') { throw '[RecoveryProof] Invalid ownership timestamp.' }
    return [datetime]::ParseExact($Value,'o',[Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::RoundtripKind).Ticks
}

function Assert-PoolRecoveryLocks([string]$Root,[string]$Slot,[IO.FileStream]$Gate,[IO.FileStream]$SlotLock) {
    if (-not $Gate.CanWrite -or $Gate.Name -ne (Join-Path $Root 'pool.lock') -or
        -not $SlotLock.CanWrite -or $SlotLock.Name -ne (Join-Path $Slot 'slot.lock')) {
        throw '[RecoveryProof] Maintenance locks do not match this slot.'
    }
}

# 在签发锁内记录先前签发的完整集合；旧文件的删改和新增票据均会改变摘要。
function Get-PoolPriorIssuanceDigest([string]$Root,[string]$SlotRoot,[string]$RunId,[long]$BeforeWorkerStartTicks) {
    $root = Resolve-PoolLeaseRoot $Root
    $capacity = Get-PoolCapacityPolicy $root
    $slots = @(foreach ($n in 1..($capacity.SlotCount)) { Join-Path $root "slot-$n" })
    if ($SlotRoot -cnotin $slots -or $RunId -cnotmatch '^[A-Za-z0-9][A-Za-z0-9_-]{0,120}$') {
        throw '[RecoveryProof] Invalid issuance scope.'
    }
    $rows = [Collections.Generic.List[string]]::new()
    $directory = Join-Path $root 'issued'
    Assert-PoolLeasePath $directory
    if ([IO.File]::Exists($directory)) { throw '[RecoveryProof] Unknown issuance directory.' }
    if ([IO.Directory]::Exists($directory)) {
        foreach ($path in [IO.Directory]::EnumerateFiles($directory,'*.json')) {
            $id = [IO.Path]::GetFileNameWithoutExtension($path)
            if ($id -ceq $RunId) { continue }
            $doc = Get-PoolRecoveryDocument $path
            $other = $doc.Value
            Assert-PoolRecoveryFields $other @('RunId','Owner','SlotRoot','Status')
            if ($id -eq $RunId -or $other.RunId -cne $id -or $other.Owner -cne 'RathGamePool/v1' -or
                $other.SlotRoot -cnotin $slots -or $other.Status -cnotin @('Ready','Active','Quarantined')) {
                throw "[RecoveryProof] Ambiguous issuance identity: $path"
            }
            if ($SlotRoot -ceq $other.SlotRoot) {
                if ($BeforeWorkerStartTicks) {
                    Assert-PoolRecoveryFields $other @('WorkerStartTicks')
                    if ($other.WorkerStartTicks -notmatch '^[1-9][0-9]*$' -or [long]$other.WorkerStartTicks -ge $BeforeWorkerStartTicks) {
                        throw '[RecoveryProof] Cannot order competing same-slot receipts for a legacy lease.'
                    }
                }
                $rows.Add([IO.Path]::GetFileName($path) + '|' + $doc.Sha256)
            }
        }
    }
    $rows.Sort([StringComparer]::Ordinal)
    return Get-PoolHashText ($rows -join "`n")
}

function Get-PoolForceReleasePriorProof([string]$IssuedDir,[string]$Token,$Binding,$Manifest,[string]$ActualExeSha,$Current) {
    $slot = Join-Path $Binding.PoolRoot "slot-$($Binding.SlotNumber)"
    $journalPath = Join-Path $slot 'sync-pending.json'
    Assert-PoolLeasePath $journalPath
    $journal = if (Test-Path -LiteralPath $journalPath) { (Get-PoolRecoveryDocument $journalPath).Value } else { $null }
    foreach ($path in [IO.Directory]::EnumerateFiles($IssuedDir,"$Token.*.force-release.proof")) {
        $proof = Get-PoolRecoveryDocument $path
        $old = $proof.Value
        Assert-PoolRecoveryFields $old @('Owner','Mode','Basis','OperatorSid','RecordedAtUtc','PoolRoot','SlotNumber','RunId','JobName')
        if ($old.Owner -cne 'RathPoolForceRelease/v1' -or $old.Mode -cne 'ForceRelease' -or $old.Basis -cne 'MissingJobExitReceipt' -or
            $old.PoolRoot -cne $Binding.PoolRoot -or $old.SlotNumber -ne $Binding.SlotNumber -or $old.RunId -cne $Binding.RunId -or
            $old.JobName -cne $Binding.JobName) { continue }
        Assert-PoolRecoveryFields $old @('Details')
        Assert-PoolRecoveryFields $old.Details @('Binding','OriginalBaseline','Current')
        if (-not $old.Details.PSObject.Properties['TargetBaseline'] -or $null -eq $old.Details.TargetBaseline) { continue }
        try {
            Assert-PoolRecoveryRecordsAgree $old.Details.Binding $Binding @('LeaseSha256','BaselineSha256','ExeSha256')
        } catch { continue }
        $previous = $old.Details.Current
        if (-not (Test-PoolBootSample -Sample $previous) -or [long]$previous.UtcAfterTicks -gt [long]$Current.UtcBeforeTicks -or
            $previous.MachineGuid -ne $Current.MachineGuid -or $previous.MachineName -ne $Current.MachineName -or
            $previous.SystemVolumeGuid -ne $Current.SystemVolumeGuid) { continue }
        $target = $old.Details.TargetBaseline
        Assert-PoolRecoveryFields $target @('SteamGamePath','BuildId','Fingerprint','ExeSha256')
        Assert-PoolRecoveryFields $old.Details.OriginalBaseline @('Sha256','SteamGamePath','ExeSha256')
        if ($target.ExeSha256 -ne $ActualExeSha) { continue }
        # 仅续做先前审计指向的目标，识别清单发布前后两种正常中断状态。
        if (($Manifest.BuildId -ceq $target.BuildId -and $Manifest.Fingerprint -ceq $target.Fingerprint -and
             $Manifest.ExeSha256 -ceq $target.ExeSha256 -and $Manifest.SteamGamePath -eq $target.SteamGamePath) -or
            ($Binding.BaselineSha256 -ceq $old.Details.Binding.BaselineSha256 -and
             $journal -and $journal.Format -ceq 'pool-sync-1' -and $journal.BuildId -ceq $target.BuildId -and
             $journal.Target -ceq $target.Fingerprint -and ('RimWorld.exe|' + $ActualExeSha) -in $journal.Known)) {
            return $proof
        }
    }
    throw '[RecoveryProof] Baseline or executable does not match the issued run or a bound force-release audit.'
}

function Invoke-PoolRecoveryProof {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$PoolRoot,[Parameter(Mandatory)][ValidateRange(1,16)][int]$SlotNumber,
        [Parameter(Mandatory)][IO.FileStream]$Gate,[Parameter(Mandatory)][IO.FileStream]$SlotLock,
        [Parameter(Mandatory)][ValidateSet('Checkpoint','Reset','ForceRelease')][string]$Mode,
        $TargetBaseline,[string]$UserAuthorization)
    $ErrorActionPreference = 'Stop'
    $root = Resolve-PoolLeaseRoot $PoolRoot
    $slot = Join-Path $root "slot-$SlotNumber"
    Assert-PoolRecoveryLocks $root $slot $Gate $SlotLock
    $lease = Get-PoolRecoveryDocument (Join-Path $slot 'lease.json')
    $r = $lease.Value
    Assert-PoolRecoveryFields $r @('Owner','SlotRoot','Status','Reason','JobName','BootId','RunId','WorkerPid','WorkerStartTicks',
        'GamePid','GameStartTicks','GameExe','BuildId','Fingerprint','DiskReserve','ResourceSnapshot')
    $force = $Mode -eq 'ForceRelease'
    $states = if ($force) { @('Active','Quarantined') } else { @('Quarantined') }
    $bootGuid = [guid]::Empty
    if ($r.Owner -cne 'RathGamePool/v1' -or $r.SlotRoot -cne $slot -or $r.Status -cnotin $states -or
        $r.RunId -cnotmatch '^[A-Za-z0-9][A-Za-z0-9_-]{0,120}$' -or $r.RunId -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$' -or
        $r.JobName -cnotmatch '^Global\\RathPool-[0-9a-f]{32}$' -or -not [guid]::TryParseExact($r.BootId,'D',[ref]$bootGuid) -or $bootGuid -eq [guid]::Empty -or
        $r.BuildId -notmatch '^[1-9][0-9]*$' -or $r.Fingerprint -notmatch '^[0-9A-Fa-f]{64}$') {
        throw '[RecoveryProof] Invalid quarantined lease identity.'
    }
    foreach ($field in 'WorkerPid','WorkerStartTicks','DiskReserve') {
        if ($r.$field -notmatch '^[1-9][0-9]*$') { throw "[RecoveryProof] Invalid $field." }
    }
    if ($r.GamePid -notmatch '^(0|[1-9][0-9]*)$') { throw '[RecoveryProof] Invalid game PID.' }
    $token = $r.JobName.Substring('Global\RathPool-'.Length)
    $issuedDir = Join-Path $root 'issued'
    $issued = Get-PoolRecoveryDocument (Join-Path $issuedDir "$($r.RunId).json")
    if ($issued.Value.Status -cnotin @('Active','Quarantined')) { throw '[RecoveryProof] Issued lease phase is invalid.' }
    Assert-PoolRecoveryRecordsAgree $r $issued.Value @('Status','Reason')
    $hasSample = $null -ne $r.PSObject.Properties['BootSample']
    $hasHistory = $null -ne $r.PSObject.Properties['PriorIssuanceSha256']
    if ($hasSample -ne $hasHistory) { throw '[RecoveryProof] Incomplete versioned issuance.' }
    $beforeWorker = if ($force -and -not $hasHistory) { [long]$r.WorkerStartTicks } else { 0L }
    $historySha = Get-PoolPriorIssuanceDigest -Root $root -SlotRoot $slot -RunId $r.RunId -BeforeWorkerStartTicks $beforeWorker
    if ($hasHistory) {
        if ($r.PriorIssuanceSha256 -cnotmatch '^[A-F0-9]{64}$' -or $r.PriorIssuanceSha256 -cne $historySha) {
            throw '[RecoveryProof] Prior same-slot issuance set changed.'
        }
    } elseif (-not $force -and $historySha -cne (Get-PoolHashText '')) {
        throw '[RecoveryProof] Cannot order competing same-slot receipts for a legacy lease.'
    }
    $ready = Get-PoolRecoveryDocument (Join-Path $issuedDir "$token.job-ready")
    Assert-PoolRecoveryFields $ready.Value @('JobName','WorkerPid','ObserverPid')
    if ($ready.Value.JobName -cne $r.JobName -or $ready.Value.WorkerPid -ne $r.WorkerPid -or
        $ready.Value.ObserverPid -notmatch '^[1-9][0-9]*$' -or $ready.Value.ObserverPid -eq $r.WorkerPid) {
        throw '[RecoveryProof] Observer did not acknowledge this job and worker.'
    }
    $donePath = Join-Path $issuedDir "$token.job-exited"
    Assert-PoolLeasePath $donePath
    if (Test-Path -LiteralPath $donePath) { throw '[RecoveryProof] Use the normal observer exit receipt path.' }
    Initialize-PoolWindowsApi
    $job = [RathPool.WindowsJob]::Find($r.JobName)
    if ($job) { $job.Dispose(); throw '[RecoveryProof] Named job exists; inspect it through normal maintenance.' }
    $workerTicks = if ($force) { [long]$r.WorkerStartTicks } else { 0L }
    Assert-PoolRecoveryPidAbsent $r.WorkerPid $workerTicks
    # 老回执只有 PID；新回执可用创建时间区分原观察器和复用 PID 的无关进程。
    $observerTicks = 0L
    if ($force -and $ready.Value.PSObject.Properties['ObserverStartTicks']) {
        if ($ready.Value.ObserverStartTicks -notmatch '^[1-9][0-9]*$') { throw '[RecoveryProof] Invalid observer creation time.' }
        $observerTicks = [long]$ready.Value.ObserverStartTicks
    }
    Assert-PoolRecoveryPidAbsent $ready.Value.ObserverPid $observerTicks
    Assert-PoolGameStopped $slot
    $baseline = Get-PoolRecoveryDocument (Join-Path $slot 'baseline.json')
    $manifest = $baseline.Value
    Assert-PoolRecoveryFields $manifest @('SteamGamePath','BuildId','Fingerprint','ExeSha256','Files')
    Assert-PoolBaselineSlotPath $slot $manifest.SteamGamePath
    Assert-PoolLeasePath $manifest.SteamGamePath
    $gameRoot = Join-Path $slot 'game'
    $exe = Join-Path $gameRoot 'RimWorld.exe'
    Assert-PoolLeasePath $exe
    $exeRows = @($manifest.Files | Where-Object Path -CEQ 'RimWorld.exe')
    if ($manifest.ExeSha256 -notmatch '^[0-9A-Fa-f]{64}$' -or $exeRows.Count -ne 1 -or
        $exeRows[0].Sha256 -cne $manifest.ExeSha256) {
        throw '[RecoveryProof] Invalid baseline executable identity.'
    }
    $actualExeSha = Get-PoolFileDigest $exe
    $sameBaseline = $manifest.BuildId -ceq $r.BuildId -and $manifest.Fingerprint -ceq $r.Fingerprint -and
        $actualExeSha -eq $manifest.ExeSha256
    if (-not $force -and -not $sameBaseline) {
        throw '[RecoveryProof] Baseline or executable does not match the issued run.'
    }
    if ($sameBaseline -and $r.PSObject.Properties['ExeSha256'] -and $r.ExeSha256 -cne $manifest.ExeSha256) {
        throw '[RecoveryProof] Signed executable hash differs from slot manifest.'
    }
    $fixture = Get-PoolFixtureRoot $root
    $runs = if ($fixture) { Join-Path $fixture 'runs' } else { [IO.Path]::GetDirectoryName($root) }
    $ownershipPath = Join-Path (Join-Path $runs $r.RunId) 'ProcessOwnership.json'
    Assert-PoolLeasePath $ownershipPath
    $ownershipSha = ''
    $registered = $r.GamePid -gt 0
    $clockTolerance = [TimeSpan]::FromSeconds(2).Ticks
    if ($registered) {
        if ($r.GameExe -cne $exe -or $r.GameStartTicks -notmatch '^[1-9][0-9]*$' -or
            [long]$r.GameStartTicks -lt [long]$r.WorkerStartTicks -or $r.GamePid -in @($r.WorkerPid,$ready.Value.ObserverPid)) {
            throw '[RecoveryProof] Invalid registered game phase.'
        }
        $ownership = Get-PoolRecoveryDocument $ownershipPath
        $ownershipSha = $ownership.Sha256
        $o = $ownership.Value
        Assert-PoolRecoveryFields $o @('owner','runId','poolSlot','poolWorkerPid','poolGameRoot','processId','processStartTimeUtc','steamGamePath','poolBuildId','poolFingerprint')
        if ($o.owner -cne 'Harness.Launcher' -or $o.runId -cne $r.RunId -or $o.poolSlot -ne $SlotNumber -or
            $o.poolWorkerPid -ne $r.WorkerPid -or $o.poolGameRoot -cne $gameRoot -or $o.processId -ne $r.GamePid -or
            (Get-PoolOwnershipUtcTicks $o.processStartTimeUtc) -ne [long]$r.GameStartTicks -or
            ($sameBaseline -and $o.steamGamePath -ne $manifest.SteamGamePath) -or
            $o.poolBuildId -cne $r.BuildId -or $o.poolFingerprint -cne $r.Fingerprint) {
            throw '[RecoveryProof] Registered process ownership does not match the issued lease.'
        }
        if ($o.PSObject.Properties['startedAtUtc'] -and (Get-PoolOwnershipUtcTicks $o.startedAtUtc) -lt [long]$r.GameStartTicks) {
            throw '[RecoveryProof] Ownership publication predates game creation.'
        }
        $gameTicks = if ($force) { [long]$r.GameStartTicks } else { 0L }
        Assert-PoolRecoveryPidAbsent $r.GamePid $gameTicks
        if ($force) {
            foreach ($kind in 'launchSupervisor','hiddenHost') {
                $pidField = "${kind}Pid"
                $startField = "${kind}StartTimeUtc"
                if (-not $o.PSObject.Properties[$pidField] -and -not $o.PSObject.Properties[$startField]) { continue }
                Assert-PoolRecoveryFields $o @($pidField,$startField)
                if ($o.$pidField -notmatch '^(0|[1-9][0-9]*)$' -or ($o.$pidField -eq 0 -and $o.$startField -cne '')) {
                    throw "[RecoveryProof] Invalid $kind process identity."
                }
                if ($o.$pidField -gt 0) { Assert-PoolRecoveryPidAbsent $o.$pidField (Get-PoolOwnershipUtcTicks $o.$startField) }
            }
        }
    } elseif ($r.GameStartTicks -cne '' -or $r.GameExe -cne '' -or (Test-Path -LiteralPath $ownershipPath)) {
        throw '[RecoveryProof] Prelaunch phase conflicts with game ownership.'
    }
    $binding = [pscustomobject][ordered]@{
        PoolRoot=$root; SlotNumber=$SlotNumber; RunId=$r.RunId; JobName=$r.JobName
        LeaseSha256=$lease.Sha256; IssuedSha256=$issued.Sha256; ReadySha256=$ready.Sha256
        BaselineSha256=$baseline.Sha256; GameExe=$exe; ExeSha256=$manifest.ExeSha256; OwnershipSha256=$ownershipSha; HistorySha256=$historySha
    }
    $current = Get-PoolBootSample
    $lastStart = if ($registered) { [long]$r.GameStartTicks } else { [long]$r.WorkerStartTicks }
    if (-not (Test-PoolBootSample -Sample $current) -or [long]$current.UtcBeforeTicks -lt $lastStart) {
        throw '[RecoveryProof] Current observation is invalid or predates the recorded process.'
    }
    if ($hasSample) {
        $earlier = $r.BootSample
        if (-not (Test-PoolBootSample -Sample $earlier) -or $earlier.BootId -ne $r.BootId -or
            [long]$earlier.BootUtcTicks -gt ([decimal]$r.WorkerStartTicks + $clockTolerance) -or
            [long]$earlier.UtcBeforeTicks -lt [long]$r.WorkerStartTicks -or
            ($registered -and [long]$earlier.UtcAfterTicks -gt [long]$r.GameStartTicks)) {
            throw '[RecoveryProof] Issuance sample is invalid for this process phase.'
        }
    }
    if ($force) {
        if ($hasSample) {
            foreach ($field in 'MachineGuid','MachineName','SystemVolumeGuid') {
                if ($earlier.$field -ne $current.$field) { throw "[RecoveryProof] Issuance host mismatch: $field" }
            }
        }
        $priorSha = ''
        $originalBaseline = [ordered]@{ Sha256=$baseline.Sha256; SteamGamePath=$manifest.SteamGamePath; ExeSha256=$manifest.ExeSha256 }
        if (-not $sameBaseline) {
            $prior = Get-PoolForceReleasePriorProof $issuedDir $token $binding $manifest $actualExeSha $current
            $priorSha = $prior.Sha256
            $originalBaseline = $prior.Value.Details.OriginalBaseline
            if (($registered -and $o.steamGamePath -ne $originalBaseline.SteamGamePath) -or
                ($r.PSObject.Properties['ExeSha256'] -and $r.ExeSha256 -cne $originalBaseline.ExeSha256)) {
                throw '[RecoveryProof] Original baseline identity differs from the prior force-release audit.'
            }
        }
        $target = if ($TargetBaseline) {
            Assert-PoolRecoveryFields $TargetBaseline @('SteamGamePath','BuildId','Fingerprint','ExeSha256')
            [ordered]@{
                SteamGamePath=$TargetBaseline.SteamGamePath; BuildId=$TargetBaseline.BuildId
                Fingerprint=$TargetBaseline.Fingerprint; ExeSha256=$TargetBaseline.ExeSha256
            }
        }
        # 人工接受缺少全树退出回执，记录当时可独立核对的材料。
        $audit = Write-PoolForceReleaseProof -Root $root -Record $r -Basis 'MissingJobExitReceipt' -UserAuthorization $UserAuthorization -Details ([ordered]@{
            Binding=$binding; Current=$current; OriginalBaseline=$originalBaseline; TargetBaseline=$target; PriorProofSha256=$priorSha
            WorkerPid=$r.WorkerPid; GamePid=$r.GamePid; ObserverPid=$ready.Value.ObserverPid
        })
        return [pscustomobject]@{ Mode=$Mode; RunId=$r.RunId; SlotNumber=$SlotNumber; EvidencePath=$audit }
    }
    $checkpointDir = Join-Path $issuedDir "$token.boot-checkpoint"
    $checkpoint = Join-Path $checkpointDir 'checkpoint.proof'
    $seal = "$checkpoint.seal"
    Assert-PoolLeasePath $checkpoint
    Assert-PoolLeasePath $seal
    $checkpointHash = ''
    if ($hasSample) {
        if ($Mode -ne 'Reset' -or (Test-Path -LiteralPath $checkpointDir)) {
            throw '[RecoveryProof] A signed issuance sample cannot be replaced by a checkpoint.'
        }
        $checkpoint = ''
    } else {
        if (-not $registered) { throw '[RecoveryProof] Legacy lease lacks complete game ownership.' }
        if (-not (Test-Path -LiteralPath $checkpointDir)) {
            if ($Mode -ne 'Checkpoint') { throw '[RecoveryProof] No forward maintenance checkpoint exists for this legacy lease.' }
            # 校验同卷暂存的两份材料，最后以单次目录改名发布。中断留下的目录不参与判断。
            $staging = Join-Path $issuedDir "$token.$([guid]::NewGuid().ToString('N')).checkpoint-staging"
            [void](New-Item -Path $staging -ItemType Directory -ErrorAction Stop)
            $stagedProof = Join-Path $staging 'checkpoint.proof'
            Write-PoolNewProof $stagedProof ([ordered]@{ Owner='RathPoolBootCheckpoint/v1'; Binding=$binding; Sample=$current })
            $proof = Get-PoolRecoveryDocument $stagedProof
            Assert-PoolRecoveryRecordsAgree $proof.Value.Binding $binding
            Assert-PoolRecoveryRecordsAgree $proof.Value.Sample $current
            Write-PoolNewProof "$stagedProof.seal" ([ordered]@{ Owner='RathPoolBootCheckpointSeal/v1'; RunId=$r.RunId; JobName=$r.JobName; Sha256=$proof.Sha256 })
            if ((Get-PoolRecoveryDocument "$stagedProof.seal").Value.Sha256 -cne $proof.Sha256) {
                throw '[RecoveryProof] Failed to verify staged checkpoint.'
            }
            [IO.Directory]::Move($staging,$checkpointDir)
        }
        if (-not [IO.Directory]::Exists($checkpointDir) -or @([IO.Directory]::EnumerateFileSystemEntries($checkpointDir)).Count -ne 2) {
            throw '[RecoveryProof] Incomplete or unexpected checkpoint directory.'
        }
        $proof = Get-PoolRecoveryDocument $checkpoint
        $anchor = (Get-PoolRecoveryDocument $seal).Value
        if ($proof.Value.Owner -cne 'RathPoolBootCheckpoint/v1' -or $anchor.Owner -cne 'RathPoolBootCheckpointSeal/v1' -or
            $anchor.RunId -cne $r.RunId -or $anchor.JobName -cne $r.JobName -or $anchor.Sha256 -cne $proof.Sha256) {
            throw '[RecoveryProof] Checkpoint seal or ownership mismatch.'
        }
        Assert-PoolRecoveryRecordsAgree $proof.Value.Binding $binding
        $earlier = $proof.Value.Sample
        if (-not (Test-PoolBootSample -Sample $earlier) -or [long]$earlier.UtcBeforeTicks -lt $lastStart) {
            throw '[RecoveryProof] Invalid maintenance checkpoint observation.'
        }
        foreach ($field in 'MachineGuid','MachineName','SystemVolumeGuid') {
            if ($earlier.$field -ne $current.$field) { throw "[RecoveryProof] Checkpoint host mismatch: $field" }
        }
        $checkpointHash = $proof.Sha256
        if ($Mode -eq 'Checkpoint') {
            return [pscustomobject]@{ Mode=$Mode; RunId=$r.RunId; SlotNumber=$SlotNumber; CheckpointPath=$checkpoint; EvidencePath=$checkpoint }
        }
    }
    # 单调证明确认样本跨代后，还须确认排除的是这次启动的 worker 和游戏。
    if ([decimal]$current.BootUtcTicks -le ([decimal]$lastStart + $clockTolerance) -or
        -not (Test-PoolProvenRestart -Earlier $earlier -Current $current)) {
        throw '[RecoveryProof] No independently proven restart after the bound observation.'
    }
    $audit = Join-Path $issuedDir "$token.$([guid]::NewGuid().ToString('N')).boot-recovery.proof"
    Write-PoolNewProof $audit ([ordered]@{ Owner='RathPoolBootRecovery/v1'; Binding=$binding; CheckpointSha256=$checkpointHash; Earlier=$earlier; Current=$current })
    return [pscustomobject]@{ Mode=$Mode; RunId=$r.RunId; SlotNumber=$SlotNumber; CheckpointPath=$checkpoint; EvidencePath=$audit }
}
