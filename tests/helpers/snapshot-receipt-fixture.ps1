function New-Save([string]$MapId='Map_0', [int]$Tick=100) {
    $saveId = [guid]::NewGuid().ToString('N')
    $fields = @{operationId=$saveId; saveOperationId=$saveId; saveName='Pinned'
        runId='offline-snapshot-fixture'; processId=1536; processStartUtc='2026-11-20T08:00:00.0000000Z'
        gameId=$oldGame; mapId=$MapId; ticksGame=$Tick; byteEvidence='writtenSave'; sha256=('A'*64)}
    $reply = ConvertTo-Sample @{success=$true; receipt=$fields}
    $saved = $receipt.GetMethod('VerifySaveReply', $methods).Invoke($null, @($reply,'Pinned',$saveId))
    $record = ConvertTo-Sample @{command='scenario.save'; ok=$true; verified=$true; saveName='Pinned'}
    $record.Add('receipt', $saved)
    [void]$domain.GetType().GetMethod('RecordSave', $methods).Invoke($domain, @( $record ))
    @{fields=$fields; receipt=$saved}
}

function New-Load($Save, [hashtable]$Overrides = @{}, [int]$Tick=101) {
    # 锁定输入、回调、就绪与独立终样都是合成回包；比对调用生产回执校验。
    [void]$domain.GetType().GetMethod('BeginLoad', $methods).Invoke($domain, @())
    $loadId = [guid]::NewGuid().ToString('N')
    $fields = $Save.fields.Clone()
    $fields.operationId=$loadId
    $fields.byteEvidence='lockedScribeInput'
    $fields.previousGameId=$oldGame
    $fields.gameId=$newGame
    $fields.callbackGameId=$newGame
    $fields.callbackMapId=$Save.fields.mapId
    $fields.callbackTicksGame=$Save.fields.ticksGame
    $fields.ticksGame=$Tick
    foreach ($key in $Overrides.Keys) { $fields[$key]=$Overrides[$key] }
    $reply = ConvertTo-Sample @{success=$true; saveName='Pinned'; receipt=$fields}
    $loaded = $receipt.GetMethod('VerifyLoadReply', $methods).Invoke($null, @($reply,$Save.receipt,$loadId))
    $info = ConvertTo-Sample @{ticksGame=$Tick; state=@{paused=$true; playable=$true; gameId=$newGame; currentMapId=$Save.fields.mapId}}
    $final = $receipt.GetMethod('VerifyCurrentGame', $methods).Invoke($null, @($loaded, $info))
    $record = ConvertTo-Sample @{command='scenario.load'; ok=$true; verified=$true; saveName='Pinned'}
    $record.Add('receipt', $loaded)
    $record.Add('finalSample', $final)
    [void]$domain.GetType().GetMethod('RecordLoad', $methods).Invoke($domain, @($Save.receipt,$record))
    $context.SetResult('loaded', $record)
}
