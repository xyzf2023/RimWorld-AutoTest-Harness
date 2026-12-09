param([Parameter(Mandatory)][string]$CoreDll, [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$Samples, [Parameter(Mandatory)][string]$Output,
    [string]$ServeSample)

$ErrorActionPreference = 'Stop'
if ($ServeSample) {
    . (Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1')
    $api = ([Reflection.Assembly]::LoadFrom($CoreDll)).GetType('RimWorldAutoTestHarness.Tools.PawnHealthTools')
    $snapshot = Get-Content -LiteralPath (Join-Path $Samples "$ServeSample.json") -Raw | ConvertFrom-Json
    $snapshotIndex = 0
    $tools = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info',
        'rimautotest/snapshot_pawn_health','rimautotest/read_hediff_instances','rimautotest/diff_pawn_health')
    $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; mapCount=1; currentMapId='Map_7'}
    Initialize-AgentFixture (Join-Path $Output 'fixture')
    while ($null -ne ($stream = Wait-AgentFixtureConnection)) {
        try {
            $r = Read-AgentFixtureRequest $stream
            if (!$r) { continue }
            if ($r.command -eq 'tools.list') { Send-AgentFixtureResult $stream $r.requestId $tools; continue }
            $a = $r.call.arguments
            switch ($r.call.name) {
                'harness/get_status' { $response = @{success=$true;state=$state} }
                'harness/list_logs' { $response = @{success=$true;logs=@();count=0} }
                'harness/list_operations' { $response = @{success=$true;operations=@();count=0} }
                'rimworld/get_game_info' { $response = @{success=$true;state=$state;ticksGame=$snapshot.gameTick} }
                'rimautotest/snapshot_pawn_health' {
                    if ($a.pawnId -cne $snapshot.pawnId -or $a.mapId -cne 'Map_7' -or $a.includeInstances -ne $true) {
                        throw 'Wrong snapshot request.'
                    }
                    if ($ServeSample -in 'refreshed','untimed' -and $snapshotIndex -eq 0) {
                        $response = Get-Content -LiteralPath (Join-Path $Samples 'before.json') -Raw | ConvertFrom-Json
                    } else { $response = $snapshot }
                    $snapshotIndex++
                }
                'rimautotest/read_hediff_instances' {
                    $doc = [Text.Json.JsonDocument]::Parse(($a.evidence | ConvertTo-Json -Compress -Depth 20))
                    try {
                        $reply = $api.GetMethod('ReadHediffInstances').Invoke($null,
                            @($doc.RootElement,$a.defName,$a.part,$a.hediffId,[bool]$a.requireUnique))
                        $response = if ($reply -is [Text.Json.JsonElement]) { $reply.GetRawText() | ConvertFrom-Json } else { $reply }
                    } finally { $doc.Dispose() }
                }
                'rimautotest/diff_pawn_health' {
                    $before = [Text.Json.JsonDocument]::Parse(($a.before | ConvertTo-Json -Depth 20))
                    $after = [Text.Json.JsonDocument]::Parse(($a.after | ConvertTo-Json -Depth 20))
                    try {
                        $mode = if ($a.mode) { $a.mode } else { 'strictSameGame' }
                        $reply = $api.GetMethod('DiffPawnHealth').Invoke($null,@($before.RootElement,$after.RootElement,$mode))
                        $response = if ($reply -is [Text.Json.JsonElement]) { $reply.GetRawText() | ConvertFrom-Json } else { $reply }
                    } finally { $before.Dispose(); $after.Dispose() }
                }
                default { throw "Unexpected tool $($r.call.name)" }
            }
            Send-AgentFixtureResult $stream $r.requestId $response
        } catch { if ($r) { Send-AgentFixtureError $stream $r.requestId $_.Exception.Message }; throw }
        finally { $stream.Dispose() }
    }
    return
}

$controller = [Reflection.Assembly]::LoadFrom((Resolve-Path $ControllerExe)).EntryPoint
$CoreDll = (Resolve-Path $CoreDll).Path
$Samples = (Resolve-Path $Samples).Path
$Output = [IO.Directory]::CreateDirectory($Output).FullName
$self = $PSCommandPath
function Invoke-Check([string]$Name, [string]$Sample, [string]$Select, [string]$Assertion, [string]$Failure, [string]$Detail) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $Output $Name)).FullName
    $plan = Join-Path $dir 'plan.xml'
    $arrange = '<SnapshotPawnHealth pawn="Thing_21" mapId="Map_7" includeInstances="true" result="snapshot"/>'
    if ($Sample -in 'refreshed','untimed') {
        $arrange = $arrange.Replace('result="snapshot"','result="before"') + $arrange +
            '<DiffPawnHealth before="$before" after="$snapshot" result="delta"/>'
    }
    $xml = @"
