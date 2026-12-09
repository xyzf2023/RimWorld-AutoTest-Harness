#requires -Version 7
param(
    [string]$ControllerExe = (Join-Path $PSScriptRoot '..\bin\controller\RimWorldAutoTestHarness.Controller.exe'),
    [string]$Output = (Join-Path $PSScriptRoot '..\runs')
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$assembly = [Reflection.Assembly]::LoadFrom($exe)
$ns = 'RimWorldAutoTestHarness.Controller'
$json = $assembly.GetType("$ns.Bridge.JsonValue", $true)
$verifier = $assembly.GetType("$ns.Semantics.MapTargeterEvidence", $true)
$parser = $assembly.GetType("$ns.TestPlans.TestPlanParser", $true)
$validator = $assembly.GetType("$ns.TestPlans.TestPlanValidator", $true)
$flags = [Reflection.BindingFlags]'NonPublic,Public,Static'
$click = $verifier.GetMethod('VerifyClick', $flags)
$cancel = $verifier.GetMethod('VerifyCancel', $flags)
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('map-targeter-' + [guid]::NewGuid().ToString('N')))).FullName
$cases = [Collections.Generic.List[object]]::new()
. (Join-Path $PSScriptRoot 'helpers/map-targeter-samples.ps1')

function ConvertTo-ControllerJson($Value) {
    $json::Parse((ConvertTo-Json -InputObject $Value -Compress -Depth 10)).AsObject()
}

function Test-TargeterCase([string]$Name, [string]$Expected, [scriptblock]$Run) {
    try {
        $observed = & $Run
        $matched = $Expected -ceq 'pass'
    } catch {
        $err = $_.Exception.GetBaseException()
        $observed = [ordered]@{ type=$err.GetType().Name; message=$err.Message }
        if ($err.PSObject.Properties['Kind']) { $observed.kind = [string]$err.Kind }
        $matched = $Expected -cne 'pass' -and $observed.type -ceq $Expected
    }
    $cases.Add([ordered]@{ name=$Name; expected=$Expected; matched=$matched; observed=$observed })
    if (!$matched) { Write-Host "[FAIL] $Name $($observed | ConvertTo-Json -Compress -Depth 5)" }
}

function Test-Click([string]$Name, [string]$Expected, [string]$Shape, [scriptblock]$Change) {
    $x = 11
    $z = 22
    $entityId = $null
    if ($Shape -eq 'entity') {
        $x = $null
        $z = $null
        $entityId = 'Thing_42'
    }
    $accepted = $Shape -ne 'rejected'
    $afterSession = switch ($Shape) {
        continued { 'stage-2' }
        rejected { 'stage-1' }
        default { $null }
    }
    $owner = if ($null -eq $afterSession) { 'none' } else { 'map' }
    $before = New-MapTargeterSampleState map 'stage-1'
    $after = New-MapTargeterSampleState $owner $afterSession
    $receipt = New-MapTargeterSampleClick $x $z $entityId $accepted $afterSession
    if ($Change) { . $Change }
    Test-TargeterCase $Name $Expected {
        $argsForVerifier = @(
            (ConvertTo-ControllerJson $before), (ConvertTo-ControllerJson $receipt), (ConvertTo-ControllerJson $after),
            'Map_11', 'stage-1', $x, $z, $entityId, $accepted
        )
        $verified = $click.Invoke($null, $argsForVerifier).ToJsonString() | ConvertFrom-Json -AsHashtable
        if ($verified.success -ne $true -or $verified.accepted -ne $accepted -or
            $verified.continuesTargeting -ne ($null -ne $afterSession) -or $verified.actionEffectVerified -ne $false) {
            throw "Successful verifier result lost acceptance, continuation or effect scope."
        }
        [ordered]@{ accepted=$verified.accepted; continues=$verified.continuesTargeting; effectVerified=$verified.actionEffectVerified }
    }
}

function Test-Cancel([string]$Name, [string]$Expected, [scriptblock]$Change) {
    $before = New-MapTargeterSampleState map 'stage-1'
    $after = New-MapTargeterSampleState none $null
    $receipt = New-MapTargeterSampleCancel
    if ($Change) { . $Change }
    Test-TargeterCase $Name $Expected {
        $argsForVerifier = @((ConvertTo-ControllerJson $before), (ConvertTo-ControllerJson $receipt), (ConvertTo-ControllerJson $after))
        $verified = $cancel.Invoke($null, $argsForVerifier).ToJsonString() | ConvertFrom-Json -AsHashtable
        if ($verified.success -ne $true -or $verified.changed -ne $true) { throw 'Missing cancel transition.' }
        [ordered]@{changed=$verified.changed; afterActive=$verified.after.anyTargeting}
    }
}

