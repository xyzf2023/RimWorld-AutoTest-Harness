[CmdletBinding()]
param(
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}

function Invoke-Validate {
    param([string]$Name, [string]$Path, [bool]$ExpectPass)
    $output = & $ControllerExe "test-plan-validate" "--file" $Path 2>&1 | Out-String
    $code = $LASTEXITCODE
    $json = $null
    try { $json = $output | ConvertFrom-Json } catch { }
    $pass = if ($ExpectPass) {
        $code -eq 0 -and $null -ne $json -and $json.ok
    } else {
        $code -eq 2 -and $null -ne $json -and $json.errorKind -eq "TestPlanValidationError"
    }
    if (-not $pass) {
        Write-Host "[FAIL] $Name exit=$code"
        Write-Host $output.Trim()
        return $false
    }
    Write-Host "[PASS] $Name"
    return $true
}

$all = $true
$all = (Invoke-Validate "M2.6-C valid example" (Join-Path $repoRoot "examples\testplans\m26c-interactions.xml") $true) -and $all
$all = (Invoke-Validate "M2.6-D valid example with Wait result dataflow" (Join-Path $repoRoot "examples\testplans\m26d-generalized-wait.xml") $true) -and $all

$temp = Join-Path $env:TEMP ("rath-m26cd-validator-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $temp -Force | Out-Null
try {
    $invalid = @{
        "gizmo-two-selectors" = @'
<TestPlan version="1"><TestCase id="bad"><Act><InvokeGizmo gizmo="g1" label="Draft" /></Act></TestCase></TestPlan>
'@
        "floatmenu-no-selector" = @'
<TestPlan version="1"><TestCase id="bad"><Act><ChooseFloatMenuOption /></Act></TestCase></TestPlan>
'@
        "predicate-top-level" = @'
<TestPlan version="1"><TestCase id="bad"><Act><GameTicksAtLeast ticks="100" /></Act></TestCase></TestPlan>
'@
        "watchdog-over-timeout" = @'
<TestPlan version="1"><TestCase id="bad"><Act><WaitUntil timeoutSeconds="5" tickWatchdogSeconds="6"><GameTicksAtLeast ticks="100" /></WaitUntil></Act></TestCase></TestPlan>
'@
        "probe-shape" = @'
<TestPlan version="1"><TestCase id="bad"><Act><WaitUntil><ProbeEquals root="comp" thing="Thing_1" path="StoredEnergy" policy="Core" expected="0" /></WaitUntil></Act></TestCase></TestPlan>
'@
        "assert-result-forbidden" = @'
<TestPlan version="1"><TestCase id="bad"><Assert><AssertTrue value="true" result="shouldFail" /></Assert></TestCase></TestPlan>
'@
    }

    foreach ($name in $invalid.Keys) {
        $path = Join-Path $temp ($name + ".xml")
        [System.IO.File]::WriteAllText($path, $invalid[$name], (New-Object System.Text.UTF8Encoding($false)))
        $all = (Invoke-Validate $name $path $false) -and $all
    }
}
finally {
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $all) { exit 1 }
Write-Host "M2.6-C/D validator smoke: PASS"
exit 0
