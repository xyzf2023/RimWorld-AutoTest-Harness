[CmdletBinding()]
param([string]$ControllerExe = (Join-Path $PSScriptRoot '../bin/controller/RimWorldAutoTestHarness.Controller.exe'),
    [switch]$InProcess)

$ErrorActionPreference = 'Stop'
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path
if ($InProcess) { $entry = [Reflection.Assembly]::LoadFrom($ControllerExe).EntryPoint }
. (Join-Path $PSScriptRoot '../launcher/lib/HarnessStorage.ps1')
$root = [IO.Directory]::CreateDirectory((Join-Path (Get-HarnessRunsRoot) ('held-things-plan-' + [guid]::NewGuid().ToString('N')))).FullName
Write-Host "Offline XML runner evidence: $root"

function Get-ReadPair([string]$Prefix, [int]$Depth) {
    foreach ($i in 1,2) {
        '<ReadHeldThings anchorId="Thing_10{0}" mapId="Map_7" holderSlot="direct" maxMembers="12" maxDepth="{1}" result="{2}{0}"/>' -f $i,$Depth,$Prefix
    }
}

function New-HeldPlan([string]$Mode, [bool]$Drop) {
    $depth = if ($Drop) { 1 } else { 2 }
    $arrange = @(Get-ReadPair saved $depth)
    foreach ($i in 1,2) {
        if ($Drop) {
            $arrange += '<AssertHeldThings actual="$saved{0}" parentId="Thing_10{0}" childId="Thing_30{0}"/>' -f $i
        } else {
            $arrange += '<AssertHeldThings actual="$saved{0}" parentId="Thing_10{0}" childId="Thing_20{0}"/>' -f $i
            $arrange += '<AssertHeldThings actual="$saved{0}" parentId="Thing_20{0}" childId="Thing_30{0}"/>' -f $i
        }
    }
    $arrange += '<SaveScenario name="HeldFixture"/>'
    $act = @('<StepTicks ticks="1"/>')
    $directPrefix = if ($Drop) { 'released' } else { 'direct' }
    $act += Get-ReadPair $directPrefix $depth
    foreach ($i in 1,2) {
        if ($Drop) {
            $act += '<AssertHeldThings actual="$released{0}" parentId="Thing_10{0}" childId="Thing_30{0}" present="false"/>' -f $i
        } else {
            $act += '<AssertHeldThings actual="$direct{0}" expected="$saved{0}"/>' -f $i
        }
    }
    $act += '<LoadScenario name="HeldFixture"/>'
    $act += Get-ReadPair restored $depth
    foreach ($i in 1,2) {
        $act += '<AssertHeldThings actual="$restored{0}" expected="$saved{0}"/>' -f $i
    }
    $asserts = @('<AssertHeldThings actual="$restored1" expected="$saved1"/>')
    if ($Drop) {
        $act += '<StepTicks ticks="1"/>'
        $act += Get-ReadPair empty $depth
        foreach ($i in 1,2) {
            $asserts += '<AssertHeldThings actual="$empty{0}" parentId="Thing_10{0}" childId="Thing_30{0}" present="false"/>' -f $i
            $asserts += '<SnapshotScene scope="map" category="pawn" mapId="Map_7" entityId="Thing_30{0}" result="landed{0}"/>' -f $i
            $asserts += '<AssertEquals expected="1" actual="$landed{0}.totalCount"/>' -f $i
            if ($Mode -eq 'wrong-map' -and $i -eq 2) { continue }
            $asserts += '<AssertEquals expected="Thing_30{0}" actual="$landed{0}.firstEntity.entityId"/>' -f $i
            $asserts += '<AssertTrue value="$landed{0}.firstEntity.independentOnMap"/>' -f $i
        }
    }
    return @"
<TestPlan version="1" observeFramePerformance="false">
  <TestCase id="Fixture.$Mode">
    <Arrange>
$($arrange -join [Environment]::NewLine)
    </Arrange>
    <Act>
$($act -join [Environment]::NewLine)
    </Act>
    <Assert>
$($asserts -join [Environment]::NewLine)
    </Assert>
  </TestCase>
</TestPlan>
"@
}

