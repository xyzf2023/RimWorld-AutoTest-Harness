# RimBridge Direct Controller

> 本文为 1.6 阶段形成的协议/能力基线，1.7 现行运行时、命名管道与实文件快照请以 [docs/NATIVE_RUNTIME.md](../NATIVE_RUNTIME.md) 和 [README.md](../../README.md) 为准。旧阶段的 PASS / NOT RUN、版本、工具数量与源码结论仅适用于原记录；不得据此推导当前版本验收状态。
>
> 1.7 的正式控制链为 Controller → 原生 RuntimeAgent → 当前用户本地命名管道 → Harness Mod 主线程；已替代 Direct GABP / RimBridgeServer 生产入口。下文保留的旧端口、companion、部署和执行命令仅供历史复核。

The Direct Controller lets the Harness talk to RimBridgeServer through the
Game Agent Bridge Protocol (GABP) **without GABS and without MCP**. It is a
separate console application (`Harness.Controller`) that runs on the local
machine, discovers the bridge endpoint of the current isolated run, connects
over loopback, and exposes a small, script-friendly CLI.

```text
Codex / local scripts
        |
        | launcher/bridge.ps1 or launcher/run-tests.ps1 -Bridge
        v
RimWorld AutoTest Harness
        |
        +-- existing Launcher / Case Runtime (unchanged without -Bridge)
        +-- Harness.Controller (Direct GABP client)
                |
                | GABP over 127.0.0.1
                v
           RimBridgeServer (RimWorld mod)
                |
                v
              RimWorld
```

## Implementation status

M2.5-C Direct GABP integration is **accepted** against a real RimWorld
Runtime (RimBridgeServer 2.1.0 standalone, no GABS, no MCP):

```text
Implementation: ✅
Compile validation: ✅
Runtime validation: ✅
Acceptance: PASS
```

Proven chain:

```text
Codex / CI / local scripts
        ↓
Harness Launcher
        ↓
Harness.Controller
        ↓ Direct GABP / 127.0.0.1
RimBridgeServer
        ↓
RimWorld
```

GABS is now an **optional diagnostic / protocol reference / manual exploration
tool** only. It is not a production dependency of the Harness runtime chain.

Runtime evidence summary: `bridgeRequired`/`WAITING_BRIDGE` gate PASS,
`BridgeReady.json` before case start PASS, `Harness.SelfTest.Basic` PASS,
No-Bridge M1/M2 regression PASS, `pause_game`/`step_game_ticks(3)` exact +3
(ticksGame 295 → 298), `list_logs`/`list_operations`/`get_bridge_status` PASS,
Controller reconnect PASS, no-RimBridge `-Bridge` produces the expected
infrastructure failure, and structured artifacts contain zero token leakage.

## 历史构建（1.6）

`build.bat` also builds `src/Harness.Controller` and produces:

```text
bin/controller/RimWorldAutoTestHarness.Controller.exe
```

The controller targets `.NET Framework 4.7.2` like the rest of the repository
and has no NuGet dependencies.

## 历史用法（1.6）

Every command needs the run directory that contains this run's `Player.log`:

```powershell
.\launcher\bridge.ps1 <run-dir> <command> [options]
```

Supported commands:

| Command | Purpose | Key options |
| --- | --- | --- |
| `discover` | Print the discovered endpoint (never the token) | |
| `status` | Connect, hello, tools/list, `rimbridge/get_bridge_status` | |
| `tools` | List tool names (default) or descriptors with `--detail` | `--detail` |
| `call` | Call any bridge tool | `--tool NAME --args-json '{...}'` |
| `pause` | `rimworld/pause_game` (defaults to pause=true) | `--pause true/false` |
| `step` | `rimworld/step_game_ticks` | `--ticks N` |
| `logs` | `rimbridge/list_logs` | `--limit N --after-sequence S` |
| `operations` | `rimbridge/list_operations` | `--limit N --expand-results true` |
| `debug-ready` | `rimworld/start_debug_game_ready` | `--readiness R --pause-if-needed true` |
| `wait-loaded` | `rimworld/wait_for_game_loaded` | `--readiness R` |
| `game-info` | `rimworld/get_game_info` | |
| `prepare` | Connect + hello + capability check + status/game info (used by the Launcher with `-Bridge`) | `--pause`, `--step-ticks N`, `--debug-ready` |

