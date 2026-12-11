[CmdletBinding()]
param([string]$ControllerExe = "")

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}
if (-not (Test-Path -LiteralPath $ControllerExe)) { throw "Controller executable not found: $ControllerExe" }
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path

$pass = 0
$fail = 0
function Pass([string]$Name) { Write-Host "[PASS] $Name"; $script:pass++ }
function Fail([string]$Name, [string]$Message) { Write-Host "[FAIL] $Name"; Write-Host "  $Message"; $script:fail++ }

function Start-FakeAgentServer {
    param([string]$Prefix, [string]$Mode)

    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    Start-Job -ArgumentList $Prefix, $Mode -ScriptBlock {
        param($Prefix, $Mode)

        $tools = @(
            "harness/get_status",
            "rimworld/get_game_info",
            "harness/list_logs",
            "rimworld/get_context_menu_options"
        )
        if ($Mode -eq 'missing-status') { $tools = $tools -ne 'harness/get_status' }
        if ($Mode -eq 'missing-game-info') { $tools = $tools -ne 'rimworld/get_game_info' }
        if ($Mode -ne "missing-operations") {
            $tools += "harness/list_operations"
        }
        if ($Mode -ne "profiler-missing") {
            $tools += "rimworld/frame_profiler"
        }

        $logCalls = 0
        . $using:fixtureHelper
        $launchContext = @{}
        if ($Mode -eq 'baseline-fixture') {
            $launchContext = @{ launchMode = 'NoWindow'; profile = 'fixture'; environmentProfile = 'LeanLocal'; offline = $false }
        }
        Initialize-AgentFixture $Prefix $launchContext

        $fixtureState = [ordered]@{
            programState = "Playing"; playable = $true
            currentMapId = "Map_0"; mapCount = 1; paused = ($Mode -ne 'tick-stall')
            headless = ($Mode -in @('profiler-headless', 'profiler-headless-fallback'))
        }
        if ($Mode -eq 'baseline-fixture') {
            $fixtureState.timeSpeed = 'Paused'
            $fixtureState.loadedMaps = @([ordered]@{ mapId = 'Map_0' })
        }

        $stop = $Prefix + ".stop"
        while (-not (Test-Path -LiteralPath $stop)) {
            $stream = Wait-AgentFixtureConnection
            if ($null -eq $stream) { break }
            try {
                $raw = Read-AgentFixtureRequest $stream
                if ($null -eq $raw) { continue }
                $request = $raw
                $id = [string]$request.requestId
                $method = [string]$request.command

                if ($method -eq "tools.list") { Send-AgentFixtureResult $stream $id ([string[]]$tools); continue }

                if ($method -ne "tools.call") {
                    Send-AgentFixtureError $stream $id "unexpected method"
                    continue
                }

                $name = [string]$request.call.name
                [IO.File]::AppendAllText(($Prefix + '.calls.txt'), ($name + "`n"))
                switch ($name) {
                    "harness/get_status" {
                        if ($Mode -in @('heartbeat-fail', 'status-fail')) {
                            Send-AgentFixtureError $stream $id "synthetic heartbeat failure"
                        }
                        else {
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                success = $true
                                state = $fixtureState
                            })
                        }
                    }
                    "rimworld/get_game_info" {
                        if ($Mode -eq "heartbeat-fail") {
                            Send-AgentFixtureError $stream $id "synthetic game-info failure"
                        }
                        elseif ($Mode -eq 'tainted') {
                            Write-AgentFixtureFrame $stream ([ordered]@{
                                protocolVersion = 1; requestId = $id; success = $false
                                error = @{ errorCode = 'RuntimeTaintedRequiresFreshProcess'; message = 'synthetic taint gate' }
                            })
                        }
                        elseif ($Mode -in @('legacy-state', 'status-fail')) {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ ticksGame = 100 })
                        }
                        elseif ($Mode -eq 'incomplete-state') {
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                ticksGame = 100; state = @{ programState = 'Playing'; playable = $true; headless = $false }
                            })
                        }
                        elseif ($Mode -eq 'missing-ticks') {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ state = $fixtureState })
                        }
                        elseif ($Mode -eq 'profiler-headless-fallback') {
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                ticksGame = 100; state = @{ programState = 'Playing'; playable = $true; mapCount = 1; paused = $true }
                            })
                        }
                        elseif ($Mode -eq 'baseline-fixture') {
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                success = $true; version = 'fixture-version'; ticksGame = 100; mapCount = 1
                                state = $fixtureState
                            })
                        }
                        else {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; ticksGame = 100; mapCount = 1; state = $fixtureState })
                        }
                    }
                    "harness/list_logs" {
                        $logCalls++
                        $logs = @()
                        if ($Mode -eq "error-log") {
                            $logs = @(@{ Sequence = 1; EntryId = 'log-1'; Level = 'Error'; Message = 'previous run error'; Source = 'Fake' })
                            if ($logCalls -gt 1) {
                                $logs += @{ Sequence = 2; EntryId = 'log-2'; Level = 'Warning'; Message = 'current run warning'; Source = 'Fake' }
                                $logs += @{ Sequence = 3; EntryId = 'log-3'; Level = 'Error'; Message = 'System.NullReferenceException: monitor smoke synthetic error'; Source = 'Fake' }
                            }
                            $latest = $logs[-1].Sequence
                            $after = [long]$request.call.arguments.afterSequence
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                success = $true; latestSequence = $latest; logs = @($logs | Where-Object Sequence -GT $after)
                            })
                            continue
                        }
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; logs = $logs })
                    }
                    "harness/list_operations" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; operations = @() })
                    }
                    "rimworld/frame_profiler" {
                        $profilerArgs = $request.call.arguments
                        [IO.File]::AppendAllText($Prefix + '.profiler.jsonl', (($profilerArgs | ConvertTo-Json -Compress -Depth 10) + "`n"))
                        if ($Mode -eq "profiler-fail" -and $profilerArgs.action -eq 'mark') {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $false; reason = 'synthetic profiler failure' })
                        }
                        elseif ($profilerArgs.action -eq 'end') {
                            if ($Mode -eq 'baseline-fixture') {
                                $metrics = Get-Content -LiteralPath ($Prefix + '.metrics.json') -Raw | ConvertFrom-Json
                                $stepSummary = [ordered]@{
                                    sampleCount = $metrics.sampleCount; p95Ms = $metrics.p95Ms; spikeCount = $metrics.spikeCount
                                }
                                Send-AgentFixtureResult $stream $id ([ordered]@{
                                    success = $true; captureId = [string]$profilerArgs.captureId; status = 'complete'
                                    skippedFrames = 0; invalidFrames = 0; waylithVersion = 'fixture-version'
                                    activeModPackageIds = @('fixture.mod'); mainThreadOnly = $true
                                    ignoreThrottle = $false; allocationTracking = $false
                                    windowFrameSource = 'fixture'; spikeCriterion = 'fixture'
                                    summary = $stepSummary; slowestFrames = @()
                                    steps = @([ordered]@{
                                        caseId = 'BaselineCase'; phase = 'Arrange'; stepIndex = 1
                                        stepType = 'EnsureGameReady'; status = 'complete'; summary = $stepSummary
                                    })
                                })
                                continue
                            }
                            $summary = [ordered]@{
                                sampleCount = 2; medianMs = 150; p95Ms = 240; minMs = 60
                                maxMs = 240; meanMs = 150; spikeCount = 1
                            }
                            Send-AgentFixtureResult $stream $id ([ordered]@{
                                success = $true; captureId = [string]$profilerArgs.captureId; status = 'complete'
                                reason = $null; steps = @(); summary = $summary
                                slowestFrames = @(); spikeCriterion = 'synthetic'
                            })
                        }
                        else {
                            Send-AgentFixtureResult $stream $id ([ordered]@{ success = $true; captureId = [string]$profilerArgs.captureId })
                        }
                    }
                    "rimworld/get_context_menu_options" {
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success = $false
                            message = "No FloatMenu is open."
                            menuId = 0
                            options = @()
                        })
                    }
                    default {
                        Send-AgentFixtureError $stream $id ("unexpected tool " + $name)
                    }
                }
            }
            finally {
                $stream.Dispose()
            }
        }
    }
}

