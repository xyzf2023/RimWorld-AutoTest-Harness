# 首次部署与初始化配置指南（AI 代理专用）

> **适用范围**：仅用于新电脑或首次从零部署 RimWorld AutoTest Harness。  
> 若环境已完成初始化，日常编写与运行测试请直接阅读 [代理操作手册](AGENT_GUIDE.md)，**不要同时加载两份文档以免污染上下文**。

---

## 第一步（强制）：开始前先向用户询问运行模式与必要配置

在运行任何构建、绑定或同步命令之前，**必须先向用户说明两种运行模式的优势与劣势并让用户选择，禁止自行猜测或跳过**：

| 对比维度 | 标准槽位池模式（`Standard`，默认） | 轻量直连模式（`Lightweight`） |
| --- | --- | --- |
| **游戏本体与磁盘占用** | 复制独立游戏本体到专用槽位（需数 GB 空间） | 直接运行主盘 Steam 里的 RimWorld，**零游戏拷贝**（单轮仅占数百 KB） |
| **MOD 加载方式** | 整份复制到本轮快照并校验 SHA-256 | **所有 MOD 全部走目录联接（Junction）**，秒启省盘 |
| **数据目录与部署步骤** | 需绑定独立空数据目录 + 同步 1 号槽位 | 需先绑定专用测试数据目录（默认保存在 `<DataRoot>/lightweight/`，支持目录内自定义），**免同步槽位**，默认滚动保留最近 10 轮 |
| **抗干扰与复跑隔离** | 高隔离：防 Steam 后台更新撞车、支持脏写复位、支持多槽与严格精确复跑 | 仅限单进程互斥；**测试期间请勿让 Steam 更新或校验游戏**；不对 Steam 主目录做自动复位 |
| **开发迭代注意事项** | 常驻会话开着也可直接重新编译待测 MOD | **Windows 下常驻会话运行中会锁住联接的待测 MOD DLL，重编译前需先停掉常驻会话** |
| **适用场景** | 长时间常驻、过夜回归、多并发、严格隔离复跑 | 个人日常快速测 MOD、磁盘空间紧张、追求 1 分钟开箱上手 |

向用户一次性确认以下配置：

1. **运行模式**：`Standard`（标准槽位池，默认）或 `Lightweight`（轻量直连）。
2. **RimWorld 1.7 Steam 安装目录**（可先只读检查常见路径如 `C:\Program Files (x86)\Steam\steamapps\common\RimWorld`、`D:\steam\steamapps\common\RimWorld`、`D:\SteamLibrary\steamapps\common\RimWorld`，把找到的路径报给用户确认）。
3. **专用测试数据根目录（`DataRoot`，两种模式均必填）**：希望把游戏池、轻量运行目录、临时文件和运行证据放在哪个**空目录**（例如 `C:\RimWorld-AutoTest-Data`；不能与源码仓库或 Steam 游戏目录重叠；测试盘离线或卷身份不符时会暂停任务）。
4. **仅当选择 `Standard` 模式时继续确认**：
   - **游戏池槽位数量上限（`SlotCount`）**：范围 `1–16`，**默认 `1`**（每个槽位会复制一份独立游戏本体，需预留对应磁盘空间）。
   - **最大并发任务数（`MaxConcurrency`）**：范围 `1–槽位上限`，**默认 `1`**（并发大于 1 会同时运行多个 RimWorld 进程，请提醒用户确认内存与磁盘空间充足）。
   - **异常中断槽位恢复策略（`StaleSlotRecovery`）**：当上一轮测试异常中断、且核实旧游戏进程已彻底退出时，提供两种处理方式（不做默认推荐，请客观说明优劣由用户选择；若未配置，底层默认按 `Manual` 生效）：
     - `Manual`（手动复位）：保留中断后的槽位现场与租约记录，阻止后续自动领槽，需由用户手动（或明确授权代理）执行 `Reset` 后再继续。**优点**：便于第一时间排查异常现场、绝不静默清理；**缺点**：每次宿主异常中断后需人工介入一次。
     - `AutoRecover`（自动自愈）：在严格核实旧游戏进程与 Windows Job 均已彻底退出后，自动保留中断提示、将槽位洗回干净基线并直接继续新任务（若旧进程仍存活，依然会严格拦阻，绝不擅自强杀）。**优点**：日常连跑丝滑不打断；**缺点**：异常中断后的脏槽位文件会被自动复位覆盖。
