[CmdletBinding()]
param([string]$ControllerExe = "")

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) { $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe" }
if (-not (Test-Path -LiteralPath $ControllerExe)) { throw "Controller executable not found: $ControllerExe" }
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path

$pass=0; $fail=0
function P([string]$n){Write-Host "[PASS] $n";$script:pass++}
function F([string]$n,[string]$m){Write-Host "[FAIL] $n";Write-Host "  $m";$script:fail++}

$ToolNames = @(
    "harness/get_status",
    "rimworld/get_game_info",
    "rimworld/get_cell_info",
    "rimworld/spawn_thing",
    "rimworld/list_saves",
    "rimworld/load_game_ready",
    "rimworld/pause_game",
    "rimworld/step_game_ticks",
    "rimautotest/destroy_owned_thing",
    "harness/list_logs"
)

function Start-FakeAgentServer {
    param([string]$Prefix,[string]$Mode)
    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    Start-Job -ArgumentList $Prefix,$Mode,$ToolNames -ScriptBlock {
        param($Prefix,$Mode,$ToolNames)
        $spawned=$false; $ticks=[long]100; $destroyCount=0; $paused=$true
        $gameId = 'Game_Original'
        [IO.File]::WriteAllText($Prefix+".destroycount","0")
        . $using:fixtureHelper
        Initialize-AgentFixture $Prefix

        function CellResult {
            if($spawned){return [ordered]@{success=$true;cell=[ordered]@{x=10;z=10;walkable=$true;thingCount=1;solidThingDefs=@("Steel");things=@([ordered]@{thingId="Thing_Steel1";defName="Steel"})}}}
            [ordered]@{success=$true;cell=[ordered]@{x=10;z=10;walkable=$true;thingCount=0;solidThingDefs=@();things=@()}}
        }

        function Get-FixtureState {
            return [ordered]@{programState="Playing";playable=$true;currentMapId="Map_0";mapCount=1;paused=$paused}
        }

        $stop=$Prefix+".stop"
        while(-not(Test-Path -LiteralPath $stop)){

            $s = Wait-AgentFixtureConnection

            if ($null -eq $s) { break }
            try{
                $raw=Read-AgentFixtureRequest $s;if($null-eq$raw){continue};$r=$raw;$id=[string]$r.requestId;$method=[string]$r.command

                if($method-eq"tools.list"){ Send-AgentFixtureResult $s $id ([string[]]$ToolNames); continue }
                if($method-ne"tools.call"){Send-AgentFixtureError $s $id "unexpected method";continue}
                $name=[string]$r.call.name;$a=$r.call.arguments
                switch($name){
                    "harness/get_status" { Send-AgentFixtureResult $s $id ([ordered]@{success=$true;state=(Get-FixtureState)}) }
                    "rimworld/get_game_info" { Send-AgentFixtureResult $s $id ([ordered]@{success=$true;status="game_loaded";ticksGame=$ticks;state=(Get-FixtureState)}) }
                    "rimworld/get_cell_info" { Send-AgentFixtureResult $s $id (CellResult) }
                    "rimworld/spawn_thing" {
                        $spawned=$true;$o=[ordered]@{success=$true}
                        if($Mode-ne"missing-id"){$o.thingId="Thing_Steel1"}
                        if ($Mode -eq 'game-aware') {
                            $o.defName = 'Steel'
                            $o.gameId = $gameId
                        }
                        Send-AgentFixtureResult $s $id $o
                    }
                    "rimworld/list_saves" {
                        Send-AgentFixtureResult $s $id @{success=$true; saves=@(@{name='FixtureBaseline'})}
                    }
                    "rimworld/load_game_ready" {
                        # 游戏已替换，但读取回执校验失败；新局存在同 ID、同 Def 的对象。
                        $gameId = 'Game_Replacement'
                        $spawned = $true
                        Send-AgentFixtureResult $s $id @{success=$true; saveName='UnexpectedBaseline'}
                    }
                    "rimworld/pause_game" {
                        $paused=[bool]$a.pause
                        Send-AgentFixtureResult $s $id ([ordered]@{success=$true;paused=$paused})
                    }
                    "rimworld/step_game_ticks" {
                        $start=$ticks;$ticks += [int]$a.ticks
                        Send-AgentFixtureResult $s $id ([ordered]@{success=$true;advancedTicks=[int]$a.ticks;startTicksGame=$start;endTicksGame=$ticks;status="completed"})
                    }
                    "rimautotest/destroy_owned_thing" {
                        $destroyCount++;[IO.File]::WriteAllText($Prefix+".destroycount",$destroyCount.ToString())
                        if ($a.expectedGameId -and $a.expectedGameId -cne $gameId) {
                            Send-AgentFixtureResult $s $id @{success=$false; removed=$false; error=@{code='GameIdentityMismatch'; message='Game instance changed.'}}
                        } elseif($Mode-eq"destroy-fail" -or !$spawned){
                            Send-AgentFixtureResult $s $id ([ordered]@{success=$false;removed=$false;thingId=[string]$a.thingId;expectedDefName=[string]$a.expectedDefName;error=[ordered]@{code="VerificationFailed";message="forced fake removal failure"}})
                        } else {
                            $spawned=$false
                            $reply = [ordered]@{success=$true;removed=$true;thingId=[string]$a.thingId;expectedDefName=[string]$a.expectedDefName;resolvedDefName=[string]$a.expectedDefName;destroyMode="Vanish";spawnedBefore=$true;destroyedBefore=$false;destroyedAfter=$true;spawnedAfter=$false;resolvableAfter=$false;verification="fake verified"}
                            if ($Mode -eq 'game-aware') { $reply.gameId = $gameId }
                            Send-AgentFixtureResult $s $id $reply
                        }
                    }
                    "harness/list_logs" { Send-AgentFixtureResult $s $id ([ordered]@{success=$true;logs=@()}) }
                    default { Send-AgentFixtureError $s $id ("unexpected tool "+$name) }
                }
            } finally {$s.Dispose()}
        }
    }
}

function Invoke-Plan([string]$Name,[string]$Mode,[string]$Xml){
    $dir=Join-Path ([IO.Path]::GetTempPath()) ("rath-m3a3-"+[Guid]::NewGuid().ToString("N"));New-Item -ItemType Directory -Path $dir -Force|Out-Null
    $plan=Join-Path $dir "plan.xml";[IO.File]::WriteAllText($plan,$Xml,(New-Object Text.UTF8Encoding($false)))
    $prefix=Join-Path $dir "server";$job=Start-FakeAgentServer $prefix $Mode
    try{
        $deadline=(Get-Date).AddSeconds(15);while(-not(Test-Path($prefix+".ready"))-and(Get-Date)-lt$deadline){Start-Sleep -Milliseconds 30}
        if(-not(Test-Path($prefix+".ready"))){throw "fake server did not start"}

        $console=& $ControllerExe "--run-dir" $dir "test-plan" "--file" $plan 2>&1|Out-String;$code=$LASTEXITCODE
        $result=Get-Content (Join-Path $dir "TestPlanResult.json") -Raw|ConvertFrom-Json
        $destroyCount=[int](Get-Content($prefix+".destroycount") -Raw)
        [pscustomobject]@{ExitCode=$code;Result=$result;DestroyCount=$destroyCount;Console=$console}
    } finally {
        [IO.File]::WriteAllText($prefix+".stop","stop");Wait-Job $job -Timeout 5|Out-Null;Receive-Job $job|Out-Null;Remove-Job $job -Force -ErrorAction SilentlyContinue;Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$spawnCase='<TestCase id="Spawn"><Act><SpawnThing defName="Steel" x="10" z="10" result="s" /></Act></TestCase>'
try{
    $r=Invoke-Plan "success" "success" ("<TestPlan version=`"1`">"+$spawnCase+"<TestCase id=`"Second`"><Arrange><EnsureGameReady /></Arrange></TestCase></TestPlan>")
    $c=@($r.Result.cases)[0];$second=@($r.Result.cases)[1];$m=@($c.isolation.mutations|Where-Object{$_.element-eq"SpawnThing"})[0];$o=@($c.isolation.ownedResources)[0]
    if($r.ExitCode-eq0 -and $r.DestroyCount-eq1 -and @($r.Result.cases).Count-eq2 -and $second.status-eq"PASS" -and
       $c.status-eq"PASS" -and $c.isolation.staticRequirement-eq"StrongIsolationRequired" -and $c.isolation.recoveryStatus-eq"Proven" -and $c.isolation.trustedAfterCase-eq$true -and $c.isolation.strongIsolationRecoveryProven-eq$true -and
       $m.recoveryProof.kind-eq"ResourceRemoved" -and $m.recoveryProof.status-eq"Proven" -and $o.recoveryStatus-eq"Proven" -and
       $c.isolationDecision.kind-eq"ContinueSameSession" -and $c.isolationDecision.reason-eq"StrongRecoveryProven" -and $r.Result.isolationStopped-eq$false){
        P "verified Spawn resource removal proves Strong recovery and continues same session"
    } else {F "successful Strong resource recovery" ($r.Result|ConvertTo-Json -Compress -Depth 20)}
} catch {F "successful Strong resource recovery" $_.Exception.ToString()}

try{
    $r=Invoke-Plan "failure" "destroy-fail" ("<TestPlan version=`"1`">"+$spawnCase+"<TestCase id=`"Blocked`"><Arrange><EnsureGameReady /></Arrange></TestCase></TestPlan>")
    $c=@($r.Result.cases)[0];$m=@($c.isolation.mutations|Where-Object{$_.element-eq"SpawnThing"})[0];$o=@($c.isolation.ownedResources)[0]
    if($r.ExitCode-eq0 -and $r.DestroyCount-eq1 -and @($r.Result.cases).Count-eq1 -and $r.Result.isolationStopped-eq$true -and
       $c.status-eq"PASS" -and $c.isolation.recoveryStatus-eq"Failed" -and $c.isolation.trustedAfterCase-eq$false -and $c.isolation.strongIsolationRecoveryProven-eq$false -and
       $m.recoveryProof.kind-eq"ResourceRemoved" -and $m.recoveryProof.status-eq"Failed" -and $o.recoveryStatus-eq"Failed" -and
       $c.isolationDecision.kind-eq"RequireStrongIsolation" -and $c.isolationDecision.reason-eq"StaticStrongIsolationRequired"){
        P "resource removal verification failure preserves business PASS but stops session reuse"
    } else {F "failed resource recovery" ($r.Result|ConvertTo-Json -Compress -Depth 20)}
} catch {F "failed resource recovery" $_.Exception.ToString()}

try{
    $mixed='<TestPlan version="1"><TestCase id="Mixed"><Act><SpawnThing defName="Steel" x="10" z="10" /><StepTicks ticks="1" /></Act></TestCase><TestCase id="Blocked"><Arrange><EnsureGameReady /></Arrange></TestCase></TestPlan>'
    $r=Invoke-Plan "mixed" "destroy-fail" $mixed;$c=@($r.Result.cases)[0];$m=@($c.isolation.mutations|Where-Object{$_.element-eq"SpawnThing"})[0]
    if($r.ExitCode-eq0 -and $r.DestroyCount-eq0 -and @($r.Result.cases).Count-eq1 -and $r.Result.isolationStopped-eq$true -and
       $c.status-eq"PASS" -and $c.isolation.recoveryStatus-eq"NotAttempted" -and $c.isolation.trustedAfterCase-eq$false -and
       $m.recoveryProof.status-eq"NotAttempted" -and $c.isolationDecision.kind-eq"RequireStrongIsolation"){
        P "mixed Strong surface performs zero partial Spawn recovery"
    } else {F "mixed recovery safety gate" ($r.Result|ConvertTo-Json -Compress -Depth 20)}
} catch {F "mixed recovery safety gate" $_.Exception.ToString()}

try{
    $r=Invoke-Plan "missing" "missing-id" ("<TestPlan version=`"1`">"+$spawnCase+"</TestPlan>");$c=@($r.Result.cases)[0];$m=@($c.isolation.mutations|Where-Object{$_.element-eq"SpawnThing"})[0]
    if($r.ExitCode-eq2 -and $r.DestroyCount-eq0 -and $c.status-eq"ERROR" -and [int]$c.isolation.ownedResourceCount-eq0 -and
       $m.outcome-eq"FailedPossiblyMutated" -and $c.isolation.trustedAfterCase-eq$false){
        P "missing stable thingId remains fail-closed after A3"
    } else {F "missing-id fail closed" ($r.Result|ConvertTo-Json -Compress -Depth 20)}
} catch {F "missing-id fail closed" $_.Exception.ToString()}

foreach ($explicitRemoval in @($true, $false)) {
    $name = if ($explicitRemoval) { 'explicit removal proof survives recovery' } else { 'recovery refuses replacement Game' }
    $removeStep = if ($explicitRemoval) { '<RemoveOwnedThing thingId="$s.thingId" />' } else { '' }
    $plan = @"
<TestPlan version="1">
  <TestCase id="FailedLoad">
    <Act>
      <SpawnThing defName="Steel" x="10" z="10" result="s" />
      $removeStep
      <LoadScenario name="FixtureBaseline" />
      <SpawnThing defName="Steel" x="10" z="10" />
    </Act>
  </TestCase>
</TestPlan>
"@
    try {
        $r = Invoke-Plan $name 'game-aware' $plan
        $case = $r.Result.cases[0]
        $load = $case.phases.act | Where-Object { $_.element -eq 'LoadScenario' }
        $applied = $case.phases.act | Where-Object { $_.element -eq 'RemoveOwnedThing' }
        $created = $case.isolation.mutations | Where-Object { $_.element -eq 'SpawnThing' }
        $proof = $created.recoveryProof
        $validProof = if ($explicitRemoval) {
            $applied.status -eq 'PASS' -and $proof.status -eq 'Proven' -and
                $proof.verificationSummary -like 'RemoveOwnedThing verified physical removal of *'
        } else {
            $proof.status -eq 'Failed' -and $proof.verificationSummary -like '*GameIdentityMismatch*'
        }
        if ($r.ExitCode -eq 2 -and $load.errorKind -eq 'LoadVerificationFailed' -and $r.DestroyCount -eq 1 -and
            $created.capturedPreState.summary.gameId -eq 'Game_Original' -and $proof.kind -eq 'ResourceRemoved' -and
            $case.isolation.ownedResources[0].recoveryStatus -eq $proof.status -and $validProof) {
            P $name
        } else {
            F $name ($r | ConvertTo-Json -Compress -Depth 20)
        }
    } catch { F $name $_.Exception.ToString() }
}

Write-Host "M3-A3 spawn recovery smoke: PASS=$pass FAIL=$fail"
if($fail-gt0){exit 1}
Write-Host "M3-A3 SpawnThing Resource Recovery: PASS"
exit 0
