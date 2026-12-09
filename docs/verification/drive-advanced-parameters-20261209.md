# Non-public AdvancedParameters fallback — 9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.advanced-parameters.20261209`](../../evidence/local.drives.advanced-parameters.20261209.json) | `qualify_drive_advanced_parameters.py` | passed (the fallback itself read nothing; see below) |

The fallback of issue #369 is unsupported and experimental. Behind the Host option `--enable-non-public-composition`,
it reads drive parameters through `((IEngineeringObject)driveObject).GetComposition("AdvancedParameters")`, a
composition name the V21 Openness SDK metadata does not document ([drives guide](../guides/drives.md#non-public-advanced-parameters-unsupported-experimental),
gap G-018 in the [Openness gap register](../reference/openness-gaps.md)).

**Result in one line:** on V21, the name is refused on an **offline** `DriveObject`, tested on three drive families.
Online drive objects are **untested**, because no physical drive was attached. The fallback addresses offline drive
objects only. The online route of #370's restart (`p972` on an `OnlineDriveObject`) is therefore neither confirmed
nor ruled out.

The run used Debug builds of commit `121a2989` on TIA Portal V21 with Startdrive (`Siemens.Engineering.Startdrive.dll`
file version 2100.0.2300.2, assembly version 21.0.0.0). It worked in one owned scratch CPU 1511-1 PN V4.1, which
received three offline drives from the catalog, each with its default drive objects and nothing configured:

| Drive | Type identifier | Drive object |
| --- | --- | --- |
| `Adv_g120c` (G120C PN) | `OrderNumber:6SL3210-1KE21-3AF1/4.7.14` | `DO@0` (number unreadable, as on every G120C PN) |
| `Adv_s120` (S120 CU320-2 PN) | `OrderNumber:6SL3040-1MA01-0Axx/V5.2.3/S120` | `DO1` (the control unit; no axis added) |
| `Adv_s210` (S210) | `OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210` | `DO1` |

The project was compiled and saved by a Host without the option. It was then reopened in a fresh owned TIA by a Host
with the option. Each Host's TIA process exit was verified.

## Gate off (Host without `--enable-non-public-composition`)

| Case | Result |
| --- | --- |
| `tools/list` | `drive_advanced_parameters_probe` not listed |
| `tia_capabilities` | `nonPublicComposition.advancedParameters`: `enabled: false`, `probe: disabled` |
| Ordinary `drive_observe` (`parameterNumbers` 307, 972) | no `advancedParameters` in the result or in any drive object |
| `drive_observe` with `advancedParameters` and `allowNonPublicComposition: true`; with `advancedParameters` only; with `allowNonPublicComposition: true` only | each `NonPublicCompositionDisabled` from the Host: "... The Host must be started with --enable-non-public-composition (off by default, unsupported and experimental); nothing was sent to the worker." |

## Gate on (Host with `--enable-non-public-composition`)

| Case | Result |
| --- | --- |
| `tia_capabilities` before any probe | `enabled: true`, `probe: notProbed` |
| `drive_advanced_parameters_probe`, `parameterNames` `p307[0]`, `p972` | every drive object `probe: error`, `exceptionType: EngineeringNotSupportedException`, reason "GetComposition("AdvancedParameters") threw EngineeringNotSupportedException: 'AdvancedParameters' is not supported by type 'Siemens.Engineering.MC.Drives.DriveObject'." One native call per drive object, no other name tried |
| `drive_observe` `advancedParameters: ["p307[0]", "p972"]` on each of the three drives | `UnsupportedCapability`: "No drive object at <path> offers the non-public AdvancedParameters composition: <driveId>: error (...). No other composition name is tried; nothing was read." with the per-object probe in `details` |
| `object_service_probe` `DriveObjectContainer`, `serviceChildPath` `DriveObjects[0]` (documented `GetCompositionInfos`) | the same compositions on all three drive objects (`Siemens.Engineering.MC.Drives.DriveObject`): `Parameters`, `ReadParameters`, `Security` and `Telegrams`; no `AdvancedParameters` |
| `drive_observe` without `allowNonPublicComposition`; without `hardwarePath` | `InvalidRequest` |
| `drive_observe` and the probe with `p9601` | `SafetyBoundary`, nothing read |
| `tia_capabilities` after | `probe: error`, `lastProbe` `{operation: drive_observe, driveObjects: 1, error: 1, nativeCompositionCalls: 6}` |
| Public reads before and after | equal |

The capability row counted 6 native calls: 3 from the probe and 1 from each of the three reads. The worker memoizes by
drive object instance, and each request enumerates new instances, so the memo holds within a request.

## What the public compositions gave

In the same run, an ordinary `drive_observe` with `parameterNumbers` 307 and 972 returned these rows, all with value `0`.
This is a new, unconfigured project.

| Drive | Rows (composition) | Missing |
| --- | --- | --- |
| G120C PN | `p307[0]`..`p307[3]` (ReadParameters), `p972` (ReadParameters) | none |
| S120 control unit | `p972` (ReadParameters) | 307 |
| S210 | `r307[0]` (Parameters), `p972` (ReadParameters) | none |

So the two motivating names can be read through the public API on these drives. `p972` is listed only by `ReadParameters`,
not by `Parameters`.

## Earlier attempt

A first run of the same commit's binaries, with an earlier version of the runner, saw the same `EngineeringNotSupportedException` on all three drive
objects. It stopped at the runner's own assertion that some value had been read. The runner now checks
consistency instead: rows where the probe found the composition, a precise refusal where it did not. It also lists the public compositions. The
second run is the evidence.

## Limits

- No value was read through the fallback. On this installation the composition name is not supported by `DriveObject`
  for these families, so the read path has not run natively; it is covered only by the offline rules tests.
- Offline engineering only. Catalog default drive objects only: the S120 control unit, no servo axis, no G220. Not
  tested: Startdrive updates and a TIA Portal Add-In context. An `OnlineDriveObject` was not tested either, because no
  physical drive was attached. The V21 metadata documents `GetComposition` on `OnlineDriveObject` as well, and types
  its `Parameters` as `DriveParameterComposition`. The probe on a bench drive is open in [TODO](../TODO.md) (B05,
  with #370's restart).
- Metadata check, 9 December 2026: neither `AdvancedParameters` nor `SetAdvancedParameters` occurs in any XML or
  public assembly of `PublicAPI/V21/net48`, and `DriveParameterComposition` has no such member. The `SetAdvancedParameters`
  that #370 cites from SINAMICS SDC is, by static analysis, an extension method of SDC's own helper library. It runs
  the request in a separate helper process that attaches a second Openness client to the TIA Portal instance. It is
  not an Openness API (gap G-018).
