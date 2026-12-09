[CmdletBinding()]
param([string]$CapturedRoot = '')
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$source = Join-Path $repoRoot 'launcher\warm-session.ps1'
. (Join-Path $repoRoot 'launcher\lib\PoolLaunchInputs.ps1')
$ModSource = @()
$script:warmStageId = ''
$tokens = $null
$errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw $errors[0] }
foreach ($name in @('Invoke-WarmLauncher','Read-LauncherOwnership','Write-Utf8NoBom')) {
    $fn = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
    . ([scriptblock]::Create($fn.Extent.Text))
}
if ($CapturedRoot) {
    $runsRoot = $CapturedRoot
    $sessionRoot = $runsRoot
    $launcher = Join-Path $runsRoot 'fake launcher.ps1'
    $null = Invoke-WarmLauncher $runsRoot 'default' 'LeanLocal' 'NoWindow' 10
    [Console]::WriteLine('captured stdout after the worker exited')
    [Console]::Error.WriteLine('captured stderr after the worker exited')
    exit 0
}
$temp = [IO.Path]::GetTempPath()
$runsRoot = Join-Path $temp ("Harness-Warm-Handoff-' " + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($runsRoot)
$sessionRoot = $runsRoot
$launcher = Join-Path $runsRoot 'fake launcher.ps1'
$captureRoot = Join-Path $runsRoot 'native parent capture'
$fixture = @'
param($RimWorldPath,$Profile,$EnvironmentProfile,$LaunchMode,[switch]$NoAutoExit,$PresetFile,[switch]$Offline,$WorkshopPath,[string[]]$ModSource)
$actualHash = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256 -ErrorAction Stop).Hash
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'host-hash.txt'),($PSVersionTable.PSEdition + '|' + $actualHash))
if ($Profile -eq 'throw') { throw 'expected terminating failure' }
$run = Join-Path $PSScriptRoot 'sample-run'
Write-Host "[Harness Launcher] Run directory: $run"
if ($Profile -eq 'timeout') { Start-Sleep -Seconds 20; exit 0 }
if ($Profile -eq 'reject') { [Console]::Error.WriteLine('expected rejection'); exit 7 }
if (-not $NoAutoExit -or $RimWorldPath -ne $PSScriptRoot) { exit 9 }
if ($Profile -eq 'offline') {
    if ($LaunchMode -ne 'Headless' -or -not $Offline -or $WorkshopPath -cne (Join-Path $PSScriptRoot "local workshop's root")) { exit 9 }
    if ($ModSource.Count -ne 2 -or $ModSource[0] -cne (Join-Path $PSScriptRoot "first mod's files") -or $ModSource[1] -cne (Join-Path $PSScriptRoot 'second,mod')) { exit 9 }
}
elseif ($LaunchMode -ne 'NoWindow' -or $Offline -or $WorkshopPath) { exit 9 }
if ($EnvironmentProfile -eq 'Preset') {
    [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'received-preset.json'), [IO.File]::ReadAllBytes($PresetFile))
    exit 0
}
$info = [Diagnostics.ProcessStartInfo]::new('powershell.exe','-NoProfile -NonInteractive -Command Start-Sleep -Seconds 30')
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$child = [Diagnostics.Process]::Start($info)
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'child.txt'),($child.Id.ToString() + '|' + $child.StartTime.ToUniversalTime().Ticks))
exit 0
'@
try {
    [IO.File]::WriteAllText($launcher,$fixture)
    $run = Invoke-WarmLauncher $runsRoot 'default' 'LeanLocal' 'NoWindow' 10
    if ($run -ne (Join-Path $runsRoot 'sample-run')) { throw 'Lost run directory or quoted path.' }
    $hostHash = [IO.File]::ReadAllText((Join-Path $runsRoot 'host-hash.txt'))
    if ($hostHash -ne ($PSVersionTable.PSEdition + '|' + (Get-FileHash -LiteralPath $launcher -Algorithm SHA256).Hash)) {
        throw 'Worker host or Get-FileHash result differs from caller.'
    }
    $childId,$childTime = [IO.File]::ReadAllText((Join-Path $runsRoot 'child.txt')).Split('|')
    $child = Get-Process -Id ([int]$childId) -ErrorAction Stop
    if ($child.StartTime.ToUniversalTime().Ticks -ne [long]$childTime -or $child.HasExited) { throw 'Persistent child was lost at launcher handoff.' }
    $presetBytes = [Text.Encoding]::UTF8.GetBytes("{`r`n  `"fixture`": `"$([char]0x9875)`"`r`n}`r`n")
    $preset = [pscustomobject]@{ Bytes = $presetBytes }
    $offlinePlan = [pscustomobject]@{ WorkshopPath = (Join-Path $runsRoot "local workshop's root") }
    $ModSource = @((Join-Path $runsRoot "first mod's files"),(Join-Path $runsRoot 'second,mod'))
    $null = Invoke-WarmLauncher $runsRoot 'offline' 'Preset' 'Headless' 10 -StartPreset $preset -OfflinePlan $offlinePlan
    $ModSource = @()
    $received = [IO.File]::ReadAllBytes((Join-Path $runsRoot 'received-preset.json'))
    if ([Convert]::ToBase64String($received) -cne [Convert]::ToBase64String($presetBytes) -or
        @(Get-ChildItem -LiteralPath $runsRoot -Recurse -Filter 'PresetHandoff.json').Count -ne 0) {
        throw 'Warm worker handoff altered preset bytes or left the temporary input behind.'
    }
    foreach ($scenario in @('reject','throw','timeout')) {
        $timeout = if ($scenario -eq 'timeout') { 1 } else { 10 }
        $failed = $false
        try { $null = Invoke-WarmLauncher $runsRoot $scenario 'LeanLocal' 'NoWindow' $timeout }
        catch { $failed = $_.Exception.Message -match 'Warm launcher failed' }
        if (-not $failed) { throw "Expected $scenario launch failure." }
    }
    $results = @(Get-ChildItem -LiteralPath (Join-Path $runsRoot 'WarmLaunches') -Directory | ForEach-Object {
        $result = [IO.File]::ReadAllText((Join-Path $_.FullName 'LaunchResult.json')) | ConvertFrom-Json
        if ($result.exitCode -eq 7 -and [IO.File]::ReadAllText((Join-Path $_.FullName 'Launcher.stderr.log')) -notmatch 'expected rejection') { throw 'Missing launcher stderr.' }
        if ($result.exitCode -eq 2 -and -not $result.timedOut) {
            $stderr = [IO.File]::ReadAllText((Join-Path $_.FullName 'Launcher.stderr.log'))
            if ($stderr -notmatch 'expected terminating failure' -or $stderr -match '#< CLIXML') { throw 'Missing plain-text terminating error diagnostic.' }
        }
        $result
    })
    if (@($results | Where-Object { $_.exitCode -eq 0 -and -not $_.timedOut }).Count -ne 2 -or
        @($results | Where-Object { $_.exitCode -eq 2 -and -not $_.timedOut }).Count -ne 1 -or
        @($results | Where-Object { $_.exitCode -eq 7 -and -not $_.timedOut }).Count -ne 1 -or
        @($results | Where-Object timedOut).Count -ne 1) { throw "Wrong exit or timeout evidence: $($results | ConvertTo-Json -Compress)." }

    [void][IO.Directory]::CreateDirectory($captureRoot)
    [IO.File]::WriteAllText((Join-Path $captureRoot 'fake launcher.ps1'), $fixture)
    $hostExe = (Get-Process -Id $PID).Path
    $start = [Diagnostics.ProcessStartInfo]::new($hostExe, "-NoProfile -NonInteractive -File `"$PSCommandPath`" -CapturedRoot `"$captureRoot`"")
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $capture = [Diagnostics.Process]::Start($start)
    try {
        $stdoutTask = $capture.StandardOutput.ReadToEndAsync()
        $stderrTask = $capture.StandardError.ReadToEndAsync()
        if (-not $capture.WaitForExit(10000)) { throw 'The captured native caller process did not exit in time.' }
        $capturedChildId,$capturedChildTime = [IO.File]::ReadAllText((Join-Path $captureRoot 'child.txt')).Split('|')
        $capturedChild = Get-Process -Id ([int]$capturedChildId) -ErrorAction Stop
        if ($capturedChild.StartTime.ToUniversalTime().Ticks -ne [long]$capturedChildTime -or $capturedChild.HasExited) { throw 'The capture child did not survive the launcher.' }
        if (-not $stdoutTask.Wait(1500) -or -not $stderrTask.Wait(1500)) {
            throw "Caller capture has no EOF after PID $($capture.Id) exited while persistent descendant PID $capturedChildId stays alive."
        }
        if ($capture.ExitCode -ne 0 -or $stdoutTask.Result -notmatch 'captured stdout after' -or $stderrTask.Result -notmatch 'captured stderr after') {
            throw "Unexpected native caller capture (exit $($capture.ExitCode)). STDOUT: $($stdoutTask.Result) STDERR: $($stderrTask.Result)"
        }
    }
    finally {
        if (-not $capture.HasExited) { $capture.Kill(); [void]$capture.WaitForExit(3000) }
        $capture.Dispose()
    }
    Write-Output 'Warm launcher handoff PASS: persistent child, caller pipe EOF, Headless Offline arguments, preset bytes, temporary input cleanup, nonzero exit and stderr, bounded timeout.'
}
finally {
    foreach ($childRoot in @($runsRoot, $captureRoot)) {
        $childRecord = Join-Path $childRoot 'child.txt'
        if (Test-Path -LiteralPath $childRecord) {
            $childId,$childTime = [IO.File]::ReadAllText($childRecord).Split('|')
            $child = Get-Process -Id ([int]$childId) -ErrorAction SilentlyContinue
            if ($child -and $child.StartTime.ToUniversalTime().Ticks -eq [long]$childTime) { $child.Kill(); [void]$child.WaitForExit(3000) }
        }
    }
    $target = [IO.Path]::GetFullPath($runsRoot)
    if ([IO.Directory]::GetParent($target).FullName.TrimEnd('\') -eq $temp.TrimEnd('\') -and (Split-Path -Leaf $target) -like 'Harness-Warm-Handoff-*') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
