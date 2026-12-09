#requires -Version 7.6
[CmdletBinding()]
param([string]$HarnessAssembly)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$HarnessAssembly) {
    $HarnessAssembly = Join-Path $repo 'mod/RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.dll'
}
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarnessAssembly).Path)
$requestType = $assembly.GetType('RimWorldAutoTestHarness.Runtime.HarnessRequestLoader', $true)
$presetType = $assembly.GetType('RimWorldAutoTestHarness.Presets.PresetInput', $true)
$loadRequest = $requestType.GetMethod('Load')
$loadPreset = $presetType.GetMethod('Load', [Reflection.BindingFlags]'Static,NonPublic')

. (Join-Path $repo 'launcher/lib/HarnessStorage.ps1')
$run = Join-Path (Get-HarnessRunsRoot) ('.preset-input-smoke-' + [Guid]::NewGuid().ToString('N'))
$requestPath = Join-Path $run 'TestRequest.json'
$presetPath = Join-Path $run 'StartPreset.json'
$utf8 = [Text.UTF8Encoding]::new($false)
[void][IO.Directory]::CreateDirectory($run)

function Load-Preset([string]$Json, [hashtable]$Overrides = @{}, [switch]$Bom) {
    $encoding = if ($Bom) { [Text.UTF8Encoding]::new($true) } else { $utf8 }
    [IO.File]::WriteAllText($presetPath, $Json, $encoding)
    $request = @{
        protocolVersion = 1
        runId = 'offline-preset-parser'
        mode = 'targeted'
        caseIds = @('Harness.SelfTest.Basic')
        outputDirectory = $run
        autoExit = $false
        environmentProfile = 'Preset'
        presetFile = 'StartPreset.json'
        presetSha256 = (Get-FileHash -LiteralPath $presetPath -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    foreach ($key in $Overrides.Keys) { $request[$key] = $Overrides[$key] }
    [IO.File]::WriteAllText($requestPath, ($request | ConvertTo-Json), $utf8)
    $parsedRequest = $loadRequest.Invoke($null, @($requestPath.PSObject.BaseObject))
    return $loadPreset.Invoke($null, @($requestPath.PSObject.BaseObject, $parsedRequest.PSObject.BaseObject))
}

function Assert-Rejected([string]$Json, [string]$Message, [hashtable]$Overrides = @{}) {
    try { [void](Load-Preset $Json $Overrides) }
    catch {
        if (!$_.Exception.ToString().Contains($Message)) { throw }
        return
    }
    throw "Expected the preset to be rejected with '$Message'."
}

try {
    $preset = Load-Preset '{"world":{"seedString":"验收种子","planetCoverage":0.08},"map":{"elements":"Coast, River"},"start":{"scenarioSource":"FromDef"}}' -Bom
    if ($preset.world.seedString -cne '验收种子' -or $preset.map.elements.ToString() -cne 'Coast, River' -or
        $preset.start.scenarioId -cne 'Crashlanded' -or $preset.pawns.Count -ne 0) {
        throw 'Preset did not bind specified fields and preserve omitted defaults.'
    }

    Assert-Rejected '[]' 'must be a JSON object'
    Assert-Rejected '{"world":{"unused":true}}' 'unused'
    Assert-Rejected '{"World":{}}' 'World'
    Assert-Rejected '{"world":{"seedString":"one","seed\u0053tring":"two"}}' 'Duplicate preset field: $.world.seedString'
    Assert-Rejected '{"pawns":[null]}' 'cannot be null: $.pawns[0]'
    Assert-Rejected '{"world":null}' 'cannot be null: $.world'
    Assert-Rejected '{"world":{"planetCoverage":"0.08"}}' '$.world.planetCoverage'
    Assert-Rejected '{"world":{"planetCoverage":1e1000}}' 'out of range: $.world.planetCoverage'
    Assert-Rejected '{"map":{"elements":3}}' 'Expected named MapElement'
    Assert-Rejected '{"map":{"elements":"Coast, 2"}}' 'Invalid MapElement'
    Assert-Rejected '{"start":{"scenarioSource":"FromDef, CustomLocal"}}' 'Invalid PresetScenarioSource'
    Assert-Rejected '{"start":{"mechs":[{"count":60},{"count":41}]}}' 'start.mechs counts'
    Assert-Rejected '{"supplies":{"items":[{"count":100001}]}}' 'supplies.items may contain'
    Assert-Rejected ('{"pawns":[' + ((@('{}') * 101) -join ',') + ']}') 'pawns may contain at most 100'
    Assert-Rejected (' ' * (1MB + 1)) 'must contain 1 to 1048576 bytes'
    Assert-Rejected '{}' 'SHA-256 mismatch' @{ presetSha256 = ('0' * 64) }
    Assert-Rejected '{}' '64-character hexadecimal SHA-256' @{ presetSha256 = ('z' * 64) }
    Assert-Rejected '{}' "presetFile must be 'StartPreset.json'" @{ presetFile = '../StartPreset.json' }
    Assert-Rejected '{}' 'directory containing TestRequest.json' @{ outputDirectory = $repo }
    Assert-Rejected '{}' "require environmentProfile 'Preset'" @{ environmentProfile = 'FullVanilla' }

    Write-Host 'Preset input PASS (UTF-8/BOM, defaults, exact field names and enum names, malformed fields, resource bounds, snapshot identity).'
}
finally {
    [IO.File]::Delete($requestPath)
    [IO.File]::Delete($presetPath)
    [IO.Directory]::Delete($run)
}
