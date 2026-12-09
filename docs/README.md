# `docs/` — 文档与说明中心

- **第一次用、想快速了解全貌**：先看根目录的 [README.md](../README.md)。
- **让 AI 从零部署 / 初始化新电脑**：只把 [FIRST_TIME_SETUP.md](FIRST_TIME_SETUP.md) 喂给 AI（避免上下文污染）。
- **日常让 AI 帮你写测试、跑测试**：把 [AGENT_GUIDE.md](AGENT_GUIDE.md) 喂给 AI。

## 核心指南（顶层）

| 文档 | 内容 |
| --- | --- |
| [FIRST_TIME_SETUP.md](FIRST_TIME_SETUP.md) | 首次部署与配置指南（先询问路径、槽位与并发上限，再按 5 步执行） |
| [AGENT_GUIDE.md](AGENT_GUIDE.md) | 日常全部标准命令、通过判定、槽位规则和结果解读（给 AI 与开发者） |
| [BUILD_AND_STORAGE.md](BUILD_AND_STORAGE.md) | 编译构建选项、数据目录绑定与游戏池维护 |
| [TEST_PLAN_XML_V1.md](TEST_PLAN_XML_V1.md) | XML 测试计划核心语法与分领域导航 |
| [CONTROL_PANEL.md](CONTROL_PANEL.md) | 浏览器本地控制面板用法与安全边界 |
| [MCP_SERVER.md](MCP_SERVER.md) | 把本工具接入 AI 客户端（MCP）的配置说明 |
| [WARM_RUNTIME_SESSION.md](WARM_RUNTIME_SESSION.md) | 常驻会话的复用与同进程复位机制 |
| [START_PRESETS.md](START_PRESETS.md) | 用 JSON 快速生成测试地图与初始资源 |
| [NATIVE_RUNTIME.md](NATIVE_RUNTIME.md) | 原生运行时架构与当前版本实测边界 |
| [GAME_POOL_REBOOT_RECOVERY.md](GAME_POOL_REBOOT_RECOVERY.md) | 异常中断或重启后的槽位恢复规则 |

## 子目录

- [test-plan/](test-plan/)：按游戏领域拆分的 XML 步骤参考（如小人、物品、战斗、界面、帧性能等）。
- `specs/`：底层通信协议、探针安全策略与专项技术规格（日常使用不必通读，交给 AI 按需查阅即可）。
