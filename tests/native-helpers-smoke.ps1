[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'launcher\lib\HarnessStorage.ps1')
$config = Get-HarnessStorageConfiguration
if ($config.PSObject.Properties['Mode'] -and $config.Mode -eq 'LocalDirectory') {
    throw '[Storage] 此测试需要已绑定的测试盘，不接受环境变量目录。'
}
$runsRoot = Get-HarnessRunsRoot
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
Assert-HarnessDataOutputPath $OutputDirectory $runsRoot
if ([IO.Directory]::Exists($OutputDirectory) -or [IO.File]::Exists($OutputDirectory)) {
    throw "测试输出目录已存在：$OutputDirectory"
}
Assert-HarnessStorageWritable $OutputDirectory
[void][IO.Directory]::CreateDirectory($OutputDirectory)

$checks = [Collections.Generic.List[string]]::new()
function Check([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "FAIL: $Name" }
    $checks.Add($Name)
    Write-Host "PASS: $Name"
}
function Reject([scriptblock]$Action, [string]$Name) {
    $rejected = $false
    try { $null = & $Action } catch { $rejected = $true }
    Check $rejected $Name
}
function Make-Directory([string]$Path) { [void][IO.Directory]::CreateDirectory($Path) }

Initialize-HarnessNative
$assemblyPath = [IO.Path]::GetFullPath((Join-Path $repo 'bin\nonactivatinglauncher\NonActivatingProcessLauncher.exe'))
foreach ($name in @('RathPool.NativeFiles', 'RathPool.WindowsJob', 'RathPool.BootClock', 'RathPool.WindowsVolume', 'RimWorldAutoTestHarness.NonActivatingProcessLauncher.WindowsProcessLaunch')) {
    $type = $name -as [type]
    Check ($null -ne $type -and $type.Assembly.Location -ieq $assemblyPath) "$name loaded from published executable"
}
$volume = [RathPool.WindowsVolume]::GetVolumeId([IO.Path]::GetPathRoot($config.DataRoot))
Check ($volume -eq $config.VolumeId -and $volume -eq (Get-HarnessVolumeId $config.DataRoot)) 'native volume ID matches bound storage'
$bootId = [guid]::Empty
$bootResult = [guid]::TryParse([RathPool.WindowsJob]::BootId(), [ref]$bootId)
$times = [RathPool.BootClock]::SampleTimes()
Check ($bootResult -and $bootId -ne [guid]::Empty -and $times.Length -eq 6 -and $times[0] -gt 0 -and $times[3] -ge $times[2]) 'WindowsJob and BootClock native queries succeed'
Check ([RathPool.BootClock]::SystemVolumeId() -ne [guid]::Empty) 'BootClock system volume ID succeeds'

