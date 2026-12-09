# Warm Runtime Session（常驻测试会话）

常驻会话复用同一个 RimWorld 进程连续执行多份 XML 计划，省去反复冷启动游戏的时间。运行数据存放在绑定数据目录的 `runs/` 与 `runs/WarmRuns/`，摘要记录在仓库 `runs/records/`。

## 隔离与恢复策略

```text
TestPlan 结束
├─ ContinueSameSession    -> 保持当前地图与 PID，直接继续下一轮
├─ RequireStrongIsolation -> 标记 NEEDS_RESET，下一轮在同一 PID 内重新读回已验证基线存档
└─ AbortUntrusted         -> 标记 TAINTED 并受控关闭进程，下次自动重建
```

## 复用条件（启动期指纹）

仅当以下条件全部一致时复用现有会话，否则自动重建：
- Harness MOD（`mod/RimWorldAutoTestHarness`）、当前 Profile 的 `ModsConfig.xml` / `Prerequisites.json`；
- 通过 `-TrackedPath` 跟踪的目标 MOD 目录内容；
- `-EnvironmentProfile`（默认 `LeanLocal`，可选 `FullVanilla` 或 `Preset`）及 `-PresetFile`；
- 显示模式（纯逻辑自动 `Headless`，UI/渲染/采帧自动 `NoWindow`，显式观察用 `Foreground`）。

> 仅修改外部 Controller C#、XML 计划或脚本时，**不需要重启游戏**。

## 基线与强复位

新会话建立时默认以 `LeanLocal`（精简地图）启动、暂停并保存基线存档。当需要强复位时，Controller 在原进程内重新加载该基线存档并核对：
- 游戏端返回的存档名与基线精确一致；
- 地图数量与 `mapId` 一致，且重新暂停并处于可玩状态；
- 允许加载过程中产生少量 `ticksGame` 漂移（仅记录供诊断，不作为失败条件）。

## 日常命令

```powershell
# 1. 启动或复用会话（-SessionName 可隔离不同任务）
.\launcher\warm-session.ps1 ensure -RimWorldPath 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld' -Profile 'default' -TrackedPath 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld\Mods\MyMod'

# 2. 运行 XML 计划（自动继承已有会话配置，必要时自动建立会话）
.\launcher\warm-session.ps1 run -Plan '.\examples\testplans\queued-incidents.xml'

# 3. 查看状态 / 手动回档基线 / 关闭会话（释放并发名额）
.\launcher\warm-session.ps1 status
.\launcher\warm-session.ps1 reset
.\launcher\warm-session.ps1 stop
```

## 在常驻会话运行 XML 计划

建议先离线静态校验，再用独立会话名运行并在结束时 `stop`：

```powershell
$plan = '.\examples\testplans\read-probe-valid.xml'
.\bin\controller\RimWorldAutoTestHarness.Controller.exe test-plan-validate --file $plan
if ($LASTEXITCODE -ne 0) { throw 'XML 计划校验失败' }

$session = 'plan-' + [guid]::NewGuid().ToString('N')
try {
    .\launcher\warm-session.ps1 run -SessionName $session -Profile default -EnvironmentProfile LeanLocal -Plan $plan
    $planExit = $LASTEXITCODE
} finally {
    .\launcher\warm-session.ps1 stop -SessionName $session
    $stopExit = $LASTEXITCODE
}
if ($planExit -ne 0 -or $stopExit -ne 0) { throw "计划退出码 $planExit，关闭退出码 $stopExit" }
```

- **静态校验**：支持返回最多 20 条结构化错误及推荐启动模式（`recommendedLaunchMode`）；可用 `--headless-probe-policies` 指定自定义 Headless 探针声明。
- **帧采集控制**：纯逻辑计划若需测帧，在 XML 根元素加 `observeFramePerformance="true"`（自动切 `NoWindow`）；若无需采帧，设 `observeFramePerformance="false"` 可启用连续 `ReadProbe` 批量合并。[管道与批量读取说明](NATIVE_RUNTIME.md#原生只读工具与批量读取)
- **结果位置**：每次运行快照保存在 `runs/WarmRuns/<id>/`（含 `TestPlan.xml`、`TestPlanResult.json`、`WarmRunEvidence.json`）；`PASS_WITH_ANOMALY` 表示断言通过但存在运行健康告警。

### 与已知良好的版本比较

1. 在基准版本上采帧运行，将通过的 `TestPlanResult.json` 另存为计划同目录的 `known-good.json`；
2. 在 XML 根元素加上 `framePerformanceBaseline="known-good.json"`；
3. 在候选版本上以相同存档和速度运行，查看 `framePerformance.comparison` 中的 P95 与尖峰对比结果。[阈值与字段说明](TEST_PLAN_XML_V1.md#与已知良好的帧性能基线比较)
