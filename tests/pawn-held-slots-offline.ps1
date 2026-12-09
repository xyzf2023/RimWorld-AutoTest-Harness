#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$ReaderEvidence,
    [Parameter(Mandatory)][string]$Output
)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$evidence = (Resolve-Path -LiteralPath $ReaderEvidence).Path
$reader = Get-Content -Encoding utf8 -LiteralPath $evidence -Raw | ConvertFrom-Json -AsHashtable
if ($reader.failed -ne 0 -or $reader.source -cne 'offline-production-reader-with-verse-stubs') {
    throw 'Expected successful HeldThingsReader evidence.'
}
$samples = @{}
foreach ($case in $reader.cases) { $samples[$case.name] = $case.captures }
$transferCapture = $samples['pawn-equipment-to-inventory']
foreach ($key in 'sourceBefore','destinationBefore','sourceAfter','destinationAfter','reloadedSource','reloadedDestination') {
    if (!$transferCapture[$key].complete) { throw "Missing complete reader capture: $key" }
}
$assembly = [Reflection.Assembly]::LoadFrom($exe)
$ns = 'RimWorldAutoTestHarness.Controller'
$json = $assembly.GetType("$ns.Bridge.JsonValue", $true)
$parser = $assembly.GetType("$ns.TestPlans.TestPlanParser", $true)
$validator = $assembly.GetType("$ns.TestPlans.TestPlanValidator", $true)
$contextType = $assembly.GetType("$ns.TestPlans.TestPlanContext", $true)
$execute = $assembly.GetType("$ns.TestPlans.Steps.StepExecutors", $true).GetMethod('ExecuteAsync')
$receipt = $assembly.GetType("$ns.Semantics.ScenarioReceipt", $true)
$methods = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
$summarize = $assembly.GetType("$ns.TestPlans.TestPlanResultSummary", $true).GetMethod('Build', $methods)
$directory = [IO.Directory]::CreateDirectory((Join-Path $Output ('pawn-held-slots-' + [guid]::NewGuid().ToString('N')))).FullName
$cases = [Collections.Generic.List[object]]::new()
$oldGame = $transferCapture.sourceBefore.gameId
$newGame = $transferCapture.reloadedSource.gameId
$template = ConvertTo-Json -Depth 16 -Compress -InputObject $transferCapture
. (Join-Path $PSScriptRoot 'helpers/snapshot-receipt-fixture.ps1')

function ConvertTo-Sample($Value) {
    $json::Parse((ConvertTo-Json -Depth 16 -Compress -InputObject $Value))
}

function Set-Sample([string]$Name, $Shape) {
    $context.SetResult($Name, (ConvertTo-Sample $Shape), 'ReadHeldThings')
}

function Set-Pair([switch]$Before, [switch]$Reload) {
    if ($Before) {
        Set-Sample s0 $held.sourceBefore
        Set-Sample t0 $held.destinationBefore
    } elseif ($Reload) {
        Set-Sample s1 $held.reloadedSource
        Set-Sample t1 $held.reloadedDestination
    } else {
        Set-Sample s1 $held.sourceAfter
        Set-Sample t1 $held.destinationAfter
    }
}

function Set-BothPairs {
    Set-Pair -Before
    Set-Pair
}

function Invoke-FixtureLoad {
    $save = New-Save -MapId $held.sourceAfter.mapId -Tick $held.sourceAfter.gameTick
    New-Load $save -Tick $held.reloadedSource.gameTick
}

function Test-Case([string]$Name, [string]$Xml, [string]$Expected, [scriptblock]$Arrange, [scriptblock]$Check) {
    $held = ConvertFrom-Json -AsHashtable -InputObject $template
    $context = [Activator]::CreateInstance($contextType)
    $domain = $contextType.GetProperty('SnapshotDomain', $methods).GetValue($context)
    # 夹具准备、XML 解析及校验均须成功；仅实际执行断言时产生的语义拒绝计入反例。
    & $Arrange
    $file = Join-Path $directory "$Name.xml"
    [IO.File]::WriteAllText($file, ('<TestPlan version="1"><TestCase id="{0}"><Assert>{1}</Assert></TestCase></TestPlan>' -f $Name,$Xml))
    $plan = $parser::Parse($file)
    $validator::Validate($plan)
    try {
        foreach ($step in $plan.Cases[0].Assert) {
            $reply = $execute.Invoke($null, @($null,$context,$step,[Threading.CancellationToken]::None)).GetAwaiter().GetResult()
            if ($step.Attributes.ContainsKey('result')) { $context.SetResult($step.Attributes['result'], $reply, $step.ElementName) }
        }
        $stepSummary = $summarize.Invoke($null, @($reply))
        $observed = $stepSummary.ToJsonString() | ConvertFrom-Json -AsHashtable
        $matched = $Expected -ceq 'pass' -and $observed.passed -eq $true
        if ($matched -and $Check) { & $Check }
    } catch {
        $failure = $_.Exception.GetBaseException()
        $observed = @{type=$failure.GetType().Name; message=$failure.Message}
        $matched = $Expected -cne 'pass' -and $observed.type -ceq 'TestPlanException' -and
            $failure.Kind -in 'AssertionFailed','StepError' -and $observed.message -match $Expected
    }
    $cases.Add([ordered]@{name=$Name; expected=$Expected; matched=$matched; observed=$observed})
}

