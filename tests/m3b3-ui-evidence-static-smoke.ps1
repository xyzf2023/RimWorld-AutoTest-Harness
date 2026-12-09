[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$stepsPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\Steps\EvidenceTestPlanSteps.cs"
$storePath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\EvidenceArtifactStore.cs"
$contextPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\TestPlanContext.cs"
$runnerPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\TestPlanRunner.cs"
$runtimePath = Join-Path $repoRoot "src\Harness.Controller\Bridge\AgentUiInteractionRuntime.cs"
$builtInsPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\Steps\BuiltInTestPlanSteps.cs"
$summaryPath = Join-Path $repoRoot "src\Harness.Controller\TestPlans\TestPlanResultSummary.cs"
$warmPath = Join-Path $repoRoot "launcher\warm-session.ps1"
$docsPath = Join-Path $repoRoot "docs\specs\GENERIC_UI_EVIDENCE.md"
$pass = 0
$fail = 0

function Check([bool]$Condition, [string]$Name, [string]$Details = "") {
    if ($Condition) {
        $script:pass++
        Write-Host "[PASS] $Name"
    }
    else {
        $script:fail++
        Write-Host "[FAIL] $Name"
        if (-not [string]::IsNullOrWhiteSpace($Details)) { Write-Host "  $Details" }
    }
}

$requiredFiles = @($stepsPath, $storePath, $contextPath, $runnerPath, $runtimePath, $builtInsPath, $summaryPath, $warmPath, $docsPath)
foreach ($path in $requiredFiles) {
    Check (Test-Path -LiteralPath $path -PathType Leaf) ("required asset exists: " + [IO.Path]::GetFileName($path)) $path
}

$steps = Get-Content -LiteralPath $stepsPath -Raw
$store = Get-Content -LiteralPath $storePath -Raw
$context = Get-Content -LiteralPath $contextPath -Raw
$runner = Get-Content -LiteralPath $runnerPath -Raw
$runtime = Get-Content -LiteralPath $runtimePath -Raw
$builtIns = Get-Content -LiteralPath $builtInsPath -Raw
$summary = Get-Content -LiteralPath $summaryPath -Raw
$warm = Get-Content -LiteralPath $warmPath -Raw
$docs = Get-Content -LiteralPath $docsPath -Raw

foreach ($name in @("CaptureUiEvidence", "CaptureLogCursor", "CaptureRelevantLogs")) {
    Check ($steps -match ('"' + [regex]::Escape($name) + '"')) "step is registered: $name" "Missing from EvidenceTestPlanSteps.cs"
}
Check ($builtIns -match 'EvidenceTestPlanSteps\.Register\(registry\)') "evidence steps join the built-in registry" "BuiltInTestPlanSteps.cs"
Check (([regex]::Matches($steps, 'WithMutation\(StepMutationMetadata\.PureRead\)')).Count -eq 3) "all evidence steps declare PureRead metadata" "Expected exactly three PureRead registrations."
Check ($steps -match 'ResolveEvidenceTargetAsync' -and
       $steps -match 'TakeScreenshotAsync' -and
       $steps.IndexOf('ResolveEvidenceTargetAsync', [StringComparison]::Ordinal) -lt $steps.IndexOf('TakeScreenshotAsync', [StringComparison]::Ordinal)) "fresh strict target resolution precedes screenshot dispatch" "Capture order is not explicit."
Check ($steps -match 'fresh\.TargetId' -and
       $steps -notmatch 'step\.Attributes\["targetId"\]') "XML cannot inject a cached screenshot target id" "A targetId XML path was found."
Check ($runtime -match 'rimworld/take_screenshot' -and
       $runtime -match 'clipTargetId' -and
       $runtime -match 'includeTargets') "screenshot adapter binds the verified live contract" "RimBridgeUiInteractionRuntime.cs"
Check ($steps -match 'File\.Exists\(sourcePath\)' -and
       $steps -match 'sourceSize <= 0' -and
       $steps -match 'File\.Copy\(sourcePath, screenshotPath, false\)' -and
       $steps -match 'File\.Delete\(sourcePath\)') "screenshot existence, size, copy, and temp cleanup are enforced" "Evidence file verification is incomplete."
Check ($steps -match 'string\.Equals\(echoedTarget, fresh\.TargetId' -and
       $steps -match 'SemanticJson\.GetBool\(screenshot, "clipped"\)') "screenshot confirms the exact fresh clip target" "Target echo verification is missing."
Check ($store -match 'FileMode\.CreateNew' -and
       $store -match 'File\.Exists\(path\) \|\| Directory\.Exists\(path\)') "evidence artifacts never overwrite existing files" "EvidenceArtifactStore.cs"
Check ($store -match 'StartsWith\(prefix, StringComparison\.OrdinalIgnoreCase\)' -and
       $store -match 'FileAttributes\.ReparsePoint' -and
       $store -match 'IndexOf\("\.\."') "path escape, traversal, and reparse-point guards exist" "EvidenceArtifactStore.cs"
Check ($context -match 'public string RunDirectory' -and $context -match 'public string CaseId') "per-case context carries active run identity" "TestPlanContext.cs"
Check ($runner -match 'new TestPlanContext\(runDirectory, testCase\.Id\)') "runner injects run directory and case id" "TestPlanRunner.cs"
Check ($steps -match 'limit < 1 \|\| limit > 500' -and
       $steps -match 'entry\.Sequence <= threshold' -and
       $steps -match 'StringComparison\.OrdinalIgnoreCase\)\) errors\+\+') "log export is bounded, after-cursor, and counts errors" "EvidenceTestPlanSteps.cs"
Check ($steps -match 'CaseEvidence' -and $steps -match 'UiEvidence') "artifacts use only bounded warm-session evidence buckets" "EvidenceTestPlanSteps.cs"
Check ($warm -match '@\("UiEvidence", "CaseEvidence"\)' -and
       $warm -match 'Copy-Item\s+-LiteralPath\s+\$source') "warm-session preserves generic evidence directories" "launcher/warm-session.ps1"
foreach ($field in @("layoutPath", "screenshotPath", "evidencePath", "entries", "newErrorCount")) {
    Check ($summary -match ('"' + [regex]::Escape($field) + '"')) "result summary exposes $field" "TestPlanResultSummary.cs"
}
Check ($docs -match 'never substitutes for structured assertions' -and
       $docs -match 'PureRead' -and
       $docs -match 'CaseEvidence') "documentation states auxiliary/assertion/isolation policy" "GENERIC_UI_EVIDENCE.md"

Write-Host "M3-B3 UI evidence static smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B3 UI evidence static smoke: PASS"
exit 0
