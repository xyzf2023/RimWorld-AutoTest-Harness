[CmdletBinding()]
param(
    [ValidateSet('Status','ValidateWrite','Launch')]
    [string]$Action = 'Status',
    [string]$RimWorldPath = $env:RIMWORLD_DIR,
    [string]$RequestBase64 = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $PSScriptRoot 'HarnessStorage.ps1')
. (Join-Path $PSScriptRoot 'LauncherProfile.ps1')

if ($Action -eq 'Launch') {
    # 通过固定脚本和强类型参数表转交数组、开关，外部内容不进入命令文本。
    if ([string]::IsNullOrWhiteSpace($RequestBase64) -or $RequestBase64.Length -gt 24576) {
        throw '启动请求为空或超过桥接参数长度上限。'
    }
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $request = $utf8.GetString([Convert]::FromBase64String($RequestBase64)) | ConvertFrom-Json -ErrorAction Stop
    if ($request -isnot [pscustomobject]) { throw '启动请求必须是 JSON 对象。' }
    foreach ($property in $request.PSObject.Properties) {
        if ($property.Name -cnotin @('kind','parameters')) { throw "未知启动请求字段：$($property.Name)" }
    }
    if (-not $request.PSObject.Properties['kind'] -or $request.kind -cnotin @('single','warm','profile-save') -or
        -not $request.PSObject.Properties['parameters'] -or $request.parameters -isnot [pscustomobject]) {
        throw '启动请求必须包含 kind（single、warm 或 profile-save）和 parameters 对象。'
    }
    $parameterTypes = @{
        RimWorldPath='String'; ProfilePath='String'; EnvironmentProfile='String'
        LaunchMode='String'; ExecutionMode='String'; BuildHarness='Switch'; PresetFile='String'
        ModSource='StringArray'; WorkshopPath='String'
    }
    if ($request.kind -ceq 'single') {
        $scriptPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'run-tests.ps1'
        $parameterTypes += @{
            Case='String'; All='Switch'; NoDeploy='Switch'; NoAutoExit='Switch'
            StartupTimeoutSeconds='Int'; RunTimeoutSeconds='Int'; ExitGraceSeconds='Int'
            NoProgressTimeoutSeconds='Int'; PoolWaitSeconds='Int'
        }
    } elseif ($request.kind -ceq 'profile-save') {
        $scriptPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'profile-save.ps1'
        $parameterTypes.Remove('EnvironmentProfile')
        $parameterTypes.Remove('PresetFile')
        $parameterTypes += @{ SavePath='String'; Deep='Switch' }
    } else {
        $scriptPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'warm-session.ps1'
        $parameterTypes += @{
            Command='String'; SessionName='String'; Plan='String'; TrackedPath='StringArray'; ForceRestart='Switch'
        }
    }
    $parameters = @{}
    foreach ($property in $request.parameters.PSObject.Properties) {
        $name = $property.Name
        $value = $property.Value
        if (-not $parameterTypes.ContainsKey($name)) { throw "面板不支持此启动参数：$name" }
        switch ($parameterTypes[$name]) {
            'String' {
                if ($value -isnot [string] -or $value.Contains([char]0)) { throw "参数 $name 必须是不含空字符的字符串。" }
                $parameters[$name] = $value
            }
            'StringArray' {
                if ($value -isnot [array] -or $value.Count -gt 128) { throw "参数 $name 必须是最多 128 项的字符串数组。" }
                foreach ($item in $value) {
                    if ($item -isnot [string] -or [string]::IsNullOrWhiteSpace($item) -or $item.Contains([char]0)) {
                        throw "参数 $name 包含无效字符串。"
                    }
                }
                $parameters[$name] = [string[]]$value
            }
            'Switch' {
                if ($value -isnot [bool]) { throw "参数 $name 必须是布尔值。" }
                $parameters[$name] = [Management.Automation.SwitchParameter]::new($value)
            }
            'Int' {
                if (($value -isnot [int] -and $value -isnot [long]) -or $value -lt 0 -or $value -gt 86400) {
                    throw "参数 $name 必须是 0 到 86400 之间的整数。"
                }
                $parameters[$name] = [int]$value
            }
        }
    }
    $global:LASTEXITCODE = 0
    & $scriptPath @parameters
    exit $LASTEXITCODE
}
if ($RequestBase64) { throw 'RequestBase64 仅用于 Launch。' }

