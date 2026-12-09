[CmdletBinding()]
param([string]$ControllerExe = "")

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}
if (-not (Test-Path -LiteralPath $ControllerExe)) { throw "Controller executable not found: $ControllerExe" }
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path

$pass = 0
$fail = 0
function Check([string]$Name, [bool]$Expected, [bool]$Actual) {
    if ($Expected -eq $Actual) { Write-Host "[PASS] $Name"; $script:pass++ }
    else { Write-Host "[FAIL] $Name expected=$Expected actual=$Actual"; $script:fail++ }
}
function Unwrap($Value) {
    if ($Value -is [System.Management.Automation.PSObject]) { return $Value.BaseObject }
    $Value
}
function Invoke-Method($Method, $Target, [object[]]$Arguments) {
    $args = [object[]]::new($Arguments.Count)
    for ($i = 0; $i -lt $Arguments.Count; $i++) { $args[$i] = Unwrap $Arguments[$i] }
    Unwrap ($Method.Invoke($Target, $args))
}

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ("rath-b32-policy-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $temp -Force | Out-Null
try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $flags = [System.Reflection.BindingFlags]::Static -bor [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic
    $parser = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanParser", $true)
    $validator = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanValidator", $true)
    $analyzer = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanIsolationAnalyzer", $true)
    $policy = $assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.ExactRecoveryPolicy", $true)

    function Can-Recover([string]$Name, [string]$Xml) {
        $path = Join-Path $temp ($Name + ".xml")
        [System.IO.File]::WriteAllText($path, $Xml, (New-Object System.Text.UTF8Encoding($false)))
        $plan = Invoke-Method ($parser.GetMethod("Parse", $flags)) $null ([object[]]@([string]$path))
        [void](Invoke-Method ($validator.GetMethod("Validate", $flags)) $null ([object[]]@($plan)))
        $analysis = Invoke-Method ($analyzer.GetMethod("Analyze", $flags)) $null ([object[]]@($plan, $null))
        $case = Unwrap $analysis.Cases[0]
        [bool](Invoke-Method ($policy.GetMethod("CanRecover", $flags)) $null ([object[]]@($case)))
    }

    Check "Draft+Pause only is eligible" $true (Can-Recover "supported" @'
<TestPlan version="1"><TestCase id="x"><Act><Pause value="true"/><Draft pawn="Thing_1" value="true"/></Act></TestCase></TestPlan>
'@)
    Check "StepTicks mixed with Draft blocks auto recovery" $false (Can-Recover "ticks" @'
<TestPlan version="1"><TestCase id="x"><Act><StepTicks ticks="1"/></Act><Cleanup><Draft pawn="Thing_1" value="false"/></Cleanup></TestCase></TestPlan>
'@)
    Check "MovePawn mixed with Draft blocks auto recovery" $false (Can-Recover "move" @'
<TestPlan version="1"><TestCase id="x"><Act><MovePawn pawn="Thing_1" x="11" z="10"/></Act><Cleanup><Draft pawn="Thing_1" value="false"/></Cleanup></TestCase></TestPlan>
'@)
    Check "nested GizmoState UI mutation blocks auto recovery" $false (Can-Recover "gizmo-state" @'
<TestPlan version="1"><TestCase id="x"><Act><WaitUntil><GizmoState pawn="Thing_1" label="Draft" exists="true"/></WaitUntil><Draft pawn="Thing_1" value="true"/></Act></TestCase></TestPlan>
'@)
    Check "unknown InvokeGizmo blocks auto recovery" $false (Can-Recover "unknown" @'
<TestPlan version="1"><TestCase id="x"><Act><Draft pawn="Thing_1" value="true"/><InvokeGizmo pawn="Thing_1" label="Draft"/></Act></TestCase></TestPlan>
'@)
}
finally {
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "B3.2 recovery policy smoke: PASS=$pass FAIL=$fail"
if ($fail -ne 0) { exit 1 }
Write-Host "M2.7-B3.2 exact recovery policy smoke: PASS"
exit 0
