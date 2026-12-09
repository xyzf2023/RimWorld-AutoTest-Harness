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
    throw '需要 Steam rev1195 的 Core 离线回执。'
}
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('xml-' + [guid]::NewGuid().ToString('N')))).FullName
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$cases = [Collections.Generic.List[object]]::new()
$requests = [Collections.Generic.List[object]]::new()
$examplePath = Join-Path $PSScriptRoot '../examples/testplans/direct-pawn-relations.xml'
$readStep = 'ReadDirectPawnRelations'
$assertStep = 'AssertDirectPawnRelations'

function New-Call([string]$Sample, [scriptblock]$Change) {
    $source = $reader.samples[$Sample]
    if (!$source) { throw "Core 报告缺少 $Sample" }
    $arguments = @{pawnId=$source.pawnId; limit=$source.limit}
    foreach ($key in 'otherPawnId','defName') {
        if ($null -ne $source[$key]) { $arguments[$key] = $source[$key] }
    }
    $reply = ConvertFrom-Json -AsHashtable -InputObject (ConvertTo-Json -Depth 12 -InputObject $source)
    if ($Change) { & $Change $reply }
    @{arguments=$arguments; receipt=$reply}
}

function Read-Step($Call, [string]$Result) {
    $attrs = foreach ($pair in $Call.arguments.GetEnumerator()) { '{0}="{1}"' -f $pair.Key,$pair.Value }
    '<ReadDirectPawnRelations {0} result="{1}"/>' -f ($attrs -join ' '),$Result
}
function Add-Case([string]$Name, $Call, [string]$Assertion='', [string]$Expected='PASS', [string]$Step='', $Prior) {
    $reads = @()
    $calls = @()
    if ($Prior) { $reads += Read-Step $Prior before; $calls += $Prior }
    $reads += Read-Step $Call r
    $calls += $Call
    $assert = if ($Assertion) { '<Assert>' + $Assertion + '</Assert>' }
    $xml = '<TestCase id="{0}"><Act>{1}</Act>{2}</TestCase>' -f $Name,($reads -join ''),$assert
    $cases.Add(@{id=$Name; xml=$xml; calls=$calls; expected=$Expected; step=$Step})
    foreach ($item in $calls) { $requests.Add($item) }
}

function Assert-Rows($Rows) {
    $json = ConvertTo-Json -Depth 6 -Compress -InputObject $Rows
    '<AssertDirectPawnRelations actual="$r" expected="{0}"/>' -f [Security.SecurityElement]::Escape($json)
}

# 用发布示例的原文走生产 XML 入口，逐次核对双方对象的方向和筛选参数。
$example = ([xml][IO.File]::ReadAllText($examplePath)).TestPlan.TestCase
$exampleCalls = @('spouseForward','spouseReverse','parentForward','parentReverse','sameNameMiss' | ForEach-Object { New-Call $_ })
$cases.Add(@{id=$example.id; xml=$example.OuterXml; calls=$exampleCalls; expected='PASS'})
foreach ($call in $exampleCalls) { $requests.Add($call) }
$all = New-Call all
$reordered = @($all.receipt.entries)
[array]::Reverse($reordered)
Add-Case reordered $all (Assert-Rows $reordered)
Add-Case completeEmpty (New-Call empty) (Assert-Rows @())
# 期望行的源与对方都匹配该次查询，唯独实际 tracker 没有这条边。
foreach ($pair in @(@('parentReverse','parentForward'), @('sameNameMiss','spouseForward'), @('missingMirror','spouseReverse'))) {
    $call = New-Call $pair[0]
    $phantom = (New-Call $pair[1]).receipt.entries
    $phantom[0].pawnId = $call.arguments.pawnId
    $phantom[0].otherPawnId = $call.arguments.otherPawnId
    Add-Case ('phantom_' + $pair[0]) $call (Assert-Rows $phantom) AssertionFailed $assertStep
}
Add-Case truncatedIsNotEmpty (New-Call truncatedMiss) (Assert-Rows @()) TestPlanStepError $assertStep
$domain = '<AssertSnapshotDomain before="$before" after="$r"/>'
$compare = '<AssertDirectPawnRelations actual="$r" expected="$before.entries"/>'
$prior = New-Call spouseForward
Add-Case sameGame (New-Call spouseForward) ($domain + $compare) PASS '' $prior
Add-Case sameSample $prior '<AssertDirectPawnRelations actual="$r" expected="$r.entries"/>' AssertionFailed $assertStep
Add-Case incompletePrior (New-Call parentForward) $compare TestPlanStepError $assertStep (New-Call truncatedMiss)
Add-Case otherPrior (New-Call sameNameMiss) $compare AssertionFailed $assertStep $prior
Add-Case changedSource (New-Call spouseReverse) $compare AssertionFailed $assertStep $prior
Add-Case changedTarget (New-Call sameNameMiss) $domain AssertionFailed AssertSnapshotDomain $prior
Add-Case changedDef (New-Call parentForward) $domain AssertionFailed AssertSnapshotDomain $prior
Add-Case changedGame (New-Call spouseForward {param($r) $r.gameId = [guid]::NewGuid().ToString('N')}) $compare AssertionFailed $assertStep $prior
$implied = New-Call parentReverse
$implied.arguments.defName = 'Child'
$implied.error = $reader.rejections.impliedDef
if (!$implied.error) { throw '缺少 implied Def 的真实拒绝回执。' }
Add-Case impliedIsNotDirect $implied '' ToolCallFailed $readStep

