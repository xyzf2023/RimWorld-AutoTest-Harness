[CmdletBinding()]
param(
    [string]$ControllerExe = ""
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
    "rimworld/list_colonists",
    "rimworld/get_map_target_info",
    "rimworld/get_cell_info",
    "rimworld/select_pawn",
    "rimworld/set_draft",
    "rimworld/open_context_menu",
    "harness/list_logs"
)

function New-Pawn {
    param([string]$PawnId, [string]$Name, [int]$X, [int]$Z)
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
        drafted = $false
        dead = $false
        downed = $false
        spawned = $true
        job = "GotoWander"
        mentalState = $null
        humanlike = $true
        animal = $false
        mechanoid = $false
        insect = $false
    }
}

function New-Scenario {
    param(
        [object[]]$Colonists,
        [bool]$CellWalkable = $true,
        [bool]$OpenContextFails = $false
    )
    return @{
        paused = $true
        ticksGame = 100
        playable = $true
        programState = "Playing"
        mapId = "Map_0"
        mapCount = 1
        colonists = $Colonists
        cellWalkable = $CellWalkable
        draftApply = $true
        moveMode = "reached"
        moveTarget = [ordered]@{ x = 15; z = 12 }
        movePawnId = "Thing_1"
        moveOrdered = $false
        moveApplied = $false
        openContextFails = $OpenContextFails
        logs = @()
    }
}

