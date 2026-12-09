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
plugged hardware item, so omit `motorType` there; a G120C exposes no readable `HardwareProjection` and refuses with
`UnsupportedCapability`. `drive_parameter_connect` writes BICO interconnections, constants and disconnections on
offline drive objects of one device ([below](#connect-bico-interconnections-drive_parameter_connect)); it passed
natively on two G120C PN and a G220. There is no encoder change kind: the G220 refuses `SetEncoder` the same way
([encoder projection](../verification/drive-motor-configure-20261108.md#encoder-projection)). The
[Startdrive plan](../plans/expansion-plans/startdrive.md) lists the remaining
work (PKW edits, TO connection, DRIVE-CLiQ, online access,
download, activation, security, safety).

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
expose containers that list the same drive objects. Each drive object is reported once, at
the first item; the other items list no objects and name that item in
`driveObjectsListedAt`.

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
numbers you list, because Siemens does not document their index ranges.

To compare two states, put one snapshot in `before` and another in `after` of a
`drive-profile-review-request.v2` with the same `hardwarePath`, upload it and call
`drive_profile_review`.

## Drive inventory: `drive_inventory`

`drive_inventory` joins what several reads report into one view of the open project, and changes nothing:

- every drive object from `drive_observe`, with each telegram's number and input/output byte ranges
- the PLC tags whose addresses overlap each range (`software_inspect` of every PLC); Startdrive does not say which PLC owns a telegram, so a match in several PLCs is ambiguous
- the technology objects whose resolved hardware references reach the drive (`technology_read`)

Names are never used to join. `coverage` reports each source separately. `noDrivesConfirmed` is true only when Startdrive read the whole project and found no drive. An unavailable, truncated or partial read is never reported as "no drives". `reconciliation` lists telegram ranges without tags, drives without a technology object, technology objects without a discovered drive and duplicate display names. `blockers` lists every gap or ambiguity that a dependent write (safety tags, servo calls) must not proceed through; `writeReady` is false while any exists. A drive whose drive object numbers Startdrive cannot read uses index handles (`DO@<index>`) and still counts as complete. Natively checked with two G120C PN drives on a CPU's IO system (`local.drives.inventory.20261107`).

## Plan servo calls: `servo_call_plan`

`servo_call_plan` plans, never applies, one caller FB that calls an existing servo wrapper FB once per reviewed drive: one multi-instance and one fault Bool output per drive, wired to that drive's status and control tags from `drive_inventory`. Name the wrapper's own parameters in `parameters` (`status`, `control`, `reset`, `ss1`, `fault`); each is checked against the wrapper's native interface section and type, and nothing is guessed from names. `resetExpression` and `ss1Expression` are applied exactly as given, as confirmed design. The plan is blocked by any `drive_inventory` blocker, a missing or mistyped parameter, not exactly one status and one control tag per drive, a drive or name listed twice, and any other block that already writes a selected drive's control tag. Remove or replace that write explicitly first. When `writeReady`, `change` holds the `source_upsert` payload for `change_prepare`; apply it with `compile: true`. Natively checked with two G120C PN drives and a synthetic wrapper (`local.drives.servo-calls.20261107`). A clean compile is engineering evidence, not machine safety acceptance.

## Write parameters: `drive_parameter_set`

A prepared change (`change_prepare` → `change_apply` → `change_status` /
`change_restore`) that writes scalar parameters on one drive object of the
offline project:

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
  p1910, p1960, p3900).
- Apply writes every value, then reads each back; a difference fails with
  `MutationVerificationFailed`. A read-only parameter fails at the native setter.
  Both leave the change in recovery with the usual checkpoint archive.
- Startdrive may recalculate dependent parameters. Only the listed parameters are
  read back; observe before and after and compare with `drive_profile_review`.
- `compile=true` compiles all project devices. Nothing is written online,
  downloaded or copied RAM-to-ROM.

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
