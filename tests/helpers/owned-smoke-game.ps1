# Used only by the real-game smoke scripts after their own launcher returned.
function Close-SmokeRunGame([string]$RunDirectory) {
    $owner = Get-Content -LiteralPath (Join-Path $RunDirectory 'ProcessOwnership.json') -Raw | ConvertFrom-Json
    if ($owner.owner -ne 'Harness.Launcher' -or $owner.runId -ne (Split-Path -Leaf $RunDirectory)) {
        throw 'Smoke run does not own the recorded game process.'
    }
    $proc = Get-Process -Id ([int]$owner.processId) -ErrorAction SilentlyContinue
    if ($null -eq $proc) { return }
    try {
        # Pin the process handle before checking identity, including for the fallback.
        [void]$proc.Handle
        $expected = ([datetime]$owner.processStartTimeUtc).ToUniversalTime()
        if ($proc.ProcessName -ne 'RimWorld' -or $proc.StartTime.ToUniversalTime() -ne $expected) {
            throw 'Recorded game process identity changed.'
        }
        [void]$proc.CloseMainWindow()
        if (-not $proc.WaitForExit(30000)) { $proc.Kill(); $proc.WaitForExit() }
    } finally { $proc.Dispose() }
}
