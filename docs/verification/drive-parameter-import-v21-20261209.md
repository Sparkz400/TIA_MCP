# Drive parameter import of genuine TIA Portal V21 files — 9 December 2026 (#359)

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.import.v21.20261209`](../../evidence/local.drives.import.v21.20261209.json) | `qualify_drive_parameter_import.py --genuine-exports` (75aab216) | passed, 46/46 steps |

The first run of `drive_parameter_import_preview` on files that TIA Portal itself wrote. A person opened the owned
fixture of the [two-drive run](drive-parameter-import-20261209.md) in the TIA Portal V21 editor and saved the
files below; the runner applied them to a fresh scratch project. The public V21 Startdrive API offers no access to
these files ([G-019](../reference/openness-gaps.md#g-019-export-a-drives-user-defined-parameter-list-or-parameter-view-as-a-file)).

## What the editor wrote

- **The user-defined list is CSV, not JSON or ZIP.** Saving the list offers only "csv files (*.csv)". The file
  starts with a BOM, a `///*****CheckSum (Not to be modified)*****` line and a checksum, then a General Information
  block with localized keys (Author/Autor, Device name/Gerätename, Device type/Gerätetyp, Order number/Artikelnummer,
  Firmware version/Firmware-Version) and the lines of p100, p505 and p595, a blank line and the table
  `Number,Label,Value,Unit,`. The header is English in both UI languages; the decimal separator follows the UI
  language (`123.500` / `123,500`). The format `userDefinedListCsv` reads it; `userDefinedListJson` stays as
  documented and is unverified on V21.
- **The parameter view saved as CSV is a fourth format** (`parameterViewCsv`): a device preamble (`Project,Device,Type,Order
  number,Firmware version,` or its German keys) with the drive unit and power module lines, a blank line and the table
  `Number,Label,Value,Unit,` or, compared with the factory setting, `Number,Label,Value,ValueCompare,DefaultValue,DefaultValueUnit,`
  (`equal`/`unequal`, `gleich`/`ungleich`). Every field is quoted, but quotes inside a field are not doubled
  (`r2`'s value `[12] Operation - RFG frozen, set "RFG start" = "1"`), which a strict CSV reader rejects.
- **No multi-drive Compare Drives CSV offline.** The parameter view compares only with the factory setting, and the
  project compare editor (Tools > Compare > Offline/offline) does not accept drives on its Software or Hardware tab.
  The `Value (<drive>)` layout of `compareDrivesCsv` may come from an online comparison or another tool; it was not seen.

## Inputs

The raw files contain the Windows user name as author. They are kept only in the raw evidence store
(`artifacts/evidence/local.drives.import.v21.20261209/exports/`, named by SHA-256); the repository holds scrubbed copies
under `fixtures/drive-parameter-import/v21-*.csv` (author replaced by `EXPORT-AUTHOR`, the parameter views cut to an
excerpt of 28 rows covering every row shape) with golden previews under `expected/`.

| File (UI language) | SHA-256 | Bytes |
| --- | --- | --- |
| `UserDefinedList.csv` (English) | `27197a9f20ba603dcadf7791d79114120f4d345e02af5cb30281a3c8c0b76a9f` | 936 |
| `UserDefinedList.de.csv` (German) | `1741996ec5daaefd5aef3048f69ce32dcc406e264a95ca0ed772024784a2dde1` | 918 |
| `param-view.csv` (English, no compare) | `f1b596294ee5a17e6a01f09cd11d40fd866eff60a825de199a7931d034966dee` | 44783 |
| `param-view-compare.csv` (English, factory setting) | `ae569fccb71e692a65c1df9ccd041ddc211572037ad674b46bddb6560e1541e9` | 59501 |
| `param-view-compare.de.csv` (German, factory setting) | `dd0b231b3a369be915236605f5f69b7ae86de7d594a2c1fc068ff949c2acb5bf` | 60837 |

## Setup

Owned scratch project, TIA Portal V21 with Startdrive V21, Debug builds of `521ce542` (Host started with
`--toolsets core,reviews`). Two SINAMICS G120C PN (`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`, devices `TiaMcpDrive` and
`TiaMcpDrive2`, `driveObjectIndex` 0) beside the scratch CPU 1511-1 PN, compiled with save. Every file was uploaded with
`artifact_upload_*` and previewed with `format: auto`.

## Results

| Step | Result |
| --- | --- |
| `UserDefinedList.csv` on `TiaMcpDrive` | `userDefinedListCsv`, `utf-8-bom`, locale `en`, order number `6SL3210-1KE21-3AF1`; 5 rows, none skipped; skeleton without a target, then all 5 `ready` without warnings |
| its hand-off | applied unchanged (save, checkpoint, baseline compile, write, compile, save; both drives under `notCompiled`); `drive_observe` read p1001[0]=123.5, p1002[0]=-234.25, p1120[0]=12.5, p1121[0]=7.75, p1003[0]=345.5; a second preview: 5 `unchanged` |
| `param-view-compare.csv` on `TiaMcpDrive2` | `parameterViewCsv`, locale `en`; 1001 data rows: 212 imported, 789 skipped (716 `readOnlyParameter`, 32 `bitOfImportedWord`, 24 `bicoReference`, 17 `emptyValue`; none malformed or ambiguous), four pages of 200; pre-check: 5 `ready`, 166 `unchanged`, 6 `notWritable` (p10 among them), 35 `notFound` (for example p15, p505, p922, p133[0]: drive_observe lists no parameter of that exact name on the drive object) |
| its hand-off, rows p1001[0], p1002[0], p1120[0], p1121[0], p1003[0] | the five ready rows (no other row was ready) applied unchanged and read back with the same values as above; a second preview: 171 `unchanged` |
| `UserDefinedList.de.csv` on `TiaMcpDrive` | locale `de`, decimal comma; 5 `unchanged` |
| `param-view-compare.de.csv` and `param-view.csv` on `TiaMcpDrive2` | locale `de` and `en`; 171 `unchanged`, 6 `notWritable`, 35 `notFound` each |

The owned TIA process exited; the Host exited with 0.

Three earlier attempts the same day failed in the runner, not in the product: a preview with `handoff` and
`maxItems` 500 (refused, the hand-off limit is 200; the runner now pages), a page that lists only skipped rows and so
checks no target, and a status row without an observed type. They are kept outside the evidence.

## Not covered

- Genuine Compare Drives CSV, user-defined list JSON/ZIP and SCOUT/STARTER files: none was available.
- Only five floating-point parameters of drive data set 0 per applied file were written; the other rows of the
  parameter view were compared but already equal. Online values, download and RAM-to-ROM are out of scope.
- The unit-system context (p100, p505, p595) is reported, not compared with the target; p505 and p595 are not listed
  by drive_observe on the G120C drive object.
