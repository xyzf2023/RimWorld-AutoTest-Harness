[CmdletBinding()]
param(
    [Alias('ControllerExe')]
    [string]$Controller = (Join-Path $PSScriptRoot '..\bin\controller\RimWorldAutoTestHarness.Controller.exe')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$Controller = (Resolve-Path -LiteralPath $Controller).Path
. (Join-Path $PSScriptRoot '../launcher/lib/HarnessStorage.ps1')
$runs = Get-HarnessRunsRoot
$runId = 'scenario-receipt-offline-' + [guid]::NewGuid().ToString('N')
$root = [IO.Directory]::CreateDirectory((Join-Path $runs $runId)).FullName
$saveName = 'ReceiptFixture'
$saveId = [guid]::NewGuid().ToString('N')
$loadId = [guid]::NewGuid().ToString('N')
$processStartUtc = [Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().ToString('o')
$slotPaths = @{}
foreach ($slot in 'A','B') {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $root $slot)).FullName
    $slotPaths[$slot] = Join-Path $dir ($saveName + '.rws')
    [IO.File]::WriteAllText($slotPaths[$slot], "fixture-$slot|$saveName|Map_0|100|$saveId")
}
$hashA = (Get-FileHash -LiteralPath $slotPaths.A -Algorithm SHA256).Hash
$hashB = (Get-FileHash -LiteralPath $slotPaths.B -Algorithm SHA256).Hash
if ($hashA -eq $hashB) { throw 'A and B fixture digests must differ.' }

$planXml = @'
<TestPlan version="1" observeFramePerformance="false">
  <TestCase id="ReceiptRoundTrip">
    <Arrange><SaveScenario name="ReceiptFixture" captureReceipt="true" result="saved" /></Arrange>
    <Act><StepTicks ticks="3" /><LoadScenario name="ReceiptFixture" expectedReceipt="$saved.receipt" result="loaded" /></Act>
    <Assert>
      <AssertTrue value="$loaded.verified" />
      <AssertEquals actual="$loaded.receipt.sha256" expected="$saved.receipt.sha256" />
    </Assert>
  </TestCase>
</TestPlan>
'@
Write-Host "Offline scenario receipt evidence: $root"
foreach ($mode in 'positive','legacy') {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $root $mode)).FullName
    $xml = $planXml
    if ($mode -eq 'legacy') {
        $xml = $xml.Replace(' captureReceipt="true"', '').Replace(' expectedReceipt="$saved.receipt"', '')
        $xml = $xml.Replace('<AssertEquals actual="$loaded.receipt.sha256" expected="$saved.receipt.sha256" />','')
    }
    $plan = Join-Path $dir 'plan.xml'
    [IO.File]::WriteAllText($plan, $xml)
    $validation = & $Controller 'test-plan-validate' '--file' $plan | Out-String
    [IO.File]::WriteAllText((Join-Path $dir 'validation.json'), $validation)
    if ($LASTEXITCODE -ne 0) { throw "XML validation failed: $plan" }
}

$project = Join-Path $PSScriptRoot 'ScenarioReceiptVerifier/ScenarioReceiptVerifier.csproj'
$outDir = Join-Path $root 'verifier'
& dotnet build $project -c Release --artifacts-path (Join-Path $root 'build') -o $outDir *> (Join-Path $root 'build.log')
if ($LASTEXITCODE -ne 0) { throw "Fixture compilation failed. See $root/build.log." }
$verifier = Join-Path $outDir 'ScenarioReceiptVerifier.exe'

