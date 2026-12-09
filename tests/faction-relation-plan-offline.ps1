#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$ReaderEvidence,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$readerPath = (Resolve-Path -LiteralPath $ReaderEvidence).Path
$reader = Get-Content -Raw -Encoding utf8 -LiteralPath $readerPath | ConvertFrom-Json -AsHashtable
if ($reader.gameStarted -ne $false -or $reader.error -or $reader.version -cne '1.7.5014 rev1195' -or
    $reader.gameSha256 -cne '11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124') {
    throw '需要通过验收的 Steam rev1195 离线 reader 报告。'
}
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('xml-' + [guid]::NewGuid().ToString('N')))).FullName
$examplePath = Join-Path $PSScriptRoot '../examples/testplans/faction-relation.xml'
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$cases = [Collections.Generic.List[object]]::new()
$requests = [Collections.Generic.List[object]]::new()
$readStep = 'ReadFactionRelation'

function New-Call([string]$Sample, [hashtable]$Changes = @{}, [string]$Remove = '') {
    $source = $reader.samples[$Sample]
    if (!$source) { throw "缺少原生采样 $Sample" }
    $receipt = $source + @{}
    foreach ($key in $Changes.Keys) { $receipt[$key] = $Changes[$key] }
    if ($Remove) { $receipt.Remove($Remove) }
    @{arguments=@{fromId=$source.fromId; toId=$source.toId}; receipt=$receipt}
}

function Read-Step($Call, [string]$Result = 'r') {
    '<ReadFactionRelation fromId="{0}" toId="{1}" result="{2}"/>' -f $Call.arguments.fromId,$Call.arguments.toId,$Result
}

function Add-Case([string]$Name, [string]$Body, [array]$Calls, [string]$Expected = 'PASS', [string]$Step = '') {
    $cases.Add(@{id=$Name; xml=('<TestCase id="{0}"><Act>{1}</Act></TestCase>' -f $Name,$Body)
        calls=$Calls; expected=$Expected; step=$Step})
    foreach ($call in $Calls) { $requests.Add($call) }
}

# 原样执行发布示例；每个结果名对应 reader 捕获的一次原生方向读数。
$example = ([xml][IO.File]::ReadAllText($examplePath)).TestPlan.TestCase
$exampleCalls = @($example.SelectNodes('.//ReadFactionRelation') | ForEach-Object { New-Call $_.result })
if (!$exampleCalls.Count) { throw '示例缺少派系读取。' }
$cases.Add(@{id=$example.id; xml=$example.OuterXml; calls=$exampleCalls; expected='PASS'})
foreach ($call in $exampleCalls) { $requests.Add($call) }

$forward = New-Call playerToFirst
$reverse = New-Call firstToPlayer
$domain = '<AssertSnapshotDomain before="$a" after="$b"/>'
$readForward = Read-Step $forward a
$refReverse = '<ReadFactionRelation fromId="$a.toId" toId="$a.fromId" result="b"/>'
Add-Case exactIdReferences ($readForward + $refReverse +
    '<AssertEquals actual="$b.fromId" expected="$a.toId"/><AssertEquals actual="$b.toId" expected="$a.fromId"/>') @($forward,$reverse)
foreach ($pair in @(
    @('samePair', (New-Call limited), 'PASS'),
    @('reversedPair', $reverse, 'AssertionFailed'),
    @('sameDefOtherId', (New-Call playerToSecond), 'AssertionFailed'),
    @('otherGame', (New-Call playerToFirst @{gameId=[guid]::NewGuid().ToString('N')}), 'AssertionFailed')
)) {
    Add-Case $pair[0] ($readForward + (Read-Step $pair[1] b) + $domain) @($forward,$pair[1]) $pair[2] AssertSnapshotDomain
}
foreach ($value in '$a.fromId','$a.baseGoodwill','$a.kind') {
    $body = $readForward + ('<ReadFactionRelation fromId="Faction_1" toId="{0}" result="invalid"/>' -f $value)
    Add-Case ('invalidResolved_' + $value.Substring(3)) $body @($forward) TestPlanStepError $readStep
}

