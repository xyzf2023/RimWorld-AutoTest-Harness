# 电网、世界名册、科研、账单与地图状态

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

### 按实体锚点读取电网（N05，1.7）

`ReadPowerNetwork` 和原生工具 `rimautotest/read_power_network` 接受已加载地图的规范 `mapId`、该地图上实体的稳定 `anchorThingId` 以及可选的 `limit`（默认 128，范围 1–1024）。每次读取都重新定位锚点，采样包含当前 `gameId`、`gameTick`、`mapId` 和 `anchorThingId`。先核对 `status`，再解释数值。

| `status` | 观察结果 |
| --- | --- |
| `connected` | 锚点所属电网已登记。`members` 按 `thingId` 排序；`totalCount` 是实际实体总数，超出上限时 `truncated=true`。 |
| `disconnected` | 地图上找到了带电力组件的锚点，组件当前没有所属电网。网络读数为 `null`。 |
| `rebuildPending` | 地图有待处理的电网更新，`pendingActionCount` 给出数量。待原版处理后重新采样。 |
| `unobservable` | 锚点缺少电力组件，或管理器、更新队列等数据不可读。无法读取队列时 `pendingActionCount=null`。 |

后三种状态的 `members` 为空，`totalCount` 和网络测量值为 `null`，`complete=false`。地图或锚点找不到、实体身份有歧义、组件指向的电网与管理器登记矛盾时，读取失败。XML 的 `result` 必填，用于后续步骤引用本次样本。

每个成员以实体的 `thingId` 和 `defName` 标识。`transmitter` 与 `connector` 标出该实体在本次网络登记中的角色。负载或发电组件记录开关 `powerOn` 和带符号的功率 `powerOutputWatts`（`W`）；电池记录实际 `batteryStoredEnergy`、容量 `batteryCapacity`（`Wd`，瓦日）以及 EMP 状态 `batteryStunnedByEMP`。角色不适用的读数为 `null`。

网络的 `netEnergyGainPerTick` 直接取原版每 tick 净量，单位见 `energyRateUnit`（`Wd/tick`）。`hasPowerSource` 是原版建网时的电源标志，反映传输成员中是否有电池或配置为发电的设备。`hasActivePowerSource` 在此基础上检查传输成员中是否有未受 EMP 且有储能的电池，或当前输出为正的设备。某台负载是否处于供电开启状态，查看其 `powerOn`。

`batteryCount` 统计网内电池，`storedEnergy` 是原版可用储能汇总（`energyUnit="Wd"`），受 EMP 的电池在汇总中贡献 0，其成员行仍保留电池实际储能。在已连接、可读的网络上，净量或储能可为数值 0。解释供电或作 E06 数值断言前，可用 `<AssertFalse value="$a.unlimitedPower" />` 排除调试无限供电。

`AssertPowerNetworkRelation` 接受本用例从两个不同锚点读取的完整、已连接样本，要求 `gameId`、`mapId`、`gameTick` 相同。`relation="same"` 核对两个成员 ID 集合相等，`relation="separate"` 核对两集合无交集。集合部分重叠、端点截断、跨地图或采样 tick 不同均不能证明这两种关系。比较接线前后的变化时，在动作前暂停并读取 A、B，断言 `separate`；接线并等原版处理完毕后再次暂停，从原 A、B 各读一次，断言 `same`。断线分网按相反顺序核对。两轮的锚点沿用同一组实体 ID，换成同 Def 的另一节电池会留下不同的成员 ID。

同一锚点的前后快照可用 `AssertSnapshotDomain` 核对 `mapId` 和 `anchorThingId`。同一局使用默认的 `strictSameGame`；读档后依稳定 ID 重取样本，使用 `verifiedReload` 和经回执确认的加载结果。该步骤验证采样身份，拓扑由每一轮的双锚点关系断言核对。

通用示例在预先布置的存档中读取两节电池和一段电线，核对同网与分网。A 网没有发电机和负载，采样净量为 `0 Wd/tick`，仍有 `[390, 410] Wd` 储能；B 网的储能独立核对为 `[190, 210] Wd`。三个区间均用 E06 验证。地图和锚点 ID 的替换位置见示例注释。[电网示例](../../examples/testplans/power-network.xml)

