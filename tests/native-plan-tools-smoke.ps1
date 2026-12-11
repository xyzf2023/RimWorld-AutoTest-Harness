#requires -Version 7
[CmdletBinding()]
param([string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
$binding = Get-HarnessStorageConfiguration
if (-not $binding -or [string]::IsNullOrWhiteSpace($binding.DataRoot) -or $binding.PSObject.Properties['Mode']) {
    throw '测试已暂停，请先绑定本机专用测试数据目录。'
}
$null = Get-HarnessRunsRoot
if (-not $OutputDirectory) { $OutputDirectory = Join-Path (Get-HarnessTaskRoot 'native-plan-tools-smoke') ([guid]::NewGuid().ToString('N')) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
Assert-HarnessDataOutputPath $OutputDirectory (Get-HarnessRunsRoot)
Assert-HarnessStoragePath $OutputDirectory
if (Test-Path -LiteralPath $OutputDirectory) { throw '夹具目录必须尚不存在。' }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$started = [DateTimeOffset]::Now
$checks = [Collections.Generic.List[string]]::new()
$failure = ''
$service = $null
$savedData = $env:RATH_DATA_ROOT
$savedRecords = $env:RATH_RECORDS_ROOT
function Check([bool]$Condition,[string]$Message) { if (-not $Condition) { throw $Message }; $checks.Add($Message) }
function Canonical($Value) {
    if ($Value -is [Collections.IDictionary]) {
        $ordered = [ordered]@{}
        foreach ($key in ($Value.Keys | Sort-Object -CaseSensitive)) { $ordered[$key] = Canonical $Value[$key] }
        return $ordered
    }
    if ($Value -is [array]) { return ,@($Value | ForEach-Object { Canonical $_ }) }
    return $Value
}
function Same([string]$Expected,[string]$Actual,[string]$Name) {
    $left = Canonical ($Expected | ConvertFrom-Json -AsHashtable -Depth 100)
    $right = Canonical ($Actual | ConvertFrom-Json -AsHashtable -Depth 100)
    Check (($left | ConvertTo-Json -Depth 100 -Compress) -ceq ($right | ConvertTo-Json -Depth 100 -Compress)) $Name
}
function Execute($Body) {
    $json = [System.Text.Json.JsonDocument]::Parse(($Body | ConvertTo-Json -Compress))
    try { $value = $service.ExecuteOfflineAsync($json.RootElement,[Threading.CancellationToken]::None).GetAwaiter().GetResult() }
    finally { $json.Dispose() }
    return [System.Text.Json.JsonSerializer]::Serialize[object]($value,[System.Text.Json.JsonSerializerOptions]::new()) | ConvertFrom-Json -AsHashtable -Depth 100
}
try {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $repo 'bin/automation/RimWorldAutoTestHarness.PlanTools.dll'))
    [void][Reflection.Assembly]::LoadFrom((Join-Path $repo 'bin/automation/RimWorldAutoTestHarness.Automation.dll'))
    $guard = [RimWorldAutoTestHarness.Automation.PathGuard]::new($repo)
    $service = [RimWorldAutoTestHarness.Automation.AutomationService]::new($repo,$guard)
    $controller = Join-Path $repo 'bin/controller/RimWorldAutoTestHarness.Controller.exe'
    foreach ($query in @('AssertTrue','气体','断言','missing-step','FindPawn,ReadProbe,AssertEquals,MissingStep')) {
        $native = [RimWorldAutoTestHarness.Controller.TestPlans.PlanTools]::FindStep($query,5)
        $cli = @(& $controller find-step $query --limit 5) -join "`n"
        Check ($LASTEXITCODE -eq $native.ExitCode) "find-step $query 退出码一致"
        Same $cli $native.Json "find-step $query 完整 JSON 一致"
    }
    foreach ($file in Get-ChildItem (Join-Path $repo 'examples/testplans') -Filter '*.xml' -File) {
        $native = [RimWorldAutoTestHarness.Controller.TestPlans.PlanTools]::Validate($file.FullName)
        $cli = @(& $controller test-plan-validate --file $file.FullName) -join "`n"
        Check ($LASTEXITCODE -eq $native.ExitCode) "计划 $($file.Name) 退出码一致"
        Same $cli $native.Json "计划 $($file.Name) 完整 JSON 一致"
    }
    $env:RATH_DATA_ROOT = Join-Path $OutputDirectory 'data'
    $env:RATH_RECORDS_ROOT = Join-Path $OutputDirectory 'records'
    [void][IO.Directory]::CreateDirectory($env:RATH_DATA_ROOT)
    $valid = '<TestPlan version="1" observeFramePerformance="false"><TestCase id="Fixture"><Assert><AssertTrue value="true" /></Assert></TestCase></TestPlan>'
    $plan = Join-Path $OutputDirectory 'plan.xml'
    [IO.File]::WriteAllText($plan,$valid)
    $fileResult = Execute @{kind='validate';plan=$plan}
    $inlineResult = Execute @{kind='validate';xml=$valid}
    Check ($fileResult.exitCode -eq 0 -and $inlineResult.exitCode -eq 0 -and $inlineResult.result.recommendedLaunchMode -eq 'Headless') 'Automation 文件与内联 XML 在进程内校验并保留 Headless 建议'
    $matrix = '<TestPlan version="1" observeFramePerformance="false"><TestCase id="Matrix"><Matrix><Row name="one" field="playable"/><Row name="two" field="visualReady"/></Matrix><Arrange><LoadScenario name="baseline" result="load"/></Arrange><Assert><AssertTrue value="$load.{{field}}"/></Assert></TestCase></TestPlan>'
    $matrixResult = Execute @{kind='validate';xml=$matrix}
    Check ($matrixResult.exitCode -eq 0 -and $matrixResult.result.testCaseCount -eq 2 -and
        $matrixResult.result.recommendedLaunchMode -eq 'NoWindow' -and $matrixResult.result.graphicsRequirement.Contains('$load.visualReady')) '后续矩阵行展开出的视觉就绪引用需要渲染'
    $missingMatrixId = Execute @{kind='validate';xml=$matrix.Replace(' id="Matrix"','')}
    Check ($missingMatrixId.exitCode -eq 2 -and @($missingMatrixId.result.errors | Where-Object {
        $_.message -eq 'TestCase id must be non-empty.' -and $_.line -eq 1
    }).Count -eq 1) '矩阵行不能替代必填的基础用例 ID，错误保留行号'
    Check (-not [IO.Directory]::Exists((Join-Path $env:RATH_DATA_ROOT 'tasks/control-panel/validation'))) '内联计划零临时目录与文件'
    foreach ($xml in @('<TestPlan>','<!DOCTYPE TestPlan [<!ENTITY x SYSTEM "file:///C:/Windows/win.ini">]><TestPlan>&x;</TestPlan>','<TestPlan version="1"><TestCase id="Bad"><Act><Pause /><StepTicks ticks="bad" /></Act></TestCase></TestPlan>')) {
        $invalid = Execute @{kind='validate';xml=$xml}
        Check ($invalid.exitCode -eq 2 -and $invalid.result.errorKind -eq 'TestPlanValidationError' -and $invalid.result.totalErrorCount -gt 0) '结构损坏、DTD 和多错误保留校验失败契约'
    }
    $deep = '<TestPlan version="1"><TestCase id="Deep"><Act>' + ('<Unknown>' * 256) + ('</Unknown>' * 256) + '</Act></TestCase></TestPlan>'
    $deepResult = Execute @{kind='validate';xml=$deep}
    Check ($deepResult.exitCode -eq 2 -and $deepResult.result.message.Contains('128')) '畸形深层 XML 返回结构化错误，不耗尽 Automation 宿主栈'
    [IO.File]::WriteAllText($plan,$deep)
    $deepCli = @(& $controller test-plan-validate --file $plan) -join "`n"
    $deepNative = [RimWorldAutoTestHarness.Controller.TestPlans.PlanTools]::Validate($plan)
    Same $deepCli $deepNative.Json '深度限制在 CLI 与进程内入口使用同一错误契约'
    [IO.File]::WriteAllText($plan,$valid)
    $find = Execute @{kind='find-step';query='AssertTrue';limit=5}
    Check ($find.exitCode -eq 0 -and $find.result.step.name -eq 'AssertTrue') 'Automation 进程内步骤检索结果正确'
    $jobs = [System.Text.Json.JsonSerializer]::Serialize[object]($service.ListJobs(),[System.Text.Json.JsonSerializerOptions]::new()) | ConvertFrom-Json -AsHashtable
    Check (@($jobs.jobs | Where-Object { $_.processId -ne 0 }).Count -eq 0) '全部原生作业不创建 Controller 或 PowerShell 子进程'
    foreach ($body in @(@{kind='find-step';query='--file'},@{kind='validate';xml=$valid;plan=$plan},@{kind='validate';xml=('中' * (2MB))},@{kind='validate';plan=(Join-Path $OutputDirectory '../escape.xml')})) {
        $rejected = $false
        try { $null = Execute $body } catch { $rejected = $true }
        Check $rejected '参数、UTF-8 大小上限与路径边界拒绝无效输入'
    }
    $link = Join-Path $OutputDirectory 'linked-input'
    [void](New-Item -ItemType Junction -Path $link -Target $OutputDirectory)
    $rejected=$false
    try { $null=Execute @{kind='validate';plan=(Join-Path $link 'plan.xml')} } catch { $rejected=$true }
    Check $rejected 'TestPlan 文件链接在 PathGuard 边界被拒绝'
    [IO.Directory]::Delete($link)
} catch { $failure=$_.Exception.ToString(); throw }
finally {
    if ($service) { $service.Dispose() }
    $env:RATH_DATA_ROOT=$savedData; $env:RATH_RECORDS_ROOT=$savedRecords
    @{startedAt=$started.ToString('o');endedAt=[DateTimeOffset]::Now.ToString('o');passed=($failure -eq '');failure=$failure;checks=$checks;game='未启动；合成夹具'} | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutputDirectory 'summary.json') -Encoding utf8
}
Write-Host "PASS native-plan-tools ($($checks.Count) checks): $OutputDirectory"
