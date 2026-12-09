[CmdletBinding()]
param(
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}
if (-not (Test-Path -LiteralPath $ControllerExe -PathType Leaf)) {
    throw "Controller executable not found: $ControllerExe"
}
$ControllerExe = [IO.Path]::GetFullPath($ControllerExe)
$inventoryScript = Join-Path $repoRoot "launcher\capture-ui-capability-inventory.ps1"
$pass = 0
$fail = 0

function Pass([string]$Name) {
    $script:pass++
    Write-Host "[PASS] $Name"
}

function Fail([string]$Name, [string]$Details) {
    $script:fail++
    Write-Host "[FAIL] $Name"
    if (-not [string]::IsNullOrWhiteSpace($Details)) { Write-Host "  $Details" }
}

function Check([bool]$Condition, [string]$Name, [string]$Details = "") {
    if ($Condition) { Pass $Name }
    else { Fail $Name $Details }
}

function Get-StepByVariable($Case, [string]$Variable) {
    foreach ($phaseName in @("arrange", "act", "assert", "cleanup")) {
        foreach ($step in @($Case.phases.$phaseName)) {
            if ($null -ne $step -and [string]$step.resultVariable -eq $Variable) {
                return $step
            }
        }
    }
    return $null
}

function Get-AllSteps($Case) {
    return @($Case.phases.arrange) + @($Case.phases.act) +
        @($Case.phases.assert) + @($Case.phases.cleanup)
}

