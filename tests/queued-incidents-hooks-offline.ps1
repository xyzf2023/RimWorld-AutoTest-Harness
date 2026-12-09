#requires -Version 7
param(
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$GameDirectory,
    [Parameter(Mandatory)][string]$HarmonyPath,
    [Parameter(Mandatory)][string]$OutputFile
)

$ErrorActionPreference = 'Stop'
$checks = [Collections.Generic.List[string]]::new()
function Check([string]$Name, [bool]$Passed) {
    if (!$Passed) { throw "Failed: $Name" }
    $checks.Add($Name)
}
$gameDll = Join-Path $GameDirectory 'Assembly-CSharp.dll'
$report = [ordered]@{
    scope = 'production IncidentQueueTick patch on isolated 1.7 assemblies'
    gameStarted = $false
    gameVersion = (Get-Content -LiteralPath (Join-Path $GameDirectory 'Version.txt') -Raw).Trim()
    gameSha256 = (Get-FileHash -LiteralPath $gameDll).Hash
    harmonySha256 = (Get-FileHash -LiteralPath $HarmonyPath).Hash
    candidateSha256 = (Get-FileHash -LiteralPath $Candidate).Hash
    checks = $checks
    error = $null
}
try {
    $null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarmonyPath))
    foreach ($name in 'Waylith.dll','UnityStubs.dll','com.rlabrecque.steamworks.net.dll') {
        $null = [Reflection.Assembly]::LoadFrom((Join-Path $GameDirectory $name))
    }
    $game = [Reflection.Assembly]::LoadFrom($gameDll)
    $candidateAssembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Candidate))
    $patchType = $candidateAssembly.GetType('RimWorldAutoTestHarness.Tools.Observation.QueuedIncidentPatches', $true)
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $ready = $patchType.GetProperty('Installed', $flags)
    $transpiler = $patchType.GetMethod('Transpiler', $flags)
    $method = [RimWorld.IncidentQueue].GetMethod('IncidentQueueTick')
    $report.assemblyVersion = $game.GetName().Version.ToString()
    Check 'verified 1.7.5014 rev1195 reference fingerprint' ($report.gameSha256 -ceq '11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124')
    Check 'no prior queue hook in this process' (!$ready.GetValue($null))

    $generator = $null
    $original = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($method, [ref]$generator)
    $markers = @(for ($i = 0; $i -lt $original.Count; $i++) {
        $operand = $original[$i].operand
        if ($operand -is [Reflection.MethodInfo] -and $operand.Name -cin 'TryFire','Notify_TriedToFire','Remove') {
            [ordered]@{ index = $i; declaringType = $operand.DeclaringType.ToString(); name = $operand.Name }
        }
    })
    $report.originalAnchors = $markers
    Check 'two actual TryFire calls and three Remove sites in the expected branch order' (($markers.name -join ',') -ceq 'TryFire,Notify_TriedToFire,Remove,Remove,TryFire,Notify_TriedToFire,Remove')
    Check 'the queue loop keeps the selected QueuedIncident in local 1' ($method.GetMethodBody().LocalVariables[1].LocalType -eq [RimWorld.QueuedIncident])

    $harmony = [HarmonyLib.Harmony]::new('offline.n04.queue')
    $compiled = $harmony.CreateClassProcessor($patchType).Patch()
    Check 'production patch installed on the original queue tick' ($ready.GetValue($null) -and $compiled.Count -eq 1 -and
        [HarmonyLib.Harmony]::GetPatchInfo($method).Transpilers.PatchMethod -contains $transpiler)
    $replacement = $compiled[0].CreateDelegate([Action[RimWorld.IncidentQueue]])
    [Runtime.CompilerServices.RuntimeHelpers]::PrepareDelegate($replacement)
    Check 'replacement JIT compiled and runs an empty original queue' ($null -eq $replacement.Invoke([RimWorld.IncidentQueue]::new()))

    $rewritten = @($transpiler.Invoke($null, @($original, $generator)))
    $injected = @($rewritten | Where-Object { $_.operand -is [Reflection.MethodInfo] -and $_.operand.DeclaringType -eq $patchType })
    $report.injected = @($injected.operand.Name)
    Check 'attempt, return, removal, expiry and retention probes in actual IL order' (($report.injected -join ',') -ceq 'Begin,Returned,BeforeRemove,Removed,BeforeRemove,Removed,Begin,Returned,BeforeRemove,Removed,Retained')
    foreach ($insn in ($injected | Where-Object { $_.operand.Name -ceq 'Returned' })) {
        $index = [Array]::IndexOf($rewritten, $insn)
        Check "returned probe at $index sees the direct boolean result" ($rewritten[$index-5].operand.Name -ceq 'TryFire' -and
            $rewritten[$index-4].opcode -eq [Reflection.Emit.OpCodes]::Dup)
    }
    foreach ($insn in ($injected | Where-Object { $_.operand.Name -ceq 'Removed' })) {
        $index = [Array]::IndexOf($rewritten, $insn)
        Check "removed probe at $index sees the direct boolean result" ($rewritten[$index-6].operand.Name -ceq 'Remove' -and
            $rewritten[$index-5].opcode -eq [Reflection.Emit.OpCodes]::Dup)
    }
    # 分别破坏首试、重试、到期移除的匹配位置，逐次重新取独立指令副本。
    foreach ($index in $markers.index) {
        $intact = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($method, [ref]$generator)
        $null = $transpiler.Invoke($null, @($intact, $generator))
        if (!$ready.GetValue($null)) { throw 'Expected intact transpiler coverage before independently changing an anchor.' }
        $broken = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($method, [ref]$generator)
        $name = $broken[$index].operand.Name
        $broken[$index].opcode = [Reflection.Emit.OpCodes]::Nop
        $broken[$index].operand = $null
        $rewrite = @($transpiler.Invoke($null, @($broken, $generator)))
        Check "lost $name anchor at $index disables coverage and preserves the input" (
            !$ready.GetValue($null) -and $rewrite.Length -eq $broken.Count -and $rewrite[$index].opcode -eq [Reflection.Emit.OpCodes]::Nop)
    }
    $intact = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($method, [ref]$generator)
    $null = $transpiler.Invoke($null, @($intact, $generator))
    if (!$ready.GetValue($null)) { throw 'Expected intact production patch before uninstalling it.' }
    $generation = $patchType.GetProperty('Generation', $flags)
    $beforeReinstall = $generation.GetValue($null)
    $harmony.Unpatch($method, $transpiler)
    Check 'removing the transpiler invalidates coverage' (!$ready.GetValue($null))
    $null = $harmony.Patch($method, $null, $null, [HarmonyLib.HarmonyMethod]::new($transpiler), $null)
    Check 'fresh installation verifies all queue branches under a new generation' ($ready.GetValue($null) -and
        $generation.GetValue($null) -gt $beforeReinstall)
} catch {
    $report.error = $_.Exception.ToString()
    throw
} finally {
    $report | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 -LiteralPath $OutputFile
}
Write-Output "$($checks.Count) queue hook checks passed"
