# Drive copy with technology objects — 9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.technology-copy.20261209`](../../evidence/local.drives.technology-copy.20261209.json) | `qualify_drive_technology_copy.py` | passed |

`drive_copy_with_technology_objects` (#371) copies a drive device N times together with the technology objects
connected to it and binds each copy's objects to the copy's own drive
([drives](../guides/drives.md#copy-a-drive-with-its-technology-objects-drive_copy_with_technology_objects)).
One run on Debug builds of commit `42e03380` (the qualifier as of `0dca872b`; no C# change between them), in an
owned scratch project created by the runner.

## Fixture

A CPU 1511T-1 PN V4.1 (`TPlc`) on the subnet `MotionNet` with the IO system `MotionIo`; two TM PosInput 2 modules
(`DtEnc1`, `DtEnc2`) with both channels in motion control mode; a SINAMICS G120C PN
(`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`, telegram 1) added by `hardware_add` and copied once by `hardware_copy_device`
as `DtOther`. Technology objects:

| Object | Connections |
| --- | --- |
| `DtPosAxis` (positioning axis) | actor on the source drive's main telegram (2048 bits); encoder 1 on `DtEnc1` channel 0, `Sensor[1].Existent` true, `Interface.Number` 1 |
| `DtShared` (positioning axis) | actor on `DtOther`'s main telegram; encoder 1 on `DtEnc1` channel 1 |
| `DtVirtual` (virtual axis) | none |

The runner first tried to make `DtShared` shared: an encoder on the source drive's telegram addresses with
`AllowAllModules`. V21 refused it ("Target not available for input=2048 and output=2048"): telegram 1 of the G120C
carries no encoder data. So no object of this fixture is connected to two drives (`sharedMode: otherDriveOnly`).

## Cases

| Case | Result |
| --- | --- |
| Two copies without rows for the TM encoder | `NoAssociatedTechnologyObjects`; `DtPosAxis` skipped as `connectionTargetRequired` |
| A TM row for the first copy only | `ConnectionTargetRequired`, naming `DtDrive_2 sensor[0]` |
| `DtShared` (only on `DtOther`) and `DtVirtual` named in `technologyObjects` | `TechnologyObjectNotAssociated` ("exact address match") for both |
| An explicit row for the drive slot (actor) | `InvalidRequest`: the drive slot is rebound automatically |
| Every refusal above | slots, addresses and encoder parameters of all objects unchanged |
| Two copies `DtDrive_1`, `DtDrive_2` (192.168.0.31, .32) with one TM row each (`DtEnc2` channels 0 and 1) | applied with one checkpoint, compile (0 errors, 2 warnings; `ScratchStation` and `TStation` compiled, the four drives under `notCompiled`) and save. Plan: `DtPosAxis` selected, steps `hardware_copy_device`, `to_copy` (DB 4 and 5), `to_connect`. Readback `drive-technology-copy-readback` without mismatches |
| The copies read independently | `DtPosAxis_DtDrive_1` actor at 2112 bits and `DtPosAxis_DtDrive_2` at 2144 bits, each equal to its own drive's main telegram; `technology_connection_catalog`'s reverse index lists exactly one object per copy telegram; encoder 1 connected on the requested channel, every other slot disconnected; `Sensor[n].Existent` and `Interface.Number` equal to the source's; `drive_observe` reads both copies |
| The source after the copy | `DtPosAxis`, `DtShared` and `DtVirtual` slots and parameters unchanged; the source telegram still lists only `DtPosAxis|actor` |
| Two more copies `DtDrive_3`, `DtDrive_4`, the second with a torque row on its own main telegram | prepare accepted it; apply copied both drives and both objects and connected four rows, then Siemens refused the torque slot ("Target not available for input=2208 and output=2208"). `DriveTechnologyCopyIncomplete`, state `recovery_required`; the message names each copy's progress, and the `drive-technology-copy-progress` readback lists step 2 (`to_connect`) as failed with its cause and per copy the device verified and the object copied |
| `change_restore` of the failed change | restored; slots, addresses and parameters equal to the state after the first copy |

The torque row is the injected failure: the G120C main telegram has no torque data, as #361 found, so the shipped
worker fails in a real Siemens call after the first writes. No qualification build was needed.

## Findings

- **Exact address is enough to find the drive.** The copies' telegram addresses (2112 and 2144 bits) were assigned by
  TIA, not by the request; the readback matched each copy's slot to exactly its own drive's telegram.
- **A failed apply's error details are the change view.** The pipeline replaces the details thrown by a kind with the
  change's own view (`details.progress` is the project-edit progress). The per-copy report is therefore in the error
  message and the progress readback, which `details.readbacks` and `change_status` carry. The guide says so; the
  general behaviour is a TODO item.
- **Occupied TM channels.** In the failed change V21 accepted `Connect` for encoders on TM channels already used by
  the first two copies; the change failed before compile, so whether the compile refuses that is not observed.

## Why one change kind

The steps are payloads of existing kinds (`hardware_copy_device`, `to_copy`, `to_connect`), each run through its own
apply path and readback. One kind adds what a routine of those steps cannot give: the relation graph is captured once
and its plan reviewed as one preview hash, so the device copy's drive objects, the object copies' DB numbers and the
connection rows all refer to one plan; the copied telegrams are checked before any connection; the whole graph is read
again after the last step (nothing unplanned connected, the source unchanged); and one checkpoint covers the drives
and the PLC, so a failure in a later step restores the drive copies too. A routine of three changes would take three
checkpoints and could leave copied drives without objects.

## Not covered

- **Shared objects natively:** the fixture's drive telegram has no encoder, so the `sharedWithOtherDrive` skip,
  `SharedTechnologyObjectNotMapped` and a mapped copy are covered by the offline checks only.
- **Safety technology objects:** the fixture cannot create one; the `safety` skip and `SafetyBoundary` are offline only.
- Objects with connected children, know-how protected objects, drive objects other than the first, other drive
  families and more than two copies. Offline engineering only: no download, commissioning or motion.

## Interference

Seven attempts before the passing run did not complete:

- Attempts 1-4, 6 and 8 stopped with `EngineeringObjectDisposedException` or a `RemotingException` ("TIA Portal has
  either been disposed or stopped running") during `tia_create_scratch` or the fixture setup. A process watcher showed
  TIA Portal processes on the workstation ending and restarting at the same times; a tool outside this repository was
  stopping them.
- Attempt 5 applied the two copies with a verified readback, then stopped on the compile check: the fallback
  `DtShared` had no encoder, so its three compile errors were already in the baseline. The runner now gives it a TM
  encoder.
- Attempt 7 passed the copies and the injected failure with restore, then stopped because the runner read the
  per-copy progress from `details.progress` (see Findings). The runner now reads the progress readback.

None of these attempts is part of the evidence.