$source = Join-Path $OutputDirectory 'source'
$destination = Join-Path $OutputDirectory 'destination'
Make-Directory (Join-Path $source 'nested')
Make-Directory $destination
[IO.File]::WriteAllBytes((Join-Path $source 'empty.bin'), [byte[]]@())
[IO.File]::WriteAllBytes((Join-Path $source 'nested\binary.bin'), [byte[]]@(0, 1, 2, 127, 128, 255))
[IO.File]::WriteAllText((Join-Path $source 'text.txt'), 'native helper fixture', [Text.UTF8Encoding]::new($false))
$paths = [string[]]@('text.txt', 'empty.bin', 'nested\binary.bin')
$empty = @([RathPool.NativeFiles]::HashFiles($source, [string[]]@()))
Check ($empty.Count -eq 0) 'empty hash batch returns no results'
$hashes = @([RathPool.NativeFiles]::HashFiles($source, $paths))
Check ($hashes.Count -eq $paths.Length) 'hash batch returns every result'
for ($i = 0; $i -lt $paths.Length; $i++) {
    $sourceFile = Join-Path $source $paths[$i]
    $item = [IO.FileInfo]::new($sourceFile)
    Check ($hashes[$i].Path -ceq $paths[$i] -and $hashes[$i].Length -eq $item.Length -and
        $hashes[$i].UtcTicks -eq $item.LastWriteTimeUtc.Ticks -and $hashes[$i].Sha256 -ceq (Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash) "hash order, metadata and SHA-256: $($paths[$i])"
}
$copied = @([RathPool.NativeFiles]::CopyFiles($source, $destination, $paths))
Check ($copied.Count -eq $paths.Length) 'copy batch returns every receipt'
for ($i = 0; $i -lt $paths.Length; $i++) {
    $target = Join-Path $destination $paths[$i]
    $sourceBytes = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $source $paths[$i])))
    $targetBytes = [Convert]::ToBase64String([IO.File]::ReadAllBytes($target))
    Check ($copied[$i].Path -ceq $paths[$i] -and $copied[$i].Length -eq $hashes[$i].Length -and
        $copied[$i].UtcTicks -eq $hashes[$i].UtcTicks -and $copied[$i].Sha256 -ceq $hashes[$i].Sha256 -and
        $sourceBytes -ceq $targetBytes) "copy receipt and target bytes: $($paths[$i])"
}
Reject { [RathPool.NativeFiles]::CopyFiles($source, $destination, [string[]]@('text.txt')) } 'copy refuses existing destination'
Check ([IO.File]::ReadAllText((Join-Path $destination 'text.txt')) -ceq 'native helper fixture') 'existing destination is preserved'
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'outside.bin'), 'outside source root')
$traversalParent = Join-Path $OutputDirectory 'traversal-parent'
Make-Directory $traversalParent
Reject { [RathPool.NativeFiles]::HashFiles($source, [string[]]@('..\outside.bin')) } 'hash refuses parent traversal'
Reject { [RathPool.NativeFiles]::CopyFiles($source, (Join-Path $traversalParent 'target'), [string[]]@('..\outside.bin')) } 'copy refuses parent traversal'
Check (-not [IO.File]::Exists((Join-Path $traversalParent 'outside.bin'))) 'traversal creates no escaped target'
Reject { [RathPool.NativeFiles]::HashFiles($source, [string[]]@('text.txt', 'TEXT.TXT')) } 'hash refuses duplicate paths ignoring case'
Reject { [RathPool.NativeFiles]::CopyFiles($source, (Join-Path $OutputDirectory 'duplicate-target'), [string[]]@('text.txt', 'TEXT.TXT')) } 'copy refuses duplicate paths ignoring case'
Check (-not [IO.File]::Exists((Join-Path $OutputDirectory 'duplicate-target\text.txt'))) 'duplicate batch is rejected before copying'

$links = [Collections.Generic.List[string]]::new()
try {
    $fileLink = Join-Path $source 'file-link.txt'
    # 叶路径同样必须先拒绝重解析点；用 junction 避免依赖管理员符号链接权限。
    [void](New-Item -ItemType Junction -Path $fileLink -Target (Join-Path $source 'nested') -ErrorAction Stop)
    $links.Add($fileLink)
    $directoryLink = Join-Path $source 'directory-link'
    [void](New-Item -ItemType Junction -Path $directoryLink -Target (Join-Path $source 'nested') -ErrorAction Stop)
    $links.Add($directoryLink)
    $targetLink = Join-Path $OutputDirectory 'target-link'
    $targetReal = Join-Path $OutputDirectory 'target-real'
    Make-Directory $targetReal
    [void](New-Item -ItemType Junction -Path $targetLink -Target $targetReal -ErrorAction Stop)
    $links.Add($targetLink)
    Reject { [RathPool.NativeFiles]::HashFiles($source, [string[]]@('file-link.txt')) } 'hash refuses a source leaf reparse point'
    Reject { [RathPool.NativeFiles]::CopyFiles($source, (Join-Path $OutputDirectory 'file-link-target'), [string[]]@('file-link.txt')) } 'copy refuses a source leaf reparse point'
    Reject { [RathPool.NativeFiles]::HashFiles($source, [string[]]@('directory-link\binary.bin')) } 'hash refuses a source directory junction'
    Reject { [RathPool.NativeFiles]::CopyFiles($source, (Join-Path $OutputDirectory 'directory-link-target'), [string[]]@('directory-link\binary.bin')) } 'copy refuses a source directory junction'
    Reject { [RathPool.NativeFiles]::CopyFiles($source, (Join-Path $targetLink 'subdir'), [string[]]@('text.txt')) } 'copy refuses a target ancestor junction'
    Check (-not [IO.File]::Exists((Join-Path $targetReal 'subdir\text.txt'))) 'junction target receives no copied file'
} finally {
    foreach ($link in $links) { if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link) } }
}

$locked = [IO.File]::Open((Join-Path $source 'text.txt'), [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::None)
try {
    Reject { [RathPool.NativeFiles]::HashFiles($source, [string[]]@('text.txt')) } 'hash refuses source held by a writer'
    Reject { [RathPool.NativeFiles]::CopyFiles($source, (Join-Path $OutputDirectory 'locked-target'), [string[]]@('text.txt')) } 'copy refuses source held by a writer'
} finally { $locked.Dispose() }

Write-Host "PASS native helpers ($($checks.Count) checks): $OutputDirectory"
