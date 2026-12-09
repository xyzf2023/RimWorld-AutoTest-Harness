[CmdletBinding()]
param([Parameter(Mandatory)][string]$DataRoot)
$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0
. (Join-Path $PSScriptRoot 'lib/HarnessStorage.ps1')
if ($env:RATH_DATA_ROOT -or $env:RATH_RECORDS_ROOT) {
    throw '[Storage] 环境变量模式无需绑定；若要配置硬件卷绑定，请先清除 RATH_DATA_ROOT 和 RATH_RECORDS_ROOT。'
}
$root = Get-HarnessDataPath $DataRoot
$volumeId = Get-HarnessVolumeId $root
$records = Get-HarnessRecordsRoot
$binding = Join-Path $records 'storage.json'
Assert-HarnessStoragePath $binding
Assert-HarnessStoragePath $root
[void][IO.Directory]::CreateDirectory($records)
$guard = [IO.File]::Open((Join-Path $records 'configure.lock'),'OpenOrCreate','Write','None')
try {
    if ([IO.File]::Exists($binding)) {
        $existing = Get-HarnessStorageConfiguration
        if ($existing.DataRoot -ne $root -or $existing.VolumeId -ne $volumeId) { throw '[Storage] 本机已经绑定其他测试目录，请先核对现有签发和恢复记录。' }
        Assert-HarnessStorageOnline $existing
    } else {
        $marker = Join-Path $root '.harness-data-id'
        Assert-HarnessStoragePath $marker
        [void][IO.Directory]::CreateDirectory($root)
        if ([IO.File]::Exists($marker)) {
            $storeId = [IO.File]::ReadAllText($marker)
            if ($storeId -cnotmatch '^[a-f0-9]{32}$') { throw "[Storage] 已有目录标记无效：$marker" }
        } else {
            if (@(Get-ChildItem -LiteralPath $root -Force | Select-Object -First 1).Count) { throw "[Storage] 首次绑定需要空的专用目录：$root" }
            $storeId = [guid]::NewGuid().ToString('N')
            $file = [IO.File]::Open($marker,'CreateNew','Write','None')
            try { $bytes=[Text.Encoding]::UTF8.GetBytes($storeId); $file.Write($bytes,0,$bytes.Length); $file.Flush($true) } finally { $file.Dispose() }
        }
        $setting = [ordered]@{ schema=1; dataRoot=$root; volumeId=$volumeId; storeId=$storeId }
        $temp = $binding + '.' + [guid]::NewGuid().ToString('N') + '.new'
        [IO.File]::WriteAllText($temp,($setting | ConvertTo-Json),[Text.UTF8Encoding]::new($false))
        [IO.File]::Move($temp,$binding)
    }
    $runs = Get-HarnessRunsRoot
    [void][IO.Directory]::CreateDirectory($runs)
    Write-Output "运行目录 $runs"
    Write-Output "本地摘要 $records"
} finally { $guard.Dispose() }
