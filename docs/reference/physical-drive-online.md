# Online access to real drives

**Status: online read implemented, not qualified.** No physical SINAMICS drive was available when these tools were
written, so every result must be checked in the TIA Portal until bench evidence exists
([TODO](../TODO.md#online-access-to-real-plcs-and-drives-9-december)). Online writes, drive download and upload,
RAM-to-ROM and online activation (SD-07) are not built yet.

## Scope

Since 9 December 2026 online access to real drives is in this project's scope, as it is for real PLCs (maintainer
decision; see [real PLCs](physical-plc-online.md#scope)). These tools work outside the change workflow, which needs an
offline project, and next to the offline drive tools in the [drives guide](../guides/drives.md).

## Gates

- **Host option `--physical-drive-online`, off by default**, and separate from `--physical-plc-online`: neither
  admits the other's tools. Without it the Host neither registers the `drive_online_*` tools nor sends their operations
  to the worker; the Host-side gate (`PhysicalOnlineGate`) refuses them (`PhysicalDriveOnlineDisabled`) for MCP tools,
  `routine_run` and `TiaMcp.Host.exe --routine` alike. With it, the tools appear in the `physical`
  [tool group](mcp-surface.md#tool-groups---toolsets) and the Host passes the same flag to the V21 worker, which
  refuses the operations without it.
- **Worker-owned instance only.** A user-owned TIA is never taken online (`OwnedSessionRequired`).
- **SINAMICS Startdrive V21** with its Openness assembly; without it the tools report `UnsupportedCapability`.

| Tool | What it does | Writes to the drive |
| --- | --- | --- |
| `drive_online_targets` | For the drive at `hardwarePath`: its device name, the IPv4 addresses the project configures on that device, the connection modes, PG/PC interfaces and target interfaces, and the project's drive objects | No; nothing goes online |
| `drive_online_read` | Goes online, compares the online drive objects with the project's, reads the named parameters, goes offline | No |

`drive_online_read` uses the Host's long deadline (`--long-timeout-seconds`, default 900 s).

## Guards

The [guards of the real-PLC tools](physical-plc-online.md#guards) apply, and for drives:

- **Explicit target identity.** Every call names the drive (`hardwarePath`, as `drive_observe` lists it), its device
  (`expectedDeviceName`, compared exactly with the project) and its address (`expectedAddress`, one the project
  configures on that device). A mismatch stops before anything goes online (`TargetMismatch`).
- **Named parameters only.** A read names 1 to 64 parameter names (`p1121`, `r0021`) and/or 1 to 64 parameter
  numbers (every index of each); it never reads every parameter of a drive. `driveObjectNumbers` limits the drive
  objects read.
- **Writes, planned for SD-07,** will each name the expected current value as `drive_online_read` returned it,
  never write a Safety Integrated parameter online (the protected numbers of `drive_parameter_set`), and never copy
  RAM to ROM implicitly: that will be its own explicit call.
- **No logins or passwords.** A drive's UMAC login is never answered. Credentials reach the worker only through the
  [local credential commands](protected-credentials.md), and no such route exists yet for real drives.
- **No factory reset, security or data-protection settings.** They are not exposed.

## Route

As for [real PLCs](physical-plc-online.md#route): `pcInterface`, `pcInterfaceNumber` (default 1), `targetInterface`
when there are several, `mode` (default `PN/IE`) and `expectedAddress`, as `drive_online_targets` lists them. PLCSIM
interfaces are refused. TLS certificates are trusted only for `trustedCertificateSha256`; when a connection fails
without any online challenge, the failure says so (`failure.onlineChallengeRaised: false`).

Which device item of a drive offers `OnlineProvider` and `OnlineDriveObjectContainer` is not documented for every drive
family. The worker tries the drive's own item first, then its parent items, and reports the items it used
(`onlineItemPath`, `onlineContainerPath`).

## Result

- `driveObjects`: the project's drive objects against the drive's: `matches`, `offlineOnly`, `onlineOnly` and the
  counts. Where Startdrive cannot read a drive object number in the project (as on a G120C PN offline, see
  `drive_observe`), the comparison is by count only and `basis` says so. A difference is reported, not refused: the
  project may not describe this drive.
- `objects[]`: per online drive object, `parameters` (rows shaped like `drive_observe` rows, with `source`
  `Parameters` or `ReadParameters`), `missing` (names and numbers not found) and `errors`. `truncated` when `maxItems`
  (default 500) ended the read.
- `cleanup`: the go-offline step and its state; `projectModifiedAfter` says whether going online changed the project
  in memory (nothing is saved).

## Bench qualification

Needs a physical drive. Each of these is unobserved: which item carries `OnlineProvider` and
`OnlineDriveObjectContainer` on a G120, S120, S210 and G220; whether `OnlineDriveObjects` lists drive objects whose
numbers the project cannot read; the time an online parameter scan by number takes; TLS on drives with firmware that
offers it; a drive with UMAC enabled (expected: `PhysicalAuthenticationRequired`); and that going offline always
completes. Record the evidence in the [TODO](../TODO.md#online-access-to-real-plcs-and-drives-9-december).
