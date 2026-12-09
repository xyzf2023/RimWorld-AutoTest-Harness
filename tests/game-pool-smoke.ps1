[CmdletBinding()]
param(
    [ValidateSet('Main','Contend','Abandon','LeaveChild','ReturnChild','AbandonTree','Descendant','Prepare','ForceHold')]
    [string]$Mode = 'Main',
    [guid]$FixtureId = [guid]::Empty,
    [ValidateSet('left','right','abnormal','owner','owner-child','return','return-child','crashed','crashed-child','prepare','force','force-child')]
    [string]$Worker = 'abnormal'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = Split-Path -Parent $PSScriptRoot
if ($Mode -eq 'Main') { $FixtureId = [guid]::NewGuid() }
if ($FixtureId -eq [guid]::Empty) { throw 'FixtureId is required for a worker.' }
. (Join-Path $repo 'launcher\lib\PoolBaseline.ps1')
. (Join-Path $repo 'launcher\lib\PoolLease.ps1')
. (Join-Path $repo 'launcher\lib\PoolLaunchInputs.ps1')
$runs = Get-HarnessRunsRoot -ReadOnly:($Mode -ne 'Main')
$pool = Join-Path $runs ('pool-fixtures\' + $FixtureId.ToString('D'))
$source = Join-Path $pool 'steamapps\common\RimWorld'
$evidence = Join-Path $pool 'acceptance'

# 仅在此测试进程模拟资源读数；池状态、跨进程锁、版本清单和复位均使用实际实现。
$script:meter = [ordered]@{ FreeDiskBytes = 24GB }
$script:memoryMode = 'Missing'
$script:memoryReads = 0
$script:meterFailure = $false
function Get-PoolResourceSnapshot([string]$PoolRoot) {
    if ($PoolRoot -ne $pool) { throw 'Resource probe outside the fixture.' }
    if ($script:meterFailure) { throw 'Fixture disk probe unavailable.' }
    $reading = [pscustomobject]@{FreeDiskBytes=$script:meter.FreeDiskBytes}
    if ($script:memoryMode -in 'Low','Zero') {
        $free = if ($script:memoryMode -eq 'Low') { 1L } else { 0L }
        $reading | Add-Member NoteProperty TotalPhysicalBytes 16GB
        $reading | Add-Member NoteProperty FreePhysicalBytes $free
        $reading | Add-Member NoteProperty FreeCommitBytes $free
    } elseif ($script:memoryMode -eq 'Throws') {
        foreach ($field in 'TotalPhysicalBytes','FreePhysicalBytes','FreeCommitBytes') {
            $reading | Add-Member ScriptProperty $field {
                $script:memoryReads++
                throw [UnauthorizedAccessException]::new('Fixture memory query denied.')
            }
        }
    }
    return $reading
}
function Write-FixtureText([string]$Path, [string]$Content) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path,$Content)
}
function Assert-Check([bool]$Test, [string]$Message) {
    if (-not $Test) { throw $Message }
}
function Wait-FixtureFile([string]$Path,[int]$Seconds=45) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (-not [IO.File]::Exists($Path)) {
        $fault = [IO.Path]::ChangeExtension($Path, '.error')
        if ([IO.File]::Exists($fault)) { throw [IO.File]::ReadAllText($fault) }
        if ($timer.Elapsed.TotalSeconds -gt $Seconds) { throw "Fixture timed out waiting for $Path" }
        Start-Sleep -Milliseconds 100
    }
}
function New-FixtureLease([string]$Label,[int]$Timeout=0) {
    Enter-PoolLease -PoolRoot $pool -SteamGamePath $source -RunId ($Label + '-' + [guid]::NewGuid().ToString('N')) -TimeoutSeconds $Timeout
}
function Assert-LeaseFailure([string]$Code, [scriptblock]$Action) {
    $message = ''
    try {
        $unexpected = & $Action
        if ($unexpected -and $unexpected.PSObject.Properties['SlotNumber']) {
            Complete-PoolLease -Lease $unexpected
        }
    } catch { $message = $_.Exception.Message }
    Assert-Check ($message -match ('\[' + [regex]::Escape($Code) + '\]')) "Expected [$Code], received '$message'"
    return $message
}
function Set-FixtureManifest([int]$Flags, [int]$Build) {
    $acf = @"
"AppState"
{
    "appid" "294100"
    "installdir" "RimWorld"
    "StateFlags" "$Flags"
    "buildid" "$Build"
}
"@
    Write-FixtureText (Join-Path $pool 'steamapps\appmanifest_294100.acf') $acf
}
function Update-FixtureSlot([int]$Number, [switch]$QuarantineUnexpected) {
    $baseline = Get-PoolSteamBaseline -SteamGamePath $source
    Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber $Number -Action {
        param($slotRoot)
        Sync-PoolSlotBaseline -SlotRoot $slotRoot -Baseline $baseline -ReserveBytes 0 -QuarantineUnexpected:$QuarantineUnexpected
        Assert-PoolSlotBaseline -SlotRoot $slotRoot -Baseline $baseline
    } | Out-Null
}
function Start-FixtureWorker([string]$Name,[string]$Action) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = (Get-Process -Id $PID).Path
    $info.Arguments = '-NoProfile -NonInteractive -File "' + $PSCommandPath + '" -Mode ' + $Action + ' -FixtureId ' + $FixtureId.ToString('D') + ' -Worker ' + $Name
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    [Diagnostics.Process]::Start($info)
}
if ($Mode -ne 'Main') {
    try {
        Write-FixtureText (Join-Path $evidence "$Worker.ready") "$PID"
        if ($Mode -eq 'Descendant') {
            Wait-FixtureFile (Join-Path $evidence "$Worker.release") 60
            exit 0
        }
        Wait-FixtureFile (Join-Path $evidence "$Worker.go")
        if ($Mode -eq 'Prepare') {
            Invoke-PoolDiskPreparation -PoolRoot $pool -RequiredBytes 18GB -Action {
                Write-FixtureText (Join-Path $evidence 'prepare.copying') '18 GiB simulated input'
                Wait-FixtureFile (Join-Path $evidence 'prepare.release')
                # 用小型收据模拟大输入已落盘；下一次磁盘读数扣除该输入。
                Write-FixtureText (Join-Path $evidence 'prepare.materialized') ([string][long](18GB))
            }
            exit 0
        }
        $lease = New-FixtureLease $Worker 60
        Write-FixtureText (Join-Path $evidence "$Worker.held") "$($lease.SlotNumber)"
        if ($Mode -eq 'Abandon') {
            # 独立夹具进程模拟领取后宿主崩溃，不启动游戏、不触碰外部进程。
            exit 17
        }
        if ($Mode -in 'LeaveChild','ReturnChild','AbandonTree','ForceHold') {
            Start-PoolLeaseProcessTracking -Lease $lease
            $child = Start-FixtureWorker "$Worker-child" 'Descendant'
            try {
                Wait-FixtureFile (Join-Path $evidence "$Worker-child.ready")
                if ($Mode -eq 'AbandonTree') { exit 17 }
                if ($Mode -eq 'ReturnChild') {
                    Write-FixtureText (Join-Path $evidence "$Worker.returning") 'waiting for descendant'
                    Complete-PoolLease -Lease $lease -ResetAction { param($unused) Write-FixtureText (Join-Path $evidence "$Worker.reset") 'called' }
                    exit 0
                }
                if ($Mode -eq 'ForceHold') {
                    try { Wait-FixtureFile (Join-Path $evidence "$Worker.release") 90 }
                    finally { Complete-PoolLease -Lease $lease }
                    exit 0
                }
                $timer = [Diagnostics.Stopwatch]::StartNew()
                $fault = Assert-LeaseFailure 'ResetFailure' {
                    Complete-PoolLease -Lease $lease -ResetAction { param($unused) Write-FixtureText (Join-Path $evidence "$Worker.unsafe-reset") 'called' }
                }
                Write-FixtureText (Join-Path $evidence "$Worker.wait-ms") ([string]$timer.ElapsedMilliseconds)
                Write-FixtureText (Join-Path $evidence "$Worker.refusal") $fault
            } finally { $child.Dispose() }
            exit 0
        }
        try { Wait-FixtureFile (Join-Path $evidence "$Worker.release") 90 }
        finally {
            Complete-PoolLease -Lease $lease -ResetAction {
                Write-FixtureText (Join-Path $evidence "$Worker.resetting") 'saving evidence and verifying'
                Wait-FixtureFile (Join-Path $evidence "$Worker.finish-reset")
            }
        }
        exit 0
    } catch {
        Write-FixtureText (Join-Path $evidence "$Worker.error") ($_ | Out-String)
        exit 2
    }
}