Common options: `--discover-timeout SECONDS` (default 120), `--connect-timeout
SECONDS` (default 10), `--request-timeout SECONDS` (default 60),
`--max-result-chars N` (default 8192), `--max-detail-chars N` (default 32768),
`--full`, `--verbose`.

Output is compact JSON. Large payloads are truncated by default. `tools
--detail` has a whole-output budget (`--max-detail-chars`); when the budget is
exhausted the output includes `"truncated": true` instead of silently printing
unbounded descriptors. The bridge token is never printed and never persisted by
the controller.

## 历史启动集成与 Bridge 前置门禁（1.6）

```powershell
.\launcher\run-tests.ps1 `
  -RimWorldPath "D:\steam\steamapps\common\RimWorld" `
  -Profile "rimbridge-harness" `
  -Case "Harness.SelfTest.Basic" `
  -Bridge
```

With `-Bridge`, the Launcher writes `"bridgeRequired": true` into
`TestRequest.json`. Harness.Core enters `WAITING_BRIDGE` after `GAME_READY` and
does **not** start case discovery/running until the Launcher has completed
Direct GABP prepare. The Launcher:

```text
sees GAME_READY / WAITING_BRIDGE
    -> runs "controller run prepare" once
    -> success: writes BridgeReady.json, Harness proceeds
    -> failure: writes LauncherError.json (BRIDGE_PREPARE_FAILED),
                terminates RimWorld, exit code 2
```

Therefore `-Bridge` now means Direct GABP prepare is a hard infrastructure
success condition: a Case PASS with no successful prepare is impossible
because cases cannot start before `BridgeReady.json` exists. The in-game gate
has a long last-resort timeout (600s) so a broken Launcher cannot hang the run
forever; the real timeout is the Launcher's discovery/prepare timeout.

Without `-Bridge`, `TestRequest.json` contains no `bridgeRequired` field,
Harness.Core never enters `WAITING_BRIDGE`, and the old M1/M2 path is
unchanged: no Controller, no RimBridge, no bridge marker, no endpoint
discovery.

## Verified protocol facts

These facts were confirmed from GABS v1.1, gabp-runtime, and Lib.GAB 1.0.3 used
by RimBridgeServer 2.1.0:

- Framing: canonical form is
  `Content-Length: N\r\nContent-Type: application/json\r\n\r\n` followed by
  exactly N UTF-8 JSON bytes. The reader also accepts servers that send only
  `Content-Length` and tolerates unknown extra headers.
- Envelope: `{"v":"gabp/1","id":"...","type":"request|response|event",
  "method":"...","params":{...}}`; responses carry `result` and/or `error`.
- `error.code` is a **required integer**. The controller parses it as a JSON
  number; a missing, non-integer, or out-of-range code is a
  `BridgeProtocolError`.
- Handshake: client sends `session/hello` with `token`, `bridgeVersion`,
  `platform`, `launchId`, `clientInfo{name,version}`; the bridge answers with
  `agentId`, `app`, `capabilities{methods,events,resources}`, `schemaVersion`.
- Discovery: `tools/list` returns `{"tools":[{name,description,title,
  inputSchema,outputSchema,tags,...}]}`.
- Calls: `tools/call` takes `{"name":"...","arguments":{...}}`.
- Events: the bridge may send `type:"event"` messages at any time; the client
  counts and ignores them so responses are never corrupted.

## GABP error model

Wire codes (Lib.GAB `GabpErrorCodes`) map to Harness error kinds as follows:

