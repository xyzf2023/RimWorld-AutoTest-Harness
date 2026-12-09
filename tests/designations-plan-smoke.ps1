#requires -Version 7
param(
    [Parameter(Mandatory)][string]$Samples,
    [Parameter(Mandatory)][string]$Output,
    [string]$ControllerExe = (Join-Path $PSScriptRoot '../bin/controller/RimWorldAutoTestHarness.Controller.exe')
)
$ErrorActionPreference = 'Stop'
$samplesPath = (Resolve-Path -LiteralPath $Samples).Path
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$fixture = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$run = [IO.Directory]::CreateDirectory((Join-Path $Output ([guid]::NewGuid().ToString('N')))).FullName

function Get-Sample([string]$Name) {
    Get-Content -LiteralPath (Join-Path $samplesPath "$Name.json") -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
}

function New-Entry([string]$Def, [int]$X, [int]$Z, [string]$ThingId) {
    $row = [ordered]@{ defName=$Def; x=$X; z=$Z; targetKind='cell' }
    if ($ThingId) { $row.targetKind='thing'; $row.thingId=$ThingId }
    $row
}

function ConvertTo-RowsAttribute([object[]]$Rows) {
    [Security.SecurityElement]::Escape((ConvertTo-Json -InputObject $Rows -Depth 5 -Compress))
}

function New-ExpectedSet([object[]]$Rows) {
    '<AssertDesignations actual="$after" expected="{0}"/>' -f (ConvertTo-RowsAttribute $Rows)
}

function New-ExpectedDelta([object[]]$Added, [object[]]$Removed) {
    '<AssertDesignationDelta before="$before" after="$after" added="{0}" removed="{1}"/>' -f
        (ConvertTo-RowsAttribute $Added), (ConvertTo-RowsAttribute $Removed)
}

