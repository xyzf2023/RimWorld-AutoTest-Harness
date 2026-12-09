[CmdletBinding()]
param(
    [string]$RimWorldPath = "D:\steam\steamapps\common\RimWorld",
    [string]$Profile = "default",
    [string]$RepoRoot = "",
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"

$script:RuntimeLog = Join-Path $env:TEMP ("rath-testplan-runtime-" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".log")
trap {
    $_ | Out-String | Set-Content -LiteralPath $script:RuntimeLog -Encoding utf8
    Write-Host ("[TESTPLAN RUNTIME] FATAL: " + $_)
    exit 1
}

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
    $RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $scriptDir ".."))
}

if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $RepoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}

$rimWorldExe = Join-Path $RimWorldPath "RimWorld.exe"
if (-not (Test-Path -LiteralPath $rimWorldExe)) {
    throw "RimWorld.exe was not found at $rimWorldExe"
}

$passPlan = Join-Path $RepoRoot "examples\testplans\basic-pawn-move.xml"
$failPlan = Join-Path $RepoRoot "examples\testplans\intentional-fail.xml"
$results = [ordered]@{}

function Write-Step {
    param([string]$Message)
    Write-Host ("[TESTPLAN RUNTIME] " + $Message)
}

function Invoke-Controller {
    param([string[]]$ArgsList)
    $out = & $ControllerExe @ArgsList 2>&1 | Out-String
    return @{ code = $LASTEXITCODE; out = $out }
}

# ---- Pre-check + static validation before RimWorld ------------------------
$targets = @('RimWorld', 'RimWorldAutoTestHarness.Controller')
$pre = @()
foreach ($name in $targets) {
    $ps = Get-Process -Name $name -ErrorAction SilentlyContinue
    if ($ps) {
        $pre += $ps | ForEach-Object { $_.ProcessName + ":" + $_.Id }
    }
}
if ($pre.Count -gt 0) {
    throw ("Pre-check failed, target processes already running: " + ($pre -join ", "))
}

$valid = Invoke-Controller @("test-plan-validate", "--file", $passPlan)
if ($valid.code -ne 0) {
    Write-Step "FAIL: valid XML did not validate before RimWorld."
    Write-Host $valid.out
    throw "Static validation of the PASS plan failed."
}
$results.staticValidation = [ordered]@{
    passPlan = "PASS"
}
Write-Step "Static validation PASS (before RimWorld)"

$invalidXmlPath = Join-Path $env:TEMP ("rath-invalid-plan-" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".xml")
[System.IO.File]::WriteAllText(
    $invalidXmlPath,
    '<?xml version="1.0"?><TestPlan version="1"><TestCase id="x"><Arrange><FlyPawn/></Arrange></TestCase></TestPlan>',
    (New-Object System.Text.UTF8Encoding($false)))
$invalid = Invoke-Controller @("test-plan-validate", "--file", $invalidXmlPath)
$invalidOk = ($invalid.code -eq 2 -and $invalid.out -match "TestPlanValidationError")
$results.staticValidation.invalidPlan = if ($invalidOk) { "PASS" } else { "FAIL" }
if (-not $invalidOk) {
    throw "Invalid XML was not rejected before RimWorld."
}
Write-Step "Invalid XML rejected before RimWorld"

# ---- Start launcher (keep game alive) -------------------------------------
Write-Step "Starting launcher with -NoAutoExit"
. (Join-Path $RepoRoot 'launcher/lib/HarnessStorage.ps1')
$runsRoot = Get-HarnessRunsRoot
$existingRuns = @(Get-ChildItem -LiteralPath $runsRoot -Directory | ForEach-Object { $_.Name })
$tag = [Guid]::NewGuid().ToString("N").Substring(0, 8)
$launchOut = Join-Path $env:TEMP ("rath-testplan-launcher-" + $tag + ".log")
$launchErr = Join-Path $env:TEMP ("rath-testplan-launcher-err-" + $tag + ".log")

$launcherArgs = @(
    "-NoProfile",
    "-ExecutionPolicy", "Bypass",
    "-File", (Join-Path $RepoRoot "launcher\run-tests.ps1"),
    "-RimWorldPath", $RimWorldPath,
    "-Profile", $Profile,
    "-Case", "Harness.SelfTest.Basic",
    "-NoAutoExit"
)
$launcher = Start-Process -FilePath "powershell.exe" -ArgumentList $launcherArgs -PassThru -WindowStyle Hidden -RedirectStandardOutput $launchOut -RedirectStandardError $launchErr

$runDir = $null
$deadline = (Get-Date).AddSeconds(120)
while ($null -eq $runDir -and (Get-Date) -lt $deadline) {
    $new = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { $_.Name -notin $existingRuns } | Sort-Object CreationTime -Descending | Select-Object -First 1
    if ($null -ne $new) {
        $runDir = $new.FullName
    }
    Start-Sleep -Milliseconds 150
}

