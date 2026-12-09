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

function Start-FakeTextAgentServer {
    param(
        [string]$Prefix,
        [ValidateSet("normal", "mismatch-after")]
        [string]$Mode = "normal"
    )

    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    Start-Job -ArgumentList $Prefix, $Mode -ScriptBlock {
        param($Prefix, $Mode)

        . $using:fixtureHelper
        Initialize-AgentFixture $Prefix

        $surfaceId = "window:301:RimWorld.Dialog_TextSmoke"
        $styleSource = "gui.text_field.style"
        $limitedSource = "gui.text_field.limited_style"
        $styleValue = "seed"
        $limitedValue = "limit"
        $layoutCapture = 0
        $semanticFrame = 500
        $eventsPath = $Prefix + ".events.jsonl"
        $stopPath = $Prefix + ".stop"

        function Rect([double]$X, [double]$Y, [double]$Width, [double]$Height) {
            return [ordered]@{ x = $X; y = $Y; width = $Width; height = $Height }
        }

        function Write-Event([string]$Tool, $Arguments, [string]$Before, [string]$After, [bool]$AcceptedExactly) {
            $event = [ordered]@{
                tool = $Tool
                source = [string]$Arguments.source
                surfaceTargetId = [string]$Arguments.surfaceTargetId
                expectedValue = if ($null -eq $Arguments.expectedValue) { $null } else { [string]$Arguments.expectedValue }
                text = if ($null -eq $Arguments.text) { $null } else { [string]$Arguments.text }
                mode = if ($null -eq $Arguments.mode) { $null } else { [string]$Arguments.mode }
                screenX = [double]$Arguments.screenX
                screenY = [double]$Arguments.screenY
                screenWidth = [double]$Arguments.screenWidth
                screenHeight = [double]$Arguments.screenHeight
                beforeValue = $Before
                afterValue = $After
                acceptedExactly = $AcceptedExactly
            } | ConvertTo-Json -Compress
            [IO.File]::AppendAllText(
                $eventsPath,
                $event + [Environment]::NewLine,
                (New-Object Text.UTF8Encoding($false)))
        }

        function New-UiState {
            return [ordered]@{
                success = $true
                programState = "Playing"
                focusedWindowType = "RimWorld.Dialog_TextSmoke"
                topWindowType = "RimWorld.Dialog_TextSmoke"
                windowCount = 1
                windows = @([ordered]@{
                    index = 0
                    id = 301
                    type = "RimWorld.Dialog_TextSmoke"
                    title = "Text Smoke"
                    layer = "Dialog"
                    isOpen = $true
                    getsInput = $true
                    closeOnAccept = $false
                    closeOnCancel = $true
                    forcePause = $false
                    preventCameraMotion = $true
                    absorbInputAroundWindow = $true
                    rect = Rect 100 100 500 360
                })
            }
        }

        function New-UiLayout {
            $script:layoutCapture++
            $stockStyle = [ordered]@{
                targetId = "ui-element:$layoutCapture`:1:styled"
                kind = "text_field"
                source = $styleSource
                label = $null
                valueText = $styleValue
                actionable = $false
                clipCapable = $true
                disabled = $false
                depth = 1
                parentTargetId = $null
                rect = Rect 20 50 260 30
                screenRect = Rect 120 150 260 30
                scroll = $null
            }
            return [ordered]@{
                success = $true
                captureId = $layoutCapture
                capturedFrame = 1000 + $layoutCapture
                capturedAtUtc = [DateTime]::UtcNow.ToString("o")
                surfaceCount = 1
                surfaces = @([ordered]@{
                    captureTargetId = "ui-surface:$layoutCapture`:1"
                    surfaceTargetId = $surfaceId
                    surfaceKind = "window"
                    type = "RimWorld.Dialog_TextSmoke"
                    title = "Text Smoke"
                    label = $null
                    semanticKind = "dialog"
                    rect = Rect 100 100 500 360
                    screenRect = Rect 100 100 500 360
                    elementCount = 1
                    actionableElementCount = 0
                    elements = @($stockStyle)
                })
            }
        }

        function SemanticField([string]$Source, [string]$Value, [double]$Y, [int]$Index) {
            return [ordered]@{
                targetId = "semantic-text:$Index"
                kind = "text_field"
                source = $Source
                role = "textbox"
                valueText = $Value
                actionable = $false
                clipCapable = $false
                screenRect = Rect 120 $Y 260 30
            }
        }

        function New-SemanticState {
            $script:semanticFrame++
            return [ordered]@{
                success = $true
                capturedFrame = $semanticFrame
                requestedSurfaceTargetId = $surfaceId
                surfaceCount = 1
                textFieldCount = 4
                readOnly = $true
                surfaces = @([ordered]@{
                    surfaceTargetId = $surfaceId
                    textFieldCount = 4
                    fields = @(
                        (SemanticField $styleSource $styleValue 150 0),
                        (SemanticField $styleSource $styleValue 150 1),
                        (SemanticField $limitedSource $limitedValue 200 2),
                        (SemanticField $limitedSource $limitedValue 200 3)
                    )
                })
            }
        }

        function Current-Value([string]$Source) {
            if ($Source -eq $styleSource) { return $styleValue }
            if ($Source -eq $limitedSource) { return $limitedValue }
            return $null
        }

        function Valid-Geometry([string]$Source, $Arguments) {
            $expectedY = if ($Source -eq $styleSource) { 150.0 } else { 200.0 }
            return [string]$Arguments.surfaceTargetId -eq $surfaceId -and
                   ($Source -eq $styleSource -or $Source -eq $limitedSource) -and
                   [Math]::Abs([double]$Arguments.screenX - 120.0) -lt 0.001 -and
                   [Math]::Abs([double]$Arguments.screenY - $expectedY) -lt 0.001 -and
                   [Math]::Abs([double]$Arguments.screenWidth - 260.0) -lt 0.001 -and
                   [Math]::Abs([double]$Arguments.screenHeight - 30.0) -lt 0.001
        }

        $toolNames = @(
            "harness/get_status",
            "harness/list_logs",
            "harness/list_operations",
            "rimworld/get_game_info",
            "rimworld/get_ui_state",
            "rimworld/get_ui_layout",
            "rimautotest/read_ui_semantic_state",
            "rimautotest/focus_ui",
            "rimautotest/type_text"
        )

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
                "rimautotest/read_ui_semantic_state" {
                    $properties.surfaceTargetId = @{ type = "string" }
                    $properties.timeoutMs = @{ type = "integer" }
                }
                "rimautotest/focus_ui" {
                    $properties.surfaceTargetId = @{ type = "string" }
                    $properties.source = @{ type = "string" }
                    $properties.screenX = @{ type = "number" }
                    $properties.screenY = @{ type = "number" }
                    $properties.screenWidth = @{ type = "number" }
                    $properties.screenHeight = @{ type = "number" }
                    $properties.expectedValue = @{ type = "string" }
                    $properties.timeoutMs = @{ type = "integer" }
                    $required = @("surfaceTargetId", "source", "screenX", "screenY", "screenWidth", "screenHeight")
                }
                "rimautotest/type_text" {
                    $properties.surfaceTargetId = @{ type = "string" }
                    $properties.source = @{ type = "string" }
                    $properties.screenX = @{ type = "number" }
                    $properties.screenY = @{ type = "number" }
                    $properties.screenWidth = @{ type = "number" }
                    $properties.screenHeight = @{ type = "number" }
                    $properties.expectedValue = @{ type = "string" }
                    $properties.text = @{ type = "string" }
                    $properties.mode = @{ type = "string" }
                    $properties.pressEnter = @{ type = "boolean" }
                    $properties.timeoutMs = @{ type = "integer" }
                    $required = @("surfaceTargetId", "source", "screenX", "screenY", "screenWidth", "screenHeight", "text")
                }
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
                description = "Fake descriptor for M3-B3 styled IMGUI text smoke"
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
                            paused = $true; ticksGame = 7000; mapCount = 1; currentMapId = "Map_0"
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
                    "rimautotest/read_ui_semantic_state" { Send-AgentFixtureResult $stream $id (New-SemanticState) }
                    "rimautotest/focus_ui" {
                        $source = [string]$arguments.source
                        $current = Current-Value $source
                        $valid = Valid-Geometry $source $arguments
                        if ($null -ne $arguments.expectedValue) {
                            $valid = $valid -and [string]$arguments.expectedValue -ceq $current
                        }
                        if (-not $valid) {
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                success = $false
                                error = [ordered]@{ code = "StaleUiTarget"; message = "fake structural/value guard rejected focus" }
                            })
                            continue
                        }
                        Write-Event "focus_ui" $arguments $current $current $true
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success = $true; command = "focus_ui"; focused = $true
                            beforeValue = $current; afterValue = $current; changed = $false
                            verified = $true; acceptedExactly = $true
                        })
                    }
                    "rimautotest/type_text" {
                        $source = [string]$arguments.source
                        $current = Current-Value $source
                        $valid = Valid-Geometry $source $arguments
                        if ($null -ne $arguments.expectedValue) {
                            $valid = $valid -and [string]$arguments.expectedValue -ceq $current
                        }
                        if (-not $valid) {
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                success = $false
                                error = [ordered]@{ code = "StaleUiTarget"; message = "fake structural/value guard rejected typing" }
                            })
                            continue
                        }

                        $text = [string]$arguments.text
                        $modeValue = if ($null -eq $arguments.mode) { "replace" } else { [string]$arguments.mode }
                        $expected = if ($modeValue -eq "append") { $current + $text } else { $text }
                        $acceptedExactly = $true
                        $bridgeAfter = $expected
                        $freshAfter = $expected
                        if ($text -eq "REJECT") {
                            $acceptedExactly = $false
                            $bridgeAfter = "normalized"
                            $freshAfter = "normalized"
                        }
                        elseif ($Mode -eq "mismatch-after" -and $text -eq "MISMATCH") {
                            $acceptedExactly = $false
                            $bridgeAfter = "bridge-after"
                            $freshAfter = "fresh-after"
                        }

                        if ($source -eq $styleSource) { $styleValue = $freshAfter }
                        else { $limitedValue = $freshAfter }
                        Write-Event "type_text" $arguments $current $bridgeAfter $acceptedExactly
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success = $true; command = "type_text"; focused = $true
                            beforeValue = $current; afterValue = $bridgeAfter
                            changed = $current -cne $bridgeAfter
                            mode = $modeValue
                            pressEnter = if ($null -eq $arguments.pressEnter) { $false } else { [bool]$arguments.pressEnter }
                            verified = $true
                            acceptedExactly = $acceptedExactly
                        })
                    }
                    default { throw "unexpected tool $name" }
                }
            }
            finally { $stream.Dispose() }
        }
    }
}