function Start-FakeAgentServer {
    param([string]$ScenarioPath, [string]$OutPrefix)

    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    return Start-Job -ArgumentList $ScenarioPath, $OutPrefix, $ToolNames -ScriptBlock {
        param($ScenarioPath, $OutPrefix, $ToolNames)

        $scenario = Get-Content -LiteralPath $ScenarioPath -Raw | ConvertFrom-Json
        . $using:fixtureHelper
        Initialize-AgentFixture $OutPrefix

        function Find-Pawn([string]$pawnId) {
            for ($i = 0; $i -lt $scenario.colonists.Count; $i++) {
                if ([string]$scenario.colonists[$i].pawnId -eq $pawnId) { return $i }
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
            }
        }

        function Handle-Call([IO.Stream]$s, [string]$id, $paramsObj) {
            $tool = [string]$paramsObj.name
            $args = $paramsObj.arguments
            switch ($tool) {
                "harness/get_status" {
                    Send-AgentFixtureResult $s $id ([ordered]@{
                        success = $true
                        state = (Get-FixtureState)
                    })
                }
                "rimworld/get_game_info" {
                    Send-AgentFixtureResult $s $id ([ordered]@{
                        success = $true
                        status = "game_loaded"
                        ticksGame = $scenario.ticksGame
                        state = (Get-FixtureState)
                    })
                }
                "rimworld/pause_game" {
                    $scenario.paused = [bool]$args.pause
                    Send-AgentFixtureResult $s $id ([ordered]@{ success = $true; paused = $scenario.paused })
                }
                "rimworld/step_game_ticks" {
                    $requested = [int]$args.ticks
                    $start = [long]$scenario.ticksGame
                    $scenario.ticksGame = $start + $requested
                    Send-AgentFixtureResult $s $id ([ordered]@{
                        success = $true
                        advancedTicks = $requested
                        startTicksGame = $start
                        endTicksGame = $scenario.ticksGame
                        status = "completed"
                    })
                }
                "rimworld/list_colonists" {
                    Send-AgentFixtureResult $s $id ([ordered]@{
                        success = $true
                        count = @($scenario.colonists).Count
                        colonists = @($scenario.colonists)
                    })
                }
                "rimworld/get_map_target_info" {
                    $idx = Find-Pawn ([string]$args.pawnId)
                    if ($idx -lt 0) {
                        Send-AgentFixtureError $s $id ("Resource not found: " + $args.pawnId)
                        return
                    }
                    $pawn = $scenario.colonists[$idx]
                    if ($scenario.moveMode -eq "reached" -and $scenario.moveOrdered -and -not $scenario.moveApplied) {
                        $pawn.position.x = [int]$scenario.moveTarget.x
                        $pawn.position.z = [int]$scenario.moveTarget.z
                        $pawn.job = "Idle"
                        $scenario.moveApplied = $true
                    }
                    Send-AgentFixtureResult $s $id ([ordered]@{
                        success = $true
                        kind = "pawn"
                        pawnId = $pawn.pawnId
                        mapId = "Map_0"
                        target = $pawn
                        cellRect = [ordered]@{ x = $pawn.position.x; z = $pawn.position.z; width = 1; height = 1 }
                    })
                }
                "rimworld/get_cell_info" {
                    Send-AgentFixtureResult $s $id ([ordered]@{
                        success = $true
                        cell = [ordered]@{
                            x = [int]$args.x
                            z = [int]$args.z
                            walkable = $scenario.cellWalkable
                            thingCount = 0
                            solidThingDefs = @()
                            blueprintBuildDefs = @()
                            designationCount = 0
                            things = @()
                            designations = @()
                        }
                    })
                }
                "rimworld/select_pawn" {
                    Send-AgentFixtureResult $s $id ([ordered]@{ success = $true })
                }
                "rimworld/set_draft" {
                    $idx = Find-Pawn ([string]$args.pawnId)
                    if ($scenario.draftApply -and $idx -ge 0) {
                        $scenario.colonists[$idx].drafted = [bool]$args.drafted
                    }
                    Send-AgentFixtureResult $s $id ([ordered]@{ success = $true; drafted = [bool]$args.drafted })
                }
                "rimworld/open_context_menu" {
                    if ($scenario.openContextFails) {
                        Send-AgentFixtureError $s $id "Injected open_context_menu failure"
                        return
                    }
                    $scenario.moveOrdered = $true
                    if ($null -ne $args.x -and $null -ne $args.z) {
                        $scenario.moveTarget = [ordered]@{ x = [int]$args.x; z = [int]$args.z }
                    }
                    $idx = Find-Pawn ([string]$scenario.movePawnId)
                    if ($idx -ge 0) { $scenario.colonists[$idx].job = "Goto" }
                    Send-AgentFixtureResult $s $id ([ordered]@{
                        success = $true
                        menuId = 1
                        optionCount = 0
                        options = @()
                        operation = [ordered]@{ OperationId = "op_testplan_move" }
                    })
                }
                "harness/list_logs" {
                    Send-AgentFixtureResult $s $id ([ordered]@{ success = $true; logs = @($scenario.logs) })
                }
                default {
                    Send-AgentFixtureError $s $id ("Method not found: " + $tool)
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
                if ($method -eq "tools.list") { Send-AgentFixtureResult $stream $id ([string[]]$ToolNames); continue }
                elseif ($method -eq "tools.call") {
                    Handle-Call $stream $id $request.call
                }
                else {
                    Send-AgentFixtureError $stream $id ("Method not found: " + $method)
                }
            }
            finally {
                $stream.Dispose()
            }
        }
    }
}

function New-TempRunDir {
    $root = Join-Path $env:TEMP ("rath-testplan-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    return $root
}

function Test-ValidateCase {
    param([string]$Name, [string]$Xml, [bool]$ExpectPass = $false, [scriptblock]$Inspect = $null)

    $runDir = New-TempRunDir
    $xmlPath = Join-Path $runDir "plan.xml"
    [System.IO.File]::WriteAllText($xmlPath, $Xml, (New-Object System.Text.UTF8Encoding($false)))
    $out = & $ControllerExe "test-plan-validate" "--file" $xmlPath 2>&1 | Out-String
    $code = $LASTEXITCODE
    $obj = $null
    try { $obj = $out | ConvertFrom-Json } catch { }

    $pass = if ($ExpectPass) {
        $code -eq 0 -and $null -ne $obj -and $obj.ok
    }
    else {
        $code -eq 2 -and $null -ne $obj -and -not $obj.ok -and $obj.message -and
            $obj.errorKind -eq "TestPlanValidationError" -and @($obj.errors).Count -gt 0
    }
    if ($pass -and $Inspect) { $pass = [bool](& $Inspect $obj) }

    if (-not $pass) {
        Write-Host ("[TESTPLAN VALIDATE FAIL] " + $Name)
        Write-Host ("  exit=" + $code)
        Write-Host $out.Trim()
        return $false
    }

    Write-Host ("[TESTPLAN VALIDATE PASS] " + $Name + " (exit " + $code + ")")
    return $true
}

function Test-RunnerCase {
    param(
        [string]$Name,
        [string]$Xml,
        [int]$ExpectedExitCode,
        [string]$ExpectedCaseStatus,
        [string]$ExpectedCleanupStatus = "PASS",
        [bool]$OpenContextFails = $false,
        [object[]]$Colonists = $null,
        [int]$ExpectedCaseCount = 1,
        [int]$ExpectedPlannedTotal = -1,
        [object]$ExpectedRunAborted = $null,
        [string]$ExpectedWaitError = ''
    )

    $runDir = New-TempRunDir
    $xmlPath = Join-Path $runDir "plan.xml"
    [System.IO.File]::WriteAllText($xmlPath, $Xml, (New-Object System.Text.UTF8Encoding($false)))

    if ($null -eq $Colonists) {
        $Colonists = @(New-Pawn -PawnId "Thing_1" -Name "Alice" -X 10 -Z 10)
    }
    $scenarioPath = Join-Path $runDir "scenario.json"
    (New-Scenario -Colonists $Colonists -OpenContextFails $OpenContextFails) |
        ConvertTo-Json -Depth 20 |
        Set-Content -LiteralPath $scenarioPath -Encoding utf8

    $outPrefix = Join-Path $runDir "server"
    $job = Start-FakeAgentServer -ScenarioPath $scenarioPath -OutPrefix $outPrefix
    $readyFile = $outPrefix + ".ready"
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Test-Path -LiteralPath $readyFile) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $readyFile)) {
        throw "Fake server did not become ready for runner case '$Name'."
    }

    $out = & $ControllerExe "--run-dir" $runDir "test-plan" "--file" $xmlPath 2>&1 | Out-String
    $code = $LASTEXITCODE

    [System.IO.File]::WriteAllText(($outPrefix + ".stop"), "stop")
    Wait-Job $job -Timeout 15 | Out-Null
    Receive-Job $job | Out-Null
    Remove-Job $job -Force

    $result = $null
    $resultPath = Join-Path $runDir "TestPlanResult.json"
    if (Test-Path -LiteralPath $resultPath) {
        $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
    }

    $pass = $code -eq $ExpectedExitCode -and $null -ne $result
    if ($pass) {
        $cases = @($result.cases)
        $case = $cases | Select-Object -First 1
        $pass = $cases.Count -eq $ExpectedCaseCount -and
            [string]$case.status -eq $ExpectedCaseStatus -and
            [string]$case.cleanupStatus -eq $ExpectedCleanupStatus
        $pass = $pass -and $result.runId -ceq (Split-Path -Leaf $runDir) -and $result.attemptId -match '^[a-f0-9]{32}$'
        if ($ExpectedCaseStatus -eq 'PASS' -and $result.overallStatus -eq 'PASS') {
            $pass = $pass -and $null -eq $result.blockedAt
        }
        if ($ExpectedCaseStatus -in @('ERROR','FAIL')) {
            $steps = @($case.phases.arrange) + @($case.phases.act) + @($case.phases.assert) + @($case.phases.cleanup)
            $first = $steps | Where-Object { $_.status -in @('ERROR','FAIL') } | Select-Object -First 1
            if ($first) {
                $pass = $pass -and $result.blockedAt.stage -ceq $first.phase -and $result.blockedAt.index -eq $first.index -and
                    $result.blockedAt.caseId -ceq $case.id -and $result.cause -ceq $first.message
            }
        }

        if ($pass -and $ExpectedPlannedTotal -ge 0) {
            $pass = [int]$result.summary.plannedTotal -eq $ExpectedPlannedTotal
        }
        if ($pass -and $null -ne $ExpectedRunAborted) {
            $pass = [bool]$result.aborted -eq [bool]$ExpectedRunAborted
        }
        if ($pass -and $ExpectedWaitError) {
            $wait = @($case.phases.act | Where-Object { $_.element -eq 'WaitUntil' })
            $pass = $wait.Count -eq 1 -and $wait[0].errorKind -eq $ExpectedWaitError
        }
    }

    if (-not $pass) {
        Write-Host ("[TESTPLAN RUNNER FAIL] " + $Name)
        Write-Host ("  expected exit=" + $ExpectedExitCode + " case=" + $ExpectedCaseStatus +
            " cleanup=" + $ExpectedCleanupStatus + " caseCount=" + $ExpectedCaseCount)
        Write-Host ("  actual exit=" + $code)
        Write-Host $out.Trim()
        if ($result) { Write-Host ($result | ConvertTo-Json -Compress -Depth 10) }
        return $false
    }

    Write-Host ("[TESTPLAN RUNNER PASS] " + $Name + " (exit " + $code + ", " + $ExpectedCaseStatus + ")")
    return $true
}

