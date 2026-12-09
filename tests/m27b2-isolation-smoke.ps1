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
function Pass([string]$Name) { Write-Host "[PASS] $Name" }
function Fail([string]$Name, [string]$Message) {
    Write-Host "[FAIL] $Name"
    Write-Host "  $Message"
    $script:all = $false
}
function Get-RootException([System.Exception]$Exception) {
    $root = $Exception
    while ($null -ne $root.InnerException) { $root = $root.InnerException }
    $root
}
function Get-BaseObject($Value) {
    if ($null -eq $Value) { return $null }
    return $Value.PSObject.BaseObject
}
function Has-EnumFlag($Value, [string]$Name) {
    $flag = [System.Enum]::Parse($Value.GetType(), $Name)
    $Value.HasFlag($flag)
}
function Get-Case($Cases, [string]$Id) {
    foreach ($case in $Cases) {
        if ([string]$case.CaseId -eq $Id) { return $case }
    }
    return $null
}
function Get-Phase($Case, [string]$Name) {
    foreach ($phase in $Case.Phases) {
        if ($phase.Phase.ToString() -eq $Name) { return $phase }
    }
    return $null
}

$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("rath-m27b2-isolation-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
$planPath = Join-Path $tempDir "m27b2-isolation.xml"

$xml = @'
<?xml version="1.0" encoding="utf-8"?>
<TestPlan version="1">
  <TestCase id="PureRead">
    <Arrange>
      <EnsureGameReady />
      <FindPawn first="true" result="pawn" />
    </Arrange>
    <Act><SnapshotPawn pawn="$pawn" result="snap" /></Act>
    <Assert><AssertFalse value="$snap.dead" /></Assert>
    <Cleanup />
  </TestCase>

  <TestCase id="DraftCleanupNotProof">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act><Draft pawn="$pawn" value="true" /></Act>
    <Assert />
    <Cleanup><Draft pawn="$pawn" value="false" /></Cleanup>
  </TestCase>

  <TestCase id="TickStrong">
    <Arrange />
    <Act><StepTicks ticks="60" /></Act>
    <Assert />
    <Cleanup />
  </TestCase>

  <TestCase id="DynamicUnknown">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act><InvokeGizmo pawn="$pawn" label="Draft" /></Act>
    <Assert />
    <Cleanup />
  </TestCase>

  <TestCase id="SpawnStrong">
    <Arrange><SpawnThing defName="Steel" x="10" z="10" result="thing" /></Arrange>
    <Act />
    <Assert />
    <Cleanup />
  </TestCase>

  <TestCase id="NestedGizmoObservation">
    <Arrange><FindPawn first="true" result="pawn" /></Arrange>
    <Act>
      <WaitUntil timeoutSeconds="2" pollMilliseconds="50">
        <GizmoState pawn="$pawn" label="Draft" exists="true" />
      </WaitUntil>
    </Act>
    <Assert />
    <Cleanup />
  </TestCase>

  <TestCase id="LoadResetsEarlierMutation">
    <Arrange />
    <Act><StepTicks ticks="60" /></Act>
    <Assert />
    <Cleanup><LoadScenario name="RATH_M27B2_BASELINE" /></Cleanup>
  </TestCase>

  <TestCase id="ExternalArtifact">
    <Arrange />
    <Act><SaveScenario name="RATH_M27B2_SAVE" /></Act>
    <Assert />
    <Cleanup />
  </TestCase>

  <TestCase id="ExternalArtifactSurvivesLoad">
    <Arrange />
    <Act><SaveScenario name="RATH_M27B2_EXTERNAL" /></Act>
    <Assert />
    <Cleanup><LoadScenario name="RATH_M27B2_BASELINE" /></Cleanup>
  </TestCase>
</TestPlan>
'@
[System.IO.File]::WriteAllText($planPath, $xml, (New-Object System.Text.UTF8Encoding($false)))

try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $staticFlags = [System.Reflection.BindingFlags]::Static -bor `
                   [System.Reflection.BindingFlags]::Public -bor `
                   [System.Reflection.BindingFlags]::NonPublic

    $parserType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanParser", $true)
    $validatorType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanValidator", $true)
    $analyzerType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanIsolationAnalyzer", $true)

    # Build explicit CLR argument arrays. PowerShell may otherwise wrap values from
    # @(... ) as PSObject before MethodInfo.Invoke performs parameter checks.
    $parseArgs = New-Object object[] 1
    $parseArgs[0] = [string]$planPath
    $plan = $parserType.GetMethod("Parse", $staticFlags).Invoke($null, $parseArgs)
    $planObject = Get-BaseObject $plan

    $validateArgs = New-Object object[] 1
    $validateArgs[0] = $planObject
    [void]$validatorType.GetMethod("Validate", $staticFlags).Invoke($null, $validateArgs)

    $analyzeArgs = New-Object object[] 2
    $analyzeArgs[0] = $planObject
    $analyzeArgs[1] = $null
    $analysis = $analyzerType.GetMethod("Analyze", $staticFlags).Invoke($null, $analyzeArgs)
    $analysis = Get-BaseObject $analysis
    $cases = $analysis.Cases

    if ($cases.Count -eq 9) { Pass "analyzer returns all 9 cases" }
    else { Fail "case count" "expected=9 actual=$($cases.Count)" }

    $pure = Get-Case $cases "PureRead"
    if ($null -ne $pure -and
        $pure.Requirement.ToString() -eq "None" -and
        $pure.EffectiveMutationNodeCount -eq 0 -and
        $pure.MayEstablishBaselineCount -eq 1) {
        Pass "pure-read case remains shareable while reporting EnsureGameReady boundary"
    }
    else { Fail "PureRead" "expected None / zero effective mutations / one MayEstablishBaseline" }

    $draft = Get-Case $cases "DraftCleanupNotProof"
    if ($null -ne $draft -and
        $draft.Requirement.ToString() -eq "RecoveryProofRequired" -and
        (Has-EnumFlag $draft.EffectiveDomains "Pawn") -and
        $draft.AllEffectiveMutationsHaveRecovery) {
        Pass "explicit Draft(false) cleanup is not mistaken for proven rollback"
    }
    else { Fail "Draft cleanup analysis" "expected RecoveryProofRequired with Pawn mutation" }

    $tick = Get-Case $cases "TickStrong"
    if ($null -ne $tick -and
        $tick.Requirement.ToString() -eq "StrongIsolationRequired" -and
        (Has-EnumFlag $tick.EffectiveDomains "GameTime") -and
        $tick.EffectiveResidueRisk.ToString() -eq "High") {
        Pass "tick advancement requires strong isolation"
    }
    else { Fail "TickStrong" "expected StrongIsolationRequired / GameTime / High" }

    $dynamic = Get-Case $cases "DynamicUnknown"
    if ($null -ne $dynamic -and
        $dynamic.Requirement.ToString() -eq "StrongIsolationRequired" -and
        $dynamic.HasUnknown -and
        (Has-EnumFlag $dynamic.EffectiveDomains "Unknown")) {
        Pass "dynamic player action remains fail-safe Unknown"
    }
    else { Fail "DynamicUnknown" "expected StrongIsolationRequired with Unknown" }

    $spawn = Get-Case $cases "SpawnStrong"
    if ($null -ne $spawn -and
        $spawn.Requirement.ToString() -eq "StrongIsolationRequired" -and
        $spawn.MayEstablishBaselineCount -eq 0 -and
        (Has-EnumFlag $spawn.EffectiveDomains "Thing") -and
        (Has-EnumFlag $spawn.EffectiveDomains "Map")) {
        Pass "SpawnThing is fixture mutation, not a baseline boundary"
    }
    else { Fail "SpawnStrong" "expected Thing+Map strong mutation with no baseline-boundary claim" }

    $nested = Get-Case $cases "NestedGizmoObservation"
    $nestedAct = if ($null -ne $nested) { Get-Phase $nested "Act" } else { $null }
    if ($null -ne $nested -and $null -ne $nestedAct -and
        $nested.Requirement.ToString() -eq "RecoveryProofRequired" -and
        (Has-EnumFlag $nested.EffectiveDomains "Ui") -and
        (Has-EnumFlag $nestedAct.Domains "Ui")) {
        Pass "nested WaitUntil predicate metadata participates in isolation analysis"
    }
    else { Fail "NestedGizmoObservation" "WaitUntil/GizmoState must expose child Ui mutation" }

    $load = Get-Case $cases "LoadResetsEarlierMutation"
    $loadAct = if ($null -ne $load) { Get-Phase $load "Act" } else { $null }
    if ($null -ne $load -and $null -ne $loadAct -and
        $load.Requirement.ToString() -eq "None" -and
        $load.BaselineReplacementCount -eq 1 -and
        $load.EffectiveMutationNodeCount -eq 0 -and
        $loadAct.ResidueRisk.ToString() -eq "High") {
        Pass "LoadScenario boundary clears earlier effective game mutation without hiding raw phase risk"
    }
    else { Fail "LoadResetsEarlierMutation" "expected final None after one replacement while Act remains High" }

    $external = Get-Case $cases "ExternalArtifact"
    if ($null -ne $external -and
        $external.Requirement.ToString() -eq "StrongIsolationRequired" -and
        (Has-EnumFlag $external.EffectiveDomains "ExternalEnvironment") -and
        -not $external.AllEffectiveMutationsHaveRecovery) {
        Pass "unmanaged external artifact is not treated as cheap shared-session cleanup"
    }
    else { Fail "ExternalArtifact" "expected strong isolation concern for save artifact without recovery" }

    $externalAfterLoad = Get-Case $cases "ExternalArtifactSurvivesLoad"
    if ($null -ne $externalAfterLoad -and
        $externalAfterLoad.Requirement.ToString() -eq "StrongIsolationRequired" -and
        $externalAfterLoad.BaselineReplacementCount -eq 1 -and
        (Has-EnumFlag $externalAfterLoad.EffectiveDomains "ExternalEnvironment") -and
        -not $externalAfterLoad.AllEffectiveMutationsHaveRecovery) {
        Pass "LoadScenario does not erase external-environment residue"
    }
    else { Fail "ExternalArtifactSurvivesLoad" "expected ExternalEnvironment to survive ReplacesBaseline" }
}
catch {
    $root = Get-RootException $_.Exception
    Fail "M2.7-B2 isolation analysis" $root.ToString()
}
finally {
    Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $all) { exit 1 }
Write-Host "M2.7-B2 isolation analysis smoke: PASS"
exit 0
