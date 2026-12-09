# 角色与派系关系

[返回 XML 核心入口](../TEST_PLAN_XML_V1.md) · [项目入口](../../README.md)

<a id="n10"></a>
### 按 Pawn 对读取直接社会关系（N10，1.7）

`ReadDirectPawnRelations` 从源 Pawn 的关系 tracker 读取已保存的直接边。必填 `pawnId` 是入图角色的稳定加载 ID，例如 `Thing_Human101`。可选 `otherPawnId` 也须能在已加载地图上唯一定位；可选 `defName` 是区分大小写的直接关系 Def 名。原生工具 `rimautotest/read_direct_pawn_relations` 使用相同参数。世界名册的归属可另用 `ReadWorldPawnMembership` 读取。

回执给出源 Pawn 的 `mapId`、同次采样的 `gameId` 和 `gameTick`。`entries` 中每行的 `pawnId` 指向源，`otherPawnId` 来自该边实际持有的对方引用，`direction="outgoing"` 表示从源指向对方。`defName` 和 `reflexive` 来自实际关系定义，`startTicks` 是保存的关系起始 tick。例如在 rev1195，验证配偶要分别查询 A→B 和 B→A 的 `Spouse`；验证子女记录的父母要查询子女→父母的 `Parent`，反向查询同一个 Def 可验空。`Child` 属于推导关系。

`limit` 限定按原序检查的直接记录条数，默认 128，范围 1–1024。先扫描再筛选，`scannedCount` 包含被筛掉的记录。若仍有记录未查，`truncated=true`、`complete=false`；即使 `entries` 为空，也须取得完整样本才能断言不存在。未指定 `otherPawnId` 时，行可保留指向离图 Pawn 的实际引用 ID。缺少关系 tracker、不同 Pawn 共用同一 ID、关系定义缺失或为 implied 时，读取失败。

`AssertDirectPawnRelations` 按六个行字段比较完整集合，忽略行序。以下片段验证具有单向 `Parent` 关系的场景中，从父母向子女查询同一个 Def 得到完整空集。

```xml
<ReadDirectPawnRelations pawnId="Thing_Human24" otherPawnId="Thing_Human21" defName="Parent" result="reverse" />
<AssertDirectPawnRelations actual="$reverse" expected="[]" />
```

要核对操作前后关系是否保持，可写 `<AssertDirectPawnRelations actual="$after" expected="$before.entries" />`。两次读取须独立、完整，属于同一 Game、地图、源 Pawn 和筛选范围。验证两个同名角色时，使用各自的 ID 分别查询。[配偶双向、家族单向和同名对照示例](../../examples/testplans/direct-pawn-relations.xml)

<a id="n11"></a>
### 按派系实例读取外交关系（N11，1.7）

`ReadFactionRelation` 从源派系保存的外交记录中读取一条指向目标实例的关系。必填 `fromId` 和 `toId` 使用与 `PreparePawn` 相同的原版派系加载 ID。两端都须在当前世界唯一存在。ID 区分大小写，格式为 `Faction_` 加无前导零的非负 32 位整数。可以填入已知 ID，或引用同局读取的字符串，例如 `$health.factionId`。原生工具 `rimautotest/read_faction_relation` 使用相同的两个参数。

```xml
<ReadFactionRelation fromId="Faction_1" toId="Faction_2" result="before" />
<ReadFactionRelation fromId="$before.toId" toId="$before.fromId" result="reverse" />
```

成功回执带有 `gameId`、`gameTick` 和 `state="observed"`，并回显两个 ID。字段解释如下。

| 字段 | 含义 |
| --- | --- |
| `direction`、`kind` | `outgoing` 表示源指向目标。`Hostile`、`Neutral`、`Ally` 来自这条实存记录。反向关系须交换 ID 单独读取。 |
| `baseGoodwill` | 该方向实际保存的基础好感，范围为 −100 到 100。 |
| `goodwillState`、`goodwill` | `known` 时，第三方之间取基础好感，涉及玩家时取基础值与已有外交情境上限的较小者。玩家情境尚无缓存时返回 `uncached` 和 JSON `null`；基础值和种类仍可读取。缓存中已记录的 0 是有效读数。 |
| `canIncrease`、`canDecrease` | 当前外交规则对正向、负向调整的许可。永久敌对、隐藏等固定规则或任务锁可以同时禁止两者；玩家正在攻击对方聚落时可能只禁止增加。好感已经达到 100 时，正向调整仍可能获准，实际数值受上限约束。 |

缺实例、同 ID 匹配多个实例、自对照、缺少指定方向的记录，或该方向出现重复、过期引用时均报错。取样不会创建默认关系或触发玩家好感缓存重算。核对前后变化时，分别读取同一对有序 ID，用 `AssertSnapshotDomain` 验证两份独立样本属于同一 Game，再用 `AssertEquals` 或 `AssertNumberInRange` 对数值和种类分别断言。发布示例使用已知夹具 ID 和读数，接入业务存档时须换成该局实际值。[同名派系实例与反向读数示例](../../examples/testplans/faction-relation.xml)
