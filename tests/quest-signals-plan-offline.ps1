#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ReaderEvidence,
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$readerPath = (Resolve-Path -LiteralPath $ReaderEvidence).Path
$reader = Get-Content -LiteralPath $readerPath -Encoding utf8 -Raw | ConvertFrom-Json -AsHashtable
$intervals = $reader.intervals
if ($reader.gameStarted -ne $false -or !$intervals.ordered.end) { throw '缺少离线订阅及关闭回执。' }
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('xml-' + [guid]::NewGuid().ToString('N')))).FullName
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$cases = [Collections.Generic.List[object]]::new()
$requests = [Collections.Generic.List[object]]::new()

function Copy-Receipt($Receipt) {
    ConvertFrom-Json -AsHashtable -InputObject (ConvertTo-Json -Depth 25 -Compress -InputObject $Receipt)
}
function Add-Request([string]$Tool, $Arguments, $Receipt) {
    $requests.Add(@{tool=('rimautotest/' + $Tool + '_quest_signals'); arguments=$Arguments; receipt=$Receipt})
}
function Add-Case([string]$Name, [string]$Sample, [string]$Assertion = '', [string]$Expected = 'PASS',
                  [scriptblock]$Corrupt, [switch]$Close, [string]$ExpectedStep = '', [string]$ReadCursor = '$start.cursor',
                  [switch]$FromSnapshot, [switch]$ReadAfterClose) {
    $scope = $intervals[$Sample]
    if (!$scope.begin -or !$scope.read) { throw "缺少订阅读数 $Sample" }
    $questId = $scope.begin.baseline.questId
    $tag = $scope.begin.baseline.tag
    $selector = $questId
    $argsBegin = @{questId=$questId; tag=$tag}
    $setup = ''
    if ($FromSnapshot) {
        $snap = $reader.questSnapshot
        if ($snap.questId -ne $questId -or $snap.gameId -cne $scope.begin.baseline.gameId -or $snap.entries.Length -ne 1) { throw '真实任务快照与订阅不匹配。' }
        $setup = '<SnapshotQuests questId="{0}" limit="{1}" result="quests"/>' -f $questId,$snap.limit
        $requests.Add(@{tool='rimautotest/snapshot_quests'; arguments=@{questId=$questId;limit=$snap.limit}; receipt=$snap})
        $selector = '$quests.questId'
        $argsBegin.expectedGameId = $snap.gameId
    }
    $begin = $setup + ('<BeginQuestSignals questId="{0}" tag="{1}" result="start"/>' -f $selector,([Security.SecurityElement]::Escape($tag)))
    $read = '<ReadQuestSignals cursor="{0}" result="window"/>' -f $ReadCursor
    Add-Request begin $argsBegin $scope.begin
    $reply = Copy-Receipt $scope.read
    if ($Corrupt) { & $Corrupt $reply }
    if ($ReadCursor -ceq '$start.cursor') { Add-Request read @{cursor=$scope.begin.cursor} $reply }
    if ($ReadAfterClose) {
        Add-Request end @{cursor=$scope.read.cursor} $scope.end
        $read += '<EndQuestSignals cursor="$window.cursor" result="closed"/><ReadQuestSignals cursor="$start.cursor" result="stale"/>'
    }
    $assert = if ($Assertion) { '<Assert>' + $Assertion + '</Assert>' }
    $cleanup = if ($Close) {
        Add-Request end @{cursor=$scope.read.cursor} $scope.end
        '<Cleanup><EndQuestSignals cursor="$window.cursor" result="closed"/></Cleanup>'
    }
    $xml = '<TestCase id="Signal.{0}"><Arrange>{1}</Arrange><Act>{2}</Act>{3}{4}</TestCase>' -f $Name,$begin,$read,$assert,$cleanup
    $cases.Add(@{id=('Signal.' + $Name); xml=$xml; expected=$Expected; step=$ExpectedStep; begin=$scope.begin; read=$reply; end=$(if ($Close -or $ReadAfterClose) { $scope.end })})
}

