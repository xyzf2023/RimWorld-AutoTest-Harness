#requires -Version 7
param(
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$GameDirectory,
    [Parameter(Mandatory)][string]$HarmonyPath,
    [Parameter(Mandatory)][string]$OutputFile
)
$ErrorActionPreference = 'Stop'
$checks = [Collections.Generic.List[string]]::new()
function Check([string]$Name, [bool]$Value) {
    if (!$Value) { throw "Failed: $Name" }
    $checks.Add($Name)
}
$gameDll = Join-Path $GameDirectory 'Assembly-CSharp.dll'
$report = [ordered]@{
    scope = 'production Harmony coverage, JIT and NativeToolCatalog on offline references'
    gameStarted = $false
    gameSha256 = (Get-FileHash -LiteralPath $gameDll).Hash
    candidateSha256 = (Get-FileHash -LiteralPath $Candidate).Hash
    harmonySha256 = (Get-FileHash -LiteralPath $HarmonyPath).Hash
    checks = $checks
    error = $null
}
try {
    $null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarmonyPath))
    foreach ($dependency in 'Waylith.dll','UnityStubs.dll','com.rlabrecque.steamworks.net.dll') {
        $null = [Reflection.Assembly]::LoadFrom((Join-Path $GameDirectory $dependency))
    }
    $game = [Reflection.Assembly]::LoadFrom($gameDll)
    $candidateAssembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Candidate))
    $patch = $candidateAssembly.GetType('RimWorldAutoTestHarness.Tools.Observation.TargetDamagePatches', $true)
    $method = $game.GetType('Verse.Thing', $true).GetMethod('TakeDamage')
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $ready = $patch.GetProperty('Installed',$flags)
    $generation = $patch.GetProperty('Generation',$flags)
    $transpiler = $patch.GetMethod('Transpiler',$flags)
    $harmony = [HarmonyLib.Harmony]::new('offline.n03.target-damage')
    $report.gameAssemblyVersion = $game.GetName().Version.ToString()
    Check '1.7 vanilla assembly' ($game.GetName().Version.Major -eq 1 -and $game.GetName().Version.Minor -eq 7)
    Check 'exact TakeDamage target' (@($patch.GetMethod('TargetMethods',$flags).Invoke($null,$null)).Count -eq 1 -and
        @($patch.GetMethod('TargetMethods',$flags).Invoke($null,$null))[0] -eq $method)
    $ilGenerator = $null
    $instructions = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($method, [ref]$ilGenerator)
    $rewritten = $transpiler.Invoke($null, (,$instructions))
    $injected = @($rewritten | Where-Object { $_.operand -is [Reflection.MethodInfo] -and $_.operand.DeclaringType -eq $patch })
    Check 'all four return branches plus worker result probed' (($injected.operand.Name -join ',') -ceq 'ObservedReturn,ObservedReturn,ObservedReturn,ObservedWorker,ObservedReturn')
    $labels = @($rewritten | Where-Object { $_.opcode -eq [Reflection.Emit.OpCodes]::Ldstr -and $_.operand -cin 'destroyed','zeroInput','absorbed','applied' })
    Check 'branch markers matched to real IL' (($labels.operand -join ',') -ceq 'destroyed,zeroInput,absorbed,applied')
    $worker = $injected | Where-Object { $_.operand.Name -eq 'ObservedWorker' }
    $at = $rewritten.IndexOf($worker)
    Check 'worker probe captures actual virtual Apply return' ($rewritten[$at-2].operand.DeclaringType.Name -ceq 'DamageWorker' -and
        $rewritten[$at-2].operand.Name -ceq 'Apply' -and $rewritten[$at-1].opcode -eq [Reflection.Emit.OpCodes]::Dup)
    $compiled = $harmony.CreateClassProcessor($patch).Patch()
    Check 'Harmony installed prefix, verified transpiler and finalizer' ($compiled.Count -eq 1 -and $ready.GetValue($null))
    $replacement = $compiled[0]
    $signature = [type[]](@($replacement.GetParameters() | ForEach-Object ParameterType) + @($replacement.ReturnType))
    $delegate = $replacement.CreateDelegate([Linq.Expressions.Expression]::GetDelegateType($signature))
    [Runtime.CompilerServices.RuntimeHelpers]::PrepareDelegate($delegate)
    Check 'real 1.7 patched method JIT compiled' $true
    # 损坏吸收分支的原版锚点，验证拒绝路径，随后重新安装恢复整套覆盖。
    $pre = @($instructions | Where-Object { $_.operand.Name -ceq 'PreApplyDamage' })
    Check 'unambiguous pre-damage anchor' ($pre.Count -eq 1)
    $pre[0].operand = $null
    $pre[0].opcode = [Reflection.Emit.OpCodes]::Nop
    $rejected = $transpiler.Invoke($null, (,$instructions))
    Check 'missing PreApplyDamage returns unchanged IL and disables observation' ($rejected.Count -eq $instructions.Count -and !$ready.GetValue($null))
    $previous = $generation.GetValue($null)
    $harmony.Unpatch($method, $transpiler)
    Check 'unpatch leaves incomplete coverage' (!$ready.GetValue($null))
    $null = $harmony.Patch($method,$null,$null,[HarmonyLib.HarmonyMethod]::new($transpiler),$null)
    Check 'reinstall starts a new coverage generation' ($ready.GetValue($null) -and $generation.GetValue($null) -gt $previous)
    $registered = $candidateAssembly.GetType('RimWorldAutoTestHarness.Tools.NativeToolCatalog',$true).GetProperty('Names').GetValue($null)
    foreach ($name in 'begin_target_damage','read_target_damage','end_target_damage') {
        Check "Native rimautotest/$name" ($registered -ccontains "rimautotest/$name")
    }
} catch {
    $report.error = $_.Exception.ToString()
    throw
} finally {
    $report | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 -LiteralPath $OutputFile
}
Write-Output "$($checks.Count) hook checks passed"
