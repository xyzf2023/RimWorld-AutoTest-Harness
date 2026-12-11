# RimWorld AutoTest Harness

<p align="right"><a href="README.md">简体中文</a> | <strong>English</strong></p>

RimWorld AutoTest Harness is a local testing and save-performance diagnostic framework for Windows RimWorld 1.7 mod development. It launches isolated game copies, runs C# test cases or XML test plans (for example, finding a pawn, reading its state, and asserting the result), collects logs and screenshots, and resets the slot afterward without touching your Steam installation or player saves. You can drive it from the CLI, the local Web Control Panel, or the built-in MCP server.

> [!TIP]
> AI agents should read only the guide that matches the task to avoid context bloat:
> - First-time setup on a fresh machine: read [First-Time Setup Guide](docs/FIRST_TIME_SETUP.md) only. It asks for your RimWorld path, data directory, slot count, and concurrency limit.
> - Daily test authoring, execution, and diagnostics: read [Agent Guide](docs/AGENT_GUIDE.md). Prefer the 17 built-in MCP tools when connected.

## Highlights

- Write C# test cases for complex logic, or declarative XML plans with `<Matrix>` parameter expansion for routine checks and batch comparisons without writing code.
- Run the built-in `Harness.Smoke.ModAudit` smoke check without custom cases: it loads a map, advances 60 ticks, summarizes active mod Def counts, runs global silent cost-list and recipe integrity checks, and asserts zero new error logs.
- Use `Headless` mode for pure logic runs without a GPU, and `NoWindow` for off-screen UI interaction, 1280×720 screenshots, and frame-time profiling.
- Keep one RimWorld process alive across multiple XML plans with warm runtime sessions and in-process baseline save resets.
- Define custom maps, pawns, resources, skills, and research in a single JSON start preset.
- Profile any existing `.rws` save at Paused, 1x, and 3x speeds to pinpoint top-cost mods, methods, and GC allocations.
- Switch between **Standard Pool Mode** (default, full slot isolation, with configurable stale-slot recovery `Manual` / `AutoRecover`) and **Lightweight Direct Mode** (zero game copy, all mods junction-linked, no slot sync required; supported for both single runs and warm sessions) via CLI or the Web Control Panel.
- Control runs from your browser via `start-panel.bat` (with Light/Dark themes and an EN/中文 toggle), or let AI agents call the 17 built-in MCP tools directly.

## Architecture

```mermaid
flowchart LR
    U["You / AI Agent"] --> L["Launcher / Web Panel / MCP"]
    L --> P["Game Pool (Isolated Slots)"]
    L --> C
    P --> G["RimWorld 1.7 + Harness Mod"]
    C["Controller (XML Runner)"] <-->|"Local Named Pipe"| G
    G --> E["Evidence: Results, Logs, Screenshots"]
```

Every test runs in an isolated copy inside your dedicated test data directory, so your normal Steam game and personal saves stay untouched.

## Quick start

> [!NOTE]
> This repository ships the open-source testing framework and prebuilt Harness binaries, **without any RimWorld game files, DLCs, or third-party mods**. You must supply your own legitimate RimWorld 1.7 Steam installation and Harmony.

You need Windows 10/11, the .NET 10 Runtime (or the .NET 10 SDK if rebuilding from source; `.NET Framework 4.7.2` reference assemblies are restored automatically), a Steam copy of RimWorld 1.7 with Harmony, and an empty dedicated data directory. Daily commands work in Windows PowerShell 5.1, while the `tests/` offline regression suite requires PowerShell 7.4+ (`pwsh`).

```powershell
$env:RIMWORLD_DIR = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
# Optional: rebuild from source if modifying code or after a RimWorld update
.\build.bat --no-pause

# 1. Bind a dedicated empty data directory (first time only)
.\launcher\configure-storage.ps1 -DataRoot 'C:\RimWorld-AutoTest-Data'

# 2. Configure pool capacity & sync Slot 1 (first time only)
.\launcher\game-pool.ps1 -Action Configure -SlotCount 1 -MaxConcurrency 1
.\launcher\game-pool.ps1 -Action Sync -SlotNumber 1

# 3. Run the built-in self-test
.\launcher\run-tests.ps1 -Profile default -Case 'Harness.SelfTest.Basic'
```

Prefer zero game copying and a 1-minute setup? After binding your dedicated data directory (`configure-storage.ps1`), switch to **Lightweight Direct Mode** (direct Steam launch + junction-linked mods, no slot sync required; run data defaults to `<DataRoot>/lightweight/` and pauses if the bound volume is offline or mismatched):

```powershell
.\launcher\configure-mode.ps1 -Mode Lightweight -RimWorldPath 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld'
.\launcher\run-tests.ps1 -Profile default -Case 'Harness.SelfTest.Basic'
```

If you prefer a visual interface, double-click `start-panel.bat` in the repository root (or run `.\launcher\panel.ps1`) to open the local Web Control Panel in your browser.

