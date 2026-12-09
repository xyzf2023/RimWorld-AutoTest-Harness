# 标记、持有关系与物品转移

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

### 按地图核对指定标记（1.7）

`ReadDesignations` 以一次游戏线程请求读取指定地图矩形内的 Designation。原生入口为 `rimautotest/read_designations`，参数与 XML 步骤相同。必须提供已加载地图的 `mapId`、起点 `x`、`z` 和正数 `width`、`height`。矩形须完全在图内，面积最多 4096 格。`defName` 可选，按标记 Def 精确匹配。`limit` 默认为 128，可设为 1–1024。

```xml
<ReadDesignations mapId="Map_7" x="10" z="10" width="4" height="3" result="before"/>
<!-- 在此执行待验的玩家操作 -->
<ReadDesignations mapId="$before.mapId" x="10" z="10" width="4" height="3" result="after"/>
<AssertDesignationDelta before="$before" after="$after"
  added='[{"defName":"Mine","targetKind":"cell","x":11,"z":11}]'
  removed='[{"defName":"SmoothWall","targetKind":"cell","x":11,"z":11}]'/>
```

结果保留实际 `mapId`、`rect`、`gameTick`、`defName`、`limit`、过滤后的 `totalCount` 和 `entries`。格目标使用 `targetKind="cell"`。物体目标使用 `targetKind="thing"`，并提供稳定的 `thingId`。多格物体按锚点坐标归入矩形，同一物体的不同标记各占一项。完整空集返回 `complete=true`、`entries=[]`；超过输出上限时返回 `truncated=true` 和精确总数。地图缺失或矩形越界时读取失败。

`AssertDesignations` 用 `actual="$after"` 和 `expected` 核对完整集合。`AssertDesignationDelta` 在两份完整快照的地图、矩形和 Def 筛选相同时核对净变化，默认核验同局。跨档时显式指定 `mode="verifiedReload" load="$loaded"`。两种断言均忽略行序。期望集合可写为 JSON 数组或数组变量；JSON 字段可引用计划变量，如 `"thingId":"$spawn.thingId"`。用 `expected='[]'` 检查空集，用 `added='[]' removed='[]'` 检查重复操作后没有净变化。旧快照可继续用于单样本集合断言。

### 按稳定 ID 核对直接持有关系（1.7）

`ReadHeldThings` 每次在当前游戏中重新查找已入图的 Thing 或活动世界对象。地图、宿主和成员使用场景快照的稳定 ID。提供 `mapId` 时，查询限于该图以及它的世界父对象。嵌套成员通过外层锚点读取。原生入口为 `rimautotest/read_held_things`。

对于既有的 `direct` 和 `comp:<类型>` 槽，`AssertHeldThings expected="$before" actual="$after"` 默认按内容核对，返回 `domain.mode=legacyContent`、`domain.verdict=unverified`。显式指定 `mode="strictSameGame"` 或 `mode="verifiedReload" load="$loaded"` 可核验采样身份。具名 Pawn 槽默认核验同局身份。

以下是同一测试用例中的步骤片段。示例 ID 由夹具提供。两次读取之间由测试包保存、改变状态、加载同一检查点，并核对其存档和新 Game 的身份回执。

```xml
<ReadHeldThings anchorId="Thing_101" mapId="Map_7" maxDepth="2" result="before"/>
<AssertHeldThings actual="$before" parentId="Thing_201" childId="Thing_301"/>
<!-- 经测试包核对回档后，重新按原 ID 读取 -->
<ReadHeldThings anchorId="$before.anchorId" mapId="$before.mapId" maxDepth="2" result="after"/>
<AssertHeldThings actual="$after" expected="$before"/>
```

