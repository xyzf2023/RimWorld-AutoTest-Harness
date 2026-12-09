[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $repo 'launcher\lib\PoolLease.ps1')

$fixtures = Join-Path (Get-HarnessRunsRoot) 'pool-fixtures'
$output = Join-Path $fixtures ([guid]::NewGuid().ToString('D'))
[void][IO.Directory]::CreateDirectory($output)
$report = Join-Path $output 'boot-proof-results.json'
$results = [Collections.Generic.List[object]]::new()
$machine = [guid]::NewGuid().ToString('D')
$volume = [guid]::NewGuid().ToString('D')
$bootId = [guid]::NewGuid().ToString('D')
$firstBoot = [datetime]::UtcNow.Date.AddDays(-3)
$nextBoot = $firstBoot.AddDays(1)

function New-FixtureSample([datetime]$Boot, [long]$UptimeMs, [string]$Id=$bootId) {
    $utc = $Boot.AddMilliseconds($UptimeMs)
    [pscustomobject][ordered]@{
        Version=1; MachineGuid=$machine; MachineName='RATH-FIXTURE'; SystemVolumeGuid=$volume; BootId=$Id
        BootUtcTicks=[string]$Boot.Ticks; KernelUtcTicks=[string]$utc.Ticks
        UtcBeforeTicks=[string]$utc.Ticks; UtcAfterTicks=[string]$utc.Ticks
        UptimeBeforeMs=[string]$UptimeMs; UptimeAfterMs=[string]$UptimeMs
    }
}
function Assert-Case([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
}
function Set-FixtureText([string]$Path,[string]$Text) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path,$Text)
}
function Test-Case([string]$Name,[scriptblock]$Test) {
    try {
        $details = @(& $Test)
        $entry = [ordered]@{name=$Name; passed=$true; details=$details}
    } catch {
        $entry = [ordered]@{name=$Name; passed=$false; diagnostic=$_.Exception.Message; location=$_.ScriptStackTrace}
    }
    $results.Add($entry)
    Set-FixtureText $report (ConvertTo-Json -Depth 6 -InputObject $results.ToArray())
    Write-Host "$Name => $($entry.passed)"
}
$earlier = New-FixtureSample $firstBoot 28800000
$afterRestart = New-FixtureSample $nextBoot 240000
$checkpointSample = New-FixtureSample $firstBoot 29400000
function Get-PoolNativeBootSample {
    # 只替换 Windows 底层读数，其余样本校验、证据绑定、加锁及复位均使用启动器实际代码。
    if ($script:denySample) { throw [UnauthorizedAccessException]::new('Fixture denied the system clock query.') }
    return $script:sample
}
$script:denySample = $false
$script:sample = $earlier
function Get-PoolResourceSnapshot([string]$PoolRoot) {
    if ((Get-PoolFixtureRoot $PoolRoot) -ne $PoolRoot) { throw 'Outside the test fixture.' }
    return [pscustomobject]@{FreeDiskBytes=8GB}
}

