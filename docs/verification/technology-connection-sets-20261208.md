# Technology connection sets and catalog — 8 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.technology.connections.20261208`](../../evidence/local.technology.connections.20261208.json) | `qualify_technology_connections.py` | passed, 38/38 steps |

Issue #361. `to_connect` takes `connections` (1..16 slot rows in one checkpoint), `sensorActivation`
(`Sensor[n].Existent`), `sensorChannel` (`Sensor[n].Interface.Number`) and `replaceConnected`; the read-only tool
`technology_connection_catalog` lists every connection slot of a PLC's technology objects and maps each drive telegram
to the slots on its exact address ([guide](../guides/engineering-workflows.md#technology-connections)).

Run on Debug builds of `b9c5dc6d` in an owned scratch project. Fixture: a CPU 1511T-1 PN V4.1
(`OrderNumber:6ES7 511-1TL03-0AB0/V4.1`, the newest catalog entry; a positioning axis on a T-CPU has four sensor
interfaces, on a CPU 1511-1 PN one), a compiled virtual axis, one TM PosInput 2 V2.0 with channels 0 and 1 in
MotionControl mode, and one SINAMICS G120C PN (`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`) on the T-CPU's IO system.
Copy-aware: the drive was copied twice with `hardware_copy_device` and `TO_PositioningAxis` 10.0 `CnAxis_1` (created
with `unprofiledAcknowledged`; the pair is not profiled for this CPU) twice with `to_copy`, before any connection.

| Case | Result |
| --- | --- |
| Catalog before any change | 36 slot rows (`unconnected`, `notExposed` for services the axes lack), equal to `technology_read` for every slot of the three axes; the three main telegrams with no slot |
| 17 rows; one slot twice | `InvalidRequest` ("1 to 16"; "connections[0] and connections[1] both change actor") |
| Two actors on one main telegram | `DuplicateWriter` |
| A safety telegram; `sensorIndex` 4 of four sensors; `sensorActivation: false` with a target | `SafetyBoundary`; `SensorIndexOutOfRange` ("0..3"); `InvalidRequest` |
| Every refusal | `technology_read` connection rows of the three axes unchanged |
| One change: the actors of `CnAxis_1..3` on the three main telegrams, `CnAxis_1` sensors 0 and 1 on TM channels 0 and 1 with `sensorActivation: true` and `sensorChannel: 1` | applied, PLC compile without error, saved; progress readback per slot (`Sensor[2].Existent` written false to true before connecting); actors read back at bits 2048, 2080 and 2112, the sensors at 0/0 and 128/32; Existent and `Interface.Number` read back |
| Catalog after it | equal to `technology_read`; the reverse index maps each main telegram to exactly the actor connected to it |
| Torque on the third drive's main telegram (`AllowAllModules`) beside `sensorActivation: true` on sensor 2 | Siemens refused `Connect`: "Target not available for input=2112 and output=2112"; the progress readback lists the activation written and the torque row failed at `connect`; `change_restore` restored, `Sensor[3].Existent` reads false again |
| `CnAxis_2` actor onto the first drive's telegram with `replaceConnected` | `DuplicateWriter` naming the connected actor of `CnAxis_1` |
| Swap of the `CnAxis_2` and `CnAxis_3` actors without `replaceConnected` | `ConnectedSlotNotAcknowledged` naming the previous address bits |
| The same target again | `InvalidRequest` ("nothing would change") |
| The swap with `replaceConnected: true` | preview rows `replace` with `replaces` and a warning per slot; applied, compiled; the catalog's reverse index shows the swap |
| `sensorActivation: false` on `CnAxis_1` sensor 1 (single-slot form) | disconnected, `Sensor[2].Existent` reads false, compiled |
| `AllowAllModules` from `CnAxis_2` sensor 0 to the TM module (`inputHardwarePath` = `outputHardwarePath`) | `Connect` connected the module's channel 0, which `CnAxis_1` already used; the PLC compile refused the change and `change_restore` restored it |
| `AllowAllModules` from `CnAxis_2` sensor 0 to the free TM channel 1 addresses (128/32) | applied, compiled; `compatibilityUnverified` in the preview warnings and rows and in the receipt's `technology-connection-readback`; `ConnectOption` reads back `Default` |
| `sensorChannel: 2` on `CnAxis_1` sensor 0 (channel-only row) | `Sensor[1].Interface.Number` written and read back 2; compiled |
| Final catalog | equal to `technology_read` |

## Findings

- Connecting a sensor does not set `Sensor[n].Existent`: on the T-CPU, sensor 1 connected while `Sensor[2].Existent`
  stayed false (probe before the qualifier). `sensorActivation` writes it explicitly.
- V21 reads `ConnectOption` back as `Default` after an `AllowAllModules` connect. Apply now requires a requested
  `Default` to read back and only records the option an `AllowAllModules` slot reports.
- `Connect(module, module, AllowAllModules)` on the TM chose its first channel although another axis used it; only
  the compile refused it. The duplicate-writer check covers actors; encoders sharing a channel are left to the compile.
- Torque on G120C telegram 1 is refused by Siemens with `Default` and `AllowAllModules`; it is not an Openness gap (the
  telegram carries no torque data).

## Not covered

Torque on a drive telegram with torque data; external encoders, measuring inputs and output cams in connection sets;
safety technology objects (refused by rule, no F-CPU fixture); other CPUs, TO versions and drive families; a routine
chaining the copies and the connection set. Offline engineering only: no download or commissioning.

## Interference

Three earlier attempts stopped on runner errors (a PLC selector, a `drive_observe` call by device path and one whose
parameter budget hid the copies). A fourth completed on the build before the `ConnectOption` change: both
`AllowAllModules` attempts failed apply verification because the option read back `Default`, which led to that change.
A fifth stopped when every TIA Portal process on the workstation ended during `network_io_assign`
(`EngineeringObjectDisposedException`). None of them is part of the evidence.
