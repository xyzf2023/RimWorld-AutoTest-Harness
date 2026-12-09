#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$Output
)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$assembly = [Reflection.Assembly]::LoadFrom($exe)
$ns = 'RimWorldAutoTestHarness.Controller'
$json = $assembly.GetType("$ns.Bridge.JsonValue", $true)
$receipt = $assembly.GetType("$ns.Semantics.ScenarioReceipt", $true)
$contextType = $assembly.GetType("$ns.TestPlans.TestPlanContext", $true)
$stepType = $assembly.GetType("$ns.TestPlans.TestStepModel", $true)
$execute = $assembly.GetType("$ns.TestPlans.Steps.StepExecutors", $true).GetMethod('ExecuteAsync')
$methods = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
$root = [IO.Directory]::CreateDirectory((Join-Path $Output ('snapshot-domain-' + [guid]::NewGuid().ToString('N')))).FullName
$cases = [Collections.Generic.List[object]]::new()
$oldGame = 'c8942be3e75d46f9b746a83226c2fa89'
$newGame = '9e4c691f5f9d4a2eb56db35fe52e72a3'

function ConvertTo-Sample($Value) {
    $json::Parse((ConvertTo-Json -Depth 12 -InputObject $Value -Compress))
}

function New-Header([string]$Game, [int]$Tick) {
    @{success=$true; readOnly=$true; gameId=$Game; gameTick=$Tick; mapId='Map_0'}
}

function New-Designation([string]$Game, [int]$Tick, [object[]]$Rows = @()) {
    $s = New-Header $Game $Tick
    $s += @{rect=@{x=0; z=0; width=2; height=2}; defName=$null; limit=128
        totalCount=$Rows.Count; entries=$Rows; truncated=$false; complete=$true}
    $s
}

function New-Held([string]$Game, [int]$Tick) {
    $s = New-Header $Game $Tick
    $s += @{tick=$Tick; anchorId='Thing_27'; holderSlot='direct'; maxDepth=1; maxMembers=128
        complete=$true; truncated=$false; issues=@(); edges=@(); returnedCount=0}
    $s
}

function Set-Sample([string]$Name, $Shape, [string]$Producer = 'ReadDesignations') {
    # 此处代替原生 reader 的返回；保留 Runner 对真正步骤结果登记的边界。
    $sample = ConvertTo-Sample $Shape
    $context.SetResult($Name, $sample, $Producer)
}

function Invoke-Assertion([string]$Element, [hashtable]$Attrs) {
    $step = [Activator]::CreateInstance($stepType)
    $step.ElementName = $Element
    foreach ($key in $Attrs.Keys) { $step.Attributes.Add($key, $Attrs[$key]) }
    $task = $execute.Invoke($null, @($null, $context, $step, [Threading.CancellationToken]::None))
    $result = $task.GetAwaiter().GetResult()
    $result.ToJsonString() | ConvertFrom-Json -AsHashtable
}

function Assert-Domain([switch]$Reload) {
    $a = @{before='$before'; after='$after'}
    if ($Reload) { $a.mode='verifiedReload'; $a.load='$loaded' }
    Invoke-Assertion AssertSnapshotDomain $a
}

function Assert-Delta([string]$Added='[]', [switch]$Reload) {
    $a = @{before='$before'; after='$after'; added=$Added; removed='[]'}
    if ($Reload) { $a.mode='verifiedReload'; $a.load='$loaded' }
    Invoke-Assertion AssertDesignationDelta $a
}

. (Join-Path $PSScriptRoot 'helpers/snapshot-receipt-fixture.ps1')

function Test-HealthReply([hashtable]$Overrides) {
    $before = New-Header $oldGame 100
    $before.pawnId = 'Thing_27'
    $after = $before.Clone()
    $after.gameTick = 101
    $fields = @{success=$true; readOnly=$true; truncated=$false; pawnId=$before.pawnId
        beforeGameId=$oldGame; afterGameId=$oldGame; beforeGameTick=100; afterGameTick=101
        comparisonBasis='matchingGameFields'}
    foreach ($key in $Overrides.Keys) { $fields[$key]=$Overrides[$key] }
    $verify = $assembly.GetType("$ns.TestPlans.Steps.PawnHealthTestPlanSteps", $true).GetMethod('VerifyDiff',$methods)
    [void]$verify.Invoke($null, @((ConvertTo-Sample $before),(ConvertTo-Sample $after),(ConvertTo-Sample $fields),'strictSameGame'))
    $fields
}

function Test-Case([string]$Name, [string]$Expected, [scriptblock]$Body) {
    $context = [Activator]::CreateInstance($contextType)
    $domain = $contextType.GetProperty('SnapshotDomain', $methods).GetValue($context)
    $actual = $null
    $errorType = $null
    try {
        $actual = & $Body
        $passed = $Expected -ceq 'pass' -and $actual -is [Collections.IDictionary]
    } catch {
        $failure = $_.Exception.GetBaseException()
        $errorType = $failure.GetType().Name
        $actual = $failure.Message
        $passed = $Expected -cne 'pass' -and $errorType -in 'SemanticException','TestPlanException' -and $actual -match $Expected
    }
    $cases.Add([ordered]@{name=$Name; expected=$Expected; matched=$passed; errorType=$errorType; observed=$actual})
}