Test-Case 'restart-with-stable-boot-guid' {
    Assert-Case (Test-PoolProvenRestart -Earlier $earlier -Current $afterRestart) 'Stable boot GUID masked the sequential boot and monotonic reset.'
}
Test-Case 'same-boot-increasing-uptime' {
    $sameBoot = New-FixtureSample $firstBoot 36000000
    Assert-Case (-not (Test-PoolProvenRestart $earlier $sameBoot)) 'Same-boot uptime growth was treated as a restart.'
}
Test-Case 'forward-clock-correction-without-counter-reset' {
    $clockJump = New-FixtureSample $nextBoot 36000000
    Assert-Case (-not (Test-PoolProvenRestart $earlier $clockJump)) 'A forward wall-clock jump was treated as a restart.'
}
Test-Case 'counter-reset-without-later-boot' {
    $rollback = New-FixtureSample $firstBoot 240000
    Assert-Case (-not (Test-PoolProvenRestart $earlier $rollback)) 'A backward or reordered sample was treated as a restart.'
}
Test-Case 'changed-guid-with-old-boot-time' {
    $sameBoot = New-FixtureSample $firstBoot 36000000 ([guid]::NewGuid().ToString('D'))
    Assert-Case (-not (Test-PoolProvenRestart $earlier $sameBoot)) 'A changed firmware GUID alone authorized restart.'
}
Test-Case 'later-boot-and-new-guid-even-with-longer-uptime' {
    $longRunning = New-FixtureSample $nextBoot 36000000 ([guid]::NewGuid().ToString('D'))
    Assert-Case (Test-PoolProvenRestart $earlier $longRunning) 'New boot epoch and changed boot GUID did not establish restart.'
}
Test-Case 'reject-other-machine-and-system-volume' {
    foreach ($key in 'MachineGuid','SystemVolumeGuid') {
        $other = New-FixtureSample $nextBoot 240000
        $other.$key = [guid]::NewGuid().ToString('D')
        Assert-Case (-not (Test-PoolProvenRestart $earlier $other)) "Another $key supplied reboot proof."
    }
}
Test-Case 'reject-inconsistent-clock-observation' {
    $bad = New-FixtureSample $nextBoot 240000
    $bad.KernelUtcTicks = [string]([long]$bad.KernelUtcTicks + [timespan]::FromMinutes(5).Ticks)
    Assert-Case (-not (Test-PoolProvenRestart $earlier $bad)) 'Inconsistent UTC and uptime measurements were accepted.'
}