- `holderSlot` 可取 `direct`、`comp:<组件完整类型名>` 或下表的 Pawn 槽。省略时只在直接容器和组件中选取唯一匹配项。默认深度 1、成员总上限 128，可分别设为 1–2、1–1024。
- 每条边记录父 ID、槽名、子 ID、Def、堆数、深度、入图状态、所在地图及反向归属。反向检查同时核对成员所指的容器实例和该容器的宿主。宿主缺失、槽不唯一、反向不符、重复、环或有成员尚未展开时，步骤失败并报告原因。完整空舱返回空边集。
- `expected` 比较同一宿主、地图、槽和深度下的全部边，忽略返回顺序和采样 tick。`present="false"` 在完整样本内断言指定父子边缺席。旧宿主仍在时可读取空舱并使用此断言。宿主已销毁时应按原乘员 ID 到目标地图取证。

```xml
<SnapshotScene scope="map" category="pawn" mapId="Map_7" entityId="Thing_301" result="landed"/>
<AssertEquals actual="$landed.totalCount" expected="1"/>
<AssertTrue value="$landed.firstEntity.independentOnMap"/>
```

`firstEntity` 是精确 ID 唯一命中的实体。`independentOnMap` 核对实体已入图、所属地图、地图实体列表和实际持有关系，Pawn 还须在该图的已生成 Pawn 列表中。两个同型乘员应分别按原 ID 检查。

#### Pawn 的具名持有槽

| `holderSlot` | 读取对象 |
|---|---|
| `pawn:inventory` | 背包 |
| `pawn:equipment` | 已装备的物品 |
| `pawn:carry` | 正在搬运的物品 |
| `pawn:apparel` | 已穿戴的衣物 |

以入图 Pawn 的稳定 ID 为 `anchorId`，每次只选一个根槽。用 `DiffScene` 唯一识别新入图的 Pawn 后，可以直接传入 `anchorId="$delta.singleAdded.entityId" mapId="$delta.domain.objectId"`。根的 `ownerType` 是实际 tracker 的运行时类型。每条根边的 `parentId` 是 Pawn ID，`childId` 是物品 ID。读取时还核对 tracker 指向该 Pawn、容器指向该 tracker、物品的反向容器与正在枚举的容器为同一实例。

只有完整可读的槽才能通过 `<AssertHeldThings actual="$carry" empty="true"/>` 或 `empty="false"`。根的 `slotState` 为 `empty` 或 `occupied`。不适用的锚点、缺失的 tracker、读取异常或截断产生 `unavailable` 与诊断，XML 读取步骤失败。可用 [具名槽示例](../../examples/testplans/pawn-held-slots.xml) 运行四槽观察。

在已暂停的用例内，动作前采源、目标各一次，动作后再采一次。四份快照应使用同一 Pawn、地图和读取边界，每对源目标样本处于同一游戏 tick。下面以先前取得的精确物品 ID 核验装备转入背包。

```xml
<ReadHeldThings anchorId="$delta.singleAdded.entityId" mapId="$delta.domain.objectId"
                holderSlot="pawn:equipment" result="equipmentBefore"/>
<ReadHeldThings anchorId="$delta.singleAdded.entityId" mapId="$delta.domain.objectId"
                holderSlot="pawn:inventory" result="inventoryBefore"/>
<!-- 在此执行本用例要验证的物品转移动作 -->
<ReadHeldThings anchorId="$equipmentBefore.anchorId" mapId="$equipmentBefore.mapId"
                holderSlot="pawn:equipment" result="equipmentAfter"/>
<ReadHeldThings anchorId="$inventoryBefore.anchorId" mapId="$inventoryBefore.mapId"
                holderSlot="pawn:inventory" result="inventoryAfter"/>
<AssertHeldThingTransfer sourceBefore="$equipmentBefore" targetBefore="$inventoryBefore"
                         sourceAfter="$equipmentAfter" targetAfter="$inventoryAfter"
                         childId="$item.thingId" result="transfer"/>
```

成功表示在采样端点，源槽恰少了指定 ID，目标槽恰多了同一 ID，物品的 Def 与堆数相符。同 Def 替身、两件互换、只从源槽消失都不能通过。跨档比较须在加载后用稳定 ID 重新读取槽，并传入 `mode="verifiedReload" load="$loaded"`。其中 `$loaded` 来自提供过有效保存回执的 `LoadScenario`。端点差分只能说明两次采样的持有关系。
