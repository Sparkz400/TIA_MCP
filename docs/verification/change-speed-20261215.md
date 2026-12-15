# Change speed on a large V21 project (15 December 2026)

A field fix batch on a large TIA V21 project (101 MB recovery archive) made 7 PLC changes and 1 Classic
screen change in 57 minutes. Most of that time was fixed cost per change, not TIA's own import and
compile. This note gives the cause and the fix for each item, taken from the change journals
(`phaseTimings`, `fingerprintContent`, `hmiEvidence.reuse`). The Host ran with `--enable-fingerprint-reuse`.

The "after" timings are projected from those journals. None of the fixes was run natively yet: they
are checked by offline tests, and the worker builds against the installed V21 API.

| Item | Before (field journal) | After (projected) |
|------|------------------------|-------------------|
| 1. Fingerprint at prepare | 24.5–30.3 s per `block_import_xml` prepare, 6 changes | about 0 s for 5 of them; the first after the refused import (nothing kept) still reads in full |
| 2. SCL batch preflight | 142 s (6 items) after a 148 s preparation | 0 s when the save state holds (not yet observed, see below) |
| 3. Refused LAD import | about 7 min (`recovery_required`, worker restart) | a few seconds of re-export, then `not_applied` |
| 4. Screen edit captures | `capture-before` 34 s, `capture-pre-import` 34 s | `capture-before` copied (1.7 s in a field edit of 14 December); `capture-pre-import` unchanged |
| 5. Checkpoint archive | 22–24 s and 101 MB per change | unchanged; handled in a separate change |
| 6. PLC baseline compile | one compile per PLC change; not timed alone (archive to final save, which holds the baseline compile, import, compile and readback: 42–52 s per single block import) | 0 s after a clean previous block change in the same saved state |
| 7. Release after a refused import | worker restart (about 7 min) when the re-export at failure could not be done | `change_restore` re-checks the targets in the attached instance: the re-export of the targets, no fingerprint read |

Summed, the fixes take roughly 10 of the 57 minutes off a run like this one: about 2.2 min from
item 1 (5 × 26 s), up to 2.4 min from item 2 if its condition holds, about 6.5 min from item 3 and about 0.5 min
from item 4, plus one baseline compile per PLC change after the first from item 6, whose length the
journals do not record. That does not reach the 5–10 minute target. What remains per change is the
after-fingerprint (about 30 s), the checkpoint save and archive (about 23 s, item 5), the compile after
the write, and for SCL batches the preparation itself (148 s for six items).

## 1. Fingerprint reuse between changes

Every `block_import_xml` reported `fingerprintContent: {fullReads: 2, reusedForSavedState: 3}`: the
three reads inside the apply were reused, but each prepare read the whole project again right after
the previous change's after-fingerprint. The save state was not the cause: each prepare's
`unsavedEdits.atPrepare` had `isModified` false and the `lastModified` the previous change had left.

Cause: the kept read was keyed by the change kind and its target blocks, and each of the six changes
targeted another block. The target set only changes how an inconsistent block is read (an
inconsistent target refuses, an inconsistent bystander is covered by its metadata), so a read without
an inconsistent block now serves any target set of the same kind. With an inconsistent block the
target set must still match. The read no longer depends on the change kind either, except that a
`library` change refuses inconsistent data types and a tag-table import reads block metadata only;
those read apart. So the first block import after the SCL batch reuses its read too. Each full read now names its reason in
`fingerprintContent.fullReadReasons`.

Not changed: any other worker operation between two changes, such as a `block_read` or
`block_export`, still drops the kept read (`noneKept`). The journals cannot show whether such a read
ran in the field.

## 2. SCL batch preflight

The apply prepares every item of a batch again before the first write, because the stale-revision
fingerprint does not cover everything a kind's checks read. For `source_upsert` everything they read
is project content: the PLC selection, the scope, group and namespace, the target blocks with their
language, consistency and protection, the F-I/O address ranges, block numbers and a patch's generated
source. With reuse on, the preflight is now skipped when the project is in the same saved state right
before the first write as when the items were checked at preparation, and no other worker operation
ran in between. The state is compared after the checkpoint save and the baseline compile, because
an earlier read would miss an edit made during the 148 s preparation.

Open: whether a PLC baseline compile leaves `IsModified` false. If it does not, the preflight still
runs and the journal says `ranBecause: saveStateChanged`. With item 6 the baseline is usually reused
and no compile runs before the check, so the condition no longer depends on that answer then. The field journals cannot answer this. The
refused LAD change below changed its fingerprint between prepare and outcome, but its import also
ran. The other batch kinds still preflight.

Not done: the 148 s preparation itself. It costs about one project walk (25 s) per item, and every
shared-lookup counter of the `source_upsert` batch was 0, so the items did not share a walk.

## 3. Refused LAD import

