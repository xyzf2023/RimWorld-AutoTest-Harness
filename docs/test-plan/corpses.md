# 尸体身份与玩家禁用状态

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)


<a id="corpse-identity"></a>

## 按地图核对尸体身份与玩家禁用状态（1.7）

`ReadCorpses` 读取指定地图上已生成的尸体。省略区域参数时读取全图，也可同时给出 `x`、`z`、`width`、`height` 指定矩形。每具尸体分别记录尸体 ID、内部 Pawn ID、PawnKindDef、死亡状态以及当时对玩家派系的禁用状态。

```xml
<ReadCorpses mapId="$scene.mapId" result="before" />
<!-- 在此执行玩家操作，并等待要验证的工作完成。 -->
<ReadCorpses mapId="$scene.mapId" result="after" />
<AssertCorpseDelta before="$before" after="$after" addedCount="1"
                   kind="Mech_CataphractCentipede" dead="true" forbiddenToPlayer="true"
                   result="delta" />
```

用 `addedCount="0"` 核验观察区间两端没有新增尸体。要求恰好一具时，`$delta.singleAdded.corpseId` 与 `$delta.singleAdded.innerPawnId` 可用于后续复查。指定 `retainedCorpseId` 和 `retainedInnerPawnId` 可核对同一具旧尸体仍包含原来的 Pawn。先按所有尸体 ID 计算新增数，再核对新增者的种类和属性，因此额外生成一具不同机型的尸体也会被发现。

比较应在同一 Game、同一地图和相同区域内进行。读档后先重新采集该分支的基线。选择区域时应包括允许的产物放置位置；机械舱拆解在原位被占用时可以就近放置，适合在安静地图上读取全图。

每次最多读取 4096 具尸体。超出上限时该步骤失败，可缩小矩形重新采样。`retainedCorpseId` 还会核对旧尸体的死亡状态、禁用状态和坐标均保持一致。

需要同型旧尸体作对照时，可在暂停的当前地图上选一个空格，用 `SpawnCorpse mapId="…" pawnKindDefName="…" x="…" z="…" result="old"` 布置。它返回 `$old.thingId` 和 `$old.pawnId`，生成的尸体对玩家禁用。`SpawnThing faction="none"` 可让舱体以无派系状态入图。要测试普通移除，在同一用例、同一加载阶段对该步骤返回的 ID 使用 `<RemoveOwnedThing thingId="$capsule.thingId" result="removed" />`。成功回执包含 `destroyMode="Vanish"` 和实体移除验证结果。直接移除对照应安排在首次回档之前。
