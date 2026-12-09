# AutoTest Harness Protocol v1

> 本文为 1.6 阶段形成的协议/能力基线，1.7 现行运行时、命名管道与实文件快照请以 [docs/NATIVE_RUNTIME.md](../NATIVE_RUNTIME.md) 和 [README.md](../../README.md) 为准。旧阶段的 PASS / NOT RUN、版本、工具数量与源码结论仅适用于原记录；不得据此推导当前版本验收状态。
>
> 1.7 的正式控制链为 Controller → 原生 RuntimeAgent → 当前用户本地命名管道 → Harness Mod 主线程；已替代 Direct GABP / RimBridgeServer 生产入口。下文保留的旧端口、companion、部署和执行命令仅供历史复核。

## 1. TestRequest.json

Launcher 通过 `-autotestrequest=<absolute path>` 将请求文件位置传给 Harness。

字段：

- `protocolVersion`: 当前固定为 `1`。
- `runId`: 本轮测试唯一 ID。
- `mode`: `targeted` 或 `all`。
- `caseIds`: `targeted` 模式下必须至少有一个精确 Case ID；v1 不支持通配符。
- `outputDirectory`: 启动器从本机已绑定的测试盘解析出的本轮绝对目录，通常为 `<数据根>/runs/<runId>/`。
- `autoExit`: 完成后是否调用 RimWorld 原版 `Root.Shutdown()`。
- `bridgeRequired`（可选，默认 `false`）: 历史 `-Bridge` 模式写入
  `true`，表示旧 Direct GABP prepare 门禁；1.7 标准启动不依赖该历史字段。

Launcher 写出的协议 JSON 统一使用 UTF-8 without BOM；Harness 读取器同时兼容带 UTF-8 BOM 的请求文件。

## 2. RunState.json

Harness 覆盖写入当前状态：

```text
REQUEST_ACCEPTED
GAME_READY
WAITING_BRIDGE
DISCOVERING_CASES
RUNNING
FINALIZING
COMPLETE
```

异常终态：

```text
BOOT_ERROR
RUN_ERROR
```

`currentCaseId` 仅在正在执行 Case 时填写。

## 3. Result.json

每个 Case 的字段：

- `caseId`
- `displayName`
- `category`
- `status`
- `stage`
- `errorKind`
- `message`
- `exception`
- `durationMilliseconds`

`stage` 当前可能为：

```text
ARRANGE
ACT
ASSERT
CLEANUP
```

`errorKind` 只在需要进一步分类时填写，当前主要包括：

```text
Assertion
Exception
Timeout
CleanupFailure
HarnessRuntime
```

状态集合固定为：

```text
PASS
FAIL
ERROR
SKIP
UNSUPPORTED
```

语义：

- `PASS`: Case 已执行且断言满足，Cleanup 成功。
- `FAIL`: Harness 正常工作，但业务断言不满足。
- `ERROR`: Case 未处理异常、等待/Case 超时或 Harness Case Runtime 错误。
- `SKIP`: Case 根据测试策略主动跳过。
- `UNSUPPORTED`: 当前环境或 Harness 能力无法有意义地执行该 Case。

异常必须保存 `Exception.ToString()`，不能只保存 Message。

Run 级结果额外包含：

- `aborted`: 是否因为测试环境可信度丢失而提前停止后续 Case。
- `abortReason`: 当前主要为 `CleanupFailure`。

普通 FAIL / ERROR 在 Cleanup 成功后允许继续后续 Case；Cleanup 失败会将当前 Case 强制记为 ERROR，并中止本轮后续 Case。

## 4. M2 Case Runtime

Case 使用以下主线程生命周期：

```text
Arrange -> Act -> Assert -> Cleanup
```

四个阶段都可以返回 `IEnumerable<TestYield>` 并跨帧等待。

支持：

- `WaitTicks(n)`: 等待实际游戏 Tick；暂停时不会因帧更新而完成。
- `WaitFrames(n)`: 等待 Harness `GameComponentUpdate` 帧。
- `WaitRealtime(seconds)`: 使用单调现实时间等待。
- `WaitUntil(predicate, timeoutSeconds, description)`: 条件满足后继续，并使用现实时间超时。

