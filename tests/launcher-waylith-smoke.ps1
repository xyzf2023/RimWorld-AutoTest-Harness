# 使用临时游戏替身检查 Waylith 启动参数、进程所有权和并行运行的日志。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$scratch = Join-Path $temp ('rath waylith smoke ' + [Guid]::NewGuid().ToString('N'))
$install = Join-Path $scratch 'game fixture'
$launcher = Join-Path $scratch 'launcher\run-tests.ps1'
$config = Join-Path $scratch 'profiles\default\Config'
$assembly = '1.7\Assemblies\RimWorldAutoTestHarness.dll'
$hostExe = (Get-Process -Id $PID).Path
$player = $null
$parallelLaunchers = @()

function Invoke-FixtureLauncher([int]$ExpectedCode, [string[]]$ExtraArgs = @()) {
    # Windows PowerShell represents expected child stderr as NativeCommandError.
    $ErrorActionPreference = 'Continue'
    $output = & $hostExe -NoProfile -NonInteractive -File $launcher -RimWorldPath $install @ExtraArgs 2>&1 | Out-String
    if ($LASTEXITCODE -ne $ExpectedCode) {
        throw "Expected exit $ExpectedCode, received $LASTEXITCODE. $output"
    }
    return $output
}

function Assert-FixtureBackgroundRun([string]$Directory, [string]$Mode) {
    $owner = [IO.File]::ReadAllText((Join-Path $Directory 'ProcessOwnership.json')) | ConvertFrom-Json
    $outLines = [IO.File]::ReadAllLines((Join-Path $Directory 'Player.log'))
    $errLines = [IO.File]::ReadAllLines((Join-Path $Directory 'Player.stderr.log'))
    $otherFlag = if ($Mode -eq 'Headless') { '-NoWindow' } else { '-Headless' }
    if ($owner.launchMode -ne $Mode -or $owner.launchIsolation -ne 'None' -or $owner.launchSupervisorPid -ne 0 -or
        @($outLines -ceq "-$Mode").Count -ne 1 -or $outLines -contains $otherFlag -or
        @($outLines -ceq '-NoFileLog').Count -ne 1 -or
        ($outLines -match '^child ') -join "`n" -cne ('child ' + $owner.processId) -or
        ($errLines -match '^stderr ') -join "`n" -cne ('stderr ' + $owner.processId)) {
        throw "Incorrect $Mode arguments, logs, or process ownership in $Directory."
    }
    return $owner
}

