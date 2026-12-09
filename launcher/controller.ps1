[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$RunDirectory,

    [Parameter(Mandatory = $true, Position = 1)]
    [string]$Command,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ControllerArgs
)

$ErrorActionPreference = "Stop"

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$controllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
$RunDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($RunDirectory)
$pathRoot = [IO.Path]::GetPathRoot($RunDirectory)
if ($RunDirectory.Length -gt $pathRoot.Length) {
    $RunDirectory = $RunDirectory.TrimEnd([IO.Path]::DirectorySeparatorChar,[IO.Path]::AltDirectorySeparatorChar)
}
. (Join-Path $PSScriptRoot 'lib/HarnessStorage.ps1')
$legacyRuns = Join-Path $repoRoot 'runs'
$parent = [IO.Path]::GetDirectoryName($RunDirectory)
$runs = $legacyRuns
if ($parent -ne $legacyRuns -and (Test-HarnessStorageConfigured)) {
    $configured = Get-HarnessStorageConfiguration
    if ($parent -eq $configured.RunsRoot) { $runs = Get-HarnessRunsRoot -ReadOnly }
}
$id = [IO.Path]::GetFileName($RunDirectory.TrimEnd('\'))
# 仅从池正式发出的 run 选择其专属工具；历史证据仍使用仓库工具读取。
if ($parent -eq $runs -and $id -match '^\d{8}-\d{6}-[a-f0-9]{6}$') {
    . (Join-Path $PSScriptRoot 'lib/PoolLease.ps1')
    $issued = Join-Path $runs "game-pool\issued\$id.json"
    if ([IO.File]::Exists($issued)) {
        $record = Read-PoolLeaseRecord $issued
        if ($record.Owner -ne 'RathGamePool/v1' -or $record.RunId -cne $id) { throw 'Unrecognized pool receipt.' }
        $controllerExe = Join-Path $RunDirectory 'Tools\controller\RimWorldAutoTestHarness.Controller.exe'
        Assert-PoolLeasePath $controllerExe
    }
}

if (-not (Test-Path -LiteralPath $controllerExe)) {
    throw "Harness Controller executable was not found at $controllerExe. Run build.bat first."
}

$arguments = @("--run-dir", $RunDirectory, $Command)
if ($null -ne $ControllerArgs -and $ControllerArgs.Count -gt 0) {
    $arguments += $ControllerArgs
}
& $controllerExe @arguments
exit $LASTEXITCODE
