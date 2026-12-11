# RimWorld AutoTest Harness

<p align="right"><strong>简体中文</strong> | <a href="README.en.md">English</a></p>

这是一个面向 Windows 上 RimWorld 1.7 MOD 开发的本地自动测试框架，负责自动启动游戏、执行用例、收集证据并复位环境。你可以用 C# 写测试用例，也可以用 XML 写“找到小人 → 读取状态 → 断言结果”这样的测试计划，交给它在隔离的游戏副本里自动运行。

> [!TIP]
> 给 AI 代理的分流阅读建议（减少无关上下文）：
> - 首次部署或新电脑初始化：只读[首次部署与配置指南](docs/FIRST_TIME_SETUP.md)，文档会先询问目录、槽位与并发配置。
> - 日常写测试、跑测试和查结果：读[代理操作手册](docs/AGENT_GUIDE.md)。

## 它能做什么

- 支持 C# 和 XML 两种写法：复杂逻辑写 C# 用例，常规检查和批量对照写 XML 计划，不必写代码，也支持 `<Matrix>` 参数矩阵展开。
- 内置冒烟巡检 `Harness.Smoke.ModAudit`：不用写用例就能验证进图、推进 60 tick、统计活跃 MOD 定义、执行成本表和配方的全域静默自检，并核对无新增报错。
- 纯逻辑测试默认无窗口在后台运行，需要画面时也能离屏截图和测量帧性能。
- 常驻会话只启动一次游戏就能反复跑计划，每次跑完可以复位回干净的基线。
- 一份 JSON 开局预设就能生成指定的地图、物资、技能和研究进度。
- 存档性能分析会测量现有存档的帧耗时，找出耗时最多的方法和 MOD。
- 提供**标准槽位池**（默认，高隔离，支持按需配置异常中断恢复策略 `Manual` / `AutoRecover`）与**轻量直连模式**（零游戏拷贝 + MOD 全目录联接 + 免同步槽位，单次与常驻会话均支持），可在配置或控制面板中随时切换。
- 提供浏览器控制面板和 MCP，既可以手动点选启动，也可以让 AI 客户端直接驱动测试。

## 工作原理

```mermaid
flowchart LR
    U["你 / AI 代理"] --> L["启动器 / 控制面板 / MCP"]
    L --> P["游戏池：可配置隔离槽位（1–16）"]
    L --> C
    P --> G["RimWorld + Harness MOD"]
    C["Controller：执行 XML 计划"] <-->|"本地命名管道"| G
    G --> E["证据：结果、日志、截图"]
```

每次测试都在隔离的游戏副本里运行（存放在你绑定的专用测试目录下），不会碰到平时玩的游戏和存档。默认只加载 Harmony、本体和 Harness，要测哪些 MOD 和 DLC，由 profile（MOD 列表配置）决定。

## 快速开始

> [!NOTE]
> 本仓库仅提供测试框架与隔离槽位管理机制，**不包含任何 RimWorld 游戏文件、DLC 或第三方 MOD**。使用前请自备正版 RimWorld 1.7 与对应 Harmony。

运行前需要准备 Windows、.NET 10 SDK（仅重新编译源码时需要，4.7.2 引用包由构建自动还原）、Steam 版 RimWorld 1.7 与 Harmony，以及一个用来存放游戏池和运行证据的空目录。日常使用兼容 Windows 自带的 PowerShell 5.1；仅运行 `tests/` 框架离线回归套件时需要 PowerShell 7.4+（`pwsh`）。

```powershell
$env:RIMWORLD_DIR = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
.\build.bat --no-pause                                                      # 1. 构建框架
.\launcher\configure-storage.ps1 -DataRoot 'C:\RimWorld-AutoTest-Data'      # 2. 绑定专用数据目录（仅首次）
.\launcher\game-pool.ps1 -Action Sync -SlotNumber 1                         # 3. 从自备游戏同步第一个槽位（仅首次）
.\launcher\run-tests.ps1 -Profile default -Case 'Harness.SelfTest.Basic'    # 4. 运行自测
```

磁盘空间紧张时，可在绑定专用测试目录后切换到**轻量直连模式**。它直接使用 Steam 安装和 MOD 目录联接，免同步槽位。运行数据默认保存在绑定目录的 `lightweight/` 下，测试盘离线或身份不符时暂停任务。

```powershell
.\launcher\configure-mode.ps1 -Mode Lightweight -RimWorldPath 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
.\launcher\run-tests.ps1 -Profile default -Case 'Harness.SelfTest.Basic'
```

