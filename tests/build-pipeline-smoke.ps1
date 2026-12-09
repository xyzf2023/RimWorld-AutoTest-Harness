#requires -Version 7
[CmdletBinding()]
param([string]$OutputDirectory = '')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
if (-not $OutputDirectory) { $OutputDirectory = Join-Path (Get-HarnessTaskRoot 'build-pipeline') ([guid]::NewGuid().ToString('N')) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
Assert-HarnessDataOutputPath $OutputDirectory (Get-HarnessRunsRoot)
Assert-HarnessStoragePath $OutputDirectory
if (Test-Path -LiteralPath $OutputDirectory) { throw '构建回归需要新的空目录。' }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$fixture = Join-Path $OutputDirectory 'repo [构建]'
$checks = [Collections.Generic.List[string]]::new()
$previousEnvironment = @{}
foreach ($name in @('RATH_DATA_ROOT','RATH_RECORDS_ROOT','RATH_BUILD_STAGE_ID','RATH_BUILD_STAGE_PATH','RATH_BUILD_SCOPE','RIMWORLD_DIR','TEMP','TMP')) {
    $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
}
function Check([bool]$Value, [string]$Name) {
    if (-not $Value) { throw "检查失败：$Name" }
    $checks.Add($Name)
    Write-Host "[PASS] $Name"
}
function Write-Fixture([string]$Path, [string]$Content) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path,$Content,[Text.UTF8Encoding]::new($false))
}
function Invoke-Build([string]$Name, [string[]]$Arguments = @('--no-pause'), [bool]$Success = $true, [string]$ExpectedError = '') {
    $log = Join-Path $OutputDirectory ($Name + '.log')
    & (Join-Path $fixture 'build.bat') @Arguments *> $log
    $code = $LASTEXITCODE
    Check (($code -eq 0) -eq $Success) "$Name 退出码符合预期（$code）"
    if ($ExpectedError) { Check ([IO.File]::ReadAllText($log) -match $ExpectedError) "$Name 失败原因符合预期" }
    return [IO.File]::ReadAllText($log)
}
function Invoke-Artifacts([string]$Name, [string]$Stage, [string]$Mode = 'Validate', [string]$Scope = 'full', [bool]$Success = $true, [string]$ExpectedError = '') {
    $log = Join-Path $OutputDirectory ($Name + '.log')
    & (Join-Path $PSHOME 'pwsh.exe') -NoProfile -File (Join-Path $fixture 'tools/BuildArtifacts.ps1') -Mode $Mode -StagingRoot $Stage -Scope $Scope *> $log
    Check (($LASTEXITCODE -eq 0) -eq $Success) "$Name 产物校验/发布符合预期"
    if ($ExpectedError) { Check ([IO.File]::ReadAllText($log) -match $ExpectedError) "$Name 失败原因符合预期" }
}
function Get-PublishedFingerprint {
    $roots = @('mod/RimWorldAutoTestHarness/1.7/Assemblies','bin/controller','bin/automation','bin/mcp','bin/panel','bin/hiddenhost','bin/nonactivatinglauncher','bin/offlinehook')
    return (@(foreach ($root in $roots) {
        Get-ChildItem -LiteralPath (Join-Path $fixture $root) -File -Recurse | Sort-Object FullName | ForEach-Object {
            $_.FullName.Substring($fixture.Length) + ':' + (Get-FileHash -LiteralPath $_.FullName).Hash
        }
    }) -join "`n")
}
function New-PublishStage([string]$Source) {
    $target = Join-Path $fixture ('bin/.build-staging/' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($target)
    Get-ChildItem -LiteralPath $Source -Force | Copy-Item -Destination $target -Recurse
    return $target
}
try {
    Initialize-HarnessNative
    $nativeAssembly = [RathPool.NativeFiles].Assembly
    foreach ($name in @('RathPool.WindowsJob','RathPool.BootClock','RathPool.WindowsVolume','RimWorldAutoTestHarness.NonActivatingProcessLauncher.WindowsProcessLaunch')) {
        Check ($null -ne $nativeAssembly.GetType($name, $false)) "预编译运行时程序集提供 $name"
    }
    foreach ($scope in @('full','runtime')) {
        $filter = Get-Content -LiteralPath (Join-Path $repo "tools/build-$scope.slnf") -Raw | ConvertFrom-Json
        Check ($filter.solution.projects -contains 'tools\NonActivatingProcessLauncher\NonActivatingProcessLauncher.csproj') "$scope 包含共用的预编译辅助程序集"
    }
    $env:TEMP = Join-Path $OutputDirectory 'temp'
    $env:TMP = $env:TEMP
    [void][IO.Directory]::CreateDirectory($env:TEMP)
    $env:RATH_DATA_ROOT = Join-Path $OutputDirectory 'data'
    $env:RATH_RECORDS_ROOT = $null
    $env:RATH_BUILD_STAGE_ID = $null
    $env:RATH_BUILD_STAGE_PATH = $null
    $env:RATH_BUILD_SCOPE = $null
    $env:RIMWORLD_DIR = $null
    foreach ($relative in @('build.bat','RimWorldAutoTestHarness.sln','tools/BuildArtifacts.ps1','tools/BuildPaths.ps1','tools/InvokeBuild.ps1','tools/InvokeIsolatedBuild.ps1','tools/build-full.slnf','tools/build-runtime.slnf','launcher/lib/HarnessStorage.ps1')) {
        $target = Join-Path $fixture $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Copy-Item -LiteralPath (Join-Path $repo $relative) -Destination $target
    }
    $assemblies = @{
        'Harness.Core'='RimWorldAutoTestHarness'; 'Harness.Controller'='RimWorldAutoTestHarness.Controller'
        'Harness.Automation'='RimWorldAutoTestHarness.Automation'; 'Harness.Mcp'='RimWorldAutoTestHarness.Mcp'
        'Harness.PlanTools'='RimWorldAutoTestHarness.PlanTools'
        'Harness.Panel'='RimWorldAutoTestHarness.Panel'; 'HiddenWindowHost'='HiddenWindowHost'
        'NonActivatingProcessLauncher'='NonActivatingProcessLauncher'; 'OfflineStartupHook'='RimWorldAutoTestHarness.OfflineStartupHook'
    }
    $fullFilter = Get-Content -LiteralPath (Join-Path $repo 'tools/build-full.slnf') -Raw | ConvertFrom-Json
    foreach ($relative in $fullFilter.solution.projects) {
        $name = [IO.Path]::GetFileNameWithoutExtension($relative)
        $application = $name -in @('Harness.Controller','Harness.Mcp','Harness.Panel','HiddenWindowHost','NonActivatingProcessLauncher')
        $project = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>' + $assemblies[$name] + '</AssemblyName><GenerateDocumentationFile>true</GenerateDocumentationFile><NoWarn>1591</NoWarn>'
        if ($application) { $project += '<OutputType>Exe</OutputType>' }
        $project += '</PropertyGroup>'
        if ($name -in @('Harness.Mcp','Harness.Panel')) { $project += '<ItemGroup><ProjectReference Include="../Harness.Automation/Harness.Automation.csproj" /></ItemGroup>' }
        if ($name -eq 'Harness.Automation') { $project += '<ItemGroup><ProjectReference Include="../Harness.PlanTools/Harness.PlanTools.csproj" /></ItemGroup>' }
        if ($name -eq 'Harness.Core') { $project += '<ItemGroup><None Update="ProbePolicies/*.xml;DeveloperActionPolicies/*.xml" CopyToOutputDirectory="PreserveNewest" /></ItemGroup>' }
        $project += '</Project>'
        $projectPath = Join-Path $fixture $relative
        Write-Fixture $projectPath $project
        $source = if ($application) { 'System.Console.WriteLine("TODO");' } else { 'public class Fixture { public const string Value = "TODO"; }' }
        Write-Fixture (Join-Path ([IO.Path]::GetDirectoryName($projectPath)) 'Fixture.cs') $source
    }
    Write-Fixture (Join-Path $fixture 'src/Harness.Core/ProbePolicies/Core.xml') '<TODO />'
    Write-Fixture (Join-Path $fixture 'src/Harness.Core/DeveloperActionPolicies/Core.xml') '<TODO />'
    $extraPolicy = Join-Path $fixture 'src/Harness.Core/DeveloperActionPolicies/Extra.xml'
    Write-Fixture $extraPolicy '<TODO />'
    $first = Invoke-Build 'full-cold'
    Check ($first -match 'full, minimal') '默认使用 minimal 日志和全量范围'
    Check (@([regex]::Matches($first,'(?m)^\s*Harness.Automation ->')).Count -eq 1) '依赖图只构建一次 Automation'
    Check (@([regex]::Matches($first,'(?m)^\s*Harness.PlanTools ->')).Count -eq 1) '共享源码项目在依赖图中只构建一次'
    $cache = Join-Path $fixture 'bin/.build-cache'
    $automation = Join-Path $cache 'bin/Harness.Automation/release/RimWorldAutoTestHarness.Automation.dll'
    $stamp = (Get-Item -LiteralPath $automation).LastWriteTimeUtc.Ticks
    $before = (Get-FileHash -LiteralPath $automation).Hash
    $repeat = Invoke-Build 'full-repeat'
    Check ((Get-Item -LiteralPath $automation).LastWriteTimeUtc.Ticks -eq $stamp) '无源变更复用编译产物，时间戳不变'
    Remove-Item -LiteralPath $extraPolicy
    Write-Fixture (Join-Path $fixture 'src/Harness.Automation/Fixture.cs') 'public class Fixture { public const string Value = "TODO changed"; }'
    $verbose = Invoke-Build 'full-changed-verbose' @('--verbose','--no-pause')
    Check ($verbose -match 'full, normal') '--verbose 在 --no-pause 前仍生效'
    Check ((Get-FileHash -LiteralPath $automation).Hash -ne $before) '源变化使缓存失效并重新编译'
    foreach ($app in @('mcp','panel')) {
        Check ((Get-FileHash -LiteralPath (Join-Path $fixture "bin/$app/RimWorldAutoTestHarness.Automation.dll")).Hash -eq (Get-FileHash -LiteralPath $automation).Hash) "$app 交付更新后的 Automation 依赖"
        Check ([IO.File]::Exists((Join-Path $fixture "bin/$app/RimWorldAutoTestHarness.PlanTools.dll"))) "$app 交付共享计划工具依赖"
    }
    Check (-not (Test-Path -LiteralPath (Join-Path $fixture 'mod/RimWorldAutoTestHarness/1.7/Assemblies/DeveloperActionPolicies/Extra.xml'))) '删除的策略不会从缓存进入新发布'
    $published = Get-PublishedFingerprint
    $controllerSource = Join-Path $fixture 'src/Harness.Controller/Fixture.cs'
    Write-Fixture $controllerSource 'TODO invalid source'
    $failed = Invoke-Build 'compile-failure' -Success $false -ExpectedError 'error CS'
    Check ((Get-PublishedFingerprint) -eq $published) '编译失败保留全部原发布产物'
    Check (-not (Test-Path -LiteralPath (Join-Path $cache '.build-in-progress'))) '正常失败返回后允许后续重建'
    Write-Fixture $controllerSource 'System.Console.WriteLine("TODO");'
    $null = Invoke-Build 'recovered'
    $cacheLock = [IO.File]::Open(($cache+'.lock'),'OpenOrCreate','ReadWrite','None')
    try { $null = Invoke-Build 'cache-locked' -Success $false -ExpectedError 'Build cache is in use or unavailable' } finally { $cacheLock.Dispose() }
    Write-Fixture (Join-Path $cache '.build-in-progress') 'TODO interrupted build'
    try { $null = Invoke-Build 'cache-interrupted' -Success $false -ExpectedError 'interrupted build may still own' }
    finally { Remove-Item -LiteralPath (Join-Path $cache '.build-in-progress') }
    $linkTarget = Join-Path $OutputDirectory 'link-target'
    [void][IO.Directory]::CreateDirectory($linkTarget)
    $cacheLink = Join-Path $cache 'linked'
    [void](New-Item -ItemType Junction -Path $cacheLink -Target $linkTarget)
    try { $null = Invoke-Build 'cache-reparse' -Success $false -ExpectedError 'reparse point' }
    finally { [IO.Directory]::Delete($cacheLink) }
    $env:RATH_BUILD_STAGE_ID = [guid]::NewGuid().ToString('N')
    $isolated = Invoke-Build 'isolated-full' @('--no-pause','--verbose')
    $fullStage = Join-Path $env:RATH_DATA_ROOT ('tasks/build-staging/' + $env:RATH_BUILD_STAGE_ID)
    Check ($isolated -match 'full, normal' -and (Test-Path -LiteralPath (Join-Path $fullStage 'panel/RimWorldAutoTestHarness.Panel.exe'))) '旧私有构建默认仍全量并透传 verbose'
    Check ((Get-PublishedFingerprint) -eq $published) '私有构建不改变正式发布产物'
    foreach ($app in @('automation','mcp','panel')) {
        $dependency = Join-Path $fullStage "$app/RimWorldAutoTestHarness.PlanTools.dll"
        [IO.File]::Move($dependency,$dependency + '.saved')
        try { Invoke-Artifacts "$app-plan-tools-missing" $fullStage -Success $false -ExpectedError 'Staged build artifact is missing:' }
        finally { [IO.File]::Move($dependency + '.saved',$dependency) }
    }
    Invoke-Artifacts 'private-publish-refused' $fullStage -Mode Publish -Success $false -ExpectedError 'per-run build cannot publish'
    $null = Invoke-Build 'stage-reused' -Success $false -ExpectedError 'Refusing to reuse'
    $env:RATH_BUILD_STAGE_ID = [guid]::NewGuid().ToString('N')
    $env:RATH_BUILD_SCOPE = 'runtime'
    $runtime = Invoke-Build 'isolated-runtime'
    $runtimeStage = Join-Path $env:RATH_DATA_ROOT ('tasks/build-staging/' + $env:RATH_BUILD_STAGE_ID)
    $directories = @(Get-ChildItem -LiteralPath $runtimeStage -Directory | Sort-Object Name | ForEach-Object Name)
    Check (($directories -join ',') -eq 'controller,core,nonactivatinglauncher,offlinehook') 'runtime 暂存仅包含四项运行时产物'
    Check ($runtime -notmatch '(?m)^\s*(Harness.Automation|Harness.Mcp|Harness.Panel|HiddenWindowHost) ->') 'runtime 不构建四项无关项目'
    . (Join-Path $repo 'launcher/lib/PoolLaunchInputs.ps1')
    $snapshotRun = Join-Path $OutputDirectory 'runtime-snapshot'
    [void][IO.Directory]::CreateDirectory($snapshotRun)
    $snapshot = Initialize-PoolRunTools $fixture $snapshotRun $runtimeStage (Join-Path $fixture 'mod/RimWorldAutoTestHarness') -Staged
    foreach ($relative in @('controller/RimWorldAutoTestHarness.Controller.exe','nonactivatinglauncher/NonActivatingProcessLauncher.exe','offlinehook/RimWorldAutoTestHarness.OfflineStartupHook.dll','RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.dll','RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.xml','RimWorldAutoTestHarness/1.7/Assemblies/ProbePolicies/Core.xml','RimWorldAutoTestHarness/1.7/Assemblies/DeveloperActionPolicies/Core.xml')) {
        Check (Test-Path -LiteralPath (Join-Path $snapshot $relative) -PathType Leaf) "运行时快照包含 $relative"
    }
    Invoke-Artifacts 'runtime-valid' $runtimeStage -Scope runtime
    Invoke-Artifacts 'runtime-default-full-refused' $runtimeStage -Success $false -ExpectedError 'Staged build artifact is missing: automation'
    Write-Fixture (Join-Path $runtimeStage 'core/0Harmony.dll') 'TODO'
    Invoke-Artifacts 'harmony-refused' $runtimeStage -Scope runtime -Success $false -ExpectedError 'Core must not bundle'
    Remove-Item -LiteralPath (Join-Path $runtimeStage 'core/0Harmony.dll')
    Write-Fixture (Join-Path $runtimeStage 'core/ProbePolicies/Extra.xml') '<TODO />'
    Invoke-Artifacts 'policy-refused' $runtimeStage -Scope runtime -Success $false -ExpectedError 'Only Core.xml may be bundled'
    Remove-Item -LiteralPath (Join-Path $runtimeStage 'core/ProbePolicies/Extra.xml')
    Remove-Item -LiteralPath (Join-Path $runtimeStage 'core/RimWorldAutoTestHarness.xml')
    Invoke-Artifacts 'runtime-missing-refused' $runtimeStage -Scope runtime -Success $false -ExpectedError 'Staged build artifact is missing: core'
    $env:RATH_BUILD_STAGE_ID = $null
    $null = Invoke-Build 'partial-publish-refused' -Success $false -ExpectedError 'Runtime builds require RATH_BUILD_STAGE_ID'
    $env:RATH_BUILD_SCOPE = $null
    Invoke-Artifacts 'escaped-stage-refused' $OutputDirectory -Success $false -ExpectedError 'StagingRoot must be a unique GUID'
    $stage = New-PublishStage $fullStage
    $published = Get-PublishedFingerprint
    Write-Fixture (Join-Path $stage 'core/RimWorldAutoTestHarness.dll') 'TODO replacement'
    $xml = Join-Path $fixture 'mod/RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.xml'
    $xmlLock = [IO.File]::Open($xml,'Open','Read','None')
    try { Invoke-Artifacts 'publish-rollback' $stage -Mode Publish -Success $false -ExpectedError 'Publish failed; previous artifacts restored' }
    finally { $xmlLock.Dispose() }
    Check ((Get-PublishedFingerprint) -eq $published) '发布中途失败后回滚全部原产物'
    $publishLock = [IO.File]::Open((Join-Path $fixture 'bin/.build-publish.lock'),'OpenOrCreate','ReadWrite','None')
    try { Invoke-Artifacts 'publish-locked' $stage -Mode Publish -Success $false -ExpectedError '\.build-publish\.lock' }
    finally { $publishLock.Dispose() }
    Check ((Get-PublishedFingerprint) -eq $published) '发布锁竞争不改变原产物'
    Write-Host "PASS build-pipeline ($($checks.Count) checks): $OutputDirectory"
} finally {
    foreach ($name in $previousEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name,$previousEnvironment[$name]) }
    [IO.File]::WriteAllText((Join-Path $OutputDirectory 'checks.json'),(ConvertTo-Json -InputObject @($checks) -Depth 5))
}
