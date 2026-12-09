[CmdletBinding()]
param([string]$OutputDirectory, [string]$ControllerExe)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $repo 'launcher/lib/PoolLaunchInputs.ps1')
$runsRoot = Get-HarnessRunsRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $runsRoot ('e01-smoke-' + [guid]::NewGuid().ToString('N')) }
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
Assert-HarnessDataOutputPath $OutputDirectory $runsRoot
$out = (New-Item -ItemType Directory -Path $OutputDirectory -ErrorAction Stop).FullName
function Check([bool]$Value, [string]$Message) { if (!$Value) { throw $Message } }
function Reject([scriptblock]$Action, [string]$Reason) {
    try { & $Action } catch { if ($_.Exception.Message -like "*$Reason*") { return }; throw }
    throw "Expected rejection: $Reason"
}
function Attempt([string]$Id) {
    $dir = (New-Item -ItemType Directory -Path (Join-Path $out $Id)).FullName
    return New-HarnessLaunchStages $dir $Id
}

# 用最小的本轮回执验证有已证输入、但尚无游戏 PID 的预检失败。
$prePid = Attempt 'before-process'
$record = @{runId='before-process'; producer='Fixture'; stage='inputsInspected'; status='proven'}
Write-PoolSyncDocument (Join-Path $prePid.directory 'Inputs.json') $record
Import-HarnessStageRecord $prePid 'Inputs.json'
$record.stage = 'dependencyPreflight'
$record.status = 'blocked'
$record.cause = 'required input missing'
Write-PoolSyncDocument (Join-Path $prePid.directory 'Dependencies.json') $record
Import-HarnessStageRecord $prePid 'Dependencies.json'
Check ($prePid.report.lastProven.stage -ceq 'inputsInspected' -and
    $prePid.report.blockedAt.stage -ceq 'dependencyPreflight' -and
    $prePid.report.cause -ceq 'required input missing' -and $null -eq $prePid.report.gamePid) 'Pre-PID stage projection mismatch.'

# 完成协议读取同一轮、同一用例和同一 PID 的回执，采纳比用例阶段更具体的明细。
$caseStages = Attempt 'case-stages'
$caseStages.report.gamePid = 12
$runComplete = @{protocolVersion=1; runId='case-stages'; completed=$true; resultFile='Result.json'}
$caseResult = @{caseId='A'; status='ERROR'; stage='ACT'; message='case failed'; stageReceipts=@('Setup.json','Preflight.json')}
$result = @{
    protocolVersion=1; runId='case-stages'; aborted=$false
    summary=@{total=1; pass=0; fail=0; error=1; skip=0; unsupported=0}
    cases=@($caseResult)
}
Write-PoolSyncDocument (Join-Path $caseStages.directory 'RunComplete.json') $runComplete
Write-PoolSyncDocument (Join-Path $caseStages.directory 'Result.json') $result
Check ($null -eq (Read-HarnessLaunchSnapshot $caseStages.directory -GamePid 12)) 'Completion without a stage report acquired a synthetic stage.'
$record = @{runId='case-stages'; gamePid=12; caseId='A'; producer='Fixture'; stage='caseSetup'; status='proven'}
Write-PoolSyncDocument (Join-Path $caseStages.directory 'Setup.json') $record
$record.stage = 'casePreflight'
$record.status = 'blocked'
$record.cause = 'fixture preflight failed'
Write-PoolSyncDocument (Join-Path $caseStages.directory 'Preflight.json') $record
$completion = Read-HarnessCompletion $caseStages.directory 'case-stages' @('A')
Check ($completion.ExitCode -eq 1 -and $completion.Blocker.stage -ceq 'ACT') 'Case completion did not preserve the reported phase.'
Set-HarnessCompletionStages $caseStages $completion
Check ($caseStages.report.lastProven.stage -ceq 'caseSetup' -and
    $caseStages.report.blockedAt.stage -ceq 'casePreflight' -and
    $caseStages.report.cause -ceq 'fixture preflight failed' -and $caseStages.report.gamePid -eq 12) 'Case stage projection mismatch.'

