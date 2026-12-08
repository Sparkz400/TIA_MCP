# Object schema reads in an owned scratch project — 2026-12-08

`object_schema`, `object_service_probe` and `valid_types` (issue #364) passed natively with the Debug Host and V21
worker built from `15f4c83`, in one owned scratch CPU 1511-1 PN V4.1 (TIA Portal V21 Update 3; started 23:12 UTC,
9 December local time). Evidence: `local.object_schema.native.20261208` (31 stages).

## Fixture

[`qualify_object_schema.py`](../../scripts/qualify_object_schema.py) created the scratch project, added a virtual
`TO_PositioningAxis` 10.0 with `to_create` (compiled and saved) and read everything except the drive from that saved
state. Last it added the newest installed SINAMICS G120C PN, `OrderNumber:6SL3210-1KE21-3AF1/4.7.14`, with
`hardware_add` and saved it with `project_compile`. Every read reported `projectModifiedBefore` and
`projectModifiedAfter` false and the guarantees invoked, attributesWritten, created and deleted false.

## What passed

1. **Block.** `object_schema` of `Main`: 33 attributes, 2 compositions, 6 services and 6 invocations, no value without
   `valuesFor`; with `valuesFor` `Name`, `Number`, `ProgrammingLanguage` and an unknown name, exactly those three were read
   (`Main`, 1) and the unknown one is `notFound`. Pages of 7 rows walked by `pageCursor` (7 pages, 47 rows with
   `includeCreation`) equal one full read with the same fingerprint; a forged cursor and a cursor of the block used on
   the CPU item refuse with `InvalidCursor`.
2. **Hardware.** The CPU device item: 73 attributes, 4 compositions with counts, 44 services, 10 invocations, no creation
   info. `childPath` `DeviceItems[0]` and the same child by its name resolve to the same object; an unlisted composition
   refuses with `CompositionNotFound`.
3. **valid_types.** `service` equals the 44 services `object_schema` lists; `creation` for `DeviceItems` lists no type;
   `generic` for `GetService<T>` (declared on `HardwareObject`, constraint `IEngineeringService`) lists 121 types paged
   by `offset`, `SoftwareContainer` and `DriveObjectContainer` among them; an unknown method is `MethodNotFound`.
4. **Services.** `SoftwareContainer` of the CPU item is read (66 attributes, 1 composition). `ICompilable`, reported but
   not allowlisted, is `ServiceNotAllowlisted`; `AxisHardwareConnectionProvider`, allowlisted but not reported by the
   CPU, is `ServiceNotReported`. On the axis, `AxisHardwareConnectionProvider` and `OutputCamMeasuringInputContainer`
   are read.
5. **Drive.** The drive item reports `DriveObjectContainer`; `object_service_probe` reads it (an `IEngineeringObject`
   with composition `DriveObjects`, count 1), and `serviceChildPath` `DriveObjects[0]` reaches the `DriveObject`
   (1 attribute, 4 compositions, 3 services).
6. **Installations.** `openness_installations` listed the owned Portal with major 21 and the matching
   `21.0/21.0.0.0/net48` installation; the Host's configuration was valid.

## Finding: GetServiceInfos lists the services of the class

A device item's `GetServiceInfos()` returned 44 types on the CPU item and 44 on its card-reader child; the CPU list includes
the Startdrive services (`DriveObjectContainer`, `DriveItemHardwareModule`, ...). On the CPU,
`GetService<DriveObjectContainer>()` returns null, which `object_service_probe` reports as `ServiceUnavailable`. The
`services` section and `valid_types` `service` are therefore candidates, not proof that a service is present; the tool
notes and catalog say so.

## Failed attempts before this run

1. A runner defect (`add_axis` called without its argument) stopped the first run after the scratch was created.
2. In the second run the owned TIA was gone during `hardware_add` of the same G120C PN (`EngineeringObjectDisposedException`,
   "TIA Portal cannot be accessed because it has either been killed or is no longer running"); no application error
   event was logged. The runner now adds the drive last and records a failed add as a boundary.
3. The third run expected `ServiceNotReported` for `DriveObjectContainer` on the CPU; the finding above made it
   `ServiceUnavailable`, and the runner was corrected.

## Limits

- One fixture: CPU 1511-1 PN V4.1, one virtual axis, one G120C PN 4.7.14 not connected to the CPU.
- No attribute of the read targets matched the sensitive-name pattern; the exclusion is covered offline only.
- Generic types reflect this machine's V21 Update 3 assemblies.
