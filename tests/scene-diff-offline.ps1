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
$contextType = $assembly.GetType("$ns.TestPlans.TestPlanContext", $true)
$stepType = $assembly.GetType("$ns.TestPlans.TestStepModel", $true)
$execute = $assembly.GetType("$ns.TestPlans.Steps.StepExecutors", $true).GetMethod('ExecuteAsync')
$cases = [Collections.Generic.List[object]]::new()

function New-Entity([string]$Id, [string]$Def = 'Steel', [int]$Stack = 1) {
    @{
        entityId=$Id; defName=$Def; category='item'; entityKind='thing'; type='Verse.Thing'
        mapId='Map_0'; x=7; z=9; stackCount=$Stack; spawned=$true; destroyed=$false; factionDefName=$null
    }
}

function New-Scene([object[]]$Rows = @()) {
    $counts = @{}
    foreach ($row in $Rows) { $counts[$row.defName]++ }
    @{
        success=$true; readOnly=$true; gameId='6a22558faaf74a15b5450c219f78c9dd'; gameTick=100
        scope='map'; mapId='Map_0'; currentMapId='Map_0'; category='all'; entityId=$null
        factionDefName=$null; centerX=7; centerZ=9; radius=2; entities=$Rows
        truncated=$false; totalCount=$Rows.Count; returnedCount=$Rows.Count; countsByDef=$counts
    }
}

function Set-Sample([string]$Name, $Value, [string]$Producer = 'SnapshotScene') {
    $sample = $json::Parse((ConvertTo-Json -InputObject $Value -Compress -Depth 12))
    $context.SetResult($Name, $sample, $Producer)
}

function Invoke-Diff([hashtable]$Filter = @{}) {
    $step = [Activator]::CreateInstance($stepType)
    $step.ElementName = 'DiffScene'
    $step.Attributes.Add('before', '$before')
    $step.Attributes.Add('after', '$after')
    foreach ($key in $Filter.Keys) { $step.Attributes.Add($key, $Filter[$key]) }
    $task = $execute.Invoke($null, @($null, $context, $step, [Threading.CancellationToken]::None))
    $reply = $task.GetAwaiter().GetResult()
    $context.SetResult('diff', $reply, 'DiffScene')
    $reply.ToJsonString() | ConvertFrom-Json -AsHashtable
}

function Check-Ids($Reply, [string]$Kind, [string[]]$Expected) {
    $ids = $Reply["${Kind}Ids"]
    if ($ids -isnot [array] -or $ids.Length -ne $Expected.Length -or
        !$Reply.Contains("${Kind}Count") -or $Reply["${Kind}Count"] -ne $Expected.Length) {
        throw "Incorrect ${Kind} IDs or count."
    }
    for ($i = 0; $i -lt $Expected.Length; $i++) {
        if ($ids[$i] -cne $Expected[$i]) { throw "Unexpected ${Kind} ID at index $i." }
    }
}

function Check-Result($Reply, [string[]]$Added, [string[]]$Removed, [string[]]$Retained) {
    if ($Reply.verdict -cne 'verified' -or $Reply.domain.verdict -cne 'verified' -or
        $Reply.domain.mode -cne 'strictSameGame' -or $Reply.domain.sampleKind -cne 'SnapshotScene') {
        throw 'Unexpected comparison domain.'
    }
    Check-Ids $Reply added $Added
    Check-Ids $Reply removed $Removed
    Check-Ids $Reply retained $Retained
    if ($Added.Length -eq 1) {
        if ($Reply.singleAdded.entityId -cne $Added[0] -or $Reply.singleAdded.mapId -cne 'Map_0') {
            throw 'Incorrect singleAdded entity reference.'
        }
    } elseif ($null -ne $Reply.singleAdded) {
        throw 'Unexpected singleAdded entity.'
    }
    $Reply
}

