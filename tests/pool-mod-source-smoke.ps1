[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repoRoot 'launcher\lib\LauncherOfflineWorkshop.ps1')
. (Join-Path $repoRoot 'launcher\lib\PoolLaunchInputs.ps1')
$root = Join-Path (Get-HarnessRunsRoot) ('pool-input-check-' + [guid]::NewGuid().ToString('N'))
$game = Join-Path $root 'fixture'
$workspace = Join-Path $root 'compiled-mod'
$run = Join-Path $root 'run'
$workshop = Join-Path $root 'workshop'
foreach ($path in @($run,$workshop)) { [void][IO.Directory]::CreateDirectory($path) }

function New-FixtureMod([string]$Path,[string]$Id) {
    [void][IO.Directory]::CreateDirectory((Join-Path $Path 'About'))
    [IO.File]::WriteAllText((Join-Path $Path 'About\About.xml'),"<ModMetaData><packageId>$Id</packageId></ModMetaData>")
}

function Assert-Refused([scriptblock]$Action,[string]$Expected) {
    try { [void](& $Action) }
    catch {
        if ($_.Exception.Message -notlike $Expected) { throw }
        return
    }
    throw "Expected refusal: $Expected"
}

New-FixtureMod (Join-Path $game 'Data\Core') 'ludeon.rimworld'
$harmony = Join-Path $game 'Mods\Harmony'
New-FixtureMod $harmony 'brrainz.harmony'
[void][IO.Directory]::CreateDirectory((Join-Path $harmony '1.7\Assemblies'))
# 解析器只需要检查路径；夹具不会加载或执行这个空文件。
[IO.File]::WriteAllBytes((Join-Path $harmony '1.7\Assemblies\0Harmony.dll'),[byte[]]@())
$old = Join-Path $game 'Mods\OldPackage'
New-FixtureMod $old 'test.poolmod'
New-FixtureMod $workspace 'test.poolmod'
Push-Location -LiteralPath $root
try {
    if ((Resolve-PoolModSourcePath '.\compiled-mod' -AllowLinked) -ne $workspace) {
        throw '相对 ModSource 未按当前 PowerShell 文件系统位置解析。'
    }
} finally { Pop-Location }
[IO.File]::WriteAllText((Join-Path $workspace 'Payload.txt'),'task build')
[IO.File]::WriteAllText((Join-Path $old 'Payload.txt'),'original')
$inactive = Join-Path $root 'inactive'
New-FixtureMod $inactive 'test.inactive'
$config = Join-Path $root 'ModsConfig.xml'
[IO.File]::WriteAllText($config,'<ModsConfigData><activeMods><li>brrainz.harmony</li><li>ludeon.rimworld</li><li>test.poolmod</li></activeMods></ModsConfigData>')
$inputs = @{ RimWorldPath=$game; ModsConfigPath=$config; WorkshopPath=$workshop }
$plan = Get-HarnessOfflineWorkshopPlan @inputs -ModSource @($workspace)
$package = @($plan.Packages | Where-Object PackageId -eq 'test.poolmod')
if ($package.Count -ne 1 -or $package[0].Kind -ne 'Task' -or $package[0].Path -ne $workspace) {
    throw 'Explicit package did not replace the installed candidate.'
}
$snapshot = @(Get-PoolModSnapshotPlan $plan)
$loaded = Initialize-PoolOfflineMods $plan $snapshot $run
$payload = Join-Path (Join-Path $loaded.ModsPath $package[0].LinkName) 'Payload.txt'
if ([IO.File]::ReadAllText($payload) -ne 'task build') { throw 'Unexpected loaded payload.' }
$packageRows = @(Get-PoolInputFiles $workspace | Sort-Object FullName | ForEach-Object {
    $_.FullName.Substring($workspace.Length + 1) + '|' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
})
$sha = [Security.Cryptography.SHA256]::Create()
try { $expectedHash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($packageRows -join "`n")))).Replace('-','') }
finally { $sha.Dispose() }
$rows = Get-Content -LiteralPath (Join-Path $run 'PoolMods.json') -Raw | ConvertFrom-Json
$row = @($rows | Where-Object packageId -eq 'test.poolmod')
if ($row.Count -ne 1 -or $row[0].sha256 -cne $expectedHash -or (Get-PoolPackageDigest $workspace) -cne $expectedHash) {
    throw 'Package digest does not match the established sorted-row format.'
}
$copyDestination = Join-Path $root 'copy-check'
$copyOutput = @(Copy-PoolInputFiles $workspace $copyDestination @(Get-PoolInputFiles $workspace))
if ($copyOutput.Count -ne 0) { throw 'Copy unexpectedly wrote to the pipeline.' }
Assert-Refused { Copy-PoolInputFiles $workspace $copyDestination @(Get-PoolInputFiles $workspace) -Append } '*'
foreach ($file in @((Get-PoolInputFiles $workspace)) + @((Get-PoolInputFiles $copyDestination))) {
    $stream = [IO.File]::Open($file.FullName,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $stream.Dispose()
}
Assert-Refused { Copy-PoolInputFiles $workspace (Join-Path $root 'hold-without-receipt') @() -HoldOpen } '*HoldOpen requires PassThru*'
Assert-Refused { Copy-PoolInputFiles $workspace (Join-Path $root 'outside-check') @((Get-Item (Join-Path $old 'Payload.txt'))) } '*outside source directory*'
$appendDestination = Join-Path $root 'append-check'
$payloadFile = Get-Item -LiteralPath (Join-Path $workspace 'Payload.txt')
$aboutFile = Get-Item -LiteralPath (Join-Path $workspace 'About\About.xml')
Copy-PoolInputFiles $workspace $appendDestination @($payloadFile)
$receipt = @(Copy-PoolInputFiles $workspace $appendDestination @($aboutFile) -Append -PassThru)
if ($receipt.Count -ne 1 -or $receipt[0].Path -cne 'About\About.xml' -or
    $receipt[0].Sha256 -cne (Get-FileHash -LiteralPath $aboutFile.FullName -Algorithm SHA256).Hash -or
    -not [IO.File]::Exists((Join-Path $appendDestination 'Payload.txt'))) {
    throw 'Append did not preserve the first copy and return the second file receipt.'
}

# 后续包复制期间，已复制文件必须保持锁定，新增目标文件也必须被末次清单发现。
$originalCopy = ${function:Copy-PoolInputFiles}
if ($snapshot.Count -lt 2) { throw 'The fixture needs multiple packages.' }
$script:firstSourceFile = $null
$script:firstTargetFile = $null
$script:firstTargetDirectory = $null
function Copy-PoolInputFiles([string]$Source,[string]$Destination,$Files,[switch]$Append,[switch]$PassThru,[switch]$HoldOpen) {
    $result = & $originalCopy $Source $Destination $Files -Append:$Append -PassThru:$PassThru -HoldOpen:$HoldOpen
    try {
        if ($null -eq $script:firstTargetDirectory) {
            if ($result.Files.Count -eq 0) { throw 'The first fixture package is empty.' }
            $script:firstSourceFile = Join-Path $Source $result.Files[0].Path
            $script:firstTargetFile = Join-Path $Destination $result.Files[0].Path
            $script:firstTargetDirectory = $Destination
        } else {
            Assert-Refused { [IO.File]::WriteAllBytes($script:firstSourceFile,[byte[]]@(1)) } '*'
            Assert-Refused { [IO.File]::WriteAllBytes($script:firstTargetFile,[byte[]]@(1)) } '*'
            [IO.File]::WriteAllText((Join-Path $script:firstTargetDirectory 'injected.txt'),'extra')
        }
        return $result
    }
    catch { if ($null -ne $result) { $result.Dispose() }; throw }
}
$changedRun = Join-Path $root 'changed-run'
[void][IO.Directory]::CreateDirectory($changedRun)
try { Assert-Refused { Initialize-PoolOfflineMods $plan $snapshot $changedRun } '*Input file count changed during snapshot*' }
finally { ${function:Copy-PoolInputFiles} = $originalCopy }
$sourceBytes = [IO.File]::ReadAllBytes($script:firstSourceFile)
$targetBytes = [IO.File]::ReadAllBytes($script:firstTargetFile)
[IO.File]::WriteAllBytes($script:firstSourceFile,$sourceBytes)
[IO.File]::WriteAllBytes($script:firstTargetFile,$targetBytes)
[IO.File]::WriteAllText((Join-Path $workspace 'Payload.txt'),'next build')
if ([IO.File]::ReadAllText($payload) -ne 'task build' -or [IO.File]::ReadAllText((Join-Path $old 'Payload.txt')) -ne 'original') {
    throw 'The snapshot shares writable data with a source.'
}
Assert-Refused { Get-HarnessOfflineWorkshopPlan @inputs -ModSource @($old,$workspace) } 'Duplicate ModSource*'
Assert-Refused { Get-HarnessOfflineWorkshopPlan @inputs -ModSource @($inactive) } '*is inactive*'
Assert-Refused { Get-HarnessOfflineWorkshopPlan @inputs -ModSource @((Join-Path $game 'Data\Core')) } '*cannot replace official*'
$proof = [ordered]@{ status='pass'; taskSource=$workspace; loadedPayload=$payload; duplicateRefused=$true; inactiveRefused=$true; officialRefused=$true }
[IO.File]::WriteAllText((Join-Path $root 'Check.json'),($proof | ConvertTo-Json))
Write-Host "PASS pool-mod-source $root"
