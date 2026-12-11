[CmdletBinding()]
param(
    [string]$RimWorldPath = $env:RIMWORLD_DIR,
    [string]$Case = "Harness.SelfTest.Basic",
    [string]$Profile = "default",
    [string]$ProfilePath = '',
    [string]$SavePath = '',
    [switch]$DeepSaveProfile,
    [ValidateSet("FullVanilla", "LeanLocal", "Preset")]
    [string]$EnvironmentProfile = "FullVanilla",
    [switch]$All,
    [switch]$BuildHarness,
    [ValidatePattern('^[0-9a-fA-F]{32}$')][string]$BuildStageId,
    [switch]$NoDeploy,
    [switch]$NoAutoExit,
    [string]$AgentToken = '',
    [ValidateSet("Headless", "NoWindow", "Foreground", "HiddenUI", "Hidden", "ParentHwndHidden")]
    [string]$LaunchMode,
    [string]$HiddenHostExe = '',
    [string]$NonActivatingLauncherExe = '',
    [int]$StartupTimeoutSeconds = 240,
    [int]$RunTimeoutSeconds = 900,
    [int]$ExitGraceSeconds = 30,
    [int]$NoProgressTimeoutSeconds = 300,
    [int]$AgentHealthPollSeconds = 10,
    [int]$AgentHealthFailureThreshold = 3,
    [int]$GracefulShutdownSeconds = 15,
    [string]$PresetFile = "",
    [switch]$Offline,
    [string]$WorkshopPath = "",
    [string[]]$ModSource = @(),
    [bool]$AllowLinkedModSource = $true,
    [ValidateRange(0,86400)][int]$PoolWaitSeconds = 120,
    [ValidateSet("", "Standard", "Lightweight")]
    [string]$ExecutionMode = ""
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Text.UTF8Encoding]::new($false)
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'lib/PoolLaunchInputs.ps1')
$effectiveExecutionMode = Resolve-HarnessExecutionMode -RequestedMode $ExecutionMode
$isLightweight = ($effectiveExecutionMode -eq 'Lightweight')
$PSBoundParameters['ExecutionMode'] = $effectiveExecutionMode
if ([string]::IsNullOrWhiteSpace($RimWorldPath)) {
    $resolvedRimWorld = Resolve-HarnessRimWorldPath -RequestedPath $RimWorldPath
    if (-not [string]::IsNullOrWhiteSpace($resolvedRimWorld)) {
        $RimWorldPath = $resolvedRimWorld
        $PSBoundParameters['RimWorldPath'] = $RimWorldPath
    }
}
$profileSelection = Resolve-LauncherProfile $repoRoot $Profile $ProfilePath ($PSBoundParameters.ContainsKey('Profile')) ($PSBoundParameters.ContainsKey('ProfilePath'))
$Profile = $profileSelection.Name
$ProfilePath = $profileSelection.Path
$profileRoot = $profileSelection.Root
if ($AllowLinkedModSource -and $ModSource.Count -gt 0) {
    $ModSource = @(foreach ($source in $ModSource) { Resolve-PoolModSourcePath $source -AllowLinked })
    $PSBoundParameters['ModSource'] = $ModSource
}
if ($PSBoundParameters.ContainsKey('ProfilePath')) { $PSBoundParameters['ProfilePath'] = $ProfilePath }
$profileSave = $PSBoundParameters.ContainsKey('SavePath')
if ($DeepSaveProfile -and !$profileSave) { throw '-DeepSaveProfile requires -SavePath.' }
if ($profileSave -and (!$SavePath -or !$Offline -or $LaunchMode -notin @('NoWindow', 'Foreground') -or $NoAutoExit -or $All -or
    $Case -ne 'Harness.SelfTest.Basic' -or $EnvironmentProfile -ne 'FullVanilla' -or $PresetFile)) {
    throw 'Save profiling requires a .rws path, -Offline, -LaunchMode NoWindow or Foreground, and the default bootstrap case.'
}
if ($MyInvocation.PSCommandPath -ne (Join-Path $PSScriptRoot 'lib/PoolLaunchWorker.ps1')) {
    $workerExit = Invoke-PoolWorker -Parameters $PSBoundParameters -RepoRoot $repoRoot
    exit $workerExit
}

$effectiveLaunchMode = $LaunchMode
if (-not $PSBoundParameters.ContainsKey('LaunchMode')) {
    # 只有已核对的内置纯逻辑用例且运行后自动退出时，才自动关闭渲染。
    $logicCaseIds = @(
        'Harness.SelfTest.Basic',
        'Harness.SelfTest.RuntimeWaits',
        'Harness.SelfTest.Cleanup',
        'Harness.SelfTest.LeanBootstrap',
        'Harness.SelfTest.ExpectedAssertionFail',
        'Harness.SelfTest.ExpectedException',
        'Harness.SelfTest.ExpectedTimeout',
        'Harness.SelfTest.ExpectedSkip',
        'Harness.SelfTest.ExpectedUnsupported'
    )
    $effectiveLaunchMode = if (-not $NoAutoExit -and -not $All -and $Case -in $logicCaseIds) { 'Headless' } else { 'NoWindow' }
}
elseif ($LaunchMode -eq "Hidden") {
    Write-Warning "[Harness Launcher] -LaunchMode Hidden is DEPRECATED: mapping to HiddenUI on the isolated Windows desktop."
    $effectiveLaunchMode = "HiddenUI"
}
elseif ($LaunchMode -eq "ParentHwndHidden") {
    Write-Warning "[Harness Launcher] -LaunchMode ParentHwndHidden is the spike alias; use -LaunchMode HiddenUI."
    $effectiveLaunchMode = "HiddenUI"
}
$isHiddenUi = ($effectiveLaunchMode -eq "HiddenUI")
$isNoWindow = ($effectiveLaunchMode -eq "NoWindow")
$isHeadless = ($effectiveLaunchMode -eq "Headless")
# 日常槽位使用私有 MOD 实文件，由启动钩子在游戏加载前固定加载路径并跳过 Steam 初始化。
$Offline = [Management.Automation.SwitchParameter]::new($true)
. (Join-Path $PSScriptRoot 'lib/LauncherOfflineWorkshop.ps1')
. (Join-Path $PSScriptRoot 'lib/PoolLease.ps1')

$filesystemHelper = Join-Path $PSScriptRoot "lib/LauncherFileSystem.ps1"
if (-not (Test-Path -LiteralPath $filesystemHelper)) {
    throw "Launcher filesystem helper was not found at: $filesystemHelper"
}
. $filesystemHelper
. (Join-Path $PSScriptRoot "lib/LauncherStartPreset.ps1")

$resultHelper = Join-Path $PSScriptRoot "lib/LauncherResult.ps1"
if (-not (Test-Path -LiteralPath $resultHelper)) {
    throw "Launcher result helper was not found at: $resultHelper"
}
. $resultHelper

function Write-Utf8NoBom {
    param(
        [string]$Path,
        [string]$Content
    )

    $encoding = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($Path, $Content, $encoding)
}

function ConvertTo-Base64Utf8 {
    param([string]$Value)
    if ($null -eq $Value) { $Value = '' }
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Value))
}

function Format-PsJsonString {
    param([string]$Value)

    if ($null -eq $Value) {
        return '""'
    }

    $sb = New-Object System.Text.StringBuilder
    $sb.Append('"') | Out-Null
    foreach ($ch in $Value.ToCharArray()) {
        switch ($ch) {
            '"'  { $sb.Append('\"') | Out-Null }
            '\'  { $sb.Append('\\') | Out-Null }
            "`n" { $sb.Append('\n') | Out-Null }
            "`r" { $sb.Append('\r') | Out-Null }
            "`t" { $sb.Append('\t') | Out-Null }
            default {
                $code = [int][char]$ch
                if ($code -lt 0x20) {
                    $sb.Append('\u' + $code.ToString('x4')) | Out-Null
                }
                else {
                    $sb.Append($ch) | Out-Null
                }
            }
        }
    }
    $sb.Append('"') | Out-Null
    return $sb.ToString()
}

function Format-CaseIdsJson {
    param([string[]]$CaseIds)

    if ($null -eq $CaseIds -or $CaseIds.Count -eq 0) {
        return "[]"
    }

    $parts = New-Object System.Collections.ArrayList
    foreach ($id in $CaseIds) {
        $parts.Add((Format-PsJsonString -Value $id)) | Out-Null
    }
    return "[" + ($parts -join ",") + "]"
}

function Write-LauncherError {
    param(
        [string]$RunDirectory,
        [string]$Type,
        [string]$Message,
        [string]$LastHarnessState,
        [string]$CurrentCaseId,
        [switch]$Cleanup,
        [string]$ExitContext
    )

    Assert-HarnessModeStorageOnline $storage
    $gameExit = if ($ExitContext) {
        Get-HarnessGameExitAttribution -RunDirectory $RunDirectory -RunId $runId -Process $process -ExpectedProcessId $launchStages.report.gamePid -ExpectedStartTicks $helperExpectedStart.Ticks -OriginalType $ExitContext -StopRequested:$script:gameStopRequested
    }
    Write-HarnessLaunchFailure $launchStages $Type $Message $LastHarnessState $CurrentCaseId -Cleanup:$Cleanup -GameExit $gameExit
}

function Read-RunState {
    param([string]$Path)

    try {
        Assert-PoolRegularPath $Path
        $share = [IO.FileShare]::Read -bor [IO.FileShare]::Delete
        $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
        try {
            $reader = [IO.StreamReader]::new($stream)
            try { $json = $reader.ReadToEnd() }
            finally { $reader.Dispose() }
        }
        finally { $stream.Dispose() }
        return $json | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        return $null
    }
}

# --- M3-B5B hidden-launch helpers (HiddenUI mode + generic Prefs contract) ---

function Write-HarnessPrefsXml {
    param(
        [string]$ProfileDirectory,
        [string]$TemplatePath,
        [switch]$MuteAudio
    )

    # 在测试 profile 中明确写入窗口尺寸，避免游戏因宽度为零而切换到全屏。
    if ([string]::IsNullOrWhiteSpace($TemplatePath) -or -not (Test-Path -LiteralPath $TemplatePath)) {
        throw "Harness Prefs template not found at: $TemplatePath"
    }
    $configDir = Join-Path $ProfileDirectory "Config"
    New-Item -ItemType Directory -Path $configDir -Force | Out-Null
    $prefsPath = Join-Path $configDir "Prefs.xml"

    $content = Get-Content -LiteralPath $TemplatePath -Raw
    if (Test-Path -LiteralPath $prefsPath) {
        try {
            $existing = Get-Content -LiteralPath $prefsPath -Raw
            if (-not [string]::IsNullOrWhiteSpace($existing)) {
                $content = $existing
            }
        }
        catch {
            # Fall back to the template; existing file is unreadable.
        }
    }

    # 所有测试实例共用窗口设置，后台实例额外写入总音量。
    $contractFields = [ordered]@{
        screenWidth = '1280'
        screenHeight = '720'
        fullscreen = 'false'
        runInBackground = 'true'
    }
    if ($MuteAudio) { $contractFields['volumeMaster'] = '0' }
    foreach ($field in $contractFields.Keys) {
        $pattern = '<' + $field + '>.*?</' + $field + '>'
        $replacement = '<' + $field + '>' + $contractFields[$field] + '</' + $field + '>'
        if ($content -match $pattern) {
            $content = [regex]::Replace($content, $pattern, $replacement)
        }
        else {
            $content = $content -replace '</PrefsData>', ("  " + $replacement + "`n</PrefsData>")
        }
    }

    # Preserve language: mirror RimWorld's SystemLanguageFolderName logic when
    # the file has no langFolderName yet (a template without it would fall
    # back to English). The MAP pilot requires ChineseSimplified on zh systems.
    if ($content -notmatch '<langFolderName>') {
        $langFolder = "English"
        $culture = [Globalization.CultureInfo]::CurrentUICulture.Name
        if ($culture -like "zh*") { $langFolder = "ChineseSimplified" }
        elseif ($culture -like "ja*") { $langFolder = "Japanese" }
        elseif ($culture -like "ko*") { $langFolder = "Korean" }
        elseif ($culture -like "de*") { $langFolder = "German" }
        elseif ($culture -like "fr*") { $langFolder = "French" }
        elseif ($culture -like "es*") { $langFolder = "Spanish" }
        elseif ($culture -like "ru*") { $langFolder = "Russian" }
        elseif ($culture -like "pt*") { $langFolder = "Portuguese" }
        elseif ($culture -like "it*") { $langFolder = "Italian" }
        elseif ($culture -like "pl*") { $langFolder = "Polish" }
        elseif ($culture -like "nl*") { $langFolder = "Dutch" }
        $content = $content -replace '</PrefsData>', ("  <langFolderName>" + $langFolder + "</langFolderName>`n</PrefsData>")
    }

    Write-Utf8NoBom -Path $prefsPath -Content $content
    Write-Host "[Harness Launcher] Harness profile Prefs contract ensured: $prefsPath"
}

