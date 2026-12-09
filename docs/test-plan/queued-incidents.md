# 事件排程与重试

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

### 读取原版事件排程与重试（N04，1.7）

`ReadQueuedIncidents` 读取当前 Game 的故事讲述者直接登记的队列，可独立使用。XML 与原生工具 `rimautotest/read_queued_incidents` 都要求 `target` 为 `world` 或已加载地图的规范 ID（例如 `Map_1`）。可按精确 `incidentDef` 筛选。`limit` 默认 128，范围 1–1024。读取不会触发故事讲述者。

返回的 `gameTick` 是采样时钟。`entries` 中每个登记项各占一行，保留目标、Def、预定时刻 `fireTick`、重试期限长度 `retryDurationTicks` 和原版保存的尝试标记 `triedToFire`。`due` 表示采样时钟已到预定时刻。`multiplicity` 是目标、Def、预定时刻、重试期和尝试标记全部相同的行数。两条完全相同的排程会返回两行，各标记 2；计数时逐行计一次。`totalCount` 包含因上限未展示的匹配项。精确断言要求完整快照。

| 要核对的事实 | 可用证据 |
|---|---|
| 已排入、已到期或曾尝试 | `AssertQueuedIncidents` 在该端点按 `fireTick`、`retryDurationTicks`、`due`、`triedToFire` 的任意组合核对 `expectedCount`。读档可恢复 `triedToFire`，本次会话是否发生新尝试另查区间。 |
| 本次尝试或拒绝 | `AssertQueuedIncidentOutcome` 读取两份样本之间的队列执行记录。`attempted` 对应队列调用故事讲述者，`rejected` 对应其返回 false。`wasRetry` 区分首次尝试与重试。 |
| 失败后留队或剔除 | `retainedForRetry` 表示拒绝后原项仍在队列。`rejectedRemoved` 表示拒绝后移除，`expiredRemoved` 表示重试期限已到而剔除。重试期内原版在指定的散列 tick 才重试。 |
| 成功消费 | `successfullyConsumed` 要求故事讲述者接受，且队列实际移除该项。原版 worker 对特定无殖民者地图可提前返回 true；业务效果应再通过任务、场景或送达信件各自核验。 |

事件断言使用同一 Game、同一目标及 Def 查询的两个独立端点，窗口为前一端点之后至后一端点（含）。`execution.events` 中的顺序号可区分同 tick 的多次尝试，每个目标保留最近 256 条记录。补丁不可用、覆盖有缺口或窗口内的历史已被挤出时，执行证据不足。只推进 tick、看到队列变空或收到关联信件，都无法单独据以判定成功消费。

执行记录中的 `instanceId` 只在同一观察期内标识该队列对象。要追踪两条同 Def、同 tick 排程中实际留队的一条，可在 `outcome="retainedForRetry" expectedCount="1"` 的断言上加 `result="retained"`，再在后续窗口的断言上指定 `instanceFrom="$retained"`。Controller 核对签发结果、目标和执行记录的连续观察期。读档后依据持久化字段核对多重集。

要核验重试标记经过一次指定读档后仍在，先在暂停状态读取队列并取得保存回执。下段使用同一份完整加载结果核对 Game 和两个端点，按各行的 Def、目标、预定 tick、重试期及尝试标记比较无序多重集。

```xml
<ReadQueuedIncidents target="world" incidentDef="SolarFlare" result="queued" />
<AssertQueuedIncidents actual="$queued" triedToFire="true" expectedCount="1" />
<SaveScenario name="HarnessAutoTest_N04" captureReceipt="true" result="saved" />
<LoadScenario name="HarnessAutoTest_N04" expectedReceipt="$saved.receipt" result="loaded" />
<ReadQueuedIncidents target="world" incidentDef="SolarFlare" result="restored" />
<AssertQueuedIncidentsEqual before="$queued" after="$restored" mode="verifiedReload" load="$loaded" />
```

通用示例使用预先登记的两条世界目标太阳耀斑。首次到期时检查两次尝试、一次成功消费和一次失败留队，下一 tick 再核对期限剔除与零次新尝试。[事件排程示例](../../examples/testplans/queued-incidents.xml)
