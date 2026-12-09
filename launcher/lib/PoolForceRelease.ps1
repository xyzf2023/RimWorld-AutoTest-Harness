# 强制释放只从维护入口调用。池锁阻止换租，终止对象由当轮签发和内核句柄共同绑定。
function Assert-PoolForceReleaseAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = [Security.Principal.WindowsPrincipal]::new($identity)
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw '[ForceRelease] Supply explicit user authorization for this run, or run as an administrator.'
        }
    } finally { $identity.Dispose() }
}

function Get-PoolForceReleaseRecord([string]$Root,[string]$Slot,[string]$ExpectedRunId) {
    $r = Get-PoolSlotRecord $Slot
    if ($ExpectedRunId -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9_-]{0,120}\z' -or
        $ExpectedRunId -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$' -or
        $r.RunId -cne $ExpectedRunId -or $r.Status -cnotin @('Active','Quarantined') -or
        $r.JobName -cnotmatch '\AGlobal\\RathPool-[a-f0-9]{32}\z' -or
        $r.WorkerPid -notmatch '^[1-9][0-9]*$' -or $r.WorkerStartTicks -notmatch '^[1-9][0-9]*$') {
        throw '[ForceRelease] The selected slot does not hold the specified tracked run. Check Status.'
    }
    $issued = Read-PoolLeaseRecord (Join-Path $Root "issued\$ExpectedRunId.json")
    if ($issued.Status -cnotin @('Active','Quarantined')) { throw '[ForceRelease] Issued run is already closed.' }
    Assert-PoolRecoveryRecordsAgree $r $issued @('Status','Reason')
    return $r
}

function Get-PoolLiveProcessInstance([int]$ProcessId,[long]$StartTicks) {
    try { $process = [Diagnostics.Process]::GetProcessById($ProcessId) }
    catch {
        if ($_.Exception.GetBaseException() -is [ArgumentException]) { return }
        throw
    }
    $keep = $false
    try {
        if ($process.HasExited -or $process.StartTime.ToUniversalTime().Ticks -ne $StartTicks) { return }
        $keep = $true
        return $process
    } finally { if (-not $keep) { $process.Dispose() } }
}

function Stop-PoolForceReleaseJob($Job,$Record,[string]$Root,[string]$UserAuthorization) {
    if ($Job.ActiveCount() -eq 0) { return }
    $self = [Diagnostics.Process]::GetCurrentProcess()
    try {
        if ($Job.ContainsProcess($self)) { throw '[ForceRelease] Run maintenance outside the target job.' }
    } finally { $self.Dispose() }
    $worker = Get-PoolLiveProcessInstance $Record.WorkerPid $Record.WorkerStartTicks
    $game = $null
    $observer = $null
    try {
        if ($worker -and -not $Job.ContainsProcess($worker)) { throw '[ForceRelease] Worker belongs to a different job.' }
        if ($Record.GamePid -gt 0) {
            $exe = Join-Path $Record.SlotRoot 'game\RimWorld.exe'
            if ($Record.GameExe -ne $exe -or $Record.GameStartTicks -notmatch '^[1-9][0-9]*$') {
                throw '[ForceRelease] Invalid registered game identity.'
            }
            $game = Get-PoolLiveProcessInstance $Record.GamePid $Record.GameStartTicks
            if ($game -and ($game.MainModule.FileName -ne $exe -or -not $Job.ContainsProcess($game))) {
                throw '[ForceRelease] Registered game belongs to a different executable or job.'
            }
        }
        if (-not $worker -and -not $game) {
            # 只剩后代时，签发启动回执的观察器仍持有原 Job 句柄；核对其进程实例。
            $token = $Record.JobName.Split('-')[-1]
            $ready = Read-PoolLeaseRecord (Join-Path $Root "issued\$token.job-ready")
            if ($ready.JobName -cne $Record.JobName -or $ready.WorkerPid -ne $Record.WorkerPid -or
                -not $ready.PSObject.Properties['ObserverStartTicks'] -or
                $ready.ObserverPid -notmatch '^[1-9][0-9]*$' -or $ready.ObserverStartTicks -notmatch '^[1-9][0-9]*$') {
                throw '[ForceRelease] No verified member or observer for the remaining job descendants.'
            }
            $observer = Get-PoolLiveProcessInstance $ready.ObserverPid $ready.ObserverStartTicks
            if (-not $observer -or [IO.File]::Exists((Join-Path $Root "issued\$token.job-exited"))) {
                throw '[ForceRelease] The bound observer no longer tracks this job.'
            }
        }
        $intent = Write-PoolForceReleaseProof -Root $Root -Record $Record -Basis 'TerminationRequested' -Intent -UserAuthorization $UserAuthorization
        $Job.Terminate()
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while ($Job.ActiveCount() -gt 0) {
            if ($timer.Elapsed.TotalSeconds -ge 15) { throw "[ForceRelease] Job termination timed out. Request: $intent" }
            Start-Sleep -Milliseconds 100
        }
        return $intent
    } finally {
        if ($observer) { $observer.Dispose() }
        if ($game) { $game.Dispose() }
        if ($worker) { $worker.Dispose() }
    }
}
