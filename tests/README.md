# Harness 回归检查

从仓库根目录运行。准备真实游戏前，先按[首次使用](../docs/AGENT_GUIDE.md#第一次使用)绑定测试盘并核对槽位。需要 Controller 或 Harness DLL 的检查使用当前工作树对应的构建产物。

## 分层离线入口

入口需要 PowerShell 7.4 或更高版本（涉及 .NET 10 程序集的检查需要相应运行时，推荐仓库当前的 PowerShell 7.6）。[test-inventory.json](test-inventory.json) 是唯一分层清单，覆盖根目录全部 140 个 `.ps1`，以及 `helpers/` 的 6 个脚本和 `history/` 的 1 个脚本，共 147 项。新增或重命名脚本时必须同步清单。

| 分类 | 脚本数 | 定位及执行范围 |
| --- | ---: | --- |
| `fast` | 18 | 核心离线快检，包括注册表、全量元数据、隔离账本、恢复策略、协议、计划执行、批量只读、管道夹具和清单自检。串行目标为 1～2 分钟；批量检查仅走 `BatchOnly`，跳过完整服务端测试的 121 秒空闲等待。 |
| `static` | 41 | 源码、文档、资产及静态契约检查；部分需当前构建产物或游戏引用程序集。 |
| `extended` | 75 | 其余全量离线检查，包括长等待、构建流水线、进程替身、Reader/Hook/Plan 夹具；可能需要额外输入。 |
| `live` | 5 | 三个实机入口 `testplan-runtime-smoke.ps1`、`semantic-runtime-smoke.ps1`、`scene-runtime-smoke.ps1`，以及依赖实机的关闭/桌面观察辅助脚本。所有离线套件均硬性排除。 |
| `utility` | 8 | 包装器、被调用的夹具、清单公共实现和需指定旧证据的历史复核；不独立执行。 |

```powershell
$env:RIMWORLD_DIR = 'D:\steam\steamapps\common\RimWorld'
pwsh -NoProfile -File .\tests\run-offline-checks.ps1 -ListOnly
pwsh -NoProfile -File .\tests\run-offline-checks.ps1 -Suite fast
pwsh -NoProfile -File .\tests\run-offline-checks.ps1 -Suite static
pwsh -NoProfile -File .\tests\run-offline-checks.ps1 -Suite extended
pwsh -NoProfile -File .\tests\run-offline-checks.ps1 -Suite offline-all
```

省略 `-Suite` 时执行 `fast`。`offline-all` 是 `fast + static + extended`，每项只执行一次。`-ListOnly` 显示全部分类及数量，不构建、不执行测试，也不要求挂载测试盘。执行前先验证清单覆盖、唯一性、路径和实机分类；引用游戏启动器的离线例外（仅源码/AST 检查或临时游戏替身）还必须匹配清单中的 `offlineReviewSha256`。修改这些脚本后，须重新检查实际调用路径、确认仍为离线用途，再更新内容摘要；摘要用于防止旧的离线审阅结论被静默沿用。

执行套件必须使用本机已绑定的专用测试数据目录，拒绝 `RATH_DATA_ROOT` / `RATH_RECORDS_ROOT` 覆盖。入口沿用存储框架的卷身份、空间、写权限及重解析点门禁，每项通过 `invoke-check.ps1` 在独立非交互进程中串行执行。逐项日志及含退出码、耗时的 `summary.json` 保存在测试盘 `tasks/offline-checks/<GUID>/`；`TEMP` / `TMP` 使用 `tasks/checks/<GUID>/`。脚本自己生成的其他夹具沿用其测试盘目录。任一检查失败或前置输入缺失时继续汇总其余离线项，入口最终返回 1；全部成功返回 0。

清单给已有输出参数填入本轮测试盘目录，给 `ControllerExe` 填入仓库当前产物。需要 Reader JSON、样本或 Hook 引用的检查会在清单说明中列出必填输入，缺失时记为 `BLOCKED`，不会弹出参数提示，也不会自动运行游戏来补证据。可用 `-InputsFile <JSON路径>` 提供按脚本名索引的参数对象，参数值使用字符串；自定义输出仍须落在绑定盘的 `tasks/` 或 `runs/`，不能写游戏池。例如为扩展套件提供：

```json
{
  "counted-resource-plan-offline.ps1": {
    "ReaderEvidence": "E:\\RimWorld-AutoTest-Harness\\tasks\\reader-inputs\\evidence.json"
  }
}
```

其他需要输入的扩展项也须分别提供参数，不能把 `offline-all` 的部分通过当作全量验收。`test-inventory-smoke.ps1` 纳入 `fast`，同时验证重复、漏登、失效路径、实机混入及离线审阅摘要失效等拒绝路径。

元数据和账本回归已校准 `m27b-metadata-smoke.ps1` 与 `m27b31-ledger-smoke.ps1` 的旧 31 步断言：按全量注册表检查元数据、读写分类及已知枚举/边界，保持基础步骤的精确分类；仅恢复适配器和所有权观察者采用明确的预期集合，包含 `EnsureDebugState`。原有 PureRead 不入账、失败写步骤保持可能变更、适配器不能伪造证明、跨基线外部产物存活等行为断言继续执行。

公共模拟管道夹具使用可取消任务等待，避免关闭由任务持有、可能被同步完成路径复用的等待句柄。`native-agent-fixture-smoke.ps1` 覆盖 128 次连续连接、停止取消及取消后重新监听，兼容 Windows PowerShell 5.1 和 PowerShell 7；它覆盖 `testplan-smoke.ps1` 曾出现的句柄已释放异常。

## 通用检查

| 使用场景 | 入口和输入 |
| --- | --- |
| 默认 profile、精简开局、常驻计划模式 | [lean-bootstrap-smoke.ps1](lean-bootstrap-smoke.ps1)、[warm-session-smoke.ps1](warm-session-smoke.ps1)。读取源码及公开示例，可在构建前检查。 |
| Controller 的 XML、参数校验和管道协议 | [testplan-smoke.ps1](testplan-smoke.ps1)、[protocol-smoke.ps1](protocol-smoke.ps1)。使用已构建的 Controller，后者用模拟命名管道。 |
| 游戏端工具清单和请求校验 | [native-tool-catalog-smoke.ps1](native-tool-catalog-smoke.ps1)。在可加载 .NET 10 程序集的 PowerShell 中使用 Harness DLL 及 RimWorld 安装提供的引用 DLL。 |
| 长连接、只读排空、日志边界与历史文档路径 | [runtime-agent-reuse-smoke.ps1](runtime-agent-reuse-smoke.ps1)、[runtime-log-baseline-smoke.ps1](runtime-log-baseline-smoke.ps1)、[docs-archive-smoke.ps1](docs-archive-smoke.ps1)。使用源码替身及模拟命名管道，前两者需要当前构建的 Controller；不启动真实游戏。 |
| 槽位、MOD 输入与启动回执 | [game-pool-smoke.ps1](game-pool-smoke.ps1)、[pool-mod-source-smoke.ps1](pool-mod-source-smoke.ps1)、[launch-stage-receipts-smoke.ps1](launch-stage-receipts-smoke.ps1)。使用测试夹具验证并发、快照及身份关联。回执检查可传 `-ControllerExe`，一并核对 Controller 产生的回执。 |
| 实机 XML 或语义接口 | [testplan-runtime-smoke.ps1](testplan-runtime-smoke.ps1)、[semantic-runtime-smoke.ps1](semantic-runtime-smoke.ps1)、[scene-runtime-smoke.ps1](scene-runtime-smoke.ps1)。传入 Steam 游戏路径和适用的 `-Profile`，并按实机运行约定使用固定游戏池。 |

`*Reader/`、`*Plan/` 与 [`helpers/`](helpers) 提供可复用夹具。需要 `-ReaderEvidence` 的离线验证以对应夹具生成的 JSON 为输入。

## 临时文件和结果

使用 [invoke-check.ps1](invoke-check.ps1) 可以把脚本使用的 `TEMP`、`TMP` 设到绑定测试盘的 `tasks/checks/<GUID>/`。包装器打印该目录，并支持用 `-Arguments` 传入脚本参数。脚本自行指定的输出目录由脚本参数决定。

```powershell
.\tests\invoke-check.ps1 -Script .\tests\protocol-smoke.ps1
```

生成用例输入、模拟数据和一次性辅助文件时，使用测试盘的 `tasks/<任务名>/`。实机完整日志和原始证据写入测试盘的 `runs/<RunId>/`，随常驻计划执行保存的结果位于 `runs/WarmRuns/`。从仓库的 `runs/records/<RunId>.json` 可以追溯实机运行和证据相对路径。启动回执夹具默认输出到测试盘 `runs/e01-smoke-<GUID>/`，MOD 输入夹具输出到 `runs/pool-input-check-<GUID>/`。脚本的终端输出会给出本次证据目录。

## 历史验收复核

[`history/`](history) 保存针对特定历史记录的复核入口。当前的 [launch-stage-receipts-review.ps1](history/launch-stage-receipts-review.ps1) 需要原始 `r07-e468847b/` 与 `r05-a01652ef/`，分别复核 CE 在启动游戏前的依赖阻断，以及 MAP 已加载后在 Def 预检阻断的证据。`-HistoricalRunsRoot` 指定旧 `runs/` 的位置，`-OutputDirectory` 指定测试盘上的新目录。脚本读取旧件并在新目录记录带来源散列的归一化回执。

```powershell
. .\launcher\lib\HarnessStorage.ps1
$review = Get-HarnessTaskRoot -Name ('launch-stage-review-' + [guid]::NewGuid().ToString('N'))
.\tests\history\launch-stage-receipts-review.ps1 -HistoricalRunsRoot .\runs -OutputDirectory $review
```

## 文档入口回归

[docs-archive-smoke.ps1](docs-archive-smoke.ps1) 检查 26 份历史归档、硬路径与快照说明，并检查 [README](../README.md)、[XML 核心入口](../docs/TEST_PLAN_XML_V1.md)、全部 `docs/test-plan/*.md`、归档索引及本轮专题的相对链接与入口锚点。README 体积上限为 25 KiB，XML 核心入口为 20 KiB。子文档在尚未暂存时也纳入检查。

```powershell
pwsh -NoProfile -File .\tests\docs-archive-smoke.ps1
pwsh -NoProfile -File .\tests\test-inventory-smoke.ps1
```

静态契约按当前架构校验：第五次自适应采样须与首次绑定相同且差分无变化；组件、进程宿主和服务端日志不得直接引用原始令牌；provenance 同时覆盖整个 Core 与 Controller 的已提交/未提交变化；MAP 计划交给真实 Controller 离线判定，未授权 profile 保持 NoWindow，并拒绝显式 Headless。`public-api-smoke.ps1` 的 `RimWorldPath` 默认值沿用 `$env:RIMWORLD_DIR`；设置后可直接运行 static 套件。
