# Generic UI and case evidence

The TestPlan runtime exposes three generic evidence steps. They are not MAP-specific and they do not replace structured state assertions.

## `CaptureUiEvidence`

`CaptureUiEvidence` performs one new `get_ui_layout` capture, resolves exactly one current target, and immediately calls `rimworld/take_screenshot` with the target id from that same capture. A target id cannot be supplied by XML or read from an earlier result.

```xml
<CaptureUiEvidence
  name="before"
  target="control"
  surfaceId="main-tab:Work"
  windowType="RimWorld.MainTabWindow_Work"
  role="checkbox"
  stableText="Manual priorities"
  actionable="true"
  enabled="true"
  clipPadding="8"
  result="beforeEvidence" />
```

`target` is required and must resolve to one of:

- `surface`: requires an exact `surfaceId` and exactly one matching surface in the fresh layout.
- `window`: accepts the generic window selector (`surfaceId`, `windowType`, `windowLayer`, `windowTitle`, `ordinal`) and fails on zero or ambiguous matches.
- `control`: accepts the full generic control selector (all window fields plus `surfaceKind`, `controlKind`, `source`, `role`, `label`, `stableText`, `valueText`, `actionable`, `enabled`, `isChecked`, `atTop`, `atBottom`, `ordinal`). The unique control must be screenshot-clip capable.

`name` is a safe leaf name, not a path. It must start with an ASCII letter or digit, contain only letters, digits, `.`, `-`, or `_`, be at most 80 characters, and may not contain `..` or a Windows reserved device name. `clipPadding` is optional and bounded to 0–64.

The result includes:

- exact association: `captureId`, `targetKind`, `targetId`, `selector`, `target`, `layout`, `freshCapture=true`, `freshResolved=true`;
- artifacts: `path`/`screenshotPath`, `layoutPath`, `sizeBytes`, `fileExists=true`;
- provenance: `caseId`, `name`, `capturedAtUtc`, bounded `screenshotMetadata`;
- `auxiliary=true`, which explicitly means the screenshot supports but never substitutes for structured assertions.

The screenshot file is verified to exist and be non-empty. It is copied into the active run directory, size-verified, and the uniquely named Agent temporary screenshot is removed. The complete layout association is written beside it:

```text
<run>/UiEvidence/<safe-case-id>/<name>.png
<run>/UiEvidence/<safe-case-id>/<name>.layout.json
```

Existing artifacts are never overwritten. The evidence root and case directory may not be filesystem reparse points, and all resolved paths are checked to remain below the active run directory. `warm-session.ps1` already copies the bounded `UiEvidence` tree into the warm-run snapshot.

## `CaptureLogCursor` and `CaptureRelevantLogs`

Capture a bounded cursor before the activity whose logs matter, then export entries after it:

```xml
<CaptureLogCursor limit="100" result="logStart" />

<!-- perform and independently assert the UI interaction -->

<CaptureRelevantLogs
  name="case"
  afterSequence="$logStart.sequence"
  limit="200"
  result="caseLogs" />
<AssertEquals actual="$caseLogs.newErrorCount" expected="0" />
```

`CaptureLogCursor` returns `sequence`/`cursorSequence`, `entryCount`, `limit`, `bounded=true`, and `capturedAtUtc`. It does not write an artifact.

`CaptureRelevantLogs` accepts `afterSequence` as a non-negative integer or result reference. If omitted, it uses the runner's per-case log baseline. `limit` defaults to 500 and is bounded to 1–500. It returns normalized `entries`, `entryCount`/`returnedCount`, `newErrorCount`, `afterSequence`, `maxSequence`, `limit`, `bounded=true`, and `path`/`evidencePath`. Only entries whose sequence is strictly greater than `afterSequence` are retained; `newErrorCount` counts normalized level `error` entries.

The JSON artifact is written without overwrite to:

```text
<run>/CaseEvidence/<safe-case-id>/<name>.logs.json
```

`warm-session.ps1` copies the bounded `CaseEvidence` tree into the warm-run snapshot.

## Isolation and evidence policy

All three steps declare `PureRead` TestPlan mutation metadata. UI layout/state and logs are read-only. The screenshot is an auxiliary Harness evidence artifact; it does not click, focus, type, scroll, accept, cancel, close, or mutate game state. Its temporary Agent file is removed after the run-owned copy is verified. This classification prevents an evidence-only screenshot from forcing a game restart, while the actual UI action steps keep their existing fail-safe isolation metadata.

Use screenshots for review and diagnostics. Pass/fail decisions must still come from structured results such as `SnapshotUiControl`, `UiControlState`, `WindowState`, or a Probe.

