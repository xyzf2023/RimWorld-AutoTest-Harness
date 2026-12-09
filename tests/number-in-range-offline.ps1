#requires -Version 7
param(
    [string]$ControllerExe = (Join-Path $PSScriptRoot '../bin/controller/RimWorldAutoTestHarness.Controller.exe'),
    [string]$Output = (Join-Path $PSScriptRoot '../runs'),
    [switch]$InProcessRunner
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('e06-' + [guid]::NewGuid().ToString('N')))).FullName
$assembly = [Reflection.Assembly]::LoadFrom($exe)
$example = Join-Path $PSScriptRoot '../examples/testplans/number-in-range.xml'
$cases = [Collections.Generic.List[object]]::new()
$checks = [Collections.Generic.List[object]]::new()

function Add-Range([string]$Name, [string]$Actual, [string]$Min, [string]$Max,
    [string]$Expected, [string]$Values = '', [string]$Sample = '') {
    $cases.Add([pscustomobject]@{name=$Name; actual=$Actual; min=$Min; max=$Max
        expected=$Expected; values=$Values; sample=$Sample})
}

# 三个报告值按书写顺序核对。动态样本保留 JSON 数字的原始拼写。
Add-Range lower -2 -2 3 PASS '-2,-2,3'
Add-Range upper 3 -2 3 PASS '3,-2,3'
Add-Range singleton 0 0 0 PASS '0,0,0'
Add-Range negativeFraction -0.125 -0.25 0 PASS '-0.125,-0.25,0'
Add-Range tinyFinite 1e-300 1e-300 1 PASS
Add-Range below -3 -2 3 AssertionFailed '-3,-2,3'
Add-Range above 4 -2 3 AssertionFailed '4,-2,3'
Add-Range adjacentDouble '0.30000000000000004' 0 '0.3' AssertionFailed
Add-Range wideInteger '$probe.value' 9007199254740993 9007199254740993 PASS '9007199254740993,9007199254740993,9007199254740993' '{"value":9007199254740993}'
Add-Range wideMixedAbove '$probe.value' 0 9007199254740992.0 AssertionFailed '9007199254740993,0,9007199254740992' '{"value":9007199254740993}'
Add-Range largeFloatBelow 9007199254740992.0 9007199254740993 9007199254740994 AssertionFailed '9007199254740992,9007199254740993,9007199254740994'
Add-Range negativeWide -9007199254740993 -9007199254740992.0 0 AssertionFailed '-9007199254740993,-9007199254740992,0'
Add-Range highInt 9223372036854775807 9223372036854775807 9223372036854775807 PASS '9223372036854775807,9223372036854775807,9223372036854775807'
Add-Range lowInt -9223372036854775808 -9223372036854775808 -9223372036854775808 PASS '-9223372036854775808,-9223372036854775808,-9223372036854775808'
Add-Range aboveInt64 9.223372036854776e18 0 9223372036854775807 AssertionFailed
Add-Range boundReferences '$probe.value' '$probe.min' '$probe.max' PASS '2.5,2,3' '{"value":2.5,"min":2,"max":3}'
Add-Range missingValue '$probe.value' 0 0 VariablePropertyNotFound '' '{}'
Add-Range undefinedVariable '$unbound' 0 0 VariablePropertyNotFound
Add-Range missingBound 0 0 '$probe.max' VariablePropertyNotFound '' '{"value":0}'
Add-Range nullValue '$probe.value' 0 0 TestPlanStepError '' '{"value":null}'
Add-Range stringValue '$probe.value' 0 0 TestPlanStepError '' '{"value":"0"}'
Add-Range boolValue '$probe.value' 0 1 TestPlanStepError '' '{"value":false}'
Add-Range objectValue '$probe.value' 0 1 TestPlanStepError '' '{"value":{"value":1}}'
Add-Range arrayValue '$probe.value' 0 1 TestPlanStepError '' '{"value":[0]}'
Add-Range nullBound 0 '$probe.value' 0 TestPlanStepError '' '{"value":null}'
Add-Range overflowBound 0 0 '$probe.value' TestPlanStepError '' '{"value":1e999}'
Add-Range underflow '$probe.value' 0 0 TestPlanStepError '' '{"value":1e-999}'
Add-Range outsideInt64 '$probe.value' 0 1e20 TestPlanStepError '' '{"value":9223372036854775808}'
Add-Range reverseBounds 0 '$probe.value' 0 TestPlanStepError '' '{"value":1}'

