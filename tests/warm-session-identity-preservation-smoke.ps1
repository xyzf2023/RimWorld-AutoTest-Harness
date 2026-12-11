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

$status = [string]$functions['Get-ManagedProcessStatus']
if ($status -match 'ProcessMissing' -and
    $status -match 'ProcessNameMismatch' -and
    $status -match 'StartTimeMissing' -and
    $status -match 'StartTimeMismatch' -and
    $status -match 'StartTimeReadFailed' -and
    $status -match 'DifferenceSeconds') {
    Pass 'managed-process identity exposes bounded diagnostic reasons'
}
else { Fail 'managed-process identity exposes bounded diagnostic reasons' $status }

$managed = [string]$functions['Get-ManagedProcess']
if ($managed -match 'Get-ManagedProcessStatus' -and $managed -match '\$status\.Managed') {
    Pass 'managed-process accessor delegates to detailed identity status'
}
else { Fail 'managed-process accessor delegates to detailed identity status' $managed }

$stop = [string]$functions['Stop-ManagedProcess']
if ($stop -match 'Get-ManagedProcessStatus' -and
    $stop -match 'Stop-Process' -and
    $stop -notmatch '(?m)^\s*return\s+\$(true|false)\s*$') {
    Pass 'stop helper stays side-effect-only and cannot pollute caller output'
}
else { Fail 'stop helper stays side-effect-only and cannot pollute caller output' $stop }

$reuse = [string]$functions['Test-SessionReusable']
if ($reuse -match 'Get-ManagedProcessStatus' -and
    $reuse -match 'ManagedProcessUnavailable:' -and
    $reuse -match '\$processStatus\.Reason') {
    Pass 'reuse failure preserves exact process identity reason'
}
else { Fail 'reuse failure preserves exact process identity reason' $reuse }

$ensure = [string]$functions['Ensure-Session']
$throwIndex = $ensure.IndexOf('preserved the existing manifest')
$archiveIndex = $ensure.IndexOf('Save-PreviousWarmManifest')
if ($ensure -match 'Get-ManagedProcessStatus' -and
    $ensure -match '\$null -ne \$identity\.Process' -and
    $throwIndex -ge 0 -and
    $archiveIndex -gt $throwIndex) {
    Pass 'live identity mismatch fails before manifest archival'
}
else { Fail 'live identity mismatch fails before manifest archival' $ensure }

$raw = Get-Content -LiteralPath $scriptPath -Raw
if ($raw -match 'refuses to delete its manifest while recorded PID' -and
    $raw -match 'Previous manifest archived; the recorded process has exited') {
    Pass 'stop path preserves manifest for a live untrusted recorded PID'
}
else { Fail 'stop path preserves manifest for a live untrusted recorded PID' 'Expected stop-path identity preservation text was not found.' }

if ($status -match 'difference -gt 1\.0') {
    Pass 'existing one-second process identity threshold remains unchanged'
}
else { Fail 'existing one-second process identity threshold remains unchanged' 'Identity threshold changed or disappeared.' }