function Test-Case([string]$Name, [string]$Expect, [scriptblock]$Body) {
    $context = [Activator]::CreateInstance($contextType)
    $before = New-Scene @((New-Entity Steel101))
    $after = New-Scene @((New-Entity Steel101))
    $observed = $null
    try {
        $observed = & $Body
        $matched = $Expect -ceq 'verified' -and $observed.verdict -ceq 'verified'
    } catch {
        $failure = $_.Exception.GetBaseException()
        $details = $null
        if ($null -ne $failure.Details) {
            $details = $failure.Details.ToJsonString() | ConvertFrom-Json -AsHashtable
        }
        $observed = [ordered]@{ exception=$failure.GetType().Name; message=$failure.Message; details=$details }
        $matched = $observed.exception -ceq 'TestPlanException' -and
            $Expect -cne 'verified' -and $null -ne $details -and $details.verdict -cmatch $Expect
        if ($Expect -ceq '^mismatch$' -and $matched) {
            $matched = $details.domain.verdict -ceq 'verified' -and $details.addedCount -eq 2 -and
                (@($details.addedIds) -join ',') -ceq 'Steel102,Steel103' -and $null -eq $details.singleAdded
        } elseif ($matched) {
            foreach ($field in 'addedIds','removedIds','retainedIds','singleAdded') {
                if ($details.Contains($field)) { $matched=$false }
            }
        }
    }
    $cases.Add([ordered]@{name=$Name; expected=$Expect; matched=$matched; observed=$observed})
}

function Compare-Samples([hashtable]$Filter = @{}) {
    Set-Sample before $before
    Set-Sample after $after
    Invoke-Diff $Filter
}

Test-Case 'one-new-beside-old' verified {
    $after = New-Scene @((New-Entity Steel102 Steel 11), (New-Entity Steel101))
    $result = Compare-Samples @{requireSingleAdded='true'}
    if ($result.singleAdded.stackCount -ne 11 -or $context.ResolveValue('$diff.singleAdded.entityId') -cne 'Steel102') {
        throw 'Incorrect after row or unresolved stable ID.'
    }
    Check-Result $result @('Steel102') @() @('Steel101')
}
Test-Case 'equal-count-replacement-with-survivor' verified {
    $before = New-Scene @((New-Entity Steel101), (New-Entity Steel102))
    $after = New-Scene @((New-Entity Steel103), (New-Entity Steel102))
    Check-Result (Compare-Samples) @('Steel103') @('Steel101') @('Steel102')
}
Test-Case 'stack-only-change' verified {
    $after.entities[0].stackCount=9
    Check-Result (Compare-Samples) @() @() @('Steel101')
}
Test-Case 'complete-empty' verified {
    $before=New-Scene
    $after=New-Scene
    Check-Result (Compare-Samples) @() @() @()
}
Test-Case 'two-additions-ordinal-order' verified {
    $before=New-Scene
    $after=New-Scene @((New-Entity Steel9), (New-Entity Steel10))
    Check-Result (Compare-Samples) @('Steel10','Steel9') @() @()
}
Test-Case 'def-and-category-projection' verified {
    $wall = New-Entity Wall103 Wall
    $wall.category='building'
    $wall.entityKind='building'
    $wall.type='Verse.Building'
    $after=New-Scene @((New-Entity Steel101), (New-Entity Gold104 Gold), $wall)
    Check-Result (Compare-Samples @{defName='Gold'; category='item'; requireSingleAdded='true'}) @('Gold104') @() @()
}
Test-Case 'thing-and-all-equivalent-category-projection' verified {
    $wall = New-Entity Wall103 Wall
    $wall.category='building'
    $wall.entityKind='building'
    $wall.type='Verse.Building'
    $before.category='thing'
    $after=New-Scene @($wall, (New-Entity Gold104 Gold), (New-Entity Steel101))
    Check-Result (Compare-Samples @{category='building'}) @('Wall103') @() @()
}
Test-Case 'two-additions-violate-unique' '^mismatch$' {
    $before=New-Scene
    $after=New-Scene @((New-Entity Steel102), (New-Entity Steel103))
    Compare-Samples @{requireSingleAdded='true'}
}

