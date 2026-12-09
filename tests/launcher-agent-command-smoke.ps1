# Run this under both Windows PowerShell and pwsh. Only a PowerShell pipe
# fixture and the real Controller are involved.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $repo 'launcher\lib\LauncherFileSystem.ps1')
$controller = Join-Path $repo 'bin\controller\RimWorldAutoTestHarness.Controller.exe'
$fixture = Join-Path $PSScriptRoot 'helpers\native-agent-fixture.ps1'
$run = Join-Path ([IO.Path]::GetTempPath()) ('rath agent command ' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$prefix = Join-Path $run 'fixture'
$job = $null
try {
    $job = Start-Job -ArgumentList $fixture,$prefix -ScriptBlock {
        param($fixture,$prefix)
        $ErrorActionPreference = 'Stop'
        . $fixture
        Initialize-AgentFixture $prefix
        for ($i = 0; $i -lt 2; $i++) {
            $pipe = Wait-AgentFixtureConnection
            if ($null -eq $pipe) { throw 'Missing lifecycle request.' }
            try {
                $r = Read-AgentFixtureRequest $pipe
                switch ($r.command) {
                    'runtime.status' { $result = @{ rimWorldPid=$PID; mainThreadResponsive=$true; paused=$true } }
                    'game.shutdown' { $result = @{ shutdownRequested=$true } }
                    default { throw "Unexpected command '$($r.command)'." }
                }
                Write-AgentFixtureFrame $pipe @{protocolVersion=1; requestId=$r.requestId; success=$true; result=$result}
            } finally { $pipe.Dispose() }
        }
    }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (-not [IO.File]::Exists($prefix + '.ready')) {
        if ($timer.Elapsed.TotalSeconds -gt 12) { throw 'Lifecycle fixture was not ready.' }
        Start-Sleep -Milliseconds 50
    }
    $owner = [IO.File]::ReadAllText((Join-Path $run 'ProcessOwnership.json')) | ConvertFrom-Json
    $wrong = & $controller --run-dir $run runtime-agent --agent-command game.shutdown --agent-expected-pid $PID | Out-String
    if ($LASTEXITCODE -eq 0 -or $wrong -notmatch 'expected PID') { throw 'Controller accepted mismatched owner PID.' }
    $call = @{ControllerPath=$controller; RunDirectory=$run; ProcessId=$owner.processId; TimeoutSeconds=5}
    $status = Invoke-HarnessAgentCommand @call -Command 'runtime.status'
    if (-not $status.success -or -not $status.result.mainThreadResponsive -or $status.result.rimWorldPid -ne $owner.processId) {
        throw 'Harness did not receive the expected status.'
    }
    $shutdown = Invoke-HarnessAgentCommand @call -Command 'game.shutdown'
    if (-not $shutdown.success -or -not $shutdown.result.shutdownRequested) { throw 'Graceful shutdown was not acknowledged.' }
    if (-not (Wait-Job $job -Timeout 5) -or $job.State -ne 'Completed') { throw 'Fixture did not finish.' }
    Write-Host "Session-bound launcher commands PASS in PowerShell $($PSVersionTable.PSVersion): mismatched PID rejected; status and shutdown received."
}
finally {
    [IO.File]::WriteAllText(($prefix + '.stop'), 'stop')
    if ($job) { Stop-Job $job; Remove-Job $job }
    foreach ($file in [IO.Directory]::GetFiles($run)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($run)
}
