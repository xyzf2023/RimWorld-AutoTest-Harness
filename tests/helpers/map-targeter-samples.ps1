# 此处只构造离线响应数据，供语义验收和传输夹具共用。
function New-MapTargeterSampleState([string]$Owner, $SessionId) {
    return [ordered]@{
        success = $true
        owner = $Owner
        gameId = 'test-game'
        mapId = 'Map_11'
        sessionId = $SessionId
        mapTargeting = $Owner -eq 'map'
        worldTargeting = $Owner -eq 'world'
        anyTargeting = $Owner -ne 'none'
    }
}

function New-MapTargeterSampleClick($X, $Z, $EntityId, [bool]$Accepted, $AfterSession) {
    $actualX = if ($null -eq $EntityId) { $X } else { 11 }
    $actualZ = if ($null -eq $EntityId) { $Z } else { 22 }
    return [ordered]@{
        success = $true
        command = 'click_map_target_cell'
        gameId = 'test-game'
        mapId = 'Map_11'
        sessionId = 'stage-1'
        requestedX = $X
        requestedZ = $Z
        requestedEntityId = $EntityId
        actualX = $actualX
        actualZ = $actualZ
        actualEntityId = $EntityId
        inputConsumed = $true
        validationPassed = $Accepted
        completedBranch = $Accepted
        accepted = $Accepted
        continuesTargeting = $null -ne $AfterSession
        afterSessionId = $AfterSession
        actionEffectVerified = $false
    }
}

function New-MapTargeterSampleCancel {
    return [ordered]@{
        success = $true
        command = 'cancel_current_targeter'
        gameId = 'test-game'
        changed = $true
        owner = 'map'
        afterOwner = 'none'
        beforeMapTargeting = $true
        beforeWorldTargeting = $false
        afterMapTargeting = $false
        afterWorldTargeting = $false
        mapId = 'Map_11'
        sessionId = 'stage-1'
        afterSessionId = $null
    }
}