# 损坏样本先按普通步骤结果登记，再调用生产比较器，避免把测试脚本自身的异常当作预期拒绝。
$invalid = '^(insufficient|mismatch)$'
$mutations = [ordered]@{
    'different-game-same-map-tick-id' = { $after.gameId='0e0d51a8e366412ba2f8e90ed4c2036f' }
    'same-game-reverse-tick' = { $after.gameTick=99 }
    'missing-game-id' = { $after.Remove('gameId') }
    'different-map' = { $after.mapId='Map_1'; $after.entities[0].mapId='Map_1' }
    'wrong-row-map' = { $after.entities[0].mapId='Map_1' }
    'scope-includes-world' = { $after.scope='map_and_world'; $before.scope='map_and_world' }
    'different-center' = { $after.centerZ=10 }
    'different-radius' = { $after.radius=3 }
    'incomplete-region' = { $after.centerX=$null }
    'out-of-range-row' = { $after.entities[0].z=12 }
    'different-category-selector' = { $after.category='item' }
    'different-faction-selector' = { $after.factionDefName='PlayerColony' }
    'different-id-selector' = { $after.entityId='Steel101' }
    'row-contradicts-faction' = { $before.factionDefName='PlayerColony'; $after.factionDefName='PlayerColony' }
    'row-contradicts-category' = { $before.category='pawn'; $after.category='pawn' }
    'row-contradicts-id-selector' = { $before.entityId='Steel105'; $after.entityId='Steel105' }
    'missing-truncated' = { $after.Remove('truncated') }
    'truncated' = { $after.truncated=$true }
    'missing-total-count' = { $after.Remove('totalCount') }
    'missing-entities' = { $after.Remove('entities') }
    'too-few-rows' = { $after.totalCount=2 }
    'wrong-returned-count' = { $after.returnedCount=2 }
    'inconsistent-counts-by-def' = { $after.countsByDef['Steel']=2 }
    'missing-entity-id' = { $after.entities[0].Remove('entityId') }
    'missing-selector-field' = { $after.Remove('entityId') }
    'same-id-new-def' = { $after.entities[0].defName='Gold'; $after.countsByDef=@{Gold=1} }
    'same-id-new-type' = { $after.entities[0].type='Verse.ThingWithComps' }
}
foreach ($entry in $mutations.GetEnumerator()) {
    Test-Case $entry.Key $invalid {
        & $entry.Value
        Compare-Samples
    }
}
Test-Case 'duplicate-id-outside-result-filter' $invalid {
    $after=New-Scene @((New-Entity Steel101), (New-Entity Gold102 Gold), (New-Entity Gold102 Gold))
    Compare-Samples @{defName='Steel'}
}
Test-Case 'same-tick-registration-order-reversed' $invalid {
    Set-Sample after $after
    Set-Sample before $before
    Invoke-Diff
}
Test-Case 'unregistered-copy' $invalid {
    Set-Sample before $before
    Set-Sample after $after ''
    Invoke-Diff
}
Test-Case 'wrong-sample-producer' $invalid {
    Set-Sample before $before ReadDesignations
    Set-Sample after $after ReadDesignations
    Invoke-Diff
}
Test-Case 'modified-registered-entity' $invalid {
    Set-Sample before $before
    Set-Sample after $after
    $sample = $context.GetVariable('after')
    $sample.Remove('returnedCount')
    $sample.Add('returnedCount', 0)
    Invoke-Diff
}

$failed = @($cases | Where-Object { !$_.matched })
$directory = Join-Path $Output ('scene-diff-' + [guid]::NewGuid().ToString('N'))
$file = Join-Path ([IO.Directory]::CreateDirectory($directory)).FullName 'summary.json'
$summary = [ordered]@{
    source='synthetic SnapshotScene samples through production Controller step registry'
    gameStarted=$false; transport='none'; controller=$exe; controllerSha256=(Get-FileHash -LiteralPath $exe).Hash
    passed=$cases.Count-$failed.Count; total=$cases.Count; cases=$cases
}
[IO.File]::WriteAllText($file, (ConvertTo-Json -Depth 12 -InputObject $summary))
Write-Host "DiffScene: $($summary.passed)/$($summary.total)  $file"
if ($failed.Count) { throw ('Unexpected results: ' + (($failed | ForEach-Object { $_.name }) -join ', ')) }
