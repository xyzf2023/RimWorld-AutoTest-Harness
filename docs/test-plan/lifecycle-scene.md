# 生命周期、角色与场景身份

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

## 4. Lifecycle / Pawn / Scene

```xml
<EnsureGameReady />
<Pause value="true" />
<StepTicks ticks="3" />
<WaitTicks ticks="60" />

<FindPawn result="pawn" first="true" />
<FindPawn result="pawn" pawnId="Thing_Human123" />
<FindPawn result="pawn" name="Name" />
<SnapshotPawn pawn="$pawn" result="before" />

<Draft pawn="$pawn" value="true" result="draft" />
<MovePawn pawn="$pawn" x="$target.x" z="$target.z" result="move" />
<MovePawn pawn="$pawn" offsetX="6" offsetZ="4" result="move" />

<FindWalkableCell nearPawn="$pawn" minDistance="5" maxDistance="10" result="target" />
<SpawnThing defName="ComponentIndustrial" x="120" z="130" result="spawn" />
<SaveScenario name="HarnessAutoTest_Checkpoint" result="save" />
<LoadScenario name="HarnessAutoTest_Checkpoint" />
```

### 用回执验证同一进程内的读档

在私有测试配置的同一个用例中保存回执，并把整个回执对象传给加载步骤。重新读取角色时使用保存前的稳定 ID。

```xml
<Pause value="true" />
<FindPawn first="true" result="before" />
<SaveScenario name="HarnessAutoTest_Checkpoint" captureReceipt="true" result="saved" />
<StepTicks ticks="3" />
<LoadScenario name="HarnessAutoTest_Checkpoint" expectedReceipt="$saved.receipt" result="loaded" />
<SnapshotPawn pawn="$before.pawnId" result="after" />
<AssertEquals actual="$after.pawnId" expected="$before.pawnId" />
```

`TestPlanResult.json` 在步骤的 `resultSummary.receipt` 保留 `runId`、`operationId`、`saveOperationId`、`saveName`、`sha256`、`processId`、`processStartUtc`、`gameId`、`mapId` 和 `ticksGame`。`operationId` 标识本次调用，`saveOperationId` 来自保存时写入档内的唯一标记。加载步骤要求同一次 Harness 运行和同一个游戏进程。

保存回执的 `byteEvidence` 为 `writtenSave`。读档时 Harness 对私有目标文件持有排除写入和替换的读取句柄，并核对 Scribe 实际打开的路径、反序列化组件所属的 XML 文档和档内标记。完成这条证据链后才返回 `lockedScribeInput` 及该句柄的 SHA-256。

加载前的实例是 `previousGameId`。`callbackGameId`、`callbackMapId`、`callbackTicksGame` 采于新 Game 的 `LoadedGame` 回调。加载回执中的 `gameId`、`mapId`、`ticksGame` 采于恢复可操作时，`resultSummary.finalSample` 记录 Controller 最后确认暂停时的状态。业务用例若要求回调时钟完全等于保存时钟，或要求同一张地图，可分别断言这些值。

游戏端 C# 用例可从实际采样的 `Game` 取得 `GetComponent<HarnessGameComponent>().GameInstanceId`，与 `$loaded.receipt.gameId` 核对。Pawn、持有关系和技能应从该实例的地图按稳定 ID 重新解析，再取业务字段。保存前取得的快照可用于前后比较。错误消息会指出断链字段，Controller 判定的证据不足或不匹配也会写入步骤的 `resultSummary.verdict` 和 `field`。

### 核对当前进程已加载的 Def（1.7）

`ReadLoadedDef` 按区分大小写的 `defType` 和 `defName` 查询当前活动包加载后的类型数据库。可选的 `fields` 使用逗号分隔，最多指定 16 个不重复的字段。省略时只读取身份。原生工具为 `rimautotest/read_loaded_def`，其 `fields` 参数为字符串数组。[原版作业、配方及同名义肢示例](../../examples/testplans/loaded-def.xml)

| defType | 可读字段 |
| --- | --- |
| ThingDef | `thingClass`、`recipes`、`researchPrerequisites` |
| HediffDef | `hediffClass`、`spawnThingOnRemoved` |
| JobDef | `driverClass` |
| RecipeDef | `addsHediff`、`researchPrerequisite`、`researchPrerequisites`、`recipeUsers` |
| ResearchProjectDef | `prerequisites` |

