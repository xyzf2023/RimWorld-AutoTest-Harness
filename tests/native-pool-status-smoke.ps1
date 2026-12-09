#requires -Version 7
[CmdletBinding()]
param([string]$OutputDirectory = '')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
$saved = @{}
foreach ($key in @('RATH_DATA_ROOT','RATH_RECORDS_ROOT')) { $saved[$key] = [Environment]::GetEnvironmentVariable($key) }
$env:RATH_DATA_ROOT = $null
$env:RATH_RECORDS_ROOT = $null
$binding = Get-HarnessStorageConfiguration
if (-not $binding -or [string]::IsNullOrWhiteSpace($binding.DataRoot)) { throw '测试已暂停，请先绑定专用测试数据目录。' }
$null = Get-HarnessRunsRoot
if (-not $OutputDirectory) { $OutputDirectory = Join-Path (Get-HarnessTaskRoot 'native-pool-status-smoke') ([guid]::NewGuid().ToString('N')) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
Assert-HarnessDataOutputPath $OutputDirectory (Get-HarnessRunsRoot)
Assert-HarnessStoragePath $OutputDirectory
if (Test-Path -LiteralPath $OutputDirectory) { throw '夹具目录必须尚不存在。' }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$observations = [Collections.Generic.List[object]]::new()
$started = [DateTimeOffset]::Now
$failure = ''

function Fixture([string]$Path, [string]$Text) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path,$Text,[Text.UTF8Encoding]::new($false))
}
function Check([bool]$Condition,[string]$Message) { if (-not $Condition) { throw $Message } }
function Compare-Node($Expected,$Actual,[string]$Path) {
    if ($null -eq $Expected -or $null -eq $Actual) { Check (($null -eq $Expected) -eq ($null -eq $Actual)) "$scenario $Path 空值不同"; return }
    if ($Expected -is [Collections.IDictionary]) {
        Check ($Actual -is [Collections.IDictionary]) "$scenario $Path 类型不同"
        $expectedKeys = ($Expected.Keys | Sort-Object -CaseSensitive) -join '|'
        $actualKeys = ($Actual.Keys | Sort-Object -CaseSensitive) -join '|'
        Check ($expectedKeys -ceq $actualKeys) "$scenario $Path 字段不同"
        foreach ($key in $Expected.Keys) { Compare-Node $Expected[$key] $Actual[$key] "$Path.$key" }
    } elseif ($Expected -is [array]) {
        Check ($Expected.Count -eq $Actual.Count) "$scenario $Path 数组长度不同"
        for ($i=0; $i -lt $Expected.Count; $i++) { Compare-Node $Expected[$i] $Actual[$i] "$Path[$i]" }
    } else { Check ($Expected.GetType() -eq $Actual.GetType() -and $Expected -ceq $Actual) "$scenario $Path 值不同：PS=$Expected Native=$Actual" }
}
function Compare-Scenario([string]$Name) {
    $scenario = $Name
    $native = $method.Invoke($instance,@()).GetRawText() | ConvertFrom-Json -AsHashtable -Depth 30
    $output = @(& $pwsh -NoProfile -NonInteractive -File (Join-Path $fakeRepo 'launcher/game-pool.ps1') -Action Status)
    Check ($LASTEXITCODE -eq 0) "$Name PowerShell Status 失败"
    $reference = ($output -join "`n") | ConvertFrom-Json -AsHashtable -Depth 30
    $observations.Add(@{scenario=$Name;native=$native;reference=$reference})
    # 空闲磁盘字节会被并发系统写入改变；其余每个字段逐项精确比较。
    if ($reference.Contains('Resources')) {
        Check ([Math]::Abs([decimal]$reference.Resources.FreeDiskBytes - [decimal]$native.Resources.FreeDiskBytes) -lt 16MB) "$Name 磁盘测量偏差超过 16 MiB"
        $native.Resources.FreeDiskBytes = $reference.Resources.FreeDiskBytes
    }
    Compare-Node $reference $native '$'
    Write-Host "[PASS] $Name"
}

