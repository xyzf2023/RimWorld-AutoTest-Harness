# Semantic Runtime API（M2.5-D1）

> 本文为 1.6 阶段形成的协议/能力基线，1.7 现行运行时、命名管道与实文件快照请以 [docs/NATIVE_RUNTIME.md](../NATIVE_RUNTIME.md) 和 [README.md](../../README.md) 为准。旧阶段的 PASS / NOT RUN、版本、工具数量与源码结论仅适用于原记录；不得据此推导当前版本验收状态。
>
> 1.7 的正式控制链为 Controller → 原生 RuntimeAgent → 当前用户本地命名管道 → Harness Mod 主线程；已替代 Direct GABP / RimBridgeServer 生产入口。下文保留的旧端口、companion、部署和执行命令仅供历史复核。

## 1. 目的与架构边界

Semantic Runtime API 是 Harness.Controller 内部的稳定语义层，把底层运行时工具封装成少量、面向测试意图的高层动作。它供 Codex / CI / 本地脚本 /
未来 orchestrator 调用，不改变既有 `status / tools / call / pause / step / ...`
命令。

```text
外部 orchestration
        ↓
Harness.Controller（Semantic services）
        ↓
AgentClient（IGameRuntime 实现）
        ↓ 当前用户本地命名管道
Harness 原生 RuntimeAgent
        ↓
RimWorld
```

1.7 的 Harness.Core 同时提供 Case Runtime 和原生 RuntimeAgent；Controller 调用经令牌与进程身份核验的本地命名管道。下文 M2.5-D 的映射表和 Runtime evidence 保留历史含义。

## 2. 与 raw RimBridge tools 的区别

Semantic API 不是工具别名，而是完成：

- 参数收敛（例如 `action.move` 只接受 `pawnId/targetX/targetZ`）；
- 结果规范化（例如 Harness 自己的 `PawnSnapshot`）；
- 前置条件检查（游戏就绪、Pawn 存在、目标可走、已征召等）；
- 必要的多步组合（select → draft → right-click → wait → verify）；
- 后置状态验证（draft 前后、T0/T1、到达目标格）；
- 语义错误分类（`PawnNotFound`、`SemanticTimeout` 等）。

`call / tools` 保留为 debug / exploration escape hatch；生产 Harness 自动化
优先使用 semantic API。

## 3. CLI 形式

```powershell
controller --run-dir <dir> game-ensure-ready
controller --run-dir <dir> game-pause [--paused true|false]
controller --run-dir <dir> game-step --ticks N
controller --run-dir <dir> pawn-find [--pawn-id ID | --name NAME]
controller --run-dir <dir> pawn-snapshot --pawn-id ID
controller --run-dir <dir> action-draft --pawn-id ID [--drafted true|false]
controller --run-dir <dir> action-move --pawn-id ID --target-x X --target-z Z [--move-timeout-seconds 30]
controller --run-dir <dir> evidence-logs [--limit N] [--operation-id ID] [--severity LEVEL]
controller --run-dir <dir> evidence-operations [--limit N] [--operation-id ID]
```

## 4. 九个 API

### game.ensure_ready（Lifecycle）

幂等语义：先读 `get_bridge_status` + `get_game_info`；如果已经
`playable=true / programState=Playing / mapCount>0` 直接返回
`alreadyReady=true`；否则只在非 Playing 状态下调用
`start_debug_game_ready` 并再次验证（避免“已在游戏中再调用该工具导致入口态
超时”的已知问题）。

### game.pause（Lifecycle / direct runtime control）

调用 `pause_game` 并确认返回的 `paused` 与请求一致，否则
`SemanticVerificationFailed`。

### game.step（Lifecycle，自验证）

确保暂停 → 记录 T0 → `step_game_ticks(n)` → 读取 T1 →
断言 `T1 - T0 == n`（且 `advancedTicks == n` 若存在）。不满足即
`SemanticVerificationFailed`。`--ticks` 允许 1～10000。

### pawn.find（Observation）

- `--pawn-id`：优先，走 `get_map_target_info`；
- `--name`：精确匹配 `name` 或 `fullName`，多个匹配返回 `AmbiguousPawn`；
- 无 selector：仅当当前地图殖民者数量为 1 时返回，否则
  `PawnSelectorRequired` / `PawnNotFound`。