退出码为 0 且结果文件里该用例为 `PASS`，说明自测通过，完整判定见[首次自测](docs/AGENT_GUIDE.md#构建与首次自测)。偏好图形界面的话，首次构建后直接双击根目录的 `start-panel.bat`（或运行 `.\launcher\panel.ps1`）就能打开浏览器控制面板。

## 文件夹地图（不知道看哪先看这里）

| 目录 / 文件 | 是干嘛的？ | 平时需要点进去吗？ |
| --- | --- | :---: |
| `build.bat` / `start-panel.bat` | 构建框架 / 打开网页控制面板 | 直接双击即可 |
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

设计、程序集引用和响应性能以 RimWorld 1.7.5014 rev1195 为基准，构建基准已更新到 1.7.5026 rev1164，并在 RimWorld 1.7.5028 rev893 上完成了全能力实机验收。下表结论仅覆盖对应版本和用例，具体证据边界见[原生运行时状态表](docs/NATIVE_RUNTIME.md#当前开发状态)。

| 能力 | 状态 | 说明 |
| --- | --- | --- |
| 无窗口运行（Headless） | ✅ 已实测 | 自测、精确推进 600 tick、存读档 |
| 离屏 UI 与截图（NoWindow） | ✅ 已实测 | 操作工作页，1280 × 720 截图；前台模式（Foreground）用于观察 |
| 隐藏窗口 UI（HiddenUI） | ✅ 已实测 | 1.7.5028 rev893 隔离桌面实机通过（零抢焦点启动、自测 PASS、退出与槽位复位） |
| 常驻会话与开局预设 | ✅ 已实测 | 会话复用与同进程复位；Biotech 预设（60 × 60 地板、125 钢、两台搬运机械体）及回档身份 |
| XML 矩阵与校验诊断 | ✅ 已实测 | 1.7.5028 rev893 实机通过 `<Matrix>` 批量展开、静态校验与运行时报错行号/修复建议及日志摘要 |
| 冒烟巡检与联接来源 | ✅ 已实测 | 1.7.5028 rev893 实机通过目录联接（`-AllowLinkedModSource` 默认开启）加载、`Harness.Smoke.ModAudit` 进图推进 60 tick 与成本表/配方静默自检 |
| 帧性能与运行监听 | ✅ 已实测 | 1.7.5028 rev893 实机通过 `NoWindow` 采帧、基线校验与进程外监听（`listen` / `listener-status` / `--via-listener`）（[参考](docs/test-plan/performance.md)） |
| 尸体与禁用状态步骤 | ✅ 已实测 | rev1195 实机纯 XML 计划通过（[步骤](docs/test-plan/corpses.md)） |
| 通用游戏观察 | ✅ 已实测 | 1.7.5028 rev893 实机通过事件排程、气体密度、游戏条件、任务快照、社会关系与派系外交读取 |
| 存档性能分析 | ✅ 已实测 | 1.7.5028 rev893 实机通过暂停 / 1x / 3x 三档采样与 `-Deep` 深度方法插桩，生成 `SavePerfReport.json` 与 `SavePerfSummary.md` |
| 控制面板与 MCP | ✅ 已实测 | Web 控制面板前端与核心接口实机验证通过，MCP Server 实机 stdio 验证 17 工具（含 `harness_configure_mode`）、环境探测、查步骤、校验与证据读取 |
| 轻量直连模式 | ✅ 已实测 | 1.7.5028 rev893 实机通过零游戏拷贝主盘直连、MOD 全目录联接、独立 Profile/日志隔离、单进程互斥锁与常驻会话复用/切换 |

✅ 实机验证 · 🟡 已接入但仅离线或部分验证 · ⏳ 待实机验收

## 文档地图

| 文档 | 内容 |
| --- | --- |
| [首次部署与配置指南](docs/FIRST_TIME_SETUP.md) | 新电脑从零部署流程，会交互确认目录、槽位与并发上限 |
| [代理操作手册](docs/AGENT_GUIDE.md) | 日常标准命令、通过判定、槽位规则和结果解读 |
| [构建与存储](docs/BUILD_AND_STORAGE.md) | 构建选项、数据目录绑定、游戏池维护 |
| [XML 计划语法](docs/TEST_PLAN_XML_V1.md) | 计划格式与[各领域步骤](docs/test-plan) |
| [原生运行时](docs/NATIVE_RUNTIME.md) · [常驻会话](docs/WARM_RUNTIME_SESSION.md) · [开局预设](docs/START_PRESETS.md) | 运行机制与能力边界 |
| [控制面板](docs/CONTROL_PANEL.md) · [MCP Server](docs/MCP_SERVER.md) | 图形界面与 AI 客户端接入 |
| [离线测试](tests/README.md) · [示例](examples) | 回归测试与第三方用例示例 |

## 许可证

本项目基于 [MIT License](LICENSE) 开源。
