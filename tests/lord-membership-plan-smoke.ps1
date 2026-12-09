#requires -Version 7
param(
    [Parameter(Mandatory)][string]$Output,
    [string]$ControllerExe = (Join-Path $PSScriptRoot '../bin/controller/RimWorldAutoTestHarness.Controller.exe')
)
$ErrorActionPreference = 'Stop'
$run = [IO.Directory]::CreateDirectory((Join-Path $Output ([guid]::NewGuid().ToString('N')))).FullName
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$modes = @('transfer','empty','truncated','gap','invalid-count','changed-epoch','wrong-scope','scalar-cursor',
    'missing-event','other-lord','other-pawn','other-map','wrong-order','early-tick','backwards-tick',
    'unknown-kind','changed-endpoint','changed-game')
$cases = foreach ($name in $modes) {
    $target = if ($name -in 'transfer','other-pawn') { 'pawnId="Pawn_1"' } else { 'lordId="Lord_3"' }
    $cursor = if ($name -ceq 'scalar-cursor') { '$start.cursor.epoch' } else { '$start.cursor' }
    $expected = if ($name -ceq 'transfer') { 2 } else { 0 }
    $read = if ($name -in 'truncated','gap') { 'EndLordMembership' } else { 'ReadLordMembership' }
    $cleanup = if ($name -in 'wrong-scope','truncated','gap') { '' } else {
        $endCursor = if ($name -in 'transfer','empty') { '$segment.cursor' } else { '$start.cursor' }
        '<Cleanup><EndLordMembership cursor="{0}" result="finish"/></Cleanup>' -f $endCursor
    }
    '<TestCase id="Lord.{0}"><Arrange><BeginLordMembership mapId="Map_{0}" {1} result="start"/></Arrange><Act><{5} cursor="{2}" result="segment"/></Act><Assert><AssertEquals actual="$segment.count" expected="{3}"/></Assert>{4}</TestCase>' -f $name,$target,$cursor,$expected,$cleanup,$read
}
$plan = Join-Path $run 'timeline.xml'
[IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false">{0}</TestPlan>' -f ($cases -join [Environment]::NewLine)))

$prefix = Join-Path $run 'fixture'
$job = Start-ThreadJob -ArgumentList $helper,$prefix -ScriptBlock {
    param($helper,$prefix)
    $ErrorActionPreference = 'Stop'
    . $helper
    Initialize-AgentFixture $prefix
    $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; mapCount=1; currentMapId='Map_1'}
    $tools = @('rimautotest/begin_lord_membership','rimautotest/read_lord_membership','rimautotest/end_lord_membership',
        'harness/get_status','harness/list_operations','harness/list_logs','rimworld/get_game_info')
    while ($pipe = Wait-AgentFixtureConnection) {
        try {
            $req = Read-AgentFixtureRequest $pipe
            if (!$req) { continue }
            if ($req.command -ceq 'tools.list') {
                Send-AgentFixtureResult $pipe $req.requestId $tools
                continue
            }
            $a = $req.call.arguments
            switch ($req.call.name) {
                'harness/get_status' { $r = @{success=$true; state=$state} }
                'harness/list_operations' { $r = @{success=$true; operations=@(); count=0} }
                'harness/list_logs' { $r = @{success=$true; logs=@(); count=0} }
                'rimworld/get_game_info' { $r = @{success=$true; state=$state; ticksGame=100} }
                'rimautotest/begin_lord_membership' {
                    $name = $a.mapId.Substring(4)
                    $key = if ($name -in 'transfer','other-pawn') { 'pawnId' } else { 'lordId' }
                    $id = if ($key -ceq 'pawnId') { 'Pawn_1' } else { 'Lord_3' }
                    if ($a.$key -cne $id -or @($a.psobject.Properties).Count -ne 2) { throw 'Unexpected subscription selector.' }
                    $epoch = [guid]::NewGuid().ToString('N')
                    $start = @{epoch=$epoch; sequence=0; ticksGame=100}
                    $baseline = @{gameId='game-A'; gameTick=100; mapId=$a.mapId; members=@(@{lordId='Lord_3';pawnId='Pawn_1'})}
                    $baseline[$key] = $id
                    if ($name -ceq 'wrong-scope') { $baseline.mapId='Map_other' }
                    $r = @{success=$true; complete=$true; cursor=$start; after=$start; baseline=$baseline; endpoint=$baseline;
                        beforeBaselineKnown=$false; samplingGap=$false; truncated=$false; count=0; events=@()}
                }
                { $_ -in 'rimautotest/read_lord_membership','rimautotest/end_lord_membership' } {
                    $end = $req.call.name -ceq 'rimautotest/end_lord_membership'
                    $from = if ($end -and $name -ceq 'transfer') { 2 } else { 0 }
                    if ($a.cursor.epoch -cne $epoch -or $a.cursor.sequence -ne $from -or $a.cursor.ticksGame -ne 100) {
                        throw "Unexpected cursor on $name."
                    }
                    $events = @()
                    $endpoint = $baseline.Clone()
                    if ($name -ceq 'transfer') {
                        $endpoint.members = @(@{lordId='Lord_4';pawnId='Pawn_1'})
                        if (!$end) {
                            $events += @{sequence=1;gameTick=100;mapId=$baseline.mapId;lordId='Lord_3';pawnId='Pawn_1';kind='left';reason='ForcedToJoinOtherLord'}
                            $events += @{sequence=2;gameTick=100;mapId=$baseline.mapId;lordId='Lord_4';pawnId='Pawn_1';kind='joined';reason=$null}
                        }
                    }
                    if (!$end -and $name -in 'other-lord','other-pawn','other-map','wrong-order','early-tick','backwards-tick','unknown-kind') {
                        $row = @{sequence=1;gameTick=100;mapId=$baseline.mapId;lordId='Lord_3';pawnId='Pawn_1';kind='left';reason=$null}
                        switch ($name) {
                            'other-lord' { $row.lordId='Lord_4' }
                            'other-pawn' { $row.pawnId='Pawn_2' }
                            'other-map' { $row.mapId='OtherMap' }
                            'wrong-order' { $row.sequence=9 }
                            'early-tick' { $row.gameTick=99 }
                            'unknown-kind' { $row.kind='snapshot' }
                        }
                        $events += $row
                        if ($name -ceq 'backwards-tick') {
                            $row.gameTick=101
                            $row2=$row.Clone()
                            $row2.sequence=2
                            $row2.gameTick=100
                            $row2.kind='joined'
                            $events += $row2
                            $endpoint.gameTick=101
                        }
                    }
                    $next = @{epoch=$epoch; sequence=$from+$events.Count; ticksGame=$endpoint.gameTick}
                    $r = @{success=$true; complete=$true; truncated=$false; samplingGap=$false; beforeBaselineKnown=$false;
                        baseline=$baseline; endpoint=$endpoint; after=$a.cursor; cursor=$next; count=$events.Count; events=$events}
                    if (!$end -or $name -in 'truncated','gap') {
                        switch ($name) {
                            'truncated' { $r.complete=$false; $r.truncated=$true; $r.count=$null; $r.issue='discarded prefix' }
                            'gap' { $r.complete=$false; $r.samplingGap=$true; $r.count=$null; $r.issue='observation gap' }
                            'changed-epoch' { $next.epoch='another-subscription' }
                            'invalid-count' { $r.count=1 }
                            'missing-event' { $next.sequence=1 }
                            'changed-endpoint' { $endpoint.lordId='Lord_50' }
                            'changed-game' { $endpoint.gameId='game-B' }
                        }
                    }
                }
                default { throw "Unexpected tool $($req.call.name)." }
            }
            Send-AgentFixtureResult $pipe $req.requestId $r
        } finally { $pipe.Dispose() }
    }
}
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (!(Test-Path -LiteralPath ($prefix + '.ready'))) {
        if ($job.State -in 'Completed','Failed' -or [DateTime]::UtcNow -gt $deadline) { throw 'Fixture startup failed.' }
        Start-Sleep -Milliseconds 50
    }
    $argv = [string[]]@('--run-dir',$run,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan)
    $exitCode = $entry.Invoke($null,(,$argv))
    if ($exitCode -ne 2) { throw "Expected intentional plan errors, received $exitCode." }
    $report = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $run 'TestPlanResult.json') | ConvertFrom-Json
    if ($report.cases.Count -ne $modes.Count) { throw 'Incomplete case list.' }
    foreach ($case in $report.cases) {
        $name = $case.id.Substring(5)
        $ok = $name -in 'transfer','empty'
        $phase = if ($name -ceq 'wrong-scope') { $case.phases.arrange } else { $case.phases.act }
        $sample = $phase[0].resultSummary
        if ($ok) {
            if ($case.status -cne 'PASS' -or !$sample.complete -or $case.phases.cleanup[0].resultSummary.count -ne 0) {
                throw "Missing complete interval for $name."
            }
            if ($name -ceq 'transfer' -and ($sample.events[0].reason -cne 'ForcedToJoinOtherLord' -or
                $sample.events[1].kind -cne 'joined' -or $sample.endpoint.members[0].lordId -cne 'Lord_4')) { throw 'Missing transfer evidence.' }
        } else {
            if ($phase[0].status -cne 'ERROR' -or $case.status -cne 'ERROR') { throw "Expected evidence error for $name." }
            $expectedKind = if ($name -ceq 'scalar-cursor') { 'TestPlanStepError' } else { 'SemanticVerificationFailed' }
            $messagePattern = switch ($name) {
                'scalar-cursor' { 'resolve to a membership cursor' }
                'wrong-scope' { 'invalid cursor or baseline' }
                'changed-epoch' { 'cursors or coverage flags' }
                { $_ -in 'missing-event','invalid-count' } { 'count does not cover' }
                { $_ -in 'changed-endpoint','changed-game' } { 'scope or boundary tick' }
                { $_ -in 'truncated','gap' } { 'Insufficient Lord membership evidence' }
                default { 'Invalid identity, kind, tick or order' }
            }
            if ($phase[0].errorKind -cne $expectedKind -or $phase[0].message -cnotmatch $messagePattern) {
                throw "Unexpected failure for ${name}: $($phase[0].errorKind) $($phase[0].message)"
            }
            if ($name -in 'truncated','gap' -and ($sample.complete -ne $false -or $null -ne $sample.count -or !$sample.issue)) {
                throw "Missing uncertainty evidence for $name."
            }
        }
    }
    foreach ($attrs in @('lordId="Lord_3" pawnId="Pawn_1"','')) {
        $invalid = Join-Path $run ('invalid-' + $attrs.Length + '.xml')
        [IO.File]::WriteAllText($invalid, ('<TestPlan version="1"><TestCase id="Invalid"><Act><BeginLordMembership mapId="Map_1" {0} result="start"/></Act></TestCase></TestPlan>' -f $attrs))
        if ($entry.Invoke($null,(,[string[]]@('test-plan-validate','--file',$invalid))) -eq 0) { throw 'Invalid selector accepted.' }
    }
    Write-Host "Controller/XML smoke passed ($($modes.Count) interval cases, 2 invalid selectors). Evidence: $run"
} finally {
    [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
    Wait-Job $job -Timeout 8 | Out-Null
    if ($job.State -eq 'Running') { Stop-Job $job }
    try { Receive-Job $job | Out-Null } finally { Remove-Job $job }
}
