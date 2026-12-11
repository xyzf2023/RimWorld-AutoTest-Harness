[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$companionPath = Join-Path $repoRoot "src\Harness.Core\Tools\HarnessTools.cs"
$inputPath = Join-Path $repoRoot "src\Harness.Core\Tools\UiInput\GenericUiTextInput.cs"
$bridgeProjectPath = Join-Path $repoRoot "src\Harness.Core\Harness.Core.csproj"
$modelPath = Join-Path $repoRoot "src\Harness.Controller\Semantics\UiSemanticModels.cs"
$servicePath = Join-Path $repoRoot "src\Harness.Controller\Semantics\UiSemanticService.cs"
$stepsPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\Steps\UiTestPlanSteps.cs"
$summaryPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\TestPlanResultSummary.cs"
$docPath = Join-Path $repoRoot "docs\specs\GENERIC_UI_TEXT_INPUT.md"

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

foreach ($path in @(
    $companionPath, $inputPath, $bridgeProjectPath, $modelPath,
    $servicePath, $stepsPath, $summaryPath, $docPath)) {
    Check (Test-Path -LiteralPath $path -PathType Leaf) "asset exists: $([IO.Path]::GetFileName($path))" $path
}

if ($fail -eq 0) {
    $companion = Get-Content -LiteralPath $companionPath -Raw
    $uiTextInput = Get-Content -LiteralPath $inputPath -Raw
    $bridgeProject = Get-Content -LiteralPath $bridgeProjectPath -Raw
    $models = Get-Content -LiteralPath $modelPath -Raw
    $service = Get-Content -LiteralPath $servicePath -Raw
    $steps = Get-Content -LiteralPath $stepsPath -Raw
    $summary = Get-Content -LiteralPath $summaryPath -Raw
    $doc = Get-Content -LiteralPath $docPath -Raw

    foreach ($tool in @(
        "rimautotest/read_ui_semantic_state",
        "rimautotest/focus_ui",
        "rimautotest/type_text")) {
        Check ($companion.Contains('"' + $tool + '"')) "companion declares $tool" "missing tool declaration"
    }

    foreach ($requiredParameter in @('string surfaceTargetId,', 'string source,',
        'float screenX,', 'float screenY,', 'float screenWidth,', 'float screenHeight,', 'string text,')) {
        Check ($companion.Contains($requiredParameter)) "focus/type declares $requiredParameter"
    }
    Check ($companion.Contains('string mode = "replace"') -and
           $companion.Contains('bool pressEnter = false') -and
           $companion.Contains('int timeoutMs = 10000')) "focus/type preserves bounded defaults"
    Check ($uiTextInput.Contains('EventType.KeyDown') -and $uiTextInput.Contains('NativeToolCatalog.NextFrameAsync')) "1.7 text input delivers key events across updates"

    foreach ($source in @(
        'widgets.text_field',
        'gui.text_field',
        'gui.text_field.style',
        'gui.text_field.limited_style')) {
        Check ($uiTextInput.Contains('"' + $source + '"')) "generic input supports source $source" "source missing from production input runtime"
    }

    Check ($uiTextInput.Contains('[HarmonyPatch(typeof(GUI), nameof(GUI.TextField), new[] { typeof(Rect), typeof(string), typeof(GUIStyle) })]') -and
           $uiTextInput.Contains('ObserveStyledTextField("gui.text_field.style"')) "GUI.TextField(Rect,string,GUIStyle) is observed and driven" "styled overload patch is incomplete"
    Check ($uiTextInput.Contains('[HarmonyPatch(typeof(GUI), nameof(GUI.TextField), new[] { typeof(Rect), typeof(string), typeof(int), typeof(GUIStyle) })]') -and
           $uiTextInput.Contains('ObserveStyledTextField("gui.text_field.limited_style"')) "GUI.TextField limited GUIStyle overload is observed and driven" "limited styled overload patch is incomplete"
    Check ($bridgeProject.Contains('UnityStubs') -and
           $bridgeProject.Contains('Assembly-CSharp')) "Core tools compiles against explicit IMGUI/RimWorld references" "required compile references are missing"

    Check ($uiTextInput.Contains('string.Equals(existing.Source, source, StringComparison.Ordinal)') -and
           $uiTextInput.Contains('ApproximatelyEquals(existing.ScreenRect, screenRect)') -and
           $uiTextInput.Contains('existing.ValueText = value')) "semantic capture dedupes repeated same-source/same-geometry draws" "semantic capture dedupe contract is incomplete"
    Check ($models.Contains('MergeSemanticTextFields') -and
           $models.Contains('FindTextFieldAt(surface, screenRect)') -and
           $models.Contains('if (duplicate != null)') -and
           $models.Contains('continue;')) "controller merge dedupes stock/companion text observations geometrically" "controller merge dedupe is incomplete"

    Check ($uiTextInput.Contains('InputStage.VerifyFocus') -and
           $uiTextInput.Contains('GUI.GetNameOfFocusedControl()') -and
           $uiTextInput.Contains('UiFocusVerificationFailed')) "focus success requires subsequent-draw GUI focus confirmation" "focus verification is not independent"
    Check ($uiTextInput.Contains('CompleteSuccess(request, returnedValue, false)') -and
           $uiTextInput.Contains('product''s real field rejected or normalized')) "product rejection/normalization is an observed success with acceptedExactly=false" "non-exact product behavior is still treated as a capability failure"
    Check ($uiTextInput.Contains('StaleUiTarget') -and
           $uiTextInput.Contains('ExpectedBefore') -and
           $uiTextInput.Contains('ApproximatelyEquals(request.ScreenRect, screenRect)')) "input capability has exact value and geometry freshness guards" "stale target guards are incomplete"

    Check ($service.Contains('TextIdentitySelector') -and
           $service.Contains('RequireSameIdentity') -and
           $service.Contains('structural identity selector independent of mutable field text')) "controller requires structural identity independent of mutable text" "structural identity guard is incomplete"
    Check ($service.Contains('Fresh UI observation did not confirm') -and
           $service.Contains('afterControl.ValueText') -and
           $service.Contains('bridgeAfter')) "controller independently verifies bridge afterValue against a fresh capture" "fresh after verification is incomplete"
    Check ($service.Contains('if (requireExact && !acceptedExactly)') -and
           $service.Contains('result.Add("acceptedExactly", acceptedExactly)') -and
           $service.Contains('result.Add("requireExact", requireExact)')) "requireExact policy is explicit and evidence-bearing" "requireExact result policy is incomplete"

    foreach ($step in @('FocusUiControl', 'ClearText', 'TypeText')) {
        Check ($steps.Contains('"' + $step + '"')) "TestPlan registry declares <$step>" "step missing"
    }
    Check ($steps.Contains('.Required("text", PlanAttrType.LiteralOrRef)') -and
           $steps.Contains('.Optional("mode", PlanAttrType.LiteralOrRef)') -and
           $steps.Contains('.Optional("pressEnter", PlanAttrType.BoolOrRef)') -and
           $steps.Contains('.Optional("requireExact", PlanAttrType.BoolOrRef)')) "TypeText XML schema exposes bounded policy inputs" "TypeText XML attributes are incomplete"
    Check ($steps.Contains('ValidateTextSelector') -and
           $steps.Contains('requires structural identity independent of mutable stableText/valueText')) "text steps reject mutable-text-only selectors at validation" "text selector validation is incomplete"

    foreach ($field in @(
        'focusVerifiedByRealControl', 'requestedText', 'expectedText',
        'observedText', 'acceptedExactly', 'requireExact', 'pressEnter', 'valueText')) {
        Check ($summary.Contains('"' + $field + '"')) "result summary retains text evidence field $field" "summary field missing"
    }

    Check ($doc.Contains('gui.text_field.style') -and
           $doc.Contains('gui.text_field.limited_style') -and
           $doc.Contains('acceptedExactly') -and
           $doc.Contains('requireExact=false')) "generic text-input documentation states styled and rejection semantics" "documentation contract is incomplete"
    Check ($doc -notmatch 'MAP_|Justice|PurgeProtocol|MechanoidMechanitor') "generic text-input documentation contains no target-MOD business literal" "generic documentation is contaminated by target-MOD details"
    Check ($uiTextInput -notmatch 'MAP_|Justice|PurgeProtocol|MechanoidMechanitor') "generic production input runtime contains no target-MOD business literal" "generic runtime contains a target-MOD shortcut"
}

Write-Host "M3-B3 UI text static smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B3 UI text static smoke: PASS"
exit 0