$launcher.WaitForExit(180) | Out-Null
if ($null -eq $runDir) {
    throw "Launcher did not create a run directory."
}
$launcherText = ""
if (Test-Path -LiteralPath $launchOut) {
    $launcherText = Get-Content -LiteralPath $launchOut -Raw
}
if ($launcherText -notmatch "Complete\. PASS=1 FAIL=0 ERROR=0") {
    Write-Host $launcherText
    throw "Launcher did not complete the Basic bridge run successfully."
}

$deadline2 = (Get-Date).AddSeconds(60)
$gameAlive = $false
while ((Get-Date) -lt $deadline2) {
    if (Get-Process -Name RimWorld -ErrorAction SilentlyContinue) {
        $gameAlive = $true
        break
    }
    Start-Sleep -Milliseconds 250
}
if (-not $gameAlive) {
    throw "RimWorld was not alive after the launcher completed."
}

$results.runDirectory = $runDir
$results.launcher = "PASS"
Write-Step ("Run directory: " + $runDir)

# ---- Real XML PASS run ----------------------------------------------------
$passRun = Invoke-Controller @("--run-dir", $runDir, "test-plan", "--file", $passPlan)
$passResultPath = Join-Path $runDir "TestPlanResult.json"
$passResult = $null
if (Test-Path -LiteralPath $passResultPath) {
    $passResult = Get-Content -LiteralPath $passResultPath -Raw | ConvertFrom-Json
}
$passOk = $passRun.code -eq 0 -and $null -ne $passResult -and $passResult.summary.pass -eq 1
if (-not $passOk) {
    Write-Step "FAIL: PASS plan did not yield exit 0 + summary.pass=1."
    Write-Host $passRun.out
    if ($passResult) { Write-Host ($passResult | ConvertTo-Json -Compress -Depth 8) }
    throw "PASS plan runtime failed."
}
$results.passPlan = [ordered]@{
    exitCode = $passRun.code
    caseStatus = ([string]@($passResult.cases)[0].status)
    cleanupStatus = ([string]@($passResult.cases)[0].cleanupStatus)
}
Copy-Item -LiteralPath $passResultPath -Destination (Join-Path $runDir "TestPlanResult-pass.json") -Force
Write-Step ("PASS plan: exit=" + $passRun.code + " status=" + $results.passPlan.caseStatus)

# ---- Real XML FAIL run ----------------------------------------------------
$failRun = Invoke-Controller @("--run-dir", $runDir, "test-plan", "--file", $failPlan)
$failResultPath = Join-Path $runDir "TestPlanResult-fail.json"
$failResult = $null
if (Test-Path -LiteralPath $passResultPath) {
    $failResult = Get-Content -LiteralPath $passResultPath -Raw | ConvertFrom-Json
}
$failOk = $failRun.code -eq 1 -and $null -ne $failResult -and $failResult.summary.fail -eq 1
if (-not $failOk) {
    Write-Step "FAIL: intentional-fail plan did not yield exit 1 + summary.fail=1."
    Write-Host $failRun.out
    if ($failResult) { Write-Host ($failResult | ConvertTo-Json -Compress -Depth 8) }
    throw "FAIL plan runtime failed."
}
$results.failPlan = [ordered]@{
    exitCode = $failRun.code
    caseStatus = ([string]@($failResult.cases)[0].status)
    cleanupStatus = ([string]@($failResult.cases)[0].cleanupStatus)
}
Copy-Item -LiteralPath $passResultPath -Destination $failResultPath -Force
Write-Step ("FAIL plan: exit=" + $failRun.code + " status=" + $results.failPlan.caseStatus + " cleanup=" + $results.failPlan.cleanupStatus)

$results | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $runDir "TestPlanRuntimeSummary.json") -Encoding utf8

# ---- Cleanup --------------------------------------------------------------
. (Join-Path $PSScriptRoot 'helpers\owned-smoke-game.ps1')
Close-SmokeRunGame $runDir

Start-Sleep -Milliseconds 800
$left = @()
foreach ($name in $targets) {
    $ps = Get-Process -Name $name -ErrorAction SilentlyContinue
    if ($ps) {
        $left += $ps | ForEach-Object { $_.ProcessName + ":" + $_.Id }
    }
}
if ($left.Count -gt 0) {
    $results.cleanup = "FAIL: " + ($left -join ", ")
    Write-Step ("FAIL: residual processes: " + ($left -join ", "))
    exit 1
}
$results.cleanup = "PASS"

$tokenHits = @()
$token = [IO.File]::ReadAllText((Join-Path $runDir "RuntimeAgentToken.txt")).Trim()
if ($token) {
    Get-ChildItem -LiteralPath $runDir -File | Where-Object { $_.Name -ne "RuntimeAgentToken.txt" } | ForEach-Object {
        $content = Get-Content -LiteralPath $_.FullName -Raw -ErrorAction SilentlyContinue
        if ($content -and $content.Contains($token)) {
            $tokenHits += $_.Name
        }
    }
}
$results.tokenLeakage = $tokenHits.Count
if ($tokenHits.Count -gt 0) {
    Write-Step ("FAIL: token in artifacts: " + ($tokenHits -join ", "))
    exit 1
}

Write-Step "M2.6-A Test Plan runtime scenario PASS"
exit 0