$thirdParty = @(New-Call thirdPartyBefore; New-Call thirdPartyIncrease; New-Call atThreshold; New-Call atCap)
$body = ($thirdParty | ForEach-Object -Begin { $i = 0 } -Process { Read-Step $_ ('s' + $i++) }) -join ''
$body += '<AssertSnapshotDomain before="$s0" after="$s1"/><AssertSnapshotDomain before="$s1" after="$s2"/><AssertSnapshotDomain before="$s2" after="$s3"/>'
$body += '<AssertEquals actual="$s0.goodwill" expected="60"/><AssertEquals actual="$s1.goodwill" expected="70"/>'
$body += '<AssertEquals actual="$s1.kind" expected="Neutral"/><AssertEquals actual="$s2.goodwill" expected="75"/>'
$body += '<AssertEquals actual="$s2.kind" expected="Ally"/><AssertEquals actual="$s3.kind" expected="Ally"/>'
$body += '<AssertNumberInRange actual="$s3.goodwill" min="100" max="100"/>'
Add-Case thirdPartyThresholdAndCap $body $thirdParty
$increased = New-Call afterGift
Add-Case playerIncreaseBeforeAlliance ($readForward + (Read-Step $increased b) + $domain +
    '<AssertEquals actual="$a.goodwill" expected="60"/><AssertEquals actual="$b.goodwill" expected="70"/><AssertEquals actual="$b.kind" expected="Neutral"/>') @($forward,$increased)
$limited = New-Call limited
Add-Case effectiveBelowBase ((Read-Step $limited) + '<AssertEquals actual="$r.baseGoodwill" expected="60"/><AssertEquals actual="$r.goodwill" expected="40"/>') @($limited)
$uncached = New-Call uncached
Add-Case unknownEffective ((Read-Step $uncached) + '<AssertEquals actual="$r.goodwillState" expected="uncached"/><AssertEquals actual="$r.goodwill" expected="null"/>') @($uncached)
Add-Case unknownIsNotZero ((Read-Step $uncached) + '<AssertEquals actual="$r.goodwill" expected="0"/>') @($uncached) AssertionFailed AssertEquals
$permanent = New-Call permanent
Add-Case immutable ((Read-Step $permanent) + '<AssertFalse value="$r.canIncrease"/><AssertFalse value="$r.canDecrease"/><AssertEquals actual="$r.kind" expected="Hostile"/>') @($permanent)
$settlement = New-Call attackedSettlement
Add-Case onlyIncreaseBlocked ((Read-Step $settlement) + '<AssertFalse value="$r.canIncrease"/><AssertTrue value="$r.canDecrease"/>') @($settlement)
foreach ($item in @(
    @('missingFrom','Faction_666','Faction_2'), @('missingTo','Faction_1','Faction_666'),
    @('ambiguousFrom','Faction_2','Faction_1'), @('ambiguousTo','Faction_1','Faction_2'),
    @('missingEdge','Faction_2','Faction_1'), @('duplicateEdge','Faction_2','Faction_1')
)) {
    $message = $reader.rejections[$item[0]]
    if (!$message) { throw "缺少原生诊断 $($item[0])" }
    $call = @{arguments=@{fromId=$item[1]; toId=$item[2]}; error=$message}
    Add-Case $item[0] (Read-Step $call) @($call) ToolCallFailed $readStep
}

# 逐次篡改单项；包含调换双方、同 Def 替身和将“未知”伪装成已知数值。
$changes = [ordered]@{
    reversedReceipt=@{fromId=$forward.arguments.toId; toId=$forward.arguments.fromId}
    sameDefTarget=@{toId=(New-Call playerToSecond).arguments.toId}
    wrongDirection=@{direction='incoming'}; unsupportedKind=@{kind='Friendly'}
    outOfRangeHigh=@{baseGoodwill=101}; outOfRangeLow=@{baseGoodwill=-101}
    fractionalBase=@{baseGoodwill=0.5}; textBase=@{baseGoodwill='0'}
    knownWithoutValue=@{goodwillState='known'; goodwill=$null}
    uncachedWithValue=@{goodwillState='uncached'; goodwill=0}
    textGoodwill=@{goodwillState='known'; goodwill='0'}
    effectiveAboveBase=@{goodwillState='known'; baseGoodwill=60; goodwill=61}
    increaseWithoutDecrease=@{canIncrease=$true; canDecrease=$false}
    unknownState=@{goodwillState='inferred'}; unknownOutcome=@{state='absent'}
    wrongGame=@{gameId=[guid]::Empty.ToString('N')}; badTick=@{gameTick=-1}
    mutableReceipt=@{readOnly=$false}; failure=@{success=$false}
    unknownIncrease=@{canIncrease=$null}; textDecrease=@{canDecrease='false'}
}
foreach ($key in $changes.Keys) {
    $call = New-Call playerToFirst $changes[$key]
    Add-Case $key (Read-Step $call) @($call) SemanticVerificationFailed $readStep
}
foreach ($field in 'fromId','toId','direction','kind','baseGoodwill','goodwill','goodwillState','canIncrease','canDecrease') {
    $call = New-Call playerToFirst -Remove $field
    Add-Case ('missing_' + $field) (Read-Step $call) @($call) SemanticVerificationFailed $readStep
}

