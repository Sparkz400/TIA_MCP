# Drive parameter export import on several drive objects — 9 December 2026 (#359)

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.import.20261209`](../../evidence/local.drives.import.20261209.json) | `qualify_drive_parameter_import.py` (54a03ba6) | passed, 37/37 steps |

**Not qualified: genuine exports.** As on [8 December](drive-parameter-import-20261208.md), every file read in this run
was written by hand for this repository from the column rules in the
[guide](../guides/drives.md#importing-parameter-exports-drive_parameter_import_preview). The public V21 Startdrive API
offers no way to produce a Compare drives CSV or a user-defined list export
([G-019](../reference/openness-gaps.md#g-019-export-a-drives-user-defined-parameter-list-or-parameter-view-as-a-file)),
so this run's saved scratch project is kept as the fixture from which a person exports the files in the TIA editor
(below). The genuine V21 exports made from it were run on the same day
([record](drive-parameter-import-v21-20261209.md)).

## Setup

Owned scratch project, TIA Portal V21 with Startdrive V21, Debug builds of `0596d7e2` (Host started with
`--toolsets core,reviews`). Two SINAMICS G120C PN were added beside the scratch CPU 1511-1 PN and compiled with save:

| | |
| --- | --- |
| Type identifier | `OrderNumber:6SL3210-1KE21-3AF1/4.7.14` (newest installed G120C PN with a `/<firmware>` suffix) |
| Devices | `TiaMcpDrive`, `TiaMcpDrive2`; each drive object addressed by `driveObjectIndex` 0 |

| Input | SHA-256 | Bytes |
| --- | --- | --- |
| `native-g120c-compare-drives-two-drives.csv` (UTF-8 with BOM, `;`, decimal commas; columns `Reference_drive`, `TiaMcpDrive`, `TiaMcpDrive2`) | `07b4563e831e03fac01ab78ba04d5543228e7dfd269747e31928c8ec81891b54` | 524 |
| `native-g120c-user-defined-list.zip` (one entry `UserDefinedList.json`, drive object `TiaMcpDrive`) | `ce57d5300c7db8c77f1a5d07eb316866f5bb4f62fe805fd59718c3fcc36d4960` | 395 |
| `native-g120c-starter.csv` (code page 1252, `CF_EXP_DRVGRID_SYMBOL`, `Offlinewert TiaMcpDrive2`, `Einheit`) | `b87fa5093c9f173c809e7e5e57b70b62b63c33cf679fa7df99ec1f86a093a2ca` | 256 |

All three were uploaded with `artifact_upload_*` and read by `uploadRef`.

## Results

| Step | Result |
| --- | --- |
| Compare Drives CSV, no selection | `DriveImportAxisAmbiguous`, naming the reference and both drive columns |
| `targets` naming `TiaMcpDrive`'s drive object twice | `InvalidRequest` ("same drive object"), before any read |
| `targets` `[TiaMcpDrive → TiaMcpDrive, TiaMcpDrive2 → TiaMcpDrive2]`, `handoff: true` | both drive objects read through `drive_observe`; target 0: 4 rows, 3 `ready`, `p1121[0]` `unchanged` (excluded with `target: 0`); target 1: 3 rows `ready`, `p1002[0]` skipped as `outsideSelectedAxis`; each also skipped the heading row, `r2` and the BICO row. Hand-off: one `drive_parameter_set` payload with `items` for both drives, `itemTargets` `[0, 1]` |
| The same payload with a forged `p9301` row in `items[1]` | refused at prepare: `ParameterNotFound`, "items[1]: No drive parameter has the exact name: p9301 The whole change is refused; nothing was written." |
| `change_prepare`/`change_apply` with the unchanged hand-off | one change: save, checkpoint archive, baseline compile, write, compile, save; both drives under `notCompiled` (no `ICompilable`); readbacks `drive-parameter-readback` and `drive-parameter-side-effects` |
| `drive_observe` | `TiaMcpDrive`: `p1001[0]` 123.5, `p1002[0]` -234.25, `p1120[0]` 12.5; `TiaMcpDrive2`: `p1001[0]` 50, `p1120[0]` 7.5, `p1121[0]` 6.25 |
| Second batch preview | `complete: false`, both targets under `targetsWithoutRows` |
| User-defined list ZIP on `TiaMcpDrive` | skeleton without target, then 2 rows `ready` (`p1121[0]` 7,75 → 7.75, `p1003[0]` 345.5; root row and empty value skipped), warning `deviceTypeDiffers`; applied, read back, second preview 2 `unchanged` |
| STARTER CSV on `TiaMcpDrive2` | encoding `windows-1252`, marker detected; 2 rows `ready` (`p1003[0]` 64H → 100, `p1004[0]` -12,5 → -12.5; BICO text and `r2` skipped); applied, read back, second preview 2 `unchanged` |

The owned TIA process ended after detach and its handle was closed.

**The protected-number guard was not reached natively.** A G120C has no `p9301`, so the forged row failed the exact-name
check first. The run shows that one refused item refuses the whole import batch; the protected-number rule itself is
covered by the offline checks of `drive_parameter_set` ([TODO](../TODO.md#drive-parameter-batches-9-december)).

Three earlier attempts the same day failed in the runner before any import row was applied: `drive_observe` lists the
second drive on its next drive page (the runner now pages with `driveOffset`), the global Python lacked a jsonschema with
Draft 2020-12 (the run uses `C:\lq\venv`), and the batch preview was read under `parameterChanges` instead of `items`
(the third attempt had prepared the batch, nothing was applied). Their reports are kept on the qualification machine
under `C:\lq\359\failed-attempts`.

## Fixture for genuine exports

`--export-instructions C:\lq\359\EXPORT-HERE.txt` kept this run's saved scratch project
(`C:\lq\359\export-fixture\di_3211913c\scratch\...\TiaMcpScratch_20261209_151955_1735ffde.ap21`) and wrote which two
files to export from it in the TIA editor (English user interface): `compare-drives.csv` (the two drives compared) and
`UserDefinedList.json` or `.zip` (a user-defined list of `TiaMcpDrive`), into `C:\lq\359\exports`. Then

```
python -B scripts\qualify_drive_parameter_import.py --host <Host.exe> --worker <V21 worker.exe> --artifacts C:\lq\359 --run-native --genuine-exports C:\lq\359\exports
```

creates a fresh scratch with the same two drive names, matches the Compare Drives value columns to the drives by name
(page by page if a column is too large for one batch), applies them and the user-defined list, and reads every value back.

## Not covered

- Genuine TIA Portal and SCOUT/STARTER exports (above).
- Other drive types, integer, Boolean or enumeration parameters, bit rows, online values, download and RAM-to-ROM.
