# 测试池基线只读 Steam 源，槽位的写操作由维护入口持锁调用。
. (Join-Path $PSScriptRoot 'HarnessStorage.ps1')
$script:poolRunsRoot = [IO.Path]::GetFullPath([IO.Path]::Combine($PSScriptRoot, '..', '..', 'runs'))

function Assert-PoolRegularPath([string]$Path) {
    $itemPath = [IO.Path]::GetFullPath($Path)
    while ($itemPath) {
        try { $attrs = [IO.File]::GetAttributes($itemPath) }
        catch [IO.FileNotFoundException] { $attrs = 0 }
        catch [IO.DirectoryNotFoundException] { $attrs = 0 }
        if ($attrs -band [IO.FileAttributes]::ReparsePoint) { throw "ResetFailure: linked path $itemPath" }
        $parentDir = [IO.Directory]::GetParent($itemPath)
        if ($null -eq $parentDir) { break }
        $itemPath = $parentDir.FullName
    }
}

function Get-PoolFixtureRoot([string]$Path) {
    $roots = @($script:poolRunsRoot)
    if (Test-HarnessStorageConfigured) {
        $roots += (Get-HarnessStorageConfiguration).RunsRoot
    }
    foreach ($runs in $roots) {
        $prefix = [IO.Path]::Combine($runs, 'pool-fixtures') + '\'
        if (-not $Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $name = $Path.Substring($prefix.Length).Split('\')[0]
        $id = [guid]::Empty
        if ([guid]::TryParseExact($name,'D',[ref]$id)) {
            if ($runs -ne $script:poolRunsRoot) { $null = Get-HarnessRunsRoot -ReadOnly }
            return $prefix + $name
        }
    }
    return ''
}

function Assert-PoolBaselineSlotPath([string]$SlotRoot, [string]$SteamGamePath) {
    $path = [IO.DirectoryInfo]::new($SlotRoot)
    if ($path.Name -cnotmatch '^slot-([1-9]|1[0-6])$') { throw "ResetFailure: invalid slot $SlotRoot" }
    $fixture = Get-PoolFixtureRoot $path.FullName
    $expected = if ($fixture) { $fixture }
        else { [IO.Path]::Combine((Get-HarnessRunsRoot -ReadOnly),'game-pool') }
    if ($path.Parent.FullName -ne $expected -or (Get-PoolFixtureRoot $SteamGamePath) -ne $fixture) {
        throw "ResetFailure: source or slot is outside its pool: $SlotRoot"
    }
    Assert-PoolRegularPath $path.FullName
}

function Get-PoolSteamState([string]$SteamGamePath) {
    $dir = [IO.DirectoryInfo]::new($SteamGamePath)
    if (!$dir.Parent -or !$dir.Parent.Parent -or $dir.Parent.Name -ne 'common' -or $dir.Parent.Parent.Name -ne 'steamapps') {
        throw "Updating: expected installed steamapps/common game: $SteamGamePath"
    }
    $apps = $dir.Parent.Parent.FullName
    $fixture = Get-PoolFixtureRoot $dir.FullName
    if (!$fixture) {
        $registered = $false
        $clients = @($dir.Parent.Parent.Parent.FullName, ([IO.Path]::Combine([Environment]::GetFolderPath('ProgramFilesX86'),'Steam')))
        $steamKey = Get-ItemProperty -LiteralPath 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue
        if ($steamKey -and $steamKey.PSObject.Properties['SteamPath'] -and $steamKey.SteamPath) {
            $clients += [string]$steamKey.SteamPath
        }
        foreach ($client in $clients) {
            $index = [IO.Path]::Combine($client,'steamapps\libraryfolders.vdf')
            if (![IO.File]::Exists([IO.Path]::Combine($client,'steam.exe')) -or ![IO.File]::Exists($index)) { continue }
            $libraryMatches = [regex]::Matches([IO.File]::ReadAllText($index), '(?im)^\s*"path"\s*"([^"]+)"')
            foreach ($entry in $libraryMatches) {
                $libraryPath = $entry.Groups[1].Value.Replace('\\','\')
                if ([IO.Path]::GetFullPath([IO.Path]::Combine($libraryPath,'steamapps')) -eq $apps) { $registered = $true }
            }
        }
        if (!$registered) { throw "Updating: Steam library is not registered: $apps" }
    }
    Assert-PoolRegularPath $dir.FullName
    $acf = [IO.Path]::Combine($apps,'appmanifest_294100.acf')
    Assert-PoolRegularPath $acf
    $content = [IO.File]::ReadAllText($acf)
    $header = [regex]::Split($content, '(?im)^\s*"InstalledDepots"\s*$')[0]
    $fields = @{}
    foreach ($pair in [regex]::Matches($header, '(?im)^[ \t]*"([^"]+)"[ \t]+"([^"]*)"[ \t]*\r?$')) {
        $fields.Add($pair.Groups[1].Value,$pair.Groups[2].Value)
    }
    if ($fields['appid'] -ne '294100' -or $fields['installdir'] -ne $dir.Name -or
        $fields['StateFlags'] -ne '4' -or $fields['buildid'] -notmatch '^[1-9][0-9]*$' -or
        ($fields['TargetBuildID'] -and $fields['TargetBuildID'] -notin @('0',$fields['buildid'])) -or
        ($fields['StagingSize'] -and $fields['StagingSize'] -ne '0') -or
        ($fields['UpdateResult'] -and $fields['UpdateResult'] -ne '0') -or
        ($fields['BytesDownloaded'] -ne $fields['BytesToDownload']) -or
        ($fields['BytesStaged'] -ne $fields['BytesToStage']) -or
        [IO.Directory]::Exists([IO.Path]::Combine($apps,'downloading\294100')) -or
        [IO.Directory]::Exists([IO.Path]::Combine($apps,'staging\294100'))) {
        throw "Updating: incomplete installation or active Steam update at $acf"
    }
    return [pscustomobject]@{ BuildId=$fields['buildid']; AcfHash=(Get-PoolHashText $content) }
}

function Get-PoolHashText([string]$Text) {
    $alg = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($alg.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))).Replace('-','') }
    finally { $alg.Dispose() }
}