[void][IO.Directory]::CreateDirectory($evidence)
Write-Host "Pool fixture evidence: $evidence"
$results = [Collections.Generic.List[object]]::new()
$report = Join-Path $evidence 'results.json'
function Test-PoolCase([string]$Name,[scriptblock]$Action) {
    try {
        $detail = @(& $Action)
        $result = [ordered]@{ name=$Name; passed=$true; detail=$detail }
    } catch {
        $result = [ordered]@{ name=$Name; passed=$false; error=$_.Exception.Message; location=$_.ScriptStackTrace }
    }
    $results.Add($result)
    Write-FixtureText $report (ConvertTo-Json -Depth 8 -InputObject @($results.ToArray()))
    Write-Host "$Name => $($result.passed)"
}

foreach ($file in 'RimWorld.exe','Assembly-CSharp.dll','RimWorld.dll','Assets.zip','RimWorld.deps.json','RimWorld.runtimeconfig.json','Data\Core\About\About.xml') {
    Write-FixtureText (Join-Path $source $file) "pool acceptance fixture: $file"
}
Write-FixtureText (Join-Path $source 'Version.txt') '1.7.0 rev900'
Set-FixtureManifest 4 123
Test-PoolCase 'two-workers-share-one-lease-through-reset' {
    Update-FixtureSlot 1
    Update-FixtureSlot 2
    $children = @()
    try {
        foreach ($w in 'left','right') { $children += Start-FixtureWorker $w 'Contend' }
        foreach ($w in 'left','right') { Wait-FixtureFile (Join-Path $evidence "$w.ready") }
        foreach ($w in 'left','right') { Write-FixtureText (Join-Path $evidence "$w.go") 'go' }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            $owners = @('left','right' | Where-Object { [IO.File]::Exists((Join-Path $evidence "$_.held")) })
            if ($timer.Elapsed.TotalSeconds -gt 45) { throw 'Neither worker acquired the first lease.' }
            if (-not $owners.Count) { Start-Sleep -Milliseconds 100 }
        } while (-not $owners.Count)
        Assert-Check ($owners.Count -eq 1) 'Concurrent workers acquired two leases.'
        $first = $owners[0]
        $next = if ($first -eq 'left') { 'right' } else { 'left' }
        $number = [int][IO.File]::ReadAllText((Join-Path $evidence "$first.held"))
        $record = Get-PoolSlotRecord (Join-Path $pool "slot-$number")
        Assert-Check ($record.Status -eq 'Active' -and $record.GamePid -eq 0) 'Expected a reserved slot before game creation.'
        Assert-LeaseFailure 'Occupied' { New-FixtureLease 'during-pid-zero' 1 }
        Write-FixtureText (Join-Path $evidence "$first.release") 'start reset'
        Wait-FixtureFile (Join-Path $evidence "$first.resetting")
        Assert-LeaseFailure 'Occupied' { New-FixtureLease 'during-reset' 1 }
        Assert-Check (-not [IO.File]::Exists((Join-Path $evidence "$next.held"))) 'Waiting worker acquired a slot before reset completed.'
        Write-FixtureText (Join-Path $evidence "$first.finish-reset") 'verify and release'
        Wait-FixtureFile (Join-Path $evidence "$next.held")
        $nextNumber = [int][IO.File]::ReadAllText((Join-Path $evidence "$next.held"))
        $active = @(1..2 | ForEach-Object { Get-PoolSlotRecord (Join-Path $pool "slot-$_") } | Where-Object Status -eq 'Active')
        Assert-Check ($active.Count -eq 1 -and $active[0].RunId.StartsWith("$next-")) 'Wrong successor after release.'
        "first=$first slot=$number gamePid=$($record.GamePid) successor=$next slot=$nextNumber concurrentLeases=$($active.Count)"
    } finally {
        foreach ($w in 'left','right') {
            Write-FixtureText (Join-Path $evidence "$w.release") 'release'
            Write-FixtureText (Join-Path $evidence "$w.finish-reset") 'verify and release'
        }
        $workerErrors = @()
        foreach ($child in $children) {
            if (-not $child.WaitForExit(20000) -or $child.ExitCode -ne 0) {
                $workerErrors += "Worker $($child.Id) failed."
            }
            $child.Dispose()
        }
        if ($workerErrors.Count) {
            foreach ($w in 'left','right') {
                $path = Join-Path $evidence "$w.error"
                if ([IO.File]::Exists($path)) { $workerErrors += [IO.File]::ReadAllText($path) }
            }
            throw ($workerErrors -join [Environment]::NewLine)
        }
    }
}
if (-not $results[0].passed) { throw "First stage failed. Details in $report" }

