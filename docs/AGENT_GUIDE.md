# 代理操作手册

本手册面向 AI 代理与需要精确命令的开发者；项目概览见 [根目录 README](../README.md)。以下命令均从仓库根目录执行。

> **任务分流与工具优先级（避免上下文污染）**：
> - **首次从零部署 / 新电脑初始化** → 只读 [首次部署与配置指南](FIRST_TIME_SETUP.md)。
> - **日常写测试、跑测试、查结果** → 读本手册。
> - **优先使用 MCP**：若已接入 `rimworld-harness` MCP，日常探测、查步骤、校验 XML、启动测试、长轮询与查证据**一律优先调用 `harness_*` MCP 工具**（仅在绑定存储、同步/复位槽位等维护操作时使用命令行）；若客户端支持 MCP 但尚未配置，先主动建议用户按下方 [MCP Server](#mcp-server) 接入。
> - **优先级**：用户当前要求 > 本手册 > 专题文档；文档与源码不一致时以源码为准。

## 硬性约束

1. **测试数据只写绑定的专用数据目录**：启动前核对目标卷身份、写权限与空间；离线、不可写或空间不足时暂停，禁止回退到源码目录。
2. **只通过启动器操作游戏池**：单轮用 `launcher/run-tests.ps1`，常驻会话用 `launcher/warm-session.ps1`，维护用 `launcher/game-pool.ps1`。禁止手动占槽、直接写槽或按任务复制游戏。
3. **遵守槽位与并发上限**：默认 1 槽位、1 并发（可按需调至 1–16）；常驻会话同样占用并发名额，**用完必须 `stop`**。
4. **禁止擅自强杀存活进程**：普通 `Reset` 仅在核实旧进程已退出时才复位槽位；`Reset -Force` 仅在用户明确授权且确认需终止存活残留进程时执行，禁止换槽绕过隔离槽位。
5. **实事求是汇报结论**：历史通过不等于当前版本通过；未运行游戏不得宣称实机通过。

## 第一次使用

完整引导见 [FIRST_TIME_SETUP.md](FIRST_TIME_SETUP.md)。快速命令：

```powershell
$env:RIMWORLD_DIR = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
.\build.bat --no-pause
.\launcher\configure-storage.ps1 -DataRoot 'C:\RimWorld-AutoTest-Data'
.\launcher\game-pool.ps1 -Action Configure -SlotCount 1 -MaxConcurrency 1
.\launcher\game-pool.ps1 -Action Sync -SlotNumber 1
```

### 测试数据放在哪里

| 内容 | 位置 |
| --- | --- |
| 框架源码、公共脚本、示例与配置 | 仓库 `src/`、`launcher/`、`tests/`、`examples/`、`profiles/` |
| 一次性脚本、计划、独立构建 | 数据目录 `tasks/<任务名>/` |
| 每轮 MOD 快照、存档、日志与证据 | 数据目录 `runs/<runId>/`、常驻结果 `runs/WarmRuns/`、游戏池 `runs/game-pool/` |
| 离线摘要与恢复记录 | 仓库 `runs/records/<runId>.json`、`runs/records/pool-leases/` |

## 构建与首次自测

```powershell
.\build.bat --no-pause
.\launcher\run-tests.ps1 -Profile default -Case 'Harness.SelfTest.Basic'
.\launcher\game-pool.ps1 -Action Status
```

**首次自测通过**须同时满足 4 项：
1. 命令退出码为 `0`；
2. 运行目录 `RunComplete.json` 中 `completed = true`；
3. `Result.json` 中 `Harness.SelfTest.Basic` 的 `status = PASS`；
4. 结束后 `game-pool.ps1 -Action Status` 显示槽位恢复 `Ready`。

### 离线检查（需 PowerShell 7.4+ `pwsh`）

```powershell
pwsh -NoProfile -File .\tests\run-offline-checks.ps1 -Suite fast
pwsh -NoProfile -File .\tests\run-offline-checks.ps1 -Suite static
```

### 业务 MOD 的 C# 用例

1. 将业务 MOD 与测试 MOD 的 `packageId` 加入 `profiles/<配置名>/Config/ModsConfig.xml`（或用 `-ProfilePath '<外部配置目录>'`）；
2. 运行：

```powershell
.\launcher\run-tests.ps1 -Profile '<配置名>' -Case '<用例 ID>' -ModSource '<成品 MOD 目录>'
```

若开发机通过目录联接（Junction / Symlink）挂载业务 MOD，`run-tests.ps1`、`warm-session.ps1` 与 `profile-save.ps1` 默认开启 `-AllowLinkedModSource`（自动将 `-ModSource` 解析为规范本地实体目录后按实体文件拷贝进本轮快照，游戏池槽位、Profile 与运行目录仍严格禁止联接）；如需严格拒绝联接来源，可显式传入 `-AllowLinkedModSource:$false`。

无需编写用例即可对当前 Profile 做一键冒烟巡检（验证进图、推进 60 tick、统计活跃 MOD 的 Def 数量、执行成本表与配方全域静默自检并检查无新增错误日志，生成 `ModSmokeAudit.json`）：

```powershell
.\launcher\run-tests.ps1 -Profile '<配置名>' -Case 'Harness.Smoke.ModAudit' -ModSource '<成品 MOD 目录>'
```

示例见 [ThirdPartyCase](../examples/ThirdPartyCase/README.md)；业务探针规则放在 `ProbePolicies/`。

### 槽位维护与磁盘预留

- 池所在卷默认保留 3 GiB，并为本轮另预留 1 GiB 与输入大小。
- Steam 更新后需重新 `Sync` 已初始化槽位；槽位异常中断时，若旧游戏进程已退出，可根据配置的 `StaleSlotRecovery`（`Manual` / `AutoRecover`，未配置默认 `Manual`）手动执行 `Reset` 或由启动器自动自愈，详见 [槽位恢复说明](GAME_POOL_REBOOT_RECOVERY.md)。
- 仅在旧进程仍存活且用户明确授权时，先核对当轮 `RunId` 再执行强制复位并复查 `Ready`：

```powershell
.\launcher\game-pool.ps1 -Action Reset -SlotNumber <N> -Force -ExpectedRunId '<当轮 ID>'
.\launcher\game-pool.ps1 -Action Status
```

## 离线查找 XML 步骤

写 XML 计划前先查步骤规格（离线可用，无需游戏）：

```powershell
$ctl = '.\bin\controller\RimWorldAutoTestHarness.Controller.exe'
& $ctl find-step 尸体
& $ctl find-step AssertCorpseDelta
& $ctl find-step 'FindPawn,ReadProbe,AssertEquals'
```

语法总览见 [XML 核心语法与领域导航](TEST_PLAN_XML_V1.md)。

## 在常驻会话运行 XML 计划

先静态校验，再用独立会话名执行，最后务必 `stop` 归还名额：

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
.\launcher\game-pool.ps1 -Action Status
```

- 纯逻辑计划自动选 `Headless`，涉及 UI/渲染/采帧自动选 `NoWindow`，需观察画面传 `-LaunchMode Foreground`。
- 结果看输出目录的 `TestPlanResult.json` 与 `WarmRunEvidence.json`。细节见 [常驻会话](WARM_RUNTIME_SESSION.md)。

### 与已知良好的版本比较

将已知良好运行的 `TestPlanResult.json` 存为 `known-good.json`，在 XML 根元素添加 `framePerformanceBaseline="known-good.json"`，对比结果见 `framePerformance.comparison`。详见 [性能对比说明](test-plan/performance.md)。

## 用预设准备测试场景

```powershell
.\launcher\run-tests.ps1 -Profile default -LaunchMode Headless -PresetFile .\examples\presets\workshop.json
```

运行后核对 `StartPresetResult.json` 的 `succeeded` 与 `evidence`。字段说明见 [开局预设](START_PRESETS.md)。

## 测量现有存档的性能

```powershell
.\launcher\profile-save.ps1 -RimWorldPath $env:RIMWORLD_DIR -SavePath 'C:\Saves\Colony.rws' -Deep
```

- 省略 `-SavePath` 时自动取默认存档目录最新 `.rws`；`-LaunchMode` 支持 `NoWindow`（默认）和 `Foreground`。
- 对暂停、1x、3x 三档分别采样，`-Deep` 额外采样高消耗方法与 MOD 归属；报告输出为 `SavePerfReport.json` 与 `SavePerfSummary.md`。
- 也可在控制面板左侧「存档性能检测」专页可视化操作与查看图表。

## 本地控制面板

双击根目录 `start-panel.bat` 或运行 `.\launcher\panel.ps1`（仅监听 `127.0.0.1`）。完整说明见 [控制面板](CONTROL_PANEL.md)。

## MCP Server

如果客户端支持 MCP，可将以下配置加入 MCP 设置（将路径替换为本机实际位置），代理即可直接调用 17 个内置工具：

```json
{
  "mcpServers": {
    "rimworld-harness": {
      "command": "<仓库绝对路径>\\bin\\mcp\\RimWorldAutoTestHarness.Mcp.exe",
      "args": ["--repo", "<仓库绝对路径>"],
      "env": {
        "RIMWORLD_DIR": "<RimWorld 安装目录>"
      }
    }
  }
}
```

**推荐调用顺序**：
1. 探测与准备：`harness_detect_environment`（自动找游戏/工坊路径与存档）→ 需要排查存档 MOD 时调 `harness_read_save_mods`；
2. 编写与校验：`harness_find_step` 查步骤 → `harness_validate_plan` 离线校验 XML；
3. 执行与等待：`harness_start_case_run` / `harness_start_warm_run` / `harness_profile_save`（支持 `launchMode: "NoWindow" | "Foreground"` 与 `deep: true`）→ 用 `harness_job_status`（`waitSeconds: 60`）等待拿到 `runId`；
4. 查看与收尾：`harness_get_run_evidence` 读结果；常驻任务结束务必调 `harness_warm_session_control(command: "stop")` 释放并发名额。

完整协议与工具清单见 [MCP 专题](MCP_SERVER.md)。

## 查看结果

| 关注点 | 查看文件 |
| --- | --- |
| C# 用例结果 | 运行目录 `Result.json` + `RunComplete.json` |
| XML 计划结果 | `TestPlanResult.json`（常驻模式位于 `runs/WarmRuns/<id>/`） |
| 启动卡点 / 崩溃 / OOM | `LaunchStages.json`、`LauncherError.json`、`RunState.json`、`Player.log` |
| 存档性能报告 | `SavePerfReport.json`、`SavePerfSummary.md` |

### 退出码

| 退出码 | 含义 |
| --- | --- |
| `0` | 正常完成，无 `FAIL` / `ERROR`（允许 `SKIP` / `UNSUPPORTED`，须核对结果文件） |
| `1` | 有用例失败、报错或中止 |
| `2` | 启动、环境、进程或完成产物校验失败 |

## 失败归因与防误报判定

自动测试在人工构造的环境与前置条件下运行，**不是绝对真理**。出现失败用例或报错时，须先归因再决定是否修改被测 MOD：

1. **三类归因**：
   - **真实 MOD 缺陷**：在正常玩家可达的游戏流程中也能复现，确属被测 MOD 的逻辑、Def 或补丁问题，应定位根因并修复。
   - **测试误报**：仅因测试剧本构造了正常游戏不可达的状态、等待时机过短、前置条件遗漏或断言期望写偏导致的失败；**禁止为了让测试变绿而修改正常游戏逻辑，或添加隐式冷却重置、无敌、报错豁免**。
   - **环境与依赖问题**：缺少 DLC/前置 MOD、游戏版本不匹配、槽位未同步或磁盘空间不足；按环境问题处理，不归咎于被测 MOD。
2. **核查顺序**：
   - 先看 `harness_get_run_evidence` 或结果文件中的 `blockedAt`、`failedSteps`（含 XML 行号与修复建议）和 `logSummary`（精选错误/警告计数与样本）；
   - 再对照测试计划或 C# 用例的 Arrange/Act 前提，判断该状态在正常游玩中是否真实可达；
   - 仅依据原始运行产物下结论，不另建临时归档目录、不伪造或修改证据文件。

## 目录与专题索引

| 内容 | 位置 |
| --- | --- |
| 源码与 MOD | [Core](../src/Harness.Core) · [Controller](../src/Harness.Controller) · [Panel](../src/Harness.Panel) · [Automation](../src/Harness.Automation) · [mod](../mod) |
| 脚本与工具 | [launcher](../launcher) · [tools](../tools) · [构建与存储](BUILD_AND_STORAGE.md) · [槽位恢复](GAME_POOL_REBOOT_RECOVERY.md) |
| XML 与运行时 | [XML 语法](TEST_PLAN_XML_V1.md) · [原生运行时](NATIVE_RUNTIME.md) · [常驻会话](WARM_RUNTIME_SESSION.md) · [开局预设](START_PRESETS.md) |
| 示例与配置 | [examples](../examples) · [tests](../tests/README.md) · [profiles](../profiles) · [MCP](MCP_SERVER.md) |
