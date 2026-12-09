param([Parameter(Mandatory)][string]$ControllerExe, [Parameter(Mandatory)][string]$Samples,
    [Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$entry = [Reflection.Assembly]::LoadFrom((Resolve-Path $ControllerExe).Path).EntryPoint
$fixture = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$Samples = (Resolve-Path $Samples).Path
$Output = [IO.Directory]::CreateDirectory($Output).FullName

function Check-Plan($Name, $Sample, $State, $Failure) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $Output $Name)).FullName
    $snap = Get-Content -Raw -LiteralPath (Join-Path $Samples "$Sample.json") | ConvertFrom-Json
    $read = '<SnapshotPawnAbilities pawn="{0}" mapId="Map_7" defName="Support" limit="{1}" result="s"/>' -f $snap.pawnId, $snap.limit
    $checks = '<AssertEquals actual="$s.state" expected="{0}"/>' -f $State
    if ($Name -eq 'Preserved') {
        $checks += '<SnapshotPawnAbilities pawn="$s.pawnId" mapId="$s.mapId" defName="$s.defName" abilityId="$s.singleOwned.abilityId" result="next"/>
            <AssertEquals actual="$next.singleOwned.cooldownEndTick" expected="$s.singleOwned.cooldownEndTick"/>
            <AssertEquals actual="$next.singleOwned.cooldownRemainingTicks" expected="2880"/>
            <AssertEquals actual="$next.gameTick" expected="842"/>'
    }
    if ($Name -eq 'WrongDeadline') {
        $checks += '<AssertEquals actual="$s.singleOwned.cooldownEndTick" expected="4000"/>'
    }
    $plan = Join-Path $dir 'plan.xml'
    [IO.File]::WriteAllText($plan,('<TestPlan version="1" observeFramePerformance="false"><TestCase id="Fixture.{0}"><Act>{1}</Act><Assert>{2}</Assert></TestCase></TestPlan>' -f $Name,$read,$checks))
    $stop = [Threading.CancellationTokenSource]::new()
    $job = Start-ThreadJob -ArgumentList $fixture,$dir,$Samples,$Sample,$Name,$stop -ScriptBlock {
        param($helper,$dir,$samples,$sample,$name,$stop)
        . $helper
        $first = Get-Content -Raw -LiteralPath (Join-Path $samples "$sample.json") | ConvertFrom-Json
        $later = Get-Content -Raw -LiteralPath (Join-Path $samples 'later.json') | ConvertFrom-Json
        $tools = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info','rimautotest/snapshot_pawn_abilities')
        $state = @{programState='Playing';playable=$true;paused=$true;visualReady=$true;mapCount=1;currentMapId='Map_7'}
        Initialize-AgentFixture (Join-Path $dir 'fixture')
        while (!$stop.IsCancellationRequested) {
            $pipe = [IO.Pipes.NamedPipeServerStream]::new($script:fixturePipe, 'InOut', 1, 'Byte', 'Asynchronous')
            try {
                try { $pipe.WaitForConnectionAsync($stop.Token).GetAwaiter().GetResult() | Out-Null }
                catch [OperationCanceledException] { if ($stop.IsCancellationRequested) {break}; throw }
                $r = Read-AgentFixtureRequest $pipe
                if (!$r) {continue}
                if ($r.command -eq 'tools.list') {Send-AgentFixtureResult $pipe $r.requestId $tools; continue}
                switch ($r.call.name) {
                    'harness/get_status' {$reply = @{success=$true;state=$state}}
                    'harness/list_logs' {$reply = @{success=$true;logs=@();count=0}}
                    'harness/list_operations' {$reply = @{success=$true;operations=@();count=0}}
                    'rimworld/get_game_info' {$reply = @{success=$true;state=$state;ticksGame=$first.gameTick}}
                    'rimautotest/snapshot_pawn_abilities' {
                        $a = $r.call.arguments
                        $reply = if ($a.abilityId) {$later} else {$first}
                        foreach ($key in 'pawnId','mapId','defName','abilityId','limit') {
                            if ($reply.$key -cne $a.$key) {throw "Unexpected selector $key."}
                        }
                        if ($name -eq 'WrongPawn') {$reply.pawnId='Thing_22'}
                    }
                    default {throw "Unexpected call $($r.call.name)"}
                }
                Send-AgentFixtureResult $pipe $r.requestId $reply
            } finally {$pipe.Dispose()}
        }
    }
    try {
        $timeout=[DateTime]::UtcNow.AddSeconds(10)
        while (!(Test-Path -LiteralPath (Join-Path $dir 'fixture.ready'))) {
            if ($job.State -eq 'Failed' -or [DateTime]::UtcNow -gt $timeout) {throw 'Fixture startup failed.'}
            Start-Sleep -Milliseconds 50
        }
        $argv=[string[]]@('--run-dir',$dir,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan)
        $code=$entry.Invoke($null,(,$argv))
        $report=Get-Content -Raw -LiteralPath (Join-Path $dir 'TestPlanResult.json') | ConvertFrom-Json
        $case=$report.cases[0]
        $bad=@(@($case.phases.act) + @($case.phases.assert) | Where-Object status -in FAIL,ERROR)
        $ok=if ($Failure) {$code -in 1,2 -and $bad.Count -eq 1 -and $bad[0].message.Contains($Failure)}
            else {$code -eq 0 -and $case.status -ceq 'PASS' -and $case.phases.act[0].resultSummary.state -ceq $State}
        [pscustomobject]@{case=$Name;expectedFailure=$Failure;status=$case.status;passed=$ok}
    } finally {
        $stop.Cancel()
        Wait-Job $job -Timeout 8 | Out-Null
        if ($job.State -eq 'Running') {Stop-Job $job}
        try {Receive-Job $job | Out-Null} finally {Remove-Job $job; $stop.Dispose()}
    }
}
$results=@(
    Check-Plan Preserved before owned
    Check-Plan Bystander control owned
    Check-Plan Missing absent missing
    Check-Plan TemporaryIsNotOwned temporary owned 'temporaryOnly'
    Check-Plan UnknownIsNotMissing unknown missing 'unknown'
    Check-Plan TruncatedIsNotOwned limited owned 'unknown'
    Check-Plan NoTrackerIsNotMissing no-tracker missing 'noTracker'
    Check-Plan WrongDeadline before owned '3722'
    Check-Plan WrongPawn before owned 'different pawnId'
)
[IO.File]::WriteAllText((Join-Path $Output 'summary.json'),(ConvertTo-Json -InputObject $results))
if (@($results | Where-Object {!$_.passed}).Count) {throw 'Unexpected XML outcome.'}
