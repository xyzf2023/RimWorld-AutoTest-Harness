#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ReaderEvidence,
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$readerPath = (Resolve-Path -LiteralPath $ReaderEvidence).Path
$example = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../examples/testplans/target-damage.xml')).Path
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('xml-' + [guid]::NewGuid().ToString('N')))).FullName
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$reader = Get-Content -Raw -Encoding UTF8 -LiteralPath $readerPath | ConvertFrom-Json -AsHashtable
if ($reader.gameStarted -ne $false -or !$reader.intervals.primary.end -or !$reader.intervals.overflow.read -or !$reader.intervals.gap.read) {
    throw 'Expected offline damage reader evidence with primary, overflow and gap intervals.'
}

$hit = '<AssertTargetDamage interval="$w" targetId="Target_1" outcome="applied" sequence="1" damageDef="Bullet" instigatorId="Source_10" result="hit"/>'
$shield = '<AssertTargetDamage interval="$w" targetId="Target_2" outcome="absorbed" sequence="2" damageDef="Bullet" instigatorId="Source_20"/>'
$skipped = '<AssertTargetDamage interval="$w" targetId="Target_1" outcome="skippedZero" sequence="3"/>'
$zero = '<AssertTargetDamage interval="$w" targetId="Target_2" outcome="zero" sequence="4"/>'
$bystander = '<AssertTargetDamage interval="$w" targetId="Target_3" outcome="noCall"/>'
$numbers = '<AssertEquals actual="$hit.event.requestedAmount" expected="14"/><AssertEquals actual="$hit.event.returnedAmount" expected="4.5"/>'
$cases = [Collections.Generic.List[object]]::new()
function Add-Case([string]$Name, [string]$Assert, [string]$Expected = 'PASS', [string]$Sample = 'primary', [string]$Corrupt = '') {
    $cases.Add([pscustomobject]@{name=$Name; assertion=$Assert; expected=$Expected; sample=$Sample; corrupt=$Corrupt})
}
Add-Case orderedTargets ($hit + $numbers + $shield + $skipped + $zero + $bystander)
Add-Case wrongTarget ($hit.Replace('Target_1', 'Target_2')) AssertionFailed
Add-Case wrongInstigator ($hit.Replace('Source_10', 'Source_20')) AssertionFailed
Add-Case zeroDoesNotProveAbsorbed ($zero.Replace('outcome="zero"', 'outcome="absorbed"')) AssertionFailed
Add-Case unknownSourceCannotMatch ($zero.Replace('sequence="4"', 'sequence="4" instigatorId="Source_20"')) AssertionFailed
Add-Case zeroInputIsACall ($bystander.Replace('Target_3', 'Target_1')) AssertionFailed
Add-Case bystanderNotHit ($hit.Replace('Target_1', 'Target_3')) AssertionFailed
Add-Case unobservedTarget ($bystander.Replace('Target_3', 'Outside_4')) AssertionFailed
Add-Case beforeWindow ($bystander.Replace('interval="$w"', 'interval="$start"')) TestPlanStepError
Add-Case overflow '' SemanticVerificationFailed overflow
Add-Case coverageLost '' SemanticVerificationFailed gap
Add-Case forgedGame '' SemanticVerificationFailed primary game
Add-Case forgedScope '' SemanticVerificationFailed primary scope
Add-Case foreignEvent '' SemanticVerificationFailed primary victim
Add-Case disordered '' SemanticVerificationFailed primary reversed
Add-Case forgedBranch '' SemanticVerificationFailed primary absorbed
Add-Case noReturnedAmount '' SemanticVerificationFailed primary amount

