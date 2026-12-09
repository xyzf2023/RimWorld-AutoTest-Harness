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
    throw '需要通过验收的同版本 Core 离线报告。'
}
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('xml-' + [guid]::NewGuid().ToString('N')))).FullName
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$example = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../examples/testplans/gas-density.xml')).Path
$cases = [Collections.Generic.List[object]]::new()
$requests = [Collections.Generic.List[object]]::new()

function New-Call([string]$Name, [scriptblock]$Change) {
    $sample = $reader.samples[$Name]
    if (!$sample) { throw "Core 报告缺少样本 $Name" }
    $arguments = @{}
    foreach ($fieldName in 'mapId','gasType','x','z','width','height') { $arguments[$fieldName] = $sample[$fieldName] }
    $reply = ConvertFrom-Json -AsHashtable -InputObject (ConvertTo-Json -Depth 8 -InputObject $sample)
    if ($Change) { & $Change }
    @{arguments=$arguments; reply=$reply}
}
function Read-Step($Call) {
    $a = $Call.arguments
    '<ReadGasDensity mapId="{0}" gasType="{1}" x="{2}" z="{3}" width="{4}" height="{5}" result="r"/>' -f
        $a.mapId,$a.gasType,$a.x,$a.z,$a.width,$a.height
}
function Add-Case([string]$Name, [array]$Calls, [string]$Expected='PASS', [string]$Body='') {
    if (!$Body) { $Body = Read-Step $Calls[0] }
    $cases.Add(@{id=$Name; expected=$Expected; calls=$Calls; xml="<TestCase id=""$Name""><Act>$Body</Act></TestCase>"})
    foreach ($call in $Calls) { $requests.Add($call) }
}

# 正例直接使用 Core 报告，示例按实际文件解析，核对一次只读请求对应一张有界回执。
$exampleCase = ([xml][IO.File]::ReadAllText($example)).TestPlan.TestCase
$exampleCalls = @('smoke','rot','zero','area' | ForEach-Object { New-Call $_ })
$cases.Add(@{id=$exampleCase.id; expected='PASS'; calls=$exampleCalls; xml=$exampleCase.OuterXml})
foreach ($call in $exampleCalls) { $requests.Add($call) }
foreach ($name in 'afterSmoke','afterRot','otherMap','toxOff','deadOff','toxOn','deadOn') {
    Add-Case $name @((New-Call $name))
}
$smoke = New-Call smoke
$oversized = '<ReadGasDensity mapId="$r.mapId" gasType="$r.gasType" x="$r.x" z="$r.z" width="$r.density" height="64" result="bad"/>'
Add-Case oversizedRef @($smoke) TestPlanStepError ((Read-Step $smoke) + $oversized)
$off = New-Call toxOff
Add-Case unavailableIsNotZero @($off) AssertionFailed ((Read-Step $off) + '<AssertEquals actual="$r.density" expected="0"/>')

function Test-BadReceipt([string]$Name, [string]$Sample, [scriptblock]$Change) {
    Add-Case $Name @((New-Call $Sample $Change)) SemanticVerificationFailed
}
Test-BadReceipt wrongMap smoke { $reply.mapId = 'Map_18' }
Test-BadReceipt wrongType smoke { $reply.gasType = 'RotStink' }
Test-BadReceipt wrongGame smoke { $reply.gameId = [guid]::Empty.ToString('N') }
Test-BadReceipt wrongTick smoke { $reply.gameTick = -1 }
Test-BadReceipt wrongSource smoke { $reply.source = 'GasGrid.AddGas' }
Test-BadReceipt failed smoke { $reply.success = $false }
Test-BadReceipt mutable smoke { $reply.readOnly = $false }
Test-BadReceipt wrongRect area { $reply.width++ }
Test-BadReceipt truncated area { $reply.truncated = $true }
Test-BadReceipt missingRow area { $reply.cells = $reply.cells[1..3] }
Test-BadReceipt duplicateRow area { $reply.cells[1] = $reply.cells[0] }
Test-BadReceipt outsideRow area { $reply.cells[2].z = $reply.z + $reply.height }
Test-BadReceipt rectHasScalar area { $reply.density = 0 }
Test-BadReceipt inconsistentScalar zero { $reply.density = 1 }
Test-BadReceipt unknownState zero { $reply.state = 'unknown' }
Test-BadReceipt badDlc toxOff { $reply.requiredDlc = 'Anomaly' }
Test-BadReceipt missingDlcField smoke { $reply.Remove('requiredDlc') }
Test-BadReceipt unavailableHasRow toxOff { $reply.cells = @(@{x=$reply.x;z=$reply.z;density=0}) }
Test-BadReceipt unavailableHasScalar deadOff { $reply.density = 0 }
Test-BadReceipt falselyUnavailable smoke { $reply.state='dlcUnavailable'; $reply.cells=@(); $reply.density=$null }
foreach ($value in -1,256,0.5,'0',$true,$null) {
    Test-BadReceipt ("badByte_" + ($value -as [string])) zero { $reply.cells[0].density=$value; $reply.density=$value }
}
foreach ($key in 'gameTick','truncated','state','cells','density','success') {
    Test-BadReceipt ("missing_" + $key) zero { $reply.Remove($key) }
}
foreach ($name in 'missingMap','outside') {
    $call = New-Call smoke
    if ($name -ceq 'missingMap') { $call.arguments.mapId='Map_999' } else { $call.arguments.x=70 }
    $call.error = $reader.rejections[$name]
    if (!$call.error) { throw "Core 报告缺少反控 $name" }
    Add-Case $name @($call) ToolCallFailed
}
# 首个采样为变量提供真实类型；无效引用应在发出第二次请求之前被识别。
$sample = New-Call toxOff
$basic = '<ReadGasDensity mapId="Map_17" x="5" z="6" gasType="BlindSmoke" result="bad"/>'
foreach ($pair in @(@('nonStringMap','Map_17','$r.x'),@('badGasRef','BlindSmoke','$r.mapId'),
    @('boolCoordinate','x="5"','x="$r.readOnly"'),@('nullCoordinate','x="5"','x="$r.density"'))) {
    Add-Case $pair[0] @($sample) TestPlanStepError ((Read-Step $sample) + $basic.Replace($pair[1],$pair[2]))
}

