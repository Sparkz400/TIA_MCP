# Drive replacement from a reference — 9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.replace-from-reference.20261209`](../../evidence/local.drives.replace-from-reference.20261209.json) | `qualify_drive_replace.py` | passed |

`drive_replace_from_reference` (#372) deletes 1..64 drives and recreates each from one temporary project-library
master copy of a reference drive, then restores the target's identity and reads it back before the next target. Three
runs on Debug builds of commit `9a65fa5e` (the runner as of commit `e1654ac6`), each in its own owned scratch CPU 1511-1
PN V4.1. The CPU's PROFINET interface and SINAMICS G120C PN drives (`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`, the newest
catalog entry with a firmware suffix) joined the subnet `DriveNet` and the CPU's new IO system `DriveIoSystem`. The drives
were `DrvT1`, `DrvT2` and the reference `DrvRef`, added in that order. Port cabling: CPU Port_1 to T1 Port_1, T1 Port_2 to
T2 Port_1, T2 Port_2 to Ref Port_1. The tag table `DriveTags` held `T1Status` (%IW of T1's main telegram), `T1Control`
(%QW) and `T2Status`. The reference then got main telegram 20 (`drive_telegram_set`) and `p1082[0]` = 1234.5
(`drive_parameter_set`), so it differed from the targets in telegram and parameter.

## Run A: the shipped worker

| Case | Result |
| --- | --- |
| No `acknowledgeReplace` | `ReplaceNotAcknowledged` |
| The reference among the targets | `InvalidRequest` ("a replacement never replaces its reference") |
| A target of another G120C PN article (`DrvOther`, `OrderNumber:6SL3210-1KE11-8AF1/4.7.14`) | `ReplaceTargetMismatch` naming both head-module types; with `allowDifferentHeadModule` the preview marks the target `differentHeadModule` (not applied) |
| `telegrams: "reference"` (telegram 20, 12 input bytes, at T1's start 256 while T2 starts at 260) | `AddressConflict`: 3 planned ranges overlap configured I/O, first T1's main telegram input with the reference's own range |
| Every refusal above | `device_inventory` rows and project-library master copies unchanged |
| Preview of T1 and T2 (`telegrams: "target"`, `compareParameters: ["p1082[0]"]`) | each target listed with `delete`, `recreateFrom` the reference, `renameTo`, its current telegram ranges unchanged by the plan and the referenced tags `T1Control`, `T1Status`, `T2Status` |
| Apply | both targets `replaced`, the reference unchanged, the master copy deleted and no longer listed; `p1082[0]` 1234.5 on T1 and T2, equal to the reference; compile of the station with 0 errors (the four drives under `notCompiled`), configured-hardware preservation and save |
| Independent reads (`hardware_inspect`, `drive_observe`, `software_inspect`, `device_inventory`) | each target's device and head-module names, node attributes, subnet, IO system and device number, port partners and telegram rows with start addresses equal to the state before; the reference, the PLC tags, the master copies and every other inventory row unchanged; no system constant changed (see run C) |
| `change_restore` | restored, configured-hardware recovery verified, the fixture equal to the state before |

In this fixture TIA Portal gave each recreated drive the values the deleted target had freed (IP address, device number,
telegram start addresses), so apply wrote device and head-module names, subnet, IO system, telegram number and size and
port partners, and found the rest already equal. Run C forces the other writes.

Items reported `notRestored` on every target: `UseIpProtocol`, `IpProtocolSelection`, `SubnetMask` and `UseRouter`, which
the recreated drive's node does not declare writable, and, while the target's PROFINET device name is generated, the name
itself. Each read back equal to the target's value.

## Run C: identity that TIA Portal does not hand out again

A padding drive `DrvPad` (192.0.2.21) joined `DriveIoSystem` first, so it took device number 1 and the lowest telegram
addresses; after the fixture it left the IO system again (`network_io_assign` with `disconnect`). T1 and T2 got
192.0.2.57 and 192.0.2.45 and PROFINET device names set directly (`axis-left`, `axis-right`; `PnDeviceNameAutoGeneration`
false first, then the name, as two `network_configure` changes). Before the replacement T1 and T2 held device numbers 2
and 3 and telegram start addresses 260 and 264, none of them the value TIA would assign next.

| Case | Result |
| --- | --- |
| Apply | both targets `replaced`; per target the restore rows `node.Address`, `node.PnDeviceNameAutoGeneration`, `node.PnDeviceName`, `connector.PnDeviceNumber` and `telegrams[0/0].startAddresses` are `written`, and the identity read back after each target has no mismatch |
| Independent reads | IP address, PROFINET device name and generation mode, device number, telegram start addresses, subnet, IO system and port partners of T1 and T2 equal to the state before; `p1082[0]` equal to the reference's; tags, reference, master copies and inventory unchanged |
| System constants | all twelve of the targets' system constants (interface, IO device, ports, module access point, telegram) have new values, for example T1's `IODevice` 268 before and 260 after: TIA Portal assigns hardware identifiers to the recreated items, and the identity helper does not write them (in run A the freed identifiers were assigned again, so none changed) |
| `change_restore` | restored, the fixture equal to the state before |

Three runner attempts before this one stopped in the fixture, not in the kind: `network_configure` refused
`PnDeviceNameAutoGeneration` and `PnDeviceName` in one payload (`AttributeNotWritable`: it checks writability at prepare,
and the name is writable only once generation is off); `hardware_delete` deletes pluggable items and refused the device
path of `DrvPad` (`HardwareNotFound`); and with T2 at 192.0.2.58 the recreated T2 received .58 as the highest address + 1,
so its IP address came back without a write (T1, at .57, had every item written). Run C exists because run A could not
show these writes; it also covers a plan rule added for it: a target whose PROFINET device name is set directly is
restored after its generation mode, although a reference that generates its name does not declare `PnDeviceName`
writable.

## Run B: a `DriveReplaceQualification=true` worker build

The shipped worker has no injection hook; only this build reads `TIAMCP_DRIVE_REPLACE_FAIL_AFTER_DELETE`.

| Case | Result |
| --- | --- |
| Replace T1 and T2 with a failure injected right after deleting T2 (`TIAMCP_DRIVE_REPLACE_FAIL_AFTER_DELETE=2`) | `DriveReplaceIncomplete`, state `recovery_required`; details list T1 `replaced` and T2 `failed` at stage `delete` with the cause `QualificationFaultInjected`; the master copy deleted and no longer listed; T1 and the reference exist, T2 does not |
| `change_restore` of the failed change | restored, configured-hardware recovery verified, inventory, identities, telegrams, tags and master copies equal to the state before |

## Not covered

Drive families other than the G120C PN (no G220 or S210 target was added: the S210 needs an isochronous cycle OB in
the CPU, see the [device copy record](drive-device-copy-20261208.md)); a safety drive, so the PROFIsafe destination
restore is not natively exercised; `telegrams: "reference"` applied (only its refusal ran); a target with a technology
object (`TechnologyObjectConnected` is covered offline only). Offline engineering only: no download or commissioning.

## Interference

Earlier attempts found two faults that were fixed before these runs: the runner's prerequisite changes, and the kind's
address checks, which missed Startdrive telegram ranges because they are not in `DeviceItem.Addresses` (the overlap check
and the tag report now read the telegram rows). Attempts run3 to run9, run13 to run15 and run16 (whose run A passed)
stopped with `EngineeringObjectDisposedException`
("TIA Portal has either been disposed or stopped running") in a read, a preparation or a change. A process watcher showed
every TIA Portal process on the workstation ending within the same seconds; a tool outside this repository was stopping
all `Siemens.Automation.Portal` processes at that time. Those attempts are not part of the evidence.