function Start-HiddenHost {
    param(
        [string]$HiddenHostExe,
        [string]$IdentityPath,
        [string]$DiagnosticsPath,
        [string]$WatchPidFile,
        [string]$WatchIdentityFile,
        [string]$StopFile,
        [int]$IntervalMs
    )

    if (-not (Test-Path -LiteralPath $HiddenHostExe)) {
        throw "HiddenWindowHost executable was not found at: $HiddenHostExe"
    }

    $arguments = @(
        "-Out=`"$IdentityPath`"",
        "-Diagnostics=`"$DiagnosticsPath`"",
        "-WatchPidFile=`"$WatchPidFile`"",
        "-WatchIdentityFile=`"$WatchIdentityFile`"",
        "-StopFile=`"$StopFile`"",
        "-IntervalMs=$IntervalMs"
    ) -join " "

    $hostProc = Start-Process -FilePath $HiddenHostExe -ArgumentList $arguments -PassThru -WindowStyle Hidden
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Test-Path -LiteralPath $IdentityPath) -and (Get-Date) -lt $deadline) {
        if ($hostProc.HasExited) {
            throw "HiddenWindowHost exited early with code $($hostProc.ExitCode)."
        }
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $IdentityPath)) {
        throw "HiddenWindowHost did not write its identity file within 15s."
    }

    $identity = Get-Content -LiteralPath $IdentityPath -Raw | ConvertFrom-Json
    if ($identity.pid -le 0 -or $identity.hwnd -le 0) {
        throw "HiddenWindowHost identity is invalid: $($identity | ConvertTo-Json -Compress)"
    }
    Write-Host "[Harness Launcher] Hidden host ready: pid=$($identity.pid) hwnd=0x$([Convert]::ToString([int64]$identity.hwnd, 16))"
    return $identity
}

function Test-WatchedProcessAbsent {
    param(
        [int]$WatchedPid,
        [string]$WatchedStartTimeUtc
    )
    # Returns "ABSENT" (safe to stop the host), "ALIVE" (the original watched
    # process is confirmed running), or "UNCERTAIN" (absence cannot be proven).
    # UNCERTAIN is fail-closed: the host must not be force-killed while the
    # embedded game might still be running.
    if ($WatchedPid -le 0) {
        return "ABSENT"
    }
    $proc = Get-Process -Id $WatchedPid -ErrorAction SilentlyContinue
    if ($null -eq $proc) {
        return "ABSENT"
    }
    if ([string]::IsNullOrWhiteSpace($WatchedStartTimeUtc)) {
        return "UNCERTAIN"
    }
    $expectedStart = [DateTime]::MinValue
    try {
        $expectedStart = [DateTime]::Parse(
            $WatchedStartTimeUtc,
            [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
    }
    catch {
        return "UNCERTAIN"
    }
    $actualStart = [DateTime]::MinValue
    try {
        $actualStart = $proc.StartTime.ToUniversalTime()
    }
    catch {
        return "UNCERTAIN"
    }
    $difference = [Math]::Abs(($actualStart - $expectedStart).TotalSeconds)
    if ($actualStart.Ticks -ne $expectedStart.Ticks -or $null -eq $lease -or $null -eq $lease.Job -or
        -not $lease.Job.ContainsProcess($proc) -or $proc.Path -ne (Join-Path $lease.GameRoot 'RimWorld.exe')) {
        # PID reused by an unrelated process: the ORIGINAL watched process is
        # gone, so stopping the host cannot destroy the embedded game.
        return "ABSENT"
    }
    return "ALIVE"
}

function Stop-HiddenHost {
    param(
        [int]$HostPid,
        [string]$HostStartTimeUtc,
        [string]$StopFile,
        [int]$WatchedPid = 0,
        [string]$WatchedStartTimeUtc = ''
    )

    if ($HostPid -le 0) {
        return
    }

    $script:lastHostStopRefusal = $null

    # ------------------------------------------------------------------
    # Phase 1 (M3-B5B cooperative-stop race closure): BEFORE sending any
    # cooperative stop signal, prove the ORIGINAL watched RimWorld is
    # absent. ALIVE and UNCERTAIN both refuse immediately and the stop
    # file is NEVER written. The launcher must not signal a cooperative
    # stop while the embedded game may still be running, and it must not
    # depend on the host having loaded the watch identity yet.
    #
    # Note on "WatchedPid <= 0": the launcher KNOWS whether Start-Process
    # ever succeeded. If it never did ($process is null), there is no
    # original RimWorld process at all, so ABSENT is a safe, informed
    # judgment here. The host (which cannot know) treats an unloaded
    # identity as UNCERTAIN and fails closed; the launcher's stronger
    # knowledge makes this ABSENT instead of UNCERTAIN.
    # ------------------------------------------------------------------
    $watchedState = Test-WatchedProcessAbsent -WatchedPid $WatchedPid -WatchedStartTimeUtc $WatchedStartTimeUtc
    if ($watchedState -eq "ALIVE") {
        $script:lastHostStopRefusal = "HOST_STOP_REFUSED_RIMWORLD_STILL_ALIVE"
        Write-Warning "[Harness Launcher] HOST_STOP_REFUSED_RIMWORLD_STILL_ALIVE: watched RimWorld (PID $WatchedPid, startTime $WatchedStartTimeUtc) is still alive; cooperative stop signal NOT sent to hidden host PID $HostPid."
        throw "HOST_STOP_REFUSED_RIMWORLD_STILL_ALIVE: watched RimWorld PID $WatchedPid is still alive; hidden host PID $HostPid must not receive a cooperative stop while the embedded game runs."
    }
    if ($watchedState -eq "UNCERTAIN") {
        $script:lastHostStopRefusal = "HOST_STOP_REFUSED_RIMWORLD_IDENTITY_UNCERTAIN"
        Write-Warning "[Harness Launcher] HOST_STOP_REFUSED_RIMWORLD_IDENTITY_UNCERTAIN: cannot prove the original watched RimWorld (PID $WatchedPid) has ended; cooperative stop signal NOT sent to hidden host PID $HostPid."
        throw "HOST_STOP_REFUSED_RIMWORLD_IDENTITY_UNCERTAIN: watched RimWorld identity for PID $WatchedPid cannot be verified; hidden host PID $HostPid must not receive a cooperative stop."
    }

    # ------------------------------------------------------------------
    # Phase 2: only the ABSENT state reaches here. Send the cooperative
    # stop signal and wait for the host to exit by itself (bounded).
    # ------------------------------------------------------------------
    if (-not [string]::IsNullOrWhiteSpace($StopFile)) {
        try {
            Write-Utf8NoBom -Path $StopFile -Content "stop"
        }
        catch {
            # Fall through to ownership-checked stop below.
        }
    }

    $exitObserved = $false
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline) {
        if ($null -eq (Get-Process -Id $HostPid -ErrorAction SilentlyContinue)) {
            $exitObserved = $true
            break
        }
        Start-Sleep -Milliseconds 250
    }

    if ($exitObserved) {
        Write-Host "[Harness Launcher] Hidden host exited cleanly: pid=$HostPid"
    }
    else {
        $hostProc = Get-Process -Id $HostPid -ErrorAction SilentlyContinue
        if ($null -ne $hostProc) {
            # --- Phase 3: force fallback (M3-B5B merge-safety) ------------
            # BEFORE any host force kill: (1) re-prove the ORIGINAL watched
            # RimWorld is still absent (second absence check, not a stale
            # first one), and (2) prove Host ownership (PID + start time).
            # The host itself is fail-closed (it refuses cooperative stop
            # while its watched process is alive or uncertain). The launcher
            # must never bypass that by force-killing the host while the
            # embedded game might still be running: that would destroy the
            # Unity child and corrupt the live game.
            # Safety > cleanup completeness.
            $watchedState = Test-WatchedProcessAbsent -WatchedPid $WatchedPid -WatchedStartTimeUtc $WatchedStartTimeUtc
            if ($watchedState -eq "ALIVE") {
                $script:lastHostStopRefusal = "HOST_FORCE_REFUSED_RIMWORLD_STILL_ALIVE"
                Write-Warning "[Harness Launcher] HOST_FORCE_REFUSED_RIMWORLD_STILL_ALIVE: watched RimWorld (PID $WatchedPid, startTime $WatchedStartTimeUtc) is still alive; refusing to force-kill hidden host PID $HostPid."
                throw "HOST_FORCE_REFUSED_RIMWORLD_STILL_ALIVE: watched RimWorld PID $WatchedPid is still alive; hidden host PID $HostPid must not be force-killed while the embedded game runs."
            }
            if ($watchedState -eq "UNCERTAIN") {
                $script:lastHostStopRefusal = "HOST_FORCE_REFUSED_RIMWORLD_IDENTITY_UNCERTAIN"
                Write-Warning "[Harness Launcher] HOST_FORCE_REFUSED_RIMWORLD_IDENTITY_UNCERTAIN: cannot prove the original watched RimWorld (PID $WatchedPid) has ended; refusing to force-kill hidden host PID $HostPid."
                throw "HOST_FORCE_REFUSED_RIMWORLD_IDENTITY_UNCERTAIN: watched RimWorld identity for PID $WatchedPid cannot be verified; hidden host PID $HostPid must not be force-killed."
            }

            # Only the ABSENT result reaches here: the original RimWorld is
            # confirmed gone (again). The host force path still requires its
            # own ownership proof (PID + start time match) before Stop-Process.
            if ([string]::IsNullOrWhiteSpace($HostStartTimeUtc)) {
                $script:lastHostStopRefusal = "HOST_FORCE_REFUSED_HOST_IDENTITY_UNKNOWN"
                throw "Hidden host ownership check refused: no process start time recorded for PID $HostPid; refusing force kill (fail-closed)."
            }
            $expectedStart = [DateTime]::Parse(
                $HostStartTimeUtc,
                [Globalization.CultureInfo]::InvariantCulture,
                [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
            $actualStart = $hostProc.StartTime.ToUniversalTime()
            $diff = [Math]::Abs(($actualStart - $expectedStart).TotalSeconds)
            if ($diff -gt 1.0) {
                $script:lastHostStopRefusal = "HOST_FORCE_REFUSED_HOST_IDENTITY_MISMATCH"
                throw "Hidden host ownership verification failed; refusing to stop PID $HostPid (start time mismatch)."
            }
            Stop-Process -Id $HostPid -Force -ErrorAction SilentlyContinue
            Write-Host "[Harness Launcher] Hidden host force-stopped (RimWorld absent + host ownership verified): pid=$HostPid"
        }
    }

    if ($null -ne (Get-Process -Id $HostPid -ErrorAction SilentlyContinue)) {
        throw "Hidden host cleanup failed: PID $HostPid still alive."
    }
}

function Stop-HiddenHostIfAny {
    if ($hiddenHostPid -le 0) {
        return
    }
    $watchedProcessId = 0
    if ($null -ne $process) { $watchedProcessId = $process.Id }
    try {
        Stop-HiddenHost -HostPid $hiddenHostPid -HostStartTimeUtc $hiddenHostStartTimeUtc -StopFile $hiddenHostStopFile -WatchedPid $watchedProcessId -WatchedStartTimeUtc $processStartTimeUtc
    }
    catch {
        $cleanupMessage = "Hidden host cleanup failed: $($_.Exception.Message)"
        $cleanupType = "HOST_CLEANUP_FAILED"
        if ($script:lastHostStopRefusal -in @("HOST_STOP_REFUSED_RIMWORLD_STILL_ALIVE", "HOST_FORCE_REFUSED_RIMWORLD_STILL_ALIVE")) {
            $cleanupType = "HOST_CLEANUP_BLOCKED_BY_LIVE_RIMWORLD"
        }
        elseif ($script:lastHostStopRefusal -in @("HOST_STOP_REFUSED_RIMWORLD_IDENTITY_UNCERTAIN", "HOST_FORCE_REFUSED_RIMWORLD_IDENTITY_UNCERTAIN")) {
            $cleanupType = "HOST_CLEANUP_BLOCKED_RIMWORLD_IDENTITY_UNCERTAIN"
        }
        Write-Warning "[Harness Launcher] $cleanupMessage"
        try {
            Write-LauncherError -RunDirectory $runDirectory -Type $cleanupType -Message $cleanupMessage -LastHarnessState $lastState -CurrentCaseId $currentCaseId -Cleanup
        }
        catch {
            # Best effort; the primary error must not be masked.
        }
        $script:hostCleanupFailed = $true
        $script:hostCleanupBlockedByLiveRimWorld = ($cleanupType -eq "HOST_CLEANUP_BLOCKED_BY_LIVE_RIMWORLD")
    }
}

# M3-B5B isolated-desktop supervisor cleanup: the supervisor exits by itself
# once the watched RimWorld child exits (WaitForSingleObject -> CloseDesktop ->
# final evidence). The launcher NEVER force-kills the supervisor while the
# child may be alive; if the supervisor is still running while RimWorld is
# alive that is the CORRECT fail-closed state (the desktop handle must stay
# open). This helper only verifies the bounded post-exit lifecycle: RimWorld
# gone -> supervisor exits within the bound -> final evidence recorded.
function Verify-SupervisorCleanup {
    if ($hiddenUiSupervisorPid -le 0) {
        return
    }
    if ($null -ne $process -and $null -ne (Get-Process -Id $process.Id -ErrorAction SilentlyContinue)) {
        # Child still alive: supervisor must still be alive (fail-closed).
        if ($null -eq (Get-Process -Id $hiddenUiSupervisorPid -ErrorAction SilentlyContinue)) {
            $msg = "Isolated desktop supervisor exited while RimWorld was still alive (infrastructure failure)."
            Write-Warning "[Harness Launcher] $msg"
            Write-LauncherError -RunDirectory $runDirectory -Type "SUPERVISOR_EXITED_WHILE_RIMWORLD_ALIVE" -Message $msg -LastHarnessState $lastState -CurrentCaseId $currentCaseId -Cleanup
            $script:hostCleanupFailed = $true
        }
        return
    }
    # RimWorld is gone: bounded wait for the supervisor to exit.
    $supervisorDeadline = (Get-Date).AddSeconds(20)
    while ($null -ne (Get-Process -Id $hiddenUiSupervisorPid -ErrorAction SilentlyContinue) -and (Get-Date) -lt $supervisorDeadline) {
        Start-Sleep -Milliseconds 200
    }
    $supervisorGone = $null -eq (Get-Process -Id $hiddenUiSupervisorPid -ErrorAction SilentlyContinue)
    if (-not $supervisorGone) {
        Write-Warning "[Harness Launcher] Isolated desktop supervisor did not exit within 20s after RimWorld exit (cleanup failure)."
        Write-LauncherError -RunDirectory $runDirectory -Type "SUPERVISOR_CLEANUP_FAILED" -Message "supervisor PID $hiddenUiSupervisorPid still alive after RimWorld exit" -LastHarnessState $lastState -CurrentCaseId $currentCaseId -Cleanup
        $script:hostCleanupFailed = $true
    }
    elseif (-not [string]::IsNullOrWhiteSpace($hiddenUiSupervisorFinalEvidencePath) -and (Test-Path -LiteralPath $hiddenUiSupervisorFinalEvidencePath -PathType Leaf)) {
        try {
            $finalEv = Get-Content -LiteralPath $hiddenUiSupervisorFinalEvidencePath -Raw | ConvertFrom-Json
            if ([string]$finalEv.schemaKind -ne 'HarnessIsolatedDesktopSupervisorFinal' -or
                [int]$finalEv.childPid -ne $process.Id -or
                $finalEv.childExited -ne $true -or
                $finalEv.desktopClosed -ne $true) {
                Write-Warning "[Harness Launcher] Isolated desktop supervisor final evidence is invalid: $($finalEv | ConvertTo-Json -Compress)"
                Write-LauncherError -RunDirectory $runDirectory -Type "SUPERVISOR_FINAL_EVIDENCE_INVALID" -Message "final evidence invalid" -LastHarnessState $lastState -CurrentCaseId $currentCaseId -Cleanup
                $script:hostCleanupFailed = $true
            }
        }
        catch {
            Write-Warning "[Harness Launcher] Isolated desktop supervisor final evidence could not be read."
            $script:hostCleanupFailed = $true
        }
    }
    elseif (-not [string]::IsNullOrWhiteSpace($hiddenUiSupervisorFinalEvidencePath)) {
        Write-Warning "[Harness Launcher] Isolated desktop supervisor final evidence missing after supervisor exit."
        Write-LauncherError -RunDirectory $runDirectory -Type "SUPERVISOR_FINAL_EVIDENCE_MISSING" -Message "final evidence missing" -LastHarnessState $lastState -CurrentCaseId $currentCaseId -Cleanup
        $script:hostCleanupFailed = $true
    }
}

# --- Watchdog failure evidence --------------------------------------------
# Written on EVERY termination path (PASS/FAIL/TIMEOUT/TAINTED/UNRESPONSIVE/
# STALLED/NO PROGRESS/PROCESS EXIT/FORCE FALLBACK). A more severe failure must
# never produce less evidence. Never contains the raw token.
function New-WatchdogEvidencePayload {
    $procId = 0
    if ($null -ne $process) { $procId = $process.Id }
    $classification = "HEALTHY"
    if ($null -ne $launcherFailure) {
        $classification = [string]$script:agentHealthLastFailureKind
        if ([string]::IsNullOrWhiteSpace($classification)) { $classification = "HARNESS_FAILURE" }
    }
    elseif (-not [string]::IsNullOrWhiteSpace($script:agentHealthLastFailureKind)) {
        # Transient (sub-threshold) failures are recorded, never hidden,
        # but a run without a fatal classification stays HEALTHY.
        $classification = "HEALTHY_TRANSIENT_" + $script:agentHealthLastFailureKind
    }
    return [ordered]@{
        schemaKind = "AgentHealthWatchdogEvidence"
        version = 1
        runId = $runId
        launchMode = $effectiveLaunchMode
        processId = $procId
        processStartTimeUtc = $processStartTimeUtc
        agentTokenHash = (Get-AgentTokenHash $AgentToken)
        pollCount = $agentHealthPollCount
        responseCount = $agentHealthResponseCount
        failureCount = $agentHealthFailures
        classification = $classification
        lastFailureKind = $script:agentHealthLastFailureKind
        lastHeartbeatAtUtc = $script:agentHealthLastHeartbeat
        lastHealthyAtUtc = $script:agentHealthLastHealthyAtUtc
        firstGameTick = $script:agentHealthFirstTick
        lastGameTick = $script:agentHealthLastTick
        pausedObservations = $script:agentHealthPausedObservations
        pausedObserved = $script:agentHealthPausedObserved
        lastPausedAtUtc = $script:agentHealthLastPausedAtUtc
        runStateNoProgressObserved = $null -ne $launcherFailure -and $launcherFailure -like "*No progress*"
        finalProcessAlive = $null -ne (Get-Process -Id $procId -ErrorAction SilentlyContinue)
        hostCleanupFailed = [bool]$script:hostCleanupFailed
        hostCleanupBlockedByLiveRimWorld = [bool]$script:hostCleanupBlockedByLiveRimWorld
        forceFallbackUsed = [bool]$script:rimForceFallbackUsed
    }
}

function Write-WatchdogEvidence {
    if ($script:watchdogEvidenceWritten) {
        return
    }
    $script:watchdogEvidenceWritten = $true
    if ([string]::IsNullOrWhiteSpace($AgentToken)) {
        return
    }
    if ([string]::IsNullOrWhiteSpace($runDirectory) -or -not (Test-Path -LiteralPath $runDirectory -PathType Container)) {
        return
    }
    try {
        $watchdogEvidence = New-WatchdogEvidencePayload
        Write-Utf8NoBom -Path (Join-Path $runDirectory "AgentHealthWatchdog.json") -Content ($watchdogEvidence | ConvertTo-Json -Depth 6)
        Write-Host "[Harness Launcher] AgentHealthWatchdog.json written (classification=$($watchdogEvidence.classification))"
    }
    catch {
        Write-Host "[Harness Launcher] Could not write AgentHealthWatchdog.json: $($_.Exception.Message)"
    }
}

# M3-B5B merge-safety: the intermediate evidence above is written when the
# main run loop ends, but post-completion shutdown / force fallback / host
# cleanup happen afterwards. The FINAL evidence is finalized only after all of
# that has completed, so the recorded finalProcessAlive / shutdown mode / force
# result / host cleanup result reflect the true end state of the script.
function Write-WatchdogEvidenceFinal {
    if ([string]::IsNullOrWhiteSpace($AgentToken)) {
        return
    }
    if ([string]::IsNullOrWhiteSpace($runDirectory) -or -not (Test-Path -LiteralPath $runDirectory -PathType Container)) {
        return
    }
    try {
        $evidencePath = Join-Path $runDirectory "AgentHealthWatchdog.json"
        $finalPayload = New-WatchdogEvidencePayload
        $finalPayload['finalizedAtUtc'] = [DateTime]::UtcNow.ToString("o")
        $finalPayload['shutdownMode'] = if ([string]::IsNullOrWhiteSpace($launcherFailure)) { "POST_COMPLETION" } else { "FAILURE_PATH" }
        $finalPayload['hostCleanupBlockedReason'] = if ($script:hostCleanupBlockedByLiveRimWorld) { "HOST_CLEANUP_BLOCKED_BY_LIVE_RIMWORLD" } elseif ($script:hostCleanupFailed) { "HOST_CLEANUP_FAILED" } else { $null }
        Write-Utf8NoBom -Path $evidencePath -Content ($finalPayload | ConvertTo-Json -Depth 6)
        Write-Host "[Harness Launcher] AgentHealthWatchdog.json finalized (finalProcessAlive=$($finalPayload.finalProcessAlive) forceFallbackUsed=$($finalPayload.forceFallbackUsed))"
    }
    catch {
        Write-Host "[Harness Launcher] Could not finalize AgentHealthWatchdog.json: $($_.Exception.Message)"
    }
}

function Assert-HarnessOwnership {
    param(
        [int]$ProcessId,
        [string]$ExpectedStartTimeUtc,
        [string]$Context
    )

    if ($ProcessId -le 0) {
        throw "Ownership check refused: no PID recorded for $Context."
    }

    $proc = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $proc) {
        return $false
    }

    if ([string]::IsNullOrWhiteSpace($ExpectedStartTimeUtc)) {
        throw "Ownership check refused: no process start time recorded for $Context."
    }

    $expectedText = [string]$ExpectedStartTimeUtc
    if ($ExpectedStartTimeUtc -is [datetime]) {
        $expectedText = ([datetime]$ExpectedStartTimeUtc).ToString("o")
    }

    $expectedStart = [DateTime]::MinValue
    try {
        $expectedStart = [DateTime]::Parse(
            $expectedText,
            [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
    }
    catch {
        throw "Ownership check refused: unparseable process start time '$expectedText' for $Context."
    }

    $actualStart = [DateTime]::MinValue
    try {
        $actualStart = $proc.StartTime.ToUniversalTime()
    }
    catch {
        throw "Ownership check refused: process $ProcessId ($Context) cannot be inspected; refusing to terminate."
    }

    $difference = [Math]::Abs(($actualStart - $expectedStart).TotalSeconds)
    if ($difference -gt 1.0) {
        Write-Warning "Ownership check failed: PID $ProcessId ($Context) start time $($actualStart.ToString('o')) does not match recorded $($expectedStart.ToString('o')) (difference ${difference}s). Refusing to touch the process."
        return $false
    }

    return $true
}

function Request-GracefulShutdown {
    param(
        [int]$ProcessId,
        [string]$RunDirectory,
        [string]$AgentToken,
        [int]$WaitSeconds
    )

    if ([string]::IsNullOrWhiteSpace($AgentToken)) {
        return [pscustomobject]@{ requested = $false; acknowledged = $false; reason = "NoAgentToken" }
    }

    $controllerPath = Join-Path $runTools "controller\RimWorldAutoTestHarness.Controller.exe"
    if (-not (Test-Path -LiteralPath $controllerPath -PathType Leaf)) {
        return [pscustomobject]@{ requested = $false; acknowledged = $false; reason = "ControllerMissing" }
    }

    try {
        $response = Invoke-HarnessAgentCommand -ControllerPath $controllerPath -RunDirectory $RunDirectory -ProcessId $ProcessId -Command 'game.shutdown' -TimeoutSeconds 20
        $acknowledged = $response.success -eq $true -and $response.result.shutdownRequested -eq $true
        Write-Host "[Harness Launcher] Graceful shutdown request: acknowledged=$acknowledged"
        return [pscustomobject]@{ requested = $true; acknowledged = $acknowledged; reason = "Requested" }
    }
    catch {
        Write-Host "[Harness Launcher] Graceful shutdown request failed (agent may already be exiting): $($_.Exception.Message)"
        return [pscustomobject]@{ requested = $true; acknowledged = $false; reason = "RequestFailed" }
    }
}

function Stop-HarnessOwnedProcess {
    param(
        [int]$ProcessId,
        [string]$ExpectedStartTimeUtc,
        [string]$Context,
        [int]$GraceSeconds = 20,
        [switch]$SkipGraceful,
        [string]$RunDirectory = '',
        [string]$AgentToken = '',
        [int]$GracefulWaitSeconds = 15
    )

    $owned = Assert-HarnessOwnership -ProcessId $ProcessId -ExpectedStartTimeUtc $ExpectedStartTimeUtc -Context $Context
    if (-not $owned) {
        Write-Host "[Harness Launcher] ${Context}: process not owned by this run; skipped termination."
        return $false
    }
    $script:gameStopRequested = $true

    # 先通过 Runtime Agent 请求主线程关闭；两种退出等待互斥，强杀前仍须复核归属。
    if (-not $SkipGraceful -and -not [string]::IsNullOrWhiteSpace($AgentToken)) {
        $grace = Request-GracefulShutdown -ProcessId $ProcessId -RunDirectory $RunDirectory -AgentToken $AgentToken -WaitSeconds $GracefulWaitSeconds
        $graceStarted = Get-Date
        while ($null -ne (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) {
            if (((Get-Date) - $graceStarted).TotalSeconds -gt $GracefulWaitSeconds) {
                break
            }
            Start-Sleep -Milliseconds 250
        }
    }
    else {
        $graceStarted = Get-Date
        while ($null -ne (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) {
            if (((Get-Date) - $graceStarted).TotalSeconds -gt $GraceSeconds) {
                break
            }
            Start-Sleep -Milliseconds 250
        }
    }

    if ($null -eq (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) {
        return $true
    }

    # Force fallback: re-verify ownership IMMEDIATELY before the force kill.
    # The initial ownership proof may be seconds old (graceful wait elapsed);
    # a PID could have been reused in between. Refuse force on mismatch.
    $forceOwned = Assert-HarnessOwnership -ProcessId $ProcessId -ExpectedStartTimeUtc $ExpectedStartTimeUtc -Context "$Context-force-recheck"
    if (-not $forceOwned) {
        Write-Warning "[Harness Launcher] ${Context}: ownership re-check failed immediately before force termination; refusing force kill."
        return $false
    }

    $script:rimForceFallbackUsed = $true
    Stop-Process -Id $ProcessId -Force -ErrorAction SilentlyContinue
    $verifyStart = Get-Date
    while ($null -ne (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) {
        if (((Get-Date) - $verifyStart).TotalSeconds -gt 15) {
            Write-Warning "Process $ProcessId ($Context) still alive after forced termination."
            return $false
        }
        Start-Sleep -Milliseconds 200
    }

    return $true
}

function Get-AgentTokenHash {
    param([string]$Token)
    if ([string]::IsNullOrEmpty($Token)) { return $null }
    # Bounded arithmetic: a raw `$hash * 31 + char` loop overflows to a double
    # for long tokens (int32 overflow promotes to double in PowerShell, and
    # double.ToString("x8") throws). Using int64 + modulo 2^31-1 keeps every
    # intermediate value far below int64 max, so the type never degrades.
    $hash = [long]17
    foreach ($ch in $Token.ToCharArray()) {
        $hash = ($hash * 31 + [int][char]$ch) % 2147483647
    }
    return (('{0:x8}' -f $hash))
}

function Get-OptionalProp {
    param(
        [object]$Object,
        [string]$Name
    )
    # StrictMode-safe optional-field access. The Agent protocol serializes
    # bool/int defaults with EmitDefaultValue=false, so fields such as
    # runtimeTainted, paused or gameTick==0 are ABSENT from the JSON rather
    # than explicit false/0. Accessing a missing property on a parsed JSON
    # object throws under Set-StrictMode 2.0; this helper returns $null.
    if ($null -eq $Object) {
        return $null
    }
    $prop = $Object.PSObject.Properties[$Name]
    if ($null -eq $prop) {
        return $null
    }
    return $prop.Value
}

function Test-AgentHealth {
    param(
        [int]$ProcessId,
        [string]$RunDirectory,
        [string]$AgentToken
    )

    $controllerPath = Join-Path $runTools "controller\RimWorldAutoTestHarness.Controller.exe"

    $script:agentHealthPollCount++
    $status = $null
    try {
        $status = Invoke-HarnessAgentCommand -ControllerPath $controllerPath -RunDirectory $RunDirectory -ProcessId $ProcessId -Command 'runtime.status' -TimeoutSeconds 15
    }
    catch {
        $status = $null
    }

    if ($null -eq $status -or $status.success -ne $true) {
        $script:agentHealthFailures++
        # Honest classification: the transport and the main thread share one
        # failure domain today — runtime.status itself executes on the main
        # thread, so a hung main thread looks like an agent timeout. They
        # cannot be separated without a worker-side heartbeat surface.
        $script:agentHealthLastFailureKind = "RUNTIME_AGENT_OR_MAIN_THREAD_UNRESPONSIVE"
        if ($script:agentHealthFailures -ge $AgentHealthFailureThreshold) {
            return [pscustomobject]@{
                type = "RUNTIME_AGENT_OR_MAIN_THREAD_UNRESPONSIVE"
                message = "Runtime Agent did not respond to $script:agentHealthFailures consecutive runtime.status polls (threshold $AgentHealthFailureThreshold)."
            }
        }
        return $null
    }

    $script:agentHealthFailures = 0
    $script:agentHealthResponseCount++
    $result = $status.result
    $script:agentHealthLastHealthyAtUtc = [DateTime]::UtcNow.ToString("o")

    if ((Get-OptionalProp $result 'runtimeTainted') -eq $true) {
        return [pscustomobject]@{
            type = "RUNTIME_TAINTED"
            message = "Runtime Agent reports RuntimeTainted=true (RequiresFreshProcess); fail closed."
        }
    }

    # A successful runtime.status response proves the main thread executed the
    # command. There is no independent main-thread watchdog; the only honest
    # timeout classification is the combined one above.
    $currentTick = [long](Get-OptionalProp $result 'gameTick')
    $isPaused = (Get-OptionalProp $result 'paused') -eq $true
    if ($isPaused) {
        # GAME_PAUSED_VALID: pausing legitimately freezes the game tick. The
        # stalled counter must reset here so pre-pause accumulated stall
        # evidence never carries over into the unpaused state, and a paused
        # game can never be misclassified as GAME_TICK_STALLED.
        $script:agentHealthStalledPolls = 0
        $script:agentHealthPausedObserved = $true
        $script:agentHealthPausedObservations++
        $script:agentHealthLastPausedAtUtc = [DateTime]::UtcNow.ToString("o")
    }
    elseif ($null -ne $script:agentHealthLastTick) {
        if ($currentTick -eq $script:agentHealthLastTick) {
            $script:agentHealthStalledPolls++
            if ($script:agentHealthStalledPolls -ge $AgentHealthFailureThreshold) {
                return [pscustomobject]@{
                    type = "GAME_TICK_STALLED"
                    message = "Game tick did not advance across $script:agentHealthStalledPolls polls while not paused (tick=$currentTick)."
                }
            }
        }
        else {
            $script:agentHealthStalledPolls = 0
        }
    }
    $script:agentHealthLastTick = $currentTick
    if ($null -eq $script:agentHealthFirstTick) { $script:agentHealthFirstTick = $currentTick }
    $script:agentHealthLastHeartbeat = [string](Get-OptionalProp $result 'lastHeartbeatAtUtc')

    return $null
}

$requestedEnvironment = if ($PSBoundParameters.ContainsKey('EnvironmentProfile')) { $EnvironmentProfile } else { '' }
$selection = Resolve-LauncherStartEnvironment $requestedEnvironment 'FullVanilla' $PresetFile ($PSBoundParameters.ContainsKey('PresetFile'))
$EnvironmentProfile = $selection.EnvironmentName
$startPreset = if ($EnvironmentProfile -eq 'Preset') { Read-LauncherStartPreset $selection.PresetPath } else { $null }
Assert-OfflineStartPreset $startPreset

$storage = Get-HarnessModeStorageConfiguration -ExecutionMode $effectiveExecutionMode
Assert-HarnessModeStorageOnline $storage
$poolRoot = Join-Path $storage.RunsRoot 'game-pool'
$runDirectory = Join-Path $storage.RunsRoot $runId
$profileDirectory = Join-Path $runDirectory 'Profile'
$modsConfigPath = Join-Path $profileDirectory 'Config\ModsConfig.xml'

if ([string]::IsNullOrWhiteSpace($RimWorldPath)) {
    throw "RimWorldPath is required. Pass -RimWorldPath, set RIMWORLD_DIR, or configure it via launcher/configure-mode.ps1."
}

$RimWorldPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($RimWorldPath)
try {
    $rimWorldExe = Get-HarnessGameExecutable $RimWorldPath
}
catch {
    Write-LauncherError -RunDirectory $runDirectory -Type 'GAME_INPUT_INVALID' -Message $_.Exception.Message
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 2
}

$steamGamePath = $RimWorldPath
$lightweightGameInfo = $null
if ($isLightweight) {
    $lightweightGameInfo = Get-LightweightGameInfo -SteamGamePath $steamGamePath
} else {
    [void](Get-PoolSteamState $steamGamePath)
}
$artifactRoot = Join-Path $repoRoot 'bin'
$stageId = ''
if ($BuildStageId) {
    if ($BuildHarness -or $NoDeploy) { throw '-BuildStageId conflicts with -BuildHarness or -NoDeploy.' }
    $stageId = $BuildStageId
    $artifactRoot = Get-HarnessBuildStagePath $stageId -ExecutionMode $effectiveExecutionMode
}
if ($BuildHarness) {
    if ($NoDeploy) { throw '-BuildHarness and -NoDeploy select different Harness sources.' }
    $stageId = [guid]::NewGuid().ToString('N')
    $previousStage = $env:RATH_BUILD_STAGE_ID
    $previousGame = $env:RIMWORLD_DIR
    $previousScope = $env:RATH_BUILD_SCOPE
    $previousExecMode = $env:RATH_EXECUTION_MODE
    try {
        $env:RATH_BUILD_STAGE_ID = $stageId
        $env:RIMWORLD_DIR = $steamGamePath
        $env:RATH_BUILD_SCOPE = 'runtime'
        $env:RATH_EXECUTION_MODE = $effectiveExecutionMode
        & (Join-Path $repoRoot 'build.bat') '--no-pause'
        if ($LASTEXITCODE -ne 0) { throw "Harness build failed with exit code $LASTEXITCODE." }
        $artifactRoot = Get-HarnessBuildStagePath $stageId -ExecutionMode $effectiveExecutionMode
    }
    finally { $env:RATH_BUILD_STAGE_ID = $previousStage; $env:RIMWORLD_DIR = $previousGame; $env:RATH_BUILD_SCOPE = $previousScope; $env:RATH_EXECUTION_MODE = $previousExecMode }
}
if ($NonActivatingLauncherExe -and [IO.Path]::GetFullPath($NonActivatingLauncherExe) -ne (Join-Path $artifactRoot 'nonactivatinglauncher\NonActivatingProcessLauncher.exe')) {
    throw 'Pooled launch requires the helper from the selected build.'
}
$harnessSource = if ($NoDeploy) { Join-Path $steamGamePath 'Mods\RimWorldAutoTestHarness' } else { Join-Path $repoRoot 'mod\RimWorldAutoTestHarness' }
$runTools = if ($isLightweight) { $artifactRoot } else { Join-Path $runDirectory 'Tools' }
$NonActivatingLauncherExe = Join-Path $runTools 'nonactivatinglauncher\NonActivatingProcessLauncher.exe'
Write-Host "[Harness Launcher] ExecutionMode: $effectiveExecutionMode"
Write-Host "[Harness Launcher] Run directory: $runDirectory"

$requestPath = Join-Path $runDirectory "TestRequest.json"
$runStatePath = Join-Path $runDirectory "RunState.json"
$runCompletePath = Join-Path $runDirectory "RunComplete.json"
$resultPath = Join-Path $runDirectory "Result.json"
$logPath = Join-Path $runDirectory "Player.log"
$errorLogPath = Join-Path $runDirectory "Player.stderr.log"
$offlineHook = Join-Path $runTools 'offlinehook\RimWorldAutoTestHarness.OfflineStartupHook.dll'
$offlineReady = Join-Path $runDirectory 'OfflineStartup.json'
$templateConfig = Join-Path $profileRoot 'Config\ModsConfig.xml'
$launchStages.pending = 'dependencyPreflight'
$configHash = Get-FileSha256 $templateConfig
$packagePlan = Get-HarnessOfflineWorkshopPlan -RimWorldPath $steamGamePath -ModsConfigPath $templateConfig -WorkshopPath $WorkshopPath -HarnessModPath $harnessSource -ModSource $ModSource -SaveProfiling:$profileSave
$profileProbePolicyFiles = @(Get-ProfileProbePolicyFiles $profileRoot)
$saveInput = $null
if ($profileSave) {
    Assert-LauncherProfileFile $SavePath -Required
    $saveInput = Get-Item -LiteralPath $SavePath -Force
    if ($saveInput.Extension -ne '.rws' -or $saveInput.Length -eq 0) { throw 'A nonempty .rws file is required.' }
    . (Join-Path $PSScriptRoot 'lib/LauncherSavePerformance.ps1')
}
$poolWait = [Diagnostics.Stopwatch]::StartNew()
$cancelFile = Join-Path $runDirectory 'Cancel.request'
if ($isLightweight) {
    # 轻量模式跳过 4 GiB 磁盘准入、工具整份复制与 MOD 整包拷贝，直接建立目录联接。
    $launchStages.pending = 'inputSnapshot'
    [void](Initialize-LightweightRunProfile -ProfileRoot $profileRoot -RunDirectory $runDirectory)
    if ((Get-FileSha256 $modsConfigPath) -ne $configHash) { throw 'ModsConfig.xml changed during snapshot.' }
    if ($profileSave) { Initialize-HarnessSavePerformanceInputs $runDirectory $saveInput $modsConfigPath $configHash }
    $harnessOverridePath = ''
    if ($stageId -or $profileProbePolicyFiles.Count -gt 0) {
        $harnessOverridePath = Initialize-LightweightHarnessOverride -RepoRoot $repoRoot -RunDirectory $runDirectory -ArtifactRoot $artifactRoot -HarnessSource $harnessSource -ProfileProbePolicyFiles $profileProbePolicyFiles -Staged:([bool]$stageId)
    }
    $offlinePlan = Initialize-LightweightOfflineMods -Plan $packagePlan -RunDirectory $runDirectory -HarnessOverridePath $harnessOverridePath
} else {
    $modSnapshot = @(Get-PoolModSnapshotPlan $packagePlan)
    $requiredBytes = [long]0
    foreach ($entry in $modSnapshot) { foreach ($file in $entry.Files) { $requiredBytes += $file.Length + 4KB } }
    # 策略会进入 Tools 快照和游戏实际读取的 OfflineMods 快照。
    foreach ($file in $profileProbePolicyFiles) { $requiredBytes += 2 * ($file.Length + 4KB) }
    $sources = @($harnessSource,(Join-Path $profileRoot 'Config'))
    foreach ($name in @('controller','nonactivatinglauncher','offlinehook')) { $sources += Join-Path $artifactRoot $name }
    if ($stageId) {
        # 私有构建的 Core 会进入工具快照和游戏实际读取的两份目录。
        $sources += @((Join-Path $artifactRoot 'core'),(Join-Path $artifactRoot 'core'))
    }
    foreach ($source in $sources) {
        foreach ($file in Get-PoolInputFiles $source) { $requiredBytes += $file.Length + 4KB }
    }
    if ($profileSave) { $requiredBytes += $saveInput.Length + 4KB }
    $launchStages.pending = 'diskAdmission'
    $offlinePlan = Invoke-PoolDiskPreparation -PoolRoot $poolRoot -RequiredBytes $requiredBytes -TimeoutSeconds $PoolWaitSeconds -CancelFile $cancelFile -Action {
        $launchStages.pending = 'inputSnapshot'
        [void](Initialize-PoolRunProfile -ProfileRoot $profileRoot -RunDirectory $runDirectory)
        if ((Get-FileSha256 $modsConfigPath) -ne $configHash) { throw 'ModsConfig.xml changed during snapshot.' }
        if ($profileSave) { Initialize-HarnessSavePerformanceInputs $runDirectory $saveInput $modsConfigPath $configHash }
        [void](Initialize-PoolRunTools $repoRoot $runDirectory $artifactRoot $harnessSource -ProfileProbePolicyFiles $profileProbePolicyFiles -Staged:([bool]$stageId))
        foreach ($entry in $modSnapshot) {
            if ($entry.Package.PackageId -eq 'xyzf.rimworldautotestharness') {
                $entry.Package.Path = Join-Path $runTools 'RimWorldAutoTestHarness'
                $entry.Files = @(Get-PoolInputFiles $entry.Package.Path)
            }
        }
        Initialize-PoolOfflineMods $packagePlan $modSnapshot $runDirectory
    }
}
if (-not [IO.File]::Exists($offlineHook)) { throw "Offline startup hook missing: $offlineHook" }
$WorkshopPath = $packagePlan.WorkshopPath
$loadedMods = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $runDirectory 'PoolMods.json') | ConvertFrom-Json
$dependencies = @(foreach ($mod in $loadedMods) { @{packageId=$mod.packageId; sha256=$mod.sha256; linked=([bool](Get-OptionalProp $mod 'linked'))} })
$gameVersionText = if ($isLightweight) { $lightweightGameInfo.Version } else { [IO.File]::ReadAllText((Join-Path $steamGamePath 'Version.txt')).Trim() }
Set-HarnessRunSummary $runId @{profile=$Profile; profilePath=$ProfilePath; profileSourcePath=$profileRoot; executionMode=$effectiveExecutionMode; modsLinked=$isLightweight; dependencies=$dependencies; gameVersion=$gameVersionText}

$mode = if ($All) { "all" } else { "targeted" }
$caseIds = if ($All) { @() } else { @($Case) }

$caseIdsJson = Format-CaseIdsJson -CaseIds $caseIds
$autoExitJson = if (-not $NoAutoExit -and -not $profileSave) { "true" } else { "false" }

$requestJson = (
    "{`n" +
    ('  "protocolVersion": ' + 1) + ",`n" +
    ('  "runId": ' + (Format-PsJsonString -Value $runId)) + ",`n" +
    ('  "mode": ' + (Format-PsJsonString -Value $mode)) + ",`n" +
    ('  "caseIds": ' + $caseIdsJson) + ",`n" +
    ('  "outputDirectory": ' + (Format-PsJsonString -Value $runDirectory)) + ",`n" +
    ('  "environmentProfile": ' + (Format-PsJsonString -Value $EnvironmentProfile)) + ",`n" +
    ('  "autoExit": ' + $autoExitJson)
)
if ($null -ne $startPreset) {
    [IO.File]::WriteAllBytes((Join-Path $runDirectory $startPresetSnapshotName), $startPreset.Bytes)
    $requestJson += ",`n" + ('  "presetFile": ' + (Format-PsJsonString -Value $startPresetSnapshotName)) + ",`n" +
        ('  "presetSha256": ' + (Format-PsJsonString -Value $startPreset.Sha256))
}
$requestJson += "`n}"

Write-Utf8NoBom -Path $requestPath -Content $requestJson

if (($NoAutoExit -or $profileSave) -and [string]::IsNullOrWhiteSpace($AgentToken)) {
    [byte[]]$tokenBytes = New-Object byte[] 16
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($tokenBytes) }
    finally { $rng.Dispose() }
    $AgentToken = [BitConverter]::ToString($tokenBytes).Replace('-', '').ToLowerInvariant()
}
if (-not [string]::IsNullOrWhiteSpace($AgentToken)) {
    $agentTokenPath = Join-Path $runDirectory "RuntimeAgentToken.txt"
    Write-Utf8NoBom -Path $agentTokenPath -Content $AgentToken.Trim()
    Write-Host "[Harness Launcher] Runtime Agent token written: $runDirectory"
}

