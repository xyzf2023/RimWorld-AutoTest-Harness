. (Join-Path $PSScriptRoot 'LauncherResult.ps1')
. (Join-Path $PSScriptRoot 'LauncherStages.ps1')
. (Join-Path $PSScriptRoot 'HarnessStorage.ps1')
. (Join-Path $PSScriptRoot 'RuntimeMode.ps1')
. (Join-Path $PSScriptRoot 'RunSummary.ps1')
. (Join-Path $PSScriptRoot 'LauncherProfile.ps1')

# 每个 run 都使用独立实文件，禁止沿任一重解析点进入共享目录。
function Assert-PoolInputDirectory([string]$Path) {
    $directory = [IO.DirectoryInfo]::new([IO.Path]::GetFullPath($Path))
    while ($null -ne $directory) {
        if (-not $directory.Exists -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Expected a regular directory: $($directory.FullName)"
        }
        $directory = $directory.Parent
    }
}

# 显式启用 -AllowLinked 时，仅将业务 MOD 来源的联接/符号链接解析为规范实体目录，后续仍走全量实文件校验与快照复制。
function Resolve-PoolModSourcePath([string]$Path, [switch]$AllowLinked) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw 'ModSource requires a nonempty package directory.' }
    $provider = $null
    $drive = $null
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path, [ref]$provider, [ref]$drive)
    if ($provider.Name -ne 'FileSystem') { throw "ModSource requires a filesystem path: $Path" }
    if (-not $AllowLinked) { return $full }
    if (-not [IO.Directory]::Exists($full)) { throw "ModSource directory was not found: $full" }
    if (-not ('RathPool.FinalPathResolver' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RathPool
{
    public static class FinalPathResolver
    {
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_SHARE_READ = 1;
        private const uint FILE_SHARE_WRITE = 2;
        private const uint FILE_SHARE_DELETE = 4;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
            uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

        public static string ResolveDirectory(string path)
        {
            using (SafeFileHandle handle = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开目录句柄以解析联接目标：" + path);
                var buffer = new StringBuilder(1024);
                uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法解析目录真实路径：" + path);
                if (length > buffer.Capacity)
                {
                    buffer = new StringBuilder((int)length + 1);
                    length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
                    if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法解析目录真实路径：" + path);
                }
                string resolved = buffer.ToString();
                if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("不允许将网络共享路径作为 ModSource：" + resolved);
                if (resolved.StartsWith(@"\\?\", StringComparison.Ordinal))
                    resolved = resolved.Substring(4);
                return resolved;
            }
        }
    }
}
'@
    }
    return [RathPool.FinalPathResolver]::ResolveDirectory($full)
}

function Get-PoolInputFiles([string]$Source) {
    Assert-PoolInputDirectory $Source
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Source)
    while ($pending.Count) {
        foreach ($item in Get-ChildItem -LiteralPath $pending.Pop() -Force -ErrorAction Stop) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked input: $($item.FullName)" }
            if ($item.Name -eq '.git') { continue }
            if ($item.PSIsContainer) {
                $pending.Push($item.FullName)
            } else { $item }
        }
    }
}

function Get-PoolInputManifest([string]$Source,$Files) {
    $root = [IO.Path]::GetFullPath($Source).TrimEnd('\')
    Assert-PoolInputDirectory $Source
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $Files) {
        $full = [IO.Path]::GetFullPath($file.FullName)
        if (-not $full.StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase)) {
            throw "Input is outside source directory: $full"
        }
        $relative = $full.Substring($root.Length + 1)
        if (-not $seen.Add($relative)) { throw "Duplicate input: $full" }
        Assert-PoolInputDirectory ([IO.Path]::GetDirectoryName($full))
        if ([IO.File]::GetAttributes($full) -band [IO.FileAttributes]::ReparsePoint) { throw "Linked input: $full" }
        [pscustomobject]@{ Path=$relative; Length=[long]$file.Length; UtcTicks=[long]$file.LastWriteTimeUtc.Ticks }
    }
}