# 模拟同名旧件、另一轮 PID、无实据、清理和外层异常。
$sim = Attempt 'simulation'
$sim.report.gamePid = 12
$record = @{runId='other'; gamePid=12; caseId='A'; producer='Fixture'; stage='scene'; status='proven'}
$sameName = Join-Path $sim.directory 'Receipt.json'
Write-PoolSyncDocument $sameName $record
Reject { Import-HarnessStageRecord $sim 'Receipt.json' 'A' } 'identity'
$record.runId='simulation'; $record.gamePid=13
Write-PoolSyncDocument $sameName $record
Reject { Import-HarnessStageRecord $sim 'Receipt.json' 'A' } 'PID mismatch'
$record.gamePid=12
Write-PoolSyncDocument $sameName $record
Reject { Import-HarnessStageRecord $sim 'Receipt.json' 'B' } 'case and game'
Reject { Add-HarnessStageRecord $sim simulation Fixture scene proven 'Missing.json' } 'Missing stage evidence'
Check ($null -eq $sim.report.lastProven) 'Unverified phase received credit.'
$sim.pending='offlineStartup'
Write-HarnessLaunchFailure $sim OFFLINE_STARTUP_FAILED 'hook failed'
Write-HarnessLaunchFailure $sim CLEANUP_FAILED 'host refused' -Cleanup
Write-HarnessLaunchFailure $sim POOL_LAUNCH_FAILED 'wrapper'
$failure = Read-HarnessResultObject (Join-Path $sim.directory 'LauncherError.json')
Check ($failure.type -ceq 'OFFLINE_STARTUP_FAILED' -and $sim.report.cause -ceq 'hook failed' -and $sim.report.cleanup[0].cause -ceq 'host refused') 'First cause overwritten.'
Check ($null -eq (Read-HarnessLaunchSnapshot $sim.directory -GamePid 13)) 'Warm accepted foreign PID.'
Check ($null -ne (Read-HarnessLaunchSnapshot $sim.directory -GamePid 12)) 'Warm lost matching receipt.'
$caseResult.stage = 'CLEANUP'
$caseResult.primaryFailure = @{caseId='A'; status='ERROR'; stage='ACT'; message='primary'}
Write-PoolSyncDocument (Join-Path $sim.directory 'Result.json') $result
Write-PoolSyncDocument (Join-Path $sim.directory 'RunComplete.json') $runComplete
$primary = Read-HarnessCompletion $sim.directory 'case-stages' @('A')
Check ($primary.Blocker.stage -ceq 'ACT' -and $primary.Blocker.cause -ceq 'primary' -and $primary.ExitCode -eq 1) 'Cleanup displaced primary case failure.'
Reject { Set-HarnessCompletionStages $sim $primary } 'identity mismatch'

