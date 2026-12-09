[CmdletBinding()]
param([string]$ControllerExe = "")

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) { $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe" }
if (-not (Test-Path -LiteralPath $ControllerExe)) { throw "Controller executable not found: $ControllerExe" }

$pass=0; $fail=0
function P([string]$n){Write-Host "[PASS] $n";$script:pass++}
function F([string]$n,[string]$m){Write-Host "[FAIL] $n";Write-Host "  $m";$script:fail++}

try {
    $companionPath = Join-Path $repoRoot "src\Harness.Core\Tools\HarnessTools.cs"
    $lifecyclePath = Join-Path $repoRoot "src\Harness.Core\Tools\OwnedResources\OwnedThingLifecycle.cs"
    $thingSemanticPath = Join-Path $repoRoot "src\Harness.Controller\Semantics\ThingSemanticService.cs"
    $interfacePath = Join-Path $repoRoot "src\Harness.Controller\Semantics\IGameRuntime.cs"
    $all = Get-Content -LiteralPath $companionPath -Raw
    $life = Get-Content -LiteralPath $lifecyclePath -Raw
    $semantic = Get-Content -LiteralPath $thingSemanticPath -Raw
    $iface = Get-Content -LiteralPath $interfacePath -Raw

    if ($all -match '"rimautotest/destroy_owned_thing"' -and
        $all -match 'string thingId' -and $all -match 'string expectedDefName' -and
        $all -notmatch 'DestroyMode mode') {
        P "companion exposes fixed internal destroy_owned_thing surface"
    } else { F "companion surface" "tool or fixed argument contract missing" }

    if ($life -match 'ProbeRootResolver\.ResolveThing\(thingId\)' -and
        ([regex]::Matches($life,'ProbeRootResolver\.ResolveThing\(thingId\)')).Count -ge 2 -and
        $life -match 'Enum\.Parse\(destroyModeType, "Vanish"' -and
        $life -match 'destroy\.Invoke' -and
        $life -notmatch 'expectedDestroyMode') {
        P "Core tools fresh-resolves before/after and fixes DestroyMode to Vanish"
    } else { F "lifecycle fixed semantics" "fresh resolve or fixed Vanish verification missing" }

    if ($life -match 'expectedDefName' -and $life -match 'destroyable' -and
        $life -match 'destroyedAfter' -and $life -match 'spawnedAfter' -and
        $life -match 'resolvableAfter') {
        P "Core tools guards identity/state and emits three-part removal evidence"
    } else { F "lifecycle verification" "identity/state proof fields missing" }

    if ($iface -match 'DestroyOwnedThingAsync' -and
        $semantic -match 'DestroyOwnedAsync' -and
        $semantic -match 'OwnedResourceRemovalFailed' -and
        $semantic -match 'resolvableAfter == false') {
        P "Controller runtime and semantic layers require verified owned-resource removal"
    } else { F "Controller semantic seam" "runtime/semantic verification contract missing" }

    $xmlDestroy = Get-ChildItem (Join-Path $repoRoot "src\Harness.Controller") -Recurse -File -Filter *.cs |
        Select-String -Pattern 'PlanStepSpec\("DestroyThing"|RegisterExecutable.*DestroyThing' -ErrorAction Stop
    if (@($xmlDestroy).Count -eq 0) { P "no TestPlan XML DestroyThing action is exposed" }
    else { F "XML surface" "DestroyThing TestPlan element unexpectedly exposed" }
}
catch { F "M3-A2 source contract" $_.Exception.ToString() }

Write-Host "M3-A2 destroy capability smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-A2 Internal DestroyThing Capability: PASS"
exit 0