$allPass = $true

$passXml = @'
<?xml version="1.0" encoding="utf-8"?>
<TestPlan version="1">
  <TestCase id="Harness.Xml.FakePass">
    <Arrange>
      <EnsureGameReady />
      <Pause value="true" />
      <FindPawn result="pawn" />
      <SnapshotPawn pawn="$pawn" result="before" />
      <FindWalkableCell nearPawn="$pawn" minDistance="5" maxDistance="10" result="target" />
      <Draft pawn="$pawn" value="true" />
    </Arrange>
    <Act>
      <MovePawn pawn="$pawn" x="$target.x" z="$target.z" result="move" />
      <WaitUntil timeoutSeconds="15">
        <PawnDrafted pawn="$pawn" value="true" />
      </WaitUntil>
    </Act>
    <Assert>
      <AssertTrue value="$move.reached" />
      <AssertEquals actual="$move.verified" expected="true" />
      <WaitUntil timeoutSeconds="15">
        <PawnAt pawn="$pawn" x="$target.x" z="$target.z" />
      </WaitUntil>
      <AssertPawnPosition pawn="$pawn" x="$target.x" z="$target.z" />
      <AssertNoErrorLog />
    </Assert>
    <Cleanup>
      <Draft pawn="$pawn" value="false" />
    </Cleanup>
  </TestCase>
