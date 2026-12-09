# Drive device copy — 8 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.device-copy.20261208`](../../evidence/local.drives.device-copy.20261208.json) | `qualify_device_copy.py` | passed |

`hardware_copy_device` (#354) copies one device without PLC software through a temporary project-library master copy
into named, addressed and networked copies. Two runs on Debug builds of commit `2c5029d7`, each in its own owned
scratch CPU 1511-1 PN V4.1, where the CPU's PROFINET interface and one SINAMICS G120C PN
(`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`, the newest catalog entry with a firmware suffix) joined the subnet `DriveNet`,
and the drive joined the CPU's new IO system `DriveIoSystem` (`network_configure`, `hardware_add`, `network_io_assign`).

## Run A: the shipped worker

| Case | Result |
| --- | --- |
| 0 and 257 copies | `DeviceCopyCountOutOfRange` |
| A copy without `ipAddress`; the subnet's broadcast address | `InvalidIpAddress` ("none is guessed"; "broadcast address of its subnet (mask 255.255.255.0)") |
| Two copies with one address; the CPU's address | `AddressConflict`; `AddressInUse` naming the CPU's device path |
| `Copy_1` and `copy_1` in one request | `DuplicateCopyName` |
| Unknown subnet, IO system and device user group | `SubnetNotFound`, `IoSystemNotFound`, `GroupNotFound` |
| A copy named like the source; the same with `replaceExisting`; a device item as source | `ObjectExists`; `InvalidRequest` (never replaces its source); `InvalidRequest` naming the device path |
| Every refusal above | device_inventory rows and project-library master copies unchanged |
| Three copies `Copy_1..3` (head modules `CopyAxis_1..3`, 192.0.2.31..33, `DriveNet`, `DriveIoSystem`) | applied with checkpoint, compile of the station (the four drives under `notCompiled`, 0 errors), configured-hardware preservation and save; readback per copy equal to the request, IO system identity checked through `ConnectedIoDevices`, source unchanged, master copy created and deleted (library count 0 before and after) |
| Independent reads of the three copies | `device_inventory` rows, `hardware_inspect` (address, subnet, the first IO connector in `DriveIoSystem`, the shared-device connector unassigned) and `drive_observe` p1120, p1121, p1082 and p922 equal to the source's |
| `Copy_1` again (new head module and address) | `ObjectExists`; with `replaceExisting` the preview lists `/devices/Copy_1` (collides on name), apply deletes it and creates the new copy, read back the same way |
| `change_restore` of the replacement | restored, configured-hardware recovery verified, device_inventory equal to the state before it |
| One SINAMICS G220 (`OrderNumber:6SL41xx-2xxxx-xxFx/V6.6/G220`), added by `hardware_add`, copied once onto `DriveNet` and `DriveIoSystem` | applied with readback, source unchanged, master copy deleted |
| One SINAMICS S210 (`OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210`) copied the same way | `CompileFailed`: "Modules operating in isochronous mode need to be assigned to isochronous cycle organization blocks", and then no update time for any IO device; the master copy was deleted and `change_restore` restored the project |

The G120C PN interface has two IO connectors (the second for a shared device). The first run found that the initial
rule (exactly one connector) refused it; the copy now assigns the first connector, as `network_io_assign` with
`connectorIndex` 0 does, and refuses a source assigned through another one.

## Run B: a `DeviceCopyQualification=true` worker build

The shipped worker has neither of these hooks; only this build has them.

| Case | Result |
| --- | --- |
| One copy into `/groups/CopyGroup` (the group created at prepare by `DeviceUserGroupComposition.Create`, because no MCP route creates device groups) | applied; the copy's path is `/groups/CopyGroup/devices/Grouped_1`, read back as above; device_inventory lists it as the group's only device |
| Three copies with a failure injected after the second (`TIAMCP_DEVICE_COPY_FAIL_AFTER=2`) | `DeviceCopyIncomplete`, state `recovery_required`; details name `Fault_1` and `Fault_2` as completed, `failedCopy` null and the cause `QualificationFaultInjected`; the master copy was deleted and the library holds none; `Fault_1` and `Fault_2` exist, `Fault_3` does not |
| `change_restore` of the failed change | restored, configured-hardware recovery verified, device_inventory and master copies equal to the state before it |

## Not covered

G115D, S120 and drives inside an ET 200SP station; an S210 copy in a CPU with an isochronous cycle OB; copies across projects; a source on an IO system through a second
IO connector; copying the PLC technology objects of a drive. Offline engineering only: no download or commissioning.

## Interference

Four attempts stopped with `EngineeringObjectDisposedException` ("TIA Portal has either been disposed or stopped
running") in the middle of a read, a preparation or `tia_create_scratch`. A process watcher showed every TIA Portal
process on the workstation ending within the same three seconds; a tool outside this repository was stopping all
`Siemens.Automation.Portal` processes at that time. Those attempts are not part of the evidence; the two runs above
completed between its passes.