### pawn.snapshot（Observation）

按稳定 `pawnId` 查询，不依赖当前是否 selected。找不到返回 `PawnNotFound`；
如果 RimBridge 仍能解析已死亡 Pawn，则返回 `dead=true` 快照。

### action.draft（Player-like: partial —— 直接 gameplay command）

读取 before → 若已处于目标状态则幂等成功 → 否则 `set_draft` →
读取 after → 断言 `after.drafted == requested`。

### action.move（Player-like: yes —— live 右键 ordered job）

内部流程：snapshot before → 检查 Pawn 可移动 → 校验目标格
（`get_cell_info.walkable`，且不能等于当前格）→ `select_pawn` →
必要时 `action.draft(true)` → 记录 ticks → `open_context_menu`
（真实 live right-click at cell）→ 记录 operationId / 初始 job →
如原本暂停则临时取消暂停 → 轮询 snapshot 直到到达目标格 / Pawn
dead/downed / wall-clock 超时 → 恢复原暂停状态。到达后返回
`start/target/end/operationId/jobDef/elapsedGameTicks/reached/verified`。
超时返回 `SemanticTimeout`，并带 `lastObservedPosition / lastObservedJob /
operationId`。

### evidence.logs（Evidence）

拉取 `list_logs` 后本地规范化并可选按 `operationId` / `severity` 过滤；
输出 `timestampUtc / level / message / operationId / source / sequence`。

### evidence.operations（Evidence）

拉取 `list_operations` 后规范化并可选按 `operationId` 精确过滤；
输出 `operationId / capabilityId / success / status / startedAtUtc /
completedAtUtc / durationMs`。

## 5. PawnSnapshot

```json
{
  "pawnId": "Thing_Human385",
  "name": "Giggles",
  "fullName": "Gil 'Giggles' Durnin",
  "kindDef": "Colonist",
  "faction": "New Arrivals",
  "factionDef": "PlayerColony",
  "factionIsPlayer": true,
  "mapId": "Map_0",
  "mapIndex": 0,
  "position": { "x": 120, "z": 120 },
  "drafted": false,
  "dead": false,
  "downed": false,
  "spawned": true,
  "job": "GotoWander",
  "mentalState": null,
  "humanlike": true,
  "animal": false,
  "mechanoid": false,
  "insect": false
}
```

字段只来自 RimBridge 2.1.0 真实可返回内容；不存在即 `null`，不猜测。

## 6. Semantic error model

语义错误（应用层）：

| errorKind | 含义 |
| --- | --- |
| `GameNotReady` | 游戏未达到可操作地图状态 |
| `PawnNotFound` | 指定 Pawn 不存在/不可解析 |
| `AmbiguousPawn` | 名称匹配到多个 Pawn |
| `PawnSelectorRequired` | 多殖民者但未提供 selector |
| `InvalidTarget` | 目标格非法/不可走/与当前位置相同 |
| `ActionRejected` | Pawn 已死/倒地，或移动中变得不可操作 |
| `SemanticTimeout` | 移动未在超时内到达 |
| `SemanticVerificationFailed` | 工具成功但后置状态验证失败 |

底层错误（通信/协议层）继续保留：`BridgeDisconnected`、
`BridgeRequestTimeout`、`ToolCallFailed`、`CapabilityMissing` 等。
语义命令失败退出码为 2；语义错误输出带 `errorKind` 与可选 `details`。

## 7. 底层映射

| Semantic API | RimBridge tools |
| --- | --- |
| `game.ensure_ready` | `get_bridge_status`、`get_game_info`、`start_debug_game_ready` |
| `game.pause` | `pause_game` |
| `game.step` | `pause_game`、`get_game_info`、`step_game_ticks` |
| `pawn.find` | `list_colonists`、`get_map_target_info` |
| `pawn.snapshot` | `get_map_target_info` |
| `action.draft` | `get_map_target_info`、`set_draft` |
| `action.move` | `get_map_target_info`、`get_cell_info`、`select_pawn`、`set_draft`、`open_context_menu`、`get_game_info`、`get_bridge_status`、`pause_game` |
| `evidence.logs` | `list_logs` |
| `evidence.operations` | `list_operations` |

