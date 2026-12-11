param(
    [Parameter(Mandatory)][ValidatePattern('^\d{8}-\d{6}-[0-9a-f]{6}$')][string]$RunId,
    [ValidateSet('', 'Standard', 'Lightweight')][string]$ExecutionMode = ''
)

$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$launchStages = $null
$runPin = $null
$effectiveExecutionMode = ''
try {
    . (Join-Path $PSScriptRoot 'PoolLaunchInputs.ps1')
    $effectiveExecutionMode = Resolve-HarnessExecutionMode -RequestedMode $ExecutionMode
    $runDirectory = Join-Path (Get-HarnessModeRunsRoot -ExecutionMode $effectiveExecutionMode) $RunId
    Assert-PoolInputDirectory $runDirectory
    if ($effectiveExecutionMode -eq 'Lightweight') { $runPin = Open-LightweightRunPin $runDirectory }
    $guard = [IO.File]::Open((Join-Path $runDirectory 'PoolWorker.claim'),'CreateNew','Write','None')
    $guard.Dispose()
    $launchStages = New-HarnessLaunchStages $runDirectory $RunId
    $launchStages.producer = 'PoolWorker'
    $launchStages.pending = 'workerRequest'
    Assert-PoolRequesterAlive $runDirectory
    $inputPath = Join-Path $runDirectory 'PoolRequest.json'
    $paramsObject = [IO.File]::ReadAllText($inputPath) | ConvertFrom-Json
    $workerParameters = @{}
    foreach ($parameter in $paramsObject.PSObject.Properties) {
        $workerParameters[$parameter.Name] = $parameter.Value
    }
    $tokenPath = Join-Path $runDirectory 'RuntimeAgentToken.txt'
    if ([IO.File]::Exists($tokenPath)) { $workerParameters['AgentToken'] = [IO.File]::ReadAllText($tokenPath) }
    Add-HarnessStageRecord $launchStages $RunId 'PoolWorker' 'requestAccepted' proven 'PoolRequester.json'
    $launchStages.producer = 'Launcher'
    $launchStages.pending = 'launchInputs'
    # 专用进程加入作业对象，游戏与所有后代都受同一份租约保护。
    & (Join-Path (Split-Path $PSScriptRoot -Parent) 'run-tests.ps1') @workerParameters
    $code = $LASTEXITCODE
    if ($code -eq 0) {
        Set-HarnessRunSummary $RunId @{status='Completed'; exitCode=0}
    } else {
        $cause = if ($launchStages.report.cause) { $launchStages.report.cause } else { "启动器退出码 $code" }
        Set-HarnessRunSummary $RunId @{status='Failed'; exitCode=$code; cause=$cause}
    }
    exit $code
}
catch {
    $cause = $_.Exception.Message
    $online = $true
    try { $null = Get-HarnessModeRunsRoot -ExecutionMode $effectiveExecutionMode -ReadOnly } catch { $online = $false; $cause = $_.Exception.Message }
    $status = if ($online) { 'Failed' } else { 'Blocked' }
    Set-HarnessRunSummary $RunId @{status=$status; exitCode=2; cause=$cause}
    if ($online -and $launchStages) { Write-HarnessLaunchFailure $launchStages 'POOL_WORKER_FAILED' $cause }
    [Console]::Error.WriteLine($cause)
    exit 2
}
finally {
    if ($runPin) { $runPin.Dispose() }
}
