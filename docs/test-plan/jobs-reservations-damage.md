# 作业、预订与伤害观察

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

### 按 Pawn 观察作业实例与结局（N01，1.7）

在下令或推进时间前调用 `BeginPawnJobs`，传入 `pawnId`，可用 `mapId` 核对开始观察时 Pawn 所在地图。返回的 `baseline.job` 是当时占据当前作业槽的实例，空值表示空闲。`ReadPawnJobs` 和 `EndPawnJobs` 都接受本次订阅签发的游标。传开始游标读取自基线起的区间，传上一次读取的游标续读，End 读取后释放订阅。原生工具为 `rimautotest/begin_pawn_jobs`、`rimautotest/read_pawn_jobs`、`rimautotest/end_pawn_jobs`。

`events` 按 `sequence` 排列，同一 tick 可有多次变动。每行附当时的 `jobId`、`jobDef` 和 `targetA/B/C`，位于行内的 `job` 对象。Thing 用稳定 ID，格子用地图 ID 和 x、z。先用 `AssertPawnJobEvent kind="started"` 选出唯一匹配的实例，再用它返回的 `jobId` 核对 `kind="ended"` 和预期 `outcome`。目标可能在作业期间变化，要求在特定目标上完成时，结束断言也需指定目标。

同 Def、同目标的多条开始记录可用 `sequence` 精确选择。引用 `$assigned.jobId` 断言结束时，会核对同一 Game、Pawn、订阅和这一次进入当前槽的顺序。挂起后重入的作业可沿用编号，每次进入各有自己的退出。若订阅开始时作业已经在执行，用 `$start.baseline.job.jobId` 关联本次观察到的首次退出。直接写数字则在指定区间内按实例编号匹配，仍要求唯一命中。

| 观察结果 | 证据 |
|---|---|
| `succeeded` | 该实例实际退出，原版条件为 `Succeeded`。 |
| `interrupted` / `failed` | 退出行带原版的中断或失败条件，包含已获配作业随后被判为 `QueuedNoLongerValid` 的情形。 |
| `replaced` / `unknown` | 直接覆盖为另一实例，或已观察到退出但没有可证的结束条件。后来接到同 Def 作业不能补充前一个实例的原因。 |
| `complete=false` | `samplingGap` 或 `truncated` 表示覆盖不足，`count=null`，XML 步骤报告 ERROR。 |

每个 Game 同时最多 16 个订阅，每个订阅保留最近 256 条事件。完整区间的零行只说明所选 Pawn 的当前作业槽没有变动。队列候选被拒且未获配时，没有可以断言成功的实例。订阅前的历史未知，读档后先核对加载回执并重新订阅。原有 `ObservePawnJob` 和 `PawnJobState` 可继续读取或等待当前作业 Def。

[通用 XML 计划](../../examples/testplans/pawn-jobs.xml) 使用已有的移动命令产生 Goto 作业，并在开始与结束两处核对目标地图和格子。移动命令依赖菜单，需要有渲染的测试会话。

### 按地图目标读取实际预订者（N02，1.7）

`ReadReservations` 读取指定地图的普通预订表。每条登记行将一个目标关联到实际持有预订的 Pawn 和作业实例。工作分配时的 `CanReserve` 检查能否取得预订，`CanReach` 检查能否到达。两者都不能作为已登记的证据。N02 的范围限于普通预订，不含物理交互预订。

XML 和原生工具 `rimautotest/read_reservations` 使用相同的查询参数。XML 另需 `result` 来保存端点。

| 参数 | 选择范围 |
|---|---|
| `mapId` | 必填，使用已加载地图的稳定 ID，例如 `Map_7`。同坐标在不同地图上分别查询。 |
| `thingId` 或 `x`、`z` | 二选一。前者按地图上的实体 ID 查，区分同格不同物体。后者按这张地图上的格子查。实体的锚点格可以另有独立的预订。 |
| `layer` | 省略时取全部层。`@default` 只取原版空层。其他值须为已加载的预订层 Def 名。 |
| `limit` | 最多返回的行数，默认 128，范围 1 至 1024。 |

端点提供采样时的 `gameId`、`gameTick`、`mapId`、`target`、层过滤和上限。`target` 沿用 N01 的 Thing 或格子表示。过滤后的登记总数为 `totalCount`。每条 `entries` 行有 `claimantId`（稳定 Pawn ID）、`jobId`（原版作业实例编号）、`jobDef`、实际层 `layer`、登记的 `stackCount` 和 `maxPawns`。数量字段保留原版整数，包括 `stackCount=-1`。从游戏读取预订无需开启 N01。

`AssertReservation` 接收本用例 `ReadReservations` 生成的完整端点，按可选的 `claimantId`、`jobId`、`stackCount`、`maxPawns` 同时筛选，并要求匹配行数等于 `expectedCount`（0 至 1024）。可用 `result` 保存 `passed`、`matchedCount` 和首个匹配行 `first`，零行时 `first=null`。

不加筛选的零行断言涵盖本次查询的目标和层。超过上限时 `truncated=true`、`complete=false`，该端点不能用于归属或零行断言。地图缺失、Thing 不在指定地图、格子越界、层名未知或登记无法读取时，读取失败。

以下片段适用于两名工人交接同一工作台的场景。先确认甲持有且乙未持有，等场景推进到交接后，再在相同目标和层上重读。`$held.first.jobId` 来自先前的唯一匹配行，用它限定甲的原作业，允许该目标仍有其他有效预订。

