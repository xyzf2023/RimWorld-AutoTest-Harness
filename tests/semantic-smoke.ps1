[CmdletBinding()]
param(
    [string]$ControllerExe = "",
    [switch]$WarmResetOnly,
    [switch]$WarmInitOnly
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
    $ControllerExe = Join-Path $scriptDir "..\bin\controller\RimWorldAutoTestHarness.Controller.exe"
}

$ToolNames = @(
    "harness/get_status",
    "rimworld/get_game_info",
    "rimworld/pause_game",
    "rimworld/step_game_ticks",
    "rimworld/start_debug_game_ready",
    "rimworld/list_colonists",
    "rimworld/get_map_target_info",
    "rimworld/get_cell_info",
    "rimworld/select_pawn",
    "rimworld/set_draft",
    "rimworld/open_context_menu",
    "rimworld/spawn_thing",
    "rimworld/apply_architect_designator",
    "rimworld/get_mod_settings",
    "rimworld/update_mod_settings",
    "rimworld/save_game",
    "rimworld/list_saves",
    "rimworld/load_game_ready",
    "rimworld/get_start_preset_result",
    "harness/list_logs",
    "harness/list_operations"
)

function New-Pawn {
    param(
        [string]$PawnId,
        [string]$Name,
        [int]$X,
        [int]$Z,
        [bool]$Drafted = $false,
        [string]$Job = "Wait_Wander"
    )
    return [ordered]@{
        pawnId = $PawnId
        name = $Name
        fullName = "Test " + $Name
        kindDef = "Colonist"
        faction = "Test Faction"
        factionDef = "PlayerColony"
        factionIsPlayer = $true
        mapId = "Map_0"
        mapIndex = 0
        position = [ordered]@{ x = $X; z = $Z }
        drafted = $Drafted
        dead = $false
        downed = $false
        spawned = $true
        job = $Job
        mentalState = $null
        humanlike = $true
        animal = $false
        mechanoid = $false
        insect = $false
    }
}

