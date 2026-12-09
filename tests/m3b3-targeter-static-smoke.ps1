[CmdletBinding()]
param(
    [string]$RimWorldPath = $env:RIMWORLD_DIR
)

$ErrorActionPreference = "Stop"

# A Harmony postfix is insufficient if the product target callback throws.
# Lock the finalizer-based cleanup and MouseDown-only completion contract.
$targeterCleanupAuditPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Harness.Core\Tools\UiInput\GenericTargeterInput.cs'
$targeterCleanupAuditSource = Get-Content -LiteralPath $targeterCleanupAuditPath -Raw
$targeterCleanupRequiredPatterns = @(
    '\[ThreadStatic\]',
    'activePointerOverride',
    'WorldObjectsUnderMouse\s*\(',
    'ReferenceEquals\s*\(',
    'FinalizeProcessInputEvents\s*\(\s*__exception\s*,\s*__state\s*\)',
    'return\s+exception\s*;',
    'if\s*\(exception\s*!=\s*null\)',
    'CompleteFailure\s*\(',
    '"WorldTargeterException"',
    'activePointerOverride\s*=\s*null\s*;',
    'Event\.current\s*=',
    'EventType\.MouseDown'
)
foreach ($targeterCleanupPattern in $targeterCleanupRequiredPatterns) {
    if ($targeterCleanupAuditSource -notmatch $targeterCleanupPattern) {
        throw "GenericTargeterInput safety contract is missing pattern: $targeterCleanupPattern"
    }
}
if ($targeterCleanupAuditSource -match 'EventType\.MouseUp') {
    throw 'GenericTargeterInput must verify targeter completion synchronously after MouseDown; a synthetic MouseUp phase is forbidden.'
}
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$inputPath = Join-Path $repoRoot "src\Harness.Core\Tools\UiInput\GenericTargeterInput.cs"
$companionPath = Join-Path $repoRoot "src\Harness.Core\Tools\HarnessTools.cs"
$adapterPath = Join-Path $repoRoot "src\Harness.Controller\Bridge\AgentTargeterInteractionRuntime.cs"
$interactionPath = Join-Path $repoRoot "src\Harness.Controller\Bridge\AgentInteractionRuntime.cs"
$servicePath = Join-Path $repoRoot "src\Harness.Controller\Semantics\TargeterSemanticService.cs"
$verifierPath = Join-Path $repoRoot "src\Harness.Controller\Semantics\MapTargeterEvidence.cs"
$stepsPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\Steps\TargeterTestPlanSteps.cs"
$builtInPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\Steps\BuiltInTestPlanSteps.cs"
$summaryPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\TestPlanResultSummary.cs"
$bridgeToolsProject = Join-Path $repoRoot "src\Harness.Core\Harness.Core.csproj"

$pass = 0
$fail = 0
function Check([bool]$Condition, [string]$Name, [string]$Details = "") {
    if ($Condition) {
        $script:pass++
        Write-Host "[PASS] $Name"
        return
    }
    $script:fail++
    Write-Host "[FAIL] $Name"
    if (-not [string]::IsNullOrWhiteSpace($Details)) { Write-Host "  $Details" }
}

foreach ($path in @(
    $inputPath, $companionPath, $adapterPath, $interactionPath, $servicePath, $verifierPath,
    $stepsPath, $builtInPath, $summaryPath, $bridgeToolsProject)) {
    Check (Test-Path -LiteralPath $path -PathType Leaf) "asset exists: $([IO.Path]::GetFileName($path))" $path
}

