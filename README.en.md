# RimWorld AutoTest Harness

<p align="right"><a href="README.md">简体中文</a> | <strong>English</strong></p>

**One-click automated testing for RimWorld 1.7 mods: launch isolated game slots, execute C# cases or XML plans, collect evidence, and reset cleanly.**

RimWorld AutoTest Harness is a local automated testing and save-performance diagnostic framework for Windows RimWorld 1.7 mod development. Write complex checks in C# or zero-code XML test plans ("find pawn → read state → assert result"), run them in isolated game copies without touching your real Steam installation or player saves, and operate everything via CLI, local Web Control Panel, or built-in MCP Server.

> [!TIP]
> **For AI Agents (split reading to avoid context bloat)**:
> - **First-time setup / fresh machine deployment** → Read [First-Time Setup Guide](docs/FIRST_TIME_SETUP.md) only (prompts for RimWorld path, data directory, slot count, and concurrency limit).
> - **Daily test authoring, execution & diagnostics** → Read [Agent Guide](docs/AGENT_GUIDE.md) (16 built-in MCP tools preferred when connected).

## Highlights

- **Two Ways to Write Tests**: C# test cases for deep logic; declarative XML plans with `<Matrix>` parameter expansion for fast zero-code checks and batch comparisons.
- **One-Click Smoke Audit**: Built-in `Harness.Smoke.ModAudit` verifies map entry, advances 60 ticks, summarizes active mod Def counts, runs global silent cost-list/recipe integrity checks, and asserts zero new error logs without writing custom cases.
- **Background & Headless Modes**: `Headless` for zero-GPU pure logic runs; `NoWindow` for off-screen UI interaction, 1280×720 screenshots, and frame-time profiling.
- **Warm Runtime Sessions**: Keep one RimWorld process alive across multiple XML plans with fast in-process baseline save resets.
- **JSON Start Presets**: Define custom maps, pawns, resources, skills, and research in a single JSON file.
- **Save Performance Diagnostics**: Profile any existing `.rws` save across Paused / 1x / 3x speeds and pinpoint top-cost mods, methods, and GC allocations.
- **Web Control Panel & MCP Server**: Manage everything visually in your browser (`start-panel.bat`, with Light/Dark theme and EN/中文 toggle) or let AI agents drive 16 built-in MCP tools directly.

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

Every test runs in an isolated copy inside your dedicated test data directory, leaving your normal Steam game and personal saves untouched.

## Quick Start

> [!NOTE]
> This repository ships the open-source testing framework and prebuilt Harness binaries, **without any RimWorld game files, DLCs, or third-party mods**. You must supply your own legitimate RimWorld 1.7 Steam installation and Harmony.

**Requirements**: Windows 10/11, .NET 10 Runtime (or .NET 10 SDK if rebuilding from source; `.NET Framework 4.7.2` reference assemblies are restored automatically), Steam RimWorld 1.7 + Harmony, and an empty dedicated data directory. (Daily commands work with built-in Windows PowerShell 5.1; running the `tests/` offline regression suite requires PowerShell 7.4+ `pwsh`.)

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

Prefer a visual interface? Just **double-click `start-panel.bat`** in the repository root (or run `.\launcher\panel.ps1`) to launch the local Web Control Panel in your browser.

## Repository Layout

| Path | Purpose | Need to touch? |
| --- | --- | :---: |
| `start-panel.bat` / `build.bat` | Launch Web Control Panel / Rebuild framework | **Double-click** |
| [examples/](examples/README.md) | Ready-to-use XML plans, JSON presets, and C# case templates | Copy templates |
| [profiles/](profiles/README.md) | Mod load-order profiles (`ModsConfig.xml`) | When adding mods |
| [launcher/](launcher/README.md) | PowerShell entry points for runs, warm sessions, pool & save profiling | CLI / AI agents |
| [docs/](docs/README.md) | Guides, XML reference, MCP setup & AI agent handbooks | Reference |
| [src/](src/README.md) | C# source code (`Core`, `Controller`, `Automation`, `Panel`, `Mcp`) | Optional |
| `mod/` | In-game Harness mod shell and compiled assembly | Optional |
| [tools/](tools/README.md) · [tests/](tests/README.md) | Build helpers and offline framework smoke tests | Optional |