function Invoke-TextPlanCase {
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
    $job = Start-FakeTextAgentServer -Prefix $prefix -Mode $Mode

    try {
        $readyPath = $prefix + ".ready"
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        while (-not (Test-Path -LiteralPath $readyPath) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 25
        }
        if (-not (Test-Path -LiteralPath $readyPath)) { throw "fake text Agent server did not become ready" }

        $output = & $ControllerExe "--run-dir" $caseDir "test-plan" "--file" $planPath 2>&1 | Out-String
        $exitCode = $LASTEXITCODE
        $resultPath = Join-Path $caseDir "TestPlanResult.json"
        if (-not (Test-Path -LiteralPath $resultPath -PathType Leaf)) {
            Fail $Name "No TestPlanResult.json. exit=$exitCode output=$($output.Trim())"
            return
        }
        $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
        $case = @($result.cases)[0]
        $ok = $exitCode -eq $ExpectedExitCode -and [string]$case.status -eq $ExpectedCaseStatus
        if ($ok -and -not [string]::IsNullOrWhiteSpace($ExpectedErrorKind)) {
            $errors = @(Get-AllSteps $case | Where-Object { $_.errorKind })
            $ok = @($errors | Where-Object { [string]$_.errorKind -eq $ExpectedErrorKind }).Count -eq 1
        }
        if (-not $ok) {
            Fail $Name "exit=$exitCode expected=$ExpectedExitCode status=$($case.status) expectedStatus=$ExpectedCaseStatus expectedError=$ExpectedErrorKind output=$($output.Trim()) result=$($case | ConvertTo-Json -Compress -Depth 30)"
            return
        }

        if ($null -ne $Verify) { & $Verify $result $caseDir $prefix }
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
  <TestCase id="Harness.M3B3.FakeUiText.Positive">
    <Arrange>
      <CaptureUiLayout surfaceId="window:301:RimWorld.Dialog_TextSmoke" result="layout" />
      <FindUiControl surfaceId="window:301:RimWorld.Dialog_TextSmoke" controlKind="text_field" source="gui.text_field.style" role="textbox" result="styled" />
      <FindUiControl surfaceId="window:301:RimWorld.Dialog_TextSmoke" controlKind="text_field" source="gui.text_field.limited_style" role="textbox" result="limited" />
    </Arrange>
    <Act>
      <FocusUiControl surfaceId="window:301:RimWorld.Dialog_TextSmoke" controlKind="text_field" source="gui.text_field.style" result="focus" />
      <TypeText surfaceId="window:301:RimWorld.Dialog_TextSmoke" controlKind="text_field" source="gui.text_field.style" text="accepted" mode="replace" pressEnter="false" requireExact="true" result="exact" />
      <TypeText surfaceId="window:301:RimWorld.Dialog_TextSmoke" controlKind="text_field" source="gui.text_field.style" text="REJECT" mode="replace" requireExact="false" result="rejected" />
      <ClearText surfaceId="window:301:RimWorld.Dialog_TextSmoke" controlKind="text_field" source="gui.text_field.style" result="cleared" />
      <SnapshotUiControl surfaceId="window:301:RimWorld.Dialog_TextSmoke" controlKind="text_field" source="gui.text_field.style" result="afterClear" />
    </Act>
    <Assert>
      <AssertTrue value="$styled.found" />
      <AssertTrue value="$limited.found" />
      <AssertTrue value="$focus.executed" />
      <AssertTrue value="$focus.focusVerifiedByRealControl" />
      <AssertTrue value="$exact.acceptedExactly" />
      <AssertFalse value="$rejected.acceptedExactly" />
      <AssertFalse value="$rejected.requireExact" />
      <AssertTrue value="$cleared.acceptedExactly" />
    </Assert>
  </TestCase>
</TestPlan>
'@

$zeroXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.FakeUiText.Zero">
    <Arrange><FindUiControl surfaceId="window:301:RimWorld.Dialog_TextSmoke" source="gui.text_field.missing" result="missing" /></Arrange>
    <Act /><Assert />
  </TestCase>
</TestPlan>
'@

$ambiguousXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.FakeUiText.Ambiguous">
    <Arrange><FindUiControl surfaceId="window:301:RimWorld.Dialog_TextSmoke" role="textbox" result="ambiguous" /></Arrange>
    <Act /><Assert />
  </TestCase>
</TestPlan>
'@

$structuralRuntimeXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.FakeUiText.StructuralRuntime">
    <Arrange />
    <Act><TypeText surfaceId="window:301:RimWorld.Dialog_TextSmoke" valueText="seed" text="x" result="typed" /></Act>
    <Assert />
  </TestCase>
</TestPlan>
'@

$rejectExactXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.FakeUiText.RejectExact">
    <Arrange />
    <Act><TypeText surfaceId="window:301:RimWorld.Dialog_TextSmoke" source="gui.text_field.style" text="REJECT" requireExact="true" result="typed" /></Act>
    <Assert />
  </TestCase>
</TestPlan>
'@

$mismatchAfterXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.FakeUiText.MismatchAfter">
    <Arrange />
    <Act><TypeText surfaceId="window:301:RimWorld.Dialog_TextSmoke" source="gui.text_field.style" text="MISMATCH" requireExact="false" result="typed" /></Act>
    <Assert />
  </TestCase>
</TestPlan>
'@

$mutableOnlyXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.Invalid.MutableOnlyTextSelector">
    <Arrange />
    <Act><TypeText valueText="seed" text="x" result="typed" /></Act>
    <Assert />
  </TestCase>
</TestPlan>
'@

$testRoot = Join-Path $env:TEMP ("rath-m3b3-ui-text-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
try {
    $invalidPath = Join-Path $testRoot "mutable-only.xml"
    [IO.File]::WriteAllText($invalidPath, $mutableOnlyXml, (New-Object Text.UTF8Encoding($false)))
    $validation = & $ControllerExe "test-plan-validate" "--file" $invalidPath 2>&1 | Out-String
    Check ($LASTEXITCODE -eq 2 -and $validation -match "structural identity independent of mutable") "validator rejects mutable-text-only input selector" $validation.Trim()

    Invoke-TextPlanCase `
        -Name "styled schema + merge dedupe + exact and rejected input" `
        -Mode "normal" `
        -Xml $positiveXml `
        -ExpectedExitCode 0 `
        -ExpectedCaseStatus "PASS" `
        -Verify {
            param($Result, $RunDirectory, $Prefix)
            $case = @($Result.cases)[0]
            $styled = (Get-StepByVariable $case "styled").resultSummary
            $limited = (Get-StepByVariable $case "limited").resultSummary
            $focus = (Get-StepByVariable $case "focus").resultSummary
            $exact = (Get-StepByVariable $case "exact").resultSummary
            $rejected = (Get-StepByVariable $case "rejected").resultSummary
            $cleared = (Get-StepByVariable $case "cleared").resultSummary
            $afterClear = (Get-StepByVariable $case "afterClear").resultSummary

            Check ($Result.overallStatus -eq "PASS" -and $Result.runtimeHealth.status -eq "HEALTHY") "fake styled-text plan remains runtime-healthy" ($Result | ConvertTo-Json -Compress -Depth 12)
            Check ($styled.source -eq "gui.text_field.style" -and
                   $limited.source -eq "gui.text_field.limited_style" -and
                   $styled.found -eq $true -and $limited.found -eq $true) "styled and limited-style observations each merge to one selectable control" (($styled, $limited) | ConvertTo-Json -Compress -Depth 10)
            Check ([string]$styled.targetId -like "ui-element:*" -and
                   [string]$limited.targetId -like "semantic-text:*") "stock/companion overlap dedupes while companion-only style is retained" (($styled, $limited) | ConvertTo-Json -Compress -Depth 10)
            Check ($focus.focusVerifiedByRealControl -eq $true -and
                   $focus.freshResolved -eq $true -and
                   [int]$focus.afterCaptureId -gt [int]$focus.beforeCaptureId -and
                   [string]$focus.afterTargetId -ne [string]$focus.beforeTargetId) "focus carries independent confirmation and fresh after identity" ($focus | ConvertTo-Json -Compress -Depth 12)
            Check ($exact.acceptedExactly -eq $true -and
                   $exact.requireExact -eq $true -and
                   $exact.expectedText -eq "accepted" -and
                   $exact.observedText -eq "accepted") "exact text acceptance is preserved as explicit evidence" ($exact | ConvertTo-Json -Compress -Depth 12)
            Check ($rejected.acceptedExactly -eq $false -and
                   $rejected.requireExact -eq $false -and
                   $rejected.expectedText -eq "REJECT" -and
                   $rejected.observedText -eq "normalized" -and
                   $rejected.afterControl.valueText -eq "normalized") "requireExact=false reports real product rejection without faking exact acceptance" ($rejected | ConvertTo-Json -Compress -Depth 12)
            Check ($cleared.command -eq "clear_text" -and
                   $cleared.acceptedExactly -eq $true -and
                   $cleared.observedText -eq "" -and
                   $afterClear.valueText -eq "") "clear uses the real type path and is freshly re-observed" (($cleared, $afterClear) | ConvertTo-Json -Compress -Depth 12)

            $eventsPath = $Prefix + ".events.jsonl"
            $events = @(Get-Content -LiteralPath $eventsPath | ForEach-Object { $_ | ConvertFrom-Json })
            Check ($events.Count -eq 4 -and
                   @($events | Where-Object {
                       $_.surfaceTargetId -ne "window:301:RimWorld.Dialog_TextSmoke" -or
                       $_.source -ne "gui.text_field.style" -or
                       [double]$_.screenX -ne 120 -or [double]$_.screenY -ne 150 -or
                       [double]$_.screenWidth -ne 260 -or [double]$_.screenHeight -ne 30
                   }).Count -eq 0) "adapter sends exact styled source and fresh geometry to every input tool" ($events | ConvertTo-Json -Compress -Depth 8)
            Check ($events[0].expectedValue -eq "seed" -and
                   $events[1].expectedValue -eq "seed" -and
                   $events[2].expectedValue -eq "accepted" -and
                   $events[3].expectedValue -eq "normalized") "each action passes the immediately observed value freshness guard" ($events | ConvertTo-Json -Compress -Depth 8)

            $toolsRaw = & $ControllerExe "tools" "--run-dir" $RunDirectory "--detail" "--full" 2>&1 | Out-String
            $toolsJson = $toolsRaw | ConvertFrom-Json
            $descriptors = @($toolsJson.descriptors | ForEach-Object { $_ | ConvertFrom-Json })
            $focusDescriptor = @($descriptors | Where-Object name -eq "rimautotest/focus_ui")[0]
            $typeDescriptor = @($descriptors | Where-Object name -eq "rimautotest/type_text")[0]
            $semanticDescriptor = @($descriptors | Where-Object name -eq "rimautotest/read_ui_semantic_state")[0]
            $focusRequired = @($focusDescriptor.inputSchema.required)
            $typeRequired = @($typeDescriptor.inputSchema.required)
            $semanticRequired = @(if ($semanticDescriptor.inputSchema.PSObject.Properties.Name -contains "required") {
                $semanticDescriptor.inputSchema.required
            })
            Check ($focusRequired.Count -eq 6 -and
                   @($focusRequired | Where-Object { $_ -in @("surfaceTargetId", "source", "screenX", "screenY", "screenWidth", "screenHeight") }).Count -eq 6) "focus tool schema requires structural source and full geometry" ($focusDescriptor | ConvertTo-Json -Compress -Depth 12)
            Check ($typeRequired.Count -eq 7 -and $typeRequired -contains "text" -and
                   $typeDescriptor.inputSchema.properties.mode.type -eq "string" -and
                   $typeDescriptor.inputSchema.properties.pressEnter.type -eq "boolean") "type tool schema requires text and types optional input policy" ($typeDescriptor | ConvertTo-Json -Compress -Depth 12)
            Check ($semanticDescriptor.inputSchema.properties.surfaceTargetId.type -eq "string" -and
                   $semanticDescriptor.inputSchema.properties.timeoutMs.type -eq "integer" -and
                   $semanticRequired.Count -eq 0) "semantic observation schema keeps surface optional and timeout bounded" ($semanticDescriptor | ConvertTo-Json -Compress -Depth 12)
        }

    Invoke-TextPlanCase `
        -Name "zero text match fails closed" `
        -Mode "normal" `
        -Xml $zeroXml `
        -ExpectedExitCode 2 `
        -ExpectedCaseStatus "ERROR" `
        -ExpectedErrorKind "UiControlNotFound"

    Invoke-TextPlanCase `
        -Name "multiple text matches fail closed" `
        -Mode "normal" `
        -Xml $ambiguousXml `
        -ExpectedExitCode 2 `
        -ExpectedCaseStatus "ERROR" `
        -ExpectedErrorKind "AmbiguousUiControl"

    Invoke-TextPlanCase `
        -Name "mutable value cannot secretly disambiguate structural identity" `
        -Mode "normal" `
        -Xml $structuralRuntimeXml `
        -ExpectedExitCode 2 `
        -ExpectedCaseStatus "ERROR" `
        -ExpectedErrorKind "AmbiguousUiControl"

    Invoke-TextPlanCase `
        -Name "requireExact true rejects normalized product value" `
        -Mode "normal" `
        -Xml $rejectExactXml `
        -ExpectedExitCode 2 `
        -ExpectedCaseStatus "ERROR" `
        -ExpectedErrorKind "UiTextVerificationFailed"

    Invoke-TextPlanCase `
        -Name "fresh after disagreement fails even when exactness is optional" `
        -Mode "mismatch-after" `
        -Xml $mismatchAfterXml `
        -ExpectedExitCode 2 `
        -ExpectedCaseStatus "ERROR" `
        -ExpectedErrorKind "UiTextVerificationFailed"
}
finally {
    $resolvedRoot = [IO.Path]::GetFullPath($testRoot)
    $resolvedTemp = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
    if ($resolvedRoot.StartsWith($resolvedTemp, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolvedRoot).StartsWith("rath-m3b3-ui-text-", [StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $resolvedRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "M3-B3 UI text semantic smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B3 UI text semantic smoke: PASS"
exit 0
