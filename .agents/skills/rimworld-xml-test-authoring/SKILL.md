---
name: rimworld-xml-test-authoring
description: >-
  指导 AI 编写、离线校验与排查 RimWorld AutoTest Harness 的 Test Plan XML v1 测试计划。
  当用户要求为 RimWorld MOD 设计、编写、修改、校验或排错 XML 自动化测试用例时启用；
  同时强制遵守“未经用户明确授权禁止主动启动游戏或运行测试”的约束。
---

# RimWorld Test Plan XML 编写与排错指南

本 Skill 用于指导 AI 在使用 RimWorld AutoTest Harness 时，高效编写可靠、可通过静态校验的 Test Plan XML v1 用例，并避免常见误区与误报。

> [!CAUTION]
> **最高红线：用户未明确授权，严禁主动跑测试！**
> - **允许直接执行（纯离线 / 只读）**：查询可用步骤、阅读示例与文档、编写或修改 XML 文件、运行离线静态校验、只读查询环境或 Profile 信息。
> - **严禁擅自执行（会启动游戏或占用槽位）**：在用户明确说出“运行/跑一下/执行实机测试”之前，**禁止**调用 `harness_start_warm_run`、`harness_start_case_run`、`harness_profile_save`，也**禁止**运行 `launcher/run-tests.ps1`、`launcher/warm-session.ps1` 等任何会启动 RimWorld 的命令。
> - 写完 XML 并通过离线静态校验后，应直接交付文件路径与校验结果，**停下来等待用户明确指示是否执行实机测试**。未运行实机时，严禁宣称“测试已通过”，只能说明“已通过离线静态校验，待实机验证”。

---

## 一、先做选型：XML 计划 vs C# 用例

动手写之前，先判断需求是否适合用纯 XML：

- **免写用例一键冒烟**：
  - 若只需验证“当前 Profile 下能正常进图、推进 60 tick 不卡死、活跃 MOD 定义已加载、成本表/配方无静默丢失且无新增报错”，可直接提示用户运行内置用例 `Harness.Smoke.ModAudit`（生成 `ModSmokeAudit.json`），无需手写 XML 计划。
- **适合使用 XML 计划**：
  - 标准的 `Arrange → Act → Assert → Cleanup` 流程；
  - 同一套流程需要按多组参数（不同物品、武器、属性路径等）批量对照时，可在 `<TestCase>` 内配合 `<Matrix>` 静态展开；
  - 定位或操作小人、地图实体、尸体、持有物品、电网、工作台账单、科研、任务与信号、派系/社会关系、健康与能力等；
  - 驱动 Gizmo、FloatMenu、地图/世界目标器、主按钮等原版语义交互；
  - 等待游戏状态或 tick 推进、读取 Probe 白名单属性、对比帧性能基线。
- **应当改用 C# 用例（不要强行用 XML 绕路）**：
  - 需要直接调用被测 MOD 的内部 C# API、构造原版/Harness 步骤无法触达的私有状态；
  - 需要复杂分支、循环、动态计算，或所需字段不在 Probe 白名单策略中且无法通过现有步骤观察。
  - 若属于此类，直接向用户说明原因并建议改写 C# 用例（参考 `examples/ThirdPartyCase/README.md`）。

---

## 二、标准离线编写与校验流程

严格按以下顺序工作，**绝不凭记忆编造 XML 标签或属性**（若本 Skill 安装在全局目录并在其他 MOD 仓库中触发，优先直接调用 `rimworld-harness` MCP 工具；需要回退 CLI 或查阅下方参考文档时，请定位到本机已部署的 RimWorld AutoTest Harness 仓库目录）：

1. **明确测试前提**
   - 确认目标 Profile（需要加载哪些 DLC、前置 MOD 与被测 MOD），以及场景来源（默认开局、JSON 开局预设 `docs/START_PRESETS.md`，还是既有存档）。
2. **离线查询步骤规格（强制）**
   - 有 `rimworld-harness` MCP 时，优先调用 `harness_find_step`；无 MCP 时使用命令行：
     ```powershell
     .\bin\controller\RimWorldAutoTestHarness.Controller.exe find-step <中文主题或步骤名>
     ```
   - 先用中文关键词（如 `尸体`、`账单`、`电网`、`探针`）搜候选步骤，再用精确步骤名（支持逗号分隔批量查询）获取**当前构建注册表中的必填/可选属性、`headlessCompatible` 标记、文档锚点与 XML 片段示例**。
   - 需要了解整体语法或某领域细节时，按需查阅 `docs/TEST_PLAN_XML_V1.md`、`docs/test-plan/` 对应专题，或参考 `examples/testplans/` 中的同类型模板。