function Invoke-Controller([string[]]$Argv, [string]$Log) {
    $saved = [Console]::Out
    $writer = [IO.StreamWriter]::new((Join-Path $dir $Log))
    try { [Console]::SetOut($writer); $entry.Invoke($null,(,$Argv)) }
    finally { [Console]::SetOut($saved); $writer.Dispose() }
}
$plan = Join-Path $dir 'plan.xml'
[IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false">{0}</TestPlan>' -f ($cases.xml -join [Environment]::NewLine)))
foreach ($path in $example,$plan) {
    if ((Invoke-Controller @('test-plan-validate','--file',$path) ('validate-' + [IO.Path]::GetFileNameWithoutExtension($path) + '.json')) -ne 0) {
        throw "计划未通过校验 $path"
    }
}
$invalid = [ordered]@{
    noMap=@('mapId="Map_17"', ''); noType=@('gasType="BlindSmoke"', ''); noX=@('x="5"',''); noZ=@('z="6"','')
    noResult=@('result="bad"', ''); unknownGas=@('BlindSmoke','OtherGas'); numericGas=@('BlindSmoke','8'); badMap=@('Map_17','Map_017')
    negativeX=@('x="5"','x="-1"'); floatZ=@('z="6"','z="6.5"'); zeroWidth=@('/>', ' width="0"/>')
    oversize=@('/>', ' width="65" height="64"/>'); extraArg=@('/>', ' limit="2"/>')
}
foreach ($pair in $invalid.GetEnumerator()) {
    $path = Join-Path $dir ("invalid-" + $pair.Key + '.xml')
    $step = $basic.Replace($pair.Value[0],$pair.Value[1])
    [IO.File]::WriteAllText($path, ('<TestPlan version="1"><TestCase id="invalid"><Act>{0}</Act></TestCase></TestPlan>' -f $step))
    $log = "invalid-" + $pair.Key + '.json'
    if ((Invoke-Controller @('test-plan-validate','--file',$path) $log) -ne 2 -or
        (Get-Content -Raw -LiteralPath (Join-Path $dir $log) | ConvertFrom-Json).errorKind -cne 'TestPlanValidationError') {
        throw "非法 XML 未按预期拒绝 $($pair.Key)"
    }
}

$prefix = Join-Path $dir 'fixture'
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$server = Start-ThreadJob -ArgumentList $helper,$prefix,$requests -ScriptBlock {
    param($helper,$prefix,$requests)
    $ErrorActionPreference = 'Stop'
    . $helper
    $state = @{programState='Playing'; paused=$true; playable=$true; visualReady=$true; mapCount=2; currentMapId='Map_17'}
    $tools = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info','rimworld/get_cells_info')
    $index = 0
    Initialize-AgentFixture $prefix
    while (!(Test-Path -LiteralPath ($prefix + '.stop'))) {
        $pipe = [IO.Pipes.NamedPipeServerStream]::new($script:fixturePipe,'InOut',1,'Byte','Asynchronous')
        try {
            $pending = $pipe.WaitForConnectionAsync()
            while (!$pending.Wait(40) -and !(Test-Path -LiteralPath ($prefix + '.stop'))) {}
            if (!$pending.IsCompleted) { break }
            $req = Read-AgentFixtureRequest $pipe
            if (!$req) { continue }
            if ($req.command -ceq 'tools.list') { Send-AgentFixtureResult $pipe $req.requestId $tools; continue }
            switch ($req.call.name) {
                'harness/get_status' { $reply = @{success=$true; state=$state} }
                'harness/list_logs' { $reply = @{success=$true; logs=@()} }
                'harness/list_operations' { $reply = @{success=$true; operations=@()} }
                'rimworld/get_game_info' { $reply = @{success=$true; state=$state; ticksGame=100} }
                'rimworld/get_cells_info' {
                    $call = $requests[$index++]
                    if (!$call) { throw "多出第 $index 次气体请求。" }
                    $actual = $req.call.arguments
                    foreach ($key in $call.arguments.Keys) {
                        if (!$actual.PSObject.Properties[$key] -and $key -in 'width','height' -and $call.arguments[$key] -eq 1) { continue }
                        if ((ConvertTo-Json -Compress -InputObject $actual.$key) -cne (ConvertTo-Json -Compress -InputObject $call.arguments[$key])) {
                            throw "第 $index 次调用的 $key 与 XML 不符。"
                        }
                    }
                    foreach ($key in $actual.PSObject.Properties.Name) {
                        if (!$call.arguments.Contains($key)) { throw "第 $index 次调用多出参数 $key。" }
                    }
                    if ($call.error) { Send-AgentFixtureError $pipe $req.requestId $call.error }
                    else { Send-AgentFixtureResult $pipe $req.requestId $call.reply }
                }
                default { throw "未安排的工具 $($req.call.name)" }
            }
            if ($req.call.name -cne 'rimworld/get_cells_info') { Send-AgentFixtureResult $pipe $req.requestId $reply }
        } finally { $pipe.Dispose() }
    }
    if ($index -ne $requests.Count) { throw "仅收到 $index/$($requests.Count) 次气体请求。" }
}
try {
    $deadline = [datetime]::UtcNow.AddSeconds(15)
    while (!(Test-Path -LiteralPath ($prefix + '.ready'))) {
        if ($server.State -in 'Completed','Failed' -or [datetime]::UtcNow -gt $deadline) { throw '离线管道未就绪。' }
        Start-Sleep -Milliseconds 50
    }
    $code = Invoke-Controller @('--run-dir',$dir,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan) 'console.json'
    $result = Get-Content -Raw -LiteralPath (Join-Path $dir 'TestPlanResult.json') | ConvertFrom-Json -AsHashtable
    if ($code -ne 2 -or $result.cases.Length -ne $cases.Count) { throw "含预期反控的计划返回 $code，执行 $($result.cases.Length)/$($cases.Count) 项。详见 $dir" }
    $checks = for ($i = 0; $i -lt $cases.Count; $i++) {
        $want = $cases[$i]
        $got = $result.cases[$i]
        $steps = $got.phases.arrange + $got.phases.act + $got.phases.assert + $got.phases.cleanup
        $errors = @($steps | Where-Object status -in 'FAIL','ERROR')
        $status = switch ($want.expected) { 'PASS' {'PASS'}; 'AssertionFailed' {'FAIL'}; default {'ERROR'} }
        $matched = $got.id -ceq $want.id -and $got.status -ceq $status -and
            (($want.expected -ceq 'PASS' -and $errors.Count -eq 0) -or ($errors.Count -eq 1 -and $errors[0].errorKind -ceq $want.expected))
        $reads = @($steps | Where-Object { $_.element -ceq 'ReadGasDensity' -and $_.status -ceq 'PASS' })
        if ($want.expected -ceq 'PASS' -and $reads.Count -ne $want.calls.Count) { $matched=$false }
        for ($j = 0; $j -lt $reads.Count; $j++) {
            $expected = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Depth 8 -InputObject $want.calls[$j].reply))
            $summary = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -Depth 8 -InputObject $reads[$j].resultSummary))
            if (![System.Text.Json.Nodes.JsonNode]::DeepEquals($expected,$summary)) { $matched=$false }
        }
        [ordered]@{id=$want.id; expected=$want.expected; status=$got.status; error=$errors.errorKind; matched=$matched}
    }
    $failed = @($checks | Where-Object { !$_.matched })
    $report = [ordered]@{source='production Controller CLI and named-pipe replay of offline Core receipts'; gameStarted=$false
        version=$reader.version; gameSha256=$reader.gameSha256; readerFile=$readerPath; readerSha256=(Get-FileHash -LiteralPath $readerPath).Hash
        coreSha256=$reader.coreSha256; controllerSha256=(Get-FileHash -LiteralPath $exe).Hash; passed=$checks.Count-$failed.Count
        total=$checks.Count; schemaRejected=@($invalid.Keys); checks=$checks}
    [IO.File]::WriteAllText((Join-Path $dir 'summary.json'), (ConvertTo-Json -Depth 8 -InputObject $report))
    if ($failed.Count) { throw "结果不符 $($failed.id -join ', ')。详见 $dir" }
    Write-Output "E07 XML $($report.passed)/$($report.total)，非法 XML $($invalid.Count)/$($invalid.Count)。$dir"
} finally {
    [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
    Wait-Job $server -Timeout 8 | Out-Null
    if ($server.State -eq 'Running') { Stop-Job $server }
    try { Receive-Job $server | Out-Null } finally { Remove-Job $server }
}
