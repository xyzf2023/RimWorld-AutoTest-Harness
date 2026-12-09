[CmdletBinding()]
param(
    [string]$RimWorldPath = "D:\steam\steamapps\common\RimWorld",
    [string]$Profile = "default",
    [string]$RepoRoot = "",
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"

$script:RuntimeLog = Join-Path $env:TEMP ("rath-semantic-runtime-" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".log")
trap {
    $_ | Out-String | Set-Content -LiteralPath $script:RuntimeLog -Encoding utf8
    Write-Host ("[SEMANTIC RUNTIME] FATAL: " + $_)
    exit 1
}

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
    $RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $scriptDir ".."))
}

if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $RepoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}

$rimWorldExe = Join-Path $RimWorldPath "RimWorld.exe"
if (-not (Test-Path -LiteralPath $rimWorldExe)) {
    throw "RimWorld.exe was not found at $rimWorldExe"
}

$results = [ordered]@{}

function Write-Step {
    param([string]$Message)
    Write-Host ("[SEMANTIC RUNTIME] " + $Message)
}

function Invoke-Controller {
    param(
        [string]$RunDirectory,
        [string]$Name,
        [string[]]$CommandArgs
    )

    $out = & $ControllerExe "--run-dir" $RunDirectory @CommandArgs 2>&1 | Out-String
    $code = $LASTEXITCODE
    Set-Content -LiteralPath (Join-Path $RunDirectory ("controller-" + $Name + ".json")) -Value $out -Encoding utf8
    if ($code -ne 0) {
        Write-Step ("FAIL: " + $Name + " exit=" + $code)
        Write-Host $out.Trim()
        throw ("Controller command failed: " + $Name + " (exit " + $code + ")")
    }

    $parsed = $null
    try {
        $parsed = $out | ConvertFrom-Json
    }
    catch {
        throw ("Controller output was not JSON for " + $Name)
    }
    return $parsed
}

function Invoke-GenericCall {
    param(
        [string]$RunDirectory,
        [string]$Name,
        [string]$Tool,
        [string]$ArgsJson
    )

    $out = & $ControllerExe "--run-dir" $RunDirectory "call" "--tool" $Tool "--args-json" $ArgsJson 2>&1 | Out-String
    $code = $LASTEXITCODE
    Set-Content -LiteralPath (Join-Path $RunDirectory ("controller-" + $Name + ".json")) -Value $out -Encoding utf8
    if ($code -ne 0) {
        Write-Step ("FAIL: " + $Name + " exit=" + $code)
        Write-Host $out.Trim()
        throw ("Generic call failed: " + $Name)
    }
    return ($out | ConvertFrom-Json)
}

# ---- Pre-check -----------------------------------------------------------
$targets = @('RimWorld', 'RimWorldAutoTestHarness.Controller')
$pre = @()
foreach ($name in $targets) {
    $ps = Get-Process -Name $name -ErrorAction SilentlyContinue
    if ($ps) {
        $pre += $ps | ForEach-Object { $_.ProcessName + ":" + $_.Id }
    }
}
if ($pre.Count -gt 0) {
    throw ("Pre-check failed, target processes already running: " + ($pre -join ", "))
}
$results.preCheck = "PASS"

# ---- Start launcher (keep game alive) ------------------------------------
Write-Step "Starting launcher with -NoAutoExit"
. (Join-Path $RepoRoot 'launcher/lib/HarnessStorage.ps1')
$runsRoot = Get-HarnessRunsRoot
$existingRuns = @(Get-ChildItem -LiteralPath $runsRoot -Directory | ForEach-Object { $_.Name })
$tag = [Guid]::NewGuid().ToString("N").Substring(0, 8)
$launchOut = Join-Path $env:TEMP ("rath-semantic-launcher-" + $tag + ".log")
$launchErr = Join-Path $env:TEMP ("rath-semantic-launcher-err-" + $tag + ".log")

