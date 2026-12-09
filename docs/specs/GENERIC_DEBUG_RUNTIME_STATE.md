# Generic Debug Runtime State

## Purpose

Harness needs a generic way to establish RimWorld's own developer-runtime prerequisites without teaching Harness Core anything about a target MOD.

This capability controls three vanilla states:

- `Verse.Prefs.DevMode`
- `Verse.DebugSettings.godMode`
- `Verse.DebugSettings.unlimitedPower`

It does not reflect into target MODs, invoke target methods, or change product-specific state.

## BridgeTools

Two tools are exposed:

```text
rimautotest/get_debug_state
rimautotest/ensure_debug_state
```

`get_debug_state` is read-only and returns:

```text
devMode
godMode
showDevGizmos
unlimitedPower
```

`ensure_debug_state` accepts optional `devMode`, `godMode` and/or `unlimitedPower` booleans (explicit `set*` presence flags on the RimBridge transport). At least one is required.

Rules:

- `godMode=true` implies the effective target `devMode=true`.
- `devMode=false + godMode=true` is rejected.
- disabling DevMode follows vanilla behavior and therefore also clears GodMode.
- `unlimitedPower` is an independent vanilla switch with **no** implied GodMode binding; the Purge fixture enables GodMode separately only because the DEV gizmo needs DevMode+GodMode.
- success requires a fresh post-mutation read matching the effective target.
- the result records `before`, `after`, `requested`, `effectiveTarget`, `changed`, and `verified`.

## XML TestPlan

Read state:

```xml
<ObserveDebugState result="debug" />
```

Ensure developer mode while keeping GodMode off:

```xml
<EnsureDebugState devMode="true" godMode="false" result="debugSetup" />
```

Enable GodMode only for an Arrange fixture that explicitly requires it:

```xml
<EnsureDebugState godMode="true" result="godSetup" />
```

`EnsureDebugState` captures the exact pre-state and registers an exact recovery adapter. Recovery restores all three booleans (DevMode, GodMode, UnlimitedPower) and performs an independent fresh observation before declaring success.

## LeanLocal baseline

`LeanLocalDebugRuntimeBaselineComponent` is a Harness-owned vanilla `GameComponent`. RimWorld creates GameComponents during `new Game()` / save loading. The component normalizes immediately in its constructor, before Harness can publish `GAME_READY`, and re-verifies on both `StartedNewGame` and `LoadedGame`:

```text
DevMode = true
GodMode = false
UnlimitedPower = false
```

This gives Developer Action discovery a stable prerequisite and resets GodMode/UnlimitedPower when a LeanLocal baseline save is reloaded, so a fixture's unlimited power cannot leak into the next case. Constructor-time normalization removes a readiness race where an external controller could otherwise see DevMode disabled between game construction and component callbacks.

`FullVanilla` is deliberately untouched. A FullVanilla TestPlan may still use `EnsureDebugState` explicitly when a test genuinely requires developer infrastructure.

Within a live reusable session, a case that explicitly changes GodMode is expected to use `EnsureDebugState`; its registered recovery adapter restores the captured pre-state after the case. The baseline component does not continuously force the switches every frame, so tests can still deliberately exercise alternate debug states.

## Test-truth boundary

DevMode is test infrastructure. GodMode is a strong fixture aid and is **not** a default business-test condition. UnlimitedPower is likewise a fixture aid: it proves real vanilla power semantics are not the subject under test, and the final PowerOn evidence must still come from an independent CompPowerTrader probe, never from assuming the switch.

Recommended flow:

```text
Arrange: EnsureDebugState / authorized DeveloperAction if needed
Act: real player-semantic UI, FloatMenu, Gizmo, Job, Targeter, etc.
Assert: Probe / Scene / UI / logs
Recovery: restore captured debug state
```

A business behavior must not be declared proven merely because GodMode or a developer action directly manufactured the expected business result.
