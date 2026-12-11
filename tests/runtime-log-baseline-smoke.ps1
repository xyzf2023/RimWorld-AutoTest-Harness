#requires -Version 7
[CmdletBinding()]
param([string]$ControllerExe = (Join-Path $PSScriptRoot '../bin/controller/RimWorldAutoTestHarness.Controller.exe'))
$ErrorActionPreference = 'Stop'
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
foreach ($mode in @('incremental','missing-latest','empty-initial','malformed-boundary')) {
    $dir = Join-Path ([IO.Path]::GetTempPath()) ('rath-log-baseline-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($dir)
    $prefix = Join-Path $dir 'agent'
    $plan = Join-Path $dir 'plan.xml'
    [IO.File]::WriteAllText($plan, '<TestPlan version="1" observeFramePerformance="false"><TestCase id="First"><Assert><AssertTrue value="true" /></Assert></TestCase><TestCase id="Second"><Assert><AssertNoErrorLog /></Assert></TestCase></TestPlan>')
    $job = Start-Job -ArgumentList $helper,$prefix,$mode -ScriptBlock {
        param($helper,$prefix,$mode)
        $ErrorActionPreference='Stop'
        . $helper
        Initialize-AgentFixture $prefix
        $boundary = 0
        $logs = [Collections.Generic.List[object]]::new()
        if ($mode -ne 'empty-initial') { $logs.Add(@{Sequence=10;Level='Message';Message='initial'}) }
        while ($null -ne ($stream = Wait-AgentFixtureConnection)) {
            try {
                # 模拟既有短连接端，兼查客户端对已关闭空闲连接的重连。
                $r = Read-AgentFixtureRequest $stream
                if ($null -eq $r) { continue }
                if ($r.command -eq 'tools.list') {
                    Send-AgentFixtureResult $stream $r.requestId @('harness/get_status','rimworld/get_game_info','harness/list_logs','harness/list_operations')
                    continue
                }
                switch ($r.call.name) {
                    'harness/list_logs' {
                        $a = $r.call.arguments
                        [IO.File]::AppendAllText(($prefix+'.wire'), (($a | ConvertTo-Json -Compress) + "`n"))
                        if ($a.limit -eq 1) {
                            $boundary++
                            if ($boundary -eq 2) {
                                # 先例尾部的积压多于一页，第二例必须采用尾序号而非本页末条。
                                for ($i=11;$i -le 620;$i++) { $logs.Add(@{Sequence=$i;Level=$(if($i -eq 11){'Error'}else{'Message'});Message="tail $i"}) }
                            }
                        }
                        $entries = @($logs)
                        if ($null -ne $a.afterSequence) { $entries = @($entries | Where-Object sequence -gt ([long]$a.afterSequence) | Select-Object -First $a.limit) }
                        else { $entries = @($entries | Select-Object -Last $a.limit) }
                        $result = @{logs=$entries}
                        if ($mode -ne 'missing-latest') { $result.latestSequence = if ($logs.Count) { $logs[$logs.Count-1].sequence } else { 0 } }
                        if ($mode -eq 'malformed-boundary' -and $a.limit -eq 1) { $result=@{latestSequence=99999} }
                        Send-AgentFixtureResult $stream $r.requestId $result
                    }
                    'harness/list_operations' { Send-AgentFixtureResult $stream $r.requestId @{operations=@()} }
                    default { Send-AgentFixtureResult $stream $r.requestId @{success=$true;ticksGame=100;state=@{programState='Playing';playable=$true;paused=$true;headless=$false;mapCount=1}} }
                }
            } finally { $stream.Dispose() }
        }
    }
    try {
        $watch=[Diagnostics.Stopwatch]::StartNew()
        while (-not [IO.File]::Exists($prefix+'.ready')) {
            if ($watch.Elapsed.TotalSeconds -gt 10 -or $job.State -eq 'Failed') { throw '日志夹具未启动' }
            Start-Sleep -Milliseconds 30
        }
        $console = & $ControllerExe --run-dir $dir test-plan --file $plan 2>&1 | Out-String
        $result = Get-Content (Join-Path $dir 'TestPlanResult.json') -Raw | ConvertFrom-Json
        if ($result.cases.Count -ne 2 -or @($result.cases | Where-Object status -ne 'PASS').Count) { throw "Case 日志边界失败：$mode $console" }
        $wire=@(Get-Content ($prefix+'.wire') | ForEach-Object { $_ | ConvertFrom-Json })
        $full=@($wire | Where-Object { $_.limit -eq 500 -and $null -eq $_.afterSequence })
        if ($mode -eq 'incremental') {
            if ($full.Count -ne 1 -or $result.cases[0].logBaselineSequence -ne 10 -or $result.cases[1].logBaselineSequence -ne 620) { throw '未复用增量日志边界或仍重复读取500条基线' }
            if ($result.runtimeHealth.newLogCount -lt 610 -or $result.runtimeHealth.lastLogSequence -ne 620 -or $result.runtimeHealth.newErrorLogCount -lt 1) { throw '监控收尾未追平全部积压日志或遗漏积压错误日志' }
        } elseif ($full.Count -lt 3) { throw "缺少安全回退：$mode" }
        if ($mode -eq 'malformed-boundary' -and $result.cases[0].logBaselineSequence -ne 10) { throw '接受了缺少日志数组的伪造边界' }
        Write-Host "[PASS] 日志游标复用、Case 边界与回退 ($mode)"
    } finally {
        [IO.File]::WriteAllText(($prefix+'.stop'),'stop')
        $null=Wait-Job $job -Timeout 3
        Stop-Job $job
        Receive-Job $job -ErrorAction SilentlyContinue | Out-Null
        Remove-Job $job
        # 保留夹具输入与结果供本轮复核，目录由 invoke-check 放到测试盘。
    }
}
