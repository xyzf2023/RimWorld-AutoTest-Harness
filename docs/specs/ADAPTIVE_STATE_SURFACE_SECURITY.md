# Adaptive State Surface — Getter Control-Flow Safety

本文补充 `ADAPTIVE_STATE_SURFACE.md` 的自动 getter 采样安全模型。

自动 getter 采样现在分三层证明：

```text
GetterSafetyClassifier
  ↓ 操作/调用集合必须只读且受限
AdaptiveStateSurfaceControlFlowGuard
  ↓ 顶层 GameComponent getter 不得有后向控制流
AdaptiveStateSurfaceGetterGraphGuard
  ↓ 同程序集嵌套 getter 调用图递归满足同一控制流约束
SnapshotStateSurface
```

三层均通过后，`SnapshotStateSurface` 才允许真正执行 property getter。

## Forward-only rule

当前 v1 对已经通过操作级证明的 getter 再解析 IL，并检查：

- `ShortInlineBrTarget`
- `InlineBrTarget`
- `InlineSwitch`

每个显式 branch target 必须位于该 branch 基准位置的当前或后方，且不能超出 IL 边界。

因此：

```text
forward branch       -> 可继续证明
forward switch edge  -> 可继续证明
backward branch      -> 拒绝
backward switch edge -> 拒绝
malformed target     -> 拒绝
unknown opcode       -> 拒绝
```

这会保留普通 `if` / `?:` / `??` / null-check getter 的可证明性，同时拒绝包含 IL loop 的 getter，避免自动观察在 RimWorld 主线程上进入无限或长时间循环。

## Recursive getter graph

只校验最外层 getter 不够。例如：

```csharp
public int Credits => runtimeState.RewardPoints;
```

外层 getter 自己可能只有一次只读 getter 调用，但真正被调用的 `RewardPoints` 仍可能包含复杂控制流。因此 `AdaptiveStateSurfaceGetterGraphGuard` 会解析已经被 `GetterSafetyClassifier` 允许的 `call/callvirt`，并递归验证其调用目标。

递归规则：

- 普通目标必须是同一目标 MOD assembly 内的零参数 property getter；
- 嵌套 getter 必须重新通过 `GetterSafetyClassifier`；
- 嵌套 getter 自身也必须 forward-only；
- 最大调用图深度为 4；
- 最大验证 getter 数量为 4096；
- 递归调用环直接拒绝；
- 只对 `Nullable<T>.HasValue`、`Value`、`GetValueOrDefault` 保留固定只读 intrinsic 例外；
- 调用目标无法解析、逃逸到其他 assembly、或出现未知结构均 fail closed。

这使类似 MAP 的：

```text
PurgeDirectiveRewardPoints
  -> PurgeDirectiveRuntimeState.RewardPoints
```

也必须对整个 getter 链完成证明，而不是只证明外层 wrapper。

## Fail-closed behavior

控制流或 getter 图证明失败时：

```json
{
  "success": false,
  "readOnly": true,
  "formalProbeRequired": true,
  "error": {
    "code": "GetterControlFlowUnsafe",
    "message": "..."
  }
}
```

当前第一版采用**程序集级保守拒绝**：目标 GameComponent 集合中，只要存在一个原本会被自动执行、但控制流/调用图验证失败的 getter，本次 `SnapshotStateSurface` 就整体失败。

这是刻意的安全优先取舍。后续可以把验证结果细化到单个候选，使其变成：

```text
state = NotSampled
reason = GetterControlFlowUnsafe
```

而其他候选继续采样；在完成这种细化前，不应通过放宽 branch 或 call 规则提高覆盖率。

## Authority boundary

即使 discovery/snapshot/runtime gate 全部 PASS：

```text
recommendedBinding.authoritative = false
formalProbeRequired = true
```

自适应 gate 只证明“陌生 MOD 状态能够被安全发现并收敛到合理候选”，不直接证明该候选是长期稳定的业务契约，也不会修改 `BlockingInterfaces.json`。

正式回归仍应将确认后的候选固化成 exact type/path + Probe Policy，再由 `ReadProbe` 提供确定性证据。
