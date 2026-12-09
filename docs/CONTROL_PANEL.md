# 本地控制面板

[返回项目入口](../README.md)

构建完成后运行以下命令，打开浏览器中的本地面板。面板仅监听 `127.0.0.1`，默认由系统选择空闲端口，并在终端打印 `PANEL_URL`。

```powershell
.\launcher\panel.ps1
# 固定端口并手动打开终端打印的地址
.\launcher\panel.ps1 -Port 8765 -NoBrowser
# 预选仓库外的 profile，游戏目录也可沿用 RIMWORLD_DIR
.\launcher\panel.ps1 -ProfilePath 'D:\MyMod\tests\profile' -RimWorldPath $env:RIMWORLD_DIR
```

面板集中展示环境和存储状态、profile、XML 计划、单轮测试、常驻会话与运行结果。操作提交给现有 `run-tests.ps1`、`warm-session.ps1` 和 Controller；测试盘绑定、输入核验、游戏池租约与退出复位仍由原入口负责。打开面板不会启动游戏。数据盘离线时保留本地摘要的查看入口，实际运行和需要写入数据盘的操作仍会暂停。

面板与 MCP 的存储状态及写入校验由 Automation 在进程内完成，保留原有目录模式、卷和目录身份、磁盘预留及写入探针契约，不再为这些查询启动 PowerShell。`PanelBridge.ps1` 的 `Status`、`ValidateWrite` 和 `Launch` 命令行入口继续可用。

前端随 Panel 程序内嵌，无需 Node.js 或前端构建命令。面板已实机验证前端页面加载及环境、Profile、计划模板、运行列表/证据与存档性能状态查询接口；实机结论仅适用于对应记录中的游戏版本与用例。

如需单独生成便于直接双击或随发布包分发的单文件 `.exe`，可运行 [tools/publish-panel-exe.ps1](../tools/publish-panel-exe.ps1)：

```powershell
# 框架依赖单文件（体积小，需要本机已安装 .NET 10 / ASP.NET Core 10 运行时）
.\tools\publish-panel-exe.ps1
# 输出：bin\panel-release\RimWorldAutoTestHarness.Panel.exe

# 自包含单文件（免装 .NET 运行时，适合分发给未装 SDK 的机器）
.\tools\publish-panel-exe.ps1 -SelfContained
# 输出：bin\panel-release-self-contained\RimWorldAutoTestHarness.Panel.exe
```

直接双击上述 `.exe`（或 `bin\panel\RimWorldAutoTestHarness.Panel.exe`）会自动向上定位 Harness 仓库并打开默认浏览器；命令行或脚本调用需要抑制自动弹窗时，可传 `--no-browser`。
