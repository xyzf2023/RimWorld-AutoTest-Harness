[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
Assert-HarnessDataOutputPath $OutputDirectory (Get-HarnessRunsRoot)
if (Test-Path -LiteralPath $OutputDirectory) { throw '存储测试需要新的空目录。' }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$originalData = $env:RATH_DATA_ROOT
$originalRecords = $env:RATH_RECORDS_ROOT
$script:checks = 0
function Check([bool]$Value, [string]$Message) {
    if (-not $Value) { throw $Message }
    $script:checks++
}
function Reject([scriptblock]$Action, [string]$Message) {
    try { & $Action | Out-Null } catch {
        if ($_.Exception.Message -notlike "*$Message*") { throw }
        $script:checks++
        return
    }
    throw "预期拒绝：$Message"
}
try {
    $env:RATH_DATA_ROOT = Join-Path $OutputDirectory 'local-data'
    $env:RATH_RECORDS_ROOT = $null
    $local = Get-HarnessStorageConfiguration
    Check ($local.Mode -eq 'LocalDirectory') '未选择本地目录模式。'
    Check ((Get-HarnessRecordsRoot) -eq (Join-Path $local.DataRoot 'records')) '默认记录目录不在数据目录中。'
    Check (Test-HarnessStorageConfigured) '环境变量未被识别为有效配置来源。'
    # 本地目录模式不能调用硬件卷查询，即使没有 storage.json 也能使用。
    & {
        function Get-HarnessVolumeId { throw '不应查询硬件卷' }
        Check ((Get-HarnessRunsRoot) -eq $local.RunsRoot) '本地运行目录不匹配。'
    }
    Check (-not (Test-Path (Join-Path $local.DataRoot '.harness-data-id'))) '本地模式意外创建目录绑定。'
    Check (-not (Test-Path (Join-Path (Get-HarnessRecordsRoot) 'storage.json'))) '本地模式意外写入卷绑定。'
    $env:RATH_RECORDS_ROOT = Join-Path $OutputDirectory 'separate-records'
    Check ((Get-HarnessRecordsRoot) -eq $env:RATH_RECORDS_ROOT) '未采用显式记录目录。'
    $null = Get-HarnessRunsRoot
    Check ((Get-HarnessTaskRoot 'example') -eq (Join-Path $local.DataRoot 'tasks/example')) '任务目录未跟随本地配置。'
    # 仅在新数据树中写合成租约，核对恢复记录不会依赖硬件卷标识。
    . (Join-Path $repo 'launcher/lib/PoolLease.ps1')
    $pool = Join-Path $local.RunsRoot 'game-pool'
    $lease = [pscustomobject]@{
        RunId='storage-fixture'; SlotNumber=1; WorkerPid=0; WorkerStartTicks='0'
        GamePid=0; GameStartTicks='0'; JobName=''; BuildId='fixture'; Fingerprint='fixture'
    }
    foreach ($recordsOverride in @($null,(Join-Path $OutputDirectory 'separate-records'))) {
        $env:RATH_RECORDS_ROOT = $recordsOverride
        Set-PoolLocalRecovery $pool $lease 'Ready'
        $recovery = Get-PoolLocalRecovery
        Assert-PoolLocalRecoveryBinding $pool $recovery
        Check ($recovery.RunId -eq $lease.RunId -and $recovery.VolumeId -eq '') '本地租约回读失败。'
    }
    $env:RATH_DATA_ROOT = Join-Path $OutputDirectory 'other-data'
    Reject { Assert-PoolLocalRecoveryBinding $pool $recovery } '需要原数据卷和原游戏池'
    $env:RATH_DATA_ROOT = $local.DataRoot
    Reject { & (Join-Path $repo 'launcher/configure-storage.ps1') -DataRoot $local.DataRoot } '环境变量模式无需绑定'
    # 运行实际 Controller 选择语句，截在执行外部程序之前；合成记录只落在本轮新目录。
    $controllerSource = Join-Path $repo 'launcher/controller.ps1'
    $parseErrors = $null
    $controllerAst = [Management.Automation.Language.Parser]::ParseFile($controllerSource,[ref]$null,[ref]$parseErrors)
    if ($parseErrors.Count) { throw $parseErrors[0] }
    $selectionStatements = @($controllerAst.EndBlock.Statements | Where-Object {
        $_.Extent.StartLineNumber -lt ($controllerAst.EndBlock.Statements | Where-Object { $_.Extent.Text.StartsWith('if (-not (Test-Path') } | Select-Object -First 1).Extent.StartLineNumber
    })
    $selectionAst = [Management.Automation.Language.Parser]::ParseInput(($selectionStatements.Extent.Text -join "`n"),$controllerSource,[ref]$null,[ref]$parseErrors)
    $selection = $selectionAst.GetScriptBlock()
    function Get-FixtureController([string]$RunDirectory) { . $selection; return $controllerExe }
    $runId = '20261202-120000-a1b2c3'
    $run = Join-Path $local.RunsRoot $runId
    $issued = Join-Path $local.RunsRoot "game-pool/issued/$runId.json"
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($issued))
    $repoController = Join-Path $repo 'bin/controller/RimWorldAutoTestHarness.Controller.exe'
    Check ((Get-FixtureController $run) -eq $repoController) '未签发目录没有沿用仓库工具。'
    [IO.File]::WriteAllText($issued,(@{Owner='RathGamePool/v1'; RunId=$runId} | ConvertTo-Json))
    $runController = Join-Path $run 'Tools/controller/RimWorldAutoTestHarness.Controller.exe'
    Check ((Get-FixtureController $run) -eq $runController) '未选择环境变量数据目录中的本轮工具。'
    Check ((Get-FixtureController ($run+'\')) -eq $runController) '目录尾分隔符改变了工具选择。'
    foreach ($invalidReceipt in @(@{Owner='unknown'; RunId=$runId},@{Owner='RathGamePool/v1'; RunId='wrong'})) {
        [IO.File]::WriteAllText($issued,($invalidReceipt | ConvertTo-Json))
        Reject { Get-FixtureController $run } 'Unrecognized pool receipt'
    }
    $env:RATH_DATA_ROOT = $null
    Reject { Get-HarnessRecordsRoot } '必须与 RATH_DATA_ROOT 一起使用'
    $env:RATH_RECORDS_ROOT = $null
    foreach ($invalid in @('relative', 'E:', 'E:\', '\\server\share\data', 'E:\data\..\escape', 'E:\data:stream', 'E:\CON', 'E:\data.')) {
        $env:RATH_DATA_ROOT = $invalid
        Reject { Get-HarnessStorageConfiguration } '[Storage]'
    }
    $env:RATH_DATA_ROOT = $repo
    Reject { Get-HarnessStorageConfiguration } '旧游戏池'
    $occupied = Join-Path $OutputDirectory 'occupied'
    [IO.File]::WriteAllText($occupied,'夹具')
    $env:RATH_DATA_ROOT = $occupied
    Reject { Get-HarnessStorageConfiguration } '被文件占用'
    $env:RATH_DATA_ROOT = $local.DataRoot
    $env:RATH_RECORDS_ROOT = $occupied
    Reject { Get-HarnessRunsRoot } '被文件占用'
    $env:RATH_RECORDS_ROOT = $null
    [void][IO.Directory]::CreateDirectory($local.DataRoot)
    $linked = Join-Path $OutputDirectory 'linked-data'
    [void](New-Item -ItemType Junction -Path $linked -Target $local.DataRoot)
    try {
        $env:RATH_DATA_ROOT = $linked
        Reject { Get-HarnessStorageConfiguration } '重解析点'
    } finally { [IO.Directory]::Delete($linked) }
    $env:RATH_DATA_ROOT = $local.DataRoot
    $env:RATH_DATA_ROOT = Join-Path $OutputDirectory 'linked-records-data'
    [void][IO.Directory]::CreateDirectory($env:RATH_DATA_ROOT)
    $recordsLink = Join-Path $env:RATH_DATA_ROOT 'records'
    $recordsTarget = Join-Path $OutputDirectory 'records-target'
    [void][IO.Directory]::CreateDirectory($recordsTarget)
    [void](New-Item -ItemType Junction -Path $recordsLink -Target $recordsTarget)
    try { Reject { Get-HarnessRunsRoot } '重解析点' }
    finally { [IO.Directory]::Delete($recordsLink) }
    $env:RATH_DATA_ROOT = $local.DataRoot
    $policyDirectory = Join-Path $local.RunsRoot 'game-pool'
    [void][IO.Directory]::CreateDirectory($policyDirectory)
    $policy = Join-Path $policyDirectory 'resource-policy.json'
    [IO.File]::WriteAllText($policy,'{"DiskFloor":9223372036854775806,"DiskReserve":1}')
    Reject { Get-HarnessRunsRoot } '可用空间或预留配置不足'
    Check ((Get-HarnessRunsRoot -ReadOnly) -eq $local.RunsRoot) '只读查询不应申请运行空间。'
    [IO.File]::WriteAllText($policy,'{"DiskFloor":1,"DiskReserve":1}')
    $null = Get-HarnessRunsRoot
    # 在隔离的假仓库验证原绑定分支，不读取或改写本机实际绑定文件。
    $fixtureRepo = Join-Path $OutputDirectory 'bound-repo'
    $fixtureLauncher = Join-Path $fixtureRepo 'launcher/lib'
    $fixtureRecords = Join-Path $fixtureRepo 'runs/records'
    foreach ($directory in @($fixtureLauncher,$fixtureRecords)) { [void][IO.Directory]::CreateDirectory($directory) }
    $helper = Join-Path $fixtureLauncher 'HarnessStorage.ps1'
    Copy-Item -LiteralPath (Join-Path $repo 'launcher/lib/HarnessStorage.ps1') -Destination $helper
    $volumeId = '11111111-1111-1111-1111-111111111111'
    $storeId = '22222222222222222222222222222222'
    $binding = Join-Path $fixtureRecords 'storage.json'
    [IO.File]::WriteAllText($binding,(@{schema=1; dataRoot=$local.DataRoot; volumeId=$volumeId; storeId=$storeId} | ConvertTo-Json))
    $marker = Join-Path $local.DataRoot '.harness-data-id'
    [IO.File]::WriteAllText($marker,$storeId)
    $before = (Get-FileHash $binding).Hash
    $env:RATH_DATA_ROOT = $null
    & {
        . $helper
        function Get-HarnessVolumeId { return $volumeId }
        $bound = Get-HarnessStorageConfiguration
        Check ((Get-HarnessRecordsRoot) -eq $fixtureRecords) '未保留仓库默认记录路径。'
        Check ($bound.VolumeId -eq $volumeId -and $bound.StoreId -eq $storeId) '绑定字段发生变化。'
        Check ((Get-HarnessRunsRoot) -eq $local.RunsRoot) '绑定模式正常路径失败。'
        function Get-HarnessVolumeId { return '33333333-3333-3333-3333-333333333333' }
        Reject { Get-HarnessRunsRoot -ReadOnly } '已绑定数据卷不符'
        function Get-HarnessVolumeId { throw '[Storage] 测试已暂停，测试盘离线或卷身份不匹配。' }
        Reject { Get-HarnessRunsRoot -ReadOnly } '测试盘离线或卷身份不匹配'
        function Get-HarnessVolumeId { return $volumeId }
        [IO.File]::WriteAllText($marker,'错误标识')
        Reject { Get-HarnessRunsRoot -ReadOnly } '身份不符'
        [IO.File]::WriteAllText($marker,$storeId)
        Check ((Get-HarnessRunsRoot) -eq $local.RunsRoot) '原盘恢复后未能继续。'
        [IO.File]::WriteAllText($policy,'{"DiskFloor":0,"DiskReserve":1}')
        Reject { Get-HarnessRunsRoot } '预留配置不足'
        Check ((Get-FileHash $binding).Hash -eq $before) '读取或拒绝路径改写了绑定。'
    }
    Write-Host "PASS storage-path ($script:checks checks): $OutputDirectory"
} finally {
    $env:RATH_DATA_ROOT = $originalData
    $env:RATH_RECORDS_ROOT = $originalRecords
}