5. **仅当选择 `Lightweight` 模式时（可选）**：
   - 是否需要在已绑定测试目录内指定自定义轻量数据子目录（留空则默认使用 `<DataRoot>/lightweight/`，须与 `runs/game-pool` 隔离，默认滚动保留最近 10 轮）。

*(提示：如果用户只说“按默认来”，运行模式取 `Standard`、槽位上限取 `1`、并发上限取 `1`、未配置恢复策略时底层默认 `Manual`，但游戏路径与 `DataRoot` 仍须得到用户确认。事后可随时通过 `.\launcher\configure-mode.ps1`、`.\launcher\game-pool.ps1 -Action Configure` 或控制面板调整。)*

---

## 第二步：检查前置软件

向用户确认已安装：
- Windows 10 / 11（日常使用兼容系统自带 PowerShell 5.1；仅跑 `tests/` 离线回归需要 PowerShell 7.4+ 即 `pwsh`）；
- .NET 10 SDK（若公开版已自带预编译产物，运行期仅需 .NET 10 运行时；重新编译时 `.NET Framework 4.7.2` 引用包会由 SDK 自动还原，无需手动安装）；
- 正版 RimWorld 1.7 与对应 Harmony（位于 Steam Workshop 或用户指定路径）。

---

## 第三步：按顺序执行 5 步部署（每步均须核对结果）

以下命令均从仓库根目录运行，请将尖括号占位符替换为用户确认的实际值：

### 1. 核对游戏版本（若缺少预编译产物则全量构建）

- 若仓库已自带完整预编译产物（`bin/controller/`、`bin/nonactivatinglauncher/`、`bin/offlinehook/`、`bin/panel/` 与 `mod/RimWorldAutoTestHarness/1.7/Assemblies/RimWorldAutoTestHarness.dll` 均存在）且与当前 RimWorld 1.7 版本兼容，可直接跳过 `build.bat` 进入第 2 步；
- 若缺少上述产物、修改了源码或游戏更新后不兼容，则先运行全量构建：

```powershell
$env:RIMWORLD_DIR = '<用户确认的 RimWorld 目录>'
Get-Content -LiteralPath (Join-Path $env:RIMWORLD_DIR 'Version.txt') -ErrorAction Stop
.\build.bat --no-pause
if ($LASTEXITCODE -ne 0) { throw "Harness 构建失败，退出码 $LASTEXITCODE" }
```

- **通过标准**：退出码 `0`，输出 `Harness build succeeded.`（跳过构建时确认三处产物均存在即可）。

### 2. 写入运行模式配置（按所选模式二选一）

#### 路径 A：标准槽位池模式（`Standard`，默认）

```powershell
$ErrorActionPreference = 'Stop'
.\launcher\configure-mode.ps1 -Mode Standard -RimWorldPath '<用户确认的 RimWorld 目录>'
.\launcher\configure-storage.ps1 -DataRoot '<用户确认的空数据目录>'
```

- **通过标准**：命令无报错，输出 `运行目录` 与 `本地摘要`。然后继续执行下方第 3、4 步。

#### 路径 B：轻量直连模式（`Lightweight`，极简 1 分钟部署）

```powershell
$ErrorActionPreference = 'Stop'
.\launcher\configure-storage.ps1 -DataRoot '<用户确认的空数据目录>'
.\launcher\configure-mode.ps1 -Mode Lightweight -RimWorldPath '<用户确认的 RimWorld 目录>'
# 如需在已绑定数据目录内自定义轻量目录，可追加：-DataRoot '<绑定目录内的子目录>'
```

- **通过标准**：返回 JSON 中 `ExecutionMode` 为 `Lightweight`。
- **选轻量模式时直接跳过第 3、4 步（无需配置与同步槽位），直接进入第 5 步运行首次自测！**

### 3. 设置槽位上限、并发上限与恢复策略（仅 Standard 模式）

```powershell
$ErrorActionPreference = 'Stop'
.\launcher\game-pool.ps1 -Action Configure -SlotCount <用户确认的槽位数> -MaxConcurrency <用户确认的并发数> -StaleSlotRecovery <Manual 或 AutoRecover>
```

- **通过标准**：返回 JSON 中 `Capacity`、`TrialConcurrencyLimit` 与 `StaleSlotRecovery` 与用户配置一致（若省略 `-StaleSlotRecovery`，未配置时底层默认为 `Manual`）。

### 4. 同步 1 号测试槽位（仅 Standard 模式）

