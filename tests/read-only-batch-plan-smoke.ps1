#requires -Version 7
[CmdletBinding()]
param([string]$ControllerExe = (Join-Path $PSScriptRoot '..\bin\controller\RimWorldAutoTestHarness.Controller.exe'))
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
$root = Join-Path (Get-HarnessTaskRoot 'read-only-batch-plan') ([guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$probe = '<ReadProbe root="thing" thing="Thing_1" path="stackCount" policy="Core" result="{0}" />'
foreach ($mode in @('new', 'legacy', 'dependency', 'semantic-error', 'item-error', 'invalid-variable', 'limit', 'framed', 'assert-failure')) {
    $dir = Join-Path $root $mode
    [void][IO.Directory]::CreateDirectory($dir)
    $steps = ($probe -f 'a') + ($probe -f 'b') + ($probe -f 'c')
    if ($mode -eq 'dependency') {
        $steps = ($probe -f 'a') + ($probe -f 'b') + '<ReadProbe root="thing" thing="$a.value" path="stackCount" policy="Core" result="c" />' + ($probe -f 'd')
    }
    if ($mode -eq 'invalid-variable') { $steps = ($probe -f 'a') + '<ReadProbe root="thing" thing="$missing" path="stackCount" policy="Core" result="b" />' }
    if ($mode -eq 'limit') { $steps = (1..65 | ForEach-Object { $probe -f ('p' + $_) }) -join '' }
    $asserts = '<AssertEquals expected="10" actual="$a.value" /><AssertEquals expected="10" actual="$b.value" />'
    if ($mode -in @('dependency', 'limit')) { $asserts = '<AssertTrue value="true" />' }
    if ($mode -eq 'assert-failure') { $asserts = '<AssertEquals expected="11" actual="$b.value" /><AssertEquals expected="10" actual="$c.value" />' }
    $frame = if ($mode -eq 'framed') { ' observeFramePerformance="true"' } else { ' observeFramePerformance="false"' }
    $xml = '<TestPlan version="1"' + $frame + '><TestCase id="Batch"><Act>' + $steps + '</Act><Assert>' + $asserts + '</Assert></TestCase></TestPlan>'
    $plan = Join-Path $dir 'plan.xml'
    [IO.File]::WriteAllText($plan, $xml)
    $prefix = Join-Path $dir 'agent'
    $job = Start-Job -ArgumentList $helper, $prefix, $mode -ScriptBlock {
        param($Helper, $Prefix, $Mode)
        . $Helper
        Initialize-AgentFixture $Prefix
        $script:probeCount = 0
        function Payload([string]$Name, [string]$Json) {
            switch ($Name) {
                'rimworld/get_game_info' { return @{success = $true; ticksGame = 100; version = 'fixture'; mapCount = 1; state = @{programState = 'Playing'; playable = $true; paused = $true; headless = $false; mapCount = 1; currentMapId = 'Map_0'}} }
                'harness/get_status' { return @{success = $true; state = @{programState = 'Playing'; playable = $true; paused = $true; headless = $false; mapCount = 1}} }
                'harness/list_logs' { return @{logs = @(); latestSequence = 0} }
                'harness/list_operations' { return @{operations = @()} }
                'rimautotest/read_probe' {
                    $script:probeCount++
                    $args = ConvertFrom-Json $Json
                    if ($Mode -eq 'dependency' -and $script:probeCount -eq 3 -and $args.objectId -ne 'Thing_2') { throw 'Incorrect dependent variable binding.' }
                    if ($Mode -eq 'semantic-error' -and $script:probeCount -eq 2) { return @{success = $false; error = @{code = 'ObjectNotFound'; message = 'query 2 missing'}} }
                    $value = if ($Mode -eq 'dependency' -and $script:probeCount -eq 1) { 'Thing_2' } else { 10 }
                    return @{success = $true; value = $value; valueKind = 'scalar'}
                }
                default { throw "Unexpected tool $Name" }
            }
        }
        function Reply($Stream, $Id, $Value) {
            $response = @{protocolVersion = 1; requestId = $Id; success = $true; result = @{payloadJson = ConvertTo-Json -InputObject $Value -Depth 40 -Compress}}
            if ($Mode -ne 'legacy') { $response.batchReadSupported = $true }
            Write-AgentFixtureFrame $Stream $response
        }
        while ($null -ne ($stream = Wait-AgentFixtureConnection)) {
            try {
                $request = Read-AgentFixtureRequest $stream
                if ($null -eq $request) { continue }
                if ($request.command -eq 'tools.list') {
                    Reply $stream $request.requestId @('rimworld/get_game_info', 'harness/get_status', 'harness/list_logs', 'harness/list_operations', 'rimautotest/read_probe')
                } elseif ($request.command -eq 'tools.batch_read') {
                    if ($Mode -in @('legacy', 'framed')) { throw "Unexpected batch in $Mode" }
                    $calls = @($request.args.calls)
                    [IO.File]::AppendAllText($Prefix + '.wire', "batch:$($calls.Count)`n")
                    $items = @()
                    for ($i = 0; $i -lt $calls.Count; $i++) {
                        if ($calls[$i].toolName -ne 'rimautotest/read_probe') { throw 'Non-probe in runner batch.' }
                        if ($Mode -eq 'item-error' -and $i -eq 1) {
                            $script:probeCount++
                            $items += @{success = $false; error = @{errorCode = 'CommandFailed'; message = 'query 2 exception'}}
                        } else { $items += @{success = $true; result = @{payloadJson = ConvertTo-Json -InputObject (Payload $calls[$i].toolName $calls[$i].argumentsJson) -Depth 30 -Compress}} }
                    }
                    Reply $stream $request.requestId $items
                } elseif ($request.command -eq 'tools.call') {
                    if ($request.args.toolName -eq 'rimautotest/read_probe') { [IO.File]::AppendAllText($Prefix + '.wire', "single`n") }
                    Reply $stream $request.requestId (Payload $request.args.toolName $request.args.argumentsJson)
                } else { throw "Unexpected command $($request.command)" }
            } finally { $stream.Dispose() }
        }
    }
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        while (!(Test-Path ($prefix + '.ready')) -and [DateTime]::UtcNow -lt $deadline -and $job.State -eq 'Running') { Start-Sleep -Milliseconds 20 }
        if (!(Test-Path ($prefix + '.ready'))) { throw "Fixture did not start: $mode" }
        & $ControllerExe --run-dir $dir test-plan --file $plan *> (Join-Path $dir 'controller.log')
        $exit = $LASTEXITCODE
        $result = Get-Content (Join-Path $dir 'TestPlanResult.json') -Raw | ConvertFrom-Json
        $wire = @(Get-Content ($prefix + '.wire'))
        $act = @($result.cases[0].phases.act)
        switch ($mode) {
            { $_ -in @('new', 'assert-failure') } { if ($wire.Count -ne 1 -or $wire[0] -ne 'batch:3') { throw "Expected one batch: $mode / $wire" } }
            { $_ -in @('legacy', 'framed') } { if ($wire.Count -ne 3 -or @($wire | Where-Object { $_ -ne 'single' }).Count) { throw "Expected serial fallback: $mode / $wire" } }
            'dependency' { if (($wire -join ',') -ne 'batch:2,batch:2') { throw "Incorrect dependency grouping: $wire" } }
            'limit' { if (($wire -join ',') -ne 'batch:64,single') { throw "Incorrect batch limit: $wire" } }
            'invalid-variable' { if (($wire -join ',') -ne 'single' -or $act[1].errorKind -ne 'VariablePropertyNotFound') { throw 'Incorrect deferred variable error.' } }
            'semantic-error' { if ($act.Count -ne 2 -or $act[0].status -ne 'PASS' -or $act[1].errorKind -ne 'ObjectNotFound') { throw 'Incorrect probe error attribution.' } }
            'item-error' { if ($act.Count -ne 2 -or $act[0].status -ne 'PASS' -or $act[1].errorKind -ne 'ToolCallFailed') { throw 'Incorrect item error attribution.' } }
        }
        if ($mode -in @('semantic-error', 'item-error', 'invalid-variable')) {
            if ($result.cases[0].status -ne 'ERROR') { throw "Expected ERROR: $mode" }
        } elseif ($mode -eq 'assert-failure') {
            if ($result.cases[0].phases.assert[0].status -ne 'FAIL' -or $result.cases[0].phases.assert[1].status -ne 'PASS') { throw 'Assertion attribution/order changed.' }
        } elseif ($result.cases[0].status -ne 'PASS') { throw "Expected PASS: $mode (exit $exit)" }
        for ($i = 0; $i -lt $act.Count; $i++) {
            if ($act[$i].index -ne ($i + 1) -or $act[$i].element -ne 'ReadProbe') { throw 'Step order changed.' }
        }
        Write-Host "Read-only batch TestPlan PASS: $mode ($($wire -join ', '))"
    } finally {
        [IO.File]::WriteAllText($prefix + '.stop', 'stop')
        $null = Wait-Job $job -Timeout 5
        if ($job.State -eq 'Running') { Stop-Job $job }
        Receive-Job $job -ErrorAction Stop
        Remove-Job $job
    }
}
Write-Host "TestPlan batch fixtures: $root"