$launcherArgs = @(
    "-NoProfile",
    "-ExecutionPolicy", "Bypass",
    "-File", (Join-Path $RepoRoot "launcher\run-tests.ps1"),
    "-RimWorldPath", $RimWorldPath,
    "-Profile", $Profile,
    "-Case", "Harness.SelfTest.Basic",
    "-NoAutoExit"
)
$launcher = Start-Process -FilePath "powershell.exe" -ArgumentList $launcherArgs -PassThru -WindowStyle Hidden -RedirectStandardOutput $launchOut -RedirectStandardError $launchErr

$runDir = $null
$deadline = (Get-Date).AddSeconds(120)
while ($null -eq $runDir -and (Get-Date) -lt $deadline) {
    $new = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { $_.Name -notin $existingRuns } | Sort-Object CreationTime -Descending | Select-Object -First 1
    if ($null -ne $new) {
        $runDir = $new.FullName
    }
    Start-Sleep -Milliseconds 150
}

$launcher.WaitForExit(180) | Out-Null
if ($null -eq $runDir) {
    throw "Launcher did not create a run directory."
}

$launcherText = ""
if (Test-Path -LiteralPath $launchOut) {
    $launcherText = Get-Content -LiteralPath $launchOut -Raw
}
if ($launcherText -notmatch "Complete\. PASS=1 FAIL=0 ERROR=0") {
    Write-Step ("FAIL: launcher did not report PASS. Output:")
    Write-Host $launcherText
    throw "Launcher did not complete the Basic bridge run successfully."
}

$deadline2 = (Get-Date).AddSeconds(60)
$gameAlive = $false
while ((Get-Date) -lt $deadline2) {
    if (Get-Process -Name RimWorld -ErrorAction SilentlyContinue) {
        $gameAlive = $true
        break
    }
    Start-Sleep -Milliseconds 250
}
if (-not $gameAlive) {
    throw "RimWorld was not alive after the launcher completed."
}

$results.runDirectory = $runDir
$results.launcher = "PASS (Basic + Runtime Agent, game alive)"
Write-Step ("Run directory: " + $runDir)

# ---- Semantic scenario ---------------------------------------------------
$ready = Invoke-Controller -RunDirectory $runDir -Name "game-ensure-ready" -CommandArgs @("game-ensure-ready")
if (-not ($ready.ok -and $ready.playable -and $ready.programState -eq "Playing" -and $ready.mapCount -ge 1)) {
    throw "game.ensure_ready did not produce a playable game."
}
$results.gameEnsureReady = $ready
Write-Step ("game.ensure_ready: alreadyReady=" + $ready.alreadyReady + " ticks=" + $ready.ticksGame)

# Bootstrap: pick a colonist through the generic escape hatch, then use the semantic API.
$colonists = Invoke-GenericCall -RunDirectory $runDir -Name "bootstrap-colonists" -Tool "rimworld/list_colonists" -ArgsJson '{\"currentMapOnly\":true}'
$firstPawn = @($colonists.result.colonists) | Select-Object -First 1
if ($null -eq $firstPawn) {
    throw "No colonist found on the current map."
}
$pawnId = [string]$firstPawn.pawnId
$pawnName = [string]$firstPawn.name
Write-Step ("Bootstrap pawn: " + $pawnId + " / " + $pawnName)

$found = Invoke-Controller -RunDirectory $runDir -Name "pawn-find" -CommandArgs @("pawn-find", "--pawn-id", $pawnId)
if (-not ($found.ok -and $found.pawn.pawnId -eq $pawnId)) {
    throw "pawn.find did not resolve the bootstrap pawn."
}
$results.pawnFind = $found

$before = Invoke-Controller -RunDirectory $runDir -Name "pawn-snapshot-before" -CommandArgs @("pawn-snapshot", "--pawn-id", $pawnId)
$startX = [int]$before.pawn.position.x
$startZ = [int]$before.pawn.position.z
$results.pawnBefore = $before.pawn
Write-Step ("Baseline: " + $pawnId + " @ (" + $startX + "," + $startZ + ") job=" + $before.pawn.job)