function Invoke-MonitorPlan {
    param([string]$Mode)

    $dir = Join-Path ([IO.Path]::GetTempPath()) ("rath-m3m-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $plan = Join-Path $dir "plan.xml"
    $xml = if ($Mode -in @('heartbeat-fail', 'status-fail', 'tick-stall')) {
        $timeout = if ($Mode -eq 'tick-stall') { 25 } else { 10 }
@"
<TestPlan version="1" observeFramePerformance="false">
  <TestCase id="MonitorFatal">
    <Act>
      <WaitUntil timeoutSeconds="$timeout" pollMilliseconds="250">
        <FloatMenuOptionState label="NeverAppears" exists="true" />
      </WaitUntil>
    </Act>
  </TestCase>
</TestPlan>
"@
    }
    elseif ($Mode -like "profiler-*") {
        $enabled = if ($Mode -eq "profiler-disabled") { ' observeFramePerformance="false"' }
            elseif ($Mode -in @('profiler-anomaly', 'profiler-headless', 'profiler-headless-fallback', 'profiler-local')) { '' }
            else { ' observeFramePerformance="true"' }
        $assertions = if ($Mode -eq 'profiler-local') {
            '<Assert><AssertTrue value="true" /><AssertFalse value="false" /><AssertEquals actual="1" expected="2" /><AssertNoErrorLog /></Assert>'
        } else { '' }
@"
<TestPlan version="1"$enabled>
  <TestCase id="ProfileOne"><Arrange><EnsureGameReady /><EnsureGameReady /></Arrange><Act><EnsureGameReady /></Act>$assertions</TestCase>
  <TestCase id="ProfileTwo"><Arrange><EnsureGameReady /></Arrange></TestCase>
</TestPlan>
"@
    }
    elseif ($Mode -in @('legacy-state', 'incomplete-state', 'missing-ticks', 'missing-game-info', 'tainted')) {
        '<TestPlan version="1" observeFramePerformance="false"><TestCase id="Monitor"><Assert><AssertTrue value="true" /></Assert></TestCase></TestPlan>'
    }
    else {
        '<TestPlan version="1"><TestCase id="Monitor"><Arrange><EnsureGameReady /></Arrange></TestCase></TestPlan>'
    }
    [IO.File]::WriteAllText($plan, $xml, (New-Object Text.UTF8Encoding($false)))

    $prefix = Join-Path $dir "server"
    $job = Start-FakeAgentServer $prefix $Mode
    try {
        $deadline = (Get-Date).AddSeconds(15)
        while (-not (Test-Path -LiteralPath ($prefix + ".ready")) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 30
        }
        if (-not (Test-Path -LiteralPath ($prefix + ".ready"))) { throw "fake server did not start" }

        $console = & $ControllerExe "--run-dir" $dir "test-plan" "--file" $plan 2>&1 | Out-String
        $code = $LASTEXITCODE
        $resultPath = Join-Path $dir "TestPlanResult.json"
        if (-not (Test-Path -LiteralPath $resultPath)) { throw "TestPlanResult.json missing. Console: $console" }
        $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
        $profilerRequests = @()
        if (Test-Path -LiteralPath ($prefix + '.profiler.jsonl')) {
            $profilerRequests = @(Get-Content -LiteralPath ($prefix + '.profiler.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
        }
        $calls = @(Get-Content -LiteralPath ($prefix + '.calls.txt'))
        $telemetryPath = Join-Path $dir 'RuntimeTelemetry.jsonl'
        $telemetry = @()
        if (Test-Path -LiteralPath $telemetryPath) {
            $telemetry = @(Get-Content -LiteralPath $telemetryPath | ForEach-Object { $_ | ConvertFrom-Json })
        }

        return [pscustomobject]@{
            ExitCode = $code
            Result = $result
            RuntimeHealthExists = Test-Path -LiteralPath (Join-Path $dir "RuntimeHealth.json")
            TelemetryExists = Test-Path -LiteralPath $telemetryPath
            Telemetry = $telemetry
            Calls = $calls
            ProfilerRequests = $profilerRequests
            Console = $console
        }
    }
    finally {
        [IO.File]::WriteAllText($prefix + ".stop", "stop")
        Wait-Job $job -Timeout 5 | Out-Null
        Receive-Job $job -ErrorAction SilentlyContinue | Out-Null
        Remove-Job $job -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

try {
    $r = Invoke-MonitorPlan "healthy"
    $health = $r.Result.runtimeHealth
    $infoCalls = @($r.Calls | Where-Object { $_ -eq 'rimworld/get_game_info' }).Count
    $tailCalls = @($r.Calls | Where-Object { $_ -ne 'rimworld/frame_profiler' })
    if ($r.ExitCode -eq 0 -and
        $r.Result.summary.pass -eq 1 -and
        $health.status -eq "HEALTHY" -and
        $r.Result.overallStatus -eq "PASS" -and
        $r.RuntimeHealthExists -and $r.TelemetryExists -and
        $r.Calls -notcontains 'harness/get_status' -and
        $health.heartbeatSuccessCount -eq ($health.sampleCount + 1) -and $health.heartbeatFailureCount -eq 0 -and
        $infoCalls -in @(($health.heartbeatSuccessCount + 1), ($health.heartbeatSuccessCount + 2)) -and
        $r.Telemetry[0].kind -eq 'start' -and $r.Telemetry[0].ticksGame -eq 100 -and
        $r.Telemetry[0].programState -eq 'Playing' -and $r.Telemetry[0].playable -eq $true -and $r.Telemetry[0].paused -eq $true -and
        $r.Telemetry[-1].kind -eq 'stop' -and
        ($tailCalls[-2..-1] -join ',') -eq 'harness/list_logs,harness/list_operations') {
        Pass "one game-info per healthy heartbeat supplies state and ticks while tail polls still run"
    }
    else {
        Fail "healthy monitor" (($health | ConvertTo-Json -Compress -Depth 20) + " calls=" + ($r.Calls -join ','))
    }
}
catch { Fail "healthy monitor" $_.Exception.ToString() }

foreach ($mode in @('legacy-state', 'incomplete-state', 'missing-ticks', 'missing-game-info', 'missing-status')) {
    try {
        $r = Invoke-MonitorPlan $mode
        $health = $r.Result.runtimeHealth
        $start = $r.Telemetry[0]
        $missingCapability = switch ($mode) {
            'missing-game-info' { 'rimworld/get_game_info' }
            'missing-status' { 'harness/get_status' }
        }
        $expectedStatus = if ($missingCapability) { 'DEGRADED' } else { 'HEALTHY' }
        $expectedTicks = if ($mode -notin @('missing-ticks', 'missing-game-info')) { 100 }
        $missing = @($health.findings | Where-Object { $_.code -eq 'MonitoringCapabilityMissing' })
        if ($r.ExitCode -eq 0 -and $r.Result.summary.pass -eq 1 -and $health.status -eq $expectedStatus -and
            $health.heartbeatSuccessCount -eq ($health.sampleCount + 1) -and $health.heartbeatFailureCount -eq 0 -and
            ($r.Calls -contains 'harness/get_status') -eq ($mode -ne 'missing-status') -and
            ($r.Calls -contains 'rimworld/get_game_info') -eq ($mode -ne 'missing-game-info') -and
            $missing.fingerprint -eq $missingCapability -and
            $start.programState -eq 'Playing' -and $start.playable -eq $true -and $start.paused -eq $true -and
            $start.ticksGame -eq $expectedTicks) {
            Pass "heartbeat compatibility handles $mode"
        }
        else { Fail "heartbeat compatibility $mode" (($health | ConvertTo-Json -Compress -Depth 20) + " calls=" + ($r.Calls -join ',')) }
    }
    catch { Fail "heartbeat compatibility $mode" $_.Exception.ToString() }
}

try {
    $r = Invoke-MonitorPlan 'tainted'
    $health = $r.Result.runtimeHealth
    $rejected = @($health.findings | Where-Object { $_.code -eq 'HeartbeatFailure' -and $_.details.source -eq 'get_game_info' })[0]
    if ($r.ExitCode -eq 0 -and $r.Result.summary.pass -eq 1 -and $health.status -eq 'DEGRADED' -and
        $health.heartbeatSuccessCount -eq 0 -and $health.heartbeatFailureCount -ge 1 -and
        $rejected.message -match 'RuntimeTaintedRequiresFreshProcess' -and
        ($r.Calls[2..3] -join ',') -eq 'rimworld/get_game_info,harness/get_status' -and
        ($r.Calls[-2..-1] -join ',') -eq 'harness/list_logs,harness/list_operations') {
        Pass "taint gate keeps status and tail diagnostics reachable and records the game-info failure"
    }
    else { Fail "tainted heartbeat" (($health | ConvertTo-Json -Compress -Depth 20) + " calls=" + ($r.Calls -join ',')) }
}
catch { Fail "tainted heartbeat" $_.Exception.ToString() }

try {
    $r = Invoke-MonitorPlan "error-log"
    $finding = @($r.Result.runtimeHealth.findings | Where-Object { $_.code -eq "RuntimeErrorLog" })[0]
    $logSummary = $r.Result.runtimeHealth.logSummary
    if ($logSummary.available -and $logSummary.afterSequence -eq 1 -and $logSummary.throughSequence -eq 3 -and
        $logSummary.scannedEntries -eq 2 -and $logSummary.warningCount -eq 1 -and $logSummary.errorCount -eq 1 -and
        $logSummary.exceptionCount -eq 1 -and -not $logSummary.truncated -and $logSummary.samples.Count -eq 1 -and
        $logSummary.samples[0] -match 'synthetic error') {
        Pass "Runtime log summary starts after the previous run cursor"
    } else { Fail "Runtime log summary starts after the previous run cursor" ($logSummary | ConvertTo-Json -Compress) }
    if ($r.ExitCode -eq 2 -and
        $r.Result.summary.pass -eq 1 -and $r.Result.summary.error -eq 0 -and
        $r.Result.runtimeHealth.status -eq "ERROR" -and
        $r.Result.overallStatus -eq "ERROR" -and
        $null -ne $finding -and $finding.count -ge 1) {
        Pass "new Error log blocks run without fabricating business Case failure"
    }
    else {
        Fail "runtime Error log verdict" ($r.Result | ConvertTo-Json -Compress -Depth 20)
    }
}
catch { Fail "runtime Error log verdict" $_.Exception.ToString() }

try {
    $r = Invoke-MonitorPlan "missing-operations"
    $finding = @($r.Result.runtimeHealth.findings | Where-Object {
        $_.code -eq "MonitoringCapabilityMissing" -and $_.fingerprint -eq "harness/list_operations"
    })[0]
    if ($r.ExitCode -eq 0 -and
        $r.Result.summary.pass -eq 1 -and
        $r.Result.runtimeHealth.status -eq "DEGRADED" -and
        $r.Result.overallStatus -eq "PASS_WITH_ANOMALY" -and
        $null -ne $finding) {
        Pass "missing optional monitor capability degrades evidence without breaking business execution"
    }
    else {
        Fail "monitor capability degradation" ($r.Result | ConvertTo-Json -Compress -Depth 20)
    }
}
catch { Fail "monitor capability degradation" $_.Exception.ToString() }

foreach ($mode in @('heartbeat-fail', 'status-fail')) {
    try {
        $r = Invoke-MonitorPlan $mode
        $health = $r.Result.runtimeHealth
        $finding = @($health.findings | Where-Object { $_.code -eq 'GameUnresponsive' })[0]
        $failures = @($health.findings | Where-Object { $_.code -eq 'HeartbeatFailure' })
        $sources = if ($mode -eq 'heartbeat-fail') { 'get_game_info,get_status' } else { 'get_status' }
        if ($r.ExitCode -eq 2 -and $health.status -eq 'FATAL' -and $r.Result.overallStatus -eq 'ERROR' -and
            $r.Result.aborted -eq $true -and $finding.count -eq 1 -and
            $finding.details.consecutiveFailures -eq 3 -and $health.heartbeatFailureCount -eq 3 -and
            $health.heartbeatSuccessCount -eq 0 -and
            (($failures | ForEach-Object { $_.details.source } | Sort-Object) -join ',') -eq $sources -and
            @($failures | Where-Object { $_.count -ne 3 }).Count -eq 0) {
            Pass "$mode aborts after three failed heartbeats and records each failed source"
        }
        else { Fail "$mode fatal" ($r.Result | ConvertTo-Json -Compress -Depth 20) }
    }
    catch { Fail "$mode fatal" $_.Exception.ToString() }
}

try {
    $r = Invoke-MonitorPlan 'tick-stall'
    $health = $r.Result.runtimeHealth
    $stall = @($health.findings | Where-Object { $_.code -eq 'GameTickStalled' })[0]
    if ($r.ExitCode -eq 2 -and $r.Result.aborted -eq $true -and $health.status -eq 'FATAL' -and
        $health.heartbeatFailureCount -eq 0 -and $stall.details.ticksGame -eq 100 -and
        $r.Calls -notcontains 'harness/get_status' -and
        @($r.Calls | Where-Object { $_ -eq 'rimworld/get_game_info' }).Count -eq $health.heartbeatSuccessCount) {
        Pass "combined heartbeat detects an unpaused tick stall and aborts the active TestPlan"
    }
    else { Fail "tick stall" ($r.Result | ConvertTo-Json -Compress -Depth 20) }
}
catch { Fail "tick stall" $_.Exception.ToString() }

try {
    $r = Invoke-MonitorPlan "profiler-disabled"
    if ($r.ExitCode -eq 0 -and $r.Result.summary.pass -eq 2 -and
        $r.Result.overallStatus -eq 'PASS' -and $r.ProfilerRequests.Count -eq 0 -and
        $r.Result.PSObject.Properties.Name -notcontains 'framePerformance') {
        Pass "explicit false disables frame profiling"
    }
    else { Fail "profiler disabled" ($r.Result | ConvertTo-Json -Compress -Depth 20) }
}
catch { Fail "profiler disabled" $_.Exception.ToString() }

foreach ($mode in @('profiler-headless', 'profiler-headless-fallback')) {
    try {
        $r = Invoke-MonitorPlan $mode
        $statusCalls = @($r.Calls | Where-Object { $_ -eq 'harness/get_status' }).Count
        $expectedStatusCalls = if ($mode -eq 'profiler-headless-fallback') { 1 } else { 0 }
        if ($r.ExitCode -eq 0 -and $r.Result.summary.pass -eq 2 -and $statusCalls -eq $expectedStatusCalls -and
            $r.ProfilerRequests.Count -eq 0 -and $r.Result.framePerformance.status -eq 'unavailable' -and
            $r.Result.framePerformance.observationErrors[0].message -match 'Headless') {
            Pass "$mode retains PASS and reports profiling unavailable without requests"
        }
        else { Fail $mode ($r.Result | ConvertTo-Json -Compress -Depth 20) }
    }
    catch { Fail $mode $_.Exception.ToString() }
}

try {
    $r = Invoke-MonitorPlan "profiler-missing"
    $evidence = $r.Result.framePerformance | ConvertTo-Json -Compress -Depth 20
    if ($r.ExitCode -eq 0 -and $r.Result.summary.pass -eq 2 -and
        $r.Result.overallStatus -eq 'PASS' -and $r.ProfilerRequests.Count -eq 0 -and
        $r.Result.framePerformance.status -eq 'unavailable' -and
        $r.Result.framePerformance.observationErrors[0].action -eq 'begin' -and
        $evidence -match 'rimworld/frame_profiler') {
        Pass "missing profiler capability retains PASS and records the error"
    }
    else { Fail "profiler missing" $evidence }
}
catch { Fail "profiler missing" $_.Exception.ToString() }

try {
    $r = Invoke-MonitorPlan "profiler-fail"
    $evidence = $r.Result.framePerformance | ConvertTo-Json -Compress -Depth 20
    $actions = @($r.ProfilerRequests | ForEach-Object { $_.action })
    if ($r.ExitCode -eq 0 -and $r.Result.summary.pass -eq 2 -and
        $r.Result.overallStatus -eq 'PASS' -and $evidence -match 'synthetic profiler failure' -and
        $r.Result.framePerformance.status -eq 'partial' -and
        $r.Result.framePerformance.observationErrors[0].action -eq 'mark' -and
        $actions -contains 'begin' -and $actions -contains 'end') {
        Pass "profiler request failure retains PASS and records the error"
    }
    else { Fail "profiler failure" $evidence }
}
catch { Fail "profiler failure" $_.Exception.ToString() }

try {
    $r = Invoke-MonitorPlan "profiler-anomaly"
    $requests = @($r.ProfilerRequests)
    $marks = @($requests | Where-Object { $_.action -eq 'mark' })
    $identities = @(
        'ProfileOne|Arrange|1|EnsureGameReady', 'ProfileOne|Arrange|2|EnsureGameReady',
        'ProfileOne|Act|1|EnsureGameReady', 'ProfileTwo|Arrange|1|EnsureGameReady'
    )
    $marksValid = $marks.Count -eq 8
    foreach ($identity in $identities) {
        $matchingMarks = @($marks | Where-Object { "$($_.caseId)|$($_.phase)|$($_.stepIndex)|$($_.stepType)" -ceq $identity })
        if ($matchingMarks.Count -ne 2 -or @($matchingMarks | Where-Object edge -eq 'start').Count -ne 1 -or
            @($matchingMarks | Where-Object edge -eq 'stop').Count -ne 1) { $marksValid = $false }
    }
    $captureIds = @($requests | ForEach-Object { $_.captureId } | Select-Object -Unique)
    if ($r.ExitCode -eq 0 -and $r.Result.summary.pass -eq 2 -and
        $r.Result.overallStatus -eq 'PASS' -and $r.Result.framePerformance.status -eq 'complete' -and
        $r.Result.framePerformance.summary.maxMs -eq 240 -and
        $r.Result.framePerformance.summary.spikeCount -eq 1 -and $marksValid -and
        $captureIds.Count -eq 1 -and -not [string]::IsNullOrWhiteSpace($captureIds[0]) -and
        $requests[0].action -eq 'begin' -and $requests[-1].action -eq 'end') {
        Pass "default profiling observes slow frames and identifies case, phase and step"
    }
    else { Fail "profiler anomaly and marks" (($r.Result.framePerformance | ConvertTo-Json -Compress -Depth 20) + " requests=" + ($requests | ConvertTo-Json -Compress -Depth 20)) }
}
catch { Fail "profiler anomaly and marks" $_.Exception.ToString() }

try {
    $r = Invoke-MonitorPlan "profiler-local"
    $marks = @($r.ProfilerRequests | Where-Object { $_.action -eq 'mark' })
    $local = @($r.Result.framePerformance.unmeasuredSteps)
    $types = @($local | ForEach-Object { $_.stepType })
    $remote = @($marks | Where-Object { $_.stepType -eq 'AssertNoErrorLog' })
    if ($r.ExitCode -eq 1 -and $r.Result.summary.fail -eq 1 -and
        $local.Count -eq 3 -and ($types -join ',') -ceq 'AssertTrue,AssertFalse,AssertEquals' -and
        @($local | Where-Object { $_.caseId -ne 'ProfileOne' -or $_.phase -ne 'Assert' -or $_.reason -ne 'controller_local_assertion' }).Count -eq 0 -and
        ($local.stepIndex -join ',') -ceq '1,2,3' -and
        @($marks | Where-Object { $_.stepType -in $types }).Count -eq 0 -and
        $remote.Count -eq 2 -and @($remote | Where-Object edge -eq 'start').Count -eq 1 -and
        @($remote | Where-Object edge -eq 'stop').Count -eq 1) {
        Pass "local assertions are separately identified and game-reading assertions remain marked"
    }
    else { Fail "local assertion profiling" (($r.Result | ConvertTo-Json -Compress -Depth 20) + ' requests=' + ($r.ProfilerRequests | ConvertTo-Json -Compress -Depth 20)) }
}
catch { Fail "local assertion profiling" $_.Exception.ToString() }

try {
    $dir = Join-Path ([IO.Path]::GetTempPath()) ('rath-baseline-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $plan = Join-Path $dir 'plan.xml'
    $baselinePath = Join-Path $dir 'baseline.json'
    $prefix = Join-Path $dir 'server'
    $xml = '<TestPlan version="1" framePerformanceBaseline="baseline.json"><TestCase id="BaselineCase"><Arrange><EnsureGameReady /></Arrange><Assert><AssertTrue value="true" /></Assert></TestCase></TestPlan>'
    [IO.File]::WriteAllText($plan, $xml, (New-Object Text.UTF8Encoding($false)))
    $job = Start-FakeAgentServer $prefix 'baseline-fixture'
    try {
        $deadline = (Get-Date).AddSeconds(15)
        while (-not (Test-Path -LiteralPath ($prefix + '.ready')) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 30 }
        if (-not (Test-Path -LiteralPath ($prefix + '.ready'))) { throw 'baseline fake server did not start' }
        function Invoke-BaselineFixture([int]$Samples, [double]$P95, [int]$Spikes) {
            [IO.File]::WriteAllText(($prefix + '.metrics.json'),
                (@{ sampleCount = $Samples; p95Ms = $P95; spikeCount = $Spikes } | ConvertTo-Json -Compress))
            $console = & $ControllerExe '--run-dir' $dir 'test-plan' '--file' $plan 2>&1 | Out-String
            $code = $LASTEXITCODE
            $resultPath = Join-Path $dir 'TestPlanResult.json'
            if (-not (Test-Path -LiteralPath $resultPath)) { throw "baseline result missing: $console" }
            return [pscustomobject]@{ ExitCode = $code; Result = (Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json) }
        }
        function Save-BaselineFixture($Result) {
            [IO.File]::WriteAllText($baselinePath, ($Result | ConvertTo-Json -Depth 60))
        }
        function Copy-BaselineFixture($Result) { return ($Result | ConvertTo-Json -Depth 60 | ConvertFrom-Json) }
        function Check-BaselineFixture($Run, [string]$Verdict, [string]$Reason = '') {
            $comparison = $Run.Result.framePerformance.comparison
            if ($Run.ExitCode -ne 0 -or $Run.Result.overallStatus -ne 'PASS' -or
                $Run.Result.summary.pass -ne 1 -or $comparison.verdict -ne $Verdict -or
                ($Reason -and $comparison.reason -ne $Reason)) {
                throw "unexpected baseline result: $($Run.Result | ConvertTo-Json -Compress -Depth 60)"
            }
        }

        $seed = Invoke-BaselineFixture 120 10 0
        Check-BaselineFixture $seed 'insufficient_evidence' 'baseline_missing'
        Save-BaselineFixture $seed.Result
        $same = Invoke-BaselineFixture 120 10 0
        Check-BaselineFixture $same 'no_regression_detected'
        if ($same.Result.framePerformance.comparison.comparedStepCount -ne 1 -or
            @($same.Result.framePerformance.unmeasuredSteps).Count -ne 1 -or
            $same.Result.framePerformance.unmeasuredSteps[0].stepType -ne 'AssertTrue' -or
            @($same.Result.framePerformance.comparison.steps).Count -ne 1 -or
            $same.Result.framePerformance.comparison.steps[0].stepType -ne 'EnsureGameReady') {
            throw 'local assertion was not separated from compared game windows'
        }
        Pass 'baseline comparison accepts matching samples and excludes local assertions'

        $p95 = Invoke-BaselineFixture 120 12 0
        Check-BaselineFixture $p95 'regression_detected'
        if (-not $p95.Result.framePerformance.comparison.steps[0].p95ThresholdExceeded -or
            $p95.Result.framePerformance.comparison.steps[0].spikeThresholdExceeded) { throw 'P95 alert was not attributed correctly' }
        $spikes = Invoke-BaselineFixture 120 10 3
        Check-BaselineFixture $spikes 'regression_detected'
        if (-not $spikes.Result.framePerformance.comparison.steps[0].spikeThresholdExceeded -or
            $spikes.Result.framePerformance.comparison.steps[0].p95ThresholdExceeded) { throw 'spike alert was not attributed correctly' }
        Pass 'P95 and spike alerts retain business PASS'

        $old = Copy-BaselineFixture $seed.Result
        $old.framePerformance.PSObject.Properties.Remove('context')
        Save-BaselineFixture $old
        Check-BaselineFixture (Invoke-BaselineFixture 120 10 0) 'insufficient_evidence' 'baseline_context_missing'
        [IO.File]::WriteAllText($baselinePath, '{bad json')
        Check-BaselineFixture (Invoke-BaselineFixture 120 10 0) 'insufficient_evidence' 'baseline_read_failed'
        $different = Copy-BaselineFixture $seed.Result
        $different.framePerformance.context.planSha256 = 'different-plan'
        Save-BaselineFixture $different
        Check-BaselineFixture (Invoke-BaselineFixture 120 10 0) 'insufficient_evidence' 'different_plan'
        Save-BaselineFixture $seed.Result
        Check-BaselineFixture (Invoke-BaselineFixture 10 10 0) 'insufficient_evidence' 'sample_coverage_differs'
        $short = Copy-BaselineFixture $seed.Result
        $short.framePerformance.steps[0].summary.sampleCount = 10
        Save-BaselineFixture $short
        Check-BaselineFixture (Invoke-BaselineFixture 10 10 0) 'insufficient_evidence' 'no_step_with_enough_samples'
        Pass 'missing, old, mismatched and insufficient baselines report insufficient evidence'
    }
    finally {
        [IO.File]::WriteAllText($prefix + '.stop', 'stop')
        Wait-Job $job -Timeout 5 | Out-Null
        Receive-Job $job -ErrorAction SilentlyContinue | Out-Null
        Remove-Job $job -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
catch { Fail 'baseline comparison fixture' $_.Exception.ToString() }

Write-Host "M3-M runtime monitor smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-M Always-On Runtime Monitor fake regression: PASS"
exit 0