if ($ControllerExe) {
    # 直接验证本候选 Controller 的结果序列化，不依赖命名管道或游戏。
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $ControllerExe).Path)
    function Model([string]$Name) {
        return [Activator]::CreateInstance($assembly.GetType("RimWorldAutoTestHarness.Controller.TestPlans.$Name", $true), $true)
    }
    function Step([string]$Phase, [string]$Element, [string]$Status, [string]$Message) {
        $step = Model TestPlanStepResult
        $step.Phase=$Phase; $step.Element=$Element; $step.Status=$Status; $step.Message=$Message; $step.Index=1
        return $step
    }
    $plan = Model TestPlanRunResult
    $plan.RunId='simulation'
    $case = Model TestPlanCaseResult
    $case.Id='A'; $case.Status='PASS'
    $case.Arrange.Add((Step Arrange inspect PASS 'observed'))
    $plan.Cases.Add($case)
    $ok = $plan.ToJsonObject().ToJsonString() | ConvertFrom-Json
    Check ($ok.lastProven.step -ceq 'inspect' -and $null -eq $ok.blockedAt) 'Plan success projection failed.'
    $case.Act.Add((Step Act verify ERROR 'missing fields'))
    $case.Assert.Add((Step Assert measure SKIPPED 'skipped'))
    $case.Cleanup.Add((Step Cleanup release ERROR 'reset failed'))
    $case.Status='ERROR'; $case.CleanupStatus='ERROR'; $plan.Error=1
    $bad = $plan.ToJsonObject().ToJsonString() | ConvertFrom-Json
    Check ($bad.lastProven.stage -ceq 'Arrange' -and $bad.blockedAt.stage -ceq 'Act' -and $bad.cause -ceq 'missing fields' -and
        $bad.cases[0].phases.cleanup[0].message -ceq 'reset failed') 'Plan primary failure projection failed.'
    $response = [pscustomobject]@{attemptId=$bad.attemptId; runId=$bad.runId}
    Check ((Get-HarnessPlanAttempt $bad $response 'simulation') -ceq $plan.AttemptId) 'Warm did not bind actual plan attempt.'
    $response.attemptId=(Model TestPlanRunResult).AttemptId
    Reject { Get-HarnessPlanAttempt $bad $response 'simulation' } 'identities do not match'
    Write-PoolSyncDocument (Join-Path $sim.directory 'TestPlanResult.json') $bad

    # 隔离调用实际归档函数；只把控制器定位指向本候选的私有构建。
    $repoRoot = $repo
    $warmEvidenceRoot = Join-Path $out 'warm'
    . (Join-Path $repo 'launcher/lib/LauncherFileSystem.ps1')
    function Resolve-WarmRunController { return $ControllerExe }
    $scriptPath = Join-Path $repo 'launcher/warm-session.ps1'
    $parseErrors=$null
    $ast = [Management.Automation.Language.Parser]::ParseFile($scriptPath,[ref]$null,[ref]$parseErrors)
    Check ($parseErrors.Count -eq 0) 'Warm script did not parse.'
    foreach ($name in @('Get-OptionalPropertyValue','Save-RunEvidence','Write-Utf8NoBom','Invoke-ProfilePrerequisitePreflight')) {
        $fn = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
        $definition = [Management.Automation.Language.Parser]::ParseInput($fn.Extent.Text,$scriptPath,[ref]$null,[ref]$parseErrors)
        . ($definition.GetScriptBlock())
    }
    $session = [pscustomobject]@{launcherRunDirectory=$sim.directory; pid=12; launchMode='Headless'; environmentProfile='LeanLocal'; sessionId='fixture'; profile='external'; profilePath=(Join-Path $out 'external-profile')}
    # 实际入口先创建具名证据目录，归档函数只接收该目录的签发标识。
    [void][IO.Directory]::CreateDirectory((Join-Path $warmEvidenceRoot 'observed'))
    $copy = Save-RunEvidence $session (Join-Path $out 'plan.xml') '{}' 2 ($plan.ToJsonObject().ToJsonString()) $plan.AttemptId -EvidenceId 'observed'
    $meta = Read-HarnessResultObject (Join-Path $copy 'WarmRunEvidence.json')
    Check ($meta.launchStages.runId -ceq 'simulation' -and $meta.launchStages.gamePid -eq 12 -and $meta.attemptId -ceq $plan.AttemptId -and
        $meta.profilePath -ceq $session.profilePath -and $meta.profile -ceq 'external' -and
        (Read-HarnessResultObject (Join-Path $copy 'TestPlanResult.json')).blockedAt.stage -ceq 'Act') 'Warm archive identity mismatch.'
    [void][IO.Directory]::CreateDirectory((Join-Path $warmEvidenceRoot 'rejected'))
    $missing = Save-RunEvidence $session (Join-Path $out 'plan.xml') '{}' 2 -EvidenceFailure 'attempt mismatch' -EvidenceId 'rejected'
    Check (![IO.File]::Exists((Join-Path $missing 'TestPlanResult.json'))) 'Warm archive copied rejected plan evidence.'
    $sessionRoot = Join-Path $out 'preflight'
    Reject { Invoke-ProfilePrerequisitePreflight $out 'unused' } 'missing'
    $preflight = @(Get-ChildItem -LiteralPath $sessionRoot -Filter 'LaunchStages.json' -File -Recurse)
    Check ($preflight.Count -eq 1 -and (Read-HarnessResultObject $preflight[0].FullName).blockedAt.stage -ceq 'dependencyPreflight') 'Missing early warm failure.'
}
Write-Output "PASS launch stage receipt fixtures: $out"
