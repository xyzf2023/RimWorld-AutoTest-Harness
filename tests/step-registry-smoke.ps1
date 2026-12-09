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

$all = $true
function Pass([string]$Name) { Write-Host "[PASS] $Name" }
function Fail([string]$Name, [string]$Message) {
    Write-Host "[FAIL] $Name"
    Write-Host "  $Message"
    $script:all = $false
}

# 检查注册一致性、已有步骤、发现元数据以及重复注册拒绝行为。
try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $registryType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepRegistry", $true)
    $staticFlags = [System.Reflection.BindingFlags]::Static -bor `
                   [System.Reflection.BindingFlags]::Public -bor `
                   [System.Reflection.BindingFlags]::NonPublic
    $instanceFlags = [System.Reflection.BindingFlags]::Instance -bor `
                     [System.Reflection.BindingFlags]::Public -bor `
                     [System.Reflection.BindingFlags]::NonPublic

    $registry = $registryType.GetProperty("Default", $staticFlags).GetValue($null, $null)
    $collection = $registryType.GetProperty("Registrations", $instanceFlags).GetValue($registry, $null)
    $registrations = @()
    foreach ($registration in $collection) { $registrations += $registration }

    $expectedNames = @(
        "AssertEquals", "AssertFalse", "AssertNoErrorLog", "AssertPawnPosition", "AssertThingAbsent", "AssertTrue",
        "CancelCurrentTargeter", "CaptureLogCursor", "CaptureRelevantLogs", "CaptureUiEvidence", "CaptureUiLayout", "ChooseFloatMenuOption", "ChooseLoadedWorldMap", "ClearText", "ClickMapTargetCell", "ClickUiControl", "CloseFloatMenu", "CloseWindow",
        "Draft", "EnsureGameReady", "FindFloatMenuOption", "FindGizmo", "FindPawn", "FindUiControl", "FindWalkableCell", "FindWindow",
        "FloatMenuOptionState", "FocusUiControl", "GameTicksAtLeast", "GizmoState", "InvokeGizmo",
        "ObservePawnReachability", "DiscoverStateSurface", "SnapshotStateSurface", "DiffStateSurface",
        "ObserveDebugState", "EnsureDebugState", "FindDeveloperAction", "InvokeDeveloperAction",
        "LoadScenario", "MovePawn", "ObservePawnJob", "OpenFloatMenu", "Pause", "PawnAt", "PawnDrafted", "PawnJobState", "PawnKindExists",
        "PressAccept", "PressCancel", "ProbeEquals", "ReadProbe", "SaveScenario", "ScrollUiControl",
        "SnapshotPawn", "SnapshotScene", "SnapshotTargeterState", "SnapshotUiControl", "SpawnThing", "StepTicks", "TargeterState", "TypeText", "UiControlState", "WaitTicks", "WaitUntil", "WindowState"
    ) | Sort-Object

    $actualNames = @()
    $executableCount = 0
    $predicateCount = 0
    $parityOk = $true
    $metadataOk = $true
    foreach ($registration in $registrations) {
        $rt = $registration.GetType()
        $spec = $rt.GetProperty("Spec").GetValue($registration, $null)
        $executor = $rt.GetProperty("Executor").GetValue($registration, $null)
        $predicateEvaluator = $rt.GetProperty("PredicateEvaluator").GetValue($registration, $null)
        $st = $spec.GetType()
        $actualNames += [string]$st.GetProperty("ElementName").GetValue($spec, $null)
        $kind = $st.GetProperty("Kind").GetValue($spec, $null).ToString()
        $summary = [string]$st.GetProperty("Summary").GetValue($spec, $null)
        $headless = $st.GetProperty("HeadlessCompatible").GetValue($spec, $null)
        if ($summary.Length -lt 10 -or $summary.Length -gt 25 -or
            $summary -notmatch '^[\u4e00-\u9fff]+$' -or $headless -isnot [bool]) { $metadataOk = $false }
        if ($kind -eq "Executable") {
            $executableCount++
            if ($null -eq $executor -or $null -ne $predicateEvaluator) { $parityOk = $false }
        }
        elseif ($kind -eq "Predicate") {
            $predicateCount++
            if ($null -ne $executor -or $null -eq $predicateEvaluator) { $parityOk = $false }
        }
        else { $parityOk = $false }
    }
    $actualNames = $actualNames | Sort-Object

    if ($registrations.Count -eq ($executableCount + $predicateCount) -and
        @($actualNames | Select-Object -Unique).Count -eq $registrations.Count) {
        Pass "registry count and unique names"
    }
    else {
        Fail "registry count" "total=$($registrations.Count) executable=$executableCount predicate=$predicateCount"
    }

    if ($parityOk) { Pass "executable/predicate registration parity" }
    else { Fail "registration parity" "executor/evaluator pairing is inconsistent" }

    if (@($expectedNames | Where-Object { $_ -cnotin $actualNames }).Count -eq 0) {
        Pass "previously registered TestPlan elements remain present"
    }
    else { Fail "registered element set" ("actual=" + ($actualNames -join ",")) }
    if ($metadataOk) { Pass "all built-in steps declare Chinese summaries and Headless classification" }
    else { Fail "discovery metadata" "a summary or Headless classification is invalid" }

    $reviewedLogic = @(
        'AssertDesignations', 'AssertDesignationDelta', 'AssertHeldThings', 'AssertHeldThingTransfer',
        'AssertHediffRemainingTicks', 'AssertQuests', 'AssertQuestDelta', 'AssertTargetDamage',
        'SelectBill', 'DiffStateSurface', 'DiscoverStateSurface', 'ReadBills', 'ReadCountedResource',
        'ReadDesignations', 'ReadHediffInstances', 'ReadResearch', 'SnapshotQuests', 'ReadGasDensity',
        'BeginLordMembership', 'ReadLordMembership', 'EndLordMembership',
        'BeginTargetDamage', 'ReadTargetDamage', 'EndTargetDamage'
    )
    $graphicsSteps = @('ClickUiControl', 'CaptureUiEvidence', 'OpenFloatMenu', 'GizmoState', 'TargeterState')
    $classifications = @{}
    foreach ($registration in $registrations) {
        $spec = $registration.GetType().GetProperty('Spec').GetValue($registration, $null)
        $classifications[$spec.ElementName] = $spec.HeadlessCompatible
    }
    $wrong = @($reviewedLogic | Where-Object { -not $classifications.ContainsKey($_) -or $classifications[$_] -ne $true }) +
             @($graphicsSteps | Where-Object { -not $classifications.ContainsKey($_) -or $classifications[$_] -ne $false })
    if ($wrong.Count -eq 0) { Pass 'reviewed logic and graphical step classifications' }
    else { Fail 'reviewed step classifications' ($wrong -join ', ') }

    $fresh = [System.Activator]::CreateInstance($registryType, $true)
    $registerMethod = $registryType.GetMethod("Register", $instanceFlags)
    [void]$registerMethod.Invoke($fresh, @($registrations[0]))
    $duplicateRejected = $false
    try {
        [void]$registerMethod.Invoke($fresh, @($registrations[0]))
    }
    catch {
        # PowerShell may wrap reflection failures in MethodInvocationException,
        # with TargetInvocationException and the product exception nested below.
        # Walk to the root exception so this smoke asserts product behavior rather
        # than depending on a host-specific reflection wrapper type.
        $rootException = $_.Exception
        while ($null -ne $rootException.InnerException) {
            $rootException = $rootException.InnerException
        }
        if ($rootException -is [System.InvalidOperationException] -and
            $rootException.Message -like "Duplicate TestPlan step registration*") {
            $duplicateRejected = $true
        }
        else {
            throw
        }
    }
    if ($duplicateRejected) { Pass "duplicate registration fails fast" }
    else { Fail "duplicate registration" "second registration was not rejected deterministically" }
}
catch { Fail "registry reflection checks" $_.Exception.ToString() }

