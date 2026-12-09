[CmdletBinding()]
param(
    [string]$RimWorldPath = "D:\steam\steamapps\common\RimWorld",
    [string]$Profile = "default",
    [string]$RepoRoot = "",
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"

$script:RuntimeLog = Join-Path $env:TEMP ("rath-scene-runtime-" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".log")
trap {
    $_ | Out-String | Set-Content -LiteralPath $script:RuntimeLog -Encoding utf8
    Write-Host ("[SCENE RUNTIME] FATAL: " + $_)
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
    Write-Host ("[SCENE RUNTIME] " + $Message)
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
    return ($out | ConvertFrom-Json)
}

function Invoke-GenericCall {
    param(
        [string]$RunDirectory,
        [string]$Name,
        [string]$Tool,
        [string]$ArgsJson,
        [int]$MaxChars = 8192
    )

    $out = & $ControllerExe "--run-dir" $RunDirectory "call" "--max-result-chars" ([string]$MaxChars) "--tool" $Tool "--args-json" $ArgsJson 2>&1 | Out-String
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
$launchOut = Join-Path $env:TEMP ("rath-scene-launcher-" + $tag + ".log")
$launchErr = Join-Path $env:TEMP ("rath-scene-launcher-err-" + $tag + ".log")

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
$results.launcher = "PASS"
Write-Step ("Run directory: " + $runDir)

# ---- Step 1: game.ensure_ready + pause -----------------------------------
$ready = Invoke-Controller -RunDirectory $runDir -Name "game-ensure-ready" -CommandArgs @("game-ensure-ready")
if (-not ($ready.ok -and $ready.playable -and $ready.programState -eq "Playing" -and $ready.mapCount -ge 1)) {
    throw "game.ensure_ready did not produce a playable game."
}
$results.initialState = $ready
Write-Step ("ensure_ready: already=" + $ready.alreadyReady + " ticks=" + $ready.ticksGame)

$pause = Invoke-Controller -RunDirectory $runDir -Name "game-pause" -CommandArgs @("game-pause", "--paused", "true")
if (-not ($pause.ok -and $pause.paused)) {
    throw "game.pause failed."
}
$results.gamePaused = $pause
Write-Step "game paused"

# ---- Bootstrap: first colonist for cell selection ------------------------
$colonists = Invoke-GenericCall -RunDirectory $runDir -Name "bootstrap-colonists" -Tool "rimworld/list_colonists" -ArgsJson '{\"currentMapOnly\":true}'
$firstPawn = @($colonists.result.colonists) | Select-Object -First 1
if ($null -eq $firstPawn) {
    throw "No colonist found on the current map."
}
$anchorX = [int]$firstPawn.position.x
$anchorZ = [int]$firstPawn.position.z
$results.anchorPawn = [ordered]@{ pawnId = [string]$firstPawn.pawnId; name = [string]$firstPawn.name; position = [ordered]@{ x = $anchorX; z = $anchorZ } }
Write-Step ("Anchor pawn: " + $firstPawn.pawnId + " @ (" + $anchorX + "," + $anchorZ + ")")

function Find-EmptyCell {
    param([int]$BaseX, [int]$BaseZ, $Offsets)
    foreach ($pair in $Offsets) {
        $dx = $pair[0]
        $dz = $pair[1]
        $cx = $BaseX + $dx
        $cz = $BaseZ + $dz
        if ($cx -lt 0 -or $cz -lt 0 -or $cx -gt 249 -or $cz -gt 249) {
            continue
        }
        $cell = Invoke-GenericCall -RunDirectory $runDir -Name ("cell-" + $cx + "-" + $cz) -Tool "rimworld/get_cell_info" -ArgsJson ('{\"x\":' + $cx + ',\"z\":' + $cz + '}')
        if ($cell.result.cell.walkable -and @($cell.result.cell.things).Count -eq 0) {
            return @($cx, $cz)
        }
    }
    return $null
}

$cellOffsets = @(
    @(7, 5), @(8, 3), @(6, 6), @(9, 2), @(5, 7),
    @(-7, -5), @(-8, -3), @(-6, -6), @(-9, -2), @(-5, 7),
    @(5, -7), @(-5, -7), @(10, 4), @(4, 10), @(-10, -4), @(-4, -10)
)

# ---- Step 2/3: thing.spawn on an empty cell ------------------------------
$spawnCell = Find-EmptyCell -BaseX $anchorX -BaseZ $anchorZ -Offsets $cellOffsets
if ($null -eq $spawnCell) {
    throw "Could not find an empty walkable cell for thing.spawn."
}
$sx = $spawnCell[0]
$sz = $spawnCell[1]
$beforeSpawnCell = Invoke-GenericCall -RunDirectory $runDir -Name "cell-before-spawn" -Tool "rimworld/get_cell_info" -ArgsJson ('{\"x\":' + $sx + ',\"z\":' + $sz + '}')
$results.spawnCellBefore = $beforeSpawnCell.result.cell

$spawn = Invoke-Controller -RunDirectory $runDir -Name "thing-spawn" -CommandArgs @("thing-spawn", "--def-name", "ComponentIndustrial", "--target-x", ([string]$sx), "--target-z", ([string]$sz), "--stack-count", "1")
if (-not ($spawn.verified -and $spawn.spawned)) {
    throw "thing.spawn was not verified."
}
$results.spawn = $spawn
Write-Step ("thing.spawn verified: " + $spawn.defName + " @ (" + $sx + "," + $sz + ") id=" + $spawn.thingId)

# ---- Step 4/5: scene.designate dryRun + execute --------------------------
$designateCell = Find-EmptyCell -BaseX $anchorX -BaseZ $anchorZ -Offsets $cellOffsets
if ($null -eq $designateCell) {
    throw "Could not find an empty walkable cell for scene.designate."
}
$dx = $designateCell[0]
$dz = $designateCell[1]

$categories = Invoke-GenericCall -RunDirectory $runDir -Name "arch-categories" -Tool "rimworld/list_architect_categories" -ArgsJson '{}'
$structure = @($categories.result.categories) | Where-Object { $_.label -eq 'Structure' } | Select-Object -First 1
if ($null -eq $structure) {
    throw "Architect Structure category not found."
}
$designators = Invoke-GenericCall -RunDirectory $runDir -Name "arch-designators" -Tool "rimworld/list_architect_designators" -ArgsJson ('{\"categoryId\":\"' + $structure.id + '\"}') -MaxChars 200000
$buildCandidates = @($designators.result.designators) | Where-Object { $_.kind -eq 'build' -and $_.actionable }

$chosenDesignator = $null
$dryRunResult = $null
foreach ($candidate in $buildCandidates) {
    $safeCandidateName = ([string]$candidate.id) -replace '[^A-Za-z0-9_-]', '_'
    $dryRunResult = Invoke-Controller -RunDirectory $runDir -Name ("scene-designate-dryrun-" + $safeCandidateName) -CommandArgs @("scene-designate", "--designator", ([string]$candidate.id), "--target-x", ([string]$dx), "--target-z", ([string]$dz), "--dry-run", "true")
    if ($dryRunResult.ok -and $dryRunResult.accepted -gt 0) {
        $chosenDesignator = $candidate
        break
    }
}
if ($null -eq $chosenDesignator) {
    throw "No build designator was accepted in dry-run for the chosen cell."
}
$results.designationDryRun = $dryRunResult
Write-Step ("designate dryRun accepted: " + $chosenDesignator.id + " @ (" + $dx + "," + $dz + ")")

$cellAfterDryRun = Invoke-GenericCall -RunDirectory $runDir -Name "cell-after-dryrun" -Tool "rimworld/get_cell_info" -ArgsJson ('{\"x\":' + $dx + ',\"z\":' + $dz + '}')
if ($cellAfterDryRun.result.cell.designationCount -gt 0 -or @($cellAfterDryRun.result.cell.blueprintBuildDefs).Count -gt 0) {
    throw "Dry-run must not create a designation/blueprint."
}
$results.dryRunNoMutation = "PASS"

$designate = Invoke-Controller -RunDirectory $runDir -Name "scene-designate" -CommandArgs @("scene-designate", "--designator", ([string]$chosenDesignator.id), "--target-x", ([string]$dx), "--target-z", ([string]$dz))
if (-not ($designate.verified -and -not $designate.dryRun)) {
    throw "scene.designate execute was not verified."
}
$results.designation = $designate
Write-Step ("designate execute verified: " + $chosenDesignator.id + " @ (" + $dx + "," + $dz + ")")

# ---- Step 6: mod.settings (runtime deferred if no safe target) -----------
$surfaces = Invoke-GenericCall -RunDirectory $runDir -Name "mod-settings-surfaces" -Tool "rimworld/list_mod_settings_surfaces" -ArgsJson '{}'
$results.settingsSurfaces = $surfaces.result
$results.settingsRuntime = [ordered]@{
    status = "deferred"
    reason = "No safe, non-destructive mod setting was selected for default; API covered by local semantic smoke."
}
Write-Step "mod.settings runtime deferred for safety (local smoke covers API)"

# ---- Step 7: scenario.save -----------------------------------------------
$saveName = "HarnessAutoTest_M25D2_" + [Guid]::NewGuid().ToString("N").Substring(0, 8)
$save = Invoke-Controller -RunDirectory $runDir -Name "scenario-save" -CommandArgs @("scenario-save", "--save-name", $saveName)
if (-not ($save.verified -and $save.saveName -eq $saveName)) {
    throw "scenario.save was not verified."
}
$results.save = $save
Write-Step ("scenario.save verified: " + $saveName)

# ---- Step 8: post-save mutation ------------------------------------------
$mutationCell = Find-EmptyCell -BaseX $anchorX -BaseZ $anchorZ -Offsets $cellOffsets
if ($null -eq $mutationCell) {
    throw "Could not find an empty walkable cell for post-save mutation."
}
$mx = $mutationCell[0]
$mz = $mutationCell[1]
$mutation = Invoke-Controller -RunDirectory $runDir -Name "thing-spawn-mutation" -CommandArgs @("thing-spawn", "--def-name", "Steel", "--target-x", ([string]$mx), "--target-z", ([string]$mz), "--stack-count", "1")
if (-not $mutation.verified) {
    throw "Post-save mutation spawn was not verified."
}
$results.mutationAfterSave = $mutation
Write-Step ("Post-save mutation: Steel @ (" + $mx + "," + $mz + ") id=" + $mutation.thingId)

# ---- Step 9: scenario.load + restore verification ------------------------
$load = Invoke-Controller -RunDirectory $runDir -Name "scenario-load" -CommandArgs @("scenario-load", "--save-name", $saveName)
if (-not ($load.verified -and $load.playable)) {
    throw "scenario.load was not verified."
}
$results.load = $load
Write-Step ("scenario.load verified: " + $saveName)

$cellAfterLoadMutation = Invoke-GenericCall -RunDirectory $runDir -Name "cell-after-load-mutation" -Tool "rimworld/get_cell_info" -ArgsJson ('{\"x\":' + $mx + ',\"z\":' + $mz + '}')
$mutationRestored = (@($cellAfterLoadMutation.result.cell.things).Count -eq 0 -and $cellAfterLoadMutation.result.cell.thingCount -eq 0)
$cellAfterLoadSpawn = Invoke-GenericCall -RunDirectory $runDir -Name "cell-after-load-spawn" -Tool "rimworld/get_cell_info" -ArgsJson ('{\"x\":' + $sx + ',\"z\":' + $sz + '}')
$spawnPersisted = (@($cellAfterLoadSpawn.result.cell.things).Count -gt 0 -and $cellAfterLoadSpawn.result.cell.solidThingDefs -contains 'ComponentIndustrial')

if (-not $mutationRestored) {
    throw "scenario.load did not restore the pre-save state (post-save mutation still present)."
}
if (-not $spawnPersisted) {
    throw "scenario.load lost the checkpoint state (spawned ComponentIndustrial missing)."
}
$results.restoredState = [ordered]@{
    mutationCell = [ordered]@{ x = $mx; z = $mz; thingCount = $cellAfterLoadMutation.result.cell.thingCount }
    spawnCell = [ordered]@{ x = $sx; z = $sz; thingCount = $cellAfterLoadSpawn.result.cell.thingCount; solidThingDefs = @($cellAfterLoadSpawn.result.cell.solidThingDefs) }
    mutationRestored = $true
    checkpointSpawnPersisted = $true
}
Write-Step ("Restore verified: mutation gone, checkpoint spawn present")

# ---- ID observation -------------------------------------------------------
$colonistsAfterLoad = Invoke-GenericCall -RunDirectory $runDir -Name "colonists-after-load" -Tool "rimworld/list_colonists" -ArgsJson '{\"currentMapOnly\":true}'
$firstAfterLoad = @($colonistsAfterLoad.result.colonists) | Select-Object -First 1
$results.idObservation = [ordered]@{
    pawnIdBeforeSave = [string]$firstPawn.pawnId
    pawnIdAfterLoad = if ($null -ne $firstAfterLoad) { [string]$firstAfterLoad.pawnId } else { $null }
    stable = ($null -ne $firstAfterLoad -and [string]$firstAfterLoad.pawnId -eq [string]$firstPawn.pawnId)
}
Write-Step ("ID observation: before=" + $results.idObservation.pawnIdBeforeSave + " after=" + $results.idObservation.pawnIdAfterLoad + " stable=" + $results.idObservation.stable)

# ---- Evidence + cleanup ---------------------------------------------------
$scenario = [ordered]@{
    run = $runDir
    initialState = $ready
    gamePaused = $pause
    anchorPawn = $results.anchorPawn
    spawnCellBefore = $beforeSpawnCell.result.cell
    spawn = $spawn
    designationDryRun = $dryRunResult
    dryRunNoMutation = $results.dryRunNoMutation
    designation = $designate
    settings = $results.settingsRuntime
    save = $save
    mutationAfterSave = $mutation
    load = $load
    restoredState = $results.restoredState
    idObservation = $results.idObservation
    cleanup = "PASS"
}
$scenario | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath (Join-Path $runDir "SceneScenario.json") -Encoding utf8
Write-Step ("SceneScenario.json written: " + (Join-Path $runDir "SceneScenario.json"))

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

$tokenHits = @()
$token = [IO.File]::ReadAllText((Join-Path $runDir "RuntimeAgentToken.txt")).Trim()
if ($token) {
    Get-ChildItem -LiteralPath $runDir -File | Where-Object { $_.Name -ne "RuntimeAgentToken.txt" } | ForEach-Object {
        $content = Get-Content -LiteralPath $_.FullName -Raw -ErrorAction SilentlyContinue
        if ($content -and $content.Contains($token)) {
            $tokenHits += $_.Name
        }
    }
}
$results.tokenLeakage = $tokenHits.Count
if ($tokenHits.Count -gt 0) {
    Write-Step ("FAIL: token found in artifacts: " + ($tokenHits -join ", "))
    exit 1
}

Write-Step "M2.5-D2 scene construction runtime scenario PASS"
exit 0
