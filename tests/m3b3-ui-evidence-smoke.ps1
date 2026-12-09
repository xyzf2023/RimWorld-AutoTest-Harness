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
            if ($null -ne $step -and
                $step.PSObject.Properties.Name -contains "resultVariable" -and
                [string]$step.resultVariable -eq $Variable) { return $step }
        }
    }
    return $null
}

function Start-FakeEvidenceAgentServer([string]$Prefix) {
    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    Start-Job -ArgumentList $Prefix -ScriptBlock {
        param($Prefix)

        . $using:fixtureHelper
        Initialize-AgentFixture $Prefix
        $captureId = 0
        $eventsPath = $Prefix + ".events.jsonl"

        function Rect([double]$X, [double]$Y, [double]$Width, [double]$Height) {
            return [ordered]@{ x = $X; y = $Y; width = $Width; height = $Height }
        }

        function New-UiState {
            return [ordered]@{
                success = $true
                programState = "Playing"
                focusedWindowType = "RimWorld.Dialog_TestEvidence"
                topWindowType = "RimWorld.Dialog_TestEvidence"
                windowCount = 1
                windows = @([ordered]@{
                    index = 0; id = 77; type = "RimWorld.Dialog_TestEvidence"
                    title = "Evidence Window"; layer = "Dialog"; isOpen = $true
                    getsInput = $true; closeOnAccept = $true; closeOnCancel = $true
                    rect = Rect 100 100 500 400
                })
            }
        }

        function New-UiLayout {
            $script:captureId++
            return [ordered]@{
                success = $true
                captureId = $captureId
                capturedFrame = 7000 + $captureId
                capturedAtUtc = [DateTime]::UtcNow.ToString("o")
                surfaces = @([ordered]@{
                    captureTargetId = "ui-capture:$captureId"
                    surfaceTargetId = "window:77:RimWorld.Dialog_TestEvidence"
                    surfaceKind = "Window"
                    type = "RimWorld.Dialog_TestEvidence"
                    title = "Evidence Window"
                    semanticKind = "Dialog"
                    rect = Rect 100 100 500 400
                    screenRect = Rect 100 100 500 400
                    elements = @(
                        [ordered]@{
                            targetId = "ui-element:$captureId`:checkbox"
                            kind = "checkbox"; source = "Widgets.Checkbox"
                            label = "Collect evidence"; actionable = $true
                            clipCapable = $true; disabled = $false; isChecked = $true
                            rect = Rect 20 30 240 30; screenRect = Rect 120 130 240 30
                        }
                    )
                })
            }
        }

        $tools = @(
            "harness/get_status", "harness/list_logs", "harness/list_operations",
            "rimworld/get_game_info", "rimworld/get_ui_state", "rimworld/get_ui_layout",
            "rimworld/take_screenshot"
        )
        $stopPath = $Prefix + ".stop"
        while (-not (Test-Path -LiteralPath $stopPath)) {

            $stream = Wait-AgentFixtureConnection
            if ($null -eq $stream) { break }
            try {
                $raw = Read-AgentFixtureRequest $stream
                if ($null -eq $raw) { continue }
                $request = $raw
                $id = [string]$request.requestId

                if ([string]$request.command -eq "tools.list") { Send-AgentFixtureResult $stream $id ([string[]]$tools); continue }
                $name = [string]$request.call.name
                $arguments = $request.call.arguments
                switch ($name) {
                    "harness/get_status" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; state = @{ programState = "Playing"; playable = $true; paused = $true } })
                    }
                    "rimworld/get_game_info" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; programState = "Playing"; playable = $true; paused = $true; ticksGame = 1000; mapCount = 1 })
                    }
                    "harness/list_operations" { Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; operations = @() }) }
                    "rimworld/get_ui_state" { Send-AgentFixtureResult $stream $id (New-UiState) }
                    "rimworld/get_ui_layout" { Send-AgentFixtureResult $stream $id (New-UiLayout) }
                    "harness/list_logs" {
                        $after = 0
                        if ($null -ne $arguments.afterSequence) { $after = [long]$arguments.afterSequence }
                        $all = @(
                            [ordered]@{ Sequence = 12; EntryId = "l12"; Level = "error"; Message = "relevant error"; Source = "fake" },
                            [ordered]@{ Sequence = 11; EntryId = "l11"; Level = "warning"; Message = "relevant warning"; Source = "fake" },
                            [ordered]@{ Sequence = 10; EntryId = "l10"; Level = "info"; Message = "baseline"; Source = "fake" }
                        )
                        $selected = @($all | Where-Object { [long]$_.Sequence -gt $after } | Select-Object -First ([int]$arguments.limit))
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; count = $selected.Count; logs = @($selected) })
                    }
                    "rimworld/take_screenshot" {
                        $targetId = [string]$arguments.clipTargetId
                        $fresh = $targetId -eq "ui-element:$captureId`:checkbox" -or
                            $targetId -eq "window:77:RimWorld.Dialog_TestEvidence"
                        $path = $Prefix + ".shots\" + [string]$arguments.fileName + ".png"
                        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
                        [IO.File]::WriteAllBytes($path, [byte[]](137,80,78,71,13,10,26,10,1,2,3,4))
                        $event = [ordered]@{ captureId = $captureId; targetId = $targetId; fresh = $fresh; sourcePath = $path }
                        [IO.File]::AppendAllText(
                            $eventsPath,
                            ($event | ConvertTo-Json -Compress) + [Environment]::NewLine,
                            (New-Object Text.UTF8Encoding($false)))
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success = $fresh; path = $path; requestedFileName = [string]$arguments.fileName
                            sizeBytes = 12; capturedAtUtc = [DateTime]::UtcNow.ToString("o")
                            clipped = $fresh; clipTargetId = $targetId; clipTargetKind = "ui_element"
                            clipPadding = [int]$arguments.clipPadding; suppressMessage = [bool]$arguments.suppressMessage
                        })
                    }
                    default { throw "unexpected tool $name" }
                }
            }
            finally { $stream.Dispose() }
        }
    }
}