function Invoke-HeldCase([string]$Mode, [bool]$Drop, [string]$Step = '', [string[]]$Details = @()) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $root $Mode)).FullName
    $plan = Join-Path $dir 'plan.xml'
    [IO.File]::WriteAllText($plan, (New-HeldPlan $Mode $Drop))
    $validation = & $ControllerExe test-plan-validate --file $plan | Out-String
    [IO.File]::WriteAllText((Join-Path $dir 'validation.json'), $validation)
    if ($LASTEXITCODE -ne 0) { throw "Invalid $Mode plan: $validation" }

    # 夹具用内存模拟存读档。实际执行器、变量解析、桥接报文和断言均使用待验 Controller。
    $fixtureScript = Join-Path $PSScriptRoot 'held-things-plan-fixture.ps1'
    $job = Start-ThreadJob -ScriptBlock { param($File,$Dir,$Mode) & $File $Dir $Mode } -ArgumentList $fixtureScript,$dir,$Mode
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(8)
        while (-not (Test-Path -LiteralPath (Join-Path $dir 'fixture.ready'))) {
            if ($job.State -in @('Failed','Completed') -or [DateTime]::UtcNow -gt $deadline) { throw 'Fixture startup failed.' }
            Start-Sleep -Milliseconds 50
        }
        $cliArgs = [string[]]@('--run-dir',$dir,'--connect-timeout','5','--request-timeout','8','test-plan','--file',$plan)
        if ($InProcess) {
            $stdout = [Console]::Out
            $capture = [IO.StringWriter]::new()
            try {
                [Console]::SetOut($capture)
                $exitCode = $entry.Invoke($null,(,$cliArgs))
                $out = $capture.ToString()
            } finally { [Console]::SetOut($stdout); $capture.Dispose() }
        } else {
            $out = & $ControllerExe @cliArgs | Out-String
            $exitCode = $LASTEXITCODE
        }
        [IO.File]::WriteAllText((Join-Path $dir 'controller.json'), $out)
        $path = Join-Path $dir 'TestPlanResult.json'
        if (-not (Test-Path -LiteralPath $path)) { throw "No TestPlanResult for $Mode. $out" }
        $report = Get-Content -Raw -Encoding UTF8 -LiteralPath $path | ConvertFrom-Json
        $case = $report.cases[0]
        $failed = @(@($case.phases.arrange) + @($case.phases.act) + @($case.phases.assert) | Where-Object { $_.status -in @('FAIL','ERROR') })
        $ok = $exitCode -eq 0 -and $case.status -ceq 'PASS'
        if ($Step) {
            $ok = $exitCode -in 1,2 -and $failed.Count -gt 0 -and $failed[0].element -ceq $Step
            foreach ($text in $Details) { $ok = $ok -and $failed[0].message.Contains($text) }
        }
        $message = if ($failed.Count) { $failed[0].message } else { $null }
        Write-Host "$Mode : matched=$ok, exit=$exitCode, $message"
        return @{mode=$Mode; matched=$ok; exitCode=$exitCode; caseStatus=$case.status; message=$message; expectedStep=$Step}
    } finally {
        [IO.File]::WriteAllText((Join-Path $dir 'fixture.stop'), 'stop')
        Wait-Job $job -Timeout 5 | Out-Null
        if ($job.State -eq 'Running') { Stop-Job $job }
        try { Receive-Job $job | Out-Null } finally { Remove-Job $job }
    }
}

$rows = @(
    Invoke-HeldCase 'reordered' $false
    Invoke-HeldCase 'landing' $true
    Invoke-HeldCase 'swap' $false 'AssertHeldThings' @('Thing_201','Thing_30')
    Invoke-HeldCase 'reference-only' $false 'AssertHeldThings' @('Thing_201','Thing_301')
    Invoke-HeldCase 'lost' $false 'AssertHeldThings' @('Thing_201','Thing_301')
    Invoke-HeldCase 'double-parent' $false 'ReadHeldThings' @('Thing_301')
    Invoke-HeldCase 'reverse' $false 'ReadHeldThings' @('Thing_201','Thing_301')
    Invoke-HeldCase 'missing-anchor' $false 'ReadHeldThings' @('Thing_101','AnchorNotFound')
    Invoke-HeldCase 'truncated-absence' $true 'ReadHeldThings' @('MemberLimit')
    Invoke-HeldCase 'retained' $true 'AssertHeldThings' @('Thing_102','Thing_302')
    Invoke-HeldCase 'stale-owner' $true 'AssertTrue' @('false')
    Invoke-HeldCase 'wrong-map' $true 'AssertEquals' @('0')
    Invoke-HeldCase 'wrong-row-map' $true 'SnapshotScene' @('Thing_302')
    Invoke-HeldCase 'stale-first-row' $true 'SnapshotScene' @('Thing_302')
)
$summary = @{source='offline-native-agent-fixture';inProcess=$InProcess.IsPresent;controller=$ControllerExe
    controllerSha256=(Get-FileHash -LiteralPath $ControllerExe -Algorithm SHA256).Hash; cases=$rows}
[IO.File]::WriteAllText((Join-Path $root 'summary.json'), ($summary | ConvertTo-Json -Depth 6))
if (@($rows | Where-Object { -not $_.matched }).Count) { exit 1 }