</TestPlan>
'@

$failXml = @'
<TestPlan version="1">
  <TestCase id="Harness.Xml.FakeFail">
    <Arrange><FindPawn result="pawn" /></Arrange>
    <Assert><AssertFalse value="true" /></Assert>
    <Cleanup><Draft pawn="$pawn" value="false" /></Cleanup>
  </TestCase>
</TestPlan>
'@

$actErrorXml = @'
<TestPlan version="1">
  <TestCase id="Harness.Xml.FakeActError">
    <Arrange>
      <FindPawn result="pawn" />
      <FindWalkableCell nearPawn="$pawn" minDistance="5" maxDistance="10" result="target" />
    </Arrange>
    <Act><MovePawn pawn="$pawn" x="$target.x" z="$target.z" result="move" /></Act>
    <Assert><AssertTrue value="$move.reached" /></Assert>
    <Cleanup><Draft pawn="$pawn" value="false" /></Cleanup>
  </TestCase>
</TestPlan>
'@

$cleanupErrorXml = @'
<TestPlan version="1">
  <TestCase id="Harness.Xml.FakeCleanupError">
    <Arrange><FindPawn result="pawn" /></Arrange>
    <Assert><AssertTrue value="true" /></Assert>
    <Cleanup><Draft pawn="$missing" value="false" /></Cleanup>
  </TestCase>
</TestPlan>
'@

$failThenErrorXml = @'
<TestPlan version="1">
  <TestCase id="Harness.Xml.FailThenError">
    <Arrange><FindPawn result="pawn" /></Arrange>
    <Assert>
      <AssertFalse value="true" />
      <AssertTrue value="$missing" />
    </Assert>
    <Cleanup><Draft pawn="$pawn" value="false" /></Cleanup>
  </TestCase>
</TestPlan>
'@

$cleanupAbortXml = @'
<TestPlan version="1">
  <TestCase id="Harness.Xml.CleanupBreaksIsolation">
    <Arrange><FindPawn result="pawn" /></Arrange>
    <Assert><AssertTrue value="true" /></Assert>
    <Cleanup><Draft pawn="$missing" value="false" /></Cleanup>
  </TestCase>
  <TestCase id="Harness.Xml.MustNotRun">
    <Arrange><EnsureGameReady /></Arrange>
    <Assert><AssertTrue value="true" /></Assert>
  </TestCase>
</TestPlan>
'@

