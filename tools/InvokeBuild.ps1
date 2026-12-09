[CmdletBinding()]
param([switch]$BuildVerbose)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'BuildPaths.ps1')
$scope = if ($env:RATH_BUILD_SCOPE) { $env:RATH_BUILD_SCOPE.ToLowerInvariant() } else { 'full' }
$cacheLock = $null
$stage = $null
$publishAttempted = $false
try {
    if ($scope -notin @('full', 'runtime')) { throw 'RATH_BUILD_SCOPE must be full or runtime.' }
    if ($scope -eq 'runtime' -and -not $env:RATH_BUILD_STAGE_ID) { throw 'Runtime builds require RATH_BUILD_STAGE_ID; partial publishing is not supported.' }
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet not found. Install .NET SDK.' }
    if ($env:RATH_BUILD_STAGE_ID) {
        . (Join-Path $repoRoot 'launcher\lib\HarnessStorage.ps1')
        $stage = Get-HarnessBuildStagePath -StageId $env:RATH_BUILD_STAGE_ID
        $cache = Get-HarnessTaskRoot -Name 'build-cache'
        $cacheSafetyRoot = $cache
    } else {
        $stage = Join-Path $repoRoot ('bin\.build-staging\' + [guid]::NewGuid().ToString('N'))
        $cache = Join-Path $repoRoot 'bin\.build-cache'
        $cacheSafetyRoot = $repoRoot
    }
    Assert-SafeBuildPath $cache $cacheSafetyRoot
    $lockPath = $cache + '.lock'
    Assert-SafeBuildPath $lockPath ([IO.Path]::GetDirectoryName($cache))
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($cache))
    # 同一缓存只容许一轮写入；项目并行由单个 MSBuild 依赖图负责。
    try { $cacheLock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch { throw "Build cache is in use or unavailable: $lockPath. $($_.Exception.Message)" }
    $activeBuild = Join-Path $cache '.build-in-progress'
    if (Test-Path -LiteralPath $activeBuild) {
        throw "An interrupted build may still own this cache. Verify its process tree before removing $activeBuild or the cache."
    }
    & (Join-Path $PSScriptRoot 'BuildArtifacts.ps1') -Mode Prepare -StagingRoot $stage -Scope $scope
    if ($LASTEXITCODE -ne 0) { throw 'Build staging preparation failed.' }
    [void][IO.Directory]::CreateDirectory($cache)
    $verbosity = if ($BuildVerbose) { 'normal' } else { 'minimal' }
    Write-Host "Building Harness ($scope, $verbosity, up to 4 parallel projects)."
    Write-Host "Incremental cache: $cache"
    $buildArguments = @('build', (Join-Path $PSScriptRoot "build-$scope.slnf"),
        '--configuration', 'Release', '--verbosity', $verbosity,
        '--artifacts-path', $cache, '-maxcpucount:4', '-nodeReuse:false')
    if ($env:RIMWORLD_DIR) { $buildArguments += "-p:RimWorldDir=$($env:RIMWORLD_DIR)" }
    # 强制终止宿主时保留标记，防止残留 dotnet 进程与下一轮同时写缓存。
    [IO.File]::WriteAllText($activeBuild, (@{ Pid = $PID; StartedAt = [DateTimeOffset]::Now.ToString('o') } | ConvertTo-Json))
    & dotnet @buildArguments
    $buildExit = $LASTEXITCODE
    Remove-Item -LiteralPath $activeBuild
    if ($buildExit -ne 0) { throw "dotnet build failed with exit code $buildExit." }
    Assert-SafeBuildPath $cache $cacheSafetyRoot
    $projects = [ordered]@{
        core = 'Harness.Core'; controller = 'Harness.Controller'
        nonactivatinglauncher = 'NonActivatingProcessLauncher'; offlinehook = 'OfflineStartupHook'
    }
    if ($scope -eq 'full') {
        $projects.automation = 'Harness.Automation'
        $projects.mcp = 'Harness.Mcp'
        $projects.panel = 'Harness.Panel'
        $projects.hiddenhost = 'HiddenWindowHost'
    }
    # 发布只移动本轮快照，绝不移动缓存；锁覆盖编译、校验和快照全过程。
    foreach ($entry in $projects.GetEnumerator()) {
        $source = Join-Path $cache ("bin\{0}\release" -f $entry.Value)
        if (-not (Test-Path -LiteralPath $source -PathType Container)) { throw "Build output is missing: $source" }
        Copy-Item -LiteralPath $source -Destination (Join-Path $stage $entry.Key) -Recurse
        Write-Host "[$($entry.Value)] [OK]"
    }
    $mode = if ($env:RATH_BUILD_STAGE_ID) { 'Validate' } else { 'Publish' }
    $publishAttempted = $mode -eq 'Publish'
    & (Join-Path $PSScriptRoot 'BuildArtifacts.ps1') -Mode $mode -StagingRoot $stage -Scope $scope
    if ($LASTEXITCODE -ne 0) { throw "Build artifact $mode failed." }
    Write-Host 'Harness build succeeded.'
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    if ($publishAttempted) {
        [Console]::Error.WriteLine('Publishing failed. Review the rollback status and recovery paths above.')
    } else {
        [Console]::Error.WriteLine('Build failed before publishing; previous published outputs remain untouched.')
    }
    if ($stage) { [Console]::Error.WriteLine("Failed build staging and any recovery backups: $stage") }
    exit 1
} finally {
    if ($null -ne $cacheLock) { $cacheLock.Dispose() }
}