function Start-FakeUiAgentServer {
    param(
        [string]$Prefix,
        [ValidateSet("normal", "ambiguous-window")]
        [string]$Mode = "normal"
    )

    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    Start-Job -ArgumentList $Prefix, $Mode -ScriptBlock {
        param($Prefix, $Mode)

        . $using:fixtureHelper
        Initialize-AgentFixture $Prefix

        $windowOpen = $true
        $checkedAlpha = $false
        $checkedBeta = $false
        [double]$scrollY = 0
        $captureId = 0
        $eventsPath = $Prefix + ".events.jsonl"

        function Rect([double]$X, [double]$Y, [double]$Width, [double]$Height) {
            return [ordered]@{ x = $X; y = $Y; width = $Width; height = $Height }
        }

        function New-Window([int]$Id, [int]$Index) {
            return [ordered]@{
                index = $Index
                id = $Id
                type = "RimWorld.Dialog_Test"
                title = "Test Window"
                layer = "Dialog"
                isOpen = $true
                getsInput = $Index -eq 0
                closeOnAccept = $true
                closeOnCancel = $true
                forcePause = $false
                preventCameraMotion = $false
                absorbInputAroundWindow = $true
                rect = Rect (100 + ($Index * 20)) (100 + ($Index * 20)) 500 400
            }
        }

        function New-UiState {
            $windows = @()
            if ($windowOpen) {
                $windows += New-Window 101 0
                if ($Mode -eq "ambiguous-window") { $windows += New-Window 102 1 }
            }
            return [ordered]@{
                success = $true
                programState = "Playing"
                focusedWindowType = if ($windowOpen) { "RimWorld.Dialog_Test" } else { $null }
                topWindowType = if ($windowOpen) { "RimWorld.Dialog_Test" } else { $null }
                windowCount = $windows.Count
                windows = @($windows)
            }
        }

        function New-Control(
            [string]$Suffix,
            [string]$Kind,
            [string]$Source,
            [string]$Label,
            [string]$ValueText,
            [bool]$Actionable,
            $IsChecked,
            [double]$Y,
            $Scroll) {
            $control = [ordered]@{
                targetId = "ui-element:$captureId`:$Suffix"
                kind = $Kind
                source = $Source
                label = $Label
                valueText = $ValueText
                actionable = $Actionable
                clipCapable = $true
                disabled = $false
                depth = 1
                parentTargetId = $null
                rect = Rect 20 $Y 280 30
                screenRect = Rect 120 (100 + $Y) 280 30
            }
            if ($null -ne $IsChecked) { $control.isChecked = [bool]$IsChecked }
            if ($null -ne $Scroll) { $control.scroll = $Scroll }
            return $control
        }

        function New-Surface([int]$WindowId) {
            $atTop = $scrollY -le 0
            $atBottom = $scrollY -ge 100
            $scroll = [ordered]@{
                offsetX = 0
                offsetY = $scrollY
                maxOffsetX = 0
                maxOffsetY = 100
                canScrollX = $false
                canScrollY = $true
                atLeft = $true
                atRight = $true
                atTop = $atTop
                atBottom = $atBottom
                viewportScreenRect = Rect 120 230 280 100
                contentRect = Rect 0 0 280 200
            }
            return [ordered]@{
                captureTargetId = "ui-capture:$captureId"
                surfaceTargetId = "window:$WindowId`:RimWorld.Dialog_Test"
                surfaceKind = "Window"
                type = "RimWorld.Dialog_Test"
                title = "Test Window"
                label = "Test Window"
                semanticKind = "Dialog"
                rect = Rect 100 100 500 400
                screenRect = Rect 100 100 500 400
                elements = @(
                    (New-Control "alpha" "checkbox" "Widgets.Checkbox" "Alpha" $(if ($checkedAlpha) { "On" } else { "Off" }) $true $checkedAlpha 30 $null),
                    (New-Control "beta" "checkbox" "Widgets.Checkbox" "Beta" $(if ($checkedBeta) { "On" } else { "Off" }) $true $checkedBeta 70 $null),
                    (New-Control "derived-action" "button" "Widgets.ButtonInvisible" "" "" $true $null 105 $null),
                    (New-Control "derived-label" "label" "Widgets.Label" "Derived Action" "" $false $null 105 $null),
                    (New-Control "jobs" "scroll_view" "Widgets.BeginScrollView" "Job list" "$scrollY" $false $null 145 $scroll)
                )
            }
        }

        function New-UiLayout {
            $script:captureId++
            $surfaces = @()
            if ($windowOpen) {
                $surfaces += New-Surface 101
                if ($Mode -eq "ambiguous-window") { $surfaces += New-Surface 102 }
            }
            return [ordered]@{
                success = $true
                captureId = $captureId
                capturedFrame = 1000 + $captureId
                capturedAtUtc = [DateTime]::UtcNow.ToString("o")
                surfaceCount = $surfaces.Count
                surfaces = @($surfaces)
            }
        }

        function Write-Event([string]$Kind, [string]$TargetId, [bool]$Fresh) {
            $event = [ordered]@{
                kind = $Kind
                targetId = $TargetId
                latestCaptureId = $captureId
                fresh = $Fresh
            } | ConvertTo-Json -Compress
            [IO.File]::AppendAllText(
                $eventsPath, $event + [Environment]::NewLine,
                (New-Object Text.UTF8Encoding($false)))
        }

        $toolNames = @(
            "harness/get_status",
            "harness/list_logs",
            "harness/list_operations",
            "rimworld/get_game_info",
            "rimworld/get_ui_state",
            "rimworld/get_ui_layout",
            "rimworld/click_ui_target",
            "rimworld/scroll_ui_target",
            "rimworld/press_accept",
            "rimworld/press_cancel",
            "rimworld/close_window"
        )
        $stopPath = $Prefix + ".stop"

        function New-Descriptor([string]$Name) {
            $properties = [ordered]@{}
            $required = @()
            switch ($Name) {
                "harness/list_logs" {
                    $properties.limit = @{ type = "integer" }
                    $properties.afterSequence = @{ type = "string" }
                }
                "harness/list_operations" {
                    $properties.limit = @{ type = "integer" }
                    $properties.expandResults = @{ type = "boolean" }
                }
                "rimworld/get_ui_layout" {
                    $properties.surfaceId = @{ type = "string" }
                    $properties.timeoutMs = @{ type = "integer" }
                }
                "rimworld/click_ui_target" {
                    $properties.targetId = @{ type = "string" }
                    $properties.timeoutMs = @{ type = "integer" }
                    $required = @("targetId")
                }
                "rimworld/scroll_ui_target" {
                    $properties.targetId = @{ type = "string" }
                    $properties.deltaX = @{ type = "number" }
                    $properties.deltaY = @{ type = "number" }
                    $properties.targetX = @{ type = "number" }
                    $properties.targetY = @{ type = "number" }
                    $properties.timeoutMs = @{ type = "integer" }
                    $required = @("targetId")
                }
                "rimworld/close_window" { $properties.windowType = @{ type = "string" } }
            }
            $schema = [ordered]@{
                type = "object"
                properties = $properties
                additionalProperties = $false
            }
            if ($required.Count -gt 0) { $schema.required = $required }
            return [ordered]@{
                name = $Name
                title = $Name
                description = "Fake descriptor for M3-B3 UI semantic smoke"
                inputSchema = $schema
                outputSchema = [ordered]@{ type = "object" }
                requiresAuth = $true
            }
        }

        while (-not (Test-Path -LiteralPath $stopPath)) {

            $stream = Wait-AgentFixtureConnection
            if ($null -eq $stream) { break }
            try {
                $raw = Read-AgentFixtureRequest $stream
                if ($null -eq $raw) { continue }
                $request = $raw
                $id = [string]$request.requestId
                $method = [string]$request.command

                if ($method -eq "tools.list") { Send-AgentFixtureResult $stream $id @($ToolNames | ForEach-Object { New-Descriptor $_ }); continue }

                if ($method -ne "tools.call") { throw "unexpected method $method" }
                $name = [string]$request.call.name
                $arguments = $request.call.arguments
                switch ($name) {
                    "harness/get_status" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success = $true
                            state = [ordered]@{ programState = "Playing"; playable = $true; paused = $true }
                        })
                    }
                    "rimworld/get_game_info" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success = $true; programState = "Playing"; playable = $true
                            paused = $true; ticksGame = 5000; mapCount = 1; currentMapId = "Map_0"
                        })
                    }
                    "harness/list_logs" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; count = 0; logs = @() })
                    }
                    "harness/list_operations" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; count = 0; operations = @() })
                    }
                    "rimworld/get_ui_state" { Send-AgentFixtureResult $stream $id (New-UiState) }
                    "rimworld/get_ui_layout" { Send-AgentFixtureResult $stream $id (New-UiLayout) }
                    "rimworld/click_ui_target" {
                        $targetId = [string]$arguments.targetId
                        $fresh = $targetId -like "ui-element:$captureId`:*"
                        Write-Event "click" $targetId $fresh
                        if (-not $fresh) {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $false; changed = $false; error = "stale target" })
                            continue
                        }
                        if ($targetId -like "*:alpha") { $checkedAlpha = -not $checkedAlpha }
                        elseif ($targetId -like "*:beta") { $checkedBeta = -not $checkedBeta }
                        else {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $false; changed = $false; error = "not clickable" })
                            continue
                        }
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; changed = $true; targetId = $targetId })
                    }
                    "rimworld/scroll_ui_target" {
                        $targetId = [string]$arguments.targetId
                        $fresh = $targetId -like "ui-element:$captureId`:*"
                        Write-Event "scroll" $targetId $fresh
                        if (-not $fresh -or $targetId -notlike "*:jobs") {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $false; changed = $false; error = "stale/non-scroll target" })
                            continue
                        }
                        $before = $scrollY
                        if ($null -ne $arguments.targetY) { $scrollY = [Math]::Max(0, [Math]::Min(100, [double]$arguments.targetY)) }
                        elseif ($null -ne $arguments.deltaY) { $scrollY = [Math]::Max(0, [Math]::Min(100, $scrollY + [double]$arguments.deltaY)) }
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; changed = $scrollY -ne $before; targetId = $targetId })
                    }
                    "rimworld/press_accept" {
                        $windowOpen = $false
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; changed = $true })
                    }
                    "rimworld/press_cancel" {
                        $windowOpen = $false
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; changed = $true })
                    }
                    "rimworld/close_window" {
                        if ([string]$arguments.windowType -ne "RimWorld.Dialog_Test") {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $false; changed = $false; error = "unexpected windowType" })
                            continue
                        }
                        $changed = $windowOpen
                        $windowOpen = $false
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; changed = $changed; closed = $changed })
                    }
                    default { throw "unexpected tool $name" }
                }
            }
            finally { $stream.Dispose() }
        }
    }
}