$fragments = foreach ($case in $cases) {
    $baseline = $reader.intervals[$case.sample].begin.baseline
    $assert = if ($case.assertion) { '<Assert>' + $case.assertion + '</Assert>' } else { '' }
    $end = if ($case.expected -ceq 'PASS') { '<Cleanup><EndTargetDamage cursor="$w.cursor" result="ended"/></Cleanup>' } else { '' }
    '<TestCase id="Damage.{0}"><Arrange><BeginTargetDamage mapId="{1}" targetIds="{2}" result="start"/></Arrange><Act><ReadTargetDamage cursor="$start.cursor" result="w"/></Act>{3}{4}</TestCase>' -f $case.name,$baseline.mapId,($baseline.targetIds -join ','),$assert,$end
}
$plan = Join-Path $dir 'damage.xml'
[IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false">{0}</TestPlan>' -f ($fragments -join [Environment]::NewLine)))
foreach ($path in $example,$plan) {
    if ($entry.Invoke($null,(,[string[]]@('test-plan-validate','--file',$path))) -ne 0) { throw "Plan validation failed: $path" }
}
$invalid = Join-Path $dir 'invalid-no-call.xml'
[IO.File]::WriteAllText($invalid, ([IO.File]::ReadAllText($plan).Replace('outcome="noCall"', 'outcome="noCall" damageDef="Bullet"')))
if ($entry.Invoke($null,(,[string[]]@('test-plan-validate','--file',$invalid))) -eq 0) { throw 'Accepted a filtered noCall assertion.' }

# 回放生产观察器的三个区间；异常样本只改指定字段，以验证 Controller 的独立证据核验。
$prefix = Join-Path $dir 'fixture'
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$server = Start-ThreadJob -ArgumentList $helper,$prefix,$readerPath,$cases -ScriptBlock {
    param($helper,$prefix,$readerPath,$cases)
    $ErrorActionPreference = 'Stop'
    . $helper
    $samples = (Get-Content -Raw -Encoding utf8 -LiteralPath $readerPath | ConvertFrom-Json -AsHashtable).intervals
    $tools = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info',
        'rimautotest/begin_target_damage','rimautotest/read_target_damage','rimautotest/end_target_damage')
    $state = @{programState='Playing';playable=$true;paused=$true;visualReady=$true;currentMapId='Map_1';mapCount=1}
    Initialize-AgentFixture $prefix
    $next = 0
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
                'rimautotest/begin_target_damage' {
                    $case = $cases[$next++]
                    $sample = $samples[$case.sample]
                    $reply = $sample.begin
                    if ($a.mapId -cne $reply.baseline.mapId -or ($a.targetIds -join ',') -cne ($reply.baseline.targetIds -join ',')) {
                        throw 'BeginTargetDamage sent different target or map selectors.'
                    }
                }
                { $_ -cin 'rimautotest/read_target_damage','rimautotest/end_target_damage' } {
                    $reading = $req.call.name -ceq 'rimautotest/read_target_damage'
                    $part = if ($reading) { 'read' } else { 'end' }
                    $reply = $sample[$part] | ConvertTo-Json -Compress -Depth 20 | ConvertFrom-Json -AsHashtable
                    foreach ($key in 'epoch','sequence','ticksGame') {
                        if ($a.cursor.$key -cne $reply.after.$key) { throw "Cursor mismatch: $key ($part)." }
                    }
                    if ($reading) {
                        switch ($case.corrupt) {
                            game { $reply.baseline.gameId = 'different-instance' }
                            scope { $reply.baseline.targetIds[2] = 'Unobserved_9' }
                            victim { $reply.events[0].targetId = 'Unobserved_9' }
                            reversed { $reply.events[0],$reply.events[1] = $reply.events[1],$reply.events[0] }
                            absorbed { $reply.events[3].outcome = 'absorbed' }
                            amount { $reply.events[0].Remove('returnedAmount') }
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
    $deadline = [datetime]::UtcNow.AddSeconds(15)
    while (!(Test-Path -LiteralPath ($prefix + '.ready'))) {
        if ($server.State -in 'Completed','Failed' -or [datetime]::UtcNow -gt $deadline) { throw 'Fixture startup failed.' }
        Start-Sleep -Milliseconds 50
    }
    $argv = [string[]]@('--run-dir',$dir,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan)
    if ($entry.Invoke($null,(,$argv)) -ne 2) { throw 'Expected mixed plan results.' }
    $result = Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $dir 'TestPlanResult.json') | ConvertFrom-Json
    if ($result.cases.Count -ne $cases.Count) { throw 'Missing case results.' }
    $checks = for ($i = 0; $i -lt $cases.Count; $i++) {
        $want = $cases[$i]
        $got = $result.cases[$i]
        $matched = switch ($want.expected) {
            PASS { $got.status -ceq 'PASS' -and $got.phases.cleanup[0].status -ceq 'PASS' -and $got.phases.cleanup[0].resultSummary.count -eq 0 }
            AssertionFailed { $got.status -ceq 'FAIL' -and $got.phases.assert[0].errorKind -ceq $want.expected }
            TestPlanStepError { $got.status -ceq 'ERROR' -and $got.phases.assert[0].errorKind -ceq $want.expected }
            SemanticVerificationFailed { $got.status -ceq 'ERROR' -and $got.phases.act[0].errorKind -ceq $want.expected }
        }
        if ($want.sample -cin 'overflow','gap') {
            $details = $got.phases.act[0].resultSummary
            $matched = $matched -and $details.complete -eq $false -and $null -eq $details.count -and $details.issue
        }
        [ordered]@{name=$want.name; expected=$want.expected; status=$got.status; matched=[bool]($matched -and $got.id -ceq ('Damage.' + $want.name))}
    }
    $failed = @($checks | Where-Object { !$_.matched })
    $summary = [ordered]@{gameStarted=$false;exampleValidated='examples/testplans/target-damage.xml';filteredNoCallRejected=$true;
        controllerSha256=(Get-FileHash -LiteralPath $exe).Hash;readerSha256=(Get-FileHash -LiteralPath $readerPath).Hash;
        passed=$checks.Count-$failed.Count;total=$checks.Count;checks=$checks}
    [IO.File]::WriteAllText((Join-Path $dir 'summary.json'), ($summary | ConvertTo-Json -Depth 10))
    if ($failed.Count) { throw "Unexpected case outcomes: $($failed.name -join ', ') ($dir)." }
    Write-Host "TargetDamage Controller/XML $($checks.Count)/$($checks.Count). $dir"
} finally {
    [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
    Wait-Job $server -Timeout 8 | Out-Null
    if ($server.State -eq 'Running') { Stop-Job $server }
    try { Receive-Job $server | Out-Null } finally { Remove-Job $server }
}