### 按已知 Pawn 身份核对世界名册（N06，1.7）

`ReadWorldPawnMembership` 读取当前世界名册。必填的 `pawnId` 是原版 Pawn 的稳定加载 ID（如 `Thing_Human42`），可以取自已有快照的 `.pawnId`。XML 使用 `result` 接收结果。原生工具 `rimautotest/read_world_pawn_membership` 使用相同的身份参数。单次读取可省略 `expectedGameId`；复查同局的既有目标时，传入原样本的 `.gameId`，实例不符会拒绝读取。

| `membership` | `contains` | 解释 |
| --- | --- | --- |
| `present` | `true` | 在完整名册中找到唯一目标。`group` 给出实际登记组 `alive`（活跃）、`mothballed`（封存）或 `dead`（死亡）。 |
| `absent` | `false` | 三组均已核对，目标未登记。若只在地图上找到同一 ID，仍返回该 Pawn 的实际 `dead`、`spawned`。两处均未找到时，这两项为 `null`。此结果只证明采样时未登记，无法单独证明被丢弃或销毁。 |
| `unknown` | `null` | 数据源缺失、身份冲突或扫描截断。`complete=false`，`group`、`dead`、`spawned` 均为 `null`，`reason` 说明原因。 |

读取覆盖三个世界登记组与全部已加载地图的已生成 Pawn。地图记录用于核实身份和状态，同一对象同时出现只算一个人。不同引用使用相同目标 ID，或同一目标登记在多个世界组，都会得到 `unknown`。商队成员关系另查持有者。读取不触发世界 Pawn 回收。

`scanLimit` 为每次最多检查的 65,536 条登记。`scannedCount` 包含已检查的地图记录，同一对象可以贡献多条登记。超过预算即标记 `truncated=true`，即使前段已经找到目标。恰好触及预算仍可完整判定。完整空名册返回 `complete=true`、`truncated=false`。

`gameId` 标识本次 Game 实例，`worldId` 是世界名，`gameTick` 是读数时刻。比较同局入图、离图前后可用 `AssertSnapshotDomain` 核对这两次采样的 Game、世界、目标和时序。读档后应在新 Game 按原 ID 重新采样，再用 `mode="verifiedReload" load="$loaded"` 传入本用例经保存回执验证的加载结果，然后断言名册状态。世界名和 Pawn ID 相同的两份样本仍需该回执才能跨 Game 比较。[已死 Pawn 的同局复查示例](../../examples/testplans/world-pawn-membership.xml)

### 按科研项目读取点数与完成状态（N07，1.7）

`ReadResearch` 查询当前 Game 的普通科研项目。必填的 `projectDef` 是运行时 `ResearchProjectDef` 的精确、区分大小写的 `defName`，可直接引用 `ReadLoadedDef` 查到的名称。XML 使用 `result` 接收样本。同局复查可传入上一份样本的 `expectedGameId="$before.gameId"`。原生工具 `rimautotest/read_research` 接受同名参数。

成功样本的 `state="observed"`，`gameId` 和 `gameTick` 标明采样实例与时刻。`isCurrent` 表示普通科研槽在采样时选中了所查项目。`source="ResearchManager.progress"` 指向本局科研管理器的进度字典，`recorded` 表示该项目在字典中有键。`progress` 为累计科研点，`baseCost` 为完成所需点数，两者单位均为 `researchPoints`。

| 所查普通项目的状态 | `recorded` | `progress` | `finished` |
|---|---|---|---|
| 尚无进度记录 | `false` | 0，反复读取也不会创建键 | `false` |
| 已记录零点 | `true` | 0 | `false` |
| 部分完成 | `true` | 大于 0 且小于 `baseCost` | `false` |
| 已完成 | `true` | 等于 `baseCost` | `true` |

验证选中 A 后改选 B 时，可再次按 A 的 `projectDef` 采样，分别断言 `isCurrent=false` 和 A 的点数。点数用 E06 的 `AssertNumberInRange` 检查闭区间。要验证一次业务动作使 A 完成，核验动作前后样本属于同一个项目，再分别断言 `finished=false` 和 `finished=true`。科研窗口的标题、经过的 tick 数以及之前的选中状态都无法证明这次变化。[改选后复查部分进度的 XML 示例](../../examples/testplans/research.xml)

