[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$helper = Join-Path $repoRoot 'bin\nonactivatinglauncher\NonActivatingProcessLauncher.exe'
if (-not (Test-Path -LiteralPath $helper -PathType Leaf)) {
    throw "NonActivatingProcessLauncher.exe missing: $helper (run build.bat --no-pause first)"
}

function B64([string]$Value) {
    if ($null -eq $Value) { $Value = '' }
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Value))
}

$currentProcess = Get-Process -Id $PID
$pwshExe = $currentProcess.Path
if ([string]::IsNullOrWhiteSpace($pwshExe) -or -not (Test-Path -LiteralPath $pwshExe -PathType Leaf)) {
    throw 'Could not resolve the current PowerShell executable.'
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('rimautotest-nonactivate-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
$evidencePath = Join-Path $tempRoot 'launch.json'
$child = $null

try {
    $childArgs = '-NoProfile -Command "Start-Sleep -Seconds 30"'
    $helperArgs = @(
        '--exe-base64', (B64 $pwshExe),
        '--args-base64', (B64 $childArgs),
        '--out-base64', (B64 $evidencePath),
        '--working-dir-base64', (B64 ([IO.Path]::GetDirectoryName($pwshExe)))
    )

    # Launch the helper the same way production HiddenUI does: asynchronously
    # via Start-Process (helper may block until the child exits in supervisor
    # mode) and poll for the launch evidence. A synchronous console-attached
    # invocation (& $helper) is NOT representative and is unstable in some
    # terminal/console host environments.
    $helperProc = Start-Process -FilePath $helper -ArgumentList $helperArgs -PassThru -WindowStyle Hidden
    $evidenceDeadline = (Get-Date).AddSeconds(30)
    while (-not (Test-Path -LiteralPath $evidencePath -PathType Leaf) -and (Get-Date) -lt $evidenceDeadline) {
        if ($helperProc.HasExited) { break }
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $evidencePath -PathType Leaf)) {
        throw 'helper did not write launch evidence'
    }

    $evidence = Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json
    if ([string]$evidence.schemaKind -ne 'HarnessNonActivatingProcessLaunch') { throw 'schemaKind mismatch' }
    if ([int]$evidence.version -ne 1) { throw 'version mismatch' }
    if ([string]$evidence.startupInfoFlags -ne 'STARTF_USESHOWWINDOW') { throw 'STARTUPINFO flag mismatch' }
    if ([string]$evidence.startupShowCommand -ne 'SW_SHOWNOACTIVATE') { throw 'startup show command mismatch' }
    if ([int]$evidence.pid -le 0) { throw 'invalid child PID' }

    $child = Get-Process -Id ([int]$evidence.pid) -ErrorAction Stop
    # ConvertFrom-Json already yields a DateTime (Kind=Utc) for the ISO
    # processStartTimeUtc field; round-tripping through [string] would drop
    # the Z marker and make ToUniversalTime() apply the local offset.
    if ($evidence.processStartTimeUtc -is [datetime]) {
        $expectedStart = $evidence.processStartTimeUtc.ToUniversalTime()
    }
    else {
        $expectedStart = [DateTime]::Parse(
            [string]$evidence.processStartTimeUtc,
            [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
    }
    $actualStart = $child.StartTime.ToUniversalTime()
    if ([Math]::Abs(($actualStart - $expectedStart).TotalSeconds) -gt 1.0) {
        throw 'child PID/startTime identity mismatch'
    }

    Write-Host "[PASS] helper CreateProcessW returned a live owned child: pid=$($child.Id)"
    Write-Host "[PASS] STARTUPINFO=STARTF_USESHOWWINDOW / SW_SHOWNOACTIVATE"
    Write-Host "[INFO] foregroundPidBefore=$($evidence.foregroundPidBefore) foregroundPidAfterCreate=$($evidence.foregroundPidAfterCreate)"
}
finally {
    if ($null -ne $child) {
        $stillOwned = $false
        try {
            $fresh = Get-Process -Id $child.Id -ErrorAction Stop
            $stillOwned = [Math]::Abs(($fresh.StartTime.ToUniversalTime() - $child.StartTime.ToUniversalTime()).TotalSeconds) -le 1.0
        }
        catch {
            $stillOwned = $false
        }
        if ($stillOwned) {
            Stop-Process -Id $child.Id -Force -ErrorAction SilentlyContinue
        }
    }
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'NonActivatingProcessLauncher bounded runtime smoke: PASS'
