[CmdletBinding()]
param(
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}
if (-not (Test-Path -LiteralPath $ControllerExe -PathType Leaf)) {
    throw "Controller executable not found: $ControllerExe"
}
$ControllerExe = [IO.Path]::GetFullPath($ControllerExe)

$pass = 0
$fail = 0
function Pass([string]$Name) { $script:pass++; Write-Host "[PASS] $Name" }
function Fail([string]$Name,[string]$Details) { $script:fail++; Write-Host "[FAIL] $Name"; if ($Details) { Write-Host "  $Details" } }
function Check([bool]$Condition,[string]$Name,[string]$Details = "") { if ($Condition) { Pass $Name } else { Fail $Name $Details } }

function Get-StepByVariable($Case,[string]$Variable) {
    foreach ($phaseName in @("arrange","act","assert","cleanup")) {
        foreach ($step in @($Case.phases.$phaseName)) {
            if ($null -ne $step -and [string]$step.resultVariable -eq $Variable) { return $step }
        }
    }
    return $null
}
function Get-AllSteps($Case) {
    return @($Case.phases.arrange) + @($Case.phases.act) + @($Case.phases.assert) + @($Case.phases.cleanup)
}

function Start-FakeTargeterAgentServer {
    param(
        [string]$Prefix,
        [ValidateSet("world-select","world-resolve","inactive","map-accepted","map-rejected","map-mismatch","cancel-sticky")]
        [string]$Mode
    )

    $fixtureHelper = Join-Path $PSScriptRoot 'helpers/native-agent-fixture.ps1'
    $targetSamples = Join-Path $PSScriptRoot 'helpers/map-targeter-samples.ps1'
    Start-Job -ArgumentList $Prefix,$Mode -ScriptBlock {
        param($Prefix,$Mode)

        . $using:fixtureHelper
        . $using:targetSamples
        Initialize-AgentFixture $Prefix
        $eventsPath = $Prefix + ".events.jsonl"
        $statePath = $Prefix + ".state.json"
        $stopPath = $Prefix + ".stop"

        function Write-FakeTargeterState([string]$Path,[bool]$WorldActive,[bool]$MapActive) {
            $json = [ordered]@{
                worldTargeting = $WorldActive
                mapTargeting = $MapActive
            } | ConvertTo-Json -Compress
            [IO.File]::WriteAllText($Path,$json,(New-Object Text.UTF8Encoding($false)))
        }
        function Read-FakeTargeterState([string]$Path) {
            $raw = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
            return [ordered]@{
                worldActive = [bool]$raw.worldTargeting
                mapActive = [bool]$raw.mapTargeting
            }
        }

        # Persist fake state outside PowerShell scopes. Every tools.call and every fresh
        # observation therefore reads the same state on Windows PowerShell 5.1 and pwsh 7.x.
        Write-FakeTargeterState $statePath `
            ($Mode -in @("world-select","world-resolve")) `
            ($Mode -in @("map-accepted","map-rejected","map-mismatch","cancel-sticky"))

        function Get-Optional($Object,[string]$Name) {
            if ($null -eq $Object) { return $null }
            $property = $Object.PSObject.Properties[$Name]
            if ($null -eq $property) { return $null }
            return $property.Value
        }

        function Write-Event([string]$Tool,$Arguments,[string]$Stage="request") {
            $copy = [ordered]@{}
            if ($null -ne $Arguments) {
                foreach ($property in $Arguments.PSObject.Properties) { $copy[$property.Name] = $property.Value }
            }
            $state = Read-FakeTargeterState $statePath
            [IO.File]::AppendAllText(
                $eventsPath,
                ([ordered]@{
                    tool=$Tool
                    stage=$Stage
                    worldTargeting=[bool]$state.worldActive
                    mapTargeting=[bool]$state.mapActive
                    arguments=$copy
                } | ConvertTo-Json -Compress -Depth 10) + [Environment]::NewLine,
                (New-Object Text.UTF8Encoding($false)))
        }
        function New-TargeterState {
            $state = Read-FakeTargeterState $statePath
            $owner = if ($state.mapActive) { 'map' } elseif ($state.worldActive) { 'world' } else { 'none' }
            $session = if ($state.mapActive) { 'stage-1' } elseif ($state.worldActive) { 'world-stage' } else { $null }
            $sample = New-MapTargeterSampleState $owner $session
            $sample.targeterStateReadable = $true
            $sample.loadedMapCount = 2
            $sample.loadedMaps = @(
                    [ordered]@{mapId="Map_11";worldObjectId="WorldObject_101";worldObjectDefName="Settlement";worldObjectLabel="Alpha";tile="110";isCurrentMap=$true},
                    [ordered]@{mapId="Map_22";worldObjectId="WorldObject_202";worldObjectDefName="Settlement";worldObjectLabel="Beta";tile="220";isCurrentMap=$false})
            $sample.readOnly = $true
            return $sample
        }

        $toolNames=@(
            "harness/get_status","harness/list_logs","harness/list_operations","rimworld/get_game_info","rimautotest/click_map_target_cell",
            "rimautotest/get_targeter_state","rimautotest/choose_loaded_world_map","rimautotest/cancel_current_targeter")

        while (-not (Test-Path -LiteralPath $stopPath)) {

            $stream = Wait-AgentFixtureConnection
            if ($null -eq $stream) { break }
            try {
                $raw=Read-AgentFixtureRequest $stream
                if ($null -eq $raw) { continue }
                $request=$raw
                $id=[string]$request.requestId
                $method=[string]$request.command

                if ($method -eq "tools.list") { Send-AgentFixtureResult $stream $id ([string[]]$ToolNames); continue }
                if ($method -ne "tools.call") { throw "unexpected method $method" }
                $name=[string]$request.call.name
                $arguments=$request.call.arguments
                switch ($name) {
                    "harness/get_status" { Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;state=@{programState="Playing";playable=$true;paused=$true;visualReady=$true}}) }
                    "rimworld/get_game_info" { Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;programState="Playing";playable=$true;paused=$true;ticksGame=8000;mapCount=1;currentMapId="Map_11"}) }
                    "harness/list_logs" { Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;count=0;logs=@()}) }
                    "harness/list_operations" { Send-AgentFixtureResult $stream $id ([ordered]@{success=$true;count=0;operations=@()}) }
                    "rimautotest/get_targeter_state" {
                        Write-Event $name $arguments
                        Send-AgentFixtureResult $stream $id (New-TargeterState)
                    }
                    "rimautotest/choose_loaded_world_map" {
                        Write-Event $name $arguments
                        $names=@($arguments.PSObject.Properties.Name)
                        $valid=$names.Count -eq 3 -and [string](Get-Optional $arguments "sessionId") -ceq "world-stage" -and
                            [string](Get-Optional $arguments "worldObjectId") -ceq "WorldObject_202" -and [int](Get-Optional $arguments "timeoutMs") -eq 1250
                        if (-not $valid) { Send-AgentFixtureResult $stream $id ([ordered]@{success=$false;message="unexpected choose schema"}); continue }
                        Write-FakeTargeterState $statePath $false $true
                        Write-Event $name $arguments "after-mutation"
                        $selection = [ordered]@{
                            success=$true; command="click_world_target"; owner="world"; sessionId="world-stage"; gameId="test-game"
                            targeterStateReadable=$true; requestedTileId=220; actualTileId=220; requestedLayerId=0; actualLayerId=0
                            requestedWorldObjectId="WorldObject_202"; actualWorldObjectId="WorldObject_202"
                            hit=$true; consumed=$true; validatorPresent=$true; validation=$true; actionResult=$true
                            stopObserved=$true; accepted=$true; beforeWorldTargeting=$true; beforeMapTargeting=$false
                            afterOwner="map"; afterSessionId="stage-1"; afterMapId="Map_11"; afterWorldTargeting=$false; afterMapTargeting=$true
                        }
                        Send-AgentFixtureResult $stream $id ([ordered]@{
                            success=$true;command="choose_loaded_world_map";mapId="Map_22";worldObjectId="WorldObject_202";tile="220"
                            worldTargetingBefore=$true;worldTargetingAfter=$false;mapTargetingAfter=$true;verified=$true;worldSelection=$selection
                        })
                    }
                    "rimautotest/click_map_target_cell" {
                        Write-Event $name $arguments
                        $names=@($arguments.PSObject.Properties.Name)
                        $valid=$names.Count -eq 5 -and [string](Get-Optional $arguments "mapId") -ceq "Map_11" -and
                            [string](Get-Optional $arguments "sessionId") -ceq "stage-1" -and
                            [int](Get-Optional $arguments "x") -eq 11 -and [int](Get-Optional $arguments "z") -eq 22 -and
                            [int](Get-Optional $arguments "timeoutMs") -eq 10000
                        if (-not $valid) { Send-AgentFixtureResult $stream $id ([ordered]@{success=$false;message="unexpected click schema"}); continue }
                        $accepted = $Mode -in @("world-select","map-accepted")
                        if ($accepted) {
                            $state=Read-FakeTargeterState $statePath
                            Write-FakeTargeterState $statePath ([bool]$state.worldActive) $false
                            Write-Event $name $arguments "after-mutation"
                        }
                        $afterSession = if ($accepted) { $null } else { 'stage-1' }
                        Send-AgentFixtureResult $stream $id (New-MapTargeterSampleClick 11 22 $null $accepted $afterSession)
                    }
                    "rimautotest/cancel_current_targeter" {
                        Write-Event $name $arguments
                        $before=Read-FakeTargeterState $statePath
                        if ([string](Get-Optional $arguments "expectedOwner") -cne 'map' -or
                            [string](Get-Optional $arguments "sessionId") -cne 'stage-1' -or
                            [string](Get-Optional $arguments "mapId") -cne 'Map_11') {
                            Send-AgentFixtureResult $stream $id ([ordered]@{success=$false;message="unexpected cancellation identity"})
                            continue
                        }
                        if ($Mode -ne "cancel-sticky") {
                            Write-FakeTargeterState $statePath $false $false
                        }
                        $after=Read-FakeTargeterState $statePath
                        Write-Event $name $arguments "after-mutation"
                        $cancel = New-MapTargeterSampleCancel
                        $cancel.afterMapTargeting = [bool]$after.mapActive
                        $cancel.changed = $before.mapActive -ne $after.mapActive
                        Send-AgentFixtureResult $stream $id $cancel
                    }
                    default { throw "unexpected tool $name" }
                }
            } finally { $stream.Dispose() }
        }
    }
}