$select = '<SelectQuestSignal interval="$window" sequence="1" result="first"/>'
$again = $select.Replace('sequence="1"', 'sequence="2"').Replace('result="first"', 'result="second"')
$part = @($intervals.ordered.read.events[0].parts | Where-Object status -CEQ 'returned' | Select-Object -First 1)
if ($part.Count -ne 1) { throw '两次同标签样本缺少已返回的 part。' }
$pickPart = '<SelectQuestSignalPart event="$first" ordinal="{0}" result="selected"/>' -f $part[0].ordinal
$partType = [Security.SecurityElement]::Escape($part[0].partType)
$both = $select + $again + $pickPart + '<AssertEquals actual="$window.count" expected="2"/>' +
    '<AssertEquals actual="$first.tag" expected="$second.tag"/><AssertEquals actual="$first.gameTick" expected="$second.gameTick"/>' +
    '<AssertEquals actual="$first.sequence" expected="1"/><AssertEquals actual="$second.sequence" expected="2"/>' +
    '<AssertEquals actual="$first.route" expected="qualified"/><AssertEquals actual="$first.receiverStatus" expected="returned"/>' +
    '<AssertEquals actual="$first.questId" expected="$start.baseline.questId"/><AssertEquals actual="$window.beforeBaselineKnown" expected="false"/>' +
    ('<AssertEquals actual="$selected.partType" expected="{0}"/><AssertEquals actual="$selected.status" expected="returned"/>' -f $partType)
Add-Case 'ordered' 'ordered' $both -Close
Add-Case 'questSnapshotReference' 'ordered' $both -FromSnapshot
$globalAssertions = $select + '<AssertEquals actual="$first.global" expected="true"/><AssertEquals actual="$first.route" expected="qualified"/><AssertEquals actual="$first.questId" expected="$start.baseline.questId"/>'
if ($intervals.global.begin.baseline.questId -eq $intervals.globalOther.begin.baseline.questId) { throw '全局信号需要两个不同任务的实际接收回执。' }
Add-Case 'global' 'global' $globalAssertions
Add-Case 'globalOther' 'globalOther' $globalAssertions
Add-Case 'wrongPrefix' 'wrongPrefix' ($select + '<AssertEquals actual="$window.count" expected="0"/><AssertEquals actual="$first.global" expected="false"/><AssertEquals actual="$first.route" expected="wrongPrefix"/>')
Add-Case 'receiverException' 'exception' ($select + '<AssertEquals actual="$first.receiverStatus" expected="threw"/><AssertEquals actual="$first.exceptionType" expected="System.NullReferenceException"/>')
Add-Case 'receiverAfterException' 'afterReceiverException' ($select + '<AssertEquals actual="$first.route" expected="qualified"/><AssertEquals actual="$first.receiverStatus" expected="returned"/>')
$modes = $select + '<SelectQuestSignalPart event="$first" ordinal="0" result="notAccepted"/><SelectQuestSignalPart event="$first" ordinal="1" result="ongoing"/>'
Add-Case 'beforeAccept' 'beforeAccept' ($modes + '<AssertEquals actual="$notAccepted.status" expected="returned"/><AssertEquals actual="$ongoing.status" expected="filtered"/>')
Add-Case 'afterAccept' 'afterAccept' ($modes + '<AssertEquals actual="$notAccepted.status" expected="filtered"/><AssertEquals actual="$ongoing.status" expected="returned"/>')
Add-Case 'caughtPartException' 'partException' ($select + '<SelectQuestSignalPart event="$first" ordinal="3" result="bad"/><SelectQuestSignalPart event="$first" ordinal="4" result="nextPart"/>' +
    '<AssertEquals actual="$bad.status" expected="threw"/><AssertEquals actual="$nextPart.status" expected="returned"/><AssertEquals actual="$first.receiverStatus" expected="returned"/>')