<TestPlan version="1" observeFramePerformance="false"><TestCase id="Fixture.$Name">
<Arrange>$arrange</Arrange>
<Act><ReadHediffInstances evidence="`$snapshot" $Select result="effects"/></Act>
<Assert>$Assertion</Assert></TestCase></TestPlan>
"@
    [IO.File]::WriteAllText($plan,$xml)
    $job = Start-ThreadJob -ScriptBlock {param($file,$core,$exe,$samples,$dir,$sample)
        & $file -CoreDll $core -ControllerExe $exe -Samples $samples -Output $dir -ServeSample $sample
    } -ArgumentList $self,$CoreDll,$ControllerExe,$Samples,$dir,$Sample
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        while (!(Test-Path -LiteralPath (Join-Path $dir 'fixture.ready'))) {
            if ($job.State -ne 'Running' -and $job.State -ne 'NotStarted') { Receive-Job $job; throw 'Fixture failed.' }
            if ([DateTime]::UtcNow -gt $deadline) { throw 'Fixture startup timed out.' }
            Start-Sleep -Milliseconds 50
        }
        $argsForPlan = [string[]]@('--run-dir',$dir,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan)
        $code = $controller.Invoke($null,(,$argsForPlan))
        $report = Get-Content -Raw -LiteralPath (Join-Path $dir 'TestPlanResult.json') | ConvertFrom-Json
        $case = $report.cases[0]
        $bad = @(@($case.phases.arrange) + @($case.phases.act) + @($case.phases.assert) | Where-Object status -in FAIL,ERROR)
        $ok = if ($Failure) { $code -in 1,2 -and $bad.Count -eq 1 -and $bad[0].element -ceq $Failure -and $bad[0].message.Contains($Detail) }
            else { $code -eq 0 -and $case.status -ceq 'PASS' }
        if ($Sample -in 'refreshed','untimed') {
            $diff = ($case.phases.arrange | Where-Object element -ceq DiffPawnHealth).resultSummary
            if ($Sample -eq 'refreshed') {
                $ok = $ok -and $diff.instanceChanges.retained.Count -eq 1 -and $diff.instanceChanges.retained[0].remainingTicksDelta -eq 49
            } else {
                $ok = $ok -and $diff.addedCount -eq 0 -and $diff.removedCount -eq 0 -and
                    $diff.instanceChanges.added[0].hediffId -ceq 'Hediff_3' -and $diff.instanceChanges.removed[0].hediffId -ceq 'Hediff_1'
            }
        }
        [pscustomobject]@{name=$Name;passed=$ok;exitCode=$code;status=$case.status;expectedFailure=$Failure;detail=$Detail}
    } finally {
        [IO.File]::WriteAllText((Join-Path $dir 'fixture.stop'),'stop')
        Wait-Job $job -Timeout 8 | Out-Null
        if ($job.State -eq 'Running') { Stop-Job $job }
        try { Receive-Job $job | Out-Null } finally { Remove-Job $job }
    }
}
$unique = 'defName="Effect" part="whole" requireUnique="true"'
$timer = '<AssertHediffRemainingTicks selection="$effects" min="49" max="50"/>'
$severity = '<AssertEquals actual="$effects.single.severity" expected="0.75"/>'
$checks = @(
    Invoke-Check Refresh refreshed $unique ($timer + $severity + '<AssertEquals actual="$effects.single.hediffId" expected="Hediff_1"/>')
    Invoke-Check Missing absent 'hediffId="Hediff_1"' '<AssertEquals actual="$effects.state" expected="missing"/>'
    Invoke-Check Exact multiple 'part="3" hediffId="Hediff_4" requireUnique="true"' '<AssertHediffRemainingTicks selection="$effects" min="0" max="0"/>'
    Invoke-Check WrongSeverity wrong-severity $unique $severity AssertEquals '0.25'
    Invoke-Check Ambiguous multiple 'part="3" requireUnique="true"' $severity ReadHediffInstances 'Ambiguous'
    Invoke-Check WrongTimer before $unique $timer AssertHediffRemainingTicks '[49, 50]'
    Invoke-Check Untimed untimed $unique '<AssertHediffRemainingTicks selection="$effects" min="0" max="0"/>' AssertHediffRemainingTicks 'false'
    Invoke-Check Incomplete limited 'hediffId="Hediff_5"' $severity SnapshotPawnHealth 'unavailable'
)
$summary = [ordered]@{source='offline reader snapshots and candidate native selection + Controller XML runner'
    coreSha256=(Get-FileHash $CoreDll).Hash;controllerSha256=(Get-FileHash $ControllerExe).Hash;cases=$checks}
[IO.File]::WriteAllText((Join-Path $Output 'summary.json'),($summary | ConvertTo-Json -Depth 6))
if (@($checks | Where-Object { !$_.passed }).Count) { throw 'Unexpected XML result.' }
