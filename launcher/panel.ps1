[CmdletBinding()]
param(
    [ValidateRange(0,65535)]
    [int]$Port = 0,
    [switch]$NoBrowser,
    [string]$ProfilePath = '',
    [string]$RimWorldPath = $env:RIMWORLD_DIR
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$panelExe = Join-Path $repoRoot 'bin\panel\RimWorldAutoTestHarness.Panel.exe'
if (-not [IO.File]::Exists($panelExe)) {
    throw "未找到本地面板程序：$panelExe。请先运行 build.bat --no-pause。"
}

. (Join-Path $PSScriptRoot 'lib/LauncherProfile.ps1')
$arguments = @('--repo', $repoRoot, '--port', $Port.ToString([Globalization.CultureInfo]::InvariantCulture))
if ($NoBrowser) { $arguments += '--no-browser' } else { $arguments += '--open-browser' }
if ($PSBoundParameters.ContainsKey('ProfilePath')) {
    if ([string]::IsNullOrWhiteSpace($ProfilePath)) { throw '-ProfilePath 需要非空的 profile 目录。' }
    $arguments += @('--profile-path', (Resolve-LauncherProfileFileSystemPath $ProfilePath))
}
if (-not [string]::IsNullOrWhiteSpace($RimWorldPath)) {
    $arguments += @('--rimworld-path', (Resolve-LauncherProfileFileSystemPath $RimWorldPath))
}

# 参数按数组传给原生程序，启动面板本身不会创建测试数据或领取游戏槽。
& $panelExe @arguments
exit $LASTEXITCODE
