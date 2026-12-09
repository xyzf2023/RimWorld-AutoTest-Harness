#requires -Version 7
param(
    [Parameter(Mandatory)] [string]$Candidate,
    [Parameter(Mandatory)] [string]$GameDirectory,
    [Parameter(Mandatory)] [string]$HarmonyPath,
    [Parameter(Mandatory)] [string]$OutputFile
)
$ErrorActionPreference = 'Stop'
$checks = [Collections.Generic.List[string]]::new()
function Check([string]$Name, [bool]$Passed) {
    if (!$Passed) { throw "Failed: $Name" }
    $checks.Add($Name)
}

$gameDll = Join-Path $GameDirectory 'Assembly-CSharp.dll'
$report = [ordered]@{
    scope = 'production world target input IL, Harmony, JIT and NativeToolCatalog in an offline process'
    gameStarted = $false
    gameVersion = (Get-Content -LiteralPath (Join-Path $GameDirectory 'Version.txt') -Raw).Trim()
    gameSha256 = (Get-FileHash -LiteralPath $gameDll).Hash
    candidateSha256 = (Get-FileHash -LiteralPath $Candidate).Hash
    harmonySha256 = (Get-FileHash -LiteralPath $HarmonyPath).Hash
    checks = $checks
    error = $null
}
try {
    Check 'applicable 1.7.5014 rev1195 assembly' ($report.gameSha256 -ceq '11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124')
    $null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarmonyPath))
    foreach ($dependency in 'Waylith.dll','UnityStubs.dll','com.rlabrecque.steamworks.net.dll') {
        $null = [Reflection.Assembly]::LoadFrom((Join-Path $GameDirectory $dependency))
    }
    $game = [Reflection.Assembly]::LoadFrom($gameDll)
    $core = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Candidate))
    $prefix = 'RimWorldAutoTestHarness.Tools.UiInput.'
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $targeter = $game.GetType('RimWorld.WorldTargeter', $true)
    $inputMethod = $targeter.GetMethod('ProcessInputEvents')
    $evidence = $core.GetType($prefix + 'WorldTargeterEvidence', $true)
    $ready = $evidence.GetProperty('Ready', $flags)
    $transpiler = $evidence.GetMethod('Transpiler', $flags)
    Check 'world evidence disabled before patch installation' (!$ready.GetValue($null))

    # 用真实程序集里的指令和签名验证命中取值、校验、动作分支的相对位置。
    $generator = $null
    $il = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($inputMethod, [ref]$generator)
    $calls = @(for ($i = 0; $i -lt $il.Count; $i++) {
        $method = $il[$i].operand
        if ($method -is [Reflection.MethodInfo] -and $method.Name -cin 'CurrentTargetUnderMouse','Invoke') {
            [pscustomobject]@{ index = $i; method = $method }
        }
    })
    Check 'one native GlobalTargetInfo hit and two typed callbacks' (
        ($calls.method.Name -join ',') -ceq 'CurrentTargetUnderMouse,Invoke,Invoke' -and
        $calls[0].method.ReturnType -eq [RimWorld.Planet.GlobalTargetInfo] -and
        $calls[1].method.DeclaringType -eq [Func[RimWorld.Planet.GlobalTargetInfo,bool]] -and
        $calls[2].method -eq $calls[1].method)

    $rewritten = @($transpiler.Invoke($null, (,$il)))
    $added = @($rewritten | Where-Object { $_.operand -is [Reflection.MethodInfo] -and $_.operand.DeclaringType -eq $evidence })
    $report.probes = @($added.operand.Name)
    Check 'hit, validation and action probes in vanilla order' (
        ($report.probes -join ',') -ceq 'ObserveHit,ValidatorLoaded,BeforeValidator,AfterValidator,BeforeAction,AfterAction,BeforeStop,AfterStop')
    foreach ($callback in 'Validator','Action') {
        $before = $added | Where-Object { $_.operand.Name -ceq "Before$callback" }
        $after = $added | Where-Object { $_.operand.Name -ceq "After$callback" }
        $beforeIndex = [Array]::IndexOf($rewritten, $before)
        $afterIndex = [Array]::IndexOf($rewritten, $after)
        Check "original $callback invocation and direct boolean result" (
            $rewritten[$beforeIndex + 1].operand -eq $calls[1].method -and
            ($afterIndex -eq $beforeIndex + 2 -or ($afterIndex -eq $beforeIndex + 3 -and
                $rewritten[$afterIndex - 1].opcode -eq [Reflection.Emit.OpCodes]::Dup)))
    }
    $stop = $targeter.GetMethod('StopTargeting')
    $beforeStop = [Array]::IndexOf($rewritten, ($added | Where-Object { $_.operand.Name -ceq 'BeforeStop' }))
    $afterStop = [Array]::IndexOf($rewritten, ($added | Where-Object { $_.operand.Name -ceq 'AfterStop' }))
    Check 'probe wraps the ordinary return from the success branch StopTargeting' (
        $rewritten[$beforeStop + 1].operand -eq $stop -and $afterStop -eq $beforeStop + 2 -and
        @($rewritten[0..$beforeStop] | Where-Object { $_.operand.Name -ceq 'Use' }).Count -eq 0)
    $harmony = [HarmonyLib.Harmony]::new('offline.e09.world-targeter')
    foreach ($name in 'WorldTargeterBeginPatch','WorldTargeterStopPatch','WorldTargeterProcessInputEventsGenericPatch',
        'UiMousePositionOnUiGenericWorldTargetPatch','WorldTargetPointerHooks','WorldTargeterEvidence') {
        $class = $core.GetType($prefix + $name, $true)
        $compiled = $harmony.CreateClassProcessor($class).Patch()
        Check "installed $name" ($compiled.Count -gt 0)
        foreach ($replacement in $compiled) {
            $signature = [type[]](@($replacement.GetParameters() | ForEach-Object ParameterType) + @($replacement.ReturnType))
            $delegateType = [Linq.Expressions.Expression]::GetDelegateType($signature)
            [Runtime.CompilerServices.RuntimeHelpers]::PrepareDelegate($replacement.CreateDelegate($delegateType))
        }
        Check "JIT replacements for $name" $true
    }
    Check 'fully installed world evidence' ($ready.GetValue($null))
    $pointer = $core.GetType($prefix + 'WorldTargetPointerHooks', $true)
    $pointerInstalled = $pointer.GetProperty('Installed', $flags)
    Check 'world pointer sampling and raycast registered together' ($pointerInstalled.GetValue($null))
    $nativeLookup = [HarmonyLib.AccessTools]::Method($targeter, 'CurrentTargetUnderMouse')
    $pointerTranspiler = $pointer.GetMethod('Transpiler', $flags)
    $lookupIl = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($nativeLookup, [ref]$generator)
    $mouseLookup = @($lookupIl | Where-Object { $_.operand.Name -ceq 'MouseTile' -and $_.operand.DeclaringType -eq [RimWorld.GenWorld] })
    Check 'exactly one vanilla MouseTile in the real world targeter lookup' ($mouseLookup.Count -eq 1)
    $lookupIndex = $lookupIl.IndexOf($mouseLookup[0])
    $rewrittenLookup = @($pointerTranspiler.Invoke($null, (,$lookupIl)))
    Check 'only the targeter lookup is redirected to the scoped raycast' (
        $rewrittenLookup.Count -eq $lookupIl.Count -and $rewrittenLookup[$lookupIndex].operand.Name -ceq 'ReadTile' -and
        $rewrittenLookup[$lookupIndex].operand.DeclaringType -eq $pointer)
    $lookupIl = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($nativeLookup, [ref]$generator)
    $lookupIl[$lookupIndex].opcode = [Reflection.Emit.OpCodes]::Nop
    $lookupIl[$lookupIndex].operand = $null
    $fallback = @($pointerTranspiler.Invoke($null, (,$lookupIl)))
    Check 'missing MouseTile in the targeter lookup disables world input' (!$pointerInstalled.GetValue($null) -and $fallback.Length -eq $lookupIl.Count)
    $lookupIl = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($nativeLookup, [ref]$generator)
    $null = $pointerTranspiler.Invoke($null, (,$lookupIl))
    Check 'intact targeter lookup restores coverage' ($pointerInstalled.GetValue($null))

    $identity = $core.GetType($prefix + 'WorldTargetSelection', $true).GetMethod('MatchesIdentity', $flags)
    function Check-Identity([string]$Name, [bool]$Expected, [object[]]$Comparison) {
        Check $Name ($identity.Invoke($null, $Comparison) -eq $Expected)
    }
    Check-Identity 'empty tile matched by layer and index' $true @(21, 1, $null, 21, 1, $null)
    Check-Identity 'same index on another layer rejected' $false @(21, 1, $null, 21, 0, $null)
    Check-Identity 'same layer with another index rejected' $false @(21, 1, $null, 22, 1, $null)
    Check-Identity 'exact object on intended tile and layer' $true @(21, 1, 'WorldObject_7', 21, 1, 'WorldObject_7')
    Check-Identity 'different object at identical coordinates rejected' $false @(21, 1, 'WorldObject_7', 21, 1, 'WorldObject_8')
    Check-Identity 'tile hit cannot stand in for requested object' $false @(21, 1, 'WorldObject_7', 21, 1, $null)
    Check-Identity 'occupied tile cannot stand in for requested bare tile' $false @(21, 1, $null, 21, 1, 'WorldObject_7')

    # 每次只修改一份内存中的原版指令副本，缺少任一关键调用均须拒绝分发。
    $loads = @(for ($i = 0; $i -lt $il.Count; $i++) {
        if ($il[$i].operand -is [Reflection.FieldInfo] -and $il[$i].operand.Name -cin 'action','canSelectTarget') {
            [pscustomobject]@{ index = $i; field = $il[$i].operand.Name }
        }
    })
    Check 'two validation reads and a distinct action field' (($loads.field -join ',') -ceq 'canSelectTarget,canSelectTarget,action')
    $firstStop = @($il | Where-Object { $_.operand -eq $stop })[0]
    $stopAnchor = [pscustomobject]@{ index = $il.IndexOf($firstStop) }
    foreach ($call in ($calls + $loads + $stopAnchor)) {
        $broken = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($inputMethod, [ref]$generator)
        $broken[$call.index].opcode = [Reflection.Emit.OpCodes]::Nop
        $broken[$call.index].operand = $null
        $fallback = @($transpiler.Invoke($null, (,$broken)))
        Check "incomplete IL at $($call.index) keeps input disabled" (!$ready.GetValue($null) -and $fallback.Length -eq $broken.Count)
        $fresh = [HarmonyLib.PatchProcessor]::GetOriginalInstructions($inputMethod, [ref]$generator)
        $null = $transpiler.Invoke($null, (,$fresh))
        if (!$ready.GetValue($null)) { throw 'Intact IL should restore coverage before the next case.' }
    }
    $harmony.Unpatch($inputMethod, $transpiler)
    Check 'uninstalled observer disables world input' (!$ready.GetValue($null))
    $harmony.Unpatch($nativeLookup, $pointerTranspiler)
    Check 'removing the targeter raycast hook disables pointer input' (!$pointerInstalled.GetValue($null))

    # 只在本进程内连接未初始化的对象壳，调用原版起止方法；不创建地图、渲染器或运行游戏循环。
    $priorGame = [Verse.Current]::Game
    $stageIdentity = $core.GetType($prefix + 'WorldTargeterIdentity', $true)
    $readStage = $stageIdentity.GetMethod('CurrentStage', $flags)
    $readId = $stageIdentity.GetMethod('SessionId', $flags)
    try {
        $fixtureGame = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([Verse.Game])
        $world = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([RimWorld.Planet.World])
        $worldUi = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([RimWorld.WorldInterface])
        $instance = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($targeter)
        [RimWorld.Planet.World].GetField('UI').SetValue($world, $worldUi)
        [RimWorld.WorldInterface].GetField('targeter').SetValue($worldUi, $instance)
        [Verse.Game].GetField('worldInt', [Reflection.BindingFlags]'NonPublic,Instance').SetValue($fixtureGame, $world)
        [Verse.Current]::Game = $fixtureGame
        $callback = [Func[RimWorld.Planet.GlobalTargetInfo,bool]] { throw 'Unexpected gameplay callback during stage lifecycle.' }
        $begin = $targeter.GetMethod('BeginTargeting')
        $beginArgs = [object[]]@($callback, $true, $null, $false, $null, $null, $null, $null, $false)
        $null = $begin.Invoke($instance, $beginArgs)
        $firstId = $readId.Invoke($null, @( $instance ))
        Check 'real BeginTargeting issues a world stage' ($instance.IsTargeting -and $firstId -cmatch '^world-[a-f0-9]{32}$')
        $null = $begin.Invoke($instance, $beginArgs)
        $secondId = $readId.Invoke($null, @( $instance ))
        Check 'same targeter and delegate get a new stage on next BeginTargeting' ($secondId -cmatch '^world-[a-f0-9]{32}$' -and $secondId -cne $firstId)
        $second = $readStage.Invoke($null, @( $instance ))
        $stopObserved = $second.GetType().GetField('StopObserved', [Reflection.BindingFlags]'NonPublic,Instance')
        Check 'new stage has no stop evidence' (!$stopObserved.GetValue($second))
        [Verse.Current]::Game = $null
        Check 'old stage cannot be read under a different game' ($null -eq $readId.Invoke($null, @( $instance )))
        [Verse.Current]::Game = $fixtureGame
        $null = $stop.Invoke($instance, $null)
        Check 'real StopTargeting witnesses termination of the current stage' (
            $stopObserved.GetValue($second) -and !$instance.IsTargeting -and $null -eq $readId.Invoke($null, @( $instance )))
    } finally {
        [Verse.Current]::Game = $priorGame
    }

    $catalog = $core.GetType('RimWorldAutoTestHarness.Tools.NativeToolCatalog', $true)
    function Invoke-Catalog([string]$Name, [string]$Body) {
        $document = [Text.Json.JsonDocument]::Parse($Body)
        try {
            $task = $catalog::InvokeAsync("rimautotest/$Name",$document.RootElement,[Threading.CancellationToken]::None)
            if (!$task.Wait(2000)) { throw "Offline native call did not finish: $Name" }
            return $task.GetAwaiter().GetResult()
        } finally { $document.Dispose() }
    }
    $state = Invoke-Catalog 'get_targeter_state' '{}'
    Check 'native observation without Game has no readable owner or stage' ($state.success -and
        $state.targeterStateReadable -eq $false -and $state.owner -ceq 'none' -and !$state.anyTargeting -and $null -eq $state.sessionId)
    $inactive = Invoke-Catalog 'click_world_target' '{"sessionId":"stale","tileId":21,"layerId":1}'
    Check 'inactive world target rejects tile selection before input' (!$inactive.success -and !$inactive.consumed -and $null -eq $inactive.accepted -and $inactive.error.code -ceq 'StaleWorldTargeter')
    foreach ($bad in '{"sessionId":"stale","tileId":21}', '{"sessionId":"stale","layerId":1}',
        '{"sessionId":"stale","tileId":21,"layerId":1,"worldObjectId":"WorldObject_7"}') {
        $invalid = Invoke-Catalog 'click_world_target' $bad
        Check "invalid native world selector rejected: $bad" (!$invalid.success -and $invalid.error.code -ceq 'InvalidWorldTarget')
    }
    $cancel = Invoke-Catalog 'cancel_current_targeter' '{"expectedOwner":"world","sessionId":"stale"}'
    Check 'inactive world stage cannot be cancelled' (!$cancel.success -and !$cancel.changed -and $cancel.owner -ceq 'none')
} catch {
    $report.error = $_.Exception.ToString()
    throw
} finally {
    $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $OutputFile -Encoding utf8
}
Write-Output "$($checks.Count) world targeter checks passed"