$draftTrue = Invoke-Controller -RunDirectory $runDir -Name "action-draft-true" -CommandArgs @("action-draft", "--pawn-id", $pawnId, "--drafted", "true")
if (-not ($draftTrue.verified -and $draftTrue.afterDrafted)) {
    throw "action.draft(true) was not verified."
}
$results.draftTrue = $draftTrue
Write-Step "action.draft(true) verified"

$jobLogging = Invoke-GenericCall -RunDirectory $runDir -Name "set-colonist-job-logging" -Tool "rimworld/set_colonist_job_logging" -ArgsJson ('{\"pawnId\":\"' + $pawnId + '\",\"enabled\":true}')
$results.jobLogging = $jobLogging.result
Write-Step ("Job logging enabled, cursor=" + $jobLogging.result.logCursor)

# Choose a walkable nearby target (5-10 cells away) using the generic cell query.
$offsets = @(
    @{ dx = 7; dz = 5 }, @{ dx = 8; dz = 3 }, @{ dx = 6; dz = 6 },
    @{ dx = 9; dz = 2 }, @{ dx = 5; dz = 7 }, @{ dx = -7; dz = -5 },
    @{ dx = -8; dz = -3 }, @{ dx = -6; dz = -6 }, @{ dx = -9; dz = -2 },
    @{ dx = -5; dz = 7 }, @{ dx = 5; dz = -7 }, @{ dx = -5; dz = -7 }
)
$targetX = $null
$targetZ = $null
foreach ($offset in $offsets) {
    $tx = $startX + $offset.dx
    $tz = $startZ + $offset.dz
    if ($tx -lt 0 -or $tz -lt 0 -or $tx -gt 249 -or $tz -gt 249) {
        continue
    }
    $cell = Invoke-GenericCall -RunDirectory $runDir -Name ("cell-" + $tx + "-" + $tz) -Tool "rimworld/get_cell_info" -ArgsJson ('{\"x\":' + $tx + ',\"z\":' + $tz + '}')
    if ($cell.result.cell.walkable -and @($cell.result.cell.things).Count -eq 0) {
        $targetX = $tx
        $targetZ = $tz
        break
    }
}
if ($null -eq $targetX) {
    throw "Could not find a walkable empty target cell near the pawn."
}
$results.moveTarget = @{ x = $targetX; z = $targetZ }
Write-Step ("Move target: (" + $targetX + "," + $targetZ + ")")

$move = Invoke-Controller -RunDirectory $runDir -Name "action-move" -CommandArgs @("action-move", "--pawn-id", $pawnId, "--target-x", ([string]$targetX), "--target-z", ([string]$targetZ))
if (-not ($move.reached -and $move.verified)) {
    throw "action.move did not reach and verify the target."
}
$results.move = $move
Write-Step ("action.move reached: end=(" + $move.end.x + "," + $move.end.z + ") job=" + $move.jobDef + " op=" + $move.operationId + " ticks=" + $move.elapsedGameTicks)

$after = Invoke-Controller -RunDirectory $runDir -Name "pawn-snapshot-after" -CommandArgs @("pawn-snapshot", "--pawn-id", $pawnId)
if (-not ($after.pawn.pawnId -eq $pawnId -and [int]$after.pawn.position.x -eq $targetX -and [int]$after.pawn.position.z -eq $targetZ)) {
    throw "pawn.snapshot after move did not confirm the same pawn at the target cell."
}
$results.pawnAfter = $after.pawn
Write-Step ("After: " + $after.pawn.pawnId + " @ (" + $after.pawn.position.x + "," + $after.pawn.position.z + ") job=" + $after.pawn.job)