| 根状态 | exists | 可据此判断 |
| --- | --- | --- |
| `found` | true | 请求的类型和名称命中，`actualType` 和 `packageId` 给出实例类型全名与归属内容包。 |
| `missing` | false | 本次查询在支持的类型范围内未找到该名称。 |
| `typeMismatch` | false | 请求类型没有此 Def，其他受支持类型中命中同名 Def。 |
| `unsupportedType` | null | 输入类型超出表内范围。 |
| `ambiguousIdentity` | null | 运行时记录无法唯一确定所查身份。 |
| `insufficientSample` | null | 数据库或身份信息不足以确认本次结果。 |

根状态为 `found` 时再看每个请求字段的 `status`。成功字段标记 `ok`，`kind=type` 给出类全名，`reference` 给出单个 Def 的 `defType`、`defName`、`actualType`、`packageId`，`references` 给出同结构数组。业务断言应核对目标的类型及名称，例如 `InstallBionicArm.addsHediff` 指向 HediffDef，而 `BionicArm.spawnThingOnRemoved` 指向同名 ThingDef。查看数组成员可读该步结果摘要。

请求表外字段得到 `unauthorizedField`，请求已知但不属于该类型的字段得到 `fieldNotFound`。已初始化的空列表为 `ok` 和空数组。空引用、未注册引用或指向同名替身时记为 `unresolvedReference`，这个状态只说明本次未取得已解析的目标。注册记录冲突为 `ambiguousIdentity`。归属不明、列表未设值或超过 256 项均为 `insufficientSample`。同名异类可同时命中。要判断 XML 出错的位置、补丁作者或 DLL 指纹，需要单独取证。

核对可选包时，在各自就绪的启用、禁用 profile 中用同一类型与名称各读一次，分别断言 `found` 与 `missing`。还应保留两轮实际运行的 profile 和启动回执。没有就绪进程或请求失败时，沿 E01 的 `lastProven`、`blockedAt`、`cause` 查询外部阻塞；只有收到运行时回执才能断言 Def 状态。

### 核对两份原子快照属于哪次 Game（1.7）

`ReadDesignations`、`SnapshotScene`、`SnapshotPawnHealth`、`ReadHeldThings`、`SnapshotPawnAbilities`、`ReadPawnCapacity`、`ReadPowerNetwork`、`ReadGameConditions`、`ReadWorldPawnMembership`、`ReadResearch` 和 `ReadCountedResource` 的新样本带有同次采集的 `gameId` 和 `gameTick`。加载同一份存档会产生新的 `gameId`，即使地图、Pawn 和 tick 都与保存时相同。健康快照也可取自 Pawn 夹具结果的 `.health`。持有物快照保留原 `tick` 别名。

`AssertSnapshotDomain` 在 Controller 内核验本用例中两个独立采集的同类型结果。默认的 `strictSameGame` 要求相同实例、相同目标 ID 和按采集顺序不回退的时钟。同一 tick 内两次采样合法。地图快照用 `mapId`，健康和能力用 `pawnId`，持有物用 `anchorId`。场景精确实体和能力精确实例查询还核对各自的选择 ID。`ReadFactionRelation` 的同局样本按顺序核对 `fromId` 和 `toId`。

```xml
<SnapshotScene scope="map" category="pawn" result="before"/>
<SnapshotScene scope="map" category="pawn" mapId="$before.mapId" result="same"/>
<AssertSnapshotDomain before="$before" after="$same" result="sameGame"/>
<SaveScenario name="HarnessAutoTest_E02" captureReceipt="true" result="saved"/>
<StepTicks ticks="3"/>
<SnapshotScene scope="map" category="pawn" mapId="$before.mapId" result="later"/>
<LoadScenario name="HarnessAutoTest_E02" expectedReceipt="$saved.receipt" result="loaded"/>
<SnapshotScene scope="map" category="pawn" mapId="$before.mapId" result="restored"/>
<AssertSnapshotDomain before="$later" after="$restored" mode="verifiedReload" load="$loaded" result="rollback"/>
```