Add-Case 'empty' 'newGame' '<AssertEquals actual="$window.count" expected="0"/><AssertEquals actual="$window.complete" expected="true"/><AssertEquals actual="$window.beforeBaselineKnown" expected="false"/>'
Add-Case 'wrongExpectation' 'ordered' ($select + $pickPart + '<AssertEquals actual="$selected.status" expected="filtered"/>') 'AssertionFailed' -ExpectedStep 'AssertEquals'
Add-Case 'beginUsedAsInterval' 'ordered' $select.Replace('interval="$window"', 'interval="$start"') 'TestPlanStepError' -ExpectedStep 'SelectQuestSignal'
Add-Case 'intervalUsedAsEvent' 'ordered' $pickPart.Replace('event="$first"', 'event="$window"') 'TestPlanStepError' -ExpectedStep 'SelectQuestSignalPart'
Add-Case 'baselineUsedAsCursor' 'ordered' '' 'TestPlanStepError' -ReadCursor '$start.baseline' -ExpectedStep 'ReadQuestSignals'
Add-Case 'closedCursor' 'ordered' '' 'TestPlanStepError' -ReadAfterClose -ExpectedStep 'ReadQuestSignals'
Add-Case 'overflow' 'overflow' '' 'SemanticVerificationFailed' -ExpectedStep 'ReadQuestSignals'
Add-Case 'hookGap' 'hookGap' '' 'SemanticVerificationFailed' -ExpectedStep 'ReadQuestSignals'
# 错前缀伪报合格时也同步伪造条数，排除仅靠条数矛盾拦下的情况。
Add-Case 'foreignPrefixCountedAsQualified' 'wrongPrefix' '' 'SemanticVerificationFailed' {
    param($r)
    $r.events[0].route = 'qualified'
    $r['count'] = 1
} -ExpectedStep 'ReadQuestSignals'

# 每个负控只替换一处字段，基线、请求参数和其他回执均来自同一个生产样本。
$mutations = [ordered]@{
    otherGame = {param($r) $r.baseline.gameId = [guid]::NewGuid().ToString('N')}
    otherQuest = {param($r) $r.events[0].questId++}
    adjacentTag = {param($r) $r.events[0].tag += '.Adjacent'}
    reusedSequence = {param($r) $r.events[1].sequence = $r.events[0].sequence}
    foreignCursor = {param($r) $r.after.epoch = [guid]::NewGuid().ToString('N')}
    wrongCount = {param($r) $r['count'] = 1}
    guessedHistory = {param($r) $r.beforeBaselineKnown = $true}
    lostException = {param($r) $r.events[0].Remove('exceptionType')}
    unknownStatus = {param($r) $r.events[0].parts[0].status = 'spawnedSite'}
    negativeOrdinal = {param($r) $r.events[0].parts[0].ordinal = -1}
    missingType = {param($r) $r.events[0].parts[0].Remove('partType')}
}
foreach ($change in $mutations.GetEnumerator()) {
    Add-Case $change.Key 'ordered' '' 'SemanticVerificationFailed' $change.Value -ExpectedStep 'ReadQuestSignals'
}
$badEpoch = Copy-Receipt $intervals.ordered.begin
$badEpoch.after.epoch = $badEpoch.cursor.epoch = 'not-a-guid'
$scope = $badEpoch.baseline
$badBegin = '<TestCase id="Signal.invalidEpoch"><Act><BeginQuestSignals questId="{0}" tag="{1}" result="start"/></Act></TestCase>' -f $scope.questId,([Security.SecurityElement]::Escape($scope.tag))
$cases.Add(@{id='Signal.invalidEpoch'; xml=$badBegin; expected='SemanticVerificationFailed'; step='BeginQuestSignals'; begin=$badEpoch})
Add-Request begin @{questId=$scope.questId; tag=$scope.tag} $badEpoch