用 `AssertSnapshotDomain` 核对同局两次独立采样。读档后应在新 Game 按原 `projectDef` 重取样本，再以 `mode="verifiedReload" load="$loaded"` 传入本用例由保存回执验证的完整加载结果。若恢复的是更早的进度，按该存档的预期点数断言，恢复后的点数可以减小。

原生工具在项目 Def 缺失时返回 `state="missingDef"`。知识型项目、需要科技蓝图或普通成本为零的项目返回 `unsupportedProject`。Game 身份不符、无法取样、点数越界或数值非有限等情况返回 `insufficient`。这些结果带有 `success=false` 和 `error`，XML 读取步骤失败。

<a id="n13"></a>
### 按工作台读取有序账单（N13，1.7）

`ReadBills` 在同一个 Game 和 tick，以规范的地图加载 ID（如 `Map_17`）和已入图工作台的 Thing 加载 ID 重新定位 `BillStack`。XML 必填 `mapId`、`giverId` 和 `result`。原生入口 `rimautotest/read_bills` 接受同名的范围参数。可选 `limit` 默认为 128，范围为 1–1024。

| 字段 | 读数 |
| --- | --- |
| `gameId`、`gameTick`、`mapId`、`giverId` | 采样时的 Game 实例、时刻、地图和工作台。 |
| `totalCount`、`complete`、`truncated` | 整栈行数与本次返回的覆盖范围。空栈为完整的零行。超过限量时只返回原序前缀；重复 ID 即使在前缀之外也会使读取失败。 |
| `bills[].index`、`billId`、`recipe`、`suspended` | 从 0 开始的位置、该单据的原版加载 ID、配方 Def 名和暂停标志。重排后按 ID 跟随实例。删单再按同一配方新建时，ID 会改变。 |
| `repeatMode`、`repeatCount` | 生产单返回模式 Def 名。仅 `RepeatCount` 有有限余次，已耗尽时为整数 0。`Forever`、`TargetCount` 等模式的余次为 `null`。非生产单的两个字段均为 `null`。 |

`SelectBill actual="$snapshot" index="0" result="row"` 在 Controller 选取已核验的完整快照行。索引越界、截断快照和缺少来源的对象均会失败。验证单次制作时，可先记下两张同配方单的 ID 和次数，用 `AssertPawnJobEvent` 返回的 `$match.event.job.billId` 对齐实际作业，再读同一工作台并检查两行。无可识别的作业账单引用时，新版 N01 回执的 `billId` 为 `null`。

同局比较先用 `AssertSnapshotDomain` 核对 Game、地图、工作台和时序。读档后用原地图和工作台 ID 重新采样，以 `mode="verifiedReload"` 和本用例核验过的加载回执确认来源，再逐行比较 ID、位置和余次。示例使用暂停的专用存档和两张有限次数的同配方单，运行前需替换其中的地图和工作台 ID。[存读档示例](../../examples/testplans/bills.xml)

<a id="n15"></a>
### 按地图读取资源栏计数（N15，1.7）

`ReadCountedResource` 读取已加载地图上指定物资的资源栏缓存。XML 必填 `mapId`、`thingDef` 和 `result`，原生工具 `rimautotest/read_counted_resource` 接受前两个参数。地图使用规范加载 ID（如 `Map_17`），物资使用区分大小写的 ThingDef 名称（如 `Steel`）。每次调用都重新定位地图。地图缺失、已卸载或身份冲突会使读取失败。

| `state` | `count` | `source` | 读数含义 |
| --- | --- | --- | --- |
| `recorded` | 非负整数 | `ResourceCounter.AllCountedAmounts` | 缓存已有该 Def 的键。值为 0 表示已记录零。 |
| `cacheUnknown` | `null` | `ResourceCounter.AllCountedAmounts` | 该 Def 可计数，地图计数器、字典或目标键尚不可用。 |
| `notCounted` | `null` | `ThingDef.CountAsResource` | 找到了该 Def，原版规则将它排除在资源栏外。 |
| `unknownDef` | `null` | `DefDatabase<ThingDef>` | 运行时没有这个精确名称的 ThingDef。 |