`verifiedReload` 要求同一用例中由保存回执验证过的**完整加载结果**。在加载前采集第一份样本，加载确认后按稳定 ID 重取第二份样本。第一份可早于保存，也可来自保存后的旧分支；后者允许第二份的 tick 较小。比较结果记录两个 Game、两个 tick、两次操作 ID 和采样阶段。读档后沿用旧样本、传入同名另一份存档的回执或修改已登记字段都会失败。缺失标识或来源记为 `insufficient`，证据矛盾记为 `mismatch`。可在步骤结果摘要中查看 `verdict` 和失败字段。

域核验只证明实例、目标和阶段。按地图实体计算差分时，还须检查两端地图、范围、类别和筛选条件一致、结果完整、行 ID 唯一。回执本身不能证明任何实体发生了业务变化。

### 按稳定 ID 比较地图实体（E03，1.7）

`DiffScene` 在 Controller 本地比较同一用例中先后取得的两份完整 `SnapshotScene scope="map"` 结果。必填 `before`、`after` 和 `result`。例如，要知道哪个工业组件堆刚进入某个区域，可在动作前后采同一范围，将唯一新增行的 ID 交给已有的精确观察。

```xml
<SnapshotScene scope="map" category="item" centerX="$cell.x" centerZ="$cell.z" radius="3" result="before"/>
<!-- 在此执行用例要验证的动作 -->
<SnapshotScene scope="map" category="item" mapId="$before.mapId"
               centerX="$cell.x" centerZ="$cell.z" radius="3" result="after"/>
<DiffScene before="$before" after="$after" defName="ComponentIndustrial"
           requireSingleAdded="true" result="delta"/>
<SnapshotScene scope="map" mapId="$before.mapId" entityId="$delta.singleAdded.entityId" result="found"/>
<AssertEquals actual="$found.firstEntity.entityId" expected="$delta.singleAdded.entityId"/>
```

两份样本须通过 E02 的 `strictSameGame` 核验，返回 `domain.verdict=verified`。同一 Game、同一 tick 内的两次独立采样可以比较。E03 只接受同局地图样本。跨档身份核验仍使用上一节的 `AssertSnapshotDomain mode="verifiedReload"` 和经回执确认的加载结果。

两端应使用相同的地图、采集类别、实体 ID 与派系筛选、中心格和半径。省略整个区域表示全图。指定区域时，中心与目标在 X、Z 两轴上的距离均须小于或等于半径。Controller 核对总数、返回数、各 Def 的计数、实体行、截断标记、行 ID 唯一性及行与筛选条件的一致性。同一 ID 在两个端点的 Def、实体类别和运行时类型须一致。任一端截断、缺少必要字段或身份冲突时，该步骤失败，无法得出精确增减数。

可选的 `defName` 按大小写精确匹配，`category` 可选 `pawn`、`building`、`item`，地图语义下的 `thing`、`all` 均涵盖采样中的全部地图实体。地图行用 `category` 区分物品（`item`）与其他 Thing。旧样本缺少该字段时证据不足。差分筛选作用于两份已核验的采样。要减少采集量，在两次 `SnapshotScene` 上指定相同的类别或区域。

| 结果字段 | 含义 |
| --- | --- |
| `addedIds`、`removedIds`、`retainedIds` | 后端点独有、前端点独有、两端共有的实体 ID，各组按 ID 排序（`StringComparer.Ordinal`）。对应计数为 `addedCount`、`removedCount`、`retainedCount`。 |
| `singleAdded` | 恰好新增一个 ID 时返回后端点的完整实体行，可读 `.entityId`、`.defName`、`.stackCount` 等。零个或多个新增时为 `null`。 |

输入 `requireSingleAdded` 默认关闭。设为 `true` 时，仅恰好新增一个 ID 才满足断言。集合已核实但唯一性断言失败时，报告保留差分计数和 `verdict=mismatch`。

同一 ID 的堆量变化归入保留集合，按行的 `stackCount` 核对数量。等量替换会同时产生新增和移除。进入范围、离开范围和创建、销毁都可能改变成员。要判断具体来源，还需看夹具、动作或业务回执。

[可运行 XML 示例](../../examples/testplans/scene-entity-diff.xml) 在暂停的测试地图生成两只同类野兔，先验证旧实体保留时唯一新增的 ID，再移除旧野兔，比较总数相等的两个端点，并用返回的 ID 重新查询新野兔。
