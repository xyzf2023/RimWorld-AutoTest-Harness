$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$scriptPath = Join-Path $repoRoot 'launcher\warm-session.ps1'
$pass = 0
$fail = 0
function Pass([string]$Name) { $script:pass++; Write-Host "[PASS] $Name" }
function Fail([string]$Name, [string]$Details) { $script:fail++; Write-Host "[FAIL] $Name"; if ($Details) { Write-Host $Details } }

$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$tokens, [ref]$parseErrors)
if (@($parseErrors).Count -eq 0) { Pass 'PowerShell parser accepts warm-session.ps1' }
else { Fail 'PowerShell parser accepts warm-session.ps1' (($parseErrors | ForEach-Object { $_.Message }) -join "`n") }

$functions = @{}
foreach ($fn in @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true))) {
    $functions[$fn.Name] = $fn.Extent.Text
}

$start = [string]$functions['Start-NewSession']
if ($start -match '\$identityProcess\s*=\s*Get-Process\s+-Id\s+\$process\.Id\s+-ErrorAction\s+Stop') {
    Pass 'Start-NewSession reacquires RimWorld process before persisting identity'
}
else { Fail 'Start-NewSession reacquires RimWorld process before persisting identity' $start }

if ($start -match 'processStartTimeUtc\s*=\s*\$identityStartTimeUtc' -and
    $start -notmatch 'processStartTimeUtc\s*=\s*\$process\.StartTime') {
    Pass 'manifest start time comes from the reacquired process object'
}
else { Fail 'manifest start time comes from the reacquired process object' $start }

if ($start -match '\$identityCheck\s*=\s*Get-ManagedProcessStatus' -and
    $start -match 'could not establish stable process identity after launch' -and
    $start -match 'Stop-NewlyOwnedAbortPath\s+-ProcessId\s+\$process\.Id') {
    Pass 'new session validates recorded identity before writing READY manifest (ownership-guarded abort)'
}
else { Fail 'new session validates recorded identity before writing READY manifest (ownership-guarded abort)' $start }

$status = [string]$functions['Get-ManagedProcessStatus']
if ($status -match 'difference -gt 1\.0') {
    Pass 'one-second identity threshold remains unchanged'
}
else { Fail 'one-second identity threshold remains unchanged' $status }

Write-Host "Warm Session fresh process identity smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host 'Warm Session fresh process identity smoke: PASS'
exit 0
