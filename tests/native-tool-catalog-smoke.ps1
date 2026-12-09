#requires -Version 7
[CmdletBinding()]
param(
    [string]$HarnessAssembly,
    [string]$RimWorldPath = $env:RIMWORLD_DIR
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$HarnessAssembly) { $HarnessAssembly = Join-Path $repo 'mod/RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.dll' }
if (!$RimWorldPath -and (Test-Path (Join-Path $repo 'Directory.Build.props'))) {
    [xml]$props = Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw
    $RimWorldPath = $props.Project.PropertyGroup.RimWorldDir
}
if (!$RimWorldPath) { throw 'Set RIMWORLD_DIR or specify -RimWorldPath.' }

# Load library metadata into the test host. No RimWorld entry point is invoked.
[void][Reflection.Assembly]::LoadFrom((Join-Path $RimWorldPath 'Assembly-CSharp.dll'))
$unity = [Reflection.Assembly]::LoadFrom((Join-Path $RimWorldPath 'UnityStubs.dll'))
$core = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarnessAssembly).Path)
$catalog = $core.GetType('RimWorldAutoTestHarness.Tools.NativeToolCatalog', $true)
$names = $catalog.GetProperty('Names').GetValue($null)
$invoke = $catalog.GetMethods() | Where-Object { $_.Name -eq 'InvokeAsync' -and $_.GetParameters().Count -eq 2 }
$tool = 'rimautotest/read_probe'
if ($names -notcontains $tool -or $names.Count -ne @($names | Sort-Object -Unique).Count) { throw 'Invalid tool catalog.' }
$readOnly = $catalog.GetMethod('IsReadOnly')
$allowed = @('read_probe', 'find_map_pawns', 'snapshot_scene', 'read_held_things', 'get_debug_state',
    'discover_state_surface', 'snapshot_state_surface', 'snapshot_pawn_abilities', 'snapshot_pawn_health',
    'read_hediff_instances', 'diff_pawn_health', 'check_pawn_health', 'count_lord_health', 'read_designations',
    'snapshot_quests', 'read_loaded_def', 'read_reservations', 'read_power_network', 'read_game_conditions',
    'read_world_pawn_membership', 'read_research', 'read_bills', 'read_counted_resource', 'read_corpses',
    'read_direct_pawn_relations', 'read_faction_relation') | ForEach-Object { 'rimautotest/' + $_ }
foreach ($name in $allowed) { if ($names -notcontains $name) { throw "Missing audited tool $name" } }
foreach ($name in $names) {
    if ($readOnly.Invoke($null, @($name)) -ne ($allowed -contains $name)) { throw "Incorrect read-only classification: $name" }
}
if ($readOnly.Invoke($null, @('unregistered/tool')) -or $readOnly.Invoke($null, @($null))) { throw 'Unknown tool is read-only.' }
$attribute = $core.GetType('RimWorldAutoTestHarness.Tools.NativeToolAttribute', $true)
if ([Activator]::CreateInstance($attribute, @('fixture/default')).ReadOnly) { throw 'ReadOnly must default to false.' }
Write-Host "Native read-only classification PASS ($($allowed.Count) allowed / $($names.Count) total; all other tools denied)."
function Call([string]$Name, [string]$Json) {
    $document = [System.Text.Json.JsonDocument]::Parse($Json)
    try { return $invoke.Invoke($null, @($Name, $document.RootElement)).GetAwaiter().GetResult() }
    finally { $document.Dispose() }
}
foreach ($case in @(
    @('unregistered/tool', '{}', 'Unknown Harness tool'),
    @($tool, '[]', 'must be a JSON object'),
    @($tool, '{}', 'Missing argument'),
    @($tool, '{"root":null}', 'cannot be null'),
    @($tool, '{"method":"GetType"}', 'Unknown or duplicate'),
    @($tool, '{"root":"pawn","root":"pawn"}', 'Unknown or duplicate')
)) {
    $rejected = $false
    try { [void](Call $case[0] $case[1]) }
    catch { if (!$_.Exception.GetBaseException().Message.Contains($case[2])) { throw }; $rejected = $true }
    if (!$rejected) { throw "Invalid input accepted for $($case[0])." }
}
$result = Call $tool '{"root":"invalid","path":"x","policy":"Core"}'
if ($result.success -ne $false -or $result.error.code -ne 'ProbeReadFailed') { throw 'Expected a structured rejection from the native probe.' }
$policyLoader = $core.GetType('RimWorldAutoTestHarness.Tools.Probe.ProbePolicyLoader', $true)
if (!$policyLoader.GetMethod('Load').Invoke($null, @('Core'))) { throw 'Packaged Core probe policy missing.' }
$nextFrame = $catalog.GetMethod('NextFrameAsync', [Reflection.BindingFlags]'Static,NonPublic')
$ct = [Threading.CancellationToken]::None
$waiting = $nextFrame.Invoke($null, @($ct))
if ($waiting.IsCompleted) { throw 'Frame wait completed before an update.' }
$catalog.GetMethod('Update').Invoke($null, @())
if (!$waiting.IsCompletedSuccessfully) { throw 'Frame wait did not complete on update.' }
$cancel = [Threading.CancellationTokenSource]::new()
try {
    $waiting = $nextFrame.Invoke($null, @($cancel.Token))
    $cancel.Cancel()
    if (!$waiting.IsCanceled) { throw 'Frame wait ignored cancellation.' }
}
finally { $cancel.Dispose() }

# Outside a selected control, a Harmony input prefix must defer to the real mouse.
$layout = $core.GetType('RimWorldAutoTestHarness.Tools.WindowUiLayout', $true)
$mouseButton = $layout.GetMethod('MouseButton', [Reflection.BindingFlags]'Static,NonPublic')
if (!$mouseButton.Invoke($null, @(0, $false, $false))) { throw 'Idle UI toolkit is intercepting physical input.' }
# Harmony finalizers inspect the real outcome. The acceptance result of the game
# widget is passed by value, preventing the hooks from manufacturing a success.
foreach ($pair in @(@('LayoutButtonPatch','__result'), @('LayoutInvisiblePatch','__result'), @('LayoutCheckboxPatch','checkOn'))) {
    $patch = $core.GetType('RimWorldAutoTestHarness.Tools.' + $pair[0], $true)
    $finalizer = $patch.GetMethod('Finalizer', [Reflection.BindingFlags]'Static,NonPublic')
    $observed = @($finalizer.GetParameters() | Where-Object Name -eq $pair[1])
    if ($observed.Count -ne 1 -or $observed[0].ParameterType -ne [bool]) { throw "Invalid widget confirmation in $($pair[0])." }
}
$inputApi = $unity.GetType('UnityEngine.Input', $true)
foreach ($name in @('GetMouseButton', 'GetMouseButtonDown', 'GetMouseButtonUp')) {
    if (!$inputApi.GetMethod($name, [Type[]]@([int]))) { throw "Missing 1.7 input method: $name." }
}
Write-Host "Native catalog PASS ($($names.Count) registered Harness tools, argument rejection, probe, policy loading, frame cancellation and UI input contracts)."
