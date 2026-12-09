# RimWorld AutoTest Harness

<p align="right"><strong>简体中文</strong> | <a href="README.en.md">English</a></p>

**让 RimWorld MOD 的测试一键跑完：自动开游戏、执行用例、收集证据、复位环境。**

这是一个面向 Windows 上 RimWorld 1.7 MOD 开发的本地自动测试框架。你可以用 C# 写测试用例，也可以用 XML 描述“找到小人 → 读取状态 → 断言结果”这样的测试计划，交给它在隔离的游戏副本里自动执行。

> [!TIP]
> **AI 代理按任务分流阅读（避免上下文污染）**：
> - **首次部署 / 新电脑初始化** → 只读 [首次部署与配置指南](docs/FIRST_TIME_SETUP.md)（会先询问目录、槽位与并发配置）
> - **日常写测试、跑测试、查结果** → 阅读 [代理操作手册](docs/AGENT_GUIDE.md)

## 它能做什么

- **两种写法**：C# 用例适合复杂逻辑；XML 计划不必写代码，支持 `<Matrix>` 参数矩阵展开，适合常规检查与批量对照。
- **一键冒烟巡检**：内置 `Harness.Smoke.ModAudit`，无需编写用例即可验证进图、推进 60 tick、统计活跃 MOD 定义、执行成本表/配方全域静默自检并核对无新增报错。
- **后台运行**：纯逻辑测试无窗口运行，需要画面时也能离屏截图和测量帧性能。
- **常驻会话**：游戏只启动一次，就能反复跑计划，每次可以复位回干净的基线。
- **开局预设**：一份 JSON 就能生成指定的地图、物资、技能和研究进度。
- **存档性能分析**：测量现有存档的帧耗时，找出耗时最多的方法和 MOD。
- **控制面板与 MCP**：可以在浏览器里点选启动，也可以让 AI 客户端直接驱动测试。

## 工作原理

```mermaid
flowchart LR
    U["你 / AI 代理"] --> L["启动器 / 控制面板 / MCP"]
    L --> P["游戏池：3 个隔离槽位"]
    L --> C
    P --> G["RimWorld + Harness MOD"]
    C["Controller：执行 XML 计划"] <-->|"本地命名管道"| G
    G --> E["证据：结果、日志、截图"]
```

每次测试都在你绑定的专用测试目录中的独立游戏副本里运行，不会碰到你平时玩的游戏和存档。默认只加载 Harmony、本体和 Harness，要测哪些 MOD、DLC 由 profile（一份 MOD 列表配置）决定。

## 快速开始

> [!NOTE]
> 本仓库仅提供测试框架与隔离槽位管理机制，**不包含任何 RimWorld 游戏文件、DLC 或第三方 MOD**。使用前请自备正版 RimWorld 1.7 与对应 Harmony。

**你需要**：Windows、.NET 10 SDK（仅重新编译源码时需要；4.7.2 引用包由构建自动还原）、Steam 版 RimWorld 1.7 与 Harmony，以及一个用于存放游戏池与运行证据的空目录。（日常使用兼容 Windows 自带 PowerShell 5.1；仅运行 `tests/` 框架离线回归套件需要 PowerShell 7.4+ 即 `pwsh`。）

```powershell
$env:RIMWORLD_DIR = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
.\build.bat --no-pause                                                      # 1. 构建框架
.\launcher\configure-storage.ps1 -DataRoot 'C:\RimWorld-AutoTest-Data'      # 2. 绑定专用数据目录（仅首次）
.\launcher\game-pool.ps1 -Action Sync -SlotNumber 1                         # 3. 从自备游戏同步第一个槽位（仅首次）
.\launcher\run-tests.ps1 -Profile default -Case 'Harness.SelfTest.Basic'    # 4. 运行自测
```

