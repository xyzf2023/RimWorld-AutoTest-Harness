param(
    [Parameter(Mandatory)] [string]$Candidate,
    [Parameter(Mandatory)] [string]$GameDirectory,
    [Parameter(Mandatory)] [string]$OutputFile
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$candidatePath = (Resolve-Path -LiteralPath $Candidate).Path
$gamePath = (Resolve-Path -LiteralPath $GameDirectory).Path
$gameAssemblyPath = Join-Path $gamePath 'Assembly-CSharp.dll'
$harmonyPath = Join-Path $gamePath 'Mods/Harmony/1.7/Assemblies/0Harmony.dll'
$null = [Reflection.Assembly]::LoadFrom($harmonyPath)
$null = [Reflection.Assembly]::LoadFrom($gameAssemblyPath)
$candidateAssembly = [Reflection.Assembly]::LoadFrom($candidatePath)
$patchType = $candidateAssembly.GetType('RimWorldAutoTestHarness.Tools.Observation.LordMembershipPatches',$true)
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$read = $patchType.GetMethod('Transpiler',$flags)
$available = $patchType.GetProperty('Installed',$flags)
$generation = $patchType.GetProperty('Generation',$flags)
$targets = @($patchType.GetMethod('TargetMethods',$flags).Invoke($null,$null))
$expected = @{ AddPawnInternal = 'Joined'; RemovePawn = 'TakeReason,RemovedFromList,Left'; Notify_PawnLost = 'RemoveForReason';
    Cleanup = 'CheckBulkOwner,BulkLeft'; RemoveAllPawns = 'CheckBulkOwner,BulkLeft'; ExposeData = 'Pruned,Pruned' }
$checks = [System.Collections.Generic.List[object]]::new()
function Check([string]$name,[bool]$pass) {
    if (-not $pass) {throw "Failed: $name"}
    $checks.Add($name)
}
$result = [ordered]@{ scope = 'offline IL and local .NET process only'; gameVersion = (Get-Content (Join-Path $gamePath 'Version.txt') -Raw).Trim()
    gameDllSHA256=(Get-FileHash $gameAssemblyPath).Hash; harmonySHA256=(Get-FileHash $harmonyPath).Hash
    candidateSHA256=(Get-FileHash $candidatePath).Hash; checks=$checks; error=$null }
try {
    Check 'Six concrete original methods' ($targets.Count -eq 6)
    foreach ($target in $targets) {
        $gen = $null
        $il = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($target,[ref]$gen)
        $rewritten = $read.Invoke($null, [object[]]@($il,$target,$gen))
        $inserted = @($rewritten | Where-Object { $_.operand -is [Reflection.MethodInfo] -and $_.operand.DeclaringType -eq $patchType })
        $names = ($inserted | ForEach-Object { $_.operand.Name }) -join ','
        Check "Anchors for $($target.Name): $names" ($names -ceq $expected[$target.Name])
    }
    Check 'Shape checks alone never enable observation' (-not $available.GetValue($null))
    $target = ($targets | Where-Object Name -eq 'AddPawnInternal').PSObject.BaseObject
    $gen = $null
    $il = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($target,[ref]$gen)
    $write = $il | Where-Object { $_.opcode -eq [Reflection.Emit.OpCodes]::Stfld -and $_.operand.Name -eq 'lord' }
    $write.opcode = [Reflection.Emit.OpCodes]::Nop
    $rewritten = $read.Invoke($null, [object[]]@($il,$target,$gen))
    Check 'Missing add write disables subscription and preserves original input' (-not $available.GetValue($null) -and $rewritten.Count -eq $il.Count)
    $harmony = [HarmonyLib.Harmony]::new('offline.lordmembership.verify')
    $compiled = $harmony.CreateClassProcessor($patchType).Patch()
    Check 'Harmony emitted six replacements' ($compiled.Count -eq 6 -and $available.GetValue($null))
    foreach ($method in $compiled) {
        $parameters = [type[]]@($method.GetParameters() | ForEach-Object ParameterType)
        $delegateType = [Linq.Expressions.Expression]::GetActionType($parameters)
        $replacement = $method.CreateDelegate($delegateType)
        [Runtime.CompilerServices.RuntimeHelpers]::PrepareDelegate($replacement)
        Check "JIT prepared $($method.Name)" $true
    }
    foreach ($original in $targets) {
        $info = [HarmonyLib.Harmony]::GetPatchInfo($original)
        Check "Patched $($original.Name) by verified transpiler" ($info.Transpilers.Count -eq 1 -and $info.Transpilers[0].owner -eq $harmony.Id)
    }
    $installedGeneration = $generation.GetValue($null)
    $harmony.Unpatch($target,$read)
    Check 'Runtime unpatch disables subscription coverage' (-not $available.GetValue($null))
    $null = $harmony.Patch($target,$null,$null,[HarmonyLib.HarmonyMethod]::new($read),$null)
    Check 'Repatch advances coverage generation' ($available.GetValue($null) -and $generation.GetValue($null) -gt $installedGeneration)
    $catalog = $candidateAssembly.GetType('RimWorldAutoTestHarness.Tools.NativeToolCatalog',$true)
    $registered = $catalog.GetProperty('Names').GetValue($null)
    foreach ($tool in 'begin_lord_membership','read_lord_membership','end_lord_membership') {
        Check "Registered rimautotest/$tool" ($registered -ccontains "rimautotest/$tool")
    }
}
catch { $result.error=$_.Exception.ToString(); throw }
finally { $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $OutputFile -Encoding utf8 }
Write-Output "$($checks.Count) checks passed"
