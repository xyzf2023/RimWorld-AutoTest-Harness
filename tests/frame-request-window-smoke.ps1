[CmdletBinding()]
param([string]$ControllerExe = (Join-Path $PSScriptRoot '..\bin\controller\RimWorldAutoTestHarness.Controller.exe'))

$ErrorActionPreference = 'Stop'
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path
$fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
$tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\') + '\'
$planXml = @'
<TestPlan version="1" observeFramePerformance="true" framePerformanceBaseline="baseline.json">
  <TestCase id="Window">
    <Arrange><EnsureGameReady /><FindPawn first="true" result="pawn" /></Arrange>
    <Act><SnapshotPawn pawn="$pawn" result="snapshot" /></Act>
    <Assert><AssertEquals expected="$pawn.pawnId" actual="$snapshot.pawnId" /></Assert>
  </TestCase>
</TestPlan>
'@

foreach ($mode in @('new', 'legacy', 'missing-window', 'malformed-report', 'business-error')) {
    $dir = Join-Path $tempRoot ('rath-frame-request-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $dir
    $plan = Join-Path $dir 'plan.xml'
    [IO.File]::WriteAllText($plan, $planXml)
    $prefix = Join-Path $dir 'agent'

    $job = Start-Job -ArgumentList $fixtureHelper, $prefix, $mode -ScriptBlock {
        param($Helper, $Prefix, $Mode)
        . $Helper
        Initialize-AgentFixture $Prefix @{launchMode = 'NoWindow'; profile = 'fixture'; environmentProfile = 'LeanLocal'; offline = $false}
        $tools = @('rimworld/get_game_info', 'harness/get_status', 'harness/list_logs', 'harness/list_operations',
            'rimworld/list_colonists', 'rimworld/get_map_target_info')
        $windows = @()
        $metrics = @{sampleCount = 120; p95Ms = 10; spikeCount = 0}
        $pawn = @{pawnId = 'Thing_Human01'; mapId = 'Map_0'; spawned = $true}
        $game = @{success = $true; ticksGame = 100; mapCount = 1; version = 'fixture'
            state = @{programState = 'Playing'; playable = $true; mapCount = 1; paused = $true
                currentMapId = 'Map_0'; headless = $false; timeSpeed = 'Paused'; loadedMaps = @(@{mapId = 'Map_0'})}}

        function New-Window($Marker, [string]$BoundaryMode) {
            return @{caseId = $Marker.caseId; phase = $Marker.phase; stepIndex = $Marker.stepIndex
                stepType = $Marker.stepType; boundaryMode = $BoundaryMode; status = 'complete'; summary = $metrics}
        }

        while ($null -ne ($stream = Wait-AgentFixtureConnection)) {
            try {
                $request = Read-AgentFixtureRequest $stream
                if ($null -eq $request) { continue }
                $id = $request.requestId
                if ($request.command -eq 'tools.list') {
                    $profiler = if ($Mode -eq 'legacy' -or (Test-Path -LiteralPath ($Prefix + '.legacy'))) {
                        'rimworld/frame_profiler'
                    } else { @{name = 'rimworld/frame_profiler'; requestStepWindows = $true} }
                    Send-AgentFixtureResult $stream $id ($tools + @($profiler))
                    continue
                }

                $name = $request.call.name
                $metadata = if ($request.args.frameStepJson) { ConvertFrom-Json $request.args.frameStepJson }
                $marker = if ($name -eq 'rimworld/frame_profiler') { $request.call.arguments }
                $wire = @{tool = $name; step = $metadata; marker = $marker} | ConvertTo-Json -Compress
                [IO.File]::AppendAllText($Prefix + '.wire.jsonl', $wire + "`n")
                if ($metadata -and $Mode -ne 'missing-window') {
                    $windows += New-Window $metadata 'tool_request'
                }

                switch ($name) {
                    'rimworld/get_game_info' { Send-AgentFixtureResult $stream $id $game }
                    'harness/get_status' { Send-AgentFixtureResult $stream $id @{success = $true; state = $game.state} }
                    'harness/list_logs' { Send-AgentFixtureResult $stream $id @{success = $true; logs = @()} }
                    'harness/list_operations' { Send-AgentFixtureResult $stream $id @{success = $true; operations = @()} }
                    'rimworld/list_colonists' { Send-AgentFixtureResult $stream $id @{colonists = @($pawn)} }
                    'rimworld/get_map_target_info' {
                        if ($Mode -eq 'business-error') { Send-AgentFixtureError $stream $id 'synthetic pawn failure' }
                        else { Send-AgentFixtureResult $stream $id @{target = $pawn} }
                    }
                    'rimworld/frame_profiler' {
                        $result = @{success = $true; captureId = $marker.captureId}
                        if ($marker.action -eq 'begin') { $windows = @() }
                        if ($marker.action -eq 'mark' -and $marker.edge -eq 'start') {
                            $windows += New-Window $marker 'separate_marks'
                        }
                        if ($marker.action -eq 'end') {
                            $result.skippedFrames = 0
                            $result.invalidFrames = 0
                            $result.waylithVersion = 'fixture'
                            $result.activeModPackageIds = @('fixture.mod')
                            $result.mainThreadOnly = $true
                            $result.ignoreThrottle = $false
                            $result.allocationTracking = $false
                            $result.windowFrameSource = 'fixture'
                            $result.spikeCriterion = 'fixture'
                            $result.status = 'complete'
                            $result.steps = if ($Mode -eq 'malformed-report') { @{unexpected = $true} } else { ,$windows }
                        }
                        Send-AgentFixtureResult $stream $id $result
                    }
                    default { Send-AgentFixtureError $stream $id "Unexpected tool $name" }
                }
            }
            finally { $stream.Dispose() }
        }
    }
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        while (-not (Test-Path -LiteralPath ($prefix + '.ready')) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 30
        }
        if (-not (Test-Path -LiteralPath ($prefix + '.ready'))) { throw "Fixture did not start for $mode." }
        $console = & $ControllerExe '--run-dir' $dir 'test-plan' '--file' $plan 2>&1 | Out-String
        $code = $LASTEXITCODE
        $resultPath = Join-Path $dir 'TestPlanResult.json'
        if (-not (Test-Path -LiteralPath $resultPath)) { throw "Missing plan result for $mode. $console" }
        $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
        $wire = @(Get-Content -LiteralPath ($prefix + '.wire.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
        $marks = @($wire | Where-Object { $_.marker.action -eq 'mark' })
        $steps = @($wire | Where-Object { $_.step })
        $pawnCalls = @($wire | Where-Object { $_.tool -in @('rimworld/list_colonists', 'rimworld/get_map_target_info') })
        $expectedStatus = if ($mode -eq 'business-error') { 'ERROR' } else { 'PASS' }
        if ($result.overallStatus -ne $expectedStatus -or ($code -eq 0) -ne ($expectedStatus -eq 'PASS') -or
            ($pawnCalls.tool -join ',') -cne 'rimworld/list_colonists,rimworld/get_map_target_info') {
            throw "Unexpected test-plan exit $code, status $($result.overallStatus) or tools $($pawnCalls.tool -join ',') in $mode. $console"
        }
        if ($mode -eq 'legacy') {
            if ($steps.Count -ne 0 -or ($marks.marker.stepType -join ',') -cne
                'EnsureGameReady,EnsureGameReady,FindPawn,FindPawn,SnapshotPawn,SnapshotPawn') {
                throw 'Legacy agent did not receive the original step markers.'
            }
        }
        else {
            $begin = @($wire | Where-Object { $_.marker.action -eq 'begin' })
            if (($marks.marker.stepType -join ',') -cne 'EnsureGameReady,EnsureGameReady' -or
                ($marks.marker.edge -join ',') -cne 'start,stop' -or ($steps.tool -join ',') -cne ($pawnCalls.tool -join ',') -or
                ($steps.step.stepType -join ',') -cne 'FindPawn,SnapshotPawn' -or
                ($steps.step.phase -join ',') -cne 'Arrange,Act' -or ($steps.step.stepIndex -join ',') -cne '2,1' -or
                ($steps.step.caseId -join ',') -cne 'Window,Window' -or $begin.Count -ne 1 -or
                @($steps | Where-Object { $_.step.captureId -cne $begin[0].marker.captureId }).Count -ne 0) {
                throw "Single-request markers did not reduce four requests or captured the wrong tool in $mode."
            }
        }
        if ($mode -eq 'missing-window') {
            if ($result.framePerformance.status -ne 'partial' -or
                ($result.framePerformance.observationErrors.stepType -join ',') -cne 'FindPawn,SnapshotPawn') {
                throw 'Missing windows did not lower the observation status independently.'
            }
        }
        elseif ($mode -eq 'malformed-report') {
            if ($result.framePerformance.status -ne 'unavailable' -or
                $result.framePerformance.observationErrors[0].action -ne 'end') {
                throw 'Malformed observation report did not preserve the successful business result.'
            }
        }
        elseif ($result.framePerformance.status -ne 'complete') {
            throw "Unexpected observation status in $mode."
        }
        Write-Host "[PASS] Frame request windows ($mode)"

        if ($mode -eq 'new') {
            $seed = Get-Content -LiteralPath $resultPath -Raw
            $baselinePath = Join-Path $dir 'baseline.json'
            function Compare-WindowFixture {
                param($Baseline, [int]$Matches, [int]$Incompatible, [int]$ToolWindows, [string]$Verdict)
                [IO.File]::WriteAllText($baselinePath, ($Baseline | ConvertTo-Json -Depth 60))
                Clear-Content -LiteralPath ($prefix + '.wire.jsonl')
                $comparisonConsole = & $ControllerExe '--run-dir' $dir 'test-plan' '--file' $plan 2>&1 | Out-String
                if ($LASTEXITCODE -ne 0) { throw "Baseline comparison changed the business result. $comparisonConsole" }
                $comparisonRun = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
                $comparison = $comparisonRun.framePerformance.comparison
                $trace = @(Get-Content -LiteralPath ($prefix + '.wire.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
                if ($comparisonRun.overallStatus -ne 'PASS' -or $comparison.verdict -ne $Verdict -or
                    $comparison.comparedStepCount -ne $Matches -or $comparison.incompatibleBoundaryStepCount -ne $Incompatible -or
                    @($trace | Where-Object { $_.step }).Count -ne $ToolWindows) {
                    throw "Unexpected comparison of boundary modes. $($comparison | ConvertTo-Json -Compress -Depth 15)"
                }
                return $comparison
            }

            $modern = $seed | ConvertFrom-Json
            $null = Compare-WindowFixture $modern 3 0 2 'no_regression_detected'
            $legacy = $seed | ConvertFrom-Json
            foreach ($step in $legacy.framePerformance.steps) { $step.PSObject.Properties.Remove('boundaryMode') }
            $null = Compare-WindowFixture $legacy 3 0 0 'no_regression_detected'
            $mixed = $seed | ConvertFrom-Json
            ($mixed.framePerformance.steps | Where-Object stepType -eq 'FindPawn').boundaryMode = 'separate_marks'
            $null = Compare-WindowFixture $mixed 3 0 1 'no_regression_detected'
            ($mixed.framePerformance.steps | Where-Object stepType -eq 'SnapshotPawn').summary.p95Ms = 1
            [IO.File]::WriteAllText($prefix + '.legacy', 'legacy')
            $mixedComparison = Compare-WindowFixture $mixed 2 1 0 'no_regression_in_compared_steps'
            $excluded = $mixedComparison.steps | Where-Object stepType -eq 'SnapshotPawn'
            if ($excluded.reason -ne 'step_boundary_mode_differs' -or $excluded.verdict -ne 'insufficient_evidence') {
                throw 'Mixed boundaries did not exclude the incompatible regression candidate.'
            }
            Write-Host '[PASS] Legacy, modern and mixed comparison boundaries'
        }
    }
    finally {
        [IO.File]::WriteAllText($prefix + '.stop', 'stop')
        $null = Wait-Job $job -Timeout 5
        Receive-Job $job -ErrorAction SilentlyContinue | Out-Null
        Remove-Job $job -Force -ErrorAction SilentlyContinue
        $resolved = (Resolve-Path -LiteralPath $dir).Path
        if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
