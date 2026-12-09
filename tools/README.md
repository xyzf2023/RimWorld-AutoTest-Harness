# `tools/` — 构建、打包与 Windows 辅助工具

这里存放框架构建与发布相关的工具脚本和辅助程序，**日常跑测试时一般不需要手动点进来**。

| 文件 / 目录 | 作用 |
| --- | --- |
| `publish-panel-exe.ps1` | 将本地控制面板打包为独立单文件 `.exe` |
| `publish-mcp-exe.ps1` | 将 MCP Server 打包为独立单文件 `.exe` |
| `InvokeBuild.ps1`、`Build*.ps1`、`*.slnf` | 根目录 `build.bat` 背后调用的增量编译与事务发布脚本 |
| `NonActivatingProcessLauncher/` | Windows 辅助启动器（隔离桌面、Windows Job 进程树锁与文件校验） |
| `HiddenWindowHost/` | 隐藏窗口宿主辅助程序 |
| `OfflineStartupHook/` | 游戏离线启动阶段探针钩子 |