function Start-FakeAgentServer {
    param(
        [string]$ScenarioPath,
        [string]$OutPrefix
    )

    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    $job = Start-Job -ArgumentList $ScenarioPath, $OutPrefix, $ToolNames -ScriptBlock {
        param($ScenarioPath, $OutPrefix, $ToolNames)

        $scenario = Get-Content -LiteralPath $ScenarioPath -Raw | ConvertFrom-Json

        . $using:fixtureHelper
        Initialize-AgentFixture $OutPrefix
        $script:pauseCalls = 0

        function Find-Pawn([string]$pawnId) {
            for ($i = 0; $i -lt $scenario.colonists.Count; $i++) {
                if ([string]$scenario.colonists[$i].pawnId -eq $pawnId) {
                    return $i
                }
            }
            return -1
        }

        function Get-FixtureState {
            return [ordered]@{
                programState = $scenario.programState
                playable = $scenario.playable
                currentMapId = $scenario.mapId
                mapCount = $scenario.mapCount
                paused = $scenario.paused
                screenFading = $false
                fadeOverlayAlpha = 0
                screenFadeClear = $true
                visualReady = $scenario.playable
                automationReady = $scenario.playable
            }
        }

        function Handle-Call([IO.Stream]$s, [string]$id, $paramsObj) {
            $tool = [string]$paramsObj.name
            $args = $paramsObj.arguments

            switch ($tool) {
                "harness/get_status" {
                    $result = [ordered]@{
                        success = $true
                        state = (Get-FixtureState)
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/get_game_info" {
                    $result = [ordered]@{
                        success = $true
                        status = "game_loaded"
                        ticksGame = $scenario.ticksGame
                        state = (Get-FixtureState)
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/pause_game" {
                    $script:pauseCalls++
                    if ($scenario.rejectPause -or ($script:pauseCalls -eq 2 -and $scenario.rejectPostLoadPause)) {
                        Send-AgentFixtureError $s $id 'Pause failed after loading the baseline.'
                        return
                    }
                    if ($script:pauseCalls -eq 2 -and $null -ne $scenario.postLoadTicksGame) {
                        $scenario.ticksGame = $scenario.postLoadTicksGame
                    }
                    $scenario.paused = [bool]$args.pause
                    $result = [ordered]@{ success = $true; paused = $scenario.paused }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/step_game_ticks" {
                    $requested = [int]$args.ticks
                    $delta = $requested
                    if ($scenario.stepDeltaOverride) { $delta = $requested + [int]$scenario.stepDeltaOverride }
                    $start = [long]$scenario.ticksGame
                    $scenario.ticksGame = $start + $delta
                    $result = [ordered]@{
                        success = $true
                        advancedTicks = $requested
                        startTicksGame = $start
                        endTicksGame = $scenario.ticksGame
                        status = "completed"
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/start_debug_game_ready" {
                    $scenario.playable = $true
                    $scenario.programState = "Playing"
                    $scenario.mapId = "Map_0"
                    $scenario.mapCount = 1
                    $result = [ordered]@{
                        success = $true
                        state = [ordered]@{
                            programState = "Playing"
                            playable = $true
                            currentMapId = "Map_0"
                            mapCount = 1
                        }
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/list_colonists" {
                    $result = [ordered]@{
                        success = $true
                        count = @($scenario.colonists).Count
                        colonists = @($scenario.colonists)
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/get_map_target_info" {
                    $idx = Find-Pawn ([string]$args.pawnId)
                    if ($idx -lt 0) {
                        $err = [ordered]@{ code = -31004; message = "Resource not found: " + $args.pawnId }

                        Send-AgentFixtureError $s $id $err.message
                        return
                    }
                    $pawn = $scenario.colonists[$idx]
                    if ($scenario.moveMode -eq "reached" -and $scenario.moveOrdered -and -not $scenario.moveApplied) {
                        $pawn.position.x = [int]$scenario.moveTarget.x
                        $pawn.position.z = [int]$scenario.moveTarget.z
                        $pawn.job = "Idle"
                        $scenario.moveApplied = $true
                    }
                    elseif ($scenario.moveMode -eq "downed" -and $scenario.moveOrdered) {
                        $pawn.downed = $true
                    }
                    $result = [ordered]@{
                        success = $true
                        kind = "pawn"
                        pawnId = $pawn.pawnId
                        mapId = "Map_0"
                        target = $pawn
                        cellRect = [ordered]@{ x = $pawn.position.x; z = $pawn.position.z; width = 1; height = 1 }
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/get_cell_info" {
                    $thingCount = 0
                    $solidDefs = @()
                    $things = @()
                    $designationCount = 0
                    $blueprints = @()
                    $designations = @()
                    if ($scenario.cellHasSpawn) {
                        $thingCount = 1
                        $solidDefs = @($scenario.spawnDefName)
                        $things = @([ordered]@{ defName = $scenario.spawnDefName; label = "Component" })
                    }
                    if ($scenario.cellDesignation) {
                        $designationCount = 1
                        $blueprints = @("Wall")
                        $designations = @([ordered]@{ defName = "Designator" })
                    }
                    $result = [ordered]@{
                        success = $true
                        cell = [ordered]@{
                            x = [int]$args.x
                            z = [int]$args.z
                            walkable = $scenario.cellWalkable
                            thingCount = $thingCount
                            solidThingDefs = $solidDefs
                            blueprintBuildDefs = $blueprints
                            designationCount = $designationCount
                            things = $things
                            designations = $designations
                        }
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/select_pawn" {
                    $result = [ordered]@{ success = $true }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/set_draft" {
                    $idx = Find-Pawn ([string]$args.pawnId)
                    if ($scenario.draftApply -and $idx -ge 0) {
                        $scenario.colonists[$idx].drafted = [bool]$args.drafted
                        $scenario.colonists[$idx].job = if ([bool]$args.drafted) { "Wait_Combat" } else { "GotoWander" }
                    }
                    $pawn = if ($idx -ge 0) { $scenario.colonists[$idx] } else { $null }
                    $result = [ordered]@{
                        success = $true
                        drafted = [bool]$args.drafted
                        pawn = $pawn
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/open_context_menu" {
                    $scenario.moveOrdered = $true
                    $idx = Find-Pawn ([string]$scenario.movePawnId)
                    if ($idx -ge 0) {
                        $scenario.colonists[$idx].job = "Goto"
                    }
                    $result = [ordered]@{
                        success = $true
                        menuId = 1
                        optionCount = 0
                        options = @()
                        operation = [ordered]@{
                            OperationId = "op_semantic_move_test"
                            CapabilityId = "rimworld/open_context_menu"
                            Success = $true
                            Status = 2
                            StartedAtUtc = "2026-08-10T00:00:00Z"
                            CompletedAtUtc = "2026-08-10T00:00:01Z"
                            DurationMs = 1
                        }
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/spawn_thing" {
                    if ($scenario.spawnUnknownDef) {
                        $err = [ordered]@{ code = -31004; message = "ThingDef not found: " + $args.defName }

                        Send-AgentFixtureError $s $id $err.message
                        return
                    }
                    if ($scenario.spawnApply) {
                        $scenario.cellHasSpawn = $true
                        $scenario.spawnDefName = [string]$args.defName
                    }
                    $result = [ordered]@{
                        success = $true
                        thingId = "Thing_TestSpawn"
                        defName = [string]$args.defName
                        stackCount = if ($null -ne $args.stackCount) { [int]$args.stackCount } else { 1 }
                        cell = [ordered]@{ x = [int]$args.x; z = [int]$args.z }
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/apply_architect_designator" {
                    $width = if ($null -ne $args.width) { [int]$args.width } else { 1 }
                    $height = if ($null -ne $args.height) { [int]$args.height } else { 1 }
                    $requested = $width * $height
                    $accept = if ([bool]$args.dryRun) { $scenario.designatorAccept } else { $scenario.designatorApplies }
                    $accepted = if ($accept) { $requested } else { 0 }
                    if (-not [bool]$args.dryRun -and $scenario.designatorApplies -and $scenario.designatorVerifyApply) {
                        $scenario.cellDesignation = $true
                    }
                    $rejectedCells = @()
                    if (-not $accept) {
                        for ($i = 0; $i -lt $requested; $i++) {
                            $rejectedCells += [ordered]@{ x = [int]$args.x; z = [int]$args.z; accepted = $false; reason = "Test reject" }
                        }
                    }
                    $result = [ordered]@{
                        success = $true
                        dryRun = [bool]$args.dryRun
                        requestedCellCount = $requested
                        acceptedCellCount = $accepted
                        rejectedCellCount = $requested - $accepted
                        appliedCellCount = if (-not [bool]$args.dryRun -and $accept) { $accepted } else { 0 }
                        rejectedCells = $rejectedCells
                        keepSelected = [bool]$args.keepSelected
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/get_mod_settings" {
                    $result = [ordered]@{
                        success = $true
                        modId = [string]$args.modId
                        settings = $scenario.modSettings
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/update_mod_settings" {
                    if ($scenario.settingsApply -and $args.values) {
                        foreach ($prop in $args.values.PSObject.Properties) {
                            $scenario.modSettings.($prop.Name) = $prop.Value
                        }
                    }
                    $result = [ordered]@{
                        success = $true
                        settings = $scenario.modSettings
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/save_game" {
                    if ($scenario.saveApply) {
                        $scenario.saves = @($scenario.saves) + [ordered]@{ fileName = [string]$args.saveName; name = [string]$args.saveName }
                    }
                    $result = [ordered]@{
                        success = $true
                        operation = [ordered]@{
                            OperationId = "op_save_test"
                            CapabilityId = "rimworld/save_game"
                            Success = $true
                            Status = 2
                            StartedAtUtc = "2026-08-10T00:00:00Z"
                            CompletedAtUtc = "2026-08-10T00:00:01Z"
                            DurationMs = 1
                        }
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/list_saves" {
                    $result = [ordered]@{ success = $true; saves = @($scenario.saves) }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/load_game_ready" {
                    $found = $false
                    foreach ($save in @($scenario.saves)) {
                        if ([string]$save.fileName -eq [string]$args.saveName -or [string]$save.name -eq [string]$args.saveName) {
                            $found = $true
                            break
                        }
                    }
                    if (-not $found) {
                        $err = [ordered]@{ code = -31004; message = "Save not found: " + $args.saveName }

                        Send-AgentFixtureError $s $id $err.message
                        return
                    }
                    $result = [ordered]@{
                        success = $true
                        saveName = if ($scenario.reportedSaveName) { $scenario.reportedSaveName } else { [string]$args.saveName }
                        state = [ordered]@{
                            programState = "Playing"
                            playable = $true
                            currentMapId = "Map_0"
                            mapCount = 1
                            headless = [bool]$scenario.headless
                        }
                    }
                    Send-AgentFixtureResult $s $id $result
                }
                "rimworld/get_start_preset_result" {
                    if ($scenario.rejectStartPreset) {
                        Send-AgentFixtureError $s $id 'Startup preset query failed.'
                        return
                    }
                    Send-AgentFixtureResult $s $id $scenario.startPresetResult
                }
                "harness/list_logs" {
                    $logs = @()
                    if ($scenario.logs) {
                        $limit = if ($null -ne $args.limit) { [int]$args.limit } else { 100 }
                        $logs = @($scenario.logs | Select-Object -First $limit)
                    }
                    $result = [ordered]@{ success = $true; logs = $logs }
                    Send-AgentFixtureResult $s $id $result
                }
                "harness/list_operations" {
                    $ops = @()
                    if ($scenario.operations) {
                        $limit = if ($null -ne $args.limit) { [int]$args.limit } else { 100 }
                        $ops = @($scenario.operations | Select-Object -First $limit)
                    }
                    $result = [ordered]@{ success = $true; operations = $ops }
                    Send-AgentFixtureResult $s $id $result
                }
                default {
                    $err = [ordered]@{ code = -32601; message = "Method not found: " + $tool }

                    Send-AgentFixtureError $s $id $err.message
                }
            }
        }

        $stopFile = $OutPrefix + ".stop"
        while (-not (Test-Path -LiteralPath $stopFile)) {
            $stream = Wait-AgentFixtureConnection
            if ($null -eq $stream) { break }
            try {
                $requestJson = Read-AgentFixtureRequest $stream
                if ($null -eq $requestJson) { continue }
                $request = $requestJson
                $id = [string]$request.requestId
                $method = [string]$request.command
                if ($method -eq "tools.list") {
                    Write-Output 'tools.list'
                    Send-AgentFixtureResult $stream $id ([string[]]$ToolNames)
                    continue
                }
                elseif ($method -eq "tools.call") {
                    Write-Output $request.call.name
                    Handle-Call $stream $id $request.call
                }
                else {
                    $err = [ordered]@{ code = -32601; message = "Method not found: " + $method }

                    Send-AgentFixtureError $stream $id $err.message
                }
            }
            finally {
                $stream.Dispose()
            }
        }
    }

    return $job
}

function New-RunDirectory {
    $root = Join-Path $env:TEMP ("rath-semantic-smoke-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    return $root
}

function Test-SemanticCase {
    param(
        [string]$Name,
        [hashtable]$Scenario,
        [string[]]$CommandArgs,
        [int]$ExpectedExitCode = 0,
        [string]$ExpectedErrorKind = "",
        [hashtable]$ExpectedFields = @{},
        [string[]]$ExpectedCalls = $null,
        [switch]$RequireSingleDiscovery,
        [int]$ExpectedDiscoveryCount = -1
    )

    $runDir = New-RunDirectory
    Write-Host ("[SEMANTIC SMOKE] start: " + $Name)
    $scenarioPath = Join-Path $runDir "scenario.json"
    $scenario | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $scenarioPath -Encoding utf8

    $outPrefix = Join-Path $runDir "server"
    $job = Start-FakeAgentServer -ScenarioPath $scenarioPath -OutPrefix $outPrefix
    Write-Host "[SEMANTIC SMOKE] fake server job started"

    $readyFile = $outPrefix + ".ready"
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Test-Path -LiteralPath $readyFile) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $readyFile)) {
        throw "Fake Agent server did not become ready for semantic case '$Name'."
    }
    Write-Host "[SEMANTIC SMOKE] fake Runtime Agent ready"

    $fullArgs = @("--run-dir", $runDir, "--request-timeout", "20") + $CommandArgs
    $output = & $ControllerExe @fullArgs 2>&1 | Out-String
    $exitCode = $LASTEXITCODE
    Write-Host ("[SEMANTIC SMOKE] controller exit=" + $exitCode)

    [System.IO.File]::WriteAllText(($outPrefix + ".stop"), "stop")
    Wait-Job $job -Timeout 15 | Out-Null
    $requests = @(Receive-Job $job)
    $actualCalls = @($requests | Where-Object { $_ -cne 'tools.list' })
    Remove-Job $job -Force
    Write-Host "[SEMANTIC SMOKE] fake server cleaned"

    $result = $null
    try {
        $result = $output | ConvertFrom-Json
    }
    catch {
    }

    $pass = $exitCode -eq $ExpectedExitCode
    if ($RequireSingleDiscovery -or $ExpectedDiscoveryCount -ge 0) {
        $expectedDiscoveries = if ($RequireSingleDiscovery) { 1 } else { $ExpectedDiscoveryCount }
        $discoveryCount = @($requests | Where-Object { $_ -ceq 'tools.list' }).Count
        if ($discoveryCount -ne $expectedDiscoveries) {
            Write-Host "  expected $expectedDiscoveries tools.list, observed $discoveryCount"
            $pass = $false
        }
    }
    if ($pass -and $ExpectedErrorKind) {
        $pass = ($null -ne $result -and [string]$result.errorKind -eq $ExpectedErrorKind)
    }
    if ($pass -and $ExpectedFields.Count -gt 0) {
        foreach ($key in $ExpectedFields.Keys) {
            $actual = $result
            foreach ($part in ($key -split '\.')) {
                if ($null -eq $actual) { $actual = $null; break }
                $actual = $actual.$part
            }
            if ([string]$actual -ne [string]$ExpectedFields[$key]) {
                $pass = $false
                break
            }
        }
    }

    if ($pass -and $null -ne $ExpectedCalls) {
        $pass = (($actualCalls -join ",") -ceq ($ExpectedCalls -join ","))
        if (-not $pass) {
            Write-Host ("  expected calls: " + ($ExpectedCalls -join ", "))
            Write-Host ("  actual calls: " + ($actualCalls -join ", "))
        }
    }

    if (-not $pass) {
        Write-Host ("[SEMANTIC SMOKE FAIL] " + $Name)
        Write-Host ("  expected exit=" + $ExpectedExitCode + " errorKind=" + $ExpectedErrorKind)
        Write-Host ("  actual exit=" + $exitCode)
        Write-Host $output.Trim()
        return $false
    }

    Write-Host ("[SEMANTIC SMOKE PASS] " + $Name + " (exit " + $exitCode + ")")
    return $true
}

function New-BaseScenario {
    param(
        [object[]]$Colonists,
        [int]$TicksGame = 100,
        [bool]$Paused = $true,
        [bool]$Playable = $true,
        [string]$ProgramState = "Playing",
        [bool]$CellWalkable = $true,
        [bool]$DraftApply = $true,
        [string]$MoveMode = "reached",
        [hashtable]$MoveTarget = @{ x = 15; z = 12 },
        [string]$MovePawnId = "Thing_1",
        [bool]$SpawnApply = $true,
        [bool]$SpawnUnknownDef = $false,
        [bool]$DesignatorAccept = $true,
        [bool]$DesignatorApplies = $true,
        [bool]$DesignatorVerifyApply = $true,
        [bool]$SettingsApply = $true,
        [bool]$SaveApply = $true,
        [object[]]$Logs = @(),
        [object[]]$Operations = @(),
        [object[]]$Saves = @()
    )
    return @{
        name = "scenario"
        paused = $Paused
        ticksGame = $TicksGame
        playable = $Playable
        programState = $ProgramState
        mapId = "Map_0"
        mapCount = 1
        colonists = $Colonists
        cellWalkable = $CellWalkable
        draftApply = $DraftApply
        moveMode = $MoveMode
        moveTarget = $MoveTarget
        movePawnId = $MovePawnId
        moveOrdered = $false
        moveApplied = $false
        stepDeltaOverride = 0
        spawnApply = $SpawnApply
        spawnUnknownDef = $SpawnUnknownDef
        cellHasSpawn = $false
        spawnDefName = "ComponentIndustrial"
        designatorAccept = $DesignatorAccept
        designatorApplies = $DesignatorApplies
        designatorVerifyApply = $DesignatorVerifyApply
        cellDesignation = $false
        modSettings = [ordered]@{ SomeSetting = 1 }
        settingsApply = $SettingsApply
        saveApply = $SaveApply
        saves = $Saves
        logs = $Logs
        operations = $Operations
    }
}

function Test-WarmInit {
    $command = @('warm-init', '--save-name', 'HarnessAutoTest_Warm')
    $scenario = New-BaseScenario -Paused $false
    $prepare = @('rimworld/pause_game', 'rimworld/get_game_info')
    $save = @('rimworld/save_game', 'rimworld/list_saves')
    $expected = @{
        'command' = 'warm.init'; 'preReady.ticksGame' = '100'; 'saveResult.verified' = 'True'
        'postReady.ticksGame' = '100'; 'postReady.mapId' = 'Map_0'; 'postReady.mapCount' = '1'
    }
    $ok = Test-SemanticCase -Name 'warm init: pause, ready, verified save and post-save readings' -Scenario $scenario `
        -CommandArgs $command -ExpectedFields $expected -ExpectedCalls ($prepare + $save + 'rimworld/get_game_info') -RequireSingleDiscovery

    $scenario.startPresetResult = @{ completed=$true; generationId='init-generation' }
    $expected['startPresetResult.generationId'] = 'init-generation'
    $ok = (Test-SemanticCase -Name 'warm init: optional preset is read before saving' -Scenario $scenario `
        -CommandArgs ($command + '--read-start-preset') -ExpectedFields $expected `
        -ExpectedCalls ($prepare + 'rimworld/get_start_preset_result' + $save + 'rimworld/get_game_info') -RequireSingleDiscovery) -and $ok

    $scenario.rejectPause = $true
    $ok = (Test-SemanticCase -Name 'warm init: pause failure stops before readiness' -Scenario $scenario `
        -CommandArgs $command -ExpectedExitCode 1 -ExpectedErrorKind 'ToolCallFailed' `
        -ExpectedCalls @('rimworld/pause_game') -RequireSingleDiscovery) -and $ok
    $scenario.rejectPause = $false
    $scenario.rejectStartPreset = $true
    $ok = (Test-SemanticCase -Name 'warm init: preset query failure stops before save' -Scenario $scenario `
        -CommandArgs ($command + '--read-start-preset') -ExpectedExitCode 1 -ExpectedErrorKind 'ToolCallFailed' `
        -ExpectedCalls ($prepare + 'rimworld/get_start_preset_result') -RequireSingleDiscovery) -and $ok
    $scenario.rejectStartPreset = $false

    $scenario.saveApply = $false
    $ok = (Test-SemanticCase -Name 'warm init: failed save verification stops before final readiness' -Scenario $scenario `
        -CommandArgs $command -ExpectedExitCode 2 -ExpectedErrorKind 'SaveVerificationFailed' `
        -ExpectedCalls ($prepare + $save) -RequireSingleDiscovery) -and $ok

    $scenario.playable = $false
    $ok = (Test-SemanticCase -Name 'warm init: unready playing map stops before preset and save' -Scenario $scenario `
        -CommandArgs ($command + '--read-start-preset') -ExpectedExitCode 2 -ExpectedErrorKind 'GameNotReady' `
        -ExpectedCalls $prepare -RequireSingleDiscovery) -and $ok
    $ok = (Test-SemanticCase -Name 'warm init: missing save name is rejected before discovery' -Scenario $scenario `
        -CommandArgs @('warm-init') -ExpectedExitCode 2 -ExpectedErrorKind 'Usage' -ExpectedCalls @() -ExpectedDiscoveryCount 0) -and $ok
    return $ok
}

function Test-WarmReset {
    $baseline = 'HarnessAutoTest_Warm'
    $command = @('warm-reset', '--save-name', $baseline, '--baseline-map-id', 'Map_0', '--baseline-map-count', '1')
    $scenario = New-BaseScenario -Saves @(@{ fileName = "$baseline.rws"; name = $baseline })
    $scenario.postLoadTicksGame = 105
    $load = @('rimworld/list_saves', 'rimworld/load_game_ready')
    $loadReady = @('rimworld/pause_game', 'rimworld/get_game_info', 'harness/get_status')
    $postReady = @('rimworld/pause_game', 'rimworld/get_game_info')
    $visual = @('harness/get_status')
    $succeeded = @{
        'command' = 'warm.reset'; 'loadedTicksGame' = '100'; 'postReady.ticksGame' = '105'
        'postReady.mapId' = 'Map_0'; 'postReady.mapCount' = '1'
    }

    $ok = Test-SemanticCase -Name 'warm reset: graphical load and independent post-load readings' -Scenario $scenario `
        -CommandArgs $command -ExpectedFields $succeeded -ExpectedCalls ($load + $visual + $loadReady + $postReady) -RequireSingleDiscovery

    $scenario.headless = $true
    $scenario.startPresetResult = @{ completed = $true; generationId = 'warm-preset-generation' }
    $presetExpected = $succeeded.Clone()
    $presetExpected['startPresetResult.generationId'] = 'warm-preset-generation'
    $ok = (Test-SemanticCase -Name 'warm reset: Headless and live Preset proof after final readiness' -Scenario $scenario `
        -CommandArgs ($command + '--read-start-preset') -ExpectedFields $presetExpected `
        -ExpectedCalls ($load + $loadReady + $postReady + 'rimworld/get_start_preset_result') -RequireSingleDiscovery) -and $ok

    $scenario.reportedSaveName = 'DifferentSave'
    $ok = (Test-SemanticCase -Name 'warm reset: wrong save stops before either pause' -Scenario $scenario `
        -CommandArgs $command -ExpectedExitCode 2 -ExpectedErrorKind 'LoadVerificationFailed' `
        -ExpectedCalls $load -RequireSingleDiscovery) -and $ok

    $scenario.reportedSaveName = $baseline
    $wrongMap = @('warm-reset', '--save-name', $baseline, '--baseline-map-id', 'Map_other', '--baseline-map-count', '1', '--read-start-preset')
    $ok = (Test-SemanticCase -Name 'warm reset: wrong map stops before post-load normalization' -Scenario $scenario `
        -CommandArgs $wrongMap -ExpectedExitCode 2 -ExpectedErrorKind 'LoadVerificationFailed' `
        -ExpectedCalls ($load + $loadReady) -RequireSingleDiscovery) -and $ok

    $scenario.rejectPostLoadPause = $true
    $ok = (Test-SemanticCase -Name 'warm reset: failed post-load pause is never retried' -Scenario $scenario `
        -CommandArgs ($command + '--read-start-preset') -ExpectedExitCode 1 -ExpectedErrorKind 'ToolCallFailed' `
        -ExpectedCalls ($load + $loadReady + 'rimworld/pause_game') -RequireSingleDiscovery) -and $ok

    $scenario.saves = @()
    $ok = (Test-SemanticCase -Name 'warm reset: missing baseline stops before load' -Scenario $scenario `
        -CommandArgs $command -ExpectedExitCode 2 -ExpectedErrorKind 'SaveNotFound' `
        -ExpectedCalls @('rimworld/list_saves') -RequireSingleDiscovery) -and $ok
    return $ok
}

if ($WarmResetOnly) { exit $(if (Test-WarmReset) { 0 } else { 1 }) }
if ($WarmInitOnly) { exit $(if (Test-WarmInit) { 0 } else { 1 }) }

$alice = New-Pawn -PawnId "Thing_1" -Name "Alice" -X 10 -Z 10
$bob = New-Pawn -PawnId "Thing_2" -Name "Bob" -X 20 -Z 20
$alice2 = New-Pawn -PawnId "Thing_3" -Name "Alice" -X 30 -Z 30

$allPass = $true

$allPass = (Test-SemanticCase -Name "pawn.find unique single pawn" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("pawn-find") -ExpectedFields @{ "pawn.pawnId" = "Thing_1" }) -and $allPass
$allPass = (Test-SemanticCase -Name "pawn.find by pawnId" -Scenario (New-BaseScenario -Colonists @($alice, $bob)) -CommandArgs @("pawn-find", "--pawn-id", "Thing_2") -ExpectedFields @{ "pawn.pawnId" = "Thing_2" }) -and $allPass
$allPass = (Test-SemanticCase -Name "pawn.find by exact name" -Scenario (New-BaseScenario -Colonists @($alice, $bob)) -CommandArgs @("pawn-find", "--name", "Bob") -ExpectedFields @{ "pawn.pawnId" = "Thing_2" }) -and $allPass
$allPass = (Test-SemanticCase -Name "pawn.find ambiguous name" -Scenario (New-BaseScenario -Colonists @($alice, $alice2)) -CommandArgs @("pawn-find", "--name", "Alice") -ExpectedExitCode 2 -ExpectedErrorKind "AmbiguousPawn") -and $allPass
$allPass = (Test-SemanticCase -Name "pawn.find not found" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("pawn-find", "--pawn-id", "Thing_Nope") -ExpectedExitCode 2 -ExpectedErrorKind "PawnNotFound") -and $allPass
$allPass = (Test-SemanticCase -Name "pawn.find selector required" -Scenario (New-BaseScenario -Colonists @($alice, $bob)) -CommandArgs @("pawn-find") -ExpectedExitCode 2 -ExpectedErrorKind "PawnSelectorRequired") -and $allPass

$allPass = (Test-SemanticCase -Name "action.draft ok" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("action-draft", "--pawn-id", "Thing_1", "--drafted", "true") -ExpectedFields @{ "verified" = "True"; "changed" = "True"; "afterDrafted" = "True" }) -and $allPass
$allPass = (Test-SemanticCase -Name "action.draft idempotent" -Scenario (New-BaseScenario -Colonists @((New-Pawn -PawnId "Thing_1" -Name "Alice" -X 10 -Z 10 -Drafted $true -Job "Wait_Combat"))) -CommandArgs @("action-draft", "--pawn-id", "Thing_1", "--drafted", "true") -ExpectedFields @{ "verified" = "True"; "changed" = "False" }) -and $allPass
$allPass = (Test-SemanticCase -Name "action.draft verification failed" -Scenario (New-BaseScenario -Colonists @($alice) -DraftApply $false) -CommandArgs @("action-draft", "--pawn-id", "Thing_1", "--drafted", "true") -ExpectedExitCode 2 -ExpectedErrorKind "SemanticVerificationFailed") -and $allPass

$allPass = (Test-SemanticCase -Name "game.step ok" -Scenario (New-BaseScenario -Colonists @($alice) -TicksGame 100) -CommandArgs @("game-step", "--ticks", "3") -ExpectedFields @{ "verified" = "True"; "startTicksGame" = "100"; "endTicksGame" = "103" }) -and $allPass
$stepFailScenario = New-BaseScenario -Colonists @($alice) -TicksGame 100
$stepFailScenario.stepDeltaOverride = 1
$allPass = (Test-SemanticCase -Name "game.step verification failed" -Scenario $stepFailScenario -CommandArgs @("game-step", "--ticks", "3") -ExpectedExitCode 2 -ExpectedErrorKind "SemanticVerificationFailed") -and $allPass

$allPass = (Test-SemanticCase -Name "action.move reached" -Scenario (New-BaseScenario -Colonists @($alice) -MoveMode "reached" -MoveTarget @{ x = 15; z = 12 } -MovePawnId "Thing_1") -CommandArgs @("action-move", "--pawn-id", "Thing_1", "--target-x", "15", "--target-z", "12", "--move-timeout-seconds", "5") -ExpectedFields @{ "reached" = "True"; "verified" = "True"; "end.x" = "15"; "end.z" = "12" }) -and $allPass
$allPass = (Test-SemanticCase -Name "action.move timeout" -Scenario (New-BaseScenario -Colonists @($alice) -MoveMode "timeout" -MoveTarget @{ x = 15; z = 12 } -MovePawnId "Thing_1") -CommandArgs @("action-move", "--pawn-id", "Thing_1", "--target-x", "15", "--target-z", "12", "--move-timeout-seconds", "2") -ExpectedExitCode 2 -ExpectedErrorKind "SemanticTimeout") -and $allPass
$allPass = (Test-SemanticCase -Name "action.move downed" -Scenario (New-BaseScenario -Colonists @($alice) -MoveMode "downed" -MoveTarget @{ x = 15; z = 12 } -MovePawnId "Thing_1") -CommandArgs @("action-move", "--pawn-id", "Thing_1", "--target-x", "15", "--target-z", "12", "--move-timeout-seconds", "5") -ExpectedExitCode 2 -ExpectedErrorKind "ActionRejected") -and $allPass
$allPass = (Test-SemanticCase -Name "action.move invalid target" -Scenario (New-BaseScenario -Colonists @($alice) -CellWalkable $false) -CommandArgs @("action-move", "--pawn-id", "Thing_1", "--target-x", "15", "--target-z", "12", "--move-timeout-seconds", "5") -ExpectedExitCode 2 -ExpectedErrorKind "InvalidTarget") -and $allPass

$allPass = (Test-SemanticCase -Name "pawn.snapshot not found" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("pawn-snapshot", "--pawn-id", "Thing_Nope") -ExpectedExitCode 2 -ExpectedErrorKind "PawnNotFound") -and $allPass

$allPass = (Test-SemanticCase -Name "game.ensure_ready already ready" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("game-ensure-ready") -ExpectedFields @{ "alreadyReady" = "True"; "playable" = "True"; "ticksGame" = "100" } -ExpectedCalls @("rimworld/get_game_info")) -and $allPass
$allPass = (Test-SemanticCase -Name "game.ensure_ready starts and rechecks" -Scenario (New-BaseScenario -Colonists @($alice) -Playable $false -ProgramState "Entry") -CommandArgs @("game-ensure-ready") -ExpectedFields @{ "alreadyReady" = "False"; "playable" = "True"; "programState" = "Playing"; "ticksGame" = "100" } -ExpectedCalls @("rimworld/get_game_info", "rimworld/start_debug_game_ready", "rimworld/get_game_info")) -and $allPass
$allPass = (Test-SemanticCase -Name "game.ensure_ready refuses unready Playing" -Scenario (New-BaseScenario -Colonists @($alice) -Playable $false) -CommandArgs @("game-ensure-ready") -ExpectedExitCode 2 -ExpectedErrorKind "GameNotReady" -ExpectedCalls @("rimworld/get_game_info")) -and $allPass

$logs = @(
    [ordered]@{ Sequence = 2; EntryId = "log_2"; Level = "info"; Message = "TryTakeOrderedJob Goto"; OperationId = ""; Source = "unity"; TimestampUtc = "2026-08-10T00:00:01Z" },
    [ordered]@{ Sequence = 1; EntryId = "log_1"; Level = "info"; Message = "StartJob Goto"; OperationId = ""; Source = "unity"; TimestampUtc = "2026-08-10T00:00:00Z" }
)
$ops = @(
    [ordered]@{ OperationId = "op_semantic_ops_test"; CapabilityId = "rimworld/open_context_menu"; Success = $true; Status = 2; StartedAtUtc = "2026-08-10T00:00:00Z"; CompletedAtUtc = "2026-08-10T00:00:01Z"; DurationMs = 1 },
    [ordered]@{ OperationId = "op_other"; CapabilityId = "harness/list_logs"; Success = $true; Status = 2; StartedAtUtc = "2026-08-10T00:00:02Z"; CompletedAtUtc = "2026-08-10T00:00:03Z"; DurationMs = 1 }
)
$allPass = (Test-SemanticCase -Name "evidence.logs" -Scenario (New-BaseScenario -Colonists @($alice) -Logs $logs) -CommandArgs @("evidence-logs", "--limit", "20") -ExpectedFields @{ "count" = "2" }) -and $allPass
$allPass = (Test-SemanticCase -Name "evidence.operations filter" -Scenario (New-BaseScenario -Colonists @($alice) -Operations $ops) -CommandArgs @("evidence-operations", "--limit", "20", "--operation-id", "op_semantic_ops_test") -ExpectedFields @{ "count" = "1" }) -and $allPass

# ---- D2: thing.spawn -----------------------------------------------------
$allPass = (Test-SemanticCase -Name "thing.spawn ok" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("thing-spawn", "--def-name", "ComponentIndustrial", "--target-x", "15", "--target-z", "12", "--stack-count", "1") -ExpectedFields @{ "verified" = "True"; "thingId" = "Thing_TestSpawn" }) -and $allPass
$allPass = (Test-SemanticCase -Name "thing.spawn verification failed" -Scenario (New-BaseScenario -Colonists @($alice) -SpawnApply $false) -CommandArgs @("thing-spawn", "--def-name", "ComponentIndustrial", "--target-x", "15", "--target-z", "12") -ExpectedExitCode 2 -ExpectedErrorKind "SpawnVerificationFailed") -and $allPass
$allPass = (Test-SemanticCase -Name "thing.spawn invalid cell" -Scenario (New-BaseScenario -Colonists @($alice) -CellWalkable $false) -CommandArgs @("thing-spawn", "--def-name", "ComponentIndustrial", "--target-x", "15", "--target-z", "12") -ExpectedExitCode 2 -ExpectedErrorKind "InvalidCell") -and $allPass
$allPass = (Test-SemanticCase -Name "thing.spawn unknown def" -Scenario (New-BaseScenario -Colonists @($alice) -SpawnUnknownDef $true) -CommandArgs @("thing-spawn", "--def-name", "DefinitelyNotARealDef", "--target-x", "15", "--target-z", "12") -ExpectedExitCode 2 -ExpectedErrorKind "DefNotFound") -and $allPass

# ---- D2: scene.designate -------------------------------------------------
$allPass = (Test-SemanticCase -Name "scene.designate dryRun accepted" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("scene-designate", "--designator", "architect-designator:structure:build-wall", "--target-x", "20", "--target-z", "20", "--dry-run", "true") -ExpectedFields @{ "dryRun" = "True"; "accepted" = "1"; "mutated" = "False" }) -and $allPass
$allPass = (Test-SemanticCase -Name "scene.designate dryRun rejected" -Scenario (New-BaseScenario -Colonists @($alice) -DesignatorAccept $false) -CommandArgs @("scene-designate", "--designator", "architect-designator:structure:build-bridge", "--target-x", "20", "--target-z", "20", "--dry-run", "true") -ExpectedExitCode 2 -ExpectedErrorKind "DesignationRejected") -and $allPass
$allPass = (Test-SemanticCase -Name "scene.designate execute ok" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("scene-designate", "--designator", "architect-designator:structure:build-wall", "--target-x", "20", "--target-z", "20") -ExpectedFields @{ "verified" = "True"; "dryRun" = "False" }) -and $allPass
$allPass = (Test-SemanticCase -Name "scene.designate verification failed" -Scenario (New-BaseScenario -Colonists @($alice) -DesignatorVerifyApply $false) -CommandArgs @("scene-designate", "--designator", "architect-designator:structure:build-wall", "--target-x", "20", "--target-z", "20") -ExpectedExitCode 2 -ExpectedErrorKind "DesignationVerificationFailed") -and $allPass

# ---- D2: mod.settings ----------------------------------------------------
$allPass = (Test-SemanticCase -Name "mod.settings.get ok" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("mod-settings-get", "--mod", "xyzf.rimworldautotestharness", "--setting", "SomeSetting") -ExpectedFields @{ "value" = "1" }) -and $allPass
$allPass = (Test-SemanticCase -Name "mod.settings.set ok" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("mod-settings-set", "--mod", "xyzf.rimworldautotestharness", "--setting", "SomeSetting", "--value", "2") -ExpectedFields @{ "verified" = "True"; "before" = "1"; "after" = "2"; "changed" = "True" }) -and $allPass
$allPass = (Test-SemanticCase -Name "mod.settings.set verification failed" -Scenario (New-BaseScenario -Colonists @($alice) -SettingsApply $false) -CommandArgs @("mod-settings-set", "--mod", "xyzf.rimworldautotestharness", "--setting", "SomeSetting", "--value", "2") -ExpectedExitCode 2 -ExpectedErrorKind "SettingVerificationFailed") -and $allPass

# ---- D2: scenario.save / scenario.load -----------------------------------
$allPass = (Test-SemanticCase -Name "scenario.save ok" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("scenario-save", "--save-name", "HarnessAutoTest_Smoke") -ExpectedFields @{ "verified" = "True"; "saveName" = "HarnessAutoTest_Smoke" }) -and $allPass
$allPass = (Test-SemanticCase -Name "scenario.save verification failed" -Scenario (New-BaseScenario -Colonists @($alice) -SaveApply $false) -CommandArgs @("scenario-save", "--save-name", "HarnessAutoTest_Smoke") -ExpectedExitCode 2 -ExpectedErrorKind "SaveVerificationFailed") -and $allPass
$saveScenario = New-BaseScenario -Colonists @($alice) -Saves @([ordered]@{ fileName = "HarnessAutoTest_Smoke"; name = "HarnessAutoTest_Smoke" })
$allPass = (Test-SemanticCase -Name "scenario.load ok" -Scenario $saveScenario -CommandArgs @("scenario-load", "--save-name", "HarnessAutoTest_Smoke") -ExpectedFields @{ "verified" = "True"; "reportedSaveName" = "HarnessAutoTest_Smoke"; "playable" = "True"; "visualReady" = "True"; "paused" = "True" }) -and $allPass
$allPass = (Test-SemanticCase -Name "scenario.load nonexistent" -Scenario (New-BaseScenario -Colonists @($alice)) -CommandArgs @("scenario-load", "--save-name", "HarnessAutoTest_Nope") -ExpectedExitCode 2 -ExpectedErrorKind "SaveNotFound") -and $allPass

$allPass = (Test-WarmReset) -and $allPass
$allPass = (Test-WarmInit) -and $allPass

if (-not $allPass) {
    Write-Host "[SEMANTIC SMOKE] One or more cases failed."
    exit 1
}

Write-Host "[SEMANTIC SMOKE] All semantic smoke cases passed."
exit 0