`gameId` 和 `gameTick` 记录读取时的 Game 和 tick。原版可在初始化时预置零，刷新时对储区内符合条件的每一堆累加件数。刚搬走一堆、物品刚失鲜时，读到的值可能仍是上次记录。采样不会补键或刷新计数。用已有 `StepTicks` 推进测试场景，复读后用 `AssertSnapshotDomain` 核对两次采样的 Game、地图、物资和时序。

核对固定区域的两堆钢时，用完整 `SnapshotScene` 的 `countsByDef.Steel` 验证实体数 2；在地图仅有这两堆钢计入资源栏、每堆分别为 3 和 7 的条件下，刷新后断言 `state=recorded` 和 `count=10`。指定持有槽中的数量另由 `ReadHeldThings` 的成员行核对。资源栏始终以整张地图为范围。[资源栏示例](../../examples/testplans/counted-resource.xml)

<a id="e07"></a>
### 按格读取气体密度（E07，1.7）

`ReadGasDensity` 读取指定地图上一种气体的实际密度。XML 必填 `mapId`（如 `Map_17`）、`gasType`、起点 `x`、`z` 和结果变量 `result`。可选 `width`、`height` 各默认为 1；矩形从起点向坐标增大的方向延伸，须完全在图内，最多 4096 格。原生入口 `rimworld/get_cells_info` 显式收到 `gasType` 时用同名参数读取气体；省略时沿用当前地图的普通格查询。

| `state` | `cells` | 顶层 `density` |
| --- | --- | --- |
| `sampled` | 矩形每格一行，含 `x`、`z` 和 0–255 整数 `density`。0 表示采样时该格确实没有所查气体。 | 单格为该格密度，多格为 `null`。 |
| `dlcUnavailable` | 空数组。`requiredDlc` 给出需要启用的 DLC。 | `null`。 |

气体名称区分大小写。`BlindSmoke`、`RotStink` 的 `requiredDlc` 为 `null`，`ToxGas` 需要 `Biotech`，`DeadlifeDust` 需要 `Anomaly`。成功回执保留原版读数来源 `GasGrid.DensityAt`、`gameId`、`gameTick`、地图、气体和实际查询矩形。计划会拒绝未知气体、无法定位的地图、越界矩形，以及截断、缺格或重复坐标的采样回执。

比较同一时刻的不同气体或相邻格时，先暂停，再核对各次采样的 `gameId` 和 `gameTick`。示例在同一格检查烟雾 181 和腐臭气体 67，在相邻格检查烟雾 0，并保留 2 × 2 的逐格回执。验证消退时，可在业务动作后推进到约定 tick，再对同图同格的两种气体分别采样，核对一种降至零、另一种仍大于零。自然扩散、消退和模组的实际触发留待各自版本实机验证。[暂停地图的 XML 示例](../../examples/testplans/gas-density.xml)

### 按地图读取游戏条件（N09，1.7）

`ReadGameConditions` 和原生工具 `rimautotest/read_game_conditions` 在同一游戏 tick 读取本图及其世界父管理器的登记表。XML 必须提供已加载地图的规范 `mapId`（如 `Map_1`）和结果变量 `result`。可按精确、区分大小写的 `defName` 筛选。`limit` 默认为 128，可用范围为 1–1024。返回的 `gameId` 标识本次 Game 实例，`worldId` 沿用环境接口里的世界名，`gameTick` 为实际采样时刻。

| 每条登记的字段 | 如何解读 |
| --- | --- |
| `conditionId`、`defName` | 原版实例的存读档 ID 与 Def 名称。同名实例各占一行。 |
| `source`、`sourceMapId` | `map` 表示由目标地图直接登记，附该图 ID。`world` 表示由世界父管理器登记，来源地图为 `null`。另一张地图的局部条件只在读取那张图时可见。 |
| `appliesToMap` | 原版逐实例判断的地图适用性。`true` 表示适用于所查地图，`false` 表示该图被排除，`null` 表示只能证实登记。具体负载是否断电还需核对电网和其他条件。 |
| `startTick`、`permanent`、`durationTicks`、`remainingTicks` | 有限条件返回原版时长与剩余 tick，登记尚在时剩余值可以为零或负数。永久条件的两项时长均为 `null`。判断某实例退出需在可比较的完整样本里核对其 ID。 |
| `questId` | 原版条件引用的任务整数 ID，可与任务读口对照。没有任务引用时返回 `null`。 |

