#requires -Version 5.1
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$failures = 0
function Check([bool]$Condition, [string]$Message) {
    if ($Condition) { Write-Host "PASS: $Message"; return }
    $script:failures++
    Write-Host "FAIL: $Message"
}

$catalogPath = Join-Path $repoRoot 'src\Harness.Core\Tools\DeveloperActions\DeveloperActionCatalog.cs'
$codecPath = Join-Path $repoRoot 'src\Harness.Core\Tools\DeveloperActions\DeveloperActionPathCodec.cs'
$policyPath = Join-Path $repoRoot 'src\Harness.Core\Tools\DeveloperActions\DeveloperActionPolicy.cs'
$companionPath = Join-Path $repoRoot 'src\Harness.Core\Tools\HarnessTools.cs'
$runtimePath = Join-Path $repoRoot 'src\Harness.Controller\Semantics\IDeveloperActionRuntime.cs'
$adapterPath = Join-Path $repoRoot 'src\Harness.Controller\Bridge\AgentDeveloperActionRuntime.cs'
$semanticPath = Join-Path $repoRoot 'src\Harness.Controller\Semantics\DeveloperActionSemanticService.cs'
$stepsPath = Join-Path $repoRoot 'src\Harness.Controller\TestPlans\Steps\DeveloperActionTestPlanSteps.cs'
$builtInPath = Join-Path $repoRoot 'src\Harness.Controller\TestPlans\Steps\BuiltInTestPlanSteps.cs'
$corePolicyPath = Join-Path $repoRoot 'src\Harness.Core\Tools\DeveloperActionPolicies\Core.xml'
$projectPath = Join-Path $repoRoot 'src\Harness.Core\Harness.Core.csproj'
$docsPath = Join-Path $repoRoot 'docs\specs\GENERIC_DEVELOPER_ACTION_FIXTURE.md'

foreach ($path in @($catalogPath,$codecPath,$policyPath,$companionPath,$runtimePath,$adapterPath,$semanticPath,$stepsPath,$builtInPath,$corePolicyPath,$projectPath,$docsPath)) {
    Check (Test-Path -LiteralPath $path -PathType Leaf) "exists: $path"
}