function Invoke-Case([string]$Name, [object[]]$Snapshots, [string]$Assertion, [string]$FailureStep) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $run $Name)).FullName
    $plan = Join-Path $dir 'plan.xml'
    $requests = @()
    $steps = @()
    if ($Name -ceq 'dynamic-thing-id') {
        $steps += '<SnapshotScene scope="map" category="all" mapId="Map_7" maxEntries="1" result="target"/>'
    }
    $steps += for ($i = 0; $i -lt $Snapshots.Count; $i++) {
        $s = $Snapshots[$i]
        $r = $s.rect
        $map = if ($Name -ceq 'wrong-map-reply') { 'Map_99' } else { $s.mapId }
        $request = [ordered]@{mapId=$map; x=$r.x; z=$r.z; width=$r.width; height=$r.height; limit=$s.limit}
        if ($s.defName) { $request.defName = $s.defName }
        $requests += @{arguments=$request; response=$s}
        $attrs = foreach ($key in $request.Keys) {
            if ($key -ceq 'limit' -and $request.limit -eq 128) { continue }
            '{0}="{1}"' -f $key, [Security.SecurityElement]::Escape([string]$request[$key])
        }
        $variable = if ($i + 1 -eq $Snapshots.Count) { 'after' } else { 'before' }
        '<ReadDesignations {0} result="{1}"/>' -f ($attrs -join ' '), $variable
    }
    [IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false"><TestCase id="Designations.{0}"><Act>{1}</Act><Assert>{2}</Assert></TestCase></TestPlan>' -f
        $Name, ($steps -join [Environment]::NewLine), $Assertion))
    [IO.File]::WriteAllText((Join-Path $dir 'samples.json'), (ConvertTo-Json -InputObject $requests -Depth 12))
    $stop = [Threading.CancellationTokenSource]::new()
    $job = Start-ThreadJob -ArgumentList $fixture,$dir,$stop -ScriptBlock {
        param($fixture,$dir,$stop)
        $ErrorActionPreference = 'Stop'
        . $fixture
        $sequence = Get-Content -Raw -LiteralPath (Join-Path $dir 'samples.json') | ConvertFrom-Json -AsHashtable -NoEnumerate
        $next = 0
        $tools = @('rimautotest/read_designations','rimautotest/snapshot_scene','harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info')
        $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; mapCount=2; currentMapId='Map_0'}
        Initialize-AgentFixture (Join-Path $dir 'fixture')
        while (!$stop.IsCancellationRequested) {
            $pipe = [IO.Pipes.NamedPipeServerStream]::new($script:fixturePipe, 'InOut', 1, 'Byte', 'Asynchronous')
            try {
                try { $pipe.WaitForConnectionAsync($stop.Token).GetAwaiter().GetResult() | Out-Null }
                catch [OperationCanceledException] { if ($stop.IsCancellationRequested) { break }; throw }
                $request = Read-AgentFixtureRequest $pipe
                if (!$request) { continue }
                if ($request.command -ceq 'tools.list') {
                    Send-AgentFixtureResult $pipe $request.requestId $tools
                    continue
                }
                switch ($request.call.name) {
                    'harness/get_status' { $reply = @{success=$true;state=$state} }
                    'harness/list_logs' { $reply = @{success=$true;logs=@();count=0} }
                    'harness/list_operations' { $reply = @{success=$true;operations=@();count=0} }
                    'rimworld/get_game_info' { $reply = @{success=$true;state=$state;ticksGame=100} }
                    'rimautotest/snapshot_scene' {
                        $row = @{entityId='Thing_21'; mapId='Map_7'}
                        $reply = @{success=$true; readOnly=$true; mapId='Map_7'; truncated=$false
                            totalCount=1; returnedCount=1; entities=@($row); firstEntity=$row}
                    }
                    'rimautotest/read_designations' {
                        if ($next -ge $sequence.Count) { throw 'Unexpected extra read.' }
                        $expected = $sequence[$next].arguments
                        $a = $request.call.arguments
                        foreach ($key in 'mapId','x','z','width','height','limit','defName') {
                            if ($expected[$key] -cne $a.$key) { throw "Read argument mismatch for $key." }
                        }
                        $reply = $sequence[$next].response
                        $next++
                    }
                    default { throw "Unexpected tool $($request.call.name)." }
                }
                Send-AgentFixtureResult $pipe $request.requestId $reply
            } finally { $pipe.Dispose() }
        }
        if ($next -ne $sequence.Count) { throw 'Missing designation read.' }
    }
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        while (!(Test-Path -LiteralPath (Join-Path $dir 'fixture.ready'))) {
            if ($job.State -in 'Failed','Completed' -or [DateTime]::UtcNow -gt $deadline) { throw 'Fixture startup failed.' }
            Start-Sleep -Milliseconds 50
        }
        $arguments = [string[]]@('--run-dir',$dir,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan)
        $exitCode = $entry.Invoke($null,(,$arguments))
        $report = Get-Content -Encoding UTF8 -Raw -LiteralPath (Join-Path $dir 'TestPlanResult.json') | ConvertFrom-Json
        $case = $report.cases[0]
        $failed = @(@($case.phases.act) + @($case.phases.assert) | Where-Object { $_.status -in 'FAIL','ERROR' })
        $matched = $exitCode -eq 0 -and $case.status -ceq 'PASS'
        if ($FailureStep) {
            $matched = $exitCode -in 1,2 -and $failed.Count -eq 1 -and $failed[0].element -ceq $FailureStep
            if ($FailureStep -clike 'Assert*') { $matched = $matched -and $failed[0].errorKind -ceq 'AssertionFailed' }
        }
        [pscustomobject]@{name=$Name; matched=$matched; status=$case.status; expectedFailure=$FailureStep; message=$failed[0].message}
    } finally {
        $stop.Cancel()
        Wait-Job $job -Timeout 8 | Out-Null
        if ($job.State -eq 'Running') { Stop-Job $job }
        try { Receive-Job $job | Out-Null } finally { Remove-Job $job; $stop.Dispose() }
    }
}