function Assert-PoolInputReceipt($Manifest,$Receipt,[switch]$IgnoreTime) {
    if (@($Manifest).Count -ne @($Receipt).Count) { throw 'Input file count changed during snapshot.' }
    for ($i = 0; $i -lt @($Manifest).Count; $i++) {
        if ($Manifest[$i].Path -cne $Receipt[$i].Path -or $Manifest[$i].Length -ne $Receipt[$i].Length -or
            (-not $IgnoreTime -and $Manifest[$i].UtcTicks -ne $Receipt[$i].UtcTicks)) {
            throw "Input changed during snapshot: $($Manifest[$i].Path)"
        }
    }
}

function Copy-PoolInputFiles([string]$Source,[string]$Destination,$Files,[switch]$Append,[switch]$PassThru,[switch]$HoldOpen) {
    if ($HoldOpen -and -not $PassThru) { throw 'HoldOpen requires PassThru.' }
    $manifest = @(Get-PoolInputManifest $Source $Files)
    Assert-PoolInputDirectory ([IO.Path]::GetDirectoryName($Destination))
    if ($Append) { [void][IO.Directory]::CreateDirectory($Destination) }
    else { [void](New-Item -Path $Destination -ItemType Directory -ErrorAction Stop) }
    Assert-PoolInputDirectory $Destination
    $bytes = [long]0
    foreach ($file in $manifest) { $bytes += $file.Length }
    $volume = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Destination))
    if (-not $volume.IsReady -or $volume.AvailableFreeSpace -lt (2GB + $bytes)) {
        throw "[Disk] Insufficient free space for $Source"
    }
    foreach ($file in $manifest) {
        $target = Join-Path $Destination $file.Path
        Assert-HarnessStoragePath ([IO.Path]::GetDirectoryName($target))
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Assert-PoolInputDirectory ([IO.Path]::GetDirectoryName($target))
    }
    [void](Initialize-HarnessNative)
    $copy = [RathPool.NativeFiles]::CopyFilesVerified($Source,$Destination,[string[]]@($manifest | ForEach-Object { $_.Path }))
    try {
        Assert-PoolInputReceipt $manifest @($copy.Files)
        if ($HoldOpen) {
            $held = $copy
            $copy = $null
            return $held
        }
        if ($PassThru) { $copy.Files }
    }
    finally { if ($null -ne $copy) { $copy.Dispose() } }
}

function Get-ProfileProbePolicyFiles([string]$ProfileRoot) {
    $directory = Join-Path $ProfileRoot 'ProbePolicies'
    try { $item = Get-Item -LiteralPath $directory -Force -ErrorAction Stop }
    catch [Management.Automation.ItemNotFoundException] { return }
    if ($null -eq $item) { return }
    Assert-PoolInputDirectory $directory
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in Get-ChildItem -LiteralPath $directory -Force -ErrorAction Stop) {
        if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $file.Name -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\.xml\z') {
            throw "Expected a regular profile Probe policy named <policyId>.xml: $($file.FullName)"
        }
        if ($file.Name -eq 'Core.xml' -or -not $names.Add($file.Name)) {
            throw "Reserved or duplicate profile Probe policy name: $($file.FullName)"
        }
        $file
    }
}

function Get-ProbePolicyFileFingerprints($Files) {
    foreach ($file in $Files | Sort-Object Name) {
        [ordered]@{ name = $file.Name; sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
    }
}

function Initialize-PoolRunProfile([string]$ProfileRoot,[string]$RunDirectory) {
    $config = Join-Path $ProfileRoot 'Config'
    $profilePath = Join-Path $RunDirectory 'Profile'
    Assert-PoolInputDirectory $RunDirectory
    [void](New-Item -ItemType Directory -Path $profilePath -ErrorAction Stop)
    Copy-PoolInputFiles $config (Join-Path $profilePath 'Config') @(Get-PoolInputFiles $config)
    [void](New-Item -ItemType Directory -Path (Join-Path $profilePath 'Saves') -ErrorAction Stop)
    return $profilePath
}

function Get-PoolReceiptDigest([string]$Path,$Receipt) {
    $rows = @(foreach ($file in $Receipt | Sort-Object { Join-Path $Path $_.Path }) {
        $file.Path + '|' + $file.Sha256
    })
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows -join "`n")))).Replace('-','') }
    finally { $sha.Dispose() }
}