function Invoke-TargeterPlanCase {
    param(
        [string]$Name,[string]$Mode,[string]$Xml,[int]$ExpectedExitCode,[string]$ExpectedCaseStatus,
        [string]$ExpectedErrorKind="",[scriptblock]$Verify=$null)

    $caseDir=Join-Path $script:testRoot ($Name -replace '[^A-Za-z0-9_.-]','-')
    New-Item -ItemType Directory -Path $caseDir -Force|Out-Null
    $planPath=Join-Path $caseDir "plan.xml"
    [IO.File]::WriteAllText($planPath,$Xml,(New-Object Text.UTF8Encoding($false)))
    $prefix=Join-Path $caseDir "server"
    $job=Start-FakeTargeterAgentServer -Prefix $prefix -Mode $Mode
    try {
        $readyPath=$prefix+".ready"
        $deadline=[DateTime]::UtcNow.AddSeconds(10)
        while (-not(Test-Path -LiteralPath $readyPath) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 25 }
        if (-not(Test-Path -LiteralPath $readyPath)) { throw "fake targeter Agent server did not become ready" }

        $output=& $ControllerExe "--run-dir" $caseDir "test-plan" "--file" $planPath 2>&1|Out-String
        $exitCode=$LASTEXITCODE
        $resultPath=Join-Path $caseDir "TestPlanResult.json"
        if (-not(Test-Path -LiteralPath $resultPath -PathType Leaf)) { Fail $Name "No TestPlanResult.json. exit=$exitCode output=$($output.Trim())"; return }
        $result=Get-Content -LiteralPath $resultPath -Raw|ConvertFrom-Json
        $case=@($result.cases)[0]
        $ok=$exitCode -eq $ExpectedExitCode -and [string]$case.status -eq $ExpectedCaseStatus
        if ($ok -and $ExpectedErrorKind) {
            $errors=@(Get-AllSteps $case|Where-Object{$null-ne$_ -and $null-ne$_.PSObject.Properties['errorKind'] -and [string]$_.errorKind -eq $ExpectedErrorKind})
            $ok=$errors.Count -eq 1
        }
        if (-not $ok) {
            $eventsPath=$prefix+".events.jsonl"
            $eventsText=""
            if (Test-Path -LiteralPath $eventsPath -PathType Leaf) { $eventsText=([IO.File]::ReadAllText($eventsPath)).Trim() }
            Fail $Name "exit=$exitCode expected=$ExpectedExitCode status=$($case.status) expectedStatus=$ExpectedCaseStatus expectedError=$ExpectedErrorKind output=$($output.Trim()) result=$($case|ConvertTo-Json -Compress -Depth 30) events=$eventsText"
            return
        }
        if ($null -ne $Verify) { & $Verify $result $caseDir $prefix }
        Pass $Name
    } catch { Fail $Name $_.Exception.ToString() }
    finally {
        try{[IO.File]::WriteAllText(($prefix+".stop"),"stop")}catch{}
        Wait-Job $job -Timeout 5|Out-Null
        Stop-Job $job -ErrorAction SilentlyContinue
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }
}

