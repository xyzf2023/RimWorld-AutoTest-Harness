#requires -Version 7.6
[CmdletBinding()]
param([string]$HarnessAssembly)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$HarnessAssembly) {
    $HarnessAssembly = Join-Path $repo 'mod/RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.dll'
}
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarnessAssembly).Path)
$writerType = $assembly.GetType('RimWorldAutoTestHarness.Results.RunStateWriter', $true)
$constructor = $writerType.GetConstructor(@([string], [string]))
$stateType = $assembly.GetType('RimWorldAutoTestHarness.Runtime.HarnessRunState', $true)
$accepted = [Enum]::Parse($stateType, 'REQUEST_ACCEPTED')
$ready = [Enum]::Parse($stateType, 'GAME_READY')
$running = [Enum]::Parse($stateType, 'RUNNING')

$tokens = $null
$errors = $null
$launcher = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repo 'launcher/run-tests.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw $errors[0] }
$readerFunction = $launcher.Find({ param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Read-RunState'
}, $true)
. ([scriptblock]::Create($readerFunction.Extent.Text))

$runId = 'run-state-smoke-' + [Guid]::NewGuid().ToString('N')
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
$run = Join-Path (Get-HarnessRunsRoot) $runId
$firstRun = Join-Path $run 'concurrent-first-publish'
$statePath = Join-Path $run 'RunState.json'
$legacyTemp = "$statePath.tmp"
$writer = $constructor.Invoke(@($run.PSObject.BaseObject, $runId))

try {
    if ($null -ne (Read-RunState $statePath)) { throw 'Expected no state before first publish.' }
    $writer.Write($accepted, $null, '初始状态')
    [IO.File]::WriteAllText($legacyTemp, 'locked predecessor')
    $legacyHandle = [IO.File]::OpenRead($legacyTemp)
    try {
        $share = [IO.FileShare]::Read -bor [IO.FileShare]::Delete
        $reader = [IO.StreamReader]::new([IO.File]::Open($statePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share))
        try {
            $writer.Write($ready, $null, '地图就绪')
            $old = $reader.ReadToEnd() | ConvertFrom-Json
            if ($old.state -cne 'REQUEST_ACCEPTED') { throw 'Existing reader lost its previous snapshot.' }
        }
        finally { $reader.Dispose() }
    }
    finally { $legacyHandle.Dispose() }

    $new = Read-RunState $statePath
    if ($new.state -cne 'GAME_READY' -or $new.message -cne '地图就绪') { throw 'Launcher did not read the complete replacement.' }
    if ([IO.File]::ReadAllText($legacyTemp) -cne 'locked predecessor') { throw 'Writer modified the predecessor temporary file.' }

    $blocked = $false
    Get-Content -LiteralPath $statePath -Raw | ForEach-Object {
        try { $writer.Write($running, $null, '阻塞状态') }
        catch {
            $failure = $_.Exception.GetBaseException()
            if ($failure.HResult -ne -2147024864) { throw }
            $blocked = $true
        }
    }
    if (!$blocked -or (Read-RunState $statePath).state -cne 'GAME_READY') {
        throw 'The reader without delete sharing did not preserve the last published state.'
    }
    if (@(Get-ChildItem -LiteralPath $run -Filter 'RunState.json.*.tmp').Count -ne 0) {
        throw 'Failed writes left ownership of a temporary file behind.'
    }
    $writer.Write($running, $null, '已恢复')
    if ((Read-RunState $statePath).state -cne 'RUNNING') { throw 'Publishing failed after the read handle closed.' }

    $firstWriter = $constructor.Invoke(@($firstRun.PSObject.BaseObject, 'first-publish'))
    $barrier = [Threading.Barrier]::new(2)
    try {
        $published = @(1..2 | ForEach-Object -Parallel {
            $localBarrier = $using:barrier
            $localWriter = $using:firstWriter
            if (!$localBarrier.SignalAndWait([TimeSpan]::FromSeconds(5))) { throw 'Concurrent writers did not rendezvous.' }
            $localWriter.Write($using:running, $null, "writer $_")
            $_
        } -ThrottleLimit 2 -TimeoutSeconds 10)
        if ($published.Count -ne 2) { throw 'Both concurrent writers must complete.' }
    }
    finally { $barrier.Dispose() }
    $firstState = Read-RunState (Join-Path $firstRun 'RunState.json')
    if ($firstState.state -cne 'RUNNING' -or $firstState.message -cnotin @('writer 1', 'writer 2')) {
        throw 'Concurrent creation did not leave a complete state file.'
    }

    Write-Host 'RunState atomic publish PASS (locked legacy temp, shared replacement, preserved state on lock failure, recovery, concurrent first writes).'
}
finally {
    foreach ($directory in @($firstRun, $run)) {
        if (![IO.Directory]::Exists($directory)) { continue }
        foreach ($file in [IO.Directory]::EnumerateFiles($directory)) { [IO.File]::Delete($file) }
        [IO.Directory]::Delete($directory)
    }
}
