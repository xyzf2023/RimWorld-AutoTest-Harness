# Test Plan XML v1（M2.6-A / C / D）

## 1. 目标与状态

Test Plan XML 让测试者用固定 DSL 描述 Arrange → Act → Assert → Cleanup，Harness 再通过 Semantic Runtime API 驱动 RimWorld；XML 不直接调用任意底层 tool、C#、Lua 或反射。

当前为 RimWorld 1.7 原生 RuntimeAgent；工具通过本地命名管道执行。[现行运行时](NATIVE_RUNTIME.md) · [分阶段历史验收](test-plan/acceptance.md)。

**优先查询 `harness_find_step`**：可传中文主题、完整步骤名或逗号分隔的多个完整步骤名。CLI 为 `bin/controller/RimWorldAutoTestHarness.Controller.exe find-step <查询>`；规格和示例来自当前构建的注册表，无需通读全部参考或启动游戏。

在当前设计基线 RimWorld 1.7.5014 rev1195 上，`WaitUntil` 搭配 `GameTicksAtLeast` 和 tick 停滞监控已通过实机验证，覆盖解除暂停、推进至目标 tick 和清理时恢复暂停。[响应耗时及实测范围](NATIVE_RUNTIME.md#175014-响应耗时)

## 2. 基本结构

```xml
<TestPlan version="1">
  <TestCase id="Harness.Xml.Example">
    <Arrange> ... </Arrange>
    <Act> ... </Act>
    <Assert> ... </Assert>
    <Cleanup> ... </Cleanup>
  </TestCase>
</TestPlan>
```

- `version="1"`；
- TestCase id 必填且文件内唯一；
- Runner 固定执行 Arrange → Act → Assert → Cleanup；
- Arrange/Act/Assert ERROR 后跳过后续非 Cleanup；Cleanup 仍 best-effort 执行。

### 通用属性速查

| 位置 | 属性与约束 |
| --- | --- |
| TestPlan | `version="1"`；`observeFramePerformance` 可省略或为 true/false；`framePerformanceBaseline` 指向已知良好报告，详见[帧性能](test-plan/performance.md)。 |
| TestCase | `id` 必填，文件内唯一。 |
| 步骤 | 支持 `result` 的步骤把结果绑定为变量；必填性和其余属性以 `harness_find_step` 返回的当前规格为准。 |
| WaitUntil | 通用超时、轮询和 watchdog 范围见下文；只接受一个谓词。 |

## 3. 变量

步骤可用 `result="name"` 保存结果，然后用：

```text
$pawn
$target.x
$gizmo.id
$probe.value
$wait.satisfied
```

引用只支持 identifier + property path；不支持函数、数组索引、表达式或动态代码。重复 result 名在启动 Runtime 前静态拒绝。

### 参数矩阵（`<Matrix>`）

在 `<TestCase>` 下可添加可选的 `<Matrix>` 节点，以 `<Row name="..." ... />` 声明多组参数，并在步骤属性中用 `{{参数名}}` 引用：

```xml
<TestCase id="Harness.Xml.Matrix.Example">
  <Matrix>
    <Row name="alive" probePath="Dead" expected="false" />
    <Row name="notDowned" probePath="Downed" expected="false" />
  </Matrix>
  <Arrange>
    <FindPawn result="pawn" first="true" />
    <ReadProbe root="pawn" pawn="$pawn" path="{{probePath}}" policy="Core" result="state" />
  </Arrange>
  <Assert>
    <AssertEquals actual="$state.value" expected="{{expected}}" />
  </Assert>
</TestCase>
```

解析阶段会将每条 `<Row>` 静态展开为独立用例（ID 形如 `Harness.Xml.Matrix.Example[alive]`，单用例上限 100 行）。静态校验失败时会附带 XML 行号、列号与修复建议；校验通过时同时返回 `runtimeChecks`，提示仍须由实机运行验证的边界。完整示例见 [matrix-valid.xml](../examples/testplans/matrix-valid.xml)。

## 8. Generalized WaitUntil（M2.6-D）

```xml
<WaitUntil timeoutSeconds="30" pollMilliseconds="250">
  <PawnAt pawn="$pawn" x="$target.x" z="$target.z" />
</WaitUntil>
```

每个 `WaitUntil` 恰好一个 predicate。当前 predicate：

### Pawn

```xml
<PawnAt pawn="$pawn" x="$target.x" z="$target.z" />
<PawnDrafted pawn="$pawn" value="true" />
```

### ProbeEquals

```xml
<ProbeEquals root="pawn" pawn="$pawn"
             path="Dead" policy="Core" expected="false" />
```

它每次 fresh Probe 并将 `value` 与 expected 按 TestPlan 安全数值语义比较。

### GizmoState / FloatMenuOptionState

```xml
<GizmoState pawn="$pawn" label="Draft" exists="true" enabled="true" />
<FloatMenuOptionState label="Go here" exists="true" enabled="true" />
```

至少提供 `exists` / `enabled` 之一。`enabled` 不把“不存在”当作“存在但禁用”。

### GameTicksAtLeast

```xml
<GameTicksAtLeast ticks="$targetTick" />
```

等待 `ticksGame >= target`。

同时启用 `tickWatchdogSeconds` 时，每轮用谓词读到的同一份 tick 判断进展。其他谓词继续单独读取 tick。两种路径都保留等待开始时的暂停检查和初始 tick 采样。

## 9. Wait 时间与 watchdog

```text
timeoutSeconds      默认 30，范围 1..3600
pollMilliseconds    默认 250，范围 50..5000
tickWatchdogSeconds 默认关闭；填写时范围 1..3600，且不能大于 timeoutSeconds
```

`tickWatchdogSeconds` 是 opt-in：

- 启用时 Harness 要求游戏当前未暂停；否则 `WatchdogInvalidState`；
- Harness 不会为了 watchdog 偷偷 unpause；
- 指定现实时间内 `ticksGame` 无增长 → `GameTickStalled`；
- 每次观察调用有固定 5 秒响应预算；RimWorld/RuntimeAgent 观察链不响应 → `GameUnresponsive`；
- 条件未满足、但观察链持续正常响应 → `WaitTimeout`。

这是一层 Controller 侧检测，不能替代 Launcher 对完全冻结进程的最终 hard-kill/recovery 机制。

## 10. Assert

```xml
<AssertTrue value="$move.reached" />
<AssertFalse value="$state" />
<AssertEquals actual="$probe.value" expected="15" />
<AssertNumberInRange actual="$energy.value" min="0" max="600" />
<AssertPawnPosition pawn="$pawn" x="$target.x" z="$target.z" />
<AssertNoErrorLog />
```

`AssertEquals` 对整数优先使用 `long`，对有限浮点数使用 `double`。仅当浮点数可无损转换为同一 `long` 时，两种类型才相等。

`AssertNumberInRange` 在 Controller 比较已取得的标量，满足 `min ≤ actual ≤ max` 即通过。三个属性均必填，均可写数值字面量或已有的 `$变量.属性` 引用。上下限相等时只接受该端点。通过或越界时，步骤的 `resultSummary` 记录 `actual`、`min`、`max` 和 `passed`。

纯整数按有符号 64 位整数比较，超出 `Int64` 范围时报错。混合比较保留整数精度，例如 `9007199254740993` 超出浮点上限 `9007199254740992.0`。使用小数点或指数的数按有限 `double` 比较，溢出和非零数下溢为零均报错。

上下限须采用与采样字段相同的单位。例如电池 `StoredEnergy` 的上下限都按瓦日填写。需要容差时直接给出允许的最小值和最大值。计划校验会拒绝带单位后缀的字面量、公式、额外参数和字面量反序区间。缺失变量或属性、`null`、字符串（包括引用得到的数值文本）、布尔值、非有限数以及引用求值后 `min > max` 也会报错。只有有效数值落在区间外才判为断言失败。[电池储能 XML 示例](../examples/testplans/number-in-range.xml)

## 11. 状态与退出码

- PASS：步骤正常完成；
- FAIL：Assertion mismatch；
- ERROR：测试无法正常完成；
- SKIPPED：之前非 Cleanup 步骤已 ERROR。

重要 ERROR kind 包括：

```text
TestPlanValidationError
VariablePropertyNotFound
WaitTimeout
GameUnresponsive
GameTickStalled
WatchdogInvalidState
Probe error code（AccessDenied / ObjectNotFound / ...）
Semantic error kind（GizmoDisabled / FloatMenuNotOpen / ...）
Bridge error kind（CapabilityMissing / ToolCallFailed / ...）
```

退出码：0=全 PASS；1=存在 FAIL 且无 ERROR；2=存在 ERROR/ValidationError。

## 12. ResultSummary

`TestPlanResult.json` 不塞入全部原始工具 payload，只保留稳定摘要。除既有 pawn/scene/probe 字段外，M2.6-C/D 新增重点字段：

```text
found / enabled / disabled / disabledReason
id / label / gizmoType / selectionFingerprint / ordinal
executed / selectionChanged
menuOpen / menuId / optionCount / index / hasAction
executedIndex / executedLabel / closed
predicate / pollCount / elapsedMs / lastObservation
lastTicksGame / tickProgressObserved
```

## 13. 安全与严格校验

- DTD / external entity 禁止；
- unknown element / attribute / missing required attribute 拒绝；
- predicate element 只能位于 WaitUntil 内；
- WaitUntil exactly one predicate；
- InvokeGizmo exactly one of `gizmo/label`；
- ChooseFloatMenuOption exactly one of `index/label`，literal index > 0；
- 交互步骤的 literal `label` 不能为空白；
- Probe path/type/policy 继续使用 M2.6-B grammar；
- XML 无任意 method/tool/script/eval 能力。


## 分领域参考

先用 MCP `harness_find_step` 或 Controller `find-step` 按主题或完整步骤名查询规格，再按需打开下列参考。核心入口保留原锚点，旧链接仍可进入对应主题。

| 主题 | 按需查阅 |
| --- | --- |
| <a id="观察步骤中的帧性能"></a><a id="与已知良好的帧性能基线比较"></a>帧性能与基线比较 | [帧性能与基线比较](test-plan/performance.md) |
| <a id="4-lifecycle--pawn--scene"></a><a id="用回执验证同一进程内的读档"></a><a id="核对当前进程已加载的-def17"></a><a id="核对两份原子快照属于哪次-game17"></a><a id="按稳定-id-比较地图实体e0317"></a><a id="L142"></a>生命周期、角色与场景身份 | [生命周期、角色与场景身份](test-plan/lifecycle-scene.md) |
| <a id="n14"></a><a id="按身份核对-quest-集合17"></a><a id="按任务和精确-tag-观察信号分派n1417"></a>任务集合与信号分派 | [任务集合与信号分派](test-plan/quests-signals.md) |
| <a id="按-pawn-观察作业实例与结局n0117"></a><a id="按地图目标读取实际预订者n0217"></a><a id="按目标观察伤害结算n0317"></a><a id="L320"></a>作业、预订与伤害观察 | [作业、预订与伤害观察](test-plan/jobs-reservations-damage.md) |
| <a id="读取原版事件排程与重试n0417"></a>事件排程与重试 | [事件排程与重试](test-plan/queued-incidents.md) |
| <a id="n13"></a><a id="n15"></a><a id="e07"></a><a id="按实体锚点读取电网n0517"></a><a id="按已知-pawn-身份核对世界名册n0617"></a><a id="按科研项目读取点数与完成状态n0717"></a><a id="按工作台读取有序账单n1317"></a><a id="按地图读取资源栏计数n1517"></a><a id="按格读取气体密度e0717"></a><a id="按地图读取游戏条件n0917"></a><a id="观察-lord-成员归属变化17"></a><a id="L383"></a>电网、世界名册、科研、账单与地图状态 | [电网、世界名册、科研、账单与地图状态](test-plan/world-map-state.md) |
| <a id="按地图核对指定标记17"></a><a id="按稳定-id-核对直接持有关系17"></a><a id="pawn-的具名持有槽"></a>标记、持有关系与物品转移 | [标记、持有关系与物品转移](test-plan/held-things.md) |
| <a id="5-readprobem26-b"></a><a id="财富信件与角色健康"></a><a id="按任务与派系读取送达的信e0517"></a><a id="按实例读取-hediff"></a><a id="n12-按-pawncapacitydef-读取身体能力值17"></a><a id="自有-ability-实例与冷却"></a><a id="L624"></a><a id="L668"></a>探针、财富、信件、健康与能力 | [探针、财富、信件、健康与能力](test-plan/probe-health.md) |
| <a id="n10"></a><a id="n11"></a><a id="按-pawn-对读取直接社会关系n1017"></a><a id="按派系实例读取外交关系n1117"></a>角色与派系关系 | [角色与派系关系](test-plan/relations.md) |
| <a id="e10"></a><a id="6-gizmom26-c"></a><a id="活动地图目标器e0817"></a><a id="活动世界目标器e0917"></a><a id="主按钮动作e1017"></a><a id="7-floatmenum26-c"></a><a id="L876"></a>Gizmo、目标器、主按钮与菜单 | [Gizmo、目标器、主按钮与菜单](test-plan/interactions.md) |
| <a id="14-示例与静态-smoke"></a><a id="15-已有-runtime-evidence-与待验收项"></a>示例与历史验收边界 | [示例与历史验收边界](test-plan/acceptance.md) |
| <a id="corpse-identity"></a><a id="按地图核对尸体身份与玩家禁用状态17"></a>尸体身份与玩家禁用状态 | [尸体身份与玩家禁用状态](test-plan/corpses.md) |
