# Drive parameter export import — 8 December 2026 (#359)

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.import.20261208`](../../evidence/local.drives.import.20261208.json) | `qualify_drive_parameter_import.py` | passed, 24/24 steps |

**Not qualified: genuine exports.** Every file read in this run, and every golden file under
`fixtures/drive-parameter-import/`, was written by hand for this repository from the column rules in the
[guide](../guides/drives.md#importing-parameter-exports-drive_parameter_import_preview). None came from TIA Portal's
Compare drives editor, its user-defined parameter list, or SCOUT/STARTER, and the TIA UI that makes those files
cannot be driven here. Whether the parsers read genuine exports (column names, separator, encoding, BICO text, bit
notation, decimal separator) is open until a maintainer supplies exports. The catalog row `drive.parameter_import`
stays unverified for that reason; this run verifies the tool `drive_parameter_import_preview` and its hand-off to
`drive_parameter_set`. The open work is in the [TODO](../TODO.md#drive-parameter-export-import-8-december-359).

## Setup

Owned scratch project, TIA Portal V21 with Startdrive V21, Debug builds of `acf0c65d` (Host started with
`--toolsets core,reviews`; the next commit, `5d4a42b0`, only formats and renames methods of the import). A SINAMICS G120C PN was added beside the scratch CPU 1511-1 PN as in
`qualify_drives.py`:

| | |
| --- | --- |
| Type identifier | `OrderNumber:6SL3210-1KE21-3AF1/4.7.14` |
| Drive object | `driveObjectIndex` 0 (the G120C's drive object number is unreadable) |

| Input | SHA-256 | Bytes |
| --- | --- | --- |
| `native-g120c-compare-drives.csv` (UTF-8 with BOM, `;`, decimal commas, axes `Reference_drive` and `TiaMcpDrive`) | `1d5847633e059de9c6fe7b75e3e35d98fafb92aaf644cd2bc91f6b9bffb29d67` | 421 |
| `native-g120c-user-defined-list.zip` (one entry `UserDefinedList.json`, drive object `TiaMcpDrive`, DeviceType `SINAMICS G120C PN`) | `ce57d5300c7db8c77f1a5d07eb316866f5bb4f62fe805fd59718c3fcc36d4960` | 395 |

Both were uploaded with `artifact_upload_*` and read by `uploadRef`.

## Results

| Step | Result |
| --- | --- |
| Compare Drives CSV, no axis selected | `DriveImportAxisAmbiguous`, naming both value columns |
| Compare Drives CSV, `sourceDriveName: TiaMcpDrive`, no target | 7 data rows: 3 imported (`p1001[0]` 123,5 → 123.5, `p1002[0]` -234,25 → -234.25, `p1120[0]` 12,5 → 12.5); skipped: header row, `r2` (`readOnlyParameter`), `p1135[0]` (`outsideSelectedAxis`, only the reference column has a value), `p840[0]` (`bicoReference`). Hand-off `complete: false`, no hardware path, handle or expected values |
| Same, with the drive object as target | 3 rows `ready`, all `System.Single`; complete `drive_parameter_set` payload with the observed values as `expected` |
| `change_prepare`/`change_apply` with that payload, unchanged | applied (save, checkpoint, baseline compile, write, compile, save); before 0, 0, 10, after 123.5, -234.25, 12.5; side-effect readback: no other parameter of the drive object changed |
| `drive_observe` | reads 123.5, -234.25, 12.5 |
| Second preview with target | 3 rows `unchanged` |
| User-defined list ZIP, `format: userDefinedListJson`, no target | 4 data rows: 2 imported (`p1121[0]` 7,75 → 7.75, `p1003[0]` 345.5); skipped: the root row of `p1121` (`rootRow`), `p1135[0]` (`emptyValue`) |
| Same, with the drive object as target | 2 rows `ready`; warning `deviceTypeDiffers` (the file's device type text against the target's order number; a warning, not identity) |
| `change_prepare`/`change_apply` | applied; before 10, 0, after 7.75, 345.5; no other parameter changed |
| `drive_observe`, second preview | reads 7.75, 345.5; 2 rows `unchanged` |

The device compile of both changes lists the drive as not compiled (the G120C exposes no `ICompilable`), as in
earlier drive runs. The TIA process started by the run ended and its handle was closed.

## Not covered

- Genuine TIA Portal and SCOUT/STARTER exports (above).
- A STARTER CSV applied to a drive: STARTER parsing is tested offline only.
- Other drive types, integer, Boolean or enumeration parameters, bit rows (Startdrive lists no separate bit
  parameters, so the pre-check reports them `notFound`), online values, download and RAM-to-ROM.
