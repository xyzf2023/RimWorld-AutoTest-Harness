param(
    [Parameter(Mandatory)] [string]$Candidate,
    [Parameter(Mandatory)] [string]$GameDirectory,
    [Parameter(Mandatory)] [string]$HarmonyPath,
    [Parameter(Mandatory)] [string]$OutputFile
)
$ErrorActionPreference = 'Stop'
$candidatePath = (Resolve-Path -LiteralPath $Candidate).Path
$gameDll = Join-Path $GameDirectory 'Assembly-CSharp.dll'
$checks = [Collections.Generic.List[string]]::new()
$result = [ordered]@{
    scope = 'offline: vanilla IL, Harmony coverage, JIT and native catalog'
    gameSha256 = (Get-FileHash -LiteralPath $gameDll).Hash
    harmonySha256 = (Get-FileHash -LiteralPath $HarmonyPath).Hash
    candidateSha256 = (Get-FileHash -LiteralPath $candidatePath).Hash
    checks = $checks
    error = $null
}
function Check([string]$Name, [bool]$Pass) {
    if (!$Pass) { throw "Failed: $Name" }
    $checks.Add($Name)
}
try {
    $null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarmonyPath))
    foreach ($dependency in 'Waylith.dll','UnityStubs.dll','com.rlabrecque.steamworks.net.dll') {
        $null = [Reflection.Assembly]::LoadFrom((Join-Path $GameDirectory $dependency))
    }
    $game = [Reflection.Assembly]::LoadFrom($gameDll)
    $result.gameAssemblyVersion = $game.GetName().Version.ToString()
    Check '1.7 vanilla assembly' ($game.GetName().Version.Major -eq 1 -and $game.GetName().Version.Minor -eq 7)
    $candidateAssembly = [Reflection.Assembly]::LoadFrom($candidatePath)
    $patch = $candidateAssembly.GetType('RimWorldAutoTestHarness.Tools.Observation.PawnJobPatches', $true)
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $transpiler = $patch.GetMethod('Transpiler', $flags)
    $ready = $patch.GetProperty('Installed', $flags)
    $generation = $patch.GetProperty('Generation', $flags)
    $methods = @($patch.GetMethod('TargetMethods', $flags).Invoke($null, $null))
    $calls = @{ StartJob = 'Changed,Changed'; CleanupCurrentJob = 'AtCleanupEntry,Cleared'; ExposeData = 'CheckScribedJob' }
    Check 'Three original methods' ($methods.Count -eq $calls.Count)
    foreach ($method in $methods) {
        $gen = $null
        $il = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($method, [ref]$gen)
        $rewritten = $transpiler.Invoke($null, [object[]]@($il,$method,$gen))
        $anchors = @($rewritten | Where-Object { $_.operand -is [Reflection.MethodInfo] -and $_.operand.DeclaringType -eq $patch })
        Check "Exact probes for $($method.Name)" (($anchors.operand.Name -join ',') -ceq $calls[$method.Name])
        $writes = @($rewritten | Where-Object { $_.opcode.Name -eq 'stfld' -and $_.operand.Name -ceq 'curJob' })
        foreach ($write in $writes) {
            $pos = $rewritten.IndexOf($write)
            $distance = if ($method.Name -eq 'CleanupCurrentJob') { 5 } else { 3 }
            Check "Callback follows actual store in $($method.Name) at $pos" (
                $rewritten[$pos + $distance].operand -in $anchors.operand)
        }
        # 破坏实际赋值或读档锚点，转写器应原样返回输入，禁止沿用上一次的覆盖状态。
        $damage = $il | Where-Object {
            $_.operand.Name -ceq 'curJob' -and $_.opcode.Name -in 'stfld','ldflda'
        } | Select-Object -First 1
        $damage.opcode = [Reflection.Emit.OpCodes]::Nop
        $damage.operand = $null
        $unmodified = $transpiler.Invoke($null, [object[]]@($il,$method,$gen))
        Check "Malformed $($method.Name) retains input" ($unmodified.Count -eq $il.Count -and !$ready.GetValue($null))
    }
    $harmony = [HarmonyLib.Harmony]::new('offline.n01.pawn-jobs')
    $compiled = $harmony.CreateClassProcessor($patch).Patch()
    Check 'Harmony installed the complete coverage set' ($compiled.Count -eq $methods.Count -and $ready.GetValue($null))
    foreach ($replacement in $compiled) {
        $signature = [type[]](@($replacement.GetParameters() | ForEach-Object ParameterType) + @($replacement.ReturnType))
        $delegateType = [Linq.Expressions.Expression]::GetDelegateType($signature)
        $delegate = $replacement.CreateDelegate($delegateType)
        [Runtime.CompilerServices.RuntimeHelpers]::PrepareDelegate($delegate)
        Check "JIT $($replacement.Name)" $true
    }
    $catalog = $candidateAssembly.GetType('RimWorldAutoTestHarness.Tools.NativeToolCatalog', $true)
    $registered = $catalog.GetProperty('Names').GetValue($null)
    foreach ($name in 'begin_pawn_jobs','read_pawn_jobs','end_pawn_jobs') {
        Check "Native rimautotest/$name" ($registered -ccontains "rimautotest/$name")
    }
    foreach ($method in $methods) {
        $oldGeneration = $generation.GetValue($null)
        $harmony.Unpatch($method, $transpiler)
        Check "Unpatch $($method.Name) invalidates coverage" (!$ready.GetValue($null))
        $null = $harmony.Patch($method, $null, $null, [HarmonyLib.HarmonyMethod]::new($transpiler), $null)
        Check "Reinstall $($method.Name) advances generation" (
            $ready.GetValue($null) -and $generation.GetValue($null) -gt $oldGeneration)
    }
}
catch { $result.error = $_.Exception.ToString(); throw }
finally { $result | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 -LiteralPath $OutputFile }
Write-Output "$($checks.Count) checks passed"