function Invoke-Controller([string[]]$Argv, [string]$Log) {
    $saved = [Console]::Out
    $writer = [IO.StreamWriter]::new((Join-Path $dir $Log))
    try { [Console]::SetOut($writer); $entry.Invoke($null,(,$Argv)) }
    finally { [Console]::SetOut($saved); $writer.Dispose() }
}
$plan = Join-Path $dir 'plan.xml'
$example = (Resolve-Path (Join-Path $PSScriptRoot '../examples/testplans/quest-signals.xml')).Path
[IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false">{0}</TestPlan>' -f ($cases.xml -join [Environment]::NewLine)))
foreach ($path in $example,$plan) {
    if ((Invoke-Controller @('test-plan-validate','--file',$path) ('validate-' + [IO.Path]::GetFileName($path) + '.json')) -ne 0) {
        throw "计划校验失败 $path"
    }
}
$invalid = [ordered]@{
    noTag = '<BeginQuestSignals questId="17" result="start"/>'
    signalArgs = '<BeginQuestSignals questId="17" tag="Exact" args="pawn" result="start"/>'
    noQuest = '<BeginQuestSignals tag="Exact" result="start"/>'
    literalCursor = '<ReadQuestSignals cursor="guessed" result="window"/>'
    missingResult = '<BeginQuestSignals questId="17" tag="Exact"/>'
}
foreach ($pair in $invalid.GetEnumerator()) {
    $path = Join-Path $dir ('invalid-' + $pair.Key + '.xml')
    [IO.File]::WriteAllText($path, ('<TestPlan version="1"><TestCase id="Invalid"><Act>{0}</Act></TestCase></TestPlan>' -f $pair.Value))
    $log = 'invalid-' + $pair.Key + '.json'
    if ((Invoke-Controller @('test-plan-validate','--file',$path) $log) -ne 2 -or
        (Get-Content -LiteralPath (Join-Path $dir $log) -Raw -Encoding utf8 | ConvertFrom-Json).errorKind -cne 'TestPlanValidationError') {
        throw "未正确拒绝非法 XML $($pair.Key)"
    }
}

# 只替换 IPC 对端。逐次核对生产 Controller 实际发出的工具名、参数、数量、顺序，先于回复验明游标。
function Invoke-Replay([string]$dir, [string]$plan, $requests, [int]$expectedCode, [int]$initialTick) {
    $prefix = Join-Path $dir 'fixture'
    $helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    $server = Start-ThreadJob -ArgumentList $helper,$prefix,$requests,$initialTick -ScriptBlock {
        param($helper,$prefix,$requests,$initialTick)
        $ErrorActionPreference = 'Stop'
        . $helper
        $tools = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info',
            'rimautotest/begin_quest_signals','rimautotest/read_quest_signals','rimautotest/end_quest_signals','rimautotest/snapshot_quests',
            'rimworld/pause_game','rimworld/step_game_ticks')
        $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; currentMapId='Map_1'; mapCount=1}
        Initialize-AgentFixture $prefix
        $index = 0
        while ($pipe = Wait-AgentFixtureConnection) {
            try {
                $req = Read-AgentFixtureRequest $pipe
                if (!$req) { continue }
                if ($req.command -ceq 'tools.list') { Send-AgentFixtureResult $pipe $req.requestId $tools; continue }
                switch ($req.call.name) {
                    'harness/get_status' { $reply = @{success=$true; state=$state} }
                    'harness/list_logs' { $reply = @{success=$true; logs=@()} }
                    'harness/list_operations' { $reply = @{success=$true; operations=@()} }
                    'rimworld/get_game_info' { $reply = @{success=$true; state=$state; ticksGame=$initialTick} }
                    default {
                        $call = $requests[$index++]
                        if (!$call -or $req.call.name -cne $call.tool) { throw "第 $index 次调用工具名不符 $($req.call.name)" }
                        $actual = [System.Text.Json.Nodes.JsonNode]::Parse($req.args.argumentsJson)
                        $wanted = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Compress -Depth 10 -InputObject $call.arguments))
                        if (!([System.Text.Json.Nodes.JsonNode]::DeepEquals($actual,$wanted))) { throw "第 $index 次调用参数不符 $actual" }
                        $reply = $call.receipt
                        if ($call.tool -ceq 'rimworld/step_game_ticks') { $initialTick += $call.arguments.ticks }
                    }
                }
                Send-AgentFixtureResult $pipe $req.requestId $reply
            } finally { $pipe.Dispose() }
        }
        if ($index -ne $requests.Count) { throw "实际调用 $index/$($requests.Count) 次。" }
    }
    try {
        $deadline = [datetime]::UtcNow.AddSeconds(15)
        while (!(Test-Path -LiteralPath ($prefix + '.ready'))) {
            if ($server.State -in 'Completed','Failed' -or [datetime]::UtcNow -gt $deadline) { throw '离线管道未就绪。' }
            Start-Sleep -Milliseconds 50
        }
        $code = Invoke-Controller @('--run-dir',$dir,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan) 'console.json'
        $result = Get-Content -LiteralPath (Join-Path $dir 'TestPlanResult.json') -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
        if ($code -ne $expectedCode) { throw "计划退出码 $code，期望 $expectedCode，详见 $dir" }
        return $result
    } finally {
        [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
        Wait-Job $server -Timeout 8 | Out-Null
        if ($server.State -eq 'Running') { Stop-Job $server }
        try { Receive-Job $server | Out-Null } finally { Remove-Job $server }
    }
}