$veinBefore = Get-Sample 'vein-before'
$veinAfter = Get-Sample 'vein-after'
$veinRepeat = Get-Sample 'vein-repeat'
$stripBefore = Get-Sample 'strip-before'
$stripAfter = Get-Sample 'strip-after'
$haulBefore = Get-Sample 'haul-before'
$haulAfter = Get-Sample 'haul-after'
$empty = Get-Sample 'empty'
$truncated = Get-Sample 'truncated'
$filtered = Get-Sample 'filtered'
$veins = @((New-Entry MineVein 12 10), (New-Entry MineVein 11 10))
$mine = New-Entry Mine 11 11
$wall = New-Entry SmoothWall 11 11
$controlWall = New-Entry SmoothWall 13 11
$haul = @((New-Entry Haul 12 12 Thing_21), (New-Entry xyzf_HaulUrgentlyDesignation 12 12 Thing_21))
$haulRef = @((New-Entry Haul 12 12 '$target.firstEntity.entityId'), (New-Entry xyzf_HaulUrgentlyDesignation 12 12 '$target.firstEntity.entityId'))
$veinRef = New-Entry MineVein 10 10
$veinRef.x = '$after.rect.x'
$missingId = Get-Sample 'haul-before'
$missingId.entries[0].Remove('thingId')
$missingEntries = Get-Sample 'empty'
$missingEntries.Remove('entries')
$badComplete = Get-Sample 'truncated'
$badComplete.complete = $true
$wrongMap = Get-Sample 'empty'
$wrongMap.mapId = 'Map_8'
$reloaded = Get-Sample 'empty'
$reloaded.gameId = 'another-instance-with-identical-map-and-tick'
$legacy = Get-Sample 'empty'
$legacy.Remove('gameId')
$differentArea = Get-Sample 'empty'
$differentArea.rect.x++
$differentFilter = Get-Sample 'empty'
$differentFilter.defName = 'Mine'
$blueprint = Get-Sample 'empty'
$blueprint.blueprintBuildDefs = @('Wall')
$noChange = New-ExpectedDelta @() @()
$rows = @(
    Invoke-Case 'visible-vein-additions' @($veinBefore,$veinAfter) (New-ExpectedDelta $veins @())
    Invoke-Case 'repeat-adds-nothing' @($veinAfter,$veinRepeat) $noChange
    Invoke-Case 'whole-array-reference' @($veinAfter,$veinRepeat) '<AssertDesignations actual="$after" expected="$before.entries"/>'
    Invoke-Case 'coordinate-reference' @($veinBefore) (New-ExpectedSet @($veinRef))
    Invoke-Case 'old-marker-only' @($veinBefore,$veinBefore) (New-ExpectedDelta $veins @()) AssertDesignationDelta
    Invoke-Case 'blueprint-only' @($blueprint) (New-ExpectedSet $veins) AssertDesignations
    Invoke-Case 'same-count-replacement' @($stripBefore,$stripAfter) (New-ExpectedDelta @($mine) @($wall))
    Invoke-Case 'unchanged-control-cell' @($stripAfter) (New-ExpectedSet @($controlWall,$mine))
    Invoke-Case 'replacement-is-a-change' @($stripBefore,$stripAfter) $noChange AssertDesignationDelta
    Invoke-Case 'two-marks-same-thing' @($haulBefore,$haulAfter) (New-ExpectedDelta $haul @())
    Invoke-Case 'dynamic-thing-id' @($haulBefore,$haulAfter) (New-ExpectedDelta $haulRef @())
    Invoke-Case 'wrong-thing-same-cell' @($haulBefore,(Get-Sample 'haul-wrong-target')) (New-ExpectedDelta $haul @()) AssertDesignationDelta
    Invoke-Case 'filtered-two-targets' @($filtered) (New-ExpectedSet @((New-Entry Haul 12 12 Thing_21),(New-Entry Haul 12 12 Thing_22)))
    Invoke-Case 'cell-instead-of-thing' @($haulBefore) (New-ExpectedSet @((New-Entry Haul 12 12))) AssertDesignations
    Invoke-Case 'complete-empty' @($empty) (New-ExpectedSet @())
    Invoke-Case 'legacy-empty-readable' @($legacy) (New-ExpectedSet @())
    Invoke-Case 'legacy-empty-insufficient-for-delta' @($legacy,$legacy) $noChange AssertDesignationDelta
    Invoke-Case 'cross-game-identical-empty-on-same-tick' @($empty,$reloaded) $noChange AssertDesignationDelta
    Invoke-Case 'wrong-map-reply' @($empty) (New-ExpectedSet @()) ReadDesignations
    Invoke-Case 'cross-map' @($empty,$wrongMap) $noChange AssertDesignationDelta
    Invoke-Case 'different-area' @($empty,$differentArea) $noChange AssertDesignationDelta
    Invoke-Case 'different-filter' @($empty,$differentFilter) $noChange AssertDesignationDelta
    Invoke-Case 'truncated-set' @($truncated) (New-ExpectedSet $truncated.entries) AssertDesignations
    Invoke-Case 'truncated-delta' @($truncated,$truncated) $noChange AssertDesignationDelta
    Invoke-Case 'backwards-tick' @($veinRepeat,$veinAfter) $noChange AssertDesignationDelta
    Invoke-Case 'thing-without-id' @($missingId) (New-ExpectedSet @()) ReadDesignations
    Invoke-Case 'missing-entries' @($missingEntries) (New-ExpectedSet @()) ReadDesignations
    Invoke-Case 'inconsistent-complete' @($badComplete) (New-ExpectedSet @()) ReadDesignations
)
$summary = @{source='candidate controller with named-pipe fixture and offline reader samples'; samples=$samplesPath
    controller=$exe; sha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash; cases=$rows}
[IO.File]::WriteAllText((Join-Path $run 'summary.json'), ($summary | ConvertTo-Json -Depth 7))
Write-Host "XML evidence: $run"
if (@($rows | Where-Object {!$_.matched}).Count) { throw 'Unexpected designation plan result.' }
