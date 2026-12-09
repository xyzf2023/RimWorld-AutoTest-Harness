param([string]$RunDir, [string]$Mode)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1')
$prefix = Join-Path $RunDir 'fixture'
Initialize-AgentFixture $prefix
$tools = @(
    'harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info',
    'rimworld/save_game','rimworld/load_game_ready','rimworld/list_saves','rimworld/pause_game',
    'rimworld/step_game_ticks','rimautotest/read_held_things','rimautotest/snapshot_scene'
)
$tick = 100
$savedTick = $null
$loaded = $false
$drop = $Mode -in @('landing','wrong-map','retained','stale-owner','truncated-absence','wrong-row-map','stale-first-row')
$state = @{ programState = 'Playing'; playable = $true; paused = $true; visualReady = $true
    mapCount = 2; currentMapId = 'Map_0'; gameId = 'Fixture_1' }

function New-Edge([string]$Parent, [string]$Child, [string]$Def, [int]$Depth) {
    return @{ parentId = $Parent; holderSlot = 'direct'; childId = $Child; defName = $Def
        stackCount = 1; reverseMatches = $true; reverseParentId = $Parent
        spawned = $false; mapId = $null; depth = $Depth }
}

function Read-HeldFixture($Request) {
    $anchor = $Request.anchorId
    $depth = if ($drop) { 1 } else { 2 }
    if ($Request.mapId -cne 'Map_7' -or $Request.holderSlot -cne 'direct' -or
        $Request.maxMembers -ne 12 -or $Request.maxDepth -ne $depth) { throw 'Incorrect held-things selector.' }
    $index = [array]::IndexOf(@('Thing_101','Thing_102'), $anchor)
    if ($index -lt 0) { throw "Unexpected anchor $anchor" }
    $hole = @('Thing_201','Thing_202')[$index]
    $pawn = @('Thing_301','Thing_302')[$index]
    if ($loaded -and $Mode -eq 'swap') { $pawn = @('Thing_302','Thing_301')[$index] }
    $edges = @()
    $issues = @()
    $truncated = $false
    if ($drop) {
        if ($tick -eq 100 -or ($loaded -and $Mode -eq 'retained' -and $index -eq 1)) {
            $edges += New-Edge $anchor $pawn 'Human' 1
        }
        if ($loaded -and $tick -gt 100 -and $Mode -eq 'truncated-absence') {
            $truncated = $true
            $issues += @{code='MemberLimit';parentId=$anchor;childId=$null;message='Incomplete fixture result.'}
        }
    } else {
        $edges += New-Edge $anchor $hole 'Container' 1
        if ((-not $loaded) -or $Mode -notin @('reference-only','lost')) {
            $edges += New-Edge $hole $pawn 'Human' 2
        }
        if ($loaded -and $Mode -eq 'reverse') {
            $edges[1].reverseParentId = 'Thing_202'
            $edges[1].reverseMatches = $false
        }
        if ($loaded -and $Mode -eq 'double-parent') {
            $edges += New-Edge $anchor 'Thing_202' 'Container' 1
            $edges += New-Edge 'Thing_202' $pawn 'Human' 2
        }
        if ($loaded -and $Mode -eq 'reordered') { [array]::Reverse($edges) }
    }
    $result = @{success=$true; readOnly=$true; complete=(-not $truncated); truncated=$truncated
        anchorId=$anchor; mapId='Map_7'; holderSlot='direct'; tick=$tick; maxDepth=$depth; maxMembers=12
        edges=$edges; issues=$issues; returnedCount=$edges.Count }
    if ($loaded -and $Mode -eq 'reference-only') { $result.businessReference = $pawn }
    if ($loaded -and $Mode -eq 'missing-anchor') {
        $result.success = $result.complete = $false
        $result.edges = @()
        $result.returnedCount = 0
        $result.issues = @(@{code='AnchorNotFound';parentId=$anchor;childId=$null;message='Absent from fixture.'})
    }
    return $result
}

while (-not (Test-Path -LiteralPath ($prefix + '.stop'))) {
    $stream = Wait-AgentFixtureConnection
    if ($null -eq $stream) { break }
    try {
        $request = Read-AgentFixtureRequest $stream
        if ($null -eq $request) { continue }
        if ($request.command -eq 'tools.list') {
            Send-AgentFixtureResult $stream $request.requestId $tools
            continue
        }
        $inputArgs = $request.call.arguments
        switch ($request.call.name) {
            'harness/get_status' { $response = @{ success=$true; state=$state } }
            'harness/list_logs' { $response = @{ success=$true; count=0; logs=@() } }
            'harness/list_operations' { $response = @{ success=$true; count=0; operations=@() } }
            'rimworld/get_game_info' { $response = @{ success=$true; state=$state; ticksGame=$tick } }
            'rimworld/pause_game' { $response = @{ success=$true; paused=$true } }
            'rimworld/step_game_ticks' { $tick += $inputArgs.ticks; $response = @{ success=$true; advancedTicks=$inputArgs.ticks } }
            'rimworld/save_game' { $savedTick=$tick; $response=@{ success=$true; saveName=$inputArgs.saveName } }
            'rimworld/list_saves' { $response=@{success=$true; saves=@(@{name='HeldFixture'})} }
            'rimworld/load_game_ready' {
                if ($null -eq $savedTick -or $inputArgs.saveName -cne 'HeldFixture') { throw 'Unknown fixture save.' }
                $loaded=$true; $tick=$savedTick; $state.gameId='Fixture_2'
                $response=@{success=$true;saveName='HeldFixture';state=$state}
            }
            'rimautotest/read_held_things' { $response = Read-HeldFixture $inputArgs }
            'rimautotest/snapshot_scene' {
                if ($inputArgs.mapId -cne 'Map_7' -or $inputArgs.category -cne 'pawn' -or
                    $inputArgs.entityId -cnotin @('Thing_301','Thing_302')) { throw 'Incorrect landing selector.' }
                $entities = @()
                if ($tick -gt 100 -and ($Mode -ne 'wrong-map' -or $inputArgs.entityId -ceq 'Thing_301')) {
                    $independent = $Mode -ne 'stale-owner' -or $inputArgs.entityId -cne 'Thing_302'
                    $rowMap = if ($Mode -eq 'wrong-row-map' -and $inputArgs.entityId -eq 'Thing_302') { 'Map_0' } else { 'Map_7' }
                    $entities += @{entityId=$inputArgs.entityId; mapId=$rowMap; spawned=$true; entityKind='pawn'
                        independentOnMap=$independent}
                }
                $first = $entities[0]
                if ($Mode -eq 'stale-first-row' -and $inputArgs.entityId -ceq 'Thing_302') {
                    $first = $first.Clone()
                    $first.entityId='Thing_301'
                }
                $response=@{success=$true; readOnly=$true; truncated=$false; mapId='Map_7'; entityId=$inputArgs.entityId
                    returnedCount=$entities.Count; totalCount=$entities.Count; entities=$entities; firstEntity=$first}
            }
            default { throw "Unexpected fixture command $($request.call.name)" }
        }
        if ($request.call.name -in @('rimautotest/read_held_things','rimautotest/snapshot_scene','rimworld/save_game','rimworld/load_game_ready')) {
            $sample = @{tool=$request.call.name; arguments=$inputArgs; response=$response; simulatedGame=$state.gameId}
            [IO.File]::AppendAllText((Join-Path $RunDir 'samples.jsonl'), ($sample | ConvertTo-Json -Depth 10 -Compress) + [Environment]::NewLine)
        }
        Send-AgentFixtureResult $stream $request.requestId $response
    } finally { $stream.Dispose() }
}
