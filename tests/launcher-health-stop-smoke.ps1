$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repoRoot = Split-Path -Parent $PSScriptRoot
$tokens = $null
$errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot 'launcher\run-tests.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw $errors[0] }
$functions = @{}
foreach ($fn in $ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst]}, $true)) {
    $functions[$fn.Name] = $fn.Extent.Text
}
function Check([bool]$Condition, [string]$Name) {
    if (!$Condition) { throw $Name }
    Write-Host "[PASS] $Name"
}

& {
    foreach ($name in @('Get-OptionalProp', 'Test-AgentHealth')) { . ([scriptblock]::Create($functions[$name])) }
    $runTools = 'fixture'
    $AgentHealthFailureThreshold = 3
    foreach ($name in @('agentHealthPollCount','agentHealthResponseCount','agentHealthFailures','agentHealthPausedObservations','agentHealthStalledPolls')) {
        Set-Variable -Scope Script -Name $name -Value 0
    }
    $script:agentHealthPausedObserved = $false
    $script:agentHealthLastTick = $null
    $script:agentHealthFirstTick = $null
    $statusResult = @{gameTick=10; paused=$true}
    function Invoke-HarnessAgentCommand { @{success=$true; result=[pscustomobject]$statusResult} }
    for ($i=1; $i -le 2; $i++) {
        $null = Test-AgentHealth 100 'fixture' 'token'
        Check ($script:agentHealthPausedObservations -eq $i) "暂停第 $i 次观测仅计一次"
    }
    $pausedAt = $script:agentHealthLastPausedAtUtc
    $statusResult = @{gameTick=11}
    $null = Test-AgentHealth 100 'fixture' 'token'
    Check ($script:agentHealthPausedObserved -and $script:agentHealthPausedObservations -eq 2 -and $script:agentHealthLastPausedAtUtc -ceq $pausedAt) '恢复运行及缺失 paused 字段保留暂停历史'
    $null = Test-AgentHealth 100 'fixture' 'token'
    $statusResult.paused = $true
    $null = Test-AgentHealth 100 'fixture' 'token'
    Check ($script:agentHealthStalledPolls -eq 0 -and $script:agentHealthPausedObservations -eq 3) '暂停清空此前停滞证据'
    $statusResult.paused = $false
    $null = Test-AgentHealth 100 'fixture' 'token'
    $null = Test-AgentHealth 100 'fixture' 'token'
    $failure = Test-AgentHealth 100 'fixture' 'token'
    Check ($failure.type -ceq 'GAME_TICK_STALLED' -and $script:agentHealthPausedObserved) '恢复后按阈值判断停滞且不抹去暂停历史'
}

# 进程、时钟、休眠与终止命令全部替换，绝不接触实际进程。
foreach ($case in @(
    @{Name='优雅关闭只等待一个窗口'; Token='token'; Skip=$false; Seconds=16; GraceCalls=1; Own=$true; Recheck=$true; Natural=$false; Ack=$true},
    @{Name='未确认的关闭请求也不叠加等待'; Token='token'; Skip=$false; Seconds=16; GraceCalls=1; Own=$true; Recheck=$true; Natural=$false; Ack=$false},
    @{Name='SkipGraceful 使用指定宽限'; Token='token'; Skip=$true; Seconds=3; GraceCalls=0; Own=$true; Recheck=$true; Natural=$false; Ack=$false},
    @{Name='无 token 使用指定宽限'; Token=''; Skip=$false; Seconds=3; GraceCalls=0; Own=$true; Recheck=$true; Natural=$false; Ack=$false},
    @{Name='强杀前归属变化必须拒绝'; Token='token'; Skip=$false; Seconds=16; GraceCalls=1; Own=$true; Recheck=$false; Natural=$false; Ack=$true},
    @{Name='初始归属失败不等待不终止'; Token='token'; Skip=$false; Seconds=0; GraceCalls=0; Own=$false; Recheck=$false; Natural=$false; Ack=$true},
    @{Name='自然退出无需强杀'; Token='token'; Skip=$false; Seconds=0; GraceCalls=1; Own=$true; Recheck=$true; Natural=$true; Ack=$true}
)) {
    & {
        . ([scriptblock]::Create($functions['Stop-HarnessOwnedProcess']))
        $clock = @{Seconds=0; Alive=$true; Checks=0; Kills=0; Requests=0}
        function Get-Date { [datetime]'2026-12-03T00:00:00Z' + [timespan]::FromSeconds($clock.Seconds) }
        function Start-Sleep { param($Milliseconds) $clock.Seconds++ }
        function Get-Process { param($Id, $ErrorAction) if ($clock.Alive) { @{Id=$Id} } }
        function Assert-HarnessOwnership {
            $clock.Checks++
            if ($clock.Checks -eq 1) { return $case.Own }
            return $case.Recheck
        }
        function Request-GracefulShutdown {
            $clock.Requests++
            if ($case.Natural) { $clock.Alive=$false }
            @{requested=$true; acknowledged=$case.Ack}
        }
        function Stop-Process { param($Id, [switch]$Force, $ErrorAction) $clock.Kills++; $clock.Alive=$false }
        $result = Stop-HarnessOwnedProcess -ProcessId 100 -ExpectedStartTimeUtc 'fixture' -Context 'fixture' -GraceSeconds 2 -GracefulWaitSeconds 15 -SkipGraceful:$case.Skip -AgentToken $case.Token
        $expectedKill = [int]($case.Own -and $case.Recheck -and !$case.Natural)
        $expectedChecks = if ($case.Own -and !$case.Natural) { 2 } else { 1 }
        Check ($clock.Seconds -eq $case.Seconds -and $clock.Requests -eq $case.GraceCalls -and $clock.Kills -eq $expectedKill -and $clock.Checks -eq $expectedChecks -and $result -eq ($case.Own -and $case.Recheck)) $case.Name
    }
}
# 直接执行主循环的真实等待片段，用假进程核对退出唤醒与句柄访问边界。
$wait = $ast.FindAll({param($n)
    $n -is [Management.Automation.Language.IfStatementAst] -and
    $n.Extent.Text -match '^if \(\$null -ne \$process -and -not \$process.HasExited\)' -and
    $n.Extent.Text.Contains('$process.WaitForExit(500)')
}, $true) | Select-Object -First 1
Check ($null -ne $wait) '主循环使用进程退出事件等待'
$waitLoop = [scriptblock]::Create('for ($iter = 0; $iter -lt 1; $iter++) { ' + $wait.Extent.Text + ' }')
foreach ($exited in @($false,$true)) {
    $process = [pscustomobject]@{HasExited=$exited;Calls=0;Milliseconds=0}
    $process | Add-Member ScriptMethod WaitForExit { param($milliseconds) $this.Calls++; $this.Milliseconds=$milliseconds; return $true }
    & $waitLoop
    Check ($process.Calls -eq [int](-not $exited)) '只在进程存在且尚未退出时访问等待句柄'
    if (-not $exited) { Check ($process.Milliseconds -eq 500) '保留 500 毫秒超时上限，提前退出立即进入下一轮校验' }
}
$process=$null
& $waitLoop
Check $true '空进程不访问等待句柄'
Write-Host 'Launcher health/stop smoke: PASS'