$plan = Join-Path $dir 'plan.xml'
[IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false">{0}</TestPlan>' -f ($cases.xml -join [Environment]::NewLine)))
function Invoke-Controller([string[]]$Argv, [string]$Log) {
    $saved = [Console]::Out
    $writer = [IO.StreamWriter]::new((Join-Path $dir $Log))
    try { [Console]::SetOut($writer); $entry.Invoke($null,(,$Argv)) }
    finally { [Console]::SetOut($saved); $writer.Dispose() }
}
foreach ($path in $plan,$examplePath) {
    if ((Invoke-Controller @('test-plan-validate','--file',$path) ('validate-' + [IO.Path]::GetFileName($path) + '.json')) -ne 0) {
        throw "XML 校验失败 $path"
    }
}
$invalid = [ordered]@{
    missingFrom='toId="Faction_2" result="r"'; missingTo='fromId="Faction_1" result="r"'
    missingResult='fromId="Faction_1" toId="Faction_2"'; sameId='fromId="Faction_1" toId="Faction_1" result="r"'
    nameInsteadOfId='fromId="Outlander" toId="Faction_1" result="r"'
    defInsteadOfId='fromId="Faction_1" toId="OutlanderCivil" result="r"'
    leadingZero='fromId="Faction_01" toId="Faction_2" result="r"'
    extraMutation='fromId="Faction_1" toId="Faction_2" goodwill="99" result="r"'
}
foreach ($key in $invalid.Keys) {
    $path = Join-Path $dir ("invalid-$key.xml")
    [IO.File]::WriteAllText($path, ('<TestPlan version="1"><TestCase id="invalid"><Act><ReadFactionRelation {0}/></Act></TestCase></TestPlan>' -f $invalid[$key]))
    $log = "invalid-$key.json"
    if ((Invoke-Controller @('test-plan-validate','--file',$path) $log) -ne 2 -or
        (Get-Content -LiteralPath (Join-Path $dir $log) -Raw | ConvertFrom-Json).errorKind -cne 'TestPlanValidationError') {
        throw "非法 XML 未按预期拒绝 $key"
    }
}

$prefix = Join-Path $dir 'fixture'
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$server = Start-ThreadJob -ArgumentList $helper,$prefix,$requests -ScriptBlock {
    param($helper,$prefix,$requests)
    $ErrorActionPreference = 'Stop'
    . $helper
    $tool = 'rimautotest/read_faction_relation'
    $names = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info',$tool)
    $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; currentMapId='Map_17'; mapCount=1}
    Initialize-AgentFixture $prefix
    $index = 0
    while ($pipe = Wait-AgentFixtureConnection) {
        try {
            $req = Read-AgentFixtureRequest $pipe
            if (!$req) { continue }
            if ($req.command -ceq 'tools.list') { Send-AgentFixtureResult $pipe $req.requestId $names; continue }
            switch ($req.call.name) {
                'harness/get_status' { $reply = @{success=$true; state=$state} }
                'harness/list_logs' { $reply = @{success=$true; logs=@()} }
                'harness/list_operations' { $reply = @{success=$true; operations=@()} }
                'rimworld/get_game_info' { $reply = @{success=$true; state=$state; ticksGame=$requests[0].receipt.gameTick} }
                $tool {
                    $call = $requests[$index++]
                    $actual = [System.Text.Json.Nodes.JsonNode]::Parse($req.args.argumentsJson)
                    $want = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -InputObject $call.arguments))
                    if (!([System.Text.Json.Nodes.JsonNode]::DeepEquals($actual,$want))) { throw "调用 $index 参数不符，预期 $want，实际 $actual" }
                    if ($call.error) { Send-AgentFixtureError $pipe $req.requestId $call.error }
                    else { $reply = $call.receipt }
                }
                default { throw "非预期工具 $($req.call.name)" }
            }
            if ($req.call.name -cne $tool -or !$call.error) { Send-AgentFixtureResult $pipe $req.requestId $reply }
        } finally { $pipe.Dispose() }
    }
    if ($index -ne $requests.Count) { throw "回放了 $index/$($requests.Count) 条原生调用。" }
}
try {
    $deadline = [datetime]::UtcNow.AddSeconds(15)
    while (!(Test-Path -LiteralPath ($prefix + '.ready'))) {
        if ($server.State -in 'Completed','Failed' -or [datetime]::UtcNow -gt $deadline) { throw '离线管道未就绪。' }
        Start-Sleep -Milliseconds 50
    }
    if ((Invoke-Controller @('--run-dir',$dir,'--connect-timeout','3','--request-timeout','5','test-plan','--file',$plan) 'console.json') -ne 2) {
        throw "含预期失败的计划应返回 2。详见 $dir"
    }
} finally {
    [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
    Wait-Job $server -Timeout 8 | Out-Null
    if ($server.State -eq 'Running') { Stop-Job $server }
    try { Receive-Job $server | Out-Null } finally { Remove-Job $server }
}
$result = Get-Content -LiteralPath (Join-Path $dir 'TestPlanResult.json') -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
if ($result.cases.Count -ne $cases.Count) { throw "计划执行的用例数不符。详见 $dir" }
$checks = for ($i = 0; $i -lt $cases.Count; $i++) {
    $want = $cases[$i]
    $got = $result.cases[$i]
    $steps = $got.phases.arrange + $got.phases.act + $got.phases.assert + $got.phases.cleanup
    $errors = @($steps | Where-Object status -in 'FAIL','ERROR')
    $status = switch ($want.expected) { 'PASS' { 'PASS' } 'AssertionFailed' { 'FAIL' } default { 'ERROR' } }
    $ok = $got.id -ceq $want.id -and $got.status -ceq $status -and
        (($status -ceq 'PASS' -and $errors.Count -eq 0) -or
        ($errors.Count -eq 1 -and $errors[0].errorKind -ceq $want.expected -and $errors[0].element -ceq $want.step))
    # 每次已派发读取的报告摘要都须保留完整回执，包括语义校验失败时的原始字段。
    $reads = @($steps | Where-Object { $_.element -ceq $readStep -and $_.errorKind -cne 'TestPlanStepError' })
    if ($reads.Count -ne $want.calls.Count) { $ok = $false }
    for ($j = 0; $j -lt $reads.Count; $j++) {
        $call = $want.calls[$j]
        if ($call.error) {
            if (!$reads[$j].message.Contains($call.error)) { $ok = $false }
            continue
        }
        $actual = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Depth 20 -InputObject $reads[$j].resultSummary))
        $expected = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Depth 20 -InputObject $call.receipt))
        if (!([System.Text.Json.Nodes.JsonNode]::DeepEquals($actual,$expected))) { $ok = $false }
    }
    [ordered]@{id=$want.id; expected=$want.expected; status=$got.status; errors=$errors.errorKind; matched=$ok}
}
$failed = @($checks | Where-Object { !$_.matched })
$summary = [ordered]@{source='生产 Controller CLI 命名管道回放离线 Core 回执'; gameStarted=$false
    version=$reader.version; gameSha256=$reader.gameSha256; coreSha256=$reader.coreSha256
    readerSha256=(Get-FileHash -LiteralPath $readerPath).Hash; controllerSha256=(Get-FileHash -LiteralPath $exe).Hash
    schemaRejected=@($invalid.Keys); calls=$requests.Count; passed=$checks.Count-$failed.Count; total=$checks.Count; checks=$checks}
[IO.File]::WriteAllText((Join-Path $dir 'summary.json'), (ConvertTo-Json -Depth 10 -InputObject $summary))
if ($failed.Count) { throw "结果不符 $($failed.id -join ', ')，详见 $dir" }
Write-Output "N11 XML $($summary.passed)/$($summary.total)，非法 XML $($invalid.Count)/$($invalid.Count)。$dir"
