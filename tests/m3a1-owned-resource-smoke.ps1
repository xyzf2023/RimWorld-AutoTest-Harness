[CmdletBinding()]
param(
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}
if (-not (Test-Path -LiteralPath $ControllerExe)) {
    throw "Controller executable not found: $ControllerExe"
}
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path

$passCount = 0
$failCount = 0
$all = $true
function Pass([string]$Name) { Write-Host "[PASS] $Name"; $script:passCount++ }
function Fail([string]$Name, [string]$Message) {
    Write-Host "[FAIL] $Name"
    Write-Host "  $Message"
    $script:failCount++
    $script:all = $false
}

# M3-A1 ownership contract remains: SpawnThing is the only built-in owner observer.
# M3-A3 intentionally adds its recovery adapter later in the lifecycle.
try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $registryType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepRegistry", $true)
    $staticFlags = [System.Reflection.BindingFlags]::Static -bor [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic
    $instanceFlags = [System.Reflection.BindingFlags]::Instance -bor [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic
    $registry = $registryType.GetProperty("Default", $staticFlags).GetValue($null, $null)
    $registrations = $registryType.GetProperty("Registrations", $instanceFlags).GetValue($registry, $null)
    $observerNames = @()
    foreach ($registration in $registrations) {
        $observer = $registration.GetType().GetProperty("OwnedResourceObserver", $instanceFlags).GetValue($registration, $null)
        if ($null -ne $observer) {
            $observerNames += [string]$registration.Spec.ElementName
        }
    }
    $spawn = $registryType.GetMethod("Get", $instanceFlags).Invoke($registry, [object[]]@("SpawnThing"))
    $spawnObserver = $spawn.GetType().GetProperty("OwnedResourceObserver", $instanceFlags).GetValue($spawn, $null)
    $spawnRecovery = $spawn.GetType().GetProperty("RecoveryAdapter", $instanceFlags).GetValue($spawn, $null)

    if (($observerNames | Sort-Object) -join "," -eq "SpawnThing" -and
        $spawnObserver.GetType().Name -eq "SpawnThingOwnedResourceObserver" -and
        $spawnRecovery.GetType().Name -eq "SpawnThingRecoveryAdapter") {
        Pass "M3-A1 ownership observer remains uniquely attached to SpawnThing after A3"
    }
    else {
        Fail "ownership registry" "observers=$($observerNames -join ',') observer=$spawnObserver recovery=$spawnRecovery"
    }
}
catch { Fail "ownership registry" $_.Exception.ToString() }

# Direct ledger contract keeps the M3-A1 bookkeeping semantics independent from
# automatic recovery execution.
try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $instanceFlags = [System.Reflection.BindingFlags]::Instance -bor [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic
    $staticFlags = [System.Reflection.BindingFlags]::Static -bor [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic
    $registryType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepRegistry", $true)
    $ledgerType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.MutationLedger", $true)
    $phaseType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanPhase", $true)
    $registry = $registryType.GetProperty("Default", $staticFlags).GetValue($null, $null)
    $spawn = $registryType.GetMethod("Get", $instanceFlags).Invoke($registry, [object[]]@("SpawnThing"))
    $ledger = [Activator]::CreateInstance($ledgerType, $instanceFlags, $null, [object[]]@("M3A1.DirectLedger"), $null)
    $act = [Enum]::Parse($phaseType, "Act")
    $record = $ledgerType.GetMethod("BeginStep", $instanceFlags).Invoke($ledger, [object[]]@($act, 1, $spawn))
    $owned = $ledgerType.GetMethod("RecordOwnedResource", $instanceFlags, $null, [Type[]]@(
        $record.GetType(), [string], [string]), $null).Invoke($ledger, [object[]]@($record, "Thing_Steel1", "Thing"))

    if ($ledger.OwnedResources.Count -eq 1 -and
        $record.OwnedResources.Count -eq 1 -and
        $owned.StableId -eq "Thing_Steel1" -and
        $owned.ResourceKind -eq "Thing" -and
        $owned.CreatedByElement -eq "SpawnThing" -and
        $owned.CreatedInPhase.ToString() -eq "Act" -and
        [int]$owned.CreatedByStepIndex -eq 1 -and
        $owned.RecoveryStatus.ToString() -eq "NotAttempted") {
        Pass "M3-A1 stable ownership record links to exact creator mutation"
    }
    else {
        Fail "direct ownership record" "ownedCount=$($ledger.OwnedResources.Count) recordOwned=$($record.OwnedResources.Count)"
    }
}
catch { Fail "direct ownership record" $_.Exception.ToString() }

# Fail-closed observer behavior is retained: a semantic success shape without a
# stable thingId may never fabricate an ownership record.
try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $observerType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.Steps.SpawnThingOwnedResourceObserver", $true)
    $jsonType = $assembly.GetType("RimWorldAutoTestHarness.Controller.Bridge.JsonObject", $true)
    $observer = [Activator]::CreateInstance($observerType, $true)
    $payload = [Activator]::CreateInstance($jsonType, $true)

    # Reuse a fresh direct ledger/record.
    $registryType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepRegistry", $true)
    $ledgerType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.MutationLedger", $true)
    $phaseType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanPhase", $true)
    $staticFlags = [System.Reflection.BindingFlags]::Static -bor [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic
    $instanceFlags = [System.Reflection.BindingFlags]::Instance -bor [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic
    $registry = $registryType.GetProperty("Default", $staticFlags).GetValue($null, $null)
    $spawn = $registryType.GetMethod("Get", $instanceFlags).Invoke($registry, [object[]]@("SpawnThing"))
    $ledger = [Activator]::CreateInstance($ledgerType, $instanceFlags, $null, [object[]]@("M3A1.MissingId"), $null)
    $act = [Enum]::Parse($phaseType, "Act")
    $record = $ledgerType.GetMethod("BeginStep", $instanceFlags).Invoke($ledger, [object[]]@($act, 1, $spawn))

    $threw = $false
    try {
        $observerType.GetMethod("ObserveSuccess").Invoke($observer, [object[]]@($ledger, $record, $payload)) | Out-Null
    }
    catch {
        $root = $_.Exception
        while ($null -ne $root.InnerException) { $root = $root.InnerException }
        if ($root.Message -like "*stable thingId*") { $threw = $true } else { throw }
    }

    if ($threw -and $ledger.OwnedResources.Count -eq 0) {
        Pass "M3-A1 missing stable thingId still fails closed without fabricated ownership"
    }
    else { Fail "missing stable thingId" "threw=$threw owned=$($ledger.OwnedResources.Count)" }
}
catch { Fail "missing stable thingId" $_.Exception.ToString() }

Write-Host "M3-A1 owned-resource smoke: PASS=$passCount FAIL=$failCount"
if (-not $all) { exit 1 }
Write-Host "M3-A1 Owned Resource Ledger: PASS"
exit 0
