# 隔离槽的重启证明

适用于游戏池在宿主退出后找不到原 Windows Job、又缺少匹配退出回执的情况。先用 `launcher/game-pool.ps1 -Action Status` 确认槽号和 runId，并保全当轮证据、原租约及可能被复位替换的非可重建文件。N08 的维护诊断和备份位于项目的 `runs` 目录。

## 测试盘断开时

1. 用 `.\launcher\game-pool.ps1 -Action Status` 查看 `StorageStatus`、`Reason` 和 `LocalRecovery`。本机仓库的 `runs/records/pool-leases/current.json` 标识当前或最后一轮，`issued/` 按 RunId 保留签发记录及可用的观察器回执。原始游戏日志和完整租约存放在已绑定的测试盘。
2. 接回原盘，再查 `Status`。如果需要恢复，核对相同 RunId、槽号、Job、进程身份及退出证据，使用下文的普通 `Reset` 流程。确认恢复到 `Ready` 后才发新任务。遇到异盘、缺失文件或身份不符时，先保留现场查明原因。
3. 切换前的旧池用 `.\launcher\game-pool.ps1 -Legacy -Action Status` 查看。需要对旧轮操作时，在相应的 `Checkpoint`、`Reset` 或已授权的 `ForceRelease` 命令中保留 `-Legacy`。旧池中未完成的租约也会阻止新池发放。

## 授权强制释放

Codex 卡住或重启后，先运行 `.\launcher\game-pool.ps1 -Action Status` 找到槽号和 `RunId`。维护者可从已提升权限的 PowerShell 指定两者执行 `ForceRelease`。通过 Agent 处理时，由用户在聊天里明确授权本轮操作，Agent 将授权原文传给同一入口，可使用有权操作测试池和目标 Job 的普通 Windows 账号。

```powershell
.\launcher\game-pool.ps1 -Action ForceRelease -SlotNumber 1 -RunId $runId -UserAuthorization $userMessage -RimWorldPath $env:RIMWORLD_DIR
```

`$runId` 填写已核对的当轮 ID，`$userMessage` 填写用户授权原文。Harness 信任本地调用方转述授权，并记录实际执行账号的 SID。脚本本身无法验证聊天消息来源。管理员直接执行时可省略 `-UserAuthorization`。命令持有池锁，核对本轮独立签发记录。槽位已换租、身份不符或 Windows 拒绝访问时，操作会停止。

原 Job 可打开时，入口核对进程实例和 Job 归属，终止该 Job，等成员数归零并取得槽锁。Job 已消失时优先核对观察器退出回执。若退出回执也丢失，入口会核对租约、观察器启动回执、签发历史、游戏基线和已有进程登记，并检查该槽的游戏已退出。在这种情况下，用户授权接受未登记后代的退出状态无法独立证明。命令始终执行基线复位与核验，成功返回 `Status=Ready` 及 `EvidencePath`。池内 `issued/*.force-release.proof` 记录本轮使用的依据；需要终止活 Job 时，另有终止前写入的 `.force-release.intent`。当轮证据保留，强制释放不计入实机测试通过场次。

## 新租约

启动器在池锁内将同一份 Windows 观测写入槽租约和独立签发记录。它记录 Windows 安装、主机与系统卷身份，内核启动环境 GUID、内核启动和当前 UTC，以及带采样窗口的 64 位开机毫秒数。两份记录也保留该槽既有签发记录的摘要。恢复时若多出一轮，或历史记录被改动，维护器会拒绝使用这份重启证明。采集失败会中止签发。

正式 Reset 在池锁和槽锁内检查原 Job。如果 Job 仍有成员，复位会被拒绝。如果 Job 名称已消失，观察器签发的匹配退出回执仍然有效。需要以重启解释退出时，维护器会重新核对恢复对象和进程身份，再比较同机的两次观测。新内核的启动 UTC 必须晚于旧观测窗口且留有误差余量；启动环境 GUID 保持相同时，还要求开机计数有明确下降。更换机器、无法读取、时间矛盾或证据不完整都会阻止这个分支。

## 旧租约

缺少签发时开机计数的旧租约，可在确认原 Job 和退出回执均缺失后建立一次独立维护检查点。该操作在锁内绑定当前隔离槽与原签发、进程身份和当前开机样本，保留原始租约。

```powershell
.\launcher\game-pool.ps1 -Action Checkpoint -SlotNumber 1
```

本次检查点只能证明创建时及以后的状态。待后续实际开机能与检查点形成可验证的跨开机证据，再通过正常入口复位和查询。

```powershell
.\launcher\game-pool.ps1 -Action Reset -SlotNumber 1 -RimWorldPath 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
.\launcher\game-pool.ps1 -Action Status
```

启动环境 GUID 持续相同时，如果新系统的 uptime 已超过检查点读数，计数下降这一条件便无法得到证实。不得据当前时间倒推旧 uptime。维护检查点、重启证明和人工维护复位均不给槽位记入实机测试通过场次。
