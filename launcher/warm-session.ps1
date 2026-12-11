[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet("ensure", "status", "run", "reset", "stop")]
    [string]$Command = "status",
    [string]$RimWorldPath = $env:RIMWORLD_DIR,
    [string]$Profile = "",
    [string]$ProfilePath = '',
    [ValidatePattern('^[a-zA-Z0-9_-]{1,64}$')][string]$SessionName = 'default',
    [ValidateSet("", "FullVanilla", "LeanLocal", "Preset")]
    [string]$EnvironmentProfile = "",
    [string]$Plan = "",
    [string[]]$TrackedPath = @(),
    [ValidateSet("Headless", "NoWindow", "Foreground", "HiddenUI", "Hidden")]
    [string]$LaunchMode,
    [switch]$BuildHarness,
    [switch]$ForceRestart,
    [string]$PresetFile = "",
    [switch]$Offline,
    [string[]]$ModSource = @(),
    [bool]$AllowLinkedModSource = $true,
    [string]$WorkshopPath = "",
    [ValidateSet("", "Standard", "Lightweight")]
    [string]$ExecutionMode = ""
)

# Hidden is the legacy spelling for the isolated Windows desktop mode.
if ($LaunchMode -eq "Hidden") {
    Write-Warning "[WarmSession] -LaunchMode Hidden is DEPRECATED: mapping to HiddenUI (isolated Windows desktop)."
    $LaunchMode = "HiddenUI"
}

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Text.UTF8Encoding]::new($false)

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$launcher = Join-Path $PSScriptRoot "run-tests.ps1"
$filesystemHelper = Join-Path $PSScriptRoot "lib/LauncherFileSystem.ps1"
$controller = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
$buildScript = Join-Path $repoRoot "build.bat"
. (Join-Path $PSScriptRoot 'lib/PoolLaunchInputs.ps1')
$effectiveExecutionMode = Resolve-HarnessExecutionMode -RequestedMode $ExecutionMode
$isLightweight = ($effectiveExecutionMode -eq 'Lightweight')
if ([string]::IsNullOrWhiteSpace($RimWorldPath)) {
    $resolvedRimWorld = Resolve-HarnessRimWorldPath -RequestedPath $RimWorldPath
    if (-not [string]::IsNullOrWhiteSpace($resolvedRimWorld)) {
        $RimWorldPath = $resolvedRimWorld
    }
}
Assert-LauncherProfileArguments $Profile ($PSBoundParameters.ContainsKey('Profile')) $ProfilePath ($PSBoundParameters.ContainsKey('ProfilePath'))
$planEvidenceId = $null
if ($Command -eq 'run') {
    $planEvidenceId = [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)
    $evidenceRelative = if ($isLightweight) { "lightweight/runs/WarmRuns/$planEvidenceId" } else { "runs/WarmRuns/$planEvidenceId" }
    Set-HarnessRunSummary $planEvidenceId @{status='Preparing'; session=$SessionName; executionMode=$effectiveExecutionMode; modsLinked=$isLightweight; plan=[IO.Path]::GetFileName($Plan); evidence=$evidenceRelative} -New
    Write-Host "[WarmSession] Plan RunId: $planEvidenceId"
}
try {
$runsRoot = Get-HarnessModeRunsRoot -ExecutionMode $effectiveExecutionMode -ReadOnly:($Command -in 'status','stop')
if ($Command -eq 'run' -and $isLightweight -and $planEvidenceId) {
    Set-HarnessRunSummary $planEvidenceId @{lightweightDataRoot=[IO.Path]::GetDirectoryName($runsRoot)}
}
$sessionRoot = $runsRoot
if ($SessionName -ne 'default') {
    if ($SessionName -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$') { throw "Invalid session name: $SessionName" }
    $sessionRoot = Join-Path (Join-Path $runsRoot 'WarmSessions') $SessionName
}
$sessionPath = Join-Path $sessionRoot "WarmRuntimeSession.json"
$warmEvidenceRoot = Join-Path $runsRoot "WarmRuns"
$harnessModSource = Join-Path $repoRoot "mod\RimWorldAutoTestHarness"
$sessionManifestVersion = 6
$script:warmStageId = ''
$script:warmArtifactRoot = Join-Path $repoRoot 'bin'

if (-not (Test-Path -LiteralPath $filesystemHelper)) { throw "Launcher filesystem helper was not found: $filesystemHelper" }
. $filesystemHelper
. (Join-Path $PSScriptRoot 'lib/LauncherStartPreset.ps1')
. (Join-Path $PSScriptRoot 'lib/PoolLease.ps1')

function Write-Utf8NoBom([string]$Path, [string]$Content) {
    [IO.File]::WriteAllText($Path, $Content, (New-Object Text.UTF8Encoding($false)))
}

function Resolve-PowerShellFileSystemPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { return $Path }
    try {
        return $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    }
    catch {
        throw "Could not resolve filesystem path '$Path' from the current PowerShell location: $($_.Exception.Message)"
    }
}

function Resolve-WarmLaunchMode([string]$RequestedMode, [string]$RecordedMode, [bool]$HasPlan, [string]$RecommendedMode, [string]$GraphicsRequirement) {
    if ($RequestedMode) {
        if ($RequestedMode -eq 'Headless' -and $GraphicsRequirement) {
            throw "WarmSession -LaunchMode Headless is incompatible with this plan. $GraphicsRequirement Use -LaunchMode NoWindow or omit -LaunchMode."
        }
        return $RequestedMode
    }
    if ($HasPlan) { return $RecommendedMode }
    if ($RecordedMode -in @('Headless', 'NoWindow', 'Foreground', 'HiddenUI')) { return $RecordedMode }
    return 'NoWindow'
}

function Get-OptionalPropertyValue($Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Read-Session {
    if (-not (Test-Path -LiteralPath $sessionPath)) { return $null }
    try {
        $utf8 = New-Object Text.UTF8Encoding($false)
        return [IO.File]::ReadAllText($sessionPath, $utf8) | ConvertFrom-Json
    }
    catch { return $null }
}

function Save-PreviousWarmManifest {
    if (![IO.File]::Exists($sessionPath)) { return }
    $archive = Join-Path $sessionRoot 'WarmLaunches\Manifests'
    Assert-PoolLeasePath $archive
    [void][IO.Directory]::CreateDirectory($archive)
    [IO.File]::Move($sessionPath,(Join-Path $archive ([guid]::NewGuid().ToString('N') + '.json')))
}

function Write-Session($Session) {
    New-Item -ItemType Directory -Path $runsRoot -Force | Out-Null
    Write-PoolLeaseRecord $sessionPath $Session
}

function Get-PathFingerprint([string]$Path) {
    $full = Resolve-PowerShellFileSystemPath $Path
    if (Test-Path -LiteralPath $full -PathType Leaf) {
        return [ordered]@{ path = $full; kind = "file"; sha256 = (Get-FileSha256 $full) }
    }
    if (Test-Path -LiteralPath $full -PathType Container) {
        return [ordered]@{ path = $full; kind = "directory"; sha256 = (Get-DirectorySha256 $full) }
    }
    throw "Tracked path does not exist: $full"
}

function Normalize-TrackedPaths([string[]]$Paths) {
    $values = @()
    foreach ($path in @($Paths)) {
        if ([string]::IsNullOrWhiteSpace($path)) { continue }
        $values += Resolve-PowerShellFileSystemPath $path
    }
    return @($values | Sort-Object -Unique)
}

function Get-LightweightModDigest([string]$SourcePath) {
    # 轻量模式仅检查 About.xml 与程序集 DLL 的大小和修改时间，毫秒级感知重编译变化。
    $items = New-Object System.Collections.ArrayList
    $about = Join-Path $SourcePath 'About\About.xml'
    if ([IO.File]::Exists($about)) {
        $fi = [IO.FileInfo]::new($about)
        [void]$items.Add("About.xml|$($fi.Length)|$($fi.LastWriteTimeUtc.Ticks)")
    }
    $assembliesRoot = Join-Path $SourcePath '1.7\Assemblies'
    if (-not [IO.Directory]::Exists($assembliesRoot)) { $assembliesRoot = Join-Path $SourcePath 'Assemblies' }
    if ([IO.Directory]::Exists($assembliesRoot)) {
        foreach ($dll in (Get-ChildItem -LiteralPath $assembliesRoot -Filter '*.dll' -File -ErrorAction SilentlyContinue | Sort-Object Name)) {
            [void]$items.Add("$($dll.Name)|$($dll.Length)|$($dll.LastWriteTimeUtc.Ticks)")
        }
    }
    return ($items -join ';')
}

function Get-OfflineLaunchFingerprint($Plan) {
    return [ordered]@{
        workshopPath = $Plan.WorkshopPath
        modSources = @(foreach ($source in $ModSource) {
            $digest = if ($isLightweight) { Get-LightweightModDigest $source } else { Get-PoolPackageDigest $source }
            [ordered]@{ path=$source; sha256=$digest }
        })
        modsConfig = (Get-PathFingerprint $Plan.ModsConfigPath)
        startupHook = (Get-PathFingerprint (Join-Path $script:warmArtifactRoot 'offlinehook\RimWorldAutoTestHarness.OfflineStartupHook.dll'))
        harmony = (Get-PathFingerprint $Plan.HarmonyPath)
        packages = @(foreach ($package in $Plan.Packages) {
            [ordered]@{
                packageId = $package.PackageId
                kind = $package.Kind
                path = $package.Path
                linkName = $package.LinkName
                about = (Get-PathFingerprint $package.AboutPath)
            }
        })
    }
}

function Get-CurrentFingerprint([string]$ProfileName, [string[]]$Paths, $OfflineFingerprint = $null, [string]$ProfilePath = '') {
    $profileRoot = Get-LauncherProfileRoot $repoRoot $ProfileName $ProfilePath
    Assert-LauncherProfileInputs $profileRoot
    $modsConfig = Join-Path $profileRoot 'Config\ModsConfig.xml'
    $prerequisitesPath = Join-Path $profileRoot 'Prerequisites.json'
    $prerequisitesFingerprint = if (Test-Path -LiteralPath $prerequisitesPath -PathType Leaf) {
        (Get-PathFingerprint $prerequisitesPath)
    } else {
        # Explicit absent marker so creating or removing the declaration changes
        # the fingerprint and invalidates any previously loaded WarmSession.
        ("absent:" + $ProfileName)
    }
    $tracked = @()
    foreach ($path in @(Normalize-TrackedPaths $Paths)) { $tracked += (Get-PathFingerprint $path) }
    $fingerprint = [ordered]@{
        harnessMod = [ordered]@{
            path = $harnessModSource
            kind = 'directory'
            sha256 = (Get-PoolPackageDigest $harnessModSource @(Get-PoolHarnessSourceFiles $harnessModSource))
        }
        modsConfig = if ($null -ne $OfflineFingerprint) { $OfflineFingerprint.modsConfig } else { Get-PathFingerprint $modsConfig }
        prerequisites = $prerequisitesFingerprint
        headlessProbePolicies = if ([IO.File]::Exists((Join-Path $profileRoot 'HeadlessProbePolicies.json'))) { Get-PathFingerprint (Join-Path $profileRoot 'HeadlessProbePolicies.json') } else { 'absent:' + $profileRoot }
        profileProbePolicies = @(Get-ProbePolicyFileFingerprints @(Get-ProfileProbePolicyFiles $profileRoot))
        tracked = $tracked
    }
    if ($null -ne $OfflineFingerprint) { $fingerprint.offlineLaunch = $OfflineFingerprint }
    return $fingerprint
}

function Fingerprint-Text($Fingerprint) { return ($Fingerprint | ConvertTo-Json -Depth 12 -Compress) }

function Get-ManagedProcessStatus($Session) {
    if ($null -eq $Session) {
        return [pscustomobject]@{ Managed=$false; Reason="SessionMissing"; Process=$null; Pid=$null; ExpectedStartTimeUtc=$null; ActualStartTimeUtc=$null; DifferenceSeconds=$null }
    }

    $pidValue = Get-OptionalPropertyValue $Session "pid"
    if ($null -eq $pidValue) {
        return [pscustomobject]@{ Managed=$false; Reason="PidMissing"; Process=$null; Pid=$null; ExpectedStartTimeUtc=$null; ActualStartTimeUtc=$null; DifferenceSeconds=$null }
    }

    $process = Get-Process -Id ([int]$pidValue) -ErrorAction SilentlyContinue
    if ($null -eq $process) {
        return [pscustomobject]@{ Managed=$false; Reason="ProcessMissing"; Process=$null; Pid=[int]$pidValue; ExpectedStartTimeUtc=$null; ActualStartTimeUtc=$null; DifferenceSeconds=$null }
    }
    if ($process.ProcessName -ne "RimWorld") {
        return [pscustomobject]@{ Managed=$false; Reason=("ProcessNameMismatch:" + $process.ProcessName); Process=$process; Pid=$process.Id; ExpectedStartTimeUtc=$null; ActualStartTimeUtc=$null; DifferenceSeconds=$null }
    }

    $expectedText = [string](Get-OptionalPropertyValue $Session "processStartTimeUtc")
    if ($null -ne (Get-OptionalPropertyValue $Session "processStartTimeUtc") -and
        (Get-OptionalPropertyValue $Session "processStartTimeUtc") -is [datetime]) {
        $expectedText = ([datetime](Get-OptionalPropertyValue $Session "processStartTimeUtc")).ToString("o")
    }
    if ([string]::IsNullOrWhiteSpace($expectedText)) {
        return [pscustomobject]@{ Managed=$false; Reason="StartTimeMissing"; Process=$process; Pid=$process.Id; ExpectedStartTimeUtc=$null; ActualStartTimeUtc=$null; DifferenceSeconds=$null }
    }

    try {
        $expected = [DateTime]::Parse(
            $expectedText,
            [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
        # Pin this process before checking its creation time. Any force fallback
        # later uses the verified Process object rather than looking up a PID again.
        [void]$process.Handle
        $actual = $process.StartTime.ToUniversalTime()
        $difference = [Math]::Abs(($actual - $expected).TotalSeconds)
        $expectedIso = $expected.ToString("o")
        $actualIso = $actual.ToString("o")
        if ($difference -gt 1.0) {
            return [pscustomobject]@{
                Managed=$false
                Reason=("StartTimeMismatch:expected=" + $expectedIso + ";actual=" + $actualIso + ";differenceSeconds=" + $difference.ToString("0.000000", [Globalization.CultureInfo]::InvariantCulture))
                Process=$process
                Pid=$process.Id
                ExpectedStartTimeUtc=$expectedIso
                ActualStartTimeUtc=$actualIso
                DifferenceSeconds=$difference
            }
        }
        $runDirectory = [string](Get-OptionalPropertyValue $Session "launcherRunDirectory")
        $ownership = Read-LauncherOwnership $runDirectory
        if ($null -eq $ownership -or [int]$ownership.processId -ne $process.Id -or
            ([datetimeoffset]$ownership.processStartTimeUtc).UtcDateTime -ne $actual) {
            return [pscustomobject]@{ Managed=$false; Reason="LauncherOwnershipMismatch"; Process=$process; Pid=$process.Id; ExpectedStartTimeUtc=$expectedIso; ActualStartTimeUtc=$actualIso; DifferenceSeconds=$difference }
        }
        $ownershipExecMode = [string](Get-OptionalPropertyValue $ownership 'executionMode')
        if ([string]::IsNullOrWhiteSpace($ownershipExecMode)) { $ownershipExecMode = 'Standard' }
        if ($ownershipExecMode -eq 'Lightweight') {
            $steamPath = [string](Get-OptionalPropertyValue $ownership 'steamGamePath')
            $expectedExe = Join-Path $steamPath 'RimWorld.exe'
            if ([string]::IsNullOrWhiteSpace($steamPath) -or $process.MainModule.FileName -ne $expectedExe -or
                [string](Get-OptionalPropertyValue $ownership 'poolGameRoot') -ne $steamPath) {
                throw 'Lightweight game executable identity differs.'
            }
            $lwStorage = Get-HarnessLightweightStorageConfiguration
            $lwActive = Get-LightweightActiveRecord -ActivePath $lwStorage.ActivePath
            if ($null -eq $lwActive -or -not $lwActive.IsAlive -or [string]$lwActive.Record.runId -cne [string]$ownership.runId -or
                [int]$lwActive.Record.gamePid -ne $process.Id) {
                throw 'Lightweight active lease and game identity differ.'
            }
            $workerPid = [int](Get-OptionalPropertyValue $ownership 'poolWorkerPid')
            $worker = Get-Process -Id $workerPid -ErrorAction Stop
            $worker.Dispose()
            return [pscustomobject]@{
                ExecutionMode='Lightweight'; BaselineFingerprint=''; SlotRoot=''
                RunId=[string]$ownership.runId; WorkerPid=$workerPid
                Managed=$true; Reason="Managed"; Process=$process; Pid=$process.Id
                ExpectedStartTimeUtc=$expectedIso; ActualStartTimeUtc=$actualIso; DifferenceSeconds=$difference
                LaunchMode=(Get-OptionalPropertyValue $ownership "launchMode")
                Offline=(Get-OptionalPropertyValue $ownership 'offline')
                WorkshopPath=[string](Get-OptionalPropertyValue $ownership 'workshopPath')
            }
        }
        $number = [int](Get-OptionalPropertyValue $ownership 'poolSlot')
        if ($number -notin 1..16) { throw 'Missing managed pool slot.' }
        $slot = Join-Path (Resolve-PoolLeaseRoot (Join-Path $runsRoot 'game-pool')) "slot-$number"
        $lease = Get-PoolSlotRecord $slot
        $gameRoot = Join-Path $slot 'game'
        $expectedExe = Join-Path $gameRoot 'RimWorld.exe'
        if ($lease.Status -ne 'Active' -or !$lease.JobName -or $lease.RunId -cne $ownership.runId -or
            $lease.WorkerPid -ne $ownership.poolWorkerPid -or $lease.GamePid -ne $process.Id -or
            $lease.GameStartTicks -ne [string]$actual.Ticks -or $lease.GameExe -ne $expectedExe -or
            $process.MainModule.FileName -ne $expectedExe -or $ownership.poolGameRoot -ne $gameRoot) {
            throw 'Pool lease and game identity differ.'
        }
        $worker = Get-Process -Id $lease.WorkerPid -ErrorAction Stop
        try {
            if ($lease.WorkerStartTicks -ne [string]$worker.StartTime.ToUniversalTime().Ticks) { throw 'Pool worker identity changed.' }
        } finally { $worker.Dispose() }
        return [pscustomobject]@{
            ExecutionMode='Standard'; BaselineFingerprint=$lease.Fingerprint; SlotRoot=$slot
            RunId=$lease.RunId; WorkerPid=$lease.WorkerPid
            Managed=$true; Reason="Managed"; Process=$process; Pid=$process.Id
            ExpectedStartTimeUtc=$expectedIso; ActualStartTimeUtc=$actualIso; DifferenceSeconds=$difference
            LaunchMode=(Get-OptionalPropertyValue $ownership "launchMode")
            Offline=(Get-OptionalPropertyValue $ownership 'offline')
            WorkshopPath=[string](Get-OptionalPropertyValue $ownership 'workshopPath')
        }
    }
    catch {
        return [pscustomobject]@{ Managed=$false; Reason=("StartTimeReadFailed:" + $_.Exception.Message); Process=$process; Pid=$process.Id; ExpectedStartTimeUtc=$expectedText; ActualStartTimeUtc=$null; DifferenceSeconds=$null }
    }
}

function Get-WarmSlotBaseline([string]$SlotRoot) {
    $receipt = [IO.Path]::Combine($SlotRoot, 'baseline.json')
    Assert-PoolRegularPath $receipt
    if (![IO.File]::Exists($receipt)) { return $null }
    return ([IO.File]::ReadAllText($receipt) | ConvertFrom-Json -ErrorAction Stop)
}

function Assert-WarmSteamBaseline([string]$SteamGamePath, $Identity) {
    $root = [IO.DirectoryInfo]::new($SteamGamePath).FullName.TrimEnd('\')
    try {
        $saved = Get-WarmSlotBaseline $Identity.SlotRoot
        if ($saved -and $saved.Fingerprint -eq $Identity.BaselineFingerprint -and $saved.SteamGamePath -eq $root) {
            Assert-PoolSteamBaselineCurrent $saved
            return
        }
    } catch {
        # 快检无法证明源未变时，完整重算并继续使用原有更新拒绝规则。
    }
    if ((Get-PoolSteamBaseline $root).Fingerprint -ne $Identity.BaselineFingerprint) {
        throw '[Updating] Warm session is running on a previous Steam baseline.'
    }
}

function Get-ManagedProcess($Session) {
    $status = Get-ManagedProcessStatus $Session
    if ($status.Managed) { return $status.Process }
    return $null
}

function Wait-WarmPoolSlotReleased([string]$SlotRoot, [string]$ExpectedRunId, [int]$WorkerPid = 0, [int]$TimeoutSeconds = 20) {
    # 停掉游戏进程后，后台租约工作进程仍需短暂时间完成证据收尾与槽位复位；
    # 若此处立刻返回，外层调用方提前结束进程树会误杀工作进程，导致槽位卡在 Active/Quarantined。
    if ([string]::IsNullOrWhiteSpace($SlotRoot) -or -not (Test-Path -LiteralPath $SlotRoot -PathType Container)) {
        return
    }
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            $lease = Get-PoolSlotRecord $SlotRoot
            if ($null -eq $lease) { return }
            if ($lease.Status -eq 'Ready') { return }
            if (-not [string]::IsNullOrWhiteSpace($ExpectedRunId) -and $lease.RunId -cne $ExpectedRunId) { return }
            if ($lease.Status -ne 'Active' -and $lease.Status -ne 'Maintenance') { return }
        } catch {
            # lease.json 正被后台工作进程原子替换时允许短暂重试。
        }
        Start-Sleep -Milliseconds 250
    }
}

function Wait-WarmLightweightLeaseReleased([string]$ExpectedRunId, [int]$TimeoutSeconds = 20) {
    $lwStorage = Get-HarnessLightweightStorageConfiguration
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $active = Get-LightweightActiveRecord -ActivePath $lwStorage.ActivePath -RequireReadable
        if ($null -eq $active -or -not $active.IsAlive) { return }
        if (-not [string]::IsNullOrWhiteSpace($ExpectedRunId) -and [string]$active.Record.runId -cne $ExpectedRunId) { return }
        Start-Sleep -Milliseconds 250
    }
}

function Stop-ManagedProcess($Session) {
    $status = Get-ManagedProcessStatus $Session
    if (-not $status.Managed -and $null -ne $status.Process) {
        throw "WarmSession cannot stop the recorded process: $($status.Reason)."
    }
    if ($status.Managed) {
        Write-Host "[WarmSession] Stopping managed RimWorld PID $($status.Process.Id)."
        # Prefer a Harness-owned graceful shutdown request through the Runtime
        # Agent (game.shutdown -> Root.Shutdown on the main thread), then fall
        # back to an ownership-guarded force kill. The force fallback re-verifies
        # ownership (PID + start time) immediately before terminating; a stale
        # Process object / PID proof is never used directly.
        $graceful = Stop-ManagedProcessGraceful $Session $status.Process
        if (-not $graceful) {
            $recheck = Get-ManagedProcessStatus $Session
            if ($recheck.Managed) {
                Write-Host "[WarmSession] Graceful shutdown did not complete; force fallback with fresh ownership verification (PID $($recheck.Process.Id))."
                Stop-Process -InputObject $recheck.Process -Force -ErrorAction Stop
                if (-not $recheck.Process.WaitForExit(5000)) { throw "The verified warm-session game did not exit." }
            }
            elseif ($recheck.Reason -ne "ProcessMissing") {
                throw "[WarmSession] Ownership re-check failed before force kill (reason=$($recheck.Reason))."
            }
        }
        if ((Get-OptionalPropertyValue $status 'ExecutionMode') -eq 'Lightweight') {
            Wait-WarmLightweightLeaseReleased -ExpectedRunId ([string]$status.RunId)
        } else {
            Wait-WarmPoolSlotReleased -SlotRoot $status.SlotRoot -ExpectedRunId ([string]$status.RunId) -WorkerPid ([int]$status.WorkerPid)
        }
    }
}

function Stop-ManagedProcessGraceful($Session, [System.Diagnostics.Process]$Process) {
    if ($null -eq $Process) {
        return $false
    }
    $runDir = [string](Get-OptionalPropertyValue $Session "launcherRunDirectory")
    if ([string]::IsNullOrWhiteSpace($runDir)) {
        return $false
    }
    $controller = Resolve-WarmRunController $runDir
    if (-not (Test-Path -LiteralPath $controller -PathType Leaf)) {
        return $false
    }

    try {
        $response = Invoke-HarnessAgentCommand -ControllerPath $controller -RunDirectory $runDir -ProcessId $Process.Id -Command 'game.shutdown' -TimeoutSeconds 20
        if ($null -eq $response -or $response.success -ne $true -or $response.result.shutdownRequested -ne $true) {
            return $false
        }
        return $Process.WaitForExit(15000)
    }
    catch {
        return $false
    }

}

function Resolve-WarmRunController([string]$RunDirectory) {
    if ([IO.Directory]::GetParent([IO.Path]::GetFullPath($RunDirectory)).FullName -ne $runsRoot) { throw "Unexpected run directory: $RunDirectory" }
    $path = Join-Path $RunDirectory 'Tools\controller\RimWorldAutoTestHarness.Controller.exe'
    if ($isLightweight -and -not [IO.File]::Exists($path)) {
        $path = Join-Path $script:warmArtifactRoot 'controller\RimWorldAutoTestHarness.Controller.exe'
    }
    Assert-PoolLeasePath $path
    return $path
}

function Invoke-Controller([string[]]$Arguments) {
    # 离线校验使用当前框架；已有会话的旧阶段可能尚不提供启动建议字段。
    if ($Arguments.Count -gt 0 -and $Arguments[0] -eq 'test-plan-validate' -and -not $BuildHarness) {
        $controller = Join-Path $repoRoot 'bin\controller\RimWorldAutoTestHarness.Controller.exe'
    }
    if ($Arguments.Count -gt 1 -and $Arguments[0] -eq '--run-dir') { $controller = Resolve-WarmRunController $Arguments[1] }
    if (-not (Test-Path -LiteralPath $controller)) { throw "Controller executable is missing: $controller" }
    $raw = & $controller @Arguments 2>&1 | Out-String
    $code = $LASTEXITCODE
    $json = $null
    try { $json = $raw | ConvertFrom-Json } catch { }
    return [pscustomobject]@{ ExitCode = $code; Raw = $raw.Trim(); Json = $json }
}

function Require-ControllerSuccess($Call, [string]$Label) {
    if ($Call.ExitCode -ne 0) { throw "$Label failed (exit=$($Call.ExitCode)): $($Call.Raw)" }
    if ($null -eq $Call.Json) { throw "$Label returned non-JSON output: $($Call.Raw)" }
    $ok = Get-OptionalPropertyValue $Call.Json "ok"
    if ($null -ne $ok -and $ok -ne $true) { throw "$Label returned ok=false: $($Call.Raw)" }
}

function Assert-StartPresetIdentity($Report, [string]$RunDirectory, [string]$ExpectedHash, [string]$ExpectedGenerationId = '') {
    $completed = Get-OptionalPropertyValue $Report 'completed'
    $succeeded = Get-OptionalPropertyValue $Report 'succeeded'
    $generationId = [string](Get-OptionalPropertyValue $Report 'generationId')
    if ($completed -isnot [bool] -or -not $completed -or $succeeded -isnot [bool] -or -not $succeeded -or
        (Get-OptionalPropertyValue $Report 'environmentProfile') -ne 'Preset' -or
        (Get-OptionalPropertyValue $Report 'runId') -ne (Split-Path -Leaf $RunDirectory) -or
        (Get-OptionalPropertyValue $Report 'presetFile') -cne $startPresetSnapshotName -or
        (Get-OptionalPropertyValue $Report 'presetSha256') -ne $ExpectedHash -or
        [string]::IsNullOrWhiteSpace($generationId) -or ($ExpectedGenerationId -and $generationId -ne $ExpectedGenerationId)) {
        throw "WarmSession could not verify the loaded startup preset for $RunDirectory. Expected SHA256=$ExpectedHash generationId=$ExpectedGenerationId."
    }
}

function Read-LoadedStartPreset([string]$RunDirectory, [string]$ExpectedHash) {
    $reportPath = Join-Path $RunDirectory 'StartPresetResult.json'
    $report = [IO.File]::ReadAllText($reportPath, [Text.Encoding]::UTF8) | ConvertFrom-Json -ErrorAction Stop
    Assert-StartPresetIdentity $report $RunDirectory $ExpectedHash
    if ($null -eq $report.PSObject.Properties['dependencies'] -or $report.dependencies -isnot [array]) {
        throw "WarmSession startup preset result is missing its dependency list: $reportPath"
    }
    foreach ($dependency in $report.dependencies) {
        $path = [string](Get-OptionalPropertyValue $dependency 'path')
        $hash = [string](Get-OptionalPropertyValue $dependency 'sha256')
        if (-not [IO.Path]::IsPathRooted($path) -or [IO.Path]::GetFullPath($path) -ne $path -or $hash -notmatch '^[a-f0-9]{64}$') {
            throw "WarmSession startup preset result contains an invalid dependency: $reportPath"
        }
    }
    return $report
}

function Assert-LiveStartPreset([string]$RunDirectory, [string]$ExpectedHash, [string]$ExpectedGenerationId) {
    $call = Invoke-Controller @('--run-dir', $RunDirectory, '--connect-timeout', '2', '--request-timeout', '4', '--full', 'call', '--tool', 'rimworld/get_start_preset_result', '--args-json', '{}')
    Require-ControllerSuccess $call 'WarmSession active startup preset'
    Assert-StartPresetIdentity (Get-OptionalPropertyValue $call.Json 'result') $RunDirectory $ExpectedHash $ExpectedGenerationId
}

function Build-HarnessIfRequested([string]$RimWorldRoot) {
    if (-not $BuildHarness) { return }
    if (-not (Test-Path -LiteralPath $buildScript)) { throw "build.bat missing: $buildScript" }
    $previous = $env:RIMWORLD_DIR
    $previousStage = $env:RATH_BUILD_STAGE_ID
    $previousScope = $env:RATH_BUILD_SCOPE
    $previousExecMode = $env:RATH_EXECUTION_MODE
    $script:warmStageId = [guid]::NewGuid().ToString('N')
    try {
        $env:RATH_BUILD_STAGE_ID = $script:warmStageId
        $env:RIMWORLD_DIR = $RimWorldRoot
        $env:RATH_BUILD_SCOPE = 'runtime'
        $env:RATH_EXECUTION_MODE = $effectiveExecutionMode
        # 原生输出只写宿主，避免 Windows PowerShell 5.1 将会话返回值变成对象数组。
        & $buildScript '--no-pause' 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Harness build failed with exit code $LASTEXITCODE." }
        $script:warmArtifactRoot = Get-HarnessBuildStagePath $script:warmStageId -ExecutionMode $effectiveExecutionMode
    }
    finally { $env:RIMWORLD_DIR = $previous; $env:RATH_BUILD_STAGE_ID = $previousStage; $env:RATH_BUILD_SCOPE = $previousScope; $env:RATH_EXECUTION_MODE = $previousExecMode }
    $script:controller = Join-Path $script:warmArtifactRoot 'controller\RimWorldAutoTestHarness.Controller.exe'
}

function Assert-OfflineSessionStartup([string]$RunDirectory, [int]$ProcessId, $OfflinePlan) {
    $modsPath = Join-Path $RunDirectory 'OfflineMods'
    $path = Join-Path $RunDirectory 'OfflineStartup.json'
    $harmonyPath = Join-Path $modsPath $OfflinePlan.HarmonyLinkRelativePath
    Assert-HarnessOfflineStartup -EvidencePath $path -ProcessId $ProcessId -ModsPath $modsPath -HarmonyPath $harmonyPath
    Assert-PoolLeasePath $modsPath
    $rows = Get-Content -LiteralPath (Join-Path $RunDirectory 'PoolMods.json') -Encoding UTF8 -Raw | ConvertFrom-Json
    $packages = @($OfflinePlan.Packages | Where-Object LinkName)
    if (@($rows).Count -ne $packages.Count -or @(Get-ChildItem -LiteralPath $modsPath -Force).Count -ne $rows.Count) { throw 'Pool Mods count changed.' }
    if ($isLightweight) {
        foreach ($package in $packages) {
            $linkPath = Join-Path $modsPath $package.LinkName
            $row = @($rows | Where-Object packageId -eq $package.PackageId)
            $item = Get-Item -LiteralPath $linkPath -Force -ErrorAction Stop
            if ($row.Count -ne 1 -or $row[0].loadedPath -ne $linkPath -or -not [bool](Get-OptionalPropertyValue $row[0] 'linked') -or
                $item.LinkType -ne 'Junction' -or -not [IO.Directory]::Exists($linkPath)) {
                throw "Lightweight offline MOD junction invalid: $($package.PackageId)"
            }
        }
        return
    }
    foreach ($package in $packages) {
        $copy = Join-Path $modsPath $package.LinkName
        $source = if ($package.PackageId -eq 'xyzf.rimworldautotestharness') { Join-Path $RunDirectory 'Tools\RimWorldAutoTestHarness' } else { $package.Path }
        $row = @($rows | Where-Object packageId -eq $package.PackageId)
        Assert-PoolLeasePath $copy
        if ($row.Count -ne 1 -or $row[0].source -ne $source -or $row[0].loadedPath -ne $copy -or
            (Get-PoolPackageDigest $copy) -ne $row[0].sha256 -or (Get-PoolPackageDigest $source) -ne $row[0].sha256) {
            throw "Warm pool package snapshot changed: $($package.PackageId)"
        }
    }
}

function Test-SessionReusable($Session, [string]$RimWorldRoot, [string]$ProfileName, [string]$EnvironmentName, [string[]]$Paths, [string]$RequestedMode, $StartPreset = $null, $OfflinePlan = $null, $OfflineFingerprint = $null, [string]$ProfilePath = '') {
    if ($null -eq $Session) { return [pscustomobject]@{ Reusable = $false; Reason = "SessionManifestMissing" } }
    $version = Get-OptionalPropertyValue $Session "version"
    if ($null -eq $version -or [int]$version -ne $sessionManifestVersion) { return [pscustomobject]@{ Reusable = $false; Reason = "SessionVersionChanged" } }
    $recordedExecMode = [string](Get-OptionalPropertyValue $Session 'executionMode')
    if ([string]::IsNullOrWhiteSpace($recordedExecMode)) { $recordedExecMode = 'Standard' }
    if ($recordedExecMode -ne $effectiveExecutionMode) { return [pscustomobject]@{ Reusable = $false; Reason = 'ExecutionModeChanged' } }
    $recordedMode = [string](Get-OptionalPropertyValue $Session "launchMode")
    if ($recordedMode -notin @("Headless", "NoWindow", "Foreground", "HiddenUI")) { return [pscustomobject]@{ Reusable = $false; Reason = "LaunchModeUnknown" } }
    if ($recordedMode -ne $RequestedMode) { return [pscustomobject]@{ Reusable = $false; Reason = "LaunchModeChanged" } }
    if ([string](Get-OptionalPropertyValue $Session "state") -eq "TAINTED") { return [pscustomobject]@{ Reusable = $false; Reason = "SessionTainted" } }
    if ([string](Get-OptionalPropertyValue $Session "rimWorldPath") -ne $RimWorldRoot) { return [pscustomobject]@{ Reusable = $false; Reason = "RimWorldPathChanged" } }
    if ([string](Get-OptionalPropertyValue $Session "profile") -ne $ProfileName) { return [pscustomobject]@{ Reusable = $false; Reason = "ProfileChanged" } }
    if ([string](Get-OptionalPropertyValue $Session 'profilePath') -ne $ProfilePath) { return [pscustomobject]@{ Reusable = $false; Reason = 'ProfilePathChanged' } }
    if ([string](Get-OptionalPropertyValue $Session "environmentProfile") -ne $EnvironmentName) { return [pscustomobject]@{ Reusable = $false; Reason = "EnvironmentProfileChanged" } }
    # 旧版在线会话没有 offline 字段，按在线会话处理。
    $recordedOffline = Get-OptionalPropertyValue $Session 'offline'
    $requestedOffline = $null -ne $OfflinePlan
    if (($null -ne $recordedOffline -and $recordedOffline -isnot [bool]) -or [bool]$recordedOffline -ne $requestedOffline) {
        return [pscustomobject]@{ Reusable = $false; Reason = 'OfflineModeChanged' }
    }
    if ($requestedOffline -and [string](Get-OptionalPropertyValue $Session 'workshopPath') -ne $OfflinePlan.WorkshopPath) {
        return [pscustomobject]@{ Reusable = $false; Reason = 'WorkshopPathChanged' }
    }
    if ($EnvironmentName -eq 'Preset') {
        $loadedHash = [string](Get-OptionalPropertyValue $Session 'presetSha256')
        $loadedGeneration = [string](Get-OptionalPropertyValue $Session 'presetGenerationId')
        if ($null -eq $StartPreset) { return [pscustomobject]@{ Reusable = $false; Reason = 'PresetSourceUnavailable' } }
        if ($StartPreset.Sha256 -ne $loadedHash) { return [pscustomobject]@{ Reusable = $false; Reason = 'PresetSourceChanged' } }
        if ([string]::IsNullOrWhiteSpace($loadedGeneration) -or $null -eq $Session.PSObject.Properties['presetDependencies'] -or $Session.presetDependencies -isnot [array]) {
            return [pscustomobject]@{ Reusable = $false; Reason = 'PresetIdentityMissing' }
        }
        foreach ($dependency in $Session.presetDependencies) {
            try { $currentHash = Get-FileSha256 $dependency.path }
            catch { return [pscustomobject]@{ Reusable = $false; Reason = "PresetDependencyUnavailable: $($_.Exception.Message)" } }
            if ($currentHash -ne $dependency.sha256) {
                return [pscustomobject]@{ Reusable = $false; Reason = "PresetDependencyChanged: $($dependency.path)" }
            }
        }
    }
    $processStatus = Get-ManagedProcessStatus $Session
    if (-not $processStatus.Managed) { return [pscustomobject]@{ Reusable = $false; Reason = ("ManagedProcessUnavailable:" + $processStatus.Reason) } }
    if ($processStatus.LaunchMode -ne $RequestedMode) { return [pscustomobject]@{ Reusable = $false; Reason = "LauncherModeMismatch" } }
    if (($null -ne $processStatus.Offline -and $processStatus.Offline -isnot [bool]) -or
        [bool]$processStatus.Offline -ne $requestedOffline -or
        ($requestedOffline -and $processStatus.WorkshopPath -ne $OfflinePlan.WorkshopPath)) {
        return [pscustomobject]@{ Reusable = $false; Reason = 'LauncherOfflineModeMismatch' }
    }
    $runDirectory = [string](Get-OptionalPropertyValue $Session "launcherRunDirectory")
    if ([string]::IsNullOrWhiteSpace($runDirectory) -or
        -not (Test-Path -LiteralPath (Join-Path $runDirectory "RuntimeAgentToken.txt") -PathType Leaf)) {
        return [pscustomobject]@{ Reusable = $false; Reason = "AgentRunDirectoryUnavailable" }
    }
    $health = Invoke-Controller @("--run-dir", $runDirectory, "--connect-timeout", "2", "--request-timeout", "4", "status")
    if ($health.ExitCode -ne 0) { return [pscustomobject]@{ Reusable = $false; Reason = "RuntimeUnresponsive" } }
    if ($requestedOffline -and $null -eq $OfflineFingerprint) {
        try { $OfflineFingerprint = Get-OfflineLaunchFingerprint $OfflinePlan }
        catch { return [pscustomobject]@{ Reusable = $false; Reason = "OfflineWorkshopUnavailable: $($_.Exception.Message)" } }
    }
    try { $current = Get-CurrentFingerprint $ProfileName $Paths $OfflineFingerprint -ProfilePath $ProfilePath }
    catch { return [pscustomobject]@{ Reusable = $false; Reason = "FingerprintUnavailable: $($_.Exception.Message)" } }
    if ((Fingerprint-Text $current) -ne (Fingerprint-Text (Get-OptionalPropertyValue $Session "loadedFingerprint"))) {
        return [pscustomobject]@{ Reusable = $false; Reason = "LoadedInputsChanged" }
    }
    if ($requestedOffline) {
        try { Assert-OfflineSessionStartup $runDirectory $processStatus.Pid $OfflinePlan }
        catch { return [pscustomobject]@{ Reusable = $false; Reason = "OfflineStartupUnavailable: $($_.Exception.Message)" } }
    }
    if ($EnvironmentName -eq 'Preset') {
        try { Assert-LiveStartPreset $runDirectory $loadedHash $loadedGeneration }
        catch { return [pscustomobject]@{ Reusable = $false; Reason = 'PresetGenerationChanged' } }
    }
    return [pscustomobject]@{ Reusable = $true; Reason = "TrustedWarmSession" }
}

function Invoke-ProfilePrerequisitePreflight([string]$RimWorldRoot, [string]$ProfileName, $OfflinePlan = $null, [string]$ProfilePath = '') {
    $preflightDir = Join-Path (Join-Path $sessionRoot 'WarmLaunches') ([guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $preflightDir -ErrorAction Stop | Out-Null
    $stages = New-HarnessLaunchStages $preflightDir ([IO.Path]::GetFileName($preflightDir))
    $stages.pending = 'dependencyPreflight'
    $stages.producer = 'WarmSession'
    try {
        $preflightScript = Join-Path $PSScriptRoot 'profile-prerequisites.ps1'
        if (-not (Test-Path -LiteralPath $preflightScript -PathType Leaf)) {
            throw "Prerequisite preflight script missing: $preflightScript"
        }
        $profileRoot = Get-LauncherProfileRoot $repoRoot $ProfileName $ProfilePath
        $profileModsConfig = Join-Path $profileRoot 'Config\ModsConfig.xml'
        if (-not (Test-Path -LiteralPath $profileModsConfig -PathType Leaf)) {
            throw "Profile ModsConfig missing: $profileModsConfig"
        }
        $preflightOut = Join-Path $preflightDir 'ProfilePrerequisitePreflight.json'
        $old = $ErrorActionPreference
        $raw = ''
        $code = 0
        $offlineArguments = @{}
        if ($null -ne $OfflinePlan) { $offlineArguments.OfflinePackages = $OfflinePlan.Packages }
        $profileArguments = if ($ProfilePath) { @{ProfilePath=$ProfilePath} } else { @{ProfileName=$ProfileName} }
        try {
            $ErrorActionPreference = 'Continue'
            $raw = & $preflightScript @profileArguments -RimWorldPath $RimWorldRoot -ModsConfigPath $profileModsConfig -PrerequisiteDeclaration (Join-Path $profileRoot 'Prerequisites.json') -EvidenceOutput $preflightOut @offlineArguments 2>&1 | Out-String
            $code = $LASTEXITCODE
        }
        finally { $ErrorActionPreference = $old }
        $evidence = $null
        if (Test-Path -LiteralPath $preflightOut -PathType Leaf) {
            try {
                $utf8 = New-Object Text.UTF8Encoding($false)
                $evidence = [IO.File]::ReadAllText($preflightOut, $utf8) | ConvertFrom-Json
            }
            catch { }
        }
        $satisfied = $null -ne $evidence -and $evidence.satisfied -eq $true
        if ($code -ne 0 -or -not $satisfied) {
            $detail = if ($null -ne $evidence) { $evidence | ConvertTo-Json -Depth 8 -Compress } else { $raw }
            if ($null -ne $evidence -and $evidence.schemaKind -ceq 'ProfilePrerequisitePreflight' -and $evidence.profile -ceq $ProfileName) {
                Add-HarnessStageRecord $stages $stages.report.runId 'WarmSession' 'inputsInspected' proven 'ProfilePrerequisitePreflight.json'
                Add-HarnessStageRecord $stages $stages.report.runId 'WarmSession' 'dependencyPreflight' blocked 'ProfilePrerequisitePreflight.json' $evidence.message
            }
            throw "WarmSession profile prerequisite preflight FAILED EARLY (profile=$ProfileName exit=$code). $detail"
        }
        Write-Host "[WarmSession] Profile prerequisites satisfied (profile=$ProfileName)."
        $evidence | Add-Member -NotePropertyName warmEvidencePath -NotePropertyValue $preflightOut
        return $evidence
    } catch {
        Write-HarnessLaunchFailure $stages 'PROFILE_PREFLIGHT_FAILED' $_.Exception.Message
        Write-Warning "[WarmSession] Preflight evidence: $preflightDir"
        throw
    }
}

function Read-LauncherOwnership([string]$RunDirectory) {
    try {
        if ([string]::IsNullOrWhiteSpace($RunDirectory) -or
            [IO.Directory]::GetParent([IO.Path]::GetFullPath($RunDirectory)).FullName -ne $runsRoot) { return $null }
        $ownership = Get-Content -LiteralPath (Join-Path $RunDirectory "ProcessOwnership.json") -Raw | ConvertFrom-Json
        if ($ownership.owner -ne "Harness.Launcher" -or $ownership.runId -ne (Split-Path -Leaf $RunDirectory)) { return $null }
        return $ownership
    }
    catch { return $null }
}

function Assert-NewlyOwnedProcess([int]$ProcessId, [string]$RunDirectory, [string]$Context) {
    $ownership = Read-LauncherOwnership $RunDirectory
    if ($null -eq $ownership -or [int]$ownership.processId -ne $ProcessId) { return $false }
    return (Get-ManagedProcessStatus ([pscustomobject]@{pid=$ProcessId; processStartTimeUtc=$ownership.processStartTimeUtc; launcherRunDirectory=$RunDirectory})).Managed
}

function Stop-NewlyOwnedAbortPath([int]$ProcessId, [string]$RunDirectory, [string]$Context) {
    $ownership = Read-LauncherOwnership $RunDirectory
    if ($null -eq $ownership) {
        Write-Warning "[WarmSession] Missing ownership record for $Context; refusing to stop PID $ProcessId."
        return
    }
    $check = Get-ManagedProcessStatus ([pscustomobject]@{pid=$ProcessId; processStartTimeUtc=$ownership.processStartTimeUtc; launcherRunDirectory=$RunDirectory})
    if (-not $check.Managed) {
        Write-Warning "[WarmSession] $Context : ownership re-check failed; refusing force kill of PID $ProcessId."
        return
    }
    Stop-Process -InputObject $check.Process -Force -ErrorAction Stop
}

function Invoke-WarmLauncher([string]$RimWorldRoot, [string]$ProfileName, [string]$EnvironmentName, [string]$LaunchModeName, [int]$TimeoutSeconds = 1200, $StartPreset = $null, $OfflinePlan = $null, [string]$ProfilePath = '') {
    $launchDirectory = Join-Path (Join-Path $sessionRoot 'WarmLaunches') ([guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($launchDirectory)
    $stdoutPath = Join-Path $launchDirectory 'Launcher.stdout.log'
    $stderrPath = Join-Path $launchDirectory 'Launcher.stderr.log'
    Write-Host "[WarmSession] Launcher output: $launchDirectory"
    $profileArgument = if ($ProfilePath) { '-ProfilePath' } else { '-Profile' }
    $profileValue = if ($ProfilePath) { $ProfilePath } else { $ProfileName }
    $words = @($launcher, $RimWorldRoot, $profileValue, $EnvironmentName, $LaunchModeName) | ForEach-Object {
        "'" + [Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($_) + "'"
    }
    $invoke = ('    & {0} -RimWorldPath {1} ' + $profileArgument + ' {2} -EnvironmentProfile {3} -LaunchMode {4} -ExecutionMode ' + $effectiveExecutionMode + ' -NoAutoExit') -f $words
    if ($ModSource.Count) {
        $literalPaths = @($ModSource | ForEach-Object { "'" + [Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($_) + "'" })
        $invoke += " -ModSource @(" + ($literalPaths -join ',') + ")"
    }
    if ($script:warmStageId) { $invoke += " -BuildStageId '$script:warmStageId'" }
    if ($null -ne $OfflinePlan) {
        $quotedWorkshopPath = [Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($OfflinePlan.WorkshopPath)
        $invoke += " -Offline -WorkshopPath '$quotedWorkshopPath'"
    }
    $presetHandoffPath = $null
    if ($null -ne $StartPreset) {
        $presetHandoffPath = Join-Path $launchDirectory 'PresetHandoff.json'
        $quotedPath = [Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($presetHandoffPath)
        $invoke += " -PresetFile '$quotedPath'"
    }
    $launchCommand = @(
        '[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)'
        '$ErrorActionPreference = "Stop"'
        '$ProgressPreference = "SilentlyContinue"'
        'try {'
        '    $global:LASTEXITCODE = $null'
        $invoke
        '    if ($null -eq $LASTEXITCODE) { throw "Launcher ended without an exit code." }'
        '    exit $LASTEXITCODE'
        '} catch { [Console]::Error.WriteLine($_.Exception.ToString()); exit 2 }'
    ) -join [Environment]::NewLine
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($launchCommand))
    # PowerShell 7 and Windows PowerShell have different built-in module paths.
    $hostExe = Join-Path $PSHOME $(if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh.exe' } else { 'powershell.exe' })
    $worker = $null
    try {
        if ($presetHandoffPath) { [IO.File]::WriteAllBytes($presetHandoffPath, $StartPreset.Bytes) }
        $hostArgs = '-NoProfile -NonInteractive -OutputFormat Text -EncodedCommand ' + $encoded
        $worker = Start-HarnessWorker $hostExe $hostArgs $stdoutPath $stderrPath
        # The game outlives this launcher under -NoAutoExit. A pipeline EOF
        # or Start-Process -Wait can include descendants and never arrive.
        $exited = $worker.WaitForExit($TimeoutSeconds * 1000)
        if (-not $exited) {
            $worker.Kill()
            if (-not $worker.WaitForExit(5000)) { throw "Warm launcher PID $($worker.Id) exceeded its timeout and did not exit. Logs: $launchDirectory" }
        }
        $code = $worker.ExitCode
        $outputStream = [IO.File]::Open($stdoutPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
        $reader = [IO.StreamReader]::new($outputStream, [Text.Encoding]::UTF8, $true)
        try { $launchRaw = $reader.ReadToEnd() }
        finally { $reader.Dispose() }
        $reported = [regex]::Matches($launchRaw, '(?m)^\[Harness Launcher\] Run directory:\s*(.+)$')
        $runDirectory = if ($reported.Count -gt 0) { $reported[$reported.Count - 1].Groups[1].Value.Trim() } else { $null }
        $outcome = [ordered]@{ launcherPid=$worker.Id; exitCode=$code; timedOut=(-not $exited); runDirectory=$runDirectory }
        $outcome.launchStages = Read-HarnessLaunchSnapshot -RunDirectory $runDirectory -RequesterPid $worker.Id
        Write-Utf8NoBom (Join-Path $launchDirectory 'LaunchResult.json') ($outcome | ConvertTo-Json -Depth 10)
        if (-not $exited -or $code -ne 0 -or -not $runDirectory) {
            $ownership = Read-LauncherOwnership $runDirectory
            if ($null -ne $ownership) {
                Stop-NewlyOwnedAbortPath -ProcessId $ownership.processId -RunDirectory $runDirectory -Context 'warm-launcher-failed'
            }
            throw "Warm launcher failed (exit=$code timedOut=$(-not $exited) reportedRun=$runDirectory). Logs: $launchDirectory"
        }
        return $runDirectory
    }
    finally {
        if ($null -ne $worker) { $worker.Dispose() }
        if ($presetHandoffPath) {
            try { [IO.File]::Delete($presetHandoffPath) }
            catch { Write-Warning "[WarmSession] Could not remove the startup preset handoff file: $presetHandoffPath" }
        }
    }
}

function Start-NewSession([string]$RimWorldRoot, [string]$ProfileName, [string]$EnvironmentName, [string[]]$Paths, [string]$LaunchModeName, $StartPreset = $null, $OfflinePlan = $null, $OfflineFingerprint = $null, [string]$ProfilePath = '', $Preflight = $null) {
    # 重建新会话且未请求临时构建时，清空从旧清单继承的 buildStageId，避免误用已过期的临时构建目录。
    if (-not $BuildHarness) {
        $script:warmStageId = ''
        $script:warmArtifactRoot = Join-Path $repoRoot 'bin'
        $script:controller = Join-Path $script:warmArtifactRoot 'controller\RimWorldAutoTestHarness.Controller.exe'
    }
    if ($null -eq $Preflight) { $Preflight = Invoke-ProfilePrerequisitePreflight $RimWorldRoot $ProfileName $OfflinePlan -ProfilePath $ProfilePath }
    if ($LaunchModeName -notin @('Headless', 'NoWindow')) {
        $existing = @(Get-Process RimWorld -ErrorAction SilentlyContinue)
        if ($existing.Count -gt 0) { throw "WarmSession $LaunchModeName refuses to start while an unmanaged RimWorld is running. PID(s): $(@($existing | ForEach-Object { $_.Id }) -join ', ')" }
    }

    Write-Host "[WarmSession] Launching RimWorld once for persistent reuse. Environment=$EnvironmentName LaunchMode=$LaunchModeName"
    $runDirectory = Invoke-WarmLauncher $RimWorldRoot $ProfileName $EnvironmentName $LaunchModeName -StartPreset $StartPreset -OfflinePlan $OfflinePlan -ProfilePath $ProfilePath

    $ownership = Get-Content -LiteralPath (Join-Path $runDirectory "ProcessOwnership.json") -Raw | ConvertFrom-Json
    if (-not (Assert-NewlyOwnedProcess -ProcessId $ownership.processId -RunDirectory $runDirectory -Context "new-session")) {
        throw "Could not verify the game process recorded by this launch."
    }
    $process = Get-Process -Id $ownership.processId -ErrorAction Stop

    try {
        if ($null -ne $OfflinePlan) { Assert-OfflineSessionStartup $runDirectory $process.Id $OfflinePlan }
        $presetProof = if ($null -ne $StartPreset) { Read-LoadedStartPreset $runDirectory $StartPreset.Sha256 } else { $null }
        $agentToken = [IO.File]::ReadAllText((Join-Path $runDirectory 'RuntimeAgentToken.txt')).Trim()
        $safeProfile = [regex]::Replace($ProfileName, '[^A-Za-z0-9_-]', '_')
        $baselineSave = "RimAutoTestWarm_" + $safeProfile + "_" + $EnvironmentName
        $initArguments = @("--run-dir", $runDirectory, "--request-timeout", "180", "warm-init", "--save-name", $baselineSave)
        if ($null -ne $presetProof) { $initArguments += '--read-start-preset' }
        $init = Invoke-Controller $initArguments
        Require-ControllerSuccess $init "WarmSession baseline initialization"
        if ($null -ne $presetProof) {
            Assert-StartPresetIdentity (Get-OptionalPropertyValue $init.Json 'startPresetResult') $runDirectory $presetProof.presetSha256 $presetProof.generationId
        }

        $postReady = Get-OptionalPropertyValue $init.Json 'postReady'
        $mapId = [string](Get-OptionalPropertyValue $postReady "mapId")
        $mapCount = Get-OptionalPropertyValue $postReady "mapCount"
        $ticks = Get-OptionalPropertyValue $postReady "ticksGame"
        if ([string]::IsNullOrWhiteSpace($mapId) -or $null -eq $mapCount -or [int]$mapCount -lt 1 -or $null -eq $ticks) {
            throw "WarmSession could not record baseline mapId/mapCount/ticksGame."
        }

        # Reacquire the process immediately before persisting identity. The Process
        # object captured just after launcher return can expose a stale/timezone-shifted
        # StartTime on some PowerShell/.NET combinations. A fresh object is also what
        # later reuse checks use, so record identity from the same observation model.
        $identityProcess = Get-Process -Id $process.Id -ErrorAction Stop
        if ($identityProcess.ProcessName -ne "RimWorld") {
            throw "WarmSession could not establish process identity after launch: unexpected process name $($identityProcess.ProcessName)."
        }
        $identityStartTimeUtc = $identityProcess.StartTime.ToUniversalTime().ToString("o")

        $normalizedPaths = @(Normalize-TrackedPaths $Paths)
        $loadedFingerprint = Get-CurrentFingerprint $ProfileName $normalizedPaths $OfflineFingerprint -ProfilePath $ProfilePath
        $probePolicyDirectory = Join-Path $runDirectory 'Tools\RimWorldAutoTestHarness\1.7\Assemblies\ProbePolicies'
        if ($isLightweight -and -not [IO.Directory]::Exists($probePolicyDirectory)) {
            $probePolicyDirectory = Join-Path $harnessModSource '1.7\Assemblies\ProbePolicies'
        }
        $loadedPolicyFiles = if ([IO.Directory]::Exists($probePolicyDirectory)) { @(Get-PoolInputFiles $probePolicyDirectory | Where-Object Name -ne 'Core.xml') } else { @() }
        $loadedProbePolicies = @(Get-ProbePolicyFileFingerprints $loadedPolicyFiles)
        if ((ConvertTo-Json -InputObject $loadedProbePolicies -Compress) -cne (ConvertTo-Json -InputObject $loadedFingerprint.profileProbePolicies -Compress)) {
            throw 'WarmSession profile Probe policies changed during startup. Retry after the profile files are stable.'
        }
        $session = [ordered]@{
            version = $sessionManifestVersion
            executionMode = $effectiveExecutionMode
            modsLinked = $isLightweight
            buildStageId = $script:warmStageId
            sessionId = [Guid]::NewGuid().ToString("N")
            state = "READY"
            createdAtUtc = [DateTime]::UtcNow.ToString("o")
            rimWorldPath = $RimWorldRoot
            profile = $ProfileName
            profilePath = $ProfilePath
            profileSourcePath = Get-LauncherProfileRoot $repoRoot $ProfileName $ProfilePath
            environmentProfile = $EnvironmentName
            pid = $identityProcess.Id
            processStartTimeUtc = $identityStartTimeUtc
            launcherRunDirectory = $runDirectory
            agentToken = $agentToken
            launchMode = $LaunchModeName
            offline = $null -ne $OfflinePlan
            baselineSaveName = $baselineSave
            baselineMapId = $mapId
            baselineMapCount = [int]$mapCount
            baselineTicksGame = [long]$ticks
            resetCount = 0
            trackedPaths = $normalizedPaths
            prerequisitePreflight = [ordered]@{
                satisfied = [bool]$preflight.satisfied
                declared = [bool]$preflight.declared
                declarationPath = [string]$preflight.prerequisiteDeclaration
                evidencePath = $preflight.warmEvidencePath
            }
            loadedFingerprint = $loadedFingerprint
            lastRun = $null
        }
        if ($null -ne $OfflinePlan) {
            $session.workshopPath = $OfflinePlan.WorkshopPath
            $session.modSources = @($ModSource)
            if ((Fingerprint-Text (Get-OfflineLaunchFingerprint $OfflinePlan)) -ne (Fingerprint-Text $OfflineFingerprint)) {
                throw "WarmSession offline launch inputs changed during startup. Retry after the local files are stable."
            }
        }
        if ($null -ne $presetProof) {
            $session.presetSourcePath = $StartPreset.SourcePath
            $session.presetFile = $presetProof.presetFile
            $session.presetSha256 = $presetProof.presetSha256
            $session.presetGenerationId = $presetProof.generationId
            $session.presetDependencies = $presetProof.dependencies
        }

        $identityCheck = Get-ManagedProcessStatus ([pscustomobject]$session)
        if (-not $identityCheck.Managed -or $identityCheck.LaunchMode -ne $LaunchModeName) {
            throw "WarmSession could not establish stable process identity after launch. reason=$($identityCheck.Reason)"
        }
        if (($null -ne $identityCheck.Offline -and $identityCheck.Offline -isnot [bool]) -or
            [bool]$identityCheck.Offline -ne $session.offline -or
            ($session.offline -and $identityCheck.WorkshopPath -ne $session.workshopPath)) {
            throw "WarmSession launcher ownership did not match the requested offline mode and Workshop path."
        }

        Write-Session $session
        Write-Host "[WarmSession] READY PID=$($identityProcess.Id) environment=$EnvironmentName baseline=$baselineSave map=$mapId mapCount=$mapCount ticks=$ticks"
        return (Read-Session)
    }
    catch {
        Stop-NewlyOwnedAbortPath -ProcessId $process.Id -RunDirectory $runDirectory -Context "new-session-initialization"
        throw
    }
}

function Ensure-Session([string]$RimWorldRoot, [string]$ProfileName, [string]$EnvironmentName, [string[]]$Paths, [string]$LaunchModeName, $StartPreset = $null, $OfflinePlan = $null, [string]$ProfilePath = '', $Preflight = $null) {
    $offlineFingerprint = if ($null -ne $OfflinePlan) { Get-OfflineLaunchFingerprint $OfflinePlan } else { $null }
    $existingSession = Read-Session
    $effectivePaths = @(Normalize-TrackedPaths $Paths)
    if ($effectivePaths.Count -eq 0 -and $null -ne $existingSession) {
        $effectivePaths = @(Normalize-TrackedPaths @(Get-OptionalPropertyValue $existingSession "trackedPaths"))
    }
    $check = Test-SessionReusable $existingSession $RimWorldRoot $ProfileName $EnvironmentName $effectivePaths $LaunchModeName $StartPreset $OfflinePlan $offlineFingerprint -ProfilePath $ProfilePath
    if (-not $ForceRestart -and -not $BuildHarness -and $check.Reusable) {
        if ($null -ne $StartPreset -and $StartPreset.SourcePath -ne $existingSession.presetSourcePath) {
            $existingSession.presetSourcePath = $StartPreset.SourcePath
            Write-Session $existingSession
        }
        Write-Host "[WarmSession] Reusing PID $($existingSession.pid) in $LaunchModeName mode. No RimWorld restart required."
        return $existingSession
    }
    if (-not $ForceRestart -and $check.Reason -eq "RuntimeUnresponsive") {
        throw "The owned game did not answer the health check. Inspect listener-status or retry after the current operation finishes. Use -ForceRestart to replace this session."
    }
    if ($null -ne $existingSession) {
        Write-Host "[WarmSession] Existing session cannot be reused: $($check.Reason)"
        $identity = Get-ManagedProcessStatus $existingSession
        if ($identity.Managed) {
            Stop-ManagedProcess $existingSession
        }
        elseif ($null -ne $identity.Process) {
            throw "WarmSession preserved the existing manifest because recorded PID $($identity.Pid) is still alive but failed identity verification. reason=$($identity.Reason). Close that RimWorld manually or inspect WarmRuntimeSession.json before retrying."
        }
    }
    Save-PreviousWarmManifest
    return Start-NewSession $RimWorldRoot $ProfileName $EnvironmentName $effectivePaths $LaunchModeName $StartPreset $OfflinePlan $offlineFingerprint -ProfilePath $ProfilePath -Preflight $Preflight
}

function Reset-Session($Session) {
    if ($null -eq (Get-ManagedProcess $Session)) { throw "WarmSession reset requires the managed RimWorld process." }
    $runDirectory = [string]$Session.launcherRunDirectory
    $arguments = @("--run-dir", $runDirectory, "--request-timeout", "180", "warm-reset", "--save-name", [string]$Session.baselineSaveName,
        "--baseline-map-id", [string]$Session.baselineMapId, "--baseline-map-count", [string]$Session.baselineMapCount)
    if ($Session.environmentProfile -eq 'Preset') { $arguments += '--read-start-preset' }
    $reset = Invoke-Controller $arguments
    Require-ControllerSuccess $reset "WarmSession baseline reset"

    if ($Session.environmentProfile -eq 'Preset') {
        Assert-StartPresetIdentity (Get-OptionalPropertyValue $reset.Json 'startPresetResult') $runDirectory $Session.presetSha256 $Session.presetGenerationId
    }
    $loadedTicks = Get-OptionalPropertyValue $reset.Json "loadedTicksGame"
    $postReady = Get-OptionalPropertyValue $reset.Json "postReady"
    $postMapId = [string](Get-OptionalPropertyValue $postReady "mapId")
    $postMapCount = Get-OptionalPropertyValue $postReady "mapCount"
    $postTicks = Get-OptionalPropertyValue $postReady "ticksGame"
    if ($postMapId -ne [string]$Session.baselineMapId -or
        $null -eq $postMapCount -or [int]$postMapCount -ne [int]$Session.baselineMapCount -or
        $null -eq $postTicks -or $null -eq $loadedTicks) {
        throw "WarmSession post-load readiness mismatch. mapId=$postMapId mapCount=$postMapCount ticks=$postTicks loadedTicks=$loadedTicks expectedMap=$($Session.baselineMapId) expectedMapCount=$($Session.baselineMapCount)"
    }

    $tickDrift = [long]$postTicks - [long]$Session.baselineTicksGame
    $Session.state = "READY"
    $Session.resetCount = [int]$Session.resetCount + 1
    $Session | Add-Member -NotePropertyName lastResetAtUtc -NotePropertyValue ([DateTime]::UtcNow.ToString("o")) -Force
    $Session | Add-Member -NotePropertyName lastResetLoadedTicksGame -NotePropertyValue ([long]$loadedTicks) -Force
    $Session | Add-Member -NotePropertyName lastResetTicksGame -NotePropertyValue ([long]$postTicks) -Force
    $Session | Add-Member -NotePropertyName lastResetTickDrift -NotePropertyValue $tickDrift -Force
    Write-Session $Session
    Write-Host "[WarmSession] Baseline restored in PID $($Session.pid). resetCount=$($Session.resetCount) tickDrift=$tickDrift"
    return (Read-Session)
}

function Save-RunEvidence($Session, [string]$PlanPath, [string]$ControllerOutput, [int]$ExitCode,
    [string]$ResultJson, [string]$AttemptId, [string]$EvidenceFailure, [string]$EvidenceId) {
    $null = Get-HarnessModeRunsRoot -ExecutionMode $effectiveExecutionMode -ReadOnly
    $directory = Join-Path $warmEvidenceRoot $EvidenceId
    Assert-PoolInputDirectory $directory
    $runDirectory = [string]$Session.launcherRunDirectory
    if (!$EvidenceFailure) {
        Write-Utf8NoBom (Join-Path $directory 'TestPlanResult.json') $ResultJson
        foreach ($name in @("RuntimeHealth.json", "RuntimeTelemetry.jsonl")) {
            $source = Join-Path $runDirectory $name
            if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $directory $name) -Force }
        }
        # Generic UI/runtime suites may emit richer structured evidence beside the
        # fixed TestPlan artifacts. Preserve only explicitly named Harness-owned
        # evidence roots/files; never copy Player.log (it contains the live token)
        # or an unbounded run directory wholesale.
        foreach ($name in @("UiCapabilityInventory.json", "CapabilityInventory.json", "SuiteResult.json")) {
            $source = Join-Path $runDirectory $name
            if (Test-Path -LiteralPath $source -PathType Leaf) {
                Copy-Item -LiteralPath $source -Destination (Join-Path $directory $name) -Force
            }
        }
        foreach ($name in @("UiEvidence", "CaseEvidence")) {
            $source = Join-Path $runDirectory $name
            if (Test-Path -LiteralPath $source -PathType Container) {
                Copy-Item -LiteralPath $source -Destination (Join-Path $directory $name) -Recurse -Force
            }
        }
    }
    Write-Utf8NoBom (Join-Path $directory "ControllerOutput.txt") $ControllerOutput
    $meta = [ordered]@{
        version = 1
        createdAtUtc = [DateTime]::UtcNow.ToString("o")
        sessionId = [string]$Session.sessionId
        executionMode = $effectiveExecutionMode
        modsLinked = $isLightweight
        launcherRunDirectory = $runDirectory
        launchStages = Read-HarnessLaunchSnapshot -RunDirectory $runDirectory -GamePid $Session.pid
        attemptId = $AttemptId
        evidenceFailure = $EvidenceFailure
        pid = [int]$Session.pid
        profile = [string](Get-OptionalPropertyValue $Session 'profile')
        profilePath = [string](Get-OptionalPropertyValue $Session 'profilePath')
        environmentProfile = [string]$Session.environmentProfile
        launchMode = [string]$Session.launchMode
        plan = [IO.Path]::GetFullPath($PlanPath)
        controllerExitCode = $ExitCode
        harnessHead = $(try { if (Get-Command git -ErrorAction SilentlyContinue) { (& git -C $repoRoot rev-parse HEAD 2>$null | Out-String).Trim() } else { '' } } catch { '' })
        controllerSha256 = Get-FileSha256 (Resolve-WarmRunController $runDirectory)
    }
    if ($Session.environmentProfile -eq 'Preset') {
        $meta.presetSha256 = $Session.presetSha256
        $meta.presetGenerationId = $Session.presetGenerationId
    }
    Write-Utf8NoBom (Join-Path $directory "WarmRunEvidence.json") ($meta | ConvertTo-Json -Depth 10)
    return $directory
}

function Run-PlanInSession([string]$RimWorldRoot, [string]$ProfileName, [string]$EnvironmentName, [string[]]$Paths, [string]$LaunchModeName, [string]$PlanPath, $StartPreset = $null, $OfflinePlan = $null, [string]$EvidenceId, [string]$ProfilePath = '', $Preflight = $null) {
    $session = Ensure-Session $RimWorldRoot $ProfileName $EnvironmentName $Paths $LaunchModeName $StartPreset $OfflinePlan -ProfilePath $ProfilePath -Preflight $Preflight
    if ([string]$session.state -ne "READY") {
        try { $session = Reset-Session $session }
        catch {
            $session.state = "TAINTED"
            try { Write-Session $session } finally { Stop-ManagedProcess $session }
            throw
        }
    }
    $runDirectory = [string]$session.launcherRunDirectory
    $launchId = [IO.DirectoryInfo]::new($runDirectory).Name
    if ([IO.Path]::GetDirectoryName($runDirectory) -ne (Get-HarnessModeRunsRoot -ExecutionMode $effectiveExecutionMode -ReadOnly)) { throw "常驻会话运行目录与测试盘不符：$runDirectory" }
    $sourceSummary = Read-HarnessRunSummary $launchId
    Set-HarnessRunSummary $EvidenceId @{status='Running'; executionMode=$effectiveExecutionMode; modsLinked=$isLightweight; launcherRunId=$launchId; profile=$ProfileName; profilePath=$ProfilePath; profileSourcePath=(Get-LauncherProfileRoot $repoRoot $ProfileName $ProfilePath); slot=$sourceSummary.slot; gameVersion=$sourceSummary.gameVersion; dependencies=$sourceSummary.dependencies; gameFingerprint=$sourceSummary.gameFingerprint}
    foreach ($name in @("TestPlanResult.json", "RuntimeHealth.json", "RuntimeTelemetry.jsonl")) {
        $path = Join-Path $runDirectory $name
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
    # Optional suite evidence is also per-run. Remove only the bounded,
    # Harness-owned names that Save-RunEvidence understands so a later warm run
    # can never inherit an earlier case's capability or UI snapshot artifacts.
    foreach ($name in @("UiCapabilityInventory.json", "CapabilityInventory.json", "SuiteResult.json")) {
        $path = Join-Path $runDirectory $name
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            Remove-Item -LiteralPath $path -Force
        }
    }
    foreach ($name in @("UiEvidence", "CaseEvidence")) {
        $path = Join-Path $runDirectory $name
        if (Test-Path -LiteralPath $path -PathType Container) {
            Remove-Item -LiteralPath $path -Recurse -Force
        }
    }

    $session.state = "RUNNING"
    Write-Session $session
    Write-Host "[WarmSession] Running TestPlan in persistent PID $($session.pid): $PlanPath"
    $call = Invoke-Controller @("--run-dir", $runDirectory, "--request-timeout", "180", "test-plan", "--file", $PlanPath)
    $resultPath = Join-Path $runDirectory "TestPlanResult.json"
    $healthPath = Join-Path $runDirectory "RuntimeHealth.json"
    try {
        $rawResult = [IO.File]::ReadAllText($resultPath)
        $result = $rawResult | ConvertFrom-Json -ErrorAction Stop
        $attempt = Get-HarnessPlanAttempt $result $call.Json ([IO.DirectoryInfo]::new($runDirectory).Name)
        $health = Read-HarnessResultObject $healthPath
    } catch {
        $failure = $_.Exception.Message
        try { $evidenceDir = Save-RunEvidence $session $PlanPath $call.Raw $call.ExitCode -EvidenceFailure $failure -EvidenceId $EvidenceId }
        finally {
            $session.state = "TAINTED"
            try { Write-Session $session } finally { Stop-ManagedProcess $session }
        }
        throw "WarmSession TestPlan evidence failed: $failure. See $evidenceDir"
    }
    try {
        $evidenceDir = Save-RunEvidence $session $PlanPath $call.Raw $call.ExitCode $rawResult $attempt -EvidenceId $EvidenceId
        Set-HarnessRunSummary $EvidenceId @{overallStatus=$result.summary.overallStatus; cases=@($result.cases | Select-Object id,status)}
    } catch {
        # 证据或摘要写入失败时，不能让异常跳过受控停止。
        $session.state = "TAINTED"
        try { Write-Session $session } finally { Stop-ManagedProcess $session }
        throw
    }
    $cases = @(Get-OptionalPropertyValue $result "cases")
    $lastCase = if ($cases.Count -gt 0) { $cases[$cases.Count - 1] } else { $null }
    $decision = Get-OptionalPropertyValue $lastCase "isolationDecision"
    $decisionKind = [string](Get-OptionalPropertyValue $decision "kind")
    $healthStatus = [string](Get-OptionalPropertyValue $health "status")
    $isolationStopped = (Get-OptionalPropertyValue $result "isolationStopped") -eq $true
    $resetPerformed = $false
    $finalExit = $call.ExitCode
    $unsafe = $healthStatus -in @("ERROR", "FATAL") -or $decisionKind -eq "AbortUntrusted" -or [string]::IsNullOrWhiteSpace($decisionKind)

    if ($unsafe) {
        $session.state = "TAINTED"
        $session.lastRun = [ordered]@{ plan = $PlanPath; evidenceDirectory = $evidenceDir; exitCode = $call.ExitCode; isolationDecision = $decisionKind; runtimeHealth = $healthStatus; resetPerformed = $false; endedAtUtc = [DateTime]::UtcNow.ToString("o") }
        try { Write-Session $session } finally { Stop-ManagedProcess $session }
        Write-Host "[WarmSession] Session TAINTED; next run will restart RimWorld. Evidence: $evidenceDir"
        if ($finalExit -eq 0) { $finalExit = 2 }
        return [pscustomobject]@{ ExitCode = $finalExit; EvidenceDirectory = $evidenceDir; Pid = $session.pid; Decision = $decisionKind; ResetPerformed = $false }
    }

    if ($decisionKind -eq "RequireStrongIsolation") {
        $session.state = "NEEDS_RESET"
    }
    elseif ($decisionKind -eq "ContinueSameSession") { $session.state = "READY" }
    else {
        $session.state = "TAINTED"
        try { Write-Session $session } finally { Stop-ManagedProcess $session }
        return [pscustomobject]@{ ExitCode = 2; EvidenceDirectory = $evidenceDir; Pid = $session.pid; Decision = $decisionKind; ResetPerformed = $false }
    }

    if ($isolationStopped) { $finalExit = 2 }
    $session.lastRun = [ordered]@{ plan = $PlanPath; evidenceDirectory = $evidenceDir; exitCode = $call.ExitCode; isolationDecision = $decisionKind; runtimeHealth = $healthStatus; resetPerformed = $resetPerformed; endedAtUtc = [DateTime]::UtcNow.ToString("o") }
    Write-Session $session
    Write-Host "[WarmSession] Run complete. PID=$($session.pid) decision=$decisionKind reset=$resetPerformed evidence=$evidenceDir"
    return [pscustomobject]@{ ExitCode = $finalExit; EvidenceDirectory = $evidenceDir; Pid = $session.pid; Decision = $decisionKind; ResetPerformed = $resetPerformed }
}

Assert-PoolLeasePath $sessionRoot
if ($Command -in @('status','stop') -and -not [IO.Directory]::Exists($sessionRoot)) {
    if ($Command -eq 'status') { Write-Host '[WarmSession] No session manifest.'; exit 1 }
    Write-Host '[WarmSession] Already stopped.'
    exit 0
}
$warmCommandLock = $null
if ($Command -ne 'status') {
    [void][IO.Directory]::CreateDirectory($sessionRoot)
    $warmCommandLock = Open-PoolLeaseLock (Join-Path $sessionRoot 'warm-command.lock')
    if (!$warmCommandLock) { throw 'WarmSession is processing another command.' }
}
try {
Assert-PoolLeasePath $sessionPath
$manifest = Read-Session
if (!$manifest -and [IO.File]::Exists($sessionPath)) { throw "Unreadable session manifest: $sessionPath" }
if ($manifest -and $Command -eq 'status' -and [int](Get-OptionalPropertyValue $manifest 'version') -ne $sessionManifestVersion) {
    Write-Host '[WarmSession] Legacy manifest is archived in place. reusable=False reason=SessionVersionChanged'
    exit 1
}
if ($manifest -and $Command -ne 'stop') {
    $recordedStage = [string](Get-OptionalPropertyValue $manifest 'buildStageId')
    if ($recordedStage -match '^[a-fA-F0-9]{32}$') {
        $script:warmStageId = $recordedStage
        $script:warmArtifactRoot = Get-HarnessBuildStagePath $recordedStage -ExecutionMode $effectiveExecutionMode
        $script:controller = Join-Path $script:warmArtifactRoot 'controller\RimWorldAutoTestHarness.Controller.exe'
    }
}
if ($Command -eq "status" -and $null -eq $manifest) { Write-Host "[WarmSession] No session manifest."; exit 1 }
if ($Command -eq "stop" -and $null -eq $manifest) { Write-Host "[WarmSession] Already stopped."; exit 0 }

if ($Command -eq 'status' -and -not $PSBoundParameters.ContainsKey('RimWorldPath')) {
    $RimWorldPath = [string]$manifest.rimWorldPath
}
if ([string]::IsNullOrWhiteSpace($RimWorldPath) -and $null -ne $manifest) { $RimWorldPath = [string]$manifest.rimWorldPath }
$profileReadFailure = ''
if ($Command -ne 'stop') {
    $profileSelection = Resolve-LauncherProfile $repoRoot $Profile $ProfilePath ($PSBoundParameters.ContainsKey('Profile')) ($PSBoundParameters.ContainsKey('ProfilePath')) -InheritedSession $manifest -SkipInputValidation
    $Profile = $profileSelection.Name
    $ProfilePath = $profileSelection.Path
    $profileRoot = $profileSelection.Root
    try { Assert-LauncherProfileInputs $profileRoot }
    catch {
        if ($Command -ne 'status') { throw }
        $profileReadFailure = $_.Exception.Message
    }
}
if (@($TrackedPath).Count -eq 0 -and $null -ne $manifest) { $TrackedPath = @($manifest.trackedPaths) }
$manifestEnvironment = [string](Get-OptionalPropertyValue $manifest 'environmentProfile')
$startPreset = $null
$presetReadFailure = ''
if ($Command -ne 'stop') {
    $presetSpecified = $PSBoundParameters.ContainsKey('PresetFile')
    if (-not $presetSpecified -and [string]::IsNullOrWhiteSpace($EnvironmentProfile)) { $EnvironmentProfile = $manifestEnvironment }
    $inheritedPresetPath = if ($manifestEnvironment -eq 'Preset') { [string](Get-OptionalPropertyValue $manifest 'presetSourcePath') } else { '' }
    $selection = Resolve-LauncherStartEnvironment $EnvironmentProfile 'LeanLocal' $PresetFile $presetSpecified $inheritedPresetPath
    $EnvironmentProfile = $selection.EnvironmentName
    if ($EnvironmentProfile -eq 'Preset') {
        try { $startPreset = Read-LauncherStartPreset $selection.PresetPath }
        catch {
            if ($Command -ne 'status') { throw }
            $presetReadFailure = $_.Exception.Message
        }
    }
}
$hasPlan = $Command -in @('run', 'ensure') -and -not [string]::IsNullOrWhiteSpace($Plan)
if ($Command -eq 'run' -and -not $hasPlan) { throw '-Plan is required for warm-session run.' }
$planPath = ''
$planStream = $null
try {
    $graphicsRequirement = ''
    if ($hasPlan) {
        $planPath = Resolve-PowerShellFileSystemPath $Plan
        if (-not (Test-Path -LiteralPath $planPath -PathType Leaf)) { throw "TestPlan does not exist: $planPath" }
        if ([IO.Path]::GetExtension($planPath) -ne '.xml') { throw "TestPlan file must have a .xml extension: $planPath" }
        # 保持输入可共享读取，确保启动前分析的计划和 Controller 读取的计划一致。
        $planStream = [IO.File]::Open($planPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        if ($Command -eq 'run') {
            $planEvidence = Join-Path $warmEvidenceRoot $planEvidenceId
            Assert-HarnessStoragePath $planEvidence
            [void][IO.Directory]::CreateDirectory($warmEvidenceRoot)
            New-Item -ItemType Directory -Path $planEvidence -ErrorAction Stop | Out-Null
            $snapshot = Join-Path $planEvidence 'TestPlan.xml'
            [IO.File]::Copy($planPath,$snapshot,$false)
            Set-HarnessRunSummary $planEvidenceId @{planSha256=Get-FileSha256 $snapshot}
        }
    }

    if ($Command -ne 'stop' -and [string]::IsNullOrWhiteSpace($RimWorldPath)) { throw "RimWorldPath is required. Pass -RimWorldPath, set RIMWORLD_DIR, or configure it via launcher/configure-mode.ps1." }
    $RimWorldPath = Resolve-PowerShellFileSystemPath $RimWorldPath
    if ($Command -ne 'stop') {
        if ($isLightweight) {
            [void](Get-LightweightGameInfo -SteamGamePath $RimWorldPath)
        } else {
            [void](Get-HarnessGameExecutable $RimWorldPath)
            [void](Get-PoolSteamState $RimWorldPath)
            if ($manifest) {
                $identity = Get-ManagedProcessStatus $manifest
                if ($identity.Managed) { Assert-WarmSteamBaseline $RimWorldPath $identity }
            }
        }
    }

    $offlinePlan = $null
    $offlinePlanFailure = ''
    $recordedOffline = Get-OptionalPropertyValue $manifest 'offline'
    $manifestOffline = $recordedOffline -is [bool] -and $recordedOffline
    if ($Command -ne 'stop') {
        $Offline = $true
        Assert-OfflineStartPreset $startPreset
        if ($manifestOffline -and -not $PSBoundParameters.ContainsKey('WorkshopPath')) {
            $WorkshopPath = [string](Get-OptionalPropertyValue $manifest 'workshopPath')
        }
        if (!$PSBoundParameters.ContainsKey('ModSource') -and $manifest -and $manifest.PSObject.Properties['modSources']) {
            $ModSource = @($manifest.modSources)
        }
        $ModSource = @(foreach ($source in $ModSource) {
            if ([string]::IsNullOrWhiteSpace($source)) { throw 'Empty -ModSource path.' }
            Resolve-PoolModSourcePath (Resolve-PowerShellFileSystemPath $source) -AllowLinked:$AllowLinkedModSource
        })
        . (Join-Path $PSScriptRoot 'lib/LauncherOfflineWorkshop.ps1')
        $modsConfigPath = Join-Path $profileRoot 'Config\ModsConfig.xml'
        try {
            if ($profileReadFailure) { throw $profileReadFailure }
            $offlinePlan = Get-HarnessOfflineWorkshopPlan -RimWorldPath $RimWorldPath -WorkshopPath $WorkshopPath -ModsConfigPath $modsConfigPath -HarnessModPath $harnessModSource -ModSource $ModSource
        }
        catch {
            if ($Command -ne 'status') { throw }
            $offlinePlanFailure = $_.Exception.Message
        }
    }

    if ($Command -in @('run', 'ensure', 'reset')) {
        $preflight = Invoke-ProfilePrerequisitePreflight $RimWorldPath $Profile $offlinePlan -ProfilePath $ProfilePath
        Build-HarnessIfRequested $RimWorldPath
    }
    $graphicsRequirement = ''
    $recommendedMode = ''
    if ($hasPlan) {
        $validationArguments = @('test-plan-validate', '--file', $planPath)
        $policyPath = Join-Path $profileRoot 'HeadlessProbePolicies.json'
        Assert-LauncherProfileFile $policyPath
        if ([IO.File]::Exists($policyPath)) { $validationArguments += @('--headless-probe-policies', $policyPath) }
        $validation = Invoke-Controller $validationArguments
        Require-ControllerSuccess $validation 'WarmSession TestPlan validation'
        $recommendedMode = [string](Get-OptionalPropertyValue $validation.Json 'recommendedLaunchMode')
        $graphicsRequirement = [string](Get-OptionalPropertyValue $validation.Json 'graphicsRequirement')
        if ($recommendedMode -cnotin @('Headless', 'NoWindow') -or
            ($recommendedMode -ceq 'Headless' -and $graphicsRequirement) -or
            ($recommendedMode -ceq 'NoWindow' -and -not $graphicsRequirement)) {
            throw 'WarmSession TestPlan validation returned an invalid launch recommendation.'
        }
    }
    $recordedMode = [string](Get-OptionalPropertyValue $manifest 'launchMode')
    $LaunchMode = Resolve-WarmLaunchMode $LaunchMode $recordedMode $hasPlan $recommendedMode $graphicsRequirement
    if ($hasPlan -and -not $PSBoundParameters.ContainsKey('LaunchMode')) {
        $reason = if ($graphicsRequirement) { $graphicsRequirement } else { 'All plan elements are classified for Headless.' }
        Write-Host "[WarmSession] Selected LaunchMode=$LaunchMode. $reason"
    }

    switch ($Command) {
        "ensure" {
            $session = Ensure-Session $RimWorldPath $Profile $EnvironmentProfile $TrackedPath $LaunchMode $startPreset $offlinePlan -ProfilePath $ProfilePath -Preflight $preflight
            Write-Host "[WarmSession] sessionId=$($session.sessionId) PID=$($session.pid) state=$($session.state) environment=$($session.environmentProfile) launchMode=$($session.launchMode)"
            exit 0
        }
        "status" {
            $paths = @(Normalize-TrackedPaths $TrackedPath)
            $check = if ($profileReadFailure) {
                [pscustomobject]@{ Reusable = $false; Reason = "ProfileUnavailable: $profileReadFailure" }
            } elseif ($offlinePlanFailure) {
                [pscustomobject]@{ Reusable = $false; Reason = "OfflineWorkshopUnavailable: $offlinePlanFailure" }
            } else {
                Test-SessionReusable $manifest $RimWorldPath $Profile $EnvironmentProfile $paths $LaunchMode $startPreset $offlinePlan -ProfilePath $ProfilePath
            }
            $recordedMode = [string](Get-OptionalPropertyValue $manifest "launchMode")
            $recordedExecMode = [string](Get-OptionalPropertyValue $manifest 'executionMode')
            if ([string]::IsNullOrWhiteSpace($recordedExecMode)) { $recordedExecMode = 'Standard' }
            Write-Host "[WarmSession] sessionId=$($manifest.sessionId) PID=$($manifest.pid) state=$($manifest.state) executionMode=$recordedExecMode requestedExecutionMode=$effectiveExecutionMode environment=$manifestEnvironment launchMode=$recordedMode requestedMode=$LaunchMode offline=$manifestOffline requestedOffline=$([bool]$Offline) reusable=$($check.Reusable) reason=$($check.Reason) resetCount=$($manifest.resetCount)"
            if ($presetReadFailure) { Write-Host "[WarmSession] $presetReadFailure" }
            exit $(if ($check.Reusable) { 0 } else { 1 })
        }
        "reset" {
            $session = Ensure-Session $RimWorldPath $Profile $EnvironmentProfile $TrackedPath $LaunchMode $startPreset $offlinePlan -ProfilePath $ProfilePath -Preflight $preflight
            $null = Reset-Session $session
            exit 0
        }
        "stop" {
            $identity = Get-ManagedProcessStatus $manifest
            if ($identity.Managed) {
                Stop-ManagedProcess $manifest
                Save-PreviousWarmManifest
                Write-Host "[WarmSession] Stopped."
                exit 0
            }
            if ($null -ne $identity.Process) {
                throw "WarmSession refuses to delete its manifest while recorded PID $($identity.Pid) is still alive but failed identity verification. reason=$($identity.Reason)."
            }
            Save-PreviousWarmManifest
            Write-Host "[WarmSession] Previous manifest archived; the recorded process has exited."
            exit 0
        }
        "run" {
            $run = Run-PlanInSession $RimWorldPath $Profile $EnvironmentProfile $TrackedPath $LaunchMode $planPath $startPreset $offlinePlan -EvidenceId $planEvidenceId -ProfilePath $ProfilePath -Preflight $preflight
            $outcome = if ($run.ExitCode -eq 0) { 'Completed' } else { 'Failed' }
            Set-HarnessRunSummary $planEvidenceId @{status=$outcome; exitCode=$run.ExitCode; decision=$run.Decision}
            exit [int]$run.ExitCode
        }
    }
}
finally {
    if ($null -ne $planStream) { $planStream.Dispose() }
}
}
finally { if ($null -ne $warmCommandLock) { $warmCommandLock.Dispose() } }
} catch {
    if ($planEvidenceId) {
        $outcome = if ($_.Exception.Message.StartsWith('[Storage]')) { 'Blocked' } else { 'Failed' }
        Set-HarnessRunSummary $planEvidenceId @{status=$outcome; exitCode=2; cause=$_.Exception.Message}
    }
    throw
}
