# RimBridgeServer 2.1.0 能力矩阵（M2.5-D）

> 本文为 1.6 阶段形成的协议/能力基线，1.7 现行运行时、命名管道与实文件快照请以 [docs/NATIVE_RUNTIME.md](../NATIVE_RUNTIME.md) 和 [README.md](../../README.md) 为准。旧阶段的 PASS / NOT RUN、版本、工具数量与源码结论仅适用于原记录；不得据此推导当前版本验收状态。
>
> 1.7 的正式控制链为 Controller → 原生 RuntimeAgent → 当前用户本地命名管道 → Harness Mod 主线程；已替代 Direct GABP / RimBridgeServer 生产入口。下文保留的旧端口、companion、部署和执行命令仅供历史复核。

## 0. 调查范围与证据来源

- 环境：`rimbridge-harness` 隔离 profile；真实 RimWorld 1.6.4871；
  RimBridgeServer 2.1.0.0（Lib.GAB / Gabp.Runtime）；Harness.Controller
  Direct GABP；无 GABS、无 MCP。
- 方法：通过 `tools/list --detail --full` 获取全部 125 个工具 schema
  并在本地逐项阅读；对代表性工具做真实 Runtime smoke；用
  `list_logs` / `list_operations` 验证执行与日志关联；截图产物落盘。
- 本轮调查 run：`runs/20260810-191146-af85d2`；前序 Direct 验收证据见
  `runs/20260810-185022-5f13b5`、`runs/20260810-185128-8576cc`、
  `runs/active2-20260810-185529-549e0c`。

## 1. 工具总体结构（125 = 107 `rimworld/*` + 18 `rimbridge/*`）

`rimbridge/list_capabilities` 返回 `totalCount=125, returnedCount=125`，
即工具面与 capability 面一致，没有隐藏的额外能力。

| 类别 | 代表工具 | 说明 |
| --- | --- | --- |
| A. Runtime / Lifecycle | `get_bridge_status`、`get_game_info`、`pause_game`、`play_for`、`play_until_letter`、`step_game_ticks`、`start_debug_game(_ready)`、`wait_for_game_loaded`、`wait_for_long_event_idle`、`go_to_main_menu`、`set_time_speed` | 可控制游戏生命周期：暂停/恢复、精确 tick、限时播放、启动调试殖民地、等待加载/长事件空闲 |
| B. Observation / Query | `list_colonists`、`get_map_target_info`、`get_cell_info(s)`、`get_selection_semantics`、`get_selected_pawn_inventory_state`、`list_alerts/letters/messages`、`list_mods`、`get_mod_settings`、`list_areas/zones`、`get_camera_state`、`list_inspect_tabs/main_tabs` | 能读取 Pawn 摘要（位置/job/faction/drafted/downed/dead/mentalState）、地图格、选择语义、通知、MOD 配置、相机等；**没有通用深层次 Pawn 健康/Hediff/Needs/Stats 查询工具** |
| C. Mutation / Debug | `spawn_thing`、`execute_debug_action`、`set_debug_setting`、`set_god_mode`、`update_mod_settings`、`reload/reorder/set_mod_enabled`、`create/delete/clear_area`、`delete_zone`、`save_game/load_game` | 能直接改内部状态、生成 Thing、执行 debug action、改 MOD 设置；Pawn 生成未发现专用工具（可能要走 debug action，未实测） |
| D. Player-like orders | `select_pawn`、`set_draft`、`click_cell`、`right_click_cell`、`drag_cell`、`open_context_menu`、`execute_context_menu_option`、`list_selected_gizmos`、`execute_gizmo`、`apply_architect_designator`、`open_main_tab`、`click_ui_target` | 有真实输入路径（live map click/右键）和语义命令路径（gizmo/designator/context menu），**不等于像素级鼠标模拟** |
| E. UI | `get_ui_layout`、`get_ui_state`、`get_screen_targets`、`click_ui_target`、`scroll_ui_target`、`press_accept/cancel`、`open/close_window`、`open/close_main_tab`、`set_hover_target` | 结构化 UI introspection + 控件 ID 操作；无原始屏幕坐标点击、无键盘文本输入 |
| F. Screenshot / Visual | `take_screenshot`、`screenshot_cell_rect`、`get_camera_state`、`set_camera_zoom`、`zoom/move/jump_camera`、`frame_pawns`、`frame_cell_rect` | 可全屏/区域截图（PNG 文件 + 路径 + 元数据），可控制相机、可 hover 后截图 |
| G. Logs / Operations / Diagnostics | `list_logs`、`list_operations`、`list_operation_events`、`get_operation`、`wait_for_operation`、`set_colonist_job_logging`、`dpa_*` | 对 MOD QA 价值高：日志与操作可关联，Job 生命周期可追踪，DPA 可做性能分析 |
| H. Save / Load / State reset | `list_saves`、`save_game`、`load_game(_ready)`、`start_debug_game(_ready)`、`go_to_main_menu`、`reorder_mod`、`set_mod_enabled` | 可构造/恢复测试起点；未在本轮实测存档往返 |
| I. Scripting（附加） | `run_script`、`run_lua`、`run_lua_file`、`compile_lua`、`get_script_reference` | 小规模脚本编排（受限 Lua / JSON script），可串联 capability 调用 |

