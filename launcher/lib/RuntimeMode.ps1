# 本机运行模式配置与轻量直连辅助模块（标准槽位池 Standard / 轻量直连 Lightweight）。
# 所有持久化配置均写入本机 records 目录，不污染仓库跟踪文件，也不向 Steam 主目录写入任何文件。

function Get-HarnessRuntimeModePath {
    return Join-Path (Get-HarnessRecordsRoot) 'runtime-mode.json'
}

function Get-HarnessDefaultLightweightDataRoot {
    if ($env:RATH_DATA_ROOT) {
        $base = Get-HarnessLocalDirectoryPath $env:RATH_DATA_ROOT
        return [IO.Path]::Combine($base, 'lightweight')
    }
    $repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
    return [IO.Path]::Combine($repo, 'runs', 'lightweight')
}

function Get-HarnessRuntimeModeConfiguration {
    $path = Get-HarnessRuntimeModePath
    Assert-HarnessStoragePath $path
    if (-not [IO.File]::Exists($path)) {
        return [pscustomobject]@{
            Schema              = 1
            ExecutionMode       = 'Standard'
            RimWorldPath        = ''
            LightweightDataRoot = ''
            MaxRetainedRuns     = 10
            UpdatedAtUtc        = ''
            IsConfigured        = $false
            ConfigPath          = $path
        }
    }

    $raw = [IO.File]::ReadAllText($path, [Text.UTF8Encoding]::new($false))
    $config = $raw | ConvertFrom-Json -ErrorAction Stop
    if ($null -eq $config -or $config.schema -ne 1) {
        throw "[RuntimeMode] 本机运行模式配置无效：$path"
    }
    $mode = [string]$config.executionMode
    if ($mode -notin @('Standard', 'Lightweight')) {
        throw "[RuntimeMode] 不支持的运行模式 '$mode'：$path"
    }
    $rimWorldPath = ''
    if ($config.PSObject.Properties['rimWorldPath'] -and $null -ne $config.rimWorldPath) {
        $rimWorldPath = [string]$config.rimWorldPath
    }
    $lightweightRoot = ''
    if ($config.PSObject.Properties['lightweightDataRoot'] -and $null -ne $config.lightweightDataRoot) {
        $lightweightRoot = [string]$config.lightweightDataRoot
    }
    $maxRetained = 10
    if ($config.PSObject.Properties['maxRetainedRuns'] -and $null -ne $config.maxRetainedRuns) {
        $maxRetained = [int]$config.maxRetainedRuns
        if ($maxRetained -lt 1) { $maxRetained = 1 }
    }
    $updatedAt = ''
    if ($config.PSObject.Properties['updatedAtUtc'] -and $null -ne $config.updatedAtUtc) {
        $updatedAt = [string]$config.updatedAtUtc
    }

    return [pscustomobject]@{
        Schema              = 1
        ExecutionMode       = $mode
        RimWorldPath        = $rimWorldPath
        LightweightDataRoot = $lightweightRoot
        MaxRetainedRuns     = $maxRetained
        UpdatedAtUtc        = $updatedAt
        IsConfigured        = $true
        ConfigPath          = $path
    }
}

function Resolve-HarnessExecutionMode {
    param([string]$RequestedMode = '')

    if (-not [string]::IsNullOrWhiteSpace($RequestedMode)) {
        if ($RequestedMode -notin @('Standard', 'Lightweight')) {
            throw "[RuntimeMode] 不支持的 -ExecutionMode 值 '$RequestedMode'，可选值为 Standard 或 Lightweight。"
        }
        return $RequestedMode
    }
    return (Get-HarnessRuntimeModeConfiguration).ExecutionMode
}

function Resolve-HarnessRimWorldPath {
    param([string]$RequestedPath = '')

    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        return $RequestedPath
    }
    $config = Get-HarnessRuntimeModeConfiguration
    if (-not [string]::IsNullOrWhiteSpace($config.RimWorldPath)) {
        return $config.RimWorldPath
    }
    return ''
}