## 8. Player-like 标注

- `action.move` = **Player-like**：走 live right-click 输入路径，生成 ordered
  `Goto` Job（TryTakeOrderedJob → Queueing job → StartJob）。
- `action.draft` = Player-like（partial）：调用真实 gameplay command，但不经过
  鼠标输入。
- `game.*` = Lifecycle / direct runtime control。
- `pawn.*` / `evidence.*` = Observation / Evidence。

## 9. D1 Runtime evidence

真实 RimWorld Runtime（`rimbridge-harness`，RimBridgeServer 2.1.0 standalone，
无 GABS/MCP），run：`runs/20260810-200753-6ac807`，
证据文件 `SemanticScenario.json`：

- `game.ensure_ready`：`alreadyReady=true`，`ticksGame=91`
- `pawn.find`：`Thing_Human385` / `Giggles`
- `pawn.snapshot` before：`(120,120)`，job `GotoWander`
- `action.draft(true)`：`beforeDrafted=false → afterDrafted=true`，`verified=true`
- `action.move`：target `(127,125)`，end `(127,125)`，`jobDef=Goto`，
  `operationId=op_5de42d9ae32f46fca94bc18973772cb3`，`elapsedGameTicks=150`
- `pawn.snapshot` after：同 `pawnId`，position `(127,125)`
- `evidence.operations`：move operation 匹配 count=1
- `evidence.logs`：count=16，Goto×5、TryTakeOrderedJob×1、StartJob×4
- `action.draft(false)`：`afterDrafted=false`，`verified=true`
- 清理：无 RimWorld / Controller / GABS 残留；结构化产物 token leakage=0

## 10. Local tests

- `tests/semantic-smoke.ps1`：假 GABP server + 真实 Controller CLI，
  34/34 PASS（D1 19 项 + D2 15 项）。
- `tests/semantic-runtime-smoke.ps1`：真实 Runtime 场景脚本（launcher →
  semantic 全流程 → SemanticScenario.json → 关闭）。

## 11. M2.5-D2：场景构造 Semantic API

新增 6 个高层能力（分类标注）：

```text
thing.spawn              = Mutation / Test setup（Player-like = no）
scene.designate          = Player-like / semantic gameplay setup
mod.settings.get         = Configuration mutation（读取）
mod.settings.set         = Configuration mutation（写入 + 恢复由调用方负责）
scenario.save            = Test environment lifecycle（checkpoint）
scenario.load            = Test environment lifecycle（restore）
```

### thing.spawn

```powershell
controller --run-dir <dir> thing-spawn --def-name ComponentIndustrial --target-x X --target-z Z [--stack-count N]
```

- 前置：game ready + map；目标格 `get_cell_info` 必须 walkable 且为空
  （v1 依赖“空格”保证后置验证可区分新对象）。
- 执行：`spawn_thing`；返回 `success=false`（例如未知 Def 导致的
  RimBridge NRE）映射为 `DefNotFound`。
- 后置：重新 `get_cell_info`，要求 `thingCount=1` 且格内含指定 defName；
  否则 `SpawnVerificationFailed`。
- 返回：`defName / target / stackCount / spawned / verified / thingId /
  verificationBasis`（thingId 仅当真实返回时输出）。

### scene.designate

```powershell
controller --run-dir <dir> scene-designate --designator <stable-id> --target-x X --target-z Z [--width 1] [--height 1] [--dry-run true|false]
```

- 走 RimWorld 正常 Architect / Designator 路径（`apply_architect_designator`），
  不直接生成 Blueprint / 不直接改 DesignationManager。
- `--dry-run true`：返回 `accepted / rejected / reasons / mutated=false`；
  全部被拒 → `DesignationRejected`，且不产生地图修改。
- 正式执行后：对目标矩形逐格 `get_cell_info`，要求
  `designationCount>0` 或 `blueprintBuildDefs` 非空；否则
  `DesignationVerificationFailed`。
- 第一版只要求 designation/blueprint 已创建，不等待殖民者建造完成。

### mod.settings.get / set