try {
    $fuzzy = (& $ControllerExe find-step '气体' | Out-String) | ConvertFrom-Json
    $gas = @($fuzzy.matches | Where-Object { $_.name -ceq 'ReadGasDensity' })
    if ($gas.Count -eq 1 -and $gas[0].headlessCompatible -eq $true -and
        $gas[0].summary -match '气体' -and $gas[0].summary.Length -ge 10) {
        Pass "fuzzy search includes summary and Headless classification"
    }
    else { Fail "fuzzy search metadata" ($fuzzy | ConvertTo-Json -Depth 10 -Compress) }

    $batch = (& $ControllerExe find-step ' ReadGasDensity,clickuicontrol,MissingStep ' --limit 1 | Out-String) | ConvertFrom-Json
    if (@($batch.steps).Count -eq 2 -and $batch.steps[0].name -ceq 'ReadGasDensity' -and
        $batch.steps[0].headlessCompatible -eq $true -and $batch.steps[0].required.gasType -and
        $batch.steps[1].name -ceq 'ClickUiControl' -and $batch.steps[1].headlessCompatible -eq $false -and
        @($batch.notFound).Count -eq 1 -and $batch.notFound[0] -ceq 'MissingStep') {
        Pass "batch exact search returns full specifications and missing names"
    }
    else { Fail "batch exact search" ($batch | ConvertTo-Json -Depth 10 -Compress) }
}
catch { Fail "find-step discovery checks" $_.Exception.ToString() }

# Minimal fake Agent runner proving WaitUntil result= is stored in TestPlanContext
# and consumed by later AssertTrue/AssertEquals steps.
$tools = @(
    "harness/list_logs",
    "rimworld/list_colonists",
    "rimworld/get_map_target_info",
    "rimworld/set_draft"
)