function Invoke-UiPlanCase {
    param(
        [string]$Name,
        [string]$Mode,
        [string]$Xml,
        [int]$ExpectedExitCode,
        [string]$ExpectedCaseStatus,
        [string]$ExpectedErrorKind = "",
        [scriptblock]$Verify = $null
    )

    $caseDir = Join-Path $script:testRoot ($Name -replace '[^A-Za-z0-9_.-]', '-')
    New-Item -ItemType Directory -Path $caseDir -Force | Out-Null
    $planPath = Join-Path $caseDir "plan.xml"
    [IO.File]::WriteAllText($planPath, $Xml, (New-Object Text.UTF8Encoding($false)))
    $prefix = Join-Path $caseDir "server"
    $job = Start-FakeUiAgentServer -Prefix $prefix -Mode $Mode

    try {
        $readyPath = $prefix + ".ready"
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        while (-not (Test-Path -LiteralPath $readyPath) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 25
        }
        if (-not (Test-Path -LiteralPath $readyPath)) { throw "fake UI Agent server did not become ready" }

        $output = & $ControllerExe "--run-dir" $caseDir "test-plan" "--file" $planPath 2>&1 | Out-String
        $exitCode = $LASTEXITCODE
        $resultPath = Join-Path $caseDir "TestPlanResult.json"
        if (-not (Test-Path -LiteralPath $resultPath -PathType Leaf)) {
            Fail $Name "No TestPlanResult.json. exit=$exitCode output=$($output.Trim())"
            return
        }
        $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
        $case = @($result.cases)[0]
        $ok = $exitCode -eq $ExpectedExitCode -and
            [string]$case.status -eq $ExpectedCaseStatus
        if ($ok -and -not [string]::IsNullOrWhiteSpace($ExpectedErrorKind)) {
            $errors = @(Get-AllSteps $case | Where-Object { $_.errorKind })
            $ok = @($errors | Where-Object { [string]$_.errorKind -eq $ExpectedErrorKind }).Count -eq 1
        }
        if (-not $ok) {
            Fail $Name "exit=$exitCode expected=$ExpectedExitCode status=$($case.status) expectedStatus=$ExpectedCaseStatus expectedError=$ExpectedErrorKind output=$($output.Trim()) result=$($case | ConvertTo-Json -Compress -Depth 20)"
            return
        }

        if ($null -ne $Verify) {
            & $Verify $result $caseDir $prefix
        }
        Pass $Name
    }
    catch {
        Fail $Name $_.Exception.ToString()
    }
    finally {
        try { [IO.File]::WriteAllText(($prefix + ".stop"), "stop") } catch { }
        Wait-Job $job -Timeout 5 | Out-Null
        Stop-Job $job -ErrorAction SilentlyContinue
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }
}

$positiveXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.FakeUi.Positive">
    <Arrange>
      <CaptureUiLayout surfaceId="window:101:RimWorld.Dialog_Test" result="layout" />
      <FindWindow windowType="Dialog_Test" windowLayer="dialog" windowTitle="Test Window" result="window" />
      <FindUiControl surfaceKind="window" controlKind="CHECKBOX" ordinal="2" result="second" />
      <FindUiControl surfaceId="window:101:RimWorld.Dialog_Test" windowType="Dialog_Test" windowLayer="DIALOG" windowTitle="Test Window" surfaceKind="window" controlKind="CHECKBOX" source="Widgets.Checkbox" role="checkbox" label="Alpha" stableText="Alpha" valueText="Off" actionable="true" enabled="true" isChecked="false" result="alpha" />
      <FindUiControl surfaceId="window:101:RimWorld.Dialog_Test" role="button" stableText="Derived Action" actionable="true" enabled="true" result="derived" />
      <SnapshotUiControl surfaceId="window:101:RimWorld.Dialog_Test" role="CHECKBOX" stableText="Alpha" result="before" />
    </Arrange>
    <Act>
      <ClickUiControl surfaceId="window:101:RimWorld.Dialog_Test" role="checkbox" stableText="Alpha" result="toggle" />
      <SnapshotUiControl surfaceId="window:101:RimWorld.Dialog_Test" role="checkbox" stableText="Alpha" result="after" />
      <ScrollUiControl surfaceId="window:101:RimWorld.Dialog_Test" role="scroll" label="Job list" targetY="100" result="scroll" />
      <WaitUntil timeoutSeconds="2" pollMilliseconds="50" result="scrollWait">
        <UiControlState surfaceId="window:101:RimWorld.Dialog_Test" role="scroll" label="Job list" atBottom="true" />
      </WaitUntil>
      <SnapshotUiControl surfaceId="window:101:RimWorld.Dialog_Test" role="scroll" label="Job list" atBottom="true" result="scrolled" />
      <CloseWindow windowType="Dialog_Test" windowTitle="Test Window" result="close" />
      <WaitUntil timeoutSeconds="2" pollMilliseconds="50" result="closedWait">
        <WindowState windowType="Dialog_Test" windowTitle="Test Window" exists="false" />
      </WaitUntil>
    </Act>
    <Assert>
      <AssertTrue value="$window.found" />
      <AssertEquals actual="$second.label" expected="Beta" />
      <AssertTrue value="$alpha.found" />
      <AssertEquals actual="$derived.stableText" expected="Derived Action" />
      <AssertFalse value="$before.isChecked" />
      <AssertTrue value="$toggle.executed" />
      <AssertTrue value="$toggle.changed" />
      <AssertTrue value="$toggle.freshResolved" />
      <AssertTrue value="$after.isChecked" />
      <AssertTrue value="$scroll.executed" />
      <AssertTrue value="$scroll.changed" />
      <AssertTrue value="$scroll.freshResolved" />
      <AssertTrue value="$scrollWait.satisfied" />
      <AssertTrue value="$scrolled.scroll.atBottom" />
      <AssertTrue value="$close.executed" />
      <AssertTrue value="$closedWait.satisfied" />
    </Assert>
  </TestCase>