$status = [ordered]@{
    dataRoot = $null
    runsRoot = $null
    recordsRoot = $null
    online = $false
    reason = ''
    mode = 'BoundVolume'
    rimWorldPath = $null
    rimWorldVersion = $null
    rimWorldReason = ''
    harmonyPath = $null
    harmonyAvailable = $false
    artifacts = [ordered]@{}
}

# 先读取本机记录位置，缺盘时仍可展示已有摘要；Status 不执行写入探针。
try {
    $status.recordsRoot = Get-HarnessRecordsRoot
    $configuration = Get-HarnessStorageConfiguration
    $status.dataRoot = $configuration.DataRoot
    $status.runsRoot = $configuration.RunsRoot
    if ($configuration.PSObject.Properties['Mode']) { $status.mode = $configuration.Mode }
    $status.runsRoot = Get-HarnessRunsRoot -ReadOnly:($Action -eq 'Status')
    $status.online = $true
} catch {
    $status.reason = $_.Exception.Message
}

# 此处只展示环境中的候选路径，完整 MOD 依赖仍由原启动器按 profile 核验。
try {
    $harmonyCandidates = @()
    if ($env:RIMWORLD_HARMONY_DLL) {
        $harmonyCandidates = @((Resolve-LauncherProfileFileSystemPath $env:RIMWORLD_HARMONY_DLL))
    }
    if (-not [string]::IsNullOrWhiteSpace($RimWorldPath)) {
        $status.rimWorldPath = Resolve-LauncherProfileFileSystemPath $RimWorldPath
        $versionPath = Join-Path $status.rimWorldPath 'Version.txt'
        if ([IO.File]::Exists($versionPath)) {
            $status.rimWorldVersion = [IO.File]::ReadAllText($versionPath).Trim()
        } else {
            $status.rimWorldReason = "未找到 RimWorld Version.txt：$versionPath"
        }
        if (-not $env:RIMWORLD_HARMONY_DLL) {
            $harmonyCandidates = @(
                (Join-Path $status.rimWorldPath 'Mods\Harmony\1.7\Assemblies\0Harmony.dll'),
                ([IO.Path]::GetFullPath((Join-Path $status.rimWorldPath '..\..\workshop\content\294100\2009463077\1.7\Assemblies\0Harmony.dll')))
            )
        }
    } else {
        $status.rimWorldReason = '尚未设置 -RimWorldPath 或 RIMWORLD_DIR。'
    }
    foreach ($candidate in $harmonyCandidates) {
        if ([IO.File]::Exists($candidate)) {
            $status.harmonyPath = $candidate
            $status.harmonyAvailable = $true
            break
        }
    }
    if (-not $status.harmonyAvailable -and $harmonyCandidates.Count -gt 0) {
        $status.harmonyPath = $harmonyCandidates[0]
    }
} catch {
    $status.rimWorldReason = $_.Exception.Message
}

foreach ($artifact in @(
    @{ Name='core'; Relative='mod\RimWorldAutoTestHarness\1.7\Assemblies\RimWorldAutoTestHarness.dll' },
    @{ Name='controller'; Relative='bin\controller\RimWorldAutoTestHarness.Controller.exe' },
    @{ Name='panel'; Relative='bin\panel\RimWorldAutoTestHarness.Panel.exe' },
    @{ Name='hiddenHost'; Relative='bin\hiddenhost\HiddenWindowHost.exe' },
    @{ Name='nonActivatingLauncher'; Relative='bin\nonactivatinglauncher\NonActivatingProcessLauncher.exe' },
    @{ Name='offlineHook'; Relative='bin\offlinehook\RimWorldAutoTestHarness.OfflineStartupHook.dll' }
)) {
    $path = Join-Path $repoRoot $artifact.Relative
    $status.artifacts[$artifact.Name] = [ordered]@{ path=$path; exists=[IO.File]::Exists($path) }
}

$status | ConvertTo-Json -Depth 5 -Compress
if ($Action -eq 'ValidateWrite' -and -not $status.online) { exit 1 }