$transfer = '<AssertHeldThingTransfer sourceBefore="$s0" sourceAfter="$s1" targetBefore="$t0" targetAfter="$t1" childId="Rifle_A" result="move"/>'
$reload = $transfer.Replace(' result=', ' mode="verifiedReload" load="$loaded" result=')
$empty = '<AssertHeldThings actual="$actual" empty="true"/>'
$checkTransfer = {
    if ($observed.childId -cne 'Rifle_A' -or $observed.defName -cne 'Rifle' -or $observed.stackCount -ne 1 -or
        $observed.sourceSlot -cne 'pawn:equipment' -or $observed.targetSlot -cne 'pawn:inventory' -or
        $observed.anchorId -cne 'Pawn_gear') {
        throw 'Incorrect transfer identity, slots, count, or comparison domain.'
    }
    $final = if ($mode -ceq 'verifiedReload') { $held.reloadedSource } else { $held.sourceAfter }
    foreach ($field in 'domain','targetDomain') {
        $pair = $observed[$field]
        if ($pair.objectId -cne 'Pawn_gear' -or $pair.verdict -cne 'verified' -or $pair.mode -cne $mode -or
            $pair.sampleKind -cne 'ReadHeldThings' -or $pair.beforeGameId -cne $held.sourceBefore.gameId -or
            $pair.beforeGameTick -ne $held.sourceBefore.gameTick -or $pair.afterGameId -cne $final.gameId -or
            $pair.afterGameTick -ne $final.gameTick) { throw "Incorrect transfer result summary field: $field" }
        if ($mode -ceq 'verifiedReload' -and ($pair.loadOperationId -cne $context.ResolveValue('$loaded.receipt.operationId') -or
            $pair.afterPhase -cne 'afterVerifiedLoad')) { throw "Incorrect load binding in summary field: $field" }
    }
}
$mode = 'strictSameGame'
Test-Case 'equipment-to-inventory' $transfer pass { Set-BothPairs } $checkTransfer
Test-Case 'follow-up-exact-edge' ($transfer + '<AssertHeldThings actual="$t1" parentId="$move.domain.objectId" childId="$move.childId"/>') pass { Set-BothPairs }
Test-Case 'valid-empty-slot' $empty pass { Set-Sample actual $held.sourceAfter }
Test-Case 'valid-occupied-slot' $empty.Replace('"true"', '"false"') pass { Set-Sample actual $held.destinationBefore }
Test-Case 'occupied-is-not-empty' $empty 'empty|occupied|空' { Set-Sample actual $held.destinationBefore }
Test-Case 'source-absence-alone' '<AssertHeldThings actual="$s1" parentId="Pawn_gear" childId="Rifle_A" present="false"/>' pass { Set-Sample s1 $held.sourceAfter }

