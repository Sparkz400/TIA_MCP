# Drive firmware and generation change — 9 December 2026

| Evidence | Runners | Result |
| --- | --- | --- |
| [`local.drives.device-generation.20261209`](../../evidence/local.drives.device-generation.20261209.json) | `spike_device_generation.py`, `qualify_device_generation.py` | passed (completed runs listed below; failed attempts named) |

Issue #368 adds the change kind `device_generation_change`
([drives guide](../guides/drives.md#change-a-drives-firmware-or-generation-device_generation_change)). It moves one
Startdrive drive device to another catalog type identifier of its head module. The generation profile contract is
[`contracts/device-generation-profiles.v1.json`](../../contracts/device-generation-profiles.v1.json); every cell in it
comes from the runs below. All runs used TIA Portal V21 with Startdrive V21, owned scratch projects created by the
harness (a CPU 1511-1 PN plus catalog drives) and Debug builds of branch `claude/issue-368-generation-change`.

## Route A first: in-place `ChangeType` (spike)

`spike_device_generation.py` adds one drive per cell from an exact catalog identifier. Each drive joins subnet
`GenNet` at an explicit address; the G120C PN also joins the CPU's IO system. The runner compiles the project and sets
the ramp times p1120/p1121 away from their defaults where the drive lists them. It then runs `device_generation_change`
with `route: inPlace`, `unprofiledAcknowledged` and every loss class accepted, so the readback records what survived
instead of failing. With `--route auto`, a cell whose `ChangeType` is refused is restored and run again with
`route: recreate`. Every attempt was restored from its checkpoint.

| Cell | `DeviceItem.ChangeType` on the head module | Readback (loss classes) |
| --- | --- | --- |
| G120C PN `6SL3210-1KE11-8UF2` 4.7.10 to 4.7.14 | returned | `parameters`: p3117 absent in 4.7.14; p8807[0..15] (a date-time text) blanked. Kept: p1120[0]/p1121[0], telegram, addresses, subnet, IO system, IP, PROFINET name and number. Added: p251, p897, p1795, r37, r1797, r7844 |
| S210 `6SL5310-1BE17` V6.3 to V6.4 | returned | none; 79 parameter rows added |
| S120 CU320-2 PN `6SL3040-1MA01` V5.2 to V5.2.3 | `EngineeringTargetInvocationException`: "Cannot change the type of the device item." (twice, two runs) | — |
| G220 V6.4 to V6.6 | refused, same message | — |
| S120 CU320-2 PN V5.2.3 to S220 `6SL5140-3MA00` V6.6 | refused, same message | — |
| S210 `6SL3210-5HB10` V5.2.3 to S210 `6SL5310-1BB10` V6.4 | refused, same message | — |

Route A is therefore a same-family firmware route for the G120C PN and the 6SL5310 S210 only. On every other cell
Siemens refuses the in-place change, and nothing in the project changed (the change ends in `recovery_required` and is
restored).

## Route B: recreate

Route B covers the refused cells. It creates the target device through `DeviceComposition.CreateWithItem` under
temporary names and transfers telegram numbers, then differing scalar p-parameters and BICO references inside the
device through the public `DriveObject.Parameters`. The telegram selection p922 and Safety Integrated numbers are never
written. It then deletes the source device and restores the device and head-module names, subnet, IO system, node and
connector attributes, port partners and I/O start addresses.

| Cell | Transfer | Readback (loss classes) |
| --- | --- | --- |
| S120 CU320-2 PN V5.2 to V5.2.3 | 1335 parameters equal, nothing to write; telegram 999 equal | none; 2 parameter rows added |
| G220 V6.4 to V6.6 | 4 scalar p-parameters written (p1120[0], p1121[0] among them), 1 BICO reconnected | none; 1 row added |
| S120 CU320-2 PN V5.2.3 to S220 V6.6 | 1218 CU rows absent on the S220 control unit; telegram 999 cannot be inserted | `parameters`, `telegrams`; rack item retyped `System:Rack.S120` to `System:Rack.S220`, DRIVE-CLiQ Port_5 and 61 rows added |
| S210 `6SL3210-5HB10` V5.2.3 to `6SL5310-1BB10` V6.4 | p1121[0] written; telegram 105 equal; 27 rows absent on the target; 5 Safety Integrated values not written (p9507, p9546, p9547, p9582, p9659) | `parameters`; rack item retyped to `System:Rack.S210-3`, DRIVE-CLiQ Port_2/Port_3 and 296 rows added |

Every recreate applied, compiled (0 errors; the Startdrive devices are listed under `notCompiled`), passed the
configured-hardware preservation of all other devices, saved and was restored.

## Against the shipped profiles (qualification)

`qualify_device_generation.py` uses the shipped contract without `unprofiledAcknowledged`. Its parts ran separately
because the owned TIA was repeatedly ended from outside (see below).

- **Refusals**, each changing no block, type or tag table: an unprofiled pair (G120C 4.7.10 to 4.7.13,
  `UnsupportedGeneration`), a lower firmware (4.7.3, `FirmwareDowngrade`), the S120 in-place cell recorded as refused
  (`GenerationRouteRefused` with Siemens' message, before any write), a predicted loss without `acceptLoss`
  (`LossNotAcknowledged`), a device item path and an unknown loss class (`InvalidRequest`), and the PLC station
  (`SoftwareBearingHardware`).
- **Stale preview:** a G120C preview made stale by a competing `drive_parameter_set` refused at apply with
  `StaleRevision`.
- **G120C PN 4.7.10 to 4.7.14**, admitted by its cell with `acceptLoss: ["parameters"]`: loss classes exactly
  `parameters` (16 rows), compile 0 errors, preservation verified, saved. Read back independently: `hardware_inspect`
  lists the head module as `.../4.7.14`, and `drive_observe` shows p1120[0] = 8.5 and p1121[0] = 4.5 as before. It was
  not restored, because `drive_observe` is a project-dirtying read: an earlier attempt that read in between had its
  `change_restore` refused with `StaleRevision`.
- **S210 V6.3 to V6.4**, admitted without `acceptLoss`: no loss, compile 0 errors, saved, restored. After the restore,
  `hardware_inspect` and `drive_observe` equal the state before the change.
- **S120 CU320-2 PN V5.2 to V5.2.3** with no route: the profile chose `recreate` (its in-place cell is refused). No
  loss, compile 0 errors, saved, restored to V5.2.

## Failed and interrupted attempts

These attempts are kept in `C:\lq\368` and are not part of the evidence outcome:

- The owned TIA process ended while the harness created the scratch project (five runs), at `tia_start` (three runs),
  during a prepare and during an apply's re-capture (one each), and during the `change_restore` of an applied S210
  change (one). No Application Error or Windows Error Reporting event was logged for TIA in that period. An external
  harness on this workstation ends TIA processes, so these are recorded as environment losses, not as results.
- One spike's customization wrote the array header `p1121` of an S210, which Startdrive refuses as a header
  parameter; the runner now writes array elements only.
- One qualification attempt read the G120C back between apply and restore. The restore was refused with
  `StaleRevision`, as the change framework requires, and the runner was reordered.

## Not covered

- Catalog drives only: no motor, encoder, macro, axis or Safety Integrated configuration. An S120 with motor modules
  has drive objects the public API cannot create
  ([G-005](../reference/openness-gaps.md#g-005-create-a-drive-object-in-a-drive-control-unit)), so a recreate would
  lose them.
- No fixture had port interconnections, DCC charts or technology objects connected to a recreated drive; those
  restores and refusals are covered by offline checks only.
- The parameter comparison covers what `DriveObject.Parameters` lists. The runs before the transfer-name change (the
  S120 and G220 recreate spike) recorded transfer counts instead of names, and earlier builds embedded fewer contract
  cells. The kind's behaviour did not change between those builds.
- Whether the Startdrive editor offers the refused in-place changes (and so whether the refusal is a gap or a defect)
  is not checked ([TODO](../TODO.md#drive-firmware-and-generation-change-9-december-368)).
