#requires -Version 7
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'helpers/test-inventory.ps1')
$entries = @(Get-TestInventory)
foreach ($suite in @('fast','static','extended','offline-all')) {
    $selected = @(Select-OfflineTests $entries $suite)
    if (@($selected | Where-Object { $_.requiresGame -or $_.category -in @('live','utility') }).Count) {
        throw "实机或辅助脚本混入离线套件：$suite"
    }
}
foreach ($name in @('testplan-runtime-smoke.ps1','semantic-runtime-smoke.ps1','scene-runtime-smoke.ps1')) {
    $entry = @($entries | Where-Object path -eq $name)
    if ($entry.Count -ne 1 -or $entry[0].category -ne 'live' -or -not $entry[0].requiresGame) {
        throw "已知实机入口必须保持 live：$name"
    }
}
# 通过内存中的坏清单验证拒绝路径，不改动正式文件。
function Reject-Inventory([object[]]$BadEntries, [string]$Expected) {
    try { Assert-TestInventory $BadEntries }
    catch { if ($_.Exception.Message -like "*$Expected*") { return }; throw }
    throw "错误清单未被拒绝：$Expected"
}
Reject-Inventory ($entries + $entries[0]) '重复'
Reject-Inventory @($entries | Select-Object -Skip 1) '未登记'
$bad = $entries | ConvertTo-Json -Depth 8 | ConvertFrom-Json
$bad[0].path = 'missing-script.ps1'
Reject-Inventory $bad '失效'
$bad = $entries | ConvertTo-Json -Depth 8 | ConvertFrom-Json
($bad | Where-Object path -eq 'testplan-runtime-smoke.ps1').category = 'fast'
Reject-Inventory $bad 'live'
$bad = $entries | ConvertTo-Json -Depth 8 | ConvertFrom-Json
$reviewed = @($bad | Where-Object { $_.PSObject.Properties['offlineReviewSha256'] })[0]
$reviewed.offlineReviewSha256 = 'invalid'
Reject-Inventory $bad '重新审阅'
Write-Host "[PASS] $($entries.Count) 项脚本唯一分类、路径有效、实机隔离及坏清单拒绝"
