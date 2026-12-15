# Cross-reference read speed, 15 December 2026

Release builds of branch `claude/xref-speed` (Host and Openness V21 worker), TIA Portal V21, owned headless Portals
(`tia_start`) and a copy of the owned xref fixture of the [whole-DB record](xref-whole-db-20261208.md) (build run `b2`:
global DBs `XrBig` and `XrBits`, 300 user blocks, the memberPath fixture FCs `XrConst`, `XrVar`, `XrTake`, `XrWhole`).
No user Portal was attached to and no user project was opened. Probe:
[`scripts/probe_xref_whole_db.py`](../../scripts/probe_xref_whole_db.py) `run`, the same steps twice, each in its own
Host and headless Portal: once as shipped (`xb`), once with `--host-option=--enable-xref-reference-filter` (`xa`).
The reports are under `%LOCALAPPDATA%\TiaMcp\xr\xb` and `xr\xa` on the maintainer's workstation (not committed).

## What changed

1. `xref_query` with `memberPath` reads each source's `Name` and each location's `ReferencedAsName` once instead of up
   to four and two times; every property read is a call into TIA. Always on.
2. `--enable-xref-reference-filter` (Host option, off by default): `xref_query` with `memberPath` asks
   `GetCrossReferences(CrossReferenceFilter.ObjectsWithReferences)` instead of `AllObjects`, so the members nobody uses
   are not listed and not walked. An unused member and a misspelled one both leave such a walk without a source of the
   member; the walk is then repeated with `AllObjects`, so `memberNotSeen` keeps its meaning.
   `completeness.nativeFilter` names the filter that answered. A query without `memberPath` keeps `AllObjects`: its
   documented result lists every member, used or not.
3. `symbol_trace`, `change_impact` and the other analyses built on `ReadNativeAnalysis` report `timings` (milliseconds):
   `blockIndexMs`, `nativeQueryMs`, `objectReadMs` (`UnderlyingObject` of sources and references), `ownerClimbMs` and
   `ownerParentReads` (the `Parent` climb to each object's block), and `walkMs`, the rest of the source walk. A
   measurement aid only; nothing in the analysis changed.

## Results

Same project copy, same steps, `maxItems` 400. "same" compares the match counts, the set of locations (member chain,
reference, match kind, location, access, referenced-as text), `complete` and `incompleteReason`.

| Step | AllObjects | Filter on | same | Matches | Member sources | Walked items | Filter that answered |
|---|---|---|---|---|---|---|---|
| `XrBits` `Bit[45]` (first query of the session) | 4.69 s | 3.50 s | yes | exact 1, indirect 1, wholeArray 1 | 66 → 4 | 153 → 27 | ObjectsWithReferences |
| `XrBits` `Bit[10]` | 1.08 s | 0.48 s | yes | indirect 1, wholeArray 1 | 66 → 4 | 153 → 27 | ObjectsWithReferences |
| `XrBits` `Bit` | 1.10 s | 0.49 s | yes | exact 4 | 66 → 4 | 153 → 27 | ObjectsWithReferences |
| `XrBits` `Spot[50..53]` (unused elements) | 1.13 s | 0.47 s | yes | none, complete | 65 → 3 | 153 → 27 | ObjectsWithReferences |
| `XrBits` `Unit.Cell.Speed` | 1.21 s | 0.51 s | yes | exact 1, container 1 | 1 → 1 | 153 → 27 | ObjectsWithReferences |
| `XrBits` `Bitt` (misspelled) | 1.13 s | 0.89 s | yes | none, `memberNotSeen` | 0 → 0 | 153 → 153 | AllObjects after the filtered walk |
| `XrBig` `Inputs.Sensors` | 6.82 s | 4.67 s | yes | exact 399, container 1 (truncated at 400) | 447 → 83 | 1251 → 887 | ObjectsWithReferences |
| `XrBig` `Inputs.Sensors` again | 4.56 s | 2.59 s | yes | as above | 447 → 83 | 1251 → 887 | ObjectsWithReferences |

What the filter keeps, on this fixture:

- **Variable-index uses:** `Bit[10]` and `Bit[45]` still return `XrVar`'s `"XrBits".Bit[#i]` as `indirect`.
- **Whole-array uses:** both still return `XrWhole`'s pass of the whole array as `wholeArray`.
- **Parent sources:** the parent sources come back. `Unit.Cell.Speed` still returns its `container` use, and the member
  chains of nested sources are the same text as before.
- **Misspelled members:** a misspelled member pays for both walks, 0.89 s against 1.13 s here; it is still faster
  because the first walk is short.

On `XrBig` the result is cut at `maxItems` 400 in both runs. The 400 locations are the same, but the comparison does
not cover what lies beyond that bound.

Not measured here: the field query of 742 sources that started this work. Its project is not an owned fixture. On the
fixture, the time saved grows with the share of unused members: 153 walked items fell to 27 on `XrBits`, 1251 to 887 on
`XrBig`.

## Where symbol_trace spends its time

`symbol_trace` of `XrBig` over the whole PLC (`db:-`, `maxItems` 500, truncated at 500 visited items; strategy "native
per-block services", 5 blocks queried), filter off:

| totalMs | blockIndexMs | nativeQueryMs | objectReadMs | ownerClimbMs (Parent reads) | walkMs |
|---|---|---|---|---|---|
| 3060 | 259 | 36 | 414 | 90 (8) | 2261 |

The second run (2519 ms total, walk 1847 ms) took the same path; the filter does not touch it, and the difference is
run-to-run variance.

- **The `Parent` climb is not where the time goes:** 8 parent reads, 90 ms.
- **Nor is TIA's query:** 36 ms for 5 blocks.
- **About three quarters is the walk.** For each source and each reference, `AddAnalysisSources` passes five text
  properties to `NativeIdentity` (`Name`, `Path`, `Address`, `Device`, `TypeName`) and six per location.
  `CrossReferenceTargetObject` reads each reference's `Name` a second time, and `CrossReferenceSourceObject` does the
  same for a top-level source.
- **Object reads** are about 13 %.

Untried, and the next step if `symbol_trace` is to get faster: read those properties once and only where the result
uses them, as change 1 did for `xref_query`. One `change_impact` run on the field project would confirm the split
there.

## Proposed, not built: a cross-reference cache

A cache of `xref_query` and analysis results, keyed by the target, the query and the project state, valid only while the
project provably has not changed:

- **State key:** the TIA process id, the project path, `Project.IsModified` and `Project.LastModified`, read before the
  lookup and again before an answer is served. These are the same fields `--enable-session-archive` relies on
  ([one archive per session](../guides/engineering-workflows.md#one-recovery-archive-per-session)).
- **What makes it stale:** any change admitted through this Host. Clear the cache when a change starts preparing,
  not when it is applied.
- **Edits made in the TIA editor are the risk.** An edit there sets `IsModified` and moves `LastModified`, so the key
  no longer matches. Two cases remain open:
  - An edit that leaves both fields unchanged, if one exists: `IsModified` is already true and `LastModified` is only
    written at save.
  - A compile after the editor's edit, which changes cross-reference results without changing the project's save state.
- **Off by default.** It would sit behind its own Host option, and stay off until both cases are checked natively on
  an owned fixture: edit a member use in the editor without saving, then compile, then query again.