## 2. 详细工具评估表（代表性工具，10 列）

Player-like 定义：yes = 接近玩家正常操作路径；partial = 调用游戏内部
gameplay command / job / gizmo，但不经过真实鼠标输入；no = 直接修改内部状态
或 debug API。

| Tool Name | Category | What it actually does | Required game state | Input complexity | Output type | Mutates game? | Player-like? | Useful for AutoTest? | Needs Runtime verification? |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `rimbridge/get_bridge_status` | A | bridge/RimWorld 状态快照 | 任意 | 低 | JSON | 否 | no | high | 已验证 |
| `rimworld/get_game_info` | A | 游戏 tick/地图/状态 | Playing | 低 | JSON | 否 | no | high | 已验证 |
| `rimworld/pause_game` | A | 暂停/恢复 | Playing | 低 | JSON | 是（状态） | partial | high | 已验证 |
| `rimworld/play_for` | A | 限时运行后自动暂停 | Playing | 低 | JSON（ticks 数） | 是 | partial | high | 已验证 |
| `rimworld/step_game_ticks` | A | 暂停下精确推进 N tick | Playing + paused | 低 | JSON（advancedTicks） | 是 | partial | high | 已验证（exact +3） |
| `rimworld/start_debug_game_ready` | A | 从主菜单启动调试殖民地并等待 | Entry 场景 | 低 | JSON（playable/state） | 是 | partial | high | 已验证 |
| `rimworld/list_colonists` | B | 列出当前地图殖民者摘要 | Playing + map | 低 | JSON（稳定 pawnId、job、faction、位置、flags） | 否 | no | high | 已验证 |
| `rimworld/get_map_target_info` | B | 按 pawnId/thingId 解析目标位置/矩形 | Playing + map | 低 | JSON | 否 | no | high | 已验证 |
| `rimworld/get_selection_semantics` | B | 选择对象语义/Inspect 文本/Tab 类型 | 任意 | 低 | JSON | 否 | no | high | 已验证 |
| `rimworld/get_selected_pawn_inventory_state` | B | 选中 Pawn 的 job/携带物/库存 | 选中 Pawn | 低 | JSON | 否 | no | medium | 已验证 |
| `rimworld/get_cell_info` | B | 单格 terrain/things/designations | Playing + map | 低 | JSON | 否 | no | high | 已验证 |
| `rimworld/spawn_thing` | C | 按 defName/cell 生成 Thing | Playing + map | 低 | JSON（thingId） | 是 | no | high | 已验证 |
| `rimworld/apply_architect_designator` | C/D | 应用 Architect designator（支持 dryRun） | Playing + map | 中 | JSON（accepted/rejected cells） | 是（dryRun 否） | partial | high | 已验证（dryRun） |
| `rimworld/set_draft` | D | 直接对 Pawn 下 draft/undraft 命令 | Playing + map + Pawn | 低 | JSON（job 变化） | 是 | partial | high | 已验证 |
| `rimworld/list_selected_gizmos` | D | 列出当前选择的 gizmo（含稳定 id） | 有选择 | 低 | JSON | 否 | no | high | 已验证 |
| `rimworld/execute_gizmo` | D | 按 gizmo id 执行（如 Undraft） | 有选择 + gizmo | 低 | JSON（前后选择/UI 状态） | 是 | partial | high | 已验证 |
| `rimworld/open_context_menu` | D | 真实右键注入并保留菜单 | Playing + map | 中 | JSON（optionCount/options） | 否 | yes（输入路径） | high | 已验证 |
| `rimworld/get_context_menu_options` | D | 读取当前 float menu 选项 | 菜单打开 | 低 | JSON | 否 | no | high | 已验证 |
| `rimworld/execute_context_menu_option` | D | 按 index/label 执行菜单项 | 菜单打开 | 低 | JSON | 是 | yes（输入路径） | high | 未实测到可执行项 |
| `rimworld/list_main_tabs` | E | 列出主标签页（含 targetId） | Playing | 低 | JSON | 否 | no | medium | 已验证 |
| `rimworld/open_main_tab` / `close_main_tab` | E | 打开/关闭主标签页 | Playing | 低 | JSON（前后 UI 状态） | 是（UI） | partial | medium | 已验证 |
| `rimworld/get_ui_layout` | E | 结构化 UI 快照（元素/可操作 target） | Playing | 低 | JSON（surface/elements） | 否 | no | high | 已验证（Work tab：165 元素 / 80 actionable） |
| `rimworld/take_screenshot` | F | 全屏截图 + 目标元数据 | Playing | 低 | PNG 路径 + 元数据 | 否 | no | high | 已验证（2560x1440 PNG） |
| `rimworld/screenshot_cell_rect` | F | 区域截图（相机自动取景/恢复） | Playing + map | 中 | PNG 路径 + clipRect | 否 | no | high | 已验证（601x601 crop） |
| `rimbridge/list_logs` | G | 日志 journal（含 operation 关联） | 任意 | 低 | JSON | 否 | no | high | 已验证 |
| `rimbridge/list_operations` | G | 操作 journal（capability/时间/结果） | 任意 | 低 | JSON | 否 | no | high | 已验证 |
| `rimworld/set_colonist_job_logging` | G | 开启单 Pawn Job 生命周期日志 | Playing + map | 低 | JSON（logCursor） | 是（日志） | no | high | 已验证 |

