[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$File,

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
if (-not (Test-Path -LiteralPath $File)) {
    throw "TestPlan file not found: $File"
}

$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path
$File = (Resolve-Path -LiteralPath $File).Path

function Get-RootException([System.Exception]$Exception) {
    $root = $Exception
    while ($null -ne $root.InnerException) { $root = $root.InnerException }
    $root
}

function Get-BaseObject($Value) {
    if ($null -eq $Value) { return $null }
    return $Value.PSObject.BaseObject
}

try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $flags = [System.Reflection.BindingFlags]::Static -bor `
             [System.Reflection.BindingFlags]::Public -bor `
             [System.Reflection.BindingFlags]::NonPublic

    $parserType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanParser", $true)
    $validatorType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanValidator", $true)
    $analyzerType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanIsolationAnalyzer", $true)

    # PowerShell may wrap arguments passed through @(... ) as PSObject before
    # MethodInfo.Invoke sees them. Build strongly typed object[] arrays explicitly
    # so internal C# method signatures receive the real CLR values.
    $parseArgs = New-Object object[] 1
    $parseArgs[0] = [string]$File
    $plan = $parserType.GetMethod("Parse", $flags).Invoke($null, $parseArgs)
    $planObject = Get-BaseObject $plan

    $validateArgs = New-Object object[] 1
    $validateArgs[0] = $planObject
    [void]$validatorType.GetMethod("Validate", $flags).Invoke($null, $validateArgs)

    $analyzeArgs = New-Object object[] 2
    $analyzeArgs[0] = $planObject
    $analyzeArgs[1] = $null
    $analysis = $analyzerType.GetMethod("Analyze", $flags).Invoke($null, $analyzeArgs)
    $analysisObject = Get-BaseObject $analysis

    $analysisJsonObject = $analysisObject.GetType().GetMethod("ToJsonObject").Invoke($analysisObject, [object[]]@())
    $analysisJsonObject = Get-BaseObject $analysisJsonObject
    $analysisJson = $analysisJsonObject.GetType().GetMethod("ToJsonString").Invoke($analysisJsonObject, [object[]]@())
    $payload = ([string]$analysisJson) | ConvertFrom-Json

    [ordered]@{
        ok = $true
        command = "test-plan-isolation"
        source = $payload.source
        summary = $payload.summary
        cases = $payload.cases
    } | ConvertTo-Json -Compress -Depth 30
    exit 0
}
catch {
    $root = Get-RootException $_.Exception
    [ordered]@{
        ok = $false
        command = "test-plan-isolation"
        errorKind = $root.GetType().Name
        message = $root.Message
    } | ConvertTo-Json -Compress -Depth 10
    exit 2
}