try {
    $fakeRepo = Join-Path $OutputDirectory 'repo'
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $repo 'launcher') -Filter '*.ps1' -File) {
        Fixture (Join-Path $fakeRepo "launcher/$($file.Name)") ([IO.File]::ReadAllText($file.FullName))
    }
    $helper = Join-Path $fakeRepo 'bin/nonactivatinglauncher/NonActivatingProcessLauncher.exe'
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($helper))
    [IO.File]::Copy((Join-Path $repo 'bin/nonactivatinglauncher/NonActivatingProcessLauncher.exe'),$helper)
    $dll = Join-Path $repo 'bin/automation/RimWorldAutoTestHarness.Automation.dll'
    $assembly = [Reflection.Assembly]::LoadFrom($dll)
    $type = $assembly.GetType('RimWorldAutoTestHarness.Automation.PoolStatus',$true)
    $constructor = $type.GetConstructor([Reflection.BindingFlags]'Public,NonPublic,Instance',$null,[type[]]@([string]),$null)
    $instance = $constructor.Invoke([object[]]@([string]$fakeRepo))
    $method = $type.GetMethod('Get')
    $pwsh = (Get-Process -Id $PID).Path
    $data = Join-Path $OutputDirectory 'data'
    $records = Join-Path $OutputDirectory 'records'
    $pool = Join-Path $data 'runs/game-pool'
    $env:RATH_DATA_ROOT = $data
    $env:RATH_RECORDS_ROOT = $records
    Compare-Scenario 'uninitialized'
    $slot = Join-Path $pool 'slot-1'
    $leasePath = Join-Path $slot 'lease.json'
    $lease = [ordered]@{Owner='RathGamePool/v1';SlotRoot=$slot;Status='Ready';Reason='';RunId='';JobName='';GamePid=0;WorkerPid=0;WorkerStartTicks='0';DiskReserve=1}
    Fixture $leasePath ($lease | ConvertTo-Json)
    Fixture (Join-Path $slot 'baseline.json') '{"BuildId":"fixture-build","Version":"fixture-version","Fingerprint":"fixture-fingerprint"}'
    Fixture (Join-Path $slot 'slot.lock') ''
    Compare-Scenario 'ready'
    [IO.File]::Move($leasePath,$leasePath + '.saved')
    Compare-Scenario 'missing-lease-record'
    [IO.File]::Move($leasePath + '.saved',$leasePath)
    $manifest = Join-Path $slot 'baseline.json'
    [IO.File]::Move($manifest,$manifest + '.saved')
    Compare-Scenario 'missing-baseline-record'
    [IO.File]::Move($manifest + '.saved',$manifest)
    $lease.Status='Active'; $lease.RunId='active-fixture'; $lease.WorkerPid=$PID
    $lease.WorkerStartTicks=[string](Get-Process -Id $PID).StartTime.ToUniversalTime().Ticks
    $lease.GamePid=$PID; $lease.JobName='Global\RathPool-11111111111111111111111111111111'
    Fixture $leasePath ($lease | ConvertTo-Json)
    Compare-Scenario 'active-live-pid'
    $lease.GamePid=2147483647
    Fixture $leasePath ($lease | ConvertTo-Json)
    Compare-Scenario 'active-absent-pid-keeps-recorded-state'
    foreach ($state in @('Quarantined','Maintenance')) {
        $lease.Status=$state; $lease.Reason='fixture-reason'
        Fixture $leasePath ($lease | ConvertTo-Json)
        Compare-Scenario $state
    }
    Fixture (Join-Path $slot 'sync-pending.json') '{}'
    Fixture (Join-Path $pool 'resource-policy.json') '{"DiskReserve":7,"DiskFloor":9,"StableSeconds":2,"PhysicalReserve":0,"CommitReserve":0}'
    Compare-Scenario 'sync-pending-and-policy'
    $lease.Owner='unknown'
    Fixture $leasePath ($lease | ConvertTo-Json)
    Compare-Scenario 'invalid-owner'
    $lease.Owner='RathGamePool/v1'; $lease.Remove('WorkerPid')
    Fixture $leasePath ($lease | ConvertTo-Json)
    Compare-Scenario 'missing-worker-field'
    $lease.WorkerPid=0
    Fixture $leasePath ($lease | ConvertTo-Json)
    [IO.File]::Delete((Join-Path $slot 'slot.lock'))
    Compare-Scenario 'missing-lock'
    Fixture (Join-Path $slot 'slot.lock') ''
    Fixture (Join-Path $slot 'baseline.json') '{"BuildId":"","Version":"fixture","Fingerprint":"fixture"}'
    Compare-Scenario 'incomplete-baseline'
    $missing = Join-Path $pool 'slot-2'
    Fixture (Join-Path $pool 'issued/missing-fixture.json') (@{Owner='RathGamePool/v1';SlotRoot=$missing;RunId='missing-fixture'} | ConvertTo-Json)
    Compare-Scenario 'missing-issued-slot'
    $local = Join-Path $records 'pool-leases/current.json'
    Fixture $local (@{Owner='RathLocalLease/v1';State='Active';RunId='fixture';SlotNumber=1;GamePid=$PID} | ConvertTo-Json)
    Compare-Scenario 'local-recovery'
    $env:RATH_DATA_ROOT=$null; $env:RATH_RECORDS_ROOT=$null
    Compare-Scenario 'unbound-with-local-recovery'
    $config = Join-Path $fakeRepo 'runs/records/storage.json'
    $store = '33333333333333333333333333333333'
    $configValue = @{schema=1;dataRoot=$data;volumeId=(Get-HarnessVolumeId $data);storeId=$store}
    Fixture $config ($configValue | ConvertTo-Json)
    Compare-Scenario 'missing-marker'
    Fixture (Join-Path $data '.harness-data-id') $store
    Compare-Scenario 'bound-online'
    $configValue.volumeId='11111111-1111-1111-1111-111111111111'
    Fixture $config ($configValue | ConvertTo-Json)
    Compare-Scenario 'volume-mismatch'
    $absent = @('Z','Y','X') | Where-Object { -not [IO.DriveInfo]::new($_ + ':\').IsReady } | Select-Object -First 1
    Check ([bool]$absent) '缺盘夹具需要一个未挂载盘符'
    $configValue.dataRoot=$absent + ':\RimWorld-AutoTest-Harness'
    Fixture $config ($configValue | ConvertTo-Json)
    Compare-Scenario 'missing-drive'
} catch { $failure=$_.Exception.ToString(); throw }
finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key,$saved[$key]) }
    @{startedAt=$started.ToString('o');endedAt=[DateTimeOffset]::Now.ToString('o');passed=($failure -eq '');failure=$failure;observations=$observations;automationSha256=(Get-FileHash $dll).Hash;game='未启动；合成夹具'} | ConvertTo-Json -Depth 30 | Set-Content (Join-Path $OutputDirectory 'summary.json') -Encoding utf8
}
Write-Host "PASS native-pool-status ($($observations.Count) comparisons): $OutputDirectory"
