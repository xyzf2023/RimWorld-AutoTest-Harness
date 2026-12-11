$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$checks = 0
function Check([bool]$Value, [string]$Message) {
    if (-not $Value) { throw $Message }
    $script:checks++
}
function Read-Ast([string]$Path) {
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($Path,[ref]$null,[ref]$errors)
    if ($errors) { throw $errors[0] }
    return $ast
}
$warm = Read-Ast (Join-Path $repo 'launcher/warm-session.ps1')
$warmFunction = $warm.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Build-HarnessIfRequested' },$true)
$run = Read-Ast (Join-Path $repo 'launcher/run-tests.ps1')
$runBlock = $run.Find({ param($node) $node -is [Management.Automation.Language.IfStatementAst] -and $node.Clauses[0].Item1.Extent.Text -eq '$BuildHarness' },$true)
Check ($null -ne $warmFunction -and $null -ne $runBlock) '未找到两个构建入口。'
$original = @{}
foreach ($name in @('RATH_BUILD_SCOPE','RATH_BUILD_STAGE_ID','RIMWORLD_DIR')) { $original[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    foreach ($entry in @('warm','run')) {
        foreach ($shouldFail in @($false,$true)) {
            & {
                $env:RATH_BUILD_SCOPE = 'full'
                $env:RATH_BUILD_STAGE_ID = 'previous-stage'
                $env:RIMWORLD_DIR = 'previous-game'
                $BuildHarness = $true
                $NoDeploy = $false
                $effectiveExecutionMode = 'Standard'
                $steamGamePath = 'requested-game'
                $script:observed = $null
                $script:mockExit = if ($shouldFail) { 7 } else { 0 }
                # 只替换外部进程调用，执行生产代码实际的范围选择和 finally 恢复。
                $buildScript = {
                    $script:observed = @($env:RATH_BUILD_SCOPE,$env:RATH_BUILD_STAGE_ID,$env:RIMWORLD_DIR)
                    $global:LASTEXITCODE = $script:mockExit
                }
                function Test-Path { return $true }
                function Get-HarnessBuildStagePath([string]$StageId, [string]$ExecutionMode = '') { return ('E:\fixture\' + $StageId) }
                if ($entry -eq 'warm') {
                    . ([scriptblock]::Create($warmFunction.Extent.Text))
                    $action = { Build-HarnessIfRequested 'requested-game' }
                } else {
                    $text = $runBlock.Extent.Text
                    $call = "& (Join-Path `$repoRoot 'build.bat') '--no-pause'"
                    Check ($text.Contains($call)) '单轮入口的构建调用发生变化，需要更新替身。'
                    $action = [scriptblock]::Create($text.Replace($call,"& `$buildScript '--no-pause'"))
                }
                $failed = $false
                try { $null = & $action } catch { $failed = $true }
                Check ($failed -eq $shouldFail) "$entry 未传递构建失败。"
                Check ($null -ne $script:observed -and $script:observed[0] -eq 'runtime' -and
                    $script:observed[1] -match '^[0-9a-f]{32}$' -and $script:observed[2] -eq 'requested-game') "$entry 没有显式请求独立 runtime 构建。"
                Check ($env:RATH_BUILD_SCOPE -eq 'full' -and $env:RATH_BUILD_STAGE_ID -eq 'previous-stage' -and
                    $env:RIMWORLD_DIR -eq 'previous-game') "$entry 未在成功/失败后恢复环境。"
            }
        }
    }
    Write-Host "PASS build-launcher-scope ($script:checks checks)"
} finally {
    foreach ($name in $original.Keys) { [Environment]::SetEnvironmentVariable($name,$original[$name]) }
}