</TestPlan>
'@

$ambiguousControlXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.FakeUi.AmbiguousControl">
    <Arrange>
      <FindUiControl surfaceId="window:101:RimWorld.Dialog_Test" controlKind="checkbox" result="control" />
    </Arrange>
    <Act />
    <Assert />
  </TestCase>
</TestPlan>
'@

$ambiguousWindowXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.FakeUi.AmbiguousWindow">
    <Arrange>
      <FindWindow windowType="Dialog_Test" result="window" />
    </Arrange>
    <Act />
    <Assert />
  </TestCase>
</TestPlan>
'@

$invalidSelectorXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.Invalid.MissingSelector">
    <Arrange><FindUiControl result="control" /></Arrange>
    <Act />
    <Assert />
  </TestCase>
</TestPlan>
'@

$invalidOrdinalXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.Invalid.Ordinal">
    <Arrange><FindWindow windowType="Dialog_Test" ordinal="0" result="window" /></Arrange>
    <Act />
    <Assert />
  </TestCase>
</TestPlan>
'@

$testRoot = Join-Path $env:TEMP ("rath-m3b3-ui-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
try {
    foreach ($invalid in @(
        @("validator rejects a selector-free UI operation", $invalidSelectorXml, "stable control identity selector"),
        @("validator rejects ordinal zero", $invalidOrdinalXml, "must be 1-based"))) {
        $path = Join-Path $testRoot (([Guid]::NewGuid().ToString("N")) + ".xml")
        [IO.File]::WriteAllText($path, [string]$invalid[1], (New-Object Text.UTF8Encoding($false)))
        $validation = & $ControllerExe "test-plan-validate" "--file" $path 2>&1 | Out-String
        Check ($LASTEXITCODE -eq 2 -and $validation -match [regex]::Escape([string]$invalid[2])) ([string]$invalid[0]) $validation.Trim()
    }

    Invoke-UiPlanCase `
        -Name "strict selectors + ordinal + fresh click/scroll + predicates" `
        -Mode "normal" `
        -Xml $positiveXml `
        -ExpectedExitCode 0 `
        -ExpectedCaseStatus "PASS" `
        -Verify {
            param($Result, $RunDirectory, $Prefix)
            $case = @($Result.cases)[0]
            $before = (Get-StepByVariable $case "before").resultSummary
            $derived = (Get-StepByVariable $case "derived").resultSummary
            $toggle = (Get-StepByVariable $case "toggle").resultSummary
            $after = (Get-StepByVariable $case "after").resultSummary
            $scroll = (Get-StepByVariable $case "scroll").resultSummary
            $scrolled = (Get-StepByVariable $case "scrolled").resultSummary
            $close = (Get-StepByVariable $case "close").resultSummary

            Check ($Result.overallStatus -eq "PASS" -and $Result.runtimeHealth.status -eq "HEALTHY") "fake UI plan remains runtime-healthy" ($Result | ConvertTo-Json -Compress -Depth 10)
            Check ($derived.stableText -eq "Derived Action" -and
                   $derived.stableTextDerived -eq $true) "geometry-associated passive label produces stable text for an unlabeled action" ($derived | ConvertTo-Json -Compress -Depth 10)
            Check ([int]$toggle.beforeCaptureId -gt [int]$before.captureId -and
                   [string]$toggle.beforeTargetId -ne [string]$before.targetId -and
                   [int]$toggle.afterCaptureId -gt [int]$toggle.beforeCaptureId -and
                   [string]$toggle.afterTargetId -ne [string]$toggle.beforeTargetId -and
                   [int]$after.captureId -gt [int]$toggle.afterCaptureId -and
                   [string]$after.targetId -ne [string]$toggle.afterTargetId) "click resolves on a new capture and is independently re-observed" ($toggle | ConvertTo-Json -Compress -Depth 10)
            Check ($toggle.beforeIsChecked -eq $false -and
                   $toggle.afterIsChecked -eq $true -and
                   $before.isChecked -eq $false -and
                   $after.isChecked -eq $true) "click evidence preserves before/after checkbox state" ($toggle | ConvertTo-Json -Compress -Depth 10)
            Check ([int]$scroll.beforeCaptureId -gt [int]$after.captureId -and
                   [string]$scroll.beforeTargetId -ne [string]$after.targetId -and
                   [int]$scroll.afterCaptureId -gt [int]$scroll.beforeCaptureId -and
                   [int]$scrolled.captureId -gt [int]$scroll.afterCaptureId -and
                   $scrolled.scroll.atBottom -eq $true) "scroll resolves freshly and exposes independently observed scroll state" ($scroll | ConvertTo-Json -Compress -Depth 12)
            Check ($close.executed -eq $true -and $close.freshResolved -eq $true -and $close.afterWindow -eq $null) "close uses a freshly unique window and observes absence" ($close | ConvertTo-Json -Compress -Depth 10)

            $events = @()
            $eventsPath = $Prefix + ".events.jsonl"
            if (Test-Path -LiteralPath $eventsPath -PathType Leaf) {
                $events = @(Get-Content -LiteralPath $eventsPath | ForEach-Object { $_ | ConvertFrom-Json })
            }
            Check ($events.Count -eq 2 -and @($events | Where-Object { $_.fresh -ne $true }).Count -eq 0) "fake bridge accepted only current-capture click/scroll target ids" (($events | ConvertTo-Json -Compress -Depth 5))

            $inventoryOut = Join-Path $RunDirectory "UiCapabilityInventory.json"
            & $inventoryScript `
                -RunDirectory $RunDirectory `
                -OutputPath $inventoryOut `
                -ControllerExe $ControllerExe `
                -TestedTool @("rimworld/get_ui_state", "rimworld/get_ui_layout", "rimworld/click_ui_target", "rimworld/scroll_ui_target", "rimworld/close_window")
            $inventory = Get-Content -LiteralPath $inventoryOut -Raw | ConvertFrom-Json
            $layoutEntry = @($inventory.inventory | Where-Object toolName -eq "rimworld/get_ui_layout")[0]
            $focusEntry = @($inventory.inventory | Where-Object toolName -eq "rimautotest/focus_ui")[0]
            Check ($layoutEntry.available -eq $true -and
                   $layoutEntry.tested -eq $true -and
                   @($layoutEntry.inputSchemaSummary.properties | Where-Object name -eq "surfaceId").Count -eq 1 -and
                   $focusEntry.available -eq $false -and $focusEntry.tested -eq $false) "live capability inventory records schema, tested status, and optional gaps" ($inventory | ConvertTo-Json -Compress -Depth 10)
        }

    Invoke-UiPlanCase `
        -Name "ambiguous control fails closed" `
        -Mode "normal" `
        -Xml $ambiguousControlXml `
        -ExpectedExitCode 2 `
        -ExpectedCaseStatus "ERROR" `
        -ExpectedErrorKind "AmbiguousUiControl"

    Invoke-UiPlanCase `
        -Name "ambiguous window fails closed" `
        -Mode "ambiguous-window" `
        -Xml $ambiguousWindowXml `
        -ExpectedExitCode 2 `
        -ExpectedCaseStatus "ERROR" `
        -ExpectedErrorKind "AmbiguousUiWindow"
}
finally {
    $resolvedRoot = [IO.Path]::GetFullPath($testRoot)
    $resolvedTemp = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
    if ($resolvedRoot.StartsWith($resolvedTemp, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolvedRoot).StartsWith("rath-m3b3-ui-", [StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $resolvedRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "M3-B3 UI semantic smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B3 UI semantic smoke: PASS"
exit 0
