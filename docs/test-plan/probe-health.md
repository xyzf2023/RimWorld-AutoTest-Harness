# 探针、财富、信件、健康与能力

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

## 5. ReadProbe（M2.6-B）

```xml
<ReadProbe root="pawn" pawn="$pawn"
           path="Dead" policy="Core" result="dead" />
```

支持的根为 `pawn / thing / comp / game_component / world_component`。Validator 和游戏端都会校验参数组合、类型名、路径和策略 ID。[Probe 契约](../specs/PROBE_V1.md)

### 财富、信件与角色健康

| XML 步骤 | 输入和结果 |
| --- | --- |
| `ReadPlayerWealth` | 返回原版玩家总财富 `playerWealth`、逐家园明细 `maps` 和采样 tick。提供 `mapId` 时可直接用 `mapWealth` 断言该家园的财富。`forceRecount="true"` 请求原版立即重算。 |
| `ArrangePlayerWealth` / `RemovePlayerWealthFixture` | 在暂停的家园地图上指定 `mapId`、物资 `defName`、闭区间 `minWealth` / `maxWealth` 和放置矩形 `x,z,width,height`。上下限相同表示要求实测相等。成功返回前后读数、物资清单和 `fixtureId`。同一游戏内可用该 ID 撤回本次添加的物资。 |
| `CaptureLetterCursor` / `ReadReceivedLetters` | 读取两次取游标之间实际送达的信。可按信件 Def、标题、正文及原始任务或派系实例筛选。返回 `matches`、`count` 和两端游标。 |
| `PreparePawn` | 指定已加载的 `mapId`、`pawnKindDefName`，用 `factionId` 或 `factionDefName` 选派系，也可显式设置 `factionless="true"`。`hediffsJson` 可传入初始效果数组，每条指定 `defName`，可加 `bodyPartIndex` 和 `severity`。返回尚未入图的 `pawnId` 和 `health` 基线。 |
| `SpawnPreparedPawn` / `ReadPawnFixture` / `RemovePawnFixture` | 用 `mapId` 和 `pawn="$prepared"` 操作同一角色。暂停时入图，`lordMode="none"` 保持无编队，`new` 新建防守编队，`join` 按 `lordId` 加入同图同派系的夹具编队。可选 `x,z` 指定确切位置。用 `ReadPawnFixture` 查看阶段、实际地图和编队，推进时间沿用 `StepTicks`。 |
| `SnapshotPawnHealth` / `DiffPawnHealth` | 用 `pawn` 取快照，或把 `$prepared.health` 用作基线。可选 `mapId` 限定实际所在地图。对同一角色用 `before` 和 `after` 比较，返回按 Hediff 和身体部位区分的 `added`、`removed` 及数量。 |
| `AssertPawnHealth` / `CountLordHealth` | `evidence` 引用快照或差异，`scope` 可选 `current`、`added` 或 `removed`。用 `defNames` 筛选，`include/exclude` 检查指定集合，`minCount/maxCount` 检查次数，`uniqueBy` 可选 `def` 或 `part`。多个 Def 用逗号分隔，`part` 可取 `whole` 或零起始身体部位索引。按编队统计时传 `lordId` 和 `defNames`，读取 `matchedMemberCount`。 |

游戏内 C# 用例在主线程可直接调用 `PlayerWealthFixture`、`LetterObservation`、`PawnFixture`、`PawnHealthSnapshot`、`PawnHealthDiff` 和 `LordHealthCount`。财富、派系、效果集合及预期次数均由用例传入。

### 按任务与派系读取送达的信（E05，1.7）

`CaptureLetterCursor` 与 `ReadReceivedLetters` 对应原生工具 `rimautotest/capture_letter_cursor`、`rimautotest/read_received_letters`。先取起点 `after`，在触发来信后读取。可用另一次取得的 `through` 固定终点。区间按送达序号前开后闭，省略终点时读至本次调用。延迟信在实际送达时入列，关闭信件后仍可重读同一区间。游标和读取结果均带 `gameId`。读档后须在新的 Game 重新取游标。

可选的 `questId` 是当前 Game 中的非负 32 位任务 ID，与 `SnapshotQuests` 的标识相同。`factionId` 是派系的原版加载 ID，例如 `Faction_1`，后缀使用无前导零的非负 32 位整数。提供两者时，只有同一封信同时关联这两个实例才命中。原有的 `letterDef`、`title`、`body` 也可联合筛选，后两项使用送达时的显示文本做精确比较。

XML 可填当前场景已知的 ID 字面量。使用变量时，任务 ID 可取自同局按 ID 读取且实际命中该任务的快照，也可取任务差分中的唯一项，例如 `$delta.singleAdded.questId`。派系 ID 可取同局角色健康快照的 `$health.factionId` 或夹具内的 `$prepared.health.factionId`。Controller 会核对引用来源与游标的 Game，跨档沿用的变量会报错。区间顶层的 `questId` 和 `factionId` 回显本次筛选条件，省略的条件为 `null`。