# Exercise the actual reuse/ownership predicates without touching any game.
& {
    . (Join-Path $repoRoot 'launcher\lib\LauncherFileSystem.ps1')
    . (Join-Path $repoRoot 'launcher\lib\LauncherStartPreset.ps1')
    foreach ($name in @('Get-OptionalPropertyValue','Read-LauncherOwnership','Get-ManagedProcessStatus','Test-SessionReusable','Fingerprint-Text','Stop-ManagedProcess','Assert-StartPresetIdentity','Read-LoadedStartPreset','Assert-LiveStartPreset','Require-ControllerSuccess')) {
        . ([scriptblock]::Create($functions[$name]))
    }
    $runsRoot = Join-Path ([IO.Path]::GetTempPath()) ('HarnessWarmMode-' + [guid]::NewGuid().ToString('N'))
    $runDir = Join-Path $runsRoot 'owned-run'
    [void][IO.Directory]::CreateDirectory($runDir)
    $ownerPath = Join-Path $runDir 'ProcessOwnership.json'
    $tokenPath = Join-Path $runDir 'RuntimeAgentToken.txt'
    $presetPath = Join-Path $runsRoot 'agent-preset.json'
    $dependencyPath = Join-Path $runsRoot 'source scenario.rsc'
    $reportPath = Join-Path $runDir 'StartPresetResult.json'
    $sessionManifestVersion = 5
    $startTime = [datetime]::UtcNow
    $owner = [ordered]@{ owner='Harness.Launcher'; runId='owned-run'; processId=467; launchMode='NoWindow'; processStartTimeUtc=$startTime.ToString('o') }
    $session = [pscustomobject]@{ version=5; pid=467; processStartTimeUtc=$startTime.ToString('o'); launchMode='NoWindow'; launcherRunDirectory=$runDir; rimWorldPath='game'; profile='test'; environmentProfile='LeanLocal'; state='READY'; loadedFingerprint='fixture' }
    $poolRoot = Join-Path $runsRoot 'game-pool'
    $owner.poolSlot = 1
    $owner.poolWorkerPid = $PID
    $owner.poolGameRoot = Join-Path $poolRoot 'slot-1\game'
    $fixtureExe = Join-Path $owner.poolGameRoot 'RimWorld.exe'
    $fakeProcess = [pscustomobject]@{ Id=467; ProcessName='RimWorld'; StartTime=$startTime; Handle=[intptr]1; MainModule=@{FileName=$fixtureExe} }
    function Get-Process([int]$Id) {
        if ($Id -eq $fakeProcess.Id) { return $fakeProcess }
        if ($Id -eq $PID) { return [Diagnostics.Process]::GetCurrentProcess() }
    }
    function Resolve-PoolLeaseRoot([string]$Path) { return $Path }
    function Get-PoolSlotRecord([string]$Path) {
        if ($Path -ne (Join-Path $poolRoot 'slot-1')) { throw 'Unexpected fixture slot' }
        return @{ Status='Active'; RunId='owned-run'; JobName='fixture'; GamePid=467
            GameStartTicks=[string]$startTime.Ticks; GameExe=$fixtureExe; WorkerPid=$PID
            WorkerStartTicks=[string][Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks
            Fingerprint='fixture' }
    }
    function Invoke-Controller([string[]]$Arguments) {
        if ($Arguments -contains 'rimworld/get_start_preset_result') {
            return [pscustomobject]@{ExitCode=0; Json=[pscustomobject]@{ok=$true; result=$livePresetReport}}
        }
        [pscustomobject]@{ExitCode=0}
    }
    function Get-CurrentFingerprint { 'fixture' }
    function Stop-ManagedProcessGraceful { throw 'Unexpected graceful shutdown' }
    $effectiveExecutionMode = 'Standard'
    function Test-Mode([string]$Mode) { Test-SessionReusable $session 'game' 'test' 'LeanLocal' @() $Mode }
    try {
        [IO.File]::WriteAllText($tokenPath,'fixture')
        [IO.File]::WriteAllText($ownerPath,($owner | ConvertTo-Json))
        $result = Test-Mode 'NoWindow'
        if ($result.Reusable) { Pass 'matching NoWindow session, process and launch record allow reuse' } else { Fail 'NoWindow reuse' $result.Reason }
        foreach ($other in @('Headless','Foreground','HiddenUI')) {
            $session.launchMode = $other
            $result = Test-Mode 'NoWindow'
            if (-not $result.Reusable -and $result.Reason -eq 'LaunchModeChanged') { Pass "NoWindow declines a $other session" } else { Fail 'mode mismatch' $result.Reason }
        }
        $session.launchMode = $null
        $result = Test-Mode 'Foreground'
        if (-not $result.Reusable -and $result.Reason -eq 'LaunchModeUnknown') { Pass 'missing mode cannot silently become Foreground' } else { Fail 'unknown mode' $result.Reason }

        $session.launchMode = 'Headless'
        $result = Test-Mode 'Headless'
        if (-not $result.Reusable -and $result.Reason -eq 'LauncherModeMismatch') { Pass 'Headless reuse requires launcher ownership evidence for Headless' } else { Fail 'Headless launcher mode mismatch' $result.Reason }
        $owner.launchMode = 'Headless'
        [IO.File]::WriteAllText($ownerPath,($owner | ConvertTo-Json))
        $result = Test-Mode 'Headless'
        if ($result.Reusable) { Pass 'matching Headless session, process and launch record allow reuse' } else { Fail 'Headless reuse' $result.Reason }
        $session.state = 'NEEDS_RESET'
        $result = Test-Mode 'Headless'
        if ($result.Reusable) { Pass 'NEEDS_RESET remains reusable after complete ownership and fingerprint checks' } else { Fail 'pending reset reuse' $result.Reason }
        $session.state = 'TAINTED'
        $result = Test-Mode 'Headless'
        if (-not $result.Reusable -and $result.Reason -ceq 'SessionTainted') { Pass 'TAINTED remains non-reusable' } else { Fail 'tainted reuse' $result.Reason }
        $session.state = 'READY'

        & {
            foreach ($name in @('Ensure-Session','Normalize-TrackedPaths')) {
                . ([scriptblock]::Create($functions[$name]))
            }
            $sessionPath = Join-Path $runsRoot 'unused-manifest.json'
            $ForceRestart = $false
            $BuildHarness = $false
            function Save-PreviousWarmManifest {}
            $events = [Collections.Generic.List[string]]::new()
            function Invoke-ProfilePrerequisitePreflight { }
            function Build-HarnessIfRequested { }
            function Read-Session { $session }
            function Stop-ManagedProcess($OwnedSession) { $events.Add("stop:$($OwnedSession.launchMode)") }
            function Start-NewSession($GameRoot, $Profile, $EnvironmentName, $Paths, $Mode) {
                $events.Add("start:$Mode")
                [pscustomobject]@{ launchMode = $Mode }
            }
            function Invoke-Controller([string[]]$Arguments) {
                $events.Add($Arguments[0])
                [pscustomobject]@{ ExitCode = 0; Json = [pscustomobject]@{ ok = $true } }
            }

            $result = Ensure-Session 'game' 'test' 'LeanLocal' @() 'NoWindow'
            if ($result.launchMode -eq 'NoWindow' -and ($events -join ',') -eq 'stop:Headless,start:NoWindow') {
                Pass 'validated graphical request replaces the owned Headless session with NoWindow'
            }
            else { Fail 'Headless to NoWindow switch' ($events -join ',') }
        }
        $owner.launchMode = 'NoWindow'
        [IO.File]::WriteAllText($ownerPath,($owner | ConvertTo-Json))
        $session.launchMode = 'Foreground'
        $result = Test-Mode 'Foreground'
        if (-not $result.Reusable -and $result.Reason -eq 'LauncherModeMismatch') { Pass 'launcher and manifest must agree on actual launch mode' } else { Fail 'launcher mode mismatch' $result.Reason }
        $owner.processId = 468
        [IO.File]::WriteAllText($ownerPath,($owner | ConvertTo-Json))
        $blocked = $false
        try { Stop-ManagedProcess $session }
        catch { $blocked = $_.Exception.Message -match 'LauncherOwnershipMismatch' }
        if ($blocked) { Pass 'foreign PID cannot receive shutdown even when name and manifest time match' } else { Fail 'foreign process shutdown' 'Expected ownership rejection' }
        $owner.processId = 467
        $owner.processStartTimeUtc = $startTime.AddTicks(1).ToString('o')
        [IO.File]::WriteAllText($ownerPath,($owner | ConvertTo-Json))
        if (-not (Get-ManagedProcessStatus $session).Managed) { Pass 'PID reuse requires exact launcher creation time' } else { Fail 'reused PID' 'Ownership was accepted' }

        $owner.processStartTimeUtc = $startTime.ToString('o')
        [IO.File]::WriteAllText($ownerPath,($owner | ConvertTo-Json))
        [IO.File]::WriteAllText($presetPath, '{"fixture":1}')
        [IO.File]::WriteAllText($dependencyPath, 'fixture scenario')
        $selection = Resolve-LauncherStartEnvironment 'Preset' 'LeanLocal' '' $false $presetPath
        $presetInput = Read-LauncherStartPreset $selection.PresetPath
        $livePresetReport = [pscustomobject]@{
            completed=$true; succeeded=$true; environmentProfile='Preset'; runId='owned-run'
            presetFile='StartPreset.json'; presetSha256=$presetInput.Sha256; generationId='first-generation'
            dependencies=@([pscustomobject]@{path=$dependencyPath; sha256=(Get-FileSha256 $dependencyPath)})
        }
        [IO.File]::WriteAllText($reportPath, ($livePresetReport | ConvertTo-Json -Depth 8))
        $loaded = Read-LoadedStartPreset $runDir $presetInput.Sha256
        $session.environmentProfile = 'Preset'
        $session.launchMode = 'NoWindow'
        $session | Add-Member -NotePropertyMembers @{
            presetSha256=$loaded.presetSha256; presetGenerationId=$loaded.generationId; presetDependencies=$loaded.dependencies
        }
        function Test-Preset($Candidate) { Test-SessionReusable $session 'game' 'test' 'Preset' @() 'NoWindow' $Candidate }
        $result = Test-Preset $presetInput
        if ($result.Reusable) { Pass 'inherited preset with matching bytes, dependencies, and live generation allows reuse' } else { Fail 'preset reuse' $result.Reason }

        $livePresetReport.generationId = 'unrelated-generation'
        $result = Test-Preset $presetInput
        if (-not $result.Reusable -and $result.Reason -eq 'PresetGenerationChanged') { Pass 'unrelated live generation invalidates a matching preset' } else { Fail 'preset generation mismatch' $result.Reason }
        $livePresetReport.generationId = $loaded.generationId
        [IO.File]::WriteAllText($dependencyPath, 'changed scenario')
        $result = Test-Preset $presetInput
        if (-not $result.Reusable -and $result.Reason -like 'PresetDependencyChanged:*') { Pass 'consumed dependency bytes participate in reuse' } else { Fail 'preset dependency mismatch' $result.Reason }

        [IO.File]::WriteAllText($presetPath, '{"fixture":2}')
        $result = Test-Preset (Read-LauncherStartPreset $selection.PresetPath)
        if (-not $result.Reusable -and $result.Reason -eq 'PresetSourceChanged') { Pass 'changed preset bytes at the inherited source invalidate reuse' } else { Fail 'preset source mismatch' $result.Reason }
        [IO.File]::Delete($presetPath)
        $blocked = $false
        try { $null = Read-LauncherStartPreset $selection.PresetPath }
        catch { $blocked = $_.Exception.Message -match 'Cannot read startup preset' }
        $result = Test-Preset $null
        if ($blocked -and -not $result.Reusable -and $result.Reason -eq 'PresetSourceUnavailable') { Pass 'a removed inherited preset cannot reuse the loaded session' } else { Fail 'missing preset source' $result.Reason }
    }
    finally {
        [IO.File]::Delete($tokenPath)
        [IO.File]::Delete($ownerPath)
        [IO.File]::Delete($reportPath)
        [IO.File]::Delete($presetPath)
        [IO.File]::Delete($dependencyPath)
        [IO.Directory]::Delete($runDir)
        [IO.Directory]::Delete($runsRoot)
    }
}

Write-Host "Warm Session identity preservation smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host 'Warm Session identity preservation smoke: PASS'
exit 0
