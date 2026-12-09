. (Join-Path $PSScriptRoot 'PoolBaseline.ps1')

# 每个新建的尝试目录只有一个写方；父进程交接后由已取得 claim 的 worker 独占。
function New-HarnessLaunchStages([string]$RunDirectory, [string]$RunId) {
    $directory = [IO.DirectoryInfo]::new($RunDirectory)
    if (-not $directory.Exists -or $directory.Name -cne $RunId) { throw 'Stage report directory does not match the attempt.' }
    $path = Join-Path $directory.FullName 'LaunchStages.json'
    Assert-PoolRegularPath $path
    if ([IO.File]::Exists($path)) { throw 'Stage report already exists for this attempt.' }
    return @{
        directory=$directory.FullName; path=$path; pending='request'; producer='Launcher'
        errorWritten=$false
        report=[ordered]@{
            version=1; runId=$RunId; gamePid=$null; lastProven=$null
            blockedAt=$null; cause=$null; cleanup=@(); poolReset=$null
        }
    }
}

# 回执写盘失败时仍由原启动、退出和复位流程决定退出码。
function Write-HarnessStageDocument([string]$Path, $Record) {
    try { Write-PoolSyncDocument $Path $Record }
    catch { Write-Warning "Could not persist launch evidence at $Path ($($_.Exception.Message))." }
}

# 调用方负责在实际操作通过后提交；单凭阶段名、进程号或文件存在不推断进度。
function Add-HarnessStageRecord {
    param($Stages, [string]$RunId, [string]$Producer, [string]$Stage,
        [ValidateSet('proven','blocked','cleanup')][string]$Status, [string]$Evidence,
        [string]$Cause, [string]$CaseId, [Nullable[int]]$GamePid, $RunStateSnapshot)
    if ($RunId -cne $Stages.report.runId -or !$Producer -or !$Stage -or !$Status) { throw 'Invalid stage record identity.' }
    if ($null -ne $GamePid -and ($GamePid -le 0 -or $GamePid -ne $Stages.report.gamePid)) { throw 'Stage evidence PID mismatch.' }
    if ($Status -ne 'proven' -and !$Cause) { throw 'Stage failure requires a cause.' }
    if ($Evidence -notmatch '^[^/\\:]+\.json$') { throw 'Expected a run-local JSON evidence file.' }
    if ($null -ne $RunStateSnapshot) {
        # 使用本次轮询已打开并读完的快照，避免原子替换期间再次按路径查询。
        if ($Producer -cne 'Harness' -or $Status -cne 'proven' -or $Evidence -cne 'RunState.json' -or
            $RunStateSnapshot.runId -cne $RunId -or $RunStateSnapshot.state -cne $Stage -or
            [string]$RunStateSnapshot.currentCaseId -cne $CaseId) { throw 'RunState snapshot does not match the stage.' }
    } else {
        $source = Join-Path $Stages.directory $Evidence
        Assert-PoolRegularPath $source
        if (![IO.File]::Exists($source)) { throw "Missing stage evidence: $Evidence" }
    }
    $entry = [ordered]@{ producer=$Producer; stage=$Stage; status=$Status; evidence=$Evidence }
    $entry.observedAtUtc = [DateTime]::UtcNow.ToString('o')
    if ($CaseId) { $entry.caseId=$CaseId }
    if ($null -ne $GamePid) { $entry.gamePid=$GamePid }
    switch ($Status) {
        'proven' {
            if ($null -ne $Stages.report.blockedAt) { return }
            $Stages.report.lastProven=$entry
        }
        'blocked' {
            if ($null -ne $Stages.report.blockedAt) { return }
            $Stages.report.blockedAt=$entry
            $Stages.report.cause=$Cause
        }
        'cleanup' {
            $entry.cause=$Cause
            $Stages.report.cleanup+=@($entry)
        }
    }
    Write-HarnessStageDocument $Stages.path $Stages.report
}

# 业务生产者可以把同一尝试内的具名 JSON 回执交给共用汇总器，无需启动游戏。
function Import-HarnessStageRecord($Stages, [string]$Evidence, [string]$ExpectedCaseId) {
    if ($Evidence -notmatch '^[^/\\:]+\.json$') { throw 'Expected a run-local JSON evidence file.' }
    $source = Join-Path $Stages.directory $Evidence
    Assert-PoolRegularPath $source
    $record = Read-HarnessResultObject $source
    $processId = if ($record.PSObject.Properties['gamePid']) { $record.gamePid }
    if ($ExpectedCaseId -and ($record.caseId -cne $ExpectedCaseId -or $null -eq $processId)) {
        throw 'Case receipt requires matching case and game identities.'
    }
    $reason = if ($record.PSObject.Properties['cause']) { $record.cause }
    Add-HarnessStageRecord $Stages $record.runId $record.producer $record.stage $record.status $Evidence -Cause $reason -GamePid $processId -CaseId $ExpectedCaseId
}