function New-Plan([string]$Body, [string]$Observe = 'false') {
    '<TestPlan version="1" observeFramePerformance="{0}">{1}</TestPlan>' -f $Observe,$Body
}

$fragments = foreach ($case in $cases) {
    $arrange = if ($case.sample) {
        '<Arrange><ReadProbe root="thing" thing="{0}" path="stackCount" policy="Core" result="probe"/></Arrange>' -f $case.name
    }
    '<TestCase id="{0}">{1}<Assert><AssertNumberInRange actual="{2}" min="{3}" max="{4}"/></Assert></TestCase>' -f $case.name,$arrange,$case.actual,$case.min,$case.max
}
$exampleCase = ([xml][IO.File]::ReadAllText($example)).TestPlan.TestCase
$fragments += $exampleCase.OuterXml
$fragments += '<TestCase id="legacyExact"><Assert><AssertEquals actual="9007199254740993" expected="9007199254740993"/></Assert></TestCase>'
$fragments += '<TestCase id="legacyUnequal"><Assert><AssertEquals actual="9007199254740993" expected="9007199254740992.0"/></Assert></TestCase>'
$plan = Join-Path $dir 'range.xml'
[IO.File]::WriteAllText($plan,(New-Plan ($fragments -join [Environment]::NewLine) true))
foreach ($path in $example,$plan) {
    $validation = & $exe test-plan-validate --file $path
    if ($LASTEXITCODE -ne 0) { throw "Validation failed: $path $validation" }
}

$invalid = [ordered]@{
    missingActual='min="0" max="1"'; missingMin='actual="0" max="1"'; missingMax='actual="0" min="0"'
    null='actual="null" min="0" max="1"'; nan='actual="NaN" min="0" max="1"'
    positiveInfinity='actual="0" min="0" max="Infinity"'; negativeInfinity='actual="0" min="-Infinity" max="1"'
    overflow='actual="1e309" min="0" max="1"'; underflow='actual="0" min="0" max="1e-999"'
    tooLarge='actual="9223372036854775808" min="0" max="1e20"'; tooSmall='actual="-9223372036854775809" min="-1e20" max="0"'
    unitSuffix='actual="5 W" min="0" max="10"'; comma='actual="0,1" min="0" max="1"'
    formula='actual="1+1" min="0" max="2"'; extraAttr='actual="1" min="0" max="2" unit="W"'
    resultBinding='actual="1" min="0" max="2" result="unused"'; reversed='actual="0" min="1" max="0"'
    reversedWide='actual="0" min="9007199254740993" max="9007199254740992.0"'
    reversedInt64='actual="0" min="9.223372036854776e18" max="9223372036854775807"'
    badReference='actual="$p..value" min="0" max="1"'
}
foreach ($item in $invalid.GetEnumerator()) {
    $path = Join-Path $dir ("invalid-" + $item.Key + ".xml")
    $body = '<TestCase id="schema"><Assert><AssertNumberInRange {0}/></Assert></TestCase>' -f $item.Value
    [IO.File]::WriteAllText($path,(New-Plan $body))
    $response = & $exe test-plan-validate --file $path
    $exitCode = $LASTEXITCODE
    $validation = $response | ConvertFrom-Json
    $checks.Add([ordered]@{name=('schema.' + $item.Key); exitCode=$exitCode; error=$validation.message
        matched=($exitCode -eq 2 -and $validation.errorKind -ceq 'TestPlanValidationError' -and $validation.message -match 'AssertNumberInRange')})
}