function Get-HarnessLightweightStorageConfiguration {
    $config = Get-HarnessRuntimeModeConfiguration
    $dataRoot = if (-not [string]::IsNullOrWhiteSpace($config.LightweightDataRoot)) {
        Get-HarnessLocalDirectoryPath $config.LightweightDataRoot
    } else {
        Get-HarnessDefaultLightweightDataRoot
    }
    Assert-HarnessStoragePath $dataRoot
    if ([IO.File]::Exists($dataRoot)) {
        throw "[Lightweight] 轻量数据目录被文件占用：$dataRoot"
    }
    $runsRoot = [IO.Path]::Combine($dataRoot, 'runs')
    return [pscustomobject]@{
        Mode            = 'Lightweight'
        DataRoot        = $dataRoot
        RunsRoot        = $runsRoot
        RecordsRoot     = (Get-HarnessRecordsRoot)
        LockPath        = [IO.Path]::Combine($dataRoot, 'lightweight.lock')
        ActivePath      = [IO.Path]::Combine($dataRoot, 'lightweight-active.json')
        MaxRetainedRuns = $config.MaxRetainedRuns
        VolumeId        = ''
        StoreId         = 'lightweight:' + $dataRoot.ToLowerInvariant()
    }
}

function Assert-HarnessModeStorageOnline {
    param($Configuration)

    if ($null -ne $Configuration -and $Configuration.PSObject.Properties['Mode'] -and $Configuration.Mode -eq 'Lightweight') {
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Configuration.DataRoot))
        if (-not $drive.IsReady) {
            throw "[Lightweight] 轻量数据目录所在磁盘不可用：$($Configuration.DataRoot)"
        }
        return
    }
    Assert-HarnessStorageOnline $Configuration
}

function Get-HarnessModeStorageConfiguration {
    param([string]$ExecutionMode = '')

    $mode = Resolve-HarnessExecutionMode -RequestedMode $ExecutionMode
    if ($mode -eq 'Lightweight') {
        return Get-HarnessLightweightStorageConfiguration
    }
    return Get-HarnessStorageConfiguration
}

function Get-HarnessModeRunsRoot {
    param(
        [string]$ExecutionMode = '',
        [switch]$ReadOnly
    )

    $mode = Resolve-HarnessExecutionMode -RequestedMode $ExecutionMode
    if ($mode -ne 'Lightweight') {
        return Get-HarnessRunsRoot -ReadOnly:$ReadOnly
    }

    $storage = Get-HarnessLightweightStorageConfiguration
    Assert-HarnessModeStorageOnline $storage
    Assert-HarnessStoragePath $storage.RunsRoot
    if (-not $ReadOnly) {
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($storage.DataRoot))
        # 轻量模式不复制游戏本体和 MOD，仅要求至少 256 MiB 剩余空间用于日志、配置与结果。
        if ($drive.AvailableFreeSpace -lt 256MB) {
            throw "[Lightweight] 所在磁盘可用空间不足（至少需要 256 MiB）：$($drive.Name)"
        }
        [void][IO.Directory]::CreateDirectory($storage.RunsRoot)
        Assert-HarnessStorageWritable $storage.RunsRoot
        Assert-HarnessStorageWritable $storage.RecordsRoot
    }
    return $storage.RunsRoot
}

