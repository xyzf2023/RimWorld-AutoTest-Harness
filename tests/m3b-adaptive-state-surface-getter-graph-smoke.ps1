$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = Split-Path -Parent $PSScriptRoot
$graphPath = Join-Path $repoRoot 'src\Harness.Core\Tools\Observation\AdaptiveStateSurfaceGetterGraphGuard.cs'
$flowPath = Join-Path $repoRoot 'src\Harness.Core\Tools\Observation\AdaptiveStateSurfaceControlFlowGuard.cs'
$surfacePath = Join-Path $repoRoot 'src\Harness.Core\Tools\Observation\AdaptiveStateSurface.cs'
$companionPath = Join-Path $repoRoot 'src\Harness.Core\Tools\StateSurfaceTools.cs'

$pass = 0
$fail = 0
function Check([bool]$Condition, [string]$Name, [string]$Details = '') {
    if ($Condition) { $script:pass++; Write-Host "[PASS] $Name" }
    else { $script:fail++; Write-Host "[FAIL] $Name"; if ($Details) { Write-Host "  $Details" } }
}
function Text([string]$Path) {
    $utf8 = New-Object Text.UTF8Encoding($false)
    return [IO.File]::ReadAllText($Path, $utf8)
}

$assets = @($graphPath, $flowPath, $surfacePath, $companionPath)
$missing = @($assets | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) })
Check ($missing.Count -eq 0) 'getter-graph proof assets exist' ($missing -join ', ')

if ($fail -eq 0) {
    $graph = Text $graphPath
    $companion = Text $companionPath

    Check ($graph -match 'AdaptiveStateSurfaceControlFlowGuard\.TryValidateSnapshotAssembly') `
        'getter graph begins with top-level forward-only control-flow proof'

    Check ($graph -match 'ValidateGetterGraph\(' -and
           $graph -match 'depth \+ 1' -and
           $graph -match 'MaxDepth = 4' -and
           $graph -match 'MaxGraphGetters = 4096') `
        'same-assembly getter graph recursion is bounded'

    Check ($graph -match 'GetterSafetyClassifier\.IsSafe\(getter\)' -and
           $graph -match 'GetterSafetyClassifier\.IsSafe' -and
           $graph -match 'nested getter no longer satisfies the operation-level purity proof') `
        'nested getters must retain operation-level purity proof'

    Check ($graph -match 'OpCodes\.Call' -and
           $graph -match 'OpCodes\.Callvirt' -and
           $graph -match 'TryResolveCalledMethod' -and
           $graph -match 'target\.DeclaringType\.Assembly != assembly') `
        'getter calls are resolved and cannot escape the target assembly except Nullable intrinsics'

    Check ($graph -match 'IsNullableIntrinsic' -and
           $graph -match 'get_HasValue' -and
           $graph -match 'get_Value' -and
           $graph -match 'GetValueOrDefault') `
        'only bounded Nullable intrinsics bypass same-assembly recursion'

    Check ($graph -match 'backward or invalid short branch' -and
           $graph -match 'backward or invalid branch' -and
           $graph -match 'backward or invalid switch branch') `
        'nested getter backward control flow is rejected'

    Check ($graph -match 'recursive getter cycle detected' -and
           $graph -match 'visiting\.Add\(getter\)' -and
           $graph -match 'visiting\.Remove\(getter\)') `
        'recursive getter cycles fail closed'

    Check ($companion -match 'AdaptiveStateSurfaceGetterGraphGuard\.TryValidateSnapshotAssembly' -and
           $companion -notmatch 'AdaptiveStateSurfaceControlFlowGuard\.TryValidateSnapshotAssembly\(') `
        'production snapshot invokes recursive getter-graph guard'
}

Write-Host "M3-B adaptive getter-graph smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host 'M3-B adaptive getter-graph smoke: PASS'
exit 0
