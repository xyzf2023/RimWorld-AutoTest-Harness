[CmdletBinding()]
param([string]$ControllerExe = '')

$ErrorActionPreference = 'Stop'
if (-not $ControllerExe) {
    $ControllerExe = Join-Path $PSScriptRoot '..\bin\controller\RimWorldAutoTestHarness.Controller.exe'
}
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path
$helper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\') + '\'
$dir = Join-Path $tempRoot ('rath-frame-size-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $dir
$prefix = Join-Path $dir 'agent'
$planPath = Join-Path $dir 'plan.xml'
$plan = @'
<TestPlan version="1" observeFramePerformance="true">
  <TestCase id="PayloadBoundary">
    <Act>
      <SnapshotPawnHealth pawn="Thing_Marked" result="withMarker" />
      <ReadHediffInstances evidence="$withMarker" result="marked" />
      <SnapshotPawnHealth pawn="Thing_Unmarked" result="withoutMarker" />
      <ReadHediffInstances evidence="$withoutMarker" result="unmarked" />
    </Act>
    <Assert>
      <AssertEquals expected="missing" actual="$marked.state" />
      <AssertEquals expected="missing" actual="$unmarked.state" />
    </Assert>
  </TestCase>
</TestPlan>
'@
[IO.File]::WriteAllText($planPath, $plan)
$job = $null
try {
    $job = Start-Job -ArgumentList $helper, $prefix -ScriptBlock {
        param($Helper, $Prefix)
        $ErrorActionPreference = 'Stop'
        . $Helper
        Initialize-AgentFixture $Prefix
        $tools = @('rimworld/get_game_info', 'harness/get_status', 'harness/list_logs', 'harness/list_operations',
            'rimautotest/snapshot_pawn_health', 'rimautotest/read_hediff_instances',
            @{name = 'rimworld/frame_profiler'; requestStepWindows = $true})
        $game = @{success = $true; ticksGame = 100; state = @{programState = 'Playing'; playable = $true;
            mapCount = 1; paused = $true; currentMapId = 'Map_0'; headless = $false}}
        $windows = [Collections.Generic.List[object]]::new()
        $payloads = @{}

        function New-Snapshot([string]$PawnId) {
            $snapshot = [ordered]@{success = $true; readOnly = $true; truncated = $false; pawnId = $PawnId; padding = ''}
            $requestArgs = [ordered]@{
                toolName = 'rimautotest/read_hediff_instances'
                argumentsJson = ConvertTo-Json -InputObject @{evidence = $snapshot} -Depth 8 -Compress
            }
            if ($PawnId -ceq 'Thing_Marked') {
                $metadata = [ordered]@{action = 'request'; captureId = ('0' * 32); caseId = 'PayloadBoundary';
                    phase = 'Act'; stepIndex = 2; stepType = 'ReadHediffInstances'}
                $requestArgs.frameStepJson = ConvertTo-Json -InputObject $metadata -Compress
            }
            $request = [ordered]@{
                protocolVersion = 1; requestId = ('0' * 32); sessionId = $script:fixtureToken
                command = 'tools.call'; args = $requestArgs
            }
            $envelope = ConvertTo-Json -InputObject $request -Depth 10 -Compress
            $bytes = 1MB - [Text.Encoding]::UTF8.GetByteCount($envelope)
            # 使用三字节字符并补齐余数，区分字符数与实际帧字节数。
            $snapshot.padding = (([string][char]0x754C) * [int][Math]::Floor($bytes / 3)) + ('x' * ($bytes % 3))
            $payloads[$PawnId] = $snapshot.padding
            return $snapshot
        }

        while ($null -ne ($stream = Wait-AgentFixtureConnection)) {
            try {
                $frameLength = 0
                $request = Read-AgentFixtureRequest $stream ([ref]$frameLength)
                if ($null -eq $request) { continue }
                $id = $request.requestId
                if ($request.command -eq 'tools.list') {
                    Send-AgentFixtureResult $stream $id $tools
                    continue
                }
                $name = $request.call.name
                $args = $request.call.arguments
                $marked = $null -ne $request.args.frameStepJson
                if ($marked) {
                    $metadata = ConvertFrom-Json $request.args.frameStepJson
                    $windows.Add(@{caseId = $metadata.caseId; phase = $metadata.phase; stepIndex = $metadata.stepIndex;
                        stepType = $metadata.stepType; boundaryMode = 'tool_request'})
                }
                switch ($name) {
                    'rimworld/get_game_info' { Send-AgentFixtureResult $stream $id $game }
                    'harness/get_status' { Send-AgentFixtureResult $stream $id @{success = $true; state = $game.state} }
                    'harness/list_logs' { Send-AgentFixtureResult $stream $id @{success = $true; logs = @()} }
                    'harness/list_operations' { Send-AgentFixtureResult $stream $id @{success = $true; operations = @()} }
                    'rimautotest/snapshot_pawn_health' {
                        Send-AgentFixtureResult $stream $id (New-Snapshot $args.pawnId)
                    }
                    'rimautotest/read_hediff_instances' {
                        $pawnId = $args.evidence.pawnId
                        if ($frameLength -ne 1MB -or $marked -ne ($pawnId -ceq 'Thing_Marked') -or
                            $args.evidence.padding -cne $payloads[$pawnId]) {
                            Send-AgentFixtureError $stream $id "Wrong wire form: pawn=$pawnId bytes=$frameLength marked=$marked paddingLength=$($args.evidence.padding.Length) expectedPaddingLength=$($payloads[$pawnId].Length)."
                            break
                        }
                        [IO.File]::AppendAllText($Prefix + '.wire', "$pawnId $frameLength $marked" + [Environment]::NewLine)
                        Send-AgentFixtureResult $stream $id @{success = $true; state = 'missing'}
                    }
                    'rimworld/frame_profiler' {
                        $response = @{success = $true; captureId = $args.captureId}
                        if ($args.action -eq 'end') {
                            $response.status = 'complete'
                            $response.steps = $windows.ToArray()
                        }
                        Send-AgentFixtureResult $stream $id $response
                    }
                    default { Send-AgentFixtureError $stream $id "Unexpected tool $name." }
                }
            }
            finally { $stream.Dispose() }
        }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (-not (Test-Path -LiteralPath ($prefix + '.ready')) -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 30
    }
    if (-not (Test-Path -LiteralPath ($prefix + '.ready'))) { throw 'The boundary fixture did not start.' }
    $console = & $ControllerExe '--run-dir' $dir 'test-plan' '--file' $planPath 2>&1 | Out-String
    $code = $LASTEXITCODE
    $result = Get-Content -LiteralPath (Join-Path $dir 'TestPlanResult.json') -Raw | ConvertFrom-Json
    if ($code -ne 0 -or $result.overallStatus -ne 'PASS') {
        $errors = @($result.cases[0].phases.act | Where-Object { $_.status -eq 'ERROR' } | ForEach-Object { $_.message })
        throw "Boundary plan failed with exit $code. $($errors -join ' ') $console"
    }
    $wire = Get-Content -LiteralPath ($prefix + '.wire')
    if (($wire -join ',') -cne 'Thing_Marked 1048576 True,Thing_Unmarked 1048576 False') {
        throw "Expected exactly one request for each business step. Received: $($wire -join ', ')"
    }
    $frame = $result.framePerformance
    if ($frame.status -ne 'partial' -or @($frame.observationErrors).Count -ne 1 -or
        $frame.observationErrors[0].stepIndex -ne 4 -or $frame.observationErrors[0].stepType -ne 'ReadHediffInstances') {
        throw 'Expected only the window whose metadata was omitted to appear in the observation errors.'
    }
    Write-Host '[PASS] Both 1 MiB UTF-8 requests executed once; the optional overflowing frame metadata was omitted.'
}
finally {
    if ($null -ne $job) {
        [IO.File]::WriteAllText($prefix + '.stop', 'stop')
        $null = Wait-Job $job -Timeout 5
        Receive-Job $job -ErrorAction Continue | Out-Null
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }
    $resolved = (Resolve-Path -LiteralPath $dir).Path
    if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
