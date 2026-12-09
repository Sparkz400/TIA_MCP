# Online access to real PLCs

**Status: implemented, not qualified.** No physical PLC was available when these tools were written, so every result
must be checked in the TIA Portal until bench evidence exists ([TODO](../TODO.md#user-feedback-on-v090-14-november)).

## Scope

Since 9 December 2026 going online, uploading from and downloading to real PLCs is in this project's scope (maintainer
decision; before, the project kept physical download, upload and going online out of the MCP and limited these tools to
a bench). What changes a running machine does so at once and cannot be undone from a project checkpoint: a download
replaces the PLC's program and can stop it. Whoever starts the Host with the option below is responsible for the
machines it can reach and confirms a safe state before each call that changes one.

## Gates

- **Host option `--physical-plc-online`, off by default.** Without it the Host neither registers the tools nor sends
  their operations to the worker: the Host-side gate (`PhysicalOnlineGate`) is the outermost layer of the engineering
  bridge, so MCP tools, `routine_run` and `TiaMcp.Host.exe --routine` are refused alike (`PhysicalOnlineDisabled`), and
  the tool wrappers check it too. With it, the tools appear in the `physical`
  [tool group](mcp-surface.md#tool-groups---toolsets) and the Host passes the same flag to the V21 worker, which refuses
  the operations without it.
- **Worker-owned instance only.** The operations run only in a TIA started with `tia_start`; a user-owned TIA is never
  taken online.
- Real SINAMICS drives have their own option, `--physical-drive-online`, and tools: [real drives](physical-drive-online.md).

| Tool | What it does | Writes to the PLC |
| --- | --- | --- |
| `plc_physical_targets` | Lists connection modes, PG/PC interfaces (with `isPlcsim`), target interfaces and the IPv4 addresses the project configures for the CPU | No; nothing goes online |
| `plc_physical_online_compare` | Goes online, runs `PlcSoftware.CompareToOnline`, goes offline | No |
| `plc_physical_station_upload` | Uploads the station into a new project under the uploads artifacts, in an empty owned instance | No |
| `plc_physical_download` | Downloads software (changes or all; optionally hardware) | **Yes** |

Online compare, station upload and download use the Host's long deadline (`--long-timeout-seconds`, default 900 s): a
download ends with the PLC, and a Host timeout would leave its outcome unknown while the worker carries on.

## Guards

These stay in force with the option on; they are not the scope boundary that was removed.

- **Explicit target identity.** Every call names its route and the PLC's expected address; a download also names the
  PLC (`expectedPlcName`).
- **Per-call acknowledgement.** A download needs `acknowledgeLiveTarget: true`, a stop `acknowledgeStop`, a data block
  reinitialization `acknowledgeReinitialize` as well. Nothing is inferred from an earlier call.
- **No logins or passwords.** They are never answered; a credential reaches the worker only through the
  [local credential commands](protected-credentials.md), and no such route exists yet for real PLCs.
- **Worker-owned TIA only**, and **PLCSIM interfaces refused**: simulated PLCs keep their own, ownership-checked tools.
- **No force, CPU mode control or memory reset.**

## Route

Every call names its route: `pcInterface` and `pcInterfaceNumber` and, when there are several, `targetInterface`, as
`plc_physical_targets` lists them, plus `mode` (default `PN/IE`) and `expectedAddress`. TIA connects to the address the
project configures; `expectedAddress` must be one of those addresses, so a typo or a project for another machine stops
before anything goes online (`TargetMismatch`). PLCSIM interfaces are refused (`PhysicalRouteIsSimulator`).

## Authentication

- Logins and passwords are never answered (`PhysicalAuthenticationRequired`). A PLC with access protection, or a
  download that needs the configuration password, has to be handled in the TIA Portal.
- TLS: a certificate is trusted only when exactly one is offered and its SHA-256 equals `trustedCertificateSha256`.
  Otherwise the call fails with `PhysicalTlsUntrusted` and reports the offered public certificate under
  `onlineChallenges`; check it against the PLC out of band before passing its hash.
- When a call fails after it started to connect and TIA raised no online challenge at all, the failure says so
  (`failure.onlineChallengeRaised: false` with a note): see the open TLS finding below.

## Download

`plc_physical_download` needs `acknowledgeLiveTarget: true` and `expectedPlcName` equal to the selected PLC, and refuses
an unsaved project. TIA's questions are answered only from explicit acknowledgements
(`src/TiaMcp.Openness.V21/PhysicalDownloadRules.cs`):

| TIA asks | Answer |
| --- | --- |
| Consistent blocks, alarm text libraries | Consistent download |
| User management | Keep the online data |
| Reinitialize data blocks or keep actual values | Keep actual values, unless `acknowledgeReinitialize` and `acknowledgeStop` |
| Reinitialize data blocks (no alternative) | Only with `acknowledgeReinitialize` and `acknowledgeStop`; otherwise declined, nothing loaded |
| Stop modules | Only with `acknowledgeStop`; otherwise stop |
| Start modules | Start with `startAfterDownload`, otherwise no action |
| Configuration password, anything else | Stop the download |

A failed download can leave the PLC with a partial program; the result says so. The operating state after a download
is not observed by this route.

## Open findings

- **TLS challenge not raised (20 November field report, open).** A user's own physical download through Openness
  failed after the TLS handshake without TIA raising `TlsVerificationConfiguration`, while the TIA Portal editor asked
  for the certificate. If that reproduces, `trustedCertificateSha256` cannot take effect on such a CPU. Not reproduced
  on an owned PLC; the failure now reports when no challenge was raised
  ([TODO](../TODO.md#field-findings-from-a-physical-download-20-november)).
- **Unacknowledged stop (open).** Without `acknowledgeStop`, a `StopModules` question is refused by an exception from
  the worker's callback, which on PLCSIM disposed the Openness Portal for `DataBlockReinitialization`; its
  `StopModulesSelections.NoAction` answer is unobserved. If calls fail after such a refusal, start a fresh instance with
  `tia_start`.

## Not covered

Forcing, CPU mode control (RUN/STOP without a download), memory reset, logins and protected PLCs, gateways and routing
across subnets, and qualification on any physical PLC. Recording real-hardware evidence is open in the
[TODO](../TODO.md).
