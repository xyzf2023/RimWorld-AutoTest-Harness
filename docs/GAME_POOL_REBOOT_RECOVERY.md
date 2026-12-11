# 隔离槽位恢复与强复位说明

适用于标准槽位池模式下，因宿主脚本中断、异常退出或断盘导致槽位处于 `Quarantined` / `Active` 异常状态时的排查与恢复。

## 测试盘断开时

1. 运行 `.\launcher\game-pool.ps1 -Action Status` 查看 `StorageStatus`、`Reason` 和 `LocalRecovery`。本机仓库的 `runs/records/pool-leases/current.json`（及 `slot-<N>.json`）保留了最近一轮的极简快照，原始游戏日志和完整租约存放在已绑定的测试数据目录。
2. 接回原数据盘后再次查看 `Status`。确认卷身份正常后，按下方恢复策略执行 `Reset` 回到 `Ready` 再发新任务。

## 异常中断槽位恢复策略（`StaleSlotRecovery`）

可通过 `.\launcher\game-pool.ps1 -Action Configure -StaleSlotRecovery <Manual|AutoRecover>` 配置（未配置时底层默认为 `Manual`）：

- **`Manual`**：发现槽位存在未清理旧租约时，保留现场并阻止继续领槽，需运行普通 `Reset` 后恢复。
- **`AutoRecover`**：领槽前通过 Windows Job 与进程 `PID + 启动时间` 严格核验旧进程是否存活；仅当确认旧进程与 Job 均已彻底退出时，自动复位该槽位回基线并继续新任务。若旧进程仍存活，依然会严格拦阻，绝不擅自强杀。

## 普通复位与强制复位

### 普通 `Reset`（旧进程已退出时）

普通 `Reset` 会自动核验槽位关联的 Windows Job、工作进程、游戏进程以及同路径 `RimWorld.exe` 是否仍存活。确认已彻底退出后，直接清洗脏文件、核验基线并恢复为 `Ready`：

```powershell
.\launcher\game-pool.ps1 -Action Reset -SlotNumber 1 -RimWorldPath $env:RIMWORLD_DIR
.\launcher\game-pool.ps1 -Action Status
```

### 强制 `Reset -Force`（旧进程卡死仍存活时）

如果普通 `Reset` 提示旧游戏或工作进程仍然存活，先查看 `Status` 核对槽位的 `RunId`。确认需要终止该轮进程后，传入 `-Force -ExpectedRunId`。启动器会在终止进程前重新核对 RunId。

```powershell
.\launcher\game-pool.ps1 -Action Reset -SlotNumber 1 -Force -ExpectedRunId $confirmedRunId -RimWorldPath $env:RIMWORLD_DIR
.\launcher\game-pool.ps1 -Action Status
```