3. **按四阶段骨架编写 XML（可按需附带 `<Matrix>`）**
   ```xml
   <TestPlan version="1">
     <TestCase id="ModName.Feature.Scenario">
       <!-- 可选：批量参数对照时使用 <Matrix>，步骤属性内用 {{参数名}} 引用 -->
       <Matrix>
         <Row name="variant1" targetDef="Example_DefA" />
         <Row name="variant2" targetDef="Example_DefB" />
       </Matrix>
       <Arrange>
         <!-- 准备场景、查找/生成对象、记录初始快照、按需解除暂停 -->
       </Arrange>
       <Act>
         <!-- 执行核心动作与必要的 WaitUntil 等待 -->
       </Act>
       <Assert>
         <!-- 断言状态变化、数值区间、位置或无报错日志 -->
       </Assert>
       <Cleanup>
         <!-- 恢复暂停状态、关闭界面/目标器、清理夹具，避免污染常驻会话 -->
       </Cleanup>
     </TestCase>
   </TestPlan>
   ```
   - `<Matrix>` 内每条 `<Row>` 必须有唯一非空的 `name` 属性（单用例上限 100 行），解析时会静态展开为 `ModName.Feature.Scenario[variant1]` 等独立用例（示例见 `examples/testplans/matrix-valid.xml`）。
4. **离线静态校验（强制）**
   - 写完或每次修改 XML 后，必须先通过静态校验：
     - MCP：`harness_validate_plan`（支持传文件路径或内联 XML）；
     - 命令行：
       ```powershell
       .\bin\controller\RimWorldAutoTestHarness.Controller.exe test-plan-validate --file <plan.xml>
       ```
   - 若校验失败，依据返回的 `caseId`、`phase`、`stepIndex`、`element`、`line`、`column`、`suggestion` 和错误信息逐条修正，直到返回通过（退出码 `0`）。
   - 校验通过时会返回 `runtimeChecks`，提醒静态通过不等于游戏内行为通过（DefName 存在性、MOD 加载与寻路等仍需实机验证）。
5. **停步交付，等待授权**
   - 向用户汇报：XML 文件路径、测试用例覆盖的行为、离线静态校验结果、建议使用的 Profile 与运行模式（`Headless` / `NoWindow` / `Foreground`），并**询问用户是否需要启动实机测试**。

---

## 三、高频避坑清单

1. **结构与变量引用**
   - 根元素必须声明 `version="1"`；每个 `TestCase` 的 `id` 必填且在文件内唯一。
   - 同一用例中**禁止重复的 `result` 变量名**（会在启动前被静态拒绝）。
   - 变量引用只支持 `$var` 或 `$var.prop.subprop` 属性路径，**不支持表达式、算术运算、函数调用或数组下标**。
2. **WaitUntil 与看门狗（Tick Watchdog）**
   - 每个 `<WaitUntil>` 内只能包含**恰好一个**谓词元素；谓词不能直接放在 `WaitUntil` 之外。
   - `timeoutSeconds` 范围 `1..3600`（默认 30），`pollMilliseconds` 范围 `50..5000`（默认 250）。
   - `tickWatchdogSeconds` 默认关闭；启用时范围 `1..3600` 且**不能大于 `timeoutSeconds`**。
   - **关键坑点**：启用 `tickWatchdogSeconds` 时，游戏必须已经处于**未暂停**状态，Harness **不会**为了 watchdog 偷偷解除暂停，否则会立刻报 `WatchdogInvalidState`。
3. **运行模式与无头兼容性**
   - 查看 `find-step` 返回的 `headlessCompatible` 字段：所有步骤均兼容时可走更快的 `Headless`；只要涉及 UI、Gizmo、FloatMenu、目标器、截图或帧性能，就必须使用 `NoWindow`（需要人工观察画面时才用 `Foreground`）。
   - `InvokeGizmo` 必须在 `gizmo` 和 `label` 中二选一；`ChooseFloatMenuOption` 必须在 `index`（字面量须大于 0）和 `label` 中二选一；字面量 `label` 不能为空白。
