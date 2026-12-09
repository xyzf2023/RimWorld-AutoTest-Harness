# 对脚本文本统一去掉 UTF-8 BOM 并将换行符折算为 LF 后再算 SHA256，
# 避免跨平台或 Git 自动换行转换导致离线审阅摘要误报失效。
function Get-OfflineReviewSha256 {
    param([Parameter(Mandatory)][string]$Path)
    $text = [IO.File]::ReadAllText($Path, [Text.Encoding]::UTF8)
    $normalized = $text.Replace("`r`n", "`n").Replace("`r", "`n")
    $utf8NoBom = [Text.UTF8Encoding]::new($false)
    $bytes = $utf8NoBom.GetBytes($normalized)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-', '')
    } finally {
        $sha.Dispose()
    }
}

# 清单验证与套件选择共用同一入口，运行前先拒绝漏登、失效路径及实机混入。
function Assert-TestInventory {
    param([Parameter(Mandatory)][object[]]$Entries, [string]$TestsRoot = (Split-Path $PSScriptRoot -Parent))
    $known = @{}
    foreach ($entry in $Entries) {
        $path = [string]$entry.path
        if ($path -notmatch '^(?:[\w-]+/)*[\w-]+\.ps1$' -or $known.ContainsKey($path)) {
            throw "测试清单路径无效或重复：$path"
        }
        $known[$path] = $true
        if ($entry.category -notin @('fast','static','extended','live','utility') -or
            $entry.requiresGame -isnot [bool] -or [string]::IsNullOrWhiteSpace($entry.reason)) {
            throw "测试清单分类或说明无效：$path"
        }
        if (($entry.requiresGame -and $entry.category -ne 'live') -or
            ($entry.category -eq 'live' -and -not $entry.requiresGame)) {
            throw "实机脚本必须归入 live：$path"
        }
        $full = Join-Path $TestsRoot $path
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "测试清单路径已失效：$path" }
        if ((Get-Item -LiteralPath $full).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "测试脚本不能是重解析点：$path"
        }
        $text = [IO.File]::ReadAllText($full, [Text.Encoding]::UTF8)
        # 源码读取、AST 提取和游戏替身也会引用启动器。仅允许已审阅内容作为离线例外；
        # 文件变化后须重新确认不会启动实机并更新摘要，不能沿用旧的安全分类。
        if ($entry.category -in @('fast','static','extended') -and
            $text -match '(?i)run-tests\.ps1|warm-session\.ps1|RimWorld(?:Win64)?\.exe|owned-smoke-game\.ps1') {
            if (-not $entry.PSObject.Properties['offlineReviewSha256'] -or
                $entry.offlineReviewSha256 -cne (Get-OfflineReviewSha256 -Path $full)) {
                throw "含游戏启动引用的离线脚本需要重新审阅：$path"
            }
        }
    }
    $files = @(Get-ChildItem -LiteralPath $TestsRoot -Filter '*.ps1' -File -Recurse)
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($TestsRoot.TrimEnd('\','/').Length + 1).Replace('\','/')
        if (-not $known.ContainsKey($relative)) { throw "测试脚本未登记：$relative" }
    }
    if ($known.Count -ne $files.Count) { throw '测试清单未完整覆盖脚本。' }
}

function Get-TestInventory {
    $root = Split-Path $PSScriptRoot -Parent
    $manifest = [IO.File]::ReadAllText((Join-Path $root 'test-inventory.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
    if ($manifest.schema -ne 1) { throw '不支持的测试清单版本。' }
    $entries = @($manifest.scripts)
    Assert-TestInventory -Entries $entries -TestsRoot $root
    return $entries
}

function Select-OfflineTests {
    param([object[]]$Entries, [ValidateSet('fast','static','extended','offline-all')][string]$Suite)
    $categories = if ($Suite -eq 'offline-all') { @('fast','static','extended') } else { @($Suite) }
    return @($Entries | Where-Object { $_.category -in $categories -and -not $_.requiresGame } | Sort-Object path)
}
