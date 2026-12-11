# MCP 服务与共享控制接口

[返回项目入口](../README.md)

`bin/mcp/RimWorldAutoTestHarness.Mcp.exe` 提供基于 stdio（UTF-8 / JSON-RPC 2.0）的本地 MCP Server，与 Web 控制面板共用 [Harness.Automation](../src/Harness.Automation) 核心层。

## 客户端配置

将以下配置加入支持 MCP 的 AI 客户端（如 Claude Desktop、Cursor、Codex、Antigravity 等），并将路径替换为本机实际位置：

```json
{
  "mcpServers": {
    "rimworld-harness": {
      "command": "C:\\Path\\To\\RimWorld-AutoTest-Harness\\bin\\mcp\\RimWorldAutoTestHarness.Mcp.exe",
      "args": ["--repo", "C:\\Path\\To\\RimWorld-AutoTest-Harness"],
      "env": {
        "RIMWORLD_DIR": "C:\\Program Files (x86)\\Steam\\steamapps\\common\\RimWorld"
      }
    }
  }
}
```

- 省略 `--repo` 时自动从程序目录向上定位仓库；
- 默认沿用仓库已绑定的测试数据目录（`runs/records/storage.json`），也可用 `RATH_DATA_ROOT` / `RATH_RECORDS_ROOT` 覆盖。

## 16 个内置工具一览

| 分类 | 工具名 | 作用 |
| --- | --- | --- |
| 环境与探测 | `harness_environment_status` | 只读查询构建产物、测试存储与游戏池状态 |
| 环境与探测 | `harness_detect_environment` | 自动探测本机 Steam RimWorld / 工坊（294100）路径、玩家存档清单与当前启用 MOD |
| 环境与探测 | `harness_read_save_mods` | 流式读取 `.rws` 存档头部，毫秒级返回存档版本与自带 MOD 列表 |
| 配置与步骤 | `harness_profile_list` / `harness_profile_inspect` / `harness_profile_preflight` | 列出、查看并前置校验 Profile 配置 |
| 配置与步骤 | `harness_find_step` / `harness_validate_plan` | 进程内离线查询 XML 步骤规格与静态校验 TestPlan（支持 `<Matrix>` 展开，返回 `line`/`column`/`suggestion` 与 `runtimeChecks`） |
| 执行测试 | `harness_start_case_run` / `harness_start_warm_run` | 启动单轮 C# 用例或在常驻会话中执行 XML 计划（返回 `jobId`） |
| 存档体检 | `harness_profile_save` | 启动存档性能检测（支持 `savePath`、`launchMode: NoWindow/Foreground`、`deep: true`） |
| 会话与作业 | `harness_warm_session_control` | 控制常驻会话（`status` 同步返回，`reset` / `stop` 返回 `jobId`） |
| 会话与作业 | `harness_job_status` / `harness_job_cancel` | 长轮询等待作业完成（`waitSeconds: 0–60`）或请求协作取消 |
| 证据读取 | `harness_list_runs` / `harness_get_run_evidence` | 读取近期运行摘要、失败步骤明细（含 XML 行号与建议）、精选日志摘要（`logSummary`）与存档性能报告 |

## 推荐调用流程

1. **探测**：先调 `harness_detect_environment` 获取游戏、工坊和存档路径；排查存档时用 `harness_read_save_mods` 秒读存档 MOD 列表。
2. **编写与校验**：用 `harness_find_step` 查步骤，用 `harness_validate_plan` 离线校验 XML（支持内联 `xml` 或文件 `plan`）。
3. **启动与等待**：调用 `harness_start_*` 或 `harness_profile_save` 获得 `jobId`，循环调用 `harness_job_status(jobId, waitSeconds: 60)` 直到 `job.exitCode != null` 并取得 `runId`。
4. **查证与释放**：调 `harness_get_run_evidence(runId)` 读取结果；常驻任务结束后务必调 `harness_warm_session_control(command: "stop", sessionName: ...)` 归还并发名额。

## 安全边界

- MCP 服务不暴露强制终止存活进程的 `Reset -Force`、任意 Shell 执行或任意文件写入接口；
- 协作取消不会强杀游戏进程或擅自释放槽位，所有租约回收仍由启动器负责；
- 结果统一以单份 JSON 文本返回在 `content[0].text` 中，大对象与日志自动截断防止撑爆上下文。

## 打包独立单文件（可选）

```powershell
.\tools\publish-mcp-exe.ps1                 # 框架依赖单文件 -> bin/mcp-release
.\tools\publish-mcp-exe.ps1 -SelfContained  # 自包含单文件   -> bin/mcp-release-self-contained
```