if ($fail -eq 0) {
    $input = Get-Content -LiteralPath $inputPath -Raw
    $worldSelection = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'src/Harness.Core/Tools/UiInput/WorldTargetSelection.cs')
    $companion = Get-Content -LiteralPath $companionPath -Raw
    $adapter = Get-Content -LiteralPath $adapterPath -Raw
    $interaction = Get-Content -LiteralPath $interactionPath -Raw
    $service = Get-Content -LiteralPath $servicePath -Raw
    $verifier = Get-Content -LiteralPath $verifierPath -Raw
    $steps = Get-Content -LiteralPath $stepsPath -Raw
    $builtIn = Get-Content -LiteralPath $builtInPath -Raw
    $summary = Get-Content -LiteralPath $summaryPath -Raw
    $project = Get-Content -LiteralPath $bridgeToolsProject -Raw

    foreach ($tool in @(
        "rimautotest/get_targeter_state",
        "rimautotest/click_map_target_cell",
        "rimautotest/click_world_target",
        "rimautotest/choose_loaded_world_map",
        "rimautotest/cancel_current_targeter")) {
        Check ($companion.Contains('"' + $tool + '"')) "companion declares $tool"
    }
    Check ($companion.Contains('string worldObjectId,') -and
           $companion.Contains('int timeoutMs = 10000')) "world-map tool schema requires exact id and bounded timeout"
    Check ($input.Contains('EventType.MouseDown') -and
           $input -notmatch 'injected.type = EventType.MouseUp') "published choose result matches vanilla MouseDown-only acceptance"

    Check ($input.Contains('[ThreadStatic]') -and
           $input.Contains('private static WorldClickRequest activePointerOverride')) "pointer override is thread-scoped"
    Check ($input.Contains('[HarmonyPatch(typeof(UI), nameof(UI.MousePositionOnUI), MethodType.Getter)]') -and
           $input.Contains('PrefixMousePositionOnUi(ref __result)')) "companion patches the exact vanilla UI mouse getter"
    Check ($input.Contains('rawScreenPosition.x / uiScale') -and
           $input.Contains('rawScreenPosition.y / uiScale') -and
           $input.Contains('GenWorldUI.WorldToUIPosition(position)')) "input and IMGUI coordinates use their distinct vanilla spaces"
    Check ($input.Contains('GenWorldUI.WorldObjectsUnderMouse(mousePositionOnUi)') -and
           $input.Contains('WorldObject vanillaTarget = hitObjects.FirstOrDefault()') -and
           $input.Contains('ReferenceEquals(vanillaTarget, target)')) "exact world object is preflighted as vanilla first hit"
    Check ($input.Contains('WorldTargetOccluded') -and
           $input.Contains('would select a different world object first')) "occluded or ambiguous world hit fails closed"
    Check ($input.Contains('activePointerOverride = request') -and
           $input.Contains('Event.current = injected') -and
           $input.Contains('activePointerOverride = null') -and
           $input.Contains('Event.current = state.PreviousEvent')) "pointer and Event overrides are installed and restored together"
    Check ($input.Contains('EventType.MouseDown') -and
           $input.Contains('Event.current?.type != EventType.Repaint') -and
           $input -notmatch 'WorldClickStage\.MouseUp|EventType\.MouseUp') "world target selection injects MouseDown only"
    Check ($input.Contains('request.Selection.Receipt(state.RanOriginal, Event.current?.type == EventType.Used') -and
           $worldSelection.Contains('Trace.ActionResult == true') -and $worldSelection.Contains('Trace.StopObserved')) "accept/reject uses vanilla input, action return and stop evidence"
    Check ($worldSelection.Contains('bool chosen = verified && accepted && owner != "world"') -and
           $service.Contains('WorldTargeterEvidence.VerifyClick(before, worldSelection, after')) "loaded-map selection verifies the bound world selection and successor"
    Check ($input.Contains('Find.WorldCameraDriver.JumpTo(request.TargetTile)') -and
           $input.IndexOf('pending = request', [StringComparison]::Ordinal) -lt
           $input.IndexOf('Find.WorldCameraDriver.JumpTo(request.TargetTile)', [StringComparison]::Ordinal)) "request is reserved before camera movement"
    $worldIdentity = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'src/Harness.Core/Tools/UiInput/WorldTargeterIdentity.cs')
    Check ($input.Contains('WorldTargeterIdentity.StopAndVerify(') -and $worldIdentity.Contains('targeter.StopTargeting()') -and
           $input.Contains('Find.Targeter.StopTargeting()') -and
           $input.Contains('afterWorldTargeting') -and
           $input.Contains('afterMapTargeting')) "cancel uses vanilla stop APIs and re-observes both targeters"
    Check ($input.Contains('string.Equals(id, normalized, StringComparison.Ordinal)') -and
           $input.Contains('matches.Count == 1') -and
           $input.Contains('selector was ambiguous')) "loaded-map resolution is exact and fail-closed"
    Check ($input -notmatch 'GetField\("action"|DynamicInvoke|\.action\(') "companion never reflects or directly invokes the product callback"

    Check ($interaction.Contains('arguments.Add("x", x)') -and
           $interaction.Contains('arguments.Add("z", z)') -and
           $interaction.Contains('arguments.Add("button", string.IsNullOrEmpty(button) ? "left" : button)') -and
           $interaction.Contains('"rimworld/click_cell"')) "ordinary map clicks retain the Selector input schema"
    Check ($service.Contains('await SnapshotAsync(runtime, cancellationToken)') -and
           $service -notmatch 'interaction.ClickCellAsync' -and
           $service.Contains('MapTargeterEvidence.VerifyClick(') -and
           $adapter.Contains('"rimautotest/click_map_target_cell"')) "active targeter input uses its own tool and verifies a receipt against fresh state"
    Check ($verifier.Contains('SemanticErrorKind.TargeterNotActive') -and
           $service.Contains('SemanticErrorKind.TargeterMapNotFound') -and
           $service.Contains('SemanticErrorKind.AmbiguousTargeterMap') -and
           $verifier.Contains('SemanticErrorKind.TargeterVerificationFailed')) "targeter semantic failures have specific error kinds"
    Check ($service.Contains('matchCount == 1') -and
           $service.Contains('requestedWorldObjectId.Trim()') -and
           $service.Contains('requestedMapId.Trim()')) "Controller loaded-map selector is exact and unique"

    foreach ($step in @(
        'SnapshotTargeterState', 'ChooseLoadedWorldMap', 'ClickMapTargetCell', 'ClickWorldTarget',
        'CancelCurrentTargeter', 'TargeterState')) {
        Check ($steps.Contains('"' + $step + '"')) "TestPlan registry declares <$step>"
    }
    Check ($steps.Contains('.Optional("x", PlanAttrType.IntOrRef)') -and
           $steps.Contains('.Optional("z", PlanAttrType.IntOrRef)') -and
           $steps.Contains('.Optional("entityId", PlanAttrType.LiteralOrRef)') -and
           $steps.Contains('.Optional("expectedAccepted", PlanAttrType.BoolOrRef)')) "map target XML accepts coordinates or entity identity and types acceptance policy"
    Check ($steps.Contains('accepts at most one of worldObjectId/mapId') -and
           $steps.Contains('250..60000')) "world-map XML validation rejects conflicting selectors and unbounded timeouts"
    Check ($builtIn.Contains('TargeterTestPlanSteps.Register(registry)')) "targeter steps are wired into built-ins"

    foreach ($field in @(
        'worldTargeting', 'mapTargeting', 'anyTargeting', 'loadedMapCount',
        'loadedMaps', 'worldObjectId', 'mapId', 'tile', 'beforeWorldTargeting',
        'afterWorldTargeting', 'afterMapTargeting', 'x', 'z', 'expectedAccepted',
        'accepted', 'freshResolved', 'sessionId', 'owner', 'continuesTargeting', 'afterSessionId', 'actionEffectVerified')) {
        Check ($summary.Contains('"' + $field + '"')) "result summary retains targeter evidence field $field"
    }
    Check ($summary.Contains('AddObject(output, source, "before")') -and
           $summary.Contains('AddObject(output, source, "bridge")') -and
           $summary.Contains('AddObject(output, source, "after")')) "result summary retains fresh nested targeter observations"

    Check ($project.Contains('Assembly-CSharp') -and $project.Contains('UnityStubs')) "Core tools compiles against vanilla targeter and IMGUI APIs"
    Check ($input -cnotmatch 'MAP_|Justice|PurgeProtocol|MechanoidMechanitor') "generic targeter runtime contains no product-specific shortcut"
}

