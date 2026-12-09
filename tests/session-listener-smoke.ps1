[CmdletBinding()]
param()
# A PowerShell pipe fixture simulates a live game process with a blocked main thread.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo 'bin\controller\RimWorldAutoTestHarness.Controller.exe'
$fixture = Join-Path $PSScriptRoot 'helpers\native-agent-fixture.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) ("HarnessListener-" + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
$prefix = Join-Path $dir 'fixture'
$game = $null
$listener = $null
$caller = $null
$occupied = @()
function Wait-File([string]$Path, [int]$Seconds = 12) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (-not [IO.File]::Exists($Path)) {
        if ($watch.Elapsed.TotalSeconds -ge $Seconds) { throw "Timed out waiting for $([IO.Path]::GetFileName($Path))" }
        Start-Sleep -Milliseconds 50
    }
}
function Status([string]$Phase) {
    $json = & $exe --run-dir $dir listener-status
    if ($LASTEXITCODE -ne 0) { throw "listener-status failed during $Phase (listener exited=$($listener.HasExited)): $json $(Get-Content -LiteralPath (Join-Path $dir 'listener.out') -Raw)" }
    return ($json | ConvertFrom-Json).result
}
try {
    $game = Start-Job -ArgumentList $fixture,$prefix -ScriptBlock {
        param($helper,$prefix)
        $ErrorActionPreference='Stop'
        . $helper
        Initialize-AgentFixture $prefix
        while (-not (Test-Path -LiteralPath ($prefix + '.stop'))) {
            $pipe = Wait-AgentFixtureConnection
            if ($null -eq $pipe) { break }
            try {
                $r = Read-AgentFixtureRequest $pipe
                if ($null -eq $r) { continue }
                if ($r.command -eq 'tools.list') {
                    Send-AgentFixtureResult $pipe $r.requestId @('fixture/hold')
                } elseif ($r.command -eq 'tools.call') {
                    [IO.File]::WriteAllText(($prefix + '.blocked'), 'blocked')
                    $timer = [Diagnostics.Stopwatch]::StartNew()
                    while (-not (Test-Path -LiteralPath ($prefix + '.release')) -and $timer.Elapsed.TotalSeconds -lt 12) {
                        Start-Sleep -Milliseconds 30
                    }
                    Send-AgentFixtureResult $pipe $r.requestId @{ value = 'released' }
                } else {
                    Send-AgentFixtureResult $pipe $r.requestId @{ mainThreadResponsive = $true }
                }
            } catch [IO.IOException] { } finally { $pipe.Dispose() }
        }
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while (-not (Test-Path -LiteralPath ($prefix + '.exit')) -and $watch.Elapsed.TotalSeconds -lt 20) {
            Start-Sleep -Milliseconds 80
        }
    }
    Wait-File ($prefix + '.ready')
    $listener = Start-Process -RedirectStandardOutput (Join-Path $dir 'listener.out') -WindowStyle Hidden -PassThru -FilePath $exe -ArgumentList @('--run-dir',('"' + $dir + '"'),'listen')
    Wait-File (Join-Path $dir 'SessionListener.lock')
    $first = Status startup
    if ($first.listenerProcessId -ne $listener.Id) { throw 'Wrong listener answered' }
    $caller = Start-Process -WindowStyle Hidden -PassThru -FilePath $exe -RedirectStandardOutput (Join-Path $dir 'caller.json') -ArgumentList @('--run-dir',('"' + $dir + '"'),'--via-listener','call','--tool','fixture/hold','--args-json','{}')
    Wait-File ($prefix + '.blocked')
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $owner = Get-Content -LiteralPath (Join-Path $dir 'ProcessOwnership.json') -Raw | ConvertFrom-Json
    $token = [IO.File]::ReadAllText((Join-Path $dir 'RuntimeAgentToken.txt'))
    $businessPipe = "RimWorldAutoTestHarness.$($owner.processId).$token.listener"
    # Saturate the remaining forwarding connections with incomplete frames.
    for ($i = 0; $i -lt 7; $i++) {
        $client = [IO.Pipes.NamedPipeClientStream]::new('.', $businessPipe, 'InOut')
        $occupied += $client
        $client.Connect(2000)
    }
    $timer.Restart()
    $during = Status blocked
    if ($timer.Elapsed.TotalSeconds -ge 4 -or $during.activeRequest -ne 'fixture/hold' -or $during.gameState -ne 'AwaitingGameResponse' -or $caller.HasExited) {
        throw 'Listener did not answer independently while game command was blocked'
    }
    foreach ($client in $occupied) { $client.Dispose() }
    $occupied = @()
    [IO.File]::WriteAllText(($prefix + '.release'), 'release')
    if (-not $caller.WaitForExit(8000) -or $caller.ExitCode -ne 0 -or
        (Get-Content -LiteralPath (Join-Path $dir 'caller.json') -Raw) -notmatch 'released') { throw 'Forwarded reply did not reach caller' }
    [IO.File]::WriteAllText(($prefix + '.stop'), 'stop')
    $limit = [Diagnostics.Stopwatch]::StartNew()
    do {
        $state = Status disconnected
        if ($state.gameState -eq 'NoResponse') { break }
        Start-Sleep -Milliseconds 150
    } while ($limit.Elapsed.TotalSeconds -lt 9)
    if ($state.gameState -ne 'NoResponse') { throw 'Missing heartbeat was not reported' }
    [IO.File]::WriteAllText(($prefix + '.exit'), 'exit')
    [void](Wait-Job $game -Timeout 6)
    if ($game.State -ne 'Completed' -or -not $listener.WaitForExit(6000)) { throw 'Listener did not exit with its game owner' }
    Write-Output 'PASS independent status during blocked request, forwarded response, bounded game health'
}
finally {
    foreach ($client in $occupied) { $client.Dispose() }
    [IO.File]::WriteAllText(($prefix + '.exit'), 'exit')
    [IO.File]::WriteAllText(($prefix + '.release'), 'release')
    [IO.File]::WriteAllText(($prefix + '.stop'), 'stop')
    foreach ($child in @($caller,$listener)) {
        if ($null -ne $child) { if (-not $child.HasExited) { $child.Kill(); $child.WaitForExit() }; $child.Dispose() }
    }
    if ($game) { Stop-Job $game; Remove-Job $game }
    foreach ($file in [IO.Directory]::GetFiles($dir)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($dir)
}
