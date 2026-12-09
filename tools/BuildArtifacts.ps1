[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Prepare', 'Validate', 'Publish')]
    [string]$Mode,
    [Parameter(Mandatory = $true)]
    [string]$StagingRoot,
    [ValidateSet('full', 'runtime')]
    [string]$Scope = 'full'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'BuildPaths.ps1')
if ($Scope -eq 'runtime' -and (-not $env:RATH_BUILD_STAGE_ID -or $Mode -eq 'Publish')) {
    throw 'Runtime builds require an isolated stage and cannot publish artifacts.'
}
$stageParent = Join-Path $repoRoot 'bin\.build-staging'
$stage = [IO.Path]::GetFullPath($StagingRoot).TrimEnd('\', '/')
$stageSafetyRoot = $repoRoot
if ($env:RATH_BUILD_STAGE_ID) {
    if ($Mode -eq 'Publish') { throw 'A per-run build cannot publish artifacts.' }
    . (Join-Path $repoRoot 'launcher\lib\HarnessStorage.ps1')
    $expectedStage = Get-HarnessBuildStagePath -StageId $env:RATH_BUILD_STAGE_ID
    if (-not [string]::Equals($stage, $expectedStage, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'StagingRoot does not match the bound per-run build path.'
    }
    $stageSafetyRoot = $stage
} elseif ([IO.Path]::GetDirectoryName($stage) -ne $stageParent -or
          [IO.Path]::GetFileName($stage) -notmatch '^[0-9a-f]{32}$') {
    throw 'StagingRoot must be a unique GUID directory under bin\.build-staging.'
}

Assert-SafeBuildPath $stage $stageSafetyRoot
if ($Mode -eq 'Prepare') {
    if (Test-Path -LiteralPath $stage) { throw 'Refusing to reuse an existing staging directory.' }
    [void][IO.Directory]::CreateDirectory($stage)
    # 两个调用方误传同一编号时，只允许一个构建取得此目录。
    [IO.File]::Open((Join-Path $stage '.build-owner'), 'CreateNew', 'Write', 'None').Dispose()
    Write-Host "[OK] Build staging prepared: $stage"
    exit 0
}

# 接触发布产物前校验所选范围；省略 Scope 的旧调用继续要求全部八项。
$requiredArtifacts = @(
    'core\RimWorldAutoTestHarness.dll',
    'core\RimWorldAutoTestHarness.xml',
    'core\ProbePolicies\Core.xml',
    'core\DeveloperActionPolicies\Core.xml',
    'controller\RimWorldAutoTestHarness.Controller.exe',
    'nonactivatinglauncher\NonActivatingProcessLauncher.exe',
    'offlinehook\RimWorldAutoTestHarness.OfflineStartupHook.dll'
)
if ($Scope -eq 'full') {
    $requiredArtifacts += @(
    'automation\RimWorldAutoTestHarness.Automation.dll',
    'automation\RimWorldAutoTestHarness.PlanTools.dll',
    'mcp\RimWorldAutoTestHarness.Mcp.exe',
    'mcp\RimWorldAutoTestHarness.Mcp.dll',
    'mcp\RimWorldAutoTestHarness.Mcp.deps.json',
    'mcp\RimWorldAutoTestHarness.Mcp.runtimeconfig.json',
    'mcp\RimWorldAutoTestHarness.Automation.dll',
    'mcp\RimWorldAutoTestHarness.PlanTools.dll',
    'panel\RimWorldAutoTestHarness.Automation.dll',
    'panel\RimWorldAutoTestHarness.PlanTools.dll',
    'panel\RimWorldAutoTestHarness.Panel.exe',
    'panel\RimWorldAutoTestHarness.Panel.dll',
    'panel\RimWorldAutoTestHarness.Panel.deps.json',
    'panel\RimWorldAutoTestHarness.Panel.runtimeconfig.json',
    'hiddenhost\HiddenWindowHost.exe'
    )
}
foreach ($relative in $requiredArtifacts) {
    if (-not (Test-Path -LiteralPath (Join-Path $stage $relative) -PathType Leaf)) {
        throw "Staged build artifact is missing: $relative"
    }
}
if (Test-Path -LiteralPath (Join-Path $stage 'core\0Harmony.dll')) {
    throw 'Core must not bundle 0Harmony.dll.'
}
$unexpectedPolicies = @(Get-ChildItem -LiteralPath (Join-Path $stage 'core\ProbePolicies') -Force | Where-Object Name -cne 'Core.xml')
if ($unexpectedPolicies) { throw 'Only Core.xml may be bundled in the public ProbePolicies directory.' }
if ($Mode -eq 'Validate') {
    Write-Host "[OK] 已验证本轮独立构建产物：$stage"
    exit 0
}

$assemblyDir = 'mod\RimWorldAutoTestHarness\1.7\Assemblies'
$entries = @(
    @{ Source = 'core\RimWorldAutoTestHarness.dll'; Target = "$assemblyDir\RimWorldAutoTestHarness.dll"; Directory = $false },
    @{ Source = 'core\RimWorldAutoTestHarness.xml'; Target = "$assemblyDir\RimWorldAutoTestHarness.xml"; Directory = $false },
    @{ Source = 'core\ProbePolicies'; Target = "$assemblyDir\ProbePolicies"; Directory = $true },
    @{ Source = 'core\DeveloperActionPolicies'; Target = "$assemblyDir\DeveloperActionPolicies"; Directory = $true },
    @{ Source = $null; Target = "$assemblyDir\RimWorldAutoTestHarness.pdb"; Directory = $false },
    @{ Source = $null; Target = "$assemblyDir\0Harmony.dll"; Directory = $false },
    @{ Source = 'controller'; Target = 'bin\controller'; Directory = $true },
    @{ Source = 'panel'; Target = 'bin\panel'; Directory = $true },
    @{ Source = 'automation'; Target = 'bin\automation'; Directory = $true },
    @{ Source = 'mcp'; Target = 'bin\mcp'; Directory = $true },
    @{ Source = 'hiddenhost'; Target = 'bin\hiddenhost'; Directory = $true },
    @{ Source = 'nonactivatinglauncher'; Target = 'bin\nonactivatinglauncher'; Directory = $true },
    @{ Source = 'offlinehook\RimWorldAutoTestHarness.OfflineStartupHook.dll'; Target = 'bin\offlinehook\RimWorldAutoTestHarness.OfflineStartupHook.dll'; Directory = $false }
)
$lockPath = Join-Path $repoRoot 'bin\.build-publish.lock'
Assert-SafeBuildPath $lockPath
$publishLock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
try {
    # 首次重命名前核对所有目标，移动始终保持在同一卷内。
    foreach ($entry in $entries) {
        $entry.Destination = Join-Path $repoRoot $entry.Target
        $entry.Backup = Join-Path $stage ('previous\' + $entry.Target)
        $entry.BackedUp = $false
        $entry.Installed = $false
        Assert-SafeBuildPath $entry.Destination
        if (Test-Path -LiteralPath $entry.Destination) {
            $isDirectory = Test-Path -LiteralPath $entry.Destination -PathType Container
            if ($isDirectory -ne $entry.Directory) { throw "Unexpected artifact type: $($entry.Destination)" }
        }
    }
    try {
        foreach ($entry in $entries) {
            if (Test-Path -LiteralPath $entry.Destination) {
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($entry.Backup))
                Move-Item -LiteralPath $entry.Destination -Destination $entry.Backup
                $entry.BackedUp = $true
            }
            if ($null -ne $entry.Source) {
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($entry.Destination))
                Move-Item -LiteralPath (Join-Path $stage $entry.Source) -Destination $entry.Destination
                $entry.Installed = $true
            }
        }
    }
    catch {
        $publishError = $_.Exception.Message
        $rollbackErrors = @()
        for ($index = $entries.Count - 1; $index -ge 0; $index--) {
            $entry = $entries[$index]
            try {
                if ($entry.Installed) {
                    Move-Item -LiteralPath $entry.Destination -Destination (Join-Path $stage $entry.Source)
                }
                if ($entry.BackedUp) {
                    Move-Item -LiteralPath $entry.Backup -Destination $entry.Destination
                }
            }
            catch { $rollbackErrors += $_.Exception.Message }
        }
        if ($rollbackErrors.Count -gt 0) {
            throw "Publish failed: $publishError. Rollback incomplete: $($rollbackErrors -join '; '). Backups retained at $stage"
        }
        throw "Publish failed; previous artifacts restored: $publishError. Staging retained at $stage"
    }
    Write-Host '[OK] Published the RimWorld 1.7 Harness, Controller, Automation, Panel, MCP, HiddenWindowHost, NonActivatingProcessLauncher and OfflineStartupHook.'
    try {
        Assert-SafeBuildPath $stage
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
    catch { Write-Warning "Build published; staging cleanup failed. Retained at $stage. $($_.Exception.Message)" }
}
finally {
    $publishLock.Dispose()
}
