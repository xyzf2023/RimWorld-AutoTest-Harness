# Generic Developer Action Fixture

## Purpose

This capability lets a Test Pack use **RimWorld's vanilla developer-action menu surface as an Arrange fixture** without teaching Harness Core anything about a target MOD.

The target is treated as a black box. Harness only knows that a button exists in the vanilla `DebugActionNode` tree.

## Architecture

```text
XML TestPlan
  -> DeveloperActionSemanticService
  -> rimautotest/list_developer_actions / execute_developer_action
  -> vanilla DebugTabMenu_Actions tree
  -> bounded discovery or directed exact-path resolution
  -> exact DebugActionNode
  -> DebugActionNode.Enter(null)
```

Harness does **not** reflect target-MOD methods, invoke arbitrary CLR methods, set private fields, or call a product-specific API.

## Supported scope

Version 1 supports:

- read-only discovery by exact `label` or exact `path`, with optional exact `category`;
- `matchCount` and fail-closed ambiguity handling;
- explicit `complete` / truncation evidence for bounded broad traversal;
- directed exact-path resolution that expands only the requested path's parent nodes;
- current `visible`, `active`, `actionType`, `hasChildren`, and `executable` state;
- execution of one exact **leaf `DebugActionType.Action`** node only;
- deny-by-default exact-path policy authorization;
- DevMode enforcement.

Version 1 deliberately does **not** execute:

- `ToolMap`;
- `ToolMapForPawns`;
- `ToolWorld`;
- submenu nodes;
- hidden or inactive nodes.

Those require targeter semantics and are separate capabilities.

## Large DebugAction trees and bounded discovery

RimWorld's developer-action tree is lazy. Some nodes have a `childGetter` that may materialize thousands of actions from defs, pawns, incidents, hediffs, or MOD-provided data only when that submenu is entered.

Harness therefore must not require a complete eager expansion of every submenu before discovery can succeed.

Broad discovery (`list_developer_actions` without an exact path) uses a bounded breadth-first scan:

- top-level actions are observed before deeper submenu contents;
- traversal is bounded by a fixed node budget;
- reaching the traversal/depth budget or encountering a submenu expansion error does **not** convert the whole call into `CatalogBuildFailed`;
- instead the tool returns the observations it has with `complete=false`, `catalogTruncated=true`, `truncated=true`, and an `incompleteReason` when available;
- `matchCount` in an incomplete broad result is only the count observed within the scanned portion and must not be used to prove uniqueness.

The Controller therefore refuses to treat `complete=false` as a unique semantic selection, even if the partial result currently contains exactly one matching node.

Exact-path discovery is different. When a path such as

```text
Actions\Example parent...\Example button
```

is supplied, Harness performs directed resolution. It expands only the parent nodes on that requested path and scans their immediate children to prove zero/one/multiple exact-path matches. It does not build or traverse unrelated submenus. Exact-path resolution has its own bounded examined-node limit and fails closed if that limit is exceeded.

Execution uses this same directed exact-path resolver before authorization/state checks; it never rebuilds a complete developer-action catalog.

## Non-ASCII selectors and bridge transport

RimBridgeServer 2.1.0 hangs its request handling whenever a tool argument string contains non-ASCII characters (reproduced with stock bridge debug-action tools too). This capability therefore transports non-ASCII `path`/`parentPath`/`label`/`category` selectors as ASCII-safe base64(UTF-8) values (`pathEncoded`, `parentPathEncoded`, `labelEncoded`, `categoryEncoded`) that are decoded inside the generic companion tools. The Controller adapters encode automatically, so XML steps keep plain human-readable paths; supplying both forms is fail-closed. Results that contain non-ASCII content are unaffected. See `GENERIC_DEVELOPER_ACTION_CHILDREN.md` for the detailed contract.

## XML

Discovery is read-only:

```xml
<FindDeveloperAction
    category="Example category"
    label="Example button"
    result="debugAction" />
```

or by exact path:

```xml
<FindDeveloperAction
    path="Actions\\Example parent...\\Example button"
    result="debugAction" />
```

For large MOD environments, exact path is the authoritative selector once a path has been observed. A label lookup that reports an incomplete catalog is intentionally not accepted as unique.

Execution must use the exact path returned by discovery and an explicit policy:

```xml
<InvokeDeveloperAction
    path="$debugAction.path"
    policy="Example-TestPack"
    result="fixtureMutation" />
```

## Policy

Policies live in `DeveloperActionPolicies/` next to the BridgeTools assembly.

```xml
<?xml version="1.0" encoding="utf-8"?>
<DeveloperActionPolicy id="Example-TestPack" version="1">
  <Allow path="Actions\\Example parent...\\Example button" />
</DeveloperActionPolicy>
```

Rules are exact-path only. Unknown policy files, malformed XML, duplicate rules, path traversal, and non-allowlisted actions fail closed.

`Core.xml` is intentionally deny-all.

## Test-truth boundary

Developer actions are **fixture/setup mutation**, not proof of the business Act being tested.

Correct:

```text
Arrange: authorized developer action establishes a prerequisite state
Act: real player-semantic Gizmo / FloatMenu / Job / UI operation
Assert: Probe / scene / UI / logs verify the result
```

Incorrect:

```text
Act under test: use a developer action that directly produces the expected business result
Assert: expected result exists
```

`InvokeDeveloperAction` therefore declares unknown/high-scope mutation metadata and no cheap recovery capability. Isolation must treat it conservatively.

## Evidence level

Source implementation and static contract can be reviewed without RimWorld. A specific action/path is **not runtime accepted** until a real RimWorld run proves:

1. DevMode is enabled;
2. discovery returns a complete exact selection of one node;
3. `visible=true`, `active=true`, `executable=true`;
4. policy authorization succeeds;
5. execution returns `executed=true`;
6. independent postconditions confirm the desired fixture state;
7. RuntimeHealth remains acceptable.
