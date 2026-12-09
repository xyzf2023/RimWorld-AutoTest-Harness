# 构建缓存、暂存和发布共用边界检查，拒绝目录树内外的重解析点。
function Assert-SafeBuildPath([string]$Path, [string]$Root = $repoRoot) {
    $full = [IO.Path]::GetFullPath($Path)
    if (-not [string]::Equals($full, $Root, [StringComparison]::OrdinalIgnoreCase) -and
        -not $full.StartsWith($Root + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Build artifact path escaped its permitted root: $full"
    }
    $ancestor = $full
    while ($ancestor) {
        if (Test-Path -LiteralPath $ancestor) {
            if (((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Build artifact path contains a reparse point: $ancestor"
            }
        }
        $ancestor = [IO.Path]::GetDirectoryName($ancestor)
    }
    if (Test-Path -LiteralPath $full -PathType Container) {
        $links = @(Get-ChildItem -LiteralPath $full -Recurse -Force -Attributes ReparsePoint)
        if ($links.Count -gt 0) { throw "Build artifact directory contains a reparse point: $full" }
    }
}
