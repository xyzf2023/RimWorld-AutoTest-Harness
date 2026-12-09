#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ReaderEvidence,
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('xml-' + [guid]::NewGuid().ToString('N')))).FullName
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$readerPath = (Resolve-Path -LiteralPath $ReaderEvidence).Path
$reader = Get-Content -Raw -Encoding UTF8 -LiteralPath $readerPath | ConvertFrom-Json -AsHashtable
if ($reader.source -cne 'production-reader-injected-slot-transitions' -or $reader.gameStarted -ne $false) {
    throw 'Expected production Pawn job reader evidence.'
}

# 先验证整份计划。离线管道只回放 reader 的结果并核对游标，不代替 Controller 解析、断言或判定错误。
$cases = [Collections.Generic.List[object]]::new()
function Add-Case([string]$Name, [string]$Sample, [string]$Assertion, [string]$Expected = 'PASS', [string]$Corruption = '', [string]$FirstSample = '') {
    $cases.Add([pscustomobject]@{name=$Name; sample=$Sample; firstSample=$FirstSample; assertions=$Assertion; expected=$Expected; corruption=$Corruption})
}
$choose = '<AssertPawnJobEvent interval="$w" kind="started" jobDef="DoBill" target="A" thingId="Bench_40" result="chosen"/>'
$finished = '<AssertPawnJobEvent interval="$w" kind="ended" jobId="$chosen.jobId" jobDef="DoBill" outcome="succeeded" condition="Succeeded" target="A" thingId="Bench_40" result="finished"/>'
$success = '<AssertPawnJobEvent interval="$w" kind="ended" jobId="11" jobDef="DoBill" outcome="succeeded" target="A" thingId="Bench_40" result="match"/>'
$billMatch = '<AssertEquals actual="$finished.event.job.billId" expected="Bill_CookMealSimple_41"/>'
$secondJob = $choose.Replace('kind="started"', 'kind="started" sequence="3"') + $finished
Add-Case success completed ($choose + $finished + '<AssertEquals actual="$finished.event.job.billId" expected="null"/>')
Add-Case commonTargetSequence commonTarget ($secondJob + $billMatch)
Add-Case wrongBillOnSameGiver commonTarget ($secondJob + $billMatch.Replace('Bill_CookMealSimple_41','Bill_CookMealSimple_40')) AssertionFailed
Add-Case legacyJobWithoutBillId completed ($choose + $finished) PASS omitBillId
Add-Case malformedBillId commonTarget '' SemanticVerificationFailed malformedBillId
Add-Case commonTargetAmbiguous commonTarget $choose AssertionFailed
Add-Case resumedSecondStartedSuccess resume ($choose.Replace('kind="started"', 'kind="started" sequence="3"') + $finished.Replace('Bench_40', 'Bench_41'))
Add-Case resumedFirstCannotClaimLaterSuccess resume ($choose.Replace('kind="started"', 'kind="started" sequence="1"') + $finished.Replace('Bench_40', 'Bench_41')) AssertionFailed
Add-Case resumedSecondCannotClaimEarlierInterrupt resume ($choose.Replace('kind="started"', 'kind="started" sequence="3"') + $finished.Replace('succeeded', 'interrupted').Replace('Succeeded', 'InterruptOptional')) AssertionFailed
$continued = '<AssertPawnJobEvent interval="$w" kind="ended" jobId="$priorJob.jobId" jobDef="DoBill" outcome="succeeded" target="A" thingId="Bench_40" result="match"/>'
Add-Case differentSubscription -Sample sameGame -Assertion $continued -FirstSample priorGame -Expected TestPlanStepError
Add-Case baselineBoundEnd -Sample sameGame -Assertion ($continued.Replace('$priorJob.jobId','$start.baseline.job.jobId'))
Add-Case sameSubscriptionAcrossReads incremental ($choose + $finished.Replace('interval="$w"','interval="$tail"'))
Add-Case loadedGameReference -Sample newGame -Assertion $continued -FirstSample priorGame -Expected TestPlanStepError
Add-Case sameTickInterrupt completed '<AssertPawnJobEvent interval="$w" kind="ended" jobId="10" jobDef="DoBill" outcome="interrupted" condition="InterruptForced" target="A" thingId="Bench_41" result="match"/>'
Add-Case cell completed '<AssertPawnJobEvent interval="$w" kind="ended" jobId="11" jobDef="DoBill" outcome="succeeded" target="B" mapId="Map_1" x="0" z="7" result="match"/>'
Add-Case wrongThing completed ($success.Replace('Bench_40', 'Bench_41')) AssertionFailed
Add-Case wrongInstance completed ($success.Replace('jobId="11"', 'jobId="10"').Replace('Bench_40','Bench_41')) AssertionFailed
Add-Case ambiguousStart completed '<AssertPawnJobEvent interval="$w" kind="started" jobDef="DoBill" result="match"/>' AssertionFailed
Add-Case replaced replaced '<AssertPawnJobEvent interval="$w" kind="ended" jobId="10" jobDef="DoBill" outcome="replaced" result="match"/>'
Add-Case unknownEnd replaced '<AssertPawnJobEvent interval="$w" kind="ended" jobId="11" jobDef="DoBill" outcome="unknown" result="match"/>'
Add-Case unknownIsNotSuccess replaced $success AssertionFailed
Add-Case retargeted resume '<AssertPawnJobEvent interval="$w" kind="ended" jobId="25" jobDef="DoBill" outcome="succeeded" target="A" thingId="Bench_41" result="match"/>'
Add-Case startTargetCannotProveEnd resume '<AssertPawnJobEvent interval="$w" kind="ended" jobId="25" jobDef="DoBill" outcome="succeeded" target="A" thingId="Bench_40" result="match"/>' AssertionFailed
Add-Case reusedReferenceWithNewId resume '<AssertPawnJobEvent interval="$w" kind="ended" jobId="26" jobDef="DoBill" outcome="succeeded" result="match"/>' AssertionFailed
Add-Case elapsedWithoutEvent idle $success AssertionFailed
Add-Case absentStart idle '<AssertPawnJobEvent interval="$w" kind="started" jobId="90" jobDef="DoBill" result="match"/>' AssertionFailed
Add-Case rejectedQueueCandidate idle '<AssertPawnJobEvent interval="$w" kind="ended" jobId="90" jobDef="DoBill" outcome="succeeded" result="match"/>' AssertionFailed
Add-Case invalidAfterAssignment invalidAfterStart '<AssertPawnJobEvent interval="$w" kind="ended" jobId="90" jobDef="DoBill" outcome="failed" condition="QueuedNoLongerValid" target="A" thingId="Bench_40" result="match"/>'
Add-Case invalidAssignmentIsNotSuccess invalidAfterStart '<AssertPawnJobEvent interval="$w" kind="ended" jobId="90" jobDef="DoBill" outcome="succeeded" result="match"/>' AssertionFailed
Add-Case missedHook missed '' SemanticVerificationFailed
Add-Case overrun overrun '' SemanticVerificationFailed
Add-Case otherPawn completed '' SemanticVerificationFailed otherPawn
Add-Case otherGame completed '' SemanticVerificationFailed otherGame
Add-Case mislabeledSuccess completed '' SemanticVerificationFailed mislabeledSuccess
Add-Case droppedEvent completed '' SemanticVerificationFailed droppedEvent
Add-Case wrongSequence completed '' SemanticVerificationFailed wrongSequence
Add-Case wrongEndpoint completed '' SemanticVerificationFailed wrongEndpoint
Add-Case swappedPawnAndGame completed '' SemanticVerificationFailed swappedScope
Add-Case unknownTarget completed '' SemanticVerificationFailed unknownTarget
Add-Case mixedTargetKinds completed '' SemanticVerificationFailed mixedTargetKinds
Add-Case conditionMismatch completed '' SemanticVerificationFailed conditionMismatch
Add-Case orphanReplacement completed '' SemanticVerificationFailed orphanReplacement
$fragments = foreach ($case in $cases) {
    $end = if ($case.expected -ceq 'PASS') { '<Cleanup><EndPawnJobs cursor="$w.cursor" result="end"/></Cleanup>' } else { '' }
    $tail = ''
    if ($case.sample -ceq 'incremental') {
        $end = ''
        $tail = '<EndPawnJobs cursor="$w.cursor" result="tail"/>'
    }
    $assert = if ($case.assertions) { '<Assert>' + $case.assertions + '</Assert>' } else { '' }
    $before = if ($case.firstSample) {
        '<BeginPawnJobs pawnId="Pawn_1" mapId="Map_1" result="priorBegin"/><ReadPawnJobs cursor="$priorBegin.cursor" result="priorRead"/><AssertPawnJobEvent interval="$priorRead" kind="started" jobDef="DoBill" target="A" thingId="Bench_40" result="priorJob"/><EndPawnJobs cursor="$priorRead.cursor" result="priorEnd"/>'
    } else { '' }
    '<TestCase id="Jobs.{0}"><Arrange>{3}<BeginPawnJobs pawnId="Pawn_1" mapId="Map_1" result="start"/></Arrange><Act><ReadPawnJobs cursor="$start.cursor" result="w"/>{4}</Act>{1}{2}</TestCase>' -f $case.name,$assert,$end,$before,$tail
}
$plan = Join-Path $dir 'plan.xml'
[IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false">{0}</TestPlan>' -f ($fragments -join [Environment]::NewLine)))
if ($entry.Invoke($null,(,[string[]]@('test-plan-validate','--file',$plan))) -ne 0) { throw 'Invalid offline test plan.' }
$invalidSteps = [ordered]@{
    missingInstance='<AssertPawnJobEvent interval="$w" kind="ended" jobDef="DoBill" outcome="succeeded"/>'
    missingOutcome='<AssertPawnJobEvent interval="$w" kind="ended" jobDef="DoBill" jobId="11"/>'
    thingAndCell='<AssertPawnJobEvent interval="$w" kind="started" jobDef="DoBill" target="A" thingId="Bench_40" mapId="Map_1" x="0" z="7"/>'
    startWithOutcome='<AssertPawnJobEvent interval="$w" kind="started" jobDef="DoBill" outcome="succeeded"/>'
    literalCursor='<ReadPawnJobs cursor="guessed" result="w"/>'
}
foreach ($invalid in $invalidSteps.GetEnumerator()) {
    $invalidPath = Join-Path $dir ('invalid-' + $invalid.Key + '.xml')
    [IO.File]::WriteAllText($invalidPath, ('<TestPlan version="1"><TestCase id="Bad"><Act>{0}</Act></TestCase></TestPlan>' -f $invalid.Value))
    if ($entry.Invoke($null,(,[string[]]@('test-plan-validate','--file',$invalidPath))) -eq 0) {
        throw "Unexpectedly accepted invalid XML: $($invalid.Key)"
    }
}
$prefix = Join-Path $dir 'fixture'
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$server = Start-ThreadJob -ArgumentList $helper,$prefix,$readerPath,$cases -ScriptBlock {
    param($helper,$prefix,$path,$cases)
    $ErrorActionPreference = 'Stop'
    . $helper
    $captures = (Get-Content -LiteralPath $path -Encoding UTF8 -Raw | ConvertFrom-Json -AsHashtable).intervals
    $tools = @('rimautotest/begin_pawn_jobs','rimautotest/read_pawn_jobs','rimautotest/end_pawn_jobs',
        'harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info')
    $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; mapCount=1; currentMapId='Map_1'}
    Initialize-AgentFixture $prefix
    $index = 0
    $subscriptions = @(foreach ($case in $cases) {
        if ($case.firstSample) { [pscustomobject]@{sample=$case.firstSample; corruption=''} }
        $case
    })
    while ($pipe = Wait-AgentFixtureConnection) {
        try {
            $req = Read-AgentFixtureRequest $pipe
            if (!$req) { continue }
            if ($req.command -ceq 'tools.list') { Send-AgentFixtureResult $pipe $req.requestId $tools; continue }
            $a = $req.call.arguments
            switch ($req.call.name) {
                'harness/get_status' { $reply = @{success=$true;state=$state} }
                'harness/list_logs' { $reply = @{success=$true;count=0;logs=@()} }
                'harness/list_operations' { $reply = @{success=$true;count=0;operations=@()} }
                'rimworld/get_game_info' { $reply = @{success=$true;state=$state;ticksGame=100} }
                'rimautotest/begin_pawn_jobs' {
                    $case = $subscriptions[$index++]
                    $sample = $captures[$case.sample]
                    if ($a.pawnId -cne 'Pawn_1' -or $a.mapId -cne 'Map_1') { throw 'Incorrect Pawn or map selector.' }
                    $reply = $sample.begin
                }
                { $_ -in 'rimautotest/read_pawn_jobs','rimautotest/end_pawn_jobs' } {
                    $isRead = $req.call.name -ceq 'rimautotest/read_pawn_jobs'
                    $part = if ($isRead) { 'read' } else { 'end' }
                    $reply = $sample[$part] | ConvertTo-Json -Depth 20 -Compress | ConvertFrom-Json -AsHashtable
                    foreach ($key in 'epoch','sequence','ticksGame') {
                        if ($a.cursor.$key -cne $reply.after.$key) { throw "Wrong $key in $part request." }
                    }
                    if ($isRead) {
                        switch ($case.corruption) {
                            'omitBillId' { foreach ($eventRow in $reply.events) { $eventRow.job.Remove('billId') } }
                            'malformedBillId' { $reply.events[0].job.billId=17 }
                            'otherPawn' { $reply.events[0].pawnId='Pawn_2' }
                            'otherGame' { $reply.endpoint.gameId='another-game' }
                            'mislabeledSuccess' { $reply.events[1].outcome='succeeded' }
                            'droppedEvent' { $reply.events=@($reply.events[1..3]) }
                            'wrongSequence' { $reply.events[1].sequence=4 }
                            'wrongEndpoint' { $reply.endpoint.job=$reply.events[0].job }
                            'swappedScope' {
                                $reply.baseline.pawnId=$reply.endpoint.pawnId='Pawn_2'
                                $reply.baseline.gameId=$reply.endpoint.gameId='another-game'
                                foreach ($row in $reply.events) { $row.pawnId='Pawn_2' }
                            }
                            'unknownTarget' { $reply.events[0].job.targetA.kind='unknown'; $reply.events[0].job.targetA.thingId=$null }
                            'mixedTargetKinds' { $reply.events[0].job.targetC.thingId='Bench_40' }
                            'conditionMismatch' { $reply.events[1].outcome='failed' }
                            'orphanReplacement' { $reply.events[3].outcome='replaced'; $reply.events[3].condition=$null }
                        }
                    }
                }
                default { throw "Unexpected tool: $($req.call.name)" }
            }
            Send-AgentFixtureResult $pipe $req.requestId $reply
        } finally { $pipe.Dispose() }
    }
}
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (!(Test-Path -LiteralPath ($prefix + '.ready'))) {
        if ($server.State -in 'Completed','Failed' -or [DateTime]::UtcNow -gt $deadline) { throw 'Fixture startup failed.' }
        Start-Sleep -Milliseconds 50
    }
    $argv = [string[]]@('--run-dir',$dir,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan)
    $code = $entry.Invoke($null,(,$argv))
    if ($code -ne 2) { throw "Expected mixed results including intentional evidence errors. Exit $code." }
    $planResult = Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $dir 'TestPlanResult.json') | ConvertFrom-Json
    if ($planResult.cases.Count -ne $cases.Count) { throw 'Missing cases.' }
    $checks = for ($i = 0; $i -lt $cases.Count; $i++) {
        $want = $cases[$i]
        $case = $planResult.cases[$i]
        $bad = @($case.phases.act + $case.phases.assert | Where-Object status -in 'FAIL','ERROR')
        $matched = switch ($want.expected) {
            'PASS' { $case.status -ceq 'PASS' -and ($want.sample -ceq 'incremental' -or $case.phases.cleanup[0].resultSummary.count -eq 0) }
            'AssertionFailed' { $case.status -ceq 'FAIL' -and $bad.Count -eq 1 -and $bad[0].errorKind -ceq 'AssertionFailed' }
            'TestPlanStepError' { $case.status -ceq 'ERROR' -and $case.phases.assert[0].errorKind -ceq 'TestPlanStepError' }
            'SemanticVerificationFailed' { $case.status -ceq 'ERROR' -and $case.phases.act[0].errorKind -ceq 'SemanticVerificationFailed' }
        }
        if ($want.name -in 'overrun','missedHook') {
            $s = $case.phases.act[0].resultSummary
            $matched = $matched -and $s.complete -eq $false -and $null -eq $s.count -and $s.issue
        }
        [ordered]@{name=$want.name; expected=$want.expected; status=$case.status; matched=[bool]($matched -and $case.id -ceq ('Jobs.' + $want.name))}
    }
    $failed = @($checks | Where-Object { !$_.matched })
    $report = [ordered]@{source='production Controller with offline reader replies';gameStarted=$false;
        readerSha256=(Get-FileHash -LiteralPath $readerPath).Hash;controllerSha256=(Get-FileHash -LiteralPath $exe).Hash;
        passed=$checks.Count-$failed.Count;total=$checks.Count;checks=$checks;invalidPlansRejected=@($invalidSteps.Keys)}
    [IO.File]::WriteAllText((Join-Path $dir 'summary.json'),(ConvertTo-Json -Depth 10 $report))
    if ($failed.Count) { throw "Unexpected case outcomes: $($failed.name -join ', ') ($dir)" }
    Write-Host "PawnJobs Controller/XML checks $($checks.Count)/$($checks.Count). $dir"
} finally {
    [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
    Wait-Job $server -Timeout 8 | Out-Null
    if ($server.State -eq 'Running') { Stop-Job $server }
    try { Receive-Job $server | Out-Null } finally { Remove-Job $server }
}
