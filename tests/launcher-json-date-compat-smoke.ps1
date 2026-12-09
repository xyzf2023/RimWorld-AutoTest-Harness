$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$helperPath = Join-Path $repoRoot 'launcher\lib\LauncherFileSystem.ps1'
$pass = 0
$fail = 0
function Pass([string]$Name) { $script:pass++; Write-Host "[PASS] $Name" }
function Fail([string]$Name, [string]$Details) { $script:fail++; Write-Host "[FAIL] $Name"; if ($Details) { Write-Host $Details } }

$convert = Get-Command ConvertFrom-Json -ErrorAction Stop
$dateKindSupported = $convert.Parameters.ContainsKey('DateKind')
$key = 'ConvertFrom-Json:DateKind'
$beforeContains = $PSDefaultParameterValues.ContainsKey($key)
$beforeValue = if ($beforeContains) { [string]$PSDefaultParameterValues[$key] } else { $null }

$result = & {
    . $helperPath
    $sample = '{"processStartTimeUtc":"2026-08-13T09:53:09.2001957Z"}' | ConvertFrom-Json
    [pscustomobject]@{
        TypeName = $sample.processStartTimeUtc.GetType().FullName
        Value = [string]$sample.processStartTimeUtc
        LocalDefault = if ($PSDefaultParameterValues.ContainsKey($key)) { [string]$PSDefaultParameterValues[$key] } else { $null }
    }
}

if ($result.TypeName -eq 'System.String' -and $result.Value -eq '2026-08-13T09:53:09.2001957Z') {
    Pass 'launcher JSON compatibility preserves ISO timestamp as exact string'
}
else {
    Fail 'launcher JSON compatibility preserves ISO timestamp as exact string' "type=$($result.TypeName) value=$($result.Value)"
}

if ($dateKindSupported) {
    if ($result.LocalDefault -eq 'String') { Pass 'PowerShell DateKind-capable launcher scope forces String mode' }
    else { Fail 'PowerShell DateKind-capable launcher scope forces String mode' "LocalDefault=$($result.LocalDefault)" }
}
else {
    Pass 'legacy PowerShell path does not require DateKind parameter'
}

$afterContains = $PSDefaultParameterValues.ContainsKey($key)
$afterValue = if ($afterContains) { [string]$PSDefaultParameterValues[$key] } else { $null }
if ($afterContains -eq $beforeContains -and $afterValue -eq $beforeValue) {
    Pass 'launcher JSON compatibility does not leak default parameters to caller scope'
}
else {
    Fail 'launcher JSON compatibility does not leak default parameters to caller scope' "beforeContains=$beforeContains beforeValue=$beforeValue afterContains=$afterContains afterValue=$afterValue"
}

Write-Host "Launcher JSON date compatibility smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host 'Launcher JSON date compatibility smoke: PASS'
exit 0