$opsSummary = [ordered]@{}
if ($move.operationId) {
    $ops = Invoke-Controller -RunDirectory $runDir -Name "evidence-operations" -CommandArgs @("evidence-operations", "--limit", "40", "--operation-id", ([string]$move.operationId))
    $opsSummary.moveOperationId = $move.operationId
    $opsSummary.count = $ops.count
    $results.evidenceOperations = $ops
} else {
    $ops = Invoke-Controller -RunDirectory $runDir -Name "evidence-operations" -CommandArgs @("evidence-operations", "--limit", "40")
    $opsSummary.moveOperationId = $null
    $opsSummary.count = $ops.count
    $results.evidenceOperations = $ops
}
Write-Step ("evidence.operations: count=" + $opsSummary.count)

$logs = Invoke-Controller -RunDirectory $runDir -Name "evidence-logs" -CommandArgs @("evidence-logs", "--limit", "80")
$messages = @($logs.logs | ForEach-Object { [string]$_.message })
$gotoHits = @($messages | Where-Object { $_ -match 'Goto' }).Count
$orderedHits = @($messages | Where-Object { $_ -match 'TryTakeOrderedJob' }).Count
$startJobHits = @($messages | Where-Object { $_ -match 'StartJob' }).Count
$results.logsSummary = [ordered]@{
    count = $logs.count
    gotoHits = $gotoHits
    tryTakeOrderedJobHits = $orderedHits
    startJobHits = $startJobHits
}
if (($gotoHits + $orderedHits + $startJobHits) -lt 1) {
    throw "evidence.logs did not show a gameplay order/job path (Goto/TryTakeOrderedJob/StartJob)."
}
Write-Step ("evidence.logs: count=" + $logs.count + " goto=" + $gotoHits + " ordered=" + $orderedHits + " startJob=" + $startJobHits)

$draftFalse = Invoke-Controller -RunDirectory $runDir -Name "action-draft-false" -CommandArgs @("action-draft", "--pawn-id", $pawnId, "--drafted", "false")
if (-not ($draftFalse.verified -and -not $draftFalse.afterDrafted)) {
    throw "action.draft(false) cleanup was not verified."
}
$results.draftFalse = $draftFalse
Write-Step "action.draft(false) cleanup verified"

# ---- Evidence file -------------------------------------------------------
$scenario = [ordered]@{
    run = $runDir
    pawn = [ordered]@{
        pawnId = $pawnId
        name = $pawnName
        start = [ordered]@{ x = $startX; z = $startZ }
        target = [ordered]@{ x = $targetX; z = $targetZ }
    }
    gameEnsureReady = $ready
    before = $before.pawn
    draftTrue = $draftTrue
    jobLogging = $jobLogging.result
    move = $move
    after = $after.pawn
    logsSummary = $results.logsSummary
    operationsSummary = $opsSummary
    draftFalse = $draftFalse
}
$scenarioPath = Join-Path $runDir "SemanticScenario.json"
$scenario | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $scenarioPath -Encoding utf8
$results.semanticScenario = $scenarioPath
Write-Step ("SemanticScenario.json written: " + $scenarioPath)

# ---- Cleanup -------------------------------------------------------------
. (Join-Path $PSScriptRoot 'helpers\owned-smoke-game.ps1')
Close-SmokeRunGame $runDir

Start-Sleep -Milliseconds 800
$left = @()
foreach ($name in $targets) {
    $ps = Get-Process -Name $name -ErrorAction SilentlyContinue
    if ($ps) {
        $left += $ps | ForEach-Object { $_.ProcessName + ":" + $_.Id }
    }
}
if ($left.Count -gt 0) {
    $results.cleanup = "FAIL: " + ($left -join ", ")
    Write-Step ("FAIL: residual processes: " + ($left -join ", "))
    exit 1
}
$results.cleanup = "PASS"
Write-Step "Cleanup: no residual RimWorld/Controller"

$results | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $runDir "SemanticScenarioSummary.json") -Encoding utf8
Write-Step "M2.5-D1 semantic runtime scenario PASS"
exit 0