function Get-LightweightGameInfo {
    param([Parameter(Mandatory)][string]$SteamGamePath)

    if ([string]::IsNullOrWhiteSpace($SteamGamePath)) {
        throw '[Lightweight] 未指定 RimWorld 安装目录。请通过 -RimWorldPath、RIMWORLD_DIR 或 configure-mode.ps1 配置。'
    }
    $full = [IO.Path]::GetFullPath($SteamGamePath).TrimEnd('\')
    if (-not [IO.Directory]::Exists($full)) {
        throw "[Lightweight] RimWorld 安装目录不存在：$full"
    }
    $exe = Join-Path $full 'RimWorld.exe'
    if (-not [IO.File]::Exists($exe)) {
        throw "[Lightweight] 未在指定目录找到 RimWorld.exe：$exe"
    }
    $versionFile = Join-Path $full 'Version.txt'
    if (-not [IO.File]::Exists($versionFile)) {
        throw "[Lightweight] 未在指定目录找到 Version.txt：$versionFile"
    }
    $coreData = Join-Path $full 'Data\Core'
    if (-not [IO.Directory]::Exists($coreData)) {
        throw "[Lightweight] 未在指定目录找到 Data\Core：$coreData"
    }

    # 只读探测主程序可读性，防止 Steam 正在更新或文件损坏时误启动。
    try {
        $probe = [IO.File]::Open($exe, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
        $probe.Dispose()
    } catch {
        throw "[Lightweight] RimWorld.exe 当前无法读取（可能正在更新）：$exe。$($_.Exception.Message)"
    }

    $version = [IO.File]::ReadAllText($versionFile, [Text.Encoding]::UTF8).Trim()
    return [pscustomobject]@{
        SteamGamePath = $full
        Executable    = $exe
        Version       = $version
    }
}

function Initialize-LightweightRunProfile {
    param(
        [Parameter(Mandatory)][string]$ProfileRoot,
        [Parameter(Mandatory)][string]$RunDirectory
    )

    $configSource = Join-Path $ProfileRoot 'Config'
    $profilePath = Join-Path $RunDirectory 'Profile'
    $configTarget = Join-Path $profilePath 'Config'
    Assert-PoolInputDirectory $RunDirectory
    Assert-PoolInputDirectory $configSource
    [void][IO.Directory]::CreateDirectory($configTarget)
    [void][IO.Directory]::CreateDirectory((Join-Path $profilePath 'Saves'))
    foreach ($file in @(Get-PoolInputFiles $configSource)) {
        $relative = $file.FullName.Substring($configSource.Length).TrimStart('\')
        $dest = Join-Path $configTarget $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        [IO.File]::Copy($file.FullName, $dest, $true)
    }
    return $profilePath
}

function Initialize-LightweightOfflineMods {
    param(
        [Parameter(Mandatory)]$Plan,
        [Parameter(Mandatory)][string]$RunDirectory,
        [string]$HarnessOverridePath = ''
    )

    $modsDir = Join-Path $RunDirectory 'OfflineMods'
    Assert-PoolInputDirectory $RunDirectory
    [void](New-Item -ItemType Directory -Path $modsDir -ErrorAction Stop)

    $evidence = New-Object System.Collections.ArrayList
    foreach ($package in $Plan.Packages) {
        if (-not $package.LinkName) { continue }
        $targetPath = $package.Path
        $isLinked = $true
        if ($package.PackageId -eq 'xyzf.rimworldautotestharness' -and -not [string]::IsNullOrWhiteSpace($HarnessOverridePath)) {
            $targetPath = $HarnessOverridePath
        }
        $targetPath = [IO.Path]::GetFullPath($targetPath)
        if (-not [IO.Directory]::Exists($targetPath)) {
            throw "[Lightweight] MOD 目录不存在：$targetPath"
        }
        $linkPath = Join-Path $modsDir $package.LinkName
        [void](New-Item -Path $modsDir -Name $package.LinkName -Target $targetPath -ItemType Junction -ErrorAction Stop)
        [void]$evidence.Add([ordered]@{
            packageId  = $package.PackageId
            kind       = $package.Kind
            source     = $targetPath
            loadedPath = $linkPath
            linked     = $isLinked
            sha256     = ''
        })
    }

    $harmonyPath = Join-Path $modsDir $Plan.HarmonyLinkRelativePath
    if (-not [IO.File]::Exists($harmonyPath)) {
        throw "[Lightweight] 通过联接目录未找到 Harmony 程序集：$harmonyPath"
    }

    [IO.File]::WriteAllText(
        (Join-Path $RunDirectory 'PoolMods.json'),
        (ConvertTo-Json -InputObject @($evidence) -Depth 4),
        [Text.UTF8Encoding]::new($false)
    )

    return [pscustomobject]@{
        ModsPath     = $modsDir
        HarmonyPath  = $harmonyPath
        WorkshopPath = $Plan.WorkshopPath
        Linked       = $true
    }
}

function Initialize-LightweightHarnessOverride {
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$RunDirectory,
        [Parameter(Mandatory)][string]$ArtifactRoot,
        [Parameter(Mandatory)][string]$HarnessSource,
        [IO.FileInfo[]]$ProfileProbePolicyFiles = @(),
        [switch]$Staged
    )

    # 仅在临时构建或存在自定义探针策略时，为不到 1 MB 的框架外壳建立本轮小目录，绝不污染仓库源码。
    $toolsPath = Join-Path $RunDirectory 'Tools'
    [void][IO.Directory]::CreateDirectory($toolsPath)
    $destination = Join-Path $toolsPath 'RimWorldAutoTestHarness'
    $assembliesRelative = '1.7\Assemblies'

    $lockFile = Join-Path $RepoRoot 'bin\.build-publish.lock'
    $publishLock = [IO.File]::Open($lockFile, 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        $files = @(Get-PoolHarnessSourceFiles $HarnessSource -Staged:$Staged)
        Copy-PoolInputFiles $HarnessSource $destination $files
        if ($Staged) {
            $stageCore = Join-Path $ArtifactRoot 'core'
            $coreFiles = @(Get-PoolInputFiles $stageCore | Where-Object {
                $relative = $_.FullName.Substring($stageCore.Length + 1)
                $relative -in @('RimWorldAutoTestHarness.dll', 'RimWorldAutoTestHarness.xml', 'ProbePolicies\Core.xml') -or $relative -like 'DeveloperActionPolicies\*'
            })
            [void][IO.Directory]::CreateDirectory((Join-Path $destination '1.7'))
            Copy-PoolInputFiles $stageCore (Join-Path $destination $assembliesRelative) $coreFiles
        }
        $snapshotAssemblies = Join-Path $destination $assembliesRelative
        if (-not [IO.File]::Exists((Join-Path $snapshotAssemblies 'RimWorldAutoTestHarness.dll'))) {
            throw "[Lightweight] 框架程序集缺失：$destination"
        }
        if ($ProfileProbePolicyFiles) {
            Copy-PoolInputFiles $ProfileProbePolicyFiles[0].DirectoryName (Join-Path $snapshotAssemblies 'ProbePolicies') $ProfileProbePolicyFiles -Append
        }
    } finally {
        $publishLock.Dispose()
    }
    return $destination
}

function Remove-LightweightDirectorySafely {
    param([Parameter(Mandatory)][string]$DirectoryPath)

    if (-not [IO.Directory]::Exists($DirectoryPath)) { return }
    # 安全移除：先逐个卸载重解析点（目录联接），绝不递归进入联接目标删除玩家的真实 MOD 文件。
    $stack = New-Object System.Collections.Generic.Stack[string]
    $dirsToRemove = New-Object System.Collections.Generic.List[string]
    $stack.Push($DirectoryPath)
    while ($stack.Count -gt 0) {
        $current = $stack.Pop()
        $attr = [IO.File]::GetAttributes($current)
        if ($attr -band [IO.FileAttributes]::ReparsePoint) {
            [IO.Directory]::Delete($current, $false)
            continue
        }
        $dirsToRemove.Add($current)
        foreach ($entry in [IO.Directory]::GetFileSystemEntries($current)) {
            $entryAttr = [IO.File]::GetAttributes($entry)
            if ($entryAttr -band [IO.FileAttributes]::Directory) {
                if ($entryAttr -band [IO.FileAttributes]::ReparsePoint) {
                    [IO.Directory]::Delete($entry, $false)
                } else {
                    $stack.Push($entry)
                }
            } else {
                if ($entryAttr -band [IO.FileAttributes]::ReadOnly) {
                    [IO.File]::SetAttributes($entry, ($entryAttr -band (-bnot [IO.FileAttributes]::ReadOnly)))
                }
                [IO.File]::Delete($entry)
            }
        }
    }
    for ($i = $dirsToRemove.Count - 1; $i -ge 0; $i--) {
        if ([IO.Directory]::Exists($dirsToRemove[$i])) {
            [IO.Directory]::Delete($dirsToRemove[$i], $false)
        }
    }
}

function Test-LightweightProcessAlive {
    param(
        [int]$ProcessId,
        [string]$StartTimeUtc
    )

    if ($ProcessId -le 0) { return $false }
    $proc = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $proc) { return $false }
    if ([string]::IsNullOrWhiteSpace($StartTimeUtc)) { return $true }
    try {
        $expected = [DateTime]::Parse($StartTimeUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
        $actual = $proc.StartTime.ToUniversalTime()
        return ([Math]::Abs(($actual - $expected).TotalSeconds) -le 2.0)
    } catch {
        return $false
    }
}

function Get-LightweightActiveRecord {
    param([string]$ActivePath)

    if ([string]::IsNullOrWhiteSpace($ActivePath) -or -not [IO.File]::Exists($ActivePath)) { return $null }
    try {
        $record = [IO.File]::ReadAllText($ActivePath, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json -ErrorAction Stop
        $workerAlive = Test-LightweightProcessAlive -ProcessId ([int]$record.workerPid) -StartTimeUtc ([string]$record.workerStartTimeUtc)
        $gamePid = 0
        $gameStart = ''
        if ($record.PSObject.Properties['gamePid'] -and $null -ne $record.gamePid) { $gamePid = [int]$record.gamePid }
        if ($record.PSObject.Properties['gameStartTimeUtc'] -and $null -ne $record.gameStartTimeUtc) { $gameStart = [string]$record.gameStartTimeUtc }
        $gameAlive = Test-LightweightProcessAlive -ProcessId $gamePid -StartTimeUtc $gameStart
        return [pscustomobject]@{
            Record      = $record
            WorkerAlive = $workerAlive
            GameAlive   = $gameAlive
            IsAlive     = ($workerAlive -or $gameAlive)
        }
    } catch {
        return $null
    }
}

function Get-ProtectedLightweightRunIds {
    param(
        [string]$RunsRoot,
        [string]$ActivePath,
        [string]$PreserveRunId = ''
    )

    $protected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    if (-not [string]::IsNullOrWhiteSpace($PreserveRunId)) {
        [void]$protected.Add($PreserveRunId)
    }

    $active = Get-LightweightActiveRecord -ActivePath $ActivePath
    if ($null -ne $active -and $active.IsAlive -and $active.Record.PSObject.Properties['runId']) {
        [void]$protected.Add([string]$active.Record.runId)
    }

    # 保护活跃常驻会话正在使用的运行目录。
    $manifestPaths = New-Object System.Collections.ArrayList
    $defaultManifest = Join-Path $RunsRoot 'WarmRuntimeSession.json'
    if ([IO.File]::Exists($defaultManifest)) { [void]$manifestPaths.Add($defaultManifest) }
    $namedRoot = Join-Path $RunsRoot 'WarmSessions'
    if ([IO.Directory]::Exists($namedRoot)) {
        foreach ($dir in Get-ChildItem -LiteralPath $namedRoot -Directory -ErrorAction SilentlyContinue) {
            $m = Join-Path $dir.FullName 'WarmRuntimeSession.json'
            if ([IO.File]::Exists($m)) { [void]$manifestPaths.Add($m) }
        }
    }
    foreach ($manifestPath in $manifestPaths) {
        try {
            $session = [IO.File]::ReadAllText($manifestPath, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json -ErrorAction Stop
            $sessionPid = 0
            if ($session.PSObject.Properties['pid'] -and $null -ne $session.pid) {
                $sessionPid = [int]$session.pid
            } elseif ($session.PSObject.Properties['processId'] -and $null -ne $session.processId) {
                $sessionPid = [int]$session.processId
            }
            $sessionStart = if ($session.PSObject.Properties['processStartTimeUtc'] -and $null -ne $session.processStartTimeUtc) {
                [string]$session.processStartTimeUtc
            } else { '' }
            if ($sessionPid -gt 0 -and (Test-LightweightProcessAlive -ProcessId $sessionPid -StartTimeUtc $sessionStart)) {
                foreach ($dirProp in @('launcherRunDirectory', 'runDirectory')) {
                    if ($session.PSObject.Properties[$dirProp] -and -not [string]::IsNullOrWhiteSpace([string]$session.$dirProp)) {
                        [void]$protected.Add([IO.Path]::GetFileName(([string]$session.$dirProp).TrimEnd('\', '/')))
                    }
                }
                if ($session.PSObject.Properties['runId'] -and -not [string]::IsNullOrWhiteSpace([string]$session.runId)) {
                    [void]$protected.Add([string]$session.runId)
                }
            }
        } catch {
            # 忽略损坏的旧清单，避免阻塞清理。
        }
    }
    return $protected
}

function Invoke-LightweightRunCleanup {
    param(
        [Parameter(Mandatory)][string]$RunsRoot,
        [int]$MaxRetainedRuns = 10,
        [string]$ActivePath = '',
        [string]$PreserveRunId = ''
    )

    if ($MaxRetainedRuns -lt 1 -or -not [IO.Directory]::Exists($RunsRoot)) { return 0 }
    $protected = Get-ProtectedLightweightRunIds -RunsRoot $RunsRoot -ActivePath $ActivePath -PreserveRunId $PreserveRunId
    $runDirs = @(Get-ChildItem -LiteralPath $RunsRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^\d{8}-\d{6}-[0-9a-f]{6}$' } |
        Sort-Object Name -Descending)

    if ($runDirs.Count -le $MaxRetainedRuns) { return 0 }

    # 先统计当前存在的受保护目录数量，使其优先计入保留配额，避免总目录数超出上限。
    $protectedCount = 0
    foreach ($dir in $runDirs) {
        if ($protected.Contains($dir.Name)) { $protectedCount++ }
    }
    $remainingQuota = [Math]::Max(0, $MaxRetainedRuns - $protectedCount)

    $removed = 0
    foreach ($dir in $runDirs) {
        if ($protected.Contains($dir.Name)) {
            continue
        }
        if ($remainingQuota -gt 0) {
            $remainingQuota--
            continue
        }
        try {
            Remove-LightweightDirectorySafely -DirectoryPath $dir.FullName
            $removed++
        } catch {
            Write-Warning "[Lightweight] 滚动清理旧运行目录失败（已跳过）：$($dir.FullName)。$($_.Exception.Message)"
        }
    }
    return $removed
}

function Enter-LightweightLease {
    param(
        [Parameter(Mandatory)]$Storage,
        [Parameter(Mandatory)][string]$RunId,
        [Parameter(Mandatory)][string]$SteamGamePath,
        [int]$TimeoutSeconds = 120,
        [string]$CancelFile = ''
    )

    [void][IO.Directory]::CreateDirectory($Storage.DataRoot)
    $deadline = [DateTime]::UtcNow.AddSeconds([Math]::Max(0, $TimeoutSeconds))
    $lockStream = $null
    while ($null -eq $lockStream) {
        if ($CancelFile -and [IO.File]::Exists($CancelFile)) {
            throw '[Cancelled] 轻量模式在等待互斥锁期间被取消。'
        }
        try {
            $lockStream = [IO.File]::Open($Storage.LockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        } catch [IO.IOException] {
            if ([DateTime]::UtcNow -ge $deadline) {
                $active = Get-LightweightActiveRecord -ActivePath $Storage.ActivePath
                $holder = if ($null -ne $active -and $active.IsAlive) {
                    "RunId=$($active.Record.runId) WorkerPid=$($active.Record.workerPid) GamePid=$($active.Record.gamePid)"
                } else {
                    '另一轻量进程'
                }
                throw "[Lightweight] 等待轻量模式单进程互斥锁超时（${TimeoutSeconds}s），当前占用者：$holder。"
            }
            Start-Sleep -Milliseconds 250
        }
    }

    $job = $null
    $jobName = "Local\RathLightweight-$RunId"
    try {
        [void](Initialize-HarnessNative)
        $job = [RathPool.WindowsJob]::Begin($jobName)
        $self = [Diagnostics.Process]::GetCurrentProcess()
        $activePayload = [ordered]@{
            schema             = 1
            executionMode      = 'Lightweight'
            runId              = $RunId
            jobName            = $jobName
            workerPid          = $self.Id
            workerStartTimeUtc = $self.StartTime.ToUniversalTime().ToString('o')
            gamePid            = 0
            gameStartTimeUtc   = ''
            steamGamePath      = $SteamGamePath
            startedAtUtc       = [DateTime]::UtcNow.ToString('o')
        }
        [IO.File]::WriteAllText($Storage.ActivePath, ($activePayload | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    } catch {
        if ($null -ne $job) { try { $job.Dispose() } catch { } }
        $lockStream.Dispose()
        throw
    }

    return [pscustomobject]@{
        Mode          = 'Lightweight'
        RunId         = $RunId
        Storage       = $Storage
        LockStream    = $lockStream
        Job           = $job
        SteamGamePath = $SteamGamePath
        GamePid       = 0
        GameStartUtc  = ''
    }
}

function Register-LightweightLeaseProcess {
    param(
        [Parameter(Mandatory)]$Lease,
        [Parameter(Mandatory)][Diagnostics.Process]$Process
    )

    if ($null -ne $Lease.Job) {
        try {
            if (-not $Lease.Job.ContainsProcess($Process)) {
                $Lease.Job.AssignProcess($Process)
            }
        } catch { }
    }
    $Lease.GamePid = $Process.Id
    $Lease.GameStartUtc = $Process.StartTime.ToUniversalTime().ToString('o')
    $self = [Diagnostics.Process]::GetCurrentProcess()
    $activePayload = [ordered]@{
        schema             = 1
        executionMode      = 'Lightweight'
        runId              = $Lease.RunId
        workerPid          = $self.Id
        workerStartTimeUtc = $self.StartTime.ToUniversalTime().ToString('o')
        gamePid            = $Lease.GamePid
        gameStartTimeUtc   = $Lease.GameStartUtc
        steamGamePath      = $Lease.SteamGamePath
        startedAtUtc       = [DateTime]::UtcNow.ToString('o')
    }
    [IO.File]::WriteAllText($Lease.Storage.ActivePath, ($activePayload | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
}

function Complete-LightweightLease {
    param([Parameter(Mandatory)]$Lease)

    try {
        if ($null -ne $Lease.Job) {
            try { $Lease.Job.Dispose() } catch { }
            $Lease.Job = $null
        }
        if ([IO.File]::Exists($Lease.Storage.ActivePath)) {
            try { [IO.File]::Delete($Lease.Storage.ActivePath) } catch { }
        }
    } finally {
        if ($null -ne $Lease.LockStream) {
            try { $Lease.LockStream.Dispose() } catch { }
            $Lease.LockStream = $null
        }
    }
}

function Test-HarnessActiveExecutionForModeSwitch {
    # 1. 检查轻量模式是否有存活进程。
    $lw = Get-HarnessLightweightStorageConfiguration
    $active = Get-LightweightActiveRecord -ActivePath $lw.ActivePath
    if ($null -ne $active -and $active.IsAlive) {
        return "轻量模式当前有运行中的任务或会话（RunId=$($active.Record.runId)，WorkerPid=$($active.Record.workerPid)，GamePid=$($active.Record.gamePid)）。请先停止后再切换模式。"
    }
    if ([IO.File]::Exists($lw.LockPath)) {
        try {
            $probe = [IO.File]::Open($lw.LockPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
            $probe.Dispose()
        } catch [IO.IOException] {
            return "轻量模式互斥锁正被占用：$($lw.LockPath)。请先停止正在运行的轻量任务后再切换模式。"
        }
    }

    # 2. 若已配置标准存储且在线，检查标准模式是否有活跃常驻会话或正在运行中的槽位租约。
    if (Test-HarnessStorageConfigured) {
        try {
            $stdRuns = Get-HarnessRunsRoot -ReadOnly
            $stdProtected = Get-ProtectedLightweightRunIds -RunsRoot $stdRuns -ActivePath ''
            if ($stdProtected.Count -gt 0) {
                return "标准模式当前有活跃的常驻会话（$($stdProtected -join ', ')）。请先运行 warm-session.ps1 stop 停止后再切换模式。"
            }
            $poolRoot = Join-Path $stdRuns 'game-pool'
            if ([IO.Directory]::Exists($poolRoot)) {
                foreach ($slotDir in Get-ChildItem -LiteralPath $poolRoot -Directory -Filter 'slot-*' -ErrorAction SilentlyContinue) {
                    $leasePath = Join-Path $slotDir.FullName 'lease.json'
                    if (-not [IO.File]::Exists($leasePath)) { continue }
                    try {
                        $leaseRec = [IO.File]::ReadAllText($leasePath, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json -ErrorAction Stop
                        if ($leaseRec.PSObject.Properties['Status'] -and $leaseRec.Status -in @('Active', 'Maintenance', 'Leased', 'Launching', 'Running')) {
                            return "标准模式槽位 $($slotDir.Name) 当前处于 $($leaseRec.Status) 状态（RunId=$($leaseRec.RunId)）。请等待任务结束或停止后再切换模式。"
                        }
                    } catch { }
                }
            }
        } catch {
            # 标准测试盘离线时不阻塞切换到轻量模式。
        }
    }
    return ''
}

function Set-HarnessRuntimeModeConfiguration {
    param(
        [Parameter(Mandatory)][ValidateSet('Standard', 'Lightweight')][string]$Mode,
        [string]$RimWorldPath = '',
        [string]$LightweightDataRoot = '',
        [int]$MaxRetainedRuns = 0,
        [switch]$ClearRimWorldPath,
        [switch]$ClearLightweightDataRoot
    )

    $blocker = Test-HarnessActiveExecutionForModeSwitch
    if ($blocker) {
        throw "[RuntimeMode] $blocker"
    }

    $current = Get-HarnessRuntimeModeConfiguration
    $recordsRoot = Get-HarnessRecordsRoot
    Assert-HarnessStoragePath $recordsRoot
    [void][IO.Directory]::CreateDirectory($recordsRoot)

    $finalRimWorld = $current.RimWorldPath
    if ($ClearRimWorldPath) {
        $finalRimWorld = ''
    } elseif (-not [string]::IsNullOrWhiteSpace($RimWorldPath)) {
        $info = Get-LightweightGameInfo -SteamGamePath $RimWorldPath
        $finalRimWorld = $info.SteamGamePath
    }

    $finalLwRoot = $current.LightweightDataRoot
    if ($ClearLightweightDataRoot) {
        $finalLwRoot = ''
    } elseif (-not [string]::IsNullOrWhiteSpace($LightweightDataRoot)) {
        $finalLwRoot = Get-HarnessLocalDirectoryPath $LightweightDataRoot
    }

    $finalMaxRetained = $current.MaxRetainedRuns
    if ($MaxRetainedRuns -gt 0) {
        $finalMaxRetained = $MaxRetainedRuns
    }

    $payload = [ordered]@{
        schema              = 1
        executionMode       = $Mode
        rimWorldPath        = $finalRimWorld
        lightweightDataRoot = $finalLwRoot
        maxRetainedRuns     = $finalMaxRetained
        updatedAtUtc        = [DateTime]::UtcNow.ToString('o')
    }

    $path = Get-HarnessRuntimeModePath
    $guard = [IO.File]::Open((Join-Path $recordsRoot 'runtime-mode.lock'), 'OpenOrCreate', 'Write', 'None')
    try {
        $temp = $path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
        [IO.File]::WriteAllText($temp, ($payload | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
        if ([IO.File]::Exists($path)) {
            [IO.File]::Replace($temp, $path, [NullString]::Value)
        } else {
            [IO.File]::Move($temp, $path)
        }
    } finally {
        $guard.Dispose()
    }

    return Get-HarnessRuntimeModeConfiguration
}