$worldAndCellXml=@'
<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.WorldAndCell"><Arrange><SnapshotTargeterState result="initial" /></Arrange><Act><ChooseLoadedWorldMap mapId="Map_22" timeoutMs="1250" result="choose" /><SnapshotTargeterState result="afterWorld" /><ClickMapTargetCell x="11" z="22" expectedAccepted="true" result="click" /><SnapshotTargeterState result="afterCell" /></Act><Assert><AssertTrue value="$initial.worldTargeting" /><AssertTrue value="$choose.freshResolved" /><AssertTrue value="$afterWorld.mapTargeting" /><AssertTrue value="$click.accepted" /><AssertTrue value="$click.freshResolved" /><AssertFalse value="$afterCell.anyTargeting" /><AssertNoErrorLog /></Assert></TestCase></TestPlan>
'@
$rejectAndCancelXml=@'
<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.RejectAndCancel"><Arrange /><Act><ClickMapTargetCell x="11" z="22" expectedAccepted="false" result="rejected" /><SnapshotTargeterState result="afterRejected" /><CancelCurrentTargeter result="cancel" /><SnapshotTargeterState result="afterCancel" /></Act><Assert><AssertFalse value="$rejected.accepted" /><AssertTrue value="$rejected.freshResolved" /><AssertTrue value="$afterRejected.mapTargeting" /><AssertTrue value="$cancel.changed" /><AssertTrue value="$cancel.freshResolved" /><AssertFalse value="$afterCancel.anyTargeting" /><AssertNoErrorLog /></Assert></TestCase></TestPlan>
'@
$zeroMapXml='<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.ZeroMap"><Arrange /><Act><ChooseLoadedWorldMap mapId="Map_Missing" result="choose" /></Act><Assert /></TestCase></TestPlan>'
$ambiguousMapXml='<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.AmbiguousMap"><Arrange /><Act><ChooseLoadedWorldMap result="choose" /></Act><Assert /></TestCase></TestPlan>'
$inactiveWorldXml='<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.InactiveWorld"><Arrange /><Act><ChooseLoadedWorldMap mapId="Map_22" result="choose" /></Act><Assert /></TestCase></TestPlan>'
$inactiveMapXml='<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.InactiveMap"><Arrange /><Act><ClickMapTargetCell x="11" z="22" result="click" /></Act><Assert /></TestCase></TestPlan>'
$inactiveCancelXml='<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.InactiveCancel"><Arrange /><Act><CancelCurrentTargeter result="cancel" /></Act><Assert /></TestCase></TestPlan>'
$acceptanceMismatchXml='<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.AcceptanceMismatch"><Arrange /><Act><ClickMapTargetCell x="11" z="22" expectedAccepted="true" result="click" /></Act><Assert /></TestCase></TestPlan>'
$cancelStickyXml='<TestPlan version="1"><TestCase id="Harness.M3B3.FakeTargeter.CancelSticky"><Arrange /><Act><CancelCurrentTargeter result="cancel" /></Act><Assert /></TestCase></TestPlan>'
$invalidSelectorsXml='<TestPlan version="1"><TestCase id="Harness.M3B3.Invalid.TargeterSelectors"><Arrange /><Act><ChooseLoadedWorldMap worldObjectId="WorldObject_202" mapId="Map_22" timeoutMs="100" result="choose" /></Act><Assert /></TestCase></TestPlan>'