## Repository layout

| Path | Purpose | Need to touch? |
| --- | --- | :---: |
| `start-panel.bat` / `build.bat` | Launch Web Control Panel / Rebuild framework | Double-click |
| [examples/](examples/README.md) | Ready-to-use XML plans, JSON presets, and C# case templates | Copy templates |
| [profiles/](profiles/README.md) | Mod load-order profiles (`ModsConfig.xml`) | When adding mods |
| [launcher/](launcher/README.md) | PowerShell entry points for runs, warm sessions, pool management, and save profiling | CLI / AI agents |
| [docs/](docs/README.md) | Guides, XML reference, MCP setup, and AI agent handbooks | Reference |
| [src/](src/README.md) | C# source code (`Core`, `Controller`, `Automation`, `Panel`, `Mcp`) | Optional |
| `mod/` | In-game Harness mod shell and compiled assembly | Optional |
| [tools/](tools/README.md) · [tests/](tests/README.md) | Build helpers and offline framework smoke tests | Optional |

## Common tasks

| Goal | Where to look |
| --- | --- |
| Write C# test cases for your mod | [Third-Party Case Example](examples/ThirdPartyCase/README.md) · [Setup](docs/AGENT_GUIDE.md#业务-mod-的-c-用例) |
| Write XML test plans | [Step Lookup (`find-step`)](docs/AGENT_GUIDE.md#离线查找-xml-步骤) · [XML Syntax](docs/TEST_PLAN_XML_V1.md) · [XML Authoring Skill](.agents/skills/rimworld-xml-test-authoring/SKILL.md) |
| Reuse one game process across plans | [Warm Runtime Session](docs/AGENT_GUIDE.md#在常驻会话运行-xml-计划) |
| Prepare custom map / pawn scenarios | [Start Presets](docs/AGENT_GUIDE.md#用预设准备测试场景) |
| Find which mod lags a save | [Save Performance Profiling](docs/AGENT_GUIDE.md#测量现有存档的性能) |
| Use Web Panel or MCP Server | [Web Panel](docs/CONTROL_PANEL.md) · [MCP Server (17 Tools)](docs/MCP_SERVER.md) |
| Read results and exit codes | [Result Inspection](docs/AGENT_GUIDE.md#查看结果) |

## Feature status (RimWorld 1.7)

| Capability | Status | Notes |
| --- | --- | --- |
| Headless Mode (`Headless`) | ✅ Verified | Self-test, exact tick stepping, save/load, zero GPU |
| Off-Screen UI (`NoWindow`) | ✅ Verified | Real UI clicks, 1280×720 screenshots; `Foreground` for visual observation |
| Isolated Desktop (`HiddenUI`) | ✅ Verified | Verified on 1.7.5028 rev893 (zero focus stealing, self-test PASS, clean exit & slot reset) |
| Warm Sessions & Start Presets | ✅ Verified | Process reuse, strong baseline reset, Biotech presets |
| XML Matrix & Validation Diagnostics | ✅ Verified | Verified on 1.7.5028 rev893 (`<Matrix>` expansion, XML line/column error suggestions, runtime check hints, and `logSummary`) |
| Smoke Audit & Linked Mod Source | ✅ Verified | Verified on 1.7.5028 rev893 (junction `-ModSource` with default-on `-AllowLinkedModSource`, `Harness.Smoke.ModAudit` 60-tick run & silent cost-list/recipe checks) |
| Save Performance Diagnostics | ✅ Verified | Paused / 1x / 3x sampling, `-Deep` mod/method attribution, dedicated Web Panel tab |
| Web Control Panel & MCP Server | ✅ Verified | Offline regression, 17 MCP tools (including `harness_configure_mode`), and live agent deployment verified |
| Lightweight Direct Mode | ✅ Verified | Verified on 1.7.5028 rev893 (zero game copy, junction-linked mods, isolated Profile/logs, single-process lock, and warm session reuse/switch) |

## Documentation map

| Document | Description |
| --- | --- |
| [First-Time Setup Guide](docs/FIRST_TIME_SETUP.md) | Fresh machine deployment and MCP setup prompt |
| [Agent Guide](docs/AGENT_GUIDE.md) | Daily commands, MCP workflow, pass criteria, and exit codes |
| [Build & Storage](docs/BUILD_AND_STORAGE.md) | Build cache, storage binding, and game pool capacity |
| [XML TestPlan V1](docs/TEST_PLAN_XML_V1.md) | XML schema and [domain step reference](docs/test-plan) |
| [Native Runtime](docs/NATIVE_RUNTIME.md) · [Warm Session](docs/WARM_RUNTIME_SESSION.md) · [Start Presets](docs/START_PRESETS.md) | Runtime architecture and session lifecycle |
| [Control Panel](docs/CONTROL_PANEL.md) · [MCP Server](docs/MCP_SERVER.md) | Local browser UI and 17-tool stdio MCP server |

## License

Released under the [MIT License](LICENSE).
