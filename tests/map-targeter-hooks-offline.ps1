param(
    [Parameter(Mandatory)] [string]$Candidate,
    [Parameter(Mandatory)] [string]$GameDirectory,
    [Parameter(Mandatory)] [string]$OutputFile,
    [string]$HarmonyPath
)
$ErrorActionPreference = 'Stop'

# 用独立 pwsh 进程执行本脚本。所有补丁仅存在于该进程，无需启动游戏或创建传输端点。
$candidatePath = (Resolve-Path -LiteralPath $Candidate).Path
$gamePath = (Resolve-Path -LiteralPath $GameDirectory).Path
$gameDll = Join-Path $gamePath 'Assembly-CSharp.dll'
if (-not $HarmonyPath) { $HarmonyPath = Join-Path $gamePath 'Mods/Harmony/1.7/Assemblies/0Harmony.dll' }
$HarmonyPath = (Resolve-Path -LiteralPath $HarmonyPath).Path
$checks = [Collections.Generic.List[string]]::new()
$result = [ordered]@{
    scope = 'offline 1.7 IL, Harmony registration and JIT'
    gameVersion = (Get-Content -LiteralPath (Join-Path $gamePath 'Version.txt') -Raw).Trim()
    gameSHA256 = (Get-FileHash -LiteralPath $gameDll).Hash
    harmonySHA256 = (Get-FileHash -LiteralPath $HarmonyPath).Hash
    candidateSHA256 = (Get-FileHash -LiteralPath $candidatePath).Hash
    checks = $checks
    error = $null
}
function Check([string]$Name, [bool]$Pass) {
    if (-not $Pass) { throw "Failed: $Name" }
    $checks.Add($Name)
}
try {
    Check 'RimWorld 1.7 references' ($result.gameVersion -match '^1\.7(\.|$)')
    $null = [Reflection.Assembly]::LoadFrom($HarmonyPath)
    foreach ($dependency in 'Waylith.dll','UnityStubs.dll','com.rlabrecque.steamworks.net.dll') {
        $null = [Reflection.Assembly]::LoadFrom((Join-Path $gamePath $dependency))
    }
    $game = [Reflection.Assembly]::LoadFrom($gameDll)
    $candidateAssembly = [Reflection.Assembly]::LoadFrom($candidatePath)
    $catalog = $candidateAssembly.GetType('RimWorldAutoTestHarness.Tools.NativeToolCatalog', $true)
    function Invoke-OfflineTool([string]$Name, [string]$Body) {
        $arguments = [Text.Json.JsonDocument]::Parse($Body)
        try {
            $task = $catalog::InvokeAsync("rimautotest/$Name", $arguments.RootElement, [Threading.CancellationToken]::None)
            return $task.GetAwaiter().GetResult()
        } finally { $arguments.Dispose() }
    }
    $state = Invoke-OfflineTool 'get_targeter_state' '{}'
    Check 'Native snapshot without a loaded Game has no owner or session' (
        $state.success -and $state.owner -ceq 'none' -and !$state.anyTargeting -and $null -eq $state.sessionId)
    $inactive = Invoke-OfflineTool 'click_map_target_cell' '{"mapId":"Map_1","sessionId":"stale","x":1,"z":2}'
    Check 'A map click cannot be consumed without a playable game' (
        !$inactive.success -and !$inactive.inputConsumed -and $null -eq $inactive.accepted)
    $mixed = Invoke-OfflineTool 'click_map_target_cell' '{"mapId":"Map_1","sessionId":"stale","x":1,"z":2,"entityId":"thing"}'
    Check 'Native mixed selector rejected before input' (!$mixed.success -and $mixed.error.code -ceq 'InvalidMapTarget')
    $cancel = Invoke-OfflineTool 'cancel_current_targeter' '{"expectedOwner":"map","mapId":"Map_1","sessionId":"stale"}'
    Check 'An inactive session cannot be cancelled' (!$cancel.success -and !$cancel.changed -and $cancel.owner -ceq 'none')
    $prefix = 'RimWorldAutoTestHarness.Tools.UiInput.'
    $evidence = $candidateAssembly.GetType($prefix + 'MapTargeterEvidence', $true)
    $targeter = $game.GetType('RimWorld.Targeter', $true)
    $inputMethod = $targeter.GetMethod('ProcessInputEvents')
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $transpiler = $evidence.GetMethod('Transpiler', $flags)
    $ready = $evidence.GetProperty('Ready', $flags)
    $matched = $evidence.GetField('matched', $flags)

    $generator = $null
    $il = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($inputMethod, [ref]$generator)
    $argsForIL = [object[]]::new(1)
    $argsForIL[0] = $il
    $rewritten = $transpiler.Invoke($null, $argsForIL)
    $added = @($rewritten | Where-Object {
        $_.operand -is [Reflection.MethodInfo] -and $_.operand.DeclaringType.Namespace -eq $prefix.TrimEnd('.')
    } | ForEach-Object { $_.operand.Name })
    $actions = @($il | Where-Object {
        $_.operand -is [Reflection.MethodInfo] -and $_.operand.Name -ceq 'Invoke' -and
        $_.operand.DeclaringType.Name -ceq 'Action`1'
    }).Count
    $expected = @('CheckHit','Validated','BeginOrder','EndOrder','Validated') + @('BeforeAction','EndAction') * $actions
    Check 'Direct probes match hit, source validation, order and action branches' (
        $matched.GetValue($null) -and $actions -in @(1,2) -and ($added -join ',') -ceq ($expected -join ','))
    Check 'Inspecting IL alone cannot enable input' (-not $ready.GetValue($null))

    # 破坏一次真实 IL 的命中取值调用。变异体只在内存中交给转译器检查，绝不执行。
    $il = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($inputMethod, [ref]$generator)
    $hit = @($il | Where-Object { $_.operand -is [Reflection.MethodInfo] -and $_.operand.Name -ceq 'CurrentTargetUnderMouse' })
    Check 'Exactly one initial vanilla hit lookup' ($hit.Count -eq 1)
    $hit[0].opcode = [Reflection.Emit.OpCodes]::Nop
    $hit[0].operand = $null
    $argsForIL[0] = $il
    $unchanged = $transpiler.Invoke($null, $argsForIL)
    Check 'Missing vanilla hit anchor leaves the input unsupported' (
        -not $matched.GetValue($null) -and $unchanged.Count -eq $il.Count -and -not $ready.GetValue($null))

    $pawnOrder = $targeter.GetMethod('OrderPawnForceTarget')
    $orderPatch = $candidateAssembly.GetType($prefix + 'MapTargeterOrderHitPatch', $true)
    $orderRead = $orderPatch.GetMethod('Transpiler', $flags)
    $il = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($pawnOrder, [ref]$generator)
    $argsForIL[0] = $il
    $orderCode = $orderRead.Invoke($null, $argsForIL)
    $anchors = @($orderCode | Where-Object { $_.operand -is [Reflection.MethodInfo] -and
        $_.operand.DeclaringType -eq $orderPatch } | ForEach-Object { $_.operand.Name })
    Check 'Order probe sees second lookup, exact argument and ordinary return' (
        ($anchors -join ',') -ceq 'CheckResolved,BeforeOrder,AfterOrder')
    $orderCalls = @($il | Where-Object { $_.operand -is [Reflection.MethodInfo] -and $_.operand.Name -ceq 'OrderForceTarget' })
    Check 'Exactly one vanilla order instruction' ($orderCalls.Count -eq 1)
    $orderCalls[0].opcode = [Reflection.Emit.OpCodes]::Nop
    $orderCalls[0].operand = $null
    $unchanged = $orderRead.Invoke($null, $argsForIL)
    Check 'Missing actual order disables its probe' (-not $orderPatch.GetField('matched',$flags).GetValue($null) -and $unchanged.Count -eq $il.Count)

    $harmony = [HarmonyLib.Harmony]::new('offline.e08.map-targeter')
    $beginCount = @($targeter.GetMethods() | Where-Object Name -eq 'BeginTargeting').Count
    Check 'All five 1.7 BeginTargeting overloads are present' ($beginCount -eq 5)
    $patchCounts = [ordered]@{
        MapTargeterBeginPatch = $beginCount
        MapTargeterSourcePatch = 1
        MapTargeterStopPatch = 1
        MapTargeterPointerPatch = 1
        MapTargeterOrderHitPatch = 1
        MapTargeterEvidence = 1
    }
    foreach ($name in $patchCounts.Keys) {
        $type = $candidateAssembly.GetType($prefix + $name, $true)
        $compiled = $harmony.CreateClassProcessor($type).Patch()
        Check "Harmony replacements for $name" ($compiled.Count -eq $patchCounts[$name])
        foreach ($replacement in $compiled) {
            $signature = [type[]](@($replacement.GetParameters() | ForEach-Object ParameterType) + @($replacement.ReturnType))
            $delegateType = [Linq.Expressions.Expression]::GetDelegateType($signature)
            $delegate = $replacement.CreateDelegate($delegateType)
            [Runtime.CompilerServices.RuntimeHelpers]::PrepareDelegate($delegate)
            Check "JIT $($replacement.Name)" $true
        }
    }
    $info = [HarmonyLib.Harmony]::GetPatchInfo($inputMethod)
    Check 'Input uses installed prefix, transpiler and finalizer' (
        $info.Prefixes.owner -contains $harmony.Id -and $info.Finalizers.owner -contains $harmony.Id -and
        $info.Transpilers.owner -contains $harmony.Id -and $ready.GetValue($null))
    $harmony.Unpatch($inputMethod, $transpiler)
    Check 'Removing input transpiler disables input despite earlier successful matching' (-not $ready.GetValue($null))
    $null = $harmony.Patch($inputMethod, $null, $null, [HarmonyLib.HarmonyMethod]::new($transpiler), $null)
    Check 'Matching original input restores observation' ($ready.GetValue($null))
    $harmony.Unpatch($pawnOrder, $orderRead)
    Check 'Removing actual order and second hit observation disables map input' (-not $ready.GetValue($null))
}
catch { $result.error = $_.Exception.ToString(); throw }
finally {
    $result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $OutputFile -Encoding utf8
}
Write-Output "$($checks.Count) checks passed"
