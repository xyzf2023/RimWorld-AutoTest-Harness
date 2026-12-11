# 构建、存储与游戏池操作

[返回项目入口](../README.md)

## 第一次使用

支持两种运行模式（配置保存在 `runs/records/runtime-mode.json`，未配置时默认 `Standard`）：

- **标准槽位池模式（`Standard`，默认）**：首次使用先绑定专用测试数据目录（空目录，不能与仓库或 Steam 目录重叠），再同步 1 号槽位：

```powershell
.\launcher\configure-storage.ps1 -DataRoot 'C:\RimWorld-AutoTest-Data'
```

- **轻量直连模式（`Lightweight`）**直接运行 Steam 里的 RimWorld，所有 MOD 走目录联接，免同步槽位。先绑定专用测试目录。运行数据默认写入绑定目录的 `lightweight/`，滚动保留最近 10 轮，空间门槛为 256 MiB。

```powershell
.\launcher\configure-mode.ps1 -Mode Lightweight -RimWorldPath 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
```

- 两种模式共用 `runs/records/storage.json` 中的磁盘绑定。每次启动前核对卷身份、目录标记、可写性和剩余空间。测试盘离线或身份不符时暂停任务。
- 轻量模式使用单进程互斥锁且绝不向 Steam 主目录写入或清理文件；测试期间避免 Steam 更新游戏，Windows 下常驻会话运行中可能锁住待测 MOD DLL（重编译前需先停会话）。有活跃任务或常驻会话时拒绝切换模式。
- **临时目录覆盖（可选）**可通过 `RATH_DATA_ROOT` 和 `RATH_RECORDS_ROOT` 隔离当前进程的数据和记录。轻量模式的临时数据目录仍须位于已绑定的测试目录内，并校验原绑定。使用目录覆盖时，`configure-storage.ps1` 会拒绝修改绑定。

### 测试数据放在哪里

| 内容 | 位置 |
| --- | --- |
| 框架源码、脚本、示例与配置 | 仓库 `src/`、`launcher/`、`examples/`、`tests/`、`profiles/` |
| 一次性脚本、计划、临时构建 | 数据目录 `tasks/<任务名>/`、`tasks/build-staging/<GUID>/` |
| MOD 快照、存档、日志与证据 | 数据目录 `runs/<runId>/`、常驻 `runs/WarmRuns/`、游戏池 `runs/game-pool/` |
| 离线摘要与租约恢复记录 | 仓库 `runs/records/<runId>.json`、`runs/records/pool-leases/` |

## 构建与首次自测

环境要求：Windows 10/11、.NET 10 SDK（构建时自动还原 `.NET Framework 4.7.2` 引用包）、Steam 版 RimWorld 1.7 与对应 Harmony（日常运行兼容 PowerShell 5.1；离线回归套件需 PowerShell 7.4+ `pwsh`）。

```powershell
$env:RIMWORLD_DIR = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
.\build.bat --no-pause
.\launcher\game-pool.ps1 -Action Sync -SlotNumber 1
.\launcher\run-tests.ps1 -Profile default -Case 'Harness.SelfTest.Basic'
```

- **产物位置**：游戏内 MOD 位于 `mod/RimWorldAutoTestHarness/1.7/Assemblies/`，工具位于 `bin/controller/`、`bin/panel/`、`bin/mcp/`。
- **构建选项**：`build.bat --no-pause` 默认精简日志，加 `--verbose` 看详细日志；可用 [Directory.Build.props.example](../Directory.Build.props.example) 或 `RIMWORLD_HARMONY_DLL` 自定义编译引用路径。
- **增量与事务发布**：缓存位于 `bin/.build-cache/`，编译通过后再原子替换发布产物；失败时保留原有可用版本。
- **独立运行时构建**：启动器传 `-BuildHarness` 时，仅构建运行必需子集并写入数据目录 `tasks/build-staging/`，不影响仓库正式产物。

### 业务 MOD 的 C# 用例

- 将目标 MOD 与测试 MOD 的 `packageId` 写入 `profiles/<配置名>/Config/ModsConfig.xml`，或通过 `-ProfilePath '<外部配置目录>'` 直接引用业务仓库里的配置（与 `-Profile` 互斥）。
- 通过 `-ModSource '<成品 MOD 目录>'`（支持数组）和 `-WorkshopPath '<工坊 294100 目录>'` 指定来源；启动器会复制到本轮 `OfflineMods` 并校验 SHA-256。
- 示例见 [ThirdPartyCase](../examples/ThirdPartyCase/README.md)。

### 槽位维护与磁盘预留

- **动态容量配置**：默认槽位上限 `1`、并发上限 `1`（均可在 `1–16` 间调整），配置保存在 `pool-capacity.json`：

```powershell
.\launcher\game-pool.ps1 -Action Configure -SlotCount 2 -MaxConcurrency 1
.\launcher\game-pool.ps1 -Action Status
```

- **同步规则**：Steam 版本更新后，待运行中任务退出，对所有已初始化槽位重新执行 `Sync`。已配置的槽位均可直接执行 `Sync` 初始化。
- **磁盘策略**：池所在卷默认保留 **3 GiB** 底线，另为本轮预留 **1 GiB** 及待复制输入大小，可通过 `runs/game-pool/resource-policy.json`（`DiskFloor`、`DiskReserve`）调整；`-PoolWaitSeconds` 默认 120 秒。
- **隔离与恢复**：游戏异常中断后槽位会按 `StaleSlotRecovery` 策略处理（`Manual` 保留现场等待手动 `Reset`，`AutoRecover` 在核实旧进程与 Windows Job 已退出后自动洗回基线继续运行；未配置默认 `Manual`）。普通 `Reset` 核实旧进程已退出后直接复位；仅在旧进程仍存活且用户明确授权时执行 `Reset -Force`。详见 [隔离槽位恢复与强复位说明](GAME_POOL_REBOOT_RECOVERY.md)。

## 目录导航

| 内容 | 位置 |
| --- | --- |
| 核心源码与 MOD | [src/Harness.Core](../src/Harness.Core) · [src/Harness.Controller](../src/Harness.Controller) · [mod](../mod) |
| 控制面板与 MCP | [src/Harness.Panel](../src/Harness.Panel) · [src/Harness.Automation](../src/Harness.Automation) · [src/Harness.Mcp](../src/Harness.Mcp) |
| 启动器与辅助工具 | [launcher](../launcher) · [tools](../tools) |
| 示例、配置与测试 | [examples](../examples) · [profiles](../profiles) · [tests/README.md](../tests/README.md) |
