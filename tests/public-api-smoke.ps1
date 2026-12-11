#requires -Version 7
[CmdletBinding()]
param(
    [string]$RimWorldPath=$env:RIMWORLD_DIR,
    [string]$HarmonyAssembly=$env:RIMWORLD_HARMONY_DLL,
    [string]$HarnessAssembly=(Join-Path $PSScriptRoot '../mod/RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.dll'),
    [string]$ThirdPartyAssembly=''
)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
if(-not $HarmonyAssembly) {
    $HarmonyAssembly=Join-Path $RimWorldPath 'Mods/Harmony/1.7/Assemblies/0Harmony.dll'
    if(-not [IO.File]::Exists($HarmonyAssembly)) { $HarmonyAssembly=Join-Path $RimWorldPath '../../workshop/content/294100/2009463077/1.7/Assemblies/0Harmony.dll' }
}
[void][Reflection.Assembly]::LoadFrom([IO.Path]::GetFullPath($HarmonyAssembly))
foreach($dependency in @('UnityStubs.dll','Waylith.dll','com.rlabrecque.steamworks.net.dll','Assembly-CSharp.dll')) {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $RimWorldPath $dependency))
}
$core=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $HarnessAssembly).Path)
$expected=@(
    'IAutoTestCase','IExplicitOnlyAutoTestCase','AutoTestCaseBase','AutoTestCaseContext','AutoTestCaseResult','AutoTestStatus','TestYield','TestAssert','TestAssertionException',
    'PlayerWealthFixture','PlayerHomeWealth','PlayerWealthSnapshot','PlayerWealthStack','PlayerWealthFixtureResult','PlayerWealthRemovalResult',
    'RunResult','RunSummary','HarnessRequest','HarnessGameComponent',
    'PawnFixture','PawnFixtureHediff','PawnFixtureResult','PawnFixtureError','PawnFixturePosition',
    'PawnHealthSnapshot','PawnHealthEntry','PawnHediffInstance','PawnHediffSelection','PawnHealthCheck',
    'HarnessDeveloperExecutionKind','HarnessDeveloperActionIdentity','HarnessDeveloperActionService','HarnessDeveloperResolveResult','HarnessDeveloperSearchEntry','HarnessDeveloperSearchResult','HarnessDeveloperExecuteOutcome'
)
$exports=@($core.GetExportedTypes())
$difference=@(Compare-Object ($expected | Sort-Object) ($exports.Name | Sort-Object))
if($difference.Count) { throw ('公开 API 契约发生变化：' + ($difference | Out-String)) }
[xml]$version=Get-Content -LiteralPath (Join-Path $repo 'Version.props') -Raw
if($core.GetName().Version.ToString() -ne $version.Project.PropertyGroup.AssemblyVersion) { throw 'Core 程序集没有采用公共版本。' }
$xmlPath=[IO.Path]::ChangeExtension($HarnessAssembly,'.xml')
[xml]$documentation=Get-Content -LiteralPath $xmlPath -Raw
foreach($type in $exports) {
    $member=@($documentation.doc.members.member | Where-Object name -eq ('T:'+$type.FullName.Replace('+','.')))
    if($member.Count -ne 1 -or $member[0].SelectSingleNode('summary').InnerText -notmatch '[\u4e00-\u9fff]') { throw "公开类型缺少中文文档：$($type.FullName)" }
}
# 只创建无副作用的用例对象，不调用游戏入口或任何测试阶段。
$contract=$core.GetType('RimWorldAutoTestHarness.Cases.IAutoTestCase',$true)
$caseTypes=@($core.GetTypes() | Where-Object { -not $_.IsAbstract -and $contract.IsAssignableFrom($_) })
if($caseTypes.Count -ne 10) { throw "内置用例发现数量发生变化（当前 $($caseTypes.Count)，预期 10）。" }
$ids=@(foreach($type in $caseTypes) {
    if($type.IsPublic -or $null -eq $type.GetConstructor([Type[]]@())) { throw "内置用例反射构造契约错误：$($type.FullName)" }
    ([Activator]::CreateInstance($type)).Id
})
if(@($ids | Sort-Object -Unique).Count -ne $ids.Count) { throw '内置用例标识重复。' }
foreach($name in @('RimWorldAutoTestHarness.Bootstrap.LeanLocalDebugRuntimeBaselineComponent','RimWorldAutoTestHarness.Runtime.Environment.HarnessGameEpochState')) {
    $type=$core.GetType($name,$true)
    if($type.IsPublic -or $null -eq $type.GetConstructor([Type[]]@([Verse.Game]))) { throw "游戏组件反射构造契约错误：$name" }
}
if($ThirdPartyAssembly) {
    $thirdParty=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ThirdPartyAssembly).Path)
    $cases=@($thirdParty.GetTypes() | Where-Object { -not $_.IsAbstract -and $contract.IsAssignableFrom($_) })
    if($cases.Count -ne 1 -or ([Activator]::CreateInstance($cases[0])).Id -ne 'ThirdParty.Example.Basic') { throw '第三方用例不能通过公开契约发现和构造。' }
}
Write-Host "PASS public-api ($($exports.Count) exported types, $($caseTypes.Count) internal cases, XML documentation, shared version, reflection constructors)"
