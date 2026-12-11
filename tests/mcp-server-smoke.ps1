#requires -Version 7
[CmdletBinding()]
param([string]$OutputDirectory = '', [string]$McpExe = '')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
if (-not $OutputDirectory) { $OutputDirectory = Join-Path (Get-HarnessTaskRoot 'mcp-server-offline') ([guid]::NewGuid().ToString('N')) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
Assert-HarnessDataOutputPath $OutputDirectory (Get-HarnessRunsRoot)
Assert-HarnessStoragePath $OutputDirectory
if (Test-Path -LiteralPath $OutputDirectory) { throw '离线协议验证必须使用尚不存在的独立目录。' }
$exe = if ($McpExe) { [IO.Path]::GetFullPath($McpExe) } else { Join-Path $repo 'bin/mcp/RimWorldAutoTestHarness.Mcp.exe' }
if (-not [IO.File]::Exists($exe)) { throw "未找到 MCP 程序：$exe" }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$data = Join-Path $OutputDirectory 'data'
$records = Join-Path $data 'records'
$game = Join-Path $OutputDirectory 'fake-game'
$profile = Join-Path $OutputDirectory "external profile's [测试]"
$binding = Join-Path $repo 'runs/records/storage.json'
$bindingBefore = if ([IO.File]::Exists($binding)) { (Get-FileHash -LiteralPath $binding).Hash } else { '' }
$offlineRunsPath = $null
$offlineRunsSaved = $null
$checks = [Collections.Generic.List[string]]::new()
$transcript = [Collections.Generic.List[string]]::new()
$jobPids = [Collections.Generic.HashSet[int]]::new()
$startedAt = [DateTimeOffset]::Now
$proc = $null
$stderrTask = $null
$failure = ''
$counter = 0
function Fixture([string]$Path,[string]$Content) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path,$Content,[Text.UTF8Encoding]::new($false))
}
function Check([bool]$Value,[string]$Name) {
    if (-not $Value) { throw "检查失败：$Name" }
    $checks.Add($Name)
    Write-Host "[PASS] $Name"
}
function Send-Raw([string]$Json) {
    $transcript.Add('> ' + $Json)
    $proc.StandardInput.WriteLine($Json)
    $proc.StandardInput.Flush()
}
function Read-Frame {
    $read = $proc.StandardOutput.ReadLineAsync()
    if (-not $read.Wait(70000)) { throw 'MCP 协议响应超时。' }
    $line = $read.GetAwaiter().GetResult()
    if ($null -eq $line) { throw 'MCP 在响应前关闭 stdout。' }
    $transcript.Add('< ' + $line)
    $frame = $line | ConvertFrom-Json -AsHashtable -Depth 64
    if ($frame -isnot [System.Collections.IDictionary] -or $frame.jsonrpc -cne '2.0') { throw 'stdout 出现非 JSON-RPC 帧。' }
    return $frame
}
function Rpc([string]$Method,$Parameters=@{},[int]$ErrorCode=0) {
    $script:counter++
    $id = $script:counter
    Send-Raw (ConvertTo-Json -InputObject @{jsonrpc='2.0';id=$id;method=$Method;params=$Parameters} -Depth 30 -Compress)
    $response = Read-Frame
    if ($response.id -ne $id) { throw "响应 ID 不匹配：$($response.id)，预期 $id" }
    if ($ErrorCode) {
        if (-not $response.Contains('error') -or $response.error.code -ne $ErrorCode) { throw "预期协议错误 $ErrorCode，实际：$($response | ConvertTo-Json -Depth 10 -Compress)" }
        return $response.error
    }
    if ($response.Contains('error')) { throw "意外协议错误：$($response.error | ConvertTo-Json -Compress)" }
    return $response.result
}
function Tool([string]$Name,$Arguments=@{},[switch]$Fails) {
    $result = Rpc 'tools/call' @{name=$Name;arguments=$Arguments}
    if ([bool]$result.isError -ne $Fails.IsPresent) { throw "工具 $Name 的失败标志不符：$($result | ConvertTo-Json -Depth 30 -Compress)" }
    if ($result.Contains('structuredContent') -or $result.content.Count -ne 1 -or $result.content[0].type -cne 'text') { throw '工具结果应只包含一份完整 JSON 文本。' }
    $textResult = $result.content[0].text | ConvertFrom-Json -AsHashtable -Depth 64
    return $textResult
}
function Wait-Job([string]$Id) {
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        $status = Tool 'harness_job_status' @{jobId=$Id;waitSeconds=30}
        [void]$jobPids.Add([int]$status.job.processId)
        if ($null -ne $status.job.exitCode) { return $status }
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "离线作业等待超时：$Id"
}
function Start-Server([string[]]$Arguments,[switch]$Bound) {
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.WorkingDirectory = Join-Path $repo 'src'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $start.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    if ($Bound) {
        [void]$start.Environment.Remove('RATH_DATA_ROOT')
        [void]$start.Environment.Remove('RATH_RECORDS_ROOT')
    } else {
        $start.Environment['RATH_DATA_ROOT'] = $data
        $start.Environment['RATH_RECORDS_ROOT'] = $records
    }
    $start.Environment['RIMWORLD_DIR'] = $game
    [void]$start.Environment.Remove('RIMWORLD_HARMONY_DLL')
    $script:proc = [Diagnostics.Process]::Start($start)
    $script:stderrTask = $proc.StandardError.ReadToEndAsync()
}
function Stop-Server([string]$Label,[string]$ReleaseFile='') {
    $proc.StandardInput.Close()
    if (-not $proc.WaitForExit(15000)) { throw 'stdin EOF 后 MCP 未正常退出。' }
    if($ReleaseFile) { Fixture $ReleaseFile 'release' }
    Check ($proc.ExitCode -eq 0) "$Label：EOF 正常退出"
    $extra = $proc.StandardOutput.ReadToEnd()
    Check ([string]::IsNullOrEmpty($extra)) "$Label：stdout 无额外诊断或通知响应"
    [IO.File]::WriteAllText((Join-Path $OutputDirectory ($Label+'.stderr.log')),$stderrTask.GetAwaiter().GetResult())
    $proc.Dispose()
    $script:proc = $null
    $script:stderrTask = $null
}
try {
    Fixture (Join-Path $game 'Version.txt') '1.7.0 offline-mcp-fixture'
    Fixture (Join-Path $game 'Data/Core/About/About.xml') '<ModMetaData><name>核心夹具</name><packageId>ludeon.rimworld</packageId></ModMetaData>'
    Fixture (Join-Path $profile 'Config/ModsConfig.xml') '<ModsConfigData><version>1.7.0</version><activeMods><li>ludeon.rimworld</li></activeMods></ModsConfigData>'
    Fixture (Join-Path $profile 'Prerequisites.json') '{"version":1,"prerequisites":[]}'
    $id='20261203-010000-a1b2c3'
    $run=Join-Path $data "runs/$id"
    Fixture (Join-Path $records "$id.json") (@{runId=$id;status='Completed';requestedCase='Mcp.Fixture';createdAtUtc='2026-12-03T01:00:00Z';gameVersion='fixture';gameFingerprint='fixture-fingerprint';dependencies=@{harness='fixture'};summary=@{error=1};cause='fixture failure';evidence="runs/$id"} | ConvertTo-Json)
    Fixture (Join-Path $run 'Result.json') '{"summary":{"pass":1,"fail":0},"cases":[{"id":"Fixture","status":"Pass","log":"RAW_SENTINEL"}]}'
    Fixture (Join-Path $run 'TestPlanResult.json') '{"overallStatus":"PASS","summary":{"pass":1},"blockedAt":"fixture-step","lastProven":"previous-step","cause":"fixture-cause","abortReason":"fixture-abort","framePerformance":{"status":"complete","frameCount":120,"meanFrameMs":8.5,"maxFrameMs":12.0}}'
    Fixture (Join-Path $run 'SavePerfReport.json') ('{"runId":"' + $id + '","status":"complete","deepRequested":true,"deepMeasurement":{"mode":"instrumented","phases":[{"speed":"Superfast","status":"complete","window":{"summary":{"sampleCount":120},"saveMetrics":{"tps":210,"methodMetrics":{"byMod":[{"packageId":"fixture.mod","selfMs":85}],"topMethodsBySelf":[{"label":"Auto:Fixture.Tick","identities":[{"Assembly":"Fixture","PackageId":"fixture.mod"}]}],"callTree":{"nodes":[{"label":"OMIT_CALL_TREE"}]}}}}}]}}')
    $planResult=[IO.File]::ReadAllText((Join-Path $run 'TestPlanResult.json')) | ConvertFrom-Json -AsHashtable
    $planResult.cases=@(1..20 | ForEach-Object { @{id="Passed.$_";status='PASS';phases=@{assert=@(@{index=1;phase='Assert';element='AssertTrue';status='PASS';message='成功'})}} })
    $planResult.cases+=@{id='Failed.21';status='ERROR';phases=@{
        arrange=@(@{index=1;phase='Arrange';element='ReadProbe';status='ERROR';errorKind='PROBE_ERROR';message='准备失败';resultSummary=@{observed=42}})
        act=@(@{index=2;phase='Act';element='Invoke';status='ERROR';errorKind='TOOL_ERROR';message='执行失败'})
        assert=@(@{index=1;phase='Assert';element='AssertTrue';status='FAIL';errorKind='ASSERTION_FAILED';message='断言失败';resultSummary=@{expected=$true;actual=$false}},@{index=2;phase='Assert';element='AssertFalse';status='SKIPPED';message='跳过'})
        cleanup=@(@{index=1;phase='Cleanup';element='Invoke';status='ERROR';message='清理失败'})
    }}
    Fixture (Join-Path $run 'TestPlanResult.json') ($planResult | ConvertTo-Json -Depth 20)
    Fixture (Join-Path $run 'LaunchStages.json') '{"stages":[{"name":"fixture","status":"proven"}]}'
    Fixture (Join-Path $run 'Player.log') ('RAW_LOG_SENTINEL' * 10000)
    Fixture (Join-Path $run 'Player.stderr.log') 'System.OutOfMemoryException: synthetic stderr'
    Fixture (Join-Path $records '20261203-010001-a1b2c4.json') '{"runId":"20261203-010001-a1b2c4","evidence":"../escape"}'
    Fixture (Join-Path $records '20261203-010002-a1b2c5.json') '{broken'
    $warmId='20261203-010003-a1b2c6'
    Fixture (Join-Path $records "$warmId.json") (@{runId=$warmId;status='Passed';evidence="runs/WarmRuns/$warmId"} | ConvertTo-Json)
    Fixture (Join-Path $data "runs/WarmRuns/$warmId/WarmRunEvidence.json") '{"launchStages":{"stages":[{"name":"warm","status":"proven"}]}}'
    Fixture (Join-Path $data "runs/WarmRuns/$warmId/TestPlanResult.json") '{"runtimeHealth":{"logSummary":{"available":true,"source":"RuntimeAgent","afterSequence":20,"throughSequence":22,"scannedEntries":2,"errorCount":1,"warningCount":1,"exceptionCount":0,"truncated":false,"samples":["只属于本轮的错误"]}}}'
    $largeId='20261203-010004-a1b2c7'
    Fixture (Join-Path $records "$largeId.json") (@{runId=$largeId;status='Completed';evidence="runs/$largeId"} | ConvertTo-Json)
    Fixture (Join-Path $data "runs/$largeId/Result.json") (@{cases=@(1..25 | ForEach-Object { @{id="Case.$_";status='Error';message=('长' * 1000);rawLog='OMIT_CASE_LOG'} })} | ConvertTo-Json -Depth 8)
    Fixture (Join-Path $data "runs/$largeId/Player.stderr.log") 'Error: synthetic startup failure'
    Fixture (Join-Path $data "runs/$largeId/TestPlanResult.json") (@{cases=@(@{id='Bulk';phases=@{assert=@(1..25 | ForEach-Object { @{index=$_;phase='Assert';element='AssertTrue';status='FAIL';message=('长' * 1000);rawLog='OMIT_STEP_LOG';resultSummary=@{values=@(1..40 | ForEach-Object { '宽' * 1000 })}} })}})} | ConvertTo-Json -Depth 12)
    $valid='<TestPlan version="1" observeFramePerformance="false"><TestCase id="Mcp.Valid"><Assert><AssertTrue value="true" /></Assert></TestCase></TestPlan>'
    $plan=Join-Path $OutputDirectory 'valid-plan.xml'
    Fixture $plan $valid
    Start-Server @()
    $null = Rpc 'tools/list' @{} -32002
    Check $true '未初始化工具请求被拒绝'
    $null = Rpc 'ping'
    Check $true '初始化之前允许 ping'
    $null = Rpc 'initialize' @{} -32602
    $init=Rpc 'initialize' @{protocolVersion='unsupported';capabilities=@{};clientInfo=@{name='离线测试';version='1.0'}}
    Check ($init.protocolVersion -ceq '2025-11-25' -and $init.capabilities.Contains('tools')) '版本协商回退并声明 tools 能力'
    $null = Rpc 'tools/list' @{} -32002
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    $null = Rpc 'ping'
    Check $true 'initialized 通知无响应并完成生命周期'
    $null = Rpc 'initialize' @{protocolVersion='2025-11-25'} -32600
    Check $true '重复 initialize 被拒绝'
    $listed=Rpc 'tools/list'
    $expected=@('environment_status','configure_mode','detect_environment','read_save_mods','profile_list','profile_inspect','profile_preflight','find_step','validate_plan','start_case_run','start_warm_run','profile_save','warm_session_control','job_status','job_cancel','list_runs','get_run_evidence') | ForEach-Object {'harness_'+$_}
    Check (@(Compare-Object ($expected | Sort-Object) ($listed.tools.name | Sort-Object)).Count -eq 0) '工具清单包含环境探测、模式配置、存档 MOD 读取、存档性能分析与原有 13 项操作'
    Check (@($listed.tools | Where-Object {$_.inputSchema.type -ne 'object' -or $_.inputSchema.additionalProperties -ne $false -or $_.description -notmatch '[\u4e00-\u9fff]'}).Count -eq 0) '所有工具声明严格 JSON Schema 与中文说明'
    $environment=Tool 'harness_environment_status'
    Check ([string]::Equals($environment.repoRoot,$repo,[StringComparison]::OrdinalIgnoreCase)) '从子目录自动向上寻根'
    Check ($environment.storage.mode -eq 'LocalDirectory' -and $environment.storage.online) '环境读取隔离 RATH_DATA_ROOT'
    Check ($environment.storage.dataRoot -eq $data -and $environment.storage.runsRoot -eq (Join-Path $data 'runs') -and $environment.storage.recordsRoot -eq $records -and $environment.storage.rimWorldVersion -eq '1.7.0 offline-mcp-fixture' -and -not $environment.storage.harmonyAvailable -and $environment.storage.artifacts.Contains('core')) '原生状态保留目录、游戏版本、Harmony 和产物字段'
    Check (($environment.pool | ConvertTo-Json -Depth 20) -match 'Uninitialized') '池查询保持未初始化状态'
    $resourcePolicy = Join-Path $data 'runs/game-pool/resource-policy.json'
    Fixture $resourcePolicy '{"DiskFloor":9223372036854775806,"DiskReserve":1}'
    $readOnlyEnvironment=Tool 'harness_environment_status'
    Check $readOnlyEnvironment.storage.online '只读状态不受写入空间预留限制'
    $spaceFailure=Tool 'harness_validate_plan' @{xml=$valid} -Fails
    Check (($spaceFailure | ConvertTo-Json -Depth 10) -match '可用空间或预留配置不足') '写入操作拒绝不足的空间预留'
    [IO.File]::WriteAllText($resourcePolicy,'{"DiskFloor":1,"DiskReserve":1}')
    $writeValidated=Tool 'harness_validate_plan' @{xml=$valid}
    Check ($writeValidated.exitCode -eq 0 -and @(Get-ChildItem -LiteralPath (Join-Path $data 'runs'),$records -Filter '.write-*' -Force).Count -eq 0) '有效空间预留下可写入且探针不留文件'
    [IO.File]::Delete($resourcePolicy)
    $profiles=Tool 'harness_profile_list'
    Check ($profiles.Contains('profiles')) '仓库 Profile 清单可用'
    $inspected=Tool 'harness_profile_inspect' @{profilePath=$profile}
    Check ($inspected.activeMods[0] -eq 'ludeon.rimworld' -and $inspected.files[0].path -eq (Join-Path $profile 'Prerequisites.json')) '外部中文及特殊字符 Profile 路径可读取'
    Check (-not $inspected.Contains('modsConfigXml')) 'Profile 返回摘要和文件指针'
    foreach ($bad in @((Join-Path $OutputDirectory '../escape'),'\\server\share\profile',(Join-Path $OutputDirectory 'name:stream'),(Join-Path $OutputDirectory 'CON'))) {
        $null = Tool 'harness_profile_inspect' @{profilePath=$bad} -Fails
    }
    $link=Join-Path $OutputDirectory 'linked-profile'
    [void](New-Item -ItemType Junction -Path $link -Target $profile)
    try { $null=Tool 'harness_profile_inspect' @{profilePath=$link} -Fails }
    finally { [IO.Directory]::Delete($link) }
    Check $true '路径穿越、UNC、ADS、设备名及重解析点均被拦截'
    $preflight=Tool 'harness_profile_preflight' @{profilePath=$profile;rimWorldPath=$game}
    Check (-not $preflight.Contains('jobId') -and $preflight.exitCode -eq 0) '前置检查同步完成，不需要二次轮询'
    $find=Tool 'harness_find_step' @{query='AssertTrue';limit=5}
    Check (-not $find.Contains('jobId') -and $find.exitCode -eq 0 -and ($find.result | ConvertTo-Json -Depth 30) -match 'AssertTrue') '真实 Controller find-step 同步返回匹配'
    $batch=Tool 'harness_find_step' @{query='FindPawn,ReadProbe,AssertEquals,MissingStep';limit=1}
    Check ($batch.exitCode -eq 0 -and $batch.result.steps.Count -eq 3 -and $batch.result.notFound[0] -eq 'MissingStep' -and $batch.result.steps[1].headlessCompatible -eq $true -and $batch.result.steps[1].required.root -eq 'ProbeRoot') '批量精确查询保留完整规格及未命中项，不受模糊查询 limit 截断'
    $fuzzy=Tool 'harness_find_step' @{query='气体';limit=5}
    Check ($fuzzy.result.matches[0].name -eq 'ReadGasDensity' -and $fuzzy.result.matches[0].summary.Length -ge 10 -and $fuzzy.result.matches[0].headlessCompatible -eq $true) '模糊查询经 MCP 传递中文摘要与 Headless 标记'
    foreach ($arguments in @(@{plan=$plan},@{xml=$valid})) {
        $validated=Tool 'harness_validate_plan' $arguments
        Check (-not $validated.Contains('jobId') -and $validated.exitCode -eq 0) $(if($arguments.ContainsKey('plan')){'文件 TestPlan 同步校验通过'}else{'内联 TestPlan 同步校验通过'})
    }
    $invalid=Tool 'harness_validate_plan' @{xml='<TestPlan version="1"><TestCase id="Bad"><Act><NoSuchStep /></Act></TestCase></TestPlan>'} -Fails
    Check ($invalid.exitCode -ne 0) '非法计划同步返回非零 exitCode 与 isError'
    $multi=Tool 'harness_validate_plan' @{xml='<TestPlan version="1"><TestCase id="Bad"><Act><Pause /><StepTicks ticks="bad" /></Act></TestCase></TestPlan>'} -Fails
    Check ($multi.exitCode -eq 2 -and -not $multi.result.ok -and $multi.result.message -and $multi.result.errors.Count -eq 2 -and $multi.result.totalErrorCount -eq 2 -and -not $multi.result.truncated -and $multi.result.errors[1].caseId -eq 'Bad' -and $multi.result.errors[1].phase -eq 'Act' -and $multi.result.errors[1].stepIndex -eq 2 -and $multi.result.errors[1].element -eq 'StepTicks') '多错误结构与原有失败消息及退出码经 MCP 完整传递'
    Check (-not [IO.Directory]::Exists((Join-Path $data 'tasks/control-panel/validation'))) '内联 XML 在进程内解析，不创建临时输入目录'
    $sessionName='mcp-offline-' + [guid]::NewGuid().ToString('N')
    $status=Tool 'harness_warm_session_control' @{command='status';sessionName=$sessionName} -Fails
    Check (-not $status.Contains('jobId') -and $status.exitCode -eq 1) '不存在会话的 status 同步返回退出码，不要求 profile 或游戏路径'
    $control=Tool 'harness_warm_session_control' @{command='stop';sessionName=$sessionName}
    $cancel=Tool 'harness_job_cancel' @{jobId=$control.jobId}
    $finished=Wait-Job $control.jobId
    Check (-not $cancel.accepted -and -not $finished.job.canCancel -and $finished.job.exitCode -eq 0) 'stop 保持异步作业且不能升级为强制关闭'
    $null=Tool 'harness_warm_session_control' @{command='reset';sessionName=$sessionName} -Fails
    Check $true 'reset 缺少必要输入时拒绝，未进入启动器'
    $null=Tool 'harness_start_case_run' @{profilePath=(Join-Path $OutputDirectory 'missing-profile');rimWorldPath=$game} -Fails
    $null=Tool 'harness_start_warm_run' @{profilePath=$profile;rimWorldPath=$game;plan=(Join-Path $OutputDirectory '../bad.xml')} -Fails
    $badSave=Tool 'harness_profile_save' @{profilePath=$profile;rimWorldPath=$game;savePath=$plan;deep=$true} -Fails
    Check (($badSave | ConvertTo-Json -Depth 10) -match '\.rws') '存档入口在启动前拒绝非 .rws 文件'
    Check $true '单轮与常驻入口在无效输入边界拒绝，未启动游戏'
    foreach ($entry in @(
        @('harness_find_step',@{query='x';shell='whoami'}),
        @('harness_start_warm_run',@{profilePath=$profile;plan=$plan;command='ForceRelease'}),
        @('harness_find_step',@{query='x';limit=0}),
        @('harness_job_status',@{jobId='x';waitSeconds=-1}),
        @('harness_job_status',@{jobId='x';waitSeconds=61}),
        @('harness_job_status',@{jobId='x';waitSeconds=0.5}),
        @('harness_warm_session_control',@{command='ForceRelease'}),
        @('harness_profile_inspect',@{profilePath=1}),
        @('harness_validate_plan',@{xml=$valid;plan=$plan}),
        @('harness_validate_plan',@{}),
        @('ForceRelease',@{})
    )) { $null=Rpc 'tools/call' @{name=$entry[0];arguments=$entry[1]} -32602 }
    Check $true '未知工具、Shell 字段、ForceRelease、类型、范围及互斥参数均返回 -32602'
    $null=Rpc 'tools/call' @{name='harness_find_step';arguments=@{query=('x' * 257)}} -32602
    Check $true '步骤查询保留 256 字符的协议参数上限'
    $rejectedQuery=Tool 'harness_find_step' @{query='--file'} -Fails
    Check ($rejectedQuery.error -match '1–256.*不能以连字符开头') '步骤查询保留连字符开头的工具错误返回'
    Send-Raw '{"jsonrpc":"2.0","id":"duplicate-arg","method":"tools/call","params":{"name":"harness_find_step","arguments":{"query":"a","query":"b"}}}'
    $response=Read-Frame
    Check ($response.id -ceq 'duplicate-arg' -and $response.error.code -eq -32602) '重复工具参数被拒绝并保持字符串 ID'
    $missing=Tool 'harness_job_status' @{jobId='missing'} -Fails
    Check ($missing.error.Length -gt 0) '未知作业返回 isError 工具错误'
    $runs=Tool 'harness_list_runs' @{limit=2}
    Check ($runs.runs.Count -eq 2 -and $runs.truncated -and $runs.errors.Count -eq 0 -and -not $runs.Contains('storage') -and -not $runs.storageOffline) '运行列表只读取最近两个文件，跳过范围外损坏记录并省略 storage'
    $runsWithError=Tool 'harness_list_runs' @{limit=3}
    Check ($runsWithError.runs.Count -eq 2 -and $runsWithError.errors.Count -eq 1 -and $runsWithError.truncated) '读取范围内损坏文件占用上限且错误清晰返回'
    $evidence=Tool 'harness_get_run_evidence' @{runId=$id}
    $hotPhase=$evidence.savePerformance.deepMeasurement.phases[0]
    Check ($hotPhase.metrics.tps -eq 210 -and $hotPhase.byMod[0].packageId -eq 'fixture.mod' -and $hotPhase.topMethods[0].identities[0].packageId -eq 'fixture.mod' -and ($evidence | ConvertTo-Json -Depth 25) -notmatch 'OMIT_CALL_TREE') '存档证据公开 TPS 和方法、MOD 热点摘要，保留完整树在原文件'
    Check ($evidence.artifacts['Result.json'].summary.pass -eq 1 -and $evidence.artifacts['TestPlanResult.json'].overallStatus -eq 'PASS') '标准结果证据摘要可解析'
    Check ($evidence.artifacts['LaunchStages.json'].stages[0].status -eq 'proven' -and $evidence.framePerformance.meanFrameMs -eq 8.5) '启动阶段及帧性能保持结构化数值'
    Check ($evidence.record.requestedCase -eq 'Mcp.Fixture' -and $evidence.record.cause -eq 'fixture failure' -and $evidence.record.gameFingerprint -eq 'fixture-fingerprint' -and $evidence.record.summary.error -eq 1) '运行摘要保留启动器实际用例、失败原因、计数与指纹字段'
    Check ($evidence.artifacts['Result.json'].cases.items[0].id -eq 'Fixture' -and $evidence.artifacts['Result.json'].cases.items[0].status -eq 'Pass' -and $evidence.artifacts['Result.json'].cases.total -eq 1 -and -not $evidence.artifacts['Result.json'].cases.truncated) '用例摘要保留 ID、状态和截断计数'
    Check ($evidence.artifacts['TestPlanResult.json'].blockedAt -eq 'fixture-step' -and $evidence.artifacts['TestPlanResult.json'].lastProven -eq 'previous-step' -and $evidence.artifacts['TestPlanResult.json'].cause -eq 'fixture-cause' -and $evidence.artifacts['TestPlanResult.json'].abortReason -eq 'fixture-abort') 'TestPlan 失败步骤、最近成功步骤与中止原因保留'
    $failedSteps=$evidence.artifacts['TestPlanResult.json'].failedSteps
    Check ($failedSteps.total -eq 4 -and -not $failedSteps.truncated -and $failedSteps.items.Count -eq 4 -and ($failedSteps.items.phase -join ',') -ceq 'Arrange,Act,Assert,Cleanup' -and @($failedSteps.items | Where-Object {$_.caseId -cne 'Failed.21'}).Count -eq 0) '失败摘要检查全部用例及四阶段，包含第 21 个用例并排除成功和跳过步骤'
    Check ($failedSteps.items[1].index -eq 2 -and $failedSteps.items[2].element -eq 'AssertTrue' -and $failedSteps.items[2].errorKind -eq 'ASSERTION_FAILED' -and $failedSteps.items[2].message -eq '断言失败' -and $failedSteps.items[2].resultSummary.actual -eq $false) '失败摘要保留步骤身份、错误种类、消息与断言观测值'
    $expectedEvidenceFiles = @('Result.json','TestPlanResult.json','LaunchStages.json','SavePerfReport.json')
    Check (@(Compare-Object $expectedEvidenceFiles $evidence.files.name).Count -eq 0 -and ($evidence | ConvertTo-Json -Depth 40) -notmatch 'RAW_SENTINEL|RAW_LOG_SENTINEL') '返回原始 JSON 指针且不倾倒用例详情或日志'
    Check (-not $evidence.Contains('storage') -and -not $evidence.Contains('detail') -and -not $evidence.storageOffline) '证据响应省略完整 storage 与固定提示串'
    Check ($evidence.logSummary.errorCount -eq 1 -and $evidence.logSummary.exceptionCount -eq 1 -and
        $evidence.logSummary.files -contains 'Player.log' -and $evidence.logSummary.files -contains 'Player.stderr.log' -and
        $evidence.logSummary.samples[0] -match 'synthetic stderr') '在 stdout 存在时仍汇总只写入 stderr 的异常'
    $modePath = Join-Path $records 'runtime-mode.json'
    Fixture $modePath '{"schema":1,"executionMode":"Lightweight"}'
    try {
        $crossMode = Tool 'harness_get_run_evidence' @{runId=$id}
        Check (-not $crossMode.storageOffline -and $crossMode.directory -eq $evidence.directory -and $crossMode.artifacts['Result.json'].summary.pass -eq 1) '默认轻量模式仍返回标准运行的目录、结果和在线状态'
    } finally { [IO.File]::Delete($modePath) }
    $warmEvidence=Tool 'harness_get_run_evidence' @{runId=$warmId}
    Check ($warmEvidence.artifacts['WarmRunEvidence.json'].launchStages.stages[0].name -eq 'warm') '常驻运行证据目录可解析'
    Check ($warmEvidence.logSummary.available -and $warmEvidence.logSummary.afterSequence -eq 20 -and
        $warmEvidence.logSummary.throughSequence -eq 22 -and $warmEvidence.logSummary.warningCount -eq 1 -and
        $warmEvidence.logSummary.samples[0] -ceq '只属于本轮的错误') '用常驻计划 RunId 读取该轮的游标日志摘要'
    $largeEvidence=Tool 'harness_get_run_evidence' @{runId=$largeId}
    Check ($largeEvidence.logSummary.available -and $largeEvidence.logSummary.file -eq 'Player.stderr.log' -and
        $largeEvidence.logSummary.errorCount -eq 1) '只有 stderr 的启动失败仍有日志摘要'
    $caseSummary=$largeEvidence.artifacts['Result.json'].cases
    Check ($caseSummary.total -eq 25 -and $caseSummary.truncated -and $caseSummary.items.Count -eq 20 -and $caseSummary.items[0].message.Length -lt 600 -and ($largeEvidence | ConvertTo-Json -Depth 30) -notmatch 'OMIT_CASE_LOG') '大证据按用例数与字符串长度截断且省略原始日志字段'
    $bulkSteps=$largeEvidence.artifacts['TestPlanResult.json'].failedSteps
    Check ($bulkSteps.total -eq 25 -and $bulkSteps.truncated -and $bulkSteps.items.Count -eq 20 -and $bulkSteps.items[0].message.Length -lt 600 -and $bulkSteps.items[0].resultSummary.Length -le 2060 -and $bulkSteps.items[0].resultSummary -match '已截断' -and ($largeEvidence | ConvertTo-Json -Depth 30) -notmatch 'OMIT_STEP_LOG') '失败步骤限制条数、消息和单步结果总长并标明截断'
    $null=Tool 'harness_get_run_evidence' @{runId='20261203-010001-a1b2c4'} -Fails
    $null=Tool 'harness_get_run_evidence' @{runId='../escape'} -Fails
    Check $true '恶意记录 evidence 与 RunId 穿越被拒绝'
    $failedLaunch=Tool 'harness_start_warm_run' @{profilePath=$profile;rimWorldPath=$game;plan=$plan;sessionName=$sessionName}
    $failedLaunchResult=Wait-Job $failedLaunch.jobId
    Check ($failedLaunchResult.job.exitCode -ne 0 -and $failedLaunchResult.runId -match '^\d{8}-\d{6}-[a-f0-9]{6}$') '真实常驻脚本在缺少游戏程序时安全失败，并输出本次计划 RunId'
    $failedLaunchEvidence=Tool 'harness_get_run_evidence' @{runId=$failedLaunchResult.runId}
    Check ($failedLaunchEvidence.record.status -eq 'Failed' -and $failedLaunchEvidence.record.evidence -eq ('runs/WarmRuns/' + $failedLaunchResult.runId)) '启动前失败可用 job_status 的 RunId 直接查询本次失败记录'
    $null=Rpc 'unknown/method' @{} -32601
    $null=Rpc 'tools/list' @{cursor='invalid'} -32602
    Send-Raw '{'
    Check ((Read-Frame).error.code -eq -32700) '非法 JSON 返回 -32700 并保留连接'
    foreach ($invalidFrame in @('[]','{"jsonrpc":"1.0","id":100,"method":"ping"}','{"jsonrpc":"2.0","id":null,"method":"ping"}','{"jsonrpc":"2.0","id":1,"id":2,"method":"ping"}')) {
        Send-Raw $invalidFrame
        Check ((Read-Frame).error.code -eq -32600) '非法请求信封返回 -32600'
    }
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/unknown"}'
    Send-Raw '{"jsonrpc":"2.0","method":"tools/call","params":{"name":"harness_start_case_run","arguments":{}}}'
    $null=Rpc 'ping'
    Check $true '通知不返回响应，通知形式工具调用无副作用'
    Send-Raw '{"jsonrpc":"2.0","id":"slow-query","method":"tools/call","params":{"name":"harness_environment_status","arguments":{}}}'
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"\u0073low-query"}}'
    $null=Rpc 'ping'
    Check $true '较慢查询期间可处理 ping，取消通知抑制查询响应'
    Send-Raw (ConvertTo-Json -InputObject @{jsonrpc='2.0';id='cancel-validation';method='tools/call';params=@{name='harness_validate_plan';arguments=@{xml=$valid}}} -Depth 8 -Compress)
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"cancel-validation"}}'
    $null=Rpc 'ping'
    Stop-Server 'default'
    Check (-not [IO.Directory]::Exists((Join-Path $data 'tasks/control-panel/validation'))) '取消内联校验后关闭连接也不产生临时输入目录'
    foreach($jobPid in $jobPids) { Check ($null -eq (Get-Process -Id $jobPid -ErrorAction SilentlyContinue)) '已完成的离线作业无进程残留' }
    Start-Server @('--repo',$repo)
    $init=Rpc 'initialize' @{protocolVersion='2025-06-18';capabilities=@{};clientInfo=@{name='显式路径';version='1'}}
    Check ($init.protocolVersion -eq '2025-06-18') '兼容 2025-06-18 版本协商'
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    $null=Rpc 'tools/list'
    $legacyFind=Tool 'harness_find_step' @{query='AssertTrue'}
    Check ($legacyFind.exitCode -eq 0) '2025-06-18 客户端可直接消费单份 JSON 文本结果'
    Stop-Server 'explicit-repo'
    # 固定离线桥接夹具只转交参数和等待文件信号，不包含游戏程序或启动逻辑。
    $fakeRepo=Join-Path $OutputDirectory 'protocol-fixture-repo'
    Fixture (Join-Path $fakeRepo 'launcher/run-tests.ps1') '# 离线仓库标记，不执行游戏。'
    Fixture (Join-Path $fakeRepo 'launcher/lib/PanelBridge.ps1') @'
