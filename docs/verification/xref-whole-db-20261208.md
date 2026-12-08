# xref_query on a large global DB: TIA crash cause and fix, 8 December 2026

Debug builds of branch `claude/serene-stonebraker-5eee7e` (Host and Openness V21 worker), TIA Portal V21 Update 3
(`2100.0.121.1`), owned headless Portals (`tia_start`) and owned scratch projects only. No user Portal was attached
to and no user project was opened. The reports are under `%LOCALAPPDATA%\TiaMcp\xr\<run>` on the maintainer's
workstation (not committed). Probe: [`scripts/probe_xref_whole_db.py`](../../scripts/probe_xref_whole_db.py).

## The field event (3 December)

On a field project, in the user's Portal (with user interface), `xref_query` on a large global DB with nested UDT
members, `maxItems: 400` and no `memberPath` returned `EngineeringError` with
`Siemens.Engineering.NonRecoverableException`, and the Portal process ended. The same DB with `memberPath` had
answered six seconds earlier ([TODO](../TODO.md#tia-crash-on-a-whole-db-cross-reference-query-3-december)).

TIA's own diagnostic report of that moment (`Reason` "Openness", product `2100.0.121.1`, V21 Update 3) names the
failing call. The cross-reference service raised `System.ArgumentNullException` (parameter `browsable`) in

```text
XRefSourceObjectBrowsable.IXRefInternalObject.get_UnderlyingObject()
  -> SegmentMapper.IMapper.CheckIfOpennessMappingExist(IBrowsable browsable)
```

and passed it to the Openness client as `NonRecoverableException`, which ends the Portal. Its command stack holds two
`XRefOpnsService.CrossReferences` commands on the same object: the `memberPath` query and the whole query.

So the Portal did not end in `GetCrossReferences(CrossReferenceFilter.AllObjects)`, nor because two queries came
close together. It ended when the walk of the whole query (`AddSources`) read `SourceObject.UnderlyingObject` of a
source, to report `hasEngineeringObject`. The walk had already read that source's `Name`, `Path`, `Device`,
`Address` and `TypeName`. The `memberPath` walk (`AddMemberSources`) never reads a source's `UnderlyingObject`; it
read only `ReferenceObject.UnderlyingObject`.

## Fixture

Built by the probe's `build` phase on an owned scratch project (S7-1500, compiled and saved):

- UDTs three levels deep: `XrSide` (`Sensors : Array[1..32] of "XrSensor"`, `Cmd : Array[0..31] of Bool`),
  `XrStation` (`Axis : Array[1..4] of "XrSensor"`), `XrSensor` (`Status : "XrStatus"`, `History : Array[0..7] of
  Real`), `XrStatus` (`Bits : Array[0..15] of Bool`), and `XrUnit` (`Cell : "XrCell"`).
- `XrBig`: `Inputs` and `Outputs : "XrSide"`, `Station : Array[1..20] of "XrStation"`, `Bit : Array[0..63] of
  Bool`, and a struct `Line` with `Unit : "XrUnit"` and `Spare : Array[1..8] of "XrUnit"`.
- 300 users of `XrBig` (every fifth an FB with a static `"XrSensor"` copied as a whole): constant indices spread
  over the DB, a variable-index loop over `History[#i]`, and nested members three levels deep.
- `XrBits` for the `memberPath` confirmation: `Bit` and `Spot : Array[0..63] of Bool`, `Unit : "XrUnit"`. `XrConst`
  writes `Bit[45]`, `Bit[46]`, `Spot[45]`, `Spot[46]` and `Unit.Cell.Speed` by constant index; `XrVar` writes
  `Bit[#i]` in a loop; `XrWhole` passes `Bit` whole to `XrTake` (an `Array[0..63] of Bool` in-out).

In-session edits of the `run` phase (`apply:<name>`): `slice` adds an FC writing `.%X3`, `.%B1` and `.%X0` slices;
`extra` adds a member `Extra : Array[0..9] of "XrSensor"` to `XrBits` and a temporary FC using it, `clean` removes
both again; `hw` adds a DB `XrHw` with `HW_IOSYSTEM`, `HW_SUBMODULE` and `TON_TIME` members near its top and an FC
that calls `DeviceStates` and the timers.

## Runs

Every run started its own headless Portal, opened a fresh copy of the fixture and ended it with `tia_detach`
(`terminateOwnedIfRunning`). "Sources" counts the native sources the walk listed; "without object" counts those whose
`UnderlyingObject` read `null`.

| Run | Worker | Sequence | Result |
| --- | --- | --- | --- |
| r1 | before the fix | `XrBig`: `memberPath` `Inputs.Sensors`, 6 s pause, whole, whole, `memberPath` again (`maxItems` 400) | All answered. Whole: 141 sources (140 without object), 130 references, truncated, 4.5 s. Member: 400 matches, truncated |
| r2 | before the fix | `XrBig` whole, `maxItems` 2000 | Answered in 27 s: 742 sources (741 without object), 629 references, truncated at `"XrBig".Inputs.Sensors[22].History[*]` |
| r3 | before the fix | `slice`; `XrBits` whole, `memberPath` `Unit`, pause, whole; `extra`, whole; `clean`, `memberPath`, pause, whole; `XrBig` `memberPath`, pause, whole; `call_graph` on `XrBig` | All answered. `XrBits`: 137 sources, 468 with `Extra`, 137 after its removal |
| r5 | before the fix | `hw`; `XrHw` `memberPath` `Hw`, pause, whole, whole 2000; `call_graph` on `XrHw` | All answered: 41 sources (40 without object) |
| m1 | before the fix | `XrBits` whole, then the `memberPath` matrix below | All answered |
| m2 | fixed | the same as m1 | Identical `matchCounts`, `complete`, `incompleteReason` and `memberSources` on every step; no `hasEngineeringObject` or `hasReferencedAsObject` left in the rows |
| r7 | fixed | `XrBig`: `memberPath`, pause, whole, whole, whole 2000; `hw`; `XrHw` whole 2000 | All answered with the same sources and references as r1, r2 and r5 (141/130, 742/629, 41/14) and no object flags; whole 2000 in 21 s (27 s in r2) |

The crash did not reproduce headless: no run ended a Portal, and member sources without an engineering object read
`null` thousands of times without an exception. Every `ReferenceObject` had an engineering object, and no
`Location.ReferencedAs` was ever set.

## What V21 returns for a global DB

- A whole query lists every member of the DB as a source, used or not, down to array elements of nested UDTs. On
  `XrBig` the 2,000-row budget ran out among unused members of `Inputs.Sensors[22]`; the users of `Station`, `Bit`
  and `Line` were never reached. Only the DB source itself has an engineering object.
- A variable-index access appears as its own source with `[*]` (`"XrBits".Bit[*]`, `"XrBig".Inputs.Sensors[1].History[*]`).
- Bit-slice accesses (`.%X3`, `.%B1`) appear under the source of the member they slice (`"XrBits".Unit.Count`).
- After a member is removed and the DB recompiled, its sources are gone.
- `referencedAsName` was empty on every location.
- A UDT-typed member lists its UDT as a reference with access `Declaration`.

## memberPath on array elements and nested members (fixed worker, m2)

The native confirmation of the 7 December fix, on this branch's build; a rerun on the merged build is open in the
[TODO](../TODO.md#tia-crash-on-a-whole-db-cross-reference-query-3-december). Rows are counted per `memberMatch`.

| `memberPath` | exact | indirect | wholeArray | container | complete | Rows |
| --- | --- | --- | --- | --- | --- | --- |
| `Bit[45]` | 1 | 1 | 1 | 0 | true | `XrConst` Write; `XrVar` Write via `Bit[*]`; `XrWhole` RW |
| `Bit[44..49]` | 2 | 1 | 1 | 0 | true | `XrConst` writes `Bit[45]` and `Bit[46]` |
| `Bit` | 4 | 0 | 0 | 0 | true | the two constant writes, `Bit[*]`, the whole-array pass |
| `Bit[50..53]` | 0 | 1 | 1 | 0 | true | no constant-index use |
| `Spot[44..49]` | 2 | 0 | 0 | 0 | true | constant writes only |
| `Spot[50..53]` | 0 | 0 | 0 | 0 | true | nothing |
| `Bitt` (misspelled) | 0 | 0 | 0 | 0 | false, `memberNotSeen` | `memberSources` 0 |
| `Unit.Cell.Speed` | 1 | 0 | 0 | 1 | true | `XrConst` Write; `"XrBits".Unit` with the `XrUnit` declaration as container |
| `Unit.Cell` | 1 | 0 | 0 | 1 | true | the same two |
| `Unit` | 2 | 0 | 0 | 0 | true | `XrConst` Write, and the `XrUnit` declaration |

Every expectation of the TODO held. One deviation: the `Declaration` reference of a UDT-typed member (the type, not
a user) is counted as `container`, or as `exact` when the member itself is queried. It is a false positive of the
filter, left for a follow-up ([TODO](../TODO.md#tia-crash-on-a-whole-db-cross-reference-query-3-december)).

## Fix

Both walks of `xref_query` now read only TIA's text properties of sources, references and locations; the result rows
no longer carry `hasEngineeringObject` or `hasReferencedAsObject`. The IL guard behind `--verify-worker`
(`WorkerSafetyGuard.VerifyCrossReferenceObjectReads`) refuses any read of `SourceObject.UnderlyingObject`,
`ReferenceObject.UnderlyingObject` or `Location.ReferencedAs` in the worker outside three listed readers (below). Run
against the worker built before the fix, it listed exactly the four reads of the two walks; against the fixed worker it
passes.

No guard on the member or usage count was added. The field crash came within 400 rows, while r2 read 741 sources
without an engineering object in one query without failing: the trigger is one source in some state, not the number
of them, so a count limit would refuse harmless queries and still let a small one through. With the read gone, a whole
query takes the same native calls as the `memberPath` query that answered on 3 December. Its note now says that the
budget runs out among unused members on a large DB and to pass `memberPath`.

The fix is not confirmed against the actual trigger, which did not reproduce here.

## Not covered

- A Portal with user interface, as on 3 December. Every run here was headless.
- The field project's own history and size. A member bounded by a constant (`Array[1.."N"] of ...`) was not in the
  fixture.
- The other readers of the same object links, as the fix above left them: `call_graph`, `symbol_trace`,
  `change_impact`, `instance_lookup` and the safety reads (`AddAnalysisSources`), `hmi_references`
  (`HmiCrossReferenceSources`) and the library update edges (`AddLibraryUpdateReferenceEdges`) read `UnderlyingObject`
  or `ReferencedAs`, `AddAnalysisSources` on every source, member sources included. `call_graph` on `XrBig` and `XrHw`
  answered in r3 and r5, which proves no more than the headless `xref_query` runs did. Changed offline the same day
  (next section).

## The other readers (offline, later on 8 December)

The three readers no longer read a link themselves. They ask through two helpers, `CrossReferenceSourceObject` and
`CrossReferenceTargetObject`, which read only after TIA's text shows an object behind it:

- a source only at the top of its walk, which is the queried block or type itself (`hmi_references` also asks nested
  HMI sources, but never below a PLC provider or a PLC object);
- a source or reference only when its name is no member, local, operand or element text (`"DB".x`, `#x`, `%…`, `x[i]`).

`Location.ReferencedAs` is not read at all.

The texts of the runs above decide what stays. The DB sources (`XrHw`, `%DB4`), the block references (`XrHwUse`,
`%FC246`) and the type references (`XrUnit`) keep their object. The member sources, which had none, are no longer asked.
The IL guard now allows each helper its one read and nothing else. Against a worker built from `a6fb0d91` it lists
exactly the reads of the three walkers; against the changed worker it passes. Offline only: the native comparison of
both workers is a [TODO](../TODO.md#tia-crash-on-a-whole-db-cross-reference-query-3-december) item. Every run here
queried a DB, so none shows how V21 names what an FC uses, a PLC tag or an HMI object. Such a reference whose name
starts with a quote or holds `[` is no longer asked for its object, whether or not TIA had one behind it.

## Siemens

The public API exposes the property, so this is not an Openness gap ([register rules](../reference/openness-gaps.md)).
It is a candidate for a support case: reading `SourceObject.UnderlyingObject` of a cross-reference source can end the
Portal with `NonRecoverableException` from an `ArgumentNullException` inside TIA, where a `null` result or a
recoverable exception is expected. Maintainers decide whether to submit it.
