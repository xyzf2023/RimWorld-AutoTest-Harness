#requires -Version 7.0
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = Split-Path -Parent $PSScriptRoot
$preflight = Join-Path $repoRoot 'launcher/profile-prerequisites.ps1'
. (Join-Path $repoRoot 'launcher/lib/HarnessStorage.ps1')
$fixture = Join-Path (Get-HarnessRunsRoot) ('profile-prerequisites-smoke-' + [guid]::NewGuid().ToString('N'))
$steamApps = Join-Path $fixture 'steamapps'
$game = Join-Path $steamApps 'common/RimWorld'
$dlcAbout = Join-Path $game 'Data/TestExpansion/About'
$localAbout = Join-Path $game 'Mods/TestLocal/About'
$workshopAbout = Join-Path $steamApps 'workshop/content/294100/100/About'
foreach ($path in @($dlcAbout,$localAbout,$workshopAbout)) { [void][IO.Directory]::CreateDirectory($path) }

function Check([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Invoke-Preflight([string]$Config,[string]$Declaration,[string]$Name) {
    $output = Join-Path $fixture "$Name.json"
    $global:LASTEXITCODE = $null
    try {
        $raw = & $preflight -ProfileName 'fixture' -RimWorldPath $game -ModsConfigPath $Config `
            -PrerequisiteDeclaration $Declaration -EvidenceOutput $output 2>&1 | Out-String
    } catch { $raw = $_.Exception.Message }
    $value = if ([IO.File]::Exists($output)) { [IO.File]::ReadAllText($output) | ConvertFrom-Json }
    return [pscustomobject]@{ ExitCode=$LASTEXITCODE; Json=$value; Raw=$raw }
}

[IO.File]::WriteAllText((Join-Path $dlcAbout 'About.xml'), '<ModMetaData><name>Test Expansion</name></ModMetaData>')
[IO.File]::WriteAllText((Join-Path $localAbout 'About.xml'), '<ModMetaData><packageId>fixture.local</packageId></ModMetaData>')
[IO.File]::WriteAllText((Join-Path $workshopAbout 'About.xml'), '<ModMetaData><packageId>fixture.workshop</packageId></ModMetaData>')
$knownDlc = '<knownExpansions><li>ludeon.rimworld.testexpansion</li></knownExpansions>'
$baseMods = '<li>ludeon.rimworld</li><li>fixture.local</li><li>fixture.workshop</li>'
$configTemplate = '<ModsConfigData>{0}<activeMods>{1}</activeMods></ModsConfigData>'
$active = Join-Path $fixture 'ModsConfig-active.xml'
$inactive = Join-Path $fixture 'ModsConfig-inactive.xml'
[IO.File]::WriteAllText($active,($configTemplate -f $knownDlc,($baseMods + '<li>ludeon.rimworld.testexpansion</li>')))
[IO.File]::WriteAllText($inactive,($configTemplate -f $knownDlc,$baseMods))
$declaration = Join-Path $fixture 'Prerequisites.json'
[IO.File]::WriteAllText($declaration,'{"version":1,"prerequisites":[{"prerequisiteType":"official_dlc","id":"ludeon.rimworld.testexpansion","requiredBy":"fixture case"}]}')

# 已知扩展列表仍包含该 DLC，但只有活动列表决定是否满足前置。
$missingActive = Invoke-Preflight $inactive $declaration 'inactive'
$entry = $missingActive.Json.prerequisites[0]
Check ($missingActive.ExitCode -eq 1 -and -not $missingActive.Json.satisfied -and $missingActive.Json.declared -and
    $entry.prerequisiteType -eq 'official_dlc' -and $entry.id -eq 'ludeon.rimworld.testexpansion' -and
    $entry.declared -and $entry.installed -and -not $entry.active -and -not $entry.satisfied -and
    $entry.errorKind -eq 'not_active') "Expected an installed but inactive DLC. $($missingActive.Raw)"

$valid = Invoke-Preflight $active $declaration 'active'
$entry = $valid.Json.prerequisites[0]
$fields = @('prerequisiteType','id','displayName','declared','installed','active','requiredBy','satisfied','errorKind','message')
$missing = @($fields | Where-Object { $null -eq $entry.PSObject.Properties[$_] })
Check ($valid.ExitCode -eq 0 -and $valid.Json.satisfied -and $entry.declared -and $entry.installed -and
    $entry.active -and $entry.satisfied -and $null -eq $entry.errorKind -and $entry.displayName -ceq 'Test Expansion' -and
    $entry.requiredBy -ceq 'fixture case' -and $missing.Count -eq 0) "Expected a complete receipt for an active DLC. $($valid.Raw)"

$uninstalled = Join-Path $fixture 'Prerequisites-uninstalled.json'
[IO.File]::WriteAllText($uninstalled,'{"version":1,"prerequisites":[{"prerequisiteType":"official_dlc","id":"ludeon.rimworld.nonexistent"}]}')
$missingInstall = Invoke-Preflight $active $uninstalled 'uninstalled'
Check ($missingInstall.ExitCode -eq 1 -and -not $missingInstall.Json.prerequisites[0].installed -and
    $missingInstall.Json.prerequisites[0].errorKind -eq 'not_installed') 'Expected a missing DLC installation.'

$undeclared = Invoke-Preflight $active (Join-Path $fixture 'Absent.json') 'undeclared'
Check ($undeclared.ExitCode -eq 0 -and -not $undeclared.Json.declared -and $undeclared.Json.satisfied) 'Missing declarations should have no requirements.'

$badDeclaration = Join-Path $fixture 'Prerequisites-invalid.json'
[IO.File]::WriteAllText($badDeclaration,'{"version":2,"prerequisites":[]}')
$bad = Invoke-Preflight $active $badDeclaration 'bad-declaration'
Check ($null -eq $bad.Json -and $bad.Raw -match 'version must be 1') 'Malformed declaration did not fail closed.'
$badConfig = Join-Path $fixture 'ModsConfig-invalid.xml'
[IO.File]::WriteAllText($badConfig,'<ModsConfigData><activeMods><li>ludeon.rimworld</li>')
$bad = Invoke-Preflight $badConfig $declaration 'bad-config'
Check ($null -eq $bad.Json -and $bad.Raw -match 'fail closed') 'Malformed ModsConfig did not fail closed.'

$mods = Join-Path $fixture 'Prerequisites-mods.json'
[IO.File]::WriteAllText($mods,'{"version":1,"prerequisites":[{"prerequisiteType":"mod","id":"fixture.local"},{"prerequisiteType":"mod","id":"fixture.workshop"},{"prerequisiteType":"mod","id":"fixture.worksho"}]}')
$discover = Invoke-Preflight $active $mods 'mod-discovery'
$found = $discover.Json.prerequisites
Check ($discover.ExitCode -eq 1 -and $found.Count -eq 3 -and $found[0].satisfied -and
    $found[0].installBasis -match '^Mods\\TestLocal\\About\\About\.xml$' -and
    $found[1].satisfied -and $found[1].workshopScanned -and $found[1].installBasis -match 'workshop\\content\\294100\\100' -and
    -not $found[2].installed -and $found[2].workshopScanned -and $found[2].errorKind -eq 'not_installed') "Expected exact local and Workshop package discovery. $($discover.Raw)"

Write-Output "PASS profile prerequisite fixtures: $fixture"
