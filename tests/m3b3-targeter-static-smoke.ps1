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
    $targeterInput = Get-Content -LiteralPath $inputPath -Raw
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
    Check ($targeterInput.Contains('EventType.MouseDown') -and
           $targeterInput -notmatch 'injected.type = EventType.MouseUp') "published choose result matches vanilla MouseDown-only acceptance"

    Check ($targeterInput.Contains('[ThreadStatic]') -and
           $targeterInput.Contains('private static WorldClickRequest activePointerOverride')) "pointer override is thread-scoped"
    Check ($targeterInput.Contains('[HarmonyPatch(typeof(UI), nameof(UI.MousePositionOnUI), MethodType.Getter)]') -and
           $targeterInput.Contains('PrefixMousePositionOnUi(ref __result)')) "companion patches the exact vanilla UI mouse getter"
    Check ($targeterInput.Contains('rawScreenPosition.x / uiScale') -and
           $targeterInput.Contains('rawScreenPosition.y / uiScale') -and
           $targeterInput.Contains('GenWorldUI.WorldToUIPosition(position)')) "input and IMGUI coordinates use their distinct vanilla spaces"
    Check ($targeterInput.Contains('GenWorldUI.WorldObjectsUnderMouse(mousePositionOnUi)') -and
           $targeterInput.Contains('WorldObject vanillaTarget = hitObjects.FirstOrDefault()') -and
           $targeterInput.Contains('ReferenceEquals(vanillaTarget, target)')) "exact world object is preflighted as vanilla first hit"
    Check ($targeterInput.Contains('WorldTargetOccluded') -and
           $targeterInput.Contains('would select a different world object first')) "occluded or ambiguous world hit fails closed"
    Check ($targeterInput.Contains('activePointerOverride = request') -and
           $targeterInput.Contains('Event.current = injected') -and
           $targeterInput.Contains('activePointerOverride = null') -and
           $targeterInput.Contains('Event.current = state.PreviousEvent')) "pointer and Event overrides are installed and restored together"
    Check ($targeterInput.Contains('EventType.MouseDown') -and
           $targeterInput.Contains('Event.current?.type != EventType.Repaint') -and
           $targeterInput -notmatch 'WorldClickStage\.MouseUp|EventType\.MouseUp') "world target selection injects MouseDown only"
    Check ($targeterInput.Contains('request.Selection.Receipt(state.RanOriginal, Event.current?.type == EventType.Used') -and
           $worldSelection.Contains('Trace.ActionResult == true') -and $worldSelection.Contains('Trace.StopObserved')) "accept/reject uses vanilla input, action return and stop evidence"
    Check ($worldSelection.Contains('bool chosen = verified && accepted && owner != "world"') -and
           $service.Contains('WorldTargeterEvidence.VerifyClick(before, worldSelection, after')) "loaded-map selection verifies the bound world selection and successor"
    Check ($targeterInput.Contains('Find.WorldCameraDriver.JumpTo(request.TargetTile)') -and
           $targeterInput.IndexOf('pending = request', [StringComparison]::Ordinal) -lt
           $targeterInput.IndexOf('Find.WorldCameraDriver.JumpTo(request.TargetTile)', [StringComparison]::Ordinal)) "request is reserved before camera movement"
    $worldIdentity = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'src/Harness.Core/Tools/UiInput/WorldTargeterIdentity.cs')
    Check ($targeterInput.Contains('WorldTargeterIdentity.StopAndVerify(') -and $worldIdentity.Contains('targeter.StopTargeting()') -and
           $targeterInput.Contains('Find.Targeter.StopTargeting()') -and
           $targeterInput.Contains('afterWorldTargeting') -and
           $targeterInput.Contains('afterMapTargeting')) "cancel uses vanilla stop APIs and re-observes both targeters"
    Check ($targeterInput.Contains('string.Equals(id, normalized, StringComparison.Ordinal)') -and
           $targeterInput.Contains('matches.Count == 1') -and
           $targeterInput.Contains('selector was ambiguous')) "loaded-map resolution is exact and fail-closed"
    Check ($targeterInput -notmatch 'GetField\("action"|DynamicInvoke|\.action\(') "companion never reflects or directly invokes the product callback"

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
    Check ($targeterInput -cnotmatch 'MAP_|Justice|PurgeProtocol|MechanoidMechanitor') "generic targeter runtime contains no product-specific shortcut"
}

if (-not [string]::IsNullOrWhiteSpace($RimWorldPath)) {
    $assemblyPath = Join-Path $RimWorldPath "Assembly-CSharp.dll"
    if (Test-Path -LiteralPath $assemblyPath -PathType Leaf) {
        try {
            # 只读读取 DLL 元数据字符串（使用 Ordinal 字节序比对，避免文化比较器在二进制文本上退化或 LoadFrom 挂起）。
            $dllText = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($assemblyPath))
            Check ($dllText.IndexOf("WorldTargeter", [StringComparison]::Ordinal) -ge 0 -and
                   $dllText.IndexOf("IsTargeting", [StringComparison]::Ordinal) -ge 0 -and
                   $dllText.IndexOf("ProcessInputEvents", [StringComparison]::Ordinal) -ge 0 -and
                   $dllText.IndexOf("StopTargeting", [StringComparison]::Ordinal) -ge 0) "installed RimWorld exposes audited WorldTargeter APIs"
            Check ($dllText.IndexOf("Targeter", [StringComparison]::Ordinal) -ge 0 -and
                   $dllText.IndexOf("IsTargeting", [StringComparison]::Ordinal) -ge 0 -and
                   $dllText.IndexOf("StopTargeting", [StringComparison]::Ordinal) -ge 0) "installed RimWorld exposes audited map Targeter APIs"
            Check ($dllText.IndexOf("MousePositionOnUI", [StringComparison]::Ordinal) -ge 0 -and
                   $dllText.IndexOf("WorldObjectsUnderMouse", [StringComparison]::Ordinal) -ge 0 -and
                   $dllText.IndexOf("WorldToUIPosition", [StringComparison]::Ordinal) -ge 0) "installed RimWorld exposes audited pointer/hit-test APIs"
        }
        catch {
            Check $false "installed RimWorld targeter API metadata scan" $_.Exception.ToString()
        }
    } else {
        Check $false "installed Assembly-CSharp exists" $assemblyPath
    }
} else {
    Write-Host "[SKIP] RIMWORLD_DIR not set; skipped installed Assembly-CSharp metadata check."
}

Write-Host "M3-B3 targeter static smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B3 targeter static smoke: PASS"
exit 0