TIA refused a hand-edited LAD block atomically ("No import will be performed. … Die Elemente müssen
nach dem Stromfluss sortiert werden", naming a new contact). The change still ended
`recovery_required` and blocked every later prepare. On the attached user-owned TIA, `change_restore`
is not available, so only a worker restart cleared it.

Fix (b): when `Blocks.Import` itself throws, the worker exports every target that existed again and
compares it with its before-export (native preservation rule). It also checks that every new target
is still absent. This covers every kind that imports block XML this way: `block_import_xml`,
`graph_import` and the single-item graphical edits (`graphical_*`, `call_*`). When all of that holds, the change ends `not_applied`
(`block_import_refused_targets_unchanged`); otherwise it stays `recovery_required`. Safety blocks
and batches are excluded.

Lint (a) as specified was not implemented, because the field data refutes both halves of the rule:

- **Wire order:** native V21 exports list a part's output wire before its input wires
  (`fixtures/typed-graphical/native/Tgp_Boolean_LAD.xml`, wires 33 and 36), and TIA imports them.
- **Part order:** a `block_import_xml` applied on 8 December lists, in four networks, parts after
  the parts they feed, and Accesses after Parts. TIA imported it and the block compiled.

The refused document differs in ways one sample cannot separate. The new contact sits on one branch
of a network with several coils, after the parts of later branches, and feeds the EN of a box.

So preparation now only warns when a part is listed before a part that feeds it.
TIA's own exports never do that: all 582 LAD/FBD XML files in `fixtures/` and every export from the
field runs pass. Finding TIA's actual rule needs a native probe matrix on an owned scratch project, in
the style of `scripts/probe_scl_reserved_words.py` ([TODO](../TODO.md)).

## 4. Classic screen captures

`hmiEvidence.reuse` names both reasons.

- **`capture-before`:** "This worker keeps no screen capture". The caller captured at 07:47 and read
  the HMI tag tables with `hmi_classic_tag_tables` at 07:49. That read was not on the
  capture-workflow list, so it dropped the kept capture. It only exports the named tag tables, so it
  now keeps the capture. The prepare still requires the same TIA process, session generation, path,
  save time and no unsaved edits.
- **`capture-pre-import`:** "The baseline compile generated the HMI". The previous change was a PLC
  change, so the baseline could not be taken from a previous screen edit and compiled for real
  (12 s). A real compile keeps the pre-import capture by design. In all 11 field screen edits since
  3 December, `baselineCompileChangedCapture` was false. Skipping the capture after a real compile is
  a maintainer decision and is not implemented.

## 5. Checkpoint cost (not changed here)

Each change saves the project and writes a compressed `before.zap21`: 22–24 s and 101 MB on this
project, 8 times in the run (about 3 minutes, 800 MB). Checkpoint and archive handling is reworked in a
separate change, so this branch leaves it as it is.

## 6. PLC baseline compile

Every `block_import_xml` and `source_upsert` apply compiled the PLC before its write
(`baseline_compile_finished`), although the previous change had just ended with an error-free compile
and saved the project, which nobody touched in between. Every baseline of the run reported 0 errors and
0 warnings: an incremental compile with nothing changed. The journals do not time the baseline compile on
its own; from the end of the archive to the final save (baseline compile, import, compile, readback) a
single block import took 42–52 s.

With reuse on, the baseline now takes the previous change's final compile when that change is the one the
worker last left the project with, an applied standard block change with a complete, error-free compile of
the same PLC, and the project is in the saved state it left (same TIA process, path and save time, no
unsaved edits) before and after the checkpoint save. That is the condition of the HMI baseline reuse of
8 December, applied to PLC block kinds. Errors are reported on every compile, so the verdict
(`CompileBaselineRules.Accepts`) is the same as with a fresh baseline; only the listed warnings can differ,
and they do not decide these kinds. The tag-table import, which fails on new warnings, is not covered. A
compile that still runs is now timed as `baseline-compile`.

In this run five of the seven PLC changes followed an applied block change in its saved state and would
have reused it; the first change and the one after the refused import compile.

## 7. Release after a refused import

Item 3 ends a refused import `not_applied` only if the re-export works when the import fails. When TIA
still held the project then, the change stayed `recovery_required`, and on an attached user-owned TIA
`change_restore` refused, so ending the worker was the only release. `change_restore` on such a change
now runs the same re-export and comparison first, in an attached or worker-owned instance, without
requiring the after-fingerprint (which could not be read either). Equal targets end it `not_applied`;
otherwise an attached instance gets `RecoveryRequired` with the new `refused-import-unverified` readback
and nothing else happens, and a worker-owned instance continues with the archive retrieval and its usual
fingerprint checks. Only block imports that threw inside `Blocks.Import` qualify; every other
`recovery_required` change is unchanged. In an attached instance the admission of this recheck reads no
fingerprint (25–30 s each on this project) and plans no retrieval; it records the resource effect
`refusedImportReadback`, which the admission reconcile proves unchanged. When a target really differs, the
way out is to import its `before-*.xml` by hand and call `change_restore` again.
