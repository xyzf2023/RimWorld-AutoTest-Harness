# 在后台 PowerShell 作业中加载，模拟游戏 Runtime Agent。
function Initialize-AgentFixture([string]$Prefix, [hashtable]$LaunchContext = @{}) {
    $script:fixturePrefix = $Prefix
    $script:fixtureToken = [Guid]::NewGuid().ToString('N')
    $script:fixturePipe = "RimWorldAutoTestHarness.$PID.$script:fixtureToken"
    $dir = Split-Path -Parent $Prefix
    $identity = [ordered]@{
        owner = 'Harness.Launcher'
        runId = Split-Path -Leaf $dir
        processId = $PID
        processStartTimeUtc = [Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().ToString('o')
    }
    foreach ($key in $LaunchContext.Keys) { $identity.Add($key, $LaunchContext[$key]) }
    [IO.File]::WriteAllText((Join-Path $dir 'RuntimeAgentToken.txt'), $script:fixtureToken)
    [IO.File]::WriteAllText((Join-Path $dir 'ProcessOwnership.json'), ($identity | ConvertTo-Json))
    [IO.File]::WriteAllText(($Prefix + '.ready'), 'ready')
}

function Wait-AgentFixtureConnection {
    $pipe = [IO.Pipes.NamedPipeServerStream]::new($script:fixturePipe, 'InOut', 1, 'Byte', 'Asynchronous')
    $cancellation = [Threading.CancellationTokenSource]::new()
    $connected = $false
    try {
        # 任务的 AsyncWaitHandle 由任务持有，同步完成时可能复用；不得手工关闭。
        $pending = $pipe.WaitForConnectionAsync($cancellation.Token)
        while (-not $pending.Wait(40)) {
            if (Test-Path -LiteralPath ($script:fixturePrefix + '.stop')) {
                $cancellation.Cancel()
                try { [void]$pending.GetAwaiter().GetResult() }
                catch [OperationCanceledException] { }
                return $null
            }
        }
        [void]$pending.GetAwaiter().GetResult()
        $connected = $true
        return $pipe
    }
    finally {
        $cancellation.Dispose()
        if (-not $connected) { $pipe.Dispose() }
    }
}

function Read-AgentFixtureRequest([IO.Stream]$Stream, [ref]$FrameLength) {
    $reader = [IO.BinaryReader]::new($Stream, [Text.Encoding]::UTF8, $true)
    try {
        try { $length = $reader.ReadInt32() } catch [IO.EndOfStreamException] { return $null }
        if ($length -le 0 -or $length -gt 1MB) { throw "Invalid agent frame length $length" }
        if ($null -ne $FrameLength) { $FrameLength.Value = $length }
        $bytes = $reader.ReadBytes($length)
        if ($bytes.Length -ne $length) { throw 'Incomplete agent request' }
        $request = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
        if ($request.protocolVersion -ne 1 -or $request.sessionId -cne $script:fixtureToken) { throw 'Invalid agent identity' }
        if ($request.command -eq 'tools.call') {
            $request | Add-Member -NotePropertyName call -NotePropertyValue ([pscustomobject]@{
                name = $request.args.toolName
                arguments = ($request.args.argumentsJson | ConvertFrom-Json)
            })
        }
        return $request
    }
    finally { $reader.Dispose() }
}

function Write-AgentFixtureFrame([IO.Stream]$Stream, $Response) {
    $body = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Response -Depth 70 -Compress))
    $writer = [IO.BinaryWriter]::new($Stream, [Text.Encoding]::UTF8, $true)
    try { $writer.Write([int]$body.Length); $writer.Write($body); $writer.Flush() } finally { $writer.Dispose() }
}

function Send-AgentFixtureResult([IO.Stream]$Stream, [string]$Id, $Result) {
    Write-AgentFixtureFrame $Stream ([ordered]@{
        protocolVersion = 1; requestId = $Id; success = $true
        result = @{payloadJson = ConvertTo-Json -InputObject $Result -Depth 60 -Compress}
    })
}

function Send-AgentFixtureError([IO.Stream]$Stream, [string]$Id, [string]$Message) {
    Write-AgentFixtureFrame $Stream ([ordered]@{
        protocolVersion = 1; requestId = $Id; success = $false
        error = @{errorCode = 'CommandFailed'; message = $Message}
    })
}
