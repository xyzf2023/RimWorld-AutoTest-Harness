#requires -Version 7
[CmdletBinding()]
param([string]$RepoRoot = (Join-Path $PSScriptRoot '..'), [switch]$BatchOnly)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$RepoRoot = [IO.Path]::GetFullPath($RepoRoot)
. (Join-Path $RepoRoot 'launcher/lib/HarnessStorage.ps1')
$taskRoot = Get-HarnessTaskRoot 'runtime-agent-offline'
$runRoot = Join-Path $taskRoot ([guid]::NewGuid().ToString('N'))
Assert-HarnessStoragePath $runRoot
[void][IO.Directory]::CreateDirectory($runRoot)
$tempPath = Join-Path $runRoot 'temp'
[void][IO.Directory]::CreateDirectory($tempPath)
$previous = @{}
foreach ($name in @('TEMP','TMP','DOTNET_CLI_HOME','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_GENERATE_ASPNET_CERTIFICATE','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH')) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
try {
    $env:TEMP = $tempPath
    $env:TMP = $tempPath
    $env:DOTNET_CLI_HOME = $runRoot
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:NUGET_PACKAGES = Join-Path $runRoot 'nuget/packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $runRoot 'nuget/http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $runRoot 'nuget/plugins-cache'
    $project = Join-Path $PSScriptRoot 'RuntimeAgentOffline/RuntimeAgentOffline.csproj'
    $serverSource = Join-Path $RepoRoot 'src/Harness.Core/Runtime/RuntimeAgent/RuntimeAgentServer.cs'
    $artifacts = Join-Path $runRoot 'artifacts'
    dotnet build $project --artifacts-path $artifacts "-p:RepoRoot=$RepoRoot" --disable-build-servers
    if ($LASTEXITCODE -ne 0) { throw "Runtime Agent 离线夹具构建失败，退出码 $LASTEXITCODE；产物：$runRoot" }
    $assembly = Join-Path $artifacts 'bin/RuntimeAgentOffline/debug/RuntimeAgentOffline.dll'
    $extra = @()
    if ($BatchOnly) { $extra = @('--batch-only') }
    dotnet exec $assembly $serverSource (Join-Path $RepoRoot 'bin/controller/RimWorldAutoTestHarness.Controller.exe') @extra
    if ($LASTEXITCODE -ne 0) { throw "Runtime Agent 离线检查失败，退出码 $LASTEXITCODE；产物：$runRoot" }
    Write-Host "离线检查产物：$runRoot"
}
finally {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
