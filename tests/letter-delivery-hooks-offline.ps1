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

# 保留指令顺序，成员操作数记录声明类型，以区别收信列表和延迟队列。
function Format-IL($Instructions) {
    ($Instructions | ForEach-Object {
        if ($_.operand -is [Reflection.MemberInfo]) {
            "$($_.opcode.Name) $($_.operand.DeclaringType.Name).$($_.operand.Name)"
        } else { $_.opcode.Name }
    }) -join '|'
}
function Read-IL([Reflection.MethodInfo]$Method) {
    $generator = $null
    ,([HarmonyLib.PatchProcessor]::GetOriginalInstructions($Method, [ref]$generator))
}

$gameDll = Join-Path $GameDirectory 'Assembly-CSharp.dll'
$report = [ordered]@{
    scope = '1.7 delivery IL, production transpiler placement and JIT'
    gameStarted = $false
    vanillaDeliveryExecuted = $false
    gameSha256 = (Get-FileHash -LiteralPath $gameDll).Hash
    candidateSha256 = (Get-FileHash -LiteralPath $Candidate).Hash
    harmonySha256 = (Get-FileHash -LiteralPath $HarmonyPath).Hash
    checks = $checks
}
try {
    $null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarmonyPath))
    foreach ($dll in 'Waylith.dll','UnityStubs.dll','com.rlabrecque.steamworks.net.dll') {
        $null = [Reflection.Assembly]::LoadFrom((Join-Path $GameDirectory $dll))
    }
    $game = [Reflection.Assembly]::LoadFrom($gameDll)
    $candidateDll = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Candidate))
    $report.gameAssemblyVersion = $game.GetName().Version.ToString()
    Check 'RimWorld 1.7' ($game.GetName().Version.Major -eq 1 -and $game.GetName().Version.Minor -eq 7)
    $letter = $game.GetType('Verse.Letter', $true)
    $stack = $game.GetType('Verse.LetterStack', $true)
    $receive = $stack.GetMethod('ReceiveLetter', [type[]]@($letter, [string], [int], [bool]))
    $instructions = Read-IL $receive
    $patch = $candidateDll.GetType('RimWorldAutoTestHarness.Tools.LetterDeliveryPatch', $true)
    $flags = [Reflection.BindingFlags]'Static,NonPublic'
    $transpiler = $patch.GetMethod('Transpiler', $flags)
    $rewritten = @($transpiler.Invoke($null, (,$instructions)))
    $patchedIL = Format-IL $rewritten
    Check 'positive delay queues and returns before the observer' ($patchedIL.Contains(
        'ldarg.3|ldc.i4.0|ble.s|ldarg.1|call Find.get_TickManager|callvirt TickManager.get_TicksGame|ldarg.3|add|stfld Letter.arrivalTick|ldarg.0|ldfld LetterStack.letterQueue|ldarg.1|callvirt List`1.Add|ret|ldarg.1|callvirt Letter.get_CanShowInLetterStack|brtrue.s|ret'))
    Check 'one probe at the actual delivery callback' (@($rewritten | Where-Object {
        $_.operand -is [Reflection.MethodInfo] -and $_.operand.DeclaringType.Assembly -eq $candidateDll
    }).Count -eq 1 -and $patchedIL.Contains(
        'stfld Letter.arrivalTick|ldarg.0|ldfld LetterStack.letters|ldarg.1|callvirt List`1.Add|call Find.get_Archive|ldarg.1|callvirt Archive.Add|pop|ldarg.1|ldarg.0|ldarg.1|call LetterObservation.Record|callvirt Letter.Received|ret'))

    # 检查到期分支跳过未到期项，送达时以零延迟重入，并移除同一下标的排队项。
    $tick = Read-IL ($stack.GetMethod('LetterStackTick'))
    $tickIL = Format-IL $tick
    $delivery = @($tick | Where-Object { $_.operand -eq $receive })
    $branch = @($tick | Where-Object { $_.opcode.Name -ceq 'blt.s' })
    $remove = @($tick | Where-Object { $_.operand.Name -ceq 'RemoveAt' })
    Check 'due tick calls the patched overload once then consumes the queue item' (
        $delivery.Count -eq 1 -and $branch.Count -eq 1 -and $remove.Count -eq 1 -and
        $tick[$tick.IndexOf($remove[0]) + 1].labels.Contains($branch[0].operand) -and
        $tickIL.Contains('callvirt TickManager.get_TicksGame|ldarg.0|ldfld LetterStack.letterQueue|ldloc.0|callvirt List`1.get_Item|ldfld Letter.arrivalTick|blt.s|ldarg.0|ldarg.0|ldfld LetterStack.letterQueue|ldloc.0|callvirt List`1.get_Item|ldnull|ldc.i4.0|ldc.i4.1|call LetterStack.ReceiveLetter|ldarg.0|ldfld LetterStack.letterQueue|ldloc.0|callvirt List`1.RemoveAt'))
    $close = Format-IL (Read-IL ($stack.GetMethod('RemoveLetter')))
    Check 'closure removes the live letter without delivery' ($close -ceq 'ldarg.0|ldfld LetterStack.letters|ldarg.1|callvirt List`1.Remove|pop|ldarg.1|callvirt Letter.Removed|ret')

    $harmony = [HarmonyLib.Harmony]::new('offline.e05.letter-delivery')
    $compiled = $harmony.CreateClassProcessor($patch).Patch()
    Check 'Harmony patched the exact delivery overload' (
        $compiled.Count -eq 1 -and $patch.GetProperty('Installed', $flags).GetValue($null) -and
        [HarmonyLib.Harmony]::GetPatchInfo($receive).Transpilers.PatchMethod -contains $transpiler)
    $replacement = $compiled[0]
    $signature = [type[]](@($replacement.GetParameters() | ForEach-Object ParameterType) + @($replacement.ReturnType))
    $delegate = $replacement.CreateDelegate([Linq.Expressions.Expression]::GetDelegateType($signature))
    [Runtime.CompilerServices.RuntimeHelpers]::PrepareDelegate($delegate)
    Check 'patched 1.7 method JIT compiled' $true
    $names = $candidateDll.GetType('RimWorldAutoTestHarness.Tools.NativeToolCatalog',$true).GetProperty('Names').GetValue($null)
    Check 'production native catalog exposes both letter tools' (
        $names -ccontains 'rimautotest/capture_letter_cursor' -and $names -ccontains 'rimautotest/read_received_letters')
} catch {
    $report.error = $_.Exception.ToString()
    throw
} finally {
    $report | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 -LiteralPath $OutputFile
}
Write-Output "$($checks.Count) letter hook checks passed"