if ([string]::IsNullOrWhiteSpace($RimWorldPath)) {
    $RimWorldPath = "D:\steam\steamapps\common\RimWorld"
}
$assemblyPath = Join-Path $RimWorldPath "Assembly-CSharp.dll"
if (Test-Path -LiteralPath $assemblyPath -PathType Leaf) {
    try {
        $assembly = [Reflection.Assembly]::LoadFrom($assemblyPath)
        $worldTargeter = $assembly.GetType("RimWorld.WorldTargeter", $true)
        $targeter = $assembly.GetType("RimWorld.Targeter", $true)
        $ui = $assembly.GetType("Verse.UI", $true)
        $genWorldUi = $assembly.GetType("RimWorld.Planet.GenWorldUI", $true)
        Check ($null -ne $worldTargeter.GetProperty("IsTargeting") -and
               $null -ne $worldTargeter.GetMethod("ProcessInputEvents") -and
               $null -ne $worldTargeter.GetMethod("StopTargeting")) "installed RimWorld exposes audited WorldTargeter APIs"
        Check ($null -ne $targeter.GetProperty("IsTargeting") -and
               $null -ne $targeter.GetMethod("StopTargeting")) "installed RimWorld exposes audited map Targeter APIs"
        Check ($null -ne $ui.GetProperty("MousePositionOnUI") -and
               $null -ne $genWorldUi.GetMethod("WorldObjectsUnderMouse") -and
               $null -ne $genWorldUi.GetMethod("WorldToUIPosition")) "installed RimWorld exposes audited pointer/hit-test APIs"
    }
    catch {
        Check $false "installed RimWorld targeter API reflection" $_.Exception.ToString()
    }
} else {
    Check $false "installed Assembly-CSharp exists" $assemblyPath
}

Write-Host "M3-B3 targeter static smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B3 targeter static smoke: PASS"
exit 0