## 3. Runtime capability 实测结果

### A. 对象发现与追踪 —— PASS

- `list_colonists` 返回 3 名殖民者，稳定 `pawnId`（如 `Thing_Human1079`）、
  位置、job、faction、drafted/downed/dead、mentalState。
- `get_map_target_info` 按 pawnId 返回位置与 cellRect；多次操作后同一 ID
  仍可追踪（Chairman 从 (141,152) 移动到 (149,151)，ID 不变）。
- 结论：**可通过稳定 ID 持续跟踪同一对象**，适合写 Assert。

### B. Spawn —— PASS（Thing 级）

- `spawn_thing {"defName":"ComponentIndustrial","x":145,"z":155}` →
  `thingId=Thing_ComponentIndustrial23890`。
- `get_cell_info` 复核：`thingCount=1`、`solidThingDefs=[ComponentIndustrial]`、
  `hitPoints=70`。
- 限制：未发现专用 Pawn spawn 工具；`spawn_thing` 明确是 Thing 生成。

### C. Gameplay action —— PASS（真实 Job 生成）

- `set_draft true`：Chairman job `Wait_Wander → Wait_Combat`，`drafted=true`。
- 真实右键移动：draft 状态下对地图格注入 live right-click，未保留 float
  menu，但立即生成 `Goto` 命令；`play_for` 2.5s 后 Pawn 从 (141,152) 移动到
  (149,151)。
