# Gizmo、目标器、主按钮与菜单

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

## 6. Gizmo（M2.6-C）

```xml
<FindGizmo pawn="$pawn" label="Draft" result="gizmo" />
<InvokeGizmo pawn="$pawn" gizmo="$gizmo.id" result="invoke" />
```

`FindGizmo`：

- 可用 `pawn` 让 Harness 先选择目标 Pawn；省略则使用当前 selection；
- exact label；
- 未找到返回 `found=false`；
- 多个 exact match → `AmbiguousGizmo`；
- 返回 `enabled / disabled / disabledReason / selectionFingerprint / id` 等稳定字段。

`InvokeGizmo`：

- `gizmo` / `label` exactly one；
- 执行前重新读取当前 selection gizmos；
- stale/missing → `GizmoNotFound`；
- disabled → `GizmoDisabled`；
- 真正执行仍由 `rimworld/execute_gizmo` 完成。

### 活动地图目标器（E08，1.7）

在有渲染的测试会话中，由用例通过实际的玩家命令打开目标器，再用 `SnapshotTargeterState` 记录谁持有输入。`owner="map"` 表示可将地图输入交给活动的原版 Targeter。`mapId` 绑定当前地图，`sessionId` 绑定这次选点阶段。同一地图连续打开两次目标器时，应分别取快照。快照还给出 `gameId` 和采样时的 `gameTick`。选点与地图取消都会比对前后快照及动作回执中的 Game 身份，能识别读档后复用同一地图 ID 的情形。

| 步骤 | 用法 |
| --- | --- |
| `SnapshotTargeterState` | 必填 `result`。返回 `owner`、`mapId`、`sessionId` 及原有的 `mapTargeting/worldTargeting/anyTargeting`。可在 `WaitUntil` 中以 `TargeterState` 轮询归属或匹配指定的地图和会话。 |
| `ClickMapTargetCell` | 选择格时传 `x,z`，选择实体时只传确切的 `entityId`。可将同一次快照的 `mapId,sessionId` 一起传入。沿用只传坐标的旧 XML 时，步骤先读取当前地图及会话。可选 `timeoutMs` 为 250–60000 毫秒。 |
| `CancelCurrentTargeter` | 传 `mapId,sessionId` 取消相应地图选点阶段。成功结果中 `changed=true`，并保留取消前后的状态。 |

这三个步骤对应的 native 工具依次为 `rimautotest/get_targeter_state`、`rimautotest/click_map_target_cell` 和 `rimautotest/cancel_current_targeter`。直接调用选点工具时，`mapId` 和 `sessionId` 都是必填；直接取消可传 `expectedOwner="map"` 并绑定两项身份。快照中的 `blocked` 表示目标器活动但无法证明其持有地图输入，`ambiguous` 表示地图与世界目标器同时活动。

以下片段适用于命中某个指定实体后还需选第二个目标的动作。`$target.pawnId` 可以换成同图实体查询所得的 `entityId`。取消或继续选择时，绑定上一步返回的后继阶段标识。

```xml
<SnapshotTargeterState result="first" />
<AssertEquals actual="$first.owner" expected="map" />
<ClickMapTargetCell mapId="$first.mapId" sessionId="$first.sessionId"
                    entityId="$target.pawnId" result="hit" />
<AssertTrue value="$hit.accepted" />
<AssertTrue value="$hit.continuesTargeting" />
<CancelCurrentTargeter mapId="$first.mapId" sessionId="$hit.afterSessionId" result="cancel" />
<AssertTrue value="$cancel.changed" />
```

查看 `bridge` 中的请求坐标或实体 ID 与实际命中值，再读 `inputConsumed`、`validationPassed`、`accepted` 及后继状态。单段命中要求 `accepted=true` 且 `continuesTargeting=false`。进入第二段要求本次命中已接受、`continuesTargeting=true` 且可观察到后继阶段。用 `expectedAccepted="false"` 检验确切目标被原版验证拒绝的反例时，步骤要求输入已消费、验证失败且原阶段仍然活动。

当前可取证的路径包括原版目标动作委托和单 Pawn 下令。成功接受要求该分支对精确目标正常返回（`bridge.completedBranch=true`）。单 Pawn 下令还核对原版第二次命中、实际下令的来源和参数，并记录 `bridge.orderCallReturned`。多来源或炮塔下令返回不支持。

