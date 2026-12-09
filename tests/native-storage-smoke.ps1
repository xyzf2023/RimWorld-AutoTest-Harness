#requires -Version 7
[CmdletBinding()]
param([string]$OutputDirectory = '', [string]$AutomationDll = '')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
$savedEnvironment = @{}
foreach ($name in @('RATH_DATA_ROOT','RATH_RECORDS_ROOT','RIMWORLD_DIR','RIMWORLD_HARMONY_DLL')) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
}
$nativePreferenceVariable = Get-Variable -Name PSNativeCommandUseErrorActionPreference -ErrorAction SilentlyContinue
$hadNativePreference = $null -ne $nativePreferenceVariable
$savedNativePreference = if ($hadNativePreference) { $nativePreferenceVariable.Value } else { $null }
$PSNativeCommandUseErrorActionPreference = $false
$created = $false
$watcherSubscriptions = @()
$watchers = @()
$differences = [Collections.Generic.List[object]]::new()
$observations = [Collections.Generic.List[object]]::new()
$timings = [ordered]@{}
$processMonitoring = '未完成'
$probeMonitoring = '未完成'
$failure = ''
$startedAt = [DateTimeOffset]::Now

function Fixture([string]$Path,[string]$Content) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path,$Content,[Text.UTF8Encoding]::new($false))
}
function Check([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
}
function Drain-Events([string]$Source) {
    foreach ($event in @(Get-Event -SourceIdentifier $Source -ErrorAction SilentlyContinue)) { Remove-Event -EventIdentifier $event.EventIdentifier }
}
function Native([bool]$Writable) {
    $result = $getMethod.Invoke($storage,[object[]]@($Writable,$null))
    return ($result.GetRawText() | ConvertFrom-Json -AsHashtable -Depth 30)
}
function Bridge([string]$Action) {
    $lines = @(& $pwsh -NoProfile -NonInteractive -File $bridge -Action $Action)
    $exitCode = $LASTEXITCODE
    $json = ($lines -join "`n") | ConvertFrom-Json -AsHashtable -Depth 30
    return @{ result=$json; exitCode=$exitCode }
}
function Compare-Node($Expected,$Actual,[string]$Path,[string]$Scenario) {
    if ($null -eq $Expected -or $null -eq $Actual) {
        if (($null -eq $Expected) -ne ($null -eq $Actual)) { $differences.Add(@{scenario=$Scenario;path=$Path;bridge=$Expected;native=$Actual}) }
        return
    }
    if ($Expected -is [Collections.IDictionary] -and $Actual -is [Collections.IDictionary]) {
        $keys = @(@($Expected.Keys) + @($Actual.Keys) | Sort-Object -Unique -CaseSensitive)
        foreach ($key in $keys) {
            if (-not $Expected.Contains($key) -or -not $Actual.Contains($key)) {
                $differences.Add(@{scenario=$Scenario;path="$Path.$key";bridgePresent=$Expected.Contains($key);nativePresent=$Actual.Contains($key)})
            } else { Compare-Node $Expected[$key] $Actual[$key] "$Path.$key" $Scenario }
        }
        return
    }
    if ($Expected -is [array] -and $Actual -is [array]) {
        if ($Expected.Count -ne $Actual.Count) { $differences.Add(@{scenario=$Scenario;path=$Path;bridgeCount=$Expected.Count;nativeCount=$Actual.Count}); return }
        for ($i=0; $i -lt $Expected.Count; $i++) { Compare-Node $Expected[$i] $Actual[$i] "$Path[$i]" $Scenario }
        return
    }
    if ($Expected.GetType() -ne $Actual.GetType() -or $Expected -cne $Actual) {
        $differences.Add(@{scenario=$Scenario;path=$Path;bridge=$Expected;native=$Actual})
    }
}
function Compare-Scenario([string]$Name,[bool]$ExpectedOnline,[string]$ExpectedReason = '') {
    foreach ($action in @('Status','ValidateWrite')) {
        $native = Native ($action -eq 'ValidateWrite')
        $reference = Bridge $action
        Compare-Node $reference.result $native '$' "$Name/$action"
        $expectedExit = if ($action -eq 'ValidateWrite' -and -not $ExpectedOnline) { 1 } else { 0 }
        if ($reference.exitCode -ne $expectedExit -or [bool]$native.online -ne $ExpectedOnline -or
            ($ExpectedReason -and -not $native.reason.Contains($ExpectedReason,[StringComparison]::Ordinal))) {
            $differences.Add(@{scenario="$Name/$action";path='acceptance';expectedOnline=$ExpectedOnline;expectedReason=$ExpectedReason;bridgeExit=$reference.exitCode;nativeOnline=$native.online;nativeReason=$native.reason})
        }
        $observations.Add(@{scenario=$Name;action=$action;bridge=$reference.result;bridgeExit=$reference.exitCode;native=$native})
    }
}

try {
    # 必须先通过真实绑定的卷身份、可用空间及写入校验，之后才创建测试夹具。
    $env:RATH_DATA_ROOT = $null
    $env:RATH_RECORDS_ROOT = $null
    $binding = Get-HarnessStorageConfiguration
    Check (-not $binding.PSObject.Properties['Mode']) '测试须使用已绑定移动盘，不能使用环境变量目录模式。'
    Check (-not [string]::IsNullOrWhiteSpace($binding.DataRoot)) '测试已暂停，请确认已绑定专用测试数据目录。'
    $null = Get-HarnessRunsRoot
    $taskRoot = Get-HarnessTaskRoot 'native-storage-smoke'
    if (-not $OutputDirectory) { $OutputDirectory = Join-Path $taskRoot ([guid]::NewGuid().ToString('N')) }
    $OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
    Check ($OutputDirectory.StartsWith($taskRoot.TrimEnd('\') + '\',[StringComparison]::OrdinalIgnoreCase)) '输出目录必须位于指定测试盘的 native-storage-smoke 任务目录内。'
    Assert-HarnessDataOutputPath $OutputDirectory (Get-HarnessRunsRoot)
    Assert-HarnessStoragePath $OutputDirectory
    Check (-not [IO.Directory]::Exists($OutputDirectory) -and -not [IO.File]::Exists($OutputDirectory)) '输出目录必须尚不存在。'
    $dll = if ($AutomationDll) { [IO.Path]::GetFullPath($AutomationDll) } else { Join-Path $repo 'bin/automation/RimWorldAutoTestHarness.Automation.dll' }
    Check ([IO.File]::Exists($dll)) "找不到 Automation 程序集：$dll"
    [void][IO.Directory]::CreateDirectory($OutputDirectory)
    $created = $true
    $fakeRepo = Join-Path $OutputDirectory 'fixture-repo'
    $launcher = Join-Path $fakeRepo 'launcher'
    [void][IO.Directory]::CreateDirectory($launcher)
    foreach ($file in @('PanelBridge.ps1','HarnessStorage.ps1','LauncherProfile.ps1')) {
        [IO.File]::Copy((Join-Path $repo "launcher/$file"),(Join-Path $launcher $file))
    }
    $nativeHelper = Join-Path $fakeRepo 'bin/nonactivatinglauncher/NonActivatingProcessLauncher.exe'
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($nativeHelper))
    [IO.File]::Copy((Join-Path $repo 'bin/nonactivatinglauncher/NonActivatingProcessLauncher.exe'),$nativeHelper)
    $bridge = Join-Path $launcher 'PanelBridge.ps1'
    $pwsh = (Get-Process -Id $PID).Path
    $assembly = [Reflection.Assembly]::LoadFrom($dll)
    $type = $assembly.GetType('RimWorldAutoTestHarness.Automation.StorageStatus',$true)
    $constructor = $type.GetConstructor([Reflection.BindingFlags]'Public,NonPublic,Instance',$null,[type[]]@([string]),$null)
    $storage = $constructor.Invoke([object[]]@([string]$fakeRepo))
    $getMethod = $type.GetMethod('Get',[Reflection.BindingFlags]'Public,NonPublic,Instance')
    $data = Join-Path $OutputDirectory 'fixture-data'
    $records = Join-Path $OutputDirectory 'fixture-records'
    $runs = Join-Path $data 'runs'
    $game = Join-Path $OutputDirectory 'steam/steamapps/common/RimWorld'
    $configFile = Join-Path $fakeRepo 'runs/records/storage.json'
    $marker = Join-Path $data '.harness-data-id'
    $policy = Join-Path $runs 'game-pool/resource-policy.json'
    $storeId = '22222222222222222222222222222222'
    Fixture (Join-Path $game 'Version.txt') '1.7.0 native-storage-fixture'
    [void][IO.Directory]::CreateDirectory($runs)
    [void][IO.Directory]::CreateDirectory($records)
    $env:RIMWORLD_DIR = $game
    $env:RIMWORLD_HARMONY_DLL = $null
    $env:RATH_DATA_ROOT = $data
    $env:RATH_RECORDS_ROOT = $records
    Fixture $policy '{"DiskFloor":1,"DiskReserve":1}'
    Push-Location $fakeRepo
    try {
        Compare-Scenario 'local-directory' $true
        $environment = Native $false
        Check ($environment.rimWorldPath -eq $game -and $environment.rimWorldVersion -eq '1.7.0 native-storage-fixture' -and -not $environment.harmonyAvailable -and $environment.harmonyPath -eq (Join-Path $game 'Mods/Harmony/1.7/Assemblies/0Harmony.dll')) '未正确返回游戏版本与缺失时的 Harmony 首选路径。'
        $env:RATH_DATA_ROOT = $null
        $env:RATH_RECORDS_ROOT = $null
        Compare-Scenario 'unconfigured' $false '尚未绑定测试盘'
        $volumeId = Get-HarnessVolumeId $data
        $config = @{schema=1;dataRoot=$data;volumeId=$volumeId;storeId=$storeId}
        Fixture $configFile ($config | ConvertTo-Json -Compress)
        Fixture $marker $storeId
        Compare-Scenario 'bound-volume' $true
        Fixture $marker 'wrong'
        Compare-Scenario 'marker-mismatch' $false '身份不符'
        Fixture $marker $storeId
        $config.volumeId = '11111111-1111-1111-1111-111111111111'
        if ($config.volumeId -eq $volumeId) { $config.volumeId = '22222222-2222-2222-2222-222222222222' }
        Fixture $configFile ($config | ConvertTo-Json -Compress)
        Compare-Scenario 'volume-mismatch' $false '所在卷与已绑定移动盘不符'
        $config.volumeId = $volumeId
        Fixture $configFile ($config | ConvertTo-Json -Compress)
        Fixture $policy '{"DiskFloor":9223372036854775806,"DiskReserve":1}'
        # 空间预留只影响 ValidateWrite，故分别断言两种操作。
        $status = Native $false; $statusBridge = Bridge 'Status'
        Compare-Node $statusBridge.result $status '$' 'space-insufficient/Status'
        if (-not $status.online -or $statusBridge.exitCode -ne 0) { $differences.Add(@{scenario='space-insufficient/Status';path='acceptance';native=$status;bridgeExit=$statusBridge.exitCode}) }
        $write = Native $true; $writeBridge = Bridge 'ValidateWrite'
        Compare-Node $writeBridge.result $write '$' 'space-insufficient/ValidateWrite'
        if ($write.online -or $write.reason -notlike '*可用空间或预留配置不足*' -or $writeBridge.exitCode -ne 1) { $differences.Add(@{scenario='space-insufficient/ValidateWrite';path='acceptance';native=$write;bridgeExit=$writeBridge.exitCode}) }
        $observations.Add(@{scenario='space-insufficient';status=$status;statusBridge=$statusBridge;write=$write;writeBridge=$writeBridge})
        Fixture $policy '{"DiskFloor":1,"DiskReserve":1}'
        $env:RATH_DATA_ROOT = 'relative-path'
        Compare-Scenario 'invalid-data-path' $false '[Storage]'
        $env:RATH_DATA_ROOT = $null
        $env:RATH_RECORDS_ROOT = $records
        Compare-Scenario 'records-only' $false '必须与 RATH_DATA_ROOT 一起使用'
        $env:RATH_DATA_ROOT = $data
        $env:RATH_RECORDS_ROOT = $records
        $env:RIMWORLD_DIR = $null
        Compare-Scenario 'no-game-environment' $true
        $environment = Native $false
        Check ($null -eq $environment.rimWorldPath -and $environment.rimWorldReason -match '尚未设置') '未报告缺失的游戏环境路径。'
        $env:RIMWORLD_DIR = $game
        $workshopHarmony = [IO.Path]::GetFullPath((Join-Path $game '../../workshop/content/294100/2009463077/1.7/Assemblies/0Harmony.dll'))
        Fixture $workshopHarmony 'fixture'
        Compare-Scenario 'workshop-harmony-candidate' $true
        $environment = Native $false
        Check ($environment.harmonyAvailable -and $environment.harmonyPath -eq $workshopHarmony) '未选择存在的创意工坊 Harmony 候选。'
        $harmony = Join-Path $game 'Mods/Harmony/1.7/Assemblies/0Harmony.dll'
        Fixture $harmony 'fixture'
        Compare-Scenario 'default-harmony-candidate' $true
        $environment = Native $false
        Check ($environment.harmonyAvailable -and $environment.harmonyPath -eq $harmony) '未优先选择游戏目录中的 Harmony。'
        $env:RIMWORLD_HARMONY_DLL = Join-Path $OutputDirectory 'explicit Harmony/0Harmony.dll'
        Fixture $env:RIMWORLD_HARMONY_DLL 'fixture'
        Compare-Scenario 'explicit-harmony' $true
        $environment = Native $false
        Check ($environment.harmonyAvailable -and $environment.harmonyPath -eq $env:RIMWORLD_HARMONY_DLL) '未选择显式 Harmony 路径。'
        $relativeHarmony = Join-Path $fakeRepo 'relative/0Harmony.dll'
        Fixture $relativeHarmony 'fixture'
        $env:RIMWORLD_HARMONY_DLL = 'relative/0Harmony.dll'
        Compare-Scenario 'relative-harmony' $true
        $env:RIMWORLD_HARMONY_DLL = 'FileSystem::' + $relativeHarmony
        Compare-Scenario 'provider-qualified-harmony' $true
        $env:RIMWORLD_HARMONY_DLL = Join-Path $OutputDirectory 'missing Harmony/0Harmony.dll'
        Compare-Scenario 'missing-explicit-harmony' $true
        $environment = Native $false
        Check (-not $environment.harmonyAvailable -and $environment.harmonyPath -eq $env:RIMWORLD_HARMONY_DLL) '未保留缺失的显式 Harmony 路径。'
        $env:RIMWORLD_HARMONY_DLL = $null

        # 进程行为由实际调用路径核对；避免要求管理员 WMI 权限。
        $serviceSource = [IO.File]::ReadAllText((Join-Path $repo 'src/Harness.Automation/AutomationService.cs'))
        $storageMethod = [regex]::Match($serviceSource,'(?s)private Task<JsonElement> StorageAsync\(.*?(?=private async Task CheckStoragePathAsync)').Value
        $storageSource = [IO.File]::ReadAllText((Join-Path $repo 'src/Harness.Automation/StorageStatus.cs'))
        Check ($storageMethod.Contains('new StorageStatus(repoRoot).Get') -and $storageMethod -notmatch 'CaptureAsync|PowerShell\(|Process\.|pwsh' -and
            $storageSource -notmatch 'Process\.|ProcessStartInfo|PowerShell\(|pwsh') '存储查询调用路径仍包含子进程启动。'
        $processMonitoring = '静态核对 StorageAsync 和 StorageStatus 调用路径，无运行时进程事件监测'
        # 用已校准的文件事件观察 Status 不创建写探针。
        foreach ($directory in @($runs,$records)) {
            $watcher = [IO.FileSystemWatcher]::new($directory,'.write-*')
            $watcher.IncludeSubdirectories = $false
            $source = 'native-storage-probe-' + [guid]::NewGuid().ToString('N')
            Register-ObjectEvent -InputObject $watcher -EventName Created -SourceIdentifier $source | Out-Null
            $watcher.EnableRaisingEvents = $true
            $watchers += $watcher
            $watcherSubscriptions += @{source=$source;directory=$directory}
            $calibrationFile = Join-Path $directory ('.write-calibration-' + [guid]::NewGuid().ToString('N'))
            [IO.File]::WriteAllText($calibrationFile,'fixture')
            [IO.File]::Delete($calibrationFile)
            $event = Wait-Event -SourceIdentifier $source -Timeout 5
            Check ($null -ne $event) "无法校准写探针监听：$directory"
            Drain-Events $source
        }
        $probeMonitoring = 'FileSystemWatcher，分别校准 runs 和 records'
        $clock = [Diagnostics.Stopwatch]::StartNew()
        for ($i=0; $i -lt 100; $i++) { $null = $getMethod.Invoke($storage,[object[]]@($false,$null)) }
        $clock.Stop()
        $timings.nativeStatus = @{count=100;totalMs=$clock.Elapsed.TotalMilliseconds;meanMs=$clock.Elapsed.TotalMilliseconds / 100}
        Start-Sleep -Milliseconds 1000
        foreach ($entry in $watcherSubscriptions) {
            $events = @(Get-Event -SourceIdentifier $entry.source -ErrorAction SilentlyContinue)
            if ($events.Count) { $differences.Add(@{scenario='native-status';path='writeProbe';directory=$entry.directory;events=@($events | ForEach-Object {$_.SourceEventArgs.FullPath})}) }
        }
        $clock.Restart()
        for ($i=0; $i -lt 100; $i++) { $null = $getMethod.Invoke($storage,[object[]]@($true,$null)) }
        $clock.Stop()
        $timings.nativeValidateWrite = @{count=100;totalMs=$clock.Elapsed.TotalMilliseconds;meanMs=$clock.Elapsed.TotalMilliseconds / 100}
        Start-Sleep -Milliseconds 1000
        foreach ($action in @('Status','ValidateWrite')) {
            $clock.Restart()
            for ($i=0; $i -lt 3; $i++) { $null = Bridge $action }
            $clock.Stop()
            $timings["bridge$action"] = @{count=3;totalMs=$clock.Elapsed.TotalMilliseconds;meanMs=$clock.Elapsed.TotalMilliseconds / 3}
        }
        Check ($differences.Count -eq 0) "原生存储与桥接存在 $($differences.Count) 项差异，详见 differences.json。"
    } finally { Pop-Location }
} catch {
    $failure = $_.Exception.ToString()
    throw
} finally {
    foreach ($entry in $watcherSubscriptions) { Unregister-Event -SourceIdentifier $entry.source -ErrorAction SilentlyContinue; Drain-Events $entry.source }
    foreach ($watcher in $watchers) { $watcher.Dispose() }
    foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name,$savedEnvironment[$name],'Process') }
    if ($hadNativePreference) { $PSNativeCommandUseErrorActionPreference = $savedNativePreference }
    else { Remove-Variable -Name PSNativeCommandUseErrorActionPreference -ErrorAction SilentlyContinue }
    if ($created) {
        [IO.File]::WriteAllText((Join-Path $OutputDirectory 'differences.json'),(ConvertTo-Json -InputObject ($differences.ToArray()) -Depth 30),[Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $OutputDirectory 'observations.json'),(ConvertTo-Json -InputObject ($observations.ToArray()) -Depth 30),[Text.UTF8Encoding]::new($false))
        $summary = [ordered]@{startedAt=$startedAt.ToString('o');endedAt=[DateTimeOffset]::Now.ToString('o');passed=($failure -eq '');failure=$failure;automationDll=$dll;automationSha256=(Get-FileHash -LiteralPath $dll).Hash;differences=$differences.Count;timings=$timings;processMonitoring=$processMonitoring;probeMonitoring=$probeMonitoring;evidenceLimit='事件监测依赖 Windows 事件投递，无法证明未被系统丢弃的瞬时事件。'}
        [IO.File]::WriteAllText((Join-Path $OutputDirectory 'summary.json'),(ConvertTo-Json -InputObject $summary -Depth 30),[Text.UTF8Encoding]::new($false))
    }
}
Write-Host "PASS native-storage ($($observations.Count) comparisons): $OutputDirectory"