if ($failures -eq 0) {
    $catalog = Get-Content -LiteralPath $catalogPath -Raw
    $codec = Get-Content -LiteralPath $codecPath -Raw
    $policy = Get-Content -LiteralPath $policyPath -Raw
    $companion = Get-Content -LiteralPath $companionPath -Raw
    $adapter = Get-Content -LiteralPath $adapterPath -Raw
    $semantic = Get-Content -LiteralPath $semanticPath -Raw
    $steps = Get-Content -LiteralPath $stepsPath -Raw
    $builtIn = Get-Content -LiteralPath $builtInPath -Raw
    $corePolicy = Get-Content -LiteralPath $corePolicyPath -Raw
    $project = Get-Content -LiteralPath $projectPath -Raw
    $docs = Get-Content -LiteralPath $docsPath -Raw

    Check ($catalog -match 'DebugTabMenu_Actions' -and $catalog -match 'DebugActionNode' -and $catalog -match 'Prefs\.DevMode') 'catalog uses vanilla DebugAction tree and requires DevMode'
    Check ($catalog -match 'DebugActionType\.Action' -and $catalog -match 'Node\.Enter\(null\)') 'execution is limited to vanilla Action leaf and enters the vanilla node'
    Check ($catalog -match 'Visible' -and $catalog -match 'Active' -and $catalog -match 'Executable') 'catalog exports visible/active/executable state'
    Check ($catalog -notmatch 'MethodInfo|FieldInfo|AccessTools|GetMethod\(|Invoke\(') 'developer action implementation does not expose direct target reflection/invoke'

    Check ($catalog -match 'Queue<TraversalItem>' -and $catalog -match 'ScanCatalog') 'broad discovery uses bounded breadth-first traversal'
    Check ($catalog -match 'MaxCatalogNodes = 8192' -and $catalog -match 'CatalogTruncated') 'broad traversal retains an explicit bounded scan budget and truncation state'
    Check ($catalog -match 'complete' -and $catalog -match 'catalogTruncated' -and $catalog -match 'incompleteReason') 'partial catalog discovery is explicitly reported instead of failing as a complete result'
    Check ($catalog -notmatch 'Developer action tree exceeded the bounded catalog size') 'catalog no longer throws merely because the broad 8192-node budget is exhausted'
    Check ($catalog -match 'ResolveExactPath' -and $catalog -match 'MaxExactExaminedNodes') 'exact-path discovery has an independent directed resolver and scan bound'
    Check ($catalog -match 'pathEncoded' -and $catalog -match 'ResolveSelector' -and $catalog -match 'DecodeBase64Utf8') 'non-ASCII path/label/category selectors use ASCII-safe base64(UTF-8) transport decoded inside the catalog'
    Check ($catalog -match 'supplied both plain and encoded; selection is fail-closed') 'supplying both plain and encoded selectors is fail-closed'
    Check ($adapter -match 'pathEncoded' -and $adapter -match 'DeveloperActionPathCodec\.IsAscii' -and $adapter -match 'Base64Utf8') 'controller adapter encodes non-ASCII selectors before they reach the bridge'
    Check ($catalog -notmatch 'private static List<Entry> BuildCatalog') 'execution no longer depends on rebuilding the full developer-action catalog'
    Check ($catalog -match 'resolution = ResolveExactPath\(path, null, null\)') 'execution resolves only the requested exact path before invoking it'
    Check ($catalog -match 'node\.children\.Count > 0 \|\| node\.childGetter != null') 'entry classification detects lazy submenus without eagerly expanding them'

    Check ($policy -match 'DeveloperActionPolicies' -and $policy -match 'AllowedPaths' -and $policy -match 'DtdProcessing\.Prohibit') 'policy loader is exact-path, local-directory, and hardened XML'
    Check ($corePolicy -match '<DeveloperActionPolicy id="Core" version="1">' -and $corePolicy -notmatch '<Allow\s') 'Core developer-action policy is deny-all'
    Check ($project -match 'DeveloperActionPolicies\\\*\.xml' -and $project -match 'CopyToOutputDirectory') 'developer action policies are deployed with Core tools'
    Check ($companion -match 'rimautotest/list_developer_actions' -and $companion -match 'rimautotest/execute_developer_action') 'Core tools exposes discovery and execution tools'

    Check ($companion -match 'ExecuteDeveloperAction\(\s*string policy,\s*string path = null,') 'execute allows an omitted plain-text path'
    Check ($companion -match 'ExecuteDeveloperAction\(\s*string policy,') 'execute requires an explicit policy'
    Check ($companion -match 'string pathEncoded = null\)\s*\{\s*return DeveloperActions.DeveloperActionCatalog.Execute') 'execute accepts an optional encoded path'
    Check ($adapter -match 'ExecuteDeveloperActionAsync[\s\S]{0,400}?AddSelector\(arguments, "path", "pathEncoded", path\)') 'execute adapter transports non-ASCII paths as pathEncoded only'
    Check ($catalog -match 'ResolveSelector\(path, pathEncoded, "path"\)') 'execute resolves the effective path through the shared fail-closed selector resolution'
    Check ($codec -match 'is not valid base64' -and $codec -match 'is not valid UTF-8' -and $codec -match 'DecoderFallbackException') 'invalid base64 / invalid UTF-8 transport values fail closed'

    Check ($semantic -match 'matchCount' -and $semantic -match 'AmbiguousDeveloperAction' -and $semantic -match 'DeveloperActionDenied') 'semantic layer is fail-closed on ambiguity and policy denial'
    Check ($semantic -match 'completeValue' -and $semantic -match 'selector uniqueness cannot be proven') 'semantic selection rejects incomplete catalog results instead of claiming uniqueness'
    Check ($semantic -match 'catalogTruncated' -and $semantic -match 'incompleteReason') 'semantic failure evidence preserves partial-catalog diagnostics'

    Check ($steps -match 'FindDeveloperAction' -and $steps -match 'InvokeDeveloperAction') 'XML exposes generic developer-action discovery and invocation'
    Check ($steps -match 'StepMutationMetadata\.PureRead') 'developer action discovery is declared read-only'
    Check ($steps -match 'MutationDomain\.Unknown' -and $steps -match 'ResidueRisk\.Unknown' -and $steps -match 'ResourceEffect\.Unknown') 'developer action invocation is conservatively classified as unknown mutation/residue/resource effect'
    Check ($builtIn -match 'DeveloperActionTestPlanSteps\.Register\(registry\)') 'developer action XML steps are registered'
    Check ($docs -match 'bounded' -and $docs -match 'exact path' -and $docs -match 'complete=false') 'documentation describes bounded discovery and directed exact-path behavior'
    Check (($catalog + $policy + $semantic + $steps) -notmatch 'MechanoidMechanitor|PurgeDirective|Justice|MAP_') 'generic implementation contains no target-MOD business binding'
}

if ($failures -gt 0) {
    Write-Host "Developer Action semantic smoke FAILED: $failures check(s)."
    exit 1
}

Write-Host 'Developer Action semantic smoke PASS.'
