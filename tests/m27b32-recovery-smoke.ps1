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

$ToolNames = @(
    "harness/get_status",
    "rimworld/pause_game",
    "rimworld/list_colonists",
    "rimworld/get_map_target_info",
    "rimworld/set_draft",
    "harness/list_logs"
)

$all = $true
$passCount = 0
$failCount = 0
function Pass([string]$Name) { Write-Host "[PASS] $Name"; $script:passCount++ }
function Fail([string]$Name, [string]$Message) {
    Write-Host "[FAIL] $Name"
    Write-Host "  $Message"
    $script:all = $false
    $script:failCount++
}

function New-Scenario {
    param(
        [bool]$Paused = $false,
        [bool]$Drafted = $false,
        [bool]$FailDraftVerificationAfterSetTrue = $false,
        [bool]$RefuseDraftFalse = $false
    )
    [ordered]@{
        paused = $Paused
        pawnId = "Thing_1"
        drafted = $Drafted
        setDraftCalls = 0
        pauseCalls = 0
        failDraftVerificationAfterSetTrue = $FailDraftVerificationAfterSetTrue
        failDraftVerificationTriggered = $false
        wrongDraftReadPending = $false
        refuseDraftFalse = $RefuseDraftFalse
    }
}

function Start-FakeAgentServer {
    param([string]$ScenarioPath, [string]$OutPrefix)

    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    Start-Job -ArgumentList $ScenarioPath, $OutPrefix, $ToolNames -ScriptBlock {
        param($ScenarioPath, $OutPrefix, $ToolNames)
        $scenario = Get-Content -LiteralPath $ScenarioPath -Raw | ConvertFrom-Json
        . $using:fixtureHelper
        Initialize-AgentFixture $OutPrefix

        function Persist-State {
            $scenario | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath ($OutPrefix + ".state.json") -Encoding utf8
        }

        function Pawn-Object([bool]$ReportedDrafted) {
            [ordered]@{
                pawnId = [string]$scenario.pawnId
                name = "Alice"; fullName = "Test Alice"; kindDef = "Colonist"
                faction = "Player"; factionDef = "PlayerColony"; factionIsPlayer = $true
                mapId = "Map_0"; mapIndex = 0; position = [ordered]@{ x = 10; z = 10 }
                drafted = $ReportedDrafted; dead = $false; downed = $false; spawned = $true
                job = "Idle"; mentalState = $null; humanlike = $true; animal = $false
                mechanoid = $false; insect = $false
            }
        }

        Persist-State
        $stop = $OutPrefix + ".stop"
        try {
            while (-not (Test-Path -LiteralPath $stop)) {

                $stream = Wait-AgentFixtureConnection
                if ($null -eq $stream) { break }
                try {
                    $raw = Read-AgentFixtureRequest $stream
                    if ($null -eq $raw) { continue }
                    $request = $raw
                    $id = [string]$request.requestId
                    $method = [string]$request.command

                    if ($method -eq "tools.list") { Send-AgentFixtureResult $stream $id ([string[]]$ToolNames); continue }
                    if ($method -ne "tools.call") {
                        Send-AgentFixtureError $stream $id ("Method not found: " + $method)
                        continue
                    }

                    $tool = [string]$request.call.name
                    $args = $request.call.arguments
                    switch ($tool) {
                        "harness/list_logs" {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; logs = @() })
                        }
                        "harness/get_status" {
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                success = $true
                                state = [ordered]@{
                                    programState = "Playing"; playable = $true
                                    currentMapId = "Map_0"; mapCount = 1
                                    paused = [bool]$scenario.paused
                                }
                            })
                        }
                        "rimworld/pause_game" {
                            $scenario.pauseCalls = [int]$scenario.pauseCalls + 1
                            $scenario.paused = [bool]$args.pause
                            Persist-State
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; paused = [bool]$scenario.paused })
                        }
                        "rimworld/list_colonists" {
                            $pawn = Pawn-Object ([bool]$scenario.drafted)
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; count = 1; colonists = @($pawn) })
                        }
                        "rimworld/get_map_target_info" {
                            if ([string]$args.pawnId -ne [string]$scenario.pawnId) {
                                Send-AgentFixtureError $stream $id ("Resource not found: " + [string]$args.pawnId)
                                continue
                            }
                            $reported = [bool]$scenario.drafted
                            if ([bool]$scenario.wrongDraftReadPending) {
                                $reported = $false
                                $scenario.wrongDraftReadPending = $false
                                Persist-State
                            }
                            $pawn = Pawn-Object $reported
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                success = $true; kind = "pawn"; pawnId = $scenario.pawnId
                                mapId = "Map_0"; target = $pawn
                                cellRect = [ordered]@{ x = 10; z = 10; width = 1; height = 1 }
                            })
                        }
                        "rimworld/set_draft" {
                            $scenario.setDraftCalls = [int]$scenario.setDraftCalls + 1
                            $requested = [bool]$args.drafted
                            if (-not ([bool]$scenario.refuseDraftFalse -and -not $requested)) {
                                $scenario.drafted = $requested
                            }
                            if ([bool]$scenario.failDraftVerificationAfterSetTrue -and
                                $requested -and
                                -not [bool]$scenario.failDraftVerificationTriggered) {
                                $scenario.failDraftVerificationTriggered = $true
                                $scenario.wrongDraftReadPending = $true
                            }
                            Persist-State
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; drafted = $requested })
                        }
                        default {
                            Send-AgentFixtureError $stream $id ("Tool not found: " + $tool)
                        }
                    }
                }
                finally { $stream.Dispose() }
            }
        }
        finally {
            Persist-State

        }
    }
}

