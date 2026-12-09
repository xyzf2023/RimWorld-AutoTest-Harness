#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$ReaderEvidence,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$readerPath = (Resolve-Path -LiteralPath $ReaderEvidence).Path
$reader = Get-Content -Raw -LiteralPath $readerPath -Encoding UTF8 | ConvertFrom-Json -AsHashtable
if ($reader.gameStarted -ne $false -or $reader.error -or $reader.version -cne '1.7.5014 rev1195' -or
    $reader.gameSha256 -cne '11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124') {
    throw '需要通过验收的 rev1195 离线 reader 报告。'
}
$example = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../examples/testplans/counted-resource.xml')).Path
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('xml-' + [guid]::NewGuid().ToString('N')))).FullName
$cases = [Collections.Generic.List[object]]::new()
$calls = [Collections.Generic.List[object]]::new()
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint

function Resource-Call([string]$Name, [hashtable]$Changes = @{}, [string]$Remove = '') {
    $sample = $reader.samples[$Name]
    if (!$sample) { throw "缺少 Core 读口回执 $Name" }
    $reply = $sample + @{}
    foreach ($key in $Changes.Keys) { $reply[$key] = $Changes[$key] }
    if ($Remove) { $reply.Remove($Remove) }
    @{ tool='rimautotest/read_counted_resource'; args=@{mapId=$sample.mapId; thingDef=$sample.thingDef}; reply=$reply }
}

function Scene-Call([string]$Name) {
    $sample = $reader.sceneSamples[$Name]
    if (!$sample) { throw "缺少场景回执 $Name" }
    @{tool='rimautotest/snapshot_scene'; args=@{scope='map'; category='item'; mapId='Map_17'; centerX=20; centerZ=20; radius=2}; reply=$sample}
}

function Read-Xml($Call, [string]$Result) {
    '<ReadCountedResource mapId="{0}" thingDef="{1}" result="{2}"/>' -f $Call.args.mapId,$Call.args.thingDef,$Result
}

function Add-Case([string]$Name, [string]$Body, [array]$ExpectedCalls, [string]$Expected = 'PASS') {
    $xml = '<TestCase id="{0}"><Act>{1}</Act></TestCase>' -f $Name,$Body
    $cases.Add(@{name=$Name; xml=$xml; expected=$Expected; calls=$ExpectedCalls})
    foreach ($call in $ExpectedCalls) { $calls.Add($call) }
}

$states = @(
    @('movedBeforeRefresh','recorded','10'), @('movedAfterRefresh','recorded','3'),
    @('storedAgain','recorded','10'), @('foodFresh','recorded','7'), @('spoiledBeforeRefresh','recorded','7'),
    @('foodSpoiled','recorded','0'), @('missingCache','cacheUnknown','null'), @('missingCounter','cacheUnknown','null'),
    @('otherMap','recorded','0'), @('recordedZero','recorded','0'), @('missingKey','cacheUnknown','null'),
    @('unknownDef','unknownDef','null'), @('notCounted','notCounted','null'),
    @('uncountedWithStaleEntry','notCounted','null')
)
foreach ($row in $states) {
    $call = Resource-Call $row[0]
    $assert = '<AssertEquals actual="$r.state" expected="{0}"/><AssertEquals actual="$r.count" expected="{1}"/>' -f $row[1],$row[2]
    Add-Case $row[0] ((Read-Xml $call r) + $assert) @($call)
}
$domain = '<AssertSnapshotDomain before="$a" after="$b"/>'
$tick203 = Resource-Call tick203
$tick204 = Resource-Call tick204
$boundary = (Read-Xml $tick203 a) + (Read-Xml $tick204 b) + $domain +
    '<AssertEquals actual="$a.gameTick" expected="203"/><AssertEquals actual="$a.count" expected="0"/>' +
    '<AssertEquals actual="$b.gameTick" expected="204"/><AssertEquals actual="$b.count" expected="10"/>'
Add-Case scheduledRefresh $boundary @($tick203,$tick204)
foreach ($pair in @(
    @('storedBoth','movedAfterRefresh','sameSubject','PASS'),
    @('movedAfterRefresh','storedBoth','reversedTicks','AssertionFailed'),
    @('beforeRefresh','otherMap','wrongMapDomain','AssertionFailed'),
    @('beforeRefresh','foodSpoiled','wrongDefDomain','AssertionFailed')
)) {
    $a = Resource-Call $pair[0]
    $b = Resource-Call $pair[1]
    Add-Case $pair[2] ((Read-Xml $a a) + (Read-Xml $b b) + $domain) @($a,$b) $pair[3]
}
$first = Resource-Call storedBoth
$otherGame = Resource-Call reconstructedGame
Add-Case otherGame ((Read-Xml $first a) + (Read-Xml $otherGame b) + $domain) @($first,$otherGame) AssertionFailed
$a = Resource-Call missingKey
Add-Case missingIsNotZero ((Read-Xml $a r) + '<AssertEquals actual="$r.count" expected="0"/>') @($a) AssertionFailed
$a = Resource-Call storedBoth
Add-Case stackEntitiesAreNotUnits ((Read-Xml $a r) + '<AssertEquals actual="$r.count" expected="2"/>') @($a) AssertionFailed

