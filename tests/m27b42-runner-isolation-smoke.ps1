[CmdletBinding()]
param(
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}
if (-not (Test-Path -LiteralPath $ControllerExe)) {
    throw "Controller executable not found: $ControllerExe"
}
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path

$passCount = 0
$failCount = 0
$all = $true
function Pass([string]$Name) {
    Write-Host "[PASS] $Name"
    $script:passCount++
}
function Fail([string]$Name, [string]$Message) {
    Write-Host "[FAIL] $Name"
    Write-Host "  $Message"
    $script:failCount++
    $script:all = $false
}

$ToolNames = @(
    "harness/get_status",
    "rimworld/get_game_info",
    "rimworld/pause_game",
    "rimworld/step_game_ticks",
    "rimworld/list_colonists",
    "rimworld/get_map_target_info",
    "rimworld/set_draft",
    "harness/list_logs"
)

function New-Pawn {
    return [ordered]@{
        pawnId = "Thing_1"
        name = "Alice"
        fullName = "Test Alice"
        kindDef = "Colonist"
        faction = "Test Faction"
        factionDef = "PlayerColony"
        factionIsPlayer = $true
        mapId = "Map_0"
        mapIndex = 0
        position = [ordered]@{ x = 10; z = 10 }
        drafted = $false
        dead = $false
        downed = $false
        spawned = $true
        job = "Idle"
        mentalState = $null
        humanlike = $true
        animal = $false
        mechanoid = $false
        insect = $false
    }
}

function Start-FakeAgentServer {
    param([string]$OutPrefix)

    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    return Start-Job -ArgumentList $OutPrefix, $ToolNames, (New-Pawn) -ScriptBlock {
        param($OutPrefix, $ToolNames, $Pawn)

        $state = @{
            paused = $false
            ticksGame = 100
            pawn = $Pawn
        }
        . $using:fixtureHelper
        Initialize-AgentFixture $OutPrefix

        function Get-FixtureState {
            return [ordered]@{
                programState = "Playing"
                playable = $true
                currentMapId = "Map_0"
                mapCount = 1
                paused = $state.paused
            }
        }

        function Handle-Tool([IO.Stream]$Stream, [string]$Id, $Params) {
            $name = [string]$Params.name
            $args = $Params.arguments
            switch ($name) {
                "harness/get_status" {
                    Send-AgentFixtureResult $Stream $Id ([ordered]@{
                        success = $true
                        state = (Get-FixtureState)
                    })
                }
                "rimworld/get_game_info" {
                    Send-AgentFixtureResult $Stream $Id ([ordered]@{
                        success = $true
                        status = "game_loaded"
                        ticksGame = $state.ticksGame
                        state = (Get-FixtureState)
                    })
                }
                "rimworld/pause_game" {
                    $state.paused = [bool]$args.pause
                    Send-AgentFixtureResult $Stream $Id ([ordered]@{
                        success = $true
                        paused = [bool]$state.paused
                    })
                }
                "rimworld/step_game_ticks" {
                    $requested = [int]$args.ticks
                    $start = [long]$state.ticksGame
                    $state.ticksGame = $start + $requested
                    Send-AgentFixtureResult $Stream $Id ([ordered]@{
                        success = $true
                        advancedTicks = $requested
                        startTicksGame = $start
                        endTicksGame = $state.ticksGame
                        status = "completed"
                    })
                }
                "rimworld/list_colonists" {
                    Send-AgentFixtureResult $Stream $Id ([ordered]@{
                        success = $true
                        count = 1
                        colonists = @($state.pawn)
                    })
                }
                "rimworld/get_map_target_info" {
                    if ([string]$args.pawnId -ne [string]$state.pawn.pawnId) {
                        Send-AgentFixtureError $Stream $Id "pawn not found"
                        return
                    }
                    Send-AgentFixtureResult $Stream $Id ([ordered]@{
                        success = $true
                        kind = "pawn"
                        pawnId = $state.pawn.pawnId
                        mapId = "Map_0"
                        target = $state.pawn
                        cellRect = [ordered]@{ x = 10; z = 10; width = 1; height = 1 }
                    })
                }
                "rimworld/set_draft" {
                    if ([string]$args.pawnId -ne [string]$state.pawn.pawnId) {
                        Send-AgentFixtureError $Stream $Id "pawn not found"
                        return
                    }
                    $state.pawn.drafted = [bool]$args.drafted
                    Send-AgentFixtureResult $Stream $Id ([ordered]@{
                        success = $true
                        drafted = [bool]$state.pawn.drafted
                    })
                }
                "harness/list_logs" {
                    Send-AgentFixtureResult $Stream $Id ([ordered]@{ success = $true; logs = @() })
                }
                default {
                    Send-AgentFixtureError $Stream $Id ("Method not found: " + $name)
                }
            }
        }

        $stopFile = $OutPrefix + ".stop"
        while (-not (Test-Path -LiteralPath $stopFile)) {
            $stream = Wait-AgentFixtureConnection
            if ($null -eq $stream) { break }
            try {
                $json = Read-AgentFixtureRequest $stream
                if ($null -eq $json) { continue }
                $request = $json
                $id = [string]$request.requestId
                if ([string]$request.command -eq "tools.list") { Send-AgentFixtureResult $stream $id ([string[]]$ToolNames); continue }
                elseif ([string]$request.command -eq "tools.call") {
                    Handle-Tool $stream $id $request.call
                }
                else {
                    Send-AgentFixtureError $stream $id ("Method not found: " + $request.command)
                }
            }
            finally {
                $stream.Dispose()
            }
        }
    }
}