每个 Case 有 `TimeoutSeconds` 总现实时间限制。主测试阶段无论 PASS / FAIL / ERROR / SKIP / UNSUPPORTED / Timeout，最终都会进入 Cleanup。

Cleanup 顺序：

1. Case 自身 `Cleanup()`；
2. `RegisterCleanup()` 注册项按 LIFO 执行。

Cleanup 自身还有 Harness 内部安全超时。Cleanup 失败代表测试环境可能残留污染，因此本轮后续 Case 不再执行。

## 5. Explicit-only 诊断 Case

实现 `IExplicitOnlyAutoTestCase` 的 Harness 诊断 Case 只能通过精确 Case ID 运行，`mode=all` 会排除它们。

这是为了允许 Harness 自身保留故意 FAIL / ERROR / Timeout / SKIP / UNSUPPORTED 的测试，而不会污染普通全量测试。

## 6. RunComplete.json

`RunComplete.json` 是本轮 Harness 的最终完成信号，并且必须晚于 `Result.json` 产生。

Launcher 不通过反复解析 `Result.json` 判断是否完成，只检查 `RunComplete.json` 是否出现。

文件出现只结束等待，不直接代表业务成功。Launcher 随后通过只读的
`launcher/lib/LauncherResult.ps1` 校验完成产物：

- 两个文件均为合法 JSON object，`protocolVersion` 为整数 `1`，`runId` 与本次请求严格一致；
- `RunComplete.json.completed` 必须为布尔 `true`，`resultFile` 必须为 `Result.json`，不会跟随任意文件路径；
- `Result.json.aborted` 必须为布尔值；`cases` 必须为非空 array，每例必须有非空且不重复的 Case ID，以及上述五种状态之一；
- `summary` 六个计数必须为非负 Int32；`total` 等于逐例数，五种状态的计数分别等于逐例统计；
- targeted 模式只允许请求中的 Case ID，未中止时必须覆盖全部目标；Case ID 比较与 CaseRegistry 一样忽略大小写；
- all 模式校验现有结果的内部一致性；当前协议没有提供发现清单，因此 Launcher 不能独立证明 all 模式包含了所有已发现 Case。

退出码：`0` 表示产物一致、未中止且没有 FAIL / ERROR；`1` 表示有效结果中有
FAIL / ERROR 或 `aborted=true`；缺失或不合法的完成产物返回 `2`。
SKIP / UNSUPPORTED 保留 v1 的退出语义，允许退出 `0`，因此调用者需查看完整计数，
不能把退出 `0` 或 watchdog HEALTHY 等同于所有业务测试 PASS。

此判定针对 Launcher 自身 TestRequest 的 Case 结果；独立 Controller XML plan / pilot
gate 的 verdict 仍需读取各自证据，不能由本轮 Launcher 成功推导。

## 7. LauncherError.json

当 RimWorld/Harness 无法正常完成或完成产物校验失败时，由 Launcher 创建，包括：

- `PROCESS_EXITED_EARLY`
- `STARTUP_TIMEOUT`
- `RUN_TIMEOUT`
- `RESULT_MISSING`
- `COMPLETION_INVALID`（完成文件不可读、JSON/字段不合法、runId 或 targeted Case 不匹配、计数与逐例结果不一致等；返回 exit 2）
- `BRIDGE_PREPARE_FAILED`（历史 `-Bridge` 的 Direct GABP prepare 失败；旧 Launcher 终止进程并返回 exit 2）

因此即使游戏卡死，调用方仍然能取得结构化失败原因。

## 8. 初版协议当时未包含的范围

- Case ID 通配符/标签/DefName 筛选；
- PocketMap；
- Pawn / Thing / Building 测试环境工厂；
- 截图；
- Generic AutoTest；
- 业务 MOD Case；
- Stress / Fuzz / Replay / ModPack 冲突缩减。

此表保留初版范围，不能用于判断当前功能缺失；现行功能状态及验收边界见 README。
