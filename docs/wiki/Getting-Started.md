There are two ways to run TIA MCP. Pick the one that matches your machine.

## Without Siemens software (portable)

Inspects supplied documents and saved project reviews; it cannot open TIA projects or start simulations.

Requirements: Windows, .NET 10 SDK (or the .NET 10 ASP.NET Core runtime for the packaged build). Git is optional.

```powershell
dotnet build src/TiaMcp.Host/TiaMcp.Host.csproj -c Release --artifacts-path artifacts/host-only
```

Point a stdio MCP client at `artifacts/host-only/bin/TiaMcp.Host/release/TiaMcp.Host.exe` with an absolute path. Add `--artifacts <dir>` for retained uploads and reports, and `--no-native-workers` to refuse Siemens calls.

For OPC UA trust that survives Host restarts, explicitly create a protected client identity and add `--ua-client-identity <name>` to the Host arguments. Setup, public certificate export and rotation are described in the [OPC UA identity workflow](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/opcua-runtime.md#protected-persistent-client-identity). The option needs a Windows user profile; it does not configure server trust or resume sessions.

For a relocatable ZIP, run `./scripts/Package.ps1 -Offline`. It writes the bundle, hashes, notices and an MCP configuration to `artifacts/releases` (or the folder given with `-OutputRoot`); the bundle name and its manifest carry the product version, and the manifest the source commit (`sourceCommit`, `sourceTreeDirty`). See [portable deployment](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/deployment.md#portable-package-without-siemens). Version tags attach the same verified ZIP to a draft GitHub release that the maintainer publishes ([releasing](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/releasing.md)).

## On an engineering workstation

An installed optional API does not establish product/license or native workflow support. The
[3 November workstation inventory](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/verification/release-readiness-20261103.md)
finds CFC/DCC and V19 prerequisites. V19 now has a read-only adapter: build
`src/TiaMcp.Openness.V19` and start a second Host with `--tia-version 19`
([V19 adapter](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/tia-v19-adapter.md)); the CFC/DCC
adapters and qualification remain open.
The qualification-only [TS-Q03 runner](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/verification/testsuite-system-q03-20261103.md)
needs an operator-configured isolated OPC UA fixture and does not enable production system tests.

Requirements:

- Windows with **TIA Portal V21** and **Openness**, configured for your user ([Openness registration](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/openness-application-registration.md))
- **PLCSIM Advanced V8** with a usable license and a supported CPU/firmware, for simulation.
  The default Softbus mode needs no network setup and covers simulation, download, online compare and upload.
  - Only the runtime OPC UA and web tools against PLCSIM (including OPC UA method calls and alarm snapshots) need
    TCP/IP: set PLCSIM *Online Access* to the PLCSIM Virtual Ethernet Adapter with a static address, and create the
    instance with `communicationInterface: "TCPIP"` at `sim_create` ([simulation](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/simulation.md#loading-an-engineering-program)).
    Runtime writes and RUN/STOP also need Windows to route the instance's address through that adapter, so give
    it an address in the instance's subnet and no default gateway ([owned PLCSIM writes](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/physical-runtime-sessions.md#owned-plcsim-writes-and-runstop)).
    An adapter that took a DHCP lease from your network reaches that network; set the static address first.
    Never bridge the PLCSIM virtual switch or adapter to a plant network adapter: the route check cannot detect a
    physical PLC behind such a bridge
  - The mode is machine-wide: while PLCSIM is in TCP/IP mode, Softbus instances refuse power-on, RUN and writes
    (`SoftbusRequired`), and the discovery before `sim_create` needs Softbus, so switch *Online Access* back to
    Softbus for the other simulation work
  - `sim_status` reports `tcpIpReady`, the PLCSIM adapters with their addresses and the exact Control Panel step
    while the mode is wrong. TIA MCP switches the mode only through `sim_network_mode_set`, after you agree to a
    machine-wide change and with no PLCSIM instance registered; the adapter address stays a manual step
- .NET 10 SDK and .NET Framework 4.8 reference assemblies
- PowerShell 7, Python 3.13 and Node.js 24 for the development checks

From the repository root:

```powershell
.\scripts\Probe-Environment.ps1
.\scripts\Build.ps1
.\scripts\Test.ps1 -SkipBuild
```

If the probe reports missing prerequisites, follow [environment diagnostics](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/environment-diagnostics.md).

`./scripts/Package.ps1` (without `-Offline`) writes the engineering bundle to `%LOCALAPPDATA%\TiaMcp\releases`, outside the checkout; `-OutputRoot <folder>` picks another folder. A bundle inside a checkout that a sandboxed tool has labelled Low integrity would start its Host and worker at Low integrity, and from there Openness sees no TIA Portal running at Medium: `tia_discover` lists nothing. Package again (or extract the ZIP) at the new place rather than moving an old bundle: a move on the same drive keeps the Low label. See [where bundles are written](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/deployment.md#where-bundles-are-written).

For an engineering release, extract it to its final location and run `scripts/Setup-TiaMcp.ps1` once with administrator rights, the approved worker hash and fresh external configuration/report paths. Repeat that explicit step after approved updates or relocation. Normal startup only checks registration; `Start-TiaMcp.ps1 -CheckOpennessRegistration` prints the result without starting TIA or a worker. Exact commands and limits are in [Openness setup and registration](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/openness-application-registration.md#setup-and-approved-updates).

Combined library install: on every Host, `change_apply` installs a prepared PLC `library_integrate` plan in one step for the natively qualified shapes only and refuses OB insertion and every other shape. The former opt-in flag `--enable-library-integrate-apply` is still accepted and changes nothing; `--disable-library-integrate-apply` turns combined apply off. See [combined apply](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/plc-library-integration-recipes.md#combined-apply).

Optional TIA Add-In: `./scripts/Publish-AddIn.ps1` builds the companion with the installed Siemens Publisher and writes an enrollment file. Install the package in TIA yourself, then start the Host with `--addin-handoff --addin-enrollment <file>`. Steps and limits are in [Add-In companion](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/addin-selections.md#native-companion-build-publish-and-enroll); one native selection handoff is verified (`local.addin.companion.20261029`).

External Git delivery (`vci_push`, `vci_fetch`) needs `--git-executable` and one `--git-remote <bare repository>`, a local path or `file:///` URL; `--git-allow-network-remote` also admits a credential-free `https://` remote. See [remote delivery](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/vci-host-workflow.md#remote-delivery).

Fingerprint reuse: `--enable-fingerprint-reuse` lets consecutive changes reuse the project-wide fingerprint read while TIA reports the project in the same saved state. It is off by default. Turn it on for field batches on an attached TIA while nobody edits the project by hand; see [fingerprint reuse](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/engineering-workflows.md#fingerprint-reuse-between-changes) for what it relies on and when it should default on.

One recovery archive per session: `--enable-session-archive` writes the full `before.zap21` only for the first change on a project in a worker session. Later changes reuse it while the project stays exactly as the previous change saved it. Restoring the newest change then rolls back the whole chain. It is off by default; see [one archive per session](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/engineering-workflows.md#one-recovery-archive-per-session).

`Start-TiaMcp.ps1` passes `--enable-fingerprint-reuse` with `-EnableFingerprintReuse`, `--enable-session-archive` with `-EnableSessionArchive` and `--change-archive-retention-days` with `-ChangeArchiveRetentionDays` (deletes recovery archives of applied changes older than that many days; off by default). The launcher scripts do not pass `--enable-xref-reference-filter` (`xref_query` `memberPath` reads only referenced sources; off by default, not yet qualified natively; see [Host options](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/deployment.md#host-options)), `--addin-handoff`, `--addin-enrollment`, `--enable-library-integrate-apply`, `--disable-library-integrate-apply`, `--library-limits-file`, `--git-remote`, `--git-allow-network-remote` or `--physical-plc-online` (online access to real PLCs, off by default and unqualified; without it the Host also refuses those operations itself; see [real PLCs](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/physical-plc-online.md)) or `--physical-drive-online` (online access to real drives, likewise; see [real drives](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/physical-drive-online.md)) or `--enable-non-public-composition` (offline drive parameter reads through a composition name the Openness SDK does not document; unsupported and experimental, off by default; see [non-public advanced parameters](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/drives.md#non-public-advanced-parameters-unsupported-experimental)); start the Host directly for those. `Start-TiaMcp.ps1` adds `--no-native-workers` itself, but only for offline bundles. Every option, its default and its range is listed under [Host options](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/deployment.md#host-options). Safety writes (`safety_import_xml`, `safety_fparameter_set`, `safety_drive_tags`, and any change payload with `safetyAcknowledged`: a safety tag rename or an F-block edit) are refused by the Host unless it is started with `--enable-safety-changes` (`Setup-TiaMcp.ps1`, `New-McpConfiguration.ps1` and `Start-TiaMcp.ps1` pass it with `-EnableSafetyChanges`); the `safetyAcknowledged` flag a client sends is not an authorization. If the connection to a worker breaks, the next call starts a fresh worker once the old one has exited (it has to attach and open its project again). To run a [routine](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/routine.md) of ordered change steps from a shell or a scheduler, without an MCP client, use `TiaMcp.Host.exe --routine <file> --open <project.ap21>` (or `--attach <pid|projectName>`) with the usual `--worker` and `--artifacts`. It saves once at the end and exits 0, 1 or 2; see [command line](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/routine.md#command-line). Qualification-only options such as `--hmi-change-qualification`, `--hmi-text-list-qualification` and `--safety-fparameter-discovery` exist for the native qualification runners, not for normal use.

Vendor libraries can have additional CPU, tag-table and product requirements.
Check the [PAL/DMC intake and prerequisite review](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/verification/vendor-intake-review-20261025.md)
before using the retained packages; receipt verification does not qualify native compatibility.

## Connect an MCP client

A release bundle writes its own client configuration (see the engineering release step above). To run a checkout's Debug build as the MCP server, for example while trying a fix, let the generator write the entry:

```powershell
.\scripts\New-McpConfiguration.ps1 -CheckoutPath 'C:\path\to\TIA_MCP' -Toolsets 'core,explorer,simulation'
```

It prints a stdio server that runs the checkout's Debug Host with explicit `--worker`, `--sim-worker`, `--artifacts`, `--timeout-seconds` and `--toolsets` arguments:

```json
{
  "mcpServers": {
    "tia-v21": {
      "command": "C:\\path\\to\\TIA_MCP\\src\\TiaMcp.Host\\bin\\Debug\\net10.0-windows\\TiaMcp.Host.exe",
      "args": ["--worker", "C:\\path\\to\\TIA_MCP\\src\\TiaMcp.Openness.V21\\bin\\Debug\\net48\\TiaMcp.Openness.V21.exe",
               "--sim-worker", "C:\\path\\to\\TIA_MCP\\src\\TiaMcp.Simulator.V8\\bin\\Debug\\net48\\TiaMcp.Simulator.V8.exe",
               "--artifacts", "C:\\path\\to\\TIA_MCP\\artifacts", "--timeout-seconds", "300", "--toolsets", "core,explorer,simulation"]
    }
  }
}
```

Run `scripts\Register-DevOpennessWorker.ps1 -Grant` once, elevated: every Debug worker build then registers itself, so a rebuild needs no new bundle, no `Setup-TiaMcp.ps1` and no new client configuration. Stop the server before rebuilding (it locks its executables), then reconnect and check `host_build_identity`. This route is unpackaged and for development only. Steps and limits are in the [developer checkout route](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/deployment.md#developer-checkout-route).

`--toolsets` chooses which tool [groups](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/mcp-surface.md#tool-groups---toolsets) the Host advertises: name the groups you use (for example add `hmi`, `runtime`, `library`, `watch` or `diagnostics`). Without it the Host advertises only the `base` and `core` groups (sessions, projects, changes and the native reads), which keeps the tool list small (70 tools); `--toolsets all` advertises every tool of a default Host, 306 and roughly 250 KB of tool definitions per session. Tool names changed in 0.9.0; see the [migration table](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/mcp-surface.md#migration-to-090).

Then ask the client: *Use `tia_discover` to list the available TIA Portal sessions.* For a command-line check, run `python .\scripts\smoke_mcp.py`.

After updating a package or rebuilding, ask for `host_build_identity`: it shows which Host and worker files the running Host started with, whether they changed since, and for a package the source commit it was built from (`bundle.sourceCommit`; bundles from before 18 November 2026 record none, and the suffix of a bundle's folder name is random, not a commit). A new build is only in use after the client restarts the Host ([reporting progress](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/engineering-workflows.md#reporting-progress)). If the worker does not start or `host_build_identity` reports `opennessConfiguration.valid: false`, ask for `openness_installations`: it lists the Openness APIs installed on the machine and names the directory to pass with `--api-dir` ([choosing the API directory](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/deployment.md#choosing-the-openness-api-directory)).

Large HMI screen imports can need more than five minutes. Use a longer Host and
client timeout for that workflow (`change_apply` gets the larger of `--long-timeout-seconds` and `--timeout-seconds`, each 5 to 3600; set the client's tool
timeout longer, or let it send a `progressToken` so the Host's progress heartbeats keep it waiting); the [HMI guide](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/hmi-engineering.md#screen-failure-recovery-without-closing-tia)
gives the settings and explains recovery without repeatedly reopening TIA.
`--timeout-seconds` is the deadline of an ordinary call. Long operations get `--long-timeout-seconds` (default 900) instead: starting TIA, opening or archiving a project, attaching behind the Openness dialog, and `change_apply`, `change_restore`, `tia_create_scratch` and the other admitted writes ([Host options](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/deployment.md#host-options)). Set it, or `--timeout-seconds` (the launchers pass only that one, as `-TimeoutSeconds`), above your longest apply. `--queue-timeout-seconds` (default: `--timeout-seconds`) only bounds how long a call waits behind a running one; a call that gave up waiting sent nothing.
If a call is cancelled or times out anyway, TIA finishes it: later calls return
`PreviousOperationRunning` until it does, and then the Host continues without a
restart. An interrupted `change_apply` keeps its project reserved until then and is
settled by the worker's own reply, so the next change needs no
`engineering_admission_reconcile`; that stays for a Host restart or a lost worker
([interrupted calls](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/engineering-workflows.md#prepare-apply-inspect)).

Native HMI qualification uses independently seeded owned fixtures. Classic
Comfort and RT Advanced preparation sets an existing start screen (a new fixture can get one without the editor, see the [start-screen record](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/verification/classic-start-screen-master-copy-20261111.md)); Unified
preparation has separate transfer-security prerequisites. The
[fixture preparation guide](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/hmi-fixture-preparation.md)
describes the operator handoff, saved-state checks and owned-editor cleanup.

The Host advertises only the `base` and `core` tools unless you add groups (`"--toolsets", "core,simulation"`) or `"--toolsets", "all"` to `args`. The server also offers workflow prompts such as `safe_change` and `block_test`. Groups, prompts, resources, completions, logging and progress notifications are described in [MCP surface](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/mcp-surface.md).

## Next steps

- Make your first change with the [engineering workflow](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/engineering-workflows.md).
- Browse a project in the [Project Explorer](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/project-explorer.md).
- Run PLCSIM tests with [simulation](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/simulation.md) and [block testing](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/block-testing.md).
- Ask the server what is supported: `feature_catalog` and `target_capabilities`.

The qualified HMI change kinds admit their documented profiles without a qualification flag: Classic screen/tag-table import and BackColor on Comfort, RT Advanced and Basic, Classic tag-table creation on RT Advanced, and Unified external tags, screens/items, tag dynamizations and script event handlers on Comfort and PC. Exact limits and retained evidence are in [HMI engineering](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/hmi-engineering.md); runtime and visual acceptance remain separate.