function Get-PoolFileDigest([string]$Path) {
    $file = [IO.File]::Open($Path,'Open','Read','Read')
    $alg = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($alg.ComputeHash($file)).Replace('-','') }
    finally { $alg.Dispose(); $file.Dispose() }
}

function Get-PoolInventory([string]$Directory, [switch]$Source) {
    $root = [IO.DirectoryInfo]::new($Directory)
    Assert-PoolRegularPath $root.FullName
    $table = @{}
    $gameFiles = @{}
    if ($Source) {
        # 自包含运行时按游戏依赖清单取 DLL；图形、音频及 Steam 的原生库另列。
        foreach ($name in @('RimWorld.exe','createdump.exe','Version.txt','Assets.zip','RimWorld.deps.json',
                'RimWorld.runtimeconfig.json','steam_appid.txt','Assembly-CSharp.dll','RimWorld.dll',
                'slang-compiler.dll','slang-glsl-module.dll','slang-glslang.dll','slang.dll',
                'steam_api64.dll','vma.dll','waylithaudio.dll')) { $gameFiles[$name]=$true }
        $depsPath = [IO.Path]::Combine($root.FullName,'RimWorld.deps.json')
        Assert-PoolRegularPath $depsPath
        $deps = [IO.File]::ReadAllText($depsPath)
        foreach ($entry in [regex]::Matches($deps,'(?im)"([^"]+\.dll)"\s*:')) {
            $gameFiles[[IO.Path]::GetFileName($entry.Groups[1].Value)]=$true
        }
    }
    $folders = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $folders.Push($root)
    while ($folders.Count) {
        $parent = $folders.Pop()
        foreach ($entry in $parent.EnumerateFileSystemInfos()) {
            $isDir = $entry.Attributes -band [IO.FileAttributes]::Directory
            if ($Source -and $parent.FullName -eq $root.FullName) {
                if ($isDir -and $entry.Name -notin @('Data','Rendering','vulkan')) { continue }
                if (!$isDir -and !$gameFiles.ContainsKey($entry.Name)) { continue }
            }
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "ResetFailure: linked inventory entry $($entry.FullName)" }
            if ($isDir) { $folders.Push($entry); continue }
            $relative = $entry.FullName.Substring($root.FullName.Length+1)
            $table.Add($relative,$entry)
        }
    }
    return $table
}

