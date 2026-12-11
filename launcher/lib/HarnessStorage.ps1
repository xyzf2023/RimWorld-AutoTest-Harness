# 绑定信息和简要记录留在仓库。读取绑定不需要挂载外接盘。
function Initialize-HarnessNative {
    if ('RathPool.NativeFiles' -as [type]) { return }
    $assembly = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\bin\nonactivatinglauncher\NonActivatingProcessLauncher.exe'))
    Assert-HarnessStoragePath $assembly
    if (-not [IO.File]::Exists($assembly)) { throw "[Storage] 缺少预编译 Windows 辅助程序集，请先运行 build.bat --no-pause：$assembly" }
    # 只加载托管类型，不执行 EXE 入口；兼容 Windows PowerShell 5.1 和 PowerShell 7。
    $null = [Reflection.Assembly]::LoadFrom($assembly)
    foreach ($type in @('RathPool.NativeFiles','RathPool.WindowsJob','RathPool.BootClock','RathPool.WindowsVolume','RimWorldAutoTestHarness.NonActivatingProcessLauncher.WindowsProcessLaunch')) {
        if (-not ($type -as [type])) { throw "[Storage] Windows 辅助程序集版本不完整，请重新构建：$type" }
    }
}

function Wait-HarnessJobDescendants {
    param($Job, [string]$JobName)

    $identity = "job=$JobName workerPid=$PID"
    if ($null -eq $Job) { throw "Cannot verify worker membership: missing Windows Job handle ($identity)." }

    $graceMilliseconds = 5000
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $worker = [Diagnostics.Process]::GetCurrentProcess()
    try {
        while ($true) {
            try {
                $workerInJob = $Job.ContainsProcess($worker)
                $activeProcesses = $Job.ActiveCount()
                if ($workerInJob -and $activeProcesses -eq 1) { return }
                $observation = "activeProcesses=$activeProcesses workerInJob=$workerInJob"
            } catch {
                $observation = "Job query failed: $($_.Exception.GetBaseException().Message)"
            }

            $remaining = $graceMilliseconds - $timer.ElapsedMilliseconds
            if ($remaining -le 0) {
                throw "Timed out after ${graceMilliseconds}ms waiting for the worker to be the only active process ($identity, $observation)."
            }
            Start-Sleep -Milliseconds ([Math]::Min(100L, $remaining))
        }
    } finally { $worker.Dispose() }
}

function Get-HarnessRecordsRoot([switch]$Binding) {
    if (-not $Binding -and $env:RATH_RECORDS_ROOT) {
        if (-not $env:RATH_DATA_ROOT) { throw '[Storage] RATH_RECORDS_ROOT 必须与 RATH_DATA_ROOT 一起使用。' }
        return Get-HarnessLocalDirectoryPath $env:RATH_RECORDS_ROOT
    }
    if (-not $Binding -and $env:RATH_DATA_ROOT) {
        return Get-HarnessLocalDirectoryPath ([IO.Path]::Combine((Get-HarnessLocalDirectoryPath $env:RATH_DATA_ROOT),'records'))
    }
    return [IO.Path]::GetFullPath([IO.Path]::Combine($PSScriptRoot,'..','..','runs','records'))
}

function Test-HarnessStorageConfigured {
    return [bool]($env:RATH_DATA_ROOT -or [IO.File]::Exists((Join-Path (Get-HarnessRecordsRoot) 'storage.json')))
}

# 环境变量选择专用本地目录，不绑定硬件卷；拒绝设备路径、网络盘和重解析点。
function Get-HarnessLocalDirectoryPath([string]$Path) {
    $normalized = $Path.Replace('/','\')
    if ($normalized -notmatch '^[a-z]:\\[^\\]' -or $normalized.Substring(3) -match '[:*?"<>|\x00-\x1f]') {
        throw '[Storage] 环境变量须指定本地盘符下的专用绝对目录。'
    }
    foreach ($segment in $normalized.Substring(3).TrimEnd('\').Split('\')) {
        if (-not $segment -or $segment -match '[. ]$' -or $segment -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)') {
            throw '[Storage] 环境变量目录包含无效路径段。'
        }
    }
    $full = [IO.Path]::GetFullPath($normalized).TrimEnd('\')
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($full))
    if ($drive.DriveType -eq [IO.DriveType]::Network) { throw '[Storage] 环境变量目录必须位于本地磁盘。' }
    Assert-HarnessStoragePath $full
    if ([IO.File]::Exists($full)) { throw "[Storage] 目标目录已被文件占用：$full" }
    return $full
}

function Assert-HarnessStoragePath([string]$Path) {
    $part = [IO.Path]::GetFullPath($Path)
    while ($part) {
        try { $attributes = [IO.File]::GetAttributes($part) }
        catch [IO.FileNotFoundException] { $attributes = 0 }
        catch [IO.DirectoryNotFoundException] { $attributes = 0 }
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "[Storage] 路径经过重解析点：$part" }
        $part = [IO.Path]::GetDirectoryName($part)
    }
}

