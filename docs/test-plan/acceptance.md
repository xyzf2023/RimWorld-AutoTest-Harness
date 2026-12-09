# 示例与历史验收边界

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

> 本页保留 M2.6 阶段的历史验收原文；下文“当前”与 NOT RUN 均指原阶段。现行 1.7 状态见[原生运行时](../NATIVE_RUNTIME.md#当前开发状态)，离线检查分类见[回归索引](../../tests/README.md)。

## 14. 示例与静态 smoke

```text
examples/testplans/basic-pawn-move.xml
examples/testplans/intentional-fail.xml
examples/testplans/read-probe-valid.xml
examples/testplans/m26c-interactions.xml
examples/testplans/m26d-generalized-wait.xml

tests/m26cd-validator-smoke.ps1
```

`m26cd-validator-smoke.ps1` 设计为在 Controller 编译后执行：检查两个有效示例，并确认双 selector、缺 selector、predicate 顶层、watchdog 超 timeout、ProbeEquals root shape 等无效 XML 被静态拒绝。

当前该脚本 **NOT RUN**。

## 15. 已有 Runtime evidence 与待验收项

M2.6-A 已有真实 RimWorld evidence：BasicPawnMove PASS、intentional FAIL 正确分类、Cleanup 正常执行。

M2.6-C/D 当前：

```text
Static implementation: DONE
Static code review: DONE
Build: NOT RUN
Validator smoke execution: NOT RUN
Fake GABP runner smoke: NOT RUN
RimBridge tools/list regression: NOT RUN
RimWorld Runtime: NOT RUN
MAP Runtime: NOT RUN
```

## M2.6 阶段状态

下表记录 M2.6 阶段的验收范围。

```text
M2.6-A XML engine                 Runtime PASS
M2.6-B ReadProbe                  Static/source verification complete; Runtime NOT RUN
M2.6-C Gizmo / FloatMenu DSL      Static implementation complete; Runtime NOT RUN
M2.6-D Generalized Wait/Watchdog  Static implementation complete; Runtime NOT RUN
```