function Assert-PoolSteamBaselineCurrent($Baseline) {
    $state = Get-PoolSteamState $Baseline.SteamGamePath
    if ($state.BuildId -ne $Baseline.BuildId -or $state.AcfHash -ne $Baseline.AcfHash) { throw 'Updating: Steam manifest changed' }
    $actual = Get-PoolInventory $Baseline.SteamGamePath -Source
    if ($actual.Count -ne $Baseline.Files.Count) { throw 'Updating: Steam inventory changed' }
    foreach ($f in $Baseline.Files) {
        $item = $actual[$f.Path]
        if (!$item -or $item.Length -ne $f.Length -or $item.LastWriteTimeUtc.Ticks -ne $f.UtcTicks) { throw "Updating: source file changed: $($f.Path)" }
    }
}

function Get-PoolSteamBaseline([Parameter(Mandatory)][string]$SteamGamePath) {
    try {
        $root = [IO.DirectoryInfo]::new($SteamGamePath).FullName.TrimEnd('\')
        $state = Get-PoolSteamState $root
        $inventory = Get-PoolInventory $root -Source
        foreach ($required in @('RimWorld.exe','Version.txt','Assembly-CSharp.dll','RimWorld.dll','Assets.zip','RimWorld.deps.json','RimWorld.runtimeconfig.json','Data\Core\About\About.xml')) {
            if (!$inventory.ContainsKey($required)) { throw "Updating: missing required Steam file $required" }
        }
        $version = [IO.File]::ReadAllText($inventory['Version.txt'].FullName).Trim()
        if ($version -notmatch '^1\.7(?:\.\d+)*(?:\s|$)') { throw "Updating: unsupported RimWorld version $version" }
        $paths = [string[]]$inventory.Keys
        [Array]::Sort($paths,[StringComparer]::OrdinalIgnoreCase)
        $files = [Collections.Generic.List[object]]::new()
        $lines = [Text.StringBuilder]::new($state.BuildId + '|')
        $bytes = 0L
        $exeHash = ''
        Initialize-HarnessNative
        foreach ($digest in [RathPool.NativeFiles]::HashFiles($root, $paths)) {
            if ($digest.Path -eq 'RimWorld.exe') { $exeHash = $digest.Sha256 }
            $bytes += $digest.Length
            $files.Add([pscustomobject]@{ Path=$digest.Path; Length=$digest.Length; Sha256=$digest.Sha256; UtcTicks=$digest.UtcTicks })
            [void]$lines.AppendLine($digest.Path + '|' + $digest.Length + '|' + $digest.Sha256)
        }
        $snapshot = [pscustomobject]@{ SteamGamePath=$root; BuildId=$state.BuildId; AcfHash=$state.AcfHash; Version=$version;
            Fingerprint=(Get-PoolHashText $lines.ToString()); ExeSha256=$exeHash; Bytes=$bytes; Files=$files.ToArray() }
        Assert-PoolSteamBaselineCurrent $snapshot
        return $snapshot
    } catch { throw "Updating: $($_.Exception.Message)" }
}

function Assert-PoolSnapshotFiles([string]$GamePath, $Baseline) {
    $actual = Get-PoolInventory $GamePath
    if ($actual.Count -ne $Baseline.Files.Count) { throw "ResetFailure: file count mismatch at $GamePath" }
    $paths = [string[]]@($Baseline.Files | ForEach-Object { $_.Path })
    foreach ($file in $Baseline.Files) {
        $item = $actual[$file.Path]
        if (!$item -or $item.Length -ne $file.Length) { throw "ResetFailure: game file mismatch: $($file.Path)" }
    }
    Initialize-HarnessNative
    $digests = [RathPool.NativeFiles]::HashFiles($GamePath, $paths)
    for ($i = 0; $i -lt $paths.Length; $i++) {
        if ($digests[$i].Length -ne $Baseline.Files[$i].Length -or $digests[$i].Sha256 -ne $Baseline.Files[$i].Sha256) {
            throw "ResetFailure: game file mismatch: $($paths[$i])"
        }
    }
}

function Assert-PoolSlotBaseline([Parameter(Mandatory)][string]$SlotRoot, [Parameter(Mandatory)]$Baseline) {
    Assert-PoolBaselineSlotPath $SlotRoot $Baseline.SteamGamePath
    $receipt = [IO.Path]::Combine($SlotRoot,'baseline.json')
    Assert-PoolRegularPath $receipt
    if ([IO.File]::Exists([IO.Path]::Combine($SlotRoot,'sync-pending.json')) -or ![IO.File]::Exists($receipt)) {
        throw "Updating: slot synchronization is pending: $SlotRoot"
    }
    $saved = [IO.File]::ReadAllText($receipt) | ConvertFrom-Json -ErrorAction Stop
    if ($saved.BuildId -ne $Baseline.BuildId -or $saved.Fingerprint -ne $Baseline.Fingerprint -or
        $saved.SteamGamePath -ne $Baseline.SteamGamePath -or $saved.ExeSha256 -ne $Baseline.ExeSha256) {
        throw "Updating: slot baseline differs from Steam: $SlotRoot"
    }
    Assert-PoolSnapshotFiles ([IO.Path]::Combine($SlotRoot,'game')) $Baseline
}

function Write-PoolSyncDocument([string]$Path, $Document, [int]$Depth = 7) {
    Assert-PoolRegularPath $Path
    $tmp = $Path + '.' + [guid]::NewGuid().ToString('N') + '.new'
    $buffer = [Text.Encoding]::UTF8.GetBytes(($Document | ConvertTo-Json -Depth $Depth -Compress -ErrorAction Stop))
    $stream = [IO.File]::Open($tmp,'CreateNew','Write','None')
    try { $stream.Write($buffer,0,$buffer.Length); $stream.Flush($true) }
    finally { $stream.Dispose() }
    if ([IO.File]::Exists($Path)) { [IO.File]::Replace($tmp,$Path,[System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($tmp,$Path) }
}

function Sync-PoolSlotBaseline {
    param([Parameter(Mandatory)][string]$SlotRoot, [Parameter(Mandatory)]$Baseline,
          [ValidateRange(0,9223372036854775807)][long]$ReserveBytes=3GB,
          [switch]$QuarantineUnexpected)
    # 调用者持有池锁、槽维护锁，并已完成所选维护模式的进程核验。
    Assert-PoolBaselineSlotPath $SlotRoot $Baseline.SteamGamePath
    Assert-PoolSteamBaselineCurrent $Baseline
    $game = [IO.Path]::Combine($SlotRoot,'game')
    $receipt = [IO.Path]::Combine($SlotRoot,'baseline.json')
    $pending = [IO.Path]::Combine($SlotRoot,'sync-pending.json')
    $stage = [IO.Path]::Combine($SlotRoot,'sync-file.part')
    foreach ($managed in @($game,$receipt,$pending,$stage)) { Assert-PoolRegularPath $managed }
    $actual = if ([IO.Directory]::Exists($game)) { Get-PoolInventory $game } else { @{} }
    $saved = if ([IO.File]::Exists($receipt)) { [IO.File]::ReadAllText($receipt) | ConvertFrom-Json -ErrorAction Stop }
    $journal = if ([IO.File]::Exists($pending)) { [IO.File]::ReadAllText($pending) | ConvertFrom-Json -ErrorAction Stop }
    if ($saved -and $saved.Fingerprint -notmatch '^[A-Fa-f0-9]{64}$') { throw "ResetFailure: unknown baseline receipt at $receipt" }
    if ($journal -and $journal.Format -ne 'pool-sync-1') { throw "ResetFailure: unknown synchronization journal at $pending" }
    if (!$saved -and !$journal -and $actual.Count) { throw "ResetFailure: game directory has unowned files: $game" }
    if (!$journal -and [IO.File]::Exists($stage)) { throw "ResetFailure: unowned staging file at $stage" }
    $wanted = @{}
    foreach ($f in $Baseline.Files) {
        # 所有目标路径都从当前源清单派生，恢复记录只用于比对摘要。
        $target = [IO.Path]::GetFullPath([IO.Path]::Combine($game,$f.Path))
        if (!$target.StartsWith($game+'\',[StringComparison]::OrdinalIgnoreCase) -or $f.Path.Contains(':') -or $f.Path.Contains('..')) {
            throw "ResetFailure: invalid baseline relative path $($f.Path)"
        }
        $wanted.Add($f.Path,$f)
    }
    $known = @{}
    if ($saved) { foreach ($f in $saved.Files) { $known[$f.Path+'|'+$f.Sha256]=$true } }
    if ($journal) { foreach ($key in $journal.Known) { $known[$key]=$true } }
    $hashes = @{}
    $retire = [Collections.Generic.List[object]]::new()
    $actualPaths = [string[]]@($actual.Keys)
    $actualDigests = @()
    if ($actualPaths.Length) {
        Initialize-HarnessNative
        $actualDigests = [RathPool.NativeFiles]::HashFiles($game, $actualPaths)
    }
    foreach ($digest in $actualDigests) {
        $key = $digest.Path
        $hash = $digest.Sha256
        $owned = $known.ContainsKey($key+'|'+$hash)
        if (!$owned -and !($saved -and $QuarantineUnexpected)) { throw "ResetFailure: unrecognized slot content preserved: $key" }
        if (!$owned -or !$wanted.ContainsKey($key)) {
            $retire.Add([pscustomobject]@{ Path=$key; Sha256=$hash; Blob=[guid]::NewGuid().ToString('N')+'.retired' })
        } else { $hashes.Add($key,$hash) }
    }
    $missingBytes = 0L
    $largest = 0L
    foreach ($f in $Baseline.Files) {
        if ($hashes[$f.Path] -ne $f.Sha256) {
            $growth = [long]$f.Length
            if ($hashes.ContainsKey($f.Path)) { $growth -= $actual[$f.Path].Length }
            $missingBytes += [Math]::Max(0L,$growth)
            $largest = [Math]::Max($largest,[long]$f.Length)
        }
    }
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($SlotRoot))
    if (!$drive.IsReady -or $drive.AvailableFreeSpace -lt ($ReserveBytes+$missingBytes+$largest+16MB)) {
        throw "Disk: insufficient space for slot growth, one staged file and reserve: $SlotRoot"
    }
    if (!$journal -and !$retire.Count -and $saved -and $saved.Fingerprint -eq $Baseline.Fingerprint -and $actual.Count -eq $wanted.Count -and !$largest) {
        Assert-PoolSlotBaseline $SlotRoot $Baseline
        return
    }
    [void][IO.Directory]::CreateDirectory($SlotRoot)
    foreach ($f in $Baseline.Files) { $known[$f.Path+'|'+$f.Sha256]=$true }
    Write-PoolSyncDocument $pending ([ordered]@{ Format='pool-sync-1'; BuildId=$Baseline.BuildId; Target=$Baseline.Fingerprint; Known=@($known.Keys) })
    [void][IO.Directory]::CreateDirectory($game)
    $archive = [IO.Path]::Combine($SlotRoot,'sync-recovery',[guid]::NewGuid().ToString('N'))
    Assert-PoolRegularPath $archive
    if ([IO.File]::Exists($stage)) {
        [void][IO.Directory]::CreateDirectory($archive)
        [IO.File]::Move($stage,[IO.Path]::Combine($archive,'interrupted.part'))
    }
    if ($retire.Count) {
        [void][IO.Directory]::CreateDirectory($archive)
        # 逐文件隔离，先保存原路径与摘要，后移动；不产生可启动的第四个目录。
        Write-PoolSyncDocument ([IO.Path]::Combine($archive,'recovery-index.json')) @{ Files=$retire.ToArray() }
        foreach ($old in $retire) {
            [IO.File]::Move($actual[$old.Path].FullName,[IO.Path]::Combine($archive,$old.Blob))
        }
    }
    foreach ($f in $Baseline.Files) {
        if ($hashes[$f.Path] -eq $f.Sha256) { continue }
        if ($drive.AvailableFreeSpace -lt ($ReserveBytes+[long]$f.Length+16MB)) { throw 'Disk: free space changed during synchronization' }
        $target = [IO.Path]::Combine($game,$f.Path)
        $source = [IO.Path]::Combine($Baseline.SteamGamePath,$f.Path)
        $parentDir = [IO.Path]::GetDirectoryName($target)
        Assert-PoolRegularPath $parentDir
        [void][IO.Directory]::CreateDirectory($parentDir)
        [IO.File]::Copy($source,$stage,$false)
        if ((Get-PoolFileDigest $stage) -ne $f.Sha256) { throw "Updating: source changed during staging: $($f.Path)" }
        if ($hashes.ContainsKey($f.Path)) { [IO.File]::Replace($stage,$target,[System.Management.Automation.Language.NullString]::Value) }
        else { [IO.File]::Move($stage,$target) }
    }
    Assert-PoolSnapshotFiles $game $Baseline
    Assert-PoolSteamBaselineCurrent $Baseline
    Write-PoolSyncDocument $receipt $Baseline
    # 保留完成的事务记录。票据文件发布且事务移出后，调度器才可见到此基线。
    [void][IO.Directory]::CreateDirectory($archive)
    [IO.File]::Move($pending,[IO.Path]::Combine($archive,'sync-completed.json'))
}

# 读取游戏池槽位上限与并发上限；优先读取池内配置，其次回退到本机脱机副本，默认 1 槽 / 1 并发（夹具池未显式配置时沿用 3 槽）。
function Get-PoolCapacityPolicy([string]$PoolRoot = '') {
    $isFixture = $false
    if (-not [string]::IsNullOrWhiteSpace($PoolRoot) -and (Get-Command Get-PoolFixtureRoot -ErrorAction SilentlyContinue)) {
        try { $isFixture = [bool](Get-PoolFixtureRoot $PoolRoot) } catch { }
    }
    $slotCount = if ($isFixture) { 3 } else { 1 }
    $maxConcurrency = 1
    $staleSlotRecovery = 'Manual'
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($PoolRoot)) {
        $candidates += (Join-Path $PoolRoot 'pool-capacity.json')
    }
    if (-not $isFixture) {
        try {
            $recordsRoot = Get-HarnessRecordsRoot
            if (-not [string]::IsNullOrWhiteSpace($recordsRoot)) {
                $candidates += (Join-Path $recordsRoot 'pool-capacity.json')
            }
        } catch { }
    }
    foreach ($path in $candidates) {
        if ([IO.File]::Exists($path)) {
            try {
                $raw = [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8) | ConvertFrom-Json
                if ($raw.PSObject.Properties['slotCount'] -and $raw.slotCount -ge 1 -and $raw.slotCount -le 16) {
                    $slotCount = [int]$raw.slotCount
                }
                if ($raw.PSObject.Properties['maxConcurrency'] -and $raw.maxConcurrency -ge 1 -and $raw.maxConcurrency -le $slotCount) {
                    $maxConcurrency = [int]$raw.maxConcurrency
                } elseif ($maxConcurrency -gt $slotCount) {
                    $maxConcurrency = $slotCount
                }
                $staleSlotRecovery = 'Manual'
                if ($raw.PSObject.Properties['staleSlotRecovery'] -and [string]$raw.staleSlotRecovery -in @('Manual','AutoRecover')) {
                    $staleSlotRecovery = [string]$raw.staleSlotRecovery
                }
                break
            } catch { }
        }
    }
    if (-not $staleSlotRecovery) { $staleSlotRecovery = 'Manual' }
    return [pscustomobject]@{ SlotCount = $slotCount; MaxConcurrency = $maxConcurrency; StaleSlotRecovery = $staleSlotRecovery }
}

# 更新游戏池槽位上限、并发上限与异常中断恢复策略，禁止缩容到存在活动或隔离槽位的范围之外。
function Set-PoolCapacityPolicy([string]$PoolRoot, [int]$SlotCount, [int]$MaxConcurrency, [string]$StaleSlotRecovery = '') {
    if ($SlotCount -lt 1 -or $SlotCount -gt 16) {
        throw "[PoolConfig] 槽位上限必须为 1 至 16，当前输入：$SlotCount。"
    }
    if ($MaxConcurrency -lt 1 -or $MaxConcurrency -gt $SlotCount) {
        throw "[PoolConfig] 并发上限必须为 1 至当前槽位上限（$SlotCount），当前输入：$MaxConcurrency。"
    }
    $gate = $null
    if (-not [string]::IsNullOrWhiteSpace($PoolRoot) -and [IO.Directory]::Exists($PoolRoot)) {
        $gate = Open-PoolLeaseLock (Join-Path $PoolRoot 'pool.lock')
        if (-not $gate) { throw '[Occupied] 游戏池正忙，无法同时修改容量配置，请稍后重试。' }
    }
    try {
        $current = Get-PoolCapacityPolicy $PoolRoot
        $resolvedRecovery = if ([string]::IsNullOrWhiteSpace($StaleSlotRecovery)) {
            $current.StaleSlotRecovery
        } elseif ($StaleSlotRecovery -in @('Manual','AutoRecover')) {
            $StaleSlotRecovery
        } else {
            throw "[PoolConfig] 异常中断槽位恢复策略必须为 Manual 或 AutoRecover，当前输入：$StaleSlotRecovery。"
        }
        if ($SlotCount -lt 16 -and -not [string]::IsNullOrWhiteSpace($PoolRoot) -and [IO.Directory]::Exists($PoolRoot)) {
            foreach ($n in ($SlotCount + 1)..16) {
                $slotDir = Join-Path $PoolRoot "slot-$n"
                $leasePath = Join-Path $slotDir 'lease.json'
                if ([IO.File]::Exists($leasePath)) {
                    $rec = Get-PoolSlotRecord $slotDir
                    if ($rec.Status -notin 'Ready','Uninitialized') {
                        throw "[PoolConfig] 槽位 $n 当前状态为 $($rec.Status)，请先复位后再调小槽位上限。"
                    }
                }
            }
        }
        $payloadObj = [ordered]@{
            schema = 1
            slotCount = $SlotCount
            maxConcurrency = $MaxConcurrency
            staleSlotRecovery = $resolvedRecovery
            updatedAtUtc = [DateTime]::UtcNow.ToString('o')
        }
        if (-not [string]::IsNullOrWhiteSpace($PoolRoot)) {
            [void][IO.Directory]::CreateDirectory($PoolRoot)
            Write-PoolLeaseRecord (Join-Path $PoolRoot 'pool-capacity.json') $payloadObj
        }
        try {
            $recordsRoot = Get-HarnessRecordsRoot
            if (-not [string]::IsNullOrWhiteSpace($recordsRoot)) {
                [void][IO.Directory]::CreateDirectory($recordsRoot)
                Write-PoolLeaseRecord (Join-Path $recordsRoot 'pool-capacity.json') $payloadObj
            }
        } catch { }
        return [pscustomobject]@{ SlotCount = $SlotCount; MaxConcurrency = $MaxConcurrency; StaleSlotRecovery = $resolvedRecovery }
    } finally {
        if ($gate) { $gate.Dispose() }
    }
}
