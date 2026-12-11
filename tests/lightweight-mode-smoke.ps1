# 轻量直连模式阶段 1 离线回归测试（使用临时目录隔离，不触碰本机配置与游戏进程）。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repoRoot 'launcher\lib\HarnessStorage.ps1')
$tempRoot = Join-Path (Get-HarnessTaskRoot 'lightweight-mode-smoke' -ExecutionMode Standard) ([guid]::NewGuid().ToString('N'))
$dataRoot = Join-Path $tempRoot 'data'
$recordsRoot = Join-Path $tempRoot 'records'
$fakeSteam = Join-Path $tempRoot 'FakeRimWorld'
$fakeWorkshop = Join-Path $tempRoot 'FakeWorkshop'
$fakeTaskMod = Join-Path $tempRoot 'FakeTaskMod'
$fakeProfile = Join-Path $tempRoot 'FakeProfile'

$prevDataRoot = $env:RATH_DATA_ROOT
$prevRecordsRoot = $env:RATH_RECORDS_ROOT

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "断言失败：$Message" }
}

try {
    [void][IO.Directory]::CreateDirectory($dataRoot)
    [void][IO.Directory]::CreateDirectory($recordsRoot)
    [void][IO.Directory]::CreateDirectory((Join-Path $fakeSteam 'Data\Core\About'))
    [IO.File]::WriteAllText((Join-Path $fakeSteam 'RimWorld.exe'), 'fake-exe')
    [IO.File]::WriteAllText((Join-Path $fakeSteam 'Version.txt'), '1.7.0-smoke')
    [IO.File]::WriteAllText((Join-Path $fakeSteam 'Data\Core\About\About.xml'), '<ModMetaData><name>Core</name><packageId>ludeon.rimworld</packageId></ModMetaData>')

    # 伪造工坊 Harmony MOD
    $harmonyDir = Join-Path $fakeWorkshop '2009463077'
    [void][IO.Directory]::CreateDirectory((Join-Path $harmonyDir 'About'))
    [void][IO.Directory]::CreateDirectory((Join-Path $harmonyDir '1.7\Assemblies'))
    [IO.File]::WriteAllText((Join-Path $harmonyDir 'About\About.xml'), '<ModMetaData><name>Harmony</name><packageId>brrainz.harmony</packageId></ModMetaData>')
    [IO.File]::WriteAllText((Join-Path $harmonyDir '1.7\Assemblies\0Harmony.dll'), 'fake-harmony-dll')

    # 伪造待测业务 MOD
    [void][IO.Directory]::CreateDirectory((Join-Path $fakeTaskMod 'About'))
    [IO.File]::WriteAllText((Join-Path $fakeTaskMod 'About\About.xml'), '<ModMetaData><name>DemoMod</name><packageId>demo.mod</packageId></ModMetaData>')
    $preciousFile = Join-Path $fakeTaskMod 'DO_NOT_DELETE.txt'
    [IO.File]::WriteAllText($preciousFile, 'must-survive-junction-cleanup')

    # 伪造 Profile ModsConfig.xml
    [void][IO.Directory]::CreateDirectory((Join-Path $fakeProfile 'Config'))
    [IO.File]::WriteAllText((Join-Path $fakeProfile 'Config\ModsConfig.xml'), @'
<?xml version="1.0" encoding="utf-8"?>
<ModsConfigData>
  <activeMods>
    <li>brrainz.harmony</li>
    <li>ludeon.rimworld</li>
    <li>demo.mod</li>
    <li>xyzf.rimworldautotestharness</li>
  </activeMods>
</ModsConfigData>
'@)

    $env:RATH_DATA_ROOT = $dataRoot
    $env:RATH_RECORDS_ROOT = $recordsRoot

    . (Join-Path $repoRoot 'launcher\lib\PoolLaunchInputs.ps1')
    . (Join-Path $repoRoot 'launcher\lib\LauncherOfflineWorkshop.ps1')

    # 1. 未配置时默认必须为 Standard（向后兼容）
    Assert-True ((Resolve-HarnessExecutionMode) -eq 'Standard') '未配置时应默认返回 Standard'
    Assert-True ((Resolve-HarnessExecutionMode -RequestedMode 'Lightweight') -eq 'Lightweight') '显式参数应能临时覆盖为 Lightweight'
    $stageId = '0123456789abcdef0123456789abcdef'
    $lightweightStage = Join-Path $dataRoot "lightweight\tasks\build-staging\$stageId"
    Assert-True ((Get-HarnessBuildStagePath $stageId -ExecutionMode Lightweight) -eq $lightweightStage) '显式 Lightweight 应在默认 Standard 时使用轻量构建目录'

    # 2. 通过 configure-mode.ps1 切换到 Lightweight 并记住路径
    $cfgScript = Join-Path $repoRoot 'launcher\configure-mode.ps1'
    $standardLease = Join-Path (Get-HarnessRunsRoot) 'game-pool\slot-1\lease.json'
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($standardLease))
    [IO.File]::WriteAllText($standardLease, '{"Status":"Active","RunId":"20261210-010000-aaaaaa"}')
    $standardSwitchBlocked = $false
    try {
        $null = & $cfgScript -Mode Lightweight
    } catch {
        $standardSwitchBlocked = ($_.Exception.Message -like '*标准模式槽位 slot-1*Active*')
    } finally {
        [IO.File]::Delete($standardLease)
    }
    Assert-True $standardSwitchBlocked '没有常驻清单时，标准单轮持有的槽位也应阻止切换模式'
    $setOut = (& $cfgScript -Mode Lightweight -RimWorldPath $fakeSteam -MaxRetainedRuns 2 | ConvertFrom-Json)
    Assert-True ($setOut.ExecutionMode -eq 'Lightweight') '配置脚本应切换为 Lightweight'
    Assert-True ($setOut.RimWorldPath -eq $fakeSteam) '配置脚本应记住 RimWorldPath'
    Assert-True ($setOut.MaxRetainedRuns -eq 2) '配置脚本应保存 MaxRetainedRuns'
    Assert-True ((Resolve-HarnessExecutionMode) -eq 'Lightweight') '读取本机配置应返回 Lightweight'
    Assert-True ((Resolve-HarnessRimWorldPath) -eq $fakeSteam) '未传路径时应自动回填已记住的 RimWorldPath'
    Assert-True ((Get-HarnessBuildStagePath $stageId -ExecutionMode Standard) -eq (Join-Path $dataRoot "tasks\build-staging\$stageId")) '显式 Standard 应在默认 Lightweight 时使用标准构建目录'

    # 3. 轻量运行目录与 256 MiB 空间检查
    $lwRuns = Get-HarnessModeRunsRoot -ExecutionMode 'Lightweight'
    Assert-True ([IO.Directory]::Exists($lwRuns)) '轻量运行根目录应自动创建'

    # 4. 单进程轻量互斥锁 + 活跃期禁止切换模式（防误杀）
    $lwStorage = Get-HarnessLightweightStorageConfiguration
    $lease = Enter-LightweightLease -Storage $lwStorage -RunId '20261210-010000-aaaaaa' -SteamGamePath $fakeSteam -TimeoutSeconds 5
    try {
        Assert-True ([IO.File]::Exists($lwStorage.ActivePath)) '持锁期间应存在 lightweight-active.json'

        $lockBlocked = $false
        try {
            $null = Enter-LightweightLease -Storage $lwStorage -RunId '20261210-010001-bbbbbb' -SteamGamePath $fakeSteam -TimeoutSeconds 0
        } catch {
            $lockBlocked = ($_.Exception.Message -like '*互斥锁超时*')
        }
        Assert-True $lockBlocked '同一时间第二个轻量请求必须被互斥锁拦截'

        $switchBlocked = $false
        try {
            $null = & $cfgScript -Mode Standard
        } catch {
            $switchBlocked = ($_.Exception.Message -like '*请先停止*')
        }
        Assert-True $switchBlocked '轻量任务活跃时必须拒绝切换模式'
    } finally {
        Complete-LightweightLease -Lease $lease
    }
    Assert-True (-not [IO.File]::Exists($lwStorage.ActivePath)) '释放轻量锁后应清理 lightweight-active.json'

    # 5. 全联接 MOD 挂载 + 独立 Profile 准备
    $runDir = Join-Path $lwRuns '20261210-010002-cccccc'
    [void][IO.Directory]::CreateDirectory($runDir)
    $profileDir = Initialize-LightweightRunProfile -ProfileRoot $fakeProfile -RunDirectory $runDir
    Assert-True ([IO.File]::Exists((Join-Path $profileDir 'Config\ModsConfig.xml'))) '轻量 Profile 应复制 ModsConfig.xml'

    $harnessMod = Join-Path $repoRoot 'mod\RimWorldAutoTestHarness'
    $plan = Get-HarnessOfflineWorkshopPlan -RimWorldPath $fakeSteam -ModsConfigPath (Join-Path $fakeProfile 'Config\ModsConfig.xml') -WorkshopPath $fakeWorkshop -HarnessModPath $harnessMod -ModSource @($fakeTaskMod)
    $offline = Initialize-LightweightOfflineMods -Plan $plan -RunDirectory $runDir
    Assert-True $offline.Linked '轻量 MOD 计划应标记 Linked=true'
    Assert-True ([IO.File]::Exists($offline.HarmonyPath)) 'Harmony 应通过目录联接可读'
    foreach ($entry in Get-ChildItem -LiteralPath $offline.ModsPath -Force) {
        Assert-True ($entry.LinkType -eq 'Junction') "OfflineMods 中 $($entry.Name) 应为目录联接"
    }
    $modsEvidence = Get-Content -Raw -LiteralPath (Join-Path $runDir 'PoolMods.json') | ConvertFrom-Json
    Assert-True (@($modsEvidence | Where-Object { $_.linked -eq $true }).Count -eq 3) 'PoolMods.json 应记录 3 个联接 MOD'

    # 6. 滚动清理 + 联接目标文件防误删保护
    foreach ($oldId in @('20261210-000001-111111', '20261210-000002-222222', '20261210-000003-333333')) {
        Set-HarnessRunSummary $oldId @{status='Completed'; evidence="lightweight/runs/$oldId"} -New
        $oldDir = Join-Path $lwRuns $oldId
        $oldMods = Join-Path $oldDir 'OfflineMods'
        [void][IO.Directory]::CreateDirectory($oldMods)
        [void](New-Item -Path $oldMods -Name 'RATH_Task_FakeTaskMod' -Target $fakeTaskMod -ItemType Junction)
        [IO.File]::WriteAllText((Join-Path $oldDir 'Player.log'), 'old-log')
    }
    $removed = Invoke-LightweightRunCleanup -RunsRoot $lwRuns -MaxRetainedRuns 2 -ActivePath $lwStorage.ActivePath -PreserveRunId '20261210-000001-111111'
    Assert-True ($removed -eq 2) "应清理 2 个最老的非保护运行目录，实际清理：$removed"
    Assert-True ([IO.Directory]::Exists((Join-Path $lwRuns '20261210-000001-111111'))) '受保护的运行目录不应被清理'
    Assert-True ([IO.Directory]::Exists($runDir)) '最新的运行目录不应被清理'
    Assert-True ([IO.File]::Exists($preciousFile)) '清理包含目录联接的旧运行目录时，绝对不能删除联接目标里的真实 MOD 文件！'

    $queuedId = '20261210-010003-dddddd'
    $finishingId = '20261210-010004-eeeeee'
    $queued = Join-Path $lwRuns $queuedId
    $finishing = Join-Path $lwRuns $finishingId
    [void][IO.Directory]::CreateDirectory($queued)
    [void][IO.Directory]::CreateDirectory($finishing)
    Set-HarnessRunSummary $queuedId @{status='Preparing'; evidence="lightweight/runs/$queuedId"} -New
    Set-HarnessRunSummary $finishingId @{status='Completed'; evidence="lightweight/runs/$finishingId"} -New
    $pin = Open-LightweightRunPin $finishing
    try {
        $null = Invoke-LightweightRunCleanup -RunsRoot $lwRuns -MaxRetainedRuns 1 -ActivePath $lwStorage.ActivePath
        Assert-True ([IO.Directory]::Exists($queued)) '清理应保留等待租约的运行目录'
        Assert-True ([IO.Directory]::Exists($finishing)) '清理应等待已结束轮次的请求进程和工作进程释放目录'
    } finally { $pin.Dispose() }
    $null = Invoke-LightweightRunCleanup -RunsRoot $lwRuns -MaxRetainedRuns 1 -ActivePath $lwStorage.ActivePath
    Assert-True (-not [IO.Directory]::Exists($finishing)) '释放目录后，应按保留配额回收已结束轮次'

    # 7. 释放后可顺利切回 Standard
    $back = (& $cfgScript -Mode Standard | ConvertFrom-Json)
    Assert-True ($back.ExecutionMode -eq 'Standard') '空闲时应允许切回 Standard 模式'

    Write-Output '[PASS] lightweight-mode-smoke passed all assertions.'
}
finally {
    $env:RATH_DATA_ROOT = $prevDataRoot
    $env:RATH_RECORDS_ROOT = $prevRecordsRoot
    if ([IO.Directory]::Exists($tempRoot)) {
        try {
            . (Join-Path $repoRoot 'launcher\lib\RuntimeMode.ps1')
            Remove-LightweightDirectorySafely -DirectoryPath $tempRoot
        } catch {
            # 忽略临时清理失败
        }
    }
}