Test-PoolCase 'three-fixed-slots-single-capacity-and-cancel' {
    Update-FixtureSlot 3
    $numbers = @(Get-ChildItem -LiteralPath $pool -Directory -Filter 'slot-*' | Sort-Object Name | ForEach-Object Name)
    Assert-Check (($numbers -join ',') -ceq 'slot-1,slot-2,slot-3') 'Unexpected physical slots.'
    $held = New-FixtureLease 'single-capacity'
    try {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        Assert-LeaseFailure 'Occupied' { New-FixtureLease 'single-capacity-wait' 1 }
        Assert-Check ($watch.ElapsedMilliseconds -ge 900) 'Request did not wait for the single lease.'
        Assert-Check (-not (Test-Path -LiteralPath (Join-Path $pool 'slot-4'))) 'Unexpected fourth slot.'
        $flag = Join-Path $evidence 'cancel.flag'
        Write-FixtureText $flag 'requested'
        Assert-LeaseFailure 'Cancelled' { Enter-PoolLease -PoolRoot $pool -SteamGamePath $source -RunId 'cancel-test' -TimeoutSeconds 10 -CancelFile $flag }
        "slots=$($numbers -join ',') active=$($held.SlotNumber) waitingMs=$($watch.ElapsedMilliseconds)"
    } finally { Complete-PoolLease -Lease $held }
}
Test-PoolCase 'memory-state-never-prevents-preparation-grant-or-launch' {
    try {
        foreach ($mode in 'Low','Zero','Missing','Throws') {
            $script:memoryMode = $mode
            $script:memoryReads = 0
            $ready = Invoke-PoolDiskPreparation -PoolRoot $pool -RequiredBytes 1GB -Action { 'prepared' }
            Assert-Check ($ready -ceq 'prepared') "Input preparation refused $mode memory."
            $lease = New-FixtureLease 'no-memory-policy'
            try {
                Assert-PoolLaunchAllowed -Lease $lease -TimeoutSeconds 0
                $receipt = Read-PoolLeaseRecord $lease.Receipt
                Assert-Check ($lease.Record.DiskReserve -eq 1GB) 'Disk reservation lost.'
                foreach ($name in 'PhysicalReserve','CommitReserve') {
                    Assert-Check (-not $receipt.PSObject.Properties[$name]) "New issuance retained $name."
                }
                Assert-Check ($script:memoryReads -eq 0) 'Admission evaluated an unavailable memory counter.'
                "memory=$mode runId=$($lease.RunId) memoryQueries=$($script:memoryReads)"
            } finally { Complete-PoolLease -Lease $lease }
        }
    } finally { $script:memoryMode='Missing' }
}
Test-PoolCase 'legacy-memory-policy-and-pressure-do-not-gate' {
    $policyPath = Join-Path $pool 'resource-policy.json'
    $pressurePath = Join-Path $pool 'pressure.json'
    Assert-Check (-not [IO.File]::Exists($policyPath)) 'Fixture unexpectedly has a policy override.'
    try {
        Write-FixtureText $policyPath (@{PhysicalReserve='unavailable'; CommitReserve=999GB} | ConvertTo-Json)
        $script:memoryMode = 'Throws'
        foreach ($reason in 'PhysicalMemory','CommitLimit','Measurement') {
            Write-FixtureText $pressurePath (@{Owner='RathPoolPressure/v1'; HealthySince=0; LastHealthy=0; Recovered=$false; LastFailure="[$reason] historical memory measurement"} | ConvertTo-Json)
            $lease = New-FixtureLease 'old-memory-marker'
            try {
                Assert-PoolLaunchAllowed -Lease $lease -TimeoutSeconds 0
                "historicalReason=$reason granted=$($lease.RunId)"
            } finally { Complete-PoolLease -Lease $lease }
        }
    } finally {
        $script:memoryMode = 'Missing'
        if ([IO.File]::Exists($policyPath)) { [IO.File]::Move($policyPath,(Join-Path $evidence 'old-memory-policy.json')) }
    }
}
Test-PoolCase 'legacy-or-incomplete-lease-blocks-entire-pool' {
    $mine = New-FixtureLease 'current-worker'
    $otherNumber = if ($mine.SlotNumber -eq 3) { 2 } else { 3 }
    $otherRoot = Join-Path $pool "slot-$otherNumber"
    $otherPath = Join-Path $otherRoot 'lease.json'
    $saved = Get-PoolSlotRecord $otherRoot
    try {
        # 模拟升级时另一槽已有合法旧租约，保留旧版 4 GiB 预留和创建游戏前的 PID 0。
        $old = Read-PoolLeaseRecord (Join-Path $mine.SlotRoot 'lease.json')
        $old.SlotRoot = $otherRoot
        $old.RunId = 'legacy-worker'
        $old | Add-Member NoteProperty PhysicalReserve 4GB -Force
        $old | Add-Member NoteProperty CommitReserve 6GB -Force
        $legacyLock = Open-PoolLeaseLock (Join-Path $otherRoot 'slot.lock')
        try {
            Write-PoolLeaseRecord $otherPath $old
            Assert-LeaseFailure 'Occupied' { Assert-PoolLaunchAllowed $mine -TimeoutSeconds 0 }
            Assert-Check ((Get-PoolSlotRecord $otherRoot).PhysicalReserve -eq 4GB) 'Recheck rewrote a different lease.'
            # 让新租约正常释放，再验证仅凭旧租约也会挡住下一次申请。
            Complete-PoolLease $mine
            $mine = $null
            Assert-LeaseFailure 'Occupied' { New-FixtureLease 'legacy-active' }
            $old.PSObject.Properties.Remove('WorkerStartTicks')
            Write-PoolLeaseRecord $otherPath $old
            Assert-LeaseFailure 'ResetFailure' { New-FixtureLease 'legacy-incomplete' }
        } finally {
            Write-PoolLeaseRecord $otherPath $saved
            if ($legacyLock) { $legacyLock.Dispose() }
        }
        $probe = New-FixtureLease 'post-legacy'
        try { Assert-PoolLaunchAllowed $probe } finally { Complete-PoolLease $probe }
    } finally { if ($mine) { Complete-PoolLease $mine } }
}
Test-PoolCase 'issued-slot-missing-blocks-another-healthy-slot' {
    $lease = New-FixtureLease 'previously-issued'
    Complete-PoolLease $lease
    Assert-Check ([IO.File]::Exists($lease.Receipt)) 'Expected a real issuance receipt.'
    # 只移动本次新建夹具里的已归还槽，再原样放回；已有签发单一直留在原位。
    $fixtureRoot = [IO.Path]::GetFullPath((Join-Path $runs ('pool-fixtures\' + $FixtureId.ToString('D'))))
    $slotPath = [IO.Path]::GetFullPath($lease.SlotRoot)
    $away = [IO.Path]::GetFullPath((Join-Path $evidence 'temporarily-missing-slot'))
    Assert-Check ([IO.Path]::GetDirectoryName($slotPath) -eq $fixtureRoot -and [IO.Path]::GetFileName($slotPath) -match '^slot-[1-3]$') 'Unsafe source for missing-slot fixture.'
    Assert-Check ([IO.Path]::GetDirectoryName($away) -eq (Join-Path $fixtureRoot 'acceptance') -and -not (Test-Path -LiteralPath $away)) 'Unsafe destination for missing-slot fixture.'
    $receiptHash = (Get-FileHash -LiteralPath $lease.Receipt).Hash
    [IO.Directory]::Move($slotPath,$away)
    try {
        $remaining = @(Get-ChildItem -LiteralPath $fixtureRoot -Directory -Filter 'slot-*')
        Assert-Check ($remaining.Count -eq 2) 'Expected two remaining healthy slots.'
        Assert-LeaseFailure 'ResetFailure' { New-FixtureLease 'missing-slot-must-block' }
        Assert-Check ((Get-FileHash -LiteralPath $lease.Receipt).Hash -ceq $receiptHash) 'Admission modified the issuance receipt.'
        "missingSlot=$($lease.SlotNumber) receipt=$($lease.RunId) remainingSlots=$($remaining.Count)"
    } finally { [IO.Directory]::Move($away,$slotPath) }
    $afterRestore = New-FixtureLease 'slot-restored'
    Complete-PoolLease $afterRestore
}
Test-PoolCase 'prestart-rejects-conflicting-own-identity' {
    $lease = New-FixtureLease 'identity-mismatch'
    $path = Join-Path $lease.SlotRoot 'lease.json'
    $savedRecord = Read-PoolLeaseRecord $path
    $conflicts = [ordered]@{
        WorkerPid = ($savedRecord.WorkerPid + 1)
        WorkerStartTicks = ([string]([long]$savedRecord.WorkerStartTicks - 1))
        JobName = ('Global\RathPool-' + [guid]::NewGuid().ToString('N'))
        BuildId = '987654321'
    }
    try {
        foreach ($key in $conflicts.Keys) {
            $record = Read-PoolLeaseRecord $path
            $record.$key = $conflicts[$key]
            Write-PoolLeaseRecord $path $record
            Assert-LeaseFailure 'ResetFailure' { Assert-PoolLaunchAllowed $lease -TimeoutSeconds 0 }
            Assert-Check ((Read-PoolLeaseRecord $path).$key -ceq $conflicts[$key]) "Prestart silently overwrote conflicting $key."
            "mismatch=$key runId=$($lease.RunId) gamePid=$($lease.Record.GamePid)"
            Write-PoolLeaseRecord $path $savedRecord
        }
        Assert-PoolLaunchAllowed $lease -TimeoutSeconds 0
    } finally {
        Write-PoolLeaseRecord $path $savedRecord
        Complete-PoolLease $lease
    }
}
Test-PoolCase 'disk-preparation-serializes-before-slot-acquisition' {
    $issuedBefore = @(Get-ChildItem -LiteralPath (Join-Path $pool 'issued') -Filter '*.json').Count
    $consumer = Start-FixtureWorker 'prepare' 'Prepare'
    try {
        Write-FixtureText (Join-Path $evidence 'prepare.go') 'go'
        Wait-FixtureFile (Join-Path $evidence 'prepare.copying')
        foreach ($n in 1..3) {
            $record = Get-PoolSlotRecord (Join-Path $pool "slot-$n")
            Assert-Check ($record.Status -eq 'Ready') "Preparing inputs took slot $n."
        }
        Assert-Check (@(Get-ChildItem -LiteralPath (Join-Path $pool 'issued') -Filter '*.json').Count -eq $issuedBefore) 'Preparing inputs consumed a lease.'
        $unexpected = Join-Path $evidence 'second-copy-ran'
        Assert-LeaseFailure 'Occupied' { Invoke-PoolDiskPreparation -PoolRoot $pool -RequiredBytes 4GB -Action { Write-FixtureText $unexpected 'overlap' } }
        Assert-LeaseFailure 'Occupied' { New-FixtureLease 'during-copy' }
    } finally {
        Write-FixtureText (Join-Path $evidence 'prepare.release') 'copy finished'
        try { Assert-Check ($consumer.WaitForExit(15000) -and $consumer.ExitCode -eq 0) 'Input-preparation worker failed.' }
        finally { $consumer.Dispose() }
    }
    $consumed = [long][IO.File]::ReadAllText((Join-Path $evidence 'prepare.materialized'))
    try {
        $script:meter.FreeDiskBytes -= $consumed
        Assert-LeaseFailure 'DiskSpace' { Invoke-PoolDiskPreparation -PoolRoot $pool -RequiredBytes 4GB -Action { Write-FixtureText $unexpected 'over-budget' } }
        $lease = New-FixtureLease 'preparation-accounting'
        try {
            # 剩余 6 GiB，3 GiB 底线、1 GiB 运行预留后仅可准备 2 GiB。
            Assert-LeaseFailure 'DiskSpace' { Invoke-PoolDiskPreparation -PoolRoot $pool -RequiredBytes 3GB -Action { Write-FixtureText $unexpected 'spent reserve' } }
            $allowed = Invoke-PoolDiskPreparation -PoolRoot $pool -RequiredBytes 2GB -Action { 'within-budget' }
            Assert-Check ($allowed -ceq 'within-budget') 'Correctly budgeted preparation could not proceed.'
        } finally { Complete-PoolLease $lease }
        Assert-Check (-not [IO.File]::Exists($unexpected)) 'Refused copy callback ran.'
        "preparedBytes=$consumed otherLeasesDuringCopy=0 freeAfterCopy=$($script:meter.FreeDiskBytes)"
    } finally { $script:meter.FreeDiskBytes = 24GB }
}
Test-PoolCase 'last-moment-disk-and-steam-check' {
    foreach ($reason in 'DiskSpace','Updating') {
        $lease = New-FixtureLease 'pre-start-check' 20
        try {
            $script:memoryMode = 'Zero'
            Assert-PoolLaunchAllowed -Lease $lease
            if ($reason -eq 'DiskSpace') { $script:meter.FreeDiskBytes = 4GB - 1 }
            else { Set-FixtureManifest 6 123 }
            Assert-LeaseFailure $reason { Assert-PoolLaunchAllowed -Lease $lease }
            Assert-Check ($lease.Record.GamePid -eq 0) 'A game PID was registered on a refused launch.'
        } finally {
            try { Complete-PoolLease $lease }
            finally {
                $script:memoryMode = 'Missing'
                $script:meter.FreeDiskBytes = 24GB
                Set-FixtureManifest 4 123
            }
        }
        $record = Get-PoolSlotRecord $lease.SlotRoot
        Assert-Check ($record.Status -eq 'Ready' -and $record.GamePid -eq 0) "Failed prestart check did not safely return the slot: $reason"
        "reason=$reason slot=$($lease.SlotNumber) status=$($record.Status)"
    }
}
Test-PoolCase 'disk-budget-and-unreadable-disk' {
    try {
        $script:meter.FreeDiskBytes = 4GB - 1
        Assert-LeaseFailure 'DiskSpace' { New-FixtureLease 'disk-shortfall' }
        Assert-LeaseFailure 'DiskSpace' { Invoke-PoolDiskPreparation -PoolRoot $pool -RequiredBytes 1GB -Action { throw 'Copy must not run.' } }
        $script:meter.FreeDiskBytes = 4GB
        $script:memoryMode = 'Throws'
        Assert-LeaseFailure 'RecoveryDelay' { New-FixtureLease 'disk-just-recovered' }
        $gap = [Diagnostics.Stopwatch]::StartNew()
        Start-Sleep -Seconds 6
        Assert-LeaseFailure 'RecoveryDelay' { New-FixtureLease 'disk-observation-gap' }
        $granted = New-FixtureLease 'disk-floor-exact' 20
        try { Assert-PoolLaunchAllowed -Lease $granted } finally { Complete-PoolLease $granted }
        "diskBytes=$($script:meter.FreeDiskBytes) recoveryElapsedMs=$($gap.ElapsedMilliseconds)"
        $script:meterFailure = $true
        Assert-LeaseFailure 'Measurement' { New-FixtureLease 'disk-unreadable' }
        Assert-LeaseFailure 'Measurement' { Invoke-PoolDiskPreparation -PoolRoot $pool -RequiredBytes 1 -Action { throw 'Copy must not run.' } }
    } finally {
        $script:memoryMode = 'Missing'
        $script:meter.FreeDiskBytes = 24GB
        $script:meterFailure = $false
    }
}
Test-PoolCase 'steam-update-and-drift' {
    $held = New-FixtureLease 'old-build' 20
    $exe = Join-Path $held.GameRoot 'RimWorld.exe'
    $before = (Get-FileHash -LiteralPath $exe).Hash
    try {
        Set-FixtureManifest 6 123
        Assert-LeaseFailure 'Updating' { Assert-PoolLaunchAllowed $held }
        Set-FixtureManifest 4 124
        Write-FixtureText (Join-Path $source 'RimWorld.exe') 'build-124'
        Assert-LeaseFailure 'Updating' { Assert-PoolLaunchAllowed $held }
        Assert-Check ((Get-FileHash -LiteralPath $exe).Hash -ceq $before) 'Leased slot changed during Steam upgrade.'
    } finally { Complete-PoolLease -Lease $held }
    Set-FixtureManifest 6 124
    Assert-LeaseFailure 'Updating' { New-FixtureLease 'during-update' }
    Set-FixtureManifest 4 124
    Assert-LeaseFailure 'Updating' { New-FixtureLease 'new-build-unsynced' }
    foreach ($n in 1..3) { Update-FixtureSlot $n }
    $lease = New-FixtureLease 'new-build-ready' 20
    try {
        $expected = (Get-FileHash -LiteralPath (Join-Path $source 'RimWorld.exe')).Hash
        Assert-Check ((Get-FileHash -LiteralPath (Join-Path $lease.GameRoot 'RimWorld.exe')).Hash -ceq $expected) 'Wrong executable after sync.'
        "oldSha256=$before newSha256=$expected"
    } finally { Complete-PoolLease -Lease $lease }
}
Test-PoolCase 'run-config-and-saves' {
    $template = Join-Path $evidence 'template'
    Write-FixtureText (Join-Path $template 'Config\ModsConfig.xml') '<ModsConfigData/>'
    Write-FixtureText (Join-Path $template 'Config\Prefs.xml') '<Prefs/>'
    Write-FixtureText (Join-Path $template 'Saves\old.rws') 'old-save'
    $dirs = foreach ($n in 1..2) {
        $run = Join-Path $evidence "run-$n"
        [void][IO.Directory]::CreateDirectory($run)
        $profilePath = Initialize-PoolRunProfile -ProfileRoot $template -RunDirectory $run
        if ($n -eq 1) {
            Write-FixtureText (Join-Path $profilePath 'Config\Prefs.xml') 'first-preferences'
            Write-FixtureText (Join-Path $profilePath 'Saves\first.rws') 'first-save'
        }
        $profilePath
    }
    Assert-Check ($dirs[0] -cne $dirs[1]) 'Two runs share a profile directory.'
    Assert-Check ([IO.File]::ReadAllText((Join-Path $dirs[1] 'Config\Prefs.xml')) -ceq '<Prefs/>') 'Second run inherited first run preferences.'
    foreach ($name in 'first.rws','old.rws') { Assert-Check (-not (Test-Path -LiteralPath (Join-Path $dirs[1] "Saves\$name"))) "Shared save: $name" }
    Assert-Check ([IO.File]::Exists((Join-Path $dirs[0] 'Saves\first.rws'))) 'Earlier save evidence lost.'
    $dirs
}
Test-PoolCase 'crashed-owner-never-automatically-released' {
    $children = Start-FixtureWorker 'abnormal' 'Abandon'
    try {
        Wait-FixtureFile (Join-Path $evidence 'abnormal.ready')
        Write-FixtureText (Join-Path $evidence 'abnormal.go') 'go'
        Assert-Check ($children.WaitForExit(30000) -and $children.ExitCode -eq 17) 'Fixture owner did not exit abnormally.'
        $abandoned = [int][IO.File]::ReadAllText((Join-Path $evidence 'abnormal.held'))
        Assert-LeaseFailure 'ResetFailure' { New-FixtureLease 'lost-owner' }
        $quarantine = Get-PoolSlotRecord (Join-Path $pool "slot-$abandoned")
        Assert-Check ($quarantine.Status -eq 'Quarantined') 'Unowned active lease was not quarantined.'
        Assert-LeaseFailure 'ResetFailure' { New-FixtureLease 'still-quarantined' }
        Update-FixtureSlot $abandoned
        Update-FixtureSlot $abandoned
        "abandonedSlot=$abandoned exitCode=17"
    } finally { $children.Dispose() }
}
Test-PoolCase 'return-waits-for-short-lived-descendant' {
    $ownerProcess = Start-FixtureWorker 'return' 'ReturnChild'
    $descendantProcess = $null
    try {
        Write-FixtureText (Join-Path $evidence 'return.go') 'go'
        Wait-FixtureFile (Join-Path $evidence 'return.returning')
        $number = [int][IO.File]::ReadAllText((Join-Path $evidence 'return.held'))
        $slot = Join-Path $pool "slot-$number"
        $descendantProcess = Get-Process -Id ([int][IO.File]::ReadAllText((Join-Path $evidence 'return-child.ready'))) -ErrorAction Stop
        Assert-Check (-not $ownerProcess.HasExited -and -not $descendantProcess.HasExited) 'Fixture processes exited before the waiting check.'
        Assert-Check ((Get-PoolSlotRecord $slot).Status -eq 'Active') 'Slot stopped being active while the descendant was alive.'
        Assert-LeaseFailure 'Occupied' { New-FixtureLease 'during-descendant-exit' }
        Assert-Check (-not [IO.File]::Exists((Join-Path $evidence 'return.reset'))) 'Reset ran while the descendant was alive.'
        Write-FixtureText (Join-Path $evidence 'return-child.release') 'natural exit'
        Assert-Check ($descendantProcess.WaitForExit(15000)) 'Descendant did not exit.'
        Assert-Check ($ownerProcess.WaitForExit(15000) -and $ownerProcess.ExitCode -eq 0) 'Lease owner did not complete after descendant exit.'
        Assert-Check ([IO.File]::Exists((Join-Path $evidence 'return.reset'))) 'Reset did not run after descendant exit.'
        Assert-Check ((Get-PoolSlotRecord $slot).Status -eq 'Ready') 'Slot was not returned after descendant exit.'
        "owner=$($ownerProcess.Id) descendant=$($descendantProcess.Id) slot=$number status=Ready"
    } finally {
        Write-FixtureText (Join-Path $evidence 'return-child.release') 'natural exit'
        if ($descendantProcess) { [void]$descendantProcess.WaitForExit(15000); $descendantProcess.Dispose() }
        [void]$ownerProcess.WaitForExit(15000)
        $ownerProcess.Dispose()
    }
}
function Test-ResidualProcess([string]$OwnerName,[string]$OwnerMode,[int]$ExpectedExit) {
    $ownerProcess = Start-FixtureWorker $OwnerName $OwnerMode
    $descendantProcess = $null
    try {
        Write-FixtureText (Join-Path $evidence "$OwnerName.go") 'go'
        Wait-FixtureFile (Join-Path $evidence "$OwnerName-child.ready")
        if ($OwnerMode -eq 'LeaveChild') { Wait-FixtureFile (Join-Path $evidence "$OwnerName.refusal") }
        Assert-Check ($ownerProcess.WaitForExit(15000) -and $ownerProcess.ExitCode -eq $ExpectedExit) 'Owner did not finish isolation check.'
        $number = [int][IO.File]::ReadAllText((Join-Path $evidence "$OwnerName.held"))
        if ($OwnerMode -eq 'LeaveChild') {
            $record = Get-PoolSlotRecord (Join-Path $pool "slot-$number")
            $fault = [IO.File]::ReadAllText((Join-Path $evidence "$OwnerName.refusal"))
            $waitMs = [long][IO.File]::ReadAllText((Join-Path $evidence "$OwnerName.wait-ms"))
            Assert-Check ($waitMs -ge 4900) "Descendant wait ended too early: ${waitMs}ms."
            Assert-Check ($record.Status -eq 'Quarantined') 'Live descendant timeout did not quarantine the slot.'
            Assert-Check ($record.WorkerPid -eq $ownerProcess.Id -and $record.JobName) 'Quarantined lease lost the worker or job identity.'
            foreach ($value in @('Timed out', "workerPid=$($ownerProcess.Id)", "job=$($record.JobName)")) {
                Assert-Check ($record.Reason.Contains($value) -and $fault.Contains($value)) "Timeout did not record '$value'."
            }
            Assert-Check ($record.Reason -match 'activeProcesses=[1-9][0-9]*' -and $fault -match 'activeProcesses=[1-9][0-9]*') 'Timeout did not record a positive active process count.'
        }
        $descendantProcess = Get-Process -Id ([int][IO.File]::ReadAllText((Join-Path $evidence "$OwnerName-child.ready"))) -ErrorAction Stop
        Assert-LeaseFailure 'ResetFailure' {
            Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber $number -Action {param($unused) Write-FixtureText (Join-Path $evidence "$OwnerName.unsafe-reset") 'called' }
        }
        Assert-Check (-not [IO.File]::Exists((Join-Path $evidence "$OwnerName.unsafe-reset"))) 'Reset executed while descendant remained alive.'
        Assert-Check (-not $descendantProcess.HasExited) 'Descendant was terminated.'
        "owner=$($ownerProcess.Id) descendant=$($descendantProcess.Id) heldSlot=$number"
    } finally {
        Write-FixtureText (Join-Path $evidence "$OwnerName-child.release") 'natural exit'
        if ($descendantProcess) {
            Assert-Check ($descendantProcess.WaitForExit(15000)) 'Descendant did not exit.'
            $descendantProcess.Dispose()
        }
        $ownerProcess.Dispose()
    }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try { Update-FixtureSlot $number; break }
        catch {
            if ($timer.Elapsed.TotalSeconds -ge 10 -or $_.Exception.Message -notmatch '\[ResetFailure\]') { throw }
            Start-Sleep -Milliseconds 200
        }
    }
}
Test-PoolCase 'live-descendant-prevents-release-and-repair' { Test-ResidualProcess 'owner' 'LeaveChild' 0 }
Test-PoolCase 'crash-with-live-descendant-prevents-repair' { Test-ResidualProcess 'crashed' 'AbandonTree' 17 }
Test-PoolCase 'force-release-terminates-only-fixture-job-and-descendants' {
    # 管理员检查在离线测试中替换；租约、签发单、Job 和复位仍走真实代码。
    function Assert-PoolForceReleaseAdministrator {
        if ($script:denyForceRelease) { throw '[ResetFailure] Fixture administrator access denied.' }
    }
    $script:denyForceRelease = $false
    $ownerProcess = Start-FixtureWorker 'force' 'ForceHold'
    $descendantProcess = $null
    $released = $false
    try {
        Write-FixtureText (Join-Path $evidence 'force.go') 'go'
        Wait-FixtureFile (Join-Path $evidence 'force-child.ready')
        $number = [int][IO.File]::ReadAllText((Join-Path $evidence 'force.held'))
        $slot = Join-Path $pool "slot-$number"
        $record = Get-PoolSlotRecord $slot
        $receiptPath = Join-Path $pool "issued\$($record.RunId).json"
        $receiptBytes = [IO.File]::ReadAllBytes($receiptPath)
        $descendantProcess = Get-Process -Id ([int][IO.File]::ReadAllText((Join-Path $evidence 'force-child.ready'))) -ErrorAction Stop
        Assert-Check ($ownerProcess.Id -ne $PID -and $descendantProcess.Id -ne $PID -and $ownerProcess.Id -ne $descendantProcess.Id) 'Unsafe fixture process identity.'
        $marker = Join-Path $evidence 'force.reset'
        $reset = { param($slotRoot,$reserve) Write-FixtureText $marker 'reset'; Assert-PoolSlotBaseline $slotRoot (Get-PoolSteamBaseline $source) }
        $attempt = {
            param($runId)
            $rejected = $false
            try { Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber $number -ForceRelease -ExpectedRunId $runId -Action $reset | Out-Null }
            catch { $rejected = $true }
            Assert-Check $rejected 'Unsafe force release was accepted.'
            Assert-Check (-not $ownerProcess.HasExited -and -not $descendantProcess.HasExited) 'Denied force release terminated a fixture process.'
            Assert-Check (-not [IO.File]::Exists($marker)) 'Denied force release ran the reset callback.'
            Assert-Check ((Get-PoolSlotRecord $slot).Status -ne 'Ready') 'Denied force release returned the slot.'
        }
        $script:denyForceRelease = $true
        & $attempt $record.RunId
        $script:denyForceRelease = $false
        & $attempt ('stale-' + [guid]::NewGuid().ToString('N'))
        try {
            $issued = Read-PoolLeaseRecord $receiptPath
            $issued.JobName = 'Global\RathPool-' + [guid]::NewGuid().ToString('N')
            Write-PoolLeaseRecord $receiptPath $issued
            & $attempt $record.RunId
        } finally { [IO.File]::WriteAllBytes($receiptPath,$receiptBytes) }
        Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber $number -ForceRelease -ExpectedRunId $record.RunId -Action $reset | Out-Null
        $released = $true
        Assert-Check ($ownerProcess.WaitForExit(15000) -and $descendantProcess.WaitForExit(15000)) 'Force release did not terminate the fixture process tree.'
        Assert-Check ([IO.File]::Exists($marker) -and (Get-PoolSlotRecord $slot).Status -eq 'Ready') 'Force release did not complete reset.'
        $proofs = @(Get-ChildItem -LiteralPath (Join-Path $pool 'issued') -File -Filter '*.force-release.proof')
        Assert-Check ($proofs.Count -eq 1) 'Force release did not retain a separate audit proof.'
        $proof = Read-PoolLeaseRecord $proofs[0].FullName
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        Assert-Check ($proof.AuthorizationMode -ceq 'Administrator' -and $proof.OperatorSid -ceq $sid) 'Audit did not retain administrator mode and operator identity.'
        "runId=$($record.RunId) owner=$($ownerProcess.Id) descendant=$($descendantProcess.Id) proof=$($proofs[0].FullName)"
    } finally {
        $script:denyForceRelease = $false
        if (-not $released) {
            Write-FixtureText (Join-Path $evidence 'force-child.release') 'natural exit'
            if ($descendantProcess) { [void]$descendantProcess.WaitForExit(15000) }
            Write-FixtureText (Join-Path $evidence 'force.release') 'natural exit'
            [void]$ownerProcess.WaitForExit(15000)
        }
        if ($descendantProcess) { $descendantProcess.Dispose() }
        $ownerProcess.Dispose()
    }
}
Test-PoolCase 'failed-reset-retains-slot-and-evidence' {
    $bad = New-FixtureLease 'reset-fault'
    $evidencePath = Join-Path $evidence 'pre-reset-evidence.txt'
    Write-FixtureText $evidencePath 'evidence from previous run'
    $foreign = Join-Path $bad.GameRoot 'unknown.dat'
    Write-FixtureText $foreign 'diagnostic generated by fixture'
    $foreignHash = (Get-FileHash -LiteralPath $foreign).Hash
    Assert-LeaseFailure 'ResetFailure' { Complete-PoolLease -Lease $bad }
    Assert-LeaseFailure 'ResetFailure' { New-FixtureLease 'quarantined' }
    Assert-LeaseFailure 'ResetFailure' { Update-FixtureSlot $bad.SlotNumber }
    Assert-Check ((Get-FileHash -LiteralPath $foreign).Hash -eq $foreignHash) 'Ordinary sync overwrote unknown data.'
    Update-FixtureSlot $bad.SlotNumber -QuarantineUnexpected
    $archives = @(Get-ChildItem -LiteralPath (Join-Path $bad.SlotRoot 'sync-recovery') -Recurse -File -Filter '*.retired' |
        Where-Object { (Get-FileHash -LiteralPath $_.FullName).Hash -eq $foreignHash })
    Assert-Check ($archives.Count -eq 1) 'Manual reset did not preserve the unknown file exactly once.'
    Update-FixtureSlot $bad.SlotNumber
    Assert-Check ([IO.File]::ReadAllText($evidencePath) -ceq 'evidence from previous run') 'Maintenance lost prior run evidence.'
    "quarantinedSlot=$($bad.SlotNumber) recoveredPath=$($archives[0].FullName)"
}
if (@($results | Where-Object { -not $_.passed }).Count) { throw "Pool acceptance failed, see $report" }
Write-Host "Pool offline acceptance passed: $report"