$requestRaw = Get-Content -LiteralPath $requestPath -Raw
if ($requestRaw -notmatch '"caseIds"\s*:\s*\[') {
    throw "Self-validation failed: caseIds is not serialized as a JSON array in TestRequest.json. Raw content:`n$requestRaw"
}
if ($requestRaw -notmatch '"environmentProfile"\s*:\s*"(FullVanilla|LeanLocal|Preset)"') {
    throw "Self-validation failed: environmentProfile was not serialized correctly in TestRequest.json. Raw content:`n$requestRaw"
}

Add-HarnessStageRecord $launchStages $runId 'Launcher' 'inputsPrepared' proven 'TestRequest.json'
$launchStages.pending = 'launchPreparation'
$arguments = @(
    "-quicktest",
    "-savedatafolder=`"$profileDirectory`"",
    "-autotestrequest=`"$requestPath`"",
    "-WindowSize=1280,720"
) -join " "
if ($isHeadless) { $arguments += " -Headless" }
if ($isNoWindow) { $arguments += " -NoWindow" }
# Waylith 在应用 savedatafolder 之前打开默认日志。后台运行只使用本次运行目录的日志。
$arguments += " -NoFileLog"
$arguments += " -NoCrashDialog"

# --- Lifecycle state: pre-initialized BEFORE any host/process creation so a
#     failure at any point (Start-HiddenHost / process launch / loop) can be
#     handled by the shared finally without StrictMode undefined-variable
#     errors and without masking the primary exception. --------------------
$process = $null
$processStartTimeUtc = ""
$startedAtUtcIso = ""
$launcherFailure = $null
$lastState = $null
$currentCaseId = $null
$gameReadyObserved = $false
$startedAt = Get-Date
$lastProgressCheck = Get-Date
$lastStateStamp = $null
$lastAgentHealthPoll = Get-Date
$agentHealthPollCount = 0
$agentHealthResponseCount = 0
$agentHealthFailures = 0
$agentHealthLastTick = $null
$agentHealthFirstTick = $null
$agentHealthStalledPolls = 0
$agentHealthPausedObserved = $false
$agentHealthPausedObservations = 0
$agentHealthLastHeartbeat = $null
$agentHealthLastHealthyAtUtc = $null
$agentHealthLastPausedAtUtc = $null
$agentHealthLastFailureKind = $null
$hiddenUiLaunchEvidence = $null
$hiddenUiLaunchEvidencePath = ""
$hiddenUiSupervisorFinalEvidencePath = ""
$hiddenUiDesktopName = ""
$hiddenUiSupervisorPid = 0
$hiddenUiSupervisorStartTimeUtc = ""
$script:hostCleanupFailed = $false
$script:hostCleanupBlockedByLiveRimWorld = $false
$script:lastHostStopRefusal = $null
$script:rimForceFallbackUsed = $false
$script:gameStopRequested = $false
$script:watchdogEvidenceWritten = $false