每条 `matches` 记录保留 `sequence`、`ticksGame`、`letterId`、`letterDef`、`title`、`body`。送达时分别采集选择信的原版任务引用 `ChoiceLetter.quest` 和信件的原版派系引用 `Letter.relatedFaction`，各自给出状态与 ID。

| `questState` / `factionState` | 对应的 `questId` / `factionId` 及筛选行为 |
| --- | --- |
| `present` | 可核实该引用属于当前 Game，在对应管理器中唯一且指向同一实例。行中保存当时的 ID，可按该 ID 精确匹配。 |
| `none` | 已读取原版引用字段，值为空，相应 ID 为 `null`。普通选择信的任务字段为空时，按指定任务筛选可确切排除这封信。 |
| `unobservable` | 无法读取该关联或确认其身份，例如信型未提供原版任务字段、引用来自另一 Game 或 ID 有歧义。该维度没有可供匹配的 ID。 |

未提供关联筛选时可查看三种状态。对指定的筛选条件，只要已有证据排除某一项，整封信便可排除。若某行仍可能命中，但所需关联不可判或所需正文不可读，读取会报告证据不足。游标错域或区间历史已丢失也会报错。完整区间内所有行均可排除时，`count=0` 可用于精确断言。同名任务、同名派系或同 tick 的相同文案均以各封信实际携带的引用区分。

```xml
<CaptureLetterCursor result="start" />
<!-- 此处由测试包触发来信。delta 和 health 来自同一局的任务差分与角色健康快照。 -->
<ReadReceivedLetters after="$start" questId="$delta.singleAdded.questId"
                     factionId="$health.factionId" result="letters" />
<AssertEquals actual="$letters.count" expected="1" />
```

原版标准任务邀请携带任务引用，派系引用为空。完整示例使用另行准备的两封同文延迟信，每封都带任务和派系引用。它核对送达前为零、单筛目标派系为一、指定任务与派系组合为一，以及交叉组合为零。所需场景输入列在 XML 顶部。[通用 XML 示例](../../examples/testplans/letter-associations.xml)

历史按当前 Game、信件栈与送达钩子的安装状态分隔。卸载钩子会使读取失败，重新安装后须重新取游标。超出缓存上限而丢失本次区间内的记录时，读取也会失败。

### 按实例读取 Hediff

`SnapshotPawnHealth` 默认只取原聚合。设置 `includeInstances="true"` 后，`instances` 保留同 Def、同部位的每个实例。`ReadHediffInstances` 从这一份快照按可选的 `defName`、`part`（`whole` 或身体部位索引）和 `hediffId` 精确筛选，返回 `matches`、`count` 和 `state`。状态为 `unique` 时，`single` 提供 Pawn ID、Hediff ID、Def、部位、实际 `severity`、`gameTick` 和计时字段。多项为 `multiple`，零项为 `missing`。`requireUnique="true"` 要求恰好一项，遇到歧义会列出命中的实例 ID。

以下片段假设计划已绑定目标角色和效果 Def。第二次采样时沿用首次读到的实例 ID，可以检出效果被同 Def 的新实例替换。

```xml
<SnapshotPawnHealth pawn="$target" includeInstances="true" result="before" />
<ReadHediffInstances evidence="$before" defName="$effectDef" part="whole" requireUnique="true" result="first" />
<!-- 在此执行用例操作，再按原实例取证 -->
<SnapshotPawnHealth pawn="$target" includeInstances="true" result="after" />
<ReadHediffInstances evidence="$after" hediffId="$first.single.hediffId" requireUnique="true" result="current" />
<AssertEquals actual="$current.single.severity" expected="0.75" />
<AssertHediffRemainingTicks selection="$current" min="295" max="300" />
<DiffPawnHealth before="$before" after="$after" result="delta" />
```

`timerType` 记录实际消失组件类型，`totalTicks` 和 `remainingTicks` 直接读取该组件的 `disappearsAfterTicks` 和 `ticksToDisappear`。有组件时保留零值；无组件时 `hasDisappearTimer=false`，三个字段均为空。验证移除时用前一份快照的 ID 在同一 Pawn 的后一份快照查询，省略 `requireUnique` 并断言 `state="missing"`。旧快照未采集明细、Pawn 无法定位、明细截断均会使实例读取失败。明细和聚合分别受 `maxEntries` 限制，原聚合仍按 Def 与部位的组合数限量。

两份完整快照都带明细时，`DiffPawnHealth` 额外给出 `instanceChanges.added/removed/retained`。保留的实例给出 `before`、`after`、严重度差和剩余 tick 差；计时不适用时，剩余 tick 差为空。XML 默认核验同局，跨档使用 `mode="verifiedReload" load="$loaded"`。要按旧语义比较既有记录，可指定 `mode="recordedValues"`，此时 `domain.identityVerified=false`。单独调用原生 `rimautotest/diff_pawn_health` 比对传入 JSON 时，`comparisonBasis=matchingGameFields` 只表明输入的身份及时序字段匹配。需要本用例的采样来源与可信读档证明时应走上述 XML 路径。

### N12 按 PawnCapacityDef 读取身体能力值（1.7）

