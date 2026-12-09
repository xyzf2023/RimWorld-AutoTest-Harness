# 帧性能与基线比较

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

### 观察步骤中的帧性能

没有视觉需求的测试优先用 `Headless`。在有渲染的游戏会话中，XML 计划默认采集 RimWorld 1.7 的帧数据。常驻启动器按以下规则处理根元素设置。

| 计划设置 | 自动选择的模式与采集行为 |
| --- | --- |
| 省略帧性能设置 | 已支持的纯逻辑计划使用 `Headless`，帧观察显示不可用。需要界面或渲染、或包含尚未确认兼容的步骤时使用 `NoWindow` 并采帧。 |
| `observeFramePerformance="true"`，或只指定非空 `framePerformanceBaseline` | 明确要求帧数据，自动选择 `NoWindow`。 |
| `observeFramePerformance="false"` | 关闭采集与比较，按步骤需求选择 `Headless` 或 `NoWindow`。 |

通过 Controller 直接连到现有进程时沿用实际运行模式。游戏步骤的观察窗口由用例 ID、阶段、阶段内从 1 开始的步骤序号和 XML 元素名标识。在 Controller 本地求值的断言 `AssertTrue`、`AssertFalse`、`AssertEquals`、`AssertNumberInRange` 会列在 `unmeasuredSteps` 中，执行时省去了标记窗口的两次跨进程请求。读取游戏状态的断言仍有自己的窗口。

查看 `TestPlanResult.json` 的 `framePerformance`。性能观察独立于业务断言和退出码。

`steps[].boundaryMode` 记录窗口如何开启和结束。支持单次请求采帧的 Agent 可随业务请求标记窗口（`tool_request`）。多次请求的步骤和旧版 Agent 使用独立标记（`separate_marks`）。两种方式都排除窗口的起止帧。

排查跨进程请求耗时时可查看同一报告的 `requestTimings`。它按工具汇总本次计划和运行监控取到请求名额的调用，含失败调用。每行的 `requests` 是调用次数，`clientWaitMs` 是在 Controller 等待请求名额的累计时间，`clientElapsedMs` 是从排队到调用结束的累计时间，已包含 `clientWaitMs`。Agent 同时返回排队和执行时间时，计入 `agentTimedResponses`、`agentQueueMs` 和 `agentExecuteMs`。这些时间均为毫秒，执行时间包含跨帧等待。各次调用的等待可能重叠，计划总耗时请看报告起止时间。

| 想看的结果 | 字段及含义 |
| --- | --- |
| 最慢帧在哪一步 | `slowestFrames[0]` 给出帧号 `frameIndex`、耗时 `totalMs`、用例 `caseId`、阶段 `phase`、步骤序号 `stepIndex` 和元素名 `stepType`。最多保留三帧。 |
| 是偶发尖峰还是整段都慢 | `summary` 给出全计划已归属样本的数量、中位数、P95 和最大帧耗时。每个 `steps[].summary` 使用同一口径，耗时单位为毫秒。`spikeCount` 为 Waylith 标记的尖峰数，`spikeCriterion` 记录该版本的筛选条件。 |
| 证据是否完整 | `status` 的值为 `complete`、`no_samples`、`partial` 或 `unavailable`。后两种查看 `reason` 及 `observationErrors`。游戏内已有其他帧采集时，本次观察会报告不可用。 |

只统计完整落在步骤窗口内的帧。很短的步骤可能没有完整帧，跳过的步骤不参与采集。丢失结束标记的步骤会排除其样本。一次采集最多覆盖 2,048 个步骤窗口、65,536 个样本，采集工具接受最长 128 字符的用例 ID。达到限制导致数据缺失时，报告会标出原因。尖峰表示该步骤执行期间出现过长帧，同一帧也可能包含其他游戏逻辑。`ignoreThrottle` 说明引擎是否排除了等待目标帧率的时间。

[示例计划](../../examples/testplans/frame-performance.xml) 在新建的测试地图上恢复正常速度，以两个 `WaitUntil` 分别等待游戏到达第 300 和第 600 个 tick。报告可按步骤序号区分两个观察窗口。比较多次结果时应使用相同的游戏速度、场景和启动模式。

### 与已知良好的帧性能基线比较

把一次功能通过、采集完整的 `TestPlanResult.json` 保存在固定位置。下面的根元素会从 XML 所在目录读取该文件。也支持本地磁盘绝对路径。使用单独保留的基线文件，存档、游戏速度、分辨率和相机位置由测试者保持一致。

```xml
<TestPlan version="1" framePerformanceBaseline="known-good.json">
```

比较会核对计划步骤及参数、机器、启动配置、游戏和引擎版本、MOD 包 ID 与加载顺序、初始地图与速度、采样设置。同一 MOD 包的代码可以更新，用于比较版本间的变化。缺少这些信息的旧报告会给出证据不足的原因。

指定可匹配的基线时，Controller 会尽量逐步骤沿用基线的标记方式。旧报告中未注明方式的窗口按独立标记处理。某个窗口的标记方式不同，该步会标记 `step_boundary_mode_differs`，其余窗口仍可逐步比较。

在 `framePerformance.comparison` 中，只有当前和基线分别取得至少 **120 个完整帧**的同一步骤才比较。以下任一条件触发告警，实际差值和阈值会随该步骤写入报告。

- P95 帧耗时较基线同时增加至少 **2 毫秒**和 **10%**。
- 每千帧的尖峰较基线增加至少 **10 个**，且当前步骤至少实际出现 **3 个**尖峰。

`regression_detected` 表示有步骤触发告警，`no_regression_detected` 表示所有已观测窗口均达到样本要求且未触发告警。两轮都有短窗口时，`no_regression_in_compared_steps` 将结论限定在够长的步骤。如果没有合格窗口、两次采样覆盖不一致且已比较步骤未触发告警，或基线不可用，则得到 `insufficient_evidence` 和具体原因。比较结果独立于用例状态和退出码。