- `list_logs` 显示完整 Job 链：`TryTakeOrderedJob Goto →
  Queueing job → ClearQueuedJobs → EndCurrentJob Wait_Combat →
  StartJob [Goto]`，且 gizmo/set-draft 产生的 Job 变化带 OperationId 关联。
- 结论：**不是瞬移/改字段，走的是正常 gameplay job 逻辑**。

### D. Gizmo / Command —— PASS（部分）

- `list_selected_gizmos`：draft 状态下返回 `Undraft` 与 `Melee attack`，
  每个 gizmo 有稳定 `id`（字段名是 `id` 而非 `gizmoId`）。
- `execute_gizmo` 执行 Undraft 成功：`drafted=false`、job 回到
  `GotoWander`。
- 限制：gizmo 依赖“先选择对象”，是语义命令路径而非鼠标点击。

### E. UI —— PASS（结构化层）

- `list_main_tabs`：12 个主标签页，带 `targetId`。
- `open_main_tab main-tab:Work` → `get_ui_layout`：Work 表面
  165 个元素、80 个 actionable target（带 targetId/rect/kind）。
- `close_main_tab` 正常关闭。
- 限制：没有原始像素点击；文本输入工具未发现（仅有语义
  `press_accept` / `press_cancel`）。

### F. Screenshot —— PASS

- `take_screenshot`：2560x1440 PNG（5,219,501 字节），保存到隔离 profile 的
  `Screenshots\m25d-evidence.png`，返回路径 + 相机/选择/窗口元数据，含 UI。
- `screenshot_cell_rect`：601x601 crop PNG（748,371 字节），相机自动取景并
  在拍摄后恢复。
- 结论：可做证据截图；本轮未做 AI 图像理解集成。

### G. 日志关联 —— PASS

- `set_colonist_job_logging` 返回 logCursor；随后 `play_for` 产生
  `StartJob/EndCurrentJob/CleanupCurrentJob/TryFindAndStartJob` 等日志，
  tick 与操作时间可对应。
- `list_operations` 返回本次全部操作（spawn/gizmo/context menu/UI/
  screenshot/designator 等），带 capability id 与时间戳。
- 结论：能把“执行了什么”和“游戏产生了什么日志”对应起来。

## 4. 核心结论：RimBridge 2.1.0 更接近类型 C

> **介于 A 与 B 之间，主体是“游戏内部调试/查询/控制 API”，但带有一层
> 较强的语义玩家操作能力（live 右键、gizmo、Architect、结构化 UI target）。**

依据：

- 观察/断言：`list_colonists`、`get_map_target_info`、`get_cell_info`、
  `get_ui_layout` 等是内部状态查询，不是玩家视角。
- 修改：`spawn_thing`、`execute_debug_action`、`update_mod_settings` 是
  直接改内部状态/debug API（Player-like = no）。
- 操作：`set_draft`、`execute_gizmo` 调用真实 gameplay command/job
  （Player-like = partial）。
- 输入：`click_cell`、`right_click_cell`、`open_context_menu` 走真实
  play-UI 输入路径（Player-like = yes/partial），右键移动确实生成并执行
  了 Goto Job。
- 它**不是**类型 A：没有原始像素级鼠标、没有键盘文本输入、不能保证任意
  复杂 UI 流程可复现。

## 5. 只靠 RimBridge 能可靠自动测试什么

- MOD 加载是否报错（`list_logs` / `get_mod_configuration_status` /
  `list_mods`）。
- 地图是否正常生成、Thing/Pawn 是否存在（`get_cell_info` /
  `list_colonists` / `get_map_target_info`）。
- 稳定 ID 对象的状态摘要（位置/job/faction/drafted/downed/dead）。
- 某操作是否留下错误/Job 日志（`list_logs` + `list_operations`）。
- 暂停/恢复、精确 tick stepping、限时播放后的状态（`pause` / `step` /
  `play_for`）。
