[CmdletBinding()]
param(
    [switch]$SelfContained,
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$projectPath = Join-Path $repoRoot 'src\Harness.Panel\Harness.Panel.csproj'
if (-not [IO.File]::Exists($projectPath)) {
    throw "未找到面板项目：$projectPath"
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $folderName = if ($SelfContained) { 'panel-release-self-contained' } else { 'panel-release' }
    $OutputDirectory = Join-Path $repoRoot ("bin\$folderName")
} else {
    $OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\')

. (Join-Path $repoRoot 'launcher\lib\HarnessStorage.ps1')
Assert-HarnessStoragePath $OutputDirectory
if ([IO.File]::Exists($OutputDirectory)) {
    throw "发布目标路径已被文件占用：$OutputDirectory"
}
$exeName = 'RimWorldAutoTestHarness.Panel.exe'
if ([IO.Directory]::Exists($OutputDirectory) -and
    @(Get-ChildItem -LiteralPath $OutputDirectory -Force | Where-Object { $_.Name -cne $exeName -or $_.PSIsContainer }).Count) {
    throw '发布目录包含其他内容，请选择专用目录；不会删除无关文件。'
}

$stageId = [guid]::NewGuid().ToString('N')
$stageRoot = Join-Path $repoRoot ("bin\.publish-staging\$stageId")
$publishStage = Join-Path $stageRoot 'publish'
$objStage = Join-Path $stageRoot 'obj'
[void][IO.Directory]::CreateDirectory($publishStage)
[void][IO.Directory]::CreateDirectory($objStage)

$modeLabel = if ($SelfContained) { '自包含单文件（免装 .NET 运行时）' } else { '框架依赖单文件（需 .NET 10 / ASP.NET Core 10 运行时）' }
Write-Host "========================================"
Write-Host "RimWorld AutoTest Harness 面板单文件发布"
Write-Host "模式：$modeLabel"
Write-Host "目标平台：$Runtime"
Write-Host "输出目录：$OutputDirectory"
Write-Host "========================================"

$publishArgs = @(
    'publish', $projectPath,
    '--configuration', 'Release',
    '--runtime', $Runtime,
    $(if ($SelfContained) { '--self-contained' } else { '--no-self-contained' }),
    "-p:SelfContained=$(if ($SelfContained) { 'true' } else { 'false' })",
    '--output', $publishStage,
    '-p:PublishSingleFile=true',
    # 面板仅使用 Kestrel 本地回环监听，不需要 IIS 进程内托管模块（避免附带 aspnetcorev2_inprocess.dll）。
    '-p:AspNetCoreHostingModel=OutOfProcess',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-p:AllowedReferenceRelatedFileExtensions=none',
    '-p:UseAppHost=true',
    # 保留 SDK 对项目内 obj 目录的默认排除，同时隔离编译输出与还原清单，避免污染 bin\panel。
    "-p:OutputPath=$objStage\bin/",
    '--artifacts-path', $objStage,
    '-p:IncludeProjectNameInArtifactsPaths=true'
)
if ($SelfContained) {
    # 自包含模式将原生运行库一并压缩打包进单文件，确保拷贝单个 .exe 即可在未装 .NET 运行时的机器直接运行。
    $publishArgs += '-p:EnableCompressionInSingleFile=true'
    $publishArgs += '-p:IncludeNativeLibrariesForSelfExtract=true'
}

$published = $false
try {
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        if ($SelfContained) {
            throw "自包含单文件发布失败（退出码 $LASTEXITCODE）。若当前离线或缺少 $Runtime 运行时包，请联网还原或去掉 -SelfContained 发布框架依赖单文件。"
        }
        throw "框架依赖单文件发布失败（退出码 $LASTEXITCODE）。"
    }

    $exeName = 'RimWorldAutoTestHarness.Panel.exe'
    $stagedExe = Join-Path $publishStage $exeName
    if (-not [IO.File]::Exists($stagedExe)) {
        throw "暂存输出中未找到目标可执行文件：$stagedExe"
    }

    $entries = @(Get-ChildItem -LiteralPath $publishStage -Force)
    if ($entries.Count -ne 1 -or $entries[0].Name -ne $exeName -or $entries[0].PSIsContainer) {
        $names = ($entries | ForEach-Object Name) -join ', '
        throw "单文件发布校验失败：暂存目录包含多余文件（$names）。"
    }

    $targetExe = Join-Path $OutputDirectory $exeName
    $backupExe = $null
    [void][IO.Directory]::CreateDirectory($OutputDirectory)
    try {
        if ([IO.File]::Exists($targetExe)) {
            $backupExe = Join-Path $stageRoot ($exeName + '.previous')
            [IO.File]::Move($targetExe, $backupExe)
        }
        # 只替换本程序的文件，不递归清理用户指定的目录。
        [IO.File]::Copy($stagedExe, $targetExe, $false)
        $published = $true
    }
    catch {
        if ($backupExe -and [IO.File]::Exists($backupExe) -and -not [IO.File]::Exists($targetExe)) {
            try { [IO.File]::Move($backupExe, $targetExe) } catch { }
        }
        throw
    }

    $info = [IO.FileInfo]::new($targetExe)
    $sizeMb = [Math]::Round($info.Length / 1MB, 2)
    Write-Host ""
    Write-Host "[OK] 单文件面板已发布：$targetExe"
    Write-Host "     文件大小：$sizeMb MiB（$($info.Length) 字节）"
    Write-Host "     使用方式：直接双击运行即可自动打开本地浏览器；也可传 --no-browser、--port <端口> 或 --repo <仓库目录>。"
}
finally {
    if ($published -and [IO.Directory]::Exists($stageRoot)) {
        Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
