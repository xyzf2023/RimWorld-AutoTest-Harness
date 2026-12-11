$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repoRoot = Split-Path -Parent $PSScriptRoot
$tokens = $null
$errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot 'launcher\warm-session.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw $errors[0] }
$functions = @{}
foreach ($fn in $ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst]}, $true)) { $functions[$fn.Name]=$fn.Extent.Text }
function Check([bool]$Condition, [string]$Name) {
    if (!$Condition) { throw $Name }
    Write-Host "[PASS] $Name"
}
$fixtureRoot = Join-Path $env:TEMP ('warm-lazy-' + [guid]::NewGuid().ToString('N'))
$runDirectory = Join-Path $fixtureRoot 'fixture-run'
[void][IO.Directory]::CreateDirectory($runDirectory)
try {
    & {
        foreach ($name in @('Get-OptionalPropertyValue','Require-ControllerSuccess','Start-NewSession','Ensure-Session','Assert-StartPresetIdentity')) { . ([scriptblock]::Create($functions[$name])) }
        $fixture = @{Preflights=0; Calls=[Collections.Generic.List[object]]::new(); Session=$null; Stops=0; InvalidPreset=$false; InitFailure=''}
        $script:warmStageId = ''
        $sessionManifestVersion = 5
        $startPresetSnapshotName = 'StartPreset.json'
        $ForceRestart = $false
        $BuildHarness = $false
        $isLightweight = $false
        $effectiveExecutionMode = 'Standard'
        $preflight = [pscustomobject]@{satisfied=$true; declared=$true; prerequisiteDeclaration='fixture.json'; warmEvidencePath='single-preflight.json'}
        [IO.File]::WriteAllText((Join-Path $runDirectory 'ProcessOwnership.json'), '{"processId":100}')
        [IO.File]::WriteAllText((Join-Path $runDirectory 'RuntimeAgentToken.txt'), 'fixture-token')
        function Invoke-ProfilePrerequisitePreflight { $fixture.Preflights++; $preflight }
        function Invoke-WarmLauncher { $runDirectory }
        function Assert-NewlyOwnedProcess { $true }
        function Get-Process { [pscustomobject]@{Id=100; ProcessName='RimWorld'; StartTime=[datetime]'2026-12-03T00:00:00Z'} }
        function Read-Session { $fixture.Session }
        function Write-Session($Value) { $fixture.Session = $Value | ConvertTo-Json -Depth 30 | ConvertFrom-Json }
        function Test-SessionReusable { @{Reusable=$false; Reason='SessionManifestMissing'} }
        function Normalize-TrackedPaths { @() }
        function Get-CurrentFingerprint { @{profileProbePolicies=@()} }
        function Get-PoolInputFiles { @() }
        function Get-ProbePolicyFileFingerprints { @() }
        function Get-LauncherProfileRoot { 'fixture-profile' }
        function Get-ManagedProcessStatus { @{Managed=$true; LaunchMode='Headless'; Offline=$false} }
        function Save-PreviousWarmManifest {}
        function Stop-NewlyOwnedAbortPath { $fixture.Stops++ }
        $proof = [pscustomobject]@{completed=$true; succeeded=$true; environmentProfile='Preset'; runId='fixture-run'; presetFile='StartPreset.json'; presetSha256=('a'*64); generationId='fixture-generation'; dependencies=@()}
        function Read-LoadedStartPreset { $proof }
        function Invoke-Controller([string[]]$Arguments) {
            $fixture.Calls.Add($Arguments)
            $report = $proof | ConvertTo-Json | ConvertFrom-Json
            if ($fixture.InvalidPreset) { $report.generationId='wrong-generation' }
            if ($fixture.InitFailure -ceq 'Exit') { return @{ExitCode=2; Json=$null; Raw='fixture failure'} }
            if ($fixture.InitFailure -ceq 'NonJson') { return @{ExitCode=0; Json=$null; Raw='not json'} }
            if ($fixture.InitFailure -ceq 'MissingPostReady') { return @{ExitCode=0; Json=[pscustomobject]@{ok=$true}} }
            @{ExitCode=0; Json=[pscustomobject]@{ok=$true; postReady=[pscustomobject]@{mapId='Map_0'; mapCount=1; ticksGame=123}; startPresetResult=$report}}
        }
        $session = Ensure-Session 'game' 'test' 'LeanLocal' @() 'Headless' -Preflight $preflight
        Check ($fixture.Preflights -eq 0 -and $session.prerequisitePreflight.evidencePath -ceq $preflight.warmEvidencePath) '入口预检结果经 Ensure 贯通至新会话且不重复执行'
        Check ($fixture.Calls.Count -eq 1 -and $fixture.Calls[0] -contains 'warm-init' -and $fixture.Calls[0] -notcontains '--read-start-preset' -and $session.baselineTicksGame -eq 123 -and $session.state -ceq 'READY') '非 Preset 初始化仅调用一次 Controller 并读取 postReady 基线'

        $fixture.Session=$null
        $fixture.Calls.Clear()
        $preset = [pscustomobject]@{Sha256=('a'*64); SourcePath='fixture-preset.json'}
        $session = Start-NewSession 'game' 'test' 'Preset' @() 'Headless' $preset -Preflight $preflight
        Check ($fixture.Calls.Count -eq 1 -and $fixture.Calls[0] -contains '--read-start-preset' -and $session.presetGenerationId -ceq $proof.generationId) 'Preset 初始化复用合并结果核对身份且仅调用一次 Controller'
        $fixture.Session=$null
        $fixture.InvalidPreset=$true
        $rejected=$false
        try { $null = Start-NewSession 'game' 'test' 'Preset' @() 'Headless' $preset -Preflight $preflight } catch { $rejected=$true }
        Check ($rejected -and $null -eq $fixture.Session -and $fixture.Stops -eq 1) '合并结果预设身份错误时拒绝写入 READY 并停止所属进程'
        $fixture.InvalidPreset=$false
        foreach ($failure in @('Exit','NonJson','MissingPostReady')) {
            $fixture.InitFailure=$failure
            $beforeStops=$fixture.Stops
            $rejected=$false
            try { $null = Start-NewSession 'game' 'test' 'LeanLocal' @() 'Headless' -Preflight $preflight } catch { $rejected=$true }
            Check ($rejected -and $null -eq $fixture.Session -and $fixture.Stops -eq $beforeStops+1) "初始化失败不写 READY 并停止进程：$failure"
        }
    }

    & {
        foreach ($name in @('Get-OptionalPropertyValue','Run-PlanInSession')) { . ([scriptblock]::Create($functions[$name])) }
        $fixture = @{Session=[pscustomobject]@{pid=100; launcherRunDirectory=$runDirectory; state='READY'; resetCount=0; lastRun=$null}; Decision='RequireStrongIsolation'; Health='OK'; Resets=0; Stops=0; ResetFails=$false; Events=[Collections.Generic.List[string]]::new(); IsolationStopped=$false; BadEvidence=$false; SaveFails=$false; WriteTaintFails=$false; SummaryFails=$false}
        function Ensure-Session { $fixture.Session }
        function Reset-Session($Value) {
            $fixture.Events.Add('reset')
            $fixture.Resets++
            if ($fixture.ResetFails) { throw 'fixture reset failed' }
            $Value.state='READY'; $Value.resetCount++; $Value
        }
        function Write-Session($Value) {
            if ($fixture.WriteTaintFails -and $Value.state -ceq 'TAINTED') { throw 'fixture taint write failed' }
            $fixture.Session=$Value
        }
        function Stop-ManagedProcess { $fixture.Stops++ }
        $effectiveExecutionMode = 'Standard'
        $isLightweight = $false
        function Get-HarnessRunsRoot { $fixtureRoot }
        function Get-HarnessModeRunsRoot { $fixtureRoot }
        function Read-HarnessRunSummary { @{slot=1; gameVersion='offline'; dependencies=@(); gameFingerprint='fixture'} }
        function Set-HarnessRunSummary {
            if ($fixture.SummaryFails -and $fixture.Events.Contains('test-plan')) { throw 'fixture summary write failed' }
        }
        function Get-LauncherProfileRoot { 'fixture-profile' }
        function Test-Path { $false }
        function Save-RunEvidence {
            if ($fixture.SaveFails) { throw 'fixture evidence write failed' }
            'fixture-evidence'
        }
        function Get-HarnessPlanAttempt { 'fixture-attempt' }
        function Read-HarnessResultObject { [pscustomobject]@{status=$fixture.Health} }
        function Invoke-Controller {
            $fixture.Events.Add('test-plan')
            $result = @{summary=@{overallStatus='PASS'}; cases=@(@{id='fixture'; status='PASS'; isolationDecision=@{kind=$fixture.Decision}}); isolationStopped=$fixture.IsolationStopped}
            $raw = if ($fixture.BadEvidence) { '{invalid' } else { $result | ConvertTo-Json -Depth 10 }
            [IO.File]::WriteAllText((Join-Path $runDirectory 'TestPlanResult.json'), $raw)
            @{ExitCode=0; Json=@{}; Raw='fixture'}
        }
        function Invoke-FixtureRun { Run-PlanInSession 'game' 'test' 'LeanLocal' @() 'Headless' 'fixture.xml' -EvidenceId 'fixture-evidence' }
        $first = Invoke-FixtureRun
        Check ($first.ExitCode -eq 0 -and !$first.ResetPerformed -and $fixture.Resets -eq 0 -and $fixture.Session.state -ceq 'NEEDS_RESET' -and $fixture.Session.resetCount -eq 0 -and !$fixture.Session.lastRun.resetPerformed -and $fixture.Session.lastRun.isolationDecision -ceq 'RequireStrongIsolation') '强隔离仅标记 NEEDS_RESET 并保留准确的复位记录'
        $fixture.Decision='ContinueSameSession'
        $second = Invoke-FixtureRun
        Check (($fixture.Events -join ',') -ceq 'test-plan,reset,test-plan' -and $fixture.Resets -eq 1 -and $fixture.Session.state -ceq 'READY') '下一轮先复位一次再运行计划'
        $null = Invoke-FixtureRun
        Check ($fixture.Resets -eq 1) '连续可继续运行的计划不重复复位'
        $fixture.Session.state='NEEDS_RESET'
        $fixture.ResetFails=$true
        $fixture.Events.Clear()
        $failed=$false
        try { $null = Invoke-FixtureRun } catch { $failed=$_.Exception.Message -match 'fixture reset failed' }
        Check ($failed -and ($fixture.Events -join ',') -ceq 'reset' -and $fixture.Stops -eq 1 -and $fixture.Session.state -ceq 'TAINTED') '下轮复位失败立即熔断且不执行计划'
        $fixture.ResetFails=$false
        foreach ($unsafeCase in @(
            @{Health='ERROR'; Decision='RequireStrongIsolation'}, @{Health='FATAL'; Decision='ContinueSameSession'},
            @{Health='OK'; Decision='AbortUntrusted'}, @{Health='OK'; Decision=''}, @{Health='OK'; Decision='Unknown'}
        )) {
            $fixture.Session.state='READY'
            $fixture.Health=$unsafeCase.Health; $fixture.Decision=$unsafeCase.Decision
            $beforeStops=$fixture.Stops
            $result = Invoke-FixtureRun
            Check ($result.ExitCode -eq 2 -and $fixture.Session.state -ceq 'TAINTED' -and $fixture.Stops -eq $beforeStops+1) "不可信结果立即熔断：$($fixture.Health)/$($fixture.Decision)"
        }
        $fixture.Session.state='READY'; $fixture.BadEvidence=$true
        $beforeStops=$fixture.Stops
        $failed=$false
        try { $null = Invoke-FixtureRun } catch { $failed=$_.Exception.Message -match 'TestPlan evidence failed' }
        Check ($failed -and $fixture.Session.state -ceq 'TAINTED' -and $fixture.Stops -eq $beforeStops+1) '结果证据损坏立即熔断'
        $fixture.Session.state='READY'; $fixture.BadEvidence=$false; $fixture.Health='OK'; $fixture.Decision='RequireStrongIsolation'; $fixture.IsolationStopped=$true
        $result = Invoke-FixtureRun
        Check ($result.ExitCode -eq 2 -and $fixture.Session.state -ceq 'NEEDS_RESET') '隔离中止仍报告失败并推迟可信强隔离复位'
        foreach ($ioCase in @(
            @{BadEvidence=$false; SaveFails=$true; WriteTaintFails=$false; SummaryFails=$false},
            @{BadEvidence=$true; SaveFails=$true; WriteTaintFails=$false; SummaryFails=$false},
            @{BadEvidence=$false; SaveFails=$true; WriteTaintFails=$true; SummaryFails=$false},
            @{BadEvidence=$false; SaveFails=$false; WriteTaintFails=$true; SummaryFails=$false},
            @{BadEvidence=$false; SaveFails=$false; WriteTaintFails=$false; SummaryFails=$true}
        )) {
            $fixture.Session.state='READY'; $fixture.Health='ERROR'
            $fixture.Events.Clear()
            foreach ($key in $ioCase.Keys) { $fixture[$key]=$ioCase[$key] }
            $beforeStops=$fixture.Stops
            $failed=$false
            try { $null = Invoke-FixtureRun } catch { $failed=$_.Exception.Message -match 'fixture .* write failed' }
            Check ($failed -and $fixture.Session.state -ceq 'TAINTED' -and $fixture.Stops -eq $beforeStops+1) ('证据或熔断清单写入失败仍停止进程：' + ($ioCase | ConvertTo-Json -Compress))
        }
    }
    $dispatch = $ast.Extent.Text
    Check ($dispatch -match '(?s)"reset" \{\s*\$session = Ensure-Session[^\r\n]+\s*\$null = Reset-Session \$session') '显式 reset 立即复位'
    Check ($dispatch -match '(?s)"stop" \{\s*\$identity = Get-ManagedProcessStatus \$manifest\s*if \(\$identity.Managed\) \{\s*Stop-ManagedProcess \$manifest\s*Save-PreviousWarmManifest') 'stop 直接停止并归档，不加载基线'
} finally {
    # 仅清理本用例在测试临时根下创建的夹具。
    if (!$fixtureRoot.StartsWith($env:TEMP.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw '夹具清理路径越界' }
    Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
}
Write-Host 'Warm session lazy-reset smoke: PASS'
