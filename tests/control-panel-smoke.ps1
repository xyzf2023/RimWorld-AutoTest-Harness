#requires -Version 7
[CmdletBinding()]
param(
    [string]$OutputDirectory = '',
    [string]$PanelExe = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
if (-not $OutputDirectory) { $OutputDirectory = Join-Path (Get-HarnessTaskRoot 'control-panel-offline') ([guid]::NewGuid().ToString('N')) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $OutputDirectory.StartsWith((Join-Path $repo 'bin') + '\',[StringComparison]::OrdinalIgnoreCase)) {
    Assert-HarnessDataOutputPath $OutputDirectory (Get-HarnessRunsRoot)
}
Assert-HarnessStoragePath $OutputDirectory
if (Test-Path -LiteralPath $OutputDirectory) { throw "验证目录已存在：$OutputDirectory" }
$exe = if ($PanelExe) { [IO.Path]::GetFullPath($PanelExe) } else { Join-Path $repo 'bin/panel/RimWorldAutoTestHarness.Panel.exe' }
if (-not [IO.File]::Exists($exe)) { throw "未找到面板可执行文件：$exe。请先执行 build.bat --no-pause 或 tools/publish-panel-exe.ps1。" }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$data = Join-Path $OutputDirectory 'data'
$records = Join-Path $data 'records'
$game = Join-Path $OutputDirectory 'fake-game'
$profile = Join-Path $OutputDirectory "external profile's [测试]"
$checks = [Collections.Generic.List[string]]::new()
$startedAt = [DateTimeOffset]::Now
$process = $null
$stdoutTask = $null
$stderrTask = $null
$firstLine = ''
$failure = ''
$httpHandler = [Net.Http.HttpClientHandler]::new()
$httpHandler.UseProxy = $false
$client = [Net.Http.HttpClient]::new($httpHandler)
$client.Timeout = [TimeSpan]::FromSeconds(45)
$binding = Join-Path $repo 'runs/records/storage.json'
$bindingBefore = if ([IO.File]::Exists($binding)) { (Get-FileHash -LiteralPath $binding).Hash } else { '' }
function Write-Fixture([string]$Path,[string]$Content) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path,$Content,[Text.UTF8Encoding]::new($false))
}
function Check([bool]$Value,[string]$Name) {
    if (-not $Value) { throw "检查失败：$Name" }
    $checks.Add($Name)
    Write-Host "[PASS] $Name"
}
function Http([string]$Route,[string]$Method='GET',$Body=$null,[int]$Status=200,[hashtable]$Headers=@{},[switch]$WithoutToken,[switch]$WithoutOrigin,[string]$ContentType='application/json') {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method),$script:base + $Route)
    try {
        if ($Method -ne 'GET') {
            if (-not $WithoutToken) { [void]$request.Headers.TryAddWithoutValidation('X-Panel-Token',$script:token) }
            if (-not $WithoutOrigin) { [void]$request.Headers.TryAddWithoutValidation('Origin',$script:base) }
            $json = if ($null -eq $Body) { '{}' } elseif ($Body -is [string]) { $Body } else { ConvertTo-Json -InputObject $Body -Depth 30 -Compress }
            $request.Content = [Net.Http.StringContent]::new($json,[Text.Encoding]::UTF8,$ContentType)
        }
        foreach ($name in $Headers.Keys) {
            [void]$request.Headers.Remove($name)
            [void]$request.Headers.TryAddWithoutValidation($name,[string]$Headers[$name])
        }
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        try {
            $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ([int]$response.StatusCode -ne $Status) { throw "$Method $Route 预期 $Status，实际 $([int]$response.StatusCode)：$text" }
            $parsed = $null
            if ($response.Content.Headers.ContentType.MediaType -eq 'application/json') { $parsed = $text | ConvertFrom-Json -Depth 50 }
            return [pscustomobject]@{ Text=$text; Json=$parsed; Headers=$response.Headers.ToString(); Status=[int]$response.StatusCode }
        } finally { $response.Dispose() }
    } finally { $request.Dispose() }
}
function Wait-Job([string]$Id) {
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        $job = (Http "/api/job?id=$Id").Json
        if ($null -ne $job.exitCode) { return $job }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "离线命令等待超时：$Id"
}
function Run-Command($Body) {
    $started = (Http '/api/command/start' POST $Body).Json
    return Wait-Job $started.jobId
}
try {
    Write-Fixture (Join-Path $game 'Version.txt') '1.7.0 offline-http-fixture'
    Write-Fixture (Join-Path $game 'Data/Core/About/About.xml') '<ModMetaData><name>核心夹具</name><packageId>ludeon.rimworld</packageId></ModMetaData>'
    Write-Fixture (Join-Path $game 'Mods/Fixture/About/About.xml') '<ModMetaData><name>离线测试 MOD</name><packageId>panel.fixture</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>'
    foreach ($id in @('20261203-010000-a1b2c3','20261203-010001-a1b2c4')) {
        $run = Join-Path $data "runs/$id"
        Write-Fixture (Join-Path $records "$id.json") (@{runId=$id;status='Passed';evidence="runs/$id";gameVersion='fixture';dependencyFingerprint='fixture'} | ConvertTo-Json)
        Write-Fixture (Join-Path $run 'Result.json') '{"summary":{"pass":1,"fail":0},"cases":[{"id":"Fixture","status":"Pass"}]}'
        Write-Fixture (Join-Path $run 'TestPlanResult.json') '{"overallStatus":"PASS","summary":{"pass":1},"cases":[{"id":"Panel.Raw","status":"ERROR","phases":{"assert":[{"index":1,"phase":"Assert","element":"AssertTrue","status":"FAIL","message":"保留面板原始详情","resultSummary":{"actual":false}}]}}],"framePerformance":{"status":"complete","captureId":"fixture","frameCount":120,"meanFrameMs":8.5,"maxFrameMs":12.0,"comparison":{"status":"comparable"}}}'
        Write-Fixture (Join-Path $run 'SavePerfReport.json') ('{"runId":"' + $id + '","status":"complete","measurement":{"mode":"baseline","phases":[{"speed":"Normal","status":"complete","window":{"summary":{"sampleCount":120},"saveMetrics":{"tps":55,"topAllocationTypes":[{"type":"System.String","bytes":1024,"count":40}]}}}]}}')
        Write-Fixture (Join-Path $run 'LaunchStages.json') '{"runId":"fixture","stages":[{"name":"fixture","status":"proven"}]}'
    }
    Write-Fixture (Join-Path $records '20261203-010002-a1b2c5.json') '{"runId":"20261203-010002-a1b2c5","status":"Passed","evidence":"../escape"}'
    Write-Fixture (Join-Path $records '20261203-010003-a1b2c6.json') '{broken'
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.WorkingDirectory = $repo
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    foreach ($argument in @('--port','0','--no-browser','--rimworld-path',$game)) { $start.ArgumentList.Add($argument) }
    $start.Environment['RATH_DATA_ROOT'] = $data
    $start.Environment['RATH_RECORDS_ROOT'] = $records
    $start.Environment['RIMWORLD_DIR'] = $game
    $start.Environment.Remove('RIMWORLD_HARMONY_DLL') | Out-Null
    # 即使继承了宿主的 URL 配置，也不能扩大面板监听范围。
    $start.Environment['ASPNETCORE_URLS'] = 'http://0.0.0.0:19999'
    $start.Environment['Kestrel__Endpoints__Injected__Url'] = 'http://0.0.0.0:19998'
    # 确认冲突的浏览器开关会立即以非零退出码拒绝，不进入交互等待。
    $conflictStart = [Diagnostics.ProcessStartInfo]::new($exe)
    $conflictStart.WorkingDirectory = $repo
    $conflictStart.UseShellExecute = $false
    $conflictStart.CreateNoWindow = $true
    $conflictStart.RedirectStandardOutput = $true
    $conflictStart.RedirectStandardError = $true
    foreach ($argument in @('--open-browser','--no-browser')) { $conflictStart.ArgumentList.Add($argument) }
    $conflictProc = [Diagnostics.Process]::Start($conflictStart)
    try {
        if (-not $conflictProc.WaitForExit(15000)) { $conflictProc.Kill($true); throw '冲突参数进程未在预期时间内退出。' }
        Check ($conflictProc.ExitCode -ne 0) '冲突的 --open-browser 与 --no-browser 参数被立即拒绝'
    } finally { $conflictProc.Dispose() }
    $process = [Diagnostics.Process]::Start($start)
    $stderrTask = $process.StandardError.ReadToEndAsync()
    $lineTask = $process.StandardOutput.ReadLineAsync()
    if (-not $lineTask.Wait(30000)) { throw '面板启动超时。' }
    $firstLine = $lineTask.Result
    if ($firstLine -notmatch '^PANEL_URL=(http://127\.0\.0\.1:\d+)/$') { throw "面板未给出回环地址：$firstLine" }
    $script:base = $Matches[1]
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $listeners = @(& "$env:SystemRoot/System32/netstat.exe" -ano -p tcp | Where-Object { $_ -match ('\sLISTENING\s+' + $process.Id + '\s*$') })
    Check ($listeners.Count -eq 1 -and $listeners[0] -match '\s127\.0\.0\.1:\d+\s') '实际 TCP 套接字仅监听 127.0.0.1，忽略额外监听环境变量'
    $homeResponse = Http '/'
    Check ($homeResponse.Text -match '配置|面板' -and $homeResponse.Headers -match 'Content-Security-Policy') '首页与 CSP 安全头可用'
    Check ((Http '/app.js').Text.Length -gt 100 -and (Http '/style.css').Text.Length -gt 100) '离线前端资源可通过 HTTP 加载'
    $session = (Http '/api/session').Json
    $script:token = $session.token
    Check ($token.Length -eq 64) '启动期随机令牌可由同源页面取得'
    Check ([string]::Equals($session.repoRoot, $repo, [StringComparison]::OrdinalIgnoreCase)) '省略 --repo 时可自动向上定位 Harness 仓库根目录'
    $null = Http '/api/profile/create' POST @{path=$profile} 403 -WithoutToken
    $null = Http '/api/profile/create' POST @{path=$profile} 403 -WithoutOrigin
    $null = Http '/api/profile/create' POST @{path=$profile} 403 @{ 'X-Panel-Token'='bad' }
    $null = Http '/api/profile/create' POST @{path=$profile} 403 @{ Origin='http://evil.invalid' }
    $null = Http '/api/session' GET $null 403 @{Host='evil.invalid'}
    $null = Http '/api/session' GET $null 403 @{Origin='http://evil.invalid'}
    $null = Http '/api/session' GET $null 403 @{'Sec-Fetch-Site'='cross-site'}
    $null = Http '/api/profile/create' POST @{path=$profile} 415 -ContentType 'text/plain'
    $null = Http '/api/profile/create' POST '{' 400
    Check (-not [IO.Directory]::Exists($profile)) '令牌、Origin、Host、跨站请求、媒体类型和非法 JSON 均在写入前拒绝'
    $environment = (Http '/api/environment').Json
    Check (($environment | ConvertTo-Json -Depth 20) -match 'LocalDirectory') '环境 API 沿用隔离本地目录存储模式'
    Check (($environment | ConvertTo-Json -Depth 20) -match 'Uninitialized') '池状态 API 返回未初始化槽位，不初始化游戏池'
    $null = Http '/api/profiles'
    $created = (Http '/api/profile/create' POST @{path=$profile}).Json
    Check ([IO.File]::Exists((Join-Path $profile 'Config/ModsConfig.xml'))) '外部 Profile 创建标准 ModsConfig.xml'
    $mods = @('brrainz.harmony','ludeon.rimworld','panel.fixture')
    $updated = (Http '/api/profile/mods' POST @{path=$profile;activeMods=$mods}).Json
    $opened = (Http '/api/profile/open' POST @{path=$profile}).Json
    Check (($opened.activeMods -join '|') -eq ($mods -join '|')) 'MOD 顺序经 HTTP 写入并重新读取一致'
    Check ($opened.modsConfigXml -match '<version>1.7</version>') '更新 MOD 清单保留已有版本等非清单节点'
    $modsBefore = [IO.File]::ReadAllText((Join-Path $profile 'Config/ModsConfig.xml'))
    $null = Http '/api/profile/mods' POST @{path=$profile;activeMods=@('duplicate.id','duplicate.id')} 400
    Check ([IO.File]::ReadAllText((Join-Path $profile 'Config/ModsConfig.xml')) -eq $modsBefore) '拒绝重复 MOD 后原配置保持完整'
    $scan = (Http '/api/mods/scan' POST @{rimWorldPath=$game;modSources=@();workshopPath=''}).Json
    Check (($scan | ConvertTo-Json -Depth 20) -match 'panel.fixture') 'MOD 扫描解析 About.xml'
    $null = Http '/api/profile/file' POST @{path=$profile;file='HeadlessProbePolicies.json';content='{}'}
    $null = Http '/api/profile/file' POST @{path=$profile;file='Prerequisites.json';content='{"version":1,"prerequisites":[]}'}
    $null = Http '/api/profile/file' POST @{path=$profile;file='ProbePolicies/Panel.xml';content='<ProbePolicy version="1" id="Panel" />'}
    Check ([IO.File]::Exists((Join-Path $profile 'HeadlessProbePolicies.json')) -and [IO.File]::Exists((Join-Path $profile 'ProbePolicies/Panel.xml'))) '三类 Profile 策略文件通过标准路径管理'
    $prerequisites = Run-Command @{kind='prerequisites';profilePath=$profile;rimWorldPath=$game}
    Check ($prerequisites.exitCode -eq 0 -and ($prerequisites.lines.text -join "`n") -match 'satisfied') '前置检查调用现有脚本并读取实际输出'
    $notProfile = Join-Path $OutputDirectory 'not-a-profile'
    Write-Fixture (Join-Path $notProfile 'Prerequisites.json') '保留原件'
    $null = Http '/api/profile/file' POST @{path=$notProfile;file='Prerequisites.json';content=$null} 400
    $null = Http '/api/profile/file' POST @{path=$notProfile;file='Prerequisites.json';content='{"version":1,"prerequisites":[]}'} 400
    Check ([IO.File]::ReadAllText((Join-Path $notProfile 'Prerequisites.json')) -eq '保留原件') '无效 Profile 在任何删除或写入之前被拒绝'
    $copy = Join-Path $OutputDirectory 'copied-profile'
    $null = Http '/api/profile/create' POST @{path=$copy;sourcePath=$profile}
    Check ([IO.File]::Exists((Join-Path $copy 'Config/ModsConfig.xml'))) '可从现有外部 Profile 新建副本'
    foreach ($bad in @((Join-Path $OutputDirectory '../escape'),(Join-Path $data 'runs/game-pool/slot-1/profile'),'\\server\share\profile',(Join-Path $OutputDirectory 'name:stream'),(Join-Path $OutputDirectory 'CON'),(Join-Path $repo 'src/forbidden-profile'))) {
        $null = Http '/api/profile/create' POST @{path=$bad} 400
    }
    $null = Http '/api/profile/file' POST @{path=$profile;file='../escape.xml';content='<x />'} 400
    $null = Http '/api/profile/file' POST @{path=$profile;file='storage.json';content='{}'} 400
    $null = Http '/api/profile/file' POST @{path=$profile;file='ProbePolicies/XXE.xml';content='<!DOCTYPE x [<!ENTITY ext SYSTEM "file:///C:/Windows/win.ini">]><x>&ext;</x>'} 400
    $link = Join-Path $OutputDirectory 'linked-profile'
    [void](New-Item -ItemType Junction -Path $link -Target $profile)
    try { $null = Http '/api/profile/open' POST @{path=$link} 400 }
    finally { [IO.Directory]::Delete($link) }
    Check $true '路径穿越、游戏池写入、UNC、ADS、设备名、源码路径、重解析点和 XML DTD 均被拦截'
    $preview = (Http '/api/command/preview' POST @{kind='single';profilePath=$profile;rimWorldPath=$game;case="Harness.SelfTest.Basic'; Write-Host injected";launchMode='Headless';environmentProfile='LeanLocal';modSources=@()}).Json
    Check ($preview.command -match 'run-tests.ps1' -and $preview.command -match 'ProfilePath' -and @($preview.arguments).Count -gt 1) '单轮命令预览包含等效 PowerShell 与安全参数数组'
    $save = Join-Path $OutputDirectory 'colony [测试].rws'
    Write-Fixture $save 'fixture'
    $savePreview = (Http '/api/command/preview' POST @{kind='profile-save';profilePath=$profile;rimWorldPath=$game;savePath=$save;deep=$true}).Json
    Check ($savePreview.command -match 'profile-save.ps1' -and $savePreview.command -match '-Deep' -and $savePreview.command -match 'colony') '存档入口通过同一参数桥预览深度采样命令'
    $warm = (Http '/api/command/preview' POST @{kind='warm';command='status';sessionName='panel-fixture';profilePath=$profile;modSources=@();trackedPaths=@()}).Json
    Check ($warm.command -match 'warm-session.ps1') '常驻会话命令可预览'
    foreach ($command in @('reset','stop')) {
        $body=@{kind='warm';command=$command;sessionName='panel-fixture'}
        if($command -eq 'reset') { $body.profilePath=$profile; $body.rimWorldPath=$game }
        $controlPreview=(Http '/api/command/preview' POST $body).Json
        Check ($controlPreview.command -match 'warm-session.ps1' -and $controlPreview.command -match $command -and $controlPreview.command -match 'panel-fixture') "Panel 原有 $command 预览接口保持兼容，不执行游戏"
    }
    foreach ($action in @('Sync','Reset')) {
        $poolPreview = (Http '/api/command/preview' POST @{kind='pool';action=$action;slotNumber=2;rimWorldPath=$game}).Json
        Check ($poolPreview.command -match $action -and $poolPreview.command -match 'game-pool.ps1') "游戏池 $action 生成固定维护命令但不执行"
    }
    $forceBody = @{kind='pool';action='Reset';slotNumber=2;rimWorldPath=$game;force=$true}
    $null = Http '/api/command/preview' POST $forceBody 400
    $forceBody.expectedRunId = '20261203-010000-a1b2c3'
    $forcePreview = (Http '/api/command/preview' POST $forceBody).Json
    Check ($forcePreview.arguments -contains '-Force' -and $forcePreview.arguments -contains '-ExpectedRunId' -and $forcePreview.arguments -contains $forceBody.expectedRunId) '面板强制复位必须将已确认 RunId 交给维护脚本'
    $warmStatus = (Http '/api/command/start' POST @{kind='warm';command='status';sessionName='panel-fixture'}).Json
    $warmCancel = (Http '/api/job/cancel' POST @{id=$warmStatus.jobId}).Json
    $warmFinished = Wait-Job $warmStatus.jobId
    Check (-not $warmCancel.accepted -and -not $warmFinished.canCancel) '取消常驻 status 查询不会升级为关闭游戏'
    $null = Http '/api/command/preview' POST @{kind='pool';action='ForceRelease';slotNumber=1;rimWorldPath=$game} 400
    $null = Http '/api/command/preview' POST @{kind='shell';command='whoami'} 400
    Check $true '未开放 ForceRelease 或任意 Shell 命令'
    $find = Run-Command @{kind='find-step';query='AssertTrue';limit=5}
    Check ($find.exitCode -eq 0 -and $find.processId -eq 0 -and ($find.lines.text -join "`n") -match 'AssertTrue') '进程内 find-step 保留异步作业及增量日志'
    $valid = '<TestPlan version="1" observeFramePerformance="false"><TestCase id="Panel.Valid"><Assert><AssertTrue value="true" /></Assert></TestCase></TestPlan>'
    $validation = Run-Command @{kind='validate';xml=$valid}
    Check ($validation.exitCode -eq 0 -and $validation.processId -eq 0) '进程内校验接受合法 XML TestPlan'
    $planFile = Join-Path $OutputDirectory 'valid-plan.xml'
    Write-Fixture $planFile $valid
    $fileValidation = Run-Command @{kind='validate';plan=$planFile}
    Check ($fileValidation.exitCode -eq 0) '文件路径与编辑器文本两种校验入口均可用'
    $invalid = Run-Command @{kind='validate';xml='<TestPlan version="1"><TestCase id="Panel.Bad"><Act><NoSuchStep /></Act></TestCase></TestPlan>'}
    Check ($invalid.exitCode -ne 0) '进程内校验拒绝不存在的 XML 步骤'
    Check (-not [IO.Directory]::Exists((Join-Path $data 'tasks/control-panel/validation'))) 'Panel 异步校验不创建临时计划目录'
    $poolStatus = Run-Command @{kind='pool';action='Status'}
    Check ($poolStatus.exitCode -eq 0 -and $poolStatus.processId -eq 0 -and ($poolStatus.lines.text -join "`n") -match 'Uninitialized') 'Panel 只读池状态不创建 PowerShell 子进程'
    $done = (Http '/api/job/cancel' POST @{id=$find.id}).Json
    Check ($null -ne $done) '完成作业的取消请求安全返回'
    $runs = (Http '/api/runs').Json
    Check (($runs | ConvertTo-Json -Depth 30) -match '20261203-010000-a1b2c3') '看板列出隔离运行摘要'
    Check (@($runs.errors).Count -eq 1) '损坏摘要被单独报告且不阻断有效记录列表'
    Check (@($runs.runs).Count -eq 3 -and $null -ne $runs.storage -and -not $runs.truncated) 'Panel 默认运行列表保留原返回形状和读取范围'
    $evidence = (Http '/api/run?id=20261203-010000-a1b2c3').Json
    Check ($evidence.savePerformance.measurement.phases[0].metrics.tps -eq 55 -and $evidence.savePerformance.measurement.phases[0].topAllocationTypes[0].type -eq 'System.String') '存档性能摘要保留数值和分配热点供面板渲染'
    Check ($null -ne $evidence.result -and $null -ne $evidence.testPlanResult -and $null -ne $evidence.launchStages) '看板读取三类标准运行证据'
    Check (($evidence.framePerformance | ConvertTo-Json -Depth 20) -match '8.5') '帧性能字段保留数值供前端对照'
    Check ($evidence.testPlanResult.cases[0].phases.assert[0].message -eq '保留面板原始详情' -and $null -ne $evidence.storage -and $null -ne $evidence.artifacts) 'Panel 保留原始步骤详情、storage 和 artifacts，不受 MCP 摘要精简影响'
    $modeFile = Join-Path $records 'runtime-mode.json'
    Write-Fixture $modeFile '{"schema":1,"executionMode":"Lightweight"}'
    $olderStandard = (Http '/api/run?id=20261203-010000-a1b2c3').Json
    Check ($olderStandard.directory -eq $evidence.directory -and $null -ne $olderStandard.result -and $olderStandard.storage.mode -eq 'LocalDirectory') '默认 Lightweight 时，仍从标准根目录读取旧标准运行'
    $lightweightId = '20261203-010004-a1b2c7'
    Write-Fixture (Join-Path $records "$lightweightId.json") (@{runId=$lightweightId;status='Completed';evidence="lightweight/runs/$lightweightId"} | ConvertTo-Json)
    $lightweightRun = Join-Path $data "lightweight/runs/$lightweightId"
    Write-Fixture (Join-Path $lightweightRun 'Result.json') '{"summary":{"pass":1}}'
    Write-Fixture $modeFile '{"schema":1,"executionMode":"Standard"}'
    $olderLightweight = (Http "/api/run?id=$lightweightId").Json
    Check ($olderLightweight.directory -eq [IO.Path]::GetFullPath($lightweightRun) -and $null -ne $olderLightweight.result -and $olderLightweight.storage.mode -eq 'Lightweight') '默认 Standard 时，仍从轻量根目录读取旧轻量运行'
    $null = Http '/api/run?id=..%2Fescape' GET $null 400
    $null = Http '/api/run?id=20261203-010002-a1b2c5' GET $null 400
    Check $true '恶意摘要 evidence 路径被拒绝'
    $bindingAfter = if ([IO.File]::Exists($binding)) { (Get-FileHash -LiteralPath $binding).Hash } else { '' }
    Check ($bindingAfter -eq $bindingBefore) '本机 storage.json 绑定内容保持不变'
    Check (-not [IO.Directory]::Exists((Join-Path $data 'runs/game-pool/slot-1'))) 'HTTP 验证未初始化槽位或启动真实游戏'
} catch {
    $failure = $_.Exception.ToString()
    throw
} finally {
    if ($null -ne $process) {
        if (-not $process.HasExited) { $process.Kill($true); [void]$process.WaitForExit(10000) }
        if ($stdoutTask) { [IO.File]::WriteAllText((Join-Path $OutputDirectory 'panel.stdout.log'),$firstLine + "`n" + $stdoutTask.GetAwaiter().GetResult()) }
        if ($stderrTask) { [IO.File]::WriteAllText((Join-Path $OutputDirectory 'panel.stderr.log'),$stderrTask.GetAwaiter().GetResult()) }
        $process.Dispose()
    }
    $client.Dispose()
    [ordered]@{startedAt=$startedAt.ToString('o');endedAt=[DateTimeOffset]::Now.ToString('o');passed=($failure -eq '');checks=$checks;failure=$failure;dataRoot=$data;game='未启动；仅合成文件';evidence='本目录中的合成配置、HTTP 验证日志'} |
        ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'summary.json') -Encoding utf8
}
Write-Host "PASS control-panel ($($checks.Count) checks): $OutputDirectory"