function Get-PoolPackageDigest([string]$Path,[IO.FileInfo[]]$Files = @(Get-PoolInputFiles $Path)) {
    $manifest = @(Get-PoolInputManifest $Path $Files)
    [void](Initialize-HarnessNative)
    $receipt = @([RathPool.NativeFiles]::HashFiles($Path,[string[]]@($manifest | ForEach-Object { $_.Path })))
    Assert-PoolInputReceipt $manifest $receipt
    return Get-PoolReceiptDigest $Path $receipt
}

function Get-PoolHarnessSourceFiles([string]$HarnessSource,[switch]$Staged) {
    $assemblies = (Join-Path $HarnessSource '1.7\Assemblies') + '\'
    $builtInPolicies = $assemblies + 'ProbePolicies\'
    # 发布目录或现有安装可残留旧策略。只有 Core 随程序集进入运行快照。
    Get-PoolInputFiles $HarnessSource | Where-Object {
        (-not $Staged -or -not $_.FullName.StartsWith($assemblies,[StringComparison]::OrdinalIgnoreCase)) -and
        (-not $_.FullName.StartsWith($builtInPolicies,[StringComparison]::OrdinalIgnoreCase) -or $_.FullName -eq ($builtInPolicies + 'Core.xml'))
    }
}

function Initialize-PoolRunTools([string]$RepoRoot,[string]$RunDirectory,[string]$ArtifactRoot,[string]$HarnessSource,[IO.FileInfo[]]$ProfileProbePolicyFiles = @(),[switch]$Staged) {
    $toolsPath = Join-Path $RunDirectory 'Tools'
    [void](New-Item -Path $toolsPath -ItemType Directory -ErrorAction Stop)
    # 读取发布产物期间使用发布器自己的锁，跨目录快照必须来自同一代。
    $lockFile = Join-Path $RepoRoot 'bin\.build-publish.lock'
    $publishLock = [IO.File]::Open($lockFile,'OpenOrCreate','ReadWrite','None')
    try {
        foreach ($tool in @('controller','nonactivatinglauncher','offlinehook')) {
            $source = Join-Path $ArtifactRoot $tool
            Copy-PoolInputFiles $source (Join-Path $toolsPath $tool) @(Get-PoolInputFiles $source)
        }
        $destination = Join-Path $toolsPath 'RimWorldAutoTestHarness'
        $assembliesRelative = '1.7\Assemblies'
        $files = @(Get-PoolHarnessSourceFiles $HarnessSource -Staged:$Staged)
        Copy-PoolInputFiles $HarnessSource $destination $files
        if ($Staged) {
            $stageCore = Join-Path $ArtifactRoot 'core'
            $coreFiles = @(Get-PoolInputFiles $stageCore | Where-Object {
                $relative = $_.FullName.Substring($stageCore.Length+1)
                $relative -in @('RimWorldAutoTestHarness.dll', 'RimWorldAutoTestHarness.xml', 'ProbePolicies\Core.xml') -or $relative -like 'DeveloperActionPolicies\*'
            })
            [void][IO.Directory]::CreateDirectory((Join-Path $destination '1.7'))
            Copy-PoolInputFiles $stageCore (Join-Path $destination $assembliesRelative) $coreFiles
        }
        $snapshotAssemblies = Join-Path $destination $assembliesRelative
        if (-not [IO.File]::Exists((Join-Path $snapshotAssemblies 'RimWorldAutoTestHarness.dll'))) {
            throw "Harness DLL missing from $destination"
        }
        if ($ProfileProbePolicyFiles) {
            Copy-PoolInputFiles $ProfileProbePolicyFiles[0].DirectoryName (Join-Path $snapshotAssemblies 'ProbePolicies') $ProfileProbePolicyFiles -Append
        }
    }
    finally { $publishLock.Dispose() }
    return $toolsPath
}

