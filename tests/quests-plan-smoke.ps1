#requires -Version 7
param(
    [Parameter(Mandatory)][string]$Samples,
    [Parameter(Mandatory)][string]$Output,
    [string]$ControllerExe = (Join-Path $PSScriptRoot '../bin/controller/RimWorldAutoTestHarness.Controller.exe')
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$entry = [Reflection.Assembly]::LoadFrom($exe).EntryPoint
$run = [IO.Directory]::CreateDirectory((Join-Path $Output ([guid]::NewGuid().ToString('N')))).FullName
$sequence = [Collections.Generic.List[object]]::new()
$plans = [Collections.Generic.List[string]]::new()
$expected = [ordered]@{}
function Get-Sample($name) {
    Get-Content -LiteralPath (Join-Path $Samples "$name.json") -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
}
function Read-Step($sampleName, $result, $id = $null, $root = 'TargetQuest', $limit = 128, $idRef = $null) {
    $reply = Get-Sample $sampleName
    $argsExpected = @{limit=$limit}
    $attrs = @()
    if ($null -ne $id) {
        $argsExpected.questId = $id
        $value = if ($idRef) { $idRef } else { $id }
        $attrs += 'questId="{0}"' -f $value
    }
    if ($root) { $argsExpected.rootDef=$root; $attrs += 'rootDef="{0}"' -f $root }
    if ($limit -ne 128) { $attrs += 'limit="{0}"' -f $limit }
    $sequence.Add(@{arguments=$argsExpected; response=$reply})
    '<SnapshotQuests {0} result="{1}"/>' -f ($attrs -join ' '), $result
}
function Delta($added, $removed, $changed) {
    '<AssertQuestDelta before="$before" after="$after" addedCount="{0}" removedCount="{1}" changedCount="{2}" result="delta"/>' -f $added,$removed,$changed
}
function Add-Case($name, $steps, $failure = '', $kind = '') {
    $plans.Add(('<TestCase id="Quest.{0}"><Act>{1}</Act></TestCase>' -f $name, ($steps -join [Environment]::NewLine)))
    $expected["Quest.$name"] = @{element=$failure;kind=$kind}
}
$ongoing = '<AssertQuests actual="$tracked" expected=''[{"questId":"$delta.singleAdded.questId","rootDef":"TargetQuest","state":"Ongoing"}]''/>'
$empty = '<AssertQuests actual="$after" expected="[]"/>'
Add-Case 'same-root-new-id-no-letter-input' @(
    Read-Step before before
    Read-Step after after
    Delta 1 0 0
    '<AssertEquals actual="$delta.singleAdded.questId" expected="64"/>'
    Read-Step ongoing tracked 64 TargetQuest 128 '$delta.singleAdded.questId'
    $ongoing
)
Add-Case 'state-only' @(
    Read-Step ongoing before 64
    Read-Step ended after 64
    Delta 0 0 1
    '<AssertEquals actual="$delta.singleChanged.questId" expected="64"/>'
    '<AssertEquals actual="$delta.singleChanged.beforeState" expected="Ongoing"/>'
    '<AssertEquals actual="$delta.singleChanged.afterState" expected="EndedFailed"/>'
)
Add-Case 'removed-only' @(
    Read-Step after before
    Read-Step removed after
    Delta 0 1 0
    '<AssertEquals actual="$delta.singleRemoved.state" expected="Ongoing"/>'
)
Add-Case 'no-candidate' @((Read-Step empty before), (Read-Step empty after), (Delta 0 0 0), $empty)
Add-Case 'no-new-despite-old' @((Read-Step before before), (Read-Step before after), (Delta 0 0 0))
Add-Case 'old-is-not-new' @((Read-Step before before), (Read-Step before after), (Delta 1 0 0)) AssertQuestDelta AssertionFailed
Add-Case 'change-is-not-addition' @((Read-Step after before), (Read-Step changed after), (Delta 1 0 0)) AssertQuestDelta AssertionFailed
Add-Case 'wrong-id-same-root' @((Read-Step ongoing after 64), '<AssertQuests actual="$after" expected=''[{"questId":31,"rootDef":"TargetQuest","state":"Ongoing"}]''/>') AssertQuests AssertionFailed
Add-Case 'unfiltered-exact-set' @((Read-Step all before $null $null), (Read-Step all after $null $null), '<AssertQuests actual="$after" expected="$before.entries"/>')
Add-Case 'truncated-set' @((Read-Step truncated after $null TargetQuest 1), '<AssertQuests actual="$after" expected="$after.entries"/>') AssertQuests
Add-Case 'truncated-delta' @((Read-Step truncated before $null TargetQuest 1), (Read-Step truncated after $null TargetQuest 1), (Delta 0 0 0)) AssertQuestDelta
Add-Case 'root-scope' @((Read-Step after before), (Read-Step all after $null $null), (Delta 2 0 0)) AssertQuestDelta
Add-Case 'id-scope' @((Read-Step after before), (Read-Step ongoing after 64), (Delta 0 1 0)) AssertQuestDelta
Add-Case 'new-game' @((Read-Step empty before), (Read-Step reloaded after), (Delta 0 0 0)) AssertQuestDelta
Add-Case 'reversed-tick' @((Read-Step removed before), (Read-Step before after), (Delta 0 0 0)) AssertQuestDelta
Add-Case 'wrong-reply-selector' @((Read-Step after after 31), $empty) SnapshotQuests SemanticVerificationFailed
Add-Case 'duplicate-id' @((Read-Step after after), $empty) SnapshotQuests SemanticVerificationFailed
$sequence[$sequence.Count-1].response.entries[1].questId = $sequence[$sequence.Count-1].response.entries[0].questId
Add-Case 'history-coverage-missing' @((Read-Step empty after), $empty) SnapshotQuests SemanticVerificationFailed
$sequence[$sequence.Count-1].response.Remove('includesHistorical')
Add-Case 'rows-missing' @((Read-Step empty after), $empty) SnapshotQuests SemanticVerificationFailed
$sequence[$sequence.Count-1].response.Remove('entries')
Add-Case 'false-completeness' @((Read-Step truncated after $null TargetQuest 1), $empty) SnapshotQuests SemanticVerificationFailed
$sequence[$sequence.Count-1].response.complete = $true
Add-Case 'id-cannot-switch-root' @((Read-Step all before $null $null), (Read-Step all after $null $null), (Delta 0 0 0)) AssertQuestDelta
$sequence[$sequence.Count-1].response.entries[0].rootDef = 'AnotherRoot'
Add-Case 'combined-changes-at-same-count' @(
    Read-Step after before
    Read-Step changed after
    Delta 1 1 1
    '<AssertEquals actual="$delta.singleAdded.questId" expected="90"/>'
    '<AssertEquals actual="$delta.singleRemoved.questId" expected="31"/>'
    '<AssertEquals actual="$delta.singleChanged.questId" expected="64"/>'
)
$newRow = $sequence[$sequence.Count-1].response.entries | Where-Object { $_.questId -eq 31 }
$newRow.questId = 90
$newRow.state = 'Ongoing'

$plan = Join-Path $run 'quests.xml'
[IO.File]::WriteAllText($plan, ('<TestPlan version="1" observeFramePerformance="false">{0}</TestPlan>' -f ($plans -join [Environment]::NewLine)))
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$prefix = Join-Path $run 'fixture'
$job = Start-ThreadJob -ArgumentList $helper,$prefix,$sequence -ScriptBlock {
    param($helper,$prefix,$sequence)
    $ErrorActionPreference = 'Stop'
    . $helper
    Initialize-AgentFixture $prefix
    $state = @{programState='Playing'; playable=$true; paused=$true; visualReady=$true; mapCount=1; currentMapId='Map_1'}
    $tools = @('rimautotest/snapshot_quests','harness/get_status','harness/list_operations','harness/list_logs','rimworld/get_game_info')
    $index = 0
    while ($pipe = Wait-AgentFixtureConnection) {
        try {
            $req = Read-AgentFixtureRequest $pipe
            if (!$req) { continue }
            if ($req.command -ceq 'tools.list') { Send-AgentFixtureResult $pipe $req.requestId $tools; continue }
            switch ($req.call.name) {
                'harness/get_status' { $reply = @{success=$true; state=$state} }
                'harness/list_operations' { $reply = @{success=$true; operations=@(); count=0} }
                'harness/list_logs' { $reply = @{success=$true; logs=@(); count=0} }
                'rimworld/get_game_info' { $reply = @{success=$true; state=$state; ticksGame=100} }
                'rimautotest/snapshot_quests' {
                    $item = $sequence[$index++]
                    $arguments = $req.call.arguments
                    if ($item.arguments.Count -ne @($arguments.psobject.Properties).Count) { throw "Wrong selector count at read $index." }
                    foreach ($key in $item.arguments.Keys) {
                        if ($item.arguments[$key] -cne $arguments.$key) { throw "Wrong $key at read $index." }
                    }
                    $reply = $item.response
                }
                default { throw "Unexpected tool $($req.call.name)." }
            }
            Send-AgentFixtureResult $pipe $req.requestId $reply
        } finally { $pipe.Dispose() }
    }
    if ($index -ne $sequence.Count) { throw "Consumed $index of $($sequence.Count) samples." }
}
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (!(Test-Path -LiteralPath ($prefix + '.ready'))) {
        if ($job.State -in 'Completed','Failed' -or [DateTime]::UtcNow -gt $deadline) { throw 'Fixture startup failed.' }
        Start-Sleep -Milliseconds 50
    }
    $argv = [string[]]@('--run-dir',$run,'--connect-timeout','5','--request-timeout','6','test-plan','--file',$plan)
    $exitCode = $entry.Invoke($null,(,$argv))
    $report = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $run 'TestPlanResult.json') | ConvertFrom-Json
    if ($exitCode -ne 2 -or $report.cases.Count -ne $expected.Count) { throw "Incomplete plan or unexpected exit $exitCode." }
    foreach ($case in $report.cases) {
        $failure = $expected[$case.id]
        $failedSteps = @($case.phases.act | Where-Object { $_.status -in 'FAIL','ERROR' })
        if ($failure.element) {
            if ($failedSteps.Count -eq 1 -and $failedSteps[0].element -ceq $failure.element -and
                (!$failure.kind -or $failedSteps[0].errorKind -ceq $failure.kind)) { continue }
        } elseif ($case.status -ceq 'PASS') { continue }
        throw "Unexpected result for $($case.id): $($case.status) $($failedSteps.element) $($failedSteps.errorKind) $($failedSteps.message)"
    }
    Write-Host "$($report.cases.Count) XML cases matched. Evidence: $run"
} finally {
    [IO.File]::WriteAllText(($prefix + '.stop'),'stop')
    Wait-Job $job -Timeout 8 | Out-Null
    if ($job.State -eq 'Running') { Stop-Job $job }
    try { Receive-Job $job | Out-Null } finally { Remove-Job $job }
}
