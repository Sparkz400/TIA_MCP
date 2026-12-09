# Technology-object copies (`to_copy`) — 8 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.technology.copy.20261208`](../../evidence/local.technology.copy.20261208.json) | `qualify_technology_copy.py` | passed, 45/45 steps |

Issue #355. `to_copy` copies one existing technology object in the same PLC. Apply creates one temporary master copy of
the source in the project library root (`MasterCopyComposition.Create`), calls
`TechnologicalInstanceDBComposition.CreateFrom(masterCopy, MasterCopyMode.Rename)` once per copy, renames the copy, sets
`AutoNumber=false` and the DB number the preview listed on the copy and each copied child, compares a parameter sample
with the source, disconnects every connected hardware slot unless `keepDriveConnection`, and deletes the master copy
whether the copies succeed or not ([guide](../guides/engineering-workflows.md#copy-a-technology-object-to_copy)).

Run on Debug builds of `be74ab96` in an owned scratch CPU 1511-1 PN V4.1 with a SINAMICS G120C PN
(`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`, the newest installed G120C PN with a firmware suffix) on the CPU's IO system.
Fixture: a virtual `TO_PositioningAxis` CpAxis 10.0 (`Modulo.Length` 720) with a `TO_OutputCam` child, and a real
`TO_SpeedAxis` CpSpeed 10.0 (DB 4) whose actor `to_connect` connected to the drive's main telegram.

| Case | Result |
| --- | --- |
| Three copies of CpSpeed, numbers 301 and 305 requested, one allocated | preview and readback: 301, 305, 5 (`allocated`); `AutoNumber=false`; 24 of 24 sampled parameters equal; each actor disconnected (`technology_read` `IsConnected=false`), the source still connected; applied with `compile=false`; `change_restore` removed all three |
| `keepDriveConnection` with acknowledgement | applied; the copy's actor read back connected; restored |
| Two copies of CpAxis into a new group CpLine (`createTargetGroup`), 320 requested | numbers 5 and 320, the copied output cams 6 and 7 as planned; PLC compile 0 errors, 0 warnings; saved; `technology_read` lists both with one output cam each and `Modulo.*` equal to the source |
| A copy of the output cam inside CpAxis | DB 8; compiled and saved |
| `replaceExisting` over CpLine/CpAxis_3 | the old object deleted first; the new copy took 320 and its two copied children 9 and 10; compiled and saved |
| A copy name a technology object or a block (`MC_Servo`) uses | `ObjectExists`, nothing changed |
| The source's DB number requested | `BlockNumberCollision`, nothing changed |
| Duplicate copy names, an empty copy list, a child copy with `targetGroupPath` | `InvalidRequest` |
| `keepDriveConnection` without acknowledgement | `SharedConnectionNotAcknowledged` |
| A `targetGroupPath` that does not exist | `GroupNotFound` |
| Worker (and owned TIA) terminated once the journal showed copy 0 verified | journal `applying`; progress row: copy 0 `completed`, copy 1 `dispatching`, copy 2 `pending`, master copy `created`; a fresh Host released the admission once without replay; the checkpoint archive retrieved by its hash held the nine technology objects of before and no copy |

Findings:

- `CreateFrom(…, Rename)` names the copy after the source (`CpSpeed_1`, `CpAxis_1`) and the copied children after
  theirs (`CpCam_1`, `CpCam_2`); the copy is then renamed, the children keep TIA's names. The preview cannot name the
  children in advance, so it lists only their numbers.
- The technology root (`PlcSoftware.TechnologicalObjectGroup`) is not a `TechnologicalInstanceDBSystemGroup` at run
  time; the first native run refused the root as a target with `GeneratedObject`. The root is now recognised by its path.
- A copied real axis keeps its drive connection until it is disconnected. A disconnected real axis does not compile, so
  connected copies apply with `compile=false` and need `to_connect` to their own drives before the next compile.

Earlier attempts on the same day: the first run stopped at the root-group refusal above (fixed); the second stopped
because the qualifier chose a child-copy name (`CpCam_2`) that TIA had already given a copied child (the runner now uses
`CpCamCopy`; the refusal message no longer suggests `replaceExisting` for a child). Both runs created and closed only
their own scratch projects.

Not covered: other CPUs and TO types and versions, `TO_Cam`, measuring inputs, safety objects (refused by rule; no F-CPU
fixture), and the master-copy deletion after a failing copy (offline only; natively the interruption left the master
copy in the unsaved project, which checkpoint recovery discards). The raw report stays in the run's artifacts directory
and was not copied into the main checkout's evidence store. Nothing is downloaded and no axis moves.
