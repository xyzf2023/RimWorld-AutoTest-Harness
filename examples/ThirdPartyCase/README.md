# 第三方 C# 用例示例

这是一个独立测试 MOD，不依赖业务 MOD 或 DLC。`BasicCase` 由 Harness 发现，检查当前游戏和地图均已加载；用例 ID 为 `ThirdParty.Example.Basic`。复制和修改时请同时更换 packageId、用例 ID 和程序集名称，避免与原例重复。

需要 Windows、.NET 10 SDK、RimWorld 1.7 安装、与当前源码匹配的已构建 Harness，以及运行时可找到的 Harmony 完整 MOD 包。构建 Harness 本身还需要 .NET Framework 4.7.2 引用程序集。示例的引用不会把游戏或 Harness DLL 复制进测试 MOD。

在仓库根目录的 PowerShell 中，先按项目测试数据规则绑定并核对指定 E 盘。`Get-HarnessTaskRoot` 校验绑定盘身份、写权限和预留空间；以下 `$task` 是专用于本例的一次性新目录，将游戏路径替换为实际安装。成品和中间文件均输出到该目录，构建时不会修改示例源码目录：

```powershell
$game = 'D:\steam\steamapps\common\RimWorld'
. .\launcher\lib\HarnessStorage.ps1
$task = Get-HarnessTaskRoot -Name ('third-party-example-' + [guid]::NewGuid().ToString('N'))
$mod = Join-Path $task 'TestMod'
$harness = (Resolve-Path 'mod/RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.dll').Path
New-Item -ItemType Directory -Force -Path (Join-Path $task 'Temp') | Out-Null
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
try {
  $env:TEMP = $env:TMP = Join-Path $task 'Temp'
  dotnet build 'examples/ThirdPartyCase/ThirdPartyCase.csproj' -c Release --disable-build-servers `
    "-p:RimWorldDir=$game" "-p:HarnessAssembly=$harness" `
    "-p:OutputPath=$mod/1.7/Assemblies/" `
    "-p:BaseIntermediateOutputPath=$task/obj/" "-p:MSBuildProjectExtensionsPath=$task/obj/" `
    -p:UseSharedCompilation=false
  if ($LASTEXITCODE -ne 0) { throw "示例构建失败，退出码 $LASTEXITCODE" }
} finally {
  $env:TEMP, $env:TMP = $oldTemp, $oldTmp
}
New-Item -ItemType Directory -Force -Path (Join-Path $mod 'About') | Out-Null
Copy-Item 'examples/ThirdPartyCase/About/About.xml' (Join-Path $mod 'About/About.xml')
```

成品目录应含 `About/About.xml` 和 `1.7/Assemblies/ThirdPartyCase.dll`。Harness 和 Harmony 是单独加载的依赖，不应放进示例包。

核对磁盘与槽位后，从仓库根目录通过正常入口启动：

```powershell
.\launcher\run-tests.ps1 -RimWorldPath $game -Profile 'third-party-example' `
  -Case 'ThirdParty.Example.Basic' -ModSource $mod -LaunchMode Headless
```

启动器退出后，在其输出的运行目录中核对 `RunComplete.json` 的 `completed` 为 `true`，以及 `Result.json` 中该用例的 `status` 为 `PASS`；退出码为 0 本身不足以证明用例通过。再核对池状态，确认槽位已复位。