try {
    New-Item -ItemType Directory -Path $install, $config, (Split-Path $launcher) -Force | Out-Null
    foreach ($file in @('run-tests.ps1', 'LauncherFileSystem.ps1', 'LauncherResult.ps1', 'LauncherStartPreset.ps1')) {
        Copy-Item -LiteralPath (Join-Path $repo "launcher\$file") -Destination (Split-Path $launcher)
    }
    Copy-Item -LiteralPath (Join-Path $repo 'profiles\default\Config\ModsConfig.xml') -Destination $config
    Copy-Item -LiteralPath (Join-Path $repo 'profiles\Prefs.xml.template') -Destination (Join-Path $scratch 'profiles')

    $fixture = Join-Path $scratch 'GameStandIn.cs'
    $exe = Join-Path $install 'RimWorld.exe'
    [IO.File]::WriteAllText($fixture, @'
using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

static class GameStandIn {
    static int Main(string[] args) {
        if (Array.IndexOf(args, "-fixture-player") >= 0) {
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed.TotalSeconds < 90 && !File.Exists("release-player")) Thread.Sleep(50);
            return 0;
        }
        int pid = Process.GetCurrentProcess().Id;
        Console.WriteLine("child " + pid);
        Console.Error.WriteLine("stderr " + pid);
        Console.WriteLine(Environment.CurrentDirectory);
        foreach (string arg in args) Console.WriteLine(arg);
        string request = Array.Find(args, a => a.StartsWith("-autotestrequest="));
        if (request == null) return 3;
        string run = Path.GetDirectoryName(request.Substring("-autotestrequest=".Length));
        string header = "{\"protocolVersion\":1,\"runId\":\"" + Path.GetFileName(run) + "\",";
        var timer = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(run, "ProcessOwnership.json"))) {
            if (timer.Elapsed.TotalSeconds > 10) return 4;
            Thread.Sleep(20);
        }
        string preset = Path.Combine(run, "StartPreset.json");
        if (File.Exists(preset) && File.ReadAllText(preset).Contains("fixtureBootError")) {
            File.WriteAllText(Path.Combine(run, "RunState.json"), header +
                "\"state\":\"BOOT_ERROR\",\"currentCaseId\":null,\"message\":\"fixture invalid preset field\"}");
            Thread.Sleep(20000);
            return 5;
        }
        if (File.Exists("require-parallel")) {
            File.WriteAllText("fixture-ready-" + pid, "ready");
            timer.Restart();
            while (Directory.GetFiles(Environment.CurrentDirectory, "fixture-ready-*").Length < 2) {
                if (timer.Elapsed.TotalSeconds > 10) return 6;
                Thread.Sleep(20);
            }
        }
        Match requestedCase = Regex.Match(File.ReadAllText(Path.Combine(run, "TestRequest.json")), @"""caseIds""\s*:\s*\[\s*""([A-Za-z0-9.]+)""");
        string caseId = requestedCase.Success ? requestedCase.Groups[1].Value : "Harness.SelfTest.Basic";
        File.WriteAllText(Path.Combine(run, "Result.json"), header +
            "\"aborted\":false,\"cases\":[{\"caseId\":\"" + caseId + "\",\"status\":\"PASS\"}]," +
            "\"summary\":{\"total\":1,\"pass\":1,\"fail\":0,\"error\":0,\"skip\":0,\"unsupported\":0}}");
        File.WriteAllText(Path.Combine(run, "RunComplete.json"), header +
            "\"completed\":true,\"resultFile\":\"Result.json\"}");
        return 0;
    }
}
'@)
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:winexe "/out:$exe" $fixture
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile the temporary process fixture.' }

    $versionFile = Join-Path $install 'Version.txt'
    $runs = Join-Path $scratch 'runs'
    [IO.File]::WriteAllText($versionFile, '1.6.4871 rev590')
    $message = Invoke-FixtureLauncher 2 @('-NoDeploy')
    if ($message -notmatch 'RimWorld 1\.7 is required' -or (Test-Path -LiteralPath $runs)) {
        throw "Expected a 1.6 install to be rejected before creating a run. $message"
    }

    [IO.File]::WriteAllText($versionFile, '1.7.5014 rev1195')
    $target = Join-Path $install 'Mods\RimWorldAutoTestHarness'
    $old = Join-Path $target '1.6\Assemblies\RimWorldAutoTestHarness.dll'
    New-Item -ItemType Directory -Path (Split-Path $old) -Force | Out-Null
    [IO.File]::WriteAllText($old, 'old fixture')
    $message = Invoke-FixtureLauncher 2 @('-NoDeploy')
    if ($message -notmatch 'deployed RimWorld 1\.7 Harness DLL is missing' -or (Test-Path -LiteralPath $runs)) {
        throw "Expected stale deployment to be rejected before launch. $message"
    }

    $source = Join-Path (Join-Path $scratch 'mod\RimWorldAutoTestHarness') $assembly
    New-Item -ItemType Directory -Path (Split-Path $source) -Force | Out-Null
    [IO.File]::WriteAllText($source, '1.7 fixture')
    $null = Invoke-FixtureLauncher 0 @('-LaunchMode', 'Foreground')
    if ((Test-Path -LiteralPath $old) -or [IO.File]::ReadAllText((Join-Path $target $assembly)) -ne '1.7 fixture') {
        throw 'The launcher did not replace the old deployment with the 1.7 fixture.'
    }

    $directories = @(Get-ChildItem -LiteralPath $runs -Directory)
    if ($directories.Length -ne 1) { throw "Expected one fixture run, observed $($directories.Length)." }
    $run = $directories[0].FullName
    $ownership = [IO.File]::ReadAllText((Join-Path $run 'ProcessOwnership.json')) | ConvertFrom-Json
    $outLines = [IO.File]::ReadAllLines((Join-Path $run 'Player.log'))
    $errLines = [IO.File]::ReadAllLines((Join-Path $run 'Player.stderr.log'))
    foreach ($expected in @(('child ' + $ownership.processId), $install, '-quicktest', '-WindowSize=1280,720',
        ('-savedatafolder=' + (Split-Path $config)), ('-autotestrequest=' + (Join-Path $run 'TestRequest.json')))) {
        if ($outLines -notcontains $expected) { throw "Missing expected stdout line '$expected'." }
    }
    if ($errLines -notcontains ('stderr ' + $ownership.processId)) { throw 'Missing child stderr.' }
    if ($outLines -match '^-logFile|^-screen-' -or $outLines -contains '-Headless' -or $outLines -contains '-NoWindow' -or
        $outLines -contains '-NoFileLog' -or $ownership.launchMode -ne 'Foreground') {
        throw 'Incorrect Foreground launch arguments or recorded mode.'
    }

    $playerStart = New-Object Diagnostics.ProcessStartInfo
    $playerStart.FileName = $exe
    $playerStart.Arguments = '-fixture-player'
    $playerStart.WorkingDirectory = $install
    $playerStart.UseShellExecute = $false
    $playerStart.CreateNoWindow = $true
    $player = [Diagnostics.Process]::Start($playerStart)
    $shared = Join-Path $target $assembly
    $lock = [IO.File]::Open($shared, 'Open', 'Read', 'Read')
    try {
        $null = Invoke-FixtureLauncher 0 @('-LaunchMode', 'NoWindow')
    }
    finally { $lock.Dispose() }
    $background = @(Get-ChildItem -LiteralPath $runs -Directory | Where-Object FullName -ne $run)
    if ($background.Count -ne 1) { throw 'Expected one new NoWindow run directory.' }
    $backgroundOwner = Assert-FixtureBackgroundRun $background[0].FullName 'NoWindow'
    if ($backgroundOwner.processId -eq $player.Id -or $player.HasExited) {
        throw 'NoWindow did not preserve the separate player process.'
    }

    [IO.File]::WriteAllText($source, 'different build')
    $message = Invoke-FixtureLauncher 2 @('-LaunchMode', 'NoWindow')
    if ($message -notmatch 'running RimWorld' -or [IO.File]::ReadAllText($shared) -ne '1.7 fixture' -or
        @(Get-ChildItem -LiteralPath $runs -Directory).Count -ne 2 -or $player.HasExited) {
        throw 'Shared deployment conflict was not reported before mutating the active install.'
    }

    $originalRequest = [IO.File]::ReadAllText((Join-Path $run 'TestRequest.json')) | ConvertFrom-Json
    if ($originalRequest.environmentProfile -ne 'FullVanilla' -or $null -ne $originalRequest.PSObject.Properties['presetFile']) {
        throw 'Expected the default cold run to omit preset metadata.'
    }
    $sourcePreset = Join-Path $scratch "agent's [start preset].json"
    $presetText = "{`r`n  `"fixture`": `"$([char]0x9875)`"`r`n}`r`n"
    [IO.File]::WriteAllText($sourcePreset, $presetText, [Text.UTF8Encoding]::new($true))
    $sourceBytes = [Convert]::ToBase64String([IO.File]::ReadAllBytes($sourcePreset))
    $sourceHash = (Get-FileHash -LiteralPath $sourcePreset -Algorithm SHA256).Hash
    $message = Invoke-FixtureLauncher 0 @('-NoDeploy', '-LaunchMode', 'NoWindow', '-PresetFile', $sourcePreset)
    $startedPresetRun = [regex]::Match($message, '(?m)^\[Harness Launcher\] Run directory:\s*(.+)$').Groups[1].Value.Trim()
    $presetRequest = [IO.File]::ReadAllText((Join-Path $startedPresetRun 'TestRequest.json')) | ConvertFrom-Json
    $snapshotBytes = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $startedPresetRun 'StartPreset.json')))
    if ($presetRequest.environmentProfile -ne 'Preset' -or $presetRequest.presetFile -ne 'StartPreset.json' -or
        $presetRequest.presetSha256 -ne $sourceHash -or $snapshotBytes -cne $sourceBytes -or
        [Convert]::ToBase64String([IO.File]::ReadAllBytes($sourcePreset)) -cne $sourceBytes) {
        throw 'The cold launcher did not preserve the start preset bytes and request identity.'
    }

    $message = Invoke-FixtureLauncher 1 @('-NoDeploy', '-PresetFile', $sourcePreset, '-EnvironmentProfile', 'LeanLocal')
    if ($message -notmatch 'requires -EnvironmentProfile Preset' -or @(Get-ChildItem -LiteralPath $runs -Directory).Count -ne 3) {
        throw "Conflicting start preset selection was not rejected before creating a run. $message"
    }

    [IO.File]::WriteAllText($sourcePreset, '{"fixtureBootError":true}')
    $message = Invoke-FixtureLauncher 2 @('-NoDeploy', '-LaunchMode', 'NoWindow', '-PresetFile', $sourcePreset, '-StartupTimeoutSeconds', '10')
    $failedPresetRun = [regex]::Match($message, '(?m)^\[Harness Launcher\] Run directory:\s*(.+)$').Groups[1].Value.Trim()
    $errorResult = [IO.File]::ReadAllText((Join-Path $failedPresetRun 'LauncherError.json')) | ConvertFrom-Json
    if ($errorResult.type -ne 'BOOT_ERROR' -or $errorResult.message -notmatch 'fixture invalid preset field' -or $player.HasExited) {
        throw 'The launcher missed the preset startup failure or interfered with the separate player process.'
    }

    $message = Invoke-FixtureLauncher 0 @('-NoDeploy', '-All')
    $allRun = [regex]::Match($message, '(?m)^\[Harness Launcher\] Run directory:\s*(.+)$').Groups[1].Value.Trim()
    $null = Assert-FixtureBackgroundRun $allRun 'NoWindow'

    $message = Invoke-FixtureLauncher 0 @('-NoDeploy', '-NoAutoExit')
    $retainedRun = [regex]::Match($message, '(?m)^\[Harness Launcher\] Run directory:\s*(.+)$').Groups[1].Value.Trim()
    $null = Assert-FixtureBackgroundRun $retainedRun 'NoWindow'

    $message = Invoke-FixtureLauncher 0 @('-NoDeploy', '-Case', 'Fixture.Unknown', '-LaunchMode', 'Headless')
    $explicitRun = [regex]::Match($message, '(?m)^\[Harness Launcher\] Run directory:\s*(.+)$').Groups[1].Value.Trim()
    $null = Assert-FixtureBackgroundRun $explicitRun 'Headless'

    $beforeParallel = @(Get-ChildItem -LiteralPath $runs -Directory | ForEach-Object FullName)
    [IO.File]::WriteAllText((Join-Path $install 'require-parallel'), 'ready')
    foreach ($fixtureCase in @('Harness.SelfTest.Basic', 'Fixture.Unknown')) {
        $profileConfig = Join-Path $scratch "profiles\$fixtureCase\Config"
        New-Item -ItemType Directory -Path $profileConfig -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $config 'ModsConfig.xml') -Destination $profileConfig
        $launchArgs = @('-NoProfile', '-NonInteractive', '-File', "`"$launcher`"", '-RimWorldPath', "`"$install`"",
            '-NoDeploy', '-Profile', $fixtureCase, '-Case', $fixtureCase, '-StartupTimeoutSeconds', '15')
        $parallelLaunchers += Start-Process -FilePath $hostExe -ArgumentList $launchArgs -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $scratch "$fixtureCase.launcher.log") `
            -RedirectStandardError (Join-Path $scratch "$fixtureCase.launcher.stderr.log")
    }
    foreach ($launch in $parallelLaunchers) {
        if (-not $launch.WaitForExit(25000)) { throw 'Parallel fixture launcher timed out.' }
        if ($launch.ExitCode -ne 0) { throw "Parallel fixture launcher exited $($launch.ExitCode)." }
    }
    $parallelRuns = @(Get-ChildItem -LiteralPath $runs -Directory | Where-Object FullName -NotIn $beforeParallel)
    if ($parallelRuns.Count -ne 2) { throw 'Expected two new parallel runs.' }
    $modeByCase = @{ 'Harness.SelfTest.Basic' = 'Headless'; 'Fixture.Unknown' = 'NoWindow' }
    $owners = foreach ($parallelRun in $parallelRuns) {
        $request = [IO.File]::ReadAllText((Join-Path $parallelRun.FullName 'TestRequest.json')) | ConvertFrom-Json
        $fixtureCase = $request.caseIds[0]
        $owner = Assert-FixtureBackgroundRun $parallelRun.FullName $modeByCase[$fixtureCase]
        $modeByCase.Remove($fixtureCase)
        $owner.processId
    }
    if ($modeByCase.Count -ne 0 -or $owners[0] -eq $owners[1] -or $owners -contains $player.Id -or $player.HasExited) {
        throw 'Parallel runs did not preserve independent process ownership.'
    }
    Write-Host 'Launcher smoke passed: explicit and automatic modes, per-run logs, parallel process ownership, deployment conflict, and startup presets.'
}
finally {
    foreach ($launch in $parallelLaunchers) {
        if (-not $launch.HasExited) { $launch.Kill(); $launch.WaitForExit() }
        $launch.Dispose()
    }
    if ($null -ne $player) {
        [IO.File]::WriteAllText((Join-Path $install 'release-player'), 'release')
        if (-not $player.WaitForExit(5000)) { $player.Kill(); $player.WaitForExit() }
        $player.Dispose()
    }
    $full = [IO.Path]::GetFullPath($scratch)
    if ([IO.Path]::GetDirectoryName($full) -eq $temp.TrimEnd('\') -and
        [IO.Path]::GetFileName($full) -match '^rath waylith smoke [a-f0-9]{32}$' -and
        (Test-Path -LiteralPath $full -PathType Container)) {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