`totalCount` 是两级管理器中命中 Def 的登记总数，含被地图排除的候选。超过上限时 `truncated=true`、`complete=false`。两级登记表都已核实且匹配数为零时，得到完整空表。错图、管理器或登记表缺失、实例身份冲突、采样期间切换 Game 或 tick 都会使读取失败。

`AssertGameCondition` 在本用例读取的完整样本上核对 `expectedCount`。可按固定的 `conditionId`、`source`、`appliesToMap` 和 `permanent` 筛选。按地图适用性精确计数时，只要相关候选的范围未知，断言就会报告证据不足。唯一匹配时可从结果的 `.entry` 读取该实例。在后续采样中传 `instanceFrom` 引用之前的完整断言结果，Controller 会校验来源、两端的采样范围和实例 ID。`conditionId` 与 `instanceFrom` 二选一，也可以都省略。

```xml
<ReadGameConditions mapId="Map_1" defName="SolarFlare" result="before" />
<AssertGameCondition sample="$before" source="map" expectedCount="1" result="local" />
<ReadGameConditions mapId="$before.mapId" defName="SolarFlare" result="after" />
<AssertGameCondition sample="$after" instanceFrom="$local" expectedCount="1" />
```

跨读档比较时，重新读取相同世界、地图和 Def 选择范围。用 `instanceFrom="$local" load="$loaded"` 引用原实例和本用例经回执核验的加载结果，再核对匹配项的来源、任务和期限。比较两个完整样本的采样身份也可使用 `AssertSnapshotDomain` 的 `verifiedReload` 模式。[游戏条件示例](../../examples/testplans/game-conditions.xml)

### 观察 Lord 成员归属变化（1.7）

在可能改变归属的动作**之前**调用 `BeginLordMembership`。传已加载地图的稳定 `mapId`，再选一个 `lordId` 跟踪该队所有成员，或选一个 `pawnId` 跟踪该 Pawn 在该图的编队变化。原生工具分别是 `rimautotest/begin_lord_membership`、`rimautotest/read_lord_membership`、`rimautotest/end_lord_membership`。后两者仅接受同一活动订阅之前签发的完整 `cursor` 对象。

```xml
<Arrange>
  <BeginLordMembership mapId="Map_7" pawnId="Pawn_21" result="watch"/>
</Arrange>
<Act>
  <!-- 在此执行用例动作 -->
  <ReadLordMembership cursor="$watch.cursor" result="observed"/>
</Act>
<Assert>
  <AssertEquals actual="$observed.endpoint.gameId" expected="$watch.baseline.gameId"/>
</Assert>
<Cleanup>
  <EndLordMembership cursor="$watch.cursor" result="final"/>
</Cleanup>
```

`baseline.members` 是订阅时核对过的 `{lordId,pawnId}` 归属，`endpoint.members` 是读取时的归属。`events` 只包含输入游标之后、返回游标及以前的成员变动。按 `gameTick` 和 `sequence` 可还原同 tick 的先后。每条记录带 `kind`（`joined` 或 `left`）、地图、Lord 和 Pawn 的 ID。回调能提供的离队原因、当时所在地图、格子和 toil 分别见 `reason`、`pawnMapId`、`position` 和 `toil`；缺值为 `null`。续读可传 `$observed.cursor`。示例在 Cleanup 用原始游标结束订阅，最终区间覆盖开始到结束，Act 失败时也能释放订阅。

每个 Game 最多同时观察 16 个目标，每个订阅最多保留 256 条事件。`beforeBaselineKnown=false` 表示开始前的历史未知。`count=0` 只证明完整区间内没有观察到所选目标的成员变动。覆盖丢失时看 `samplingGap`，历史截断时看 `truncated`。两者都会令 `complete=false`、`count=null`，XML 步骤报 ERROR 并在 `resultSummary` 保留可用事件与 `issue`。读档、订阅结束或游标过期后重新开始观察。指定出口、指挥官身份、转队目的和后续排程由业务用例结合事件核验。
