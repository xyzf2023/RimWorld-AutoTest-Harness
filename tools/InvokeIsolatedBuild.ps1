[CmdletBinding()]
param([switch]$BuildVerbose)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\launcher\lib\HarnessStorage.ps1')
$stage = Get-HarnessBuildStagePath -StageId $env:RATH_BUILD_STAGE_ID
$buildTemp = $stage + '.temp-' + [guid]::NewGuid().ToString('N')
Assert-HarnessStoragePath $buildTemp
[void][IO.Directory]::CreateDirectory($buildTemp)
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
try {
    $env:TEMP = $buildTemp
    $env:TMP = $buildTemp
    & (Join-Path $PSScriptRoot 'InvokeBuild.ps1') -BuildVerbose:$BuildVerbose
    $buildExit = $LASTEXITCODE
} finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
    try {
        if ([IO.Directory]::Exists($buildTemp)) {
            [IO.Directory]::Delete($buildTemp, $true)
        }
    } catch { }
}
exit $buildExit