function Invoke-RecoveryCase {
    param(
        [string]$Name,
        [string]$Xml,
        $Scenario,
        [int]$ExpectedExit
    )

    $runDir = Join-Path ([System.IO.Path]::GetTempPath()) ("rath-b32-" + $Name + "-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $runDir -Force | Out-Null
    $xmlPath = Join-Path $runDir "plan.xml"
    $scenarioPath = Join-Path $runDir "scenario.json"
    $prefix = Join-Path $runDir "server"
    [System.IO.File]::WriteAllText($xmlPath, $Xml, (New-Object System.Text.UTF8Encoding($false)))
    $Scenario | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $scenarioPath -Encoding utf8

    $job = Start-FakeAgentServer -ScenarioPath $scenarioPath -OutPrefix $prefix
    try {
        $deadline = (Get-Date).AddSeconds(15)
        while (-not (Test-Path -LiteralPath ($prefix + ".ready")) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 50
        }
        if (-not (Test-Path -LiteralPath ($prefix + ".ready"))) { throw "Fake server did not become ready." }

        $stdout = & $ControllerExe "--run-dir" $runDir "test-plan" "--file" $xmlPath 2>&1 | Out-String
        $exit = $LASTEXITCODE
        $resultPath = Join-Path $runDir "TestPlanResult.json"
        $result = if (Test-Path -LiteralPath $resultPath) {
            Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
        } else { $null }

        [System.IO.File]::WriteAllText(($prefix + ".stop"), "stop")
        Wait-Job $job -Timeout 15 | Out-Null
        Receive-Job $job | Out-Null
        $state = Get-Content -LiteralPath ($prefix + ".state.json") -Raw | ConvertFrom-Json

        [pscustomobject]@{
            Name = $Name; Exit = $exit; ExpectedExit = $ExpectedExit
            Stdout = $stdout; Result = $result; State = $state; RunDir = $runDir
        }
    }
    finally {
        if ($job.State -eq "Running") {
            [System.IO.File]::WriteAllText(($prefix + ".stop"), "stop")
            Wait-Job $job -Timeout 5 | Out-Null
        }
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }
}

$runs = @()
try {
    $exactXml = @'
<TestPlan version="1">
  <TestCase id="B32.Exact">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act>
      <Pause value="true" />
      <Draft pawn="$pawn" value="true" result="draft" />
    </Act>
    <Assert><AssertTrue value="$draft.verified" /></Assert>
    <Cleanup>
      <Draft pawn="$pawn" value="false" />
      <Pause value="false" />
    </Cleanup>
  </TestCase>
</TestPlan>
'@
    $exact = Invoke-RecoveryCase "exact" $exactXml (New-Scenario) 0
    $runs += $exact.RunDir
    $case = @($exact.Result.cases)[0]
    $mutations = @($case.isolation.mutations)
    $allProven = $mutations.Count -eq 4 -and @($mutations | Where-Object { $_.recoveryProof.status -ne "Proven" }).Count -eq 0
    if ($exact.Exit -eq 0 -and $case.status -eq "PASS" -and
        $case.isolation.staticRequirement -eq "RecoveryProofRequired" -and
        $case.isolation.recoveryStatus -eq "Proven" -and
        $case.isolation.trustedAfterCase -eq $true -and $allProven -and
        $case.isolation.exactRecoveryCoverage -eq "Draft,Pause" -and
        -not [bool]$exact.State.paused -and -not [bool]$exact.State.drafted) {
        Pass "Draft+Pause recover exactly after explicit Cleanup and produce Proven trust"
    }
    else {
        Fail "exact recovery" ("exit=$($exact.Exit) status=$($case.status) isolation=" + ($case.isolation | ConvertTo-Json -Compress -Depth 12) + " state=" + ($exact.State | ConvertTo-Json -Compress))
    }

    $partialXml = @'
<TestPlan version="1">
  <TestCase id="B32.PartialFailure">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act><Draft pawn="$pawn" value="true" /></Act>
    <Cleanup />
  </TestCase>
</TestPlan>
'@
    $partial = Invoke-RecoveryCase "partial" $partialXml (New-Scenario -FailDraftVerificationAfterSetTrue $true) 2
    $runs += $partial.RunDir
    $case = @($partial.Result.cases)[0]
    $mutation = @($case.isolation.mutations)[0]
    if ($partial.Exit -eq 2 -and $case.status -eq "ERROR" -and
        $mutation.outcome -eq "FailedPossiblyMutated" -and
        $mutation.recoveryProof.status -eq "Proven" -and
        $case.isolation.recoveryStatus -eq "Proven" -and
        $case.isolation.trustedAfterCase -eq $true -and
        -not [bool]$partial.State.drafted) {
        Pass "partially-mutated Draft ERROR is still recovered and independently proven"
    }
    else {
        Fail "partial mutation recovery" ("exit=$($partial.Exit) status=$($case.status) isolation=" + ($case.isolation | ConvertTo-Json -Compress -Depth 12) + " state=" + ($partial.State | ConvertTo-Json -Compress))
    }

    $captureXml = @'
<TestPlan version="1">
  <TestCase id="B32.CaptureFailure">
    <Act><Draft pawn="Thing_missing" value="true" /></Act>
    <Cleanup />
  </TestCase>
</TestPlan>
'@
    $capture = Invoke-RecoveryCase "capture" $captureXml (New-Scenario) 2
    $runs += $capture.RunDir
    $case = @($capture.Result.cases)[0]
    $mutation = @($case.isolation.mutations)[0]
    if ($capture.Exit -eq 2 -and $case.status -eq "ERROR" -and
        $mutation.outcome -eq "CaptureFailed" -and
        $mutation.recoveryProof.status -eq "Failed" -and
        $case.isolation.trustedAfterCase -eq $false -and
        [int]$capture.State.setDraftCalls -eq 0) {
        Pass "capture failure blocks the protected mutation before SetDraft executes"
    }
    else {
        Fail "capture guard" ("exit=$($capture.Exit) mutation=" + ($mutation | ConvertTo-Json -Compress -Depth 10) + " state=" + ($capture.State | ConvertTo-Json -Compress))
    }

    $recoveryFailXml = @'
<TestPlan version="1">
  <TestCase id="B32.RecoveryFailure">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act><Draft pawn="$pawn" value="true" /></Act>
    <Cleanup />
  </TestCase>
</TestPlan>
'@
    $recoveryFail = Invoke-RecoveryCase "recovery-fail" $recoveryFailXml (New-Scenario -RefuseDraftFalse $true) 0
    $runs += $recoveryFail.RunDir
    $case = @($recoveryFail.Result.cases)[0]
    $mutation = @($case.isolation.mutations)[0]
    if ($recoveryFail.Exit -eq 0 -and $case.status -eq "PASS" -and
        $mutation.outcome -eq "Succeeded" -and
        $mutation.recoveryProof.status -eq "Failed" -and
        $case.isolation.recoveryStatus -eq "Failed" -and
        $case.isolation.trustedAfterCase -eq $false -and
        [bool]$recoveryFail.State.drafted) {
        Pass "failed recovery verification never fabricates Proven or trusted isolation"
    }
    else {
        Fail "recovery verification failure" ("exit=$($recoveryFail.Exit) status=$($case.status) isolation=" + ($case.isolation | ConvertTo-Json -Compress -Depth 12) + " state=" + ($recoveryFail.State | ConvertTo-Json -Compress))
    }
}
catch {
    Fail "M2.7-B3.2 recovery smoke" $_.Exception.ToString()
}
finally {
    foreach ($runDir in $runs) {
        Remove-Item -LiteralPath $runDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "B3.2 recovery smoke: PASS=$passCount FAIL=$failCount"
if (-not $all) { exit 1 }
Write-Host "M2.7-B3.2 Draft+Pause exact recovery smoke: PASS"
exit 0
