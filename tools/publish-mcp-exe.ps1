[CmdletBinding()]
param(
    [switch]$SelfContained,
    [ValidateSet('win-x64','win-arm64')][string]$Runtime = 'win-x64',
    [string]$OutputDirectory = ''
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
$bin = Join-Path $repo 'bin'
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $bin $(if ($SelfContained) { 'mcp-release-self-contained' } else { 'mcp-release' })
}
$OutputDirectory = [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)).TrimEnd('\')
if (-not $OutputDirectory.StartsWith($bin + '\',[StringComparison]::OrdinalIgnoreCase)) { throw '单文件发布目录必须位于仓库 bin 子目录。' }
Assert-HarnessStoragePath $OutputDirectory
$exeName = 'RimWorldAutoTestHarness.Mcp.exe'
if (Test-Path -LiteralPath $OutputDirectory) {
    if (-not [IO.Directory]::Exists($OutputDirectory)) { throw '发布目标已被文件占用。' }
    if (@(Get-ChildItem -LiteralPath $OutputDirectory -Force | Where-Object { $_.Name -cne $exeName -or $_.PSIsContainer }).Count) {
        throw '发布目录包含其他内容，请选择专用目录；不会删除无关文件。'
    }
}
$stageRoot = Join-Path $bin ('.publish-staging/' + [guid]::NewGuid().ToString('N'))
Assert-HarnessStoragePath $stageRoot
$publishStage = Join-Path $stageRoot 'publish'
[void][IO.Directory]::CreateDirectory($publishStage)
$publishArgs = @(
    'publish', (Join-Path $repo 'src/Harness.Mcp/Harness.Mcp.csproj'), '-c','Release','-r',$Runtime,
    $(if ($SelfContained) { '--self-contained' } else { '--no-self-contained' }),
    "-p:SelfContained=$($SelfContained.IsPresent.ToString().ToLowerInvariant())",
    '--output',$publishStage,'--artifacts-path',(Join-Path $stageRoot 'artifacts'),
    '-p:PublishSingleFile=true','-p:DebugType=None','-p:DebugSymbols=false',
    '-p:AllowedReferenceRelatedFileExtensions=none','-p:UseAppHost=true',
    "-p:OutputPath=$(Join-Path $stageRoot 'compile')"
)
if ($SelfContained) { $publishArgs += '-p:EnableCompressionInSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true' }
$published = $false
try {
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "MCP 单文件发布失败，退出码 $LASTEXITCODE；暂存内容保留在 $stageRoot" }
    $entries = @(Get-ChildItem -LiteralPath $publishStage -Force)
    if ($entries.Count -ne 1 -or $entries[0].Name -cne $exeName -or $entries[0].PSIsContainer) { throw '发布结果不是单个 MCP exe。' }
    Assert-HarnessStoragePath $OutputDirectory
    [void][IO.Directory]::CreateDirectory($OutputDirectory)
    $target = Join-Path $OutputDirectory $exeName
    Assert-HarnessStoragePath $target
    # 同盘原子替换只触及 MCP 自己的文件，失败时由系统保留原可执行文件。
    if ([IO.File]::Exists($target)) { [IO.File]::Replace($entries[0].FullName,$target,(Join-Path $stageRoot 'previous.exe')) }
    else { [IO.File]::Move($entries[0].FullName,$target) }
    $published = $true
    $size = [IO.FileInfo]::new($target).Length
    Write-Host "[OK] MCP 单文件：$target ($size 字节；$([Math]::Round($size / 1MB,2)) MiB)"
    Write-Host '由 MCP 客户端以 stdio 启动；使用 --repo 指向 Harness 仓库。框架依赖版本需要 .NET 10。'
}
finally {
    if ($published) {
        $safeRoot = [IO.Path]::GetFullPath((Join-Path $bin '.publish-staging')) + '\'
        if (-not $stageRoot.StartsWith($safeRoot,[StringComparison]::OrdinalIgnoreCase)) { throw '暂存目录超出允许清理范围。' }
        Assert-HarnessStoragePath $stageRoot
        Remove-Item -LiteralPath $stageRoot -Recurse -Force
    }
}
