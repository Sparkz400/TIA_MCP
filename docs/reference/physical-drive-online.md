# Online access to real drives

**Status: implemented, not qualified.** No physical SINAMICS drive was available when these tools were written, so
every result must be checked in the TIA Portal until bench evidence exists
([TODO](../TODO.md#online-access-to-real-plcs-and-drives-9-december)). They are tested offline only: the Host side
against a fake bridge, the worker's decisions as rules.

## Scope

Since 9 December 2026 online access to real drives is in this project's scope, as it is for real PLCs (maintainer
decision; see [real PLCs](physical-plc-online.md#scope)). These tools work outside the change workflow, which needs an
offline project, and next to the offline drive tools in the [drives guide](../guides/drives.md). What changes a drive
does so at once and cannot be undone from a project checkpoint. Whoever starts the Host with the option below is
responsible for the machines it can reach and confirms a safe state before each call that changes one.

## Gates

- **Host option `--physical-drive-online`, off by default**, and separate from `--physical-plc-online`: neither
  admits the other's tools. Without it the Host neither registers the `drive_online_*` tools nor sends their operations
  to the worker; the Host-side gate (`PhysicalOnlineGate`) refuses them (`PhysicalDriveOnlineDisabled`) for MCP tools,
  `routine_run` and `TiaMcp.Host.exe --routine` alike. With it, the tools appear in the `physical`
  [tool group](mcp-surface.md#tool-groups---toolsets) and the Host passes the same flag to the V21 worker, which
  refuses the operations without it.
- **Worker-owned instance only.** A user-owned TIA is never taken online (`OwnedSessionRequired`).
- **SINAMICS Startdrive V21** with its Openness assembly; without it the tools report `UnsupportedCapability`.

| Tool | What it does | Changes |
| --- | --- | --- |
| `drive_online_targets` | For the drive at `hardwarePath`: its device name, the IPv4 addresses the project configures on that device, the connection modes, PG/PC interfaces and target interfaces, and the project's drive objects | Nothing; nothing goes online |
| `drive_online_read` | Goes online, compares the online drive objects with the project's, reads the named parameters, goes offline | Nothing |
| `drive_online_parameter_set` | Writes named parameters in the drive's RAM, each against its expected current value | **The drive** (RAM) |
| `drive_online_activation_set` | Changes the activation state of one drive object | **The drive** |
| `drive_online_ram_to_rom` | Copies RAM to ROM for every drive object | **The drive** (ROM) |
| `drive_online_download` | Downloads the saved project's drive | **The drive** |
| `drive_online_upload` | Uploads the drive's parameters into the open project, which it does not save | The open project, in memory |

Every tool except `drive_online_targets` uses the Host's long deadline (`--long-timeout-seconds`, default 900 s).

## Guards

The [guards of the real-PLC tools](physical-plc-online.md#guards) apply, and for drives:

- **Explicit target identity.** Every call names the drive (`hardwarePath`, as `drive_observe` lists it), its device
  (`expectedDeviceName`, compared exactly with the project) and its address (`expectedAddress`, one the project
  configures on that device). A mismatch stops before anything goes online (`TargetMismatch`). The parameter write,
  activation and RAM-to-ROM are refused, before anything is changed, when the drive's online drive objects differ from
  the project's. Where Startdrive cannot read the project's drive object numbers (as on a G120C PN offline), that
  comparison is by count only (`driveObjects.basis`), so the device name and address carry the identity.
- **Per-call acknowledgement.** Every call that changes the drive needs `acknowledgeLiveTarget: true`; activation also
  `acknowledgeCommissioningEffect`, RAM-to-ROM `acknowledgeRamToRom`, a download that stops the drive
  `acknowledgeStop`, unencrypted sensitive data `acknowledgeUnencryptedSensitiveData`, an upload
  `acknowledgeOverwriteOffline` (and `acknowledgeTelegramMismatch` for a telegram mismatch). Nothing is inferred from
  an earlier call.
- **Expected current value.** Every parameter write names the value it replaces, as `drive_online_read` returned it;
  activation names the state it changes (`expectedState`).
- **No Safety Integrated parameters online.** The protected numbers of `drive_parameter_set` (Safety Integrated, the
  commissioning filters, reset `p0970`/`p0972`/`p0976`, save `p0971`/`p0977`, drive object activation `p0105`, motor
  identification) are refused by the name's number and again by the resolved parameter's number, so a save, reset or
  activation cannot be written as a parameter; `p0105` goes through `drive_online_activation_set`.
- **No implicit RAM-to-ROM.** Only `drive_online_ram_to_rom` copies RAM to ROM; the worker's IL guard
  (`WorkerSafetyGuard`) allows that call from this one operation, and `ParameterUpload` from `drive_online_upload`.
- **No logins or passwords.** A drive's UMAC login is never answered. Credentials reach the worker only through the
  [local credential commands](protected-credentials.md), and no such route exists yet for real drives.
- **No factory reset, security or data-protection settings.** The IL guard refuses a worker that calls
  `PerformFactoryReset` or reads an online drive object's `Security`.

## Route

As for [real PLCs](physical-plc-online.md#route): `pcInterface`, `pcInterfaceNumber` (default 1), `targetInterface`
when there are several, `mode` (default `PN/IE`) and `expectedAddress`, as `drive_online_targets` lists them. PLCSIM
interfaces are refused. TLS certificates are trusted only for `trustedCertificateSha256`; when a connection fails
without any online challenge, the failure says so (`failure.onlineChallengeRaised: false`).

Which device item of a drive offers `OnlineProvider`, `OnlineDriveObjectContainer`, `DownloadProvider` and
`ParameterUploadProvider` is not documented for every drive family. The worker tries the drive's own item first, then
its parent items, and reports the items it used (`onlineItemPath`, `onlineContainerPath`, `downloadItemPath`,
`uploadItemPath`).

## Read

- `driveObjects`: the project's drive objects against the drive's: `matches`, `offlineOnly`, `onlineOnly` and the
  counts. Where Startdrive cannot read a drive object number in the project (as on a G120C PN offline, see
  `drive_observe`), the comparison is by count only and `basis` says so.
- `objects[]`: per online drive object, `parameters` (rows shaped like `drive_observe` rows, with `source`
  `Parameters` or `ReadParameters`), `missing` and `errors`. A read names 1 to 64 parameter names and/or numbers
  (every index of a number), never the whole list; `driveObjectNumbers` limits the drive objects; `truncated` when
  `maxItems` (default 500) ended it.

## Parameter write

`parameters` holds 1 to 32 rows of `driveObjectNumber`, `name` (a p-parameter such as `p1121` or `p1001[2]`),
`expected` (the scalar value object of `drive_online_read`) and `value`. Every row is resolved and its expected value,
type and limits checked before the first write (`ExpectedValueMismatch` lists every difference). Then each write is
sent once and read back: `rows[].outcome` is `written`, `notWritten` (the value before reads back), `outcomeUnknown`
(anything else) or `notAttempted` after the first row that was not written. Nothing is retried or restored, since a
restore would be another write to a live drive; `restoreRows` holds the inverse of the written rows, to send as a new
call. The values are in RAM and lost at power-off unless `drive_online_ram_to_rom` follows.

## Activation and RAM to ROM

`drive_online_activation_set` changes one drive object to `active`, `inactive` or `deactivatedAndNotPresent` when it
is in `expectedState`, and confirms it by `ChangeActivationState`'s result and the state read back.
`drive_online_ram_to_rom` calls `PerformRAMtoROMCopyAllDriveObject` for the whole drive and lists the affected drive
objects; a `false` result is a failure.

## Download

`drive_online_download` needs a saved project; `scope` is `hardwareAndSoftware` (default) or `software`. TIA's questions
are answered only from acknowledgements:

| TIA asks | Answer |
| --- | --- |
| Download unencrypted sensitive data | Confirmed with `acknowledgeUnencryptedSensitiveData`, otherwise left unchecked and the download declined |
| Stop modules | Stop with `acknowledgeStop`, otherwise `NoAction` and the download declined |
| Start modules | Start with `startAfterDownload`, otherwise no action |
| `StartDriveDownloadCheckConfiguration`, `ReplaceDownloadedData`, a password, anything else | Declined; download in the TIA Portal |

A declined question fails the call. If TIA still reports the download as successful (`downloadReportedSuccessful`),
the failure says the drive may hold the download. The route requests no RAM-to-ROM. Whether a drive keeps downloaded values after power-off is not observed.

## Upload

`drive_online_upload` writes nothing to the drive. It needs a saved project, uploads into it in memory and never saves
it: keep the upload with `project_save` or discard it by closing the project without saving (`projectModifiedAfter`).
Overwriting the offline drive is confirmed only with `acknowledgeOverwriteOffline`, a telegram mismatch only with
`acknowledgeTelegramMismatch`; any other question fails the upload.

## Bench qualification

Needs a physical drive (B05). Each of these is unobserved:

- which item carries `OnlineProvider`, `OnlineDriveObjectContainer`, `DownloadProvider` and `ParameterUploadProvider`
  on a G120, S120, S210 and G220;
- whether `OnlineDriveObjects` lists drive objects whose numbers the project cannot read, and how long a parameter
  scan by number takes online;
- a write's readback timing (a value the drive accepts later reads back as `outcomeUnknown`), and the setter's
  behaviour for a value the drive refuses;
- whether `PerformRAMtoROMCopyAllDriveObject` may be called through any drive object, and whether activation persists
  without it;
- the download options each drive family needs, what `StartDriveDownloadCheckConfiguration` and
  `ReplaceDownloadedData` ask, whether a download persists after power-off, and the effect of the `NoAction` answer to
  a stop;
- which `ConfigurationAddress` `ParameterUpload` expects (the worker passes the target interface's address);
- TLS on drives with firmware that offers it, and a drive with UMAC enabled (expected: `PhysicalAuthenticationRequired`);
- that going offline always completes.

Record the evidence in the [TODO](../TODO.md#online-access-to-real-plcs-and-drives-9-december).