```powershell
$ErrorActionPreference = 'Stop'
.\launcher\game-pool.ps1 -Action Sync -SlotNumber 1 -RimWorldPath $env:RIMWORLD_DIR
.\launcher\game-pool.ps1 -Action Status
```

- **通过标准**：槽位 1 的 `Status` 为 `Ready`。*(若用户后续需要启用 3 号及更多槽位，须先在 1 号或 2 号槽完成一次正常自测与复位后再同步。)*

### 5. 运行首次自测并核对通过标准

```powershell
.\launcher\run-tests.ps1 -Profile default -Case 'Harness.SelfTest.Basic' -RimWorldPath $env:RIMWORLD_DIR
if ($LASTEXITCODE -ne 0) { throw "首次自测未通过，退出码 $LASTEXITCODE" }
# Standard 模式核对槽位状态：
.\launcher\game-pool.ps1 -Action Status
# Lightweight 模式核对轻量状态：
.\launcher\configure-mode.ps1 -Status
```

- **必须同时满足以下 4 项才可向用户汇报部署成功**：
  1. 启动命令退出码为 `0`；
  2. 运行目录的 `RunComplete.json` 中 `completed = true`；
  3. 运行目录的 `Result.json` 中 `Harness.SelfTest.Basic` 的 `status = PASS`；
  4. **Standard 模式**：`game-pool.ps1 -Action Status` 显示槽位恢复为 `Ready`；**Lightweight 模式**：`configure-mode.ps1 -Status` 显示 `LightweightActive = false`（单进程锁已释放）。

---

## 部署完成后

向用户汇报：
- 已绑定的数据目录、槽位上限与并发上限；
- 首次自测结果与运行目录路径；
- 提示用户：以后日常使用可以直接双击根目录 `start-panel.bat` 打开图形控制台，或让 AI 代理阅读 [代理操作手册](AGENT_GUIDE.md) 执行日常测试。

---

## 第四步（推荐必问）：主动引导配置 MCP Server

首次自测通过后，**必须主动检查当前 AI 客户端是否支持 MCP（如 Claude Desktop、Cursor、Codex、DeepSeek Harness、Antigravity 等），并主动询问用户是否由你直接写入以下 MCP 配置**（将路径替换为本机实际位置）：

```json
{
  "mcpServers": {
    "rimworld-harness": {
      "command": "<仓库绝对路径>\\bin\\mcp\\RimWorldAutoTestHarness.Mcp.exe",
      "args": ["--repo", "<仓库绝对路径>"],
      "env": {
        "RIMWORLD_DIR": "<用户确认的 RimWorld 目录>"
      }
    }
  }
}
```

- 接入并生效后，日常查步骤、校验 XML、探测存档 MOD、启动测试、长轮询等待与读取证据**一律优先调用 16 个 `harness_*` MCP 工具**，比手敲 PowerShell 更稳、更省上下文；
- 若客户端不支持 MCP 或用户暂不接入，再回退到 [代理操作手册](AGENT_GUIDE.md) 中的命令行入口。

详细说明见 [MCP 服务文档](MCP_SERVER.md)。

---

## 第五步（推荐询问）：按需安装全局 XML 编写 Skill

配完 MCP 后，如果用户未来会在**其他业务 MOD 仓库**中让 AI 编写或校验 XML 测试计划，仅靠本仓库内的 `.agents/skills/rimworld-xml-test-authoring/SKILL.md` 无法在其他仓库自动触发。此时应**主动询问用户是否将该 Skill 安装到本机全局 Skill 目录**：

1. **先确认客户端支持情况与目标路径**：不同 AI 客户端的全局 Skill 目录不同（例如 Antigravity 为 `~/.gemini/config/skills/`，Claude Code 为 `~/.claude/skills/`，Codex 为 `~/.codex/skills/`，实际以当前客户端规范为准）；
2. **征得用户明确同意后再复制**：向用户说明将把仓库内的 `.agents/skills/rimworld-xml-test-authoring` 复制到对应的全局目录，**用户同意后才可执行复制**；
3. **收益说明**：安装后，AI 在任意 MOD 仓库编写 XML 测试时都会自动按“查步骤 → 编写 → 离线校验”的流程操作，并强制遵守**“未经用户明确授权禁止主动启动游戏或运行测试”**的红线；
4. 若当前客户端不支持全局 Skill 或用户暂不安装，直接跳过即可，不要擅自写入工作区外目录。