function Set-HarnessCompletionStages($Stages, $Completion) {
    $id = $Completion.Result.runId
    if ($id -cne $Stages.report.runId) { throw 'Completion run identity mismatch.' }
    if ($Stages.report.blockedAt) { return }
    $blocker = $Completion.Blocker
    if (!$blocker) {
        Add-HarnessStageRecord $Stages $id 'Launcher' 'completionValidated' proven 'RunComplete.json'
        return
    }
    if ($blocker.caseId -and $blocker.stage -cin @('ARRANGE','ACT','ASSERT','CLEANUP')) {
        # 游戏结果能证明该用例进入失败阶段，即使轮询错过了它，或已看到之后的用例。
        Add-HarnessStageRecord $Stages $id 'Harness' "$($blocker.stage).entered" proven 'Result.json' -CaseId $blocker.caseId
    }
    foreach ($receipt in $blocker.receipts) {
        try { Import-HarnessStageRecord $Stages $receipt $blocker.caseId }
        catch { Write-Warning "Case stage evidence rejected: $($_.Exception.Message)" }
    }
    Add-HarnessStageRecord $Stages $id 'Harness' $blocker.stage blocked 'Result.json' $blocker.cause $blocker.caseId
}

# 旧轮或身份缺失时保留原目录供复核，不能把同名文件当成本轮进度。
function Read-HarnessLaunchSnapshot([string]$RunDirectory, [int]$RequesterPid, [int]$GamePid) {
    if (!$RunDirectory) { return $null }
    try {
        $path = Join-Path $RunDirectory 'LaunchStages.json'
        Assert-PoolRegularPath $path
        if (![IO.File]::Exists($path)) { return $null }
        $snapshot = Read-HarnessResultObject $path
        $id = [IO.DirectoryInfo]::new($RunDirectory).Name
        if ($snapshot.version -ne 1 -or $snapshot.runId -cne $id) { return $null }
        if ($RequesterPid) {
            $owner = Read-HarnessResultObject (Join-Path $RunDirectory 'PoolRequester.json')
            if ($owner.runId -cne $id -or $owner.pid -ne $RequesterPid) { return $null }
        }
        if ($GamePid -and $snapshot.gamePid -ne $GamePid) { return $null }
        return $snapshot
    } catch { return $null }
}

function Get-HarnessPlanAttempt($Result, $Response, [string]$RunId) {
    $declared = $Result.PSObject.Properties['attemptId']
    $returned = if ($Response) { $Response.PSObject.Properties['attemptId'] }
    if (!$declared -and !$returned) { return $null }
    if (!$declared -or !$returned -or $declared.Value -cnotmatch '^[a-f0-9]{32}$' -or
        $declared.Value -cne $returned.Value -or $Response.runId -cne $RunId -or $Result.runId -cne $RunId) {
        throw 'Controller and result attempt identities do not match.'
    }
    return $declared.Value
}

