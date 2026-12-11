[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $repo 'launcher\lib\PoolLease.ps1')

$fixtures = Join-Path (Get-HarnessRunsRoot) 'pool-fixtures'
$output = Join-Path $fixtures ([guid]::NewGuid().ToString('D'))
[void][IO.Directory]::CreateDirectory($output)
$report = Join-Path $output 'pool-recovery-results.json'
$results = [Collections.Generic.List[object]]::new()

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
function Get-PoolResourceSnapshot([string]$PoolRoot) {
    if ((Get-PoolFixtureRoot $PoolRoot) -ne $PoolRoot -and
        $PoolRoot -ne (Join-Path $output 'missing-slot-data\runs\game-pool')) { throw 'Outside the test fixture.' }
    return [pscustomobject]@{FreeDiskBytes=8GB}
}

function New-RecoveryFixture {
    $dir = Join-Path $fixtures ([guid]::NewGuid().ToString('D'))
    $caseRoot = Resolve-PoolLeaseRoot $dir
    $slot = Join-Path $caseRoot 'slot-1'
    $source = Join-Path $caseRoot 'steamapps\common\RimWorld'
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
    }
    return [pscustomobject]@{ Root=$caseRoot; Slot=$slot; Source=$source; Baseline=$baseline }
}

Test-Case 'default-stale-slot-recovery-is-manual' {
    $fx = New-RecoveryFixture
    $cap = Get-PoolCapacityPolicy $fx.Root
    Assert-Case ($cap.StaleSlotRecovery -eq 'Manual') "Expected default Manual, got $($cap.StaleSlotRecovery)"
}

Test-Case 'dead-process-normal-reset-succeeds-without-reboot-proof' {
    $fx = New-RecoveryFixture
    $lease = Enter-PoolLease -PoolRoot $fx.Root -SteamGamePath $fx.Source -RunId 'dead-run-1'
    $lease.Record.Status = 'Quarantined'
    $lease.Record.WorkerPid = 999999
    $lease.Record.WorkerStartTicks = '123456'
    $lease.Record.GamePid = 999998
    $lease.Record.GameStartTicks = '123456'
    Write-PoolLeaseRecord (Join-Path $fx.Slot 'lease.json') $lease.Record
    $lease.Lock.Dispose()

    Invoke-PoolMaintenance -PoolRoot $fx.Root -SlotNumber 1 -Action {
        param($rootPath,$reserve)
        Sync-PoolSlotBaseline -SlotRoot $rootPath -Baseline $fx.Baseline -ReserveBytes 0 -QuarantineUnexpected
        Assert-PoolSlotBaseline $rootPath $fx.Baseline
    }
    Assert-Case ((Get-PoolSlotRecord $fx.Slot).Status -eq 'Ready') 'Dead process slot should reset to Ready directly.'
}

Test-Case 'manual-blocks-stale-slot-and-autorecover-self-heals' {
    $fx = New-RecoveryFixture
    $lease = Enter-PoolLease -PoolRoot $fx.Root -SteamGamePath $fx.Source -RunId 'stale-run-2'
    $lease.Record.WorkerPid = 999999
    $lease.Record.WorkerStartTicks = '123456'
    Write-PoolLeaseRecord (Join-Path $fx.Slot 'lease.json') $lease.Record
    $lease.Lock.Dispose()

    $blocked = $false
    try { $null = Enter-PoolLease -PoolRoot $fx.Root -SteamGamePath $fx.Source -RunId 'blocked-by-manual' }
    catch { $blocked = ($_.Exception.Message -like '*Manual*') }
    Assert-Case $blocked 'Manual policy must block stale slot.'

    $null = Set-PoolCapacityPolicy -PoolRoot $fx.Root -SlotCount 3 -MaxConcurrency 1 -StaleSlotRecovery 'AutoRecover'
    $next = Enter-PoolLease -PoolRoot $fx.Root -SteamGamePath $fx.Source -RunId 'healed-by-auto'
    Assert-Case ((Read-PoolLeaseRecord $next.Receipt).Status -eq 'Active') 'Issued run must have an Active receipt.'
    Complete-PoolLease $next
    Assert-Case ((Get-PoolSlotRecord $fx.Slot).Status -eq 'Ready') 'AutoRecover should heal stale slot and complete next run.'
    $receipt = Read-PoolLeaseRecord $next.Receipt
    Assert-Case ($receipt.Status -eq 'Ready' -and $receipt.RunId -eq $next.RunId) 'Reset evidence must retain the issued run identity.'
}

Test-Case 'autorecover-blocks-when-a-locally-tracked-slot-is-missing' {
    $fx = New-RecoveryFixture
    Set-FixtureText (Join-Path $fx.Root 'steam.exe') '不可执行的 Steam 路径识别夹具'
    Set-FixtureText (Join-Path $fx.Root 'steamapps\libraryfolders.vdf') ('"path" "' + $fx.Root.Replace('\','\\') + '"')
    $previousData = $env:RATH_DATA_ROOT
    $previousRecords = $env:RATH_RECORDS_ROOT
    try {
        $env:RATH_DATA_ROOT = Join-Path $output 'missing-slot-data'
        $env:RATH_RECORDS_ROOT = Join-Path $env:RATH_DATA_ROOT 'records'
        $pool = Join-Path (Get-HarnessRunsRoot) 'game-pool'
        $null = Set-PoolCapacityPolicy -PoolRoot $pool -SlotCount 2 -MaxConcurrency 1 -StaleSlotRecovery 'AutoRecover'
        Invoke-PoolMaintenance -PoolRoot $pool -SlotNumber 2 -Action {
            param($rootPath,$reserve)
            Sync-PoolSlotBaseline -SlotRoot $rootPath -Baseline $fx.Baseline -ReserveBytes 0
            Assert-PoolSlotBaseline $rootPath $fx.Baseline
        }
        $pending = New-PoolSlotRecord (Join-Path $pool 'slot-1')
        $pending.RunId = 'missing-slot-run'
        Set-PoolLocalRecovery $pool $pending Quarantined
        $refusal = ''
        try {
            $unexpected = Enter-PoolLease -PoolRoot $pool -SteamGamePath $fx.Source -RunId 'must-not-be-issued'
            Complete-PoolLease $unexpected
        } catch { $refusal = $_.Exception.Message }
        Assert-Case ($refusal -like '*missing-slot-run*槽位租约或锁缺失*') "AutoRecover must block a missing slot, received '$refusal'."
        Assert-Case ((Get-PoolSlotRecord (Join-Path $pool 'slot-2')).Status -eq 'Ready') 'The other ready slot must stay untouched.'
        Assert-Case (-not [IO.File]::Exists((Join-Path $pool 'issued\must-not-be-issued.json'))) 'Missing slot allowed a new issuance.'
    } finally {
        $env:RATH_DATA_ROOT = $previousData
        $env:RATH_RECORDS_ROOT = $previousRecords
    }
}

$failed = @($results | Where-Object { -not $_.passed })
if ($failed.Count -gt 0) {
    throw "Pool recovery tests failed: $($failed.Count)"
}
Write-Host "All $($results.Count) pool recovery tests passed."
