[CmdletBinding()]
param([Parameter(Mandatory)][string]$Script,[string[]]$Arguments=@())
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../launcher/lib/HarnessStorage.ps1')
$entry = (Resolve-Path -LiteralPath $Script -ErrorAction Stop).Path
if (-not $entry.StartsWith($PSScriptRoot + '\',[StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetExtension($entry) -ne '.ps1' -or $entry -eq $PSCommandPath) { throw '请选择 tests 下的一项检查脚本。' }
$scratch = Join-Path (Get-HarnessTaskRoot 'checks') ([guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($scratch)
Write-Host "本次检查的临时目录 $scratch"
$previousTemp=$env:TEMP
$previousTmp=$env:TMP
try {
    $env:TEMP=$scratch
    $env:TMP=$scratch
    $shell = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh.exe' } else { 'powershell.exe' }
    & (Join-Path $PSHOME $shell) -NoProfile -NonInteractive -File $entry @Arguments
    exit $LASTEXITCODE
} finally {
    $env:TEMP=$previousTemp
    $env:TMP=$previousTmp
}
