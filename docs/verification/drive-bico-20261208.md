# BICO write and reconnect (`drive_parameter_connect`): 9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.bico.20261208`](../../evidence/local.drives.bico.20261208.json) | `qualify_drive_bico.py` | 50 steps passed |

The run used Debug builds of commit `daf14ceb` on one owned scratch project. The scratch had two SINAMICS G120C PN
(`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`, DriveA and DriveB) and one G220 (`OrderNumber:6SL41xx-0xxxx-xxFx/V6.6/G220`),
all added through `hardware_add` and compiled. Each G120C exposes one drive object, addressed as `driveObjectIndex: 0`.
The G220 exposes one drive object, `driveObjectNumber: 1`.

## Applied, read back and restored

Each change below was applied with checkpoint and compile, and the drives were listed under `notCompiled`. The change
read every target back by reference identity, never by display text. `change_status` reported `applied`, and
`drive_observe` showed the new value. `change_restore` then brought back the values from before the change.

- **Same drive object:** `p1055[0]` (scalar 0) connected to `r722.3`. The preview and the readback name the source as
  `{hardwarePath, driveId: "DO@0", name: "r722.3", number: 722, arrayIndex: -1, bit: 3}`. On a G120C, `drive_observe`
  shows the owner as null, because Startdrive cannot read the drive object number; the change resolves the owner
  through the parameter's parent chain.
- **Batch of three rows:** `p2103[0]` set to the constant 1, `p2104[0]` disconnected (from `r722.2` to 0) and
  `p1056[0]` connected to `r722.4`. No other parameter of the drive object changed (`changedCount: 0`).
- **G220:** `c1055[0]` connected to `r722.3`, and `c2103[0]` disconnected (it was connected to `r2050[0].7`).
  `drive_observe` names the owner `DO1`.

## Refused before any write

DriveA was unchanged after all of these:

| Request | Refusal |
| --- | --- |
| `p922` as target | `SafetyBoundary` (protected telegram selection) |
| `r9716` (Safety Integrated, listed in `Parameters`) as source | `SafetyBoundary` |
| `r722` as target | `ReadOnlyParameter` |
| `DI3` as source | `InvalidRequest` (grammar) |
| `r29999` | `ParameterNotFound` |
| `r2090.30` (no such bit) | `ParameterNotFound` |
| Disconnecting the unconnected `p1055[0]` | `InvalidRequest` |
| The other handle form | `DriveObjectHandleMismatch` |
| A batch with one `p922` row | `SafetyBoundary`, none of its rows written |
| A preview made stale by another applied change | `StaleRevision` at apply |
| Source on another device: DriveB `p1055[0]` from DriveA `r722.3`, and G220 `c1055[0]` from DriveA `r722.3` | `InvalidRequest` |

## Attempts and findings on the way

| Run (under `C:\lq\367`) | Kind | Result |
| --- | --- | --- |
| `pb_7969f02a` | Probe | Infrastructure failure: the owned TIA instance was disposed (`EngineeringObjectDisposedException`) while the scratch was being created. |
| `pb_ba4dd7ef` | Probe | Passed. Names carry no leading zeros. Bits are named `r2090.0` in `DriveParameter.Bits`. r-parameters are in `Parameters`. Unconnected binector inputs read as `Int32` 0. |
| `bc_3cfde4bc` | Qualifier | Failed. `p922` refused with `ReadOnlyParameter` instead of `SafetyBoundary`, because the G120C lists `p922` only in `ReadParameters`. Protected numbers are now checked in the payload, before resolution. |
| `pm_6e07e4c4` | Probe | Every multi-axis catalog type found (G130, G150, S120 and S150 with CU320-2 PN, firmware V5.2/V5.2.3) lists one drive object when added. |
| `bc_d2316652` | Qualifier, uncommitted build | Passed. The cross-device row went to apply, where Startdrive's setter refused it ("The BiCo parameter to be connected should be under the same device!"). The write was compensated (1 restored, 0 failed), so the worker now refuses it at prepare. The G220 lists `c1055`/`c2103`, not `p1055`/`p2103`, so the name grammar now accepts `c` targets. |
| `bc_249e53f0` | Qualifier, commit `daf14ceb` | Passed. This is the curated run. |

## Not covered

- **Connection between two drive objects of one device:** not run. Every drive the fixture can add lists one drive
  object, and Startdrive V21 has no member to add one
  ([G-005](../reference/openness-gaps.md#g-005-create-a-drive-object-in-a-drive-control-unit)). The code resolves
  each end independently, so it has no same-object assumption.
- **A source available only in `ReadParameters`:** never seen as a source. The refusal (`UnsupportedParameterValue`)
  is covered offline only.
- **A native setter refusal after preflight:** covered by the earlier uncommitted run only.
- **Not in scope:** online access, download and RAM-to-ROM.