- Thing 级场景构造（`spawn_thing`）与 Architect 设计图（含 dryRun）。
- 简单玩家式命令（draft、移动、gizmo 执行）及 job 结果验证。
- 截图证据（全屏/区域）与结构化 UI 快照。

## 6. 只靠 RimBridge 不够的部分

| 场景 | 现状 | 需要 Harness 补什么 |
| --- | --- | --- |
| 复杂 UI / 窗口配置 / 拖拽 / 多级菜单 | 只有结构化 target + 语义点击；无文本输入、无像素级拖拽 | Harness 语义 UI 抽象 + 明确“不支持”清单 |
| 深层次 Pawn 状态（Hediff/Needs/Stats/具体数值） | 未发现通用查询工具；仅 Inspect 字符串/摘要 | Harness 侧稳定查询抽象或验证 debug action 路径 |
| Pawn 生成 / 大规模场景构造 | 无专用 spawn pawn 工具 | 基于 `execute_debug_action` 或 Harness 自有 fixture |
| 世界地图 / Caravan / Quest 全流程 | 只有 letters/messages/tabs 等间接观察 | Harness 场景封装 + 事件断言 |
| 低概率 Mod 冲突复现 | 需要状态快照 + 大量重复 | Harness 的 save/load 场景与 repeat/fuzz runner |
| Float menu 稳定执行 | 实测中 map 右键直接生效但菜单未保留；pawn 菜单只有 disabled 项 | Harness 侧重试/语义选择封装 |

## 7. Harness 应该补的能力（按优先级）

### P0 —— AutoTest 基础必须

- `game.ensure_ready / pause / step / play_until_letter`
  （包装 lifecycle 工具，统一等待与超时）。
- `pawn.find_by_id / pawn.snapshot`
  （包装 `list_colonists` + `get_map_target_info` + 选择语义，稳定 ID 追踪）。
- `thing.spawn`（包装 `spawn_thing` + `get_cell_info` 复核）。
- `action.draft / action.move_pawn`
  （包装 `set_draft` / 右键路径，并以 job/位置变化断言）。
- `evidence.logs / evidence.operations`
  （包装日志/操作 journal 与 OperationId 关联）。

### P1 —— 高价值

- `action.invoke_gizmo`（稳定选择 + gizmo id + 前后状态断言）。
- `scene.designate`（Architect 列表 + dryRun + apply + cell 复核）。
- `ui.open_tab / ui.snapshot`（主标签页 + `get_ui_layout` 结构化快照）。
- `evidence.screenshot`（全屏/区域截图 + token 与证据脱敏）。
- `mod.settings`（读/改/持久化包装）。

### P2 —— 后续增强

- `script.run`（`run_script` / `run_lua` 编排）。
- `scenario.save_load`（save/load/ready 包装，构造干净起点）。
- `profiler.dpa`（Dubs Performance Analyzer 集成）。
- `world.quest_letter`（letters/messages/事件驱动等待）。
- `repeat.fuzz`（重复场景 + 日志差量）。

## 8. M2.5-D 状态

```text
M2.5-D RimBridge Capability Evaluation

Tool inventory: ✅
Representative Runtime validation: ✅
Capability matrix: ✅
Harness abstraction design: 🟡（候选 P0/P1/P2 已列出，等待确认）
Implementation: 🟡（M2.5-D1 首批 9 个 Semantic API 已实现并验收，
                D2/D3 未开始）
```

M2.5-D1 / D2 详见 `docs/specs/SEMANTIC_RUNTIME_API.md`。

M2.5-D2 已把以下能力封装为语义 API（真实 Runtime 验收 PASS）：

- `thing.spawn`（Direct mutation / Test setup）
- `scene.designate`（Player-like gameplay setup，含 dryRun）
- `mod.settings.get/set`（Configuration mutation；真实 set 因无安全目标 deferred）
- `scenario.save/load`（Test environment lifecycle / checkpoint）

场景构造仍属于 M2.5-D Semantic capability layer，不是 M3 通用测试环境服务。
