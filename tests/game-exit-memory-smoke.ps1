[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $repo 'launcher/lib/PoolLaunchInputs.ps1')
$fixture = Join-Path (Get-HarnessRunsRoot) ('pool-fixtures/' + [guid]::NewGuid().ToString('D'))
$null = New-Item -ItemType Directory -Path $fixture
$results = [Collections.Generic.List[object]]::new()

function Check([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Test-ExitCase([string]$Name, [scriptblock]$Action) {
    $dir = (New-Item -ItemType Directory -Path (Join-Path $fixture $Name)).FullName
    # 所有进程身份、退出码、回执均为夹具数据。每例单建目录并保留输出。
    $start = [datetime]::UtcNow.AddMinutes(-1)
    $proc = [pscustomobject]@{Id=3210; StartTime=$start; ExitTime=[datetime]::UtcNow.AddMinutes(1)
        HasExited=$true; ExitCode=[int]0xE0434352}
    $request = @{RunDirectory=$dir; RunId=$Name; ExpectedProcessId=$proc.Id; ExpectedStartTicks=$start.Ticks
        Process=$proc; OriginalType='PROCESS_EXITED'}
    $proof = @{version=1; runId=$Name; gamePid=$proc.Id; processStartTimeUtc=$start.ToString('o')
        source='AppDomain.UnhandledException'; isTerminating=$true; exceptionType='System.OutOfMemoryException'}
    $proofPath = Join-Path $dir 'GameTermination.json'
    try {
        & $Action
        $results.Add([ordered]@{name=$Name; passed=$true})
    } catch {
        $results.Add([ordered]@{name=$Name; passed=$false; error=$_.Exception.Message; line=$_.InvocationInfo.ScriptLineNumber})
    }
}

foreach ($case in @(
    @{name='native-no-memory'; code=[int]0xC0000017; reason='STATUS_NO_MEMORY'; context='PROCESS_EXITED'; type='PROCESS_EXITED'}
    @{name='native-commitment-limit'; code=[int]0xC000012D; reason='STATUS_COMMITMENT_LIMIT'; context='OFFLINE_PROCESS_EXITED'; type='OFFLINE_STARTUP_FAILED'}
    @{name='native-out-of-memory'; code=[int]0x8007000E; reason='E_OUTOFMEMORY'; context='POST_COMPLETION_PROCESS_EXITED'; type='RESULT_MISSING'}
    @{name='unhandled-managed-memory'; code=[int]0xE0434352; reason='System.OutOfMemoryException'; context='WARM_PROCESS_EXITED'; type='POOL_LAUNCH_FAILED'}
)) {
    Test-ExitCase $case.name {
        $proc.ExitCode = $case.code
        $request.OriginalType = $case.context
        $source = 'WindowsProcessExitCode'
        if ($case.reason -ceq 'System.OutOfMemoryException') {
            Write-PoolSyncDocument $proofPath $proof
            $source = 'GameTermination.json'
        }
        $found = Get-HarnessGameExitAttribution @request
        Check ($null -ne $found -and $found.classification -ceq 'GAME_OUT_OF_MEMORY' -and
            $found.source -ceq $source -and $found.reason -ceq $case.reason) 'Expected confirmed OOM source and reason.'
        Check ($found.runId -ceq $Name -and $found.gamePid -eq $proc.Id -and
            ([datetime]$found.processStartTimeUtc).ToUniversalTime().Ticks -eq $start.Ticks -and
            $found.exitCode -eq $case.code -and $found.exitCodeHex -ceq ('0x' + $case.code.ToString('X8'))) 'Process evidence mismatch.'
        if ($source -ceq 'GameTermination.json') {
            $observedWrite = ([datetime]$found.receiptLastWriteUtc).ToUniversalTime().Ticks
            $observedExit = ([datetime]$found.processExitTimeUtc).ToUniversalTime().Ticks
            Check ($observedWrite -eq [IO.File]::GetLastWriteTimeUtc($proofPath).Ticks -and
                $observedExit -eq $proc.ExitTime.Ticks -and $observedWrite -ge $start.Ticks -and
                $observedWrite -le $observedExit) 'Managed exception receipt time does not agree with the process lifetime.'
        }
        $stages = New-HarnessLaunchStages $dir $Name
        $stages.report.gamePid = $proc.Id
        $message = "Fixture game exited with code $($proc.ExitCode)."
        Write-HarnessLaunchFailure $stages $case.type $message 'GAME_READY' -GameExit $found
        $errorRecord = Read-HarnessResultObject (Join-Path $dir 'LauncherError.json')
        $snapshot = Read-HarnessLaunchSnapshot $dir 0 $proc.Id
        Check ($errorRecord.type -ceq 'GAME_OUT_OF_MEMORY' -and $errorRecord.originalType -ceq $case.type -and
            $errorRecord.message -ceq $message -and $errorRecord.cause -ceq $message -and
            $errorRecord.gameExit.source -ceq $source -and $snapshot.gameExit.reason -ceq $case.reason) 'Persisted failure lost the source or original reason.'
    }
}

# 其他证据保持正确，每次只改变一个字段，排除 PID 重用、轮次混淆和普通受控异常。
foreach ($case in @(
    @{name='managed-proof-before-process'; mutate={
        [IO.File]::SetLastWriteTimeUtc($proofPath,$proc.StartTime.AddMinutes(-1))
    }}
    @{name='managed-proof-after-process'; mutate={
        [IO.File]::SetLastWriteTimeUtc($proofPath,$proc.ExitTime.AddMinutes(1))
    }}
)) {
    Test-ExitCase $case.name {
        Write-PoolSyncDocument $proofPath $proof
        & $case.mutate
        Check ($null -eq (Get-HarnessGameExitAttribution @request)) 'Out-of-lifetime receipt was accepted.'
    }
}

foreach ($case in @(
    @{name='managed-handled'; key='isTerminating'; value=$false}
    @{name='managed-nonboolean'; key='isTerminating'; value='true'}
    @{name='managed-wrong-pid'; key='gamePid'; value=3211}
    @{name='managed-wrong-run'; key='runId'; value='different-run'}
    @{name='managed-wrong-stamp'; key='processStartTimeUtc'; value='2000-01-01T00:00:00.0000000Z'}
    @{name='managed-other-exception'; key='exceptionType'; value='System.InvalidOperationException'}
    @{name='managed-other-producer'; key='source'; value='FirstChanceException'}
    @{name='managed-wrong-version'; key='version'; value=2}
)) {
    Test-ExitCase $case.name {
        $proof[$case.key] = $case.value
        Write-PoolSyncDocument $proofPath $proof
        Check ($null -eq (Get-HarnessGameExitAttribution @request)) 'Unverified managed evidence was attributed to OOM.'
    }
}

foreach ($case in @(
    @{name='normal-zero-exit'; mutate={ $proc.ExitCode=0 }}
    @{name='ordinary-native-crash'; mutate={ $proc.ExitCode=[int]0xC0000005 }}
    @{name='ordinary-exit-one'; mutate={ $proc.ExitCode=1 }}
    @{name='native-wrong-process'; mutate={ $request.ExpectedProcessId++ }}
    @{name='native-reused-pid'; mutate={ $request.ExpectedStartTicks++ }}
    @{name='different-run-directory'; mutate={
        $request.RunDirectory=(New-Item -ItemType Directory -Path (Join-Path $dir 'other-run')).FullName
    }}
    @{name='live-game'; mutate={ $proc.HasExited=$false }}
    @{name='requested-stop'; mutate={ $request.StopRequested=$true }}
    @{name='startup-timeout'; mutate={ $request.OriginalType='STARTUP_TIMEOUT' }}
    @{name='run-timeout'; mutate={ $request.OriginalType='RUN_TIMEOUT' }}
    @{name='boot-error'; mutate={ $request.OriginalType='BOOT_ERROR' }}
)) {
    Test-ExitCase $case.name {
        Write-PoolSyncDocument $proofPath $proof
        $proc.ExitCode=[int]0xC0000017
        & $case.mutate
        Check ($null -eq (Get-HarnessGameExitAttribution @request)) 'Unrelated or unconfirmed exit was attributed to OOM.'
    }
}

Test-ExitCase 'log-only-managed-crash' {
    [IO.File]::WriteAllText((Join-Path $dir 'Player.log'),'Caught System.OutOfMemoryException; loading continued.')
    Check ($null -eq (Get-HarnessGameExitAttribution @request)) 'Player.log was treated as a termination record.'
    $stages = New-HarnessLaunchStages $dir $Name
    $stages.report.gamePid = $proc.Id
    Write-HarnessLaunchFailure $stages 'PROCESS_EXITED' 'Unclassified CLR exit.'
    $record = Read-HarnessResultObject (Join-Path $dir 'LauncherError.json')
    Check ($record.type -ceq 'PROCESS_EXITED' -and -not $record.PSObject.Properties['gameExit']) 'Original failure was overwritten.'
}

Test-ExitCase 'unreadable-managed-proof' {
    [IO.File]::WriteAllText($proofPath,'{')
    Check ($null -eq (Get-HarnessGameExitAttribution @request)) 'Unreadable receipt was attributed to OOM.'
}

Test-ExitCase 'preserve-first-error' {
    $proc.ExitCode=[int]0xC000012D
    $stages = New-HarnessLaunchStages $dir $Name
    $stages.report.gamePid = $proc.Id
    Write-HarnessLaunchFailure $stages 'BOOT_ERROR' 'Original failure.'
    $firstFile = Join-Path $dir 'LauncherError.json'
    $before = (Get-FileHash -LiteralPath $firstFile).Hash
    $found = Get-HarnessGameExitAttribution @request
    Write-HarnessLaunchFailure $stages 'PROCESS_EXITED' 'Later failure.' -GameExit $found
    $snapshot = Read-HarnessLaunchSnapshot $dir 0 $proc.Id
    Check ((Get-FileHash -LiteralPath $firstFile).Hash -ceq $before -and
        $snapshot.gameExit.reason -ceq 'STATUS_COMMITMENT_LIMIT') 'Earlier failure changed or secondary evidence disappeared.'
}

Test-ExitCase 'successful-ready-and-completion' {
    $proc.HasExited=$false
    $state = @{runId=$Name; state='GAME_READY'; currentCaseId='Fixture.Load'}
    Write-PoolSyncDocument (Join-Path $dir 'RunState.json') $state
    $stages = New-HarnessLaunchStages $dir $Name
    $stages.report.gamePid = $proc.Id
    $observed = Read-HarnessResultObject (Join-Path $dir 'RunState.json')
    Add-HarnessStageRecord $stages $observed.runId 'Harness' $observed.state proven 'RunState.json' -CaseId $observed.currentCaseId
    $snapshot = Read-HarnessLaunchSnapshot $dir 0 $proc.Id
    Check ($snapshot.lastProven.stage -ceq 'GAME_READY' -and $null -eq (Get-HarnessGameExitAttribution @request)) 'Running ready game did not preserve its successful loading receipt.'
    Write-PoolSyncDocument (Join-Path $dir 'Result.json') @{protocolVersion=1; runId=$Name; aborted=$false
        summary=@{total=1; pass=1; fail=0; error=0; skip=0; unsupported=0}; cases=@(@{caseId='Fixture.Load'; status='PASS'})}
    Write-PoolSyncDocument (Join-Path $dir 'RunComplete.json') @{protocolVersion=1; runId=$Name; completed=$true; resultFile='Result.json'}
    $complete = Read-HarnessCompletion $dir $Name @('Fixture.Load')
    Set-HarnessCompletionStages $stages $complete
    $proc.HasExited=$true
    $proc.ExitCode=0
    $snapshot = Read-HarnessLaunchSnapshot $dir 0 $proc.Id
    Check ($complete.ExitCode -eq 0 -and $snapshot.lastProven.stage -ceq 'completionValidated' -and
        -not $snapshot.PSObject.Properties['gameExit'] -and -not [IO.File]::Exists((Join-Path $dir 'LauncherError.json')) -and
        $null -eq (Get-HarnessGameExitAttribution @request)) 'A successful fixture completion was recorded as an error.'
}

$failed = @($results | Where-Object { -not $_.passed })
$report = Join-Path $fixture 'game-exit-memory-results.json'
Write-PoolSyncDocument $report ([ordered]@{simulated=$true; total=$results.Count; failed=$failed.Count; cases=$results.ToArray()})
Write-Output "$($results.Count - $failed.Count)/$($results.Count) passed: $report"
if ($failed.Count) { throw ($failed | ConvertTo-Json -Depth 4) }