## Common Tasks

| Goal | Where to look |
| --- | --- |
| Write C# test cases for your mod | [Third-Party Case Example](examples/ThirdPartyCase/README.md) · [Setup](docs/AGENT_GUIDE.md#业务-mod-的-c-用例) |
| Author XML test plans | [Step Lookup (`find-step`)](docs/AGENT_GUIDE.md#离线查找-xml-步骤) · [XML Syntax](docs/TEST_PLAN_XML_V1.md) · [XML Authoring Skill](.agents/skills/rimworld-xml-test-authoring/SKILL.md) |
| Reuse one game process across plans | [Warm Runtime Session](docs/AGENT_GUIDE.md#在常驻会话运行-xml-计划) |
| Prepare custom map / pawn scenarios | [Start Presets](docs/AGENT_GUIDE.md#用预设准备测试场景) |
| Find which mod lags a save | [Save Performance Profiling](docs/AGENT_GUIDE.md#测量现有存档的性能) |
| Use Web Panel or MCP Server | [Web Panel](docs/CONTROL_PANEL.md) · [MCP Server (16 Tools)](docs/MCP_SERVER.md) |
| Read results & exit codes | [Result Inspection](docs/AGENT_GUIDE.md#查看结果) |

## Feature Status (RimWorld 1.7)

| Capability | Status | Notes |
| --- | --- | --- |
| Headless Mode (`Headless`) | ✅ Verified | Self-test, exact tick stepping, save/load, zero GPU |
| Off-Screen UI (`NoWindow`) | ✅ Verified | Real UI clicks, 1280×720 screenshots; `Foreground` for visual observation |
| Isolated Desktop (`HiddenUI`) | ⏳ Pending | Pending 1.7 live acceptance |
| Warm Sessions & Start Presets | ✅ Verified | Process reuse, strong baseline reset, Biotech presets |
| XML Matrix & Validation Diagnostics | 🟡 Offline Verified | Supports `<Matrix>` expansion, XML line/column error suggestions, runtime check hints, and `logSummary` |
| One-Click Smoke Audit & Linked Mod Source | ⏳ Pending | `Harness.Smoke.ModAudit` (with cost-list/recipe silent checks) and default-on `-AllowLinkedModSource` built & offline-checked; pending live acceptance |
| Save Performance Diagnostics | ✅ Verified | Paused / 1x / 3x sampling, `-Deep` mod/method attribution, dedicated Web Panel tab |
| Web Control Panel & MCP Server | ✅ Verified | Offline regression + 16 MCP tools + live agent deployment verified |

## Documentation Map

| Document | Description |
| --- | --- |
| [First-Time Setup Guide](docs/FIRST_TIME_SETUP.md) | Step-by-step fresh deployment + MCP setup prompt |
| [Agent Guide](docs/AGENT_GUIDE.md) | Daily commands, MCP workflow, pass criteria & exit codes |
| [Build & Storage](docs/BUILD_AND_STORAGE.md) | Build cache, storage binding & game pool capacity |
| [XML TestPlan V1](docs/TEST_PLAN_XML_V1.md) | XML schema and [domain step reference](docs/test-plan) |
| [Native Runtime](docs/NATIVE_RUNTIME.md) · [Warm Session](docs/WARM_RUNTIME_SESSION.md) · [Start Presets](docs/START_PRESETS.md) | Runtime architecture & session lifecycle |
| [Control Panel](docs/CONTROL_PANEL.md) · [MCP Server](docs/MCP_SERVER.md) | Local browser UI and 16-tool stdio MCP server |

## License

Released under the [MIT License](LICENSE).
