# Local and VM deployment

Current deployment/reliability work and its exact evidence are tracked in [deployment-reliability-status.md](../verification/deployment-reliability-status.md). New releases use isolated source builds and write `<bundle>.mcp.json` beside the immutable bundle; regenerate that external configuration after relocation. The detailed launch/verification procedure is in [remote-qualification.md](remote-qualification.md).

Run `scripts/Package.ps1` to produce a versioned bundle and ZIP under `%LOCALAPPDATA%\TiaMcp\releases` (`artifacts/releases` of the checkout with `-Offline`; `-OutputRoot <folder>` chooses another folder, see [where bundles are written](#where-bundles-are-written)), named `tia-mcp-v21-<version>_<UTC time>_<id>` (`tia-mcp-offline-…` with `-Offline`); `<version>` is the product version from `Directory.Build.props`, which `manifest.json` records as `productVersion` and `Verify-TiaMcpBundle.ps1` checks against the bundled Host. `<id>` is random, not a commit: the manifest records the commit the isolated build copied as `sourceCommit`, with `sourceTreeDirty` true when the working tree had changes beside it (both null without git), and `host_build_identity` reports them. It contains the MCP host, isolated engineering/simulator workers, launcher, configuration generator, dependency license notices and SHA-256 manifest. Siemens binaries and licenses are excluded. Copy or extract the entire bundle to the Windows machine running TIA V21.

That full bundle requires the Siemens SDK build environment. On a workstation
with no Siemens products, use the [Host-only build and offline workflows](../../README.md#working-without-any-siemens-installation).
The portable package below is separate from full-bundle installation and rollback.

The destination needs .NET 10 Runtime (ASP.NET Core shared framework, used by the host), .NET Framework 4.8, licensed TIA V21 with Openness, and the engineering user's effective Openness membership. PLCSIM Advanced V8 and its runtime license are needed for simulator tools. Run `scripts/Probe-Environment.ps1` on that machine. After extraction to the final path, run the elevated `scripts/Setup-TiaMcp.ps1` with the approved worker SHA-256, external artifact directory and fresh configuration/registration-report paths. This integrates application registration with configuration generation; use the same explicit setup step after approved updates or relocation. See [setup and registration](openness-application-registration.md#setup-and-approved-updates). Ordinary Host startup performs a read-only registration check; `scripts/Start-TiaMcp.ps1 -CheckOpennessRegistration` prints it without starting workers. Use `scripts/Start-TiaMcp.ps1 -Diagnose` to verify native discovery under the actual user token.

Start qualification by listing the exact package's tools and querying `feature_catalog`, which can be read without starting native workers. Tool counts vary with package version, explicit qualification gates and the `-Toolsets` launcher value; use the actual inventory instead of historical counts. `New-McpConfiguration.ps1 -Toolsets core,simulation` limits the advertised tools for clients with tool limits ([groups](../reference/mcp-surface.md#tool-groups---toolsets)). Then use `object_resolve` and `target_capabilities` inside the destination's TIA session. The catalog's recorded evidence remains tied to its tested environment; moving a package does not qualify a different CPU, firmware or installed option automatically.

`<bundle>.mcp.json` is the external MCP stdio configuration for the generated bundle location. Keep it outside the immutable bundle and regenerate it after moving the bundle. The configuration-only command below does not register a worker; use setup above when registration also needs updating:

```powershell
.\scripts\New-McpConfiguration.ps1 -BundlePath 'C:\TiaMcp' -StrictBundle |
    Set-Content -LiteralPath 'C:\TiaMcp.mcp.json' -Encoding UTF8
```

For a Windows VM or another engineering PC, keep both workers and TIA on that machine. Use an existing authenticated OpenSSH connection to transport MCP stdio:

```powershell
.\scripts\New-McpConfiguration.ps1 -BundlePath 'C:\TiaMcp' -SshHost 'engineering-vm'
```

The generated client command uses `ssh.exe -T`, batch authentication and strict host-key verification. Configure the host alias, accepted host key and key-based login through the ordinary OpenSSH setup first. The generator does not install SSH, modify firewall rules, distribute credentials, or change the MCP client's settings. Paths and projects resolve on the remote TIA machine. Retrieve exports with `artifact_read` in bounded base64 chunks and verify the returned SHA-256 after reassembly.

Keep project paths short: TIA enforces a 143-character project-directory limit. The configuration generator and launcher accept `-ArtifactsDirectory 'C:\TiaMcpData'` to separate project/checkpoint storage from a deeply nested bundle. The generated checkout-local configuration uses the repository's existing artifact directory. After moving a bundle, regenerate paths for its new machine. `-TiaApiDirectory` and `-SimulatorApiDirectory` on the launcher handle non-default installations; the simulation override is forwarded to both workers.

An SSH login can run in a different Windows session from the graphical engineering desktop. TIA discovery and Openness authorization must be verified in that session; use a worker-owned headless instance there when cross-session attachment is unavailable. Siemens access dialogs may require an initial interactive authorization. A VM deployment is only verified after discovery, isolated project creation/compile and simulator tests pass inside that VM. Local packaging tests alone do not establish that result.

Existing VM proof is accepted for this continuation; repeating it is not a delivery gate. Other destination-specific evidence can be collected with the [conformance runner](conformance-fixtures.md). The qualification helpers use only the standard library; the tests under `scripts/` need `pip install -r scripts/requirements-test.txt` (jsonschema, referencing, psutil, PyYAML). Current file-hashing qualification helpers require Python 3.11 or newer. `run_conformance.py` defaults to a dry run; `--live --phase engineering` explicitly starts a new owned scratch project.

After installing PLCSIM Advanced V8.0 Update 1 (file version `80.0.299.0`), the required Windows restart is confirmed at 11:08:12 Europe/Berlin on 8 October 2026, after installer completion at 09:07 (`artifacts/runtime-proof-20261008/restart-evidence.json`). The post-restart empty CPU reached STOP with `PowerOn: OK` and successful cleanup (`empty-cpu-startup.json` in that directory). The unchanged protected program still returned `SimulationConfigurationPasswordRequired` / `WarningPasswordForProtectionError` after successful card generation (`protected-program-unchanged.json`). That unchanged run did not reach RUN, typed reads/writes or the eight assertions. The opt-in generated-credential provisioning operation is built under that directory's `build`. Earlier attempts retained runtime/TIA address mismatch evidence and a separate TIA startup authorization timeout. The corrected target-interface route reached `SetPlcMasterSecret` in attempt nine, but the call threw and target acceptance is unknown. Attempt ten failed earlier at `GoOnline`. Attempt eleven crashed the engineering worker with access violation `c0000005` (`protected-program-provisioned-11.json`, `attempt11-application-events.json`); its zero-byte helper report leaves the last native phase unknown. Simulator release passed, while detach recorded `BridgeFaulted`; exit of the exact owned TIA process was separately verified. Attempt twelve verified empty startup and restoration of the unchanged original card, then stopped at `TlsVerificationConfiguration` before opening or submitting the credential (`protected-program-provisioned-12.json`). Helper online disconnect/handler removal failed with `EngineeringObjectDisposedException`, while CPU OFF/card restoration and caller release/detach passed with host exit 0. Protection remains enabled. The nine-family runtime corpus remains gated on the protected baseline passing all eight assertions. Package startup, memory-card generation or pure simulator tests do not establish RUN/read/write/scenario execution.

Attempts thirteen and fourteen then explicitly rejected TLS with `certificate not matching`, before the credential was opened or submitted; helper Offline/OFF/card restoration and caller release/detach all passed with host exit 0. Different fresh-CPU certificate fingerprints prevent reuse of a static pin. After the user authorized first-use trust scoped to each owned empty CPU, attempt fifteen passed credential provisioning and restored-card verification, then protected RUN, typed read/write/readback and all eight baseline assertions. Offline/OFF cleanup, owned release/detach and host exit 0 passed (`protected-program-provisioned-15.json`, `evidence-snapshot-20261008T111753556081Z.json`). This qualifies the recorded local build and satisfies the baseline gate; the nine-family runtime corpus remains pending.

The saved-program validator accepts `--host`, `--worker` and `--sim-worker` to select an isolated build, plus `--provision-runtime-credential` to explicitly attempt generated scratch credential provisioning. The block runner accepts the same provisioning flag only with `--live`; both native block modes require an explicit engineering worker, and live mode also requires the simulator worker. Optional `--trust-owned-empty-cpu-certificate` requires provisioning and explicit first-use authorization. Its default is false; the worker pins only the certificate observed within that attempt after owned-target and validity-date checks. Caller-authorized trust does not independently authenticate certificate identity. See [runtime reproduction](simulation.md#reproduction-and-offline-checks) and [block testing](block-testing.md).

The bundle includes the fixture catalog, conformance scripts and contracts. `smoke_package.py --bundle <path> --report <fresh-report>` verifies its manifest and ZIP, then checks its external configuration and launcher using read-only tools. Use `--configuration <path>` for an explicitly relocated configuration. When running bundled fixtures, select the packaged executable explicitly because the runner's default host path targets a development checkout:

```powershell
python .\scripts\generate_conformance.py
python .\scripts\run_conformance.py --live --phase engineering --host 'C:\TiaMcp\host\TiaMcp.Host.exe'
```

Keep each run's reports, exact manifest snapshots and referenced native checkpoints together. The v0.3 package smoke report is `artifacts/package-smoke-v03.json`; the earlier `artifacts/package-smoke.json` remains historical v0.2 evidence.

Every MCP client connection owns separate workers and session state. Do not point concurrent editing clients at the same project. Bridge interruptions have uncertain outcomes and are never replayed automatically; inspect the change journal and TIA state before resuming.

## Where bundles are written

`Package.ps1` writes the bundle, its `.zip`, `.zip.sha256` and `.mcp.json` into one folder. An engineering bundle
goes to `%LOCALAPPDATA%\TiaMcp\releases` by default, next to the `%LOCALAPPDATA%\TiaMcp\artifacts` that
`Start-TiaMcp.ps1` uses; a portable bundle (`-Offline`) stays in the checkout's `artifacts/releases`, where CI and the
release workflow collect it. `-OutputRoot <folder>` overrides both; a relative path is taken from the current
PowerShell location.

The engineering bundle is kept out of the checkout because of Windows integrity levels. Sandboxed tools can give
their working folder an explicit Low mandatory label (`icacls <checkout>` shows `Mandatory Label\Low Mandatory
Level:(OI)(CI)(NW)`), and files created below it inherit that label. Windows starts an executable that carries a
Low label at Low integrity, so a Host and worker from such a bundle run at Low. TIA Portal runs at Medium, and from
Low the Openness `TiaPortal.GetProcesses()` returns no process: `tia_discover` lists no TIA Portal although one is
running, while the same worker started at Medium lists it.

A file keeps the label it inherited until inheritance is reapplied. Moving an existing bundle within the same drive
keeps the Low label (a copy or an extracted ZIP takes the destination's), so package again or extract the ZIP at the
destination instead of moving a bundle out of the checkout. Every new location
needs the elevated `Setup-TiaMcp.ps1` again, because the Openness registration names the worker's path
([setup and approved updates](openness-application-registration.md#setup-and-approved-updates)), and a client
configuration that points at the new bundle.

## Host options

`TiaMcp.Host.exe` accepts these options ([`HostOptions.cs`](../../src/TiaMcp.Host/HostOptions.cs)); an unknown option or a missing value stops startup. The last column names the parameter of `scripts/Start-TiaMcp.ps1` and `scripts/New-McpConfiguration.ps1` that sets it.

| Option | Default | Effect | Launcher parameter |
| --- | --- | --- | --- |
| `--worker <exe>` | Bundle: `workers/openness/TiaMcp.Openness.V21.exe`; checkout: the worker's Debug `net48` build | Engineering (TIA Openness V21) worker | Set from the bundle |
| `--tia-version <19\|21>` | `21` | `19` runs the read-only [TIA V19 adapter](../reference/tia-v19-adapter.md): the default worker becomes `TiaMcp.Openness.V19.exe` (checkout: its Debug `net48` build; release bundles do not contain it yet), only the base tools and the twelve V19 read tools are advertised and no prompts. Not with qualification modes, `--addin-handoff` or the library apply options; once | None |
| `--sim-worker <exe>` | Bundle: `workers/simulator/TiaMcp.Simulator.V8.exe`; checkout: the worker's Debug `net48` build | PLCSIM Advanced V8 worker | Set from the bundle |
| `--artifacts <dir>` | `artifacts` below the checkout or bundle root | Artifact store: projects, checkpoints, uploads, reports and journals | `-ArtifactsDirectory` |
| `--api-dir <dir>` | The V21 PublicAPI path Siemens registers, else the setup default below `C:\Program Files` | TIA Openness PublicAPI directory for the engineering worker and native translation import | `-TiaApiDirectory` |
| `--sim-api-dir <dir>` | The worker's own lookup | PLCSIM Advanced API directory, forwarded to both workers | `-SimulatorApiDirectory` |
| `--timeout-seconds <n>` | `120` (launcher: `300`) | Deadline of one ordinary native worker call; 5 to 3600 seconds (a decimal is rounded up). Simulator waits must end 5 s before it ([simulation](simulation.md#operations)) | `-TimeoutSeconds` |
| `--long-timeout-seconds <n>` | `900` | Deadline of the long operations: `attach`, `tia_start`, `project_open`, `project_open_copy`, `project_archive`, `plc_online_compare` and the admitted writes `change_apply`, `change_restore`, `project_copy`, `project_upgrade`, `project_retrieve`, `tia_create_scratch`, `simulation_download`, `simulation_provision_scratch_credential` and `plc_station_upload` ([record](../verification/long-deadline-20261208.md)), and the real-PLC operations `plc_physical_online_compare`, `plc_physical_station_upload` and `plc_physical_download`; the larger of this and `--timeout-seconds`; same range. For longer applies raise either option; the launchers pass only `--timeout-seconds` (`-TimeoutSeconds`). A call that outlasts its deadline still ends as `TimeoutOutcomeUnknown` and is never replayed; an admitted write is then settled by the worker's own reply | None |
| `--queue-timeout-seconds <n>` | `--timeout-seconds` | How long a call waits behind a running one before `QueueTimeout`; nothing was sent; same range. Applies to engineering tools too, which queue in the Host before the bridge | None |
| `--toolsets <groups>` | `core` (plus the always-advertised `base`) | Comma-separated [tool groups](../reference/mcp-surface.md#tool-groups---toolsets), or `all` for every tool; once | `-Toolsets` |
| `--enable-safety-changes` | Off | Admits `change_prepare` of the safety writes `safety_import_xml`, `safety_fparameter_set`, `safety_drive_tags`, `safety_fio_status_block_generate`, of the drive Safety Integrated checksum recalculation `drive_safety_checksum_recalculate` ([drives](drives.md#recalculate-safety-integrated-checksums-drive_safety_checksum_recalculate)) and of any payload that carries `safetyAcknowledged` (a safety tag rename or address change, an F-module address change through `hardware_address_set`, and the F-block changes of `graphical_operand_set`, `graphical_network_patch`, `graphical_network_insert`, `call_parameter_set`, `block_import_xml` and `block_delete`, see [editing the safety program](engineering-workflows.md#editing-the-safety-program)); otherwise they are refused with `SafetyChangesDisabled` before the worker is called. It never accepts or signs a safety program. The launcher passes it with `Start-TiaMcp.ps1 -EnableSafetyChanges`, which `Setup-TiaMcp.ps1 -EnableSafetyChanges` and `New-McpConfiguration.ps1 -EnableSafetyChanges` write into the client configuration. V21 only | None |
| `--git-executable <exe>` | None; VCI Git tools refuse with `GitNotConfigured` | Absolute path of an installed Git | `-GitExecutable` |
| `--git-remote <repo>` | None; `vci_push` and `vci_fetch` refuse with `GitRemoteNotConfigured` | The one [Git remote](../reference/vci-host-workflow.md#remote-delivery): an absolute path or `file:///` URL of a bare repository; requires `--git-executable`; once | None |
| `--git-allow-network-remote` | Off | Lets `--git-remote` be a credential-free `https://` URL; no credentials, user names or other transports | None |
| `--ua-client-identity <name>` | None | `default` or a 32-character lowercase hex name of a [protected OPC UA client identity](../reference/opcua-runtime.md#protected-persistent-client-identity); once | `-UaClientIdentity` |
| `--diagnose` | Off | Prints worker information, TIA discovery and read-only Openness registration status as JSON, then exits; no MCP server | `-Diagnose` (`Start-TiaMcp.ps1` only) |
| `--check-openness-registration` | Off | Prints the configured worker's saved-identity check without starting any worker or TIA; exit 0 for a match, 2 otherwise. Not with `--diagnose`, `--addin-handoff` or `--no-native-workers` | `-CheckOpennessRegistration` (`Start-TiaMcp.ps1` only; not with `-InteractiveSession`) |
| `--physical-plc-online` | Off | Registers the `physical` tools (`plc_physical_*`: route listing, online compare, station upload and download to a **real** PLC) and lets the Host and the V21 worker run them; without it the Host refuses these operations before they reach the worker (`PhysicalOnlineDisabled`), also for routines. Unqualified on physical hardware; read [real PLCs](../reference/physical-plc-online.md) first | None |
| `--physical-drive-online` | Off | Registers the `drive_online_*` tools (route listing, online parameter reads and writes, activation, RAM-to-ROM, download and upload of a **real** SINAMICS drive) in the `physical` group and lets the Host and the V21 worker run them; without it the Host refuses these operations before the worker (`PhysicalDriveOnlineDisabled`), also for routines. Separate from `--physical-plc-online`. Unqualified on physical hardware; read [real drives](../reference/physical-drive-online.md) first | None |
| `--enable-non-public-composition` | Off | **Unsupported, experimental.** Registers `drive_advanced_parameters_probe` and admits `drive_observe` `advancedParameters`. Both read offline drive parameters through the `AdvancedParameters` composition, whose name is not in the V21 Openness SDK metadata and may break with any TIA Portal or Startdrive update. Every row is labelled `provenance: nonPublicComposition`, and nothing is written. Without the option the Host refuses these requests before the worker (`NonPublicCompositionDisabled`), also for routines, and so does the worker. V21 only. See [non-public advanced parameters](drives.md#non-public-advanced-parameters-unsupported-experimental) | None |
| `--no-native-workers` | Off; always on in the portable package | Native calls return `NativeWorkersDisabled` without starting a worker | None |
| `--addin-handoff` | Off | Runs the [Add-In selection receiver](../reference/addin-selections.md); not with `--diagnose` | None |
| `--addin-enrollment <file>` | None | Enrollment file written by `scripts/Publish-AddIn.ps1`; requires `--addin-handoff`; once | None |
| `--enable-library-integrate-apply` | On (accepted, no effect) | Combined apply of the verified PLC recipe shapes is the default ([combined apply](plc-library-integration-recipes.md#combined-apply)); other shapes keep refusing | None |
| `--disable-library-integrate-apply` | Off | Turns combined apply off: `change_apply` refuses every PLC `library_integrate` recipe with `PlcIntegrationNotQualified`; not with `--enable-library-integrate-apply` | None |
| `--enable-fingerprint-reuse` | Off | Lets the V21 worker reuse its last project-wide change-fingerprint read while TIA reports the project in the same saved state ([fingerprint reuse](engineering-workflows.md#fingerprint-reuse-between-changes)). Off by default because edits made by hand in the TIA user interface are not verified to change that state; not with `--tia-version 19` | None |
| `--enable-session-archive` | Off | The V21 worker writes the full recovery archive (`before.zap21`) only for the first change on a project in a worker session. Later changes reuse it while the project stays exactly as the previous change saved it: same `IsModified` and `LastModified`, same TIA process. `change_restore` of the newest change then rolls back the whole chain ([one archive per session](engineering-workflows.md#one-recovery-archive-per-session)). `Start-TiaMcp.ps1 -EnableSessionArchive` passes it; not with `--tia-version 19` | None |
| `--enable-xref-reference-filter` | Off | `xref_query` with `memberPath` asks TIA only for the sources that have references (`CrossReferenceFilter.ObjectsWithReferences`) instead of every member of the target. A walk that meets no source of the member is repeated over every object, so an unused member and a misspelled one are told apart as before (`memberNotSeen`); `completeness.nativeFilter` names the filter that answered. Not qualified natively yet ([timing note](../verification/xref-speed-20261215.md)); not with `--tia-version 19` | None |
| `--change-archive-retention-days N` | Off | At Host start, in the background, deletes the recovery archive (`before.zap21`, often about 100 MB) of every change whose journal says `applied` and was last updated more than N days ago (1..3650). Prepared, failed, `recovery_required` and restored changes keep theirs. The journal stays; `archive-pruned.json` beside it records the deleted file, and `change_restore` can no longer use it. `Start-TiaMcp.ps1 -ChangeArchiveRetentionDays N` passes it | None |
| `--library-limits-file <json>` | Built-in limits | Library package intake limits, a JSON object of at most 64 KiB ([storage policy](library-management.md#storage-policy-and-errors)) | None |

`Start-TiaMcp.ps1` passes `--enable-fingerprint-reuse` with `-EnableFingerprintReuse` and `--change-archive-retention-days` with `-ChangeArchiveRetentionDays` (since 7 December 2026), and `--enable-session-archive` with `-EnableSessionArchive`. Neither launcher script passes `--enable-xref-reference-filter`, `--addin-handoff`, `--addin-enrollment`, `--enable-library-integrate-apply`, `--disable-library-integrate-apply`, `--library-limits-file`, `--git-remote` or `--git-allow-network-remote`; `Start-TiaMcp.ps1` adds `--no-native-workers` only automatically for offline bundles. The generated configuration runs `Start-TiaMcp.ps1`, so extra `args` do not reach the Host either. To use these options, point the MCP client at `TiaMcp.Host.exe` directly, with an explicit `--artifacts` directory.

Qualification-only options register gated test tools and interruption points for the native runners. They stay out of the normal feature advertisement, are refused together with `--no-native-workers`, and are not for production use:

| Option | Constraint |
| --- | --- |
| `--component-qualification` | Registers the component qualification tools and is passed to the engineering worker |
| `--watch-qualification <point>` | Requires `--component-qualification`; one watch-table interruption point such as `save.after` or `host.watch_apply_native`, or the `project_upgrade` Host points `host.project_upgrade.beforeDispatch` and `host.project_upgrade` (before and after its native dispatch); adds the watch authoring qualification tools |
| `--runtime-qualification <point>` | Requires `--component-qualification`; `ua.write.afterSend` or `web.write.afterSend` ends the Host right after a runtime write is sent |
| `--testsuite-scope-probe` | Its own sequential Host |
| `--testsuite-qualification` | Its own sequential Host; only in builds with the `TESTSUITE_QUALIFICATION` constant |
| `--translation-qualification` | Its own sequential Host |
| `--safety-fparameter-discovery` | Only in Host and worker builds with `-p:SafetyFParameterDiscovery=true` (never packaged); `safety_fparameter_set` also writes declared-writable F-parameters outside the [qualified allowlist](engineering-workflows.md#f-parameter-allowlist), for `scripts/probe_safety_fparameters.py` |
| `--hmi-text-list-qualification <profile>` | Its own sequential Host; `unified-comfort` or `unified-pc`. The worker admits change kind `hmi_text_list_import` for that profile only in a project it created or retrieved itself; production admits only profiles whose native qualification passed |
| `--hmi-change-qualification <profile>` | Its own sequential Host, not with `--hmi-text-list-qualification`; `classic-comfort`, `classic-rt-advanced`, `classic-basic`, `unified-comfort` or `unified-pc`. The worker admits change kind `hmi_classic_import` (`classic-comfort`, `classic-rt-advanced`, `classic-basic`), `hmi_external_tag_create`, `hmi_screen_create`, `hmi_dynamization_create` or `hmi_event_handler_create` (`unified-comfort`, `unified-pc`) for that profile only in a project it created or retrieved itself; production already admits these qualified profiles, so the flag only matters for qualification runs |

### Choosing the Openness API directory

`--api-dir` and `--tia-version` must name an API directory of the family the worker is built against: the V21 worker compiles against the modular V21 API (`Siemens.Engineering.Base.dll` and the product assemblies in `PublicAPI\V21\net48`), the V19 worker against the monolithic `Siemens.Engineering.dll`. Since 8 December 2026 the base tool `openness_installations` lists every Openness API Siemens registered on the machine (both registry views), with family, assembly versions and whether the directory is complete, and checks the Host's own configuration (`hostConfiguration`): when `valid` is false, `reasonCode` says why (`ApiDirectoryMissing`, `FamilyMismatch`, `SentinelMissing`, `AssemblyVersionMismatch`, `ApiDirectoryIncomplete`, ...) and `suggestedApiDirectories` names the fitting directories to pass with `--api-dir`. It needs no worker and no TIA, so it also answers with `--no-native-workers` or a worker that fails to start. `host_build_identity` reports the same check as `opennessConfiguration`.

A TIA V20 installation registers PublicAPI 17, 18, 19 and 20 under `Openness\20.0`; the older ones are compatibility APIs of V20 (`compatibilityApi: true`) and are not suggested for `--tia-version 19`, which needs a TIA V19 installation. V21 registers `Openness\21.0\PublicAPI\21.0.0.0\net48` in the 64-bit view only.

As the first argument, `--credential-store` and `--ua-identity-store` run the [protected credential](../reference/protected-credentials.md) and OPC UA identity commands instead of the server. `--session-relay-server` and `--session-relay-client` are internal to `Start-TiaMcp.ps1 -InteractiveSession`. `--routine <file>` runs one [routine](routine.md#command-line) instead of the server. It needs `--open <project.ap21>` (a worker-owned TIA) or `--attach <processId|projectName>`, and takes `--routine-dry-run`, `--no-save`, `--continue-on-failure` and `--routine-json` together with the normal Host options. It prints a JSON summary and exits 0 (completed), 1 (failed) or 2 (invalid routine or arguments).

## Developer checkout route

A release update takes three steps: a new bundle (`Package.ps1`), an elevated `Setup-TiaMcp.ps1` that registers the new worker hash, and a new client configuration. To try a fix on the development machine, let the MCP client start the checkout's own Debug build instead. This route is unpackaged and for development only, never for production.

Once per machine, grant the registration from an elevated PowerShell ([development builds](openness-application-registration.md#development-builds)):

```powershell
.\scripts\Register-DevOpennessWorker.ps1 -Grant
```

After that, every Debug build of `TiaMcp.Openness.V21` writes its own AllowList entry, and TIA does not ask again. Build the checkout and write the client entry:

```powershell
.\scripts\Build.ps1
.\scripts\New-McpConfiguration.ps1 -CheckoutPath 'C:\Dev\repos\TIA_MCP' -Toolsets 'core,hmi,library' -TimeoutSeconds 600
```

The generator writes one stdio server that runs the Host directly, without the bundle launcher:

```json
{
  "mcpServers": {
    "tia-v21": {
      "command": "C:\\Dev\\repos\\TIA_MCP\\src\\TiaMcp.Host\\bin\\Debug\\net10.0-windows\\TiaMcp.Host.exe",
      "args": [
        "--worker", "C:\\Dev\\repos\\TIA_MCP\\src\\TiaMcp.Openness.V21\\bin\\Debug\\net48\\TiaMcp.Openness.V21.exe",
        "--sim-worker", "C:\\Dev\\repos\\TIA_MCP\\src\\TiaMcp.Simulator.V8\\bin\\Debug\\net48\\TiaMcp.Simulator.V8.exe",
        "--artifacts", "C:\\Dev\\repos\\TIA_MCP\\artifacts",
        "--timeout-seconds", "600",
        "--toolsets", "core,hmi,library"
      ]
    }
  }
}
```

Copy that entry into the client's MCP configuration. Other details:

- The worker paths are explicit, so a worktree uses its own build and never the main checkout's.
- `--artifacts` defaults to the checkout's `artifacts` folder, the Host's own default. Pass `-ArtifactsDirectory "$env:LOCALAPPDATA\TiaMcp\artifacts"`, the release launcher's default, to keep reading the release Host's change journals and to keep project paths short.
- `-TiaApiDirectory`, `-SimulatorApiDirectory`, `-GitExecutable` and `-UaClientIdentity` become the matching Host options ([Host options](#host-options)).
- The server keeps the name `tia-v21`, so tool names and client permission rules stay the same. `-ServerName 'tia-v21-dev'` keeps a release server beside it.
- Set the client's tool timeout above `--timeout-seconds`, and above `--long-timeout-seconds` (default 900) for the long operations, `change_apply` among them, unless the client waits on progress notifications ([Host options](#host-options)).
- The generator warns about executables that are not built yet.

To rebuild:

1. Stop the server in the client. A running Host and worker lock their executables, so the build cannot replace them.
2. Run `.\scripts\Build.ps1`, or build the changed projects in Debug, for example `dotnet build src\TiaMcp.Openness.V21 -c Debug`.
3. Reconnect the server, then call `host_build_identity`.

In the result, `files[].path` points into the checkout's `bin\Debug` folders and `bundle` is null. `runningMatchesDisk` false means the Host still runs the build it started with; restart it.

Limits of this route:

- No manifest, no `Verify-TiaMcpBundle.ps1` and no recorded source commit. The commit is whatever the checkout holds.
- It runs locally only: no SSH (`-SshHost`), no `-InteractiveSession` and no `-StrictBundle`. Start the Host with `--diagnose` or `--check-openness-registration` directly when needed.
- The `-Grant` lets any process of that user allow its own executable under the worker's name. Do not grant it on shared or production engineering machines.
- A Release worker build is not registered, so only the Debug build fits this route.

## Portable package without Siemens

Build on Windows with PowerShell 7 and the .NET SDK from `global.json`:

```powershell
$bundle = ./scripts/Package.ps1 -Offline
./scripts/Verify-TiaMcpBundle.ps1 -BundlePath $bundle -Strict
```

The isolated source snapshot builds only Host/Core and the portable libraries.
It records exact source/output hashes, writes an adjacent `.zip.sha256` checksum
and emits `bundleKind: offline`. No native
worker or Siemens DLL is packaged. Full engineering packaging remains the default
without `-Offline`; isolated build and package kinds must match.

The destination needs Windows and the .NET 10 ASP.NET Core shared framework of
the published Host's architecture. It does not need a Siemens product, license,
.NET Framework worker runtime or SDK. This is framework-dependent packaging,
not a self-contained installer. Python is needed for validation, not Host startup.

Keep mutable data and machine-specific configuration outside the bundle. After
extracting or moving the entire ZIP, generate configuration for the new path:

```powershell
./scripts/New-McpConfiguration.ps1 -BundlePath 'C:\TiaMcpOffline' `
    -ArtifactsDirectory 'C:\TiaMcpData' -StrictBundle `
    -GitExecutable 'C:\Program Files\Git\cmd\git.exe' |
    Set-Content -LiteralPath 'C:\TiaMcpOffline.mcp.json' -Encoding UTF8
```

Run the generator from the extracted bundle's `scripts` directory or use its
absolute path. Omit `-GitExecutable` when not using VCI; Git is not redistributed.
The generated server key remains `tia-v21` for compatibility. Import the external
configuration into your MCP client; generation does not modify client settings.
Direct Host invocation must also specify an external `--artifacts` directory.

For persistent OPC UA client trust, first [create the protected identity](../reference/opcua-runtime.md#protected-persistent-client-identity) with the packaged Host executable. Pass `-UaClientIdentity <name>` to `New-McpConfiguration.ps1` or `Start-TiaMcp.ps1`; direct Host invocation uses `--ua-client-identity <name>`. For SSH or interactive sessions, create the identity on the execution machine under the account running the Host. Identity keys remain in that account's protected local profile, outside the relocatable bundle and artifact directory; this option never transfers keys or configures server trust.

The portable binary disables native workers at build time. Native calls such as
`tia_discover` and `sim_status` return `NativeWorkersDisabled`; invalid requests may
still fail earlier validation. The full catalog remains visible with its existing
qualification limits. Native diagnosis/qualification flags are rejected, and the
launcher refuses native API overrides and interactive engineering sessions.
`--no-native-workers` enables the same refusal in a regular development Host.
This setting is not a network sandbox: explicit endpoint inventory tools remain
separate. Supplied documents do not prove native compatibility or authenticity.

`third-party/host-packages.json` matches published Host NuGet IDs/versions to
retained notices and their hashes. Shared-framework and external Git dependencies
are identified as separate prerequisites. Hash manifests establish consistency,
not publisher identity. No bit-for-bit reproducible ZIP claim is made: timestamps,
build paths and package IDs vary.

From the source checkout, with the SDK and Python test dependencies installed, run:

```powershell
./scripts/Test-OfflinePackage.ps1
# Or verify an existing portable bundle and its adjacent ZIP:
./scripts/Test-OfflinePackage.ps1 -BundlePath 'C:\TiaMcpOffline'
```

The runner checks deployment guards, exact ZIP inventory/hashes/notices, generated
configuration, native refusal with existing executable paths, clean Host shutdown,
Git upload/commit/restart, Explorer resource delivery and relocation to a fresh
Unicode path. It reuses GRAPH, OPC UA, VCI, translation and saved-review/diagnostic
MCP workflows against the relocated binary. Reports and data stay outside the
immutable package. CI runs this on a Windows runner without Siemens.
See [the validation record](../verification/offline-package-20261016.md) for exact
executed evidence; native compilation/runtime, installer rollback, remote SSH and
desktop client acceptance remain separate.

## Historical Codex connection evidence

The following records describe earlier engineering-workstation connections.
They do not establish the current workstation's installed products, active client
configuration or availability of the referenced ignored artifacts. The present
offline execution environment has no Siemens products installed.

At the time of the retained authentication-guidance validation, the local Codex user configuration included an enabled `tia-v21` stdio server pointing to the verified isolated build under `artifacts/authentication-build/bin/Release`, with the host in `net10.0-windows` and both workers in `net48`. Active clients had locked the normal Debug and Release outputs, so their processes were left running. Only these three executable paths were changed; the artifact path, 300-second host/tool timeouts, 60-second startup timeout and separate `tia-portal` integration were preserved. A fresh Codex client verified **44 tools**, retaining every original 40 and previous 43; `project_index` is a concurrent checkout addition, independent of the authentication-guidance change (`artifacts/client-connection-authentication.json`). Reconnect or restart an existing client to receive the persistent authentication instructions in the MCP handshake and updated tool descriptions (`artifacts/authentication-guidance-validation.json`). The instructions distinguish target-specific user login from the confidential configuration-protection password and direct entry through TIA's authentication UI; they do not add automatic login or raw-credential tool parameters.

On 8 October 2026, a fresh Codex app-server connection returned exactly **40 tools** for the earlier v0.2 `tia-v21` build through `mcpServerStatus/list`. `artifacts/client-connection-validation.json` preserves that historical tool list, schemas and server identity unchanged.

A subsequent fresh Codex app-server connection verified the then-current v0.3 checkout exposed **43 tools**, including all original 40 plus `feature_catalog`, `object_resolve` and `target_capabilities`. The same inventory was verified again after installing PLCSIM Advanced V8.0 Update 1; `artifacts/client-connection-post-update.json` records the names and schemas, original-40 subset comparison, configured executable path and SHA-256, and the historical report's SHA-256. The earlier `artifacts/client-connection-current.json` and original 40-tool report remain unchanged. This verification read the saved configuration without changing it, creating a chat, calling a model, or invoking engineering or simulator tools. It verifies a fresh Codex client connection; hot reload of an already-running desktop chat was not verified. Reconnect an existing client after updating the host and verify its actual tool list.

Codex uses its shared user configuration for MCP servers; see the [official MCP documentation](https://learn.chatgpt.com/docs/extend/mcp?surface=cli). Use `codex mcp get tia-v21` to inspect this entry. Keep the checkout and its built executables at the configured paths, or update the entry when deploying a package elsewhere.