自测通过的标志是退出码 0，且结果文件里该用例为 `PASS`，完整判定见[首次自测](docs/AGENT_GUIDE.md#构建与首次自测)。更喜欢图形界面的话，首次构建后直接**双击根目录的 `start-panel.bat`**（或运行 `.\launcher\panel.ps1`）即可打开浏览器控制面板。

## 文件夹地图（不知道看哪先看这里）

| 目录 / 文件 | 是干嘛的？ | 平时需要点进去吗？ |
| --- | --- | :---: |
| `build.bat` / `start-panel.bat` | 一键构建框架 / 一键打开网页控制面板 | **直接双击即可** |
| [examples/](examples/README.md) | 现成的 XML 计划、开局预设和 C# 用例模板 | 照抄模板时看 |
| [profiles/](profiles/README.md) | 决定每次测试加载哪些 MOD 和 DLC 的清单 | 接入自己 MOD 时看 |
| [launcher/](launcher/README.md) | 启动测试、管理游戏槽位、分析存档的命令入口 | 跑命令或交给 AI 调 |
| [docs/](docs/README.md) | 使用说明与 AI 操作手册（`AGENT_GUIDE.md` 直接喂给 AI） | 查用法或喂给 AI |
| [src/](src/README.md) | 框架底层 C# 源代码 | 一般不用碰 |
| `mod/` | 供 RimWorld 加载的游戏内 MOD 壳子与基础定义 | 一般不用碰 |
| [tools/](tools/README.md) · [tests/](tests/README.md) | 构建打包辅助工具与框架自身的离线自检测试 | 一般不用碰 |

## 我想……

| 想做的事 | 去哪里看 |
| --- | --- |
| 给自己的 MOD 写 C# 用例 | [第三方用例示例](examples/ThirdPartyCase/README.md) · [接入步骤](docs/AGENT_GUIDE.md#业务-mod-的-c-用例) |
| 写 XML 测试计划 | [查找可用步骤](docs/AGENT_GUIDE.md#离线查找-xml-步骤) · [XML 语法](docs/TEST_PLAN_XML_V1.md) · [XML 编写 Skill](.agents/skills/rimworld-xml-test-authoring/SKILL.md) |
| 游戏不关、反复跑计划 | [常驻会话](docs/AGENT_GUIDE.md#在常驻会话运行-xml-计划) |
| 快速搭一个测试场景 | [开局预设](docs/AGENT_GUIDE.md#用预设准备测试场景) |
| 找出存档卡顿的原因 | [存档性能分析](docs/AGENT_GUIDE.md#测量现有存档的性能) |
| 用浏览器或 AI 客户端操作 | [控制面板](docs/AGENT_GUIDE.md#本地控制面板) · [MCP Server](docs/AGENT_GUIDE.md#mcp-server) |
| 看懂测试结果和退出码 | [查看结果](docs/AGENT_GUIDE.md#查看结果) |
| 数据目录、构建细节 | [构建与存储](docs/BUILD_AND_STORAGE.md) |

## 当前状态

设计、程序集引用及响应性能的基准为 **RimWorld 1.7.5014 rev1195**；构建基准已到 **1.7.5026 rev1164**。下表结论仅覆盖对应版本和用例，具体证据边界见[原生运行时状态表](docs/NATIVE_RUNTIME.md#当前开发状态)。

| 能力 | 状态 | 说明 |
| --- | --- | --- |
| 无窗口运行（Headless） | ✅ 已实测 | 自测、精确推进 600 tick、存读档 |
| 离屏 UI 与截图（NoWindow） | ✅ 已实测 | 操作工作页，1280 × 720 截图；前台模式（Foreground）用于观察 |
| 隐藏窗口 UI（HiddenUI） | ⏳ 待验收 | 1.7 实机尚未验收 |
| 常驻会话与开局预设 | ✅ 已实测 | 会话复用与同进程复位；Biotech 预设（60 × 60 地板、125 钢、两台搬运机械体）及回档身份 |
| XML 矩阵与校验诊断 | 🟡 离线验证 | 支持 `<Matrix>` 批量展开、报错行号/修复建议、运行时边界提示与证据日志摘要 |
| 一键冒烟巡检与联接来源 | ⏳ 待验收 | `Harness.Smoke.ModAudit`（含成本表/配方静默自检）与默认开启的 `-AllowLinkedModSource` 已实现并通过编译/离线验证，待实机验收 |
| 帧性能与运行监听 | 🟡 已接入 | 可对比已知良好基线，监听覆盖挂起查询、恢复和退出（[参考](docs/test-plan/performance.md)） |
| 尸体与禁用状态步骤 | ✅ 已实测 | rev1195 实机纯 XML 计划通过（[步骤](docs/test-plan/corpses.md)） |
| 通用游戏观察 | 🟡 离线验证 | 事件排程、气体、任务信号、社会关系、派系外交等已接入；实机待验收 |
| 存档性能分析 | 🟡 已接入 | 三档采样、深度方法插桩、面板与 MCP 已接入，实机验收待补 |
| 控制面板与 MCP | 🟡 离线验证 | 离线回归通过，面板尚未实机验证 |

✅ 实机验证 · 🟡 已接入但仅离线或部分验证 · ⏳ 待实机验收

## 文档地图

| 文档 | 内容 |
| --- | --- |
| [首次部署与配置指南](docs/FIRST_TIME_SETUP.md) | 新电脑从零部署流程（含交互式询问目录、槽位与并发上限） |
| [代理操作手册](docs/AGENT_GUIDE.md) | 日常标准命令、通过判定、槽位规则和结果解读 |
| [构建与存储](docs/BUILD_AND_STORAGE.md) | 构建选项、数据目录绑定、游戏池维护 |
| [XML 计划语法](docs/TEST_PLAN_XML_V1.md) | 计划格式与[各领域步骤](docs/test-plan) |
| [原生运行时](docs/NATIVE_RUNTIME.md) · [常驻会话](docs/WARM_RUNTIME_SESSION.md) · [开局预设](docs/START_PRESETS.md) | 运行机制与能力边界 |
| [控制面板](docs/CONTROL_PANEL.md) · [MCP Server](docs/MCP_SERVER.md) | 图形界面与 AI 客户端接入 |
| [离线测试](tests/README.md) · [示例](examples) | 回归测试与第三方用例示例 |

## 许可证

本项目基于 [MIT License](LICENSE) 开源。