$exampleDir = [IO.Directory]::CreateDirectory((Join-Path $dir 'example')).FullName
$sample = $intervals.example
if (!$sample.begin -or !$sample.end -or $sample.read.cursor.ticksGame -ne ($sample.begin.cursor.ticksGame + 1)) { throw '缺少发布示例的下一 tick 原生回执。' }
$scope = $sample.begin.baseline
$exampleRequests = @(
    @{tool='rimautotest/begin_quest_signals';arguments=@{questId=$scope.questId;tag=$scope.tag};receipt=$sample.begin}
    @{tool='rimworld/pause_game';arguments=@{pause=$true};receipt=@{success=$true;paused=$true}}
    @{tool='rimworld/step_game_ticks';arguments=@{ticks=1};receipt=@{success=$true;advancedTicks=1}}
    @{tool='rimautotest/read_quest_signals';arguments=@{cursor=$sample.begin.cursor};receipt=$sample.read}
    @{tool='rimautotest/end_quest_signals';arguments=@{cursor=$sample.begin.cursor};receipt=$sample.end}
)
$exampleResult = Invoke-Replay $exampleDir $example $exampleRequests 0 $scope.gameTick
if ($exampleResult.summary.pass -ne 1 -or $exampleResult.summary.total -ne 1 -or $exampleResult.cases[0].cleanupStatus -cne 'PASS') { throw '发布示例未完整通过。' }
$result = Invoke-Replay $dir $plan $requests 2 100
if ($result.cases.Count -ne $cases.Count) { throw "执行 $($result.cases.Count)/$($cases.Count) 项，详见 $dir" }
$checks = for ($i = 0; $i -lt $cases.Count; $i++) {
    $want = $cases[$i]
    $got = $result.cases[$i]
    $steps = $got.phases.arrange + $got.phases.act + $got.phases.assert + $got.phases.cleanup
    $errors = @($steps | Where-Object status -in 'FAIL','ERROR')
    $status = switch ($want.expected) { 'PASS' {'PASS'}; 'AssertionFailed' {'FAIL'}; default {'ERROR'} }
    $matched = $got.id -ceq $want.id -and $got.status -ceq $status -and
        (($status -ceq 'PASS' -and !$errors.Count) -or ($errors.Count -eq 1 -and $errors[0].errorKind -ceq $want.expected -and $errors[0].element -ceq $want.step))
    if ($want.id -ceq 'Signal.closedCursor') {
        $details = $errors[0].resultSummary
        $matched = $matched -and $details.issue -ceq 'StaleQuestSignalCursor' -and
            $details.after.epoch -ceq $want.begin.cursor.epoch -and $details.after.sequence -eq 0
    }
    foreach ($step in $steps) {
        $receipt = switch ($step.element) {
            BeginQuestSignals { $want.begin }
            ReadQuestSignals { if ($step.status -ceq 'PASS' -or $step.errorKind -ceq 'SemanticVerificationFailed') { $want.read } }
            EndQuestSignals { $want.end }
        }
        if ($receipt) {
            $actual = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Depth 25 -InputObject $step.resultSummary))
            $expected = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Depth 25 -InputObject $receipt))
            if (!([System.Text.Json.Nodes.JsonNode]::DeepEquals($actual,$expected))) { $matched = $false }
        }
    }
    [ordered]@{id=$want.id; expected=$want.expected; status=$got.status; error=$errors.errorKind; matched=$matched}
}
$failed = @($checks | Where-Object { !$_.matched })
$summary = [ordered]@{source='production Controller CLI / named-pipe replay of Core receipts'; gameStarted=$false;
    version=$reader.version; gameSha256=$reader.gameSha256; coreSha256=$reader.coreSha256;
    controllerSha256=(Get-FileHash -LiteralPath $exe).Hash; readerSha256=(Get-FileHash -LiteralPath $readerPath).Hash;
    example='examples/testplans/quest-signals.xml'; exampleResult='example/TestPlanResult.json'; exampleClock='simulated'; invalidXmlRejected=@($invalid.Keys);
    passed=$checks.Count-$failed.Count; total=$checks.Count; checks=$checks}
[IO.File]::WriteAllText((Join-Path $dir 'summary.json'), (ConvertTo-Json -InputObject $summary -Depth 12))
if ($failed.Count) { throw "结果不符 $($failed.id -join ', ')，详见 $dir" }
Write-Output "N14 XML $($summary.passed)/$($summary.total)，非法 XML $($invalid.Count)/$($invalid.Count)。$dir"
