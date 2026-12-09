#requires -Version 7
param([string]$ControllerExe = (Join-Path $PSScriptRoot '../bin/controller/RimWorldAutoTestHarness.Controller.exe'))

$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ControllerExe).Path)
$ns = 'RimWorldAutoTestHarness.Controller'
$json = $assembly.GetType("$ns.Bridge.JsonValue", $true)
$contextType = $assembly.GetType("$ns.TestPlans.TestPlanContext", $true)
$stepType = $assembly.GetType("$ns.TestPlans.TestStepModel", $true)
$executors = $assembly.GetType("$ns.TestPlans.Steps.StepExecutors", $true)
$execute = $executors.GetMethod('ExecuteAsync')
if (!$executors.GetMethod('IsKnown').Invoke($null, @('ReadCorpses'))) { throw 'ReadCorpses is not registered.' }

function New-Row([string]$Id, [string]$Pawn, [string]$Kind = 'Mech_CataphractCentipede', [bool]$Forbidden = $true) {
    @{corpseId=$Id; innerPawnId=$Pawn; kind=$Kind; dead=$true; forbiddenToPlayer=$Forbidden; x=6; z=7}
}

function New-Sample([object[]]$Rows) {
    @{
        success=$true; readOnly=$true; complete=$true; truncated=$false; totalCount=$Rows.Count
        mapId='Map_0'; gameId='6a22558faaf74a15b5450c219f78c9dd'; gameTick=100; rect=$null; entries=$Rows
    }
}

function Set-Sample([string]$Name, [hashtable]$Sample, [string]$Producer = 'ReadCorpses') {
    $ctx.SetResult($Name, $json::Parse((ConvertTo-Json -InputObject $Sample -Depth 10 -Compress)), $Producer)
}

function Invoke-Delta([hashtable]$Options = @{}) {
    $step = [Activator]::CreateInstance($stepType)
    $step.ElementName = 'AssertCorpseDelta'
    $step.Attributes.Add('before', '$before')
    $step.Attributes.Add('after', '$after')
    $step.Attributes.Add('addedCount', '1')
    foreach ($key in $Options.Keys) { $step.Attributes[$key] = $Options[$key] }
    $task = $execute.Invoke($null, @($null, $ctx, $step, [Threading.CancellationToken]::None))
    $task.GetAwaiter().GetResult().ToJsonString() | ConvertFrom-Json -AsHashtable
}

function Test-Delta([string]$Name, [scriptblock]$Case, [string]$FailureKind) {
    $ctx = [Activator]::CreateInstance($contextType)
    $old = New-Row Corpse_10 Pawn_10
    $new = New-Row Corpse_20 Pawn_20
    $before = New-Sample @($old)
    $after = New-Sample @($new, $old)
    Set-Sample before $before
    try {
        $observed = & $Case
    } catch {
        $failure = $_.Exception.GetBaseException()
        if ($FailureKind -and $failure.Kind -ceq $FailureKind) {
            if ($Name -ceq 'extra-other-kind') {
                $details = $failure.Details.ToJsonString() | ConvertFrom-Json -AsHashtable
                if ($details.addedCount -ne 2 -or ($details.added.corpseId -join ',') -cne 'Corpse_20,Corpse_30' -or $null -ne $details.singleAdded) { throw }
            }
            Write-Output "PASS $Name ($FailureKind)"
            return
        }
        throw
    }
    if ($FailureKind -or !$observed.passed) { throw "Unexpected assertion success for $Name." }
    Write-Output "PASS $Name"
}

Test-Delta 'one-new-beside-old' {
    Set-Sample after $after
    $result = Invoke-Delta @{kind=$new.kind; dead='true'; forbiddenToPlayer='true'; retainedCorpseId=$old.corpseId; retainedInnerPawnId=$old.innerPawnId; addedCorpseId=$new.corpseId; addedInnerPawnId=$new.innerPawnId}
    if ($result.singleAdded.corpseId -cne 'Corpse_20' -or $result.singleAdded.innerPawnId -cne 'Pawn_20' -or
        $result.retained.corpseId -cne 'Corpse_10' -or $result.domain.sampleKind -cne 'ReadCorpses') { throw 'Invalid bound rows.' }
    $result
}
Test-Delta 'zero-added-beside-old' {
    Set-Sample after (New-Sample @($old))
    $result = Invoke-Delta @{addedCount='0'; retainedCorpseId=$old.corpseId; retainedInnerPawnId=$old.innerPawnId}
    if ($result.addedCount -ne 0 -or $null -ne $result.singleAdded) { throw 'Unexpected addition.' }
    $result
}
Test-Delta 'extra-other-kind' {
    Set-Sample after (New-Sample @($old, (New-Row Corpse_30 Pawn_30 Mech_Lifter), $new))
    Invoke-Delta @{kind=$new.kind}
} AssertionFailed
Test-Delta 'wrong-kind' {
    Set-Sample after $after
    Invoke-Delta @{kind='Mech_Lifter'}
} AssertionFailed
Test-Delta 'wrong-forbid-state' {
    Set-Sample after $after
    Invoke-Delta @{forbiddenToPlayer='false'}
} AssertionFailed
Test-Delta 'bind-existing-corpse-as-new' {
    Set-Sample after $after
    Invoke-Delta @{addedCorpseId=$old.corpseId}
} AssertionFailed
Test-Delta 'bind-existing-pawn-as-new' {
    Set-Sample after $after
    Invoke-Delta @{addedInnerPawnId=$old.innerPawnId}
} AssertionFailed
Test-Delta 'retain-state-changed' {
    $old.forbiddenToPlayer = $false
    Set-Sample after $after
    Invoke-Delta @{retainedCorpseId=$old.corpseId}
} AssertionFailed
Test-Delta 'same-corpse-swap-pawn' {
    $old.innerPawnId = 'Pawn_99'
    Set-Sample after $after
    Invoke-Delta
} AssertionFailed
Test-Delta 'different-corpse-reuses-baseline-pawn' {
    $new.innerPawnId = $old.innerPawnId
    Set-Sample after (New-Sample @($new))
    Invoke-Delta
} AssertionFailed
Test-Delta 'different-scope' {
    $after.rect = @{x=4; z=5; width=5; height=5}
    Set-Sample after $after
    Invoke-Delta
} AssertionFailed
Test-Delta 'different-map' {
    $after.mapId = 'Map_1'
    Set-Sample after $after
    Invoke-Delta
} AssertionFailed
Test-Delta 'different-game' {
    $after.gameId = '9f691cbac3be448b8b686ddd4343ab52'
    Set-Sample after $after
    Invoke-Delta
} AssertionFailed
Test-Delta 'duplicate-id' {
    Set-Sample after (New-Sample @($old, $new, $new))
    Invoke-Delta
} SemanticVerificationFailed
Test-Delta 'truncated-reply' {
    $after.truncated = $true
    $after.complete = $false
    $after.totalCount = 3
    Set-Sample after $after
    Invoke-Delta
} SemanticVerificationFailed
Test-Delta 'unregistered-sample' {
    Set-Sample after $after 'AssertEquals'
    Invoke-Delta
} StepError