$lease = $null
$admissionRefused = $false
$poolFailure = 'Incomplete launch'
$skipValidationCredit = $true
try {
    try {
    # --- M3-B5B HiddenUI mode (Isolated Windows Desktop) ---------------------
    # Production HiddenUI no longer starts HiddenWindowHost and no longer uses
    # Unity -parentHWND / SetParent / host window embedding. RimWorld runs as a
    # normal GUI application inside a Harness-owned isolated Windows desktop:
    # the NonActivatingProcessLauncher supervisor creates the desktop, launches
    # RimWorld on it (STARTUPINFO.lpDesktop) and keeps the desktop handle alive
    # until the child exits. Legacy HiddenWindowHost / parentHWND code remains
    # in the repository as legacy source/tests only.
    $hiddenHost = $null
    $hiddenHostPid = 0
    $hiddenHostStartTimeUtc = ""
    $hiddenHostIdentityPath = ""
    $hiddenHostStopFile = ""
    $hiddenHostWatchPidFile = ""
    if (-not (Test-Path -LiteralPath $NonActivatingLauncherExe)) {
        throw "Background process helper missing: $NonActivatingLauncherExe (run build.bat first)."
    }
    if ($isHiddenUi) {
        # Unique per-run desktop name, sanitized and length-bounded.
        # Windows desktop names are limited (MAXIMUM 256 chars in practice);
        # the generated name must never contain path/whitespace separators.
        $desktopBase = "RimWorldAutoTestHarness"
        $runIdToken = ($runId -replace '[^A-Za-z0-9\-_.]', '-').TrimEnd('-')
        if ($runIdToken.Length -gt 40) { $runIdToken = $runIdToken.Substring(0, 40) }
        $hiddenUiDesktopName = $desktopBase + "." + $runIdToken
        if ($hiddenUiDesktopName.Length -gt 120) {
            $hiddenUiDesktopName = $hiddenUiDesktopName.Substring(0, 120)
        }
        Write-Host "[Harness Launcher] HiddenUI: isolated desktop=$hiddenUiDesktopName (production isolated-desktop backend)"
    }

    # Deterministic Prefs contract for the Harness-owned profile (all modes).
    Write-HarnessPrefsXml -ProfileDirectory $profileDirectory -TemplatePath (Join-Path $repoRoot "profiles\Prefs.xml.template") -MuteAudio:($isHeadless -or $isNoWindow -or $isHiddenUi)
    if ($profileSave) { $profileConfigSha256 = Get-DirectorySha256 (Join-Path $profileDirectory 'Config') }

    $remainingWait = [int][Math]::Max(0,$PoolWaitSeconds - [Math]::Floor($poolWait.Elapsed.TotalSeconds))
    $launchStages.pending = 'poolAdmission'
    if ($isLightweight) {
        $lease = Enter-LightweightLease -Storage $storage -RunId $runId -SteamGamePath $steamGamePath -TimeoutSeconds $remainingWait -CancelFile $cancelFile
        $launchStages.pending = 'processPreparation'
        Set-HarnessRunSummary $runId @{status='Running'; slot=$null; executionMode='Lightweight'; modsLinked=$true; gameFingerprint=''}
        $RimWorldPath = $steamGamePath
    } else {
        $lease = Enter-PoolLease -PoolRoot $poolRoot -SteamGamePath $steamGamePath -RunId $runId -TimeoutSeconds $remainingWait -CancelFile $cancelFile
        $launchStages.pending = 'processPreparation'
        Set-HarnessRunSummary $runId @{status='Running'; slot=$lease.SlotNumber; executionMode='Standard'; modsLinked=$false; gameFingerprint=$lease.Baseline.Fingerprint}
        Start-PoolLeaseProcessTracking -Lease $lease
        $RimWorldPath = $lease.GameRoot
    }
    $rimWorldExe = Get-HarnessGameExecutable $RimWorldPath
    $startedAt = Get-Date
    $lastProgressCheck = $startedAt
    Write-Host "[Harness Launcher] RunId: $runId"
    Write-Host "[Harness Launcher] Environment: $EnvironmentProfile"
    Write-Host "[Harness Launcher] LaunchMode: $effectiveLaunchMode"
    Write-Host "[Harness Launcher] Starting: $rimWorldExe"

    # 辅助程序将游戏输出直接写入本次运行目录。HiddenUI 还由它持有独立桌面直到游戏退出。
    $launchEvidenceName = if ($isHiddenUi) { 'HiddenUiProcessLaunch.json' } else { 'OfflineProcessLaunch.json' }
    $hiddenUiLaunchEvidencePath = Join-Path $runDirectory $launchEvidenceName
    $helperArguments = @(
        '--exe-base64', (ConvertTo-Base64Utf8 $rimWorldExe),
        '--args-base64', (ConvertTo-Base64Utf8 $arguments),
        '--out-base64', (ConvertTo-Base64Utf8 $hiddenUiLaunchEvidencePath),
        '--working-dir-base64', (ConvertTo-Base64Utf8 $RimWorldPath),
        '--stdout-base64', (ConvertTo-Base64Utf8 $logPath),
        '--stderr-base64', (ConvertTo-Base64Utf8 $errorLogPath)
    )
    if ($isHiddenUi) {
        $hiddenUiSupervisorFinalEvidencePath = Join-Path $runDirectory 'HiddenUiDesktopSupervisorFinal.json'
        $helperArguments += @('--final-out-base64', (ConvertTo-Base64Utf8 $hiddenUiSupervisorFinalEvidencePath),
            '--desktop-name-base64', (ConvertTo-Base64Utf8 $hiddenUiDesktopName))
    } elseif ($effectiveLaunchMode -eq 'Foreground') {
        # 显式选择 Foreground 前台观察模式时，正常激活游戏窗口而不是藏在底层。
        $helperArguments += '--activate'
    }
    # 仅辅助进程及其游戏子进程继承离线设置；当前 PowerShell 和玩家进程的环境保持独立。
    $info = [Diagnostics.ProcessStartInfo]::new($NonActivatingLauncherExe, ($helperArguments -join ' '))
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.EnvironmentVariables['RATH_OFFLINE_HARMONY'] = $offlinePlan.HarmonyPath
    $info.EnvironmentVariables['RATH_OFFLINE_MODS'] = $offlinePlan.ModsPath
    $info.EnvironmentVariables['RATH_OFFLINE_READY'] = $offlineReady
    if ($offlineHook.Contains(';')) { throw 'The offline startup hook path cannot contain a semicolon.' }
    $info.EnvironmentVariables['DOTNET_STARTUP_HOOKS'] = $offlineHook
    $tempPath = Join-Path $runDirectory 'Temp'
    [void][IO.Directory]::CreateDirectory($tempPath)
    $info.EnvironmentVariables['TEMP'] = $tempPath
    $info.EnvironmentVariables['TMP'] = $tempPath
    try {
        if ([IO.File]::Exists($cancelFile)) { throw '[Cancelled] Request cancelled before process creation.' }
        $remainingWait = [int][Math]::Max(0,$PoolWaitSeconds - [Math]::Floor($poolWait.Elapsed.TotalSeconds))
        $launchStages.pending = 'launchAdmission'
        if ($isLightweight) {
            Assert-HarnessModeStorageOnline $storage
        } else {
            Assert-PoolLaunchAllowed -Lease $lease -TimeoutSeconds $remainingWait -CancelFile $cancelFile
        }
        Assert-PoolRequesterAlive $runDirectory
    }
    catch { $admissionRefused = $true; throw }
    $launchStages.pending = 'gameProcess'
    $supervisorProc = [Diagnostics.Process]::Start($info)
    if ($isHiddenUi) {
        $hiddenUiSupervisorPid = $supervisorProc.Id
        $hiddenUiSupervisorStartTimeUtc = $supervisorProc.StartTime.ToUniversalTime().ToString("o")
    }
    $launchEvidenceDeadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $launchEvidenceDeadline) {
        $hiddenUiLaunchEvidence = Read-RunState -Path $hiddenUiLaunchEvidencePath
        if ($null -ne $hiddenUiLaunchEvidence) { break }
        if ($supervisorProc.HasExited) {
            $hiddenUiLaunchEvidence = Read-RunState -Path $hiddenUiLaunchEvidencePath
            break
        }
        Start-Sleep -Milliseconds 100
    }
    if ($null -eq $hiddenUiLaunchEvidence) {
        throw "NonActivatingProcessLauncher did not write launch evidence: $hiddenUiLaunchEvidencePath"
    }
    $expectedShowCommand = if ($effectiveLaunchMode -eq 'Foreground') { 'SW_SHOWNORMAL' } else { 'SW_SHOWNOACTIVATE' }
    if ([string]$hiddenUiLaunchEvidence.schemaKind -ne 'HarnessNonActivatingProcessLaunch' -or
        [int]$hiddenUiLaunchEvidence.version -ne 1 -or
        [int]$hiddenUiLaunchEvidence.pid -le 0 -or
        [string]$hiddenUiLaunchEvidence.startupInfoFlags -ne 'STARTF_USESHOWWINDOW|STARTF_USESTDHANDLES' -or
        [string]$hiddenUiLaunchEvidence.startupShowCommand -ne $expectedShowCommand -or
        $hiddenUiLaunchEvidence.helperPid -ne $supervisorProc.Id -or
        $hiddenUiLaunchEvidence.isolatedDesktop -ne $isHiddenUi -or
        [string]$hiddenUiLaunchEvidence.desktopName -ne $hiddenUiDesktopName) {
        throw "NonActivatingProcessLauncher evidence contract is invalid: $($hiddenUiLaunchEvidence | ConvertTo-Json -Compress)"
    }
    if ($isHiddenUi -and $hiddenUiLaunchEvidence.desktopHandleHeldByHelper -ne $true) {
        throw "NonActivatingProcessLauncher did not hold the isolated desktop handle: $($hiddenUiLaunchEvidence | ConvertTo-Json -Compress)"
    }
    $process = Get-Process -Id ([int]$hiddenUiLaunchEvidence.pid) -ErrorAction Stop
    # ConvertFrom-Json already yields a DateTime (Kind=Utc) for the ISO
    # processStartTimeUtc field; round-tripping through [string] would drop
    # the Z marker and make ToUniversalTime() apply the local offset.
    if ($hiddenUiLaunchEvidence.processStartTimeUtc -is [datetime]) {
        $helperExpectedStart = $hiddenUiLaunchEvidence.processStartTimeUtc.ToUniversalTime()
    }
    else {
        $helperExpectedStart = [DateTime]::Parse(
            [string]$hiddenUiLaunchEvidence.processStartTimeUtc,
            [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
    }
    $helperActualStart = $process.StartTime.ToUniversalTime()
    if ([Math]::Abs(($helperActualStart - $helperExpectedStart).TotalSeconds) -gt 1.0) {
        throw "NonActivatingProcessLauncher child identity mismatch for PID $($process.Id)."
    }
    # Supervisor identity: re-verify PID + startTime before relying on it.
    if ($isHiddenUi -and $supervisorProc.HasExited) {
        throw "NonActivatingProcessLauncher supervisor (PID $hiddenUiSupervisorPid) exited before the child; infrastructure failure (fail closed)."
    }
    if ($isHiddenUi) {
        $observedSupervisor = Get-Process -Id $hiddenUiSupervisorPid -ErrorAction Stop
        if ($observedSupervisor.StartTime.ToUniversalTime() -ne $supervisorProc.StartTime.ToUniversalTime()) {
            throw "NonActivatingProcessLauncher supervisor identity mismatch for PID $hiddenUiSupervisorPid."
        }
        Write-Host "[Harness Launcher] HiddenUI isolated-desktop launch: pid=$($process.Id) desktop=$hiddenUiDesktopName supervisorPid=$hiddenUiSupervisorPid foregroundBefore=$($hiddenUiLaunchEvidence.foregroundPidBefore) foregroundAfterCreate=$($hiddenUiLaunchEvidence.foregroundPidAfterCreate)"
    }

if ($isLightweight) {
    Register-LightweightLeaseProcess -Lease $lease -Process $process
} else {
    Register-PoolLeaseProcess -Lease $lease -Process $process
}
$launchStages.report.gamePid = $process.Id
Add-HarnessStageRecord $launchStages $runId 'Launcher' 'gameProcess' proven $launchEvidenceName -GamePid $process.Id
$launchStages.pending = 'offlineStartup'
$processStartTimeUtc = $process.StartTime.ToUniversalTime().ToString("o")
$startedAtUtcIso = [DateTime]::UtcNow.ToString("o")
$offlineExitContext = ''
try {
    $deadline = [DateTime]::UtcNow.AddSeconds($StartupTimeoutSeconds)
    while (-not [IO.File]::Exists($offlineReady)) {
        if ([IO.File]::Exists("$offlineReady.error")) {
            $failure = Read-HarnessResultObject "$offlineReady.error"
            throw "Offline hook failed: $($failure.error)"
        }
        if ($process.HasExited) {
            $offlineExitContext = 'OFFLINE_PROCESS_EXITED'
            throw "RimWorld exited before confirming offline startup. See $errorLogPath"
        }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Timed out waiting for the offline startup hook.' }
        Start-Sleep -Milliseconds 100
    }
    Assert-HarnessOfflineStartup -EvidencePath $offlineReady -ProcessId $process.Id -ModsPath $offlinePlan.ModsPath -HarmonyPath $offlinePlan.HarmonyPath
    Add-HarnessStageRecord $launchStages $runId 'OfflineHook' 'offlineStartup' proven 'OfflineStartup.json' -GamePid $process.Id
    $launchStages.pending = 'gameReady'
}
catch {
    $launcherFailure = $_.Exception.Message
    try {
        Write-LauncherError -RunDirectory $runDirectory -Type 'OFFLINE_STARTUP_FAILED' -Message $launcherFailure -ExitContext $offlineExitContext
    }
    finally {
        if (-not $process.HasExited) {
            [void](Stop-HarnessOwnedProcess -ProcessId $process.Id -ExpectedStartTimeUtc $processStartTimeUtc -Context 'offline-startup' -SkipGraceful)
        }
    }
    throw
}
$ownershipSlot = if ($isLightweight) { 0 } else { $lease.SlotNumber }
$ownershipBuildId = if ($isLightweight) { '' } else { $lease.Baseline.BuildId }
$ownershipFingerprint = if ($isLightweight) { '' } else { $lease.Baseline.Fingerprint }
$ownershipPath = Join-Path $runDirectory "ProcessOwnership.json"
$ownershipJson = (
    "{" +
    ('  "runId": ' + (Format-PsJsonString -Value $runId)) + "," +
    ('  "executionMode": ' + (Format-PsJsonString -Value $effectiveExecutionMode)) + "," +
    ('  "modsLinked": ' + $isLightweight.ToString().ToLowerInvariant()) + "," +
    ('  "launchMode": ' + (Format-PsJsonString -Value $effectiveLaunchMode)) + "," +
    ('  "offline": ' + $Offline.IsPresent.ToString().ToLowerInvariant()) + "," +
    ('  "workshopPath": ' + (Format-PsJsonString -Value $WorkshopPath)) + "," +
    ('  "processId": ' + $process.Id) + "," +
    ('  "processStartTimeUtc": ' + (Format-PsJsonString -Value $processStartTimeUtc)) + "," +
    ('  "startedAtUtc": ' + (Format-PsJsonString -Value $startedAtUtcIso)) + "," +
    ('  "poolSlot": ' + $ownershipSlot) + "," +
    ('  "poolWorkerPid": ' + $PID) + "," +
    ('  "poolGameRoot": ' + (Format-PsJsonString $RimWorldPath)) + "," +
    ('  "buildStageId": ' + (Format-PsJsonString $stageId)) + "," +
    ('  "steamGamePath": ' + (Format-PsJsonString $steamGamePath)) + "," +
    ('  "poolBuildId": ' + (Format-PsJsonString $ownershipBuildId)) + "," +
    ('  "poolFingerprint": ' + (Format-PsJsonString $ownershipFingerprint)) + "," +
    ('  "profileDirectory": ' + (Format-PsJsonString $profileDirectory)) + "," +
    ('  "profile": ' + (Format-PsJsonString -Value $Profile)) + "," +
    ('  "profilePath": ' + (Format-PsJsonString $ProfilePath)) + "," +
    ('  "profileSourcePath": ' + (Format-PsJsonString $profileRoot)) + "," +
    ('  "environmentProfile": ' + (Format-PsJsonString -Value $EnvironmentProfile)) + "," +
    ('  "launchIsolation": ' + (Format-PsJsonString -Value $(if ($isHiddenUi) { "WindowsDesktop" } else { "None" }))) + "," +
    ('  "isolatedDesktopName": ' + (Format-PsJsonString -Value $hiddenUiDesktopName)) + "," +
    ('  "launchSupervisorPid": ' + $hiddenUiSupervisorPid) + "," +
    ('  "launchSupervisorStartTimeUtc": ' + (Format-PsJsonString -Value $hiddenUiSupervisorStartTimeUtc)) + "," +
    ('  "hiddenHostPid": ' + $hiddenHostPid) + "," +
    ('  "hiddenHostStartTimeUtc": ' + (Format-PsJsonString -Value $hiddenHostStartTimeUtc)) + "," +
    ('  "owner": ' + (Format-PsJsonString -Value "Harness.Launcher")) +
    "}"
)
Write-Utf8NoBom -Path $ownershipPath -Content $ownershipJson
Write-Host "[Harness Launcher] Ownership recorded: PID=$($process.Id) startTimeUtc=$processStartTimeUtc mode=$effectiveLaunchMode"

$storagePoll = [Diagnostics.Stopwatch]::StartNew()
while ($true) {
    if ($storagePoll.Elapsed.TotalSeconds -ge 5) {
        Assert-HarnessModeStorageOnline $storage
        $storagePoll.Restart()
    }
    if (Test-Path -LiteralPath $runCompletePath) {
        # 先保留可核验的业务首因，随后 supervisor 的清理回执独立记录。
        try {
            $observed = Read-HarnessCompletion $runDirectory $runId $caseIds
            if ($observed.Blocker) { Set-HarnessCompletionStages $launchStages $observed }
        } catch {
            # 正式完成验证仍在退出等待之后进行，短暂缺件不提前定性。
        }
        break
    }

    $state = Read-RunState -Path $runStatePath
    $stateStamp = [string](Get-OptionalProp $state 'updatedAtUtc')
    if ($stateStamp -and (Get-OptionalProp $state 'runId') -ceq $runId -and
        (Get-OptionalProp $state 'protocolVersion') -eq 1) {
        $changed = $lastState -cne $state.state -or $currentCaseId -cne $state.currentCaseId
        if ($changed -or $lastStateStamp -cne $stateStamp) { $lastProgressCheck = Get-Date }
        $lastStateStamp = $stateStamp
        $lastState = [string]$state.state
        $currentCaseId = [string]$state.currentCaseId
        if ($lastState -eq "BOOT_ERROR") {
            $launcherFailure = "Harness startup failed: " + [string](Get-OptionalProp $state 'message')
            Write-LauncherError -RunDirectory $runDirectory -Type "BOOT_ERROR" -Message $launcherFailure -LastHarnessState $lastState -CurrentCaseId $currentCaseId
            if (-not $process.HasExited) {
                [void](Stop-HarnessOwnedProcess -ProcessId $process.Id -ExpectedStartTimeUtc $processStartTimeUtc -Context "boot-error" -SkipGraceful -GraceSeconds 2)
            }
            break
        }
        if ($lastState -in @("GAME_READY", "DISCOVERING_CASES", "RUNNING", "FINALIZING", "COMPLETE")) {
            $gameReadyObserved = $true
            $launchStages.pending = 'caseExecution'
        }
        if ($changed -and $lastState -cin @('REQUEST_ACCEPTED','GAME_READY','DISCOVERING_CASES','RUNNING')) {
            Add-HarnessStageRecord $launchStages $runId 'Harness' $lastState proven 'RunState.json' -CaseId $currentCaseId -RunStateSnapshot $state
        }
    }

    if ($process.HasExited) {
        $launcherFailure = "RimWorld exited before RunComplete.json was produced. ExitCode=$($process.ExitCode)."
        Write-LauncherError -RunDirectory $runDirectory -Type "PROCESS_EXITED" -Message $launcherFailure -LastHarnessState $lastState -CurrentCaseId $currentCaseId -ExitContext 'PROCESS_EXITED'
        break
    }

    $elapsed = ((Get-Date) - $startedAt).TotalSeconds

    if (-not $gameReadyObserved -and $elapsed -gt $StartupTimeoutSeconds) {
        $launcherFailure = "RimWorld did not reach GAME_READY before startup timeout (${StartupTimeoutSeconds}s)."
        Write-LauncherError -RunDirectory $runDirectory -Type "STARTUP_TIMEOUT" -Message $launcherFailure -LastHarnessState $lastState -CurrentCaseId $currentCaseId
        [void](Stop-HarnessOwnedProcess -ProcessId $process.Id -ExpectedStartTimeUtc $processStartTimeUtc -Context "startup-timeout" -RunDirectory $runDirectory -AgentToken $AgentToken)
        break
    }

    if ($elapsed -gt $RunTimeoutSeconds) {
        $launcherFailure = "AutoTest run did not complete before total timeout (${RunTimeoutSeconds}s)."
        Write-LauncherError -RunDirectory $runDirectory -Type "RUN_TIMEOUT" -Message $launcherFailure -LastHarnessState $lastState -CurrentCaseId $currentCaseId
        [void](Stop-HarnessOwnedProcess -ProcessId $process.Id -ExpectedStartTimeUtc $processStartTimeUtc -Context "run-timeout" -RunDirectory $runDirectory -AgentToken $AgentToken)
        break
    }

    if ($gameReadyObserved -and -not $process.HasExited -and $lastStateStamp -and $lastState -eq 'RUNNING' -and
        ((Get-Date) - $lastProgressCheck).TotalSeconds -gt $NoProgressTimeoutSeconds) {
        $launcherFailure = "No progress: RunState.json unchanged for ${NoProgressTimeoutSeconds}s while state=$lastState (Runtime Agent healthy)."
        Write-LauncherError -RunDirectory $runDirectory -Type "HARNESS_NO_PROGRESS" -Message $launcherFailure -LastHarnessState $lastState -CurrentCaseId $currentCaseId
        [void](Stop-HarnessOwnedProcess -ProcessId $process.Id -ExpectedStartTimeUtc $processStartTimeUtc -Context "no-progress-timeout" -RunDirectory $runDirectory -AgentToken $AgentToken)
        break
    }

    # Runtime Agent Health Watchdog: classifies agent/main-thread/tick health.
    # This is separate from the RunState-file NO_PROGRESS watchdog above.
    if ($gameReadyObserved -and -not $process.HasExited -and -not [string]::IsNullOrWhiteSpace($AgentToken)) {
        if (((Get-Date) - $lastAgentHealthPoll).TotalSeconds -ge $AgentHealthPollSeconds) {
            $lastAgentHealthPoll = Get-Date
            $watchdogFault = Test-AgentHealth -ProcessId $process.Id -RunDirectory $runDirectory -AgentToken $AgentToken
            if ($null -ne $watchdogFault) {
                $launcherFailure = $watchdogFault.message
                Write-LauncherError -RunDirectory $runDirectory -Type $watchdogFault.type -Message $launcherFailure -LastHarnessState $lastState -CurrentCaseId $currentCaseId
                [void](Stop-HarnessOwnedProcess -ProcessId $process.Id -ExpectedStartTimeUtc $processStartTimeUtc -Context ($watchdogFault.type.ToLower()) -RunDirectory $runDirectory -AgentToken $AgentToken)
                break
            }
        }
    }

    if ($null -ne $process -and -not $process.HasExited) {
        # 进程在等待窗口内退出时进入下一轮，确保先核对 RunComplete.json 再执行 PROCESS_EXITED 归因。
        if ($process.WaitForExit(500)) { continue }
    } else { continue }
}
}
catch {
    Write-LauncherError -RunDirectory $runDirectory -Type 'POOL_LAUNCH_FAILED' -Message $_.Exception.Message -LastHarnessState $lastState -CurrentCaseId $currentCaseId
    throw
}
finally {
    # Watchdog failure evidence is written on EVERY termination path (PASS,
    # FAIL, timeout, tainted, unresponsive, stalled, no progress, early
    # process exit, force fallback). A more severe failure never produces
    # less evidence.
    Assert-HarnessModeStorageOnline $storage
    Write-WatchdogEvidence
    # Stop the legacy hidden host window unless the run completed successfully
    # with the game still alive: in the gate-driven flow the game is still
    # being exercised after RunComplete.json appears, and stopping the host
    # early (window destruction) could kill the live game. The host itself is
    # fail-closed: it refuses cooperative stop while the watched process is
    # alive and self-exits as soon as the game process dies.
    # (Production HiddenUI no longer starts a hidden host; this remains for
    # legacy callers where hiddenHostPid is 0 and the call is a no-op.)
    if ($null -ne $launcherFailure -or -not (Test-Path -LiteralPath $runCompletePath)) {
        Stop-HiddenHostIfAny
    }
    # M3-B5B isolated-desktop supervisor lifecycle verification: the
    # supervisor never exits while RimWorld is alive (fail-closed) and must
    # exit + write final evidence shortly after RimWorld exits. This is a
    # verification-only helper; it never force-kills the supervisor while the
    # child may be alive.
    Verify-SupervisorCleanup
}

# Post-completion region: shutdown / force fallback / host cleanup all happen
# HERE, after the intermediate watchdog evidence was written. The final
# evidence is finalized in the outer finally once every termination path has
# completed, so AgentHealthWatchdog.json reflects the true end state.
try {

if ($null -ne $launcherFailure) {
    $poolFailure = $launcherFailure
    Write-Host "[Harness Launcher] ERROR: $launcherFailure"
    Write-Host "[Harness Launcher] Run directory: $runDirectory"
    exit 2
}

$savePerfReport = $null
$savePerfError = $null
if ($profileSave) {
    try {
        $bootstrap = Read-HarnessCompletion -RunDirectory $runDirectory -ExpectedRunId $runId -ExpectedCaseIds $caseIds
        if ($bootstrap.ExitCode -eq 0) {
            $launchStages.pending = 'savePerformance'
            $controller = Join-Path $runTools 'controller\RimWorldAutoTestHarness.Controller.exe'
            Write-Host '[Harness Launcher] Loading the save and sampling Paused, 1x and 3x.'
            $savePerfReport = Invoke-HarnessSavePerformance $runDirectory $controller $profileConfigSha256 -ExecutionMode $effectiveExecutionMode -LaunchMode $effectiveLaunchMode -Deep:$DeepSaveProfile
        }
    } catch {
        $savePerfError = $_.Exception.Message
    } finally {
        if (-not $process.HasExited) {
            $null = Request-GracefulShutdown -ProcessId $process.Id -RunDirectory $runDirectory -AgentToken $AgentToken -WaitSeconds $GracefulShutdownSeconds
        }
    }
}

if (-not $NoAutoExit) {
    $exitWaitStarted = Get-Date
    while (-not $process.HasExited) {
        if (((Get-Date) - $exitWaitStarted).TotalSeconds -gt $ExitGraceSeconds) {
            Write-Warning "RimWorld did not exit within ${ExitGraceSeconds}s after completion; forcing process termination."
            [void](Stop-HarnessOwnedProcess -ProcessId $process.Id -ExpectedStartTimeUtc $processStartTimeUtc -Context "post-completion-exit" -RunDirectory $runDirectory -AgentToken $AgentToken)
            break
        }
        Start-Sleep -Milliseconds 250
    }
}

if ($isHiddenUi -and -not $NoAutoExit -and $null -ne (Get-Process -Id $process.Id -ErrorAction SilentlyContinue)) {
    Write-Host "[Harness Launcher] HiddenUI mode requires full cleanup; terminating leftover process."
    [void](Stop-HarnessOwnedProcess -ProcessId $process.Id -ExpectedStartTimeUtc $processStartTimeUtc -Context "hiddenui-final-cleanup" -RunDirectory $runDirectory -AgentToken $AgentToken)
}

$finalProcessAlive = $null -ne (Get-Process -Id $process.Id -ErrorAction SilentlyContinue)
Write-Host "[Harness Launcher] finalProcessAlive=$finalProcessAlive"

$launchStages.pending = 'completionValidation'
if (-not (Test-Path -LiteralPath $resultPath)) {
    Write-LauncherError -RunDirectory $runDirectory -Type "RESULT_MISSING" -Message "RunComplete.json exists but Result.json is missing." -LastHarnessState $lastState -CurrentCaseId $currentCaseId -ExitContext 'POST_COMPLETION_PROCESS_EXITED'
    Write-Host "[Harness Launcher] ERROR: Result.json is missing."
    Write-Host "[Harness Launcher] Run directory: $runDirectory"
    exit 2
}

try {
    $completion = Read-HarnessCompletion -RunDirectory $runDirectory -ExpectedRunId $runId -ExpectedCaseIds $caseIds
}
catch {
    $message = "Completion artifacts are invalid: " + $_.Exception.Message
    Write-LauncherError -RunDirectory $runDirectory -Type "COMPLETION_INVALID" -Message $message -LastHarnessState $lastState -CurrentCaseId $currentCaseId -ExitContext 'POST_COMPLETION_PROCESS_EXITED'
    Write-Host "[Harness Launcher] ERROR: $message"
    Write-Host "[Harness Launcher] Run directory: $runDirectory"
    exit 2
}

$result = $completion.Result
Set-HarnessRunSummary $runId @{cases=@($result.cases | Select-Object caseId,status); summary=$result.summary}
Set-HarnessCompletionStages $launchStages $completion
$launchStages.pending = 'processExit'
Write-Host "[Harness Launcher] Complete. TOTAL=$($result.summary.total) PASS=$($result.summary.pass) FAIL=$($result.summary.fail) ERROR=$($result.summary.error) SKIP=$($result.summary.skip) UNSUPPORTED=$($result.summary.unsupported) ABORTED=$($result.aborted)"
Write-Host "[Harness Launcher] Run directory: $runDirectory"
if ($NoAutoExit) {
    if ($process.HasExited) {
        $message = 'Game exited before the warm handoff.'
        Write-LauncherError -RunDirectory $runDirectory -Type 'POOL_LAUNCH_FAILED' -Message $message -ExitContext 'WARM_PROCESS_EXITED'
        throw $message
    }
    Write-PoolLeaseRecord (Join-Path $runDirectory 'PoolHandoff.json') ([ordered]@{
        runId=$runId; workerPid=$PID; processId=$process.Id; exitCode=$completion.ExitCode
    })
    while (-not $process.WaitForExit(5000)) { Assert-HarnessModeStorageOnline $storage }
}
Verify-SupervisorCleanup
if ($script:hostCleanupFailed -or $script:rimForceFallbackUsed -or $process.ExitCode -ne 0) {
    $message = "Abnormal game or supervisor exit. Game exit code: $($process.ExitCode)"
    if ($process.HasExited -and $process.ExitCode -ne 0) {
        $context = if ($NoAutoExit) { 'WARM_PROCESS_EXITED' } else { 'POST_COMPLETION_PROCESS_EXITED' }
        Write-LauncherError -RunDirectory $runDirectory -Type 'POOL_LAUNCH_FAILED' -Message $message -ExitContext $context
    }
    throw $message
}
$poolFailure = ''
$finalExitCode = $completion.ExitCode
if ($profileSave -and $finalExitCode -eq 0) {
    $launchStages.pending = 'savePerformance'
    if ($savePerfError -or $savePerfReport.status -ne 'complete') {
        $reason = if ($savePerfError) { $savePerfError } else { $savePerfReport.reason }
        Write-LauncherError -RunDirectory $runDirectory -Type 'SAVE_PERFORMANCE_BLOCKED' -Message $reason
        $finalExitCode = 1
    } else {
        Add-HarnessStageRecord $launchStages $runId 'Launcher' 'savePerformance' proven 'SavePerfReport.json'
    }
}
$skipValidationCredit = $finalExitCode -ne 0
exit $finalExitCode

}
finally {
    Assert-HarnessModeStorageOnline $storage
    Write-WatchdogEvidenceFinal
}
}
catch {
    $poolFailure = $_.Exception.Message
    Write-LauncherError -RunDirectory $runDirectory -Type 'POOL_LAUNCH_FAILED' -Message $poolFailure
    throw
}
finally {
    if ($null -ne $lease) {
        if ($isLightweight) {
            try {
                Complete-LightweightLease -Lease $lease
                $launchStages.report.poolReset = @{status='skipped'; mode='Lightweight'}
            } catch {
                $launchStages.report.poolReset = @{status='failed'; mode='Lightweight'; cause=$_.Exception.Message}
                $launchStages.pending = 'poolReset'
                Assert-HarnessModeStorageOnline $storage
                Write-HarnessLaunchFailure $launchStages 'POOL_RESET_FAILED' $_.Exception.Message
                throw
            } finally {
                Assert-HarnessModeStorageOnline $storage
                Write-HarnessStageDocument $launchStages.path $launchStages.report
            }
        } else {
            try {
                if ($admissionRefused) { Complete-PoolLease -Lease $lease }
                else { Complete-PoolLease -Lease $lease -Failure $poolFailure -SkipValidationCredit:$skipValidationCredit }
                $launchStages.report.poolReset = @{status='ready'; slot=$lease.SlotNumber; evidence="../game-pool/issued/$runId.json"}
            } catch {
                $launchStages.report.poolReset = @{status='failed'; slot=$lease.SlotNumber; evidence="../game-pool/issued/$runId.json"; cause=$_.Exception.Message}
                $launchStages.pending = 'poolReset'
                Assert-HarnessModeStorageOnline $storage
                Write-HarnessLaunchFailure $launchStages 'POOL_RESET_FAILED' $_.Exception.Message
                throw
            } finally {
                Assert-HarnessModeStorageOnline $storage
                Write-HarnessStageDocument $launchStages.path $launchStages.report
            }
        }
    }
}
