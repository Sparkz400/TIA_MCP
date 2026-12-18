# SINAMICS drives (Startdrive)

Two native routes use the optional SINAMICS Startdrive V21 Openness assembly
`Siemens.Engineering.Startdrive.dll` from the installed `PublicAPI\V21\net48`
directory. Both work on the offline project only. Without Startdrive the worker
starts and every other tool works; these routes return `UnsupportedCapability`.
`target_capabilities` on a drive hardware item reports whether the
`DriveObjectContainer` service is present.

`drive_observe`, `drive_parameter_set` and `drive_telegram_set` (the main
telegram number change) are natively qualified on one SINAMICS G120C PN
(6SL3210-1KE21-3AF1, firmware 4.7.14) in an owned scratch, offline values only
([record](../verification/drives-index-20261101.md)). `drive_telegram_set` also resizes one channel of the main,
supplementary or additional telegram (`operation: resize`, `direction`, `size` in
PROFIdrive words, `keepOriginalAddress`) and inserts or erases a torque telegram; resizes,
the additional insert and erase passed natively on the same drive, which refuses torque
telegrams ([record](../verification/drives-telegram-resize-20261107.md)). PKW has no
Openness setter; it follows the telegram number.

`drive_motor_configure` projects a motor without a Siemens code number into one drive data set through Startdrive's
`HardwareProjection`: payload `hardwarePath`, the drive object handle, `driveDataSet`, an optional `motorType`
(`InductionMotor` or `SynchronousMotor`) and 1–64 `entries` (`name`, `expected`, `value`), all as text exactly as
`drive_observe` `motorDataSets` reports them. Apply sets the motor type, then the entries, then
`ProjectMotorConfiguration`, and reads every entry back. It passed natively on a G220 with a six-entry nameplate
([record](../verification/drive-motor-configure-20261108.md)). The G220 refuses `SetMotorType` because its motor is a
plugged hardware item, so omit `motorType` there. A freshly added G120C has no motor type, so its motor data set reads
nothing until `motorType` is set ("No motor type is defined"); natively `SetMotorType` and `ProjectMotorConfiguration`
work on a G120C PN, which has only data set 0 and no encoder projection
([re-run](../verification/drive-motor-configure-20261108.md#re-run-of-18-december-2026)). The change kind itself is
not yet qualified on a G120C. `drive_parameter_connect` writes BICO interconnections, constants and disconnections on
offline drive objects of one device ([below](#connect-bico-interconnections-drive_parameter_connect)); it passed
natively on two G120C PN and a G220. There is no encoder change kind: the G220 refuses `SetEncoder` the same way
([encoder projection](../verification/drive-motor-configure-20261108.md#encoder-projection)). The
[Startdrive plan](../plans/expansion-plans/startdrive.md) lists the remaining
work (PKW edits, TO connection, DRIVE-CLiQ, online writes,
download, activation, security, safety).

Online access to a real drive (`drive_online_*`: parameter reads and writes, activation, RAM-to-ROM,
download and upload) works outside these offline tools, behind the off-by-default Host option
`--physical-drive-online`; see [real drives](../reference/physical-drive-online.md).

## Observe drives: `drive_observe`

`drive_observe(hardwarePath?, projectName?, maxItems, parameterOffset,
parameterNumbers?, motorDataSets?, encoderNumbers?, driveOffset, referenceHardwarePath?,
referenceDriveObjectNumber?, referenceDriveObjectIndex?, includeComponents)` reads one exact drive
`hardwarePath` (from `project_inventory`/`hardware_inspect`) or every hardware
item that exposes a `DriveObjectContainer`. It changes nothing.

### Which drives it finds

Discovery runs first and on its own bound (50,000 items): every device item of every
device is asked for the `DriveObjectContainer` service, nested items included (modules
in an ET 200SP or ET 200MP rack, submodules of a drive, items in device groups), and so
are items a device lists only through its `Items` association (`reachedBy: "Device.Items"`,
path built from the item's parents). One item that cannot be read is a warning and never
hides its siblings. `discovery` reports `drivesDiscovered`, `drivesReturned`,
`nextDriveOffset`, `unobservedDrives` and `lookupTruncated`.

`maxItems` (1..2000) bounds the rows of one call (drive objects, parameters, telegrams,
motor/encoder entries). Before 1 December 2026 the first drives used up that budget and
the walk stopped there, so later drives were missing without an error except
`completeness.truncated`. Now every discovered drive is listed: drives past the budget
appear in `discovery.unobservedDrives`, and `discovery.nextDriveOffset` is the first drive
not fully observed; pass it as `driveOffset` to continue. Each drive row has
`complete`.

Several items of one drive (for example its drive control, motor and encoder items) can
expose containers that list the same drive objects; a SINAMICS S210 (`System:Rack.S210-3`)
can list its one drive object at up to four: drive control, motor, measuring system and
encoder evaluation (the owned fixture of 8 December 2026 showed drive control and motor). Each drive object is reported once, at the first item in hardware order. Two
listings are one drive object when Startdrive's own `DriveObject.Equals` says so, or when
they sit in the same device with the same readable drive object number and the same
telegrams and address ranges; names are never compared, and nothing merges across devices
or when the number or telegrams cannot be read. Without `hardwarePath`, an item whose every
drive object is listed at another item is folded into that item's row: the row names it in
`driveObjectsAlsoListedAt`, `discovery.driveItemsFolded` counts such items, and
`drivesDiscovered` and `driveOffset` count drives, not items. An item that lists some
objects of its own and some listed elsewhere keeps its row and names the other item in
`driveObjectsListedAt`. With `hardwarePath` set to any of the items, the row reports every
object of that item's own container.

The same rule decides which drive objects `technology_connection_catalog` indexes
(`driveIndex` has one row per telegram, not one per item) and which PROFIsafe telegrams
`safety_inspect` `fioTagCheck`, `safety_review` and the F-I/O address guards read. Before
9 December 2026 the safety reads did not deduplicate: an S210's telegram 30 was one range
per item, and a correct status bit such as `%I10000.0` was reported as a critical
`FIoOperand.straddles` across "four drives" (its `lengthBits: 1` is the operand's own
length, a Bool, and never caused it).

`discovery.components` (with `includeComponents`, the default) lists items without drive
objects that expose another Startdrive drive service (`DriveItemHardwareModule`,
`ModuleAccessPoint`), with name, type identifier, order number and Startdrive's component
and type name (at most 2,000, `componentsTruncated`; probes Startdrive refuses on items
without a drive service and failures of the `Device.Items` association are tallied by exception type in `discovery.probeErrors`). Such an
item is drive hardware whose drive objects sit at another item or device; on a project where a module in a rack shows up there but in no `drives` row, its
drive objects are reached elsewhere (see the native check in [TODO](../TODO.md)).

Each drive row's `identity` names the order number and firmware of the nearest item that
exposes them, the item itself, then its parent items, then the device, with the source
path of each (`orderNumberSource`, `firmwareSource`). The snapshot `identity` carries the
same values.

Each `drives[].driveObjects[]` row has the `driveObjectNumber` and a `snapshot`
in the exact v2 snapshot format of the
[supplied drive review](../reference/drive-profile-review.md). Startdrive cannot
read the number of some drives (a G120C PN V4.7 answers "Drive object number could
not be retrieved"). On a drive where any number cannot be read, every row reports
`driveObjectNumber: null` and `driveObjectIndex`, its zero-based position in the
drive's `DriveObjects`, and a warning names the native error; one drive never mixes
the two handles.

- `identity`: `driveId` is the local handle `DO<driveObjectNumber>`, or
  `DO@<driveObjectIndex>` on a drive addressed by index; order number
  and firmware come from the nearest item exposing them (see above); family and
  parameter set are null with a reason.
- `parameters`: name, number, arrayIndex, unit, value and metadata (parameter
  text, array length, min/max, enum labels) from `DriveObject.Parameters`.
  Values are `scalar` (CLR type and invariant text), `reference` for a BICO
  source (`DO<n>` and the exact source name; the owner stays null with a reason when
  its number cannot be read) or `unavailable` with a reason.
  `access` is always `unknown`: Openness does not expose per-parameter write access.
- `telegrams`: type, number, input/output size in bytes and the telegram's
  `Address` ranges (start byte, length in bits). PLC ownership is not resolved.

Parameters page per drive object: pass the
reported `nextParameterOffset` as `parameterOffset`. `parameterNumbers` keeps
only those exact numbers. `parametersComplete` is true only for an unfiltered,
unpaged, untruncated capture.

### p and r parameters

A SINAMICS parameter number is either an adjustable p-parameter or a display r-parameter
on a given drive; `parameterNumbers` filters by number, so one drive can answer 305 with
`p0305[0]` and another with `r0305`. `parameterSources` (beside the snapshot, which keeps
the review format) says for every returned name its `kind` (`p` or `r`), the composition it
was read from (`Parameters` or `ReadParameters`), whether it is an `offlineWriteCandidate`
(listed by `Parameters`, a p-parameter, a scalar value, not protected) and why not.
The requested numbers that `DriveObject.Parameters` does not list are read in one pass over
`DriveObject.ReadParameters` (every array element; `includeReadParameters=false` skips it);
`parameterNumbersMissing` lists numbers found in neither, `readParametersError` names an
exception Startdrive raised during that pass and `readParametersScanTruncated` a pass cut at
50,000 rows. p0300 and p0301 (motor type and code) are never `copyCandidates`: changing them
makes Startdrive recalculate the motor data. For array parameters indexed by motor or drive data set
(p0305[0], p1460[1]) the array index is the data set number; Openness does not say which
parameters are indexed that way.

### Compare axes with a reference

`referenceHardwarePath` with `referenceDriveObjectNumber` or `referenceDriveObjectIndex`
names a correctly configured axis. Without `parameterNumbers` the comparison reads the
motor data and controller settings: p0300, p0301, p0304, p0305, p0307, p0310, p0311,
p0312, p0314, p0316, p0318, p0322, p0323, p0341, p0342, p0611, p1460, p1462, p1715 and
p1717. `comparison.drives` has one row per other observed drive object: `status`
(`matches`, `differs`, or `matchesObservedRows` when either side is paged),
`differences` with both value objects, `missing` (names the reference has and this drive
lacks; a drive with `r0305` where the reference has `p0305[0]` is never matched by
number), `onlyOnThisDrive`, `notComparable` (BICO or unavailable values) and
`copyCandidates`, the differing names `drive_parameter_copy` can write. Values compare by
exact name, CLR type and invariant text. The reference is resolved like a change payload's handle and
read in full on its own, outside the page and `maxItems`, so it compares on every `driveOffset` page and with a
`hardwarePath` filter; a wrong handle refuses (`DriveObjectNotFound`, `DriveObjectHandleMismatch`).
With an exact `hardwarePath`, every drive object of that item's container is reported, also those another item lists first.

Motor and encoder configuration entries (`HardwareProjection.GetCurrentMotorConfiguration`
/ `GetCurrentEncoderConfiguration`) are read only for the dataset and encoder
numbers you list, because Siemens does not document their index ranges. A number Startdrive refuses reports
`status: readError` with the exception type in `error` and Startdrive's text in `message`.

To compare two states, put one snapshot in `before` and another in `after` of a
`drive-profile-review-request.v2` with the same `hardwarePath`, upload it and call
`drive_profile_review`.

### Non-public advanced parameters (unsupported, experimental)

Siemens' own drive tools reach the expert parameter list of a drive object through a
composition named `AdvancedParameters`, requested with the public method
`GetComposition(string)`. That name is not in the V21 Openness SDK metadata
([gap G-018](../reference/openness-gaps.md#g-018-document-the-advancedparameters-composition-of-a-drive-object-or-the-route-siemens-tools-use)).
This route is **not supported**. It may change or disappear with any TIA Portal or
Startdrive update, and no default workflow uses it.

It is off unless the Host is started with `--enable-non-public-composition` (V21 only;
the launcher scripts do not pass it). The V21 worker refuses it as well without that option.
Without the option the Host refuses every request for it with `NonPublicCompositionDisabled`
before the worker is called, and `drive_advanced_parameters_probe` is not registered.
An ordinary `drive_observe` is unchanged either way.

- **Read:** `drive_observe` with `advancedParameters` (1..64 exact names, for example
  `p307[0]` and `p972`), `allowNonPublicComposition: true` and one `hardwarePath`.
  Each drive object then gets `advancedParameters`: `probe`, `reason`, `parameters`, `missing`
  (names `Find` did not find) and `errors`. Every row carries `provenance: nonPublicComposition`
  and `source: AdvancedParameters`. These rows stay out of the snapshot and `parameterSources`,
  and `offlineWriteCandidate` is always false.
- **Probe:** `drive_advanced_parameters_probe` reports per drive object whether the
  composition is `available`, `absent` (`GetComposition` returned null) or an `error`, with
  the exact reason and its `Count`. With `parameterNames` it also reports which names `Find`
  finds. It reads no value. `tia_capabilities` lists the row
  `nonPublicComposition.advancedParameters` as `disabled`, `notProbed` or the last probe's result.
- **Limits:** the worker calls `GetComposition("AdvancedParameters")` at most once per drive
  object in a request. It never tries another name. When no drive object of the path has the composition, `drive_observe` fails
  with `UnsupportedCapability`, giving each object's probe result. Nothing is written and the
  composition is never listed in full. Safety Integrated numbers (p9300..p10999) are refused
  with `SafetyBoundary`. Protected numbers such as `p972` can be read and are marked
  `protectedNumber: true`. Writes stay with the features that own them.

**Native result (9 December 2026):** on V21, the name is refused on an **offline** `DriveObject`
(tested on three drive families). Online drive objects are untested, because no physical drive
was attached. On the offline drive objects of a G120C PN, an S120 CU320-2 PN and an S210,
`GetComposition("AdvancedParameters")` threw `EngineeringNotSupportedException`
("'AdvancedParameters' is not supported by type 'Siemens.Engineering.MC.Drives.DriveObject'").
The probe reports `error` with that text, `drive_observe` refuses with `UnsupportedCapability`,
and no value has ever been read through the fallback. The fallback covers offline drive objects
only. `drive_online_read` does not use it, although `OnlineDriveObject` documents the same
`GetComposition`; probing it on a bench drive is open in [TODO](../TODO.md). The public compositions already give the
two example names: `ReadParameters` lists `p972` on all three drives and `p307[0]` on the G120C,
and the S210 lists `r307[0]` in `Parameters`. Try `drive_observe` with `parameterNumbers` first
([native record](../verification/drive-advanced-parameters-20261209.md)).

## Drive inventory: `drive_inventory`

`drive_inventory` joins what several reads report into one view of the open project, and changes nothing:

- every drive object from `drive_observe`, with each telegram's number and input/output byte ranges
- the PLC tags whose addresses overlap each range (`software_inspect` of every PLC); Startdrive does not say which PLC owns a telegram, so a match in several PLCs is ambiguous
- the technology objects whose resolved hardware references reach the drive (`technology_read`)

Names are never used to join. `coverage` reports each source separately. `noDrivesConfirmed` is true only when Startdrive read the whole project and found no drive. An unavailable, truncated or partial read is never reported as "no drives". `reconciliation` lists telegram ranges without tags, drives without a technology object, technology objects without a discovered drive and duplicate display names. `blockers` lists every gap or ambiguity that a dependent write (safety tags, servo calls) must not proceed through; `writeReady` is false while any exists. A drive whose drive object numbers Startdrive cannot read uses index handles (`DO@<index>`) and still counts as complete. Natively checked with two G120C PN drives on a CPU's IO system (`local.drives.inventory.20261107`).

## Survey drives across many projects: `project_estate_inventory`

`project_estate_inventory` answers "which drives, with which firmware and which address, are in all these project
files?" without opening each project by hand. It runs in a worker-owned TIA with no project open (`tia_start`) and
takes absolute project paths, a folder, or both. A folder is filtered by an explicit extension allowlist (default
`.ap21`, not recursive unless `recursive: true`), so a survey never picks up files nobody asked for.

- **Read-only.** By default each project is opened as a secondary, read-only project, read and closed without
  saving; V21 reads devices, drives and network identity there in full and leaves the saved files byte-identical.
  `openMode: "workingCopy"` reads an owned copy of the project folder instead, and an archive is always retrieved into
  an owned folder that is deleted afterwards. Nothing is saved, compiled or upgraded; older projects fail with
  `UpgradeRequired` instead of being upgraded. The saved files of every project
  are observed before and after (`sourceState`, `readOnly.sourcesChanged`).
- **Credentials.** A UMAC login is never answered and no credential is prompted or logged: a protected project is a
  failure row with `UmacCredentialRequired`.
- **Rows.** Per project: devices (head module, order number, type, firmware), drives (head module, typed identity from
  the nearest native attribute, drive object numbers) and network interfaces (IP and PROFINET device name per node).
  A G220 or S210 keeps its drive objects at a drive control item that exposes no order number or firmware, so its
  identity comes from the device's head module (`identityFrom: headModule`, with the source path); its motor item,
  whose objects are listed at the drive control item, is a `componentItems` entry, not a second drive.
  Firmware is native or, where no native attribute exists, `firmwareInferred` from the catalog type identifier with
  `firmwareProvenance: inferredFromTypeIdentifier`; the two are never mixed. A drive's commissioning interface
  (an Ethernet interface with no PROFINET IO role on a drive device, such as X127) is classified from its operating
  mode and IO connections, not its name, and listed under `excludedInterfaces` instead of the drive's network identity.
- **Bounds and failures.** `maxProjects` (default 50, at most 500), `maxItemsPerProject`, `projectTimeoutSeconds` and
  `maxSeconds` bound the run. A project that cannot be opened is a failure row with TIA's message and the run goes on
  (`continueOnError: false` stops it); a lost Portal or worker or a project timeout stops it, and the rest are `notRun`.
  A truncated or stopped run is never reported complete.
- **Retention.** The full report is kept under `artifacts/estate-inventories/<reportId>/` as `report.json` (and
  `report.csv` with `format: "csv"`, one row per device, drive, interface or failure) with its sha256 and size. Page the
  rows with the same tool and `reportId`, `section` and `projectIndex`; paging never reopens a project.

Natively qualified on owned scratch projects with a G120C PN, a G220 and an S210: rows equal `device_inventory`
and `drive_observe` on the same projects opened directly, and the sources stay byte-identical
([record](../verification/project-estate-inventory-20261208.md)).

## Plan servo calls: `servo_call_plan`

`servo_call_plan` plans, never applies, one caller FB that calls an existing servo wrapper FB once per reviewed drive: one multi-instance and one fault Bool output per drive, wired to that drive's status and control tags from `drive_inventory`. Name the wrapper's own parameters in `parameters` (`status`, `control`, `reset`, `ss1`, `fault`); each is checked against the wrapper's native interface section and type, and nothing is guessed from names. `resetExpression` and `ss1Expression` are applied exactly as given, as confirmed design. The plan is blocked by any `drive_inventory` blocker, a missing or mistyped parameter, not exactly one status and one control tag per drive, a drive or name listed twice, and any other block that already writes a selected drive's control tag. Remove or replace that write explicitly first. When `writeReady`, `change` holds the `source_upsert` payload for `change_prepare`; apply it with `compile: true`. Natively checked with two G120C PN drives and a synthetic wrapper (`local.drives.servo-calls.20261107`). A clean compile is engineering evidence, not machine safety acceptance.

## Write parameters: `drive_parameter_set`

A prepared change (`change_prepare` → `change_apply` → `change_status` /
`change_restore`) that writes scalar parameters on one drive object of the
offline project, or on several in one change ([below](#several-drive-objects-in-one-change)):

```json
{ "hardwarePath": "/projects/P/devices/Drive/items/CU",
  "driveObjectNumber": 2,
  "parameters": [
    { "name": "p1082[0]", "expected": { "kind": "scalar", "type": "System.Single", "text": "1500" }, "value": 1800 } ] }
```

- Name the drive object by exactly one handle, the one `drive_observe` reports:
  `driveObjectNumber`, or `driveObjectIndex` on a drive addressed by index. The
  other handle refuses with `DriveObjectHandleMismatch`. Prepare and apply resolve
  the object again; its identity (hardware path, drive object count, order number,
  firmware, parameter count) is part of the change fingerprint, so apply refuses
  with `StaleRevision` when it changed. `drive_telegram_set` takes the same handle.
- `expected` is the value object exactly as `drive_observe` reported it. Prepare
  and apply refuse any difference before the first write.
- `value` is a JSON scalar converted to the parameter's current CLR type; enums by name.
- Refused: BICO interconnections (write them with
  [`drive_parameter_connect`](#connect-bico-interconnections-drive_parameter_connect)), unavailable values, Safety Integrated
  parameters (p9300..p10999) and commissioning, reset, save and motor
  identification parameters (p0009, p0010, p0970..p0972, p0976, p0977, p1900,
  p1910, p1960, p3900), and drive object activation (p0105), which goes through
  [`drive_activation_set`](#activate-drive-objects-and-functions-commissioning).
- Apply writes every value, then reads each back; a difference fails with
  `MutationVerificationFailed`. A read-only parameter fails at the native setter.
  Both leave the change in recovery with the usual checkpoint archive.
- Startdrive may recalculate dependent parameters. Only the listed parameters are
  read back; observe before and after and compare with `drive_profile_review`.
- `compile=true` compiles all project devices. Nothing is written online,
  downloaded or copied RAM-to-ROM.

### Several drive objects in one change

`items` holds 1..100 payloads of the form above, one drive object each (different
`hardwarePath` or drive object handle), and nothing beside it:

```json
{ "items": [
    { "hardwarePath": "/projects/P/devices/S210_1/items/Drive", "driveObjectNumber": 2,
      "parameters": [ { "name": "p1520[0]", "expected": { "kind": "scalar", "type": "System.Single", "text": "10" }, "value": 20 },
                      { "name": "p1521[0]", "expected": { "kind": "scalar", "type": "System.Single", "text": "-10" }, "value": -20 } ] },
    { "hardwarePath": "/projects/P/devices/S210_2/items/Drive", "driveObjectNumber": 2,
      "parameters": [ { "name": "p1520[0]", "expected": { "kind": "scalar", "type": "System.Single", "text": "10" }, "value": 20 } ] } ] }
```

- The whole batch is one change: one fingerprint check, one checkpoint archive, one
  compile before and after the writes, one save. Before batching, five S210 drives took
  five changes of about 7 minutes each; most of that time was the per-change checkpoint,
  fingerprints, compile of all devices and save.
- Every item keeps all the checks of a single payload: exact names, `expected`,
  scalar values only, conversion, declared limits, and the `SafetyBoundary` refusal of
  p9300..p10999 and the other protected numbers. Prepare checks every item; one refused
  item refuses the whole change, naming `items[n]`. Two items that name or resolve to
  one drive object refuse too: put all of that object's rows into one item.
- Apply checks every item again before the first write (a changed value is
  `PreviewStale`, naming the item). Then it writes the rows of all items in order. If a
  native setter refuses, the earlier writes of the batch are restored as far as possible
  and the change stays `recovery_required`. Then it reads every row back. Any failure
  after the first write leaves the whole change `recovery_required`; `change_restore`
  returns the project to the checkpoint.
- Every written drive object is read whole before the first write of the batch and
  after the last one. The readback role `drive-parameter-side-effects` lists, per item,
  every other parameter whose value changed, including changes that another item's
  write caused. `preview.items` and the `drive-parameter-readback` readback hold one
  entry per item, with its `index`, handle and `driveId`.
- The batch path is checked by offline tests only; it has not been run on a drive yet
  ([TODO](../TODO.md)).

## Copy motor data between axes: `drive_parameter_copy`

A prepared change that copies selected p-parameters from one reference drive object to
1..32 target drive objects, under one checkpoint, fingerprint, compile and save. It is
the write half of the `drive_observe` comparison: take the reference's names from
`comparison.drives[].copyCandidates`.

```json
{ "source": { "hardwarePath": "/projects/P/devices/Station/items/Rack_0/items/Axis_1", "driveObjectNumber": 2 },
  "parameters": ["p0305[0]", "p0318[0]", "p0323[0]", "p0611[0]"],
  "targets": [
    { "hardwarePath": "/projects/P/devices/Station/items/Rack_0/items/Axis_3", "driveObjectNumber": 2 },
    { "hardwarePath": "/projects/P/devices/Station/items/Rack_0/items/Axis_4", "driveObjectIndex": 0 } ] }
```

- Names are exact `DriveObject.Parameters` names with their index; r-parameters refuse
  with `ReadOnlyParameter`, a name a drive lacks with `ParameterNotFound`.
- Every row of every target is checked before the first write: scalar values on both
  sides, one native type, the protected numbers of `drive_parameter_set` (including p0340,
  the automatic calculation) and the target's declared limits. A row whose target already
  has the reference value is shown as `unchanged` and not written; a change that would
  write nothing refuses.
- The preview (`preview.parameterCopy`) lists per target every row with `before`, `after`
  and `status`. The identities and listed values of the source and of every target are
  part of the change fingerprint, so apply refuses with `StaleRevision` after any change.
- Apply writes the rows, restores the earlier writes when a native setter fails (the change
  then needs recovery), reads every written row back (role `drive-parameter-copy-readback`)
  and records per target every other parameter whose value changed (role
  `drive-parameter-copy-side-effects`).
- It does not run the motor identification or Startdrive's "calculate controller data"; the
  public V21 API has no member for that ([G-014](../reference/openness-gaps.md#g-014-calculate-motor-and-controller-data-of-a-drive-offline)).
  For a catalogued Siemens motor, `Commissioning.SetMotorCode(motorCode, motorDataSet)` may
  set the motor data itself; it is not offered yet and is listed in [TODO](../TODO.md).

Not natively qualified; offline tests only.

## Importing parameter exports: `drive_parameter_import_preview`

`drive_parameter_import_preview` turns a parameter export that Siemens tooling already writes into reviewable
`drive_parameter_set` rows. It is read-only: it parses an uploaded file, never writes, and only
`change_prepare` / `change_apply` of `drive_parameter_set` change the project. **Parsing is not validation**:
without a target nothing is claimed about the values.

Upload the file with `artifact_upload_begin` / `artifact_upload_chunk` / `artifact_upload_commit` and pass the
`artifactRef` as `uploadRef`. The upload store keeps the original with its SHA-256; the preview reports it under
`source` and a `digest` over the parsed rows and skips.

| `format` | Where the file comes from | Accepted shape |
| --- | --- | --- |
| `userDefinedListCsv` | TIA Portal V21: parameter view of a drive, user-defined parameter list, saved "with values" (V21 offers only CSV) | A UTF-8 BOM, `///*****CheckSum (Not to be modified)*****` and a checksum line (not verified), a General Information block between `///*****General Information starts*****` and `///*****General Information ends*****` with localized keys (Author/Autor, Device name/Gerätename, Device type/Gerätetyp, Order number/Artikelnummer, Firmware version/Firmware-Version) and the lines of p100, p505 and p595, then the table `Number,Label,Value,Unit,`. One value column, named after the device. |
| `parameterViewCsv` | TIA Portal V21: parameter view of a drive, saved as CSV, alone or compared with the factory setting | An optional device preamble (`Project,Device,Type,Order number,Firmware version,` or `Projekt,Gerät,Typ,Artikelnummer,Firmware-Version,`, the drive unit and power module lines), a blank line and the table `Number,Label,Value,Unit,` or, compared, `Number,Label,Value,ValueCompare,DefaultValue,DefaultValueUnit,`. Only `Value` is imported, never `DefaultValue`; `ValueCompare` (equal/unequal, gleich/ungleich) is not used, because the target pre-check reports unchanged rows itself. |
| `compareDrivesCsv` | A drive comparison saved as CSV with one column per drive (layout as documented; no genuine file seen yet) | Header with `Number` and `Parameter text` (English column names); one `Value (<drive>)` or `Reference value (<drive>)` column per compared drive, with `Unit (<drive>)` / `Reference unit (<drive>)` (or one `Unit` column). A numeric `Number` is a p parameter (`1120[0]` → `p1120[0]`). |
| `userDefinedListJson` | A user-defined list as JSON, or the ZIP holding it (layout as documented; TIA Portal V21 saves the list as CSV instead, so this variant is unverified on V21) | `{ DeviceType, FirmwareVersion, DOClass, UserDefinedLists: [ { Body: [ { DoNumber, DoClass, DoName, ParameterNumber, ParameterIndex, ParameterBit, RootRow, UserDefinedValue } ] } ] }`; the name is rebuilt as `p<Number>[<Index>].<Bit>` (index and bit omitted when empty). A ZIP must hold exactly one entry, `UserDefinedList.json`; any other shape refuses with `DriveImportZipShape`. Each `DoName` is one value column. |
| `starterCsv` | SIMOTION SCOUT / SINAMICS STARTER parameter export | Optional first line `CF_EXP_DRVGRID_SYMBOL`; header with `Parameter` and `Parametertext` (or `Parameter text`), one `Offlinewert <drive>` or `Offline value <drive>` column per drive object and `Einheit` / `Unit` columns. Values with a trailing `H` are hex and become decimal. STARTER/SCOUT XML is not accepted. |
| `auto` (default) | | A ZIP or a JSON object is a user-defined list; a leading `///*****CheckSum` or General Information line is a V21 user-defined list CSV; the marker or the STARTER header is STARTER; the `Number` / `Parameter text` header is Compare Drives; a `Number,Label,Value` header is a V21 parameter view. Otherwise `DriveImportFormatUnknown`. |

Genuine V21 files (English and German UI) showed how the editor writes them. The table header is the same English
`Number,Label,Value,...` in both languages, but the UI language fixes the decimal separator: German writes `123,500`,
English `123.500`. The preview reports it as `metadata.locale` (`en`, `de`, or `null` when the file does not show it) and
skips a number with the other language's separator as `ambiguousNumber` rather than guess between a decimal and a
thousands separator; without a locale only integers import. Every data field is quoted, but quotes inside a field are not
doubled (`"[12] Operation - RFG frozen, set "RFG start" = "1""`), so these two formats read one record per line: a
quoted field ends at a quote followed by the separator and then a quote, the line end or an unquoted field. Enum
values (`[7] Fieldbus with data set changeover`) import their number (`normalization: enumText`), hex words (`202H`)
their decimal value; the bit rows the view lists under a word (`p612[0].1`, ` 1=Yes`) skip as `bitOfImportedWord` when
the word itself imports, and otherwise import `0` or `1` (`bitText`). Rows labelled as BICO inputs (`BI:`, `CI:`) and
signal-source values (`r52.3 CO/BO: ...`) skip as `bicoReference`. The order number in the file (`metadata.orderNumber`)
is what the target pre-check compares, and the unit-system lines of a user-defined list (p100, p505, p595) are reported
as `metadata.contextParameters`: the values are in that unit system, so check the target's before applying them.
A whole parameter view also lists rows the drive object does not offer for writing: on a G120C PN, p10 was
`notWritable` (a protected number) and p15, p505, p922 and 31 other rows `notFound` (drive_observe lists no parameter
of that exact name on the drive object); neither status is handed off.

A multi-drive Compare Drives CSV (`Value (<drive>)` columns) could not be produced offline in TIA Portal V21: the
parameter view compares only with the factory setting, and the project compare editor (Tools > Compare >
Offline/offline) does not accept drives on its Software or Hardware tab. That layout may come from an online
comparison or another tool; `compareDrivesCsv` keeps the documented layout and is checked with synthetic files only.

Text rules: UTF-8 with or without BOM and UTF-16 with BOM; a file that is not valid UTF-8 is read as code page 1252.
The separator is `;`, `,` or tab, whichever makes the header match; quoted fields may hold separators, doubled quotes
and line breaks; CRLF, LF and CR end a line. A decimal comma becomes a point (`12,5` → `12.5`); grouping separators
are not interpreted. Files above 8 MiB (also a ZIP entry that expands beyond it) refuse with `DriveImportTooLarge`;
after 100,000 data rows parsing stops and the preview reports `truncated` and the first unread line.

A file with several value columns (two compared drives, a reference column, several STARTER or user-defined list drive
objects) needs a selection, as the Siemens tool asks for one: `sourceDriveName` selects a value column, and
`referenceDriveName` a Compare Drives `Reference value` column. Without one the call refuses with
`DriveImportAxisAmbiguous` and lists the columns; an unknown name refuses with `DriveImportAxisNotFound`.

Every row that is not imported is listed under `skipped` with its line and category, never dropped silently:

| Category | Row |
| --- | --- |
| `readOnlyParameter` | an r parameter |
| `emptyValue` | no value in any column |
| `outsideSelectedAxis` | a value only in another column (or another drive object of a user-defined list) |
| `headerRow` | a repeated header, or a heading or group row without a parameter |
| `unrecognizedName` | the name is not p/r, number, optional `[index]` and `.bit` |
| `bicoReference` | BICO text such as `r722.0` or `drive: r2090.0`, a V21 signal source (`r52.3 CO/BO: ...`) or a row labelled `BI:` / `CI:`; `drive_parameter_set` writes scalar values only |
| `duplicate` | the same name again with the same value; the first row is kept |
| `duplicateConflict` | the same name with different values; neither value is imported |
| `malformedRow` | content beyond the header's columns, or (V21 CSV) a quoted field that never ends |
| `ambiguousNumber` | (V21 CSV) a number with the separator of the other UI language, or with a separator when the file shows no language |
| `bitOfImportedWord` | (V21 parameter view) a bit row of a word that is imported whole from its own row |
| `rootRow` | a user-defined list root row whose indexed rows carry the values |

Rows and skips page together with `offset` and `maxItems` (up to 500). File metadata (`DeviceType`,
`FirmwareVersion`, a V21 file's order number, locale and unit-system lines) is supplied text, never drive identity.

**Target pre-check.** With `hardwarePath` and the drive object handle `drive_observe` reports (`driveObjectNumber` or
`driveObjectIndex`), the preview reads the page's parameter numbers through `drive_observe` (read-only) and reports
per row `exists`, `writable` (drive_observe's offline write candidate), `type`, `current`, the value converted to that
type and a `status`: `ready`, `unchanged`, `notFound`, `notWritable` (r, BICO, protected numbers), `typeMismatch` or
`outsideLimits`. A file firmware or device type (a V21 file's order number) that differs from the target is a warning, not a
compatibility proof.
Startdrive lists no separate bit parameters, so a `p1234.5` row is `notFound` with the hint to set `p1234` instead.

**Hand-off.** `handoff: true` (with `maxItems` up to 200, `drive_parameter_set`'s limit) adds `handoff.changePrepare`,
the `change_prepare` arguments `{ "kind": "drive_parameter_set", "payload": ... }`. With a target only `ready` rows enter
it, each with the observed value as `expected`; every other row is under `excluded`. Without a target it is a skeleton
(`complete: false`, no hardware path, handle or expected values, values typed by their text). Review it, then call
`change_prepare` with it: the existing guard (expected values, protected numbers, BICO, type conversion, declared limits)
applies unchanged, and nothing was written before.

**Several drive objects.** `targets` (1..32 entries of `sourceDriveName` or `referenceDriveName`, `hardwarePath`,
`driveObjectNumber` or `driveObjectIndex`, optional `projectName`) previews one value column per drive object, for
example each drive column of a Compare Drives export, or one column for several drives. It replaces the single-target
arguments and does not page: a target takes at most 500 imported rows, each target lists all its rows and up to 500
skipped rows (`nextSkippedOffset` says when more exist; page those with the single-column preview), and every target
is pre-checked through `drive_observe` as above. With `handoff: true` the hand-off is one `drive_parameter_set` batch,
`{ "items": [...] }` with one item per drive object that has ready rows ([several drive objects in one
change](#several-drive-objects-in-one-change)): one fingerprint check, checkpoint, compile and save, and one refused
item refuses the whole change. `itemTargets` names the target of each item, `excluded` rows name their target, and
targets without a ready row are listed under `targetsWithoutRows`. The same drive object twice is refused
(`InvalidRequest`), a multi-column file without a column for a target refuses with `DriveImportAxisAmbiguous` naming
`targets[n]`, and an item with more than 200 ready rows refuses the hand-off (preview without `handoff`, then hand
that column off page by page).

Natively checked on one G120C PN with synthetic exports written for this repository
([record](../verification/drive-parameter-import-20261208.md), `local.drives.import.20261208`): the preview's hand-off
was prepared and applied unchanged and `drive_observe` read every value back. On 9 December the same on two G120C PN
([record](../verification/drive-parameter-import-20261209.md), `local.drives.import.20261209`): a two-drive Compare
Drives CSV as one `targets` batch, a user-defined list ZIP and a code page 1252 STARTER CSV, all synthetic. With
genuine V21 exports ([record](../verification/drive-parameter-import-v21-20261209.md),
`local.drives.import.v21.20261209`): a user-defined list CSV and a parameter view CSV compared with the factory setting,
both saved in the English UI from an owned fixture, were applied to two drives of a fresh scratch project (p1001[0],
p1002[0], p1120[0], p1121[0], p1003[0]) and read back, and the German UI files and the uncompared view then reported
the same rows unchanged. Genuine STARTER/SCOUT, Compare Drives and user-defined list JSON files are not qualified. The
files can only be saved in the editor: the public Startdrive API offers no access to the list or the view
([G-019](../reference/openness-gaps.md#g-019-export-a-drives-user-defined-parameter-list-or-parameter-view-as-a-file)).
`scripts/qualify_drive_parameter_import.py --export-instructions <file>` keeps its saved scratch project as a fixture and
writes which files to save from it; `--genuine-exports <folder>` then parses and applies them on a fresh scratch.

## Copy the axis technology object: `to_copy`

The PLC side of an axis copy is the change kind `to_copy`: 1..32 copies of one technology
object (a speed or positioning axis with its output cams and measuring inputs), each with
its name and the DB number the preview lists. The copies come without the source's drive
connection; connect each one to its own drive with `to_connect`
([copy a technology object](engineering-workflows.md#copy-a-technology-object-to_copy)).
One `to_connect` with `connections` connects up to 16 slots (actors, encoders with
`sensorActivation`/`sensorChannel`) of several axes in one checkpoint, and
`technology_connection_catalog` maps each drive telegram to the TO slots on its exact
address ([technology connections](engineering-workflows.md#technology-connections)).
To copy a drive and its axes in one change, rebinding each copy to its own drive, use
[`drive_copy_with_technology_objects`](#copy-a-drive-with-its-technology-objects-drive_copy_with_technology_objects).
## Activate drive objects and functions (commissioning)

Two prepared changes switch what Startdrive treats as present and in use on the offline
project, without the Startdrive UI. Both are commissioning effects: they do not verify
machine safety and produce no motion. Each payload must carry
`acknowledgeCommissioningEffect: true`; without it the change refuses with `InvalidRequest`.

| Kind | Payload | Effect |
| --- | --- | --- |
| `drive_activation_set` | `hardwarePath` plus `driveObjectNumber` or `driveObjectIndex`, `state` (`active`, `inactive`, `deactivatedAndNotPresent`), optional `expectedState`, `acknowledgeCommissioningEffect`; or `items` (1..32 such rows) beside `acknowledgeCommissioningEffect` | Requires Startdrive. Changes each drive object's activation state through `DriveObjectActivation.ChangeActivationState`. Every row is resolved and checked before the first write; a stale `expectedState` refuses, rows already in the requested state are not written. Apply reads every state back and reports the other drive objects of the touched containers whose state changed (cascade) and each target's telegrams before and after. Drive objects with a PROFIsafe telegram refuse with `SafetyBoundary`. See [activation](drives.md#activate-drive-objects-and-functions-commissioning). |
| `drive_function_in_use_set` | `hardwarePath` plus `driveObjectNumber` or `driveObjectIndex`, `function` (`BasicPositioner`, `TechnologyController`), `state` (`active`, `inactive`), optional `expectedState`, `acknowledgeCommissioningEffect`; or `items` (1..32 such rows) beside `acknowledgeCommissioningEffect` | Requires Startdrive. Calls `FunctionInUse.Activate` or `Deactivate` with the V21 `FunctionKeys` member on third-generation drives. Safety Integrated names refuse with `SafetyBoundary`, other names with `UnsupportedCapability`. Every row is preflighted; apply reads each function's state back and records every parameter the switch changed, and fails when a Safety Integrated parameter changed. See [activation](drives.md#activate-drive-objects-and-functions-commissioning). |

The public V21 members, pinned from the installed `Siemens.Engineering.Startdrive.xml` and assembly
metadata (see the [verification record](../verification/drive-activation-20261208.md#pinned-api)):

- `DriveFunctionInterface.DriveObjectFunctions.DriveObjectActivation`: `ActivationState`
  (`DriveObjectActivationState`, read only), `IsActive` (read only) and
  `bool ChangeActivationState(DriveObjectActivationState)`; `DriveObjectActivationState` has
  `Deactivate` (0), `Activate` (1) and `DeactivateAndNotPresent` (2).
- `DriveFunctionInterface.FunctionInUse` ("for 3rd Gen Drives"): `bool Activate(FunctionKeys)`,
  `bool Deactivate(FunctionKeys)` and `SetSIAxisType(RotaryLinearFlag)`; `FunctionKeys` has
  `BasicPositioner` (0, EPOS) and `TechnologyController` (1, PID). `FunctionInUse` has no state
  member, and `SetSIAxisType` (a Safety Integrated setting) is never called.

How the changes behave:

- **Preflight.** Every row (the single form is one row) names its drive object by the handle
  `drive_observe` reports. All rows are resolved and checked before anything is written: the
  state must be readable, `expectedState` must match, a drive object or function may appear
  once, and a change in which every row already has its state refuses as `InvalidRequest`.
  One bad row refuses the whole batch. Apply repeats the preflight (`PreviewStale` for a stale
  `expectedState`) and the change fingerprint covers every target's identity and the
  activation state of every drive object of every touched container (function rows: the
  function states), so a change made in between refuses with `StaleRevision`.
- **Preview.** `preview.activationChange` lists each row with `before`, `after` and
  `status` (`write` or `unchanged`) and `affectedDriveObjects`, every drive object of each
  touched container with its state. `preview.functionChange` lists each row with its
  `indicator`, the parameter Startdrive switches with the function.
- **Apply.** Writes the rows in order. When Startdrive refuses a write (an exception, or
  `false`), the earlier writes are restored and the change needs checkpoint recovery. Apply
  then reads every state back; a difference fails with `MutationVerificationFailed`
  (recovery required). Activation readbacks (role `drive-activation-readback`) list the
  cascade and each target's telegrams before and after. Function readbacks (role
  `drive-function-readback`) and side effects (role `drive-function-side-effects`) list every
  other parameter whose value changed; a changed Safety Integrated parameter (p9300..p10999)
  fails the change.
- **Compile.** `compile=true` compiles every project device. A deactivated drive object can
  drop out of the device compile and its telegrams out of the PLC's I/O view; the drive itself
  is listed under `notCompiled`, as for every Startdrive drive.
- **Boundaries.** Offline project only; online activation, download and RAM-to-ROM are the
  `drive_online_*` tools ([real drives](../reference/physical-drive-online.md)). Safety
  functions and settings go through the safety workflows. Activating a function never moves
  an axis; a routine that does needs its own motion and bench admission.

What Startdrive V21 offers differs per family (probe and qualification of 8 December 2026,
`local.drives.activation.20261208`, [record](../verification/drive-activation-20261208.md)):

| Family | Activation | Functions in use |
| --- | --- | --- |
| G120C PN | no `DriveObjectActivation` (`UnsupportedCapability`) | no `FunctionInUse` |
| G220 | readable; deactivating its only drive object returns false | `BasicPositioner`, `TechnologyController` |
| S200 | readable; deactivating its only drive object returns false | `BasicPositioner` |
| S210 | no `DriveObjectActivation` | `BasicPositioner` |
| S220 control unit | `active` and `inactive` apply and read back | none (Startdrive refuses both) |
| S120 Integrated (SIMATIC Drive Controller) | `active` and `inactive` apply and read back; `deactivatedAndNotPresent` returns false | no `FunctionInUse` |

Natively checked: a batch deactivation of an S220 control unit and an S120 Integrated with
device compile, readback and checkpoint restore; a stale preview refused with `StaleRevision`;
the G220's basic positioner switched on and off with readback; two batches whose second row
Startdrive refuses were left `recovery_required` and restored from their checkpoints. A
container with several drive objects (and so a real cascade) was not available: V21 cannot
create drive objects (G-005).

## Recalculate Safety Integrated checksums: `drive_safety_checksum_recalculate`

This prepared change asks Startdrive to recalculate the offline Safety Integrated checksums
of drive objects whose safety parameters are already configured, as the Startdrive UI does
when you click the checksum recalculation. It is a **recalculation only**: it does not
configure, commission, accept or validate any safety function, writes no parameter, compiles
no PLC or safety program and downloads nothing. A recalculated checksum is not a validated
safety function; the safety acceptance test of the machine stays with the person responsible
for it. The Host admits the kind only when it is started with `--enable-safety-changes`;
otherwise `change_prepare` refuses with `SafetyChangesDisabled` before the worker is called.

| Kind | Payload | Effect |
| --- | --- | --- |
| `drive_safety_checksum_recalculate` | `hardwarePath` plus `driveObjectNumber` or `driveObjectIndex`, optional `emptyAcknowledged`; or `items` (1..32 such rows, no drive object twice) beside the optional `emptyAcknowledged` | Requires Startdrive and a Host started with `--enable-safety-changes`. Calls `DriveFunctionInterface.SafetyCommissioning.UpdateCheckSums()` once per eligible drive object after the checkpoint; the preview only probes the service. Success only for a native `true`; a `false`, a missing service or an exception fails the change (`SafetyChecksumNotRecalculated`, recovery with `change_restore`). Every parameter of the touched drives is compared before and after; a change outside the checksum state fails with `MutationVerificationFailed`. Apply takes `compile=false`. Recalculation only, never commissioning or acceptance. See [checksums](drives.md#recalculate-safety-integrated-checksums-drive_safety_checksum_recalculate). |

The public V21 members, from the installed `Siemens.Engineering.Startdrive.xml`:
`DriveFunctionInterface.SafetyCommissioning` ("Execute CRC Calculation for 3rd Gen Drives")
and `bool SafetyCommissioning.UpdateCheckSums()` ("Perform CRC Calculation for all 3rd Gen
Drives"). Nothing else of the class is used. The call takes no argument and Siemens' summary
says "all 3rd Gen Drives", so whether one call also recalculates other drives of the project is
not documented; the change compares only the drive objects of the touched containers, and the
qualification read the safety parameters of every drive in the scratch before and after each
call (no drive other than the target changed, see below).

How the change behaves:

- **Preview.** Every row is resolved by the handle `drive_observe` reports before anything
  else; an unknown handle refuses (`DriveObjectNotFound`, `HardwareNotFound`), a drive object
  named twice refuses with `InvalidRequest`. `preview.safetyChecksum.rows` lists each row with
  its identity, `typeIdentifier`, `thirdGeneration`, `serviceAvailable`, `eligible`, `reason`
  and `checksumState` (the listed reference and actual checksum parameters before the change,
  as evidence; not a gate). A drive object is eligible when its `DriveFunctionInterface`
  exposes `FunctionInUse` (the other member Startdrive documents for third-generation drives)
  and `SafetyCommissioning`; this is probed per drive object, never assumed per family.
  `SafetyCommissioning` is not even read on other drive objects: a G120C PN answers it with an
  object, and in two native runs the owned TIA process ended during or seconds after a preview
  that read it there (the cause is not established: other runs lost TIA without such a read, and other TIA
  instances on the machine ended in the same minutes).
  The preview never calls `UpdateCheckSums()`.
- **Empty selection.** When no row is eligible the change refuses with
  `UnsupportedCapability` and every row's reason, unless `emptyAcknowledged: true`: then the
  preview says so and apply creates the checkpoint and makes no native call. In a mixed batch
  the ineligible rows are listed with their reasons and skipped.
- **Fingerprint.** It covers each row's identity, the hardware item's type identifier, the
  service availability and a SHA-256 of all the drive object's parameter values, so a preview
  becomes stale (`StaleRevision`) after any parameter change of a target.
- **Apply.** The checkpoint archive is created first. Apply reads every parameter of every
  drive object of the touched containers, calls `UpdateCheckSums()` once per eligible row in
  order and stops at the first `false` or exception (the rows after it are `notAttempted`),
  then reads everything again. The readback (role `drive-safety-checksum-readback`) carries
  each row's `nativeResult` and `outcome` and, per drive object, the checksum parameters that
  changed and every other change. Only the checksum state may change: the reference and
  actual checksums and the change-control checksum and time stamp
  (`checksumParameterNumbers`). Anything else, or a parameter list that could not be read
  completely, fails with `MutationVerificationFailed`. Every failure leaves the change
  `recovery_required`; `change_restore` returns the project to the checkpoint.
- **Compile and save.** Apply requires `compile=false`: Startdrive drive devices have no
  compiler service, and a project compile would compile PLCs and their safety programs.
  `save=true` saves the project.

Natively on owned scratch projects (9 December 2026,
[record](../verification/drive-safety-checksum-20261208.md)):

| Family (catalog entry) | `FunctionInUse` / `SafetyCommissioning` | `UpdateCheckSums()` |
| --- | --- | --- |
| G220 (`6SL41xx-2xxxx-xxBx/V6.6/G220`) | yes / yes | `true`, no parameter changed |
| S210 (`6SL5310-1BE17-0xFx/V6.4/S210`) | yes / yes | `true`, no parameter changed |
| S200 (`6SL5510-1BE17-0AFx/V6.5/S200`) | yes / yes | `true`, no parameter changed |
| S220 control unit (`6SL5140-3MA00-0Axx/V6.6/S220`) | yes / yes | `true`, no parameter changed |
| S120 Integrated (`6ES7615-xDS1x-0xxx/V5.2.3/S120`) | no / not exposed | refused, `UnsupportedCapability` |
| G120C PN (`6SL3210-1KE32-4UF1/4.7.14`) | no / not read | refused, `UnsupportedCapability` |

The drives came from the catalog without configured safety functions: their actual checksums
(r9728, r9798, r9898, r10098) read 0 and stayed 0, so on such a drive the call is a no-op that
returns `true`. In a qualification-only build that wrote the safety enable p9604 = 1 on the
S210 (the public setter accepts it offline; the shipped kinds never write p9300..p10999), the
call returned `true` and changed exactly the reference checksums p9729, p9799, p9829 and p9899;
nothing else changed. A drive with configured safety functions is not yet qualified.

## Copy a drive device: `hardware_copy_device`

A prepared change that copies one whole device, such as a configured SINAMICS drive, into
1..256 copies in one checkpointed change. Each copy is named, gets its own head-module name
and IPv4 address, and joins an existing subnet and, optionally, an IO system on it. This is
object copy, not parameter copy (`drive_parameter_copy` writes values between existing drive
objects), and not the creation of a drive object inside a control unit, which the public
API does not offer ([G-005](../reference/openness-gaps.md#g-005-create-a-drive-object-in-a-drive-control-unit)).

```json
{ "sourceHardwarePath": "/projects/P/devices/Drive_1",
  "copies": [
    { "name": "Drive_2", "headModuleName": "Axis_2", "ipAddress": "192.168.0.32", "subnetName": "PN/IE_1", "ioSystemName": "PROFINET IO-System" },
    { "name": "Drive_3", "headModuleName": "Axis_3", "ipAddress": "192.168.0.33", "subnetName": "PN/IE_1", "ioSystemName": "PROFINET IO-System" } ] }
```

- The source is an exact device path (from `device_inventory` or `hardware_inspect`), never
  a display name or an item path. A device with PLC software, without exactly one head
  module, or without exactly one interface that can be an IO device (one node, at least one
  IO connector) refuses with `SoftwareBearingHardware` or `UnsupportedCapability`. The copy
  joins the IO system through the first IO connector, as `network_io_assign` with
  `connectorIndex` 0 does; a G120C PN has a second one for a shared device, and a source
  assigned through it refuses.
- Every copy is explicit; there is no name pattern and no address guessing. A missing or
  invalid address (not a dotted IPv4 quad, 0.x, 127.x, multicast and above, or the subnet's
  network or broadcast address under the source's mask) refuses with `InvalidIpAddress`; two
  copies with one address with `AddressConflict`; an address already used on the target
  subnet with `AddressInUse`; repeated names with `DuplicateCopyName`; an unknown subnet, IO
  system or group with `SubnetNotFound`, `IoSystemNotFound` or `GroupNotFound`; 0 or more
  than 256 copies with `DeviceCopyCountOutOfRange`. All checks run before the first write.
- The copies land next to the source (the same device container) or in an existing device
  user group (`targetGroupPath`, `/projects/<p>/groups/<g>`). No MCP route creates device
  groups yet.
- A copy whose name or head-module name equals an existing device's refuses with
  `ObjectExists`. With `replaceExisting: true` the preview lists every device it deletes
  under `preview.deviceCopy.deletions` (path, name, head module and which copy collides);
  the source, a device with PLC software or F-I/O and a device of another head-module type
  are never replaced.
- Apply deletes the listed devices, creates one master copy of the source in the project
  library, creates each copy with `Devices.CreateFrom`, renames the device and its head
  module, connects the subnet and IO system and writes the address, and deletes the master
  copy in every case. The readback (role `device-copy-readback`) lists per copy the names,
  head-module type, address, subnet and IO system (identity-checked against the requested
  ones) and the copy's `device_inventory` rows; the source and every other configured
  hardware row must be unchanged, otherwise the change fails into recovery.
- A failure after the first write stops the change with `DeviceCopyIncomplete`: its details
  name the created and deleted devices, the master-copy cleanup and the failed copy. Call
  `change_restore` with the change id before anything else.
- A copy reproduces the source's configuration: IO addresses and telegrams are not
  renumbered, so overlaps surface in the compile. A drive's safety settings are copied as
  configured, not accepted. Startdrive drives have no device compiler, so every compile lists
  them under `notCompiled`.

Natively qualified on 8 December 2026 in owned scratch projects
([record](../verification/drive-device-copy-20261208.md)): three copies of a SINAMICS G120C PN
(firmware 4.7.14) on one subnet and IO system, read back through the change, `device_inventory`,
`hardware_inspect` and `drive_observe`; every refusal above; a replacement and its restore; a
copy into a device user group and an injected failure with its restore (both only in a
qualification build of the worker). One G220 (V6.6) copy onto the subnet and IO system applied.
One S210 (V6.4) copy onto the IO system failed the compile and was restored: its drive control
runs in isochronous mode, which needs an isochronous cycle OB (such as MC-Servo) in the CPU, so
copy an S210 onto the subnet only, or provide that OB first. Other families are not exercised. To copy a drive together with its
technology objects and rebind them, use [`drive_copy_with_technology_objects`](#copy-a-drive-with-its-technology-objects-drive_copy_with_technology_objects).

## Copy a drive with its technology objects: `drive_copy_with_technology_objects`

One prepared change that copies a drive device N times together with the technology objects
connected to it, and binds each copy's objects to the copy's own drive: the drive copy of
[`hardware_copy_device`](#copy-a-drive-device-hardware_copy_device), the object copies of
[`to_copy`](engineering-workflows.md#copy-a-technology-object-to_copy) and the connection sets
of [`to_connect`](engineering-workflows.md#technology-connections), planned together, applied
under one checkpoint and read back as a whole.

```json
{ "sourceHardwarePath": "/projects/P/devices/Drive_1",
  "copies": [
    { "name": "Drive_2", "headModuleName": "Axis_2", "ipAddress": "192.168.0.32", "subnetName": "PN/IE_1", "ioSystemName": "PROFINET IO-System",
      "technologyConnections": [ { "technologyPath": "<plcPath>/technology/PositionAxis", "role": "sensor", "sensorIndex": 0,
        "hardwarePath": "<TM PosInput item>", "channelType": "Technology", "channelIoType": "Complex", "channelNumber": 1 } ] } ] }
```

- **Relation graph.** Prepare reads every technology object of the PLC the way
  `technology_connection_catalog` does: a top-level object belongs to the source drive when one
  of its slots (or a child's) is connected, by exact input and output address, to exactly one
  Startdrive telegram of the source device. Names are never compared. The preview
  (`preview.driveTechnologyCopy`) lists the graph with every slot's relation (`sourceDrive`,
  `otherDrive`, `nonDrive`, `unconnected`, `ambiguous`, `unreadable`, `unsupportedTelegram`,
  `notExposed`), the selected and the skipped objects with reasons, per copy the planned objects
  with names, DB numbers and expected slots and parameters, and the steps.
- **What is copied.** By default every associated object that can be copied; `technologyObjects`
  names exact paths instead, and a named object that would be skipped refuses with the skip's
  code; one not connected to the source drive refuses with `TechnologyObjectNotAssociated`. Skipped and reported: safety objects (`safety`), know-how protected objects, objects with
  an unresolved slot (`unresolvedConnection`), objects whose child is connected
  (`connectedChildObject`; copied children get names TIA chooses), objects also connected to
  another drive (`sharedWithOtherDrive`) and objects with a slot on a target that is not a drive
  telegram and no explicit target (`connectionTargetRequired`). Nothing connected to the drive
  refuses with `NoAssociatedTechnologyObjects`; use `hardware_copy_device` for a drive alone.
- **Shared objects.** An object connected to the source drive and another drive is copied only
  with `includeSharedTo: true` and an entry in `sharedToTargetCopy` naming the copies that get
  it; otherwise naming it refuses with `SharedTechnologyObjectNotMapped`. The copy keeps the
  source drive's slot (rebound to its own drive) and loses the other drive's connection (an
  encoder there is switched off); the source object and the other drive are never touched.
- **Connections.** A slot on the source drive is bound to the same drive object
  (`driveObjectNumber` or `driveObjectIndex`) and telegram type of the copy's drive, keeping
  `Sensor[n].Existent` and `Sensor[n].Interface.Number` (to_connect's `sensorActivation` and
  `sensorChannel`). A slot on a TM channel, module, tag, DB member or address needs one explicit
  `to_connect` row per copy in `copies[].technologyConnections`, naming the source
  `technologyPath`; an encoder row keeps the source's activation and channel unless it names its
  own. A target for some copies only refuses with `ConnectionTargetRequired`. Every other slot
  of a copy stays disconnected.
- **Names and numbers.** Each copy's object is `<source name>_<copy name>` unless
  `copies[].technologyNames` maps the source path to another name; names already used and two
  copies with one name refuse (`ObjectExists`, `DuplicateCopyName`). DB numbers (children
  included) are allocated across all steps and written into the reviewed step payloads.
- **Apply.** One checkpoint, then the steps through their own apply paths: `hardware_copy_device`
  (the copied telegrams must exist at the planned drive objects, alone at their addresses, before
  any connection), one `to_copy` per object (its plan must equal the reviewed one), and
  `to_connect` in steps of at most 16 rows. Progress per step and per copy is journalled
  (`drive-technology-copy-progress`); the readback `drive-technology-copy-readback` reads the
  whole graph again: each copy's slots matched to exactly its own drive's planned telegram,
  explicit rows connected, nothing else connected, encoder parameters as expected, every object
  that existed before and the source drive's telegrams unchanged. Requires `compile=true`.
- **Failure.** A failure after the first write stops with `DriveTechnologyCopyIncomplete` (or
  `MutationVerificationFailed` for a readback difference) whose message names each copy's
  progress; the `drive-technology-copy-progress` readback (in `change_status` and the error's
  `details.readbacks`) holds the per-copy progress, the failed step, its stage and cause. Call
  `change_restore` with the change id first.
- Existing objects are never deleted, renamed or disconnected (there is no `replaceExisting`);
  drive firmware, other drive parameters and PLC program blocks are not changed. A routine
  ([routine](routine.md)) can run this kind as one step.

Natively qualified on a CPU 1511T-1 PN with two G120C PN copies: the typed refusals, the copy with
exact-address readback and a clean compile, and an apply failure restored from its checkpoint
([record](../verification/drive-technology-copy-20261209.md)). Shared, safety, child-connected
and know-how protected objects are covered offline only: the G120C main telegram carries no
encoder, so no object could be connected to two drives.
copy an S210 onto the subnet only, or provide that OB first. Other families are not exercised.

## Change a drive's firmware or generation: `device_generation_change`

A prepared change that moves one Startdrive drive device to another installed catalog type
identifier of its head module: a firmware step of the same drive (G120C PN 4.7.10 to 4.7.14,
for example) or another generation (S120 to S220, S210 to the S210 with the new order
number). It is gated by a generation profile
([`contracts/device-generation-profiles.v1.json`](../../contracts/device-generation-profiles.v1.json)):
only source/target pairs whose route a native run on an owned scratch project captured are
admitted; every other pair refuses with `UnsupportedGeneration`, unless the payload sets
`unprofiledAcknowledged: true` together with an explicit `route`. `tia_capabilities` lists the
profiled cells under `metadata.deviceGenerationProfiles`.

| Kind | Payload | Effect |
| --- | --- | --- |
| `device_generation_change` | `hardwarePath` (exact device path), `targetTypeIdentifier` (exact installed `OrderNumber:<MLFB>/<firmware>[/<type>]`), optional `route` (`inPlace` or `recreate`), optional `profileId`, optional `unprofiledAcknowledged: true`, optional `acceptLoss` (loss classes `deviceItems`, `driveObjects`, `parameters`, `bico`, `telegrams`, `addresses`, `network`, `ports`, `safetyDestination`) | Requires Startdrive. Admits the pair through the generation profile, never lowers firmware (`FirmwareDowngrade`), refuses DCC charts (`DccOptionMissing`/`UnsupportedCapability`) and every predicted loss acceptLoss does not list (`LossNotAcknowledged`). `inPlace` calls `DeviceItem.ChangeType` on the head module; `recreate` creates the target device, transfers telegrams, p-parameters and BICO references through `DriveObject.Parameters`, deletes the source and restores names, network identity, port partners and I/O addresses. The configuration is captured before and read back after the write; a difference in a class acceptLoss does not list fails the change (`MutationVerificationFailed`, `change_restore`). See [generation change](drives.md#change-a-drives-firmware-or-generation-device_generation_change). |

- **Preview.** `preview.generationChange` names the source and target identifiers, the step
  (`sameFamily` or `crossGeneration`), the route and profile cell (with its evidence id and the
  differences its native run observed), the DCC probe, and the delta: what the route
  transfers, what it restores, the loss classes already known (`lost`) and the captured
  configuration (device items, network identity, port partners, PROFIsafe attributes,
  telegrams and a SHA-256 of every drive object's parameters, which is also part of the change
  fingerprint).
- **Losses.** `acceptLoss` is per class. Before the write it must list every class the profile
  cell recorded and `safetyDestination` when the device carries PROFIsafe data. After the write
  every difference is classified again; an unlisted class fails the change into recovery. A
  parameter capture that is incomplete counts as unproven, so it needs `parameters`.
- **Routes.** `inPlace` keeps the device object; V21 offers no compatibility check before
  `ChangeType`, so a cell that refused natively is recorded as `refused` and refuses at prepare
  with `GenerationRouteRefused` and Siemens' message. `recreate` works only through public
  members: no dummy drive objects, no position-number ranges, no `AdvancedParameters`, no
  transfer-area reservation, no UI automation. Technology objects, PLC tags and program code
  that refer to a recreated drive are not rebound; the mandatory compile reports a broken
  reference. A failure after the first write stops with `GenerationIncomplete` naming every
  completed step; call `change_restore`.
- **Not covered.** Safety Integrated data is never written: F-parameters, checksums and the
  safety acceptance stay with the safety workflows (`safetyDestination`). Expert and safety
  parameters that `DriveObject.Parameters` does not list are neither compared nor transferred.
  No motor identification, controller calculation
  ([G-014](../reference/openness-gaps.md#g-014-calculate-motor-and-controller-data-of-a-drive-offline)),
  download or commissioning.

Natively on 9 December 2026, in owned scratch CPU 1511-1 PN projects with catalog drives
([record](../verification/device-generation-20261209.md), evidence
`local.drives.device-generation.20261209`):

| Cell | inPlace (`ChangeType`) | recreate |
| --- | --- | --- |
| G120C PN 4.7.10 to 4.7.14 (IO device of the CPU) | Applied. Customized ramp times, telegrams, addresses, network identity and IO system kept; p3117 is gone in 4.7.14 and the date-time text p8807 is blanked (`parameters`) | Not needed |
| S210 6SL5310-1BE17 V6.3 to V6.4 | Applied with no difference in any class | Not needed |
| S120 CU320-2 PN V5.2 to V5.2.3 | Refused: "Cannot change the type of the device item." | Applied with no difference in any class |
| G220 V6.4 to V6.6 | Refused (same message) | Applied with no difference: 4 p-parameters (the customized ramp times among them) and 1 BICO interconnection transferred |
| S120 CU320-2 PN V5.2.3 to S220 V6.6 | Refused | Applied; `parameters` (1218 CU rows the S220 control unit lacks) and `telegrams` (telegram 999) lost |
| S210 6SL3210-5HB10 V5.2.3 to 6SL5310-1BB10 V6.4 | Refused | Applied; `parameters` (27 rows the new S210 lacks, mostly Safety Integrated, and 5 Safety Integrated values never written); customized p1121 transferred |

Every applied cell compiled and was restored from its checkpoint. Not exercised: drives
with motors, encoders or configured safety functions; an S120 with motor modules, whose
axes are drive objects the public API cannot create
([G-005](../reference/openness-gaps.md#g-005-create-a-drive-object-in-a-drive-control-unit));
DCC charts; technology objects or PLC tags that refer to a recreated drive; port
interconnections, which the fixtures did not have.
## Replace drives from a reference: `drive_replace_from_reference`

A prepared change that gives 1..64 existing drives the configuration of one reference drive
(its parameters, drive objects and functions, as configured) while each target keeps what
tells it apart: device and head-module names, subnet, IO system, IP address and PROFINET
device name, device number, telegram start addresses, port partners and, where exposed, the
PROFIsafe destination address. This is the "update from a reference" step of a drive
template workflow: configure one drive, then roll it out to the drives built from it. It
deletes every target and recreates it, so it needs `acknowledgeReplace: true`
(`ReplaceNotAcknowledged` otherwise).

```json
{ "referenceHardwarePath": "/projects/P/devices/Drive_Ref",
  "targetHardwarePaths": ["/projects/P/devices/Drive_1", "/projects/P/devices/Drive_2"],
  "acknowledgeReplace": true, "compareParameters": ["p1082[0]"] }
```

| Kind | Payload | Effect |
| --- | --- | --- |
| `drive_replace_from_reference` | `referenceHardwarePath`, `targetHardwarePaths` (1..64 exact device paths), `acknowledgeReplace: true`, optional `allowDifferentHeadModule`, `telegrams` (`target` or `reference`), `acceptAddressChange`, `acknowledgedTags`, `compareParameters`, `safetyAcknowledged` | Deletes each target and recreates it from one temporary project-library master copy of the reference, then restores the target's identity and reads it back before the next target; the master copy is deleted on success and on failure. Requires `compile=true`. Every refusal happens before the first deletion. A failure after it stops with `DriveReplaceIncomplete` listing each target as replaced, failed or skipped; restore the checkpoint. See [replace drives](drives.md#replace-drives-from-a-reference-drive_replace_from_reference). |

- **What is restored.** Prepare captures the identity of the reference and every target
  (the reusable device identity helper, `DeviceIdentityRules`). Per target the preview
  (`preview.driveReplace.targets[]`) lists `delete`, `recreateFrom`, `renameTo`, every
  `restore` item with the value it will have, and every `notRestored` item with the reason.
  An item is restored only when the recreated device declares it readable and writable
  (exact attribute name); otherwise it is `notRestored` and never written. A PROFINET device
  name set directly is restored after `PnDeviceNameAutoGeneration` is set back to false (a
  node declares the name writable only then); a generated name is compared, not written. Hardware
  identifiers are assigned anew by TIA Portal, so the system constants of the targets can
  change; check programs that use them.
- **Telegrams.** `telegrams: "target"` (default) keeps each drive's telegram set and start
  addresses, so the PLC interface stays as it was: apply erases, renumbers, inserts and
  resizes telegrams with Startdrive's own checks (checked on the reference at prepare) and
  then writes the start addresses back. `telegrams: "reference"` gives every target the
  reference's telegram set, with the target's start address where the same telegram and
  direction exist; ranges that move, resize, appear or disappear refuse with
  `AddressChangeNotAccepted` unless `acceptAddressChange: true`, and PLC tags on those ranges
  with `AddressReferenced` unless `acknowledgedTags` lists exactly them. Tags are reported in
  `affectedAddresses.referencedTags`, never changed. A safety telegram must be identical on
  reference and target; repeated telegram types refuse.
- **Refused before any deletion.** A target of another head-module type
  (`ReplaceTargetMismatch`, unless `allowDifferentHeadModule`, which the preview marks), a
  device with PLC software (`SoftwareBearingHardware`), a structure the reference cannot take
  (`IdentityStructureMismatch`: another interface position or type, other drive item or drive
  object counts), planned ranges overlapping other configured I/O (`AddressConflict`, before
  the address decision), technology objects connected to a target
  (`TechnologyObjectConnected`: disconnect, replace, connect again), a target assigned through
  a second IO connector, and safety hardware without `safetyAcknowledged` (`SafetyBoundary`;
  the Host admits `safetyAcknowledged` only with `--enable-safety-changes`). A PROFIsafe
  destination address that cannot be restored refuses as well.
- **Apply.** It plans again and refuses any difference from the preview (`PreviewStale`),
  then works through the targets in order: delete, `DeviceComposition.CreateFrom`, rename
  (through a transient unique name), subnet, IO system, node attributes, device number,
  telegram operations, start addresses, PROFIsafe destination, port partners, readback. The
  readback (role `drive-replace-readback`) lists per target the restore rows, the compared
  identity (`restored`, `notRestored`, `mismatches`), the `device_inventory` rows, the
  reference unchanged, the master copy cleanup and `compareParameters` equal to the
  reference's. The configured-hardware preservation keeps every other row and every port
  link of the targets.
- **Not done.** No download, commissioning, safety acceptance or checksum recalculation; a
  recreated safety drive needs its checksums recalculated and accepted
  (`drive_safety_checksum_recalculate`, then the acceptance test). Related steps:
  `hardware_copy_device` creates new drives, `drive_parameter_copy` copies parameter values
  between existing drives, and a generation or firmware change reuses the identity helper.

Natively on owned scratch CPU 1511-1 PN projects with SINAMICS G120C PN drives (9 December
2026, [record](../verification/drive-replace-from-reference-20261209.md),
`local.drives.replace-from-reference.20261209`): the refusals above ran before any deletion
and changed nothing; two targets were replaced from a reference with another main telegram and
`p1082[0]`, and independent reads found each target's names, network identity, port partners,
telegrams with start addresses and the PLC tags as before, `p1082[0]` equal to the reference's
and no master copy left; `change_restore` returned the project. A second run gave the targets an
IP address, PROFINET device name and number and telegram start addresses that TIA Portal does
not hand out again, and apply wrote each of them back; there every system constant of the
targets changed (new hardware identifiers), while in the first run TIA reused the freed ones. An injected
failure after a deletion (qualification build only) reported `DriveReplaceIncomplete` and was
restored. G220, S210, safety drives and `telegrams: "reference"` applied are not yet qualified.
`UseIpProtocol`, `IpProtocolSelection`, `SubnetMask` and `UseRouter` are not declared writable
on a recreated G120C PN node and stay `notRestored` (they read back equal in these runs).

## IO address bands for drives: `drive_io_address_band_plan`, `drive_address_band_move`

Before drives are copied or replaced in bulk, their telegram addresses should sit in a band of
the PLC's I/O area that nothing else uses. Two steps do that (#370, part 3): a read-only check of
the whole address band, and a prepared change that moves selected telegram start addresses into
a free range.

`drive_io_address_band_plan(projectName?, plcPath?, driveHardwarePaths?, requestedInputBytes?,
requestedOutputBytes?, alignment?, searchStart?, searchEnd?, maxItems)` reads every configured
Input and Output range of the project: `DeviceItem.Addresses` of every hardware item and
`Telegram.Addresses` of every Startdrive drive object (Startdrive telegram ranges are not listed
in `DeviceItem.Addresses`). Each range has its start byte, length in bits, the owning PLCs
(`Address.AddressControllers`, resolved to the CPU's software path) and, for a telegram, the
drive item path, drive object handle, telegram and address ids `drive_observe` uses. It returns
the merged `bands` per I/O type and every `overlaps` pair: two ranges of one I/O type whose bytes
overlap and that share an owning PLC, or of which either owner is unresolved (the rule
`drive_replace_from_reference` uses). `conflictingDrives` names the drives in an overlap.
`plcPath` limits the band to one PLC (ranges with an unresolved owner stay in). No overlap could
be produced natively for the [record](../verification/drive-address-band-20261209.md): TIA Portal V21 refused the overlapping write itself, so
the overlap listing is covered by the offline checks only.

With `driveHardwarePaths` (device or drive item paths) it also proposes, per I/O type, the
lowest free range at `alignment` (a power of two, default 1) between `searchStart` and
`searchEnd` (default 0..32767) of `requestedInputBytes`/`requestedOutputBytes` (default: the
drives' telegram ranges packed in the listed order, each start aligned). The selected drives'
own ranges count as free (they move), ranges owned only by other PLCs do not block. `layout`
gives each telegram address its planned start, and `changePayload` holds the
`drive_address_band_move` payload for every address that moves. Nothing is reserved: the plan is
a read. No device state is changed to block addresses (no `IsIoDevice` flip).

| Kind | Payload | Effect |
| --- | --- | --- |
| `drive_address_band_move` | `moves` (1..256 rows of `hardwarePath`, `driveObjectNumber` or `driveObjectIndex`, `telegram`, `address`, `expectedStartAddress`, `startAddress`), `acceptAddressChange: true`, optional `acknowledgedTags` | Requires Startdrive. Writes each telegram address's start through its `StartAddress` attribute. Every planned range is checked against every configured Input and Output range at prepare and again at apply (`AddressBandConflict`), in an order where no write lands on a range that has not moved yet; a cycle refuses. Requires `compile=true`. PLC tags on an old or new range need `acknowledgedTags` (`AddressReferenced`); tags, programs and technology objects are never changed. A failure after the first write stops with `AddressMovePartial`; restore the checkpoint. See [IO address bands](drives.md#io-address-bands-for-drives-drive_io_address_band_plan-drive_address_band_move). |

- **Refused before any write.** No `acceptAddressChange` (`AddressChangeNotAccepted`); a
  `expectedStartAddress` that is not the current start (`ExpectedValueMismatch`, at apply
  `PreviewStale`); a planned range on another range or on another planned range
  (`AddressBandConflict`); moves that trade places, so no write order keeps the band free of
  overlaps (`AddressBandConflict`, "cycle": move one of them to a free range first, in its own
  change); a PROFIsafe telegram (`SafetyBoundary`); a telegram address that does not declare
  `StartAddress` writable (`AttributeNotWritable`); PLC tags on an old or new range that
  `acknowledgedTags` does not list exactly (`AddressReferenced`); a technology object connected
  to a moved drive (`TechnologyObjectConnected`: disconnect, move, connect again).
- **Order.** `preview.addressBandMove.writeOrder` lists the moves in write order: a move whose
  new bytes are still occupied by another move's current range waits until that one has moved
  ("move the conflicting drives first"). `overlapsResolvedByMove` lists the existing overlaps
  the change removes. The order matters natively: TIA Portal V21 itself refuses a start
  address whose bytes another range of the same IO system already uses ("address already in
  use", with the next free address), so a write in the wrong order would fail halfway.
- **Apply.** It plans again and refuses any difference from the preview (`PreviewStale`), writes
  the start addresses in order, then reads the whole band back: every moved range at its new
  start with its length, every other range unchanged, no moved range overlapping anything
  (readback role `drive-address-band-readback`). A failed write stops with
  `AddressMovePartial`, whose details list every move as `moved`, `failed` or `skipped`;
  `change_restore` returns the checkpoint. The mandatory compile then checks the configuration.
- **Not done.** No download, no change of PLC tags, program accesses, HMI connections or
  technology objects; safety telegrams stay with the safety workflow. Drive restart and the
  safety-parameter copy of #370 need a real drive online and remain open
  ([TODO](../TODO.md)).

## Connect BICO interconnections: `drive_parameter_connect`

A prepared change that writes BICO (BiCo) interconnections on offline drive objects: it connects a target
parameter (a binector or connector input, a p-parameter) to a source parameter, sets a constant, or removes an
interconnection. It uses the documented route: assigning a source `DriveParameter` to the target's
`DriveParameter.Value` creates the interconnection, assigning a number sets a fixed value.

```json
{ "items": [
    { "target": { "hardwarePath": "/projects/P/devices/DriveA/items/DriveAItem", "driveObjectIndex": 0, "name": "p1055[0]" },
      "source": { "hardwarePath": "/projects/P/devices/DriveA/items/DriveAItem", "driveObjectIndex": 0, "name": "r722.3" } },
    { "target": { "hardwarePath": "/projects/P/devices/DriveA/items/DriveAItem", "driveObjectIndex": 0, "name": "p2103[0]" },
      "source": { "constant": 1 } },
    { "target": { "hardwarePath": "/projects/P/devices/DriveA/items/DriveAItem", "driveObjectIndex": 0, "name": "p2104[0]" },
      "source": { "disconnect": true } } ] }
```

- One row is `{ target, source }`; several rows (1..64, on one or more drive objects) go in `items`. No target may
  appear twice. Each end names `hardwarePath`, exactly one drive object handle as `drive_observe` reports it, and
  `name` in the grammar `pXXXX`, `pXXXX[i]` or `pXXXX[i].b` (`r` for a source), exactly as `drive_observe` names it:
  Startdrive writes no leading zeros (`p840[0]`, `r722.3`, `r2050[0].7`). A G220 names its command data set
  parameters `cXXXX` (`c1055[0]` where a G120C has `p1055[0]`); they are targets like p-parameters. A bit (`.b`)
  resolves through `DriveParameter.Bits`.
- The source must be on the same device as the target. Startdrive's setter refuses another device ("The BiCo
  parameter to be connected should be under the same device!"), so prepare refuses it with `InvalidRequest`; pass
  such a signal through the telegram or the controller.
- `source` is a parameter (interconnection), `{ "constant": n }` (a fixed value: 0 or 1 for a binector input) or
  `{ "disconnect": true }` (the constant 0 on a target that holds an interconnection; on one that does not, it
  refuses with `InvalidRequest`).
- Targets and sources resolve only in the public `DriveObject.Parameters` composition; a name it lacks refuses with
  `ParameterNotFound`, a source listed only by `ReadParameters` (a `ReadDriveParameter`, not a `DriveParameter`) with
  `UnsupportedParameterValue`, and an r-parameter target with `ReadOnlyParameter`. The undocumented advanced
  parameter composition is never used.
- Refused before any write: Safety Integrated and the other protected numbers of `drive_parameter_set` as target or
  source, and a target that is connected to such a parameter now (`SafetyBoundary`: safety interconnections stay in
  the safety workflow); a target whose `GetAttributeInfos()` does not declare exactly one readable and writable
  `Value` (`ParameterAccessUnknown`, `ReadOnlyParameter`); a target whose current value cannot be read
  (`UnsupportedParameterValue`); a constant outside the target's type or declared limits (`InvalidRequest`). One
  refused row refuses the whole change.
- The preview (`preview.parameterConnections.rows`) lists per row `kind` (`connect`, `constant`, `disconnect`),
  `status` (`write`, or `unchanged` when the target already holds that source or constant), `before` and `after`. A
  reference is shown by its identity: `source: { hardwarePath, driveId, name, number, arrayIndex, bit }` of the
  source parameter, resolved to the drive object that owns it (also on a G120C, whose drive object number Startdrive
  cannot read, where `drive_observe` shows the owner as null).
- The fingerprint covers every named drive object's identity, every target's current value with its source identity
  and every source's identity, so apply refuses a stale preview with `StaleRevision`.
- Apply checks every row again, writes them (a native refusal restores the earlier writes and leaves the change in
  recovery), then reads every target back and compares the reference identity, never the display text; a
  difference is `MutationVerificationFailed`, to be undone with `change_restore`. Every other parameter of each
  written drive object whose value changed is listed under the readback role `drive-parameter-connect-side-effects`;
  no dependency graph is modeled. `compile=true` compiles every project device that has a compiler (the drives are
  listed under `notCompiled`). Nothing is written online.

Native run on 9 December 2026 ([record](../verification/drive-bico-20261208.md), `local.drives.bico.20261208`): on two
G120C PN (4.7.14) and a G220 (V6.6) in an owned scratch, a same-drive-object connection, a constant, a disconnection,
a three-row batch and a G220 connection with disconnection were applied, read back by identity, seen in
`drive_observe` and restored from their checkpoints; every refusal above left the drives unchanged. A connection
between two drive objects of one device is not qualified: every drive the fixture can add has one drive object, and
Startdrive V21 cannot add one ([G-005](../reference/openness-gaps.md#g-005-create-a-drive-object-in-a-drive-control-unit)).

## Compile warnings per axis

A hardware compile names each finding only as UI text. Every compile result row that is
not Success or Information now carries `location` (the message tree's `path` texts down to
that row), `hardwarePath` (the device or item of that name, narrowed by the location above
it; null with `hardwarePathCandidates` and `hardwarePathReason` when the name is not unique),
and `parameters`, the parameter references in the text (`p0611`, `r0305[1]`) in any UI
language. `messageGroups` per compile target collects the findings per location with error
and warning counts and the parameter numbers, so the warnings of many axes ("p0611 not
set", "p0318 differs from p0305") read per axis. The location is a name match, not a native
identity ([G-013](../reference/openness-gaps.md#g-013-identify-compiler-messages-and-the-symbol-they-report-without-parsing-ui-text)).

## Find a route to hardware no typed read reaches

Some drive hardware is not a Startdrive drive: the SIMATIC MICRO-DRIVE F-TM ServoDrive
modules of an ET 200SP station expose no `DriveObjectContainer`, and `hardware_inspect`
shows only identity and address attributes
([G-017](../reference/openness-gaps.md#g-017-read-and-write-the-drive-parameters-of-a-simatic-micro-drive-f-tm-servodrive)).
Two read-only discovery aids look for another route. Neither changes, saves or compiles
the project; both report `projectModifiedBefore`/`projectModifiedAfter`. Not natively
qualified; offline tests only.

- `hardware_service_probe` asks one exact item (or a device) for every public Openness
  service type with `GetService<T>()`: the 124 public `IEngineeringService` types of the V21
  assemblies outside the Add-In API and the interface itself (125 `candidateTypes`), after
  loading those assemblies, Startdrive included. It
  also lists what the object says about itself: `GetServiceInfos()`, its composition names
  and its action names, as metadata. For each service that comes back it reads the simple
  property values and the attributes, and lists the method signatures without calling them.
  `includeSubitems` adds the items below the path. A null service means the object does not
  provide that type.
- `cax_export` with `itemName` exports the station's device through Siemens `CaxProvider`
  and returns, under `itemAttributes`, every attribute of the matching AML elements and
  their children (path, value, unit, RefSemantic). `attributeQuery` searches those attributes,
  or the whole instance hierarchy on its own, for a text such as `p0305` or `Motor`.
  The AML holds only what Siemens exports, and Siemens excludes drives from CAx exchange.
  The tool is in the `cax` toolset, so the Host must run with it (for example
  `--toolsets core,cax`).

```text
hardware_service_probe  hardwarePath=/projects/<P>/ungrouped/<Station>/items/<Module>  includeSubitems=true
hardware_service_probe  hardwarePath=/projects/<P>/ungrouped/<Station>
cax_export              hardwarePath=/projects/<P>/ungrouped/<Station>  itemName=<Module>
cax_export              hardwarePath=/projects/<P>/ungrouped/<Station>  attributeQuery=p0305
```

Take the paths from `device_inventory` or `hardware_inspect`: a device path names the
station (`/projects/<P>/ungrouped/<Station>` for an ungrouped device), an item path continues
with `/items/<name>` per level. Path segments are URL-escaped names. [Tool notes](../reference/tool-notes.md#hardware_service_probe).
