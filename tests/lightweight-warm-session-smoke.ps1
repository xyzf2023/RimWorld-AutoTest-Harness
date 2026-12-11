# 轻量模式常驻会话（阶段 2）离线回归测试（临时目录隔离，不触碰本机配置，不启动游戏）。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repoRoot 'launcher\lib\HarnessStorage.ps1')
$tempRoot = Join-Path (Get-HarnessTaskRoot 'lightweight-warm-session-smoke' -ExecutionMode Standard) ([guid]::NewGuid().ToString('N'))
$dataRoot = Join-Path $tempRoot 'data'
$recordsRoot = Join-Path $tempRoot 'records'
$fakeSteam = Join-Path $tempRoot 'FakeRimWorld'
$fakeWorkshop = Join-Path $tempRoot 'FakeWorkshop'

$prevDataRoot = $env:RATH_DATA_ROOT
$prevRecordsRoot = $env:RATH_RECORDS_ROOT

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "断言失败：$Message" }
}

try {
    # 0. PowerShell 5.1 语法解析检查
    $tokens = $null; $errs = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot 'launcher\warm-session.ps1'), [ref]$tokens, [ref]$errs)
    Assert-True ($errs.Count -eq 0) ("warm-session.ps1 存在语法错误：" + ($errs | Out-String))

    [void][IO.Directory]::CreateDirectory($dataRoot)
    [void][IO.Directory]::CreateDirectory($recordsRoot)
    [void][IO.Directory]::CreateDirectory((Join-Path $fakeSteam 'Data\Core\About'))
    [IO.File]::WriteAllText((Join-Path $fakeSteam 'RimWorld.exe'), 'fake-exe')
    [IO.File]::WriteAllText((Join-Path $fakeSteam 'Version.txt'), '1.7.0-warm-smoke')
    [IO.File]::WriteAllText((Join-Path $fakeSteam 'Data\Core\About\About.xml'), '<ModMetaData><name>Core</name><packageId>ludeon.rimworld</packageId></ModMetaData>')

    $harmonyDir = Join-Path $fakeWorkshop '2009463077'
    [void][IO.Directory]::CreateDirectory((Join-Path $harmonyDir 'About'))
    [void][IO.Directory]::CreateDirectory((Join-Path $harmonyDir '1.7\Assemblies'))
    [IO.File]::WriteAllText((Join-Path $harmonyDir 'About\About.xml'), '<ModMetaData><name>Harmony</name><packageId>brrainz.harmony</packageId></ModMetaData>')
    [IO.File]::WriteAllText((Join-Path $harmonyDir '1.7\Assemblies\0Harmony.dll'), 'fake-harmony-dll')

    $env:RATH_DATA_ROOT = $dataRoot
    $env:RATH_RECORDS_ROOT = $recordsRoot

    $cfgScript = Join-Path $repoRoot 'launcher\configure-mode.ps1'
    $warmScript = Join-Path $repoRoot 'launcher\warm-session.ps1'
    $null = & $cfgScript -Mode Lightweight -RimWorldPath $fakeSteam -MaxRetainedRuns 2

    # 1. 无会话时 status 返回非 0、stop 返回 0，且无需标准存储绑定
    $statusOut = (& powershell -NoProfile -ExecutionPolicy Bypass -File $warmScript status 2>&1 | Out-String)
    Assert-True ($LASTEXITCODE -eq 1 -and $statusOut -like '*No session manifest*') "无会话时 status 应提示无清单：$statusOut"
    $stopOut = (& powershell -NoProfile -ExecutionPolicy Bypass -File $warmScript stop 2>&1 | Out-String)
    Assert-True ($LASTEXITCODE -eq 0 -and $stopOut -like '*Already stopped*') "无会话时 stop 应返回已停止：$stopOut"

    # 2. 模拟一个旧模式（Standard）清单，检查轻量模式下 status 正确识别 ExecutionModeChanged
    . (Join-Path $repoRoot 'launcher\lib\PoolLaunchInputs.ps1')
    $lwRuns = Get-HarnessModeRunsRoot -ExecutionMode 'Lightweight'
    $fakeRunDir = Join-Path $lwRuns '20261210-013000-aaaaaa'
    [void][IO.Directory]::CreateDirectory($fakeRunDir)
    $manifestPath = Join-Path $lwRuns 'WarmRuntimeSession.json'
    $fakeManifest = [ordered]@{
        version              = 6
        executionMode        = 'Standard'
        sessionId            = 'test-session-1'
        state                = 'READY'
        rimWorldPath         = $fakeSteam
        profile              = 'default'
        profilePath          = ''
        environmentProfile   = 'LeanLocal'
        pid                  = 999999
        processStartTimeUtc  = [DateTime]::UtcNow.ToString('o')
        launcherRunDirectory = $fakeRunDir
        launchMode           = 'NoWindow'
        offline              = $true
        workshopPath         = $fakeWorkshop
        resetCount           = 0
        trackedPaths         = @()
    }
    [IO.File]::WriteAllText($manifestPath, ($fakeManifest | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))

    $mismatchOut = (& powershell -NoProfile -ExecutionPolicy Bypass -File $warmScript status -WorkshopPath $fakeWorkshop 2>&1 | Out-String)
    Assert-True ($LASTEXITCODE -eq 1) "模式不匹配时 status 应返回 1：$mismatchOut"
    Assert-True ($mismatchOut -like '*reason=ExecutionModeChanged*') "模式不匹配时应报告 ExecutionModeChanged：$mismatchOut"
    Assert-True ($mismatchOut -like '*requestedExecutionMode=Lightweight*') "status 输出应包含 requestedExecutionMode=Lightweight：$mismatchOut"

    # 3. 模拟当前活着的常驻会话（用当前 powershell 进程充当存活 PID），验证滚动清理严格保护其 launcherRunDirectory
    $selfProc = [Diagnostics.Process]::GetCurrentProcess()
    $fakeManifest.executionMode = 'Lightweight'
    $fakeManifest.pid = $selfProc.Id
    $fakeManifest.processStartTimeUtc = $selfProc.StartTime.ToUniversalTime().ToString('o')
    [IO.File]::WriteAllText($manifestPath, ($fakeManifest | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    $activeId = [IO.Path]::GetFileName($fakeRunDir)
    Set-HarnessRunSummary $activeId @{status='Completed'; evidence="lightweight/runs/$activeId"} -New

    foreach ($id in @('20261210-013001-bbbbbb', '20261210-013002-cccccc', '20261210-013003-dddddd')) {
        [void][IO.Directory]::CreateDirectory((Join-Path $lwRuns $id))
        Set-HarnessRunSummary $id @{status='Completed'; evidence="lightweight/runs/$id"} -New
    }
    $lwStorage = Get-HarnessLightweightStorageConfiguration
    $removed = Invoke-LightweightRunCleanup -RunsRoot $lwRuns -MaxRetainedRuns 2 -ActivePath $lwStorage.ActivePath
    Assert-True ($removed -eq 2) "应清理 2 个旧目录，实际：$removed"
    Assert-True ([IO.Directory]::Exists($fakeRunDir)) '活跃常驻会话正在使用的 launcherRunDirectory 绝不能被滚动清理删掉！'

    Write-Output '[PASS] lightweight-warm-session-smoke passed all assertions.'
}
finally {
    $env:RATH_DATA_ROOT = $prevDataRoot
    $env:RATH_RECORDS_ROOT = $prevRecordsRoot
    if ([IO.Directory]::Exists($tempRoot)) {
        try {
            . (Join-Path $repoRoot 'launcher\lib\RuntimeMode.ps1')
            Remove-LightweightDirectorySafely -DirectoryPath $tempRoot
        } catch { }
    }
}
