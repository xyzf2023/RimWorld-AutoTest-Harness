#requires -Version 5.1
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1')
$root = Join-Path ([IO.Path]::GetTempPath()) ('agent-fixture-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
try {
    Initialize-AgentFixture (Join-Path $root 'fixture')
    # 客户端提前开始连接，覆盖同步完成任务及连续复用同一管道名的路径。
    for ($i = 0; $i -lt 128; $i++) {
        $client = [IO.Pipes.NamedPipeClientStream]::new('.', $script:fixturePipe, 'InOut', 'Asynchronous')
        $server = $null
        try {
            $connection = $client.ConnectAsync(3000)
            $server = Wait-AgentFixtureConnection
            if (-not $connection.Wait(3000) -or $null -eq $server -or -not $server.IsConnected) {
                throw "第 $i 次模拟连接失败。"
            }
        } finally {
            if ($server) { $server.Dispose() }
            $client.Dispose()
        }
    }
    [IO.File]::WriteAllText((Join-Path $root 'fixture.stop'),'stop')
    $watch = [Diagnostics.Stopwatch]::StartNew()
    if ($null -ne (Wait-AgentFixtureConnection) -or $watch.Elapsed.TotalSeconds -gt 3) {
        throw '停止标记未及时取消管道等待。'
    }
    # 取消后仍可重新监听，证明没有遗留管道实例或未完成等待。
    Remove-Item -LiteralPath (Join-Path $root 'fixture.stop')
    $client = [IO.Pipes.NamedPipeClientStream]::new('.', $script:fixturePipe, 'InOut', 'Asynchronous')
    $server = $null
    try {
        $connection = $client.ConnectAsync(3000)
        $server = Wait-AgentFixtureConnection
        if (-not $connection.Wait(3000) -or -not $server.IsConnected) { throw '取消后无法重新监听。' }
    } finally {
        if ($server) { $server.Dispose() }
        $client.Dispose()
    }
    Write-Host '[PASS] 128 次连续模拟连接、停止取消及取消后重新监听'
} finally { Remove-Item -LiteralPath $root -Recurse -Force }