错误地图、过期会话、已销毁或移动的实体、同格命中另一实体、窗口与战争迷雾遮挡都会使步骤失败。原版按钮或 gizmo 所在的底部区域，以及左右 HUD 栏的保留区域也会被保守拒绝。缺少可核验的命中、验证或后继状态时，检查失败回执。游戏效果需另外取证，例如移动后等待同一角色到达目标格，或在施法前后读取同一个 Ability 实例的冷却和目标 Pawn 的健康变化。

两个示例分别需要预先打开相应的玩家命令。可将打开命令的 Gizmo 或窗口步骤接在测试包的 Arrange 中。选格示例要求唯一的 `Colonist` 执行单段位移动作，先暂停并选择初始位置三至五格外的空格，再恢复时间并等待到达。选实体示例要求第一段能够选择同图唯一的 `Colonist`，并在第二段开始后取消。[单段选格并核对到达](../../examples/testplans/map-target-cell.xml) · [精确选实体并取消第二段](../../examples/testplans/map-target-entity-cancel.xml)

### 活动世界目标器（E09，1.7）

在有渲染的会话中，先通过用例的玩家命令打开原版世界目标器，再用 `SnapshotTargeterState` 取样。`owner="world"` 表示世界目标器独占输入，`sessionId` 标识本次开始选点的阶段。`mapId` 可能是玩家上一次查看的地图，不用它标识世界。`targeterStateReadable` 表示两个输入组件都可观测。`WaitUntil` 中可用 `<TargeterState owner="world" />` 等待。

| 步骤 | 参数与结果 |
| --- | --- |
| `ClickWorldTarget` | 给出一组非负整数 `layerId,tileId`，或单独给出世界场景行的 `entityId` 作为 `worldObjectId`。前者要求命中空地块，后者要求命中仍登记的同一世界对象，允许该对象没有已加载地图。可传 `sessionId` 绑定先前快照；省略时步骤在投递前绑定当前阶段。可选 `timeoutMs` 为 250–60000，默认 10000。 |
| `ClickWorldTarget expectedAccepted="false"` | 预期原版验证器拒绝，或动作返回 false。两者均须命中精确目标、消费本次输入，且新快照仍为原世界阶段。遮挡、失效、错层、同格错对象、目标器缺失或回执不全会使步骤失败。 |
| `CancelCurrentTargeter` | 传 `expectedOwner="world"` 和先前的 `sessionId`。回执与新快照须确认该阶段实际停止且没有活动目标器。 |

对应的 native 入口为 `rimautotest/get_targeter_state`、`rimautotest/click_world_target` 和 `rimautotest/cancel_current_targeter`。直接调用世界选点时必须传 `sessionId`。相机会跳到目标层和地块，Harness 在鼠标实际投递处重查视口、遮挡、世界对象引用和归属。使用场景快照中的对象 ID，不依靠名称、屏幕顺序或坐标文本选对象。

成功选择时 `accepted=true`，`tileId,layerId,worldObjectId` 回显实际身份；空地块的对象 ID 为 null。原始 `bridge` 中可核对 `hit`、`consumed`、`validatorPresent`、`validation`、`actionResult` 和 `stopObserved`。没有验证器时直接观察动作，验证器拒绝时 `actionResult=null`。用 `afterOwner` 和 `afterSessionId` 断言预期后继，进入地图阶段时还可核对 `after.mapId`。目标器接受只证明本次选点；抵达、任务推进等业务结果需另读同一对象的场景或路径证据。

原有的 `ChooseLoadedWorldMap` 仍按已加载地图或其父对象选择，共用同一套实际命中及阶段核验。它要求本次世界阶段已经结束，完整的世界选择回执在 `bridge.worldSelection`。出现 `WorldInputInFlight` 表示已交付输入，但等待期限内没有得到最终回执；此时需先重新观察目标器和业务状态，以免重复触发动作。

示例假设测试已进入相应的世界选点阶段。把示例层号、地块号或世界对象 ID 换为测试夹具中的身份。[空地块](../../examples/testplans/world-target-tile.xml) · [无已加载地图的对象](../../examples/testplans/world-target-object.xml) · [拒绝后取消](../../examples/testplans/world-target-reject-cancel.xml)

<a id="e10"></a>

### 主按钮动作（E10，1.7）

`ActivateMainButton` 在有渲染的 Playing 会话中按一次指定的主按钮。用 `MainButtonDef.defName` 精确选目标，显示语言、按钮排列和窗口类型都不影响标识。直接打开指定主标签可继续使用 `rimworld/open_main_tab`，例如确保 Work 已打开。需要观察玩家再次按下同一按钮产生的切换或自定义动作时，使用本步骤。