function Invoke-EvidencePlan([string]$CaseDirectory, [string]$Xml) {
    New-Item -ItemType Directory -Path $CaseDirectory -Force | Out-Null
    $planPath = Join-Path $CaseDirectory "plan.xml"
    [IO.File]::WriteAllText($planPath, $Xml, (New-Object Text.UTF8Encoding($false)))
    $prefix = Join-Path $CaseDirectory "server"
    $job = Start-FakeEvidenceAgentServer $prefix
    try {
        $readyPath = $prefix + ".ready"
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        while (-not (Test-Path -LiteralPath $readyPath) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 25
        }

        $output = & $ControllerExe "--run-dir" $CaseDirectory "test-plan" "--file" $planPath 2>&1 | Out-String
        return [pscustomobject]@{
            ExitCode = $LASTEXITCODE
            Output = $output
            Result = Get-Content -LiteralPath (Join-Path $CaseDirectory "TestPlanResult.json") -Raw | ConvertFrom-Json
            Prefix = $prefix
        }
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
  <TestCase id="Harness.M3B3.UiEvidence.Positive">
    <Arrange>
      <CaptureLogCursor limit="1" result="cursor" />
      <CaptureUiEvidence name="before" target="control" surfaceId="window:77:RimWorld.Dialog_TestEvidence" windowType="Dialog_TestEvidence" windowLayer="dialog" surfaceKind="window" controlKind="checkbox" source="Widgets.Checkbox" role="checkbox" label="Collect evidence" actionable="true" enabled="true" isChecked="true" clipPadding="4" result="ui" />
    </Arrange>
    <Act />
    <Assert>
      <AssertTrue value="$ui.fileExists" />
      <AssertTrue value="$ui.freshCapture" />
      <AssertTrue value="$ui.freshResolved" />
      <AssertTrue value="$ui.auxiliary" />
      <AssertEquals actual="$cursor.sequence" expected="12" />
      <CaptureRelevantLogs name="after-cursor" afterSequence="$cursor.sequence" limit="50" result="afterCursorLogs" />
      <AssertEquals actual="$afterCursorLogs.newErrorCount" expected="0" />
      <CaptureRelevantLogs name="case" afterSequence="10" limit="50" result="logs" />
      <AssertEquals actual="$logs.newErrorCount" expected="1" />
    </Assert>
  </TestCase>
</TestPlan>
'@

$escapeXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.UiEvidence.Escape">
    <Arrange>
      <CaptureUiEvidence name="../escape" target="surface" surfaceId="window:77:RimWorld.Dialog_TestEvidence" result="bad" />
    </Arrange>
    <Act />
    <Assert />
  </TestCase>
</TestPlan>
'@

$mixedSelectorXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.UiEvidence.MixedSelector">
    <Arrange>
      <CaptureUiEvidence name="mixed" target="surface" surfaceId="window:77:RimWorld.Dialog_TestEvidence" role="checkbox" result="bad" />
    </Arrange>
    <Act />
    <Assert />
  </TestCase>
</TestPlan>
'@

$duplicateXml = @'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.UiEvidence.Duplicate">
    <Arrange>
      <CaptureUiEvidence name="same" target="surface" surfaceId="window:77:RimWorld.Dialog_TestEvidence" result="one" />
      <CaptureUiEvidence name="same" target="surface" surfaceId="window:77:RimWorld.Dialog_TestEvidence" result="two" />
    </Arrange>
    <Act />
    <Assert />
  </TestCase>
</TestPlan>
'@

$testRoot = Join-Path $env:TEMP ("rath-m3b3-evidence-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
try {
    $badPath = Join-Path $testRoot "escape.xml"
    [IO.File]::WriteAllText($badPath, $escapeXml, (New-Object Text.UTF8Encoding($false)))
    $validation = & $ControllerExe "test-plan-validate" "--file" $badPath 2>&1 | Out-String
    Check ($LASTEXITCODE -eq 2 -and $validation -match "safe evidence leaf name") "validator rejects evidence path traversal" $validation.Trim()

    $mixedPath = Join-Path $testRoot "mixed.xml"
    [IO.File]::WriteAllText($mixedPath, $mixedSelectorXml, (New-Object Text.UTF8Encoding($false)))
    $validation = & $ControllerExe "test-plan-validate" "--file" $mixedPath 2>&1 | Out-String
    Check ($LASTEXITCODE -eq 2 -and $validation -match "accepts only exact surfaceId") "validator rejects silently ignored selector fields" $validation.Trim()

    $positive = Invoke-EvidencePlan (Join-Path $testRoot "positive") $positiveXml
    $case = @($positive.Result.cases)[0]
    $ui = (Get-StepByVariable $case "ui").resultSummary
    $cursor = (Get-StepByVariable $case "cursor").resultSummary
    $afterCursorLogs = (Get-StepByVariable $case "afterCursorLogs").resultSummary
    $logs = (Get-StepByVariable $case "logs").resultSummary
    Check ($positive.ExitCode -eq 0 -and $case.status -eq "PASS") "fake evidence plan passes" $positive.Output.Trim()
    Check ($ui.targetKind -eq "control" -and [int]$ui.captureId -gt 0 -and
           $ui.freshCapture -eq $true -and $ui.freshResolved -eq $true -and
           $ui.fileExists -eq $true -and $ui.auxiliary -eq $true) "UI evidence reports a strict fresh target" ($ui | ConvertTo-Json -Compress -Depth 20)
    Check ((Test-Path -LiteralPath $ui.screenshotPath -PathType Leaf) -and
           (Test-Path -LiteralPath $ui.layoutPath -PathType Leaf) -and
           ([IO.Path]::GetFullPath([string]$ui.screenshotPath)).StartsWith([IO.Path]::GetFullPath((Join-Path (Join-Path $testRoot "positive") "UiEvidence")), [StringComparison]::OrdinalIgnoreCase)) "UI evidence stays under the run UiEvidence directory" ($ui | ConvertTo-Json -Compress -Depth 10)
    $layoutEvidence = Get-Content -LiteralPath $ui.layoutPath -Raw | ConvertFrom-Json
    Check ($layoutEvidence.captureId -eq $ui.captureId -and
           $layoutEvidence.layout.captureId -eq $ui.captureId -and
           $layoutEvidence.target.targetId -eq $ui.targetId) "layout JSON preserves exact capture/target association" ($layoutEvidence | ConvertTo-Json -Compress -Depth 20)
    $events = @(Get-Content -LiteralPath ($positive.Prefix + ".events.jsonl") | ForEach-Object { $_ | ConvertFrom-Json })
    Check ($events.Count -eq 1 -and $events[0].fresh -eq $true -and
           -not (Test-Path -LiteralPath $events[0].sourcePath)) "screenshot consumes only the latest target and removes bridge temp artifact" ($events | ConvertTo-Json -Compress -Depth 10)
    Check ($cursor.sequence -eq 12 -and $afterCursorLogs.afterSequence -eq 12 -and
           $afterCursorLogs.entryCount -eq 0 -and $afterCursorLogs.newErrorCount -eq 0 -and
           (Test-Path -LiteralPath $afterCursorLogs.evidencePath -PathType Leaf)) "cursor result reference bounds an empty later export" (($cursor, $afterCursorLogs) | ConvertTo-Json -Compress -Depth 15)
    Check ($logs.afterSequence -eq 10 -and $logs.entryCount -eq 2 -and
           $logs.newErrorCount -eq 1 -and $logs.bounded -eq $true -and
           (Test-Path -LiteralPath $logs.evidencePath -PathType Leaf)) "bounded relevant logs materialize under CaseEvidence" ($logs | ConvertTo-Json -Compress -Depth 15)

    $duplicate = Invoke-EvidencePlan (Join-Path $testRoot "duplicate") $duplicateXml
    $duplicateCase = @($duplicate.Result.cases)[0]
    $errors = @($duplicateCase.phases.arrange | Where-Object { $_.status -eq "ERROR" })
    Check ($duplicate.ExitCode -eq 2 -and $duplicateCase.status -eq "ERROR" -and
           $errors.Count -eq 1 -and $errors[0].message -match "will not be overwritten") "duplicate evidence names fail closed without overwrite" ($duplicateCase | ConvertTo-Json -Compress -Depth 20)
}
finally {
    $resolvedRoot = [IO.Path]::GetFullPath($testRoot)
    $resolvedTemp = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
    if ($resolvedRoot.StartsWith($resolvedTemp, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolvedRoot).StartsWith("rath-m3b3-evidence-", [StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $resolvedRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "M3-B3 UI evidence smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B3 UI evidence smoke: PASS"
exit 0
