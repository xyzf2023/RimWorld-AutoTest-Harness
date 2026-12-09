# RimWorld 1.7 原生运行时与监听器

Harness 由游戏内 MOD（`Harness.Core`）和外部控制器（`Harness.Controller`）组成：普通 C# 用例在游戏内直接运行，XML 测试计划由外部 Controller 通过当前用户的本地命名管道驱动。

## 会话和指令

- `-NoAutoExit` 启动时会生成一次性会话令牌，Controller 通过运行目录的 `ProcessOwnership.json` 与 `RuntimeAgentToken.txt` 核验 PID、启动时间和会话身份。
- 同一 `AgentClient` 会话复用一条本地命名管道（服务端最多 8 条连接，每条请求 120 秒超时，传输失败不自动重放）。
- 未附加采帧窗口的同步只读请求可在单帧内连续排空（每帧最多 16 条或 4 ms 预算），写操作与跨帧操作保持帧边界。

```powershell
$ctl = '.\bin\controller\RimWorldAutoTestHarness.Controller.exe'
$run = 'C:\RimWorld-AutoTest-Data\runs\<runId>'
& $ctl --run-dir $run tools
& $ctl --run-dir $run test-plan --file '.\examples\testplans\queued-incidents.xml'
```

### 原生只读工具与批量读取

- 65 个原生工具中，有 26 个显式标注 `NativeToolAttribute.ReadOnly` 的同步只读工具允许通过 `tools.batch_read` 批量执行（每批 1–64 条，120 秒总期限，响应上限 16 MiB）；所有写操作、UI/输入、订阅游标类工具默认拒绝。
- **XML 自动合并**：当 XML 显式设置 `observeFramePerformance="false"` 时，同一阶段内连续且无跨步变量依赖的 `ReadProbe` 会自动合并为一次管道往返；开启采帧时保持逐步骤执行。

| 分类 | 获准批量只读的 `rimautotest/` 工具 |
| --- | --- |
| 探针与场景 | `read_probe`、`find_map_pawns`、`snapshot_scene`、`read_held_things`、`get_debug_state`、`discover_state_surface`、`snapshot_state_surface` |
| 角色状态 | `snapshot_pawn_abilities`、`snapshot_pawn_health`、`read_hediff_instances`、`diff_pawn_health`、`check_pawn_health`、`count_lord_health` |
| 地图、任务与 Def | `read_designations`、`snapshot_quests`、`read_loaded_def`、`read_reservations`、`read_power_network`、`read_game_conditions`、`read_world_pawn_membership`、`read_research`、`read_bills`、`read_counted_resource`、`read_corpses` |
| 社交与外交 | `read_direct_pawn_relations`、`read_faction_relation` |

## 原生后台运行

| 模式 | 特点 | 适用场景 |
| --- | --- | --- |
| `Headless` | 无渲染、零 GPU 占用 | 纯逻辑模拟、推 Tick、写档读档、状态断言 |
| `NoWindow` | 隐藏窗口、保留渲染与布局 | UI 点击、截图（1280×720）、帧性能与存档性能采样 |
| `Foreground` | 正常弹出游戏窗口 | 需要人工肉眼观察画面或排查弹窗 |

- 启动器每次在绑定数据目录中生成独立的 MOD、配置与工具实文件快照，不改动 Steam 原目录与玩家存档。
- 后台模式默认将测试副本的总音量设为 0。

### 后台离线启动

Steam 客户端在线时，加 `-Offline` 可让后台测试跳过 Steam 初始化（冷启动与常驻会话均支持）：

```powershell
$gameRoot = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
.\launcher\run-tests.ps1 -RimWorldPath $gameRoot -LaunchMode NoWindow -Offline -Profile default
```

- 启动器优先从本地 `Mods/`、其次从工坊缓存（可用 `-WorkshopPath` 指定）复制启用 MOD 到本轮 `OfflineMods/` 并做 SHA-256 校验，结果写入 `PoolMods.json` 与 `OfflineStartup.json`。
- 依赖 Steam 接口或工坊剧本的功能需关闭 `-Offline` 在线测试。

## 1.7.5014 响应耗时

- 开启逐步骤帧采集（`observeFramePerformance` 默认开启）会在步骤边界产生少量采样开销；纯逻辑回归若不需要帧耗时数据，设为 `false` 可显著减少短计划开销并启用只读批量合并。

## 进程外监听

当需要在一个终端保持会话监听、在另一个终端随时查询状态或转发命令时使用：

```powershell
& $ctl --run-dir $run listen
& $ctl --run-dir $run listener-status
& $ctl --run-dir $run --via-listener tools
```

- `listener-status` 使用独立探测通道，即使游戏主线程忙碌也能返回监听器状态（`Responsive` / `AwaitingGameResponse` / `NoResponse`）。
- 监听器每次仅转发一条命令，争用超过 3 秒返回 `ListenerBusy`，不自动重放写操作。

## 当前开发状态

| 能力 | 状态与说明 |
| --- | --- |
| 后台运行与 UI | `Headless`、`NoWindow` 与 `HiddenUI` 隔离桌面模式均已在 RimWorld 1.7（含 1.7.5028 rev893）实测通过 |
| 常驻会话与开局预设 | 支持进程复用、基线强复位与 JSON 开局预设（[常驻会话](WARM_RUNTIME_SESSION.md) · [开局预设](START_PRESETS.md)） |
| XML 计划与帧性能 | 支持离线查步骤、静态校验、`<Matrix>` 矩阵展开、步骤采帧、基线回归对比与进程外监听（[XML 语法](TEST_PLAN_XML_V1.md)） |
| 存档性能检测 | 已在 1.7.5028 rev893 实测通过暂停 / 1x / 3x 三档采样与 `-Deep` 方法/MOD 归属定位 |
| 控制面板与 MCP | 本机回环 Web 控制面板与 16 工具 MCP Server 共用同一自动化层，已完成实机接口与 stdio 验证（[面板](CONTROL_PANEL.md) · [MCP](MCP_SERVER.md)） |

## 历史验收

在 `NoWindow` 渲染会话中，开启采帧对长周期推进（如 1,200 tick）的耗时影响小于 1%，仅在密集短探针计划上比例较明显，可按需通过 `observeFramePerformance` 开关控制。
