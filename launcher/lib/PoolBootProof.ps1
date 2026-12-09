# 原生查询仅采集同一台 Windows 的本次内核启动信息，不读取事件日志。
function Get-PoolNativeBootSample {
    Initialize-PoolWindowsApi
    $view = if ([Environment]::Is64BitOperatingSystem) { [Microsoft.Win32.RegistryView]::Registry64 } else { [Microsoft.Win32.RegistryView]::Registry32 }
    $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine',$view)
    try {
        $key = $hklm.OpenSubKey('SOFTWARE\Microsoft\Cryptography')
        if ($null -eq $key) { throw 'Windows machine identity unavailable.' }
        try { $machineGuid = $key.GetValue('MachineGuid') }
        finally { $key.Dispose() }
    } finally { $hklm.Dispose() }
    $volume = [RathPool.BootClock]::SystemVolumeId()
    $bootId = [RathPool.WindowsJob]::BootId()
    $times = [RathPool.BootClock]::SampleTimes()
    # 以十进制字符串保存完整的 100 ns 时间精度，避免 JSON 中间工具转 double。
    return [pscustomobject][ordered]@{
        Version=1; MachineGuid=$machineGuid; MachineName=[Environment]::MachineName
        SystemVolumeGuid=$volume.ToString('D'); BootId=$bootId
        BootUtcTicks=[string]$times[0]; KernelUtcTicks=[string]$times[1]
        UtcBeforeTicks=[string]$times[2]; UtcAfterTicks=[string]$times[3]
        UptimeBeforeMs=[string]$times[4]; UptimeAfterMs=[string]$times[5]
    }
}

function ConvertTo-CheckedPoolBootSample($Sample) {
    if ($null -eq $Sample -or $Sample -is [array] -or [string]$Sample.Version -cne '1') { throw 'Unknown boot sample format.' }
    $name = $Sample.MachineName
    if ($name -isnot [string] -or [string]::IsNullOrWhiteSpace($name) -or $name.Length -gt 255 -or
        $name.Trim() -cne $name -or $name -match '[\x00-\x1f\\/:]') { throw 'Invalid machine name.' }
    $checked = [ordered]@{ MachineName=$name }
    foreach ($field in 'MachineGuid','SystemVolumeGuid','BootId') {
        $value = $Sample.$field
        $guid = [guid]::Empty
        if ($value -isnot [string] -or $value.Length -ne 36 -or
            -not [guid]::TryParseExact($value,'D',[ref]$guid) -or $guid -eq [guid]::Empty) { throw "Invalid $field." }
        $checked[$field] = $guid
    }
    foreach ($field in 'BootUtcTicks','KernelUtcTicks','UtcBeforeTicks','UtcAfterTicks','UptimeBeforeMs','UptimeAfterMs') {
        $value = $Sample.$field
        if (($value -isnot [string] -and $value -isnot [long] -and $value -isnot [int]) -or
            [string]$value -cnotmatch '^[0-9]{1,19}$') { throw "Invalid $field." }
        $checked[$field] = [long]$value
    }
    $s = [pscustomobject]$checked
    $window = $s.UtcAfterTicks - $s.UtcBeforeTicks
    $uptimeWindow = ([decimal]$s.UptimeAfterMs - $s.UptimeBeforeMs) * [TimeSpan]::TicksPerMillisecond
    if ($s.BootUtcTicks -le [DateTime]::FromFileTimeUtc(0).Ticks -or $s.UtcAfterTicks -gt [DateTime]::MaxValue.Ticks -or
        $s.BootUtcTicks -gt $s.UtcBeforeTicks -or $window -lt 0 -or $window -gt [TimeSpan]::TicksPerSecond -or
        $uptimeWindow -lt 0 -or $uptimeWindow -gt [TimeSpan]::TicksPerSecond -or
        [Math]::Abs($window - $uptimeWindow) -gt 100 * [TimeSpan]::TicksPerMillisecond) { throw 'Unstable boot sampling window.' }
    # GetTickCount64 通常按 10–16 ms 递增，允许短时取整偏差；引导时刻与运行时长须解释同一次 UTC 读数。
    $tolerance = 2 * [TimeSpan]::TicksPerSecond
    $earliest = [decimal]$s.BootUtcTicks + [decimal]$s.UptimeBeforeMs * [TimeSpan]::TicksPerMillisecond
    $latest = [decimal]$s.BootUtcTicks + [decimal]$s.UptimeAfterMs * [TimeSpan]::TicksPerMillisecond
    if ($s.KernelUtcTicks -lt ($s.UtcBeforeTicks - 50 * [TimeSpan]::TicksPerMillisecond) -or
        $s.KernelUtcTicks -gt ($s.UtcAfterTicks + 50 * [TimeSpan]::TicksPerMillisecond) -or
        $s.KernelUtcTicks -lt ($earliest - $tolerance) -or $s.KernelUtcTicks -gt ($latest + $tolerance)) {
        throw 'Boot time, kernel clock and monotonic uptime disagree.'
    }
    return $s
}

function Test-PoolBootSample($Sample) {
    try { $null = ConvertTo-CheckedPoolBootSample $Sample; return $true }
    catch { return $false }
}

function Get-PoolBootSample {
    $sample = Get-PoolNativeBootSample
    $null = ConvertTo-CheckedPoolBootSample $sample
    return $sample
}

function Test-PoolProvenRestart($Earlier,$Current) {
    try {
        $before = ConvertTo-CheckedPoolBootSample $Earlier
        $after = ConvertTo-CheckedPoolBootSample $Current
        if ($before.MachineGuid -ne $after.MachineGuid -or $before.SystemVolumeGuid -ne $after.SystemVolumeGuid -or
            -not [string]::Equals($before.MachineName,$after.MachineName,[StringComparison]::OrdinalIgnoreCase)) { return $false }
        # 新内核必须启动于旧观测窗口结束之后；单凭 UTC 前移、引导标识变化或立刻重复采样均不能证明重启。
        if (($after.BootUtcTicks - $before.UtcAfterTicks) -le 2 * [TimeSpan]::TicksPerSecond) { return $false }
        if ($before.BootId -ne $after.BootId) { return $true }
        # 同一引导标识下，独立的 64 位开机计数还须倒退，且两段采样窗口互不重叠。
        return ($before.UptimeBeforeMs - $after.UptimeAfterMs) -gt 2000
    } catch { return $false }
}
