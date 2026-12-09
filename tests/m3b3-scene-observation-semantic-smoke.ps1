[CmdletBinding()]
param([string]$ControllerExe = '')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot 'bin\controller\RimWorldAutoTestHarness.Controller.exe'
}
if (-not (Test-Path -LiteralPath $ControllerExe -PathType Leaf)) {
    throw "Controller executable not found: $ControllerExe"
}
$ControllerExe = [IO.Path]::GetFullPath($ControllerExe)

$pass = 0
$fail = 0
function Pass([string]$Name) { $script:pass++; Write-Host "[PASS] $Name" }
function Fail([string]$Name, [string]$Details) { $script:fail++; Write-Host "[FAIL] $Name"; if ($Details) { Write-Host "  $Details" } }
function Check([bool]$Condition, [string]$Name, [string]$Details = '') { if ($Condition) { Pass $Name } else { Fail $Name $Details } }

function Get-Step($Case, [string]$Variable) {
    foreach ($phase in @('arrange','act','assert','cleanup')) {
        foreach ($step in @($Case.phases.$phase)) {
            if ($null -ne $step -and [string]$step.resultVariable -eq $Variable) { return $step }
        }
    }
    return $null
}

function Start-FakeSceneServer([string]$Prefix, [switch]$Truncated) {
    $truncatedFlag = $Truncated.IsPresent
    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    Start-Job -ArgumentList @($Prefix, $truncatedFlag) -ScriptBlock {
        param($Prefix, [bool]$Truncated)
        . $using:fixtureHelper
        Initialize-AgentFixture $Prefix
        $stop = $Prefix + '.stop'

        $tools = @('harness/get_status','harness/list_logs','harness/list_operations','rimworld/get_game_info','rimautotest/snapshot_scene')
        while (-not (Test-Path -LiteralPath $stop)) {

            $stream = Wait-AgentFixtureConnection
            if ($null -eq $stream) { break }
            try {
                $raw = Read-AgentFixtureRequest $stream; if ($null -eq $raw) { continue }
                $req = $raw; $id=[string]$req.requestId; $method=[string]$req.command

                if ($method -eq 'tools.list') { Send-AgentFixtureResult $stream $id ([string[]]$tools); continue }
                if ($method -ne 'tools.call') { throw "unexpected method $method" }
                $name=[string]$req.call.name
                switch ($name) {
                    'harness/get_status' { Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;state=@{programState='Playing';playable=$true;paused=$true;visualReady=$true}}) }
                    'rimworld/get_game_info' { Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;programState='Playing';playable=$true;paused=$true;ticksGame=100;mapCount=1;currentMapId='Map_0'}) }
                    'harness/list_logs' { Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;count=0;logs=@()}) }
                    'harness/list_operations' { Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;count=0;operations=@()}) }
                    'rimautotest/snapshot_scene' {
                        $entities=@(
                            [ordered]@{entityKind='item';entityId='Thing_10';defName='ComponentIndustrial';type='Verse.ThingWithComps';label='component';mapId='Map_0';x=10;z=11;stackCount=2;spawned=$true;destroyed=$false},
                            [ordered]@{entityKind='pawn';entityId='Thing_11';defName='Human';type='Verse.Pawn';label='pawn';mapId='Map_0';x=12;z=13;stackCount=1;spawned=$true;destroyed=$false;dead=$false;downed=$false}
                        )
                        Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;readOnly=$true;scope='map';category='all';factionDefName=$null;mapId='Map_0';centerX=$null;centerZ=$null;radius=$null;totalCount=($(if($Truncated){3}else{2}));returnedCount=2;truncated=$Truncated;countsByDef=[ordered]@{ComponentIndustrial=1;Human=1};entities=$entities;verification='fake bounded scene enumeration'})
                    }
                    default { throw "unexpected tool $name" }
                }
            } finally { $stream.Dispose() }
        }
    }
}