```powershell
controller --run-dir <dir> mod-settings-get --mod <modId> [--setting <path>]
controller --run-dir <dir> mod-settings-set --mod <modId> --setting <path> --value <json>
```

- `get`：包装 `get_mod_settings`，`--setting` 为点分路径（如
  `SomeSetting`、`Nested.Field`）；缺失 → `SettingNotFound`。
- `set`：读取 before → `update_mod_settings`（values 为
  `{ "<path>": <value> }`）→ 重新读取 → 验证 after == requested；
  不满足 → `SettingVerificationFailed`。返回
  `before / requested / after / changed / verified`。
- 恢复策略：Semantic API 不隐式恢复；调用方（测试脚本）负责
  “读原值 → 改 → 验证 → 恢复 → 再验证”。
- D2 Runtime：`rimbridge-harness` 没有选择安全无风险设置目标，
  **mod.settings.set 真实 Runtime 标记为 deferred**（API 已通过本地 smoke）。

### scenario.save / load

```powershell
controller --run-dir <dir> scenario-save --save-name HarnessAutoTest_M25D2_XXX
controller --run-dir <dir> scenario-load --save-name HarnessAutoTest_M25D2_XXX
```

- save 名称仅允许 `[A-Za-z0-9_-]+`（禁止路径/分隔符）。
- `save`：`save_game` → `list_saves` 确认存在；否则
  `SaveVerificationFailed`。
- `load`：`list_saves` 确认存在（否则 `SaveNotFound`）→
  `load_game_ready(readiness=playable)` → `game.ensure_ready` 复验
  playable + map；否则 `LoadVerificationFailed`。
- 恢复验证由调用方按 cell 状态/Def 存在性完成；不要求 runtime ID 恒定
  （本轮实测 Pawn ID 在 save/load 后保持，但这是观察，不是保证）。

## 12. M2.5-D2 底层映射

| Semantic API | RimBridge tools |
| --- | --- |
| `thing.spawn` | `get_bridge_status`、`get_cell_info`、`spawn_thing` |
| `scene.designate` | `get_bridge_status`、`apply_architect_designator`、`get_cell_info` |
| `mod.settings.get` | `get_mod_settings` |
| `mod.settings.set` | `get_mod_settings`、`update_mod_settings` |
| `scenario.save` | `save_game`、`list_saves` |
| `scenario.load` | `list_saves`、`load_game_ready`、`get_bridge_status`、`get_game_info` |

## 13. M2.5-D2 Runtime evidence

正向（`runs/20260810-202251-a6a1ca`，`SceneScenario.json`）：

```text
game.ensure_ready              PASS（alreadyReady=true）
thing.spawn                    PASS（ComponentIndustrial @ (116,124)，id=Thing_ComponentIndustrial17110）
scene.designate dryRun         PASS（build-door @ (119,120)，accepted=1，mutated=false）
dryRun no mutation             PASS
scene.designate execute        PASS + verified（blueprint/designation 创建）
mod.settings                   deferred（无安全测试目标；API 本地 smoke 覆盖）
scenario.save                  PASS（HarnessAutoTest_M25D2_11a54f9d，op=op_a84919e0...）
post-save mutation             PASS（Steel @ (115,125)，id=Thing_Steel17112）
scenario.load                  PASS（playable=true, Map_0）
checkpoint restored            PASS（mutation 格恢复 0，spawn 格仍为 ComponentIndustrial）
Pawn ID 观察                   Thing_Human165 save 前后保持（observed stable）
cleanup / token                PASS / 0
```

负向（`runs/20260810-202644-fdc746`，`SceneNegativeSmoke.json`）：

```text
invalid Def       → DefNotFound
invalid cell      → InvalidCell
designation 拒绝   → DesignationRejected（且地图无修改）
nonexistent save  → SaveNotFound
```

## 14. D2 已扩展 Semantic error kinds

新增：`DefNotFound`、`InvalidCell`、`SpawnVerificationFailed`、
`DesignationRejected`、`DesignationVerificationFailed`、
`SettingNotFound`、`SettingVerificationFailed`、`SaveNotFound`、
`SaveVerificationFailed`、`LoadVerificationFailed`。语义错误仍与
Bridge/GABP 错误分层。
