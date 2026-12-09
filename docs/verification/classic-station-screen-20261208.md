# Classic station view and tag-table creation — 8 December 2026

Two additions for adding a device (station) view to a Classic RT Advanced HMI:

- `hmi_classic_screen_compose` takes `station`, a layout spec of panels and rows that it
  builds from captured prototype items and binds to members of one captured structured
  HMI tag ([guide](../guides/hmi-engineering.md)).
- `hmi_classic_import` takes operation `classic_tag_table_create`: a new Classic tag
  table from one complete tag-table export document, created beside an existing table.

## Public API

The installed V21 assembly `Siemens.Engineering.WinCC` 21.0.0.0, read with
`scripts/Inspect-PublicApi.ps1` (public metadata only), gives
`Siemens.Engineering.Hmi.Tag.TagTableComposition` the methods `Import(FileInfo, ImportOptions)`,
`CreateFrom(MasterCopy)` and `Find(String)`, and no `Create(String)`. The body therefore
imports the document with `ImportOptions.None` (never overwrites) into the composition
that owns the target table. This is a route choice, not an Openness gap: the editor's
"add new tag table" has a documented equivalent in the import.

On the owned fixture below, `TagFolder.TagTables.GetCreationInfos()` returned an empty
list (HmiSeeder `station-fixture`, step `tagTable`), so the composition offers no typed
creation either. Importing a structured Classic tag that names only its PLC links
(`AcquisitionCycle`, `Connection`, `ControllerTag`, `DataType`, `HmiDataType`) is enough:
V21 derives the members from the PLC data type, and the table's export then carries them.
An import document must give every object a unique export-local ID; two objects with
`ID="0"` are refused natively ("Duplicate Simatic ML ID").

## Offline

`tests/TiaMcp.Hmi.Engineering.Tests` (`ClassicStationScreenTests`, `ClassicTagTableCreateTests`,
`GateAdmissionTests`) cover the layout rules, member resolution against the captured tag
export, prototype checks, refusals, the request shape of `classic_tag_table_create`, name
conflicts, the created table's path and the admission of the new operation.

A local parity run compared the composer with the outputs of a throwaway field generator
that this capability replaces: from the same captured prototypes and the same layouts, the
two generated screens (89 and 42 items) came out item for item equal apart from object
names, tab indexes and the order of the items of one panel. The field project, its
captures and the generator stay in local artifacts; nothing of them is in this repository.

## Native

Fixture: `scripts/native/HmiSeeder` mode `station-fixture <new directory>` builds a new
owned project in a seeder-owned TIA: a PC station with WinCC RT Advanced and a CPU
1511-1 PN with the PLC data type `StationValues` (`Values` with five reals, `Status` with
two Booleans), the FB `StationFB` and its instance DBs `StationA_DB` and `StationB_DB`
(member `HMI : StationValues`), an HMI connection, the tag table `Station_A` with the
structured tag `StationA_DB.HMI`, and the screens `Start`, `Prototypes` (rectangle,
header button, headline and label text fields, output IO field, line, range-animated
indicator) and an empty `Station`. HMI and PLC compiled with 0 errors and the project
was archived (`station.zap21`, SHA-256 `15b4e361…`). The fixture has no faceplate type,
so LED cells were not run natively.

Check: `scripts/qualify_hmi_classic_station.py` with the Debug Host and worker of commit
04c71505 (Host SHA-256 `553be5e4…`, worker `74bf4b10…`), on 8 December 2026, against a
retrieved copy of that archive in a worker-owned TIA. 12 of 12 checks passed:

- `hmi_content_fingerprint` with the `Station_A` identity and operation
  `classic_tag_table_create` gave a usable hash; prepare named
  `.../tagTables/Station_B` as the created path.
- `classic_tag_table_create` of `Station_B`, a renamed copy of the `Station_A` export
  (table name and structured tag `StationB_DB.HMI` with its controller tag), applied,
  compiled with 0 errors and saved (116.6 s, checkpoint archive and both compiles
  included). A new capture holds `Station_B` equal to the supplied document apart
  from `DocumentInfo`, export-local IDs and formatting.
- A second create of `Station_B` refused with `HmiNameConflict` before any write.
- `hmi_classic_screen_compose` with a two-panel `station` spec (three voltage columns
  under column headers, power and energy; two indicators and a note) took 0.16 s and
  returned 22 items, no station findings and seven member references, each quoted as
  `"StationB_DB.HMI".…`. The saved XML keeps `<Text><body><p>Messwerte</p></body></Text>`
  unformatted. The preview's 23 layout warnings are 21 `MissingTranslation` (en-US is
  left empty by design) and 2 `ReviewOverlap` (each headline lies on its header
  button by design).
- `hmi_classic_screen_edit` applied the composition to `Station`, compiled with 0
  errors and saved (19.4 s). Its native re-export equals the composition (same
  normalization) and holds all 22 items.
- Host and worker exited with 0 and the owned TIA process exited; the fixture archive
  kept its SHA-256.

Not covered: the `ci-*` interruption scenarios of `classic_tag_table_create`,
`classic-comfort` and `classic-basic`, LED faceplate cells, runtime and visual
appearance, and customer projects ([open items](../TODO.md#classic-station-views-and-tag-table-creation-8-december)).
The run's reports stay in local artifacts.
