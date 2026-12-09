$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$pass = 0
$fail = 0

function Pass([string]$Name) { $script:pass++; Write-Host "[PASS] $Name" }
function Fail([string]$Name, [string]$Details) { $script:fail++; Write-Host "[FAIL] $Name"; if ($Details) { Write-Host $Details } }
function Read-Text([string]$Relative) { return Get-Content -LiteralPath (Join-Path $repoRoot $Relative) -Raw }

$about = [xml](Read-Text "mod\RimWorldAutoTestHarness\About\About.xml")
$versions = @($about.ModMetaData.supportedVersions.li)
if ($versions.Count -eq 1 -and $versions[0] -eq '1.7') { Pass "Harness package targets RimWorld 1.7" }
else { Fail "Harness package targets RimWorld 1.7" ($versions -join ',') }
$dependencyIds = @($about.ModMetaData.modDependencies.li | ForEach-Object { [string]$_.packageId })
$loadAfterIds = @($about.ModMetaData.loadAfter.li | ForEach-Object { [string]$_ })
if ($dependencyIds -contains "brrainz.harmony" -and $loadAfterIds -contains "brrainz.harmony") {
    Pass "Harness declares Harmony as a hard dependency and loadAfter"
}
else { Fail "Harness declares Harmony as a hard dependency and loadAfter" ($dependencyIds -join ",") }

$csproj = [xml](Read-Text "src\Harness.Core\Harness.Core.csproj")
$harmonyRef = $csproj.SelectSingleNode("//Reference[@Include='0Harmony']")
if ($null -ne $harmonyRef -and $harmonyRef.HintPath -eq '$(HarmonyAssemblyPath)' -and $harmonyRef.Private -eq 'false') {
    Pass "Harness references the selected Harmony assembly without bundling it"
}
else { Fail "Harness references the selected Harmony assembly without bundling it" ($harmonyRef | Out-String) }

$config = [xml](Read-Text 'profiles\default\Config\ModsConfig.xml')
$mods = @($config.ModsConfigData.activeMods.li | ForEach-Object { [string]$_ })
if ($config.ModsConfigData.version -eq '1.7' -and
    ($mods -join ' -> ') -eq 'brrainz.harmony -> ludeon.rimworld -> xyzf.rimworldautotestharness') {
    Pass 'default 1.7 profile loads exactly Harmony, Core, then Harness'
}
else { Fail 'default 1.7 profile loads exactly Harmony, Core, then Harness' ($mods -join ' -> ') }

$scenarioRaw = Read-Text "mod\RimWorldAutoTestHarness\1.7\Defs\ScenarioDefs\RimAutoTest_Scenarios.xml"
$scenario = [xml]$scenarioRaw
if ($scenarioRaw -match '<defName>RimAutoTest_Minimal</defName>' -and
    $scenarioRaw -match '<pawnCount>1</pawnCount>' -and
    $scenarioRaw -match '<pawnChoiceCount>1</pawnChoiceCount>' -and
    $scenarioRaw -match '<method>Standing</method>' -and
    $scenarioRaw -notmatch 'StartingThing' -and
    $scenarioRaw -notmatch 'StartingAnimal' -and
    $scenarioRaw -notmatch 'ScatterThings') {
    Pass "minimal scenario keeps one standing pawn and no starting resources"
}
else { Fail "minimal scenario keeps one standing pawn and no starting resources" $scenarioRaw }

$bootstrap = Read-Text "src\Harness.Core\Bootstrap\LeanQuickTestBootstrap.cs"
if ($bootstrap -match 'HarmonyPatch\(typeof\(Root_Play\), nameof\(Root_Play\.SetupForQuickTestPlay\)\)' -and
    $bootstrap -match 'HarmonyPrefix' -and
    $bootstrap -match 'EnvironmentLeanLocal' -and
    $bootstrap -match 'return true;' -and
    $bootstrap -match 'WorldGenerator\.GenerateWorld' -and
    $bootstrap -match 'Find\.Scenario\.PostIdeoChosen\(\)' -and
    $bootstrap -match 'PlanetCoverage = 0\.05f' -and
    $bootstrap -match 'MapSize = 200' -and
    $bootstrap -match 'StartingPawnCount = 1') {
    Pass "LeanLocal uses a conditional narrow quick-test Prefix and normal world/scenario pipeline"
}
else { Fail "LeanLocal uses a conditional narrow quick-test Prefix and normal world/scenario pipeline" $bootstrap }

if ($bootstrap -notmatch 'MAP_Mech' -and $bootstrap -notmatch 'MechanoidMechanitor' -and $bootstrap -notmatch 'Justice' -and $bootstrap -notmatch 'MapGenerator\.GenerateMap') {
    Pass "LeanLocal bootstrap is target-MOD agnostic and does not bypass normal MapGen"
}
else { Fail "LeanLocal bootstrap is target-MOD agnostic and does not bypass normal MapGen" "target-specific or direct MapGenerator shortcut detected" }

$request = Read-Text "src\Harness.Core\Runtime\HarnessRequest.cs"
$launcher = Read-Text "launcher\run-tests.ps1"
$warm = Read-Text "launcher\warm-session.ps1"
. (Join-Path $repoRoot 'launcher/lib/LauncherStartPreset.ps1')
if ($request -match 'environmentProfile' -and $request -match 'EnvironmentFullVanilla' -and $request -match 'EnvironmentLeanLocal' -and
    $launcher -match '\[string\]\$EnvironmentProfile = "FullVanilla"' -and
    $launcher -match '"environmentProfile"' -and (Resolve-LauncherStartEnvironment '' 'FullVanilla' '' $false).EnvironmentName -eq 'FullVanilla' -and
    $warm -match 'Resolve-LauncherStartEnvironment \$EnvironmentProfile ''LeanLocal''' -and
    (Resolve-LauncherStartEnvironment '' 'LeanLocal' '' $false).EnvironmentName -eq 'LeanLocal' -and
    $warm -match 'EnvironmentProfileChanged') {
    Pass "environment profile is explicit; normal launcher defaults FullVanilla while Warm Session defaults LeanLocal"
}
else { Fail "environment profile is explicit; normal launcher defaults FullVanilla while Warm Session defaults LeanLocal" "request/launcher/warm contract mismatch" }

$selfTest = Read-Text "src\Harness.Core\Cases\LeanBootstrapSelfTestCase.cs"
if ($selfTest -match 'Size\.x' -and $selfTest -match 'Size\.z' -and $selfTest -match 'planetCoverage' -and $selfTest -match 'FreeColonistsSpawned\.Count') {
    Pass "Lean bootstrap has post-map runtime verification"
}
else { Fail "Lean bootstrap has post-map runtime verification" $selfTest }

Write-Host "Lean Bootstrap smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "Lean Bootstrap smoke: PASS"
exit 0