$empty = New-Designation $oldGame 100
$added = @{defName='Mine'; targetKind='cell'; x=1; z=0}
Test-Case 'same-game-designation-addition' pass {
    Set-Sample before $empty
    Set-Sample after (New-Designation $oldGame 101 @($added))
    $result = Assert-Delta (ConvertTo-Json -InputObject @($added) -Compress)
    if ($result.addedCount -ne 1 -or $result.removedCount -ne 0 -or
        $result.domain.mode -cne 'strictSameGame' -or $result.domain.verdict -cne 'verified') {
        throw 'Wrong net change or comparison domain.'
    }
    $result
}
Test-Case 'different-game-same-map-and-tick' 'mismatch' {
    Set-Sample before $empty
    Set-Sample after (New-Designation $newGame 100)
    Assert-Delta
}
Test-Case 'reverse-tick-in-one-game' 'mismatch' {
    Set-Sample before $empty
    Set-Sample after (New-Designation $oldGame 99)
    Assert-Domain
}
Test-Case 'legacy-sample-strict' 'insufficient' {
    $legacy = $empty.Clone()
    $legacy.Remove('gameId')
    Set-Sample before $legacy
    Set-Sample after $empty
    Assert-Delta
}
foreach ($placeholder in 'unknown','00000000000000000000000000000000') {
    Test-Case "invalid-game-id-$placeholder" 'insufficient|mismatch' {
        $sample = New-Designation $placeholder 100
        Set-Sample before $sample
        Set-Sample after $sample
        Assert-Delta
    }
}
Test-Case 'legacy-single-designation' pass {
    $legacy = $empty.Clone()
    $legacy.Remove('gameId')
    Set-Sample after $legacy
    Invoke-Assertion AssertDesignations @{actual='$after'; expected='[]'}
}
Test-Case 'untrusted-sample-copy' 'insufficient|mismatch' {
    Set-Sample before $empty
    $context.SetResult('after', (ConvertTo-Sample $empty))
    Assert-Domain
}
Test-Case 'changed-registered-game-field' 'insufficient|mismatch' {
    Set-Sample before $empty
    Set-Sample after (New-Designation $newGame 100)
    $sample = $context.GetVariable('after')
    $sample.Remove('gameId')
    $sample.Add('gameId',$oldGame)
    Assert-Domain
}
Test-Case 'ambiguous-game-field' 'mismatch' {
    Set-Sample before $empty
    $raw = (ConvertTo-Sample $empty).ToJsonString()
    $forged = $json::Parse($raw.Substring(0,$raw.Length-1) + ',"gameId":"' + $newGame + '"}')
    $context.SetResult('after',$forged,'ReadDesignations')
    Assert-Domain
}
Test-Case 'verified-reload-rollback' pass {
    $save = New-Save
    Set-Sample before (New-Designation $oldGame 110)
    New-Load $save
    Set-Sample after (New-Designation $newGame 101)
    $result = Assert-Delta -Reload
    if ($result.addedCount -ne 0 -or $result.removedCount -ne 0 -or
        $result.domain.mode -cne 'verifiedReload' -or $result.domain.beforePhase -cne 'afterSaveBeforeLoad' -or
        $result.domain.afterPhase -cne 'afterVerifiedLoad' -or
        $result.domain.saveOperationId -cne $save.fields.operationId) {
        throw 'Wrong net change or load binding.'
    }
    $result
}
Test-Case 'reused-before-as-after' 'insufficient|mismatch' {
    $save = New-Save
    Set-Sample before $empty
    New-Load $save
    $context.SetResult('after', $context.GetVariable('before'))
    Assert-Domain -Reload
}
Test-Case 'after-observed-before-load' 'insufficient|mismatch' {
    $save = New-Save
    Set-Sample before $empty
    Set-Sample after (New-Designation $newGame 101)
    New-Load $save
    Assert-Domain -Reload
}
Test-Case 'strict-old-game-echo-after-load' 'insufficient|mismatch' {
    $save = New-Save
    Set-Sample before $empty
    New-Load $save
    Set-Sample after $empty
    Assert-Domain
}
Test-Case 'two-old-game-echoes-after-load' 'insufficient|mismatch' {
    $save = New-Save
    New-Load $save
    Set-Sample before $empty
    Set-Sample after $empty
    Assert-Domain
}
Test-Case 'copy-of-verified-load' 'insufficient|mismatch' {
    $save = New-Save
    Set-Sample before $empty
    New-Load $save
    Set-Sample after (New-Designation $newGame 101)
    $context.SetResult('loaded', $json::Parse($context.GetVariable('loaded').ToJsonString()))
    Assert-Domain -Reload
}
Test-Case 'changed-verified-load-fields' 'mismatch' {
    $save = New-Save
    Set-Sample before $empty
    New-Load $save
    Set-Sample after (New-Designation $newGame 101)
    $loaded = $context.ResolveValue('$loaded.finalSample')
    $loaded.Remove('ticksGame')
    $loaded.Add('ticksGame',100)
    Assert-Domain -Reload
}
Test-Case 'pre-save-sample-and-reloaded-sample' pass {
    Set-Sample before (New-Designation $oldGame 99)
    $save = New-Save
    New-Load $save
    Set-Sample after (New-Designation $newGame 101)
    $result = Assert-Domain -Reload
    if ($result.verdict -cne 'verified' -or $result.beforePhase -cne 'beforeSave' -or
        $result.afterPhase -cne 'afterVerifiedLoad') { throw 'Wrong sample phases.' }
    $result
}
Test-Case 'same-save-name-another-digest' 'sha256' {
    $save = New-Save
    New-Load $save @{sha256=('B'*64)}
}
Test-Case 'replayed-load-operation' 'operationId' {
    $save = New-Save
    New-Load $save @{operationId=$save.fields.operationId}
}
Test-Case 'copied-save-receipt' 'insufficient|mismatch' {
    $save = New-Save
    $save.receipt = $json::Parse($save.receipt.ToJsonString())
    Set-Sample before $empty
    New-Load $save
    Set-Sample after (New-Designation $newGame 101)
    Assert-Domain -Reload
}
Test-Case 'different-map-with-valid-receipt' 'mismatch' {
    $save = New-Save
    Set-Sample before $empty
    New-Load $save
    $otherMap = New-Designation $newGame 101
    $otherMap.mapId = 'Map_1'
    Set-Sample after $otherMap
    Assert-Domain -Reload
}
foreach ($producer in 'SnapshotScene','SnapshotPawnHealth','ReadHeldThings','SnapshotPawnAbilities') {
    Test-Case "$producer-same-game-domain" pass {
        $sample = New-Header $oldGame 100
        if ($producer -in 'SnapshotPawnHealth','SnapshotPawnAbilities') { $sample.pawnId='Thing_27' }
        if ($producer -ceq 'ReadHeldThings') { $sample=New-Held $oldGame 100 }
        if ($producer -ceq 'SnapshotScene') { $sample.scope='map'; $sample.category='all' }
        Set-Sample before $sample $producer
        Set-Sample after $sample $producer
        $result = Assert-Domain
        if ($result.sampleKind -cne $producer -or $result.verdict -cne 'verified') {
            throw 'Wrong sample kind or verdict.'
        }
        $result
    }
}
Test-Case 'legacy-held-value-comparison' pass {
    $old = New-Held $oldGame 100
    $new = New-Held $newGame 100
    foreach ($row in $old,$new) { $row.Remove('gameId'); $row.Remove('gameTick') }
    Set-Sample before $old ReadHeldThings
    Set-Sample after $new ReadHeldThings
    $result = Invoke-Assertion AssertHeldThings @{expected='$before'; actual='$after'}
    if (!$result.passed -or $result.domain.verdict -cne 'unverified') { throw 'Wrong legacy verdict.' }
    $result
}
Test-Case 'held-same-value-different-game-strict' 'mismatch' {
    Set-Sample before (New-Held $oldGame 100) ReadHeldThings
    Set-Sample after (New-Held $newGame 100) ReadHeldThings
    Invoke-Assertion AssertHeldThings @{expected='$before'; actual='$after'; mode='strictSameGame'}
}
Test-Case 'health-diff-bound-to-request' pass {
    Test-HealthReply @{}
}
Test-Case 'health-diff-forged-domain' 'does not match its input samples' {
    Test-HealthReply @{domain=@{verdict='verified'; mode='verifiedReload'}}
}
Test-Case 'health-diff-stale-tick' 'does not match its input samples' {
    Test-HealthReply @{afterGameTick=100}
}
Test-Case 'health-diff-different-pawn' 'does not match its input samples' {
    Test-HealthReply @{pawnId='Thing_28'}
}

$failed = @($cases | Where-Object { !$_.matched })
$summary = [ordered]@{source='offline synthetic replies with production Controller receipt verifier and TestPlan step registry'
    gameStarted=$false; transport='none'; controller=$exe; controllerSha256=(Get-FileHash -LiteralPath $exe).Hash
    passed=$cases.Count-$failed.Count; total=$cases.Count; cases=$cases}
$file = Join-Path $root 'summary.json'
[IO.File]::WriteAllText($file, (ConvertTo-Json -Depth 12 -InputObject $summary))
Write-Host "Snapshot domain: $($summary.passed)/$($summary.total)  $file"
if ($failed.Count) { throw ('Unexpected results: ' + (($failed | ForEach-Object { $_.name }) -join ', ')) }
