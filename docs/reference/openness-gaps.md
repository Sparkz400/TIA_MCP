# Openness gap register

Things the TIA Portal Openness public API does not offer but this project needed.
The register is collected for Siemens: about once a month the open entries are sent
as feature requests, so every entry must stand on its own for a reader who has never
seen this repository.

Agents add entries as they hit a gap ([rule in AGENTS.md](../../AGENTS.md#record-openness-gaps)).
Maintainers decide what is sent and record it under [Submissions](#submissions).

## What belongs here

An entry is a capability that exists in the TIA Portal editor or data model and is
missing, read-only or incomplete in the public Openness API of an installed version.

It does not belong here when:

- the API exists and this project has not implemented or qualified it yet
  (that is [TODO.md](../TODO.md)),
- the behaviour is a defect in an existing API call (file it as a Siemens support
  case and link it from the entry that it blocks, if any),
- it is a licence, protection or safety restriction that Siemens documents as
  intentional, unless the entry argues for a narrower, safe variant.

## Entry rules

- **Prove the absence.** State how it was established: public metadata of the named
  assembly and version, a native call and its exact exception or result, or the
  Siemens documentation page. "I could not find it" is not evidence.
- **Name the version.** TIA Portal version and update, and the Openness assembly.
- **Say what the editor can do** that the API cannot, with the menu path.
- **Say what it would enable**, in terms Siemens can weigh: who needs it and what
  they have to do today.
- **Record the workaround**, including when it relies on non-public API, and what
  it costs.
- **No customer data.** No project names, customer names, paths or screenshots from
  customer projects. Reproduce on an owned fixture and describe that.
- Never delete an entry. Change its status and say why.

Status values: `open` (not yet sent), `sent` (in a submission), `acknowledged`
(Siemens replied), `resolved` (available in a named version), `withdrawn` (it was
our mistake; keep the reason).

## Template

```markdown
### G-NNN: <one-line capability>

- **Status:** open
- **Area:** <HMI Classic | HMI Unified | PLC | Hardware | Safety | Drives | Libraries | Project | Other>
- **Found:** <YYYY-MM-DD>, TIA Portal <version and update>, `<assembly>`
- **Missing:** <what cannot be read, set, created, exported or imported>
- **Editor equivalent:** <menu path in the TIA Portal UI>
- **Evidence:** <metadata check, native call and result, or documentation link; link the record in this repo>
- **Impact here:** <what is blocked or made manual>
- **Benefit if added:** <what it enables for automation users in general>
- **Workaround:** <what we do instead, and its cost or risk>
- **Suggested API:** <optional: the shape that would fit the existing object model>
```

## Entries

The first four entries were seeded on 2026-11-11 and G-005 to G-010 on 2026-11-20, from
findings this repository had already documented. Their evidence links point at those
records; they were not re-run on those days.

### G-001: Set the start screen of a Classic HMI

- **Status:** acknowledged (2026-12-09): declined for Classic
- **Siemens reply (2026-12-09):** Openness is extended only for WinCC Unified, not for Classic. No Classic start-screen setter is planned.
- **Area:** HMI Classic
- **Found:** 2026-10 (recorded in this register 2026-11-11), TIA Portal V21, `Siemens.Engineering.WinCC`
- **Missing:** A setter for the runtime setting "Start screen" of a Classic HMI
  (Basic, Comfort, RT Advanced). The native `HmiTarget` self-description exposes only
  read-only `Author` and `Name`; the screen export XML carries no start-screen
  setting; public metadata exposes no runtime-settings object or export for
  `HmiTarget`.
- **Editor equivalent:** HMI device > Runtime settings > General > Start screen.
- **Evidence:** [HMI remaining work](../plans/hmi-remaining-work.md) ("Fresh positive
  native run 01": every Classic HMI created through Openness reports one
  missing-start-screen compiler error); [HMI fixture preparation](hmi-fixture-preparation.md).
- **Impact here:** A Classic HMI created through Openness cannot be compiled until a
  person sets the start screen once in the editor. Every compilable Classic test
  fixture needs that manual step, and a headless workflow cannot create one.
- **Benefit if added:** Fully automated creation of a compilable Classic HMI station:
  generated machine variants, CI builds and test fixtures without an operator.
- **Workaround:** Configure the start screen by hand once and reuse that project or a
  device master copy. A workaround through non-public API is being evaluated for
  owned test fixtures only; it is unsupported and may break with any update.
- **Suggested API:** A `RuntimeSettings` object on the Classic `HmiTarget` with a
  `StartScreen` reference, as `HmiUnified.RuntimeSettings.HmiRuntimeSetting.StartScreen`
  already offers for Unified.

### G-002: Export and import a Unified screen

- **Status:** acknowledged (2026-12-09): announced for V21.1
- **Siemens reply (2026-12-09):** Screen export and import are supported with V21.1. Set to `resolved` once checked natively on V21.1 ([TODO](../TODO.md#siemens-reply-to-the-openness-gap-submission-9-december)).
- **Area:** HMI Unified
- **Found:** 2026-10 (recorded in this register 2026-11-11), TIA Portal V21, `Siemens.Engineering.WinCC` (Unified)
- **Missing:** `HmiScreen.Export` / an import counterpart. Unified tag tables have a
  documented composition export; screens do not.
- **Editor equivalent:** None as XML; the editor can copy screens through libraries.
- **Evidence:** [HMI engineering, Preservation](../guides/hmi-engineering.md#preservation)
  ("Installed V21 metadata exposes no `HmiScreen.Export`").
- **Impact here:** A Unified screen cannot be captured as one document, compared
  before and after a change, or restored. The project walks the typed object model
  node by node instead, bounded to 45000 nodes.
- **Benefit if added:** Version control, review and exact restore of Unified screens,
  on a par with Classic screens and PLC blocks.
- **Workaround:** Typed object-model walk with a hash per node; slower and without a
  restore path.
- **Suggested API:** `HmiScreen.Export(FileInfo, ExportOptions)` and
  `HmiScreenComposition.Import(FileInfo, ImportOptions)`, matching the Classic
  `Screen` API.

### G-003: Read the alarms of a Classic HMI

- **Status:** acknowledged (2026-12-09): declined for Classic
- **Siemens reply (2026-12-09):** Openness is extended only for WinCC Unified, not for Classic.
- **Area:** HMI Classic
- **Found:** 2026-10 (recorded in this register 2026-11-11), TIA Portal V21, `Siemens.Engineering.WinCC`
- **Missing:** A public alarm composition on the Classic `HmiTarget` (discrete and
  analog alarms, alarm classes and groups).
- **Editor equivalent:** HMI device > HMI alarms.
- **Evidence:** [HMI engineering](../guides/hmi-engineering.md) ("The Classic
  HmiTarget surface has no public alarm composition"); maintainer decision of
  2026-11-07 in [TODO.md](../TODO.md).
- **Impact here:** Alarm configuration cannot be inventoried, compared across a
  change or included in a whole-HMI preservation check.
- **Benefit if added:** Alarm lists could be reviewed, documented and checked against
  the PLC program automatically.
- **Workaround:** None through the API; alarms stay outside every comparison.
- **Suggested API:** Alarm compositions on `HmiTarget` with `Export`/`Import`, as tag
  tables and screens have.

### G-004: Provision the transfer password of a Unified panel created through Openness

- **Status:** acknowledged (2026-12-09): planned
- **Siemens reply (2026-12-09):** Compile and download of WinCC Unified through Openness are planned for a later version; no version named.
- **Area:** HMI Unified
- **Found:** 2026-10 (recorded in this register 2026-11-11), TIA Portal V21
- **Missing:** A supported way to complete the encrypted-transfer setup of a Unified
  panel that was created through Openness, so that it compiles.
- **Editor equivalent:** Unified device > Runtime settings > security / transfer
  password dialog.
- **Evidence:** [TODO.md](../TODO.md) ("panels created through Openness have no start
  screen or Unified transfer password"); [HMI fixture preparation](hmi-fixture-preparation.md).
- **Impact here:** A Unified panel created headless does not compile until an
  operator enters the password in the editor.
- **Benefit if added:** Automated creation of compilable Unified stations.
- **Workaround:** An operator configures the fixture once in the editor.
- **Note:** This is a security setting and the restriction may be intentional. The
  request is for a supported provisioning route (for example a credential reference
  or a secure prompt callback), not for reading or bypassing the password.

### G-005: Create a drive object in a drive control unit

- **Status:** acknowledged (2026-12-09)
- **Siemens reply (2026-12-09):** Drive objects are not created directly; the hardware below them is created and deleted as `Device` and `DeviceItem`. Whether plugging the matching device item (for example a motor module) adds the drive object is untested ([TODO](../TODO.md#siemens-reply-to-the-openness-gap-submission-9-december)); narrow or withdraw this entry by that result.
- **Area:** Drives
- **Found:** 2026-11 (recorded in this register 2026-11-20), TIA Portal V21, `Siemens.Engineering.Startdrive` (`Siemens.Engineering.MC.Drives`)
- **Missing:** A member that adds or removes a drive object (DO) of a control unit.
  `DriveObjectContainer` exposes only `DriveObjects` and `Parent`; `DriveObjectComposition`
  is a read-only collection (`Count`, `Item`, `IndexOf`, `Contains`, `IsReadOnly`) with no
  `Create`, `Add` or `Insert`.
- **Editor equivalent:** Startdrive: add a drive object to a SINAMICS control unit
  (for example a further servo or vector axis).
- **Evidence:** Public member inventory of the V21 Openness assemblies, taken 2026-10-14
  ([api-coverage-inventory-20261014.json](../plans/expansion-plans/api-coverage-inventory-20261014.json),
  members of `Siemens.Engineering.MC.Drives.DriveObjectComposition` and `DriveObjectContainer`);
  the same finding is stated in [TODO.md](../TODO.md) (D10 `drives.engineering`: "Startdrive V21 has no
  member that creates drive objects"). Siemens' documented "creating a drive" example
  creates the drive device (`Devices.CreateWithItem`), not a drive object inside it.
- **Impact here:** A drive can be created as a device, but its drive objects cannot be
  added, so a multi-axis drive layout cannot be generated; only the drive objects the
  catalog type already contains can be configured.
  Added 2026-12-09: the same gap limits a drive firmware or generation change
  (`device_generation_change`, [record](../verification/device-generation-20261209.md)).
  On V21, `DeviceItem.ChangeType` on the head module refused natively ("Cannot change the
  type of the device item") for an S120 CU320-2 PN, a G220, and an S210 6SL3210-5HB10
  moving to the 6SL5310 S210. The public route left is to create the target device and
  transfer the configuration. A control unit with axes cannot be reproduced that way,
  because the axes' drive objects cannot be created.
- **Benefit if added:** Generating complete multi-axis drive layouts for machine variants.
- **Workaround:** Choose a catalog type that already contains the needed drive objects,
  or add the drive object by hand in the editor. For an S120 to S220 migration,
  Siemens' own migration tooling recreates the drive objects through non-public API:
  dummy drive objects, position-number ranges and `AdvancedParameters`. This project
  does not use that route.
- **Suggested API:** `DriveObjectComposition.Create(DriveObjectType)` and `Delete()`,
  with a `CanCreate` check as `Telegram.CanChangeSize` has.

### G-006: Set the PKW parameter channel of a drive telegram

- **Status:** acknowledged (2026-12-09)
- **Siemens reply (2026-12-09):** `Telegrams[n].Id` (telegram number) is readable and writable. The PKW channel follows the telegram number, which is the workaround already used here; no separate PKW setter was announced.
- **Area:** Drives
- **Found:** 2026-11-07, TIA Portal V21, `Siemens.Engineering.Startdrive` (`Siemens.Engineering.MC.Drives.Telegram`)
- **Missing:** A setter or method for the PKW (parameter channel) part of a telegram.
  `Telegram.PKW` is a read-only property; `ChangeSize` resizes the process-data
  channels, and the PKW follows the telegram number.
- **Editor equivalent:** Startdrive: drive > Communication > telegram configuration, PKW
  channel (acyclic parameter channel).
- **Evidence:** [Drive telegram resize record](../verification/drives-telegram-resize-20261107.md)
  ("PKW has no Openness setter (`Telegram.PKW` is read-only)"); the member inventory
  lists `P:Siemens.Engineering.MC.Drives.Telegram.PKW` and no PKW method
  ([inventory](../plans/expansion-plans/api-coverage-inventory-20261014.json)).
- **Impact here:** A telegram layout that needs a PKW channel the telegram number does
  not give cannot be produced; the telegram change tool can only select another number.
- **Benefit if added:** Complete telegram layouts (cyclic data plus parameter channel)
  from automation, so a drive's I/O range matches the PLC program without an editor step.
- **Workaround:** Pick the telegram number that carries the wanted PKW; otherwise a
  person sets it in the editor.
- **Suggested API:** `Telegram.PKW` with a setter, or `Telegram.ChangePkw(bool)` guarded
  by a `CanChangePkw` check.

### G-007: Project motor and encoder data on a SINAMICS G120C

- **Status:** withdrawn (2026-12-18): not a gap. Siemens (2026-12-18) asked whether a motor type was
  configured offline. It was not: on a freshly added G120C PN the full exception message reads "No motor type is
  defined. Please set an appropriate motor type first." After `HardwareProjection.SetMotorType(MotorType.InductionMotor, 0)`,
  `GetCurrentMotorConfiguration(0)` reads p304, p305, p307, p310, p311 and p335, and `ProjectMotorConfiguration`
  writes them back readably. Data set 1 answers "Invalid Dataset number! Please use an existing Dataset.", and
  `GetCurrentEncoderConfiguration` answers "The selected device does not support the encoder projection.": both are
  explicit answers, not gaps ([re-run](../verification/drive-motor-configure-20261108.md#re-run-of-18-december-2026)).
- **Siemens reply (2026-12-18):** The projection may be reserved for the next-generation drives (S210, G220); Siemens
  asked whether a motor type is configured in the offline project, and for the full exception message and code.
- **Siemens reply (2026-12-09):** Needs a closer look; Siemens asks whether the calls are made at the right place. Our answer of 2026-12-09 gave the call path (offline, read-only `HardwareProjection.GetCurrentMotorConfiguration` and `GetCurrentEncoderConfiguration` on the drive object; the same calls read motor data sets 0 and 1 on a G220) and asked for a support statement if the G120C is not supported.
- **Area:** Drives
- **Found:** 2026-11-08, TIA Portal V21, `Siemens.Engineering.Startdrive` (`Siemens.Engineering.MC.Drives.DFI.HardwareProjection`)
- **Missing:** Motor and encoder projection for a SINAMICS G120C PN (6SL3210-1KE21-3AF1,
  firmware 4.7). Every motor and encoder read of its `HardwareProjection`
  (`GetCurrentMotorConfiguration`, `GetCurrentEncoderConfiguration`) answers
  `EngineeringTargetInvocationException`, so no entry can be read or projected.
- **Editor equivalent:** Startdrive: drive > Commissioning > motor data.
- **Evidence:** [Drive motor projection record](../verification/drive-motor-configure-20261108.md)
  (read-only probe: the G120C PN answers every motor and encoder read with that
  exception, while a G220 reads motor data sets 0 and 1); the same family also reports
  "Drive object number could not be retrieved" ([drives index record](../verification/drives-index-20261101.md)).
- **Impact here:** The motor nameplate of a G120C cannot be set or verified through
  Openness; the motor projection tool works on a G220 only. Without the drive object
  numbers, the online drive tools compare a G120C's online drive objects with the
  project's by count only ([real drives](physical-drive-online.md#guards)).
- **Benefit if added:** The same offline motor configuration for the common compact
  G120 family as for a G220.
- **Workaround:** Enter the motor data in the editor.
- **Note:** (Superseded by the 2026-12-18 status above.) The cause is not established. The projection may not support a G120C by
  design, or the call may be a defect. The request is for a support statement per
  family, or a typed "not supported" answer instead of a generic engineering exception.
  On a G220 `SetMotorType` and `SetEncoder` answer "use PlugNew to create the motor
  first"; that route is not yet tried and is tracked in [TODO.md](../TODO.md), not here.

### G-008: Load a safety program into PLCSIM Advanced through the generated memory card

- **Status:** withdrawn (2026-12-18): not a gap. Siemens (2026-12-18) pointed to the `SafetyProgram`
  download configuration with `ConsistentDownload`. Our callback refused that configuration, and the refusal
  surfaced as "Load safety program to device". With `ConsistentDownload` answered, the same route wrote the card
  for the CPU 1511F-1 PN (Success, 0 errors) and the PLCSIM Advanced V8 instance went to RUN
  ([re-run](../verification/safety-logic-plcsim-20261101.md#re-run-of-18-december-2026)).
- **Siemens reply (2026-12-09):** A direct download through Openness is deliberately blocked for safety. For PLCSIM Advanced, Siemens points to a download to the card reader (file system) through Openness and copying its content into the instance. That is the route recorded under Evidence, and it fails with the safety download error; our answer of 2026-12-09 reported that and asked whether there is another route for F-CPUs, or for a separate request.
- **Area:** Safety
- **Found:** 2026-11-01, TIA Portal V21, `Siemens.Engineering` (`Siemens.Engineering.Download.DownloadProvider`), PLCSIM Advanced V8
- **Missing:** A route that loads an F-CPU's safety program into a simulated CPU.
  `DownloadProvider.Download(DirectoryInfo, callback)`, which writes the PLCSIM virtual
  memory card, refuses a CPU 1511F-1 PN (`6ES7 511-1FL03-0AB0/V4.1`) with
  "An error has occured during download: 'Load safety program to device'"
  (`EngineeringTargetInvocationException`). No card is written. The online route to a
  PLCSIM instance needs a card from the same PLC, so it cannot start either.
- **Editor equivalent:** Download to device with PLCSIM, including the safety program,
  from the TIA Portal editor.
- **Evidence:** [Changed F-logic in PLCSIM Advanced V8](../verification/safety-logic-plcsim-20261101.md#boundary),
  native runs `local.safety.logic_plcsim_boundary.20261101` and
  `local.safety.logic_online_route.20261101` on an owned scratch with an owned
  CPU1511F simulation instance.
- **Impact here:** Changed F-logic compiles but cannot be run in simulation, so F-logic
  behaviour, F-I/O injection and passivation cannot be tested without hardware.
- **Benefit if added:** Test of changed safety logic in simulation before it reaches a
  machine, in CI.
- **Workaround:** None through Openness; an operator downloads in the editor.
- **Note:** The online route exposes `Siemens.Engineering.Safety.Download.Configurations.SafetyProgram`
  (`ConsistentDownload`); this project deliberately does not answer safety
  confirmations. The restriction on the offline card may be intentional. The request is
  for a documented, safe variant for simulated CPUs (for example the same confirmation
  answered by the caller), not for bypassing safety checks.

### G-009: Export or cross-reference the generated F-runtime-group blocks of an F-CPU

- **Status:** acknowledged (2026-12-09)
- **Siemens reply (2026-12-09):** `FOB_RTG1` has no cross-reference information in the TIA Portal editor either; `SafetyAdministration.RuntimeGroups` gives the assignment of the F-runtime-group OB to its main safety block. This project already uses that (`safety_inspect fBlockUsage`). The editor equivalent stated below is contradicted by that reply and is to be checked in the editor; if it holds, withdraw this entry.
- **Area:** Safety
- **Found:** 2026-10-08 (first seen), confirmed 2026-11-12, TIA Portal V21 Update 2, `Siemens.Engineering` (`PlcBlock.Export`, cross-references)
- **Missing:** A supported way to read the generated F-runtime-group organization block
  `FOB_RTG1` (and the blocks in its system block groups). Its export is refused (TIA
  reports a know-how protected SCL OB), and its cross-references name no references:
  one source, none of its calls.
- **Editor equivalent:** The editor shows the generated blocks and their cross-references.
- **Evidence:** [Offline safety verification](../verification/safety-verification.md)
  ("Siemens' prohibition on exporting generated `FOB_RTG1`"); [Engineering workflows,
  dependency scan](../guides/engineering-workflows.md); native record
  `local.safety.drive-tags-bool.20261112` and the decision in [TODO.md](../TODO.md)
  (batch follow-ups of 11 November).
- **Impact here:** The dependency scan that guards deleting a tag, constant, type or
  block cannot prove the generated blocks free of the name. So on a PLC with a safety
  program every such delete is refused with `DependencyCoverageIncomplete`.
- **Benefit if added:** Safe automated deletes and renames on F-CPUs, and complete
  impact analysis for safety projects.
- **Workaround:** The person deletes in the editor, which shows the references itself.
- **Also affects (2026-12-01):** Finding F-blocks that the safety program no longer
  calls (the compiler's "F-block is not used in the safety program" warning). Because
  the F-runtime-group OB names no references, `safety_inspect fBlockUsage` starts from
  each runtime group's main safety block (named by `RuntimeGroup.MainSafetyBlockName`)
  and reads the cross-references of every F-block itself. The delete of a user F-block
  (`block_delete` with `safetyAcknowledged`) lists the generated blocks whose export TIA
  refuses instead of scanning them, and relies on the compile of every device after the
  delete. Code: `src/TiaMcp.Openness.V21/OpennessSession.SafetyEditing.cs`; not natively
  qualified.
- **Note:** The protection of generated safety blocks is intentional. The request is a
  read-only way to query which symbols those blocks use (a reliable cross-reference or
  a name-usage query), not for exporting protected code.
- **Suggested API:** A cross-reference or name-usage query that includes generated
  F-system blocks without exposing their code.

### G-010: Force values on a PLC or a simulated PLC

- **Status:** acknowledged (2026-12-09): new requirement requested
- **Siemens reply (2026-12-09):** To be filed as a new requirement. Siemens asks for the role and the use case with its benefit; our answer was sent 2026-12-09 (see [Submissions](#submissions)).
- **Area:** PLC
- **Found:** 2026-10-30, TIA Portal V21 Openness, PLCSIM Advanced V8 Runtime API, S7-1500 Web API, S7-1500 OPC UA server
- **Missing:** Any member that starts or stops forcing of a PLC address. Writes are
  assignments that the program scan may overwrite; a force holds the value.
  - TIA Portal Openness V21: the 15 XML files of `PublicAPI/V21/net48` hold no member
    named `Force*`, `Unforce*` or `Monitor*`. `Siemens.Engineering.SW.WatchAndForceTables`
    exposes force-table export/import and row properties (`ForceValue`, `ForceIntention`)
    as stored engineering data only; `OnlineProvider` offers `GoOnline`/`GoOffline`.
  - PLCSIM Advanced V8: `SimulationRuntimeApi.h` has no force member; the only match is
    the LED type `SRLT_FORCE`. `Write*` assigns once.
  - S7-1500 Web API (methods as used here: `PlcProgram.Read/Write/Browse` and others): no
    force method or permission.
  - OPC UA server: no force service; `Write` is an assignment.
- **Editor equivalent:** Online > Force table (start and stop forcing).
- **Evidence:** [Live monitoring and forcing plan](../plans/live-monitoring-forcing-plan.md)
  (search record of 2026-10-30 and conclusion). The Web API row rests on the method
  set this repository uses, not on a Siemens manual (none is installed); check it
  against the Siemens documentation before the entry is sent.
- **Impact here:** Forcing stays unimplemented ("an assignment is not forcing"). Tests
  and commissioning scripts cannot hold an input or output value against the program.
- **Benefit if added:** Automated test benches, commissioning checks and simulation
  scenarios that hold signals, including audit of forced values.
- **Workaround:** An operator uses the force table in the editor. Repeated writes or
  table imports are not forcing and are not offered as such.
- **Note:** Forcing changes machine behaviour; the request is for a route with the
  protection and access checks the editor has (for example a dedicated access right),
  not for an unguarded one.
- **Suggested API:** A force job on the online PLC (activate and deactivate a
  `PlcForceTable` online) and `Force`/`Unforce` in the PLCSIM Runtime API.

### G-011: Read the connection, PLC tag and data type of a Classic HMI tag

- **Status:** acknowledged (2026-12-09): declined for Classic
- **Siemens reply (2026-12-09):** Openness is extended only for WinCC Unified, not for Classic.
- **Area:** HMI Classic
- **Found:** 2026-11-30, TIA Portal V21, `Siemens.Engineering.WinCC`
- **Missing:** Typed read access to a Classic HMI tag's configuration. The public
  `Siemens.Engineering.Hmi.Tag.Tag` has the properties `Name` and `Parent` only; its
  connection, PLC tag, data type, acquisition cycle and mode, access mode and its
  structure/array members are not exposed, and no member composition exists. Unified
  `HmiTag` has `Connection`, `PlcTag`, `DataType`, `AcquisitionCycle` and `Members`.
- **Editor equivalent:** HMI tags editor of a Classic device: columns Connection, PLC tag,
  Data type, Acquisition cycle, Access mode; the structure members below a UDT tag.
- **Evidence:** Public metadata of the installed `PublicAPI/V21/net48/Siemens.Engineering.WinCC.xml`
  (2026-11-30): the only `P:` members of `Siemens.Engineering.Hmi.Tag.Tag` are `Name` and
  `Parent` (the Unified `HmiTag` in `Siemens.Engineering.WinCCUnified.xml` has, among
  others, `AccessMode`, `AcquisitionCycle`, `AcquisitionMode`, `Connection`, `DataType`,
  `Members` and `PlcTag`). A native `hmi_inspect section=tags` on a Classic RT Advanced HMI
  the same day returned `properties: {Name}` for every tag; that reader combines the public
  properties with the readable `GetAttributeInfos` attributes (whether an attribute read
  failed was not recorded). On 2026-12-08 an owned RT Advanced fixture got a Classic tag
  bound to an instance of a PLC UDT; its `TagTable.Export` carries `Connection`,
  `ControllerTag`, `DataType`, `HmiDataType` and `AcquisitionCycle` as open links, and its
  `Hmi.Tag.TagStructureMember` entries have attributes (name, acquisition mode, scaling,
  start and substitute value) but no link list, so not even the export names a member's
  data type ([HMI engineering](../guides/hmi-engineering.md#reading-tag-tables-without-a-screen-capture)).
  That the public `Tag` of this fixture shows only `Name` is still to be recorded natively.
  Write side (2026-12-15, same metadata file): `Siemens.Engineering.Hmi.Tag.TagComposition`
  has `CreateFrom(MasterCopy)`, `Import(FileInfo, ImportOptions)` and `Find`, but no typed
  `Create`; this project adds a PLC-linked Classic tag by importing tag-table XML (the generic
  `IEngineeringObject.Create` of the tag table was not tried natively).
- **Impact here:** Reading which PLC variable an HMI tag shows needs a native export of
  the whole tag table per call (the export also records its creation time, so it cannot
  serve as a stable fingerprint) and an XML parse.
- **Benefit if added:** HMI-to-PLC binding reviews, tag cleanup after PLC refactoring and
  documentation of Classic HMIs without exporting and parsing XML.
- **Workaround:** `TagTable.Export` and parsing `Hmi.Tag.Tag` (`AttributeList`, `LinkList`,
  `Hmi.Tag.TagStructureMember` / `Hmi.Tag.TagArrayMember`), as `hmi_inspect` does since
  2026-11-30 and `hmi_classic_tag_tables` does for named tables, without screens, since
  2026-12-08. Public API, but slower and bound to the export format. Adding a tag:
  `hmi_classic_import` operation `classic_tag_add` clones an exported tag of the same PLC
  type and re-imports the table (since 2026-12-15, no native run yet).
- **Suggested API:** Read-only `Connection`, `PlcTag`, `DataType`, `AcquisitionCycle`,
  `AcquisitionMode`, `AccessMode` and a `Members` composition on the Classic `Tag`, as the
  Unified `HmiTag` offers.

### G-012: Compile PLC software completely ("rebuild all")

- **Status:** acknowledged (2026-12-09): Siemens question answered
- **Siemens reply (2026-12-09):** Siemens asks what need there is to compile everything instead of the changes only. Our answer (complete warning reports for reviews and releases) was sent 2026-12-09 (see [Submissions](#submissions)).
- **Area:** PLC compile
- **Found:** 2026-11-30, TIA Portal V21, `Siemens.Engineering.Base`
- **Missing:** A complete compile of PLC software. `ICompilable.Compile()` is the only
  public compile entry point and takes no options; on `PlcSoftware` it compiles changed
  objects only, like the editor's "Software (only changes)". The editor's "Software
  (rebuild all)" has no public counterpart.
- **Editor equivalent:** Shortcut menu of the PLC > Compile > Software (rebuild all).
- **Evidence:** Public metadata of the installed `PublicAPI/V21/net48/Siemens.Engineering.Base.xml`
  (2026-11-30): `Siemens.Engineering.Compiler.ICompilable` has the single member
  `ICompilable.Compile`, documented as "Compiles the item", with no parameters; no member
  of any public assembly's documentation contains "Rebuild". Natively the same day, an
  `ICompilable.Compile()` of a field PLC returned 14 errors and 0 warnings, while the
  editor's rebuild of the same software listed warnings (reported by the user; the warning
  count was not recorded). Reproduction on an owned fixture (a block with a known warning,
  compiled, then compiled again unchanged) is still to be recorded.
- **Also affects:** HMI and device compiles through the same `ICompilable.Compile()`. A
  Classic HMI compile with nothing changed returns the cached answer "No HMI
  runtime-relevant changes…" and lists no warnings at all; the editor's rebuild of the HMI
  software has no public counterpart either.
- **Impact here:** `plc_compile` and every change compile report warnings only for objects
  TIA happens to recompile. A clean-looking result can hide warnings, so a warning review
  through the tool is incomplete (`CompileBaselineRules` already treats warnings of other
  objects as "revealed", not introduced, for this reason).
- **Benefit if added:** Complete warning reports for reviews and release checks, and
  baseline comparisons that do not depend on which objects were recompiled.
- **Workaround:** None in the public API that is known to force recompilation of unchanged
  blocks. Compiling each block through its own `ICompilable` service is untested as a way
  to get its warnings. The user runs "Software (rebuild all)" in the editor.
- **Suggested API:** `ICompilable.Compile(CompileOptions)` with a rebuild-all option, or a
  `PlcSoftware.RebuildAll()` returning a `CompilerResult`.

### G-013: Identify compiler messages and the symbol they report without parsing UI text

- **Status:** acknowledged (2026-12-09)
- **Siemens reply (2026-12-09):** All Openness answers are returned in English, independent of the UI language. If that holds natively, the language-dependent part of this entry falls away and the request narrows to a message ID, a typed operand and a source object reference; check with a German UI ([TODO](../TODO.md#siemens-reply-to-the-openness-gap-submission-9-december)).
- **Area:** PLC
- **Found:** 2026-11-30, TIA Portal V21, `Siemens.Engineering.Base`
- **Missing:** A language-independent identity for compiler findings. A
  `CompilerResultMessage` carries the message only as UI text: an undefined block, PLC
  data type, tag or constant is reported as `Block "name" not defined` in an English UI
  and in other words in other UI languages. There is no message number, no category, no
  structured operand (the undefined name and its kind) and no reference to the object
  that contains the finding, only the `Path` text of the message tree.
- **Editor equivalent:** Inspector window > Info > Compile: each finding has "Go to",
  which opens the block at the faulty network or line, and the editor underlines the
  undefined operand there.
- **Evidence:** Public metadata of the installed `PublicAPI/V21/net48/Siemens.Engineering.Base.xml`
  (2026-11-30): the only `P:` members of `Siemens.Engineering.Compiler.CompilerResultMessage`
  are `DateTime`, `Description`, `ErrorCount`, `Messages`, `Parent`, `Path`, `State` and
  `WarningCount`; `CompilerResult` adds nothing per message. No public member name in
  the V21 assemblies contains `Unresolved`. This repository parses the English text
  (`UnresolvedSymbolRules`, evidence `local.unresolved-symbols.20261107`); with another
  UI language the list is empty. Whether `GetAttributeInfos()` of a message exposes more
  at runtime was not checked natively. Reproduction on an owned fixture (a PLC whose FB
  calls a block that is not in the project, compiled with the English and the German UI)
  is still to be recorded.
- **Impact here:** `plc_compile` results list undefined symbols only on an English UI,
  and `library_locate` can derive the names it looks up from a compile only there; on
  other UI languages the caller has to type the names. The calling block is known only
  from the message `Path` texts.
- **Benefit if added:** Tools that repair or explain compile errors (missing library
  types after a copy or an upgrade, renamed tags, deleted blocks) without depending on
  the UI language, and a direct link from each finding to the object that contains it.
- **Workaround:** Parse the English message text and keep the message tree's `Path`
  texts as the location. Public API, but bound to one UI language and to wording that
  may change between versions.
- **Suggested API:** On `CompilerResultMessage`: a stable `MessageId`, a typed
  `Operand` (name and kind: block, data type, tag, constant) for "not defined" findings,
  and an `IEngineeringObject Source` (the containing block or type), as "Go to" uses.

### G-014: Calculate motor and controller data of a drive offline

- **Status:** acknowledged (2026-12-09): new requirement requested
- **Siemens reply (2026-12-09):** To be filed as a new requirement with role and use case; our answer was sent 2026-12-09 (see [Submissions](#submissions)).
- **Area:** Drives
- **Found:** 2026-12-01, TIA Portal V21 with SINAMICS Startdrive V21, `Siemens.Engineering.Startdrive`
- **Missing:** A call that runs Startdrive's offline "calculate controller data"
  (the automatic calculation of motor, closed-loop control and controller
  parameters from the entered motor data) on one drive object, and a call that
  starts or prepares the motor data identification. A hardware compile of a
  project with several servo axes warns per axis that the thermal time constant
  p0611 is not set, that the standstill current p0318 is far from the rated
  current p0305, that the maximum current p0323 is unfavourable, and that the
  controller parameters are not set and should be calculated offline or
  identified. Through Openness the motor data can only be written parameter by
  parameter; the controller settings that depend on them cannot be recalculated.
- **Editor equivalent:** the offline calculation of the controller settings that the
  compiler warning itself recommends ("let the speed/current controller settings be
  calculated offline", or run the plant identification), and the commissioning panel's
  motor data identification. The exact menu path in Startdrive V21 is not confirmed here
  and is to be recorded with the reproduction.
- **Evidence:** Public metadata of the installed
  `PublicAPI/V21/net48/Siemens.Engineering.Startdrive.xml` (2026-12-01): the only public
  types of `Siemens.Engineering.MC.Drives.DFI` are `Commissioning`, `ConfigurationEntry`,
  `ConfigurationEntryComposition`, `DriveDomainFunctions`, `DriveFunctionInterface`,
  `DriveObjectActivation`, `DriveObjectFunctions`, `DriveObjectType`,
  `DriveObjectTypeComposition`, `DriveObjectTypeHandler`, `EncoderConfiguration`,
  `FunctionInUse`, `HardwareProjection`, `MotorConfiguration`, `OnlineDriveFunctionInterface`
  and `SafetyCommissioning`. `Commissioning` has only `SetMotorCode(Int32, Int32)` and
  `SetSimoGearMlfb(String)`; `DriveDomainFunctions` only `PerformFactoryReset(ResetMode)`
  and `PerformRAMtoROMCopyAllDriveObject()`; `HardwareProjection` sets motor and encoder
  types and configurations. A case-insensitive search of the file for "Calculat",
  "Optimiz", "Optimis" and "Identif" finds only the Safety Integrated CRC calculation of
  `SafetyCommissioning` and "Identifier" members (technology extensions, hardware
  identifiers of telegrams and module access points, telegram numbers); none calculates
  motor or controller data or identifies a motor. No native call was made. The
  reproduction on an owned fixture is still to be recorded: a CPU with a Startdrive servo
  drive whose motor data set has p0611 = 0, compiled; the compiler is expected to warn as
  above, with no public member that starts the calculation.
- **Impact here:** `drive_parameter_copy` can copy motor data and controller gains from a
  correctly configured axis to the others, but a project whose axes have no correct
  reference still needs the engineer to run the calculation in the editor per axis.
  The writes do not recalculate anything Startdrive would recalculate in its wizard.
- **Benefit if added:** Commissioning many identical axes (machine series, modular
  machines) from a script: enter or copy the motor data, calculate the controller data,
  compile and compare, without opening every drive's wizard.
- **Workaround:** Copy the motor data and the controller parameters (p1460, p1462, p1715,
  p1717 and the like) from an axis configured in the editor (`drive_parameter_copy`). Two
  public routes are untried and may cover part of it: `Commissioning.SetMotorCode`, which
  may let Startdrive fill the motor data of a catalogued Siemens motor; and a write of the
  drive parameter p0340 (automatic calculation of motor/control parameters), whose offline
  effect in Startdrive is unknown and which this project deliberately refuses as a
  commissioning parameter. If either works natively, this entry narrows to what is left.
- **Suggested API:** On `DriveFunctionInterface.Commissioning`:
  `CalculateControllerData(UInt16 motorDataSet)` returning the changed parameters, and an
  offline `PrepareMotorIdentification(...)` matching the editor's wizard step.

### G-015: Compile the safety program on its own

- **Status:** acknowledged (2026-12-09)
- **Siemens reply (2026-12-09):** F-blocks can be compiled through Openness (a safety login is required); the collective F-signatures can be read through Openness from V21. This means the safety program compiles with the normal `ICompilable.Compile()` after a safety login, as this project already does; F-blocks are not compiled one by one. No follow-up question was asked. What stays open is a compile of the safety program without the standard program; if the editor does not offer that either ([TODO](../TODO.md#siemens-reply-to-the-openness-gap-submission-9-december)), withdraw this entry.
- **Area:** Safety
- **Found:** 2026-12-01, TIA Portal V21, `Siemens.Engineering.Safety`, `Siemens.Engineering.Base`
- **Missing:** A way to compile only the safety program of an F-CPU and to read its
  compile state (consistent, compile required) without compiling the standard program.
  `SafetyAdministration` has no compile member and no state member besides the offline
  signatures and the login state. The only public compile entry point is
  `ICompilable.Compile()` (`CompileProvider.Compile`) on the PLC software or device,
  which compiles the standard and the safety program together.
- **Editor equivalent:** The Safety Administration editor of the F-CPU (General area)
  shows the state of the safety program; the F-CPU's shortcut menu Compile > Software
  compiles it with the standard program. Whether the editor also offers a compile of
  the safety program alone is to be confirmed on the owned fixture below.
- **Evidence:** Public metadata of the installed `PublicAPI/V21/net48/Siemens.Engineering.Safety.xml`
  (2026-12-01): the members of `Siemens.Engineering.Safety.SafetyAdministration` are
  `ProgramSignatures`, `RuntimeGroups`, `Settings`, `IsLoggedOnToSafetyOfflineProgram`,
  `IsSafetyOfflineProgramPasswordSet`, `LoginToSafetyOfflineProgram`,
  `LogoffFromSafetyOfflineProgram`, `RevokeSafetyOfflineProgramPassword` and
  `SetSafetyOfflineProgramPassword`; no member of that assembly's documentation contains
  "Compil". `Siemens.Engineering.Base.xml` documents `CompileProvider.Compile` as
  "Compiles the item", without options. `Siemens.Engineering.AddIn.Safety.xml` has
  `SafetyCompileAddInProvider` and `SafetyCompileWorkflowAddIn`, an extension point for
  add-ins that run during a safety compile, not a way to start one. Reproduction on an
  owned fixture: an F-CPU (for example CPU 1511F-1 PN) with one changed F-FBD network
  and one changed standard block; compile through the API and compare with the editor.
- **Impact here:** Every F-block change compiles every device of the project, so a
  change of one F-block waits for the whole project compile, and standard-program
  findings appear in a safety change's compile result. The safety program state is
  inferred from the compile result and the signatures.
- **Benefit if added:** Faster, focused safety edits and a clear "safety program
  consistent" state for review tools, without touching unrelated software.
- **Workaround:** Compile the PLC software or every device through `ICompilable` and
  judge the result against a baseline compile (this repository's compile baseline).
  Public API; slower and broader than needed.
- **Suggested API:** `SafetyAdministration.Compile()` returning a `CompilerResult`, and
  a read-only `SafetyAdministration.ProgramState`.

### G-016: Activate or deactivate a channel of an F-I/O module

- **Status:** withdrawn (2026-12-01): not a gap. On the ET 200SP F-DQ 8x24VDC PP HF the TIA Portal
  editor itself greys out "Activated" with the tooltip that the channel is always activated on this
  F-module, so the read-only access mode reflects a fixed module property, not a withheld write.
  `safety_review` therefore lists such channels as `unusedAlwaysActiveChannels` instead of reporting
  `UnusedActiveFChannel`. Whether F-modules with a switchable activation (e.g. the F-DI) expose it as
  `ReadWrite` is still to be recorded; reopen only if such a module refuses the write.
- **Area:** Safety
- **Found:** 2026-12-01, TIA Portal V21, `Siemens.Engineering.Base` (`Siemens.Engineering.HW.Channel`)
- **Missing:** Writing the activation of an F-I/O channel. The channel objects of an
  ET 200SP F-DQ 8x24VDC PP HF (6ES7 136-6DC00-0CA0, V1.0) declare `Failsafe_Activated`
  and `Failsafe_ActivatedLightTest` with access mode `Read` only in
  `Channel.GetAttributeInfos()`, although the same channels declare
  `Failsafe_MaxReadbackTimeLightTestAndDarkTest` as `ReadWrite`. The public enum types
  `Siemens.Engineering.HW.Failsafe_Activated` and `Failsafe_ActivatedLightTest` exist,
  so the value is modelled; only the write is withheld. Standard modules offer the
  writable `ChannelActivation` instead.
- **Editor equivalent:** Device view > the F-module > Properties > General > Channel
  parameters > Channel n > "Activated" (and "Activated light test").
- **Evidence:** Native attribute infos read on 2026-12-01 through this repository's
  read-only `hardware_inspect` (channels of the module's submodule item) on a project
  with that module; no write was attempted. Type metadata:
  `PublicAPI/V21/net48/Siemens.Engineering.Base.xml` documents `Failsafe_Activated`
  ("Possible values for property Failsafe_Activated": `Active`, `Deactivated`) and
  `Channel.GetAttribute`/`SetAttribute`, with access decided per attribute info.
  Reproduction on an owned fixture: plug the F-DQ in an owned scratch, read
  `GetAttributeInfos()` of its channels and try `SetAttribute("Failsafe_Activated", ...)`
  (expected: refused as not writable); repeat on an F-DI 8x24VDC HF, whose access mode
  is not recorded yet ([TODO](../TODO.md#safety-program-review-and-f-io-addresses-1-december)).
- **Impact here:** An F-channel that is activated but unused by the safety program
  (reported by `safety_review` as `UnusedActiveFChannel`, for example an F-DQ channel with
  light test active and no load wired) can only be deactivated by hand in the editor;
  the tool cannot offer that fix as a reviewed change.
- **Benefit if added:** Scripted F-I/O configuration (channel activation and test
  options) for projects generated from a plant model, and automated correction of review
  findings, each still accepted in TIA.
- **Workaround:** None through the public API; the user changes the channel in the
  editor and the tool reviews the result.
- **Suggested API:** `Failsafe_Activated` (and `Failsafe_ActivatedLightTest`) as
  `ReadWrite` on F-I/O channels where the editor allows the change, with the usual
  F-parameter signature update.
### G-017: Read and write the drive parameters of a SIMATIC MICRO-DRIVE F-TM ServoDrive

- **Status:** acknowledged (2026-12-09): new requirement requested
- **Siemens reply (2026-12-09):** To be filed as a new requirement with role and use case; our answer was sent 2026-12-09 (see [Submissions](#submissions)).
- **Area:** Drives (ET 200SP technology module)
- **Found:** 2026-12-01, TIA Portal V21 with Startdrive, `Siemens.Engineering.Base`, `Siemens.Engineering.Startdrive`
- **Missing:** Any public access to the drive parameters of the ET 200SP SIMATIC MICRO-DRIVE
  F-TM ServoDrive ST (6BK1 136-6AB01-0CU0, V2.1): motor data (rated current p0305, standstill
  current p0318, maximum current p0323, thermal time constant p0611), controller data and the
  offline controller calculation. A hardware compile of a station with such modules reports
  per axis that p0611 is not set, that p0318 differs strongly from p0305, that p0323 is
  unfavourable and that the controller parameters were not set, but none of these values can
  be read or written through Openness.
- **Editor equivalent:** Device view > the F-TM ServoDrive module > Properties > drive
  parameters (motor, controller), and the offline calculation of the speed/current controller.
- **Evidence:** (1) On a project with eleven such modules, a walk of all 846 hardware items that
  asks every item for `Siemens.Engineering.MC.Drives.DriveObjectContainer` (and for
  `DriveItemHardwareModule`/`ModuleAccessPoint`) returned no drive object and no drive
  component for these modules; the same walk returned all 25 SINAMICS drives of the project.
  (2) The module item exposes 19 and its only submodule 13 generic attributes (identity,
  addresses, comment, subslot) through `GetAttributeInfos()`, no drive parameter, no
  `Channel` objects and no further subitems. (3) Probing the module and its submodule with every public
  `GetService<T>()` type of the V21 assemblies (125 types, `Siemens.Engineering.Startdrive` loaded) returned
  only `CustomIdentityProvider`, `CommunicationManagement`, `GsdExportProvider` and `ModuleDescriptionUpdater`,
  none drive-related; the compositions are `Addresses`, `Channels`, `DeviceItems` and `HwIdentifiers` and the
  actions plug/move/delete/compare only. (4) A CAx (AutomationML) export of the station completed without
  warnings; the module carries 6 attributes (type name "F-TM ServoDrive HF", position, type identifier,
  firmware, installation date) and its submodule 11 (position and address ranges); no attribute of the
  40 exported elements contains "p0305" or "Motor". Both reads left the project unmodified. (5) The installed
  `PublicAPI/V21/HW Parameter description/TIA Portal Openness Hardware parameters.pdf`
  has no section for 6BK1 136-6AB01 (it documents ET 200SP motor starters and head modules,
  not the MICRO-DRIVE). (6) No public type in `PublicAPI/V21/net48/*.xml` mentions MICRO-DRIVE
  or TM ServoDrive. All reads were offline and read-only; no write was attempted. Reproduction
  on an owned fixture: plug one F-TM ServoDrive in an owned ET 200SP scratch station, run
  `drive_observe` with `includeComponents:true` and `hardware_inspect` on the module.
- **Impact here:** The motor-data and controller warnings of these axes cannot be fixed or
  even compared through the tool; the technology objects that use them (for example a
  positioning axis whose `Actor.DriveParameter.ReferenceSpeed` should match the drive's
  reference speed) can be edited (`to_parameters`), but the drive side cannot be read to
  check the value.
- **Benefit if added:** Scripted commissioning and review of MICRO-DRIVE axes: copy motor data
  from a reference axis, check TO drive parameters against the drive, calculate controller
  data offline, the same as for SINAMICS drives through Startdrive's `DriveObject.Parameters`.
- **Workaround:** None through the public API; the user sets the motor and controller data per
  module in the editor.
- **Suggested API:** Expose the MICRO-DRIVE's drive object through `DriveObjectContainer` (as
  for SINAMICS), or its drive parameters as module attributes, plus the offline controller
  calculation.

### G-018: Document the AdvancedParameters composition of a drive object, or the route Siemens' tools use

- **Status:** open
- **Area:** Drives
- **Found:** 2026-12-09, TIA Portal V21 with Startdrive, `Siemens.Engineering.Base`,
  `Siemens.Engineering.Startdrive` (file version 2100.0.2300.2, assembly version 21.0.0.0)
- **Missing:** A documented, working way to reach the `AdvancedParameters` composition: the expert parameter list
  that Siemens' own drive tooling (the SINAMICS migration and commissioning tools, as G-005 notes for drive object
  creation) addresses by that name, offline and online (the restart write `p972 = 1` on an online drive object).
  The public API has no member of that name and no `SetAdvancedParameters` route. The generic, documented
  `IEngineeringObject.GetComposition(string)` refuses the name on an **offline** `DriveObject` on V21 (tested on
  three drive families). On an `OnlineDriveObject` it is **untested**: no physical drive was attached. An Openness
  client therefore cannot read the list offline. It also cannot tell whether a parameter exists only there.
- **Editor equivalent:** Startdrive: drive > Parameter > Parameter view (expert list), offline and online.
- **Evidence:** (1) Metadata: `AdvancedParameters` occurs 0 times in all 15 XML documentation files
  of `PublicAPI/V21/net48`, including `Siemens.Engineering.Startdrive.xml` and
  `Siemens.Engineering.Base.xml`. Neither `AdvancedParameters` nor `SetAdvancedParameters` occurs as a string
  (ASCII or UTF-16) in any public assembly of that folder. `DriveParameterComposition` documents `Find(string)`,
  `Find(int,int)`, `Count`, `Item`, `Contains`, `IndexOf` and `Any`, with no setter route. (2) `Siemens.Engineering.Base.xml` documents
  `M:Siemens.Engineering.IEngineeringObject.GetComposition(System.String)` as returning the
  composition with the given name, "otherwise a `null`". `Siemens.Engineering.Startdrive.xml` documents the same
  explicit implementation on `OnlineDriveObject`
  (`M:Siemens.Engineering.MC.Drives.OnlineDriveObject.Siemens#Engineering#IEngineeringObject#GetComposition(System.String)`),
  and the assembly metadata types `OnlineDriveObject.Parameters` as `DriveParameterComposition`. The call can therefore be tried online, but it has not been.
  (3) Native call on an owned scratch with
  offline drives of three families: a G120C PN (`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`), an S120
  CU320-2 PN (`OrderNumber:6SL3040-1MA01-0Axx/V5.2.3/S120`) and an S210
  (`OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210`). On each offline `DriveObject`, `GetComposition("AdvancedParameters")`
  did not return null: it threw `EngineeringNotSupportedException` "'AdvancedParameters' is not supported
  by type 'Siemens.Engineering.MC.Drives.DriveObject'." The documented `GetCompositionInfos()` of the
  same drive objects is in the [record](../verification/drive-advanced-parameters-20261209.md).
  (4) In the same run, the public compositions gave the two names the motivating use cases name: `p972` is listed by
  `ReadParameters` (not `Parameters`) on all three, and `p307[0]` by `ReadParameters` on the G120C. The S210's
  `Parameters` lists `r307[0]`, and the S120 control-unit object lists neither.
  (5) By static analysis of Siemens' SINAMICS SDC (no code copied), its `SetAdvancedParameters`, used for the
  online restart, is an extension method of SDC's own helper library, not an Openness member. The helper
  serializes the request and runs it in a separate helper process. That process attaches a second Openness client
  to the same TIA Portal instance and calls `GetComposition("AdvancedParameters")` there, on the offline or the
  online drive object container.
- **Impact here:** The opt-in fallback of issue #369 (`--enable-non-public-composition`) reports `error` with the
  exception text on every probed offline drive object, and reads nothing. Whether the composition exists on an
  `OnlineDriveObject` is open. So is the online restart write of #370 (`p972`), which depends on it. Both wait for a bench
  drive (B05). BICO reconnection has no offline route through this composition.
- **Benefit if added:** Scripted commissioning, review and migration of SINAMICS drives could
  read the expert parameters through a supported API, as Siemens' own tools do, instead of each
  client guessing at an undocumented name.
- **Workaround:** NON-PUBLIC:
  `((IEngineeringObject)driveObject).GetComposition("AdvancedParameters")` with only the documented
  `DriveParameterComposition`/`DriveParameter` members on a result. It is off by default, behind the
  Host option `--enable-non-public-composition` and the per-call `allowNonPublicComposition: true`,
  and probed at runtime per drive object. Every row is labelled `provenance: nonPublicComposition`.
  It reads only and never tries other names
  ([drives guide](../guides/drives.md#non-public-advanced-parameters-unsupported-experimental)).
  It is implemented for offline drive objects only, where V21 refuses the name. An online probe through
  `drive_online_read` is not implemented ([TODO](../TODO.md)). Cost and risk: an undocumented name, which may change
  or be refused with any TIA Portal or Startdrive update. For reading, the public `ReadParameters` covers both example
  names on the drives tested.
- **Suggested API:** Document `AdvancedParameters` (or a typed `DriveObject.AdvancedParameters` and
  `OnlineDriveObject.AdvancedParameters` property) as part of the Startdrive object model, saying which parameters
  it holds, which drive object types and states (offline, online) support it and whether writes through it are
  supported.
### G-019: Export a drive's user-defined parameter list or parameter view as a file

- **Status:** open
- **Area:** Drives
- **Found:** 2026-12-09, TIA Portal V21 Update 3 with Startdrive V21, `Siemens.Engineering.Startdrive`
  (`PublicAPI/V21/net48`, SHA-256 `3f7536e3135829f79003b701ddbda41db72ba5050857ba145d6402be7c1ff7d7`)
- **Missing:** Any public access to the drive editor's parameter exchange files: the user-defined
  parameter list of a drive (create, read, save as CSV "with values", load) and the parameter view saved
  as CSV, alone or compared with the factory setting. Neither the list nor the view nor its comparison is
  reachable as an object or service.
- **Editor equivalent:** Startdrive parameter view of a drive > user-defined parameter list > save
  (V21 offers only "csv files (*.csv)"); parameter view > compare with the factory setting (the only
  offline comparison the view offers) > save as CSV. The project compare editor (Tools > Compare >
  Offline/offline) does not accept drives as compare objects on its Software or Hardware tab, so a
  multi-drive comparison file could not be produced offline in V21.
- **Evidence:** (1) The public metadata of the installed `Siemens.Engineering.Startdrive.dll` contains
  no type or member name with "UserDefined", "Compare", "Export", "Import", "Csv" or "Json"
  (`strings` over the assembly; the same names are absent from the 64 public types of
  `Siemens.Engineering.Startdrive.xml`). The only file operations of `Siemens.Engineering.MC.Drives` are
  `SafetyAcceptanceTestReport.CreateProtocol(FileInfo, FileOperations)` and
  `TechnologyExtensionInstallationProvider.Install(FileInfo)`. (2) The generic compare of
  `Siemens.Engineering.Base` (`CompareResult`, `CompareResultElement`) returns an object tree of
  equal/different states, not the parameter values of a drive. (3) Reproduction on an owned fixture: two
  SINAMICS G120C PN in a scratch project (`scripts/qualify_drive_parameter_import.py
  --export-instructions`); a person saved the user-defined list and the parameter view (English and
  German UI) in the editor, which is the only way to obtain them
  ([record](../verification/drive-parameter-import-v21-20261209.md)).
- **Impact here:** `drive_parameter_import_preview` reads these files
  ([guide](../guides/drives.md#importing-parameter-exports-drive_parameter_import_preview)), but neither
  its qualification against genuine files nor any automated round trip can produce them: a person has
  to open the project and save them by hand. Parameter values themselves are readable through
  `DriveObject.Parameters`, so the gap is the exchange files and the list, not the values.
- **Benefit if added:** Scripted commissioning could keep a reviewed parameter list per drive type in
  version control, save it from a reference drive and compare or apply it across a fleet without a
  person in the editor; a saved parameter view could be archived as evidence of the commissioned state.
- **Workaround:** Read the parameters through `DriveObject.Parameters` (`drive_observe`) and compare them
  in the client; import files that a person saved in the editor.
- **Suggested API:** A `UserDefinedParameterList` composition on `DriveObject` with save/load to a
  `FileInfo`, and a parameter view export (optionally compared with the factory setting or another
  drive) to a `FileInfo` or as values.

### G-020: Tell whether a Classic HMI object changed without exporting it

- **Status:** open
- **Area:** HMI Classic
- **Found:** 2026-12-15, TIA Portal V21, `Siemens.Engineering.WinCC`
- **Missing:** A modification marker for a Classic HMI object. This could be a last-modified time, a
  revision number or a content checksum on a screen, screen template, pop-up screen or tag table, or
  on the `HmiTarget`. PLC blocks have `ModifiedDate`, `CodeModifiedDate` and `InterfaceModifiedDate`;
  the Classic objects have no counterpart.
- **Editor equivalent:** The editor tracks changes per object: the project tree marks changed objects
  until the project is compiled or saved, and the HMI compile rebuilds only what changed.
- **Evidence:** Reflection over the installed `PublicAPI/V21/net48/Siemens.Engineering.WinCC.dll`
  (2026-12-15) lists these public properties: `Siemens.Engineering.Hmi.Screen.Screen`,
  `ScreenTemplate` and `ScreenPopup` have `Parent` and `Name` only. `Siemens.Engineering.Hmi.Tag.TagTable`
  has `Parent`, `Tags`, `IsSystemObject` and `Name`. `Siemens.Engineering.Hmi.HmiTarget` has its
  compositions plus `Author`, `Name` and `Parent`. The member list of `Siemens.Engineering.WinCC.xml`
  agrees. `Siemens.Engineering.Step7.xml` documents `PlcBlock.ModifiedDate`, `CodeModifiedDate` and
  `InterfaceModifiedDate`. Attributes reachable only at run time through `GetAttributeInfos` were not
  probed natively.
- **Impact here:** To prove that unrelated content survived a change, the worker has to export every
  object it compares, before and after the write. On a field HMI with 247 Classic objects one export of
  all of them took 74–83 s, and a single tag-table import exported them about seven times. The
  project's save state (`IsModified`, `LastModified`) is the only cheap change signal, and it covers the
  whole project.
- **Benefit if added:** Tools that check or review HMI changes could re-export only the objects that
  changed, as they already can for PLC blocks. Incremental backups, diffs and version control of Classic
  HMIs could work the same way.
- **Workaround:** Export every compared object, narrow the compared scope to what a change can write
  (a tag-table import compares only tag tables, see
  [HMI engineering](../guides/hmi-engineering.md#classic-tag-table-imports-with-fingerprint-reuse-on)),
  and reuse a capture while the project's save state is unchanged. Public API only; this costs either
  time or coverage.
- **Suggested API:** A read-only `ModifiedDate` (or a revision counter) on the Classic `Screen`,
  `ScreenTemplate`, `ScreenPopup`, `TagTable` and the other exportable Classic objects, as `PlcBlock`
  has. Siemens answered G-011 that Openness is extended only for WinCC Unified. The public members in
  `Siemens.Engineering.WinCCUnified.xml` (V21) name no modification, revision or change marker on any
  `Siemens.Engineering.HmiUnified` type either, so the request applies to Unified as well.

## Submissions

| Date | Sent to | Entries | Reference / reply |
|---|---|---|---|
| by 2026-12-03 | Siemens support request (feature-request PDF) | G-001 to G-015, G-017 (16) | Submitted; no reference recorded |
| 2026-12-09 | Reply from Siemens technical support with the product manager's answers | G-001 to G-015, G-017 (16) | Answers recorded per entry. Siemens asked for role and use case of G-010, G-012, G-014 and G-017; our answer with role and use case, the G-007 call path and the G-008 route question was sent 2026-12-09 |
