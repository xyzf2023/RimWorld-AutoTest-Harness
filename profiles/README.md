# `profiles/` — 测试用 MOD 清单配置

RimWorld 每次启动要加载哪些 DLC 和 MOD，由这里的 **Profile（配置文件）** 决定。这样做的好处是：**完全不会改动你平时玩游戏的 MOD 列表和存档**。

## 内置通用配置

| 目录 | 启用了什么 | 适用场景 |
| --- | --- | --- |
| `default/` | 仅 Harmony + 原版 Core + Harness | 首次自测、不依赖 DLC 的基础测试 |
| `biotech/` | 在 `default` 基础上增加 Biotech DLC | 机械师、机械体相关测试与预设 |
| `third-party-example/` | 第三方业务 MOD 接入示例配置 | 参考如何把你自己的 MOD 加进来 |

## 给自己的 MOD 配一份清单

最省事的方法：直接复制一份 `default/` 改个名字（或者让 AI 帮你建），把你的 MOD `packageId` 加进 `Config/ModsConfig.xml` 即可。你也可以把 Profile 直接放在自己 MOD 仓库里，运行时用 `-ProfilePath` 指向它。

> `Prefs.xml.template` 是游戏基础设置模板，平时无需手动修改。