$errorType = 'SemanticException'
Test-Click cell-finished pass cell
Test-Click exact-entity-finished pass entity
Test-Click entered-next-stage pass continued
Test-Click consumed-validation-rejection pass rejected
Test-Click wrong-map $errorType cell { $before.mapId = 'Map_22' }
Test-Click another-game-reused-map-id $errorType cell { $after.gameId = 'reloaded-game' }
Test-Click failed-readback-with-inactive-flags $errorType cell { $after.success = $false }
Test-Click world-owner-replaced-finished-session $errorType cell { $after = New-MapTargeterSampleState world $null }
Test-Click stale-session $errorType cell { $before.sessionId = 'replacement' }
Test-Click inactive-targeter $errorType cell { $before = New-MapTargeterSampleState none $null }
Test-Click world-owner $errorType cell { $before = New-MapTargeterSampleState world $null }
Test-Click overlapping-owners $errorType cell { $before.worldTargeting = $true }
Test-Click wrong-actual-cell $errorType cell { $receipt.actualZ++ }
Test-Click same-cell-neighbour $errorType entity { $receipt.actualEntityId = 'Thing_43' }
Test-Click occupied-cell-resolved-as-thing $errorType cell { $receipt.actualEntityId = 'Thing_43' }
Test-Click consumed-with-failed-validation $errorType cell { $receipt.validationPassed = $false }
Test-Click validated-without-consumption $errorType cell { $receipt.inputConsumed = $false }
Test-Click validation-passed-without-branch-return $errorType cell { $receipt.completedBranch = $false }
Test-Click unsupported-evidence-cannot-pass-as-rejection $errorType rejected { $receipt.Remove('validationPassed') }
Test-Click forged-business-effect $errorType cell { $receipt.actionEffectVerified = $true }
Test-Click dispatch-only-then-inactive $errorType cell { $receipt = @{success=$true; command='click_map_target_cell'} }
Test-Click reused-session-as-next-stage $errorType continued { $after.sessionId = $receipt.afterSessionId = 'stage-1' }
Test-Click post-read-different-session $errorType continued { $after.sessionId = 'replacement' }
Test-Click product-rejection-with-closed-session $errorType rejected { $after = New-MapTargeterSampleState none $null }
foreach ($reason in 'MapTargetEntityStale','MapTargetOccluded','MapHudOverlap','MapTargetHitMismatch','MapInputUnsupported','MapTargetEvidenceIncomplete') {
    Test-Click $reason $errorType rejected {
        $receipt = @{success=$false; error=@{code=$reason; message='Synthetic native failure'}}
    }
}
Test-Cancel cancel-readback pass
Test-Cancel cancel-sticky $errorType { $after = New-MapTargeterSampleState map 'stage-1' }
Test-Cancel cancel-stale-receipt $errorType { $receipt.sessionId = 'previous' }
Test-Cancel cancel-reloaded-game $errorType { $after.gameId = 'reloaded-game' }
Test-Cancel cancel-failed-then-inactive $errorType { $receipt.success = $false }
Test-Cancel cancel-missing-transition $errorType { $receipt.Remove('changed') }

function Test-SelectorXml([string]$Name, [string]$Expected, [string]$Attributes) {
    $path = Join-Path $dir "$Name.xml"
    $xml = '<TestPlan version="1"><TestCase id="{0}"><Act><ClickMapTargetCell {1}/></Act></TestCase></TestPlan>' -f $Name,$Attributes
    [IO.File]::WriteAllText($path, $xml)
    Test-TargeterCase $Name $Expected {
        $plan = $parser::Parse($path)
        $validator::Validate($plan)
        'valid XML'
    }
}
Test-SelectorXml legacy-cell-xml pass 'x="11" z="22"'
Test-SelectorXml bound-entity-xml pass 'mapId="$snap.mapId" sessionId="$snap.sessionId" entityId="Thing_42"'
Test-SelectorXml no-selector-xml TestPlanException ''
Test-SelectorXml partial-cell-xml TestPlanException 'x="11"'
Test-SelectorXml mixed-selectors-xml TestPlanException 'x="11" z="22" entityId="Thing_42"'
Test-SelectorXml empty-entity-xml TestPlanException 'entityId=" "'
Test-SelectorXml unbounded-timeout-xml TestPlanException 'x="11" z="22" timeoutMs="60001"'
foreach ($example in 'map-target-cell','map-target-entity-cancel') {
    Test-TargeterCase "example-$example" pass {
        $plan = $parser::Parse((Join-Path $root "examples/testplans/$example.xml"))
        $validator::Validate($plan)
        'valid XML'
    }
}

$failed = @($cases | Where-Object { !$_.matched })
$report = [ordered]@{
    source='production Controller receipt verifier and XML validator on synthetic in-process data'
    gameStarted=$false; transport='none'; controllerSha256=(Get-FileHash -LiteralPath $exe).Hash
    passed=$cases.Count-$failed.Count; total=$cases.Count; cases=$cases
}
$file = Join-Path $dir 'summary.json'
[IO.File]::WriteAllText($file,(ConvertTo-Json -Depth 12 -InputObject $report))
Write-Host "Map targeter offline: $($report.passed)/$($report.total) $file"
if ($failed.Count) { throw ('Unexpected results: ' + (($failed | ForEach-Object name) -join ', ')) }