function Test-Receipt([string]$Mode, [string]$Field = '', [string]$Verdict = '') {
    $saved = @{
        operationId = $saveId; saveOperationId = $saveId; runId = $runId; saveName = $saveName
        sha256 = $hashA; byteEvidence = 'writtenSave'; processId = $PID; processStartUtc = $processStartUtc
        gameId = 'Game_1'; mapId = 'Map_0'; ticksGame = 100
    }
    $loaded = $saved.Clone()
    $loaded.operationId = $loadId
    $loaded.byteEvidence = 'lockedScribeInput'
    $loaded.previousGameId = $saved.gameId
    $loaded.gameId = 'Game_2'
    $loaded.callbackGameId = $loaded.gameId
    $loaded.callbackMapId = $saved.mapId
    $loaded.callbackTicksGame = $saved.ticksGame
    $loaded.ticksGame = 101
    $info = @{ ticksGame = 101; state = @{ gameId = 'Game_2'; currentMapId = 'Map_0'; paused = $true; playable = $true } }
    $saveReply = @{ success = $true; receipt = $saved }
    switch ($Mode) {
        'wrong-bytes' { $loaded.sha256 = $hashB }
        'old-game' { $loaded.gameId = $loaded.callbackGameId = $saved.gameId }
        'reused-pid' { $loaded.processStartUtc = [Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().AddDays(-1).ToString('o') }
        'replayed-load' { $loaded.operationId = $saveId }
        'wrong-save-id' { $loaded.saveOperationId = [guid]::NewGuid().ToString('N') }
        'wrong-run' { $loaded.runId = 'different-run' }
        'missing-callback' { $loaded.Remove('callbackGameId') }
        'early-callback' { $loaded.callbackTicksGame = 99 }
        'posthoc' { $loaded.byteEvidence = 'postLoadFile' }
        'stale-observation' { $info.state.gameId = $saved.gameId }
        'missing-save' { $saveReply.Remove('receipt') }
    }
    $loadReply = @{ success = $true; saveName = $saveName; receipt = $loaded }
    $dir = [IO.Directory]::CreateDirectory((Join-Path $root $Mode)).FullName
    $inputs = @{ saveReply = $saveReply; loadReply = $loadReply; finalGameInfo = $info }
    $inputPath = Join-Path $dir 'inputs.json'
    [IO.File]::WriteAllText($inputPath, ($inputs | ConvertTo-Json -Depth 8))
    $output = & $verifier $inputPath $saveName $saveId $loadId
    $exitCode = $LASTEXITCODE
    $observation = $output | ConvertFrom-Json
    $passed = if ($Field) {
        $exitCode -eq 1 -and $observation.field -ceq $Field -and $observation.verdict -ceq $Verdict
    } else {
        $exitCode -eq 0 -and $observation.verdict -ceq 'verified' -and
            $observation.finalSample.gameId -ceq $loaded.gameId
    }
    return [pscustomobject]@{ mode = $Mode; passed = $passed; observation = $observation }
}

$rows = @(
    Test-Receipt 'positive'
    Test-Receipt 'wrong-bytes' 'sha256' 'mismatch'
    Test-Receipt 'old-game' 'gameId' 'mismatch'
    Test-Receipt 'reused-pid' 'processStartUtc' 'mismatch'
    Test-Receipt 'replayed-load' 'operationId' 'mismatch'
    Test-Receipt 'wrong-save-id' 'saveOperationId' 'mismatch'
    Test-Receipt 'wrong-run' 'runId' 'mismatch'
    Test-Receipt 'missing-callback' 'callbackGameId' 'insufficient'
    Test-Receipt 'early-callback' 'callbackTicksGame' 'mismatch'
    Test-Receipt 'posthoc' 'byteEvidence' 'mismatch'
    Test-Receipt 'stale-observation' 'gameId' 'mismatch'
    Test-Receipt 'missing-save' 'receipt' 'insufficient'
)
$evidence = @{
    source = 'offline-controller-verifier'; controller = $Controller
    controllerSha256 = (Get-FileHash -LiteralPath $Controller -Algorithm SHA256).Hash
    verifierSha256 = (Get-FileHash -LiteralPath $verifier -Algorithm SHA256).Hash
    validatedXmlModes = @('positive','legacy'); cases = $rows
}
[IO.File]::WriteAllText((Join-Path $root 'summary.json'), ($evidence | ConvertTo-Json -Depth 6))
$rows | Format-Table mode, passed, observation -Wrap -AutoSize
if (@($rows | Where-Object { -not $_.passed }).Count) { exit 1 }
exit 0
