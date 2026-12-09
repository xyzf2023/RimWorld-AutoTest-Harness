# Agent 开局预设

Agent 将一份 UTF-8 JSON 文件传给 Launcher 或 Warm Session。Harness 的游戏内 Mod 在创建世界时应用剧本、地图和人物设置，待新地图建立后处理资源和机械体。测试请求、预设快照和实际开局结果都归属于这一次运行。

## 从预设启动

以下命令从仓库根目录执行，`$gameRoot` 指向测试用 RimWorld 1.7 安装。基础示例用 Core 生成 60 × 60 的金属地板地图、一名指定建造技能的殖民者、125 钢铁并完成微电子研究。安装 Biotech 后，机械师示例可直接使用 `-Profile biotech -PresetFile ./examples/presets/mechanitor.json`。[基础示例](../examples/presets/workshop.json) · [机械师示例](../examples/presets/mechanitor.json)

```powershell
$preset = (Resolve-Path './examples/presets/workshop.json').Path
# 一次性运行，完成后读本次运行目录中的 StartPresetResult.json
.\launcher\run-tests.ps1 -RimWorldPath $gameRoot -Profile default -LaunchMode NoWindow -PresetFile $preset

# 常驻实例，供 Agent 继续发指令
.\launcher\warm-session.ps1 ensure -RimWorldPath $gameRoot -Profile default -LaunchMode NoWindow -PresetFile $preset
$session = Get-Content -Raw ./runs/WarmRuntimeSession.json | ConvertFrom-Json
$ctl = '.\bin\controller\RimWorldAutoTestHarness.Controller.exe'
& $ctl --run-dir $session.launcherRunDirectory --full call --tool rimworld/get_start_preset_result --args-json '{}'
```

`-PresetFile` 选择 `Preset` 开局，可以和 `-LaunchMode NoWindow` 等启动模式组合。测试仍由 `-Case`、`-All` 或 Warm Session 的 TestPlan 选择。预设产生开局条件，后续操作可继续使用已有的暂停、推进 tick、建筑和人物测试工具。

## 文件内容

顶层是 JSON 对象。属性名区分大小写，枚举使用名称字符串。省略某一节时使用其默认值。技能、特性和派系需分别启用 `enableSkillOverrides`、`enableTraitOverrides`、`overrideFactions` 才应用覆盖。空白地形模式采用同一种地板，普通地图的 `elements` 要素在此模式下不参与生成。字段和默认值见[预设数据定义](../src/Harness.Core/Presets/Data/PresetRoot.cs)。游戏内容使用 Def 的内部名称；例如钢铁写作 `Steel`，建造技能写作 `Construction`。

| 字段 | Agent 可以指定的开局条件 |
|---|---|
| `start` | `scenarioSource` 可为 `FromDef`、`CustomLocal` 或 `SteamWorkshop`。剧本由 `scenarioId` 指定；工坊来源同时指定 `scenarioWorkshopId`。`storytellerDefName`、`difficultyDefName`、`season` 和 `permadeath` 控制开局规则。`lockColonistNeeds`、`lockMechEnergy`、`preventPlayerPawnDamage` 是独立的测试选项。 |
| `world` | `seedString`、`planetCoverage`、温度、降雨、人口、地标密度、污染，以及按派系 Def 设置数量。生成同一基线时可指定种子，精确复现一局时可直接恢复该基线存档。 |
| `map` | `mapSize`、地形区系、起伏，以及海岸、河流、道路、洞穴等地图要素。均匀测试地图使用 `uniformTerrain: true` 并指定 `terrainDefName`。 |
| `pawns` | 按顺序列出起始人物；启用的条目可指定名字、性别、年龄、特性、技能和兴趣，以及附着到指定身体部位的健康状态。可用 `id` 在同一份预设中稳定引用人物。 |
| `start.mechs` | 指定机械体的 `pawnKindDefName` 和 `count`。用 `overseerPresetId` 绑定人物；该人物需要能担任监管者。Biotech 示例通过安装 `MechlinkImplant` 准备机械师，`start.testBandwidth` 另提供测试带宽。 |
| `supplies.items` | 以物品 Def 和数量追加开局物资，可指定材质和品质。 |
| `research` | `mode` 可为 `Unchanged`、`Selected`、`All`。选择 `Selected` 时由 `projectDefNames` 列出要完成的研究。 |
| `ideo` | 启用 Ideology 后可选择自动文化、测试存档目录下的文化文件或自定义文化，后者支持文化、模因和风格。 |

启用技能覆盖后，`level` 表示基础等级。结果中的 `effectiveLevel` 由游戏根据天赋、禁用工作等因素计算。`allowSkillLevelOver20` 可将基础等级上限从 20 提高至 999，原版有效等级仍按游戏规则计算。身体部位可填 `Brain` 等 Def，或以 `part|Def名称|customLabel` 精确选择同类部位。

本地剧本和文化从选定测试 profile 的原版目录读取，订阅剧本由本机工坊提供。测试角色、物资及研究的可用范围取决于该 profile 启用的 DLC 和业务 Mod。

## 读取结果与复用

输入上限为 1 MiB。每局最多接受 100 条人物模板、共 100 个预置机械体，以及 512 条、合计 100,000 单位的物资请求，按实际物品的堆叠上限换算最多 2,048 堆。

每次运行目录的 `StartPreset.json` 保存实际输入字节；`TestRequest.json` 记录相应 SHA256。Agent 可通过上面的工具或读取 `StartPresetResult.json` 检查初始结果。自动化可先断言 `succeeded` 为真，然后检查 `evidence`；例如 `evidence.mechs[].pawns[]` 中的 `controlled` 和 `overseerPawnId` 分别说明是否受控及实际监管者。未满足开局条件时读取 `errors` 和运行目录的 `RunState.json`。结果记录开局时的事实，需要查询当前状态时可用返回的实体 ID 调用既有地图及人物工具。

Warm Session 保留预设来源。`status` 会检查当前源文件，`ensure` 和 `run` 会在预设变化时准备新的游戏和基线。内容检查针对文件字节，更改缩进也会更换基线。实际选用的文件型剧本和文化也会参与比较，Mod 自身部署的额外输入仍可用已有的 `-TrackedPath` 指定。需要恢复同一局初始状态时，使用 `warm-session.ps1 reset`。

| `status` 报告的原因 | 对应的变化 |
|---|---|
| `PresetSourceChanged` | 开局 JSON 的内容发生变化。 |
| `PresetDependencyChanged` | JSON 引用的剧本或文化文件发生变化。 |
| `PresetGenerationChanged` | 当前加载的存档属于另一次开局。 |

机械师示例在 RimWorld 1.7.5013 上用 `NoWindow` 验证了 3,600 格金属地板、125 单位追加钢铁，以及同一机械师实际监管的两台搬运机械体。Agent 可把结果里的 `pawnId` 和 `thingId` 交给 `rimworld/get_map_target_info` 独立检查实体。恢复基线后可用相同 ID 继续断言。