# 搬出有效储存但留在同一区域，E03 的两个实体仍保留，N15 的资源栏降为 3。
$scene = '<SnapshotScene scope="map" mapId="Map_17" category="item" centerX="20" centerZ="20" radius="2" result="{0}"/>'
$before = Scene-Call storedBoth
$after = Scene-Call movedAfterRefresh
$removed = Resource-Call movedAfterRefresh
$body = ($scene -f 'old') + ($scene -f 'now') +
    '<DiffScene before="$old" after="$now" defName="Steel" result="delta"/>' +
    '<AssertEquals actual="$delta.retainedCount" expected="2"/><AssertEquals actual="$delta.removedCount" expected="0"/>' +
    '<AssertEquals actual="$delta.addedCount" expected="0"/>' + (Read-Xml $removed units) +
    '<AssertEquals actual="$units.count" expected="3"/>'
Add-Case retainedAfterMove $body @($before,$after,$removed)
$fruitScene = Scene-Call foodSpoiled
$fruitCount = Resource-Call foodSpoiled
$fruitBody = ($scene -f 'fruit') + (Read-Xml $fruitCount units) +
    '<AssertEquals actual="$fruit.countsByDef.Berries" expected="1"/><AssertEquals actual="$units.count" expected="0"/>'
Add-Case spoiledStackRemains $fruitBody @($fruitScene,$fruitCount)
$missingMap = @{tool='rimautotest/read_counted_resource'; args=@{mapId='Map_12345';thingDef='Steel'}; error=$reader.rejections.unknownMap}
Add-Case unknownMap (Read-Xml $missingMap r) @($missingMap) ToolCallFailed

$bad = [ordered]@{
    wrongReturnedMap=@{mapId='Map_18'}; wrongReturnedDef=@{thingDef='Gold'}
    missingGame=@{gameId=$null}; emptyGame=@{gameId=[guid]::Empty.ToString('N')}; invalidTick=@{gameTick=-1}
    wrongSource=@{source='SceneSnapshot.countsByDef'}; writeReceipt=@{readOnly=$false}
    nullRecorded=@{count=$null}; negativeCount=@{count=-1}; stringCount=@{count='10'}
    fractionCount=@{count=1.25}; overflowingCount=@{count=2147483648L}; unknownState=@{state='unknown'}
    reportedFailure=@{success=$false}
}
foreach ($key in $bad.Keys) {
    $call = Resource-Call storedBoth $bad[$key]
    Add-Case $key (Read-Xml $call r) @($call) SemanticVerificationFailed
}
foreach ($key in 'state','source','count','thingDef','mapId','gameId','gameTick','readOnly') {
    $call = Resource-Call missingKey -Remove $key
    Add-Case ('missingField_' + $key) (Read-Xml $call r) @($call) SemanticVerificationFailed
}
foreach ($key in 'missingKey','notCounted','unknownDef') {
    $call = Resource-Call $key @{count=0}
    Add-Case ('falseZero_' + $key) (Read-Xml $call r) @($call) SemanticVerificationFailed
}
$a = Resource-Call storedBoth
Add-Case nonStringRef ((Read-Xml $a r) + '<ReadCountedResource mapId="$r.mapId" thingDef="$r.count" result="bad"/>') @($a) TestPlanStepError