$badReceipts = [ordered]@{
    wrongSelector={param($r) $r.otherPawnId = $reader.samples.sameNameMiss.otherPawnId}
    wrongSourceRow={param($r) $r.entries[0].pawnId = $r.otherPawnId}
    sameNameSubstitution={param($r) $r.entries[0].otherPawnId = $reader.samples.sameNameMiss.otherPawnId}
    wrongDef={param($r) $r.entries[0].defName = 'Child'}
    inboundRow={param($r) $r.entries[0].direction = 'incoming'}
    unknownReflexivity={param($r) $r.entries[0].reflexive = $null}
    missingStart={param($r) $r.entries[0].Remove('startTicks')}
    duplicateEdge={param($r) $r.entries = @($r.entries[0],$r.entries[0]); $r.scannedCount = 2}
    invalidGame={param($r) $r.gameId = [guid]::Empty.ToString('N')}
    inconsistentLimit={param($r) $r.limit++}
    inconsistentCoverage={param($r) $r.complete = $false}
    mutable={param($r) $r.readOnly = $false}
}
foreach ($pair in $badReceipts.GetEnumerator()) {
    Add-Case $pair.Key (New-Call spouseForward $pair.Value) '' SemanticVerificationFailed $readStep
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
        throw "计划校验失败 $path"
    }
}
$invalid = [ordered]@{
    noPawn='result="r"'; noResult='pawnId="Thing_Human21"'
    sourceName='pawnId="Colonist" result="r"'; targetName='pawnId="Thing_Human21" otherPawnId="Colonist" result="r"'
    badLimit='pawnId="Thing_Human21" limit="1025" result="r"'; extraArg='pawnId="Thing_Human21" implied="true" result="r"'
}
foreach ($key in $invalid.Keys) {
    $path = Join-Path $dir ("invalid-$key.xml")
    [IO.File]::WriteAllText($path, ('<TestPlan version="1"><TestCase id="bad"><Act><ReadDirectPawnRelations {0}/></Act></TestCase></TestPlan>' -f $invalid[$key]))
    $log = "invalid-$key.json"
    if ((Invoke-Controller @('test-plan-validate','--file',$path) $log) -ne 2 -or
        (Get-Content -LiteralPath (Join-Path $dir $log) -Raw | ConvertFrom-Json).errorKind -cne 'TestPlanValidationError') {
        throw "非法 XML 未按预期拒绝 $key"
    }
}

$prefix = Join-Path $dir 'fixture'
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$server = Start-ThreadJob -ArgumentList $helper,$prefix,$requests,$all.receipt -ScriptBlock {
    param($helper,$prefix,$requests,$sample)
    $ErrorActionPreference = 'Stop'
    . $helper
    $tool = 'rimautotest/read_direct_pawn_relations'
    $names = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info',$tool)
    $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; currentMapId=$sample.mapId; mapCount=1}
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
                'rimworld/get_game_info' { $reply = @{success=$true; state=$state; ticksGame=$sample.gameTick} }
                $tool {
                    $call = $requests[$index++]
                    $actual = [System.Text.Json.Nodes.JsonNode]::Parse($req.args.argumentsJson)
                    $want = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -InputObject $call.arguments))
                    if (!([System.Text.Json.Nodes.JsonNode]::DeepEquals($actual,$want))) { throw "调用 $index 参数不符，预期 $want，实际 $actual" }
                    if ($call.error) { Send-AgentFixtureError $pipe $req.requestId $call.error }
                    $reply = $call.receipt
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
if ($result.cases.Count -ne $cases.Count) { throw '计划执行的用例数不符。' }
$checks = for ($i = 0; $i -lt $cases.Count; $i++) {
    $want = $cases[$i]
    $got = $result.cases[$i]
    $steps = $got.phases.arrange + $got.phases.act + $got.phases.assert + $got.phases.cleanup
    $errors = @($steps | Where-Object status -in 'FAIL','ERROR')
    $status = switch ($want.expected) { 'PASS' { 'PASS' } 'AssertionFailed' { 'FAIL' } default { 'ERROR' } }
    $ok = $got.id -ceq $want.id -and $got.status -ceq $status -and
        (($status -ceq 'PASS' -and $errors.Count -eq 0) -or
        ($errors.Count -eq 1 -and $errors[0].errorKind -ceq $want.expected -and $errors[0].element -ceq $want.step))
    $reads = @($steps | Where-Object element -CEQ $readStep)
    if ($reads.Count -ne $want.calls.Count) { $ok = $false }
    for ($j = 0; $j -lt $reads.Count; $j++) {
        if ($want.calls[$j].error) { continue }
        $actual = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Depth 20 -InputObject $reads[$j].resultSummary))
        $expected = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Depth 20 -InputObject $want.calls[$j].receipt))
        if (!([System.Text.Json.Nodes.JsonNode]::DeepEquals($actual,$expected))) { $ok = $false }
    }
    [ordered]@{id=$want.id; expected=$want.expected; status=$got.status; errors=$errors.errorKind; matched=$ok}
}
$failed = @($checks | Where-Object { !$_.matched })
$summary = [ordered]@{source='生产 Controller CLI 命名管道回放 Core 读口回执'; gameStarted=$false
    version=$reader.version; gameSha256=$reader.gameSha256; coreSha256=$reader.coreSha256
    readerSha256=(Get-FileHash -LiteralPath $readerPath).Hash; controllerSha256=(Get-FileHash -LiteralPath $exe).Hash
    schemaRejected=@($invalid.Keys); calls=$requests.Count; passed=$checks.Count-$failed.Count; total=$checks.Count; checks=$checks}
[IO.File]::WriteAllText((Join-Path $dir 'summary.json'), (ConvertTo-Json -Depth 10 -InputObject $summary))
if ($failed.Count) { throw "结果不符 $($failed.id -join ', ')，详见 $dir" }
Write-Output "N10 XML $($summary.passed)/$($summary.total)，非法 XML $($invalid.Count)/$($invalid.Count)。$dir"
