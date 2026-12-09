#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputDirectory = '')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repoRoot 'launcher/lib/PoolLaunchInputs.ps1')
. (Join-Path $repoRoot 'launcher/lib/LauncherFileSystem.ps1')
$taskRoot = Get-HarnessTaskRoot 'profile-path-smoke'
$runsRoot = Get-HarnessRunsRoot -ReadOnly
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $taskRoot ([guid]::NewGuid().ToString('N')) }
$OutputDirectory = Resolve-LauncherProfileFileSystemPath $OutputDirectory
Assert-HarnessDataOutputPath $OutputDirectory $runsRoot
$tasksRoot = Join-Path ([IO.Path]::GetDirectoryName($runsRoot)) 'tasks'
if (-not $OutputDirectory.StartsWith($tasksRoot + '\',[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Profile path checks require a new output directory under the bound test disk tasks directory.'
}
if (Test-Path -LiteralPath $OutputDirectory) { throw "Output directory already exists: $OutputDirectory" }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$checks = [Collections.Generic.List[string]]::new()
$skipped = [Collections.Generic.List[string]]::new()
$succeeded = $false
$failure = ''
$startedAtUtc = [DateTime]::UtcNow.ToString('o')
function Check([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
    $checks.Add($Message)
}
function Reject([scriptblock]$Action,[string]$Reason) {
    try { $null = & $Action }
    catch {
        if ($_.Exception.Message -notlike "*$Reason*") { throw }
        $checks.Add('拒绝：' + $Reason)
        return
    }
    throw "Expected rejection containing: $Reason"
}
function Write-Fixture([string]$Path,[string]$Text) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path,$Text,[Text.UTF8Encoding]::new($false))
}
function New-ProfileFixture([string]$Root) {
    Write-Fixture (Join-Path $Root 'Config/ModsConfig.xml') '<ModsConfigData><activeMods><li>ludeon.rimworld</li></activeMods></ModsConfigData>'
    return $Root
}

