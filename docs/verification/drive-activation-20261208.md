# Drive-object activation and function in use — 8 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.activation.20261208`](../../evidence/local.drives.activation.20261208.json) | `qualify_drive_activation.py` | passed |

Issue #373 adds two offline commissioning kinds, `drive_activation_set` and `drive_function_in_use_set`
([drives guide](../guides/drives.md#activate-drive-objects-and-functions-commissioning)).

## Pinned API

From the installed `C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48\Siemens.Engineering.Startdrive.xml`
(SHA-256 `a7a1f72b0c7c6aebba4187d21db9931690c6609c154e1b4aa358097ad8f4fa73`) and the metadata of
`Siemens.Engineering.Startdrive.dll` 21.0.0.0 (SHA-256 `3f7536e3135829f79003b701ddbda41db72ba5050857ba145d6402be7c1ff7d7`,
MVID `fa01f81a-a6e2-44d0-9d06-b867c25493c0`), read on 8 December 2026:

| Member | Type / signature | XML summary |
| --- | --- | --- |
| `DFI.DriveFunctionInterface.DriveObjectFunctions` | property, `DriveObjectFunctions` | "Gets the DriveObjectFunctions object" |
| `DFI.DriveObjectFunctions.DriveObjectActivation` | property, `DriveObjectActivation` | (also `DriveObjectTypeHandler`, `Parent`) |
| `DFI.DriveObjectActivation` | class | "This class is responsible for activating and deactivating the DriveObject" |
| `DriveObjectActivation.ActivationState` | `DriveObjectActivationState`, get only | "Gets the state of the activation" |
| `DriveObjectActivation.IsActive` | `bool`, get only | "Returns true if the DriveObject is active" |
| `DriveObjectActivation.ChangeActivationState` | `bool ChangeActivationState(Enums.DriveObjectActivationState)` | "Changes the activation state of the DriveObject" |
| `Enums.DriveObjectActivationState` | `Deactivate` = 0, `Activate` = 1, `DeactivateAndNotPresent` = 2 | "The state of the activation" |
| `DFI.DriveFunctionInterface.FunctionInUse` | property, `FunctionInUse` (also on `OnlineDriveFunctionInterface`) | "Gets the FunctionInUse object" |
| `DFI.FunctionInUse` | class | "This class is configure FIU for 3rd Gen Drives" |
| `FunctionInUse.Activate` | `bool Activate(Enums.FunctionKeys)` | "Activate FIU for the drive" |
| `FunctionInUse.Deactivate` | `bool Deactivate(Enums.FunctionKeys)` | "Deactivate FIU for the drive" |
| `FunctionInUse.SetSIAxisType` | `bool SetSIAxisType(Enums.RotaryLinearFlag)` | "Deactivate FIU for the drive" (Siemens' text; the member sets the Safety Integrated axis type) |
| `Enums.FunctionKeys` | `BasicPositioner` = 0, `TechnologyController` = 1 | "Enumeration for Basic positioner(EPOS)", "... Technology controller(PID)" |

There is no `Activate()`, `Deactivate()` or `DeactivateAndNotPresent()` method on `DriveObjectActivation` (the issue's
guess); the one setter takes the enum. `FunctionInUse` has no member that reads which functions are in use. The kinds
never call `SetSIAxisType`; Safety Integrated names refuse with `SafetyBoundary`.

## Family probe

A probe on an owned scratch CPU 1511-1 PN (runner kept out of the repository; reports `C:\lq\373\pr_*`) added one drive
per family from catalog entries with a firmware suffix, compiled, and prepared and applied each kind on each drive.
Runs `pr_92322028` (catalog listing) and `pr_55d0f819` (the owned TIA disappeared: "TIA Portal cannot be accessed
because it has either been killed or is no longer running"; infrastructure, rerun) preceded the complete run
`pr_8a907aee`:

| Family (catalog entry) | DriveObjectActivation | Deactivate / activate | FunctionInUse | BasicPositioner | TechnologyController |
| --- | --- | --- | --- | --- | --- |
| G120C PN (`6SL3210-1KE32-4UF1/4.7.14`) | not exposed (null) | — | not exposed | — | — |
| G220 (`6SL41xx-2xxxx-xxBx/V6.6/G220`) | `Activate` | `ChangeActivationState(Deactivate)` returns false | yes | activate and deactivate apply | activate and deactivate apply |
| S200 (`6SL5510-1BE17-0AFx/V6.5/S200`) | `Activate` | returns false | yes | activate and deactivate apply | refused at apply |
| S210 (`6SL5310-1BE17-0xFx/V6.4/S210`) | not exposed | — | yes | activate and deactivate apply | refused at apply |
| S220 control unit (`6SL5140-3MA00-0Axx/V6.6/S220`) | `Activate` | both apply, read back | yes | refused at apply | refused at apply |
| S120 Integrated of a SIMATIC Drive Controller (`6ES7615-xDS1x-0xxx/V5.2.3/S120`) | `Activate` | both apply, read back; telegram 393 kept | not exposed | — | — |

"Refused at apply" is Startdrive's exception "An error occurred while setting the attribute The selected device does
not support the current action". Every failed apply left the change `recovery_required` and `change_restore` restored
it. The G220 and S200 have one drive object (the converter's own axis); Startdrive declines to deactivate it.

Function state: `FunctionInUse` cannot be read, so the probe recorded every parameter change of the switch. Activating
the basic positioner on the G220 added about 650 parameters to `DriveObject.Parameters` (6098 to 6746), among them
p2571 (maximum velocity, 500 after activation); deactivating removed them again or left them without a value. The
technology controller adds p2200..p2201 and the p22xx group (p2201 = 10 after activation, missing before). The kinds
therefore read a function as active when its indicator, p2571 or p2201, is listed with a value. A drive object resolved
before the switch does not list the added parameters, so the readback resolves every drive object again.

## Qualification

`qualify_drive_activation.py` on Debug builds of commit `8f528105` added the G220, S210, S220, S120 Integrated and
G120C PN from the probe's catalog entries to an owned scratch CPU 1511-1 PN and compiled (report
`C:\lq\373\da_ccaae17a`):

| Case | Result |
| --- | --- |
| No `acknowledgeCommissioningEffect`; activation on the G120C and S210; a function on the G120C | `InvalidRequest`; `UnsupportedCapability` (no `DriveObjectActivation` / `FunctionInUse`) |
| `SafeStop1`, `SetSIAxisType`; `Homing` | `SafetyBoundary`; `UnsupportedCapability` naming the two `FunctionKeys` |
| Stale activation and function `expectedState`; a change that changes nothing; the same drive object twice | `ExpectedValueMismatch`; `InvalidRequest` |
| Batches whose second row is the G120C | `UnsupportedCapability` before any write; all states unchanged |
| Batch: S220 and S120 to `inactive` | applied with checkpoint, device compile (station clean, every drive under `notCompiled`) and save; both read back `inactive`, cascade empty, the S120 keeps telegram 393 |
| `change_restore` of that batch | both `active` again |
| A preview prepared before a competing deactivation of the S220 | `StaleRevision` at apply; the S220 then activated again and read back `active` |
| S120 to `deactivatedAndNotPresent` | Startdrive returns false: `MutationVerificationFailed`, restored from the checkpoint (a V21 boundary on this drive) |
| G220 `BasicPositioner` on, then off | applied; p2571 listed with 500, then not listed; 665 and 626 other parameters changed, none in p9300..p10999 |
| Batch: S220 then G220 to `inactive` | the G220 returns false; the S220 write is compensated, the change is `recovery_required`, `change_restore` restores it, both read `active` |
| Batch: G220 then S210 `TechnologyController` on | Startdrive refuses the S210 row; `recovery_required`, `change_restore`, the G220's technology controller reads `inactive` |

Failed attempts, all reruns of the same runner: `da_4c198256` and `da_bfd9125c` lost the owned TIA during
`tia_create_scratch` / `tia_start` ("TIA Portal has either been disposed or stopped running", "Connection to TiaPortal
failed"), `da_90312a0a` lost it during a refusal step ("TIA Portal cannot be accessed because it has either been killed
or is no longer running") and `da_9357b338` again during scratch creation (infrastructure: other agents ran TIA
instances on the machine; the same steps passed in the next run). `da_dc92169d` found a real defect: the shared `ChangeBatchRules`
refused `payload.items` for the two kinds; commit `8f528105` lets them preflight their own items, and the passing run
used that build.

## Not covered

A container with several drive objects (Startdrive V21 cannot create drive objects, G-005), so a real cascade, online
activation, download, RAM-to-ROM and anything that moves an axis. FunctionInUse's lack of a state member is handled
through the indicator parameters and is not registered as an Openness gap.