function Invoke-SceneCase([string]$Name, [switch]$Truncated, [int]$ExpectedExit, [string]$ExpectedStatus, [string]$ExpectedError='') {
    $dir = Join-Path $script:root ($Name -replace '[^A-Za-z0-9_.-]','-'); New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $xml=@'
<TestPlan version="1">
  <TestCase id="Harness.M3B3.SceneSnapshot.Fake">
    <Arrange />
    <Act><SnapshotScene scope="map" category="all" maxEntries="16" result="scene" /></Act>
    <Assert>
      <AssertTrue value="$scene.readOnly" />
      <AssertNoErrorLog />
    </Assert>
  </TestCase>
</TestPlan>
'@
    $plan=Join-Path $dir 'plan.xml'; [IO.File]::WriteAllText($plan,$xml,(New-Object Text.UTF8Encoding($false)))
    $prefix=Join-Path $dir 'server'; $job=Start-FakeSceneServer -Prefix $prefix -Truncated:$Truncated
    try {
        $deadline=[DateTime]::UtcNow.AddSeconds(10); while (-not (Test-Path -LiteralPath ($prefix+'.ready')) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 25 }
        if (-not (Test-Path -LiteralPath ($prefix+'.ready'))) { throw 'fake server did not become ready' }

        $raw=& $ControllerExe '--run-dir' $dir 'test-plan' '--file' $plan 2>&1 | Out-String; $code=$LASTEXITCODE
        $result=Get-Content -LiteralPath (Join-Path $dir 'TestPlanResult.json') -Raw | ConvertFrom-Json; $case=@($result.cases)[0]
        $ok=$code -eq $ExpectedExit -and [string]$case.status -eq $ExpectedStatus
        if ($ok -and $ExpectedError) {
            $all=@($case.phases.arrange)+@($case.phases.act)+@($case.phases.assert)+@($case.phases.cleanup)
            $matchingErrors=@($all | Where-Object {
                $null -ne $_ -and
                $null -ne $_.PSObject.Properties['errorKind'] -and
                [string]$_.errorKind -eq $ExpectedError
            })
            $ok=$matchingErrors.Count -eq 1
        }
        if (-not $ok) { Fail $Name "exit=$code status=$($case.status) output=$($raw.Trim())"; return }
        if (-not $Truncated) {
            $scene=(Get-Step $case 'scene').resultSummary
            Check ($scene.returnedCount -eq 2 -and $scene.totalCount -eq 2 -and $scene.truncated -eq $false) 'complete snapshot counts survive TestPlan summary' ($scene|ConvertTo-Json -Compress -Depth 10)
            Check ($scene.countsByDef.ComponentIndustrial -eq 1 -and @($scene.entities).Count -eq 2) 'countsByDef/entities survive TestPlan summary' ($scene|ConvertTo-Json -Compress -Depth 10)
            Check ($result.runtimeHealth.status -eq 'HEALTHY') 'fake scene run remains RuntimeHealth HEALTHY' ($result.runtimeHealth|ConvertTo-Json -Compress)
        }
        Pass $Name
    } catch { Fail $Name $_.Exception.ToString() }
    finally { try{[IO.File]::WriteAllText(($prefix+'.stop'),'stop')}catch{}; Wait-Job $job -Timeout 5|Out-Null; Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue }
}

$root=Join-Path $env:TEMP ('rath-m3b3-scene-'+[Guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $root -Force|Out-Null
try {
    $invalidRegion=Join-Path $root 'invalid-region.xml'; [IO.File]::WriteAllText($invalidRegion,'<TestPlan version="1"><TestCase id="Invalid.Region"><Arrange/><Act><SnapshotScene centerX="1" centerZ="2" result="s"/></Act><Assert/></TestCase></TestPlan>',(New-Object Text.UTF8Encoding($false)))
    $out=& $ControllerExe 'test-plan-validate' '--file' $invalidRegion 2>&1|Out-String
    Check ($LASTEXITCODE -eq 2 -and $out -match 'centerX, centerZ, and radius together') 'validator rejects partial region selector' $out.Trim()

    $invalidMax=Join-Path $root 'invalid-max.xml'; [IO.File]::WriteAllText($invalidMax,'<TestPlan version="1"><TestCase id="Invalid.Max"><Arrange/><Act><SnapshotScene maxEntries="4097" result="s"/></Act><Assert/></TestCase></TestPlan>',(New-Object Text.UTF8Encoding($false)))
    $out=& $ControllerExe 'test-plan-validate' '--file' $invalidMax 2>&1|Out-String
    Check ($LASTEXITCODE -eq 2 -and $out -match '1\.\.4096') 'validator rejects unbounded maxEntries' $out.Trim()

    Invoke-SceneCase -Name 'complete snapshot' -ExpectedExit 0 -ExpectedStatus 'PASS'
    Invoke-SceneCase -Name 'truncated snapshot fails closed' -Truncated -ExpectedExit 2 -ExpectedStatus 'ERROR' -ExpectedError 'SemanticVerificationFailed'
} finally { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host "M3-B3 scene observation semantic smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host 'M3-B3 scene observation semantic smoke: PASS'
exit 0