function Start-MinimalAgentServer {
    param([string]$Prefix, [string[]]$ToolNames)
    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    Start-Job -ArgumentList $Prefix, $ToolNames -ScriptBlock {
        param($Prefix, $ToolNames)
        . $using:fixtureHelper
        Initialize-AgentFixture $Prefix
        $drafted = $false

        function New-Pawn([bool]$isDrafted) {
            [ordered]@{
                pawnId = "Thing_1"; name = "Alice"; fullName = "Test Alice"; kindDef = "Colonist"
                faction = "Player"; factionDef = "PlayerColony"; factionIsPlayer = $true
                mapId = "Map_0"; mapIndex = 0; position = [ordered]@{ x = 10; z = 10 }
                drafted = $isDrafted; dead = $false; downed = $false; spawned = $true
                job = "Idle"; mentalState = $null; humanlike = $true; animal = $false
                mechanoid = $false; insect = $false
            }
        }

        $stop = $Prefix + ".stop"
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
                if ($method -ne "tools.call") { throw "unexpected method $method" }

                $name = [string]$request.call.name
                $args = $request.call.arguments
                switch ($name) {
                    "harness/list_logs" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; logs = @() })
                    }
                    "rimworld/list_colonists" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success = $true; count = 1; colonists = @(New-Pawn $drafted)
                        })
                    }
                    "rimworld/get_map_target_info" {
                        $pawn = New-Pawn $drafted
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success = $true; kind = "pawn"; pawnId = "Thing_1"; mapId = "Map_0"
                            target = $pawn
                            cellRect = [ordered]@{ x = 10; z = 10; width = 1; height = 1 }
                        })
                    }
                    "rimworld/set_draft" {
                        $drafted = [bool]$args.drafted
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; drafted = $drafted })
                    }
                    default { throw "unexpected tool $name" }
                }
            }
            finally { $stream.Dispose() }
        }
    }
}

$temp = Join-Path $env:TEMP ("rath-step-registry-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $temp -Force | Out-Null
$job = $null
try {
    $planPath = Join-Path $temp "wait-result.xml"
    [System.IO.File]::WriteAllText($planPath, @'
<TestPlan version="1">
  <TestCase id="Registry.WaitResult.Dataflow">
    <Arrange>
      <FindPawn first="true" result="pawn" />
      <Draft pawn="$pawn" value="true" />
    </Arrange>
    <Act>
      <WaitUntil timeoutSeconds="2" pollMilliseconds="50" result="wait">
        <PawnDrafted pawn="$pawn" value="true" />
      </WaitUntil>
    </Act>
    <Assert>
      <AssertTrue value="$wait.satisfied" />
      <AssertEquals actual="$wait.predicate" expected="PawnDrafted" />
    </Assert>
    <Cleanup>
      <Draft pawn="$pawn" value="false" />
    </Cleanup>
  </TestCase>
</TestPlan>
'@, (New-Object System.Text.UTF8Encoding($false)))

    $prefix = Join-Path $temp "server"
    $job = Start-MinimalAgentServer -Prefix $prefix -ToolNames $tools
    $readyFile = $prefix + ".ready"
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while (-not (Test-Path -LiteralPath $readyFile) -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 50
    }
    if (-not (Test-Path -LiteralPath $readyFile)) { throw "fake Agent server did not become ready" }

    $output = & $ControllerExe "--run-dir" $temp "test-plan" "--file" $planPath 2>&1 | Out-String
    $exitCode = $LASTEXITCODE
    [System.IO.File]::WriteAllText(($prefix + ".stop"), "stop")
    Wait-Job $job -Timeout 5 | Out-Null

    $resultPath = Join-Path $temp "TestPlanResult.json"
    if ($exitCode -ne 0 -or -not (Test-Path -LiteralPath $resultPath)) {
        Fail "WaitUntil result dataflow runner" "exit=$exitCode output=$($output.Trim())"
    }
    else {
        $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
        $case = $result.cases[0]
        $waitStep = @($case.phases.act | Where-Object { $_.element -eq "WaitUntil" })[0]
        if ($case.status -eq "PASS" -and
            $waitStep.status -eq "PASS" -and
            $waitStep.resultVariable -eq "wait" -and
            $waitStep.resultSummary.satisfied -eq $true -and
            $waitStep.resultSummary.predicate -eq "PawnDrafted") {
            Pass "WaitUntil result dataflow executes through later assertions"
        }
        else { Fail "WaitUntil result dataflow result" ($case | ConvertTo-Json -Depth 10 -Compress) }
    }
}
catch { Fail "WaitUntil result dataflow runner" $_.Exception.ToString() }
finally {
    if ($null -ne $job) {
        try { [System.IO.File]::WriteAllText((Join-Path $temp "server.stop"), "stop") } catch { }
        Stop-Job $job -ErrorAction SilentlyContinue
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $all) { exit 1 }
Write-Host "TestPlan step registry smoke: PASS"
exit 0