$reject = 'transfer|slot|change|edge|move|member|Rifle|槽|转移|边|成员'
Test-Case 'source-loss-without-target-gain' $transfer $reject {
    $held.destinationAfter.edges = $held.destinationBefore.edges
    $held.destinationAfter.returnedCount = 1
    Set-BothPairs
}
Test-Case 'same-def-substitution' $transfer $reject {
    $row = $held.destinationAfter.edges | Where-Object childId -CEQ Rifle_A
    $row.childId = 'Rifle_C'
    Set-BothPairs
}
Test-Case 'same-def-swap' $transfer $reject {
    $held.sourceAfter.edges = @((ConvertTo-Json -InputObject $held.sourceBefore.edges[0] | ConvertFrom-Json -AsHashtable))
    $held.sourceAfter.edges[0].childId = 'Rifle_B'
    $held.sourceAfter.slotState = 'occupied'
    $held.sourceAfter.returnedCount = 1
    $held.destinationAfter.edges = @($held.destinationAfter.edges | Where-Object childId -CEQ Rifle_A)
    $held.destinationAfter.returnedCount = 1
    Set-BothPairs
}
Test-Case 'changed-stack-on-arrival' $transfer $reject {
    ($held.destinationAfter.edges | Where-Object childId -CEQ Rifle_A).stackCount = 2
    Set-BothPairs
}
Test-Case 'source-target-sampled-at-different-ticks' $transfer 'tick|moment|时' {
    $held.destinationAfter.tick++
    $held.destinationAfter.gameTick++
    Set-BothPairs
}
Test-Case 'overlapping-before-and-after-registrations' $transfer 'initial slot samples must precede' {
    Set-Sample s0 $held.sourceBefore
    Set-Sample s1 $held.sourceAfter
    Set-Sample t0 $held.destinationBefore
    Set-Sample t1 $held.destinationAfter
}
Test-Case 'whole-sample-as-child-id' $transfer.Replace('childId="Rifle_A"', 'childId="$s0"') 'childId.*requires an ID' { Set-BothPairs }
Test-Case 'spawned-map-entity-as-direct-member' $transfer 'Direct tracker member is also reported on a map' {
    $held.sourceBefore.edges[0].spawned = $true
    $held.sourceBefore.edges[0].mapId = $held.sourceBefore.mapId
    Set-BothPairs
}
Test-Case 'wrong-owner-type-on-edge' $transfer 'owner|tracker|属|槽' {
    $held.sourceBefore.edges[0].reverseOwnerType = $held.destinationBefore.ownerType
    Set-BothPairs
}
Test-Case 'empty-without-slot-state' $empty 'state|slot|owner|槽' {
    $held.sourceAfter.Remove('slotState')
    Set-Sample actual $held.sourceAfter
}
foreach ($bad in 'pawn-named-slot-on-non-pawn','pawn-absent-tracker','pawn-tracker-container-null',
    'pawn-tracker-container-unreadable','pawn-empty-container-owned-by-other-tracker','pawn-reverse-to-other-tracker-of-same-pawn',
    'pawn-member-limit-preserves-readable-edge-only') {
    Test-Case $bad $empty 'incomplete|unavailable|不完整|不可' { Set-Sample actual $samples[$bad].observed }
}
Test-Case 'copied-sample-has-no-read-origin' $empty 'insufficient|mismatch' {
    $context.SetResult('actual', (ConvertTo-Sample $held.sourceAfter))
}
Test-Case 'default-strict-rejects-another-game' $transfer 'mismatch' { Set-Pair -Before; Set-Pair -Reload }
Test-Case 'default-content-comparison-rejects-another-game' '<AssertHeldThings expected="$s1" actual="$again"/>' 'mismatch' {
    Set-Sample s1 $held.sourceAfter
    Set-Sample again $held.reloadedSource
}
$mode = 'verifiedReload'
Test-Case 'verified-reload-reacquired-by-id' $reload pass { Set-Pair -Before; Invoke-FixtureLoad; Set-Pair -Reload } $checkTransfer
Test-Case 'reload-without-receipt' $reload.Replace(' load="$loaded"', '') 'insufficient|load' { Set-Pair -Before; Invoke-FixtureLoad; Set-Pair -Reload }
Test-Case 'reload-with-stale-after-reference' $reload 'mismatch|insufficient' {
    Set-BothPairs
    Invoke-FixtureLoad
}
Test-Case 'old-empty-slot-after-load' $empty 'mismatch|insufficient' { Set-Sample actual $held.sourceAfter; Invoke-FixtureLoad }

$failed = @($cases | Where-Object { !$_.matched })
$summary = [ordered]@{
    source='production reader on Verse stubs, synthetic reload receipts, production XML parser/validator and assertion executors'
    gameStarted=$false; transport='none'; readerEvidence=$evidence; readerSha256=(Get-FileHash -LiteralPath $evidence).Hash
    controller=$exe; controllerSha256=(Get-FileHash -LiteralPath $exe).Hash
    passed=$cases.Count-$failed.Count; total=$cases.Count; cases=$cases
}
$file = Join-Path $directory 'summary.json'
[IO.File]::WriteAllText($file,(ConvertTo-Json -Depth 12 -InputObject $summary))
Write-Host "Pawn held slots: $($summary.passed)/$($summary.total)  $file"
if ($failed.Count) { throw ('Unexpected results: ' + (($failed | ForEach-Object { $_.name }) -join ', ')) }
