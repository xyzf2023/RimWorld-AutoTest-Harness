# 任务集合与信号分派

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

### 按身份核对 Quest 集合（1.7）

`SnapshotQuests` 的原生入口是 `rimautotest/snapshot_quests`。省略筛选条件会查询当前 Game 的任务管理器全表，包含管理器仍保留的历史任务。可按非负整数 `questId`（包括 0）、根 Def 的精确名称 `rootDef` 或两者的交集筛选。`limit` 默认 128，范围 1–1024。

```xml
<SnapshotQuests rootDef="ExampleQuest" result="before"/>
<!-- 在此执行业务包的触发动作 -->
<SnapshotQuests rootDef="ExampleQuest" result="after"/>
<AssertQuestDelta before="$before" after="$after"
                  addedCount="1" removedCount="0" changedCount="0" result="delta"/>
<SnapshotQuests questId="$delta.singleAdded.questId" result="tracked"/>
<AssertEquals actual="$tracked.gameId" expected="$after.gameId"/>
<AssertQuests actual="$tracked"
              expected='[{"questId":"$delta.singleAdded.questId","rootDef":"ExampleQuest","state":"Ongoing"}]'/>
```

快照的 `entries` 每行含 `questId`、`rootDef` 和 `state`。`totalCount` 是匹配总数。超过上限时，`complete=false`、`truncated=true`。`AssertQuests` 对完整集合做无序精确比较，可用 `expected='[]'` 断言完整空集。

`AssertQuestDelta` 要求两份完整快照具有相同的 Game、筛选条件及历史覆盖范围，并校验采样 tick 顺序。它按任务 ID 输出 `added`、`removed` 和 `changed`。同根异 ID 可并存，同一 ID 的状态变化包含前后状态。`removed` 表示该 ID 在第二次采样时已移出查询范围。具体任务结局需在该 ID 仍可见时读取其状态。两次采样之间发生又撤销的变化无法通过端点快照还原。

<a id="n14"></a>
### 按任务和精确 tag 观察信号分派（N14，1.7）

要查某个任务是否实际进入信号接收器，在触发前调用 `BeginQuestSignals`。传入当前任务管理器中唯一的非负 `questId` 和完整 `tag`。tag 最长 256 个字符，区分大小写，任务专用 tag 须带完整前缀。全局信号也按任务分别订阅，可从各自的回执得知哪些接收器实际处理了它。原生入口为 `rimautotest/begin_quest_signals`、`rimautotest/read_quest_signals` 和 `rimautotest/end_quest_signals`。

XML 中的任务 ID 可直接写整数，也可取自本加载阶段已按 ID 唯一命中的 `SnapshotQuests`（如 `$tracked.questId`），或 `AssertQuestDelta` 的唯一结果（如 `$delta.singleAdded.questId`）。使用引用时，开始观察还会核对原生 Game 的身份。原生调用方可传 `expectedGameId` 表达同一要求。

```xml
<BeginQuestSignals questId="17" tag="Quest17.Pulse" result="watch" />
<!-- 在这里执行准备好的业务触发动作。 -->
<ReadQuestSignals cursor="$watch.cursor" result="window" />
<AssertEquals actual="$window.count" expected="2" />
<SelectQuestSignal interval="$window" sequence="1" result="first" />
<SelectQuestSignalPart event="$first" ordinal="0" result="part" />
<AssertEquals actual="$part.status" expected="returned" />
```

从开始游标读取可重看整段窗口；从上一次读取返回的游标续读可只看新增记录。将 `<EndQuestSignals cursor="$watch.cursor" result="closed" />` 放在 Cleanup 释放订阅。订阅前的历史未知，读档后须在新的 Game 上重新订阅。

`events` 按进入接收器的 `sequence` 排列，同一 tick 可以有多行。`count` 统计完整区间内通过任务前缀或全局条件的分派。检查每行的 `global`、`questId`、`route`（`qualified` 或 `wrongPrefix`）和 `receiverStatus`（`returned` 或 `threw`），可区分全局分派、错前缀退回和接收器异常。part 按任务部件列表的零基序位 `ordinal` 定位。`filtered` 表示监听状态不符，`returned` 和 `threw` 分别表示实际调用返回和抛错。`filterException` 表示在进入有效 part 调用前就已抛错，例如检查监听模式或取件失败。若还未取得 part，`partType` 为 `null`。任务内部捕获 part 异常时，接收器仍可能正常返回。

每个 Game 最多同时观察 16 个订阅，每个订阅保留最近 256 次接收，每次最多记录 256 个 part。区间越过已丢弃的行时标为 `truncated`。钩点覆盖中断、调用经过不明或 part 数超限时标为 `samplingGap`。两种情况下 `count` 均为 `null`，XML 步骤以 ERROR 保留诊断。原生钩点自检核对已知的接收方法体、分支和捕获边界。额外的 Harmony prefix、transpiler 或 finalizer 会使覆盖无效；普通 postfix 抛出的最终异常计入接收器回执。

观察范围从实际进入任务接收器开始。要证明发信来源、站点生成、任务结局或信件送达，还须另取相应业务回执。[完整 XML 示例](../../examples/testplans/quest-signals.xml)