# 含 StepTicks 的示例置于最后一个用例，遵守运行器原有的强隔离调度。
$exampleCase = ([xml][IO.File]::ReadAllText($example)).TestPlan.TestCase
$exampleCalls = @((Scene-Call beforeRefresh), (Resource-Call beforeRefresh), (Resource-Call storedBoth))
$cases.Add(@{name=$exampleCase.id; xml=$exampleCase.OuterXml; expected='PASS'; calls=$exampleCalls})
foreach ($call in $exampleCalls) { $calls.Add($call) }
$plan = Join-Path $dir 'plan.xml'
[IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false">{0}</TestPlan>' -f ($cases.xml -join [Environment]::NewLine)))

function Invoke-Controller([string[]]$Argv, [string]$LogName) {
    $saved = [Console]::Out
    $writer = [IO.StreamWriter]::new((Join-Path $dir $LogName))
    try {
        [Console]::SetOut($writer)
        $entry.Invoke($null,(,$Argv))
    } finally { [Console]::SetOut($saved); $writer.Dispose() }
}
if ((Invoke-Controller @('test-plan-validate','--file',$example) 'example-validation.json') -ne 0 -or
    (Invoke-Controller @('test-plan-validate','--file',$plan) 'plan-validation.json') -ne 0) { throw "计划校验失败 $dir" }
$invalid = [ordered]@{
    missingMap='thingDef="Steel" result="r"'; missingDef='mapId="Map_17" result="r"'
    missingResult='mapId="Map_17" thingDef="Steel"'; malformedMap='mapId="Map_X" thingDef="Steel" result="r"'
    extraRecount='mapId="Map_17" thingDef="Steel" result="r" recount="true"'
}
foreach ($key in $invalid.Keys) {
    $path = Join-Path $dir ("invalid-$key.xml")
    [IO.File]::WriteAllText($path, ('<TestPlan version="1"><TestCase id="bad"><Act><ReadCountedResource {0}/></Act></TestCase></TestPlan>' -f $invalid[$key]))
    if ((Invoke-Controller @('test-plan-validate','--file',$path) "invalid-$key.json") -ne 2 -or
        (Get-Content -Raw (Join-Path $dir "invalid-$key.json") | ConvertFrom-Json).errorKind -cne 'TestPlanValidationError') {
        throw "非法 XML 未按预期拒绝 $key"
    }
}
$prefix = Join-Path $dir 'fixture'
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$server = Start-ThreadJob -ArgumentList $helper,$prefix,$calls,$reader.samples.beforeRefresh.gameTick -ScriptBlock {
    param($helper, $prefix, $calls, $tick)
    $ErrorActionPreference = 'Stop'
    . $helper
    $index = 0
    $state = @{programState='Playing'; paused=$true; playable=$true; visualReady=$true; mapCount=2; currentMapId='Map_17'}
    $names = @('harness/get_status','rimworld/get_game_info','harness/list_logs','harness/list_operations',
        'rimworld/pause_game','rimworld/step_game_ticks','rimautotest/snapshot_scene','rimautotest/read_counted_resource')
    Initialize-AgentFixture $prefix
    while (!(Test-Path -LiteralPath ($prefix + '.stop'))) {
        $pipe = [IO.Pipes.NamedPipeServerStream]::new($script:fixturePipe,'InOut',1,'Byte','Asynchronous')
        try {
            # 异步管道任务可能复用已完成任务；用任务本身等待，避免手动关闭共享的等待句柄。
            $pending = $pipe.WaitForConnectionAsync()
            while (!$pending.Wait(40)) {
                if (Test-Path -LiteralPath ($prefix + '.stop')) { break }
            }
            if (!$pending.IsCompleted) { break }
            $null = $pending.GetAwaiter().GetResult()
            $req = Read-AgentFixtureRequest $pipe
            if (!$req) { continue }
            if ($req.command -ceq 'tools.list') { Send-AgentFixtureResult $pipe $req.requestId $names; continue }
            $tool = $req.call.name
            $a = $req.call.arguments
            switch ($tool) {
                'harness/get_status' { $reply = @{success=$true; state=$state} }
                'rimworld/get_game_info' { $reply = @{success=$true; state=$state; ticksGame=$tick} }
                'harness/list_logs' { $reply = @{success=$true; logs=@()} }
                'harness/list_operations' { $reply = @{success=$true; operations=@()} }
                'rimworld/pause_game' {
                    if ($a.pause -ne $true) { throw '示例应保持暂停。' }
                    $reply = @{success=$true; paused=$true}
                }
                'rimworld/step_game_ticks' {
                    if ($a.ticks -ne 204) { throw '示例应推进 204 tick。' }
                    $tick += $a.ticks
                    $reply = @{success=$true; advancedTicks=$a.ticks}
                }
                { $_ -in 'rimautotest/snapshot_scene','rimautotest/read_counted_resource' } {
                    $call = $calls[$index++]
                    if ($tool -cne $call.tool) { throw "非预期的调用顺序 $index $tool" }
                    foreach ($pair in $call.args.GetEnumerator()) {
                        if ($a.($pair.Key) -cne $pair.Value) { throw "第 $index 次调用的 $($pair.Key) 与 XML 不符" }
                    }
                    if ($tool -ceq 'rimautotest/read_counted_resource' -and @($a.PSObject.Properties).Count -ne 2) {
                        throw '资源栏读口参数只含 mapId、thingDef。'
                    }
                    if ($call.error) { Send-AgentFixtureError $pipe $req.requestId $call.error }
                    else { $reply = $call.reply }
                }
                default { throw "未安排的调用 $tool" }
            }
            if ($tool -cne 'rimautotest/read_counted_resource' -or !$call.error) {
                Send-AgentFixtureResult $pipe $req.requestId $reply
            }
        } finally { $pipe.Dispose() }
    }
    if ($index -ne $calls.Count) { throw "原生读数只回放了 $index/$($calls.Count) 条。" }
}
try {
    $deadline = [datetime]::UtcNow.AddSeconds(15)
    while (!(Test-Path -LiteralPath ($prefix + '.ready'))) {
        if ($server.State -in 'Completed','Failed' -or [datetime]::UtcNow -gt $deadline) { throw '离线管道未就绪。' }
        Start-Sleep -Milliseconds 50
    }
    $code = Invoke-Controller @('--run-dir',$dir,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan) 'console.json'
    if ($code -ne 2) { throw "含预期失败的计划应返回 2，实际为 $code。详见 $dir" }
    $result = Get-Content -Raw -Encoding UTF8 (Join-Path $dir 'TestPlanResult.json') | ConvertFrom-Json -AsHashtable
    if ($result.cases.Length -ne $cases.Count) { throw "只执行了 $($result.cases.Length)/$($cases.Count) 项。详见 $dir" }
    $checks = for ($i = 0; $i -lt $cases.Count; $i++) {
        $got = $result.cases[$i]
        $want = $cases[$i]
        $steps = $got.phases.arrange + $got.phases.act + $got.phases.assert + $got.phases.cleanup
        $badSteps = @($steps | Where-Object status -in 'FAIL','ERROR')
        $status = switch ($want.expected) { 'PASS' {'PASS'}; 'AssertionFailed' {'FAIL'}; default {'ERROR'} }
        $matched = $got.id -ceq $want.name -and $got.status -ceq $status -and
            (($want.expected -ceq 'PASS' -and $badSteps.Count -eq 0) -or
            ($badSteps.Count -eq 1 -and $badSteps[0].errorKind -ceq $want.expected))
        # 对成功读数逐字段比对序列化后的报告，尤其要保留缺键诊断的显式 null。
        $reads = @($steps | Where-Object { $_.element -ceq 'ReadCountedResource' -and $_.status -ceq 'PASS' })
        $sent = @($want.calls | Where-Object tool -CEQ 'rimautotest/read_counted_resource')
        if ($want.expected -ceq 'PASS' -and $reads.Count -ne $sent.Count) { $matched = $false }
        for ($j = 0; $j -lt $reads.Count; $j++) {
            $summary = $reads[$j].resultSummary
            foreach ($field in $sent[$j].reply.Keys) {
                if (!$summary.Contains($field) -or $summary[$field] -cne $sent[$j].reply[$field]) { $matched = $false }
            }
        }
        if ($want.name -ceq $exampleCase.id) {
            $clock = @($steps | Where-Object element -ceq 'StepTicks')[0].resultSummary
            $matched = $matched -and $clock.verified -and $clock.startTicksGame -eq $reads[0].resultSummary.gameTick -and
                $clock.endTicksGame -eq $reads[1].resultSummary.gameTick
        }
        @{name=$want.name; expected=$want.expected; status=$got.status; error=$badSteps.errorKind; matched=[bool]$matched}
    }
    $failed = @($checks | Where-Object { !$_.matched })
    $report = [ordered]@{source='production Controller CLI and named-pipe replay of offline Core receipts'; gameStarted=$false
        readerFile=$readerPath; readerSha256=(Get-FileHash -LiteralPath $readerPath).Hash; controller=$exe
        controllerSha256=(Get-FileHash -LiteralPath $exe).Hash; coreSha256=$reader.coreSha256; version=$reader.version
        passed=$checks.Count-$failed.Count; total=$checks.Count; schemaRejected=@($invalid.Keys); checks=$checks}
    [IO.File]::WriteAllText((Join-Path $dir 'summary.json'), (ConvertTo-Json -Depth 8 $report))
    if ($failed.Count) { throw "结果不符 $($failed.name -join ', ')。详见 $dir" }
    Write-Output "N15 XML $($report.passed)/$($report.total); schema $($invalid.Count)/$($invalid.Count); $dir"
} finally {
    [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
    Wait-Job $server -Timeout 8 | Out-Null
    if ($server.State -eq 'Running') { Stop-Job $server }
    try { Receive-Job $server | Out-Null } finally { Remove-Job $server }
}