function Get-PoolModSnapshotPlan($Plan) {
    foreach ($package in $Plan.Packages) {
        if (-not $package.LinkName) { continue }
        $files = @(Get-PoolInputFiles $package.Path)
        [pscustomobject]@{ Package = $package; Files = $files }
    }
}

function Start-HarnessWorker([string]$HostExe,[string]$HostArguments,[string]$Stdout,[string]$Stderr) {
    $scratch = Join-Path ([IO.Path]::GetDirectoryName($Stdout)) 'Temp'
    Assert-HarnessStoragePath $scratch
    [void][IO.Directory]::CreateDirectory($scratch)
    $previousTemp = $env:TEMP
    $previousTmp = $env:TMP
    try {
        $env:TEMP = $scratch
        $env:TMP = $scratch
        [void](Initialize-HarnessNative)
        return [RimWorldAutoTestHarness.NonActivatingProcessLauncher.WindowsProcessLaunch]::StartHiddenWorker($HostExe,$HostArguments,$Stdout,$Stderr)
    } finally {
        $env:TEMP = $previousTemp
        $env:TMP = $previousTmp
    }
}

function Invoke-PoolWorker($Parameters,[string]$RepoRoot) {
    $runId = [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)
    $requestedMode = if ($Parameters.ContainsKey('ExecutionMode')) { [string]$Parameters['ExecutionMode'] } else { '' }
    $executionMode = Resolve-HarnessExecutionMode -RequestedMode $requestedMode
    $isLightweight = ($executionMode -eq 'Lightweight')
    $requested = if ($Parameters['SavePath']) { 'SavePerformance' } elseif ($Parameters['All']) { '*' }
        elseif ($Parameters['Case']) { $Parameters['Case'] } else { 'Harness.SelfTest.Basic' }
    $evidenceRelative = if ($isLightweight) { "lightweight/runs/$runId" } else { "runs/$runId" }
    Set-HarnessRunSummary $runId @{status='Preparing'; requestedCase=$requested; executionMode=$executionMode; modsLinked=$isLightweight; evidence=$evidenceRelative} -New
    $runPin = $null
    try {
        $runs = Get-HarnessModeRunsRoot -ExecutionMode $executionMode
        Assert-PoolInputDirectory $runs
        if ($isLightweight) {
            Set-HarnessRunSummary $runId @{lightweightDataRoot=[IO.Path]::GetDirectoryName($runs)}
        }
        $runDirectory = (New-Item -Path (Join-Path $runs $runId) -ItemType Directory -ErrorAction Stop).FullName
        if ($isLightweight) { $runPin = Open-LightweightRunPin $runDirectory }
    } catch {
        Set-HarnessRunSummary $runId @{status='Blocked'; cause=$_.Exception.Message}
        throw
    }
    $requestStages = $null
    try {
        Write-Host "[Harness Launcher] Run directory: $runDirectory"
        $requestStages = New-HarnessLaunchStages $runDirectory $runId
        if ($isLightweight) {
            $lwStorage = Get-HarnessLightweightStorageConfiguration
            [void](Invoke-LightweightRunCleanup -RunsRoot $runs -MaxRetainedRuns $lwStorage.MaxRetainedRuns -ActivePath $lwStorage.ActivePath -PreserveRunId $runId)
        }
        $identity = @{ runId=$runId; pid=$PID; startTicks=[string][Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks }
        [IO.File]::WriteAllText((Join-Path $runDirectory 'PoolRequester.json'),($identity | ConvertTo-Json))
        $request = @{}
        foreach ($key in $Parameters.Keys) {
            $value = $Parameters[$key]
            if ($key -eq 'AgentToken') {
                [IO.File]::WriteAllText((Join-Path $runDirectory 'RuntimeAgentToken.txt'),[string]$value)
                continue
            }
            if ($key -eq 'ModSource') {
                $value = @($value | ForEach-Object {
                    if ([string]::IsNullOrWhiteSpace($_)) { throw 'ModSource requires a nonempty package directory.' }
                    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($_)
                })
            }
            elseif ($key -in @('ProfilePath','SavePath')) {
                $value = Resolve-LauncherProfileFileSystemPath $value
            }
            elseif ($key -in @('RimWorldPath','PresetFile','WorkshopPath','HiddenHostExe','NonActivatingLauncherExe') -and $value) {
                $value = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($value)
            }
            if ($value -is [Management.Automation.SwitchParameter]) { $value = [bool]$value }
            $request[$key] = $value
        }
        $request['ExecutionMode'] = $executionMode
        $cancelFile = Join-Path $runDirectory 'Cancel.request'
        [IO.File]::WriteAllText((Join-Path $runDirectory 'PoolRequest.json'), ($request | ConvertTo-Json))
        $requestStages.pending = 'startWorker'
        $hostName = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh.exe' } else { 'powershell.exe' }
        $workerFile = Join-Path $PSScriptRoot 'PoolLaunchWorker.ps1'
        $hostArgs = '-NoProfile -NonInteractive -OutputFormat Text -File "' + $workerFile + '" -RunId ' + $runId + ' -ExecutionMode ' + $executionMode
        $stdout = Join-Path $runDirectory 'PoolWorker.stdout.log'
        $stderr = Join-Path $runDirectory 'PoolWorker.stderr.log'
        $worker = Start-HarnessWorker (Join-Path $PSHOME $hostName) $hostArgs $stdout $stderr
    } catch {
        try {
            Set-HarnessRunSummary $runId @{status='Blocked'; cause=$_.Exception.Message}
            if ($requestStages -and $requestStages.pending -eq 'startWorker') {
                Add-HarnessStageRecord $requestStages $runId 'Launcher' 'requestPrepared' proven 'PoolRequester.json'
            }
            if ($requestStages) { Write-HarnessLaunchFailure $requestStages 'POOL_REQUEST_FAILED' $_.Exception.Message }
        } finally {
            if ($runPin) { $runPin.Dispose() }
        }
        throw
    }
    $handoff = Join-Path $runDirectory 'PoolHandoff.json'
    $accepted = $false
    try {
        while (-not $worker.WaitForExit(250)) {
            if ($request['NoAutoExit'] -and [IO.File]::Exists($handoff)) {
                $record = [IO.File]::ReadAllText($handoff) | ConvertFrom-Json
                if ($record.runId -ne $runId -or $record.workerPid -ne $worker.Id) { throw "Invalid worker handoff: $handoff" }
                $accepted = $true
                return [int]$record.exitCode
            }
        }
        # 断盘时保留本机回执，禁止在接替同一盘符的设备上读写日志或取消标记。
        try { $null = Get-HarnessModeRunsRoot -ExecutionMode $executionMode -ReadOnly } catch {
            Set-HarnessRunSummary $runId @{status='Blocked'; exitCode=2; cause=$_.Exception.Message}
            throw
        }
        if ($worker.ExitCode -ne 0) {
            $summary = Read-HarnessRunSummary $runId
            if ($summary.status -notin @('Failed','Blocked')) {
                Set-HarnessRunSummary $runId @{status='Failed'; cause="工作进程异常退出，退出码 $($worker.ExitCode)。"}
            }
        }
        Get-Content -LiteralPath $stdout -Encoding UTF8 | ForEach-Object { Write-Host $_ }
        Get-Content -LiteralPath $stderr -Encoding UTF8 | ForEach-Object { [Console]::Error.WriteLine($_) }
        if ($worker.ExitCode -ne 0 -and ![IO.File]::Exists((Join-Path $runDirectory 'LauncherError.json'))) {
            $snapshot = Read-HarnessLaunchSnapshot $runDirectory -RequesterPid $PID
            if ($snapshot) { $requestStages.report = $snapshot }
            if (!$requestStages.report.blockedAt) {
                $requestStages.pending = 'workerExit'
                Write-HarnessLaunchFailure $requestStages 'POOL_WORKER_EXITED' "Worker exited with code $($worker.ExitCode). See PoolWorker.stderr.log."
            }
        }
        return [int]$worker.ExitCode
    }
    finally {
        try {
            if (-not $accepted -and -not $worker.WaitForExit(0)) {
                $null = Get-HarnessModeRunsRoot -ExecutionMode $executionMode -ReadOnly
                [IO.File]::WriteAllText($cancelFile,'cancel')
            }
        } finally {
            $worker.Dispose()
            if ($runPin) { $runPin.Dispose() }
        }
    }
}

function Assert-PoolRequesterAlive([string]$RunDirectory) {
    $identity = [IO.File]::ReadAllText((Join-Path $RunDirectory 'PoolRequester.json')) | ConvertFrom-Json
    if ($identity.runId -cne [IO.Path]::GetFileName($RunDirectory)) { throw 'Requester run identity mismatch.' }
    $requester = Get-Process -Id $identity.pid -ErrorAction SilentlyContinue
    if (-not $requester -or [string]$requester.StartTime.ToUniversalTime().Ticks -ne $identity.startTicks) {
        throw '[Cancelled] Requester exited before launch.'
    }
}

function Initialize-PoolOfflineMods($Plan,$Snapshot,[string]$RunDirectory) {
    $mods = Join-Path $RunDirectory 'OfflineMods'
    Assert-PoolInputDirectory $RunDirectory
    [void](New-Item -ItemType Directory -Path $mods -ErrorAction Stop)
    $copies = [Collections.Generic.List[object]]::new()
    $modTotal = @($Snapshot).Count
    $modIndex = 0
    if ($modTotal -gt 0) { Write-Host "[准备副本] 开始复制 $modTotal 个 MOD 到离线测试副本..." }
    try {
        foreach ($entry in $Snapshot) {
            $modIndex++
            $path = Join-Path $mods $entry.Package.LinkName
            Write-Host "[准备副本] 正在复制 MOD ($modIndex/$modTotal): $($entry.Package.PackageId)"
            $receipt = Copy-PoolInputFiles $entry.Package.Path $path $entry.Files -PassThru -HoldOpen
            $copies.Add([pscustomobject]@{ Entry=$entry; Path=$path; Receipt=$receipt })
        }
        if ($modTotal -gt 0) { Write-Host "[准备副本] 全部 $modTotal 个 MOD 复制完成，正在核验完整性..." }
        $evidence = @(foreach ($copy in $copies) {
            $source = $copy.Entry.Package.Path
            $expected = @($copy.Receipt.Files | Sort-Object Path)
            # 已有文件由句柄锁定，重新枚举两侧以发现新增文件和路径变化。
            $current = @(Get-PoolInputManifest $source @(Get-PoolInputFiles $source) | Sort-Object Path)
            try { Assert-PoolInputReceipt $expected $current }
            catch { throw "Package '$($copy.Entry.Package.PackageId)' changed during snapshot: $($_.Exception.Message)" }
            $target = @(Get-PoolInputManifest $copy.Path @(Get-PoolInputFiles $copy.Path) | Sort-Object Path)
            Assert-PoolInputReceipt $expected $target -IgnoreTime
            $hash = Get-PoolReceiptDigest $copy.Path $copy.Receipt.Files
            [ordered]@{ packageId=$copy.Entry.Package.PackageId; source=$source; loadedPath=$copy.Path; sha256=$hash }
        })
        [IO.File]::WriteAllText((Join-Path $RunDirectory 'PoolMods.json'),(ConvertTo-Json -InputObject $evidence -Depth 4))
        return [pscustomobject]@{
            ModsPath = $mods; HarmonyPath = Join-Path $mods $Plan.HarmonyLinkRelativePath
            WorkshopPath = $Plan.WorkshopPath
        }
    }
    finally {
        $failure = $null
        foreach ($copy in $copies) {
            try { $copy.Receipt.Dispose() } catch { if ($null -eq $failure) { $failure = $_ } }
        }
        if ($null -ne $failure) { throw $failure }
    }
}
