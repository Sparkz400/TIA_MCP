# Open TODO

Reviewed on 3 November: [current workstation prerequisites and reconciled results](verification/release-readiness-20261103.md).
Reconciled with the release matrix (catalog `0.4.189`) and the merges up to PR 328 on 24 November.

This is the one list of open work; checked items stay only where they bound what is still open.
Detailed acceptance criteria live in the backlogs the items link: [library](plans/library-management-todo.md),
[typed LAD/FBD](plans/typed-lad-fbd-todo.md), [HMI](plans/hmi-remaining-work.md) and the
[runtime real-server plan](plans/runtime-real-server-plan.md). An open box there is tracked by the item
here that links it. Current counts are in [STATUS](STATUS.md), dated results in the
[status log](history/status-log.md), and earlier checklists in [history](history/todo-through-20261023.md) and
[closed items moved on 26 November](history/todo-closed-20261126.md).
1.0 needs every box closed except those under [Not a 1.0 gate](#not-a-10-gate);
[release acceptance](plans/release-acceptance.md) says how an obligation is accepted.

## User feedback on v0.9.0 (14 November)

A user ran the `20261112_122441_bb02d6cf` bundle against TIA V21, WinCC Unified PC RT and PLCSIM Advanced V8.0 Upd1.
Each item was checked against the code on 14 November; the cause is noted where it was found. P1 items can lose
data silently and come first.

Kept as they are (the user's "worked well" list): strict `projectCopyId`/`sessionGeneration` and stale-revision checks, the HMI engineering gate with readback, compile/save milestones and checkpoints, typed `hmi_inspect` attributes with per-item `contentSha256`, `project-review.v1` with its content-hash ID, and the simulator tool breadth.

Its 28 closed items are in [closed TODO items](history/todo-closed-20261126.md#user-feedback-on-v090-14-november).

- [ ] **Real-PLC online access, qualification:** `plc_physical_*` (behind `--physical-plc-online`) was built on 14 November without a physical PLC. Qualify targets, online compare, station upload and download (changes and all, with and without stop) on an owned bench PLC, including TLS pinning and the refusals; until then the features stay unverified. Blocker: B05. Matrix rows:
  `plc_physical_targets`, `plc_physical_online_compare`, `plc_physical_station_upload` and `plc_physical_download` (D09,
  8 open cells); the 14 November check covered only their registration behind the flag
  ([record](verification/v090-followups-20261114.md#not-covered)).

## User feedback on v0.9.0 (18 November)

A user ran an installed v0.9.0 engineering bundle packaged on 12 November against a protected scratch CPU on PLCSIM
Advanced V8 and reported where the workflow trapped or misled them. The bundle records no source commit (its folder
suffix is random), so the build is known only by date; each item was checked against main (`1671b2a4`) on 18 November.
The worker changes below are covered by offline tests only.

Kept as they are (the user's "worked well" list): `host_build_identity` with `runningMatchesDisk`, structured error codes, DPAPI credential handling that never returns a secret, the `simulation_download` manifest and hashes, and the `change_prepare`/`change_apply` recovery archive flow.

Its 16 closed items are in [closed TODO items](history/todo-closed-20261126.md#user-feedback-on-v090-18-november).

- [ ] **Native run of the Unified alarm tools:** blocked on 18 November: the Runtime web server certificate on this PC expired on 27 March 2026 (the tools check validity dates) and no runtime project was running. Needed: on a running Unified PC Runtime project with one alarm: binding, credential CLI, connect (UMC language read), active and logged alarms in de-DE, a filter, acknowledge by path, a plain name refused, and a remote host refused for acknowledge. Matrix rows: the six `runtime_unified_*` rows (X13,
  12 open cells), none with a native record.

## Field findings from a physical download (20 November)

A user working against a physical PLC drove TIA Portal V21 through Openness and the editor directly, not
through this server, and reported where they lost time. Nothing here is reproduced on an owned fixture yet, so
these are observations, not Openness gaps; an item moves to the [gap register](reference/openness-gaps.md) only
with evidence from an owned fixture.

- [x] **P1 — Who holds a Portal's Openness access:** a stale download helper attached to a Portal delayed
  `Attach()` by about three minutes per attempt, and nothing named it. Done on 20 November (offline):
  `tia_discover` and `tia_attach` list `attachedSessions`, the other Openness clients of each Portal from the public
  `TiaPortalProcess.AttachedSessions` (process ID, name, path, whether the process still runs, `isActive` while it is
  in a call, attach time, utilization, access level, trust authority). `tia_attach` takes `waitForIdleSeconds`
  (0..60): it waits for other clients to finish their call and otherwise refuses with `OpennessClientBusy`, naming
  them; a failed attach lists them beside TIA's message. Another client is never disconnected and no process is
  ended (`TiaPortalSession.Dispose` would disconnect it; the worker IL guard now refuses any session access
  outside the process boundary). Native run open (below).
- [ ] **P1 — TLS challenge not raised on a physical download:** reported: `DownloadProvider.Download()` to a
  physical CPU completed the TLS handshake, then the connection closed and the download failed without the
  `TlsVerificationConfiguration` callback being raised, while the editor showed its connect prompt for the same
  certificate and then connected. Correct subject alternative names, a certificate chain, an import into the
  local certificate store through `LocalCertificateManager` and the issuing CA in the user's trusted roots made no
  difference. `plc_physical_download` pins the certificate only inside that callback
  (`OpennessSession.PhysicalOnline.cs`), so if this reproduces, `trustedCertificateSha256` cannot take effect on such
  a CPU and the download fails with an empty `onlineChallenges`. The challenge does arrive on PLCSIM (owned
  provisioning). Reproduce on an owned bench PLC as part of the real-PLC online access qualification under the 14 November feedback above (B05); if it holds,
  record it as an Openness gap. Since 9 December (offline only) a physical route that fails after it started to connect
  without any observed online challenge reports `failure.onlineChallengeRaised: false` with a note naming this finding
  (`PhysicalDownloadRules.NoChallengeNote`); the gap stays unregistered until an owned PLC shows it.
- [x] **P2 — Download pre-check as data:** the user read the editor's load preview (each entry, its status,
  message and action) from screenshots, and drove the editor with keyboard shortcuts and synthetic clicks, which
  were unreliable. `plc_physical_download` already returns every pre- and post-download prompt with its type,
  message and selection, and configures the PG/PC interface and address (`PhysicalRoute`), but only from a real
  download; there is no check that stops before anything is loaded. Find out whether the public API can produce the
  pre-download configurations without loading; if not, record the gap. Driving the editor's user interface stays out
  of scope. Metadata check on 24 November (installed V21 public API, `Siemens.Engineering.Base.dll` assembly 21.0.0.0,
  file 2100.0.121.1, read with `System.Reflection.Metadata`, and the 17 XML documentation files of
  `PublicAPI/V21/net48`): `DownloadProvider` has only `Configuration`, `Parent`, three `Download` overloads (to a folder,
  to a device, to a device at an address) and the attribute accessors; no file names a preview, dry-run or
  pre-download check member, and a `DownloadConfiguration` (with its `Message`) reaches the caller only through the
  delegate that `Download` calls. Not registered as an Openness gap yet: throwing from the pre-download delegate, as
  `plc_physical_download` already does for a question it does not answer, may stop the download before anything is
  loaded, and that route is untried. Next: on an owned PLCSIM instance (later the bench PLC, B05), abort from the first
  and from a later pre-download callback and check that nothing was loaded; register the gap if the abort loads
  something or cannot return every pre-download configuration. Runner: `scripts/probe_download_abort.py`
  (standard-access DB, one fresh owned lifecycle per case, because a refused `simulation_download_online` leaves its
  change `recovery_required` and blocks further changes on that project; a control download of the same changes shows
  that the online compare detects a load). Run natively on 26 November ([record](verification/native-runs-20261126.md#download-pre-check-abort)): a
  layout change of the standard-access DB makes TIA raise `DataBlockReinitialization` as the first pre-download
  configuration (before `ConsistentBlocksDownload`). Refusing it by throwing a worker exception from the delegate loaded
  nothing (PLCSIM values, RUN and the watch unchanged) but left the Openness Portal disposed and hid the typed code
  (twice). The documented `DataBlockReinitializationSelections.NoAction` is refused by V21 ("The configuration provided
  is invalid"); that Siemens exception ends the download without loading and leaves the Portal usable. Since then
  `simulation_download_online` and `plc_physical_download` decline a refused `DataBlockReinitialization` that way and
  report the typed refusal (`SimulationDownloadReinitializationRequired`): nothing loaded, the online compare after the
  abort ran, and the control download was detected by the compare. A complete run of all three cases on the fixed
  worker (`artifacts/da6`) gave `noGap` for `first` and `later` and a sensitive control; the probe still reports
  `inconclusive` because TIA asks `DataBlockReinitialization` before any other question, so an abort at a later
  callback cannot be provoked with this change set. Answered: a download is stopped from its first pre-download
  callback before anything is loaded; no Openness gap. Left: `StopModules` (still refused by a worker exception; its
  `NoAction` is unobserved; rechecked 9 December and left unchanged, because the real-PLC path is the one that would
  change and nothing offline shows what `NoAction` does), a fixture whose refused question comes after an answered one,
  and the physical route (B05).
- [x] **Password question refused from the card download's callback disposes the Portal:** found on 26 November
  (`local.followups.native.20261126`): `simulation_download` without `credentialMetadataPath` on a protected scratch CPU is refused correctly
  (`SimulationCredentialRequired`, `ticketState` `spent`), but the worker throws from TIA's `PlcMasterSecretPassword`
  callback, which, as on the online route before its fix, leaves the Openness Portal disposed. `tia_detach` now ends
  such a session (`portalDisposed`), so it no longer blocks `tia_start`. Fixed the same day: without a credential the
  worker now leaves the question unanswered and raises its typed refusal when `Download` returns; natively TIA then ends
  the download with its own exception, the result stays `SimulationCredentialRequired` (`ticketState` `spent`) and the
  session keeps its project (`artifacts/n26/pw1`, the ticket-state stage of `scripts/qualify_followup_checks.py`).
- [x] **P2 — Opening a UMAC-protected project:** the user found that `ProjectComposition.Open(FileInfo, UmacDelegate,
  ProjectOpenMode)` works with `UmacCredentials.Name` and `SetPassword(SecureString)` in the callback. `project_open`
  passed no callback, so it could not open such a project. Done on 20 November (offline): `project_open` takes
  `umacUserName`, `umacUserType` and `umacCredential`, a protected credential bound to the exact project path and
  user; the Host seals the stored password for that one open and the worker answers TIA's callback once, never
  retrying a refused password ([route](reference/protected-credentials.md#project-open-umac-route)). Native run open
  (below).
- [x] **P3 — `set NAME=value && ...` in cmd:** cmd keeps the space before `&&` in the value, so an account name
  passed this way did not match and was reported as deactivated. Noted in the [FAQ](wiki/FAQ.md).
- [x] **Native runs of the 20 November changes:** run on 20 November ([record](verification/feedback-20261120.md)):
  a second Host saw the first Host's worker in `attachedSessions`, `isActive: true` during its scratch creation, and
  `waitForIdleSeconds: 3` refused with `OpennessClientBusy`; a UMAC-protected scratch opened with the stored project
  administrator credential read-write and read-only, a wrong password failed with `UmacLoginFailed` after one login
  request (TIA words it as a deactivated account; the account was not locked), and an unprotected scratch reported
  `loginRequested: false`. What is still open is the box below. Originally planned: `attachedSessions` with a second Openness client attached to a
  Portal, idle and in a long call (does `isActive` hold for the whole call; does a client whose process was killed
  still appear, and with `processRunning: false`?), `waitForIdleSeconds` refusing and then succeeding (the worker IL guard
  already passed on the built worker, offline). A UMAC-protected owned scratch project opened with a project user and with
  a global user, read-only and read-write, a wrong password (`UmacLoginFailed` or `UmacLoginRejected`, exactly one
  login attempt) and an unprotected project with a credential (`loginRequested: false`).
- [ ] **Rest of the 20 November native runs:** split from the box above on 24 November. Not yet run: a global (UMC)
  user and `UmacLoginRejected` for `project_open` (no UMC endpoint here). Run on 26 November (`local.followups.native.20261126`): for
  `attachedSessions` a client whose process has exited, and how long a plain attach waits behind a busy client. Matrix row
  `project_open.umac_login` (X01, 2 open cells) has no catalog evidence: the [record](verification/feedback-20261120.md)
  is a single run of Debug builds, not curated. Its report (`artifacts/s0952`) is in the main checkout, but
  it cannot be curated as it is (checked 25 November): it has no completion flag or tool-call list, so
  `scripts/curate_evidence.py` would record it as failed, the Debug binaries that ran are gone, it holds user-profile
  paths, and it does not cover the global user. Binding needs a rerun. The matrix was not changed.
- [ ] **UMAC-protected retrieve and copy, native run:** `project_retrieve` of an archive of a UMAC-protected
  project failed with `ArchiveRetrieveFailed` after TIA extracted it ("the project is protected"), and a user then
  typed the password into the chat. Done offline on 30 November: `project_retrieve` and `project_copy` take the UMAC
  login (bound to the archive path or the copied project's path), every UMAC refusal carries `credentialGuidance` with
  the binding and the local CLI command, and a call without a login is detected by TIA's callback
  ([route](reference/protected-credentials.md#retrieve-and-copy-umac-route)). Not yet run natively on an owned
  protected scratch: first, that leaving TIA's login request unanswered ends the open or retrieve with an exception
  and keeps the Portal usable (a thrown callback disposed it on the download route), then `project_retrieve` without a login (does TIA call the callback after extracting, how does it
  report a callback that answers nothing, is `extractedProjectPath` set), with the right and a wrong stored login,
  `project_copy` of a project opened with a login (secondary retrieve), `project_open_copy` refusing it, and
  `project_open` without a login now passing a callback (`UmacCredentialRequired` instead of TIA's message; an
  unprotected project must still open unchanged).

## Field findings from a Classic RT Advanced HMI repair (30 November)

An `hmi_compile` on a customer PC station with WinCC RT Advanced and 1,000 pre-existing HMI errors showed two defects,
fixed the same day and covered by offline tests only: compile-only changes listed 500 messages, so the change ended
`recovery_required` and blocked further edits, and the exact HMI resolver refused the station because its IE CP and
its RT application share the station name (CHANGELOG, Fixed).

- [x] **Native check of both fixes:** on the same project after a package update, `hmi_inspect section=tags` resolved
  the target and an `hmi_compile` ended `applied` with all 1,714 rows (`messagesTruncated` false). Owned-fixture
  regression evidence is still missing.
- [x] **Capped Classic HMI compile:** V21 stops an HMI compile at 1,000 errors ("Compiling aborted (errors: 1000;
  warnings: 0)" and an Information row "The number of compiler messages (3345) is greater than the maximum number of
  messages that can be displayed (1000)"). `hmi_classic_screen_edit` now judges such a baseline on counts and reports
  `compile.cappedVerification` (CHANGELOG). Checked natively on a UMAC-protected copy of the field project: two
  unchanged compiles gave identical 1,716-row listings, a forced import failure rolled back verified, and 51 screens
  were edited in batches with the total falling from 3,345 to 1,211. The same edits on the live project ended at
  1,248 (identical through the eighth screen, diverging after), so the total is not a pure function of content.
  Owned-fixture regression evidence is missing.
- [x] **Classic templates and pop-ups:** `hmi_classic_screen_edit` imports them since 30 November 2026 (scope policy v2).
  Checked natively on the UMAC-protected copy: a forced template import failure rolled back verified by content, and 24
  templates and pop-ups (865 references) were edited, taking the HMI from a cut listing to 59 errors. Owned-fixture
  qualification of templates and pop-ups is still missing.
- [ ] **Complete compile warnings (G-012):** change compile results say `warningsComplete: false` because the public
  API compiles changes only. Whether compiling each block through its own `ICompilable` service reports that block's
  warnings is untested; check it on an owned fixture (a block with a known warning, compiled, then compiled again
  unchanged) before offering a per-block warning review. The HMI side of the gap (cached answers, no rebuild-all) is
  not yet part of the G-012 entry.
- [ ] **Compile reporting and the post-import retry, natively:** `compile.listingCut`/`messageTotal`, `cachedAnswer`,
  `compile.baseline` and `compile.findingDelta` and the one retry of a post-import compile that hit "Cannot compile.
  Cannot access the project path." are covered by offline tests only (CHANGELOG). Check on a real Classic HMI that the
  delta's owners name the screens, templates and pop-ups of a real message tree, that a cached `hmi_compile` answer is
  flagged, and the retry path (the path failure cannot be provoked on demand; record it when it recurs).
- [x] **Screen batches over the 4 MiB bridge request:** eight large Classic screens exceeded it ("The bridge request
  exceeds 4 MiB."). Done on 30 November (offline tests only): requests no longer escape `<`, `>`, `"` and non-ASCII
  characters as `\uXXXX` (1.40 to 1.05 times the XML on the field screens), and a batch that still does not fit is
  refused with `ScreenBatchTooLarge` and an ordered split (CHANGELOG, Fixed). Passing members to the worker by file
  reference would lift the limit; not needed while one screen is at most 2 MiB.
- [ ] **Screen apply time, native check:** one field screen change took 150–250 s, about 60 % of it in five full
  captures of 22–35 s each. Since 30 November the admission capture is deferred to the pre-import capture when the
  project has no unsaved edits at its prepared save time (CHANGELOG, Changed). Prove it on an owned Classic RT Advanced
  fixture: an applied change's journal shows `hmiEvidence.admissionContentProof: "deferred-to-pre-import"`, no
  `capture-fingerprint` phase between `prepare-fingerprint` and `checkpoint-save`, and an apply time one capture shorter;
  with unsaved edits at apply it shows `captured-at-admission`; a screen edited and saved in the TIA editor between
  prepare and apply refuses with `StaleRevision` at the stale check (new save time), and one edited without saving
  refuses there too (full capture). The pre-import refusal itself needs an edit TIA does not flag in `IsModified`, which
  an ordinary editor edit cannot produce; it stays covered by unit tests only. Also measure whether `after` and
  `after-save` ever differ: in 40 field applies they never did, nor in 6 more on 7 December; with fingerprint reuse on, `after-save` is now taken from `after` ([7 December](#change-apply-time-on-a-field-project-7-december)).
  On 8 December three field screens imported in two changes took about 55 minutes, 13 s of it in the imports; each
  apply walked the device tree about ten times at 60–70 s per walk, partly in untimed gaps (6 and 12 minutes) and partly
  inside the timed captures and compiles. Done the same day, offline tests only (CHANGELOG,
  Changed): one offline check per mutation lease, HMI target and discovery locations kept for the lease while they
  answer, phases for the Host and worker queues, exclusive access, the admission record and every target lookup, and
  under `--enable-fingerprint-reuse` three reuses (the caller's capture at prepare, the previous final compile as
  baseline, no pre-import capture after a deferred admission and an ungenerated baseline;
  [guide](guides/hmi-engineering.md#reuse-with-fingerprint-reuse-on)). Not measured natively yet: it needs the configured
  RT Advanced fixture of `prepare_hmi_fixture_ui.py`, whose preparation needs a person to save the start screen in the
  TIA editor. Native check to run once on the merged branch, in an owned scratch TIA only:
  - Fixture: the `configured.zap21` of `prepare_hmi_fixture_ui.py --profile classic-rt-advanced` (two regular
    screens, zero compile errors), retrieved into a fresh owned copy as `qualify_hmi_classic_screen.py` does; Host
    started with `--enable-fingerprint-reuse`.
  - Round 1: `hmi_classic_screen_capture`; `change_prepare` (`hmi_classic_screen_edit`, BackColor of the first screen,
    `expectedContentHash` from that capture); `change_apply`. Expected: state `applied`; `hmiEvidence.reuse.beforeCapture.used`
    true with a `capture-before-reused` phase instead of `capture-before`; `phaseTimings` has `host-queue`, `worker-queue`, `admission-exclusive-access`,
    `admission-record`, `admission-offline-check` (`reusedAdmissionProof` false), `dispatch-offline-check` and
    `apply-offline-check` (both true), `resolve-hmi-target` and `resolve-screen-0`; `reuse.baselineCompile.used` false
    (no earlier change in the session); `admissionContentProof` `deferred-to-pre-import`.
  - Round 2: the same three calls for the second screen. Expected: `reuse.baselineCompile.used` true with stage
    `hmi_baseline_compile_reused`; `reuse.preImportCapture.used` true with stage `hmi_pre_import_capture_skipped` and
    `admissionContentProof` `save-state-unchanged-since-prepare`; `hmi_unrelated_content_preserved` and
    `hmi_precise_readback_verified` present; an independent `hmi_classic_screen_capture` equals both candidates.
  - Round 3: capture, then `project_save`, then prepare and apply for the first screen. Expected:
    `reuse.beforeCapture.used` false with a reason and a `capture-before` phase; `reuse.baselineCompile.used` false
    (`project_save` left the project last).
  - Record each `change_apply` time, and the same three rounds on a Host without the option, where no `reuse` field
    appears and every capture and compile runs.
- [x] **`device_inventory` without `devicePath` failed with `InventoryFailure`** ("Inventory input or artifact could not
  be processed") on the same project; `hardware_inspect` with the device path (not its item) answered `HardwareNotFound`.
  Most likely cause, found by reading the code on 30 November (not yet confirmed natively): the IE CP and the RT
  application have one path, and the Host's address aggregation (`ToDictionary` over row paths) threw an
  `ArgumentException` that the tool reports only as `InventoryFailure`. Fixed the same day, offline tests only (CHANGELOG, Fixed and Added): `[n]` suffixes with
  `canonicalPath` for same-named siblings, and device paths in `hardware_inspect`. The native check is the box below.
- [ ] **Native check of the 30 November read fixes** on the field project after a package update, then on an owned
  fixture (a PC station with an IE CP and a WinCC RT Advanced application named after the station, a Classic tag bound
  to a PLC UDT instance, a user constant in a table of another name): `device_inventory` without `devicePath` (rows
  with `[n]` and `coverage.sameNamedSiblings`), `hardware_inspect` with the device path, `software_inspect`
  `include=constants namePrefix=<constant prefix>` (and how much slower a block `namePrefix` without `include` gets, now
  that it reads the tag and constant names of every other table), and `hmi_inspect section=tags` (does `classicTag` carry connection,
  PLC tag, data type, acquisition cycle and the member tree, under the export names `Connection`, `ControllerTag`,
  `DataType`, `AcquisitionCycle`, `AcquisitionTriggerMode` and `AddressAccessMode`? How long do the tag-table exports
  take on a large HMI, given that every page call exports again? Do a few thousand tags stay under the 8 MiB retained
  bound?). Record the owned-fixture reproduction in Openness gap G-011.
- [ ] **Unsaved edits of the user saved by the checkpoint:** the user edited library blocks and constants in the TIA
  editor while changes were applied, and only asking them showed that `checkpointSave` would save those edits too.
  Change results now carry `projectSave.unsavedEditsNotByThisTool`, judged on `IsModified`/`LastModified` against the
  save state this worker session last left ([engineering workflows](guides/engineering-workflows.md#unsaved-edits-that-are-not-this-tools);
  offline tests only). Check natively on an owned fixture: an editor edit (a block, a constant, a library type and a
  screen) sets `IsModified` and gives `true` at prepare and at the checkpoint; an apply with `save: false` gives `null`;
  a save in the editor followed by an edit gives `true`.
- [ ] **Developer worker route, native check:** `New-McpConfiguration.ps1 -CheckoutPath` starts the checkout's Debug
  Host and workers ([developer checkout route](guides/deployment.md#developer-checkout-route); offline tests only).
  Run it once from a client with a granted AllowList: attach, a read and `host_build_identity` before and after a worker
  rebuild.

## Source patches and multi-source changes (30 November)

Two pains from a field repair: changing ten lines of an SCL FC meant exporting its generated source by hand, patching
it in a script and sending the whole text (a stale export could be patched), and related repairs in different block
groups became separate changes, each with its own checkpoint and compile. `source_upsert` now takes a line `patch`
against the block's generated source and `items` of several sources under one checkpoint, compile and rollback
([guide](guides/engineering-workflows.md#patch-a-blocks-source), CHANGELOG). Offline tests only; the worker compiles
natively.

- [ ] **Native check of the patch route** on an owned scratch, in this order:
  1. `block_read format=generatedSource` of an SCL FC and of an STL FC returns `source.sha256` equal to the artifact hash.
  2. Two reads in a row, and a `source_upsert` patch prepared right after a read, give the same hash. This proves that generation is byte-stable, which the base check relies on.
  3. A patch with a wrong hash refuses with `SourcePatchBaseMismatch`, and one with a wrong line with `SourcePatchLineMismatch`, both with the project unchanged.
  4. A ten-line patch applies with compile and save. The `source-refresh-comparison` shows the number and interface unchanged and the body changed.
  5. A patch of an inconsistent SCL FC (an unresolved tag) applies, and its preview reports `backupMatchesBase: true`.
  6. The encoding TIA writes is UTF-8 with or without BOM; a code-page file would refuse with `UnsupportedSourceEncoding`.
  7. A block of a software unit with a namespace regenerates as the same block (`SourceScopeMismatch` otherwise).
- [ ] **Native check of multi-source changes:** in an owned scratch with FCs in two block groups, run one `source_upsert` whose two `items` sit in different groups (one source, one patch), with compile and save.
  - Each item's external source is created (named `TiaMcp_<changeId>_000`, `_001`), generated into its own group and deleted again right after its generation (see the next section).
  - The `source-refresh-comparison` rows carry each item's index.
  - The post-save check passes.
  - `change_restore` restores both blocks.
  - Also check a batch whose item 1 calls an FB that item 0 creates, applied in that order.
- [ ] **Cross-scope source batches** (not built): items in different software units refuse with `ScopeMismatch`. Each unit has its own external-source group and namespace, and the batch shares one scope selector. Lift this only with per-item scope selection and a native run.

## Temporary external sources removed (8 December)

On a field project `source_upsert` and `type_source_upsert` had left their temporary external source
(`TiaMcp_<changeId>`, a batch item `TiaMcp_<changeId>_NNN`) in the PLC's External source files after every apply,
34 in one project, one of them from a type generation that failed on a syntax error. Both kinds now delete it right after
generation, also when generation fails, and record the outcome (readback role `temporary-external-source`, stage
`temporary_source_removed` or `temporary_source_left_in_project`;
[guide](guides/engineering-workflows.md#temporary-external-source), CHANGELOG). Offline tests only.

- [ ] **Native check of the source removal** on an owned scratch project, each with `compile: true` and save:
  1. A `source_upsert` of one SCL FC applies; External source files hold no `TiaMcp_` source afterwards, also after a reopen, and the stage is `temporary_source_removed`.
  2. A two-item `source_upsert` batch: both `TiaMcp_<changeId>_000` and `_001` are gone, with one row per item.
  3. A `type_source_upsert` with a syntax error ends `recovery_required` with TIA's own error, and its source is gone from the project in memory.
  4. A source the user created before the change stays.
  5. The generated blocks and types keep compiling after their source is deleted, and the `source-refresh-comparison` of an unchanged refresh is unchanged.

## Missing library blocks after a compile (30 November)

A PLC compile on a field project reported blocks calling a block that was neither in the project nor in
its project library; it belongs to a vendor global library. `library_locate` (added 30 November,
catalog row `library_locate`, X02/L02) connects such names to the libraries that hold them, read-only.
Offline tests only.

- [ ] **Native check of `library_locate`** on an owned fixture: a PLC whose FB calls a block and declares
  a multi-instance of an FB that exist only in an owned global library (one type with two committed
  versions and an in-work default, one master copy), the same type name in a second library, and one
  HMI faceplate of the same name. Record:
  - the exact English and German UI compiler texts for a missing callee (FC, FB call) and a missing
    multi-instance or PLC data type, and whether `UnresolvedSymbolRules` reads them (`Block` / `Data type`);
  - whether each `unresolvedSymbols[].location` names the calling block (the result's `referencedBy`);
  - that `_portal.GlobalLibraries` lists a library opened in the TIA UI, and that a closed catalog library
    appears under `notSearchedLibraries` without being opened;
  - status, recommended version and ambiguity as the offline rules predict, and that the `nextStep`
    payload prepares (`change_prepare library_instantiate`) with the returned `revision`;
  - the walk time on a large vendor library (thousands of types), against the 50000-entry budget.
- [ ] **Compiler message identity ([G-013](reference/openness-gaps.md#g-013-identify-compiler-messages-and-the-symbol-they-report-without-parsing-ui-text)):**
  check natively whether `CompilerResultMessage.GetAttributeInfos()` exposes a message number or operand
  beyond the public properties; if it does, read names from it instead of the English text.
- [ ] **Namespaces in `library_locate`:** names are compared without namespaces. Compare
  `LibraryType.Namespace` (public in V21) with qualified compiler names once a native compile shows how
  a missing namespaced callee is reported.

## Reference-library sweep (#365, 9 December)

`library_compare_sweep` (catalog row `library_compare_sweep`, X02/L02) compares one reference library
against many project and library files from owned working copies and retains the full report
([guide](guides/library-management.md#sweep-a-reference-library-across-files)); natively qualified on owned
fixtures ([record](verification/library-compare-sweep-20261208.md)).

- [ ] **Inputs not covered natively:** a UMAC-protected project (expected `UmacCredentialRequired`), a
  project locked by another Portal (`ProjectLocked`), a multiuser server project, and a library whose
  products are not installed (`unavailable` type rows). Check each on an owned fixture.
- [ ] **Scale:** time and memory of a sweep over 100 real-size projects; whether a per-input worker
  restart is needed to keep the Portal's memory bounded.
- [ ] **Content comparison of master copies:** only content descriptions (type and name) and creation
  dates are compared; a content diff would need an export of each master copy.

## Project estate inventory (#366, 9 December)

`project_estate_inventory` (catalog row `project_estate_inventory`, X01/X10/D10) inventories devices, drives and
network identity across many project files from owned working copies and retains the full report
([guide](guides/drives.md#survey-drives-across-many-projects-project_estate_inventory)); natively qualified on owned
fixtures ([record](verification/project-estate-inventory-20261208.md)).

- [ ] **UMAC credential references:** a protected project is a `UmacCredentialRequired` failure row; no credential is
  ever answered. Accepting a credential reference (as `project_open.umac_login` does) per run needs a design for which
  credential applies to which project and how its use is recorded without logging it.
- [ ] **Inputs not covered natively:** a UMAC-protected project, a project locked by another Portal (`ProjectLocked`),
  a multiuser server project, a project without Startdrive installed (`DrivesUnavailable`), S120 and S220 drives.
- [ ] **`device_inventory` and unlisted attributes:** a G120C PN head item answers `OrderNumber` and `FirmwareVersion`
  by name but does not list them in `GetAttributeInfos`, so `device_inventory` reports them `notExposed`; the estate
  reads them by name. Decide whether `device_inventory` should do the same.
- [ ] **Scale:** time and memory over 100 real-size projects; whether a per-project worker restart is needed.

## F-block number ranges (30 November)

A rebuild of a field PLC warned that 105 standard blocks (a vendor library's FBs/FCs and some instance
DBs) lie in the number range reserved for the safety program. The tools could list every block number
(`software_inspect include=blocks`) but not the reserved range itself.

- [x] **Read the reserved F-block ranges:** `safety_inspect` lists the scalar `SafetySettings` attributes
  only. V21's public API also has `SafetySettings.AssignmentOfBlockNumbers` with `FromFB`/`ToFB`,
  `FromFC`/`ToFC`, `FromDB`/`ToDB` and `ManagementMode` (installed `PublicAPI/V21/net48/Siemens.Engineering.Safety.xml`),
  so this is not an Openness gap. Read it, and report the standard blocks whose numbers fall inside
  (the compiler's "reserved for the safety program" warning). Writing the range stays out of scope: it is a
  safety setting. Done on 1 December, offline only: `safety_inspect` always reports `blockNumberAssignment`,
  and `includeBlocks: true` lists `standardBlocksInSafetyRanges` ([guide](guides/engineering-workflows.md#editing-the-safety-program));
  the native check is in [safety program editing](#safety-program-editing-1-december).

## Safety program editing (1 December)

A rebuild of a field F-CPU warned that an F-block was not used in the safety program, that a global F-I/O
status block might no longer match the changed F-I/O configuration, and that standard blocks lay in the
safety number range. The F-block route of the ordinary block kinds, the safety program login through a
credential reference, the delete of an unused F-block, the F-block listing of `safety_inspect` and the
review record were built offline on 1 December
([guide](guides/engineering-workflows.md#editing-the-safety-program)); the worker never sets or revokes a
safety password or writes a safety setting (`WorkerSafetyGuard.VerifyNoSafetyWeakening`). None of it has run
natively. Native checks on an owned F-CPU fixture (for example CPU 1511F-1 PN with ET 200SP F-DI, a main
safety block with two F-FBD networks, one F-FB with an instance F-DB called from it, one F-FC called by nothing,
and a standard FB numbered inside the FB range):

- [ ] **Reserved ranges:** `safety_inspect includeBlocks` reads `ManagementMode` and the six bounds in both
  `FixedRange` and `FSystemManaged` mode, and lists the standard FB inside the range; record what the bounds
  hold in `FSystemManaged` mode.
- [ ] **F-block usage:** `fBlockUsage` classifies the main safety block and its instance DB as `runtimeGroup`,
  the called F-FB and its instance F-DB as `calledFromSafetyProgram`, and the uncalled F-FC as `notReferenced`;
  check that each F-block's own cross-references name its callers (UsedBy) as the code assumes, before and after
  a compile.
- [ ] **Text of F-blocks:** export a real F-FBD and F-LAD network with `ESTOP1`, `ACK_GL` and an F-FB call and
  compare `block_read render=text` with the synthetic fixture of `tests/TiaMcp.Tests/SafetyReviewTests.cs`;
  keep the export as a fixture.
- [ ] **Graphical edits of an F-block:** `graphical_operand_set`, `graphical_network_patch`,
  `graphical_network_insert` and `call_parameter_set` with `safetyAcknowledged` on the main safety block:
  import, native-preservation readback, compile of every device, signatures changed in `safetyAfter`,
  `safety-review.json` naming the changed network, and `change_restore` back to the old signatures.
- [ ] **block_import_xml of F-blocks:** the same with `safetyAcknowledged`, and refusals of mixed and unflagged
  documents.
- [ ] **Safety program login:** with a safety program password set, prepare without a credential refuses with
  `SafetyLoginRequired` and guidance; with a stored `safetyCredential` the apply logs on, changes, compiles,
  saves and logs off (`safety_program_logged_on`/`_logged_off`, `safetyAfter.isLoggedOn` false); a wrong
  stored password ends `not_applied` with `SafetyLoginFailed` and nothing saved. Check whether TIA marks the
  project modified on a login alone, and whether the compile needs the login.
- [ ] **Delete an unused F-block:** `block_delete` with `safetyAcknowledged` deletes the uncalled F-FC (check that
  `PlcBlock.Delete` is accepted for an F-block and which generated blocks the scan lists as skipped), and refuses
  the called F-FB (`DependencyExists`), the main safety block and its instance DB (`SafetyBoundary`).
- [ ] **Safety login for the other safety kinds:** `safety_fparameter_set`, `safety_drive_tags` and the safety
  tag rename still refuse a password-protected safety program that TIA is not logged on to; give them the
  `safetyCredential` route of the F-block changes (`safety_fparameter_set` refuses every extra payload field today).
- [ ] **Global F-I/O status block:** built offline on request on 1 December as the change kind
  `safety_fio_status_block_generate` (the worker guard now admits `GenerateGlobalFIOStatusBlock`); a maintainer
  still has to confirm that this call belongs in the tool. Its native checks are under
  [safety program review and F-I/O addresses](#safety-program-review-and-f-io-addresses-1-december).

## Safety program review and F-I/O addresses (1 December)

- [ ] **Diagnostic outputs reported through the instance DB:** in the field project the FDBACK `ERROR` outputs of two
  contactors and the 25 drives' `safetyFaultActive` were written to statics of the main F-block, and a standard
  post-processing FC copied those instance-DB members into the DataFromSafety DB for the HMI. `safety_review`
  follows outputs inside one block only, so it would call them `unreported`. Before reporting `UnreportedOutput`,
  check whether a standard block reads the F-block's instance-DB member (cross references of the instance DB, or the
  exported post-processing block named by the runtime group) and report `reportedViaInstanceDb` instead.

A read-only review of a field F-CPU found every safety output tag of the main F-block on the 16-bit control word
of a standard GSD IO device, while the F-DQ had been moved to another address; the F-compile reported only that
the F-I/O hardware configuration had changed. `safety_review`, `safety_inspect fioTagCheck`, the address change of
a safety-program tag (`tag_set`), of an F-module (`hardware_address_set`) and `safety_fio_status_block_generate`
were built offline on 1 December ([guide](guides/engineering-workflows.md#reviewing-the-safety-program); rules in
`SafetyIoRules` and `SafetyProgramRules`, tests on hand-written fixtures). The worker guard now admits
`RuntimeGroup.GenerateGlobalFIOStatusBlock` beside the reads, login, logoff and printout. None of it has run
natively. Native checks on an owned F-CPU fixture: a CPU 1511F-1 PN with an ET 200SP F-DI 8x24VDC HF and
F-DQ 4x24VDC/2A PM HF, a standard IO device (a GSD submodule with a 16-bit output word is enough), a G120C with
PROFIsafe telegram 30, and a main safety block with `ESTOP1`, `FDBACK` (its `ERROR` on a temp only), `ACK_GL`
fed from a standard DB and a coil writing a tag on the standard device's output word:

- [ ] **F-module address ranges:** `hardware_inspect` of the F-DI and F-DQ: does `Address.Length` include the
  PROFIsafe status/control byte and CRC (the review assumes user data first, then 1 + CRC bytes, from
  `Failsafe_F_CRC_Length`)? Record input and output lengths, `Failsafe_F_CRC_Length`, `Failsafe_FIODBName` and on
  which item (module or subitem) the addresses sit; check that the CPU itself does not expose
  `Failsafe_FDestinationAddress` (its integrated I/O would then count as F-module).
- [ ] **Channel addresses (candidate Openness gap):** the typed V21 API has no address on `Channel` (members
  `Number`, `IoType`, `Type`) and only start and length on `Address` (`Siemens.Engineering.Base.xml`), so the
  user-data length of an F-module is derived. Read `GetAttributeInfos` of a `Channel` of the F-DI: if no attribute
  gives the channel's or value status's bit address, add a gap entry to the register (the editor shows them in the module's
  "IO tags" tab); if one does, use it instead of the derivation.
- [ ] **F-channel activation (G-016, withdrawn 1 December):** the F-DQ 8x24VDC PP HF always activates its channels
  (editor tooltip), so its read-only `Failsafe_Activated` is no gap. On an owned F-DI 8x24VDC HF, whose channels can be
  deactivated, read the access mode of `Failsafe_Activated` and try `SetAttribute` once on the scratch; reopen G-016
  only if that write is refused. Record the enum names behind `Failsafe_SensorEvaluation` 0/1 and `Failsafe_SensorSupply` 0..8
  (8 is probably the external sensor supply) and whether `p9610` of a G120C reads through `Parameters` or only
  `ReadParameters`; compare `safety_review` `fChannels` (pairs, unused active channels) and `profisafeAddresses`
  with the editor.
- [ ] **Failsafe channel parameters:** which object declares `Failsafe_SensorEvaluation`,
  `Failsafe_DiscrepancyBehavior`, `Failsafe_DiscrepancyTimeUnlimited`, the discrepancy time and `Failsafe_Activated`
  on the F-DI (module with `_n` suffix, `Channel`, or a subitem); `safety_review` `fChannelParameters` should show
  them per channel. The value types are public enums in V21, so no gap is recorded for the evaluation mode.
- [ ] **safety_review on the fixture:** the tag on the standard output word is `standardModule` (critical, naming
  the device), the F-DQ is in `unusedFIo`, the drive's S_STW1 bit tag is `fUserData` under `driveTelegrams`,
  `FDBACK.ERROR` is `unreported`, `ACK_GL.ACK_GLOB` is `standardData`. Export the F-blocks as fixtures and compare
  the FlgNet parse (coil operands, box outputs, instance members) with the hand-written fixture.
- [ ] **Tag address change:** `tag_set` with `safetyAcknowledged` and `LogicalAddress` alone moves the standard
  tag into the F-DQ's user data: it reads back as a safety tag, the compile passes, `safetyAfter` shows changed
  signatures and the review record names the move; refusals for the frame, the standard device, the other
  direction and a tag no F-block uses; `change_restore` returns the old address.
- [ ] **F-module address change:** `hardware_address_set` with `safetyAcknowledged` moves the F-DQ: check whether
  TIA couples its input and output start (the preservation check would then refuse the coupled change and
  leave `recovery_required`), whether the F-I/O DB is renamed after the compile, and that
  `Failsafe_FParameterSignatureWithAddresses` changes in the readback; the drive's telegram stays refused.
- [ ] **Regenerate the global F-I/O status block:** `safety_fio_status_block_generate` on the fixture's runtime
  group, first without and then with an existing status block: the returned block's name, language and number,
  the `blockChanges` list, the export, the compile of every device and the signatures; with a safety program
  password, the `safetyCredential` route. Check whether the call needs the safety program login at all.

## Slow batch changes (30 November)

A `block_number_set` batch of 95 items on a field PLC of about 650 blocks took about 14 s per item to
prepare and about as long per item to apply. By code reading, every item repeated the PLC selection, the
scope listing and about six walks of all blocks; the items now share one walk per preparation and per apply
(`OpennessSession.BatchLookups.cs`, [guide](guides/engineering-workflows.md#items-on-other-kinds)). Offline tests only.

- [ ] **Time a large batch natively:** on an owned copy of a PLC with about 600 blocks, prepare and apply a
  `block_number_set` batch of 95 items (and a 95-item `block_rename` and `block_attributes_set` batch), compare
  `phaseTimings` (`batch-items-prepare`, `batch-items-preflight`, `batch-items-write`, `blockIndexBuilds`,
  `plcSelections`) with a worker built from `claude/integration-20261130` before this change, and check that
  the refusals (`BlockNumberCollision` against a bystander and between two items, `ObjectExists`, `AmbiguousTarget`)
  and the readbacks are unchanged. Record where the remaining per-item time goes (backup export, attribute reads):
  the root cause above comes from reading the code and counting native calls, not from a profile. At about 0.25 ms per
  property read ([measured](verification/batched-capture-reads-20261112.md)) the block walks explain about 3–4 s of the
  14 s per item; the hardware walk of each `SelectPlc` was not measured. While it runs, poll `change_status
  progressOnly=true` and check that `batchProgress` advances item by item in all three stages.
- [x] **Share the remaining per-item scans:** a `block_delete` batch exported every other block, type and tag
  table once per item and phase for its dependency scan (`CheckDeleteDependencies`, also `tag_delete` and
  `constant_delete`); `tag_create`, `constant_create` and `constant_set` read every tag name of the scope per item
  and phase (`RejectTagNameCollision`); `tag_create`, `source_upsert` and the call and graphical edits walked all
  project hardware once or twice per item and phase for the F-I/O ranges (`FIoAddressRanges`); `type_rename`
  walked every type about four times per item and phase. Done 30 November, offline tests only: one export, one name
  set, one F-I/O read and one type walk per preparation and per apply, checked per item (`BatchDependencyScan`,
  `BatchSymbolIndex`, [guide](guides/engineering-workflows.md#items-on-other-kinds)); the writes keep them exact
  (a deleted block's row removed, a changed table exported again, a created or renamed name taken in).
- [ ] **Time the shared scans natively:** on an owned fixture PLC with a few hundred blocks, prepare and apply a
  20-item `block_delete` batch of unreferenced blocks, a 20-item `tag_delete` batch spread over two tables, a
  50-item `tag_create` batch with I/O addresses on a PLC with F-I/O, a `constant_set` batch with renames, a
  `type_rename` batch and a `call_parameter_set` batch. Compare `phaseTimings` (`dependencyScanBuilds`,
  `dependencyExports`, `symbolIndexBuilds`, `fIoRangeReads`, `typeIndexBuilds`) and the elapsed time per item with a
  worker built before this change. Check the refusals are unchanged: `DependencyExists` with the same `references`
  and `exportedObjects` (a referenced block, a tag used in a block, a constant used in another table),
  `DependencyCoverageIncomplete` on a PLC with a safety program, `ObjectExists` for a tag name taken in another
  table, `SafetyBoundary` for an F-I/O address.
- [ ] **Check the dependency scan across deletes natively:** that removing a deleted block's row leaves every other
  row equal to a fresh export is an argument (no object mentions a block the preflight let through), not a
  measurement. On an owned fixture, after each of k deletes of a batch, export every remaining block, type and tag
  table and compare with the shared scan's values; include a block that refers to a deleted DB by number only
  (absolute address), and record whether it turns inconsistent (and is then exported again and refused, as the
  per-item scan would) or stays consistent with an unchanged export.
- [ ] **Remaining per-item costs:** each item still exports its own backup (the tag kinds export the same table once
  per item when several items share it; one export per table copied to each item would keep every artifact), and a
  `block_rename` or `block_delete` write walks the PLC's blocks once for its readback and the next item. The tag
  kinds' member lookup (`MutationTagMember`) enumerates the table's tags or constants up to the member, and
  `tag_table_*`, `group_*` read table and group names per item; none of these walks the whole PLC.

## PROFINET topology and device replacement (1 December)

A full hardware compile of a field IO system warned for nine IO devices that device replacement without
exchangeable medium "cannot be used ... without configuring the topology". Added 1 December, offline tests only
([guide](guides/network-inspection.md#profinet-topology-review-and-device-replacement)): `hardware_inspect`
`topology: true` reviews one IO system and predicts the warning per device, `hardware_port_connect` takes a
cabling list in `items`, and `hardware_attributes` writes `DeviceReplacementWithoutExchangeableMedium` and
`OverwriteDeviceNames` on an IO controller's PROFINET interface. Both attributes are public (captured capability
profiles), so no Openness gap was filed. Nothing of this ran natively yet.

- [ ] **Review natively:** on an owned fixture with an S7-1500 controller (and, where available, an ET 200SP Open
  Controller, whose interface is not profiled) and an IO system of four IO devices of which two have no port
  links, one is linked only through another device and one is linked to a switch that nothing joins to the
  controller: run `hardware_inspect topology: true` and compare the verdicts (`wouldWarn`, `configured`,
  `unverified`) with the warnings of a device compile, with device replacement on and off. Record whether a
  device linked only to a switch outside the chain warns (the `unverified` verdict is a guess), whether a GSD
  device that does not support device replacement warns at all, and the warning's exact text and device name
  (head module or station). Include an ET 200SP station with a bus adapter: check whether its interface's
  `NetworkInterface.Ports` lists the adapter's ports (otherwise the review reports `noPortsListed`) and whether
  `NetworkPort.Interface` of such a port names the interface, which the cabling list's `interface/port` names use.
- [ ] **Cabling list natively:** connect a 3-link cabling list by device and port names (one end given as
  `interface/port`), check the `port-links` readback, the preservation and that the device compile no longer warns
  for those devices; then the refusals: a port used twice, A–B and B–A, a port that already has a partner, a
  non-port item (`UnsupportedCapability`), an ambiguous port name on a CPU with two interfaces (`AmbiguousTarget`).
  Time a 20-link list (one hardware walk per prepare and per apply).
- [ ] **Device replacement attributes natively:** with `hardware_attributes`, switch
  `DeviceReplacementWithoutExchangeableMedium` off and on again on an S7-1500 interface and on an ET 200SP Open
  Controller interface; record whether V21 declares `OverwriteDeviceNames` while replacement is off (the request
  rule assumes the editor's dependency), whether setting replacement off resets `OverwriteDeviceNames`, the typed
  readback, and that the compile then drops the warning. Note whether a CPU in I-device mode or without an IO system
  declares both attributes.

## Hardware preservation with same-named items (1 December)

A `hardware_address_set` on a GSD submodule of a field project (PROFINET GSD devices with several same-named submodules under one parent, devices in the ungrouped devices folder) wrote, compiled and then ended `recovery_required`: same-named siblings gave two manifest rows one path. Fixed 1 December, offline tests only: manifest rows use `[n]` row paths with `canonicalPath`, and the manifest and the payload paths are checked at prepare ([guide](guides/network-inspection.md#same-named-sibling-items-in-the-preservation-manifest)).

- [ ] **Native check:** on an owned copy of a project with same-named GSD submodules (never the customer's open project), rerun `hardware_address_set` on a uniquely named submodule; check that it applies with `configured_hardware_preservation_verified`, that `hardware-before.json` and `hardware-after.json` carry the `[n]` rows with `canonicalPath` in the same order, and that the native order of the same-named submodules is stable between the two captures. Then the refusals: a `hardwarePath` naming the same-named submodules (`AmbiguousTarget`), and record whether V21 lets `hardware_plug` give a GSD submodule the name of an existing sibling.
- [ ] **Same-named targets in change routes:** `ChangeHardware` (`OpennessSession.ChangeTargets.cs`) takes the first item of a canonical path, so a hardware kind without a preservation manifest (`hardware_attributes`, the drive kinds) writes the first of several same-named siblings without refusing. Decide between refusing such a path with `AmbiguousTarget` (one full walk per resolution) and accepting `[n]` row paths as targets.

## Field findings from ET 200SP-hosted drives (1 December)

A read-only look at a project with an ET 200SP Open Controller station whose central rack also hosts several
drive axes. A hardware compile warned per axis about p0611, p0318/p0305, p0323 and unset controller data;
`drive_observe` returned only the separate SINAMICS devices of the project (with r0305 rather than p0305, value 0)
and no axis of the rack; `device_inventory` seemed to stop at a module in the middle of the rack. Found by reading
the code, offline tests only; the causes below are hypotheses until the native checks confirm them:

- `device_inventory` (hypothesis): a page ends at 256 KiB, and rows of a deep station are estimated at about
  3.3 KB, about 77 rows per page, close to the 81 rows seen; so page one probably ended with `nextOffset` set and
  the remaining modules and devices were on the next pages. Not confirmed: the field read did not record
  `nextOffset` or `totalItems`. Pages now report
  `returnedRows`, `remainingRows` and `pageEnd` (`count`, `byteLimit`, `end`). Separately, one item whose name,
  classification or children could not be read ended the whole sibling loop with one vague warning; each item is
  now guarded and named, and an oversized row no longer ends the capture.
- `drive_observe`: the row budget (`maxItems`, default 500) also ended the hardware walk, so later drives were
  missing with only `completeness.truncated` (code-proven). This does not explain the missing rack axes: the
  station is walked before the separate devices, so a budget cut would drop those devices, not the axes. The axes
  probably expose no `DriveObjectContainer` on the items walked; the fix may not surface them. Discovery is now separate and complete (`discovery`,
  `driveOffset`), visits items a device lists only through `Items`, lists drive components without drive objects,
  reports p/r and the source composition per parameter (`ReadParameters` for numbers `Parameters` lacks), and the
  nearest order number and firmware. Whether the rack's axes expose `DriveObjectContainer` at all is not known.
- New: the reference comparison of `drive_observe`, the change kind `drive_parameter_copy`, and `location`,
  `hardwarePath`, `parameters` and `messageGroups` on compile findings ([drives](guides/drives.md)).

- [ ] **Native check on a project with ET 200SP-hosted drives:** on an owned copy (never the customer's open project),
  run `drive_observe` without arguments and record for each rack module of a drive axis whether it appears under
  `drives` (with which `reachedBy` and `hardwarePath`), only under `discovery.components` (with which services), or
  nowhere; and how the separate SINAMICS devices relate to the axes (device, `driveObjectsListedAt`). If the axes
  appear only as components, find the item that holds their drive objects and record the route; if they appear
  nowhere, check `Device.Items`, `DeviceItem.Items` and `Device.UnpluggedItems` by hand and record an Openness gap
  when no public route reaches them.
- [ ] **Native check of the inventory paging hypothesis:** on the same copy, `device_inventory` without
  `devicePath`: record `pageEnd`, `returnedRows`, `remainingRows` and `totalItems` of page one, and that the following
  pages hold the remaining rack modules (the drive axes included) and the separate SINAMICS devices. Before that, a
  read-only `hardware_inspect` or `target_capabilities` on one axis module of the rack shows whether it exposes
  `DriveObjectContainer` at all.
- [ ] **Native check of p and r parameters:** on the same copy, `drive_observe parameterNumbers=[300,301,305,311,318,323,611]`
  on an axis and on a separate SINAMICS device; record which names come from `Parameters` and which from
  `ReadParameters`, whether `ReadParameters.Find(number, index)` returns null or throws for a missing number, and
  whether the r0305 seen in the field is the drive's real parameter or a display twin of a p0305 that `Parameters`
  hides.
- [ ] **Native run of `drive_parameter_copy`:** on an owned scratch with two drive objects of one type, copy p0305,
  p0318, p0323, p0611 and p1460 from one to the other with checkpoint, device compile and save; check the preview's
  `unchanged` rows, the readback, the side-effect diff (Startdrive may recalculate dependent parameters), that the
  compile warnings for p0611 and p0318 disappear for the target axis, and `change_restore`. Then a refusal each:
  an r-parameter (`ReadOnlyParameter`), a name the target lacks (`ParameterNotFound`), p0340 (`SafetyBoundary`) and a
  stale target (`StaleRevision`).
- [ ] **Activation cascade on a multi-axis container (#373):** `drive_activation_set` is verified on containers with one
  drive object (`local.drives.activation.20261208`), so its cascade list was always empty. On a copy of a project whose
  S120 or S220 control unit already holds several axes (V21 cannot create them, G-005), deactivate one axis and record
  the cascade, the telegrams and the device compile; also retry `deactivatedAndNotPresent`, which returned false on
  the S120 Integrated.
- [ ] **Try the two untried routes of G-014:** on an owned scratch, `Commissioning.SetMotorCode(motorCode, motorDataSet)`
  for a catalogued Siemens servo motor (does it fill p0305, p0311, p0318, p0323, p0611 and the controller data?), and,
  outside the protected list for that run only, a write of p0340 = 4 or 1 in the offline project (does Startdrive
  recalculate the controller data offline?). Record both; offer a change kind for what works and narrow
  [G-014](reference/openness-gaps.md#g-014-calculate-motor-and-controller-data-of-a-drive-offline).
- [ ] **Native check of compile locations:** compile the station of the owned copy with `device_compile` and record
  whether each per-axis warning's `location` resolves to the axis's `hardwarePath`, how the message tree names
  modules (name, `Path` text of parent rows) and whether `parameters` lists p0611, p0318, p0305 and p0323. A
  German and an English UI both.
- [ ] **Time discovery on a large project:** `drive_observe` now asks every item for three Startdrive services
  (`includeComponents=false` asks for one). Time it on a project with several thousand device items and record
  whether `includeComponents` should default to false.
- [x] **Native check of the two routes G-017 has not tried** (added 1 December, offline tests only): the axes are
  SIMATIC MICRO-DRIVE F-TM ServoDrive ST modules (6BK1 136-6AB01-0CU0). Read-only, on the module and its submodule:
  `hardware_service_probe` (catalog row `hardware_service_probe`, X10) with `hardwarePath` the module path and
  `includeSubitems:true`, then once with the station's device path; and `cax_export` (cax toolset) with the station's
  device path, `itemName` the module name and once `attributeQuery:"p0305"` alone. Record for each target the
  `summary`, every `returnedServices` row beyond the ones `hardware_inspect` already reads (NetworkInterface,
  GsdDeviceItem, GsdExportProvider), the `serviceInfos`, `compositionInfos` and `invocationInfos`, the `assemblies`
  list (Startdrive loaded?) and `projectModifiedBefore/After`; for the export the transfer messages (does Siemens
  skip the module?), `itemAttributes.matchedItems` and whether any attribute holds motor or controller data. Update
  [G-017](reference/openness-gaps.md#g-017-read-and-write-the-drive-parameters-of-a-simatic-micro-drive-f-tm-servodrive)
  with the result (evidence, or a narrower gap), and add a typed read if a route turns up.
  Done 1 December on the field project, read-only: no drive-related service and no drive parameter in the CAx
  export; G-017 stays open with that evidence.

## TIA crash on a whole-DB cross-reference query (3 December)

On a field project, `xref_query` with `blockName` set to a large global DB with nested UDT members and `maxItems:400` but no `memberPath` returned `EngineeringError` with
`Siemens.Engineering.NonRecoverableException`, and the TIA Portal process ended. Nothing was lost: the project had
been saved before. Six seconds earlier the same DB with `memberPath` had answered normally. TIA's own diagnostic
report names the cause: the whole-query walk (`AddSources`) read `SourceObject.UnderlyingObject` of a source, and
TIA's cross-reference service failed inside that getter (`ArgumentNullException`, passed on as
`NonRecoverableException`). Fixed on 8 December: both walks read text properties only; the analysis tools,
`hmi_references` and the library update edges ask for an object only through two text-guarded helpers, and the IL
guard refuses the object-link reads anywhere else in the worker
([record](verification/xref-whole-db-20261208.md)). Reaches the live Host only after `Package.ps1` and the elevated
`Setup-TiaMcp.ps1`.

- [ ] **Reproduce on an owned fixture:** done headless on 8 December without a crash: a global DB with nested UDTs
  and 300 users, whole queries twice, with `memberPath`, with and without a pause, up to `maxItems` 2000, members
  added and removed in the session, bit slices, `HW_IOSYSTEM`/`HW_SUBMODULE`/`TON_TIME` members; 741 member sources
  read `UnderlyingObject` as `null` without an exception ([record](verification/xref-whole-db-20261208.md)). Still
  open: the same sequence in a Portal with user interface (the field Portal had one), and a member bounded by a
  constant (`Array[1.."N"] of "UDT"`). If one of them ends TIA on a worker built before 8 December, rerun it on the
  current worker to confirm the fix.
- [x] **Guard:** decided on 8 December: no refusal or smaller default by member count. The field crash came within
  400 rows, while one owned query read 741 object-less sources without failing, so a count does not separate a safe
  query from a crashing one. The guard is the removal of the read plus `WorkerSafetyGuard.VerifyCrossReferenceObjectReads`
  (`--verify-worker`, offline tests). The whole-query note now says that the budget runs out among unused members and
  to pass `memberPath`.
- [x] **The other readers of the same object links:** done offline on 8 December. `AddAnalysisSources`
  (`call_graph`, `symbol_trace`, `change_impact`, `instance_lookup`, the safety reads), `HmiCrossReferenceSources`
  (`hmi_references`) and `AddLibraryUpdateReferenceEdges` read no link themselves. They ask through
  `CrossReferenceSourceObject` and `CrossReferenceTargetObject`, which read only after TIA's text shows an object
  behind it:
  - a source only at the top of its walk, which is the queried block or type itself; `hmi_references` also asks
    nested HMI sources, but never below a PLC provider or a PLC object;
  - a source or reference only when its name is no member, local, operand or element text
    (`CrossReferenceMemberFilter.IsMemberText`: `"DB".x`, `#x`, `%…`, `x[i]`).

  `Location.ReferencedAs` is no longer read, and `hasReferencedAsObject` is gone from the analysis evidence. The IL
  guard allows each helper its one read and nothing else. Against the worker built before the change it lists exactly
  the reads of the three walkers; against the changed worker it passes.

  Every result the owned runs show stays the same: the DB source and the block and type references keep their object,
  and member sources had none. Every owned run queried a DB, so none shows how V21 names what an FC uses, a PLC tag, a
  constant or an HMI object. `IsMemberText` skips every name that starts with a quote or holds `[`. Where TIA gave
  such a reference an object before, it is no longer read:
  - a DB member an FC uses (`"DB".x`): its `blockPath` is now null, and the library update proof loses the edge, so
    the update can refuse but never deletes more;
  - a tag named `"Tag_1"`: `project_model` tag endpoints and the PLC-tag targets of `hmi_references` become
    unresolved;
  - an indexed HMI name at object level stops matching.

  The native check is the next item.
- [ ] **Native check of the analysis readers on the merged build:** build two workers in Debug, one from the commit
  before this change (`a6fb0d91`) and one from the merged tree. On a fresh copy of the fixture project, in one owned
  Portal each, run the probe's `run` phase once with each worker (`--worker`), with `--steps
  'callgraph,symboltrace:"XrBig".Inputs.Sensors[1].Value,db:XrBits,callgraph,symboltrace:"XrBits".Bit[45],db:XrConst,callgraph,symboltrace:"XrBits".Bit[45],apply:tag,db:XrTagUse,callgraph,symboltrace:XrTag,apply:hw,db:XrHw,callgraph,symboltrace:"XrHw".Head.A'`.
  The steps on `XrConst` and `XrTagUse` walk an FC, whose references are the member and tag uses in question
  (`apply:tag` adds the tag `XrTag` and the FC `XrTagUse`). Expected:
  - every step answers and the Portal stays up;
  - `call_graph` on `XrBig` stops at 500 visited items with 0 unresolved calls, and on `XrHw` visits 70 items with
    2 unresolved calls (runs r3 and r5 of the [record](verification/xref-whole-db-20261208.md#runs));
  - `symbol_trace` of `"XrBig".Inputs.Sensors[1].Value` names `XrFc256`, `XrFc160` and `XrFb064`;
  - both workers' `stepNN.json` files are equal apart from `hasReferencedAsObject` and the values of the run itself
    (times, process ids, project name and path); so are the `identities` counts in report.json.

  Then record how V21 names the member and tag references of the FC walks, and which of them the old worker gave an
  object or a `blockPath`. If a tag reference comes back quoted (`"XrTag"`), treat a quoted name as member text only
  when something follows the closing quote, with an offline test. If a member reference had an owner `blockPath`,
  decide whether the owner should come from the native text. `hmi_references` and the library update proof have no
  owned native run on either worker yet.
- [ ] **An F-DB used only through its members:** the F-block delete check `SafetyBlockReferences` counts the users
  from the F-DB's own cross-references. On `XrHw` the DB source listed no reference while FCs used its members, and
  member sources have no owner block, so that check names no user for such a DB (`usage: unreferenced`). Nothing is
  deleted wrongly: the export scan of every other block (`CheckDeleteDependencies`, `rejectReferenced`) still finds
  the DB's name and refuses. Check natively on an owned F-DB, and if confirmed, count a member source's users for its
  DB in the usage evidence.
- [ ] **`Declaration` rows in `memberPath` results:** a UDT-typed member lists its UDT as a reference with access
  `Declaration`. The filter counts that row as `container` (`Unit.Cell.Speed`) or `exact` (`Unit`), although it is
  the type, not a user. Leave it out of `matchCounts` or give it its own `memberMatch`, with an offline test.
- [ ] **Whole-DB budget spent on unused members:** V21 lists every member of a global DB as a source, used or not, so
  a whole query on a large DB returns unused array elements until `maxItems` runs out (2,000 rows reached
  `Inputs.Sensors[22]` of the fixture, none of the later members). Decide whether the whole query should skip member
  sources without references in the budget, or list them only as a count.
- [x] **memberPath on nested UDT members:** in the same session `memberPath:"IN.Sensors"` on that DB returned no
  match of any kind, although blocks of the project write members below it. Fixed offline on 7 December with the
  array-element false negative below (same cause: the walk quoted V21's qualified source names again);
  `CrossReferenceMemberFilterTests` covers members two levels deep. Found natively on the branch build of 8 December; the merged-build run is the item below.
- [ ] **memberPath false negative on array elements (7 December), native confirmation:** on a field project,
  `memberPath` `Bit[44..49]`, `Bit[50..53]` and `Bit` on a small global DB with `Bit : Array of Bool` returned 0 rows
  with `complete: true`, although several FCs write those bits. Fixed offline: qualified source names are used as
  they are, and an empty result is complete only when a native source names the member (`incompleteReason`
  `memberNotSeen`, `unparsedNativeText`, `truncated`). A run on the branch build of 8 December met every expectation
  below and found `referencedAsName` empty on every location
  ([record](verification/xref-whole-db-20261208.md#memberpath-on-array-elements-and-nested-members-fixed-worker-m2)).
  Still to do once on the merged build, on an owned scratch project only. The probe uses the Debug Host and worker
  under `bin/Debug` (build the merged tree in Debug, or pass `--host` and `--worker`). Build the fixture with
  `python -u scripts/probe_xref_whole_db.py build --artifacts <short dir>` (global DB `XrBits` with `Bit` and
  `Spot : Array[0..63] of Bool` and `Unit : "XrUnit"`; `XrConst` writes `Bit[45]`, `Bit[46]`, `Spot[45]`, `Spot[46]`
  and `Unit.Cell.Speed`; `XrVar` writes `Bit[#i]`; `XrWhole` passes `Bit` whole), then the `member` phase on a copy of
  the saved project. Expected (`exact`/`indirect`/`wholeArray`/`container`): `Bit[45]` 1/1/1/0, `Bit[44..49]` 2/1/1/0,
  `Bit` 4/0/0/0, `Bit[50..53]` 0/1/1/0 and `Spot[50..53]` 0/0/0/0 with `complete: true`, `Spot[44..49]` 2/0/0/0,
  `Bitt` `complete: false` with `memberNotSeen`, `Unit.Cell.Speed` 1/0/0/1. The `container` count there is the
  `Declaration` row of the item above; it drops to 0 if that item lands first.
- [ ] **Native check of the crash fix on the merged build:** `--verify-worker` passes on the merged worker. Then, on a
  copy of the same fixture project, in one owned Portal: `python -u scripts/probe_xref_whole_db.py run --artifacts
  <short dir> --project <copy> --steps "member:Inputs.Sensors,sleep:6,whole,whole,whole:2000,apply:hw,db:XrHw,whole:2000"`.
  Expected: every step answers and the Portal stays up; whole `XrBig` with `maxItems` 400 lists 141 sources and 130
  references, with 2000 it lists 742 sources and 629 references, truncated at `"XrBig".Inputs.Sensors[22].History[*]`;
  `XrHw` lists 41 sources and 14 references; no row carries `hasEngineeringObject` or `hasReferencedAsObject`.
  Keep artifact directories short: TIA refuses project paths over 143 characters.

## Change apply time on a field project (7 December)

Six field changes took 4–5.5 minutes each (journal `phaseTimings`): three full project reads of about 33 s
(prepare, stale revision, outcome), a 22 s checkpoint archive of about 99 MB, and the compiles. Four axes needed
four `to_parameters` changes (about 16 minutes); one Classic screen binding took four full screen captures (about
150 s) and two HMI compiles (about 117 s). The change directory held 41 archives, 3.8 GB. Done the same day,
offline tests only (CHANGELOG): `to_parameters` batches, `--change-archive-retention-days`, the after-save screen
capture taken from the verified pre-save capture under `--enable-fingerprint-reuse` (the HMI readback gate and the
checkpoints listed under [14 November](#user-feedback-on-v090-14-november) stay as they are without the option),
`technology_read` prefix budget, and `change_status` id prefixes. The maintainer chose to turn fingerprint reuse on for
their own Host through `Start-TiaMcp.ps1 -EnableFingerprintReuse`; the default stays off.

- [ ] **Native check on an owned fixture:** a `to_parameters` batch of two axes (one fingerprint, one archive,
  `technologyAfter.items` with both, a duplicate object refused at prepare, `before-to.xml` per item not overwritten
  by the preflight); a screen edit with reuse on shows `afterSaveCapture: "reused-after-capture"` and one capture
  phase less; `--change-archive-retention-days` deletes only an old applied archive and writes the receipt.
- [ ] **Measure the saving:** compare `phaseTimings` of the next field changes with reuse on against those above.

## Cross-reference read speed (15 December)

`xref_query` with `memberPath` reads each source's name once, and with `--enable-xref-reference-filter` asks TIA only for
referenced sources (`ObjectsWithReferences`), repeating the walk with `AllObjects` when no source names the member. On the
owned fixture every result was identical and the queries took about half the time
([timing note](verification/xref-speed-20261215.md)). `symbol_trace`/`change_impact` now report `timings`.

- [ ] **Turn the filter on by default?** It was compared on one owned fixture, up to `maxItems` 400. Before it becomes the
  default, compare a field-sized DB with nested UDT members and `maxItems` 2000 (the 742-source query), filter on and off,
  on a copy, and check that the locations stay identical.
- [ ] **Faster `symbol_trace`:** about three quarters of its time is the source walk's text-property reads, not the
  `Parent` climb or TIA's query ([where it goes](verification/xref-speed-20261215.md#where-symbol_trace-spends-its-time)).
  Read each property once and only where the result uses it, then time one `change_impact` on the field project.
- [ ] **Cross-reference cache:** proposed, not built ([design](verification/xref-speed-20261215.md#proposed-not-built-a-cross-reference-cache));
  first check natively whether an unsaved editor edit and a compile move `IsModified`/`LastModified`.

## Change speed on a large project (15 December)

Seven PLC changes and one Classic screen change took 57 minutes, mostly fixed cost per change
([timing note](verification/change-speed-20261215.md)). Done the same day, offline tests only: the kept
fingerprint read serves another target set when it holds no inconsistent block; a `source_upsert` batch skips
its apply preflight in the saved state of preparation; a block XML import that TIA refuses ends `not_applied`
once every target re-exports unchanged; a power-flow order warning at prepare; `hmi_classic_tag_tables` keeps
the kept screen capture; a PLC block change reuses the previous clean compile as its baseline; `change_restore`
re-checks a refused import in an attached instance.

- [ ] **Native check on an owned fixture (reuse on):** two `block_import_xml` changes on different blocks, the
  second prepare reused (`fullReadReasons` empty for it); a `source_upsert` batch with `batch_items_preflight_skipped`,
  or `ranBecause` naming why not (does the baseline compile leave `IsModified` false?); a LAD import TIA refuses
  ending `not_applied` with `block_import_refused_targets_unchanged`, then a new prepare on the project accepted; two
  block changes in a row, the second with `baseline_compile_reused`, and the same verdict as a fresh baseline would give;
  `change_restore` on a refused import left `recovery_required` in an attached instance, ending `not_applied`.
- [ ] **Native probe of TIA's power-flow order rule:** one refused document and one accepted document with parts
  after their feeders cannot tell what V21's import checks. Probe on an owned scratch project: a part on
  a branch after later branches, a part feeding a box EN, Accesses after Parts. Turn the warning into a refusal only
  for what TIA refuses.
- [ ] **Maintainer decision:** checkpoint archive per change or per work session, or with
  `DiscardRestorableDataAndCompressed` ([options](verification/change-speed-20261215.md#5-checkpoint-cost-not-changed-here));
  skipping the pre-import screen capture after a real baseline compile (11 of 11 field captures were unchanged).
- [ ] **Native check of the second pass ([note](verification/change-speed-20261215b.md)) on an owned fixture:**
  a `block_read` between two `block_import_xml` changes, the second prepare reused; `incrementalAfterFingerprint`
  with `reusedNativeResults` > 0 and the same after-fingerprint a full read gives; two screen edits in a row, the
  second with `checkpointArchive.reused` and `hmiRecoveryReference`; a screen edit whose `manifest.assembled`
  exports only the edited screens and those naming them, with the same `contentHash` a full capture gives.
- [ ] **Faster batch preparation:** a six-item `source_upsert` batch took 148 s to prepare with every shared-lookup
  counter at 0; find why the items do not share one project walk.

## Field fix batch (15 December)

Two SCL patches, three LAD imports and one Classic screen took about 23 minutes; about 8 of them went to one
refused LAD batch and its manual recovery. Done the same day, offline tests only
([workflow](guides/engineering-workflows.md#a-refused-batch-item)): every FlgNet is checked offline at prepare
(`DanglingConnection`, `DuplicateNetworkUid`), a batch over all items first; a `block_import_xml` batch refused at
item n imports items 0..n-1 again from their before-exports, compiles and ends `rolled_back`, and `change_restore`
rechecks such a batch read-only in an attached TIA; the content readback ignores UId renumbering; a change payload's
`blockPath` may be relative to the PLC or scope; summaries keep a patch's edits once (the diff); and
`hmi_classic_screen_capture` resolves the identity from `hmiPath` alone. The guide now recommends
`--enable-fingerprint-reuse` for field batches and says when it should default on.

- [ ] **Native check on an owned fixture:** a three-item LAD batch whose item 2 TIA refuses, ending `rolled_back`
  with `block_import_batch_rolled_back` and the next prepare accepted; the same with the rollback made to fail
  (`recovery_required`), then the before-exports imported by hand and `change_restore` ending `rolled_back` in an
  attached instance; a LAD import that adds an Access reading back `done`; `hmi_classic_screen_capture` with
  `hmiPath` only.
- [ ] **Rollback of a written item that created a block:** delete the created block instead of refusing the rollback
  (`batch-import-rollback-not-covered`); the graphical-edit batches are not covered either.
- [ ] **`change_restore` of such a batch in a worker-owned instance:** the admission reads the change fingerprint
  before the recheck, which refuses with `FingerprintUnavailable` while a written block is inconsistent.
- [ ] **`tia_attach` after a worker stopped by hand:** the first call returned `WorkerExited`, the second attached.
  Find whether the Host can tell an exited worker before it dispatches.

## Drive parameter batches (9 December)

Setting p1520/p1521 on five S210 drives (third-generation Startdrive, TIA V21) took five `drive_parameter_set`
changes of about 7 minutes each: every change ran its own checkpoint archive (30–50 s), several project
fingerprints, a compile of all devices and a save. `drive_parameter_set` now takes `items`, one drive object each,
under one fingerprint check, checkpoint, compile pair and save
([guide](guides/drives.md#several-drive-objects-in-one-change)). Offline tests only.

- [ ] **Native check on an owned fixture:** a batch over two drive objects (two drives) with one fingerprint and one
  archive; `preview.items`, the `drive-parameter-readback` and `drive-parameter-side-effects` readbacks with one entry
  per item; a protected number (p9301) in the second item refused at prepare with nothing written; a value changed
  between prepare and apply in the second item refused as `PreviewStale` before the first write; a native refusal
  in the second item restoring the first item's writes and leaving the change `recovery_required`, then
  `change_restore`. Partly shown on 9 December by an import hand-off on two G120C PN (`local.drives.import.20261209`):
  one change over two items with `preview.items`, one archive and both readbacks; a forged row in `items[1]` refused
  the whole change, but as `ParameterNotFound` (a G120C has no p9301), so the protected-number refusal, `PreviewStale`
  and the recovery cases remain.
- [ ] **Measure the saving:** `phaseTimings` of a field batch against the five single changes above.

## Block import readback of an OB (8 December)

A field `block_import_xml` of a LAD OB applied, compiled and saved. Its content readback was `equal: false` because TIA
had dropped the comments of the Informative members `Initial_Call` and `Remanence`. The summary showed only
`readbackVerified: notRecorded`, with a reason that also covered a refused export. Done on 8 December (CHANGELOG):

- `readbackVerified` now reports `differs` or `exportFailed`, with the blocks and the first difference. The summary names them.
- `change_status` rebuilds `progress` from a saved journal.
- The readback ignores the comments of Informative members and names them in `informativeCommentsNotKept`.

The milestone change is covered by offline tests only. The comment loss was reproduced natively on an owned scratch
with an SCL OB and a LAD OB ([record](verification/block-import-informative-comments-20261208.md)).

- [ ] **Native check of the milestone with a worker built from this change:** on an owned scratch, import the
  scratch `Main` export again and expect `readbackVerified: done` with `informativeCommentsNotKept`
  `[Initial_Call, Remanence]`. Restart the worker and call `change_status` on that change; expect `progress` from the
  journal. A natively produced `differs` or `exportFailed` has not been seen yet. This reaches the live Host only
  after `Package.ps1` and the elevated `Setup-TiaMcp.ps1`.
- [ ] **Pending native check, can an Informative member's comment be kept or set?** The public
  `Siemens.Engineering.SW.Blocks.Interface.Member` has no typed comment property, only `Name`, `Parent` and the
  generic attribute access, and the documentation does not say how an OB's `PlcBlockInterface` is reached. Check on an
  owned scratch OB:
  - whether `GetAttributeInfos()` of `Initial_Call` lists a comment attribute, and whether `SetAttribute` on it is refused;
  - whether the TIA editor lets a user edit, or reset to TIA's text, the comment of `Initial_Call` after an XML import
    dropped it (this needs a TIA instance with its UI, not a user's field project).

  If the editor can do it and the public API cannot, add a `G-NNN` entry to
  [the gap register](reference/openness-gaps.md). Until then this is not a recorded gap.

## Classic station views and tag-table creation (8 December)

Adding a device view to a Classic HMI took a hand-written generator per field project and a tag table made in the
editor. Done the same day (CHANGELOG): `hmi_classic_screen_compose` `station` builds the view from a layout spec over
captured prototypes and one captured structured tag, and `hmi_classic_import` operation `classic_tag_table_create`
creates a tag table from a complete export document. V21 `TagTableComposition` has `Import(FileInfo, ImportOptions)`,
`CreateFrom(MasterCopy)` and `Find(String)` but no typed `Create(name)`, so creation goes through `Import` with
`ImportOptions.None`; that is a route this project had not implemented, not an Openness gap. Native evidence on an
owned RT Advanced fixture is in the [verification record](verification/classic-station-screen-20261208.md).

- [ ] **Native check on the merged build:** the run in the record used this branch's own Host and worker. Repeat it
  once with the merged Debug builds, in a scratch TIA only:
  1. Build `scripts/native/HmiSeeder`, `src/TiaMcp.Openness.V21` and `src/TiaMcp.Host` (Debug) and register both
     executables with `scripts/Register-DevOpennessWorker.ps1 -WorkerPath <exe>`.
  2. Fixture: `HmiSeeder.exe station-fixture <new directory>`. Expected: `native-report.json` with
     `fixture: classic-station-view`, `completed: true`, HMI and PLC compile 0 errors, `station.zap21` and its SHA-256.
  3. Check: `python -u -B scripts/qualify_hmi_classic_station.py --host <TiaMcp.Host.exe> --worker <TiaMcp.Openness.V21.exe>
     --fixture-report <fixture>/native-report.json --base <new short directory> --run-native`. Keep `--base` short (for
     example `artifacts/st3` in the main checkout): a deep path makes `project_retrieve` refuse `RecoveryPathTooLong`.
  4. Expected: `completed: true` with 12 of 12 checks. `classic_tag_table_create` of `Station_B` applies, compiles with
     0 errors, re-exports equal to its document and a second create refuses `HmiNameConflict`. The two-panel view
     composes to 22 items with 7 quoted `"StationB_DB.HMI".…` references, applies to `Station`, compiles with 0 errors
     and re-exports equal to the composition. Host, worker and the owned TIA exit, and the fixture archive keeps its
     SHA-256.
- [ ] **Qualify `classic_tag_table_create` further:** the `ci-*` interruption scenarios on `classic-rt-advanced`, and
  the route and interruption runs on `classic-comfort` and `classic-basic` (today admitted there only on a
  qualification Host).
- [ ] **Run `classic_tag_add` and the tag-table recovery natively** on the owned station fixture
  (`scripts/native/HmiSeeder` `station-fixture`, RT Advanced), on a retrieved copy in a worker-owned TIA and once attached:
  1. Add `StationB_DB.HMI` to `Station_A` (reference tag `StationA_DB.HMI`): applies, the readback passes with V21's empty
     `TagValue`, compile 0 errors.
  2. Refusals before any import: a taken name, an unknown connection, a member made not accessible from HMI in
     `StationValues`, a data type without a reference tag.
  3. A `classic_xml_import` of the table with `Length` 84 for a `StationValues` tag refuses with `HmiTagLengthUnproven`;
     the same tag without `Length` applies.
  4. A forced failure after the import (for example a compile error) ends `rolled_back` with the table equal to its
     before export; `change_restore` on a `recovery_required` change in an attached TIA ends `not_applied` or `applied`.
  Until then `classic_tag_add` is admitted on `classic-rt-advanced` because it writes through the qualified
  `classic_xml_import` route of a table.
- [ ] **LED cells natively:** the owned fixture has no faceplate type, so `led` cells (a faceplate instance with one
  text property) are covered by offline tests only; check them on a fixture with an owned faceplate type.
- [ ] **Indicator font:** an indicator keeps its prototype's font; taking the label prototype's font, as the field
  generator did, is not offered. Add it only if a house style needs it.

## Reserved words in SCL sources (8 December)

On a field project a UDT member `Counter`, written unquoted, made TIA's generate-from-source fail; the change ended
`recovery_required`, its external source stayed in the project and TIA had to be restarted. `source_upsert` (SCL) and
`type_source_upsert` now refuse such a source at prepare with `SclReservedIdentifier`, before the project changes; the word
list is what TIA V21 refused natively on a scratch PLC
([verification](verification/scl-reserved-words-20261208.md),
[guide](guides/engineering-workflows.md#reserved-words-in-scl-sources)).

- [ ] **Native refusal check on the merged build:** run `rw5` again once this branch and the temporary-source cleanup
  branch are merged. `rw5` passed on the first pre-flight commit; titles and header values changed after it and are
  covered offline and by the `rw6` shapes run.
  - Build the merged checkout in Debug: `src/TiaMcp.Host`, `src/TiaMcp.Openness.V21` and
    `scripts/native/TagImportFixture`.
  - With the cleanup branch in, tighten the last assertion of `run_refusal` in `scripts/probe_scl_reserved_words.py`
    from "only `TiaMcp_<changeId>` sources are left" to "no new external source is left".
  - Run `python scripts/probe_scl_reserved_words.py --mode refusal --artifacts <main checkout>/artifacts/rw7`. It uses
    an owned `tia_start` and `tia_create_scratch` (CPU 1511-1 PN), never a user project, and detaches at the end.
  - Expected, as in the [native refusal check](verification/scl-reserved-words-20261208.md#native-refusal-check):
    - The inventory before is not modified.
    - `type_source_upsert` with the member `Counter` unquoted on line 5 is refused with `SclReservedIdentifier`
      (line 5, `"Counter"`) and no `changeId`.
    - `source_upsert` of an FB with `VAR Timer : Int;` is refused.
    - A batch of a neutral FC followed by that FB is refused with `details.index: 1`.
    - The inventory after the refusals equals the inventory before.
    - The quoted variants apply with compile and save, and no temporary external source is left.
    - The report ends `PASSED`.
- [ ] **STL/AWL and SIMATIC_SD sources are not checked:** probe whether their generate fails the same way on a
  reserved declared name, and extend the pre-flight if it does.
- [ ] **Other TIA versions:** the list holds V21 results only; repeat `scripts/probe_scl_reserved_words.py` when a
  newer worker is added and record the difference.
- [ ] **German mnemonics:** the probe project refused the international address names (`IB0`, `QW0`) and accepted the
  German ones (`EB0`, `AW0`); a TYPE or block named like a German address in a project with German mnemonics was not
  probed and is not refused.
- [ ] **Live Host:** the field Host is a release bundle; the check reaches it only after `Package.ps1` and an elevated
  `Setup-TiaMcp.ps1`.

## Memory written by several blocks (8 December)

In a field project two functions both set and reset the same elements of a global error DB, so each cleared the
other's alarms; it was found by hand. `plc_tag_usage` with `scope: "memory"` now lists every DB element and M tag
that more than one exported block writes, with a conflict/latch/review pattern (CHANGELOG). Tested offline over native
V21 Update 3 exports of an owned scratch ([fixtures](../fixtures/tag-usage/native-owned-v21/README.md)). On 8 December
a Host built from an earlier state of the branch ran the check below natively and gave the same rows as the offline
fixture report; the final code has not run natively yet.

- [ ] **Native check after merge:** in one owned TIA instance (`tia_start`), `project_open` the 8 December scratch
  `TiaMcpScratch_20261208_094511_687d9685` kept on the development PC; it holds the fixture's blocks, which were built
  with `type_source_upsert`, `source_upsert`, `tag_table_import_xml` and `block_import_xml` from hand-written sources.
  If it is gone, rebuild an owned scratch (`tia_create_scratch`); this route is untested:
  - the UDT `MwStation` (`Alarm : Bool`, `Count : Int`);
  - the table `MwTags` from `tags.json`, and `Tag__639323201480535511` (`Bool`, `%M10.1`) under exactly that name in the
    default table, because `MwSclConst` names it;
  - the fixture XML files with `block_import_xml`, callees first: `MwErr`, `MwInc`, `MwCount`, `MwCountDb`, then
    `MwSclConst`, `MwSclIndex`, `MwLadSet`, `MwLadSet2`, `MwFbdReset`, `MwFbdSr`. An import whose compile fails can
    leave its change `recovery_required`.

  Then:
  - `block_export` with `kinds: "FB,FC,OB,GlobalDB,InstanceDB"`;
  - `plc_tag_usage` with that `index` and `scope: "memory"`. Expected: 20 rows on the fixture blocks, the same as the
    offline report `MemoryWriterChecks.cs` checks (6 `multipleWriters`, 9 `possiblyMultipleWriters`, 12 conflict,
    2 review, 1 latch, `unresolvedCallActuals` 0, no block left unscanned), among them:
    - `MwErr.Bit[611]`: `conflict`, certain writers `MwLadSet` (assign) and `MwSclConst` (set, reset);
    - `MwErr.Bit[610]`: `conflict` with `possible: true`, `MwSclConst` (set, reset) by constant index against the
      variable-index writers `MwSclIndex` (assign) and `MwLadSet` (set), both `access: "indirect"`;
    - `MwErr.Bit[*]`: the same two variable-index writers;
    - `MwErr.Bit[700]`: `latch`, set by `MwLadSet` and `MwLadSet2`, reset by `MwFbdReset`.

    On the scratch, add one row for its own `TiaMcp_EnableGate_DB` (`single`, written by `Main`, `call`);
  - the same with `namePrefix: "MwErr"` and `multipleWritersOnly: true`: 13 rows;
  - without `scope`: the io report in its previous form;
  - `tia_detach`, and check that the TIA process exits.

- [ ] **Edge memory bits:** the edge bit of P/N contacts and coils and of `P_TRIG`/`N_TRIG` is written by the
  instruction, and two blocks sharing one edge bit is the same bug class. They are not counted yet. Capture a native
  LAD/FBD export first: an import of a `PContact` wired to a pin named `in` was refused (no such connection).
- [ ] **LAD/FBD ranges and instances:** `MOVE_BLK`/`FILL_BLK` ranges and FB calls on a global instance in LAD/FBD
  follow the SCL parameter names and have hand-written tests only; capture native exports.
- [ ] **Writes inside callees:** a callee that writes its `IN_OUT` parameter makes the caller's actual a certain
  writer; today every `IN_OUT` actual is a possible writer. Following the callee's own writes would settle it.

## Interrupted applies and answer size (8 December)

A field Classic screen apply outlasted `--timeout-seconds 900`; its admission stayed `outcomeUnknown` and the next
`change_apply` was refused until `engineering_admission_reconcile`. Done the same day (CHANGELOG): the worker's late
reply now settles the admission, checked natively through a Host timeout and a client cancellation
(`local.bridge.late-settlement.20261208`, [record](verification/late-reply-settlement-20261208.md)), and Classic
screen results and captures answer with their decision facts unless `detail` asks for more (offline tests and recorded
owned-fixture journals only).

- [x] **Admitted writes get the ordinary timeout:** `change_apply`, `change_restore`, `project_copy`,
  `project_upgrade`, `project_retrieve`, `tia_create_scratch`, `simulation_download`,
  `simulation_provision_scratch_credential` and `plc_station_upload` reach the worker as `mutation_dispatch`, which is
  not in `BridgeClient.LongOperations`, so they get `--timeout-seconds` instead of `--long-timeout-seconds`
  ([record](verification/late-reply-settlement-20261208.md#not-covered)). Done on 8 December: the bridge gives a
  `mutation_dispatch` the deadline of the operation its lease admitted, so these writes get `--long-timeout-seconds`;
  `library_open`, the watch fixtures and component window steps keep `--timeout-seconds`
  ([Host options](guides/deployment.md#host-options), [record](verification/long-deadline-20261208.md)).
- [x] **Stale cancellation expectations in two harnesses:** `scripts/qualify_reliability.py` (mode `cancel`, and
  `BridgeFaulted` after a timeout) and the `apply-cancel` case of `scripts/qualify_interruption.py` still expected
  `BridgeFaulted` after an interrupted call; since 7 November (PR 217) the bridge stays usable and answers
  `PreviousOperationRunning` until the worker finishes. Done 8 December. The fake-worker modes `eof`,
  `partial-frame`, `wrong-id`, `malformed` and `kill-worker` were stale too: since 20 November a fresh worker serves
  the next call. `timeout`/`cancel` now assert the refusals while the test worker holds the request, the settlement by
  its late reply and the same worker afterwards. The five lost-connection modes assert `outcomeUnknown`, a fresh
  worker and `ResourceBusy` for the retried write. 11/11 modes pass
  ([record](verification/session-reliability.md#recorded-local-result--8-december-2026)). `apply-cancel` passed
  natively on an owned scratch (`artifacts/ic08-report.json`, main checkout): `PreviousOperationRunning` after the
  cancellation, the admission `outcomeUnknown` once the Host closed, reconciliation from a fresh Host released it
  (project `verifiedApplied`).
- [ ] **A lost worker's lease release starts its replacement:** after `WorkerDisconnected`, `ProtocolMismatch` or
  `InvalidResponse` on `mutation_dispatch`, `ForwardAdmitted`'s `finally` sends `mutation_end`. The faulted bridge
  then waits up to 5 s for the old worker to exit and starts a fresh worker for it. Seen with the test worker in the
  five lost-connection modes of `qualify_reliability.py`. From the source, the real worker refuses the unknown lease
  (`MutationLeaseRequired`, ignored by the Host); not observed natively. Decide whether the release should be skipped
  once the worker that issued the lease is gone.
- [ ] **Classic decision summary and late settlement on a live Classic apply (run once on the merged build):** Host
  from the Debug builds, `--toolsets all --timeout-seconds 300 --long-timeout-seconds 900`, a short `--artifacts`
  directory, an owned TIA started with `tia_start`. Retrieve a copy of the owned fixture
  `artifacts/n26/hps/classic-rt-advanced/baseline.zap21` (main checkout) with `project_retrieve`, and take the
  `HMI_RT_1` identity from `hmi_inspect section=devices`.
  1. `hmi_classic_screen_capture` without and with `detail: "full"`. Expected: the default has `summaryProfile:
     "classic-screen-capture-v1"`, the same `contentHash` and `capture.sha256` as the full answer, `screens.count` equal
     to the full map's keys, every `identity.hmiPath + screens.paths[i]` a key of that map, and no artifact map inline.
  2. `change_prepare` `hmi_classic_screen_edit` (`classic_xml_import`) of one regular screen with its root `BackColor`
     changed, as `scripts/qualify_hmi_classic_screen.py` builds it, then `change_apply` with `checkpointSave`,
     `compile` and `save`. Expected default answer: `summaryProfile: "classic-screen-decision-v1"`, `state: "applied"`,
     `target` once, one `screens` row with state and preflight, `hmi.contentHashBefore` and `hmi.contentHash`,
     `projectSave.savedAfterApply: true`, top-level `journalPath`, `compile` counts per target, well under 20 KB.
     `detail: "standard"` returns the worker receipt (`responseDetail: "standard"`), `change_status` with `detail:
     "full"` the complete view. Note the apply's duration from the journal's `phaseTimings`.
  3. Restart the Host with `--long-timeout-seconds` below that duration (at least 5) and apply a second `BackColor`
     edit. Expected: `TimeoutOutcomeUnknown` with `details.mutationAdmission` `dispatchIntent` and `awaitingWorkerReply:
     true`; the admission file becomes `returned` without a further call; `change_status` reports `applied`; a third
     edit prepares and applies without `engineering_admission_reconcile`. `tia_start` and `project_retrieve` get the
     same long deadline: if one is interrupted, wait until its admission or the worker settles before the next call
     (`scripts/qualify_cancellation.py` shows how).
- [ ] **Post-merge reruns of the recorded interruption checks:** on the merged Debug build, each in its own owned
  scratch: `python scripts/qualify_cancellation.py --interrupt timeout --timeout-seconds 30 --tags 100 --artifacts
  <short dir>` and `--interrupt cancel --tags 100` (expected: every step passes and every admission ends `returned`,
  as in the [record](verification/late-reply-settlement-20261208.md)); `python scripts/qualify_long_deadline.py
  --artifacts <short dir>` (expected as in its [record](verification/long-deadline-20261208.md)). Offline, no Siemens
  calls: `python scripts/qualify_reliability.py --build-worker --host
  src/TiaMcp.Host/bin/Debug/net10.0-windows/TiaMcp.Host.exe` (expected 11/11).

## Drive parameter export import (8 December, #359)

`drive_parameter_import_preview` reads a TIA Compare Drives CSV, a TIA user-defined list (JSON, or a ZIP holding
it) and a SCOUT/STARTER parameter CSV from an upload, and emits a `drive_parameter_set` payload for review
([guide](guides/drives.md#importing-parameter-exports-drive_parameter_import_preview)). The parsers are tested
against golden files written for this repository, and a native run on an owned G120C scratch project carried
rows from both TIA formats through `change_prepare`/`change_apply` and read them back with `drive_observe`
([record](verification/drive-parameter-import-20261208.md), `local.drives.import.20261208`). Every input file was
written by hand from the format descriptions; none came from TIA Portal or STARTER. Genuine V21 files followed on
9 December (below).

- [x] **Genuine TIA Portal V21 exports (9 December):** a person saved the user-defined list and the parameter view of
  the owned fixture (`C:\lq\359\export-fixture`) with the V21 editor in English and German UI. V21 saves the list as
  CSV, not JSON/ZIP, and the parameter view as CSV is a fourth format; both are read (`userDefinedListCsv`,
  `parameterViewCsv`), kept as scrubbed golden files and natively applied and read back
  ([record](verification/drive-parameter-import-v21-20261209.md), `local.drives.import.v21.20261209`). The public V21
  Startdrive API offers no access to either file (G-019).
- [ ] **Genuine Compare Drives CSV and user-defined list JSON (needs the maintainer):** the V21 editor offered no
  offline multi-drive comparison (the parameter view compares only with the factory setting, and Tools > Compare does
  not accept drives) and saves the list only as CSV. If a `Value (<drive>)` comparison file appears from an online
  comparison or another tool, or a JSON/ZIP list from another version, run it with
  `qualify_drive_parameter_import.py --genuine-exports` (it uses `compare-drives.csv` when present) and add a scrubbed
  golden copy.
- [x] **Several drive objects in one hand-off (9 December):** `targets` hands off one `drive_parameter_set` items
  batch; natively applied on two G120C PN ([record](verification/drive-parameter-import-20261209.md),
  `local.drives.import.20261209`). A STARTER CSV (synthetic, code page 1252) was applied natively in the same run.
- [ ] **STARTER export into a TIA drive:** only a synthetic STARTER CSV has been applied natively (9 December); a
  genuine one needs a STARTER export of a drive type that has a TIA counterpart (G120 or S120) and a decision on how
  names from older firmware are mapped.
## Technology-object copies (8 December)

Issue #355: change kind `to_copy` copies one technology object 1..32 times through a temporary master copy and
`CreateFrom`, with the DB numbers listed in the preview ([guide](guides/engineering-workflows.md#copy-a-technology-object-to_copy)).

- [x] **Native run:** passed on 8 December, 45/45 steps (`local.technology.copy.20261208`,
  [record](verification/technology-copy-20261208.md)): drive-connected speed-axis copies disconnected and restored, a
  kept connection, positioning-axis copies with output cams into a new technology group (compiled, saved), a child copy,
  `replaceExisting`, typed refusals and an interrupted apply recovered from its checkpoint.
- [ ] **Copy the raw report into the evidence store:** the curating agent could not write to the main checkout, so
  `C:/lq/355/tc_475ab2fe/qualification.json` (SHA-256 in the evidence summary) still needs copying to
  `artifacts/evidence/local.technology.copy.20261208/`.
- [ ] **Not exercised natively:** measuring-input children, `TO_Cam` on a technology CPU, other TO families and a
  safety TO's refusal on an F-CPU fixture.
## Bulk drive-device copy (8 December)

`hardware_copy_device` (#354) copies one device without PLC software into 1..256 named, addressed and networked
copies through a temporary master copy ([drives](guides/drives.md#copy-a-drive-device-hardware_copy_device)). It passed
natively on SINAMICS G120C PN copies in an owned scratch, plus one G220 copy; an S210 copy onto the IO system failed
the compile because its drive control runs in isochronous mode (`local.drives.device-copy.20261208`, [record](verification/drive-device-copy-20261208.md)).

- [ ] **Create device user groups:** no MCP route creates a device user group, so copies can only target an existing
  one; the qualifier created its group through `DeviceUserGroupComposition.Create` in a qualification build. Offer a
  group-create change kind (or a `createTargetGroup` option) if routines need it.
- [ ] **S210 copies on an IO system:** a copy of an S210 joined to the CPU's IO system needs an isochronous cycle OB
  (MC-Servo) before the station compiles. Check whether such a project accepts the copy, or whether the copy should
  keep the source's IO system state only.
- [ ] **Other drive families:** G115D, S120 and drives inside an ET 200SP station are not exercised; the Siemens
  changelog lists copy defects for G115D and G220 in other tools, so qualify each family before claiming it.
- [ ] **Copies of a source on an IO system through a second IO connector (shared device):** refused today; decide
  whether a copy should repeat that assignment.

## Drive replacement from a reference (9 December, #372)

`drive_replace_from_reference` deletes and recreates 1..64 drives from a reference drive while each keeps its identity
([drives](guides/drives.md#replace-drives-from-a-reference-drive_replace_from_reference)); the identity capture and
restore helper (`DeviceIdentityRules`, `OpennessSession.DeviceIdentity.cs`) is meant for reuse.

- [ ] **Generation and firmware change (#368):** move that route onto the identity helper (template = the new device).
- [ ] **Safety drives:** the PROFIsafe destination restore (`Failsafe_FDestinationAddress`) is implemented but not
  natively qualified; qualify it on a drive with a PROFIsafe telegram before claiming it.
- [ ] **Other families:** only the SINAMICS G120C PN is exercised; G220, S210 (isochronous OB), S120 and drives inside
  an ET 200SP station are not.
- [ ] **Hardware identifiers:** TIA Portal assigns hardware identifiers to the recreated items; natively all twelve
  system constants of each G120C PN target changed when the freed identifiers were not the lowest free ones, and none
  when they were (`local.drives.replace-from-reference.20261209`). Report the changed constants in the readback and
  warn in the preview, and find out whether any public member can keep them.
- [ ] **`network_configure` and a directly set PROFINET device name:** the change checks writability at prepare, so
  `PnDeviceNameAutoGeneration: false` and `PnDeviceName` in one payload refuse (`AttributeNotWritable`); it takes two
  changes today. Consider ordering the writes inside one change.
- [ ] **Technology objects:** a target connected to a technology object is refused; consider disconnecting and
  reconnecting it inside the change (`to_connect` qualified in #361).
- [ ] **Telegram ranges without a controller:** telegram addresses are not in `DeviceItem.Addresses`, so their
  overlap check ignores the owning IO controller (any byte overlap counts) and the tag report scans every PLC.

## Drive IO address bands (9 December, #370)

`drive_io_address_band_plan` and `drive_address_band_move` verify the IO address band of a project's drives and move
telegram start addresses into a free range ([drives](guides/drives.md#io-address-bands-for-drives-drive_io_address_band_plan-drive_address_band_move)).
That is part 3 of #370, natively qualified on G120C PN drives ([record](verification/drive-address-band-20261209.md)); parts 1
and 2 stay open:

- [ ] **Drive restart (#370 part 1):** restarting a drive after a parameter change needs a real drive online
  (`--physical-drive-online`); this PC has none, so nothing is implemented.
- [ ] **Safety-parameter copy (#370 part 2):** copying Safety Integrated parameters between drives needs a real drive
  online for the acceptance and checksum steps; nothing is implemented.
- [ ] **Telegram ranges in the other address checks:** Startdrive telegram ranges are in `Telegram.Addresses`, not in
  `DeviceItem.Addresses`, so the collision checks of `hardware_address_set` and `drive_telegram_set` do not see other
  drives' telegram ranges. Reuse the band collection (`CollectAddressBand`) there.
- [ ] **Technology objects:** a drive connected to a technology object is refused (`TechnologyObjectConnected`);
  consider disconnecting and reconnecting inside the change, as for drive replacement.
- [ ] **Other families and several telegrams:** only the G120C PN main telegram is exercised.
- [ ] **Overlaps natively:** TIA Portal V21 refused an overlapping start address on one IO system, so the overlap
  listing (`overlaps`, `conflictingDrives`, `overlapsResolvedByMove`) is covered offline only; check it on a project
  that holds an overlap, if one can be found.

## Technology connection sets (8 December, #361)

`to_connect` takes `connections` (1..16 slots in one checkpoint), `sensorActivation`, `sensorChannel` and
`replaceConnected`; `technology_connection_catalog` maps drive telegrams to TO slots by exact address
([guide](guides/engineering-workflows.md#technology-connections), [record](verification/technology-connection-sets-20261208.md)).

- [ ] **Torque on a drive telegram:** on the G120C PN main telegram (telegram 1) Siemens refuses the torque slot. Qualify
  it on a drive whose telegram carries torque data (a supplementary telegram 750, or an S120/S210).
- [ ] **Catalog per IO system:** drive telegram addresses are matched project-wide, so the same address on drives of
  two PLCs reads as ambiguous. Resolve the IO controller of each drive and match within the selected PLC's IO systems.
- [ ] **Copy then connect through a routine:** qualified as separate changes; a routine file chaining
  `hardware_copy_device`, `to_copy` and one `to_connect` set is not yet run natively.
- [ ] **Callers that relied on the silent replace:** `composite_engineering_rebind_plan` plans `to_connect` only for
  disconnected slots and is unchanged; `qualify_motion_connections.py` now sends `replaceConnected` for a connected
  slot but was not rerun.
## Safety Integrated checksum recalculation (9 December, #353)

`drive_safety_checksum_recalculate` calls Startdrive's public `SafetyCommissioning.UpdateCheckSums()` on
third-generation drive objects behind `--enable-safety-changes`
([drives](guides/drives.md#recalculate-safety-integrated-checksums-drive_safety_checksum_recalculate),
[record](verification/drive-safety-checksum-20261208.md)). The checksum route exists; it is a feature, not an Openness
gap, and gets no register entry. [G-014](reference/openness-gaps.md#g-014-calculate-motor-and-controller-data-of-a-drive-offline)
(the motor and controller data calculation) stays open: this kind calculates no motor data.

- [ ] **A drive with configured Safety Integrated functions:** natively the call returned `true` and changed nothing on
  catalog G220, S210, S200 and S220 drives, and changed exactly p9729, p9799, p9829 and p9899 on an S210 whose
  safety enable p9604 a qualification build had set. Qualify on a copy of a project whose third-generation drive has
  configured safety functions (monitoring functions, F-DI, PROFIsafe) and record which checksum parameters change;
  the rest of `DriveSafetyChecksumRules.ChecksumNumbers` is pinned by parameter text only.
- [ ] **G120C PN and SafetyCommissioning:** the G120C PN answers `SafetyCommissioning` with an object, and the owned
  TIA ended during or after two previews that read it (other runs lost TIA without such a read, so the cause is open).
  The kind no longer reads it on drive objects without `FunctionInUse`. Find out on an isolated TIA whether reading
  it there ends the process, and what `UpdateCheckSums()` does on a second-generation drive.

## Drive copy with technology objects (9 December, #371)

`drive_copy_with_technology_objects` copies a drive device N times with the technology objects connected to it by
exact telegram address and binds each copy's objects to the copy's own drive, under one checkpoint
([drives](guides/drives.md#copy-a-drive-with-its-technology-objects-drive_copy_with_technology_objects),
[record](verification/drive-technology-copy-20261209.md)).

- [ ] **A shared object natively:** the G120C PN main telegram (telegram 1) carries no encoder data, and V21 refused a
  second object's encoder on its addresses ("Target not available"), so no object of the fixture could be connected to
  two drives. The `sharedWithOtherDrive` skip, `SharedTechnologyObjectNotMapped` and the mapped copy are covered
  offline only. Qualify them on drives with an encoder telegram (telegram 3 or 105 on an S120, S210 or G220).
- [ ] **A safety technology object:** the fixture cannot create one; the `safety` skip and `SafetyBoundary` are covered
  offline only.
- [ ] **Objects with connected children, know-how protected objects and drive objects other than the first:** covered
  offline only (`connectedChildObject`, `knowHowProtected`, `driveObjectNumber`).
- [ ] **The per-copy report in the error details:** the change pipeline replaces a failed apply's error details with
  the change view, so the per-copy progress is in the message and the `drive-technology-copy-progress` readback
  (`details.readbacks`, `change_status`), not in `details.progress`. Decide whether the pipeline should keep a kind's
  own failure details.
## Drive firmware and generation change (9 December, #368)

`device_generation_change` changes one Startdrive drive device to another catalog type identifier, gated by
`contracts/device-generation-profiles.v1.json` ([drives](guides/drives.md#change-a-drives-firmware-or-generation-device_generation_change),
[record](verification/device-generation-20261209.md)). `DeviceItem.ChangeType` on the head module worked on the G120C PN
and on the S210 6SL5310 firmware step, and was refused on the S120 CU320-2 PN, the G220 and every cross-generation pair;
those cells use the recreate route.

- [ ] **More cells:** every cell is a catalog drive without motor, encoder, axes or safety configuration. Profile real
  configurations (a G120C with a motor and macros, an S120 with motor modules, an S210 with Safety Integrated and
  PROFIsafe) on copies, and the remaining families (G115D, S200, G120 with CU250S/CU240E, S120 Integrated).
- [ ] **ChangeType refusal on S120, G220 and S210 head modules:** check whether the Startdrive editor offers the same
  firmware change on these head modules (Change device or a firmware update dialog). If it does, file a Siemens support
  case for `ChangeType` or record a gap; until then the recreate route stands in for it.
- [ ] **References to a recreated drive:** technology objects, PLC tags and program code that refer to the source are
  not rebound; the compile reports them. Rebind technology-object connections (`to_connect`) in the same change, or
  plan them with `composite_engineering_rebind_plan`.
- [ ] **Port partners and DCC:** no fixture had port interconnections or DCC charts; qualify the port restore and the
  DCC refusal natively.
- [ ] **Identity capture and restore:** the recreate route keeps its own network, port and address restore
  (`GenerationNetwork`, `GenerationPorts`, `GenerationAddresses` and the network and port parts of `GenerationCapture`
  in `OpennessSession.DeviceGeneration.cs`); move it onto the shared identity helper of #372 once that lands.
- [ ] **Restore after a TIA loss:** in one run the owned TIA ended during `change_restore` after an applied S210 change.
  The next runs restored every cell, so the cause is open.
## Siemens reply to the Openness gap submission (9 December)

Siemens technical support answered the submission of G-001 to G-015 and G-017 with the product manager's
statements; they are recorded per entry in the [gap register](reference/openness-gaps.md). These checks decide
whether an entry narrows, resolves or is withdrawn:

- [ ] **G-002 on V21.1:** check `HmiScreen` export and import natively once TIA Portal V21.1 is installed; set the
  entry to `resolved` with that record.
- [ ] **G-005 through Device/DeviceItem:** on an owned scratch, plug a further drive item (for example a motor module)
  into a SINAMICS control unit and see whether a drive object appears in `DriveObjectContainer.DriveObjects`.
- [ ] **G-009 editor claim:** check in the editor whether `FOB_RTG1` shows cross-references; Siemens says it does not.
- [ ] **G-013 language:** compile the owned fixture with an undefined block under a German UI and record whether
  `CompilerResultMessage.Description` is English; if so, `UnresolvedSymbolRules` works on every UI language.
- [ ] **G-015 safety-only compile:** check on an owned F-CPU scratch whether the editor offers a compile of the safety
  program without the standard program (for example in the Safety Administration editor); if not, withdraw G-015.
- [x] **Open questions with Siemens:** G-007 and G-008 were withdrawn on 18 December. G-007: the G120C PN had no
  motor type; after `SetMotorType` its motor data set reads and projects. G-008: answering `SafetyProgram` with
  `ConsistentDownload` loads an F-CPU into PLCSIM.
- [ ] **`drive_motor_configure` on a G120C:** qualify the change kind natively with `motorType` on a fresh G120C PN
  (direct Openness calls work, [re-run](verification/drive-motor-configure-20261108.md#re-run-of-18-december-2026)).
- [ ] **Safety program into PLCSIM:** decide whether `simulation_download` may answer `SafetyProgram` with
  `ConsistentDownload` for owned PLCSIM instances only (it refuses today); this would reopen `safety.logic_changes`
  ([re-run](verification/safety-logic-plcsim-20261101.md#re-run-of-18-december-2026)).

## Openness loading model (9 December, #374)

A spike compared the worker's `HintPath` references and own resolver with Siemens' Openness reference packages and
resolver package; all three started natively on V21 Upd3. The recommendation is to keep the status quo
([decision](plans/openness-loading-decision-20261209.md), [record](verification/openness-resolver-spike-20261209.md)).

- [ ] **V21.1:** once TIA Portal V21.1 is installed, record its registry key, installation folder and facade assembly
  and file versions (`openness_installations`), then start the unchanged worker against it (`tia_start`,
  `tia_create_scratch`) with and without `--api-dir`. Decide from that whether the worker's default needs the new key
  and whether the decision above changes
  ([questions](plans/openness-loading-decision-20261209.md#v21x-tolerance)).
- [ ] **Version guard in the worker's resolver:** `ResolveSiemens` matches by simple name only
  (`ReferenceMatchesDefinition` on .NET Framework), so it hands any requested `Siemens.Engineering.*` version the
  installed file. Keep that while V21.1 is open; afterwards decide whether to refuse other major versions there too.
## SIMATIC SD documents (14 December)

`source_upsert` `SIMATIC_SD` now reads native export headers and passes an optional `.s7res`
([guide](guides/engineering-workflows.md#import-a-simatic-sd-document)). Open:

- [ ] **Native re-import:** on an owned fixture FB with a title, network titles and a pinned number, export with
  `block_read format=simaticSd`, delete the block, re-import the unchanged `.s7dcl` with its `resources`, compile and
  compare. Repeat without `resources` and record whether TIA refuses the document or drops the texts.
- [ ] **Existing blocks:** the route refuses a block that already exists, so export, edit, re-import cannot update a block.
  Replacing one needs an override import, the block backup and a readback, like `block_import_xml`.

## Audit follow-ups (25 November)

A check of the repository, the installed server and CI on 25 November. Fixed the same day, offline tests only: the
worker session lost on an argument the worker cannot load, the queue timeout that never applied to engineering tools,
`plc_tag_usage` reading any artifact whole, unpruned Explorer HTML exports, the `HmiPreservationUnavailable`
remediation, the fixed `workerVersion`, the release gate, pinned actions and the link and PowerShell lint checks
([CHANGELOG](../CHANGELOG.md)).

- [ ] **The raw evidence store is absent from this checkout:** `artifacts/evidence/` does not exist in the main
  checkout (every file dates from 20 November), so `scripts/audit_evidence_store.py` reports 656 raw reports of 338
  evidence IDs missing and a local `scripts/Test-Offline.ps1` stops there; CI has no store and skips the audit. Find the
  store (an earlier checkout, the second workstation) and restore it, or record the loss as
  [lost evidence](#lost-evidence). `artifacts/n18b` and `artifacts/n18c` are gone as well; `artifacts/s0952` is present.
  On 26 November the curation of four new evidence IDs created the store again on LT-PRG2024-03 with only their reports;
  the earlier ones are still missing (this PC is the second workstation, so the store was not found here either).
- [x] **Native runs of the 25 November worker changes:** build a bundle from main (the installed `tia-v21` server ran
  a bundle of 23 November, 33 commits behind), then one run each (26 November: a Release bundle of `956776f4` was
  packaged, but its worker is not in the Openness AllowList, which needs an elevated `Register-TiaOpennessApplication.ps1`;
  so the checks ran on Debug builds instead and passed (`local.followups.native.20261126`, [record](verification/native-runs-20261126.md#follow-up-checks)); `QueueTimeout` refused a second call
  after 5 s during a 47 s apply): a `sim_write` row and a `change_prepare` payload
  with a repeated name (refused, session kept), a second engineering call during a long `change_apply`
  (`QueueTimeout`), an `HmiPreservationUnavailable` refusal with its `remediation`, and `tia_capabilities`
  (`workerVersion`, `physical_plc`).
- [x] **MCP surface redesign, decision:** decided 25 November to ship it in 0.9.0, the first tagged release:
  `claude/mcp-surface` was rebased onto these audit fixes and brings the `review_*` record tools, `offset`/`count`
  paging everywhere, descriptions of at most 600 characters and large output schemas as resources (catalog `0.5.0`,
  [migration table](reference/mcp-surface.md#migration-to-090)); `sim_network_mode_set` follows its conventions.
  `claude/mcp-surface-redesign` is dropped. `contracts/mcp-surface.v1.json` was re-cut from the merged surface, so the
  42 differences are gone. The `totalItems`/`pageCount` part of the paging item followed on 26 November.
- [x] **First tag and release:** `v0.9.0` was tagged on 25 November on the merge commit of PR 333 and published as a
  pre-release with the offline bundle, its hash, manifest and SPDX SBOM; the release workflow ran end to end for the
  first time (tagged-commit gate, package and strict verify, build provenance and SBOM attestation, draft). The 1.0
  tag still comes after acceptance under [release mechanics](#release-mechanics-and-policy).
- [ ] **Remaining quality gates:** the bundle has no Authenticode signature (no code-signing certificate; the hash
  list, provenance and SBOM attestations are the integrity evidence); `latest-recommended` analyzer findings await
  the rest of a clean-up before more rules become errors. Measured 26 November with a Release build of the 57
  non-net48 projects in `src/` and `tests/` plus `scripts/native/ReliabilityWorker` and `WatchWorkflow`
  (`-p:AnalysisLevel=latest-recommended -p:TreatWarningsAsErrors=false`, findings counted once per file, line, column
  and rule, compiler warnings excluded): 1,821 before the clean-up (1,825 on 25 November), 1,368 after (CA2201
  774 → 503, CA1861 421 → 357, CA1305 142 → 30; next CA1822 77, CA1825 65, CA1310 58). Left: CA2201 sites inside
  lambdas or try blocks, or reachable from product code or a handler that treats `InvalidOperationException`
  differently; CA1861 in `tests/` (349), which needs fields named by hand; CA1305 in user-facing text
  (`GraphHtml.cs`, simulated TIA messages). Ruff F401/F841/F402 were cleaned up and are part of the gate.
  Later on 26 November CA1822 (private and internal members; public constant-valued properties are reply contracts
  that System.Text.Json serializes), CA1825 and CA1310 became errors once their findings were fixed, and the 60
  CA1825 sites in net48-only worker code were fixed as well. Counted over the whole solution, net48 workers included
  (which `latest-recommended` analyzes although the gate does not): 1,678 before, 1,532 after (CA1822 170 → 143, all
  public or net48-only; CA1825 126 → 0; CA1310 61 → 0). CI also checks the whitespace of `src/TiaMcp.Core` and
  `src/TiaMcp.Host` (job `lint`); the other projects are not formatted yet.
  `Measure-Coverage.ps1` now also measures worker and Host sources linked into test assemblies and reports coverage
  per `src/` project. Measured locally on 26 November over all 45 managed suites (two full runs merged, each with one
  suite failing for environmental reasons): Core 95.8 %, Translations 98.9 %, Graph 98.5 %, OpcUa 97.8 %,
  OpcUa.Runtime 93.2 %, Host 47.4 % (suites only: the post-suite Python checks that start the Host did not run), and
  Openness.V21 95.7 % of the 8,858 lines in the 124 of its 242 files that some test assembly compiles; the other
  118 worker files are not measured.
- [x] **Found by the new tests:** `plc_physical_*` had no Host-side gate (only tool registration behind
  `--physical-plc-online` and the worker refused). Added on 9 December with the maintainer's boundary decision
  ([online access](#online-access-to-real-plcs-and-drives-9-december)): `PhysicalOnlineGate` refuses the operations in
  the tool wrappers and as the outermost layer of the engineering bridge, so routines are covered too. Closed the same
  day: the successful `runtime_unified_connect` path is tested offline end to end, `ProjectReviewStore` refuses
  malformed review XML as `InvalidSnapshot`, the worker's exported-XML reader stops at 512 levels
  (`ExportedXmlTooDeep`), and `npm run test:explorer:scale` runs the 1,000-function browser check on a synthetic snapshot.
- [ ] **Native runs of `sim_network_mode_set`** (added 25 November, decision 2): run on 26 November as a standard
  user (`local.plcsim.network-mode.20261126`, [record](verification/native-runs-20261126.md)): with no instance registered `sim_status` reported
  Softbus; the refusals (no acknowledgement, stale `expectedCurrentMode`, unknown mode) left it unchanged; the switch to
  `TCPIPSingleAdapter` read back at once (29 ms, `tcpIpReady`, no Runtime Manager restart); `sim_create` in TCP/IP
  worked; a switch while it was registered was refused (`SimulationRegistrationsPresent`); Softbus was restored. Still
  open: the administrator leg (an elevated run; the user skipped elevated steps on 26 November) and the
  Runtime-Manager-lost subscription (`OnRunTimemanagerLost`), which was not provoked.
- [ ] **Safety runners, native rerun:** `qualify_safety_changes.py`, `qualify_safety_drive_tags.py`,
  `probe_safety_kinds.py` and `probe_safety_logic.py` could not have run natively since the safety write gate of
  20 November: they did not launch the Host with `--enable-safety-changes` (fixed on 26 November;
  `qualify_unrelated_errors.py` passed natively with the fix). Rerun them once on an owned scratch F-CPU.
- [ ] **CI and repository upkeep:** the split package job (build once, five legs) still needs its first CI run to confirm
  the timing.

## Code audit follow-ups (9 November)

A whole-repository audit on 9 November found 34 items; all but the ones below landed with it (bridge queueing and held cleanups,
Host path confinement, V21 change apply/restore, runtime session locking, the shared capture store, Core store hardening and the
scripts/CI clean-up). Nothing here was qualified natively: the changes are covered by the offline suites only.

- [x] **V19/V21 shared worker loop:** merged in PR 279 (request loop, error mapping and traversal shared, `AccessDenied`/`LicenseUnavailable` mapped by exact Siemens type). The V19 worker builds against the V19 SDK on the second workstation, and the read-only V19 qualification passed there on 12 November with the same 53 stages as before (`local.tia.v19-adapter.shared-loop.20261112`); the two error mappings were not provoked natively.
- [x] **V19 native rebuild after the link fix:** the V19 worker stopped compiling when the batched capture reads (501a2fb9) made the shared `OpennessTraversal.cs` use `BatchedAttributeReads`, which V19 did not link; PR 330 links it, and the stubless worker check in CI now catches such a forgotten link. Done on 26 November on the second workstation (LT-PRG2024-03): the V19 worker built against the V19 SDK and the read-only V19 qualification passed its 53 stages, the first run of batched reads on V19 (`local.tia.v19-adapter.rebuild.20261126`, [record](verification/native-runs-20261126.md#v19-requalification)).
- [x] **Native smoke of the code-health refactoring (PR 330):** the `Prepare*`/`Apply*` change-kind extractions, the 11 `SimulationProvision` stages, the `Add*Capabilities` split, the renamed `OpennessSession` methods and the new failure reports of formerly silent catches are compiled and reviewed only. Open: `scripts/Build.ps1` on the workstation, then one native change run per family (block source/XML, hardware, HMI) and one `sim_provision`. Largely covered on 26 November by runs on Debug builds that contain PR 330 ([record](verification/native-runs-20261126.md)): `source_upsert` and `block_import_xml` (`local.block-import.readback.20261126`), `hmi_screen_create` on both Unified profiles and `hmi_classic_import` on the three Classic profiles (`local.hmi.content-fingerprint.20261126`), and provisioning refused, held and recovered (`local.platform.lifecycle.20261126`) and trusted (the download-abort probe). Hardware followed the same day on the German installation: `--slice delete-rule` (`local.hardware_changes.delete-rule.rerun.20261126`) and `--slice drive` (`local.hardware_changes.drive.rerun.20261126`).
- [ ] **UA session during a long bind, native confirmation:** decided on 10 November: the client requests a 600 s session timeout and still sends no keep-alive (no background traffic), so a session orphaned by a Host crash lives up to the server's revised timeout, at most 10 minutes. The offline suite checks the requested value only. Open: confirm on an owned PLCSIM instance that a session survives a 2-5 minute `runtime_plcsim_bind`; a server whose configured maximum session timeout is shorter still ends it. Looked at on 26 November: no runner can make a real bind last that long, and holding a session idle instead would test idle survival, not a bind; it needs a bind against a large program or a deliberately slow PLCSIM, and it is a TCP/IP run (see the D12 box for the adapter setup that blocks those).
- [x] **OPC UA fixture timing assumptions left after PR 332:** PR 332 fixed two load flakes. `qualify_diagnostic_ua_binding.py` compared the fixture's certificate log, which the Host's own token renewal changes at about 45 s. The fixture's gap and duplicate faults hit keep-alives because they were keyed on the Publish number. The four assumptions it left were closed on 26 November (offline loopback fixture only):
  - **Gap after recovery:** `subscriptionGapAfterRecovery` drops the first data message after the recovery. The recovery probe it refuses is the message after the lost one. The lost response itself (`DropPublishResponses`) is now a data message too: a lost keep-alive left nothing to Republish. That also hardens the reconnect, transfer and event-recovery scenarios.
  - **Values after the first cycle:** the data-subscription checks accept keep-alives before the first values (`SubscriptionChecks.cs`, the Python oracle `opcua_subscription_checks.py`). The keep-alive check waits up to 10 s for its row instead of 600 ms.
  - **Inputs runner:** `qualify_opcua_subscription_inputs.py` compares service evidence only, as PR 332 did for the binding runner: the request audit, sessions and in-flight counters. Its stale `keepAliveCount` default (10; 3 since 1 November) is corrected. No `.ps1` runs it on its own; `qualify_opcua_subscription.py` imports its shared check.
  - **Session timeout:** the fixture still grants 60 s by default. The five `--serve` runners ask for the Host's 600 s with the new `sessionTimeout` operation. A keep-alive request would break their "no UA service" windows, and a reconnect would change the attempt a diagnostic binding is bound to. The capture and subscription runners set 60 s again for the session their Host crash orphans, so its expiry is still observed within 75 s.
  - **Forced timing:** `TIAMCP_UA_FIXTURE_HOLD_DATA_MS` answers a new subscription's Publish requests with keep-alives for that long. Each fix was first shown failing on the old code, then passing: the managed suite and the Python oracle with the hold, a 50 s idle in the inputs runner, and a 75 s idle in the binding runner (temporary instrumentation, not committed).
  - **Runs on 26 November:** every one passed on the final tree.
    - Without forcing, three runs each: the managed `TiaMcp.OpcUa.Runtime.Tests` suite (1256-1261 checks) and the `qualify_opcua_subscription_inputs` (59), `qualify_opcua_runtime` (124), `qualify_opcua_subscription` (471-479), `qualify_opcua_capture` (219-221) and `qualify_diagnostic_ua_binding` (1983-2065) runners.
    - With `TIAMCP_UA_FIXTURE_HOLD_DATA_MS=600`, three runs each: the managed suite (1344-1346), `qualify_opcua_subscription` (476-522), `qualify_opcua_subscription_inputs` (62-63) and `qualify_diagnostic_ua_binding` (2121-2161).
    - Check counts vary between runs: the managed suite counts one check per audited wire operation, and the runners count one per tool call, status polls included.
- [ ] **UA disk-full case not executed:** `Test-RuntimeCaptureDiskFull.ps1 -UaTestAssembly` and `UaDiskFullChecks.cs` exist but need an elevated run (`Mount-VHD`).
- [x] **Native confirmation of the change-pipeline fixes:** `not_applied` after a failed checkpoint, the intent decision log and the hashed preview payload passed natively on 10 November (`local.plc_object_mutations.audit.20261110`, 390/390, [record](verification/native-audit-20261110.md)); the run found and fixed that a `not_applied` apply could not be replayed through mutation admission. `block_export`, `plc_io_map` and `plc_tag_usage` were qualified the same day (`local.read_contracts.20261110`, 187/187).
- [x] **Intent log, access denied:** a decision log that is read-only or occupied by a directory raises `UnauthorizedAccessException`; the apply now records it as `intent-log-write-failure` and the change stays `applied` (managed test with both file-system cases; not exercised natively).

## Native admission and runtime

- [x] Fresh-process PLCSIM discovery is integrated into credential provisioning and passed end to end on 24 October. [Production integration](verification/plcsim-startup-discovery-20261024.md#production-integration).
- [ ] Card staging access denied (`0x80070005`): **recurred on 26 November** (reopened, decision of 31 October); **cause found and retry widened the same day**, native confirmation under load open. Two of
  five provisioning attempts on LT-PRG2024-03 could not move the original card back after power-off: `IOException`
  0x80070005 for the whole 15 s retry budget (3 and 22 attempts), Windows Restart Manager naming no holder, Defender
  real-time protection off; the user-authorized trusted attempt then failed with `SimulationProvisionCardRestoreFailed`,
  and after the refused-TLS one `simulation_provision_recover` stopped at the reconciliation ("Memory card cannot
  contain a reparse point"; none was found afterwards and `SIMATIC_MC` was absent). The other attempts restored the
  card at the first move. Heavy concurrent builds and test runs were active during both failures ([record](verification/native-runs-20261126.md)).
  A third occurrence on 26 November ended a download-abort probe case the same way.
  Earlier: seen once for 15 s on 23 October, not reproduced in 5 instrumented runs on 1 November
  (`local.provision.card_move.20261101`). Cause ([record](verification/native-runs-20261126.md#card-staging-access-denial)): the PC runs Sophos
  Intercept X with on-access file scanning; `scripts/probe_card_lock.py` showed that renaming a card folder back right
  after a rename is refused every time for about 100 ms (10 of 10 cycles), and a plain folder for about 10 ms, while
  the artifacts folder is not in the Windows Search index. A scanner holds freshly moved folders through a file-system
  filter, which Restart Manager does not list, and under load longer. The card move now retries for up to 120 s
  (`SimulationCardMoveRetry`, 481 calls, at most every 250 ms) and the holder query names the unlisted filter; the next
  trusted provisioning restored the card at the first move. Under heavy load later the same day (the full offline
  suite, a second native runner with its own Portal and a Release build of the solution and workers running), the
  provisioning of a platform-lifecycle run without the trust flag passed with all three card moves at the first attempt
  (`retryElapsedMs` 0; run `artifacts/q26/p1`, not curated). Open: a denial that the 120 s retry absorbs has not been
  observed yet. Excluding the Host's artifacts folder from on-access scanning is an IT decision, documented as the remedy.
- [x] **Unresolved provisioning reservation:** trusted reconciliation for failed provisioning's `outcomeUnknown` admission is complete on this PC (2 November). `simulation_provision_reconcile` now also requires that the project was last saved before its pre-provision archive (with the fingerprint including the project library), that the storage outside the card matches its pre-attempt inventory by metadata with only the attempt's own and PLCSIM's runtime files added, and that the write-ahead stream never opened or armed the credential; an observer that was never created is unchanged. All five retained admissions, the checkpoint attempt's `f52861ec…` included, were released in fresh sessions with exact process exits and a fresh-Portal reopen of each original project (`local.sim.reconcile.release.20261102`, [record](verification/provision-release-20261102.md)). The updated runner's checkpoint/compile/save passed end to end in the [frozen corpus](verification/runtime-frozen-20261024.md). Opaque runtime files are bounded by metadata and the stream, never read; an attempt that may have submitted the credential stays held. The VM's ticket and zero-address entry stay under [Other native machine](#other-native-machine-vm-not-this-pc).
- [x] Native requested stop, independent worker exit, lock release and owned cleanup are qualified ([requested stop](verification/requested-stop-20261024.md), [card inventory and lock release](verification/card-inventory-and-lock-release-20261024.md), [FileStorage exit](verification/file-storage-exit-20261024.md)).
- [x] File-storage helper exit deadline: the 360 s deadline for `Siemens.Automation.ObjectFrame.FileStorage.Server.exe` is defined once in `scripts/retained_native_lifecycle.py` and used by every runner that waits for retained processes (the retained-tree lifecycle, force capture and the Test Suite scope probe), with a unit test. The 24 October recovery-only misses ran before the retained-tree path had it. The native confirmation of 1 November was inconclusive because no headless flow on the current build starts the helper; closed on that basis (decision of 1 November) and reopened if a run shows the helper again.
- [x] **Runtime UA, web and capture on a real server:** loopback fixture servers do not close `AC-recovery` for the `runtime_ua_*`, `runtime_web_*` and `runtime_capture_*` features (decision of 28 October), so they were qualified against the OPC UA and web servers of an owned PLCSIM Advanced instance in TCP/IP mode ([plan](plans/runtime-real-server-plan.md)). On 29 October all five modes (normal, server restart, Host loss during capture, UA and web write loss) passed on one frozen build with the independent oracle, logged in as the scratch's generated runtime user; the 34 runtime features are verified (`local.runtime.plcsim-tcpip.20261029`, [record](verification/runtime-real-server-20261029.md)). `runtime.physical_plc` still needs a physical PLC.
- [x] One frozen 65-case / 358-step / 478-assertion runtime run passed with an independent audit on 24 October ([frozen corpus](verification/runtime-frozen-20261024.md)).

## Engineering workstreams

- [x] **PLCSIM and engineering gaps of 29 October:** online downloads to an owned PLCSIM instance, typed CPU parameters, device and project compile, the tag-table lifecycle, PLCSIM virtual time and scaling, OB82/OB83/OB86 injection, memory reset and storage archive/retrieve passed natively (`local.engineering_gaps.20261029`, `local.plcsim_gaps.20261029`, `local.plcsim_gaps.recovery.20261029`). `change.hmi_compile` passed on 1 November on fixtures an operator configured in the editor (panels created through Openness have no start screen or Unified transfer password): TP700 Comfort and MTP700 Unified Comfort, two targets each, compile with zero errors and warnings, reopen in a fresh Host and restore from the checkpoint (`local.hmi.compile.20261101`, [fixture preparation](reference/hmi-fixture-preparation.md)). OB40 passed natively on 30 October: a DI channel's rising-edge hardware interrupt linked to OB40, and PLCSIM's injected event runs OB40 once (`local.plcsim_gaps.ob40.20261030`). V21 boundary: the CPU protection level now takes its full-access password through the credential route, but V21 refuses the level while UMAC runtime access is enabled, as on every owned scratch CPU ([record](verification/cpu-protection-20261030.md)). [Record](verification/plcsim-openness-gaps-20261029.md).

- [x] **Typed LAD/FBD:** verified on 30 October under the maintainer's verification scope (see the decision below). Inactive profiles stay disabled until candidate lineage, builder engineering, unrelated-content preservation, persistence and recovery are finished. Scoped operand/storage qualification: existing-caller insertion passed under the renumbering decision (`local.typed.insertion.20261025`) and first-network insertion into a network-free caller passes (`local.typed.insertion-first.20261026`), insertion combined with storage creation passes under its own composite contract (`local.typed.insertion-storage.20261026`), parent FBs/DBs embedding a changed FB follow a captured transitive effect on the standard (`local.typed.transitive-effects.20261026`) and software-unit/namespace routes (`local.typed.route-transitive-effects.20261027`), 24 software-unit/namespace route cases passed engineering (`local.typed.routes.engineering.20261025`), and all 80 reference route cells now pass the four engineering gates, including TOF/TP/CTU/CTD/CTUD (`local.typed.route-iec.20261026`), and 48 created-storage route cases pass (`local.typed.route-created-storage.20261026`); namespace resolution passes and duplicate-tag ambiguity is a native V21 refusal (`local.typed.resolution.20261025`). Wave 9 families (DInt/Real compare, MOVE, ADD/SUB/MUL/DIV, TONR, R_TRIG/F_TRIG) have 60 natively captured profiles (`local.typed.wave9-capture.20261027`) and 62 of 66 cases pass the four engineering gates (`local.typed.wave9.engineering.20261028`), and all 60 cells with a runtime harness pass runtime on the standard route (`local.typed.wave9.runtime.20261029`). The 8 harnessed wave 9 created-storage cells pass runtime (`local.typed.wave9-created-storage.runtime.20261029`); the 6 transitive ones are engineering-only. R_TRIG/F_TRIG global storage is a V21 boundary: a call in the same compile keeps the DB, but V21 marks it know-how protected, so no storage document can be exported (`local.typed.edge-global-storage.20261030`). The maintainer settled the typed TODO's decisions on 30 October. Cross-namespace and cross-unit FC calls pass the four engineering gates in LAD and FBD (`local.typed.crossscope.engineering.20261028`) ([native slot](verification/wave10-native-slot-20261027.md)). Every typed profile is captured on CPU 1511-1 PN V4.1. [Typed TODO](plans/typed-lad-fbd-todo.md).
- [x] **Typed runtime:** every cell with a runtime harness passes (cells that are engineering-only by design are not runtime-gated, decision of 30 October). Scoped runtime passes all 140 software-unit/namespace route cells, with the harness generated inside the DUT's unit on a freshly seeded scratch ([ledger](verification/typed-lad-fbd-route-runtime-20261026.md), `local.typed.scoped-runtime.20261026`, `.reruns`, `.local-fb`). Route FB and IEC dependent-instance effect profiles are captured (`local.typed.scoped-capture.20261026`, `local.typed.iec-effect-capture.20261026`), so every created multi-instance storage variant passes. Unit tag operands are a native V21 boundary; namespaced global DB member operands in the caller's software scope pass the four engineering gates (`local.typed.route-dboperand.20261026`). Boolean/comparison and FBD cells, independent FB state, counter signed limits/saturation/reset and timer cancellation/restart/completion pass on the standard route (all 38 cells, [typed qualification](verification/typed-lad-fbd-qualification-20261024.md)). Standard-route created storage passes runtime in all 28 cells with the captured standard IEC effect profile (`local.typed.iec-effect-standard.20261026`, `local.typed.standard-created-storage-runtime.20261026`). Native templates do not substitute for candidate lineage. [Evidence boundaries](verification/typed-p17-qualification.md).
- [ ] **PLC components:** audit native05's recovery (its artifacts are not on this PC). A fresh complete FC/DB/call/bindings installation with behavior ([fresh install](verification/component-fresh-install-20261024.md)) and installation into an existing FBD FC caller under the [title-ID decision](plans/insertion-id-renumbering-decision-20261025.md) ([existing caller](verification/component-existing-caller-20261025.md)) passed. Combined apply is on by default for the verified shapes (`--disable-library-integrate-apply` turns it off); it passed natively for a new and an existing FBD FC caller (`local.library_integrate.combined_apply.20261028`). Since 31 October four more single-feature shapes run in production: a LAD FC caller (new, or existing after its last network), an FB caller, an earlier placement in an existing FBD FC and reuse of an installed FB (`local.library_integrate.candidate_shapes.rerun.20261031`; the verified flow's regression `local.library_integrate.combined_apply.regression.20261031`; [record](verification/component-candidate-shapes-20261031.md)). Combined apply refuses before any claim when a block number the import would take is already used (`ComponentBlockNumberOccupied`) or a step checkpoint path would exceed TIA's 143 characters (`ComponentPathTooLong`). Since 1 November an FB caller with a multi-instance and a reused component verifies (`local.library_integrate.candidate_shapes.multi.20261101`; captured template `local.typed.component-storage-capture.20261101`), a caller FB with dependents (its own instance DB, embedding parents) is refused at `mutation_begin` with `DependencyProfileUnavailable` before any admission record (`local.library_integrate.candidate_shapes.dependents.rerun.20261101`), and the verified flow's regression reran (`local.library_integrate.combined_apply.regression.20261101`). Since 2 November every combination of the verified features a plan can have passes (16 cases: LAD and FBD FC and FB callers, earlier placement, reuse, the reused-FB multi-instance; `local.library_integrate.candidate_shapes.combinations.20261102`), and the dependent-DB effect is captured (`local.typed.component-effect-capture.20261102`): a multi-instance caller FB's own instance DB gains the captured member in four more shapes, while an embedding parent is still refused before admission (`local.library_integrate.candidate_shapes.dependent_db.20261102`); 23 shapes run in production, rerun at the verifying build with the regression (`local.library_integrate.candidate_shapes.verified.20261102`, `local.library_integrate.combined_apply.regression.20261102`; [record](verification/component-combinations-20261102.md)). Open: the native05 audit, blocked because its artifacts are not on this PC (only the `native05-*` review fixtures are); software units, which stay plan-only; an embedding parent of a multi-instance caller passed on 7 November through a newly captured transitive effect of the structured member (`local.library_integrate.candidate_shapes.embedding_parent.20261107`, [record](verification/component-embedding-parent-20261107.md)); its combinations with LAD, earlier placement and the caller's own DB, and a two-level chain with the parent's and the grandparent's DBs, passed the same day and run in production (`local.library_integrate.candidate_shapes.embedding_parent_combinations.20261107`, [record](verification/component-embedding-parent-20261107.md#combinations)). A fresh component with a new global DB now inserts after the last network of an existing FBD OB with preservation, compile, reopen and checkpoint restoration (`local.component.ob.20261102`). On 7 November every combination of an OB caller with a LAD OB, an earlier placement and reuse passed and runs in production (`local.library_integrate.candidate_shapes.ob_combinations.20261107`, [record](verification/component-ob-combinations-20261107.md)). Those were program-cycle OBs, yet the gate admitted every event class; since 8 November another class is plan-only until verified, and a fresh component after the last network of an FBD startup, cyclic-interrupt, time-of-day, time-delay, hardware or diagnostic error interrupt OB passed and runs in production, and so does each of these OBs as LAD, after an earlier network and with reuse (`local.library_integrate.candidate_shapes.ob_event_classes.20261108`, `local.library_integrate.candidate_shapes.ob_event_classes_2.20261108`, `local.library_integrate.candidate_shapes.ob_combinations_2.20261108`, [record](verification/component-ob-event-classes-20261108.md)), and each of the six classes with two or three of those features passed the same day (24 cases, `local.library_integrate.candidate_shapes.ob_combinations_3.20261108`); on 10 November the status, update, profile, pull/plug and rack-failure OBs passed the same eight shapes each and run in production (40 cases, `local.library_integrate.candidate_shapes.ob_event_classes_3.20261110`, `local.library_integrate.candidate_shapes.ob_combinations_4.20261110`; regression `local.library_integrate.combined_apply.regression.20261110`; [record](verification/component-ob-event-classes-20261110.md)); other event classes (programming and I/O access errors, time error, synchronous cycle, motion), and an event-class OB with a multi-instance or an embedding parent, stay plan-only. [Component workflow](guides/plc-library-integration-recipes.md).
- [x] **Libraries:** every PLC library change kind passes an exact independent snapshot diff, a fresh reopen and its own checkpoint restore in one owned two-PLC project, including update-reachability refusals and `library_save` of a failed change's partial state (`local.library_preservation.20261028`, [record](verification/library-preservation-20261028.md)); the 20 change rows and `library.types` are verified (123 cells). Protected objects and software-unit relations are qualified. Know-how protected FB types and master copies pass create, copy, instantiate and update (`local.library_protected.20261027`); V21 Openness cannot protect UDTs or export protected versions as documents. Library types in a provider unit, called from a related consumer unit, pass instantiation, the one-instance-per-device refusal and a reachability-proved update (`local.library_unit_relations.20261027`) ([27 October](verification/library-lane-c-20261024.md#protected-objects-and-related-software-units--27-october-2026)). Implementation-changing and breaking FB releases now pass with independent PLCSIM behavior, instance DB interfaces, exact stale-caller diagnostics and adapted callers (`local.library_releases.20261026`). Broader dependency, exact reuse, collision/default, lifecycle and cleanup cases, multi-PLC scope, native interruption and multi-resource recovery passed ([lane C](verification/library-lane-c-20261024.md)). [Open library checklist](plans/library-management-todo.md).
- [x] **Library follow-ups:** namespaces on library instances (TIA does not apply a software unit's namespace preset to them, [25 October](verification/library-lane-c-20261024.md#software-units-and-namespaces--25-october-2026)). An explicit namespace passed natively on an FB root (29 October) and on 31 October on a namespaced UDT reused by a namespaced FB, a namespaced master copy (`library_instantiate` now takes `namespace` for block and PLC data type master copies) and a PLC-wide update that keeps the namespaced paths (`local.library_units.namespace.rerun.20261031`, 94/94 steps). V21 resolves unqualified names in a `NAMESPACE` SCL source against the root namespace. On 1 November a UDT created alongside a namespaced FB passed (`local.library_units.namespace.dependency.20261101`, 117/117 steps): it keeps its type's empty namespace, the FB compiles, both are unchanged after a fresh reopen, and the change's checkpoint restore removes both. Protected UDTs stay a V21 boundary. [Library TODO](plans/library-management-todo.md#p1--plc-integration-and-version-workflows).
- [x] **Classic/Unified HMI:** qualify complete content preservation, compiler scope, normal lifecycle and independent lock release. Compiler scope, normal lifecycle and independent lock release passed on 1 November on the three profiles with a production HMI write (TP700 Comfort, MTP700 Unified Comfort, WinCC Unified PC RT; `local.hmi.lifecycle.20261101`, [record](verification/hmi-lifecycle-20261101.md)): every compile names only the target HMI's own scope, each Host closes by EOF with the Host, worker and owned TIA exits verified, and a new TIA process then opens the saved project read-write at the first attempt. Complete content preservation is an accepted V21 boundary (maintainer decision, 7 November 2026; see [decisions](#decisions-for-the-maintainer)): Classic `HmiTarget` has no public alarm composition and Unified has no `Screen.Export`, so those payloads are not compared ([boundary](verification/hmi-lifecycle-20261101.md#complete-content-preservation-the-v21-boundary)). On 2 November `hmi_classic_import` passed the same route (with these gates) and its interruption on the seeded WinCC RT Advanced and KTP700 Basic PN baselines, and production admits both (`local.hmi.classic-import.profiles.route.20261101`, `local.hmi.classic-import.profiles.interruption.20261102`, [record](verification/hmi-classic-profiles-20261101.md)); their fixtures have no start screen, so a desk-configured fixture would make their compile clean. Production-bridge archive retrieval, read-only inspection/reference/Explorer behavior and persistence/recovery passed for five profiles ([bridge](verification/hmi-bridge-retrieval-20261025.md)). The first write past the closed preservation gate is the Unified text-list import (change kind `hmi_text_list_import`, natively qualified on Unified Comfort and Unified PC on 31 October, `local.hmi.text-list-import.route.20261031`, [record](verification/hmi-text-list-route-20261031.md)); On 1 November two more kinds followed its precedent and accept their family's standing capture notes: `hmi_classic_import` (Classic screen and tag-table import and screen `BackColor`, TP700 Comfort) and `hmi_external_tag_create` (PLC-backed Unified tags, Unified Comfort and Unified PC). Both passed their route and interruption runs and production admits those profiles (`local.hmi.classic-import.route.20261101`, `local.hmi.external-tag.route.20261101` and their interruption records, [record](verification/hmi-gate-route-20261101.md)). Screens, other Classic object types and every other `hmi_engineering` operation stay behind the gate. [HMI plan](plans/hmi-remaining-work.md).
- [ ] **HMI authoring:** implement/qualify preserving Classic faceplates, actual Unified binding, HMI-owned UDTs, external PLC connections/tags, scripts, graphics, translations and combined PLC/HMI update recipes. Complete visual/runtime acceptance for each advertised family: Classic Comfort, RT Advanced and Basic, Unified Comfort and Unified PC (WinCC RT Professional is a recorded V21 boundary, see HMI prerequisites). Unified external PLC tag creation is done: change kind `hmi_external_tag_create` (root tags and scalar global DB members) passed natively on Unified Comfort and Unified PC and is admitted in production (1 November, see Classic/Unified HMI above). Graphics (Unified screens and screen items) is done: change kind `hmi_screen_create` (`screen_create` sized like an existing screen, `item_create` of the eight allowlisted item types) passed its route and interruption runs on Unified Comfort and Unified PC and is admitted in production (2 November, `local.hmi.screen-create.route.20261102`, `local.hmi.screen-create.interruption.20261102`, [record](verification/hmi-unified-authoring-20261102.md)); Unified graphic lists have no V21 `Create`, and their appearance needs the desk. Actual Unified binding is done: change kind `hmi_dynamization_create` (a new tag dynamization of an item property, PLC-backed or internal tag) passed on both profiles and is admitted in production (2 November, `local.hmi.dynamization.route.20261102`, `local.hmi.dynamization.interruption.20261102`); binding faceplate interfaces needs a faceplate type, which no fixture has. Scripts are done for Unified: change kind `hmi_event_handler_create` (a new script handler of a screen or item, the script stored with CRLF line ends and never executed) passed on both profiles and is admitted in production (2 November, `local.hmi.event-handler.route.20261102`, `local.hmi.event-handler.interruption.20261102`); Unified script modules have no V21 `Create`, and Classic VB scripts stay refused. V21 has no public HMI-owned UDT API ([external tags](verification/hmi-external-tag-create-20261026.md)). Combined PLC/UDT/HMI recipes are plan-only: install planning and a field-changing UDT update that refuses broken bindings with an impact report passed a prepare-only native probe on Unified Comfort (`local.hmi.plc-hmi-recipe.20261027`); combined apply stays refused ([combined recipes](verification/plc-hmi-recipes-20261027.md)). [HMI scope](plans/library-management-todo.md#p1--classic-and-unified-hmi).
- [ ] **HMI prerequisites:** obtain eligible targets for outstanding families and test optional products absent on real installations. Family-specific evidence is not interchangeable. WinCC RT Professional is no longer a prerequisite but a recorded V21 boundary (1 November): a station created in the TIA UI opens through Openness without any HMI software, and `CanPlugNew` refuses its application in every slot ([record](verification/hmi-rt-professional-20261025.md#v21-boundary--1-november-2026)).
- [x] **Hardware/remote I/O:** closed on 10 November: every family named below passed and all 29 X10 hardware rows are bound in the matrix. extend hardware families, companion layouts, controllers and shared topology. Done when the hardware kinds pass their gates on each family: S7-1500 (passed), S7-1200 and ET 200MP on a second controller (passed, `local.hardware_changes.families.20261029`, [record](verification/hardware-families-20261029.md)), ET 200SP on a second controller, shared devices (in one project and outside the project), address-changing replacements and a ring with media redundancy (passed on 1 November: `local.hardware_changes.topology.20261101`, 460/460 steps; restores and capability-profile gates in `local.hardware_changes.topology_restores.20261101`, 113/113; [record](verification/hardware-topology-20261031.md)), and a GSD device (passed on 1 November, `local.hardware_changes.gsd.20261101`, 52/52: V21 has no public GSD installation API, so an operator installed the project's own exported I-device GSD, decision of 31 October; `--slice gsd` added it, put it on the subnet and assigned it with compile and checkpoint restore). Drive devices passed on 7 November: a SINAMICS G120C PN added, put on the subnet and assigned to a second CPU's IO system with an exact snapshot diff and checkpoint restore (`local.hardware_changes.drive.20261107`). HMI devices are a boundary, not a gap: a freshly added panel never compiles clean (no start screen), so its `hardware_add` with compile is an introduced error by design; HMI hardware stays covered by the HMI routes. The reviewed writable channel attribute (`Smoothing`) and the full single-controller remote-I/O route passed (`local.remote-io.full-route.20261024`). Adding a CPU, module attributes, firmware replacement, port links and module deletion passed with two S7-1500 CPUs (`local.hardware_changes.20261028`). Physical runtime remains separate. [Network boundary](guides/network-inspection.md).
- [x] **Explorer/reviews:** fresh desktop/native transport acceptance passed on 1 November in VS Code 1.144.0 (enough under the maintainer decision of 29 October): MCP Apps negotiation and resource read, a selection answered by `project_model_details` with the identical reference, `SessionMismatch` after `tia_detach`, an independent `block_read`, and the artifact fallback for a client without MCP Apps (`local.explorer.desktop.20261101`, [record](verification/explorer-desktop-20261101.md)). SSH/VM transport stays with the VMware guest (B07). E1 hierarchy/query acceptance passed natively on 28 October (two PLCs, units, namespace collision, unsupported unit service, independent expected tree; `local.explorer.e1.20261028`) and the providers were rerun with recorded tool calls (`local.explorer.relationships.20261028`) ([record](verification/explorer-e1-20261028.md)). The configured-network, technology-connection and software-unit-relation providers, per-kind provider scope and the subnet/IO-system, watch/force-table and external-source collections passed native fixtures: `local.explorer.native-providers.20261026` (network, collections) ([provider record](verification/explorer-relationship-providers-20261026.md)). [Explorer plan](plans/project-explorer-plan.md).
- [x] **Compatibility:** One V20 LGF library now passes upgrade, archive and reopen in V21 (`local.library.upgrades-v20.20261102`); the V14 SP1–V18 corpus also reran. Firmware-version target mismatches passed on 7 November (`local.library_compatibility.firmware.20261107`, [record](verification/library-lane-c-20261024.md#firmware-target-mismatch--7-november-2026)): types authored on a CPU 1511-1 PN V4.1 instantiate into the same CPU type at V1.0, its oldest catalog firmware; Bool and 64-bit types compile there, a WString type fails compilation (`Data type WString is unknown`) without saving, like the CPU-family mismatch. Only data types are varied, not firmware-gated instructions. [Fresh record](verification/local-completion-20261102.md#library-and-component-checks). V14 SP1–V18 and V19 upgrades (`local.library_upgrades.20261024`, `local.library_vendor.20261025`), locked sources, protected FB types and master copies (`local.library_protected.20261027`) and unit destinations are covered. `local.library_compatibility.20261027` adds four cases: V13 libraries are refused before any native call; unsaved target edits are reported and saved into the checkpoint; an inherited inconsistent PLC data type is refused (`InheritedDiagnostics`); a type using LInt/LWord/LTime fails compile in an S7-1200 without saving. [Record](verification/library-lane-c-20261024.md#library-compatibility--27-october-2026). [Library matrix](plans/library-management-plan.md).
- [ ] **Scale:** the real vendor workload ran on 8 November: the seven PAL/DMC downloads (467 MB) through intake in 6 s, and 18 of 22 DMC archives (V14 SP1 to V19) upgraded into V21 in one Portal, 6,346 types in 871 s, peak 4.6 GiB (`local.library.vendor-workload.20261108`, [record](verification/library-vendor-workload-20261108.md)); the run found TIA's 143-character limit on upgraded library folders, now kept by shorter folders and a `LibraryPathTooLong` preflight, which refused four names under a 52-character root; under the Host's default root all 22 upgraded (`local.library.vendor-workload-all.20261108`). 180 of DMC V19 PLC's 218 default code blocks then instantiated and compiled on a CPU 1511 in two changes of 100 and 80 (`local.library.vendor-compile.20261108`); the 38 Modbus, SIWAREX and fbVFD_V20 types need an S7-1200, the protection password or a fixed vendor dependency. A 1,000-node FC branching tree was released, its complete closure queried in the project and the global library, published and instantiated with a clean compile on 9 November (`local.library.branching-scale.20261109`, [record](verification/library-native-scale-20261027.md#1000-node-branching-tree-9-november-2026)); closures are bounded at 1,000 versions. Open: component apply at this scale. A native 1,000-node dependency chain was released and its complete closure queried in 22.8 s (`local.library.native-chain.20261028`). Native 10,000-entry traversal, per-change checkpoint/apply cost up to 5,000 types on two PLCs, the combined 100-component import and a 150 MB vendor-sized package are measured with scoped budgets (`local.library.native-traversal.20261027`, `local.library_import_scale.20261027`). [Native scale](verification/library-native-scale-20261027.md), [import scale](verification/library-import-scale-20261027.md), [managed boundaries](verification/library-scale-20261023.md).
- [ ] **Remaining roadmap:** complete every outstanding feasible obligation in the [44-workstream release ledger](plans/release-obligations-20261015.md) and [machine-readable ledger](plans/release-obligations-20261015.json), including native diagnostics/acquisition, security, persistence, recovery and runtime gates. This priority list does not narrow 1.0 scope. The 27 October offline sweep verified 65 Host-only features (VCI, translation review, OPC UA NodeSet, AutomationML, GRAPH, offline diagnostics, uploads) and ranks the remaining offline-reachable work: [sweep record](verification/host-only-qualification-20261027.md). The [deferred rows](#deferred-rows) and the [work outside the matrix](#work-outside-the-matrix) are listed below.

## Release acceptance

- [ ] Requalify `deployment.vm_qualification` (needs the VMware guest); the other 35 demoted features are verified. See [requalification](verification/catalog-requalification-20261024.md).
- [x] Freeze the advertised V21 matrix. [`docs/plans/release-matrix.v1.json`](plans/release-matrix.v1.json) is generated from the catalog and obligation ledger by `scripts/release_matrix.py` and checked by `scripts/test_release_matrix.py`; it is regenerated with every catalog change ([current counts](STATUS.md)). Each bound cell names its evidence records and the SHA-256 of their retained artifacts.
- [ ] Close every open matrix cell. Cells are per feature and gate; a bound cell carries its evidence's profile (TIA version, CPU, firmware, language, HMI profile). Rule (decision of 1 November): no per-variant cells are added; instead every verified feature's catalog limitations name its qualified profile, and a variant beyond it (a second CPU for typed LAD/FBD, other HMI or hardware families) is qualified under its own box in this TODO or not advertised. Rows are listed by owner [below](#open-matrix-rows-by-owner); the dated results that closed earlier cells are in the [status log](history/status-log.md). The twelve `unavailable_target` rows (72 cells V21 cannot close) are blocked and do not count toward 1.0 (decision of 29 October; the five Test Suite style rows joined on 1 November).
- [x] Qualify native interruption/transport loss and uncertain-outcome reconciliation for every advertised recoverable mutation, including multi-resource recovery and no replay. The shared-admission routes are qualified: every `change_apply` route (project fingerprint, configured hardware, target-dependent) passed natively at each durable apply boundary and on Host transport loss, with exact reconciliation, no replay and checkpoint recovery (`local.engineering.interruption-matrix.20261027`); library transactions, `change_restore`, `project_retrieve`, `scratch_create`, `library_open` and simulation provisioning/download were already covered. `watch_table_apply` passes Host loss at all three Host points and worker loss at all eight native points (checkpoint, import, save, retrieve; before and after each), with exact reconciliation and no replay (`local.watch.native.20261028`). Watch creation response loss passed under Update 3 (`local.watch.creation_loss.20261028`), and the source-negative reconciler after a Host loss (`local.watch.source_reconcile.20261028`). `translation_native_apply` passes worker loss at checkpoint intent and inside the native import and Host loss during the import in default mode, plus lost import/compile/save/reopen/restore replies and a pre-dispatch interruption on the same workflow (`local.translation.native.20261028`, [record](verification/translation-native-20261028.md)); the restricted one-PLC profile passed the same three process-loss cases on 31 October (`local.translation.restricted.native.20261031`). HMI text lists: `hmi_text_list_import` passes worker loss at the checkpoint, baseline compile, import, readback, compile and save and Host loss at the checkpoint, import, readback and save on Unified Comfort and Unified PC (`local.hmi.text-list-import.interruption.20261031`, `local.hmi.text-list-import.interruption-pc.20261031`), and the managed suite abandons the Host-only `hmi_text_list_author` and `hmi_text_list_generate_set` before every publication with exact restart and no replay. HMI gate kinds: `hmi_classic_import` and `hmi_external_tag_create` pass worker loss at the checkpoint, baseline compile, native write, compile and save and Host loss at the checkpoint, write and save (`local.hmi.classic-import.interruption.20261101`, `local.hmi.external-tag.interruption.20261101`, 1 November). `project_upgrade` passes 16/16 native cases on 1 November (`local.project_upgrade.interruption.20261101`): a half-written upgrade is held without being opened, and Host loss after the native reply reconciles `verifiedApplied`. Test Suite style jobs: on 1 November TS-Q01 passed worker response loss before and after the native Run and after the checkpoint restore, each left `outcomeUnknown` and reconciled `verifiedRestored` without replay (`local.testsuite.style-q01.20261101`, [record](verification/testsuite-style-q01-20261101.md)). That is a reply lost inside a live worker, not the process termination the other routes passed; since production style execution became a V21 boundary the same day (`unavailable_target`, [record](verification/testsuite-style-q01-20261101.md#v21-boundary)), style jobs are no longer an advertised recoverable mutation, and their process loss is not required. [Coverage](verification/interruption-coverage-20261027.md).
- [ ] Complete missing feature-specific remote/VM transfer, interrupted upload/reconnect and machine-prerequisite checks. Do not repeat accepted general VM evidence without a new reason.
- [ ] Validate the intended immutable engineering package, launcher and deployment against the full matrix. An offline bundle does not establish native support or authorize installation.

### Open matrix rows by owner

Catalog `0.5.5` (the matrix's `frozenFrom.catalogVersion`, read on 26 November): 113 open cells in 37 `unqualified` rows, each row under its first owner (the matrix summary counts a shared row once per owner, so it also lists X08 with 9, L02 with 3 and L06 with 3); the matrix has 2,203 bound, 72 blocked and 3 descoped cells (the descoped cells were deferred until 25 November). Blocked rows are not listed, the descoped row is under [deferred rows](#deferred-rows). The blocker named is the one the catalog records (availability and limitations). The 29 October runs are in the [verification record](verification/native-reruns-20261029.md). Counted from `docs/plans/release-matrix.v1.json` by script on 26 November, after the [native runs of 26 November](verification/native-runs-20261126.md) bound 25 cells (the rows added from 14 to 20 November had none before); the 10 November reconciliation (catalog `0.4.180`, 28 open cells in 6 rows) is superseded by the rows added since, none of them with catalog evidence.

| Owner | Open cells | Rows | Blocker |
| --- | --- | --- | --- |
| X07 HMI | 19 | `change.hmi_classic_screen_edit`, `hmi_classic_screen_capture`, `hmi_classic_screen_compose`, `hmi_classic_tag_references`, `hmi_classic_tag_tables` | Profile-wide, visual and runtime acceptance of the Classic screen workflow |
| X13 SDK feasibility | 12 | `runtime_unified_credential_binding`, `_connect`, `_alarms`, `_alarm_acknowledge`, `_status`, `_disconnect` | A running WinCC Unified PC Runtime; not natively run yet |
| D12 Security and web | 10 | `runtime_web_download`, `runtime_web_backup`, `runtime_web_alarm_acknowledge` | A connected session whose firmware advertises the method; backup and acknowledgement also need a bound owned PLCSIM endpoint (backup in STOP); the 26 November native run was blocked by the PLCSIM adapter's network setup |
| D06 Test Suite | 9 | `testsuite_system_plan_prepare` | Operator setup (TS-Q03) |
| D09 Online diagnostics | 8 | `plc_physical_targets`, `plc_physical_online_compare`, `plc_physical_station_upload`, `plc_physical_download` | Not qualified on a physical PLC (B05) |
| D16 Physical runtime | 3 | `runtime.physical_plc` | Owned physical PLC |
| L04 Explorer and integration | 3 | `plc_tag_references` | Not natively run yet: generated-source text, compiler message wording and the DB and type exports of a restructured PLC (see the entry below) |
| L05 Qualification and libraries | 3 | `deployment.vm_qualification` | VMware guest |
| D10 Drives | 29 | `change.drive_parameter_copy`, `drives.non_public.advanced_parameters`, `drive_advanced_parameters_probe` | `change.drive_parameter_copy`: not natively run yet, needs two drive objects of one type (see [ET 200SP-hosted drives](#field-findings-from-et-200sp-hosted-drives-1-december)); `drives.non_public.advanced_parameters` and `drive_advanced_parameters_probe`: V21 refuses the composition on offline drive objects and online drive objects are untested (G-018, #369) |
| X02 Libraries | 3 | `library_locate` | Not natively run yet |
| X10 Hardware | 3 | `hardware_service_probe` | Not natively run yet: a discovery aid for the MICRO-DRIVE modules of G-017 (see [ET 200SP-hosted drives](#field-findings-from-et-200sp-hosted-drives-1-december)) |
| D14 Safety | 9 | `safety_review`, `change.safety_fio_status_block_generate` | Not natively run yet: needs an owned F-CPU fixture with F-modules, a standard module and a drive with PROFIsafe telegram 30 (see [safety program review](#safety-program-review-and-f-io-addresses-1-december)) |
| X01 Platform | 2 | `project_open.umac_login` | No catalog evidence; the 20 November check is not curated, and the global (UMC) user needs a UMC endpoint |

- **Compile-only kinds:** closed on 7 November. `fed08202` had demoted `change.plc_compile`, `change.device_compile`, `change.project_compile` and `change.hmi_compile` pending a native regression of its compile-only completion and identity/save-state fingerprint changes; all four passed it on current main (`local.compile-only.requalify.20261107`: engineering gaps 78/78, both desk HMI fixtures 31/31, X11 374/374).

- **D06 Test Suite (9 cells, 1 row):** `testsuite_system_plan_prepare`. TS-Q01 passed natively on 1 November with the operator's scope and license observations (`local.testsuite.style-q01.20261101`, [record](verification/testsuite-style-q01-20261101.md)) and verifies `testsuite_style_job_status`, `_results` and `_stop_request`. Production style execution is a V21 boundary (decision of 1 November): V21 Update 3 cannot re-check a style rule's scope at execution time, so `_execute_next`, `_recover`, `_reconcile`, `testsuite_style_plan_prepare` and `_mark_interrupted` are `unavailable_target` (35 cells, blocked; [record](verification/testsuite-style-q01-20261101.md#v21-boundary)). `testsuite_style_job_prepare`, which also queues application reviews, is verified: on 1 November two TS-Q02 cases queued the fixture case with it from a `testsuite_application_plan_prepare` review and dispatched that job through `qualification_testsuite_execute` (passed; failed, recovered and reconciled; `local.testsuite.job-prepare.20261101`, [record](verification/testsuite-job-prepare-20261101.md)). Application execution passed natively in the TS-Q02 qualification mode (`local.testsuite.application.20261030`). System execution has no qualified result profile; the historical TS-Q03 design of 1 November could not run on its workstation ([record](verification/testsuite-system-blocker-20261101.md)): a system test is an OPC UA client, which reaches a PLCSIM instance only in PLCSIM's TCP/IP mode (this PC is on Softbus); V21's `SystemTestCaseExecutor.Run` and `SetScope` take no credential, so the scratch CPU's UMAC-protected server needs guest access, which V21 Openness cannot set (an operator-made seed); and Test Suite's trust of the server certificate is unobserved. It needs a desk session. Update on 2 November: the operator authorized temporary TCP/IP mode and UI fixture creation; an owned system-test seed is saved. Anonymous server access and certificate trust still need operator setup. Update on 3 November: TS-Q03 has an exploratory qualification-only runner and Host/worker admission ([implementation and setup](verification/testsuite-system-q03-20261103.md)); native fixture import, scope, results and lifecycle remain unqualified. [Current boundary](verification/local-completion-20261102.md#test-suite-operator-seed).
- **D16 physical runtime (3 cells, 1 row):** `runtime.physical_plc` needs an owned physical PLC. The PLCSIM runtime rows passed against the real servers on 29 October ([record](verification/runtime-real-server-20261029.md)).
- **X02 libraries (3 cells, 1 row):** `library_locate` (added 30 November) is tracked by **Native check of `library_locate`** under [missing library blocks](#missing-library-blocks-after-a-compile-30-november).
- **X10 hardware (3 cells, 1 row):** `hardware_service_probe` (added 1 December) is tracked by **Native check of the two routes G-017 has not tried** under [ET 200SP-hosted drives](#field-findings-from-et-200sp-hosted-drives-1-december).
- **L05 deployment (3 cells, 1 row):** `deployment.vm_qualification` needs the VMware guest. The typed TODO's guest boxes (deploy and run both languages remotely) are tracked here (decision of 30 October).
- **X07 HMI (13 cells, 3 rows):** the Classic screen rows are described below the list; `hmi_content_fingerprint` was bound on 26 November (box below).
- **X01 Platform (2 cells, 1 row):** `project_open.umac_login` is tracked by **Rest of the 20 November native runs** under the [20 November field findings](#field-findings-from-a-physical-download-20-november). `project_save`, `project_close`, `project_archive` and `project_open_copy` were bound on 26 November (`local.platform.lifecycle.20261126`, [record](verification/native-runs-20261126.md)).
- **X13 SDK feasibility (12 cells, 6 rows):** the `runtime_unified_*` rows are tracked by **Native run of the Unified alarm tools** under the [18 November feedback](#user-feedback-on-v090-18-november).
- **D12 Security and web (10 cells, 3 rows):** box below.
- **D09 Online diagnostics (8 cells, 4 rows):** the `plc_physical_*` rows are tracked by **Real-PLC online access, qualification** under the [14 November feedback](#user-feedback-on-v090-14-november).
- **L03 Runtime:** no open cell since 26 November: `simulation_provision_status` and `simulation_provision_recover` (`local.platform.lifecycle.20261126`), `sim_prune` (`local.plcsim.prune.20261126`) and `sim_network_mode_set` (`local.plcsim.network-mode.20261126`) were bound ([record](verification/native-runs-20261126.md)).

Boxes for the rows that had none (24 November). The native checks they name are single runs, not curated
evidence; binding a row needs a run whose reports are kept, curated with `scripts/curate_evidence.py` and cited in
the catalog. The matrix was not changed.

- [x] **`project_close`, `project_archive`, `project_open_copy` (X01, 8 cells):** bound on 26 November with
  `project_save` (`local.platform.lifecycle.20261126`, [record](verification/native-runs-20261126.md)): both archive modes, both `project_open_copy`
  routes, `project_close` with and without `discardUnsaved`, `project_retrieve` of the archive. `project_archive` on a
  read-only project is refused by TIA (`ReadOnlyProject`); TIA's `Project.Archive` writes into the open project's
  folder (the 14 November "folder hash unchanged" does not hold in general), so the runner compares content. Not
  covered: UMAC-protected projects.
- [ ] **`runtime_web_download`, `runtime_web_backup`, `runtime_web_alarm_acknowledge` (D12, 10 cells):** added on
  20 November (`f36d7926`) with offline checks against a loopback fake of the Siemens manual only; no native record.
  Since 26 November `scripts/qualify_runtime_plcsim_tcpip.py --mode web-services` qualifies them (per-tool outcomes in
  the verifier; offline-tested). Its native run on 26 November ([record](verification/native-runs-20261126.md)) is blocked by the environment: the
  PLCSIM adapter had only the link-local `169.254.117.125/16` (the 29 October runs had the operator's static
  `192.168.0.10/24`); with the CPU at `169.254.117.10` provisioning failed in `GoOnline` ("Changing to online mode
  failed") before any TLS or login callback. Next: the operator restores a static address on the PLCSIM adapter
  (elevated), then rerun with `--cpu-ip` in that subnet. The run also showed that the runner hardcoded the English
  item name `PROFINET interface_1` (fixed: it finds the CPU's networked interface); the other runners that hardcoded
  TIA-generated item names (interfaces, ports, racks, the CPU display) now resolve them structurally through
  `scripts/hardware_paths.py`, and the eight runners that named the default tag table `Default tag table` (German
  `Standard-Variablentabelle`) now take the PLC scope's one table holding system constants (`scripts/plc_tag_tables.py`;
  `software_inspect` does not report Openness' `IsDefault`). Both offline-tested with German-named fixtures; the nine runners using them passed natively on the German installation on 26 November, after four fixes the runs found ([record](verification/native-runs-20261126.md#german-name-runners-and-card-staging-under-load-evening); single runs, not curated). Known risk from the mode itself: TIA's default Program_Alarm class
  needs no acknowledgement (`local.runtime.plcsim-ua-services.20261031`); a stand-in alarm does not bind
  `runtime_web_alarm_acknowledge`.
- [x] **`sim_prune` (L03, 4 cells):** bound on 26 November (`local.plcsim.prune.20261126`, [record](verification/native-runs-20261126.md)): listing,
  delete by name, by age and by size cap, archive delete, and the refusals `ownershipMarkerChanged`,
  `registeredOrSelected`, `containsReparsePoint` and `archiveReceiptMismatch`. A never-powered instance's card cannot
  be archived (`ArchiveStorageNotCreated`, -37).
- [x] **`hmi_content_fingerprint` (X07/X08, 3 cells):** bound on 26 November (`local.hmi.content-fingerprint.20261126`,
  [record](verification/native-runs-20261126.md#hmi-content-fingerprint)) on HmiSeeder baselines of all five admitted profiles: a usable repeatable hash,
  a prepare bound to it, a new hash after an applied change, `StaleRevision` for the old one, and an unknown kind
  refused (the first run found that any `hmi_*` name was accepted; fixed). The hash is the same for both HMIs of a
  profile and for both Unified kinds: it does not separate HMI targets. Not covered: desk-configured fixtures and the
  other HMI kinds.

Classic HMI screen work is **unqualified**, not deferred: X07 owns 19 open cells in
`change.hmi_classic_screen_edit`, `hmi_classic_screen_capture`,
`hmi_classic_screen_compose`, `hmi_classic_tag_references` and `hmi_classic_tag_tables` (the four tools also list X08). Native two-screen batch
success, later-member failure, reverse-order rollback, lost-response reconciliation,
fresh reopen and measured timing now pass on an owned RT Advanced fixture. The
[3 November continuation](verification/classic-screen-workflow-draft-20261103.md)
records that bounded evidence. Profile-wide acceptance, visual behavior, runtime
behavior and wider component/target coverage remain unqualified.

- [ ] **Classic broken tag references (`hmi_classic_tag_references`, added 30 November, X07/X08, 3 cells):**
  offline tests only. Qualify on an owned RT Advanced fixture with seeded broken references in screens, a
  template and a pop-up: the report finds each one (Tag and function-list Value links, structure and array
  members, quoted roots) and no faceplate interface property name; a rename batch prepared from the plan
  imports, compiles without the "tag does not exist" findings it fixed, and reads back equal; a two-batch
  rename with a recapture in between. Check natively whether a function-list `Value` open link can name a
  non-tag object (text list, graphic list, script), which the report would list as unresolved.
- [ ] **Named Classic tag tables (`hmi_classic_tag_tables`, added 8 December, X07/X08, 3 cells):** reads the
  tables it is given from their native exports, without screens. Natively checked on 8 December 2026 on an owned
  RT Advanced fixture only (see the [HMI engineering guide](guides/hmi-engineering.md#reading-tag-tables-without-a-screen-capture)).
  Still open: RT Comfort/Basic and a large HMI (tens of tables, thousands of tags) for timing and the inline
  bound; an array tag (`TagArrayMember`), which the fixture lacks; whether `hmi_classic_tag_references` should
  accept partial `tagCoverage` for a check of named tables (today it refuses anything but all tables).
  **Native check after the merge** (merged build, one owned headless TIA from `tia_start`, Host artifacts under a short
  path such as `artifacts/ht5`; the 8 December run used the branch build):
  1. Fixture: `project_retrieve` an owned copy of `artifacts/n26/hps/classic-rt-advanced/baseline.zap21` (HMI
     `HMI_RT_1` with tables `QualificationTags` and `Standard-Variablentabelle`, PLC `PLC_A`). On `PLC_A` apply
     `type_source_upsert` of UDT `StationUdt` (`Ready : Bool; Level : Int; Axis : Struct Position : Real; Done : Bool;
     END_STRUCT;`) and `source_upsert` of DB `HmiDb` with `Station : "StationUdt"`.
  2. Add tag `Station` to `QualificationTags` with `hmi_classic_import` `classic_xml_import`, copied from the exported
     `SharedValue` tag: links `Connection` `HMI_Verbindung_1`, `ControllerTag` `HmiDb.Station`, `DataType` and
     `HmiDataType` `StationUdt`, `AcquisitionCycle` `1 s`; `Length` 12 (TIA refuses any other length); members in
     TIA's own layout, each `Hmi.Tag.TagStructureMember` with `AcquisitionTriggerMode` `Visible`, `LinearScaling`
     false, empty `LogicalAddress`, `Name`, `ScalingHmiHigh` 100, `ScalingHmiLow` 0, `ScalingPlcHigh` 10,
     `ScalingPlcLow` 0, empty `StartValue` and `SubstituteValue`, `SubstituteValueUsage` `None` and an empty
     `Comment`, placed after the tag's `DisplayName` text and before its `TagValue` text, as TIA exports them. With
     names only, TIA imports but the re-export differs (`NativePreservationMismatch`, `recovery_required`); then
     import TIA's re-export (`hmi-classic-after.xml` in that change's folder) on a fresh copy instead. Take the `expectedContentHash` from `hmi_content_fingerprint` with `target` = the tag
     table's identity, not the HMI's (the HMI identity hashes another scope and prepare refuses `StaleRevision`).
     Expected: the change ends `applied` and saved.
  3. `hmi_classic_tag_tables` with `tableNames: ["QualificationTags", "Standard-Variablentabelle"]`. Expected: both
     tables in that order, `tagCoverage` the same two names; `SharedValue` with `dataType` `Int`; `Station` with
     `connection` `HMI_Verbindung_1`, `plcTag` `HmiDb.Station`, `dataType` `StationUdt`, `acquisitionCycle` `1 s`,
     `memberCount` 5 and `members` `Station.Ready`, `Station.Level`, `Station.Axis`, `Station.Axis.Position`,
     `Station.Axis.Done`; `truncated` false; `nativeMutationPerformed` false.
  4. `hmi_classic_screen_capture` (default `includeTags`) right after: each table's `contentSha256` equals the
     capture's `tagArtifacts` entry. A capture with `includeTemplates: true` and `hmi_classic_tag_references`
     `mode=report` give `nativeTagNameCount` 14 (the seven names, each also with a quoted root).
  5. Refusals: `tableNames: ["QualificationTags", "qualificationtags", "Missing"]` gives `ObjectNotFound` with
     `unknownTableNames` `["qualificationtags", "Missing"]` and `differOnlyInCase` `["QualificationTags"]`, and no
     XML is exported; `tablePrefix: "Qual"` with `tagNames: ["Station", "Nope"]` returns only `Station` and
     `tagsNotFound` `["Nope"]`; an identity from before `project_close` and reopen gives `StaleHmiIdentity`; a
     Unified HMI identity (owned copy of `artifacts/n26/hps/unified-comfort/baseline.zap21`) gives `TargetIncompatible`. Truncation
     needs more than 4 KiB of rows, which this fixture lacks: on an HMI with enough tags, `maxBytes` 4096 sets
     `truncated` and `nextStep`, and `detailArtifact` still holds every row.
  6. Timing: three alternating calls of the tool (both tables) and of the capture; record each call's `timing`
     (8 December, branch build: 0.55 to 0.59 s against 1.46 to 1.57 s, first call 0.98 s).
  7. RT Comfort and Basic: on owned copies of `classic-comfort/baseline.zap21` and `classic-basic/baseline.zap21`
     (same folder), read every table `hmi_inspect section=tags` lists; expected: rows for every tag and
     `contentSha256` equal to a capture's.
- [x] **Templates and pop-ups in a tag rename:** since the screen edit took them into scope policy v2 on
  30 November 2026, the rename plan rewrites and batches them too. Slide-ins remain `noApplyRoute`.

- [ ] **Broken PLC references (`plc_tag_references`, added 30 November, L04/X11, 3 cells):** offline tests only.
  Qualify on an owned scratch PLC: restructure a global DB (flatten a struct, remove a member, rename a UDT
  member) with SCL, STL and LAD users, compile with `plc_compile`, then check natively that (1) the generated
  source of an inconsistent SCL/STL block keeps the broken paths as written, leaves no external source behind
  and does not change the project's save state; (2) the compiler message text of a broken member path names
  the quoted path the report matches (`compileMessages` > 0), in an English and a German UI; (3) instance DB,
  type-derived DB and array DB exports give the members (or the opaque reasons) the model expects, and IEC
  timer instances stay unverifiable instead of unresolved; (4) an inconsistent LAD block's XML export either
  succeeds with its Access symbols or is listed as unscanned; (5) a rename plan's `source_upsert` change
  (payload `sourceRef`) prepares, applies with compile and leaves the block consistent; (6) whether TIA treats a
  case-only difference as an error at all (`CaseMismatch`).
- [ ] **PLC reference rename for LAD/FBD and multi-block apply:** occurrences in LAD/FBD blocks are reported as
  `noApplyRoute`; `graphical_operand_set` could rewrite them per operand. The plan's per-line `edits` and
  `baseSourceSha256` fit `source_upsert`'s `patch` mode and `items` batch (both merged 30 November), but the plan
  still emits one whole-source `source_upsert` change per block; emitting patch items in one batch is open.

### Deferred rows

No row is `deferred` any more. The last `not_implemented` row, `drives.engineering` (3 cells), was put out of 1.0 scope by the maintainer on 25 November ([decisions](#decisions-for-the-maintainer)); its ledger disposition carries `"scope": "post-1.0"` instead of a boundary, and the matrix summarizes it as `descoped`: not open, not deferred, not counted toward 1.0 and not a pass. Disposition from the catalog evidence:

- [x] `block.move` (D07, X11): V21 boundary (decision of 31 October), recorded as `unavailable_target` (ledger D07/X11) and counted as blocked. No public member moves a block, type or tag table between groups or units (the only move members are the hardware `HardwareObject.PlugMove`/`CanPlugMove`), and export/import recreation is not a move ([record](verification/block-move-feasibility-20261031.md)).
- [x] `block.software_unit.create` (D07, X11): verified on 30 October (`local.software_units.lifecycle.20261030`, 161/161 steps): the new `software_unit_rename` and `software_unit_create_from` kinds (create from a unit master copy; name conflicts refuse by default, and `MasterCopyMode.Rename`'s silent member renames are detected, refused for blocks and types). V21 has no unit copy (copy = master copy plus create-from, new identities) and no unit move (units have no user groups).
- [x] `hardware.catalog_profiles` (X10): verified on 1 November (`local.hardware_changes.topology.20261101`, `local.hardware_changes.topology_restores.20261101`): the 13 module capability profiles the hardware run captured are bundled in `contracts/hardware-catalog-profiles.v1.json`; `hardware_catalog_search` links them and attribute writes are checked against them. Types the run does not create and HSP modules not installed here have no profile.
- [x] `hardware.distributed_io` (X10): verified on 1 November with the same two records: ET 200SP on a second controller, a shared device in one project, a module outside the project, an MRP ring and address-changing replacements, with their restores, and an operator-installed I-device GSD (`local.hardware_changes.gsd.20261101`; see Hardware/remote I/O above).
- [x] `technology.motion_connections` (D13): verified on 30 October (`local.technology.motion_connections.20261030`, 44/44 steps): the encoder role on a TM PosInput module, through the two-module and address overloads, and connection replacement within one checkpoint. V21 refuses the measuring input on TM PosInput, an analog speed-axis actor and a DB-member encoder ([record](verification/motion-connections-20261030.md)); drive-telegram actor and torque stay open: the G120C on the IO system exposes no telegram device item.
- [x] `technology.version_profiles` (D13): verified on 31 October (`local.technology.version_profiles.20261031`, 74/74 steps). V21 exposes no CPU-specific technology type/version catalog, so 45 create-and-refuse cells on CPU 1511-1 PN V4.1, CPU 1511C-1 PN V2.6 and CPU 1214C V4.7 are in `contracts/technology-version-profiles.v1.json`, and `change.to_create` admits or refuses by them (an unprofiled pair needs `unprofiledAcknowledged`). Finding: without compile, a PLC's first motion object leaves `MC_Servo` inconsistent, so `change_apply` failed after the create with `FingerprintUnavailable` and `change_restore` could not recover in place; since 1 November `change_apply` refuses it with `compile=false` (`CompileRequired`, nothing written; rechecked natively with the probe's compiled motion cells, `local.technology.first-motion.20261101`).
- [x] `safety.logic_changes` (D14): closed as `unavailable_target` on 1 November (ledger D14). PLCSIM boundary recorded (`local.safety.logic_plcsim_boundary.20261101`, [record](verification/safety-logic-plcsim-20261101.md)). Changed F-logic imports through `safety_import_xml` and compiles with the safety program, and PLCSIM V8 creates an owned CPU1511F instance, but V21's offline `DownloadProvider` refuses to load the safety program into the PLCSIM memory card ("Load safety program to device"), so F-CPU RUN, F-logic behavior and F-I/O injection were not reached. The online route (`simulation_download_online`) refuses at prepare without a card from this PLC; the SafetyProgram confirmation would follow (refused by policy) but was not reached natively.
- [x] `safety.hardware` (D14): verified on 31 October (`local.safety.fparameter_discovery.20261031`, 58/58 steps; `change.safety_fparameter_set` requalified in `local.safety_changes.allowlist.20261031`, 67/67): 77 F-parameters over seven ET 200SP and ET 200MP F-module types form the allowlist `contracts/safety-fparameter-allowlist.v1.json`, and `safety_fparameter_set` writes only those. Not qualified: `Failsafe_FMonitoringtime` after its manual assignment and the ET 200MP F-DI's `Failsafe_SuppliedChannels_*`.
- [x] `drives.engineering` (D10): out of 1.0 scope (decision of 25 November; ledger disposition, matrix class `descoped`), because online access, download/upload, activation, security and safety need a physical drive (B05). The verified drive rows stay verified; the rest of this item is post-1.0 work. Mixed: `drive_observe`, `drive_parameter_set` and `drive_telegram_set` are verified on a G120C PN whose drive object is addressed by container index (`local.drives.index.20261101`, `local.drives.index-status.20261101`, [record](verification/drives-index-20261101.md)). Telegram channel resizes and the additional telegram's insert and erase passed on 7 November (`local.drives.telegram-resize.20261107`, [record](verification/drives-telegram-resize-20261107.md)); Startdrive refuses a torque telegram on the G120C, and PKW has no Openness setter. A motion TO now connects to a drive telegram through Startdrive's `Connect(Telegram)`: a real `TO_SpeedAxis` actor on the G120C main telegram, with replacement, passed on 8 November (`local.technology.drive_telegram.20261108`, [record](verification/drive-telegram-connect-20261108.md)); V21 refuses torque on telegram 1. BICO interconnections, constants and disconnections are written by change kind `drive_parameter_connect` (#367), natively qualified on 9 December on two G120C PN and a G220 (`local.drives.bico.20261208`, [record](verification/drive-bico-20261208.md)); Startdrive refuses a source on another device, and a connection between two drive objects of one device is unqualified because no fixture drive has two (G-005). Drive devices are created through `hardware_add` (`local.hardware_changes.drive.20261107`); Startdrive V21 has no member that creates drive objects. Motor projection passed on 8 November: change kind `drive_motor_configure` projected a nameplate into a G220's motor data set with readback and checkpoint restore (`local.drives.motor-configure.20261108`, [record](verification/drive-motor-configure-20261108.md)); the G220 refuses `SetMotorType` (its motor is a plugged item) and a G120C exposes no readable projection. Encoder projection is a V21 boundary on the G220: a fresh G220 reads no encoder configuration, and Startdrive refuses `SetEncoder` for HTL, terminal, D-Sub and SSI encoders with the same "use PlugNew" answer as `SetMotorType`; each attempt was restored from its checkpoint (`local.drives.encoder-boundary.20261108`, [record](verification/drive-motor-configure-20261108.md#encoder-projection)). No encoder change kind is offered. DRIVE-CLiQ appears in the Startdrive V21 public API only as motor and encoder type values; no member reads or wires its topology (8 November check), so it is a V21 boundary unless a later SDK adds one. Online access, download/upload, activation, security and safety need a physical drive (B05). Openness gap register: Startdrive has no drive-object creation (G-005), no PKW setter (G-006) and no readable G120C motor projection (G-007). Deliberately not registered, because they lack evidence of an API gap: (1) `SetMotorType`/`SetEncoder` on a G220 answer "use PlugNew to create the motor first", and the PlugNew route of the motor and encoder items is still untried; (2) DRIVE-CLiQ topology: the 8 November check found no member in `MC.Drives`, but Siemens documents wiring through `NetworkPort.ConnectToPort` ([plan](plans/expansion-plans/startdrive.md)), which has not been tried on a drive; (3) the torque telegram 750 refusal on the G120C and torque on telegram 1 of a TO are Startdrive refusals of that product, with no evidence of a missing member. Try (1) and (2) natively; register them only if the documented route fails.
- [x] `tia.multiversion` (X12): limited since 9 November (`local.tia.v19-adapter.20261109`, [record](verification/tia-v19-adapter-20261109.md)). The read-only V19 adapter (`TiaMcp.Openness.V19`, Host `--tia-version 19`, [reference](reference/tia-v19-adapter.md)) passed natively on the maintainer's second workstation (LT-PRG2024-03): discover, attach, start, project_open (.ap19), inventory, software_inspect and native-XML reads of every seeded object, with refusals and V19 Portal exits. Each other version stays an external prerequisite (B11), not a V21 boundary, and is named in the feature's limitations instead of a cell: V15.1 has an executable but no SDK at the checked location, V17 directory presence alone proves nothing, V18 and V20 are not installed here, and PCNico has no V19. A V19 change route and bundling the V19 worker are not part of the adapter.

### Work outside the matrix

Obligations with no matrix rows, or with work their bound rows do not cover:

- [ ] **D15 SiVArc:** no rows. Rule/template lifecycle, generation and preserving regeneration with exact PLC/library/HMI bindings. Blockers: B04 (SiVArc product, license and `Siemens.Engineering.Sivarc.dll` absent), B03.
- [ ] **X13 other Siemens interfaces:** its only open matrix rows are the six `runtime_unified_*` rows (see [open matrix rows](#open-matrix-rows-by-owner)); it also shares the bound `runtime_ua_call`, `runtime_ua_conditions` and `runtime_ua_history_probe` rows, and the rest of the obligation has none. A feasibility row per public SDK and workflow (including the PLCSIM V8 and OPC UA client [gaps](history/todo-closed-20261126.md#capability-gaps-found-on-29-october)), then implementation and qualification of the feasible ones. Blockers: B04, B05, B06, B11. The [feasibility table](plans/x13-feasibility.md) retains the 1 November inventory. Since then OB55/56/57 counter qualification passed; configuration subscriptions and IP observation exist; on 7 November a `sim_observe` watch reported a download's software-configuration change (`local.plcsim.observe_watch.20261107`) and `sim_record` answered a program's RDREC/WRREC (`local.plcsim.records.20261107`). On 8 November a watch reported a hardware download's hardware-configuration change, through the new `simulation_download_online` `hardware: true` (`local.plcsim.hardware_download_watch.20261108`, [record](verification/plcsim-hardware-download-20261108.md)). The time-synchronised capture modes passed on 8 November (`local.plcsim.timespan-capture.20261108`, [record](verification/plcsim-timespan-capture-20261108.md)); `Syslog.Browse` ran natively on an owned PLCSIM instance in TCP/IP mode on 8 November (`local.runtime.plcsim-tcpip.syslog.20261108`, [record](verification/plcsim-syslog-20261108.md)). On 20 November `runtime_web_download` (`Modules.DownloadServiceData`, `PlcProgram.DownloadProfilingData`), `runtime_web_backup` (`Plc.CreateBackup`) and `runtime_web_alarm_acknowledge` (`Alarms.Acknowledge`) were added with offline checks only (their D12 rows are open, box under [open matrix rows](#open-matrix-rows-by-owner)); `Plc.RestoreBackup`, the setters and the file, data-log, clock and web-application methods are not built ([feasibility](plans/x13-feasibility.md), row 16). The 3 November workstation review found CFC/DCC, V19 and ODK prerequisites on the maintainer's second workstation; PCNico lacks CFC/DCC and V19.
- [ ] **C01 PLC library and generated HMI:** no rows. PLC/UDT/version to HMI tag, faceplate and SiVArc mappings with a preserving update; combined recipes are plan-only behind the closed Unified preservation gate. Blockers: B03, B04 (SiVArc via D15).
- [ ] **X09 Teamcenter:** the supplied-review rows are bound; the native adapter (SSO, search, download, checkout/checkin with external commit reconciliation) is missing. Blocker: B10 (no nonproduction endpoint or account).
- [ ] **X05 Project Server:** the supplied-review rows are bound; the native adapter (server/project/session inventory, locks, local session commit with response-loss reconciliation) is missing. Blocker: B10.
- [ ] **X06 CFC/DCC:** GRAPH is verified. Siemens documents Openness routes for CFC (`Siemens.Engineering.CFC.dll`, "CFC Charts (Export/Import)") and DCC (`Siemens.Engineering.Dcc.dll`) for V21, and the earlier workstation lacked both products; V21's base API alone has only the `ProgrammingLanguage.CFC`/`FCP` enum members ([note](verification/feasibility-checks-20261031.md#cfc-and-dcc-x06)). On the maintainer's second workstation CFC/DCC products, public assemblies and documentation are present ([3 November inventory](verification/release-readiness-20261103.md)); PCNico has neither product nor assembly (8 November check), so the work needs that workstation. Licenses, eligible fixtures and adapters remain unqualified. Next: inspect the documented services and qualify an owned no-change export/import/compile/reopen/recovery route; a drive whose objects Openness can read is verified (`local.drives.index-status.20261101`).
- [ ] **D17 native trace:** the offline trace tools are verified; native trace configuration and lifecycle need the licensed AX package and a resolved trigger/readback route. Blocker: B06 (with B04).
- [x] **D03 category leakage:** native category requests still return every PLC row (6 rows against 5, 1 and 0 expected; [record](verification/translation-native-20261028.md#findings)), so the Host filters restricted captures by row identity and fails closed on a missing or ambiguous identity. The one-PLC `BlockCommentCategoryData` profile (contract `translation.plc-block-comments-de-DE-en-GB-main-ob1.exact.v1`) passed the restricted qualification packet (`local.translation.restricted.qualification.20261031`) and the default-mode interruptions (`local.translation.restricted.native.20261031`) on 31 October. Production admission needs both (decision of 31 October), and the loaders enforce it: the first packet gives a provisional entry, `build_translation_admission.py --finalize` adds the second, and the finalized entry admits only that scratch instance; a real project needs its own packets. The populated-Main control is now conclusive ([record](verification/translation-restricted-20261031.md)). Other categories, several PLCs and block selections stay unqualified.
- [x] **D01 external Git:** remote delivery (`vci_push`/`vci_fetch` to one Host-configured bare remote, `--git-remote`) and reviewed two-sided resolution (`vci_conflict_resolve`: take native, remote or a merged document) are qualified natively (`local.vci_git.20261031`, 202/202 steps) and Host-only (`local.hostonly.vci.git.20261031`); V21 runs the directed synchronization in both directions while both sides changed ([record](verification/vci-external-git-20261031.md)). Network remotes stay unqualified, and there is no credential route.

### Lost evidence

All re-runnable lost records were re-run on 28 and 29 October ([28 October](verification/evidence-reruns-20261028.md), [29 October](verification/native-reruns-20261029.md)); the replaced records are retired. The three library reports:

- The historical `local.library_upgrades.20261024`, `local.library_vendor.20261025` and `local.library_dmc_prerequisites.20261025` reports remain missing. Fresh upgrade, vendor-intake and DMC prerequisite runs are recorded on 2 November. Recover originals or obtain a reviewer disposition where an obligation specifically needs their bytes; replacement evidence does not recreate them. Their ignored artifact store is not in this checkout. Decided on 25 November ([decisions](#decisions-for-the-maintainer)): a reviewer disposition, not a recovery. The curated summaries of the three IDs stay in `evidence/` and are cited by `library_package_stage`, `library_package_inspect`, `change.library_upgrade` and `change.library_instantiate` (X02, L02); their raw reports are lost, and the fresh runs of 2 November stand in for them (`local.library.upgrades-v20.20261102`, `local.library_vendor.rerun.20261102`, `local.library_dmc_prerequisites.20261102`, each cited by the rows that cite the report it replaces). Where an obligation's acceptance needs the original bytes, its record names this disposition and the replacement records. The ledger has no field for evidence dispositions, so the disposition is recorded here.

## Obligation acceptance

One box per obligation group of the [release ledger](plans/release-obligations-20261015.md). A box closes when every obligation in it has the maintainer's acceptance record ([release acceptance](plans/release-acceptance.md), which also lists today's candidates and what holds the others). None is accepted. The acceptance is collected as an open item under [decisions](#decisions-for-the-maintainer).

- [ ] **F00–F03, foundations:** scope and evidence, API coverage, shared contracts, change jobs.
- [ ] **L01–L06, existing workstreams:** typed LAD/FBD, PLC components, simulator/runtime, Explorer, compatibility/scale, release CI and packaging.
- [ ] **D01–D17, domain families:** VCI through native trace diagnostics.
- [ ] **X01–X13, further families:** project lifecycle through other Siemens interfaces.
- [ ] **C01–C04, composite workflows.**

## Release mechanics and policy

- [x] **One product version source.** `Directory.Build.props` sets 0.9.0 for every assembly, the bundle name and manifest; `serverInfo.version` reports it and the catalog version moved to `capabilities.experimental["tiaMcp/featureCatalog"]`; `scripts/test_product_version.py` keeps the copies in package.json and the Add-In in step.
- [x] **CHANGELOG:** `CHANGELOG.md` keeps an Unreleased section with known limitations; the release section is cut at release time ([releasing](guides/releasing.md)).
- [x] **Release workflow:** `.github/workflows/release.yml` runs on `v*` tags only, requires a successful Explorer run and an offline run on the tagged commit in which the code jobs ran (it does not rerun them; until 25 November a docs-only push, whose offline run skips the code jobs, satisfied it), attests the ZIP's build provenance in a separate job, packages and strictly verifies the bundle, and creates a draft pre-release with the bundle, checksum and manifest; it never publishes or pushes. Since 31 October a `v1.x` tag also needs the ledger's `releaseReady` and zero open and deferred matrix cells, the build job has no write token, and the draft job verifies the uploaded ZIP itself.
- [x] **Pre-release security review:** done on 30 October ([review](verification/security-review-20261030.md)): no vulnerable NuGet or npm dependency, no critical or high finding; `SECURITY.md` has a supported-versions statement. Rerun the vulnerability check on the release candidate.
- [x] **Security review follow-ups:** the medium finding is fixed (combined library apply refuses unsupported projects before any change; `--disable-library-integrate-apply` turns it off) and the TLS pin gaps are fixed and rechecked natively (`local.online.upload.tls-hardening.20261030`); the three low items are fixed offline (1 November): a logged-in Web API or OPC UA session's requests and capture polls run outside the vault lock (login, connect and reconnect keep it while they send the secret), `watch_table_monitor` deletes the export its table read leaves, and consumers refuse an unknown vault name instead of creating its folder. Native workflow recheck passed on 2 November for logged-in PLCSIM Web API and OPC UA reads, subscriptions and capture polls using the shared credential vault (`local.runtime.plcsim-tcpip.20261102`). This exercises the revised route; it does not measure lock latency under concurrent load. The translation-reopen ownership scope is fixed (31 October audit).
- [ ] **Batch follow-ups (11 November):** three items from the native runs of `local.change-batch.items-2.20261111`, `local.safety.tag-batch.20261111` and `local.safety.fio-routes.20261111`. (1) Decided on 12 November: the refusal stays. On an F-CPU with a safety program a `tag_delete` item naming a standard tag is refused with `DependencyCoverageIncomplete`, because TIA refuses to export the generated F-runtime-group OB `FOB_RTG1` (a know-how protected SCL OB); its native cross-references were tried as a fallback and name no references (one source, none of its calls), so nothing proves it free of the name. The message now names the block's language, protection and consistency (`local.safety.drive-tags-bool.20261112`). (2) Done on 12 November: `scripts/qualify_vci_mappings.py` stopped at the preview check of `create VciFc` because the shared runner compared the echoed payload with the request, while `change_prepare` shows persisted source and XML by bytes and SHA-256 since 9 November; the runner now compares with that form and passed 202/202 on a German installation (`local.vci_git.de.20261112`). (3) Fingerprint reuse stays off by default until the [manual check](guides/engineering-workflows.md#fingerprint-reuse-between-changes) of edits made by hand in the TIA user interface is done, and no large project has been timed with batches or reuse. Decided on 25 November ([decisions](#decisions-for-the-maintainer)): it stays off by default; `--enable-fingerprint-reuse` remains an opt-in, and the manual check and the timing remain open for users who turn it on.
- [x] **PROFIsafe drive tags the safety program can read:** decided by the maintainer on 12 November (Bool bits, the earlier Word payload refused) and done: `safety_drive_tags` creates one Bool safety tag per named bit of S_ZSW1/S_STW1 (`bits: [{ word, bit, name }]`, word bit 0..7 in byte n+1); the F-compiler had rejected the earlier Word tags (`WORD` is not permitted for inputs and outputs of an F-I/O), and INT was not probed natively: Bool bits are the access the F-compiler accepted. An F-FBD network of the main safety block reads a route-created status bit and writes a route-created control bit and the safety program compiles with no new error; the rename qualification now renames that status bit instead of a fixture-made tag (`local.safety.drive-tags-bool.20261112`). The `tags` (Word) payload is refused.
- [ ] **Audit follow-ups (31 October):** three items remained on 7 November, each blocked outside this PC's software work; item (1) was decided on 25 November, so two remain: (1) the native recheck of the watch-owned Test Suite reopen runs only inside a TS-Q01 desk session, which the maintainer schedules; decided on 25 November ([decisions](#decisions-for-the-maintainer)): no session is scheduled for it, and the missing native recheck is accepted as a stated limitation under acceptance condition 4, to be written into the owning obligation's acceptance `limitations` when the maintainer accepts that obligation (no acceptance is recorded by this decision); (2) the Host's own out-of-range number refusal cannot be reached natively, because the worker reads a component-window request first, so its offline test is the only coverage (a boundary, not a gap); (3) wrong-network refusals of runtime writes stay offline-only, because producing one natively means routing a PLCSIM controller address through the real network card, where a connect would reach whatever device holds that address; it needs an isolated lab network. Everything else is done: the 20 findings of the 31 October code audit are fixed and pass the offline suites ([status log](history/status-log.md#31-october-2026)). Rechecked natively on builds with the fixes: the simulator ownership refusals (`sim_write`, `sim_state`, `sim_test`, `sim_write_signals` and `sim_area_write` on a foreign instance) in the five provisioning runs of 1 November (`local.provision.card_move.20261101`), and the PLCSIM route gate in front of `runtime_ua_call` in the TCP/IP ua-services run (`local.runtime.plcsim-ua-services.20261031`); the Test Suite fresh reopen of the scratch in the six TS-Q01 cases (`local.testsuite.style-q01.20261101`; the watch-owned branch has no native run). Test Suite system endpoint call-site qualification remains open: TS-Q03 now supplies an exploratory admission route, but no native run has reached it yet; the shared route rule ran natively in front of `runtime_ua_call`, and the call site is rechecked with a system qualification mode ([record](verification/testsuite-system-blocker-20261101.md#audit-recheck)). Found and fixed on the way (1 November, offline): the endpoint check admitted a Softbus instance, whose configured controller address the PLCSIM adapter can still route with nothing listening; it now refuses with `PlcsimEndpointUnreachable`. Rechecked natively on 2 November ([record](verification/audit-paths-20261102.md)): generated-source reads under exclusive access report `projectModifiedBefore`/`After` and every preview `isModified` (`local.read_contracts.20261102`); `to_delete` and `hardware_delete` refuse `compile=false` before the checkpoint (`local.technology.to-delete-compile.20261102`, `local.hardware_changes.delete-rule.20261102`); translation fixture and reopen stages keep scratch status for the owned fixture and do not grant it to an admitted project after a default-mode import (`local.translation.restricted.empty.20261102`, `local.translation.restricted.native.20261102`); `block_rename` and `block_delete` refuse `compile=false` before the checkpoint, every preview reports `isModified`, and after a failed apply `change_prepare` refuses another change on the project with `RecoveryRequired` naming it, while a change prepared before the failure is refused before its checkpoint by the fingerprint check (`FingerprintUnavailable` on the inconsistent block) (`local.plc_object_mutations.audit.20261102`, 374/374); the apply-side guard itself is not reached sequentially, since a failed apply always changes the fingerprint, and covers a change still checkpointing, applying or restoring. The route gate for `runtime_ua_write`, `runtime_web_write` and RUN/STOP passed on the owned PLCSIM TCP/IP route (95/95, `local.runtime.plcsim-tcpip.route-gate.20261101`); wrong-network refusals remain offline-only. Not run natively, accepted as a stated limitation (decision of 25 November, item (1)): the watch-owned Test Suite reopen. The cross-worker adoption route for `qualify_translation_import.py --resume-root` is closed as a boundary (2 November): no route is built, because the fresh worker would have to grant watch ownership of a fixture it did not create, which the 31 October rule (a reopen keeps, never grants) forbids, and no open item needs it; natively a fresh worker resumes a closed fixture and its next capture is refused (`ProjectIsolationRequired`, `local.translation.adoption-refusal.20261102`). Decided and fixed on 1 November (offline): the two JSON hashers (the Host's `CanonicalJson` and component-window `NativeHash`, and the worker's Newtonsoft `SharedMutationHash`) now share one RFC 8785 form, pinned by [shared vectors](../fixtures/canonical-json/vectors.v1.json) in both runtimes, with exact integers beyond 2^53 and older stored hashes handled as in [hashes stored before RFC 8785](reference/engineering-capture-identities.md#hashes-stored-before-rfc-8785); rechecked natively in the second round (`local.component.canonical-hash.20261101`, with PR 186): a complete component window dispatched every child with requests holding a non-ASCII key and text and the literals `1e3` and `2.2250738585072012e-308`. Found and fixed on 2 November (offline): a request number beyond the double range (`1.8e308`) was refused by the worker before it read the request id, so the Host saw `ProtocolMismatch` and refused every later call until a restart; the worker now refuses it with `InvalidRequest` and keeps the connection. Rechecked natively on 2 November with PR 190 and this fix (`local.component.canonical-hash.20261102`, [record](verification/audit-rechecks-20261101.md#canonical-hash-live-with-pr-190-2-november)): an advance request with `1.8e308` refused with `InvalidRequest`, the window unchanged and the next advance dispatched on the same Host; every child of the window dispatched with `1.7976931348623158e308` (double.MaxValue) added to the probe. Open: the Host's own range refusal runs only offline (the worker reads a component-window request first), and the earlier stored forms are not exercised by a fresh store. Symbolic output writes, fixed on 1 November (offline): `sim_write`, `sim_write_signals`, `sim_test` step writes and `diagnostic_plcsim_write` refuse a symbol whose PLCSIM tag-list area is the output area with `InvalidRequest`, as `sim_area_write` refuses outputs, before anything is written ([guide](guides/simulation.md#outputs-are-read-only)); rechecked natively on 1 November on an owned instance (`local.sim.output-refusal.20261101`): an output tag refused by `sim_write` (quoted and unquoted), in a `sim_write_signals` batch and in a `sim_test` step, nothing written and no report saved, a marker, a DB member and an input still written; rechecked natively in the second round (`local.sim.output-refusal-2.20261101`): `diagnostic_plcsim_write` refused an output tag of a case, alone and beside a marker, with nothing written, and wrote an input and a marker tag; `sim_write` and `sim_write_signals` refused the member `"SigOutStruct".A` of a structured output tag (PLCSIM reports the tag and its members in the area `Output`). Array elements of a structured output tag passed both write-refusal routes with eight output bytes unchanged in the 99-step rerun of 2 November (`local.plcsim.output-arrays.20261102`). The other smaller findings are fixed offline (1 November): Web API passwords are checked without a managed string copy, `File.Replace` error 0x498 finishes the rename, revision and VCI callback records are renamed write-through and no longer written in place, a crash during a vault's first write no longer locks it, `sim_observe` event times are UTC, and scans archive finished records in every store, component windows included, so a store past 10,000 records shrinks. Fixed on 1 November (offline): a Test Suite fresh reopen gives scratch status back only to the project that held it, so a watch-owned project no longer gains it; a Web or OPC UA session now records the adapter Windows routed its endpoint through at `runtime_web_connect`/`runtime_ua_connect`, and writes, method calls and RUN/STOP require the PLCSIM adapter both then and at the request, so a session opened to a physical PLC stays refused after the PLCSIM adapter becomes the best route; the positive PLCSIM route passed natively in TCP/IP mode (`local.runtime.plcsim-tcpip.route-gate.20261101`), while wrong-network refusals remain offline-only.
- [x] **Audit/review follow-ups (1 November):** the code-only minors deferred by the reviews of the 31 October–1 November work were fixed in [#174](https://github.com/Sparkz400/TIA_MCP/pull/174); the paths their native runs had not reached were rechecked natively in [#196](https://github.com/Sparkz400/TIA_MCP/pull/196) and [#198](https://github.com/Sparkz400/TIA_MCP/pull/198), and the cross-worker adoption route is recorded as a boundary in the box above. What remains of both reviews is listed there (checked 7 November).
  - **F-I/O tag addresses:** `tag_create`, `tag_set` (`LogicalAddress`), `tag_table_import_xml`, `vci_synchronize` WorkspaceToProject and a project-ward `vci_conflict_resolve` of a tag table refuse an address in an F-I/O range at prepare (`SafetyBoundary`); `library_instantiate` refuses a tag-table master copy while the PLC owns any F-I/O range, since V21 exposes only a master copy's content names (offline, 1 November). Rechecked natively on 1 November on a CPU 1511F-1 PN with ET 200SP F-DI (`local.safety.fio-routes.20261101`, [record](verification/audit-rechecks-20261101.md)): `tag_create`, `tag_set`, `tag_table_import_xml`, `vci_synchronize` WorkspaceToProject (SimaticML, the only VCI format V21 offers a tag table) and `library_instantiate` of a tag-table master copy refused an F-DI input address at prepare with no tag changed, and their bit-memory counterparts applied, the master copy on the standard CPU. Closed in the [second round](verification/audit-rechecks-20261101.md#second-round-the-open-items) of 1 November: `software_unit_create_from`, which brings a unit's tag tables unread, now applies the master-copy rule too; `vci_conflict_resolve` take=remote of a reviewed two-sided conflict whose remote side moves a tag onto `%I0.0`, and `software_unit_create_from` of a unit master copy into the F-PLC, refused natively with `SafetyBoundary`, and the unit copy applied on the standard CPU (`local.safety.fio-routes-2.20261101`). The finding of run fr_eeb8be6f (TIA creates a master-copy tag whose name the scope already uses as `McProbe(1)` and `library_instantiate` reported applied) is fixed: the readback compares the created tags with the scope's names before the create and fails the change with `MutationVerificationFailed`, natively for `library_instantiate` (`McProbe(1)`, `McSpare(1)`, restored from the checkpoint) and for `software_unit_create_from`, which renamed a copy's `UnitTag` to `UnitTag(1)` beside its template unit (`local.library.tag-collision.20261101`). Update on 2 November: merged conflicts and unit-copy refusals passed in the 87-stage corpus; block/SCL/VCI absolute-I/O guards passed the 94-stage regression with native SCL and FBD input-bit fixtures. Other widths, peripheral operands and spellings remain managed-only ([record](verification/local-completion-20261102.md#simulator-and-release-controls)).
  - **First motion object:** `change_apply` refuses a PLC's first motion object with `compile=false` (`CompileRequired`) before the checkpoint (offline, 1 November). Rechecked natively on 1 November (`local.technology.first-motion.20261101`, [record](verification/audit-rechecks-20261101.md)): on a CPU 1511-1 PN V4.1 without technology objects the preview flagged `TO_PositioningAxis` 10.0, `compile=false` refused with no checkpoint and nothing changed, the virtual axis applied compiled, and a `TO_ExternalEncoder` after it applied without compile and restored; the probe's rerun with compiled motion cells gave the same 45 cells and restored every accepted one in place. Nothing of this item stays open; the rule's other motion families and CPUs are covered offline.
  - **Hardware, natively on 2 November** (`local.hardware_changes.refusals.20261102`, 199/199 steps, [record](verification/hardware-refusals-20261102.md)): `--slice refusals` refused the MRP port-link rule both ways (a ring role on a port linked to a non-ring port, NotInRing on a port linked to a ring port), a direct PLC-to-PLC shared access, a channel write the module's profile declares read-only and a write the I-device GSD head's bundled versionless profile does not declare, each with nothing changed; it applied and restored an address-changing replacement whose start moved from byte 0 to 4 and the `sharedDevice` disconnect, and a second owned scratch took the module the first project set `OutsideOfProject`. The run found that no `sharedDevice` disconnect could compile (V21 fails a submodule left assigned to the leaving PLC): fixed, the disconnect now gives that PLC's `sharedSubmodules` to the one remaining PLC; the catalog search named no versionless profile: fixed. The GSD device itself passed on 1 November (`local.hardware_changes.gsd.20261101`). Still open, and why: a firmware matching no versionless profile is offline only (the installed GSD has one DAP with one firmware); V21 checks nothing across projects, so the second project's head, interface, ports and server module stay assigned in both; a disconnect with more than one remaining PLC now names the PLC that takes the leaving PLC's modules (`remainingOwnerPath`), natively with three PLCs on 7 November (`local.hardware_changes.shared3.20261107`, [record](verification/hardware-shared3-20261107.md)).
  - **OPC UA, not native:** acknowledgeable alarms and a lost `runtime_ua_call` response on the real server; restore and reopen of `alarmsAndConditions`. Central alarm management has no typed setting route (it was on in the scratch).
  - **Project upgrade, not native:** V15.1, V17, V18 and V20 sources and UMAC-protected sources. V21 Openness cannot create or save an older project (`ProjectComposition.Create` and `Project.Archive` take no version, `ProtectProject` protects only the open V21 project; 2 November, [record](verification/audit-paths-20261102.md#project-upgrade-sources)). **V19 and locked sources passed on 9 November** (`local.tia.v19-adapter.20261109`, [record](verification/tia-v19-adapter-20261109.md)): on the second workstation `V19ProjectSeeder` created an owned V19 fixture with V19 Openness; its project folder and `.zap19` archive upgraded, compiled cleanly and equal their V19 exports object by object, and the folder held open in a V19 Portal is refused with `SourceLocked`. V19 Openness has no `Project.ProtectProject` at all, so UMAC-protected sources need a project protected in the TIA UI. Other versions still need their installation or supplied fixtures, never a user project. The interrupted upgrade passed 16/16 on 1 November (`local.project_upgrade.interruption.20261101`).
  - **Translation (closed 2 November):** the worker side of a finalized restricted entry ran natively (`local.translation.restricted.finalized.20261102`): both loaders accepted the unbound 25-proof entry and `translation_native_capture` kept its category scope, and a prepare from the capture was refused (`TranslationAdmissionMismatch`), because the default-mode packet that finalizes an entry imports its one admitted edit, so a final entry's baseline is spent before it is installed (by design; an import needs a new packet's scratch). An empty (header-only) restricted import, the Host-filtered `AlarmClassDisplayNameCategory` capture, imported natively in qualification mode (`local.translation.restricted.empty.20261102`). The restricted pipeline had stopped on current main: the admission scripts compared the Host's RFC 8785 hashes with the earlier form; fixed and rerun end to end (`local.translation.restricted.qualification.20261102`, `local.translation.restricted.native.20261102`; [record](verification/audit-paths-20261102.md#translation)).
  - **VCI (closed 2 November):** `vci_workspace_inspect`'s per-mapping `contentSha256` is covered by the read-contract rerun of 2 November (`local.read_contracts.20261102`, [record](verification/audit-paths-20261102.md#vci_workspace_inspect-contentsha256)): two mapped blocks with distinct hashes, equal on a second read, and only the edited block's hash changed. A remote over 100,000 entries stays refused until it is repacked: decided on 2 November as a documented limit of the link scan that runs before receive-pack (`GitLimitExceeded`; `git gc` packs loose objects and refs; [VCI Host workflow](reference/vci-host-workflow.md)), pinned by an engineering check of the bound.
- [x] **Contract freeze:** a public compatibility policy for the tool surface: which tool names, input/output schemas and error codes 1.0 freezes, and how they may change afterwards. The [policy](plans/contract-freeze-policy.md) was accepted on 8 November with all 13 recommendations and takes effect at 1.0. Built the same day ([enforcement](plans/contract-freeze-policy.md#enforcement)): the catalog's `deprecation` field, the tool reference's **1.0 contract** column (303 frozen and 8 experimental advertised tools), the surface baseline [`contracts/mcp-surface.v1.json`](../contracts/mcp-surface.v1.json) with `scripts/mcp_surface.py check` in the offline run, the generated [error registry](reference/error-codes.md) (1,003 codes, 212 stable) and the `release.yml` surface gate. The baseline is re-cut on the release candidate.
- [ ] **Release candidate:** re-run the required regression on the frozen candidate and publish upgrade, recovery and rollback instructions ([1.0 checklist](history/1.0-release-checklist-20261013.md)).
- [x] **Explorer performance evidence:** warm/cold timings, memory and payload sizes next to the existing 1k/10k/50k tree and 500-node graph measurements ([1.0 checklist](history/1.0-release-checklist-20261013.md)). Measured on 1 November with `benchmark.cjs` and `browser-performance.mjs`: at 50k the cold/warm first viewport is 83/60 ms, the first cached search 4.1 ms, a 200-row search page 64,655 bytes and the snapshot 10.2 MB; every target holds ([record](verification/explorer-performance-20261101.md)). Timing the view inside a desktop MCP Apps host needs the desk; transport over SSH/VM stays with B07.
- [x] **Vendor inputs:** all seven original PAL/DMC ZIPs were recovered byte-for-byte and native intake reran (`local.library_vendor.rerun.20261102`). The original missing reports remain [lost evidence](#lost-evidence); replacement runs are separately retained. [Record](verification/local-completion-20261102.md).
- [ ] After full acceptance, choose the version, create the tag, write release notes with exact limitations, and attach the verified package, license and integrity manifest.

## Online access to real PLCs and drives (9 December)

The maintainer removed the project boundary that kept physical download, upload, going online and online drive writes
out of the MCP ("remove that boundary", 9 December). Online access is in scope behind off-by-default Host options; the
target-identity, acknowledgement, credential and worker-ownership guards stay
([real PLCs](reference/physical-plc-online.md#guards)). Nothing here is qualified on physical hardware.

- [x] **Docs and Host gate (PLC side):** README, SECURITY, STATUS, the wiki and the reference pages state the new scope;
  the Host refuses `plc_physical_*` without `--physical-plc-online` before the worker (`PhysicalOnlineGate`); online
  compare, station upload and download take the long deadline (`--long-timeout-seconds`), since a download ends with
  the PLC and an ordinary timeout left its outcome unknown. Offline tests only.
- [ ] **Bench qualification of the PLC side:** tracked by **Real-PLC online access, qualification** under the
  [14 November feedback](#user-feedback-on-v090-14-november), with the open TLS-callback and `StopModules` findings
  under the [20 November field findings](#field-findings-from-a-physical-download-20-november). Blocker: B05.
- [x] **Online drive read (SD-06), offline tests:** `drive_online_targets` and `drive_online_read` behind their own
  Host option `--physical-drive-online` (separate from `--physical-plc-online`, gated in the Host like it): an explicit
  device name, route and configured address per call, named parameters only, online drive objects compared with the
  project's, nothing written ([real drives](reference/physical-drive-online.md)). Fake-bridge and rules tests only.
- [x] **Online drive writes (SD-07), offline tests:** `drive_online_parameter_set` (expected current value per row,
  each write sent once and read back, no retry or restore), `drive_online_activation_set`, `drive_online_ram_to_rom`
  (its own call; the only caller the IL guard allows), `drive_online_download` and `drive_online_upload` (into the open
  project, never saved), behind `--physical-drive-online`; Safety Integrated, reset and save parameters refused
  ([real drives](reference/physical-drive-online.md)). Fake-bridge, rules and IL-guard tests only.
- [ ] **Bench qualification of online drive access:** the items under
  [bench qualification](reference/physical-drive-online.md#bench-qualification) (which item carries each online
  service per drive family, readback timing, RAM-to-ROM through any drive object, download options and questions,
  persistence after power-off, the upload address, TLS, UMAC). Blocker: B05.
- [x] **Non-public advanced parameters (#369), offline reads:** `--enable-non-public-composition` (off by default,
  unsupported, experimental) admits `drive_observe` `advancedParameters` and `drive_advanced_parameters_probe`
  through `GetComposition("AdvancedParameters")`. It is refused in the Host and the worker without the option,
  reads only, and labels every row `provenance: nonPublicComposition`
  ([drives](guides/drives.md#non-public-advanced-parameters-unsupported-experimental), gap G-018). Natively on V21,
  the name is refused on an offline `DriveObject` (`EngineeringNotSupportedException`, G120C PN, S120 and S210), so
  the fallback reads nothing there; online drive objects are untested ([record](verification/drive-advanced-parameters-20261209.md)). The rows stay unverified and
  experimental.
- [ ] **Probe `AdvancedParameters` on an `OnlineDriveObject` (bench drive; follow-up of #369, needed by #370's
  restart):** V21 refuses the name on an offline `DriveObject` (three families, gap G-018). Online drive objects are
  untested, because no physical drive was attached. The V21 metadata documents `GetComposition` on
  `OnlineDriveObject` and types its `Parameters` as `DriveParameterComposition`. The restart route #370 cites,
  `SetAdvancedParameters(("p972", 1))`, is not an Openness member but a helper-library extension of SINAMICS SDC.
  On a bench drive, call `GetComposition("AdvancedParameters")` once per online drive object through
  `drive_online_read`, behind `--physical-drive-online` and `--enable-non-public-composition`. Record
  available/absent/error and whether `p972` is found, and read nothing else. Record the result in G-018 and
  #370. If the composition exists, the online read keeps the two gates and labels, and SD-07's write refusals
  stay in force until #370 decides the restart write. Blocker: B05 (no physical drive).
- [ ] **Writes that need the non-public composition (#370 and the BICO work):** the restart (`p972`) and the
  BICO reconnection use this fallback through the features that own them. #369 adds no write.

## Decisions for the maintainer

Collected on 24 November from the items named in each box; the options are the ones recorded there unless a box
names another source. The maintainer decided six of the seven on 25 November (moved under Decided below); one is
open. The Openness loading model was added on 9 December.

- [ ] **Obligation acceptance, F00–C04.** None of the 44 obligations is accepted; only the maintainer sets
  `releaseAccepted: true`. Per obligation, the options under the acceptance
  [conditions](plans/release-acceptance.md#when-an-obligation-can-be-accepted) are: accept it once its four conditions
  hold, with its work outside the matrix closed or accepted as a stated limitation, or leave it open. The candidate
  list there (2 November) predates catalog `0.4.189`: L03, X01, X07, X08, X13, D09 and D12 now own open cells as well.
  This box closes with the five boxes under [obligation acceptance](#obligation-acceptance), which record each group.
- [ ] **Openness loading model (#374, added 9 December).** Keep the `HintPath` references and the worker's own resolver
  (recommended), adopt Siemens' resolver package for loading, or adopt the reference packages and the resolver. The
  resolver and its `Siemens.Collaboration.Net*` dependencies are object code whose licence grants use but not
  distribution, so options 2 and 3 would put Siemens DLLs into every bundle, against the README policy and the
  `Package.ps1` guard; they also need written permission from Siemens first
  ([decision](plans/openness-loading-decision-20261209.md#licence-and-bundling)).
Decided:

- [x] Bind first-use TLS trust for provisioning to an approved certificate hash? Decided on 25 November: option (b),
  per-attempt trust stays as documented (one attempt on one owned empty CPU, with `trustOwnedEmptyCpuCertificate`
  authorized per attempt); no expected-hash parameter and no separate certificate observation step are built. Context:
  **P2 — Maintainer decision: bind first-use trust to an approved hash?** under the
  [18 November feedback](#user-feedback-on-v090-18-november).
- [x] An explicit, acknowledged PLCSIM network-mode switch tool? Decided on 25 November: yes, build it (option (b)).
  Until it is built and qualified the mode stays an operator step; the work is the open box **PLCSIM network-mode
  switch tool** under the [14 November feedback](#user-feedback-on-v090-14-november).
- [x] 1.0 scope of `drives.engineering`. Decided on 25 November: option (b), out of 1.0 scope. Online access,
  download/upload, activation, security and safety need a physical drive (B05); the drive rows verified without one
  stay verified. Recorded as a ledger [disposition](plans/release-acceptance.md#dispositions) with
  `"scope": "post-1.0"` (a scope decision, not a V21 boundary); the matrix summarizes its 3 cells as `descoped`, which
  do not count toward 1.0 and are not a pass. Context: [deferred rows](#deferred-rows).
- [x] Fingerprint reuse between changes on by default? Decided on 25 November: option (a), it stays off by default;
  `--enable-fingerprint-reuse` remains an opt-in. Context: item (3) of **Batch follow-ups (11 November)** under
  [release mechanics](#release-mechanics-and-policy).
- [x] Disposition of the three lost library reports (`local.library_upgrades.20261024`,
  `local.library_vendor.20261025`, `local.library_dmc_prerequisites.20261025`). Decided on 25 November: option (b), a
  reviewer disposition; the originals are not recovered, and the fresh runs of 2 November stand in where an obligation
  needs the evidence. Recorded under [lost evidence](#lost-evidence).
- [x] TS-Q01 desk session for the watch-owned Test Suite reopen. Decided on 25 November: option (b), no session is
  scheduled for it; the missing native recheck is accepted as a stated limitation under acceptance
  [condition 4](plans/release-acceptance.md#when-an-obligation-can-be-accepted), to be written into the owning
  obligation's acceptance `limitations` when the maintainer accepts it. This decides that item only; it accepts no
  obligation (only the maintainer sets `releaseAccepted`). Context: item (1) of **Audit follow-ups (31 October)** under
  [release mechanics](#release-mechanics-and-policy).
- [x] HMI complete content preservation. Decided on 7 November 2026: an accepted V21 boundary, not a 1.0 gate. Classic `HmiTarget` exposes no public alarm composition and Unified has no `Screen.Export`, so those payloads are not compared; every admitted HMI write keeps its family's documented preservation checks and capture notes ([boundary](verification/hmi-lifecycle-20261101.md#complete-content-preservation-the-v21-boundary)).
- [x] Typed verification scope. Decided on 30 October: a second CPU and the wave 9 software-unit/namespace route profiles are their own boxes, not gates; runtime acceptance covers every cell with a runtime harness, not the cells that are engineering-only by design; the VMware guest boxes move to L05. `change.graphical_typed_edit` is verified; its two pre-curation records moved to [the 30 October retired list](history/catalog-evidence-retired-20261030.json).
- [x] Whether a production Unified text-list import/restore route may pass the closed HMI preservation gate. Decided on 31 October (delegated): yes, for text lists only, with export-compare preservation, checkpoint restore and its own interruption qualification; screens and every other Unified object stay behind the gate. The route is change kind `hmi_text_list_import`, natively qualified on Unified Comfort and Unified PC the same day (`local.hmi.text-list-import.route.20261031`); its compile rule is that the import leaves the device's Error/Warning diagnostics unchanged (the fixtures keep two transfer-password errors), and a Host loss holds the admission for review.
- [x] Decisions the maintainer delegated on 31 October ("you decide"):
  - `block.move` is a V21 boundary: no public member moves a PLC block; only hardware has `PlugMove` (disposition `unavailable_target`, see [deferred rows](#deferred-rows)). If a later SDK adds a route, the row reopens.
  - `HistoryRead` on the PLC's OPC UA server is a V21 boundary, after the native two-call confirmation (done the same day).
  - The TP700 Comfort 15.0 refusal is a documented limitation of `project_upgrade` (V21 dropped the device type), not a blocked row.
  - CFC/DCC is blocked by the missing products (B04), not a V21 boundary, and stays open toward 1.0.
  - Card staging `0x80070005` closes as "not reproduced in 5 instrumented provisioning runs" on the new diagnostics and reopens on recurrence (closed 1 November).
  - Restricted translation category profiles get production admission only after the D03 native run and the translation interruption cases pass in restricted mode (both passed 31 October).
  - GSD installation is a V21 boundary; an operator-installed GSD is accepted as the prerequisite of the GSD-device step.
- [x] Further delegated decisions of 31 October on the new routes: the technology version gate runs in the worker, which resolves the CPU, and unprofiled pairs need the explicit `unprofiledAcknowledged` opt-in; `safety_fparameter_set` writes only the discovered allowlist, and the SIL-name deny rule stays; a structured `project_upgrade` failure releases its admission (a lost reply still needs reconciliation) and the upgraded project stays open, with no save or compile option; `runtime_ua_conditions` stays read-only although it calls ConditionRefresh, which its description states; the native side of a VCI three-way comparison is the base package plus the live export hash, and take remote or merged overwrites unsynchronized block edits only with a checkpoint and an explicit preview statement; combined apply refuses an occupied block number at prepare, keeps its step archives within TIA's path limit without a subst drive, and ignores a difference in the version comment alone for reuse identity (recorded in the preview), while curated component evidence comes from clean reruns.
- [x] Decided on 1 November (delegated): `hmi_classic_import` and `hmi_external_tag_create` get production admission on the profiles whose route and interruption runs passed (classic-comfort; unified-comfort and unified-pc), with the Classic import limited to screens and tag tables; the Unified PC route runs on the seeded HmiSeeder baseline until a configured one exists; the Classic import target readback keeps the PLC import normalizer (`DocumentInfo`, export-local IDs, formatting), every other export stays `Created`-only; WinCC RT Professional is a recorded V21 boundary, since Openness neither creates nor exposes it (no matrix row).
- [x] Decided on 1 November (delegated): the FileStorage deadline item closes as implemented in every runner, since no headless flow on the current build starts the helper; `safety.logic_changes` gets one bounded online-route probe on an F-CPU before it closes as `unavailable_target`; the tag-address writers without the F-I/O rule are follow-ups (see [audit/review follow-ups](#release-mechanics-and-policy)); the Classic preservation gate and the Unified `external_tag_create` apply may follow the text-list precedent (both did and are verified: `hmi_classic_import`, `hmi_external_tag_create`).
- [x] Decided on 1 November: production Test Suite style execution is a V21 boundary, and no operator-based production profile is offered. V21 Update 3 offers no API to re-check a style rule's scope at execution time, so a production run cannot prove the scope it executed. `testsuite_style_job_execute_next`, `_recover`, `_reconcile`, `testsuite_style_plan_prepare` and `_mark_interrupted` are `unavailable_target` with ledger dispositions; the TS-Q01 qualification mode passed (`local.testsuite.style-q01.20261101`). `testsuite_style_job_prepare` stays open because it also queues application reviews.
- [x] The three block-protection rows were blocked only for "no Host-to-worker protected credential route", a repository gap (V21 has `PlcBlockProtectionProvider` and `PlcBlockWriteProtectionProvider`). Decided on 29 October: build the route for 1.0; the rows count as open work again.
- [x] Should `--enable-library-integrate-apply` become the default, now that combined apply passed natively for its verified shapes? The maintainer left it to the coordinator on 29 October: yes, combined apply is on by default for the verified PLC recipe shapes (as with the force-table edits); other shapes keep refusing.
- [x] Confirm that the items under [Not a 1.0 gate](#not-a-10-gate) are not 1.0 gates. Confirmed on 29 October.
- [x] Confirm the per-variant cell rule under [Release acceptance](#release-acceptance). Decided on 1 November (delegated): accepted; no per-variant cells, and verified features name their qualified profiles in their limitations.
- [x] Whether one MCP Apps desktop product closes the Explorer roundtrip. Decided on 29 October: yes, VS Code is enough.
- [x] Whether live monitoring and active forcing are out of scope, as the D02 ledger entry said without a recorded decision. Decided on 29 October: no, both are 1.0 scope.
- [x] How the six `unavailable_target` rows (37 cells V21 cannot close) count toward 1.0. Decided on 29 October: they stay blocked and do not count toward 1.0; the matrix summarizes their cells as `blocked`. They are `change.block_protect`, `change.block_unprotect` and `change.block_write_protection_set` (no Host-to-worker protected credential route), `change.call_connection_set` (V21 refuses an Access without a wire or on two wires), `change.project_attributes_set` (V21 declares the attributes read-only) and `change.hmi_engineering` (behind the closed preservation gate). The same day the two OPC UA reference-namespace kinds joined them, because `ReferenceNamespaces.Create` terminates TIA V21 Update 3 (8 rows, 49 cells). The three block-protection rows left the blocked set on 29 October, when their credential route was built (qualified 30 October), so the count was 5 rows, 31 cells. `block.move` and `safety.logic_changes` joined on 1 November, so the current count is 7 rows, 37 cells. Each row's disposition is in the ledger's `dispositions`.
- [x] The OPC UA login for the real-server Tasks 4–5; guest access is not settable through V21 Openness. Decided on 29 October: the scratch's generated runtime user, decrypted into a run-owned Host vault and retired at the end; the real-server runs used it for OPC UA and the Web API.
- [x] Whether library updates may widen their scope beyond `entireSelectedPlc`. Decided on 29 October: yes; the narrower and wider scopes V21 supports, forced downgrade and per-instance version assignment are now in scope ([library TODO](plans/library-management-todo.md#p1--plc-integration-and-version-workflows)).
- [x] Whether `plc_station_upload` may trust the owned, empty PLCSIM CPU's TLS certificate on first use, as credential provisioning does (`trustOwnedEmptyCpuCertificate`). Decided on 29 October: yes, as an explicit opt-in bound to the owned instance.
- [x] Whether `plc_station_upload` may answer a TLS challenge `Trusted` when it offers no certificate. Natively (29 October) V21 offered none to all three upload challenges (initial selection `NonVerified`, "certificate not matching"), so the first-use pin could not apply. Decided on 29 October: "Allow, owned PLCSIM only". With `trustOwnedSimulationCertificate` (opt-in, default off) and only for an adapter-owned, ticket-bound local PLCSIM instance, such a challenge is accepted and recorded as unauthenticated TLS. Its identity comes from the ownership checks, not from a certificate. One certificate keeps the pin rule; more than one, no opt-in, or any other target still refuses.
- [x] Whether production Hosts may dispatch force-table document edits now that `local.watch.force-edits.20261029` qualifies them. Decided on 29 October: yes, for the qualified kinds (ForceValue, Address and DisplayFormat fields, comment, clone, delete); reorder and the Name field stay with the qualification harness.

## Not a 1.0 gate

These items cannot close under "no 1.0 until the TODO is fully closed": the VM items apply only if work resumes on that machine, and the process items recur. They do not count toward 1.0 (maintainer decision, 29 October).

### Typed LAD/FBD variants

- [x] **Typed: a second CPU** (not a gate for `change.graphical_typed_edit`): a capture on that CPU, profile IDs without the fixed `v21.fw41.` prefix and CPU-distinct effect manifests ([typed TODO](plans/typed-lad-fbd-todo.md)). Done on 2 November for CPU 1513-1 PN V4.1 (6ES7 513-1AM03-0AB0): profile ids, native folder and effect manifests now carry the order number and firmware of any CPU but the first; four owned scratch captures gave 36 profiles, 8 templates and the FB/IEC/transitive effect manifests of the base families (`local.typed.second-cpu-capture.20261102`), and 102 standard-route cases pass the four engineering gates there (`local.typed.second-cpu.engineering.20261102`, [record](verification/typed-second-cpu-20261102.md)). Not advertised on that CPU: the wave 9 families, the software-unit/namespace routes, cross-scope calls and runtime.
- [x] **Typed: wave 9 profiles on the software-unit and namespace routes** (not a gate): 120 route profiles for DInt/Real compare, MOVE, ADD/SUB/MUL/DIV, TONR and R_TRIG/F_TRIG. Captured in four owned runs from the software-unit baseline, audited and promoted on 2 November (`local.typed.wave9-route-capture.20261102`); all 124 route cases (local storage and existing global TONR, LAD and FBD) pass the four engineering gates (`local.typed.wave9-routes.engineering.20261102`, [record](verification/typed-wave9-routes-20261102.md)). Edge global storage stays a V21 boundary; created TONR/edge storage on the routes and their runtime are not advertised (no route IEC effect members for `TONR_TIME`/`R_TRIG`/`F_TRIG`).

### Other native machine (VM), not this PC

Its guard registry and evidence are not here.

- [ ] Resolve native dispatch admission there. The startup timeout left ticket `090f8915a47c401eb70201c452af2585` unresolved because complete process-tree capture was unavailable. Preserve historical tickets and failed outcomes; do not replay uncertain operations or bypass the guard. [Native checkpoint](verification/native-resume-20261023.md).
- [ ] Reconcile the VM's uncertain registration/write/restoration outcomes around its zero-address entry. [Runtime plan](history/runtime-proof-todo.md).
- [ ] Explain the added post-RUN card `.info` inventory and prove complete project/card and PLC preservation. On this PC no `.info` appears and the post-RUN change is one identical pattern ([card inventory](verification/card-inventory-and-lock-release-20261024.md)); the VM observation stays open.

### Recurring process

- [ ] Review subsequent dependency PRs, especially native NuGet changes, and perform applicable SDK/runtime qualification.
- [ ] Require independent reviews when additional contributors participate.