param([string]$Action,[string]$RequestBase64)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if($Action -ne 'Launch') { throw '存储状态不得调用桥接脚本。' }
$request=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($RequestBase64)) | ConvertFrom-Json
$session=$request.parameters.SessionName
$directory=Join-Path $env:RATH_DATA_ROOT 'runs/20261203-010000-a1b2c3'
if($session -eq 'invalid-path') { $directory=Join-Path $env:RATH_DATA_ROOT 'runs/not-a-run' }
Write-Output ('[Harness Launcher] Run directory: ' + $directory)
if($session -eq 'slow-status') {
    $deadline=[DateTime]::UtcNow.AddSeconds(25)
    while(-not [IO.File]::Exists((Join-Path $root 'status.release'))) {
        if([DateTime]::UtcNow -gt $deadline) { throw '离线 status 门闩超时。' }
        Start-Sleep -Milliseconds 25
    }
}
if($session -eq 'slow') {
    $deadline=[DateTime]::UtcNow.AddSeconds(25)
    while(-not [IO.File]::Exists((Join-Path $root 'slow.release'))) {
        if([DateTime]::UtcNow -gt $deadline) { throw '离线门闩超时。' }
        Start-Sleep -Milliseconds 25
    }
}
if($session -eq 'eof') {
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    while(-not [IO.File]::Exists((Join-Path $root 'eof.release'))) {
        if([DateTime]::UtcNow -gt $deadline) { throw '离线 EOF 门闩超时。' }
        Start-Sleep -Milliseconds 25
    }
}
if($request.parameters.Command -eq 'run') {
    if($session -ne 'no-plan-id') { Write-Output '[WarmSession] Plan RunId: 20261203-010003-a1b2c6' }
    if($session -eq 'failed-plan') { exit 2 }
    if($session -ne 'no-plan-id') { Write-Output ('[WarmSession] Run complete. PID=0 decision=reuse reset=True evidence=' + (Join-Path $env:RATH_DATA_ROOT 'runs/WarmRuns/20261203-010003-a1b2c6')) }
}
@{command=$request.parameters.Command;sessionName=$session;parameters=$request.parameters} | ConvertTo-Json -Depth 10 -Compress
'@
    Start-Server @('--repo',$fakeRepo)
    $null=Rpc 'initialize' @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='可控离线桥接';version='1'}}
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    Send-Raw '{"jsonrpc":"2.0","id":"status-cancel","method":"tools/call","params":{"name":"harness_warm_session_control","arguments":{"command":"status","sessionName":"slow-status"}}}'
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"status-cancel"}}'
    $null=Rpc 'ping'
    Fixture (Join-Path $fakeRepo 'status.release') 'release'
    Check $true '同步 status 支持取消等待且连接仍可处理 ping'
    Send-Raw '{"jsonrpc":"2.0","id":"job-create","method":"tools/call","params":{"name":"harness_warm_session_control","arguments":{"command":"stop","sessionName":"slow"}}}'
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"job-create"}}'
    $created=Read-Frame
    $createdResult=$created.result.content[0].text | ConvertFrom-Json -AsHashtable
    Check ($created.id -ceq 'job-create' -and $createdResult.jobId.Length -eq 32) '常驻控制受理后仍返回 jobId，不被请求取消通知隐藏'
    $slowId=$createdResult.jobId
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do {
        $running=Tool 'harness_job_status' @{jobId=$slowId;waitSeconds=0}
        if($running.runId) { break }
        Start-Sleep -Milliseconds 25
    } while($clock.Elapsed.TotalSeconds -lt 8)
    Check ($running.runId -eq $id -and $null -eq $running.job.exitCode) '运行中作业可由已解析目录带出 RunId'
    $clock.Restart()
    $timed=Tool 'harness_job_status' @{jobId=$slowId;waitSeconds=1}
    Check ($null -eq $timed.job.exitCode -and $clock.Elapsed.TotalSeconds -ge 0.7 -and $clock.Elapsed.TotalSeconds -lt 5) '长轮询超时返回运行快照且不等待整个作业'
    Send-Raw (ConvertTo-Json -InputObject @{jsonrpc='2.0';id='cancel-wait';method='tools/call';params=@{name='harness_job_status';arguments=@{jobId=$slowId;waitSeconds=60}}} -Depth 8 -Compress)
    $null=Rpc 'ping'
    $clock.Restart()
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"cancel-wait"}}'
    $null=Rpc 'ping'
    $stillRunning=Tool 'harness_job_status' @{jobId=$slowId}
    Check ($clock.Elapsed.TotalSeconds -lt 5 -and $null -eq $stillRunning.job.exitCode) '取消通知提前结束长轮询等待，未取消作业且连接仍可响应'
    foreach($attempt in 1..18) {
        $requestId="cancel-slot-$attempt"
        Send-Raw (ConvertTo-Json -InputObject @{jsonrpc='2.0';id=$requestId;method='tools/call';params=@{name='harness_job_status';arguments=@{jobId=$slowId;waitSeconds=60}}} -Depth 8 -Compress)
        Send-Raw (ConvertTo-Json -InputObject @{jsonrpc='2.0';method='notifications/cancelled';params=@{requestId=$requestId}} -Compress)
        $null=Rpc 'ping'
    }
    Check $true '未完成作业的长轮询反复取消后仍可进入请求，未耗尽 16 个处理名额'
    Send-Raw (ConvertTo-Json -InputObject @{jsonrpc='2.0';id='complete-wait';method='tools/call';params=@{name='harness_job_status';arguments=@{jobId=$slowId;waitSeconds=60}}} -Depth 8 -Compress)
    $null=Rpc 'ping'
    Fixture (Join-Path $fakeRepo 'slow.release') 'release'
    $completed=Read-Frame
    $completedResult=$completed.result.content[0].text | ConvertFrom-Json -AsHashtable
    [void]$jobPids.Add([int]$completedResult.job.processId)
    Check ($completed.id -ceq 'complete-wait' -and $completedResult.job.exitCode -eq 0 -and $completedResult.result.command -eq 'stop') '作业完成会提前唤醒 60 秒长轮询'
    $clock.Restart()
    $finished=Tool 'harness_job_status' @{jobId=$slowId;waitSeconds=60}
    Check ($finished.job.exitCode -eq 0 -and $clock.Elapsed.TotalSeconds -lt 5) '已完成作业的长轮询立即返回'
    $synchronous=Tool 'harness_warm_session_control' @{command='status';sessionName='forwarded'}
    Check (-not $synchronous.Contains('jobId') -and $synchronous.exitCode -eq 0 -and $synchronous.result.command -eq 'status' -and $synchronous.result.sessionName -eq 'forwarded') 'status 同步返回退出码及解析后的会话状态'
    foreach($command in @('reset','stop')) {
        $controlArguments=@{command=$command;sessionName='forwarded'}
        if($command -eq 'reset') { $controlArguments.profilePath=$profile; $controlArguments.rimWorldPath=$game }
        $started=Tool 'harness_warm_session_control' $controlArguments
        $finished=Wait-Job $started.jobId
        Check ($finished.job.exitCode -eq 0 -and $finished.result.command -eq $command -and $finished.result.sessionName -eq 'forwarded') "离线桥接核对 $command 命令和会话名转交"
        if($command -eq 'reset') { Check ($finished.result.parameters.ProfilePath -eq $profile -and $finished.result.parameters.RimWorldPath -eq $game) 'reset 的显式 profile 与游戏路径通过原有参数数组传递' }
    }
    $warmStart=Tool 'harness_start_warm_run' @{profilePath=$profile;rimWorldPath=$game;plan=$plan;sessionName='warm-id'}
    $warmResult=Wait-Job $warmStart.jobId
    Check ($warmResult.runId -eq $warmId -and $warmResult.job.runDirectory -eq $run) '常驻计划返回本次 WarmRuns 的 RunId，并保留启动目录用于协作取消'
    $failedWarm=Tool 'harness_start_warm_run' @{profilePath=$profile;rimWorldPath=$game;plan=$plan;sessionName='failed-plan'}
    $failedWarmResult=Wait-Job $failedWarm.jobId
    Check ($failedWarmResult.job.exitCode -eq 2 -and $failedWarmResult.runId -eq $warmId) '常驻计划在完成前失败仍保留本次计划 RunId'
    $unknownWarm=Tool 'harness_start_warm_run' @{profilePath=$profile;rimWorldPath=$game;plan=$plan;sessionName='no-plan-id'}
    $unknownWarmResult=Wait-Job $unknownWarm.jobId
    Check ($null -eq $unknownWarmResult.runId) '缺少本次计划标识时不把底层启动目录当作计划 RunId'
    $badStart=Tool 'harness_warm_session_control' @{command='stop';sessionName='invalid-path'}
    $badResult=Wait-Job $badStart.jobId
    Check ($null -eq $badResult.runId) '非正式运行目录不伪造 RunId'
    # 保留记录目录，以真实重解析点使运行目录离线，再验证摘要仍可读取。
    $offlineRunsPath = Join-Path $data 'runs'
    $offlineRunsSaved = Join-Path $data 'runs-offline-saved'
    [IO.Directory]::Move($offlineRunsPath,$offlineRunsSaved)
    [void](New-Item -ItemType Junction -Path $offlineRunsPath -Target $offlineRunsSaved)
    $offlineRuns=Tool 'harness_list_runs' @{limit=1}
    $offlineEvidence=Tool 'harness_get_run_evidence' @{runId=$id}
    Check ($offlineRuns.storageOffline -and $offlineRuns.reason -match '重解析点' -and $offlineEvidence.storageOffline -and $offlineEvidence.reason -match '重解析点' -and $offlineEvidence.files.Count -eq 0 -and $offlineEvidence.errors.Count -gt 0) '离线列表与证据保留本机摘要和明确原因，不返回庞大 storage'
    $eofStart=Tool 'harness_warm_session_control' @{command='stop';sessionName='eof'}
    $eofStatus=Tool 'harness_job_status' @{jobId=$eofStart.jobId}
    Send-Raw (ConvertTo-Json -InputObject @{jsonrpc='2.0';id='eof-wait';method='tools/call';params=@{name='harness_job_status';arguments=@{jobId=$eofStart.jobId;waitSeconds=60}}} -Depth 8 -Compress)
    $null=Rpc 'ping'
    $clock.Restart()
    Stop-Server 'controlled-offline' (Join-Path $fakeRepo 'eof.release')
    [IO.Directory]::Delete($offlineRunsPath)
    [IO.Directory]::Move($offlineRunsSaved,$offlineRunsPath)
    Check ($clock.Elapsed.TotalSeconds -lt 5) '连接 EOF 提前结束长轮询，不等候后台命令或强杀进程'
    $eofProcess=Get-Process -Id $eofStatus.job.processId -ErrorAction SilentlyContinue
    if($eofProcess) { try { Check ($eofProcess.WaitForExit(5000)) 'EOF 后离线后台夹具自行退出' } finally { $eofProcess.Dispose() } }
    # 绑定卷夹具使用当前测试数据卷，不改动真实仓库的 storage.json。
    Fixture (Join-Path $fakeRepo 'launcher/game-pool.ps1') 'Write-Output ''{"slots":[]}'''
    $fixtureBinding=Join-Path $fakeRepo 'runs/records/storage.json'
    $fixtureMarker=Join-Path $data '.harness-data-id'
    $fixtureStore='22222222222222222222222222222222'
    $fixtureVolume=Get-HarnessVolumeId $data
    Fixture $fixtureMarker $fixtureStore
    $boundConfig=@{schema=1;dataRoot=$data;volumeId=$fixtureVolume;storeId=$fixtureStore}
    Fixture $fixtureBinding ($boundConfig | ConvertTo-Json -Compress)
    Start-Server @('--repo',$fakeRepo) -Bound
    $null=Rpc 'initialize' @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='绑定卷夹具';version='1'}}
    Send-Raw '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    $boundEnvironment=Tool 'harness_environment_status'
    Check ($boundEnvironment.storage.online -and $boundEnvironment.storage.mode -eq 'BoundVolume' -and $boundEnvironment.storage.dataRoot -eq $data) '原生查询识别真实卷 GUID 和匹配的目录标记'
    [IO.File]::WriteAllText($fixtureMarker,'wrong')
    $markerMismatch=Tool 'harness_environment_status'
    Check (-not $markerMismatch.storage.online -and $markerMismatch.storage.reason -match '身份不符') '目录标记不符时报告离线'
    [IO.File]::WriteAllText($fixtureMarker,$fixtureStore)
    $boundConfig.volumeId='11111111-1111-1111-1111-111111111111'
    Fixture $fixtureBinding ($boundConfig | ConvertTo-Json -Compress)
    $volumeMismatch=Tool 'harness_environment_status'
    Check (-not $volumeMismatch.storage.online -and $volumeMismatch.storage.reason -match '所在卷与已绑定数据卷不符') '卷 GUID 不符时报告离线'
    $boundConfig.volumeId=$fixtureVolume
    Fixture $fixtureBinding ($boundConfig | ConvertTo-Json -Compress)
    $boundRecovered=Tool 'harness_environment_status'
    Check $boundRecovered.storage.online '恢复原卷身份和标记后重新上线'
    Stop-Server 'bound-volume'
    $bindingAfter=if([IO.File]::Exists($binding)){(Get-FileHash -LiteralPath $binding).Hash}else{''}
    Check ($bindingBefore -eq $bindingAfter) '本机 E 盘绑定文件保持不变'
    Check (-not [IO.File]::Exists((Join-Path $game 'RimWorldWin64.exe')) -and -not [IO.Directory]::Exists((Join-Path $data 'runs/game-pool/slot-1'))) '虚拟游戏无可执行文件且测试未初始化游戏槽位'
} catch { $failure=$_.Exception.ToString(); throw }
finally {
    if ($proc) {
        if (-not $proc.HasExited) { $proc.Kill($true); [void]$proc.WaitForExit(10000) }
        if ($stderrTask) { [IO.File]::WriteAllText((Join-Path $OutputDirectory 'failure.stderr.log'),$stderrTask.GetAwaiter().GetResult()) }
        $proc.Dispose()
    }
    if ($offlineRunsSaved -and [IO.Directory]::Exists($offlineRunsSaved)) {
        if ([IO.Directory]::Exists($offlineRunsPath) -and (([IO.File]::GetAttributes($offlineRunsPath) -band [IO.FileAttributes]::ReparsePoint) -ne 0)) { [IO.Directory]::Delete($offlineRunsPath) }
        if (-not [IO.Directory]::Exists($offlineRunsPath)) { [IO.Directory]::Move($offlineRunsSaved,$offlineRunsPath) }
    }
    [IO.File]::WriteAllLines((Join-Path $OutputDirectory 'protocol.jsonl.log'),$transcript,[Text.UTF8Encoding]::new($false))
    [ordered]@{startedAt=$startedAt.ToString('o');endedAt=[DateTimeOffset]::Now.ToString('o');passed=($failure -eq '');checks=$checks;failure=$failure;exe=$exe;exeSha256=(Get-FileHash -LiteralPath $exe).Hash;dataRoot=$data;game='未启动；全部输入为合成夹具'} |
        ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'summary.json') -Encoding utf8
}
Write-Host "PASS mcp-server ($($checks.Count) checks): $OutputDirectory"