4. **探针与断言约束**
   - `ReadProbe` 与 `ProbeEquals` 的 `path` 必须是合法的 Probe v1 点路径（禁止方法调用与索引器），且受 `policy` 白名单限制。
   - `AssertNumberInRange` 的 `actual`、`min`、`max` 均必填，上下限单位必须与采样字段一致，禁止带单位后缀、公式、字符串文本或 `min > max` 的反序区间。
5. **Cleanup 必须善后**
   - 即使 `Arrange`/`Act`/`Assert` 出错，`Cleanup` 仍会尽力执行。凡是改动了游戏暂停状态、打开了菜单/目标器或改变了选择状态，都应在 `Cleanup` 中还原，以免污染常驻会话的下一轮测试。

---

## 四、仅在用户明确授权后：实机执行与收尾

只有当用户明确要求运行测试时，才执行以下步骤：

1. **优先使用 MCP**：
   - 调用 `harness_start_warm_run` 启动常驻会话执行计划，拿到 `jobId`；
   - 循环调用 `harness_job_status(jobId, waitSeconds: 60)` 直到完成并拿到 `runId`；
   - 调用 `harness_get_run_evidence(runId)` 读取结果与日志摘要；
   - **收尾必做**：无论成功或失败，用完务必调用 `harness_warm_session_control(command: "stop", sessionName: ...)` 归还并发名额。
2. **命令行回退**：若未接入 MCP，严格按照 `docs/AGENT_GUIDE.md` 的 `try / finally` 模板调用 `launcher/warm-session.ps1`，确保 `finally` 中执行 `stop`，并遵守游戏池与存储盘约束。
3. **禁止越权维护**：日常执行、等待超时或失败时，严禁擅自调用 `Reset -Force` 强杀存活进程或手动写游戏池目录。

---

## 五、失败分诊与防误报铁律

### 常见错误快速定位

| 错误类型 | 常见原因 | 处理方式 |
| --- | --- | --- |
| `TestPlanValidationError` | 标签拼错、缺必填属性、多余属性、重复 `result`、非法 Probe 路径、未定义 `{{矩阵键}}` 或重名 `<Row>` | 用 `harness_find_step` 核对步骤规格，按校验报错的 `line`/`column`、`suggestion` 与步骤号修正 |
| `VariablePropertyNotFound` | 引用的 `$var.prop` 字段名拼错，或前一步未产出该字段 | 检查前一步的 `resultSummary` 结构与文档说明 |
| `WatchdogInvalidState` | 开启了 `tickWatchdogSeconds` 但游戏仍处于暂停状态 | 在进入 `WaitUntil` 前显式解除暂停，并在 `Cleanup` 中恢复 |
| `WaitTimeout` | 游戏正常推进但条件始终未满足 | 检查前置条件是否漏配、等待时间是否过短，或是否触发了真实 MOD 逻辑缺陷 |
| `GameTickStalled` / `GameUnresponsive` | 游戏 tick 停滞或运行时无响应 | 检查 `Player.log` 与 `logSummary` 是否出现异常死循环、报错卡死或意外暂停 |
| `AccessDenied`（Probe） | 目标属性不在当前 `policy` 白名单中 | 改用允许的语义步骤或检查对应 ProbePolicy 配置 |
| `GizmoDisabled` / `FloatMenuNotOpen` | 目标 Gizmo 被禁用或菜单未处于打开状态 | 检查交互前置状态、选中对象与运行模式是否为 `NoWindow` / `Foreground` |

### 防误报三原则（必须遵守）

1. **先归因再改代码**：将失败严格区分为三类——**真实 MOD 缺陷**（正常玩家流程可复现）、**测试误报**（测试构造了不可达状态、等待过短、前置漏配或断言写偏）、**环境与依赖问题**（缺 DLC/前置 MOD、槽位未同步、版本不匹配）。
2. **禁止为过测篡改业务代码**：绝不允许为了让 XML 测试变绿而修改被测 MOD 的正常游戏逻辑，或添加隐式冷却重置、无敌、报错豁免等作弊代码。
3. **严禁伪造证据**：一切结论只能基于原始 `TestPlanResult.json`、`WarmRunEvidence.json`、`Player.log` 等真实产物给出。