function New-BootFixture([switch]$Legacy,$After=$null,$IssueSample=$earlier) {
    $dir = if ($After) { $After.Root } else { Join-Path $fixtures ([guid]::NewGuid().ToString('D')) }
    $caseRoot = Resolve-PoolLeaseRoot $dir
    $slot = Join-Path $caseRoot 'slot-1'
    $source = Join-Path $caseRoot 'steamapps\common\RimWorld'
    if (-not $After) {
        foreach ($name in 'RimWorld.exe','Assembly-CSharp.dll','RimWorld.dll','Assets.zip','RimWorld.deps.json','RimWorld.runtimeconfig.json','Data\Core\About\About.xml') {
            Set-FixtureText (Join-Path $source $name) "tiny non-executable fixture $name"
        }
        Set-FixtureText (Join-Path $source 'Version.txt') '1.7.0 rev900'
        Set-FixtureText (Join-Path $caseRoot 'steamapps\appmanifest_294100.acf') @'
"AppState"
{
    "appid" "294100"
    "installdir" "RimWorld"
    "StateFlags" "4"
    "buildid" "123"
}
'@
        $baseline = Get-PoolSteamBaseline $source
        Invoke-PoolMaintenance -PoolRoot $caseRoot -SlotNumber 1 -Action {
            param($rootPath,$reserve)
            Sync-PoolSlotBaseline -SlotRoot $rootPath -Baseline $baseline -ReserveBytes 0
            Assert-PoolSlotBaseline $rootPath $baseline
        } | Out-Null
    } else {
        Assert-Case ((Get-PoolSlotRecord $slot).Status -eq 'Ready') 'Previous fixture run did not return its slot.'
        $baseline = $After.Baseline
    }
    $script:sample = $IssueSample
    $script:denySample = $false
    $run = 'boot-' + [guid]::NewGuid().ToString('N')
    $lease = Enter-PoolLease -PoolRoot $caseRoot -SteamGamePath $source -RunId $run
    $leaseFile = Join-Path $slot 'lease.json'
    try {
        $issued = Read-PoolLeaseRecord $lease.Receipt
        $record = Get-PoolSlotRecord $slot
        foreach ($copy in $issued,$record) {
            Assert-Case ($copy.BootSample.UptimeBeforeMs -eq $IssueSample.UptimeBeforeMs -and $copy.BootSample.KernelUtcTicks -eq $IssueSample.KernelUtcTicks) 'Issuance did not persist the measured monotonic sample.'
        }
    } finally { Complete-PoolLease $lease }
    # 重建本轮夹具的隔离现场，所有假进程号先验证无人使用；不创建或终止任何游戏进程。
    $pids = @(2147483000,2147483001,2147483002)
    if (Get-Process -Id $pids -ErrorAction SilentlyContinue) { throw 'Synthetic PID unexpectedly exists.' }
    $token = [guid]::NewGuid().ToString('N')
    $game = Join-Path $slot 'game'
    $record.Status='Quarantined'; $record.Reason='fixture lost tracked job'
    $record.JobName='Global\RathPool-' + $token; $record.BootId=$bootId
    $record.WorkerPid=$pids[0]; $record.GamePid=$pids[1]; $record.GameExe=Join-Path $game 'RimWorld.exe'
    $record.WorkerStartTicks=[string]([long]$IssueSample.UtcBeforeTicks - [timespan]::FromSeconds(10).Ticks)
    $record.GameStartTicks=[string]([long]$IssueSample.UtcAfterTicks + [timespan]::FromSeconds(10).Ticks)
    if ($Legacy) {
        $record.PSObject.Properties.Remove('BootSample')
        $record.PSObject.Properties.Remove('PriorIssuanceSha256')
    }
    Write-PoolLeaseRecord $leaseFile $record
    Write-PoolLeaseRecord $lease.Receipt $record
    $readyPath = Join-Path $caseRoot "issued\$token.job-ready"
    $donePath = Join-Path $caseRoot "issued\$token.job-exited"
    $ready = [ordered]@{JobName=$record.JobName;WorkerPid=$record.WorkerPid;ObserverPid=$pids[2]}
    Write-PoolLeaseRecord $readyPath $ready
    $own = Join-Path $caseRoot "runs\$run\ProcessOwnership.json"
    $when = [datetime]::new([long]$record.GameStartTicks,[DateTimeKind]::Utc)
    Set-FixtureText $own (([ordered]@{
        owner='Harness.Launcher';runId=$run;poolSlot=1;poolWorkerPid=$pids[0];processId=$pids[1]
        processStartTimeUtc=$when.ToString('o');startedAtUtc=$when.AddSeconds(1).ToString('o');poolGameRoot=$game;steamGamePath=$source
        poolBuildId=$record.BuildId;poolFingerprint=$record.Fingerprint
    }) | ConvertTo-Json)
    [pscustomobject]@{Root=$caseRoot;Slot=$slot;Record=$record;LeaseFile=$leaseFile;Receipt=$lease.Receipt;Token=$token;
        Ready=$readyPath;Done=$donePath;Ownership=$own;Baseline=$baseline;Marker=(Join-Path $caseRoot "$run.reset-called");
        Checkpoint=(Join-Path $caseRoot "issued\$token.boot-checkpoint\checkpoint.proof")}
}
function Invoke-FixtureRecovery($Case,[switch]$Checkpoint,[switch]$Proof) {
    Invoke-PoolMaintenance -PoolRoot $Case.Root -SlotNumber 1 -Checkpoint:$Checkpoint -AllowRestartProof:$Proof -Action {
        param($rootPath,$reserve)
        Set-FixtureText $Case.Marker 'reset callback reached'
        Assert-PoolSlotBaseline $rootPath $Case.Baseline
    } | Out-Null
}
function Assert-RecoveryDenied($Case,[scriptblock]$Operation,[string]$Expect='ResetFailure') {
    $message = ''
    try { & $Operation } catch { $message = $_.Exception.Message }
    Assert-Case ($message -match ('\[' + [Regex]::Escape($Expect) + '\]')) "Expected [$Expect] refusal; observed '$message'."
    Assert-Case (-not [IO.File]::Exists($Case.Marker)) 'A denied proof executed the reset callback.'
    Assert-Case ((Get-PoolSlotRecord $Case.Slot).Status -eq 'Quarantined') 'A denied proof released the slot.'
    return $message
}
function Assert-FixtureReset($Case,[switch]$Proof) {
    Invoke-FixtureRecovery $Case -Proof:$Proof
    Assert-Case ([IO.File]::Exists($Case.Marker) -and (Get-PoolSlotRecord $Case.Slot).Status -eq 'Ready') 'Reset did not verify and release the slot.'
    "fixture=$($Case.Root) state=Ready"
}