$registry = $assembly.GetType('RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepRegistry', $true)
$spec = ($registry.GetProperty('Registrations',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($registry::Default).Spec | Where-Object ElementName -CEQ 'AssertNumberInRange')
$checks.Add([ordered]@{name='registration'; matched=($spec.Mutation.IsPureRead -and !$spec.SingleGameRequest -and $spec.ResultPolicy -eq 'Forbidden')})

# 只调用已有的模式判定函数，绝不运行启动器主体。
$warm = Join-Path $PSScriptRoot '../launcher/warm-session.ps1'
$tokens = $parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($warm,[ref]$tokens,[ref]$parseErrors)
foreach ($name in 'Get-WarmPlanLaunchRequirement','Resolve-WarmLaunchMode') {
    $fn = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
    . ([scriptblock]::Create($fn.Extent.Text))
}
$stream = [IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes((New-Plan $fragments[0])))
try { $mode = Resolve-WarmLaunchMode '' '' $true (Get-WarmPlanLaunchRequirement $stream) } finally { $stream.Dispose() }
$checks.Add([ordered]@{name='classification.headless'; mode=$mode; matched=($mode -ceq 'Headless')})

$prefix = Join-Path $dir 'fixture'
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$server = Start-ThreadJob -ArgumentList $helper,$prefix,$cases -ScriptBlock {
    param($helper,$prefix,$cases)
    $ErrorActionPreference = 'Stop'
    . $helper
    $samples = @{}
    foreach ($case in $cases) { if ($case.sample) { $samples[$case.name] = $case.sample } }
    $tools = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info','rimautotest/read_probe','rimworld/frame_profiler')
    $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; currentMapId='Map_0'; mapCount=1}
    Initialize-AgentFixture $prefix
    while ($pipe = Wait-AgentFixtureConnection) {
        try {
            $req = Read-AgentFixtureRequest $pipe
            if (!$req) { continue }
            if ($req.command -ceq 'tools.list') { Send-AgentFixtureResult $pipe $req.requestId $tools; continue }
            $name = $req.call.name
            $argsSent = $req.call.arguments
            $trace = @{tool=$name; action=$argsSent.action; stepType=$argsSent.stepType; frameStep=$req.args.frameStepJson}
            [IO.File]::AppendAllText(($prefix + '.jsonl'), (($trace | ConvertTo-Json -Compress) + [Environment]::NewLine))
            switch ($name) {
                'harness/get_status' { $reply = @{success=$true; state=$state} }
                'rimworld/get_game_info' { $reply = @{success=$true; state=$state; ticksGame=100} }
                'harness/list_logs' { $reply = @{success=$true; logs=@()} }
                'harness/list_operations' { $reply = @{success=$true; operations=@()} }
                'rimworld/frame_profiler' {
                    $reply = @{success=$true; captureId=$argsSent.captureId}
                    if ($argsSent.action -ceq 'end') { $reply.status='no_samples'; $reply.steps=@() }
                }
                'rimautotest/read_probe' {
                    $sample = $samples[$argsSent.objectId]
                    if ($argsSent.objectId -ceq 'Thing_Battery123' -and $argsSent.root -ceq 'comp' -and
                        $argsSent.type -ceq 'RimWorld.CompPowerBattery' -and $argsSent.path -ceq 'StoredEnergy' -and $argsSent.policy -ceq 'Core') {
                        $sample = '{"value":325.5}'
                    }
                    if (!$sample) { throw "Unknown probe fixture object $($argsSent.objectId)." }
                    # 保留越界及下溢负例的数值词法，避免 PowerShell 自行舍入或转为字符串。
                    $payload = if ($sample -eq '{}') { '{"success":true}' } else { '{"success":true,' + $sample.Substring(1) }
                    Write-AgentFixtureFrame $pipe @{protocolVersion=1; requestId=$req.requestId; success=$true; result=@{payloadJson=$payload}}
                }
                default { throw "Unexpected fixture tool $name." }
            }
            if ($name -cne 'rimautotest/read_probe') { Send-AgentFixtureResult $pipe $req.requestId $reply }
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
    $consolePath = Join-Path $dir 'controller-console.json'
    if ($InProcessRunner) {
        # 进程内入口同样经过 CLI 和命名管道，报告注明宿主 CLR。
        $savedConsole = [Console]::Out
        $writer = [IO.StreamWriter]::new($consolePath)
        try {
            [Console]::SetOut($writer)
            $exitCode = $assembly.EntryPoint.Invoke($null,(,$argv))
        } finally { [Console]::SetOut($savedConsole); $writer.Dispose() }
    } else {
        & $exe @argv > $consolePath
        $exitCode = $LASTEXITCODE
    }
    if ($exitCode -ne 2) { throw "Expected mixed plan exit 2, got $exitCode ($dir)." }
    $resultFile = Join-Path $dir 'TestPlanResult.json'
    if (!(Test-Path -LiteralPath $resultFile)) { throw "Runner produced no case results: $([IO.File]::ReadAllText((Join-Path $dir 'controller-console.json')))" }
    $json = [IO.File]::ReadAllText($resultFile)
    $result = $json | ConvertFrom-Json -AsHashtable
    $rows = @{}
    foreach ($row in [Text.Json.JsonDocument]::Parse($json).RootElement.GetProperty('cases').EnumerateArray()) { $rows[$row.GetProperty('id').GetString()] = $row }
    if ($result.cases.Count -ne $cases.Count + 3) { throw "Missing case results ($dir)." }
    $exampleResult = $result.cases | Where-Object id -CEQ $exampleCase.id
    $energy = $exampleResult.phases.assert[0].resultSummary
    $checks.Add([ordered]@{name='reusableXml'; result=$energy; matched=($exampleResult.status -ceq 'PASS' -and $energy.actual -eq 325.5 -and $energy.min -eq 0 -and $energy.max -eq 600 -and $energy.passed)})
    foreach ($name in 'legacyExact','legacyUnequal') {
        $legacy = $result.cases | Where-Object id -CEQ $name
        $matched = if ($name -ceq 'legacyExact') { $legacy.status -ceq 'PASS' } else { $legacy.status -ceq 'FAIL' -and $legacy.phases.assert[0].errorKind -ceq 'AssertionFailed' }
        $checks.Add([ordered]@{name=$name; status=$legacy.status; matched=$matched})
    }
    foreach ($case in $cases) {
        $got = $result.cases | Where-Object id -CEQ $case.name
        $step = $got.phases.assert[0]
        $summary = $step.resultSummary
        $status = switch ($case.expected) { PASS { 'PASS' }; AssertionFailed { 'FAIL' }; default { 'ERROR' } }
        $matched = $got.status -ceq $status -and $step.status -ceq $status
        if ($status -cne 'PASS') { $matched = $matched -and $step.errorKind -ceq $case.expected }
        if ($status -cne 'ERROR') {
            foreach ($key in 'actual','min','max','passed') { $matched = $matched -and $summary.Contains($key) }
            $matched = $matched -and $summary.passed -eq ($status -ceq 'PASS')
            if ($case.values) {
                $reportValues = $rows[$case.name].GetProperty('phases').GetProperty('assert')[0].GetProperty('resultSummary')
                $observed = foreach ($key in 'actual','min','max') { $reportValues.GetProperty($key).GetDecimal() }
                $wanted = foreach ($v in $case.values.Split(',')) { [decimal]::Parse($v,[Globalization.CultureInfo]::InvariantCulture) }
                $matched = $matched -and !(Compare-Object $observed $wanted -SyncWindow 0)
            }
        }
        $checks.Add([ordered]@{name=$case.name; expected=$case.expected; status=$got.status; errorKind=$step.errorKind; result=$summary; matched=[bool]$matched})
    }
    $wire = @(Get-Content -LiteralPath ($prefix + '.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
    $rangeWire = @($wire | Where-Object { $_.stepType -ceq 'AssertNumberInRange' -or $_.frameStep -match 'AssertNumberInRange' })
    $local = @($result.framePerformance.unmeasuredSteps | Where-Object { $_.stepType -ceq 'AssertNumberInRange' -and $_.reason -ceq 'controller_local_assertion' })
    $profilerActive = @($wire | Where-Object action -CEQ 'begin').Count -eq 1 -and @($wire | Where-Object action -CEQ 'end').Count -eq 1
    $rangeCases = @($cases.name) + $exampleCase.id
    $matched = $profilerActive -and !$rangeWire.Count -and !(Compare-Object @($rangeCases | Sort-Object) @($local.caseId | Sort-Object))
    $checks.Add([ordered]@{name='classification.frame'; matched=[bool]$matched; localSteps=$local.Count; rangeWireRequests=$rangeWire.Count; profilerActive=$profilerActive})
    $failed = @($checks | Where-Object { !$_.matched })
    $runner = if ($InProcessRunner) { 'PowerShell ' + $PSVersionTable.PSVersion + ' / ' + [Runtime.InteropServices.RuntimeInformation]::FrameworkDescription } else { 'Controller EXE / .NET Framework' }
    $report = [ordered]@{gameStarted=$false; source='production Controller XML runner with synthetic ReadProbe named-pipe replies'
        validator='Controller EXE / .NET Framework'; runner=$runner
        exampleValidated=$true; controller=$exe; controllerSha256=(Get-FileHash -LiteralPath $exe).Hash
        passed=$checks.Count-$failed.Count; total=$checks.Count; checks=$checks}
    [IO.File]::WriteAllText((Join-Path $dir 'summary.json'), ($report | ConvertTo-Json -Depth 10))
    Write-Host "E06 $($report.passed)/$($report.total)  $dir"
    if ($failed.Count) { throw "Unexpected outcomes: $($failed.name -join ', ')." }
} finally {
    [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
    Wait-Job $server -Timeout 8 | Out-Null
    if ($server.State -eq 'Running') { Stop-Job $server }
    try { Receive-Job $server | Out-Null } finally { Remove-Job $server }
}