| `error.code` | Meaning | Harness error kind |
| --- | --- | --- |
| `-32600` | InvalidRequest | `BridgeProtocolError` |
| `-32601` | MethodNotFound | `BridgeProtocolError` / `ToolCallFailed` |
| `-32602` | InvalidParams | `BridgeProtocolError` / `ToolCallFailed` |
| `-32603` | InternalError | `BridgeProtocolError` / `ToolCallFailed` |
| `-32000` | ServerError | `BridgeProtocolError` / `ToolCallFailed` |
| `-31000` | AuthenticationFailed | `BridgeAuthenticationFailed` |
| `-31001` | SessionNotEstablished | `BridgeProtocolError` |
| `-31002` | ToolNotFound | `ToolCallFailed` (with `serverCode`) |
| `-31003` | EventChannelNotFound | `ToolCallFailed` |
| `-31004` | ResourceNotFound | `ToolCallFailed` |
| `-31005` | MethodNotAllowed | `BridgeProtocolError` |

Authentication failure is decided primarily by `code == -31000`; a message
mentioning the token is only a limited compatibility fallback and never the
primary check.

Local failures are classified as:

- `BridgeNotInstalled`: the run's Player.log shows no RimBridge activity.
- `BridgeEndpointTimeout`: RimBridge is active but no standalone endpoint
  completed before the deadline.
- `BridgeConnectionFailed`: endpoint found, TCP connect failed.
- `BridgeAuthenticationFailed`: `session/hello` returned `-31000`.
- `BridgeProtocolError`: framing/UTF-8/JSON/envelope/version problems.
- `BridgeDisconnected`: an established transport dropped unexpectedly.
- `BridgeRequestTimeout`: the whole request lifecycle (write + response)
  exceeded the timeout.
- `CapabilityMissing`: `tools/list` succeeded but a required tool is absent.
- `ToolCallFailed`: the transport worked, the tool exists, but `tools/call`
  returned a remote error; structured output keeps `serverCode` and `tool`.

Exit codes: `0` success, `1` capability/tool-level failure, `2` infrastructure
or usage failure.

## Endpoint discovery

Standalone RimBridgeServer announces itself in this run's `Player.log`:

```text
[RimBridge] GABP server running standalone on port <port>
[RimBridge] Bridge token: <token>
```

The controller reads only the `Player.log` inside the current run directory
(each run directory is unique). It scans **from the beginning of the file with
an incremental reader** (it remembers the byte offset between polls), so an
endpoint/token announced early is not lost when large MOD environments push it
out of any fixed tail window. A trailing partial line is rescanned on the next
poll.

Port and token are paired in log order: a standalone port announcement starts
a fresh endpoint candidate (clearing any previous token), and the next
`Bridge token:` line binds to that candidate. Only the last complete candidate
is returned, so a new port can never be paired with an old token.

If the run only shows `GABP server connected to GABS on port`, discovery
returns a dedicated managed-mode diagnostic; it never reads GABS `bridge.json`
or any other endpoint file. The discovered host is always `127.0.0.1`.

## Token handling

The controller keeps the token only in memory for the duration of one command
and redacts it from console JSON, stderr, verbose exception dumps, structured
errors, and all controller artifacts (`Result.json`, `RunComplete.json`,
`LauncherError.json`, `BridgeReady.json`, etc.).

Important caveat: RimBridgeServer standalone itself writes the token into the
original run-local `Player.log` (`[RimBridge] Bridge token: ...`). The Harness
does not modify that file. Any future export of `Player.log` into an AI/QA
report must run it through an evidence redaction step; the controller cannot
claim that no token ever lands on disk inside the raw log.

## Security boundaries

- Loopback only (`127.0.0.1`); no remote host support, no `--host`, no
  `0.0.0.0`.
- Token is redacted at every output boundary and is never persisted by the
  controller.
- No GABS, no MCP, no internet, no extra runtime dependencies.
- Every command opens, authenticates, executes, and closes its own connection;
  a stale token from another launch is rejected by the bridge.

## Deliberately not implemented

- MCP server / MCP compatibility layer
- GABS lifecycle, ownership lease, profiles, or config store
- Steam/generic launchers
- Persistent cross-command bridge sessions
- Attention gating, event subscriptions, or full event system
- Screenshots, UI automation, PocketMap, spawn fixtures, and typed wrappers for
  all bridge tools

Those remain future milestones; the infrastructure above is the stable base for
them.
