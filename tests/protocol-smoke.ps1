[CmdletBinding()]
param([string]$ControllerExe = (Join-Path $PSScriptRoot '../bin/controller/RimWorldAutoTestHarness.Controller.exe'))
$ErrorActionPreference = 'Stop'
$fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$run = Join-Path ([IO.Path]::GetTempPath()) ('rath-native-protocol-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $run | Out-Null
$prefix = Join-Path $run 'server'

$job = Start-Job -ArgumentList $prefix, $fixtureHelper -ScriptBlock {
    param($prefix, $fixtureHelper)
    $ErrorActionPreference = 'Stop'
    . $fixtureHelper
    Initialize-AgentFixture $prefix
    while ($pipe = Wait-AgentFixtureConnection) {
        try {
            $request = Read-AgentFixtureRequest $pipe
            $id = $request.requestId
            if ($request.command -eq 'tools.list') {
                $echoTool = @{name='fixture/echo'; inputSchema=@{type='object';properties=@{ticks=@{type='integer'}}}}
                $tools = @($echoTool,'fixture/fail','fixture/mismatch','fixture/version','fixture/malformed')
                if (Test-Path ($prefix + '.duplicate')) { $tools += 'fixture/echo' }
                if (Test-Path ($prefix + '.invalid')) { $tools += @{name='broken'; inputSchema=1} }
                Send-AgentFixtureResult $pipe $id $tools
                continue
            }
            if ($request.command -ne 'tools.call') { throw "Unexpected command $($request.command)" }
            switch ($request.call.name) {
                'fixture/echo' { Send-AgentFixtureResult $pipe $id $request.call.arguments }
                'fixture/fail' { Send-AgentFixtureError $pipe $id 'Test failure from tool' }
                'fixture/mismatch' { Send-AgentFixtureResult $pipe 'wrong-id' $null }
                'fixture/version' { Write-AgentFixtureFrame $pipe @{protocolVersion=2; requestId=$id; success=$true; result=@{payloadJson='{}'}} }
                'fixture/malformed' { Write-AgentFixtureFrame $pipe @{protocolVersion=1; requestId=$id; success=$false; error='broken'} }
                default { throw 'Controller called a tool absent from discovery.' }
            }
        }
        finally { $pipe.Dispose() }
    }
}

function Invoke-Case([string[]]$Command, [int]$Exit, [string]$ErrorKind) {
    $raw = & $ControllerExe --run-dir $run --connect-timeout 3 --request-timeout 3 @Command | Out-String
    $actualExit = $LASTEXITCODE
    $response = $raw | ConvertFrom-Json
    if ($actualExit -ne $Exit -or [string]$response.errorKind -ne $ErrorKind) {
        throw "Unexpected CLI result for $Command (exit $actualExit): $raw"
    }
    if ($raw.Contains([IO.File]::ReadAllText((Join-Path $run 'RuntimeAgentToken.txt')))) { throw 'Session token in CLI output' }
    return $response
}

try {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (-not (Test-Path ($prefix + '.ready'))) {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Fixture did not start' }
        Start-Sleep -Milliseconds 40
    }
    $tools = Invoke-Case @('tools','--detail','--full') 0 ''
    if ($tools.toolCount -ne 5 -or $tools.tools -notcontains 'fixture/echo') { throw 'Tool list was lost' }
    $descriptor = $tools.descriptors | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object name -eq 'fixture/echo'
    if ($descriptor.inputSchema.properties.ticks.type -ne 'integer') { throw 'Tool input schema was lost' }
    $echo = Invoke-Case @('call','--tool','fixture/echo','--args-json','{"ticks":7}') 0 ''
    if ($echo.result.ticks -ne 7) { throw 'Tool result was not decoded as an object' }
    $null = Invoke-Case @('call','--tool','fixture/absent') 1 'CapabilityMissing'
    $null = Invoke-Case @('call','--tool','fixture/fail') 1 'ToolCallFailed'
    foreach ($bad in @('mismatch','version','malformed')) {
        $null = Invoke-Case @('call','--tool',('fixture/' + $bad)) 2 'BridgeProtocolError'
    }
    foreach ($bad in @('.duplicate','.invalid')) {
        [IO.File]::WriteAllText(($prefix + $bad), 'enabled')
        try { $null = Invoke-Case @('tools') 2 'BridgeProtocolError' } finally { [IO.File]::Delete($prefix + $bad) }
    }
    $ownerPath = Join-Path $run 'ProcessOwnership.json'
    $owner = Get-Content $ownerPath -Raw | ConvertFrom-Json
    $owner.processStartTimeUtc = [DateTime]::UtcNow.AddDays(-10).ToString('o')
    [IO.File]::WriteAllText($ownerPath, ($owner | ConvertTo-Json))
    $null = Invoke-Case @('tools') 2 'BridgeConnectionFailed'
    Write-Host '[PASS] Native tool discovery, round trip, unsupported tool, failed tool, correlation, version, malformed error and stale owner'
}
finally {
    [IO.File]::WriteAllText(($prefix + '.stop'), 'stop')
    Wait-Job $job -Timeout 5 | Out-Null
    try { Receive-Job $job | Out-Null } finally { Remove-Job $job -Force }
}
exit 0