# 只检查启动器保留的游戏进程实例。复用的 PID、超时处置及日志中的异常文字均不构成崩溃证据。
function Get-HarnessGameExitAttribution {
    param([string]$RunDirectory,[string]$RunId,$Process,[int]$ExpectedProcessId,[long]$ExpectedStartTicks,
        [string]$OriginalType,[switch]$StopRequested)
    if ($StopRequested -or $OriginalType -cnotin @('PROCESS_EXITED','OFFLINE_PROCESS_EXITED','POST_COMPLETION_PROCESS_EXITED','WARM_PROCESS_EXITED')) { return }
    try {
        if (-not $RunId -or [IO.DirectoryInfo]::new($RunDirectory).Name -cne $RunId -or
            $ExpectedProcessId -lt 1 -or $ExpectedStartTicks -lt 1 -or $null -eq $Process -or
            $Process.Id -ne $ExpectedProcessId -or $Process.HasExited -isnot [bool] -or -not $Process.HasExited) { return }
        $start = $Process.StartTime.ToUniversalTime()
        if ($start.Ticks -ne $ExpectedStartTicks) { return }
        $code = $Process.ExitCode
        if (($code -isnot [int] -and $code -isnot [long]) -or $code -ge 0 -or $code -lt [int]::MinValue) { return }
        $hex = '0x' + ([int]$code).ToString('X8')
        $source = 'WindowsProcessExitCode'
        $reason = switch ($hex) {
            '0xC0000017' { 'STATUS_NO_MEMORY' }
            '0xC000012D' { 'STATUS_COMMITMENT_LIMIT' }
            '0x8007000E' { 'E_OUTOFMEMORY' }
            '0xE0434352' {
                # 通用 CLR 退出码还需同一进程在未处理且正在终止时写下的类型化回执。
                $file = Join-Path $RunDirectory 'GameTermination.json'
                Assert-PoolRegularPath $file
                if (-not [IO.File]::Exists($file)) { return }
                $exitTime = $Process.ExitTime.ToUniversalTime()
                $receiptTime = [IO.File]::GetLastWriteTimeUtc($file)
                if ($receiptTime -lt $start -or $receiptTime -gt $exitTime) { return }
                $proof = Read-HarnessResultObject $file
                if ([IO.File]::GetLastWriteTimeUtc($file) -ne $receiptTime) { return }
                if (($proof.version -isnot [int] -and $proof.version -isnot [long]) -or $proof.version -ne 1 -or
                    $proof.runId -isnot [string] -or $proof.runId -cne $RunId -or
                    ($proof.gamePid -isnot [int] -and $proof.gamePid -isnot [long]) -or $proof.gamePid -ne $ExpectedProcessId -or
                    $proof.source -isnot [string] -or $proof.source -cne 'AppDomain.UnhandledException' -or
                    $proof.isTerminating -isnot [bool] -or -not $proof.isTerminating -or
                    $proof.exceptionType -isnot [string] -or $proof.exceptionType -cne 'System.OutOfMemoryException') { return }
                $stamp = $proof.processStartTimeUtc
                if ($stamp -is [string]) {
                    $stamp = [datetime]::ParseExact($stamp,'o',[Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::RoundtripKind)
                }
                if ($stamp -isnot [datetime] -or $stamp.Kind -ne [DateTimeKind]::Utc -or $stamp.Ticks -ne $ExpectedStartTicks) { return }
                $source = 'GameTermination.json'
                'System.OutOfMemoryException'
            }
            default { return }
        }
        $attribution = [ordered]@{
            classification='GAME_OUT_OF_MEMORY'; source=$source; reason=$reason; runId=$RunId
            gamePid=$ExpectedProcessId; processStartTimeUtc=$start.ToString('o'); exitCode=$code; exitCodeHex=$hex
        }
        if ($source -ceq 'GameTermination.json') {
            $attribution.receiptLastWriteUtc = $receiptTime.ToString('o')
            $attribution.processExitTimeUtc = $exitTime.ToString('o')
        }
        return [pscustomobject]$attribution
    } catch {
        # 读取失败或回执损坏时保留原始退出原因。
        return
    }
}

function Write-HarnessLaunchFailure($Stages, [string]$Type, [string]$Message,
    [string]$LastHarnessState, [string]$CurrentCaseId, [switch]$Cleanup, $GameExit) {
    $name = 'LauncherError.json'
    $first = !$Stages.errorWritten
    $stage = if ($Cleanup) { 'processCleanup' } else { $Stages.pending }
    $entry = [ordered]@{ producer=$Stages.producer; stage=$stage; status='blocked'; evidence=$name }
    if ($CurrentCaseId) { $entry.caseId=$CurrentCaseId }
    if ($GameExit -and ($GameExit.runId -cne $Stages.report.runId -or $GameExit.gamePid -ne $Stages.report.gamePid)) {
        $GameExit = $null
    }
    if ($GameExit) {
        $Stages.report['gameExit'] = $GameExit
        Write-HarnessStageDocument $Stages.path $Stages.report
    }
    if ($first) {
        $failure = [ordered]@{
            protocolVersion=1; runId=$Stages.report.runId; type=$Type; message=$Message
            lastHarnessState=$LastHarnessState; currentCaseId=$CurrentCaseId; createdAtUtc=[DateTime]::UtcNow.ToString('o')
            lastProven=$Stages.report.lastProven; blockedAt=$entry; cause=$Message; stageReport='LaunchStages.json'
        }
        if ($Stages.report.blockedAt) {
            $failure.blockedAt=$Stages.report.blockedAt
            $failure.cause=$Stages.report.cause
        }
        if ($GameExit) {
            $failure['gameExit'] = $GameExit
            if (-not $Stages.report.blockedAt -and -not $Cleanup) {
                $failure.originalType = $Type
                $failure.type = $GameExit.classification
            }
        }
        Write-HarnessStageDocument (Join-Path $Stages.directory $name) $failure
        if (![IO.File]::Exists((Join-Path $Stages.directory $name))) { return }
        $Stages.errorWritten=$true
    }
    if (!$Stages.report.blockedAt) {
        Add-HarnessStageRecord $Stages $Stages.report.runId $Stages.producer $stage blocked $name $Message $CurrentCaseId
    }
    if ($Cleanup -and [IO.File]::Exists($Stages.path)) {
        Add-HarnessStageRecord $Stages $Stages.report.runId $Stages.producer $stage cleanup 'LaunchStages.json' $Message $CurrentCaseId
    }
}
