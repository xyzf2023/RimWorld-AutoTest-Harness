# 请求进程创建摘要后交给 worker；正常轮次只有 worker 在执行中更新它。
function Read-HarnessRunSummary([ValidatePattern('^\d{8}-\d{6}-[a-f0-9]{6}$')][string]$RunId) {
    $file = Join-Path (Get-HarnessRecordsRoot) "$RunId.json"
    Assert-HarnessStoragePath $file
    $record = Read-HarnessResultObject $file
    if ($record.runId -cne $RunId) { throw "运行摘要身份不符：$file" }
    return $record
}

function Set-HarnessRunSummary([ValidatePattern('^\d{8}-\d{6}-[a-f0-9]{6}$')][string]$RunId,[hashtable]$Fields,[switch]$New) {
    $root = Get-HarnessRecordsRoot
    $path = Join-Path $root "$RunId.json"
    Assert-HarnessStoragePath $path
    if ($New) {
        [void][IO.Directory]::CreateDirectory($root)
        $record = [pscustomobject]@{runId=$RunId; createdAtUtc=[DateTime]::UtcNow.ToString('o')}
    } else { $record = Read-HarnessRunSummary $RunId }
    foreach ($field in $Fields.Keys) { $record | Add-Member -NotePropertyName $field -NotePropertyValue $Fields[$field] -Force }
    if ($New) {
        # 同一秒并发建轮时，原子创建可防止短编号碰撞覆盖其他轮的摘要。
        $pending = $path + '.' + [guid]::NewGuid().ToString('N') + '.pending'
        try {
            Write-PoolSyncDocument $pending $record
            [IO.File]::Move($pending,$path)
        } finally {
            if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) }
        }
    } else { Write-PoolSyncDocument $path $record }
}
