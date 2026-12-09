#requires -Version 5.1
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$failures = 0
function Check([bool]$Condition, [string]$Message) {
    if ($Condition) { Write-Host "PASS: $Message"; return }
    $script:failures++
    Write-Host "FAIL: $Message"
}

$toolPath = Join-Path $repoRoot 'src\Harness.Core\Tools\DeveloperActions\DeveloperActionChildrenTools.cs'
$runtimePath = Join-Path $repoRoot 'src\Harness.Controller\Semantics\IDeveloperActionChildrenRuntime.cs'
$adapterPath = Join-Path $repoRoot 'src\Harness.Controller\Bridge\AgentDeveloperActionChildrenRuntime.cs'
$semanticPath = Join-Path $repoRoot 'src\Harness.Controller\Semantics\DeveloperActionChildrenSemanticService.cs'
$docsPath = Join-Path $repoRoot 'docs\specs\GENERIC_DEVELOPER_ACTION_CHILDREN.md'

foreach ($path in @($toolPath,$runtimePath,$adapterPath,$semanticPath,$docsPath)) {
    Check (Test-Path -LiteralPath $path -PathType Leaf) "exists: $path"
}

if ($failures -eq 0) {
    $tool = Get-Content -LiteralPath $toolPath -Raw
    $runtime = Get-Content -LiteralPath $runtimePath -Raw
    $adapter = Get-Content -LiteralPath $adapterPath -Raw
    $semantic = Get-Content -LiteralPath $semanticPath -Raw
    $docs = Get-Content -LiteralPath $docsPath -Raw

    Check ($tool -match 'rimautotest/list_developer_action_children') 'Core tools exposes a dedicated directed child-discovery tool'
    Check ($tool -match 'ResolveExactParent' -and $tool -match 'TrySetupChildren\(\)' -and $tool -match 'parentNode\.children') 'child discovery resolves one exact parent and expands only that parent'
    Check ($tool -match 'MaxExaminedNodes = 65536' -and $tool -match 'MaxDirectChildren = 8192' -and $tool -match 'MaxParentCandidates = 2048') 'directed discovery has independent bounded resolution/child budgets'
    Check ($tool -match 'ParentAmbiguous' -and $tool -match 'ParentExpansionFailed' -and $tool -match 'childrenTruncated') 'parent ambiguity, expansion failure, and bounded incompleteness are explicit'
    Check ($tool -match 'StringComparison\.Ordinal') 'parent path/category/label matching is exact ordinal matching'
    Check ($tool -match 'DebugTabMenu_Actions' -and $tool -match 'DebugActionNode' -and $tool -match 'Prefs\.DevMode') 'directed discovery uses the vanilla DebugAction tree and requires DevMode'
    Check ($tool -notmatch 'Queue<TraversalItem>|ScanCatalog|MaxCatalogNodes') 'directed child discovery does not reuse the broad 8192-node BFS catalog traversal'
    Check ($tool -notmatch 'Node\.Enter\(null\)|\.action\s*\(') 'directed child discovery is read-only and does not execute actions'

    Check ($runtime -match 'ListDeveloperActionChildrenAsync' -and $runtime -match 'parentPath') 'Controller has a dedicated directed child-discovery runtime contract'
    Check ($adapter -match 'rimautotest/list_developer_action_children' -and $adapter -match 'AddSelector\(arguments, "parentPath"') 'Agent adapter sends the directed child selector with exact parentPath'
    Check ($semantic -match 'fixture\.list_developer_action_children') 'semantic service exposes a generic child-list result'
    Check ($semantic -match 'completeValue' -and $semantic -match 'resultTruncated' -and $semantic -match 'cannot be treated as authoritative') 'semantic layer rejects incomplete or output-truncated child sets'
    Check ($semantic -match 'actions\.AsArray\(\)\.Count != returnedCountValue\.Value') 'semantic layer verifies returnedCount against the actual actions array'

    Check ($tool -match 'parentPathEncoded' -and $tool -match 'ResolveSelector' -and $tool -match 'DecodeBase64Utf8') 'non-ASCII parent/category/label selectors use ASCII-safe base64(UTF-8) transport decoded inside the tool'
    Check ($tool -match 'supplied both plain and encoded; selection is fail-closed') 'supplying both plain and encoded selectors is fail-closed'
    Check ($adapter -match 'parentPathEncoded' -and $adapter -match 'DeveloperActionPathCodec\.IsAscii' -and $adapter -match 'Base64Utf8') 'controller adapter encodes non-ASCII selectors before they reach the bridge'

    Check ($docs -match 'parentPath' -and $docs -match 'direct children' -and $docs -match 'does not traverse unrelated') 'documentation describes exact-parent direct-child semantics and non-broad traversal'
    Check ($docs -match 'base64\(UTF-8\)' -and $docs -match 'parentPathEncoded' -and $docs -match 'hang') 'documentation records the bridge non-ASCII argument limitation and the ASCII-safe transport contract'
    Check (($tool + $runtime + $adapter + $semantic + $docs) -notmatch 'MechanoidMechanitor|PurgeDirective|Justice|MAP_') 'new capability contains no target-MOD business binding'
}

if ($failures -gt 0) {
    Write-Host "Developer Action children smoke FAILED: $failures check(s)."
    exit 1
}

Write-Host 'Developer Action children smoke PASS.'