function Get-HarnessDataPath([string]$Path) {
    if ($Path -notmatch '^[a-z]:\\[^\\]' -or $Path.Substring(3) -match '[:*?"<>|]' -or
        $Path -match '\\\.{1,2}(\\|$)') { throw '[Storage] 请指定盘符下的专用绝对目录。' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
    if (($full + '\').StartsWith($repo + '\',[StringComparison]::OrdinalIgnoreCase) -or
        ($repo + '\').StartsWith($full + '\',[StringComparison]::OrdinalIgnoreCase)) {
        throw '[Storage] 测试数据目录须独立于仓库。'
    }
    return $full
}

function Get-HarnessVolumeId([string]$DataRoot) {
    $drive = [IO.Path]::GetPathRoot($DataRoot)
    $letter = $drive.Substring(0,1)
    if (-not [IO.DriveInfo]::new($drive).IsReady) { throw "[Storage] 测试已暂停，请接入指定的 $letter 盘。" }
    Initialize-HarnessNative
    try { return [RathPool.WindowsVolume]::GetVolumeId($drive) }
    catch { throw "[Storage] 测试已暂停，无法核对 $letter 盘的卷身份。" }
}

function Get-HarnessStorageConfiguration([switch]$RequireBinding) {
    if (-not $RequireBinding -and $env:RATH_DATA_ROOT) {
        $root = Get-HarnessLocalDirectoryPath $env:RATH_DATA_ROOT
        $repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
        if ($root -eq $repo) { throw '[Storage] 数据根目录不能等于仓库根目录，以免复用已停用的旧游戏池。' }
        $records = Get-HarnessRecordsRoot
        return [pscustomobject]@{
            Mode='LocalDirectory'; DataRoot=$root; RunsRoot=[IO.Path]::Combine($root,'runs')
            RecordsRoot=$records; VolumeId=''; StoreId=('directory:' + $root.ToLowerInvariant())
        }
    }
    $file = Join-Path (Get-HarnessRecordsRoot -Binding:$RequireBinding) 'storage.json'
    Assert-HarnessStoragePath $file
    if (-not [IO.File]::Exists($file)) { throw '[Storage] 本机尚未绑定测试盘，请先运行 launcher/configure-storage.ps1。' }
    $config = [IO.File]::ReadAllText($file) | ConvertFrom-Json -ErrorAction Stop
    if ($config.schema -ne 1 -or $config.volumeId -notmatch '^[0-9a-f-]{36}$' -or $config.storeId -notmatch '^[0-9a-f]{32}$') {
        throw "[Storage] 本机测试盘记录无效：$file"
    }
    $root = Get-HarnessDataPath $config.dataRoot
    return [pscustomobject]@{ DataRoot=$root; RunsRoot=[IO.Path]::Combine($root,'runs'); VolumeId=$config.volumeId; StoreId=$config.storeId }
}

function Assert-HarnessStorageOnline($Configuration) {
    $root = $Configuration.DataRoot
    if ($Configuration.PSObject.Properties['Mode'] -and $Configuration.Mode -eq 'LocalDirectory') {
        $null = Get-HarnessLocalDirectoryPath $root
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($root))
        if (-not $drive.IsReady) { throw "[Storage] 测试已暂停，本地数据目录所在盘不可用：$root" }
        return
    }
    if ((Get-HarnessVolumeId $root) -ne $Configuration.VolumeId) { throw "[Storage] 测试已暂停，$root 所在卷与已绑定数据卷不符。" }
    $marker = [IO.Path]::Combine($root,'.harness-data-id')
    Assert-HarnessStoragePath $marker
    if (-not [IO.File]::Exists($marker) -or [IO.File]::ReadAllText($marker) -cne $Configuration.StoreId) {
        throw "[Storage] 测试已暂停，指定测试目录缺失或身份不符：$root"
    }
}

function Assert-HarnessStorageWritable([string]$Directory) {
    # 新任务目录可能尚未创建，先验证第一个实际承接创建操作的父目录。
    while (-not [IO.Directory]::Exists($Directory)) {
        if ([IO.File]::Exists($Directory)) { throw "[Storage] 测试已暂停，目标路径已被文件占用：$Directory" }
        $Directory = [IO.Path]::GetDirectoryName($Directory)
        if (-not $Directory) { throw '[Storage] 测试已暂停，找不到可用的目标目录。' }
    }
    $probe = [IO.Path]::Combine($Directory, ('.write-' + [guid]::NewGuid().ToString('N')))
    try {
        $stream = [IO.FileStream]::new($probe,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None,4096,[IO.FileOptions]::DeleteOnClose)
        try { $stream.WriteByte(0); $stream.Flush($true) } finally { $stream.Dispose() }
    } catch { throw "[Storage] 测试已暂停，无法写入 $Directory。$($_.Exception.Message)" }
}

function Get-HarnessRunsRoot([switch]$ReadOnly) {
    $config = Get-HarnessStorageConfiguration
    Assert-HarnessStorageOnline $config
    Assert-HarnessStoragePath $config.RunsRoot
    if (-not $ReadOnly) {
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($config.DataRoot))
        $policyPath = [IO.Path]::Combine($config.RunsRoot,'game-pool','resource-policy.json')
        Assert-HarnessStoragePath $policyPath
        $floor = 3GB
        $reserve = 1GB
        if ([IO.File]::Exists($policyPath)) {
            $policy = [IO.File]::ReadAllText($policyPath) | ConvertFrom-Json -ErrorAction Stop
            if ($policy.PSObject.Properties['DiskFloor']) { $floor = [long]$policy.DiskFloor }
            if ($policy.PSObject.Properties['DiskReserve']) { $reserve = [long]$policy.DiskReserve }
        }
        if ($floor -lt 1 -or $reserve -lt 1 -or $drive.AvailableFreeSpace -lt ($floor+$reserve)) {
            throw "[Storage] 测试已暂停，测试盘可用空间或预留配置不足：$($drive.Name)"
        }
        Assert-HarnessStorageWritable $config.RunsRoot
        Assert-HarnessStorageWritable (Get-HarnessRecordsRoot)
    }
    return $config.RunsRoot
}

function Get-HarnessTaskRoot([Parameter(Mandatory)][string]$Name,[ValidateSet('','Standard','Lightweight')][string]$ExecutionMode = '') {
    if ($Name -notmatch '^[\w-][\w.-]{0,95}$' -or $Name.EndsWith('.') -or $Name -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)') { throw '[Storage] 任务名必须是有效的单层目录名。' }
    $runtimeModeFile = Join-Path (Get-HarnessRecordsRoot) 'runtime-mode.json'
    $useLightweightTaskRoot = $false
    $mode = if ($ExecutionMode) { $ExecutionMode } else { $env:RATH_EXECUTION_MODE }
    if ($mode -eq 'Lightweight') {
        $useLightweightTaskRoot = $true
    } elseif ($mode -ne 'Standard' -and [IO.File]::Exists($runtimeModeFile)) {
        try {
            $modeCfg = [IO.File]::ReadAllText($runtimeModeFile, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json -ErrorAction Stop
            if ($modeCfg.PSObject.Properties['executionMode'] -and $modeCfg.executionMode -eq 'Lightweight') {
                $useLightweightTaskRoot = $true
            }
        } catch { }
    }
    if ($useLightweightTaskRoot) {
        if (-not (Get-Command Get-HarnessModeRunsRoot -CommandType Function -ErrorAction SilentlyContinue)) {
            . (Join-Path $PSScriptRoot 'RuntimeMode.ps1')
        }
        $root = [IO.Path]::GetDirectoryName((Get-HarnessModeRunsRoot -ExecutionMode 'Lightweight'))
    } else {
        $root = [IO.Path]::GetDirectoryName((Get-HarnessRunsRoot))
    }
    $path = [IO.Path]::Combine($root,'tasks',$Name)
    Assert-HarnessStoragePath $path
    Assert-HarnessStorageWritable $path
    return $path
}

# 专项脚本的自定义证据目录只能落在当前已验证的数据树中。
function Assert-HarnessDataOutputPath([string]$Path,[string]$RunsRoot) {
    $full = [IO.Path]::GetFullPath($Path)
    $tasks = [IO.Path]::Combine([IO.Path]::GetDirectoryName($RunsRoot),'tasks')
    if (-not ($full.StartsWith($RunsRoot + '\',[StringComparison]::OrdinalIgnoreCase) -or
              $full.StartsWith($tasks + '\',[StringComparison]::OrdinalIgnoreCase))) {
        throw "[Storage] 证据目录须位于测试盘的 runs 或 tasks 内：$full"
    }
    if (($full + '\').StartsWith([IO.Path]::Combine($RunsRoot,'game-pool') + '\',[StringComparison]::OrdinalIgnoreCase)) {
        throw '[Storage] 禁止将专项输出写入游戏池。'
    }
    Assert-HarnessStoragePath $full
}

function Get-HarnessBuildStagePath([Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{32}$')][string]$StageId,
        [ValidateSet('','Standard','Lightweight')][string]$ExecutionMode = '') {
    $path = [IO.Path]::Combine((Get-HarnessTaskRoot -Name 'build-staging' -ExecutionMode $ExecutionMode),$StageId)
    Assert-HarnessStoragePath $path
    return $path
}