# ---- Validation cases ------------------------------------------------------
$allPass = (Test-ValidateCase -Name "valid XML" -Xml $passXml -ExpectPass $true) -and $allPass
$allPass = (Test-ValidateCase -Name "FindPawn first attr" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange><FindPawn result="p" first="true"/></Arrange></TestCase></TestPlan>' -ExpectPass $true) -and $allPass
$allPass = (Test-ValidateCase -Name "malformed XML" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "unsupported version" -Xml '<TestPlan version="2"><TestCase id="x"/></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "duplicate case id" -Xml '<TestPlan version="1"><TestCase id="x"/><TestCase id="x"/></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "unknown element" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange><FlyPawn/></Arrange></TestCase></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "unknown attribute" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange><Draft pawn="p" vaule="true"/></Arrange></TestCase></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "missing required attribute" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange><Pause/></Arrange></TestCase></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "invalid bool" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange><Pause value="yes"/></Arrange></TestCase></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "invalid int" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange><StepTicks ticks="abc"/></Arrange></TestCase></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "invalid variable syntax" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange><Draft pawn="$bad name" value="true"/></Arrange></TestCase></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "duplicate result variable" -Xml '<TestPlan version="1"><TestCase id="x"><Arrange><FindPawn result="p"/><SnapshotPawn pawn="$p" result="p"/></Arrange></TestCase></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "MovePawn x and offset" -Xml '<TestPlan version="1"><TestCase id="x"><Act><MovePawn pawn="p" x="1" z="2" offsetX="1" offsetZ="2"/></Act></TestCase></TestPlan>') -and $allPass
$allPass = (Test-ValidateCase -Name "WaitUntil two predicates" -Xml '<TestPlan version="1"><TestCase id="x"><Act><WaitUntil><PawnDrafted pawn="p" value="true"/><PawnDrafted pawn="p" value="false"/></WaitUntil></Act></TestCase></TestPlan>') -and $allPass

# 一轮同时报告根、阶段、步骤和嵌套谓词错误，定位采用阶段内从 1 开始的外层步骤序号。
$multiErrorXml = @'
<TestPlan version="2" observeFramePerformance="maybe">
  <UnknownRoot />
  <TestCase id="broken">
    <UnknownPhase />
    <Arrange><Pause /><StepTicks ticks="oops" /><FindPawn result="same" /><FindPawn result="same" /></Arrange>
    <Act><WaitUntil><PawnDrafted pawn="p" value="bad" /><GameTicksAtLeast ticks="bad" /></WaitUntil></Act>
    <Assert><AssertTrue value="bad">text</AssertTrue></Assert>
    <Cleanup><UnknownStep><Pause /></UnknownStep></Cleanup>
  </TestCase>
  <TestCase id="broken" />
</TestPlan>
'@
$allPass = (Test-ValidateCase -Name "structured errors across parser and all phases" -Xml $multiErrorXml -Inspect {
    param($r)
    $errors = @($r.errors)
    $locations = @(
        @($errors | Where-Object { $_.element -eq 'Pause' -and $_.phase -eq 'Arrange' -and $_.stepIndex -eq 1 }),
        @($errors | Where-Object { $_.element -eq 'StepTicks' -and $_.phase -eq 'Arrange' -and $_.stepIndex -eq 2 }),
        @($errors | Where-Object { $_.element -eq 'FindPawn' -and $_.stepIndex -eq 4 -and $_.message -match 'Duplicate result' }),
        @($errors | Where-Object { $_.element -eq 'PawnDrafted' -and $_.phase -eq 'Act' -and $_.stepIndex -eq 1 }),
        @($errors | Where-Object { $_.element -eq 'GameTicksAtLeast' -and $_.phase -eq 'Act' -and $_.stepIndex -eq 1 }),
        @($errors | Where-Object { $_.element -eq 'AssertTrue' -and $_.phase -eq 'Assert' }),
        @($errors | Where-Object { $_.element -eq 'Pause' -and $_.phase -eq 'Cleanup' }),
        @($errors | Where-Object { $_.element -eq 'UnknownPhase' -and $_.caseId -eq 'broken' }),
        @($errors | Where-Object { $_.element -eq 'TestCase' -and $_.message -match 'Duplicate TestCase' })
    )
    return $r.totalErrorCount -eq $errors.Count -and -not $r.truncated -and
        @($locations | Where-Object { $_.Count -eq 0 }).Count -eq 0 -and
        @($errors | Where-Object { $_.PSObject.Properties.Name -notcontains 'caseId' -or $_.PSObject.Properties.Name -notcontains 'phase' -or $_.PSObject.Properties.Name -notcontains 'stepIndex' -or $_.PSObject.Properties.Name -notcontains 'element' -or $_.PSObject.Properties.Name -notcontains 'message' }).Count -eq 0
}) -and $allPass
$allPass = (Test-ValidateCase -Name "validation errors capped at twenty with total count" -Xml ('<TestPlan version="1"><TestCase id="many"><Act>' + ('<Pause />' * 25) + '</Act></TestCase></TestPlan>') -Inspect {
    param($r)
    return @($r.errors).Count -eq 20 -and $r.totalErrorCount -eq 25 -and $r.truncated -and
        $r.errors[0].stepIndex -eq 1 -and $r.errors[19].stepIndex -eq 20 -and $r.errors[19].caseId -eq 'many'
}) -and $allPass
$allPass = (Test-ValidateCase -Name "DTD stays prohibited and produces structured error" -Xml '<!DOCTYPE TestPlan [<!ENTITY x "x">]><TestPlan version="1"><TestCase id="&x;" /></TestPlan>' -Inspect {
    param($r)
    return @($r.errors).Count -eq 1 -and $r.totalErrorCount -eq 1 -and -not $r.truncated -and $r.errors[0].element -eq 'TestPlan'
}) -and $allPass

# ---- Runner cases ----------------------------------------------------------
$allPass = (Test-RunnerCase -Name "PASS flow + variables + cleanup" -Xml $passXml -ExpectedExitCode 0 -ExpectedCaseStatus "PASS" -ExpectedRunAborted $false) -and $allPass
$allPass = (Test-RunnerCase -Name "Assert FAIL + cleanup runs" -Xml $failXml -ExpectedExitCode 1 -ExpectedCaseStatus "FAIL" -ExpectedRunAborted $false) -and $allPass
$allPass = (Test-RunnerCase -Name "Act ERROR + assert skipped + cleanup runs" -Xml $actErrorXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -OpenContextFails $true -ExpectedRunAborted $false) -and $allPass
$allPass = (Test-RunnerCase -Name "Cleanup ERROR escalates case to ERROR" -Xml $cleanupErrorXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedCleanupStatus "ERROR" -ExpectedRunAborted $true) -and $allPass
$allPass = (Test-RunnerCase -Name "ERROR outranks earlier assertion FAIL" -Xml $failThenErrorXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedCleanupStatus "PASS" -ExpectedRunAborted $false) -and $allPass
$allPass = (Test-RunnerCase -Name "Cleanup ERROR aborts remaining cases" -Xml $cleanupAbortXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedCleanupStatus "ERROR" -ExpectedCaseCount 1 -ExpectedPlannedTotal 2 -ExpectedRunAborted $true) -and $allPass

$firstPawnXml = @'
<TestPlan version="1">
  <TestCase id="Harness.Xml.FirstPawn">
    <Arrange>
      <FindPawn result="pawn" first="true" />
      <Draft pawn="$pawn" value="true" result="draft" />
    </Arrange>
    <Assert>
      <AssertEquals actual="$pawn.pawnId" expected="Thing_1" />
      <AssertTrue value="$draft.verified" />
    </Assert>
    <Cleanup><Draft pawn="$pawn" value="false" /></Cleanup>
  </TestCase>
</TestPlan>
'@
$allPass = (Test-RunnerCase -Name "FindPawn first with multiple colonists" -Xml $firstPawnXml -ExpectedExitCode 0 -ExpectedCaseStatus "PASS" -ExpectedRunAborted $false -Colonists @((New-Pawn -PawnId "Thing_1" -Name "Alice" -X 10 -Z 10), (New-Pawn -PawnId "Thing_2" -Name "Bob" -X 20 -Z 20))) -and $allPass

foreach ($check in @(
    @{ name='暂停时拒绝启用停滞检测'; setup=''; predicate='<GameTicksAtLeast ticks="200"/>'; wait='timeoutSeconds="4" tickWatchdogSeconds="1"'; error='WatchdogInvalidState' }
    @{ name='时间谓词用同一次采样判定停滞'; setup='<Pause value="false"/>'; predicate='<GameTicksAtLeast ticks="200"/>'; wait='timeoutSeconds="4" tickWatchdogSeconds="1"'; error='GameTickStalled' }
    @{ name='非时间谓词仍能独立检测停滞'; setup='<Pause value="false"/>'; predicate='<PawnDrafted pawn="Thing_1" value="true"/>'; wait='timeoutSeconds="4" tickWatchdogSeconds="1"'; error='GameTickStalled' }
    @{ name='未开启看门狗时保留等待超时'; setup=''; predicate='<GameTicksAtLeast ticks="200"/>'; wait='timeoutSeconds="1"'; error='WaitTimeout' }
)) {
    $xml = '<TestPlan version="1" observeFramePerformance="false"><TestCase id="Clock"><Act>' +
        $check.setup + '<WaitUntil pollMilliseconds="50" ' + $check.wait + '>' + $check.predicate +
        '</WaitUntil></Act></TestCase></TestPlan>'
    $allPass = (Test-RunnerCase -Name $check.name -Xml $xml -ExpectedExitCode 2 -ExpectedCaseStatus 'ERROR' -ExpectedWaitError $check.error) -and $allPass
}

if (-not $allPass) {
    Write-Host "[TESTPLAN SMOKE] One or more cases failed."
    exit 1
}

Write-Host "[TESTPLAN SMOKE] All Test Plan smoke cases passed."
exit 0