try {
    $fixtureRepo = Join-Path $OutputDirectory 'repository'
    $defaultRoot = New-ProfileFixture (Join-Path $fixtureRepo 'profiles/default')
    $namedRoot = New-ProfileFixture (Join-Path $fixtureRepo 'profiles/named')
    $externalRoot = New-ProfileFixture (Join-Path $OutputDirectory "external profile's [测试]")
    $otherRoot = New-ProfileFixture (Join-Path $OutputDirectory "other/external profile's [测试]")
    $default = Resolve-LauncherProfile $fixtureRepo '' '' $false $false
    Check ($default.Root -eq $defaultRoot -and $default.Name -eq 'default' -and $default.Path -eq '') '省略选择时保留仓库 default profile'
    $named = Resolve-LauncherProfile $fixtureRepo 'named' '' $true $false
    Check ($named.Root -eq $namedRoot -and $named.Path -eq '') '名称参数继续定位仓库 profiles 目录'
    $external = Resolve-LauncherProfile $fixtureRepo '' $externalRoot $false $true
    Check ($external.Root -eq $externalRoot -and $external.Path -eq $externalRoot) '外部 profile 无需复制到仓库即可解析'
    $trailing = Resolve-LauncherProfile $fixtureRepo '' ($externalRoot + '\') $false $true
    Check ($trailing.Path -eq $externalRoot) '同一路径的尾部分隔符不改变 profile 身份'
    Reject { Resolve-LauncherProfile $fixtureRepo 'default' $externalRoot $true $true } 'mutually exclusive'
    Reject { Resolve-LauncherProfile $fixtureRepo '' '' $true $false } 'Invalid profile name'
    Reject { Resolve-LauncherProfile $fixtureRepo '' ' ' $false $true } 'nonempty directory'
    foreach ($name in @('../escape','..','nested/name',"named`n")) {
        Reject { Resolve-LauncherProfile $fixtureRepo $name '' $true $false } 'Invalid profile name'
    }
    Reject { Resolve-LauncherProfile $fixtureRepo '' 'Env:PATH' $false $true } 'FileSystem'
    Reject { Resolve-LauncherProfile $fixtureRepo '' (Join-Path $OutputDirectory 'missing') $false $true } 'regular directory'
    $missingConfig = Join-Path $OutputDirectory 'missing-mods-config[测试]'
    [void][IO.Directory]::CreateDirectory((Join-Path $missingConfig 'Config'))
    Reject { Resolve-LauncherProfile $fixtureRepo '' $missingConfig $false $true } 'missing'
    Reject { Resolve-LauncherProfile $fixtureRepo '' (Join-Path $externalRoot 'Config/ModsConfig.xml') $false $true } 'regular directory'

    $previousLocation = Get-Location
    $previousCurrentDirectory = [Environment]::CurrentDirectory
    try {
        Set-Location -LiteralPath $OutputDirectory
        [Environment]::CurrentDirectory = $env:SystemRoot
        $relative = ".\external profile's [测试]"
        $resolved = Resolve-LauncherProfile $fixtureRepo '' $relative $false $true
        Check ($resolved.Root -eq $externalRoot) '相对路径依据 PowerShell 位置解析并按字面处理方括号'
        # 请求准备真实写入本次夹具，工作进程入口替身只读取请求然后终止，不创建进程。
        & {
            $workerRuns = Join-Path $OutputDirectory 'worker-request'
            [void][IO.Directory]::CreateDirectory($workerRuns)
            function Get-HarnessRunsRoot { $workerRuns }
            function Set-HarnessRunSummary { }
            function Start-HarnessWorker($HostExe,$HostArguments,$Stdout,$Stderr) {
                $script:capturedPoolRequest = [IO.File]::ReadAllText((Join-Path ([IO.Path]::GetDirectoryName($Stdout)) 'PoolRequest.json')) | ConvertFrom-Json
                throw 'fixture request captured without starting a worker'
            }
            Reject { Invoke-PoolWorker @{ProfilePath=$relative} $fixtureRepo } 'fixture request captured'
            Check ($script:capturedPoolRequest.ProfilePath -eq $externalRoot) 'worker 请求持久化调用者解析后的绝对 ProfilePath'
        }
    } finally {
        Set-Location -LiteralPath $previousLocation.Path
        [Environment]::CurrentDirectory = $previousCurrentDirectory
    }

    $manifest = [pscustomobject]@{profile=$external.Name; profilePath=$external.Path}
    $inherited = Resolve-LauncherProfile $fixtureRepo '' '' $false $false -InheritedSession $manifest
    Check ($inherited.Path -eq $externalRoot) '常驻会话省略两参数时恢复外部来源'
    $overridden = Resolve-LauncherProfile $fixtureRepo 'default' '' $true $false -InheritedSession $manifest
    Check ($overridden.Root -eq $defaultRoot -and $overridden.Path -eq '') '显式 Profile default 覆盖外部会话来源'
    $replaced = Resolve-LauncherProfile $fixtureRepo '' $otherRoot $false $true -InheritedSession $manifest
    Check ($replaced.Path -eq $otherRoot) '显式 ProfilePath 覆盖会话来源且不继承旧路径'
    $legacy = Resolve-LauncherProfile $fixtureRepo '' '' $false $false -InheritedSession ([pscustomobject]@{profile='named'})
    Check ($legacy.Root -eq $namedRoot) '已有名称会话缺少 profilePath 时仍按名称解析'

    foreach ($entry in @('run-tests.ps1','warm-session.ps1','run-tests-isolated-desktop-spike.ps1')) {
        Reject { & (Join-Path $repoRoot "launcher/$entry") -Profile default -ProfilePath $externalRoot } 'mutually exclusive'
    }
    $game = Join-Path $OutputDirectory 'game-input'
    [void][IO.Directory]::CreateDirectory($game)
    $preflightScript = Join-Path $repoRoot 'launcher/profile-prerequisites.ps1'
    Reject { & $preflightScript -RimWorldPath $game -ProfileName default -ProfilePath $externalRoot } 'mutually exclusive'
    $preflightEvidence = Join-Path $OutputDirectory 'prerequisites.json'
    $raw = & $preflightScript -ProfilePath $externalRoot -RimWorldPath $game -EvidenceOutput $preflightEvidence | Out-String
    $receipt = [IO.File]::ReadAllText($preflightEvidence) | ConvertFrom-Json
    Check ($LASTEXITCODE -eq 0 -and $receipt.satisfied -and -not $receipt.declared -and $receipt.modsConfigPath -eq (Join-Path $externalRoot 'Config/ModsConfig.xml') -and $receipt.prerequisiteDeclaration -eq (Join-Path $externalRoot 'Prerequisites.json')) '前置检查读取外部根且允许缺少可选声明'
    Write-Fixture (Join-Path $externalRoot 'Prerequisites.json') '{"version":1,"prerequisites":[{"prerequisiteType":"official_dlc","id":"ludeon.rimworld.missing","dataFolder":"Missing"}]}'
    $raw = & $preflightScript -ProfilePath $externalRoot -RimWorldPath $game -EvidenceOutput $preflightEvidence | Out-String
    $receipt = [IO.File]::ReadAllText($preflightEvidence) | ConvertFrom-Json
    Check ($LASTEXITCODE -eq 1 -and $receipt.declared -and -not $receipt.satisfied) '外部前置声明的实际拒绝不能被仓库默认声明绕过'
    Write-Fixture (Join-Path $externalRoot 'Prerequisites.json') '{"version":1,"prerequisites":[]}'

    Write-Fixture (Join-Path $externalRoot 'ProbePolicies/Fixture.xml') '<ProbePolicy />'
    Write-Fixture (Join-Path $externalRoot 'HeadlessProbePolicies.json') '{"Fixture":["game_component"]}'
    $null = Resolve-LauncherProfile $fixtureRepo '' $externalRoot $false $true
    $sourceHash = Get-FileSha256 (Join-Path $externalRoot 'Config/ModsConfig.xml')
    $snapshotRun = Join-Path $OutputDirectory 'snapshot'
    [void][IO.Directory]::CreateDirectory($snapshotRun)
    $snapshot = Initialize-PoolRunProfile $externalRoot $snapshotRun
    Write-Fixture (Join-Path $snapshot 'Config/ModsConfig.xml') '<changed-only-in-snapshot />'
    Check ((Get-FileSha256 (Join-Path $externalRoot 'Config/ModsConfig.xml')) -eq $sourceHash -and [IO.Directory]::Exists((Join-Path $snapshot 'Saves'))) '每轮 profile 使用独立实文件且不修改外部输入'
    $policyFiles = @(Get-ProfileProbePolicyFiles $externalRoot)
    Copy-PoolInputFiles (Join-Path $externalRoot 'ProbePolicies') (Join-Path $snapshotRun 'policy-snapshot') $policyFiles
    Check ($policyFiles.Count -eq 1 -and (Get-FileSha256 (Join-Path $snapshotRun 'policy-snapshot/Fixture.xml')) -eq (Get-FileSha256 $policyFiles[0].FullName)) '外部 Probe 策略沿公共快照路径复制'

    $tokens = $null
    $parseErrors = $null
    $warmAst = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot 'launcher/warm-session.ps1'),[ref]$tokens,[ref]$parseErrors)
    if ($parseErrors.Count) { throw $parseErrors[0] }
    foreach ($name in @('Resolve-WarmLaunchMode','Resolve-PowerShellFileSystemPath','Get-PathFingerprint','Normalize-TrackedPaths','Get-CurrentFingerprint','Get-OptionalPropertyValue','Fingerprint-Text','Test-SessionReusable','Invoke-WarmLauncher','Write-Utf8NoBom','Ensure-Session')) {
        $functionAst = $warmAst.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$true)
        if ($null -eq $functionAst) { throw "Missing warm function: $name" }
        . ([scriptblock]::Create($functionAst.Extent.Text))
    }
    $planPath = Join-Path $OutputDirectory 'external-plan.xml'
    Write-Fixture $planPath '<TestPlan version="1" observeFramePerformance="false"><TestCase id="external"><Act><ReadProbe policy="Fixture" root="game_component" type="Fixture.Component" path="Value" result="value" /></Act></TestCase></TestPlan>'
    $validationRaw = & (Join-Path $repoRoot 'bin/controller/RimWorldAutoTestHarness.Controller.exe') test-plan-validate --file $planPath --headless-probe-policies (Join-Path $externalRoot 'HeadlessProbePolicies.json') | Out-String
    Check ($LASTEXITCODE -eq 0) 'Controller 接受外部 Headless 声明和计划'
    $requirement = $validationRaw | ConvertFrom-Json
    Check ((Resolve-WarmLaunchMode '' '' $true $requirement.recommendedLaunchMode $requirement.graphicsRequirement) -eq 'Headless') '外部 Headless 声明通过 Controller 用于计划启动模式分类'
    $harnessModSource = Join-Path $OutputDirectory 'harness-input'
    Write-Fixture (Join-Path $harnessModSource 'About/About.xml') '<ModMetaData />'
    $before = Fingerprint-Text (Get-CurrentFingerprint $external.Name @() -ProfilePath $external.Path)
    foreach ($change in @(
        @{Path='Config/ModsConfig.xml'; Text='<ModsConfigData><activeMods><li>changed</li></activeMods></ModsConfigData>'},
        @{Path='ProbePolicies/Fixture.xml'; Text='<ProbePolicy changed="true" />'},
        @{Path='HeadlessProbePolicies.json'; Text='{"Fixture":["world_component"]}'},
        @{Path='Prerequisites.json'; Text='{"version":1,"prerequisites":[],"changed":true}'}
    )) {
        Write-Fixture (Join-Path $externalRoot $change.Path) $change.Text
        $after = Fingerprint-Text (Get-CurrentFingerprint $external.Name @() -ProfilePath $external.Path)
        Check ($before -cne $after) ('外部输入改变使常驻指纹失效：' + $change.Path)
        $before = $after
    }

    # 使用真实复用谓词与会话调度函数；进程、控制器和启动动作均替换成可观察的离线替身。
    & {
        $sessionManifestVersion = 6
        $agentRun = Join-Path $OutputDirectory 'agent-run'
        Write-Fixture (Join-Path $agentRun 'RuntimeAgentToken.txt') 'fixture'
        $session = [pscustomobject]@{version=6; profile=$external.Name; profilePath=$external.Path; rimWorldPath=$game; launchMode='Headless'; environmentProfile='LeanLocal'; state='READY'; launcherRunDirectory=$agentRun; loadedFingerprint=(Get-CurrentFingerprint $external.Name @() -ProfilePath $external.Path); trackedPaths=@(); pid=123}
        function Get-ManagedProcessStatus { [pscustomobject]@{Managed=$true; LaunchMode='Headless'; Offline=$false; Pid=123} }
        function Invoke-Controller { [pscustomobject]@{ExitCode=0} }
        $same = Test-SessionReusable $session $game $external.Name 'LeanLocal' @() 'Headless' -ProfilePath $external.Path
        Check $same.Reusable '同一外部路径及内容可以复用常驻会话'
        $different = Test-SessionReusable $session $game $external.Name 'LeanLocal' @() 'Headless' -ProfilePath $otherRoot
        Check (-not $different.Reusable -and $different.Reason -eq 'ProfilePathChanged') '同名不同目录的外部 profile 不可误复用'
        $events = [Collections.Generic.List[string]]::new()
        function Invoke-ProfilePrerequisitePreflight($RimWorldRoot,$ProfileName,$OfflinePlan,[string]$ProfilePath) { $events.Add('preflight:' + $ProfilePath) }
        function Build-HarnessIfRequested { }
        function Read-Session { $session }
        function Stop-ManagedProcess { $events.Add('stop') }
        function Save-PreviousWarmManifest { }
        function Start-NewSession($RimWorldRoot,$ProfileName,$EnvironmentName,$Paths,$LaunchModeName,$StartPreset,$OfflinePlan,$OfflineFingerprint,[string]$ProfilePath) {
            $events.Add('start:' + $ProfilePath)
            [pscustomobject]@{profilePath=$ProfilePath}
        }
        $BuildHarness = $false
        $ForceRestart = $false
        $reused = Ensure-Session $game $external.Name 'LeanLocal' @() 'Headless' -ProfilePath $external.Path
        Check ($reused.profilePath -eq $external.Path -and $events.Count -eq 0) 'ensure 复用已有会话不重复执行入口前置检查'
        $events.Clear()
        $ForceRestart = $true
        $restarted = Ensure-Session $game $external.Name 'LeanLocal' @() 'Headless' -ProfilePath $external.Path
        Check ($restarted.profilePath -eq $external.Path -and ($events -join '|') -eq ('stop|start:' + $external.Path)) 'ForceRestart 继续使用原外部路径创建新会话'
    }

    # 解析真实编码后的启动命令，不执行它，确认特殊字符不会改变参数边界。
    & {
        $sessionRoot = Join-Path $OutputDirectory 'handoff'
        $launcher = Join-Path $repoRoot 'launcher/run-tests.ps1'
        $ModSource = @()
        $script:warmStageId = ''
        function Start-HarnessWorker($HostExe,$HostArguments,$Stdout,$Stderr) {
            $encoded = $HostArguments.Substring($HostArguments.IndexOf('-EncodedCommand ') + '-EncodedCommand '.Length)
            $decoded = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($encoded))
            $commandTokens = $null
            $commandErrors = $null
            $commandAst = [Management.Automation.Language.Parser]::ParseInput($decoded,[ref]$commandTokens,[ref]$commandErrors)
            if ($commandErrors.Count) { throw $commandErrors[0] }
            $call = $commandAst.Find({param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.InvocationOperator -eq 'Ampersand'},$true)
            $script:handoffArguments = @{}
            for ($i=0; $i -lt $call.CommandElements.Count; $i++) {
                $element = $call.CommandElements[$i]
                if ($element -is [Management.Automation.Language.CommandParameterAst] -and $element.ParameterName -in @('Profile','ProfilePath')) {
                    $script:handoffArguments[$element.ParameterName] = $call.CommandElements[$i+1].SafeGetValue()
                }
            }
            Write-Fixture $Stdout ('[Harness Launcher] Run directory: ' + (Join-Path $OutputDirectory 'fake-launched-run'))
            Write-Fixture $Stderr ''
            $worker = [pscustomobject]@{Id=321; ExitCode=0}
            $worker | Add-Member ScriptMethod WaitForExit { param($Milliseconds) return $true }
            $worker | Add-Member ScriptMethod Dispose { }
            return $worker
        }
        function Read-HarnessLaunchSnapshot { return $null }
        $null = Invoke-WarmLauncher $game $external.Name 'LeanLocal' 'Headless' -ProfilePath $external.Path
        Check ($script:handoffArguments.ContainsKey('ProfilePath') -and -not $script:handoffArguments.ContainsKey('Profile') -and $script:handoffArguments.ProfilePath -ceq $external.Path) '常驻启动命令仅传 ProfilePath 且完整保留空格、单引号与中文'
        $null = Invoke-WarmLauncher $game 'named' 'LeanLocal' 'Headless'
        Check ($script:handoffArguments.ContainsKey('Profile') -and -not $script:handoffArguments.ContainsKey('ProfilePath') -and $script:handoffArguments.Profile -eq 'named') '名称模式继续通过 Profile 参数转发'
    }

    $badOptional = New-ProfileFixture (Join-Path $OutputDirectory 'bad-optional')
    [void][IO.Directory]::CreateDirectory((Join-Path $badOptional 'HeadlessProbePolicies.json'))
    Reject { Resolve-LauncherProfile $fixtureRepo '' $badOptional $false $true } 'regular profile input file'
    $badPolicy = New-ProfileFixture (Join-Path $OutputDirectory 'bad-policy')
    Write-Fixture (Join-Path $badPolicy 'ProbePolicies/Core.xml') '<ProbePolicy />'
    Reject { Resolve-LauncherProfile $fixtureRepo '' $badPolicy $false $true } 'Reserved or duplicate'
    $junction = Join-Path $OutputDirectory 'linked-profile'
    try { $null = New-Item -ItemType Junction -Path $junction -Target $namedRoot -ErrorAction Stop }
    catch { $skipped.Add('目录重解析点夹具不可创建：' + $_.Exception.Message) }
    if (Test-Path -LiteralPath $junction) {
        Reject { Resolve-LauncherProfile $fixtureRepo '' $junction $false $true } 'regular directory'
        $parentLink = Join-Path $OutputDirectory 'linked-parent'
        $null = New-Item -ItemType Junction -Path $parentLink -Target (Join-Path $OutputDirectory 'other') -ErrorAction Stop
        Reject { Resolve-LauncherProfile $fixtureRepo '' (Join-Path $parentLink $external.Name) $false $true } 'regular directory'
        $linkedConfig = Join-Path $OutputDirectory 'linked-config'
        [void][IO.Directory]::CreateDirectory($linkedConfig)
        $null = New-Item -ItemType Junction -Path (Join-Path $linkedConfig 'Config') -Target (Join-Path $namedRoot 'Config') -ErrorAction Stop
        Reject { Resolve-LauncherProfile $fixtureRepo '' $linkedConfig $false $true } 'regular directory'
    }
    $succeeded = $true
    Write-Host "ProfilePath offline checks PASS: $($checks.Count) assertions; $($skipped.Count) skipped. Evidence: $OutputDirectory"
} catch {
    $failure = $_.Exception.ToString()
    throw
} finally {
    $result = [ordered]@{startedAtUtc=$startedAtUtc; endedAtUtc=[DateTime]::UtcNow.ToString('o'); passed=$succeeded; assertions=$checks.Count; checks=$checks.ToArray(); skipped=$skipped.ToArray(); failure=$failure; outputDirectory=$OutputDirectory}
    Write-Fixture (Join-Path $OutputDirectory 'ProfilePathChecks.json') ($result | ConvertTo-Json -Depth 8)
}