```xml
<ReadReservations mapId="$bench.mapId" thingId="$bench.firstEntity.entityId" layer="@default" result="before" />
<AssertReservation actual="$before" claimantId="$a.pawnId" expectedCount="1" result="held" />
<AssertReservation actual="$before" claimantId="$b.pawnId" expectedCount="0" />
<!-- 由业务场景推进至预期交接时点。 -->
<ReadReservations mapId="$bench.mapId" thingId="$bench.firstEntity.entityId" layer="@default" result="after" />
<AssertReservation actual="$after" claimantId="$a.pawnId" jobId="$held.first.jobId" expectedCount="0" />
<AssertReservation actual="$after" claimantId="$b.pawnId" expectedCount="1" />
```

引用上一端点的 `first.jobId` 时，Controller 会核对同一 Game、地图、目标、层过滤和采样顺序，并沿用该行的 Pawn 身份。前后两次观察仅证明各端点的持有状态。它们不能给出中间 `Release` 调用的时刻、原因或临时持有者。也可用同局 N01 的作业引用，例如 `$watch.baseline.job.jobId`。完整示例从暂停场景的当前作业取得工作台 ID，然后分别核对工作台和它所在的格子。[通用 XML 计划](../../examples/testplans/reservations.xml)

### 按目标观察伤害结算（N03，1.7）

在攻击、施放或推进时间前调用 `BeginTargetDamage`。传当前已加载地图的稳定 `mapId`，以及该图上 1 至 16 个不同实体的稳定 ID。XML 用半角逗号分隔 `targetIds`，每项可以独立引用变量。可用入图夹具的 `pawnId` 或地图场景快照的 `entityId` 标记受击者和旁观者。同类对象以开始观察时解析到的各自实例区分。订阅前的历史未知。

```xml
<BeginTargetDamage mapId="$map.mapId" targetIds="$victim.pawnId,$guard.pawnId,$bystander.pawnId" result="watch" />
<!-- 在此执行用例的攻击，并推进到预期结算时点。 -->
<ReadTargetDamage cursor="$watch.cursor" result="interval" />
<AssertTargetDamage interval="$interval" targetId="$victim.pawnId" instigatorId="$attacker.pawnId"
                    damageDef="Bullet" outcome="applied" result="hit" />
<AssertTargetDamage interval="$interval" targetId="$guard.pawnId" outcome="absorbed" />
<AssertTargetDamage interval="$interval" targetId="$bystander.pawnId" outcome="noCall" />
```

`events` 按进入 `Thing.TakeDamage`（目标承受伤害的入口）的 `sequence` 排列。同一 tick 的多次调用各占一行。每行记录 `gameTick`、`targetId`、伤害类型 `damageDef`、来源 `instigatorId`、入口请求量 `requestedAmount`、返回结果的实际伤害量 `returnedAmount`，以及观察到的分支 `branch` 和结局 `outcome`。来源为空时仍可按目标验结算，要求指定来源的断言需要匹配真实 ID。按目标、结局及可选的 `instigatorId`、`damageDef` 筛选后必须唯一匹配。多条同类事件可再指定 `sequence`。相近 tick 无法确认同一次发射或同一枚投射物。

上例通过后，`$hit.event.returnedAmount` 是这次已配对的返回量，`$hit.event.sequence` 是它在订阅内的序号。`noCall` 通过时 `matchCount=0`、`event=null`。

| `outcome` | 可验证结果 |
| --- | --- |
| `applied` | 走过伤害 Worker 的结算分支，有返回结果且实际伤害量大于零。 |
| `zero` | 走过 Worker 结算分支，返回的实际伤害量为零。 |
| `absorbed` | 同次调用在 `PreApplyDamage` 后走入吸收分支，返回零伤。仅看零值无法识别吸收或确定由哪种护盾拦截。 |
| `skippedDestroyed`、`skippedZero` | 分别观察到目标已销毁、原版检查输入量为零时的提前返回。如果其他前置补丁修改了输入，入口的 `requestedAmount` 仍保留最初的读数。 |
| `unknown` | 有入口记录，但结算证据不足。例如 `branch=skipped` 表示其他补丁跳过原版，`branch=gap` 表示缺少可核验的分支或返回结果。该行所在区间不完整。 |
| `noCall` | 只用于断言。所选目标已列入本次订阅，完整读取区间中该目标的入口调用为零。此断言只传目标和区间。 |

`ReadTargetDamage` 接受本订阅签发的完整游标对象。传 `$watch.cursor` 从基线读取，传 `$interval.cursor` 续读。将 `<EndTargetDamage cursor="$watch.cursor" result="closed" />` 放入 Cleanup，以便读取最终区间并释放订阅。每局最多 16 个并发订阅，每个订阅保留最近 256 条调用。读档后新的 Game 需要重新开始订阅。

原目标在受伤后被销毁时，已记录的调用仍可读取。存活目标离图、同 ID 换对象、地图失效或调用尚未返回时，读取会报告缺口。如果其他补丁在入口后替换了承受伤害的对象，跨过这次替换的订阅也会报告缺口，防止误判原目标受伤或实际目标零调用。开始时缺少必要钩点会报错。覆盖出现缺口或区间被截断时，检查 `issue`、`samplingGap`、`truncated` 和保留的事件，此时 `complete=false`、`count=null`，无法据此断言零调用。

原生工具为 `rimautotest/begin_target_damage`、`rimautotest/read_target_damage` 和 `rimautotest/end_target_damage`，开始时的 `targetIds` 为字符串数组。通用 XML 示例使用预先布置的单发射击查验受击者与旁观者，再用同局健康快照核对受击者新增的 `Gunshot` 伤口。场景前置条件在示例注释中。[逐目标伤害示例](../../examples/testplans/target-damage.xml)