Test-Case 'issued-sample-allows-reset-after-stable-guid-restart' {
    $f = New-BootFixture
    $script:sample = $afterRestart
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f }
    Assert-FixtureReset $f -Proof
    $audits = @(Get-ChildItem -LiteralPath (Join-Path $f.Root 'issued') -File -Filter '*.boot-recovery.proof')
    Assert-Case ($audits.Count -eq 1) 'Missing proof audit before reset.'
    $audits[0].FullName
}
Test-Case 'same-boot-and-wall-clock-jump-block-reset' {
    $f = New-BootFixture
    foreach ($boot in $firstBoot,$nextBoot) {
        $script:sample = New-FixtureSample $boot 36000000
        Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
    }
}
Test-Case 'reboot-between-issuance-and-game-creation-does-not-release' {
    $f = New-BootFixture
    $between = [datetime]::new([long]$earlier.UtcAfterTicks,[DateTimeKind]::Utc).AddSeconds(5)
    $script:sample = New-FixtureSample $between 240000
    Assert-Case (Test-PoolProvenRestart $earlier $script:sample) 'Fixture must prove restart after issuance to exercise the game identity check.'
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
}
Test-Case 'issuance-boot-after-worker-creation-does-not-bind' {
    $f = New-BootFixture
    $signedUtc = [datetime]::new([long]$earlier.UtcAfterTicks,[DateTimeKind]::Utc)
    $record = Read-PoolLeaseRecord $f.LeaseFile
    $record.BootSample = New-FixtureSample ($signedUtc.AddSeconds(-3)) 3000
    Write-PoolLeaseRecord $f.LeaseFile $record
    Write-PoolLeaseRecord $f.Receipt $record
    $script:sample = New-FixtureSample $nextBoot 500
    Assert-Case (Test-PoolProvenRestart $record.BootSample $script:sample) 'Fixture should reach the signed worker/boot boundary.'
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
}
Test-Case 'legacy-checkpoint-binds-only-future-restart' {
    $f = New-BootFixture -Legacy
    $originalHash = (Get-FileHash -LiteralPath $f.LeaseFile).Hash
    $script:sample = $checkpointSample
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
    Invoke-FixtureRecovery $f -Checkpoint
    Assert-Case ([IO.File]::Exists($f.Checkpoint)) 'Checkpoint missing.'
    Assert-Case (-not [IO.File]::Exists($f.Marker) -and (Get-FileHash -LiteralPath $f.LeaseFile).Hash -ceq $originalHash) 'Checkpoint edited the original lease or entered reset.'
    $firstHash = (Get-FileHash -LiteralPath $f.Checkpoint).Hash
    Invoke-FixtureRecovery $f -Checkpoint
    Assert-Case ((Get-FileHash -LiteralPath $f.Checkpoint).Hash -ceq $firstHash) 'Repeated checkpoint changed the original observation.'
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
    $script:sample = $afterRestart
    Assert-FixtureReset $f -Proof
    Assert-Case ((Get-FileHash -LiteralPath $f.Checkpoint).Hash -ceq $firstHash) 'Recovery rewrote the checkpoint.'
    "originalLeaseSha256=$originalHash checkpointSha256=$firstHash"
}
Test-Case 'legacy-utc-alone-never-proves-past-restart' {
    $f = New-BootFixture -Legacy
    $script:sample = $afterRestart
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
    Invoke-FixtureRecovery $f -Checkpoint
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
}
Test-Case 'checkpoint-does-not-authorize-a-replaced-lease' {
    $f = New-BootFixture -Legacy
    $script:sample = $checkpointSample
    Invoke-FixtureRecovery $f -Checkpoint
    $script:sample = $afterRestart
    $other = Read-PoolLeaseRecord $f.LeaseFile
    # 收据和租约同时换成新的创建时间；旧检查点必须仍然绑定到原先那一份身份。
    $other.WorkerStartTicks = [string]([long]$other.WorkerStartTicks - [timespan]::TicksPerSecond)
    Write-PoolLeaseRecord $f.LeaseFile $other
    Write-PoolLeaseRecord $f.Receipt $other
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
}
Test-Case 'replayed-slot-does-not-supersede-another-issued-run' {
    foreach ($status in 'Active','Ready') {
        $f = New-BootFixture -Legacy
        $script:sample = $checkpointSample
        Invoke-FixtureRecovery $f -Checkpoint
        # 原租约、进程身份和基线都与检查点相符，签发目录中另有未结束或更新的测试。
        $other = Read-PoolLeaseRecord $f.Receipt
        $other.RunId = 'other-' + [guid]::NewGuid().ToString('N')
        $other.JobName = 'Global\RathPool-' + [guid]::NewGuid().ToString('N')
        $other.Status = $status
        $other.Reason = ''
        $offset = if ($status -eq 'Ready') { [timespan]::FromSeconds(5).Ticks } else { -[timespan]::FromSeconds(5).Ticks }
        $other.WorkerStartTicks = [string]([long]$other.WorkerStartTicks + $offset)
        $other.GameStartTicks = [string]([long]$other.GameStartTicks + $offset)
        Write-PoolLeaseRecord (Join-Path $f.Root "issued\$($other.RunId).json") $other
        $script:sample = $afterRestart
        Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
        "competingRun=$($other.RunId) status=$status"
    }
}
Test-Case 'new-lease-requires-exact-prior-issuance-history' {
    $old = New-BootFixture -Legacy
    $script:sample = $checkpointSample
    Invoke-FixtureRecovery $old -Checkpoint
    $script:sample = $afterRestart
    Assert-FixtureReset $old -Proof
    # 在同一夹具模拟旧版正常完成的一条 Ready 收据，它早于下一次真正签发。
    $ready = Read-PoolLeaseRecord $old.Receipt
    $ready.Status = 'Ready'
    $ready.Reason = ''
    Write-PoolLeaseRecord $old.Receipt $ready
    $fresh = New-BootFixture -After $old -IssueSample (New-FixtureSample $nextBoot 28800000)
    $script:sample = New-FixtureSample ($nextBoot.AddDays(1)) 240000
    Assert-Case ($fresh.Record.PriorIssuanceSha256 -match '^[A-Fa-f0-9]{64}$') 'New lease did not retain its previous issuance history digest.'
    $backup = Join-Path $old.Root 'original-issuance.proof'
    [IO.File]::Move($old.Receipt,$backup)
    try {
        Assert-RecoveryDenied $fresh { Invoke-FixtureRecovery $fresh -Proof }
        # 保持 JSON 业务字段一致，仅改变原始内容，核验历史文件摘要确实生效。
        [IO.File]::Copy($backup,$old.Receipt)
        [IO.File]::AppendAllText($old.Receipt,[Environment]::NewLine)
        Assert-RecoveryDenied $fresh { Invoke-FixtureRecovery $fresh -Proof }
    } finally {
        if ([IO.File]::Exists($old.Receipt)) { [IO.File]::Move($old.Receipt,(Join-Path $old.Root 'changed-issuance.proof')) }
        [IO.File]::Move($backup,$old.Receipt)
    }
    foreach ($state in 'Ready','Active') {
        $extra = Read-PoolLeaseRecord $old.Receipt
        $extra.Status = $state
        $extra.RunId = 'later-' + [guid]::NewGuid().ToString('N')
        $path = Join-Path $fresh.Root "issued\$($extra.RunId).json"
        Write-PoolLeaseRecord $path $extra
        try { Assert-RecoveryDenied $fresh { Invoke-FixtureRecovery $fresh -Proof } }
        finally { [IO.File]::Move($path,(Join-Path $fresh.Root "$($extra.RunId).preserved")) }
    }
    Assert-FixtureReset $fresh -Proof
}
Test-Case 'partial-issuance-proof-is-not-legacy' {
    foreach ($field in 'BootSample','PriorIssuanceSha256') {
        $f = New-BootFixture
        $record = Read-PoolLeaseRecord $f.LeaseFile
        $record.PSObject.Properties.Remove($field)
        Write-PoolLeaseRecord $f.LeaseFile $record
        Write-PoolLeaseRecord $f.Receipt $record
        $script:sample = $afterRestart
        Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
        Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Checkpoint }
    }
}
Test-Case 'modified-checkpoint-fails-integrity' {
    $f = New-BootFixture -Legacy
    $script:sample = $checkpointSample
    Invoke-FixtureRecovery $f -Checkpoint
    [IO.File]::AppendAllText($f.Checkpoint,[Environment]::NewLine)
    $script:sample = $afterRestart
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
}
Test-Case 'partial-checkpoint-neither-resets-nor-reissues-seal' {
    $f = New-BootFixture -Legacy
    $script:sample = $checkpointSample
    Invoke-FixtureRecovery $f -Checkpoint
    $seal = "$($f.Checkpoint).seal"
    [IO.File]::Move($seal,(Join-Path $f.Root 'preserved-seal'))
    $script:sample = $afterRestart
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Checkpoint }
    Assert-Case (-not [IO.File]::Exists($seal)) 'Incomplete evidence was silently sealed again.'
}
Test-Case 'existing-checkpoint-must-still-belong-to-this-machine' {
    $f = New-BootFixture -Legacy
    $script:sample = $checkpointSample
    Invoke-FixtureRecovery $f -Checkpoint
    $different = New-FixtureSample $nextBoot 240000
    $different.MachineGuid = [guid]::NewGuid().ToString('D')
    $script:sample = $different
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Checkpoint }
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
}
Test-Case 'occupied-slot-lock-blocks-reset-and-checkpoint' {
    $f = New-BootFixture -Legacy
    $script:sample = $afterRestart
    $lock = Open-PoolLeaseLock (Join-Path $f.Slot 'slot.lock')
    try {
        Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Checkpoint } 'Occupied'
        Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof } 'Occupied'
        Assert-Case (-not [IO.File]::Exists($f.Checkpoint)) 'Busy slot received a recovery checkpoint.'
    } finally { $lock.Dispose() }
}
Test-Case 'live-observer-blocks-proof' {
    $f = New-BootFixture
    $script:sample = $afterRestart
    $ready = Read-PoolLeaseRecord $f.Ready
    $ready.ObserverPid = $PID
    Write-PoolLeaseRecord $f.Ready $ready
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
}
Test-Case 'missing-ownership-and-inaccessible-clock-deny' {
    $f = New-BootFixture
    $script:sample = $afterRestart
    $script:denySample = $true
    try { Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof } }
    finally { $script:denySample = $false }
    [IO.File]::Move($f.Ownership, ($f.Ownership + '.preserved'))
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
}
Test-Case 'normal-exit-receipt-remains-authoritative' {
    $f = New-BootFixture -Legacy
    $ready = Read-PoolLeaseRecord $f.Ready
    $wrong = Read-PoolLeaseRecord $f.Ready
    $wrong.ObserverPid = $ready.ObserverPid - 10
    Write-PoolLeaseRecord $f.Done $wrong
    Assert-RecoveryDenied $f { Invoke-FixtureRecovery $f -Proof }
    Write-PoolLeaseRecord $f.Done $ready
    $script:denySample = $true
    try { Assert-FixtureReset $f }
    finally { $script:denySample = $false }
}
Test-Case 'user-authorized-force-release-without-job-or-exit-receipt' {
    # 此夹具使用不存在的进程号和独立池目录，不接触真实游戏或槽位。
    function Assert-PoolForceReleaseAdministrator {
        if ($script:denyForceRelease) { throw '[ResetFailure] Fixture administrator access denied.' }
    }
    $script:denyForceRelease = $false
    $f = New-BootFixture
    $script:sample = $checkpointSample
    Assert-Case (-not [IO.File]::Exists($f.Done)) 'Fixture unexpectedly has an exit receipt.'
    Initialize-PoolWindowsApi
    $job = [RathPool.WindowsJob]::Find($f.Record.JobName)
    if ($job) { $job.Dispose(); throw 'Synthetic fixture job unexpectedly exists.' }
    $action = { param($rootPath,$reserve) Set-FixtureText $f.Marker 'reset callback reached'; Assert-PoolSlotBaseline $rootPath $f.Baseline }
    $authorization = '我明确授权 Agent 强制释放此测试夹具槽位。'
    $invoke = {
        param($run,[switch]$Authorized)
        if ($Authorized) {
            Invoke-PoolMaintenance -PoolRoot $f.Root -SlotNumber 1 -ForceRelease -ExpectedRunId $run -UserAuthorization $authorization -Action $action | Out-Null
        } else {
            Invoke-PoolMaintenance -PoolRoot $f.Root -SlotNumber 1 -ForceRelease -ExpectedRunId $run -Action $action | Out-Null
        }
    }
    $deny = {
        param($run,[switch]$Authorized)
        $rejected = $false
        try { & $invoke $run -Authorized:$Authorized } catch { $rejected = $true }
        Assert-Case $rejected 'Unsafe force release was accepted.'
        Assert-Case (-not [IO.File]::Exists($f.Marker) -and (Get-PoolSlotRecord $f.Slot).Status -eq 'Quarantined') 'Denied force release changed the slot.'
        Assert-Case (@(Get-ChildItem -LiteralPath (Join-Path $f.Root 'issued') -File -Filter '*.force-release.proof').Count -eq 0) 'Denied force release wrote an audit proof.'
    }
    $script:denyForceRelease = $true
    & $deny $f.Record.RunId
    & $deny ('stale-' + [guid]::NewGuid().ToString('N')) -Authorized
    $receipt = [IO.File]::ReadAllBytes($f.Receipt)
    try {
        $issued = Read-PoolLeaseRecord $f.Receipt
        $issued.WorkerPid = $issued.WorkerPid - 1
        Write-PoolLeaseRecord $f.Receipt $issued
        & $deny $f.Record.RunId -Authorized
    } finally { [IO.File]::WriteAllBytes($f.Receipt,$receipt) }
    & $invoke $f.Record.RunId -Authorized
    Assert-Case ([IO.File]::Exists($f.Marker) -and (Get-PoolSlotRecord $f.Slot).Status -eq 'Ready') 'Force release did not reset the slot.'
    $proofs = @(Get-ChildItem -LiteralPath (Join-Path $f.Root 'issued') -File -Filter '*.force-release.proof')
    Assert-Case ($proofs.Count -eq 1) 'Force release did not preserve a separate audit proof.'
    $proof = Read-PoolLeaseRecord $proofs[0].FullName
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    Assert-Case ($proof.AuthorizationMode -ceq 'UserAuthorizedAgent' -and $proof.UserAuthorization -ceq $authorization -and $proof.OperatorSid -ceq $sid) 'Audit did not retain the exact authorization and operator identity.'
    Assert-Case (-not [IO.File]::Exists($f.Done)) 'Force release fabricated a normal job exit receipt.'
    "fixture=$($f.Root) proof=$($proofs[0].FullName)"
}
if (@($results | Where-Object { -not $_.passed }).Count) { throw "Boot proof acceptance failed: $report" }
Write-Host "Boot proof acceptance passed: $report"