function Invoke-Plan([string]$Name, [string]$Xml) {
    $runDir = Join-Path ([System.IO.Path]::GetTempPath()) ("rath-m27b42-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $runDir -Force | Out-Null
    $xmlPath = Join-Path $runDir "plan.xml"
    [System.IO.File]::WriteAllText($xmlPath, $Xml, (New-Object System.Text.UTF8Encoding($false)))

    $outPrefix = Join-Path $runDir "server"
    $job = Start-FakeAgentServer $outPrefix
    try {
        $readyFile = $outPrefix + ".ready"
        $deadline = (Get-Date).AddSeconds(15)
        while (-not (Test-Path -LiteralPath $readyFile) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 50
        }
        if (-not (Test-Path -LiteralPath $readyFile)) { throw "Fake server did not start for $Name" }

        $console = & $ControllerExe "--run-dir" $runDir "test-plan" "--file" $xmlPath 2>&1 | Out-String
        $exitCode = $LASTEXITCODE
        $resultPath = Join-Path $runDir "TestPlanResult.json"
        if (-not (Test-Path -LiteralPath $resultPath)) {
            throw "TestPlanResult.json missing for $Name. console=$console"
        }
        return [pscustomobject]@{
            ExitCode = $exitCode
            Result = (Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json)
            Console = $console
        }
    }
    finally {
        [System.IO.File]::WriteAllText(($outPrefix + ".stop"), "stop")
        Wait-Job $job -Timeout 10 | Out-Null
        Receive-Job $job | Out-Null
        Remove-Job $job -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $runDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

try {
    $strongBoundary = Invoke-Plan "strong-boundary" @'
<TestPlan version="1">
  <TestCase id="StrongFirst">
    <Act><StepTicks ticks="1" /></Act>
  </TestCase>
  <TestCase id="MustWaitForStrongIsolation">
    <Arrange><EnsureGameReady /></Arrange>
  </TestCase>
</TestPlan>
'@
    $cases = @($strongBoundary.Result.cases)
    if ($strongBoundary.ExitCode -eq 0 -and
        $strongBoundary.Result.aborted -eq $false -and
        $strongBoundary.Result.isolationStopped -eq $true -and
        [int]$strongBoundary.Result.summary.plannedTotal -eq 2 -and
        [int]$strongBoundary.Result.summary.total -eq 1 -and
        $cases.Count -eq 1 -and
        $cases[0].status -eq "PASS" -and
        $cases[0].isolationDecision.kind -eq "RequireStrongIsolation" -and
        $cases[0].isolationDecision.reason -eq "StaticStrongIsolationRequired" -and
        $strongBoundary.Result.isolationStop.caseId -eq "StrongFirst") {
        Pass "Strong isolation boundary stops remaining cases without fabricating ERROR"
    }
    else { Fail "Strong boundary scheduling" ($strongBoundary.Result | ConvertTo-Json -Compress -Depth 12) }

    $recoveryContinue = Invoke-Plan "recovery-continue" @'
<TestPlan version="1">
  <TestCase id="RecoveryFirst">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act><Draft pawn="$pawn" value="true" /></Act>
    <Cleanup><Draft pawn="$pawn" value="false" /></Cleanup>
  </TestCase>
  <TestCase id="RunsSameSession">
    <Arrange><EnsureGameReady /></Arrange>
  </TestCase>
</TestPlan>
'@
    $cases = @($recoveryContinue.Result.cases)
    if ($recoveryContinue.ExitCode -eq 0 -and
        $recoveryContinue.Result.aborted -eq $false -and
        $recoveryContinue.Result.isolationStopped -eq $false -and
        [int]$recoveryContinue.Result.summary.total -eq 2 -and
        $cases.Count -eq 2 -and
        $cases[0].isolationDecision.kind -eq "ContinueSameSession" -and
        $cases[0].isolationDecision.reason -eq "RecoveryProven" -and
        $cases[1].status -eq "PASS") {
        Pass "RecoveryProven continues directly into next case"
    }
    else { Fail "Recovery continuation" ($recoveryContinue.Result | ConvertTo-Json -Compress -Depth 12) }

    $businessErrorContinue = Invoke-Plan "business-error-continue" @'
<TestPlan version="1">
  <TestCase id="ErrorButRecovered">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act><Draft pawn="$pawn" value="true" /></Act>
    <Assert><AssertTrue value="$missing" /></Assert>
    <Cleanup><Draft pawn="$pawn" value="false" /></Cleanup>
  </TestCase>
  <TestCase id="StillRuns">
    <Arrange><EnsureGameReady /></Arrange>
  </TestCase>
</TestPlan>
'@
    $cases = @($businessErrorContinue.Result.cases)
    if ($businessErrorContinue.ExitCode -eq 2 -and
        $businessErrorContinue.Result.aborted -eq $false -and
        $businessErrorContinue.Result.isolationStopped -eq $false -and
        [int]$businessErrorContinue.Result.summary.total -eq 2 -and
        $cases.Count -eq 2 -and
        $cases[0].status -eq "ERROR" -and
        $cases[0].cleanupStatus -eq "PASS" -and
        $cases[0].isolationDecision.kind -eq "ContinueSameSession" -and
        $cases[0].isolationDecision.reason -eq "RecoveryProven" -and
        $cases[1].status -eq "PASS") {
        Pass "Business ERROR does not stop next case when isolation recovery is Proven"
    }
    else { Fail "Business ERROR isolation separation" ($businessErrorContinue.Result | ConvertTo-Json -Compress -Depth 12) }

    $cleanupAbort = Invoke-Plan "cleanup-abort" @'
<TestPlan version="1">
  <TestCase id="CleanupBreaksTrust">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Cleanup><Draft pawn="$missing" value="false" /></Cleanup>
  </TestCase>
  <TestCase id="MustNotRun">
    <Arrange><EnsureGameReady /></Arrange>
  </TestCase>
</TestPlan>
'@
    $cases = @($cleanupAbort.Result.cases)
    if ($cleanupAbort.ExitCode -eq 2 -and
        $cleanupAbort.Result.aborted -eq $true -and
        $cleanupAbort.Result.isolationStopped -eq $false -and
        [int]$cleanupAbort.Result.summary.total -eq 1 -and
        $cases.Count -eq 1 -and
        $cases[0].cleanupStatus -eq "ERROR" -and
        $cases[0].isolationDecision.kind -eq "AbortUntrusted" -and
        $cases[0].isolationDecision.reason -eq "CleanupFailed") {
        Pass "Cleanup ERROR preserves P0 AbortUntrusted behavior"
    }
    else { Fail "Cleanup abort scheduling" ($cleanupAbort.Result | ConvertTo-Json -Compress -Depth 12) }

    $singleStrong = Invoke-Plan "single-strong" @'
<TestPlan version="1">
  <TestCase id="OnlyStrong">
    <Act><StepTicks ticks="1" /></Act>
  </TestCase>
</TestPlan>
'@
    $cases = @($singleStrong.Result.cases)
    if ($singleStrong.ExitCode -eq 0 -and
        $singleStrong.Result.aborted -eq $false -and
        $singleStrong.Result.isolationStopped -eq $false -and
        [int]$singleStrong.Result.summary.total -eq 1 -and
        $cases.Count -eq 1 -and
        $cases[0].isolationDecision.kind -eq "RequireStrongIsolation") {
        Pass "final Strong case reports decision without manufacturing run-level stop"
    }
    else { Fail "Final strong case semantics" ($singleStrong.Result | ConvertTo-Json -Compress -Depth 12) }
}
catch {
    Fail "M2.7-B4.2 runner isolation integration" $_.Exception.ToString()
}

Write-Host "B4.2 runner isolation smoke: PASS=$passCount FAIL=$failCount"
if (-not $all) { exit 1 }
Write-Host "M2.7-B4.2 runner isolation integration smoke: PASS"
exit 0
