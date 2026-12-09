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

$all = $true
$passCount = 0
$failCount = 0
function Pass([string]$Name) {
    Write-Host "[PASS] $Name"
    $script:passCount++
}
function Fail([string]$Name, [string]$Message) {
    Write-Host "[FAIL] $Name"
    Write-Host "  $Message"
    $script:all = $false
    $script:failCount++
}
function Unwrap($Value) {
    if ($Value -is [System.Management.Automation.PSObject]) { return $Value.BaseObject }
    return $Value
}
function Invoke-Method($Method, $Target, [object[]]$Arguments) {
    $args = [object[]]::new($Arguments.Count)
    for ($i = 0; $i -lt $Arguments.Count; $i++) { $args[$i] = Unwrap $Arguments[$i] }
    return Unwrap ($Method.Invoke($Target, $args))
}
function Set-InternalProperty($Object, [string]$Name, $Value, $Flags) {
    $property = $Object.GetType().GetProperty($Name, $Flags)
    $property.SetValue($Object, (Unwrap $Value), $null)
}

$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("rath-m27b41-decision-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $staticFlags = [System.Reflection.BindingFlags]::Static -bor `
                   [System.Reflection.BindingFlags]::Public -bor `
                   [System.Reflection.BindingFlags]::NonPublic
    $instanceFlags = [System.Reflection.BindingFlags]::Instance -bor `
                     [System.Reflection.BindingFlags]::Public -bor `
                     [System.Reflection.BindingFlags]::NonPublic

    $parserType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanParser", $true)
    $validatorType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanValidator", $true)
    $analyzerType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanIsolationAnalyzer", $true)
    $runtimeType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanCaseIsolationRuntimeResult", $true)
    $recoveryStatusType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.RecoveryStatus", $true)
    $plannerType = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.IsolationDecisionPlanner", $true)
    $decideMethod = $plannerType.GetMethod("Decide", $staticFlags)

    function Analyze-Xml([string]$Name, [string]$Xml) {
        $path = Join-Path $tempDir ($Name + ".xml")
        [System.IO.File]::WriteAllText($path, $Xml, (New-Object System.Text.UTF8Encoding($false)))
        $plan = Invoke-Method ($parserType.GetMethod("Parse", $staticFlags)) $null ([object[]]@([string]$path))
        [void](Invoke-Method ($validatorType.GetMethod("Validate", $staticFlags)) $null ([object[]]@($plan)))
        $analysis = Invoke-Method ($analyzerType.GetMethod("Analyze", $staticFlags)) $null ([object[]]@($plan, $null))
        return Unwrap $analysis.Cases[0]
    }

    function New-Runtime($StaticAnalysis, [string]$RecoveryStatus, [bool]$Trusted) {
        $runtime = [System.Activator]::CreateInstance($runtimeType, $true)
        Set-InternalProperty $runtime "StaticRequirement" $StaticAnalysis.Requirement $instanceFlags
        Set-InternalProperty $runtime "RecoveryStatus" ([System.Enum]::Parse($recoveryStatusType, $RecoveryStatus)) $instanceFlags
        Set-InternalProperty $runtime "TrustedAfterCase" $Trusted $instanceFlags
        Set-InternalProperty $runtime "CurrentEpoch" 0 $instanceFlags
        Set-InternalProperty $runtime "LedgerCoverage" "ExecutableStepsOnly" $instanceFlags
        Set-InternalProperty $runtime "ExactRecoveryCoverage" "Draft,Pause" $instanceFlags
        return $runtime
    }

    function Decide($StaticAnalysis, $Runtime, [string]$CaseStatus, [string]$CleanupStatus) {
        return Invoke-Method $decideMethod $null ([object[]]@($StaticAnalysis, $Runtime, $CaseStatus, $CleanupStatus))
    }

    function Assert-Decision(
        [string]$Name,
        $Decision,
        [string]$ExpectedKind,
        [string]$ExpectedReason) {
        if ($Decision.Kind.ToString() -eq $ExpectedKind -and
            $Decision.Reason.ToString() -eq $ExpectedReason) {
            Pass $Name
        }
        else {
            Fail $Name ("expected=" + $ExpectedKind + "/" + $ExpectedReason +
                " actual=" + $Decision.Kind + "/" + $Decision.Reason)
        }
    }

    $none = Analyze-Xml "none" @'
<TestPlan version="1">
  <TestCase id="None">
    <Arrange><EnsureGameReady /></Arrange>
    <Assert><AssertTrue value="true" /></Assert>
  </TestCase>
</TestPlan>
'@

    $recovery = Analyze-Xml "recovery" @'
<TestPlan version="1">
  <TestCase id="Recovery">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act><Draft pawn="$pawn" value="true" /></Act>
  </TestCase>
</TestPlan>
'@

    $strong = Analyze-Xml "strong" @'
<TestPlan version="1">
  <TestCase id="Strong">
    <Act><StepTicks ticks="60" /></Act>
  </TestCase>
</TestPlan>
'@

    if ($none.Requirement.ToString() -eq "None" -and
        $recovery.Requirement.ToString() -eq "RecoveryProofRequired" -and
        $strong.Requirement.ToString() -eq "StrongIsolationRequired") {
        Pass "B2 fixtures cover None / RecoveryProofRequired / StrongIsolationRequired"
    }
    else {
        Fail "B2 fixture requirements" ("none=$($none.Requirement) recovery=$($recovery.Requirement) strong=$($strong.Requirement)")
    }

    Assert-Decision "None + trusted runtime continues same session" `
        (Decide $none (New-Runtime $none "NotRequired" $true) "PASS" "PASS") `
        "ContinueSameSession" "StaticNoIsolationRequired"

    Assert-Decision "RecoveryProofRequired + Proven continues same session" `
        (Decide $recovery (New-Runtime $recovery "Proven" $true) "PASS" "PASS") `
        "ContinueSameSession" "RecoveryProven"

    Assert-Decision "business ERROR does not override proven isolation trust" `
        (Decide $recovery (New-Runtime $recovery "Proven" $true) "ERROR" "PASS") `
        "ContinueSameSession" "RecoveryProven"

    Assert-Decision "RecoveryProofRequired without proof requires strong isolation" `
        (Decide $recovery (New-Runtime $recovery "NotAttempted" $false) "PASS" "PASS") `
        "RequireStrongIsolation" "RecoveryNotProven"

    Assert-Decision "failed recovery requires strong isolation" `
        (Decide $recovery (New-Runtime $recovery "Failed" $false) "ERROR" "PASS") `
        "RequireStrongIsolation" "RecoveryNotProven"

    Assert-Decision "static StrongIsolationRequired cannot be overridden by optimistic runtime evidence" `
        (Decide $strong (New-Runtime $strong "Proven" $true) "PASS" "PASS") `
        "RequireStrongIsolation" "StaticStrongIsolationRequired"

    Assert-Decision "static Strong reason is stable even without runtime evidence" `
        (Decide $strong $null "PASS" "PASS") `
        "RequireStrongIsolation" "StaticStrongIsolationRequired"

    Assert-Decision "static None with runtime untrusted still requires strong isolation" `
        (Decide $none (New-Runtime $none "NotRequired" $false) "PASS" "PASS") `
        "RequireStrongIsolation" "RuntimeIsolationUntrusted"

    Assert-Decision "missing runtime evidence fails safe to strong isolation" `
        (Decide $none $null "PASS" "PASS") `
        "RequireStrongIsolation" "MissingRuntimeIsolationEvidence"

    Assert-Decision "runtime evidence from different static requirement is rejected" `
        (Decide $none (New-Runtime $recovery "Proven" $true) "PASS" "PASS") `
        "RequireStrongIsolation" "RuntimeEvidenceInconsistent"

    Assert-Decision "trusted plus failed recovery is rejected as inconsistent" `
        (Decide $none (New-Runtime $none "Failed" $true) "PASS" "PASS") `
        "RequireStrongIsolation" "RuntimeEvidenceInconsistent"

    Assert-Decision "Cleanup ERROR always aborts untrusted environment" `
        (Decide $recovery (New-Runtime $recovery "Proven" $true) "ERROR" "ERROR") `
        "AbortUntrusted" "CleanupFailed"

    Assert-Decision "invalid Cleanup terminal state aborts fail-safe" `
        (Decide $none (New-Runtime $none "NotRequired" $true) "PASS" "UNKNOWN") `
        "AbortUntrusted" "InvalidCleanupStatus"

    $jsonDecision = Decide $recovery (New-Runtime $recovery "Proven" $true) "PASS" "PASS"
    $jsonObject = Invoke-Method ($jsonDecision.GetType().GetMethod("ToJsonObject", $instanceFlags)) $jsonDecision ([object[]]@())
    $json = Invoke-Method ($jsonObject.GetType().GetMethod("ToJsonString", $instanceFlags)) $jsonObject ([object[]]@())
    $payload = $json | ConvertFrom-Json
    if ($payload.kind -eq "ContinueSameSession" -and
        $payload.reason -eq "RecoveryProven" -and
        $payload.staticRequirement -eq "RecoveryProofRequired" -and
        $payload.runtimeRecoveryStatus -eq "Proven" -and
        $payload.runtimeTrustedAfterCase -eq $true) {
        Pass "decision JSON preserves policy evidence"
    }
    else { Fail "decision JSON" "unexpected payload: $json" }
}
catch {
    Fail "M2.7-B4.1 isolation decision contract" $_.Exception.ToString()
}
finally {
    Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "B4.1 isolation decision smoke: PASS=$passCount FAIL=$failCount"
if (-not $all) { exit 1 }
Write-Host "M2.7-B4.1 isolation decision contract smoke: PASS"
exit 0