```xml
<ActivateMainButton defName="World" expectedView="map" outcome="world" result="opened" />
<ActivateMainButton defName="World" expectedView="world" outcome="map" result="closed" />
```

`expectedView` 指定动作前应处于 `map` 或 `world`。按按钮前先选择与初始状态匹配的 `outcome`。

| `outcome` | 用途与核对的后继状态 |
| --- | --- |
| `world` / `map` | 按原版 `World` 从地图进入世界，或从世界返回地图。返回地图时允许前态无标签或仅打开 `Inspect`，后态可以无标签或保留原先的 `Inspect`。 |
| `worldTabClosed` | 世界视图已打开 `Inspect` 以外的主标签时按 `World`。后继仍是世界视图，原标签已关闭。 |
| `tabOpened` / `tabClosed` | 打开指定 Def 对应的标签，或关闭已打开的该标签。相邻标签的变化无法满足条件。 |
| `workerReturned` | 适用于没有 TabWindow、由测试包自行执行动作的 worker（`dispatchOnlyApplicable=true`）。原版世界按钮和标签切换 worker 各有专用界面结果。此项核对目标 worker 的一次调用正常返回，`postconditionVerified=false`。 |

直接调用 `rimworld/activate_main_button` 时，除 `defName`、`expectedView`、`outcome` 外，还需传入 `operationId`，格式为 32 位小写、非全零的十六进制 GUID。XML 步骤省略此 ID 时自动生成。同一个 Game 实例内，每次独立按下都要使用不同的 ID，重复提交同一 ID 会被拒绝。可选 `timeoutMs` 为 250 至 60000 毫秒，默认 3000 毫秒。若已投递但等不到完整回执，先观察界面及业务状态，重新发起动作可能再次触发 worker。

成功回执给出请求的 `defName`、命中的 `actualDefName`、worker 类型、当时的可见与禁用状态，以及 `activationCount` 和 `workerReturned`。`before`、`after` 提供 Game 身份、tick、帧、实际视图 `view`、渲染器请求视图 `requestedView` 和已开标签的 Def。World 切换要求 worker 返回时的 `returnedViewRequest` 与后续帧实际显示的视图都符合预期。对要求界面变化的动作，`postconditionVerified=true` 表示后续帧观察到了预期变化。隐藏、禁用、无渲染、输入被窗口遮挡、视图不符或动作证据不全会使步骤失败。业务副作用由调用方验证，`actionEffectVerified` 为 false。[World 往返示例](../../examples/testplans/main-button-world.xml)

`returnedOpenTabDefName` 记录 worker 返回当下打开的标签。该字段和后续帧的 `after.openTabDefName` 均须符合预期。打开标签时两者均为目标 Def，关闭标签、进入世界或在世界中关闭标签时两者均为空。返回地图时允许为空或保留原先的 `Inspect`。若 worker 打开的是相邻标签，即使后续输入切到目标标签，本次动作也会失败。

拒绝时查看回执的 `error.code` 和已取得的字段。例如 `MainButtonNotApplicable` 表示当前缺少可用的渲染会话或主按钮栏，`MainButtonWrongContext` 表示视图、标签或运行上下文不符，`MainButtonEvidenceIncomplete` 表示缺少实际命中或目标后继的证据。`DuplicateMainButtonInput` 表示本局已接收该操作 ID。

例如测试包可将无标签按钮的调用次数保存在本局专有的 GameComponent 字段，由包内 Probe 策略授权只读访问。若夹具把计数初始化为 0，先用 `ReadProbe`、`AssertEquals` 核实该字段为 0，再用 `outcome="workerReturned"` 激活，最后读取同一实例的同一字段并断言为 1。计数 0 或 2 都会使业务断言失败。每个用例应使用测试包实际提供的组件类型、字段路径和策略名。[只读探测参数](../specs/PROBE_V1.md)

## 7. FloatMenu（M2.6-C）

```xml
<OpenFloatMenu pawn="$pawn" x="$target.x" z="$target.z" result="menu" />
<FindFloatMenuOption label="Go here" result="option" />
<ChooseFloatMenuOption index="$option.index" result="choose" />
<CloseFloatMenu />
```

- Open 使用 live right-click/context-menu 路径；没有 menu 保持打开 → `FloatMenuNotOpen`。
- option index 是 **1-based**。
- `FindFloatMenuOption` exact label；菜单未打开时返回 `menuOpen=false / found=false`，方便 WaitUntil。
- `ChooseFloatMenuOption`：`index` / `label` exactly one；执行前重新读取当前 options；disabled 或无 action → `FloatMenuOptionDisabled`。
