# Generic Developer Action Direct-Child Discovery

## Purpose

`rimautotest/list_developer_action_children` is the read-only directed discovery companion to the existing broad developer-action catalog.

Use it after an exact submenu parent path has already been observed. The capability resolves that `parentPath` through RimWorld's vanilla `DebugActionNode` tree, expands only the resolved parent, and returns only that parent's direct children.

It exists specifically so a large or dynamic developer-action tree does not need to be traversed again merely to inspect one known submenu.

## Semantics

Input:

- exact `parentPath` or its ASCII-safe `parentPathEncoded` form (at least one);
- optional exact child `category` filter (or `categoryEncoded`);
- optional exact current child `label` filter (or `labelEncoded`);
- bounded `maxEntries`, clamped to 2048.

Resolution:

1. start from the vanilla `Actions` root;
2. resolve each path segment with exact ordinal label comparison;
3. expand only nodes on the requested parent chain;
4. require the final parent path to resolve to exactly one node;
5. call `TrySetupChildren()` / `TrySort()` only on that parent;
6. inspect only its direct children;
7. return child path/label/category/actionType/visible/active/hasChildren/executable state.

The implementation does not traverse unrelated developer-action branches and does not reuse the broad `ScanCatalog` breadth-first traversal.

## Bounds and fail-closed behavior

Directed parent resolution has independent bounds:

- maximum path depth: 24;
- maximum examined nodes while resolving the parent: 65536;
- maximum simultaneous exact-parent candidates: 2048;
- maximum inspected direct children: 8192;
- maximum returned matches: 2048.

A missing parent is a complete zero-result discovery (`parentFound=false`).

An ambiguous parent path fails closed with `ParentAmbiguous`.

A parent submenu that throws during lazy expansion fails with `ParentExpansionFailed`.

If the direct-child budget is exceeded, the raw tool returns the observed subset with `complete=false`, `childrenTruncated=true`, and an `incompleteReason`.

If `maxEntries` is smaller than the number of matches, `resultTruncated=true`.

The Controller semantic service treats a direct-child set as authoritative only when both:

```text
complete=true
resultTruncated=false
```

Otherwise it raises `DeveloperActionUnavailable` and preserves bounded diagnostics.

## ASCII-safe selector transport

RimBridgeServer 2.1.0 hangs its request handling whenever a tool argument string
contains non-ASCII characters (reproduced with the stock bridge debug-action
tools as well; no operation is journaled and the connection stays blocked).
Results that contain non-ASCII content are unaffected.

This capability therefore transports non-ASCII selectors in an ASCII-safe
base64(UTF-8) form:

- `parentPathEncoded`, `categoryEncoded`, `labelEncoded` on
  `rimautotest/list_developer_action_children`;
- `pathEncoded`, `labelEncoded`, `categoryEncoded` on
  `rimautotest/list_developer_actions` and `pathEncoded` on
  `rimautotest/execute_developer_action`.

For `rimautotest/execute_developer_action` the selector contract is
`path OR pathEncoded` (at least one), with `policy` always required.
`path` is therefore declared optional in the live tool schema so an
encoded-only call passes validation; supplying both forms, neither form,
or an invalid base64/UTF-8 value fails closed with `InvalidSelector`
before any execution can occur.

The controller adapters encode automatically whenever a selector contains
non-ASCII characters, so XML steps and semantic services keep using plain
human-readable paths. Supplying both the plain and the encoded form of the same
selector is fail-closed (`InvalidSelector`). Decoding happens inside the generic
companion tool, after bridge argument handling, so the operation journal and the
request path only ever see ASCII.

## Example raw call

```json
{
  "parentPathEncoded": "QWN0aW9uc1zmm7TmlLnogoPmuIXmjIfku6TkuqTmmJPnirbmgIEuLi4=",
  "maxEntries": 256
}
```

The encoded value is base64(UTF-8) of `Actions\更改肃清指令交易状态...`.

A successful result contains:

```text
success=true
parentFound=true
parentMatchCount=1
directChildCount=<n>
complete=true
matchCount=<n>
returnedCount=<n>
actions=[...]
```

Optional `category` and `label` filters are exact filters over the resolved parent's direct children only. They do not trigger a broad-tree scan.

## Test-truth boundary

This capability is observation only. It never calls `DebugActionNode.Enter`, never invokes a target-MOD method, and never mutates target business state.

Execution remains a separate exact-path, policy-gated capability through `rimautotest/execute_developer_action`.

The target MOD remains a black box: only the vanilla DebugAction tree surface is observed.
