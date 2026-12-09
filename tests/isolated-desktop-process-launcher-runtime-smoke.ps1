[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$helper = Join-Path $repoRoot 'bin\nonactivatinglauncher\NonActivatingProcessLauncher.exe'
if (-not (Test-Path -LiteralPath $helper -PathType Leaf)) {
    throw "NonActivatingProcessLauncher missing: $helper (run build.bat first)"
}

function ConvertTo-Base64Utf8([string]$Value) {
    if ($null -eq $Value) { $Value = '' }
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Value))
}

if (-not ('HarnessIsolatedDesktopSmoke.Native' -as [type])) {
    Add-Type -Namespace HarnessIsolatedDesktopSmoke -Name Native -MemberDefinition @"
[DllImport("kernel32.dll")]
public static extern uint GetCurrentThreadId();
[DllImport("user32.dll")]
public static extern System.IntPtr GetThreadDesktop(uint threadId);
[DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetUserObjectInformationW", SetLastError = true)]
public static extern bool GetUserObjectInformation(System.IntPtr hObj, int nIndex, System.Text.StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);
[DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenDesktopW", SetLastError = true)]
public static extern System.IntPtr OpenDesktop(string lpszDesktop, uint dwFlags, bool fInherit, uint dwDesiredAccess);
[DllImport("user32.dll", SetLastError = true)]
public static extern bool CloseDesktop(System.IntPtr hDesktop);
"@
}

function Get-CurrentDesktopName {
    $desktop = [HarnessIsolatedDesktopSmoke.Native]::GetThreadDesktop([HarnessIsolatedDesktopSmoke.Native]::GetCurrentThreadId())
    if ($desktop -eq [IntPtr]::Zero) { return '' }
    $needed = 0
    [void][HarnessIsolatedDesktopSmoke.Native]::GetUserObjectInformation($desktop, 2, $null, 0, [ref]$needed)
    if ($needed -le 2) { return '' }
    $sb = New-Object Text.StringBuilder ([Math]::Max(16, [int]($needed / 2)))
    if (-not [HarnessIsolatedDesktopSmoke.Native]::GetUserObjectInformation($desktop, 2, $sb, $needed, [ref]$needed)) { return '' }
    return $sb.ToString()
}

function Wait-ProcessAbsent([int]$ProcessId, [int]$Seconds = 10) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if ($null -eq (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) { return $true }
        Start-Sleep -Milliseconds 100
    }
    return ($null -eq (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue))
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('HarnessIsolatedDesktopSmoke-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
$childScript = Join-Path $tempRoot 'child.ps1'
$childDesktopOut = Join-Path $tempRoot 'child-desktop.txt'
$evidencePath = Join-Path $tempRoot 'launch.json'
$finalEvidencePath = Join-Path $tempRoot 'final.json'
$stdoutPath = Join-Path $tempRoot 'Player.log'
$stderrPath = Join-Path $tempRoot 'Player.stderr.log'
$desktopName = 'RimWorldAutoTestHarness.Smoke.' + $PID + '.' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
$currentDesktop = Get-CurrentDesktopName
$pwsh = (Get-Process -Id $PID).Path
$child = $null
$helperProc = $null
$failureHelperProc = $null
$failureChildPid = 0

$childSource = @'
param([string]$OutputPath)
$ErrorActionPreference = 'Stop'
Add-Type -Namespace HarnessIsolatedDesktopChild -Name Native -MemberDefinition @"
[DllImport("kernel32.dll")]
public static extern uint GetCurrentThreadId();
[DllImport("user32.dll")]
public static extern System.IntPtr GetThreadDesktop(uint threadId);
[DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetUserObjectInformationW", SetLastError = true)]
public static extern bool GetUserObjectInformation(System.IntPtr hObj, int nIndex, System.Text.StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);
"@
$desktop = [HarnessIsolatedDesktopChild.Native]::GetThreadDesktop([HarnessIsolatedDesktopChild.Native]::GetCurrentThreadId())
$needed = 0
[void][HarnessIsolatedDesktopChild.Native]::GetUserObjectInformation($desktop, 2, $null, 0, [ref]$needed)
$sb = New-Object Text.StringBuilder ([Math]::Max(16, [int]($needed / 2)))
if (-not [HarnessIsolatedDesktopChild.Native]::GetUserObjectInformation($desktop, 2, $sb, $needed, [ref]$needed)) {
    throw 'GetUserObjectInformation(UOI_NAME) failed'
}
[IO.File]::WriteAllText($OutputPath, $sb.ToString(), (New-Object Text.UTF8Encoding($false)))
[Console]::Out.WriteLine('isolated-child-stdout')
[Console]::Error.WriteLine('isolated-child-stderr')
Start-Sleep -Seconds 2
'@
[IO.File]::WriteAllText($childScript, $childSource, (New-Object Text.UTF8Encoding($false)))

try {
    # -----------------------------------------------------------------------
    # Happy path: child is really on another Desktop; helper supervises until
    # natural exit; final evidence proves WAIT_OBJECT_0 + CloseDesktop.
    # -----------------------------------------------------------------------
    $childArgs = '-NoProfile -ExecutionPolicy Bypass -File "' + $childScript + '" "' + $childDesktopOut + '"'
    $helperArgs = @(
        '--exe-base64', (ConvertTo-Base64Utf8 $pwsh),
        '--args-base64', (ConvertTo-Base64Utf8 $childArgs),
        '--out-base64', (ConvertTo-Base64Utf8 $evidencePath),
        '--final-out-base64', (ConvertTo-Base64Utf8 $finalEvidencePath),
        '--stdout-base64', (ConvertTo-Base64Utf8 $stdoutPath),
        '--stderr-base64', (ConvertTo-Base64Utf8 $stderrPath),
        '--working-dir-base64', (ConvertTo-Base64Utf8 $tempRoot),
        '--desktop-name-base64', (ConvertTo-Base64Utf8 $desktopName)
    )

    $helperErrorPath = Join-Path $tempRoot 'helper.stderr'
    $helperProc = Start-Process -FilePath $helper -ArgumentList $helperArgs -PassThru -WindowStyle Hidden -RedirectStandardError $helperErrorPath
    $evidenceDeadline = (Get-Date).AddSeconds(30)
    while (-not (Test-Path -LiteralPath $evidencePath -PathType Leaf) -and (Get-Date) -lt $evidenceDeadline) {
        if ($helperProc.HasExited) { break }
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $evidencePath -PathType Leaf)) {
        throw "Launch evidence missing. Helper stderr: $(Get-Content -LiteralPath $helperErrorPath -Raw)"
    }

    $evidence = Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json
    if ([string]$evidence.schemaKind -ne 'HarnessNonActivatingProcessLaunch') { throw 'unexpected evidence schema' }
    if ([int]$evidence.version -ne 1) { throw 'unexpected evidence version' }
    if ($evidence.startupInfoFlags -ne 'STARTF_USESHOWWINDOW|STARTF_USESTDHANDLES') { throw 'redirected startup flags missing' }
    if ($evidence.isolatedDesktop -ne $true) { throw 'isolatedDesktop was not true' }
    if ([string]$evidence.desktopName -ne $desktopName) { throw 'desktopName evidence mismatch' }
    if ([string]$evidence.helperDesktopName -eq $desktopName) { throw 'helper unexpectedly ran on the isolated desktop' }
    if ($evidence.desktopHandleHeldByHelper -ne $true) { throw 'helper did not hold the desktop handle' }
    if ([int]$evidence.desktopCreateWin32Error -ne 0) { throw 'desktop create error was recorded despite success' }
    if ([int]$evidence.pid -le 0) { throw 'invalid child PID' }

    $child = Get-Process -Id ([int]$evidence.pid) -ErrorAction Stop
    $expectedStart = if ($evidence.processStartTimeUtc -is [datetime]) {
        $evidence.processStartTimeUtc.ToUniversalTime()
    } else {
        [DateTime]::Parse([string]$evidence.processStartTimeUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
    }
    $actualStart = $child.StartTime.ToUniversalTime()
    if ([Math]::Abs(($actualStart - $expectedStart).TotalSeconds) -gt 1.0) { throw 'child PID/startTime identity mismatch' }

    $deadline = (Get-Date).AddSeconds(10)
    while (-not (Test-Path -LiteralPath $childDesktopOut -PathType Leaf) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $childDesktopOut -PathType Leaf)) { throw 'child never reported its desktop name' }
    $childDesktop = (Get-Content -LiteralPath $childDesktopOut -Raw).Trim()
    if ($childDesktop -ne $desktopName) { throw "child desktop mismatch: expected=$desktopName actual=$childDesktop" }
    if (-not [string]::IsNullOrWhiteSpace($currentDesktop) -and $childDesktop -eq $currentDesktop) { throw 'child remained on the caller desktop' }
    if ([int]$evidence.foregroundPidBefore -gt 0 -and [int]$evidence.foregroundPidAfterCreate -gt 0 -and
        [int]$evidence.foregroundPidBefore -ne [int]$evidence.foregroundPidAfterCreate) {
        throw "foreground changed during isolated CreateProcess: before=$($evidence.foregroundPidBefore) after=$($evidence.foregroundPidAfterCreate)"
    }
    if ($null -eq (Get-Process -Id $helperProc.Id -ErrorAction SilentlyContinue)) {
        throw 'helper exited while the child was still running'
    }

    if (-not (Wait-ProcessAbsent -ProcessId $child.Id -Seconds 10)) { throw 'happy-path child did not exit naturally' }
    if ((Get-Content -LiteralPath $stdoutPath -Raw).Trim() -ne 'isolated-child-stdout') { throw 'unexpected child stdout' }
    if ((Get-Content -LiteralPath $stderrPath -Raw).Trim() -ne 'isolated-child-stderr') { throw 'unexpected child stderr' }
    $helperProc.WaitForExit(10000)
    if (-not $helperProc.HasExited) { throw 'helper did not exit after happy-path child exit' }
    if ($helperProc.ExitCode -ne 0) { throw "helper happy-path exit code was $($helperProc.ExitCode)" }
    if (-not (Test-Path -LiteralPath $finalEvidencePath -PathType Leaf)) { throw 'final supervisor evidence missing' }

    $final = Get-Content -LiteralPath $finalEvidencePath -Raw | ConvertFrom-Json
    if ([string]$final.schemaKind -ne 'HarnessIsolatedDesktopSupervisorFinal') { throw 'unexpected final evidence schema' }
    if ([int]$final.childPid -ne [int]$evidence.pid) { throw 'final evidence childPid mismatch' }
    if ($final.childExited -ne $true) { throw 'final evidence did not prove childExited' }
    if ([uint32]$final.childWaitResult -ne 0) { throw "child wait result was not WAIT_OBJECT_0: $($final.childWaitResult)" }
    if ([int]$final.childWaitWin32Error -ne 0) { throw 'child wait recorded a Win32 error on happy path' }
    if ($final.childWaitFallbackTerminateUsed -eq $true) { throw 'happy path unexpectedly used wait fallback termination' }
    if ($final.desktopClosed -ne $true) { throw 'final evidence did not prove desktopClosed' }
    if ([int]$final.desktopCloseWin32Error -ne 0) { throw 'desktop close recorded a Win32 error' }

    Write-Host "ISOLATED_DESKTOP_PROCESS_LAUNCHER_RUNTIME_SMOKE_HAPPY_PATH_PASS"
    Write-Host "callerDesktop=$currentDesktop"
    Write-Host "childDesktop=$childDesktop"
    Write-Host "childPid=$($evidence.pid) helperPid=$($helperProc.Id)"
    Write-Host "foregroundBefore=$($evidence.foregroundPidBefore) foregroundAfter=$($evidence.foregroundPidAfterCreate)"

    # -----------------------------------------------------------------------
    # Failure injection: make launch-evidence File.WriteAllText fail AFTER
    # CreateProcessW by passing an existing directory as --out. The helper is
    # still the sole owner because immutable handoff evidence was not committed.
    # It must terminate only its exact native child handle and leave no child or
    # desktop behind.
    # -----------------------------------------------------------------------
    $failurePidPath = Join-Path $tempRoot 'failure-child-pid.txt'
    $failureCompletionPath = Join-Path $tempRoot 'failure-child-completed.txt'
    $failureChildScript = Join-Path $tempRoot 'failure-child.ps1'
    $failureSource = @'
param([string]$PidPath, [string]$CompletionPath)
[IO.File]::WriteAllText($PidPath, [string]$PID, (New-Object Text.UTF8Encoding($false)))
Start-Sleep -Seconds 30
[IO.File]::WriteAllText($CompletionPath, 'completed', (New-Object Text.UTF8Encoding($false)))
'@
    [IO.File]::WriteAllText($failureChildScript, $failureSource, (New-Object Text.UTF8Encoding($false)))
    $failureDesktop = 'RimWorldAutoTestHarness.Smoke.Fail.' + $PID + '.' + [Guid]::NewGuid().ToString('N').Substring(0, 10)
    $failureArgs = '-NoProfile -ExecutionPolicy Bypass -File "' + $failureChildScript + '" "' + $failurePidPath + '" "' + $failureCompletionPath + '"'
    $failureHelperArgs = @(
        '--exe-base64', (ConvertTo-Base64Utf8 $pwsh),
        '--args-base64', (ConvertTo-Base64Utf8 $failureArgs),
        '--out-base64', (ConvertTo-Base64Utf8 $tempRoot),
        '--working-dir-base64', (ConvertTo-Base64Utf8 $tempRoot),
        '--desktop-name-base64', (ConvertTo-Base64Utf8 $failureDesktop)
    )

    $failureHelperProc = Start-Process -FilePath $helper -ArgumentList $failureHelperArgs -PassThru -WindowStyle Hidden
    $failureHelperProc.WaitForExit(15000)
    if (-not $failureHelperProc.HasExited) { throw 'failure-injection helper did not exit' }
    if ($failureHelperProc.ExitCode -eq 0) { throw 'failure-injection helper unexpectedly returned success' }

    if (Test-Path -LiteralPath $failurePidPath -PathType Leaf) {
        $failureChildPid = [int](Get-Content -LiteralPath $failurePidPath -Raw).Trim()
        if (-not (Wait-ProcessAbsent -ProcessId $failureChildPid -Seconds 10)) {
            throw "pre-handoff failure left child alive: pid=$failureChildPid"
        }
    }
    if (Test-Path -LiteralPath $failureCompletionPath -PathType Leaf) {
        throw 'pre-handoff failure child survived long enough to write completion marker'
    }

    $failureDesktopHandle = [HarnessIsolatedDesktopSmoke.Native]::OpenDesktop($failureDesktop, 0, $false, 0x01FF)
    if ($failureDesktopHandle -ne [IntPtr]::Zero) {
        [void][HarnessIsolatedDesktopSmoke.Native]::CloseDesktop($failureDesktopHandle)
        throw "pre-handoff failure left isolated desktop open: $failureDesktop"
    }

    Write-Host "ISOLATED_DESKTOP_PROCESS_LAUNCHER_RUNTIME_SMOKE_PRE_HANDOFF_FAILURE_PASS"
    Write-Host "failureHelperPid=$($failureHelperProc.Id) failureChildPid=$failureChildPid"
    Write-Host "ISOLATED_DESKTOP_PROCESS_LAUNCHER_RUNTIME_SMOKE_PASS"
}
finally {
    if ($null -ne $child) {
        $owned = Get-Process -Id $child.Id -ErrorAction SilentlyContinue
        if ($null -ne $owned) {
            Stop-Process -Id $child.Id -Force -ErrorAction SilentlyContinue
            try { Wait-Process -Id $child.Id -Timeout 5 -ErrorAction SilentlyContinue } catch { }
        }
    }
    if ($failureChildPid -gt 0) {
        $ownedFailure = Get-Process -Id $failureChildPid -ErrorAction SilentlyContinue
        if ($null -ne $ownedFailure) {
            Stop-Process -Id $failureChildPid -Force -ErrorAction SilentlyContinue
            try { Wait-Process -Id $failureChildPid -Timeout 5 -ErrorAction SilentlyContinue } catch { }
        }
    }
    if ($null -ne $helperProc -and -not $helperProc.HasExited) {
        Stop-Process -Id $helperProc.Id -Force -ErrorAction SilentlyContinue
    }
    if ($null -ne $failureHelperProc -and -not $failureHelperProc.HasExited) {
        Stop-Process -Id $failureHelperProc.Id -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