`ReadPawnCapacity` 用 `pawn` 指定稳定 Pawn ID 或已有 Pawn 引用，用 `capacityDef` 指定已注册的 `PawnCapacityDef` 名称，如 `Consciousness` 或 `Moving`。可选的 `mapId` 限定 Pawn 的持有地图。原生工具为 `rimautotest/read_pawn_capacity`，对应参数为 `pawnId`、`capacityDef` 和可选的 `mapId`。

成功结果中，`state="observed"`，`source="PawnCapacitiesHandler.GetLevel"`，`level` 是游戏健康系统返回的有限数值。`1` 表示 100%，能力可以超过 1。结果同时给出 `dead`、`pawnId`、实际的 `mapId`（离图可为空）、`capacityDef`、`gameId` 和 `gameTick`。在身体适用且读取成功时，死亡 Pawn 的值为 0。存活 Pawn 也可能具有有效的 0，例如无法清醒时的移动能力。调用原版求值入口可能填充游戏的能力缓存。

未知 Def 返回 `missingDef`，身体不支持该能力返回 `notApplicable`。Pawn 无法唯一定位、地图不符、采样期间 Game 或 tick 改变、求值重入或异常等情况返回 `insufficient`。这些原生失败回包带诊断且没有 `level`，对应 XML 步骤失败。对成功样本可用 E06 的 `AssertNumberInRange` 比较闭区间。用 `AssertSnapshotDomain` 比较两份能力样本时还会核对 Pawn、地图和能力 Def。

```xml
<SnapshotPawnHealth pawn="$target" result="health" />
<ReadPawnCapacity pawn="$health.pawnId" mapId="$health.mapId" capacityDef="Moving" result="moving" />
<AssertFalse value="$moving.dead" />
<AssertNumberInRange actual="$moving.level" min="0.50" max="0.80" />
```

此区间由具体场景的预期决定。验证同一伤势对移动的影响时，保留伤前、伤后的健康和能力样本，分别核对采样身份与实际数值。归因到某个效果、基因或 MOD 还需要控制其他影响源。Core 可观察普通意识与移动，基因场景需要启用 Biotech。完整示例采用健康成人的预期端点。[通用 XML 示例](../../examples/testplans/pawn-capacity.xml)

### 自有 Ability 实例与冷却

`SnapshotPawnAbilities` 每次按 `pawn` 的稳定 ID 在当前 Game 重新找角色。可选 `mapId` 限定所在地图，`defName` 和 `abilityId` 按精确值共同筛选。原生工具名为 `rimautotest/snapshot_pawn_abilities`，角色参数名为 `pawnId`。游戏端主线程也可调用 `PawnAbilitySnapshot.Capture(pawnId, mapId, defName, limit, abilityId)`。

`instances` 的每行包含稳定 ID、Def、来源、自身冷却标志、实际总时长、剩余 tick 和保存的截止 tick。所有行共用快照的 `pawnId`、`mapId` 和 `gameTick`。原始截止 tick 在冷却结束后仍可能保留，判断当前是否冷却应同时读 `inCooldown`。以下片段使用同 Def 的全部实例检查跨档，存档字节、新 Game 与首样 tick 由存读档步骤另行核实。

```xml
<SnapshotPawnAbilities pawn="$pawn" mapId="$map" defName="$skillDef" result="before" />
<AssertEquals actual="$before.state" expected="owned" />
<AssertTrue value="$before.singleOwned.inCooldown" />
<!-- 在此执行测试包的存读档操作 -->
<SnapshotPawnAbilities pawn="$before.pawnId" mapId="$before.mapId" defName="$before.defName" result="after" />
<AssertEquals actual="$after.state" expected="owned" />
<AssertEquals actual="$after.singleOwned.abilityId" expected="$before.singleOwned.abilityId" />
<AssertEquals actual="$after.singleOwned.cooldownEndTick" expected="$before.singleOwned.cooldownEndTick" />
```

| `state` | 含义 |
| --- | --- |
| `owned` / `multipleOwned` | 自有列表命中一项或多项。恰有一项时可用 `singleOwned`。使用 Def 筛选可以发现同 Def 的不同实例。 |
| `temporaryOnly` | 自有列表零项，有效可见缓存有同条件实例，行的 `source` 为 `temporary`。同时存在两种来源时保留两类行，自有项的 `source` 为 `owned`。 |
| `missing` | tracker 存在，两类来源均完整且匹配数为零。 |
| `noTracker` | Pawn 已定位，能力 tracker 不存在。 |
| `unknown` | 样本不足以确定所问状态。核查 `issue`、`truncated` 以及可核实的计数。 |

临时来源按游戏已生成的有效缓存取证。可见实例仍可能正在冷却。缓存失效时 `complete=false`、`temporaryCount=null`，仍可使用已核实的自有实例。固定字段不可读时对应冷却值为空。重复或无效 ID、归属冲突均有诊断。上限 `limit`（默认 128，范围 1–1024）限制筛选后的两类行总数，超过时保留部分行并标记 `truncated=true`。完整列表断言应先检查 `complete`，缺失断言应检查 `state="missing"`。找不到 Pawn、Pawn ID 有歧义或地图限定不符时，步骤直接失败。