$testRoot=Join-Path $env:TEMP ("rath-m3b3-targeter-"+[Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $testRoot -Force|Out-Null
try {
    $invalidPath=Join-Path $testRoot "invalid-selectors.xml"
    [IO.File]::WriteAllText($invalidPath,$invalidSelectorsXml,(New-Object Text.UTF8Encoding($false)))
    $validation=& $ControllerExe "test-plan-validate" "--file" $invalidPath 2>&1|Out-String
    Check ($LASTEXITCODE -eq 2 -and $validation -match "accepts at most one" -and $validation -match "must be 250\.\.60000") "validator rejects conflicting map identity and unbounded timeout" $validation.Trim()

    Invoke-TargeterPlanCase -Name "unique map resolve and accepted map cell" -Mode "world-select" -Xml $worldAndCellXml -ExpectedExitCode 0 -ExpectedCaseStatus "PASS" -Verify {
        param($Result,$RunDirectory,$Prefix)
        $case=@($Result.cases)[0]
        $initial=(Get-StepByVariable $case "initial").resultSummary
        $choose=(Get-StepByVariable $case "choose").resultSummary
        $click=(Get-StepByVariable $case "click").resultSummary
        $afterCell=(Get-StepByVariable $case "afterCell").resultSummary
        Check ($Result.overallStatus -eq "PASS" -and $Result.runtimeHealth.status -eq "HEALTHY") "fake targeter round trip remains runtime-healthy" ($Result|ConvertTo-Json -Compress -Depth 14)
        Check ($initial.loadedMapCount -eq 2 -and $choose.worldObjectId -eq "WorldObject_202" -and $choose.mapId -eq "Map_22" -and $choose.tile -eq "220") "mapId resolves uniquely to exact companion worldObjectId" (($initial,$choose)|ConvertTo-Json -Compress -Depth 12)
        Check ($choose.before.worldTargeting -eq $true -and $choose.after.worldTargeting -eq $false -and $choose.after.mapTargeting -eq $true -and $choose.freshResolved -eq $true) "world choice retains fresh before/after observations" ($choose|ConvertTo-Json -Compress -Depth 12)
        Check ($click.before.mapTargeting -eq $true -and $click.after.mapTargeting -eq $false -and $click.accepted -eq $true -and $click.freshResolved -eq $true) "accepted map cell retains fresh before/after observations" ($click|ConvertTo-Json -Compress -Depth 12)
        Check ($afterCell.anyTargeting -eq $false) "independent snapshots confirm targeter transition" ($afterCell|ConvertTo-Json -Compress -Depth 10)
        $events=@(Get-Content -LiteralPath ($Prefix+".events.jsonl")|ForEach-Object{$_|ConvertFrom-Json})
        $chooseRequests=@($events|Where-Object{ $_.tool -eq "rimautotest/choose_loaded_world_map" -and $_.stage -eq "request" })
        $clickRequests=@($events|Where-Object{ $_.tool -eq "rimautotest/click_map_target_cell" -and $_.stage -eq "request" })
        Check ($chooseRequests.Count -eq 1 -and $clickRequests.Count -eq 1) "adapter dispatches one exact world choice and one map click" (($events.tool)-join ',')
    }

    Invoke-TargeterPlanCase -Name "rejected map cell and cancel" -Mode "map-rejected" -Xml $rejectAndCancelXml -ExpectedExitCode 0 -ExpectedCaseStatus "PASS" -Verify {
        param($Result,$RunDirectory,$Prefix)
        $case=@($Result.cases)[0]
        $rejected=(Get-StepByVariable $case "rejected").resultSummary
        $afterRejected=(Get-StepByVariable $case "afterRejected").resultSummary
        $cancel=(Get-StepByVariable $case "cancel").resultSummary
        $afterCancel=(Get-StepByVariable $case "afterCancel").resultSummary
        Check ($rejected.accepted -eq $false -and $rejected.before.mapTargeting -eq $true -and $rejected.after.mapTargeting -eq $true) "rejected map cell is an explicit verified product outcome" ($rejected|ConvertTo-Json -Compress -Depth 12)
        Check ($afterRejected.mapTargeting -eq $true -and $cancel.before.anyTargeting -eq $true -and $cancel.after.anyTargeting -eq $false -and $cancel.changed -eq $true -and $cancel.freshResolved -eq $true -and $afterCancel.anyTargeting -eq $false) "cancel has fresh before/after and independent final snapshot" (($afterRejected,$cancel,$afterCancel)|ConvertTo-Json -Compress -Depth 12)
        $events=@(Get-Content -LiteralPath ($Prefix+".events.jsonl")|ForEach-Object{$_|ConvertFrom-Json})
        $clickRequests=@($events|Where-Object{ $_.tool -eq "rimautotest/click_map_target_cell" -and $_.stage -eq "request" })
        $cancelRequests=@($events|Where-Object{ $_.tool -eq "rimautotest/cancel_current_targeter" -and $_.stage -eq "request" })
        $cancelArgumentCount=0
        if ($cancelRequests.Count -eq 1 -and $null -ne $cancelRequests[0].arguments) {
            $cancelArgumentCount=@($cancelRequests[0].arguments.PSObject.Properties).Count
        }
        Check ($clickRequests.Count -eq 1 -and $cancelRequests.Count -eq 1 -and $cancelArgumentCount -eq 3) "rejection and identity-bound cancel each dispatch exactly once" (($events|ConvertTo-Json -Compress -Depth 8))
    }

    Invoke-TargeterPlanCase -Name "zero map resolve fails closed" -Mode "world-resolve" -Xml $zeroMapXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedErrorKind "TargeterMapNotFound"
    Invoke-TargeterPlanCase -Name "ambiguous map resolve fails closed" -Mode "world-resolve" -Xml $ambiguousMapXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedErrorKind "AmbiguousTargeterMap"
    Invoke-TargeterPlanCase -Name "inactive world targeter fails closed" -Mode "inactive" -Xml $inactiveWorldXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedErrorKind "TargeterNotActive"
    Invoke-TargeterPlanCase -Name "inactive map targeter fails closed" -Mode "inactive" -Xml $inactiveMapXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedErrorKind "TargeterNotActive"
    Invoke-TargeterPlanCase -Name "inactive cancel fails closed" -Mode "inactive" -Xml $inactiveCancelXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedErrorKind "TargeterNotActive"
    Invoke-TargeterPlanCase -Name "unexpected map-cell rejection fails verification" -Mode "map-mismatch" -Xml $acceptanceMismatchXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedErrorKind "TargeterVerificationFailed"
    Invoke-TargeterPlanCase -Name "sticky targeter after cancel fails verification" -Mode "cancel-sticky" -Xml $cancelStickyXml -ExpectedExitCode 2 -ExpectedCaseStatus "ERROR" -ExpectedErrorKind "TargeterVerificationFailed"
}
finally {
    $resolvedRoot=[IO.Path]::GetFullPath($testRoot)
    $resolvedTemp=[IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')+'\'
    if ($resolvedRoot.StartsWith($resolvedTemp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($resolvedRoot).StartsWith("rath-m3b3-targeter-",[StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $resolvedRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "M3-B3 targeter semantic smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "M3-B3 targeter semantic smoke: PASS"
exit 0
