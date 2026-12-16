# Offline engineering changes

![Prepare, preview, checkpoint, apply and verify. Checkpointing saves current project edits; uncertain outcomes require explicit recovery.](../assets/engineering-workflow.svg)

The V21 worker implements prepared changes for standard blocks, data types, tag tables, selected hardware and network configuration, technology objects, and a separate safety-block XML import path. These are offline engineering operations. They do not download, force values, change a CPU state, or accept passwords. Runtime and simulator tools are separate.

The installed Siemens API, CPU, firmware, options, project state, protection and licenses still determine whether an individual operation succeeds. A supported code path is not evidence that every hardware catalog item, technology object or safety configuration has been qualified. Native integration results are saved under `artifacts/`.

## Prepare, apply, inspect

`change_prepare` accepts `projectName`, an optional exact `plcPath` from inventory, `kind`, `payload`, and an absolute `artifactDirectory`. The MCP host supplies its configured `artifacts/changes` directory. Preparation reads the target, validates the import scope or attribute subset, exports available originals, computes a fingerprint, and writes a preview and journal. It does not change the project.

Preparation returns `changeId`, `previewHash`, `preview`, `journalPath`, and `state: "prepared"`. Review the preview's effects, original exports, source/XML content and warnings before application.

`change_apply` requires these explicit arguments:

```json
{
  "changeId": "<prepared change ID>",
  "previewHash": "<exact returned hash>",
  "idempotencyKey": "<unique key for this intended application>",
  "checkpointSave": true,
  "compile": true,
  "save": true
}
```

`checkpointSave` is required and must be `true`; `false` or a missing value refuses with `InvalidRequest`. `checkpointSave: true` **saves the entire current in-memory project**, including previously unsaved user edits, before creating `before.zap21`. Siemens requires a saved project for archiving. The worker will not apply a mutation unless that archive exists and its SHA-256 has been recorded. `save: true` after mutation requires `compile: true` and passed compile verification.

To run changes of different kinds in a fixed order and save once at the end, use a [routine](routine.md) (`TiaMcp.Host.exe --routine` or `routine_run`). A routine prepares and applies each step through this same path, with `save: false`. Because of the checkpoint save described above, each step's checkpoint also saves the earlier steps.

### Unsaved edits that are not this tool's

Someone may be editing the same project in the TIA editor while a change is prepared. Their unsaved edits would be saved by the checkpoint too. Every change result therefore carries `projectSave.unsavedEditsNotByThisTool`, a warning, not a refusal:

- `true`: the project has unsaved edits that no change, save or recorded read of this worker session left. `change_prepare` says that `checkpointSave` will save them, `change_apply` that it saved them. Ask the user before applying.
- `false`: the project has no unsaved edits.
- `null`: undetermined; `basis` says why. Usually this worker session left unsaved edits itself (`thisSessionLeftUnsavedEdits`), for example a change applied with `save: false` or a failed change, and edits made on top of them cannot be told apart. `saveStateUnavailable` means the save state could not be read.

`projectSave.unsavedEdits` gives the assessment at prepare (`atPrepare`) and right before the checkpoint save (`atCheckpoint`). Each has a `basis`, the save state it compared with (`lastLeftByThisSession`) and a `note`. The field sits beside the hash-bound preview, not in it; `preview.isModified` is unchanged.

The signal is TIA's `Project.IsModified` and `Project.LastModified`, read the same way for every change kind. The worker records them, per TIA process and project path, whenever it leaves a project:

- after each `change_apply`, including a failed one past the checkpoint save, and library changes;
- after `project_save`;
- after a call that left a saved project modified: `simulation_download` (its compile runs on the in-memory project), the owned PLCSIM online calls, `cax_export`, `device_inventory`, `device_inventory_export`, `project_text_export`, `library_update_check` and the generated-source formats of `block_read` and `type_read`.

Change fingerprints are not compared, because they differ by kind: `hmi_classic_screen_edit` fingerprints its screen scope (`ClassicScreenCapturedFingerprint`) and the other kinds the project content (`EngineeringFingerprint`). A save outside the worker changes `LastModified`, so the edits after it count as someone else's.

Limits:

- The record lives in the worker process. After a worker restart, earlier unsaved edits count as not this tool's.
- That TIA sets `IsModified` for every edit in its editor is not natively verified yet ([TODO](../TODO.md)).
- Library change results (`library_*` kinds) do not carry the field. Their previews keep `unsavedTargetEdits`, which says only whether unsaved edits are present ([library management](library-management.md)).

### Large inputs and summary results

A long SCL source or a full LAD block XML does not have to be pasted into the call. `source_upsert` takes `sourceRef` instead of `source`, and `block_import_xml` takes `xmlRef` instead of `xml`. The reference is either:

- a committed upload, `upload:<id>` from `artifact_upload_begin`/`chunk`/`commit`, or
- a file below the Host's artifact directory, relative to it or absolute, such as an earlier `block_read` export you edited, or
- since 15 December 2026, `{path, sha256, bytes?}`, the shape artifact results report: the Host refuses it with `ArtifactChanged` unless the file still has that SHA-256 (and byte count).

A path outside the artifact directory refuses with `ArtifactPathDenied`; its message names the directory, so copy or export the file there, or upload it.

The Host reads at most 2 MiB of UTF-8 text (a BOM is dropped), inlines it as `source`/`xml` and records `payload.inputReference` with the reference, byte count and SHA-256. The worker then treats it exactly like inline text: the preview, its hash and `requested.scl`/`requested.xml` cover the exact bytes, so later changes to the referenced file do not affect a prepared change. Once the text is persisted as that prepared input file, `preview.payload` shows `source`/`xml` as `{bytes, sha256}` of its UTF-8 text rather than repeating it (Classic screen edits keep the text, which their reconciliation re-reads). Links and junctions, paths outside the artifact directory, both forms at once and a reference on another kind are refused.

`change_prepare`, `change_apply` and `change_status` return a summary (`responseDetail: "summary"`) by default:

- `changeId`, `state`, `previewHash`, `stages`, `progress`, failures and recovery paths;
- from the preview: kind, project, `isModified`, warnings, effects, targets, backups with path and SHA-256, and intent conflicts;
- `payload` with every string over 1 KiB replaced by its length and SHA-256, so you can match it to what you sent. A request part the summary already shows is kept once (since 15 December 2026): with `preview.items`, `payload.items` becomes `{omitted, sha256, count, see: "preview.items[].payload"}`, and a source patch's `patch` (in `payload` and in each item's `payload`) becomes `{omitted, sha256, see}` pointing at its unified diff in `sourcePatch.diff`. The SHA-256 is that of the part's JSON. On the field run a `source_upsert` patch batch carried each item's edits three times;
- `compile` counts per target with up to 20 error messages, and `baselineComparison` with introduced and resolved findings.

`omitted` names the fields left out. Pass `includeDetails: true` to any of the three tools for the full view; the journal at `journalPath` always keeps everything.

A Classic screen edit (`hmi_classic_screen_edit`) summarizes to its decision facts (`summaryProfile: "classic-screen-decision-v1"`): `target` names the project, device and HMI once; `screens` lists each screen by its path below `target.hmiPath` with operation, readback state and preflight counts; `compile` has the counts per target with up to 20 errors, the baseline and the finding delta; `hmi` the content hashes before, after and after the save and the gate; `projectSave` the save flags; `readbacks` the role and path of each readback artifact; and, as in every change summary, `journalPath`, `progressPath` and the state, stages, failure and recovery fields. `detail: "standard"` returns the worker's Classic receipt (preview, compiler listing, HMI evidence without native XML), `change_status` with `detail: "full"` the complete view.

### Reporting progress

Every change result and `change_status` carry `progress`:

- `projectEditComplete`, true once the change is applied and saved, or restored
- `milestones`: prepared, checkpoint saved, recovery archive created, project changed, readback verified, compiled, compiler succeeded, saved; each `done`, `notReached`, `skipped`, `pending` or, for the compiler, `yes`/`no`/`unknown`; `readbackVerified` can also be `notRecorded`, `differs` or `exportFailed`. `readbackVerified` is `done` when the change recorded a verified readback stage: `attribute_readback_verified` after an attribute write such as `tag_set`, or a stage ending in `_verified` or `_verified_after_save`. On an applied change it is `skipped` for a compile-only kind, which writes nothing to read back, and `notRecorded` for a kind that checks its result inside the mutation without recording a stage, or for `block_import_xml` applied without `compile: true` (its content readback runs only after a compile); `notRecorded` does not mean the check was left out.
  - `block_import_xml` compares every imported block with its re-export after the compile ([content readback](#block-import-content-readback)). An equal readback is `done`. `differs` means TIA exported a block that is not the supplied one. `exportFailed` means no exported block differs, but TIA refused to export at least one block, which was therefore not compared. Either way the milestone's `blocks` lists each block with its `firstDifference` or `exportFailure` (at most 10, `blocksOmitted` counts the rest), and `summary` names the first one. The change itself stays applied: TIA imported and compiled it.
- a one-line `summary`
- `notCovered`, a reminder that repository work, MCP qualification and the running build are separate questions

`change_status` of a change the worker no longer holds, after a worker restart for example, rebuilds `progress` from the saved journal. It leaves `progress` out while the journal shows `checkpointing`, `applying` or `restoring`, because the outcome of such an attempt is unknown.

`change_status` with `progressOnly: true` reads the progress receipt while a change runs. It reports `currentPhase` with its elapsed time, and a `phaseFingerprint` that changes only when the state or a phase changes. An unchanged fingerprint means there is nothing new to tell the user.

A change with `items` also writes `batchProgress` into the receipt before each item and once after the last, during preparation (`stage: "prepare"`, phase `batch-items-prepare`), the apply preflight (`preflight`) and the writes (`write`): `completedItems`, `totalItems`, `currentIndex` (the item running now, null when the phase is done), `elapsedMilliseconds` since the phase's first item, `lastItemMilliseconds`, `averageItemMilliseconds`, `estimatedRemainingMilliseconds` (a plain extrapolation) and `updatedAtUtc`. Each update replaces `progress.json` atomically with no native read and no journal write, and the journal still records the item stages only when the phase ends. Its `phaseFingerprint` also changes with each finished item. The receipt exists from the start of preparation in the change directory, but `change_status` needs the `changeId` that `change_prepare` returns, so during preparation only the file itself can be read.

The summary also carries `stageTimings`: each worker phase with its `state` and `elapsedMs`. Every tool result, change or not, carries the whole call's wall-clock time in `_meta["tiaMcp/durationMs"]`, Host queueing included.

MCP progress notifications are sent only when the client puts a `progressToken` in the call's `_meta`: a `started` notification before dispatch, then a heartbeat every 10 s until the result. Clients that reset their request timeout on progress need the token for calls longer than their timeout. Without it, the Host sends nothing until the result. The native deadline is `--timeout-seconds` (5 to 3600 s); set the client's tool timeout longer than that.

`host_build_identity` reports which build the connected Host runs: process start, product version and the SHA-256 of the Host and worker executables when the Host started and now. A rebuilt or replaced file shows as `changedOnDisk`, and `runningMatchesDisk` is false. Building or packaging a new version never updates a running Host; only a restart does, after which the report shows the new hashes. A Host run from a package also reports `bundle`: the manifest hash and the `sourceCommit` and `sourceTreeDirty` that `New-IsolatedBuild.ps1` recorded (null for older bundles; the suffix of a bundle's folder name is random, not a commit).

Concise reports keep these apart, for example:

- "The tag import is applied and saved. The PLC still has the one compiler error it had before (`compilerSucceeded: false`)."
- "The change failed at compile and is not saved (`recovery_required`); nothing else proceeds until it is restored or reconciled."
- "The fix is merged and a new bundle is built, but this Host still runs the earlier build (`runningMatchesDisk` false); restart it to use the fix."

Natively checked on 7 November 2026 (`local.progress.reporting.20261107`).

### Block import content readback

After the compile, `block_import_xml` exports every supplied block again without `DocumentInfo`. It compares each export with the supplied SimaticML and records the result in the readback with role `block-import-content`. One row per block holds `equal`, `firstDifference` or `exportFailure`, and the re-export as `artifact`. The comparison ignores:

- export provenance (`DocumentInfo`)
- multilingual texts whose texts are all empty, and whitespace inside `ObjectList` containers
- formatting, attribute order and ID numbering
- UId numbering inside a network (since 15 December 2026): TIA numbers a network's UIds again on import, Access parts first and then from 21 in document order. Both sides therefore list a `FlgNet`'s Access parts first, number every UId definition (FlgNet and SCL `StructuredText`) in document order and point each `IdentCon`/`NameCon` at its definition's new number. A correct LAD import that added an Access no longer reads back as `differs` (`Access[9]@UId: '56' supplied, '30' exported`). Any other reordering, such as instructions in another order than TIA exports them, still differs. The exact readback of the structured edits (`NativePreservationMismatch`) keeps comparing UIds.
- the comments of `Informative` interface members, such as the start information `Initial_Call` and `Remanence` of an OB

TIA writes its own text into those comments when it creates an OB. `Blocks.Import` keeps none of them: not the exported text, not a changed one. It does keep the comment of an ordinary member. This was observed natively for an SCL OB and a LAD OB on 8 December 2026 ([record](../verification/block-import-informative-comments-20261208.md)). The row's `informativeCommentsNotKept` names the members whose supplied comment the import dropped. Everything else must be equal. The `readbackVerified` milestone reports the outcome ([reporting progress](#reporting-progress)), and the readback never fails a change that TIA imported and compiled.

When `Blocks.Import` itself refuses the document (for example "No import will be performed" with "Die Elemente müssen nach dem Stromfluss sortiert werden"), the worker exports every target that existed again and compares it with its before-export as the native preservation check does (provenance, formatting and ID numbering ignored), in the same block path, and checks that every new target is still absent. If all hold, the change ends `not_applied` with the stage `block_import_refused_targets_unchanged` and a readback with role `refused-import-unchanged`, so the next `change_prepare` is not blocked. The checkpoint save has run, and the baseline compile unless it was reused; their results may be unsaved. Any other outcome, including a failed export, stays `recovery_required` with a `refused-import-unverified` readback. `change_restore` on such a change runs the same check again first, also in an attached user-owned instance, and needs no matching after-fingerprint for it: when the targets are now unchanged (for example once TIA has released the project), the change ends `not_applied` and the project is released without ending the worker. If they still differ or cannot be read, an attached instance gets `RecoveryRequired` and the change stays as it was; a worker-owned instance goes on to the archive retrieval with its usual checks. On a target that really differs, import its `before-*.xml` export again by hand (it is in the change directory) and call `change_restore` once more. In an attached instance the admission of this recheck reads no fingerprint and plans no retrieval (resource effect `refusedImportReadback`); calling it again after `not_applied` returns the change unchanged. The same holds for `graph_import` and the single-item graphical edits, which import their prepared XML the same way; safety blocks are not covered. A `block_import_xml` batch is covered as described in [a refused batch item](#a-refused-batch-item). Before 15 December such a refusal ended `recovery_required`, and on an attached user-owned TIA only a worker restart cleared it (about 7 minutes in the field). A Classic tag-table import (`hmi_classic_import`) has its own in-place check and recheck through the same `change_restore` route; see [tag-table import recovery](hmi-engineering.md#tag-table-import-recovery-without-closing-tia).

Preparation adds a warning when a LAD/FBD network lists a part before a part that feeds one of its pins. Native exports always list the feeder first, but the order alone does not decide TIA's refusal: it refused one such document on 15 December 2026 and imported another on 8 December whose networks list parts after the parts they feed. So it only warns ([timing note](../verification/change-speed-20261215.md#3-refused-lad-import)).

### Confirmed intent

`change_prepare` accepts an optional `intent` with the task's confirmed machine decisions, kept apart from what was observed and what is only assumed:

```json
{ "decisions": [{ "id": "door-reset", "source": "maintainer, 7 Nov", "target": "Servos", "symbols": ["Reset", "DoorOpen"],
                  "statement": "Reset is only allowed while the door is closed.", "meaning": "reset := \"Reset\" AND NOT \"DoorOpen\"" }],
  "observedFacts": ["Drive1 telegram 1 at byte 256"], "assumptions": ["The reset button is wired to Reset."] }
```

The intent becomes part of the preview, so `previewHash` covers it, and it stays visible in the apply result and `change_status`. Each decision is compared by `id` with the decisions of earlier applied changes in the same project. An identical decision is listed under `intent.previouslyConfirmed`, so it does not need to be asked again. A changed statement or target is listed under `intent.conflicts` and adds a preview warning. The tool never evaluates the intent and never infers machine behavior from names. `intent.verificationScope` states what is and is not proven: compile correctness is reported by the compile result; whether the edit implements the intent is recorded for review, not checked; machine safety behavior is not verified. Natively checked on 7 November 2026 (`local.change.confirmed-intent.20261107`).

### Compile verification

With `compile: true`, a change compiles its compile scope (the selected PLC, or every device for hardware, network, safety and other device-wide kinds) after the checkpoint and before the mutation, and again afterwards. Apply fails with `CompileFailed` only on an introduced or worsened error, a changed compile scope or incomplete diagnostics. Findings that were already there, such as another device's address conflict, do not fail the change. `compile.baselineComparison` lists them as existing (or resolved, once fixed) next to introduced ones, and `compile.compilerSucceeded` says whether the whole scope compiled without errors. A saved change with `compilerSucceeded: false` is valid; the project still has those errors. Without complete baseline diagnostics only a clean compile passes. Tag-table imports also fail on new or changed warnings ([below](#tag-table-import-scope)); compile-only kinds report their diagnostics as the result, and HMI kinds keep their own baseline rules. An inconsistent block that is not a target of the change is fingerprinted by its metadata only and listed in `fingerprintCoverage.inconsistentBlocksMetadataOnly`; because that is weaker, `change_restore` of such a change refuses whole-project restore with `ScopedRecoveryRequired` and names the retained archive. An inconsistent target still refuses with `FingerprintUnavailable`; compile it first or read its generated source. Natively checked on 7 November 2026 (`local.compile-baseline.unrelated-errors.20261107`, [record](../verification/unrelated-errors-20261107.md)).

TIA's software compile is incremental, and it reports a warning only for an object it recompiles. A compile with nothing changed reports no warnings even when blocks have them, and recompiling an object reports its old warnings again. The comparison therefore cannot tell a new warning from an old one that is merely reported again. For a change that names its own objects (the blocks, data types or tag tables it writes), `baselineComparison` lists warnings of other objects under `revealed` (`revealedCount`, `revealedNote`) instead of `introduced`. Revealed warnings do not fail any change, including a tag-table import, and do not clear `verified`. For the same reason a warning listed as `resolved` is only known to be absent from this compile's output. Errors are different: TIA compiles an object with errors again on every compile, so errors are reported until they are fixed, and a new error is always `introduced`. Kinds without named objects (hardware, network, technology objects) keep every new finding as introduced. One consequence: a warning that a change really causes in another object, for example in a block that uses a retyped tag, is also listed as revealed. The warning behaviour was observed natively on 10 November 2026 in an owned scratch CPU (two SCL warnings: reported on import, absent from three following compiles, reported again on reimport of the unchanged block); in the same kind of probe no warning was ever located in a tag table or a PLC data type (tags on one address, an overlapping word, an input without hardware all compiled without warnings; a conversion warning sat under the block using them, and was listed as revealed when the tag or the type was renamed); the error behaviour was observed the same way on 11 November 2026 (a data type lost a member that a compiled FC uses; five consecutive compiles, one after an unrelated import, each reported the same error and the FC stayed inconsistent).

Because of this, every compile result a change returns (`change_apply` and `change_status`, every kind including `plc_compile`, `device_compile`, `project_compile` and `hmi_compile`) carries `compile.warningsComplete: false` and `compile.warningsNote`. The public API has only `ICompilable.Compile()`, which compiles changes like the editor's "Software (only changes)"; there is no public counterpart of "Software (rebuild all)" (Openness gap G-012 in the [gap register](../reference/openness-gaps.md)). A result with 0 warnings therefore does not mean the software has no warnings, and a warning review through the tools is incomplete: run "Software (rebuild all)" in the TIA Portal editor for the complete list. An HMI compile answered from its last result (`compile.cachedAnswer`) recompiled nothing at all. The fields are report-only and change no verdict; errors are not affected.

The new individual type/tag/constant edits, user-group edits, graphical network patches/inserts, call-argument edits, hardware-address edits, block renames and deletions, technology-object deletions and hardware deletions require `compile: true` even when `save` is false. Their native mutation routes are implemented; the pure regression tests do not establish qualification on a particular CPU, software-unit configuration or hardware family.

The worker checks its fingerprint and import-file hash again under exclusive TIA access before saving or changing anything. The fingerprint includes project save state, hardware identities/address ranges, network configuration, exposed standard/software-unit/safety-unit block identities and native fingerprints, type/tag paths and modification metadata, unit namespace presets and relations, and relevant selected attributes. It is explicitly scoped to exposed metadata; it is not a global revision guarantee for data the public API does not expose.

Protected blocks reached through the native generated system-group API use a declared metadata-only payload exclusion when their owning PLC exposes usable safety signatures. Their identity, modification date, protection and consistency state remain in the hash, together with the owning safety signatures and runtime-group metadata. Siemens can reject generated safety checksums after a successful compile because a protected compiler DB is inconsistent. The exclusion never applies by block name, never applies to user/editable blocks, and is not used without usable owning-PLC safety signatures. User-block fingerprint errors still stop operations using this project-wide policy. Preview and journal `fingerprintCoverage` report the exact excluded paths and mark overall coverage incomplete; generated payload bytes are not claimed as covered. Recovery still requires a captured matching post-change fingerprint, both before and after acquiring exclusive access.

### Tag-table import scope

`tag_table_import_xml` uses the separate `tag-table-content-and-project-metadata-v1`
policy. It captures native contents of every tag table in the selected software
scope, plus project save state and the existing hardware, network, block and type
metadata. It does not request block payload fingerprints, so an unrelated
inconsistent block does not prevent adding a declaration. Other mutation kinds
retain their existing policies.

The capture is bounded to 500 tables and 32 MiB. Before apply, the worker rechecks
the scope fingerprint, input hash and captured preservation files. Native readback
must contain every requested name, type, address, attribute and supplied comment;
unrequested tables and untouched members must remain unchanged. Native override
replaces a table. Preparation therefore requires every existing member to remain
in the candidate with its original kind; implicit deletions and renames are
refused before writing; a member renamed inside the candidate counts as a deletion.
Use `tag_set` (`Name`) or `tag_delete`/`constant_delete` to rename or delete on
purpose. Start with a fresh native export when adding members.
Existing safety-tag tables are
refused, F-I/O address checks still run, and a native safety tag discovered after
import fails verification with the checkpoint retained.

### Tag rows and the hardware cross-check

`tag_table_import_xml` also takes rows instead of SimaticML, for example an I/O list:

```json
{ "tagTableName": "Station1_IO", "commentCulture": "en-US",
  "tags": [ { "name": "S1_StartButton", "dataType": "Bool", "logicalAddress": "%I0.0", "comment": "-S1 start" },
            { "name": "S1_Speed", "dataType": "Int", "logicalAddress": "%QW4" } ] }
```

The worker exports the named table, merges the rows into that export and imports the
result through the same checks, readback and scoped restore as the XML form. A row
whose name matches an existing tag (case-insensitive) sets its data type, address and,
when given, comment; other rows are added; members no row names stay as exported. A
table that does not exist is created, in `groupPath` when given. `xml` and
`expectedTableNames` cannot be combined with rows.

- 1 to 2000 rows; names unique. Each address is an absolute I, Q or M bit, byte, word,
  double-word or long-word address and is normalized to the exported spelling
  (`e1.2` becomes `%I1.2`); elementary type names likewise (`BOOL` becomes `Bool`).
- Comments need an active project language: `commentCulture`, else the reference language.
- Rows cannot rename or delete a tag, or change a constant.

Both forms report `preview.hardwareCrossCheck`. It compares every imported tag on an
absolute I or Q address with the I/O address ranges of configured hardware the PLC owns
or may own, and each elementary data type width with its address width. Findings are
`noConfiguredAddress`, `partlyConfigured` and `dataTypeWidthMismatch` (at most 100
listed, all counted). The check is advisory: `status` is `passed`, `findings` or
`unavailable` (the hardware configuration could not be read), and none of them refuses
or delays the import; a preview warning names findings and an unavailable check. It
does not show that a signal is wired to an address. The F-I/O address refusal
(`SafetyBoundary`) is separate and still blocks.

`scripts/qualify_tag_rows.py` exercised both natively on 10 November 2026 in an owned V21
scratch (CPU 1511-1 PN with one DI 16x24VDC HF): rows created a table, then added to and
updated it while an unnamed tag stayed, and an import with all three findings applied,
compiled and read back. V21 itself accepted a `Word` tag on a byte address, so
`dataTypeWidthMismatch` is a hint about the list, not a predicted import failure. No
evidence record is retained for that run; the `unavailable` status, software units and
distributed I/O are covered by offline rule checks only.

With `compile=true`, the checkpoint precedes a baseline compile and the import.
Complete diagnostics are compared after import; existing errors may remain or
disappear, but new/changed errors or warnings, changed compiler targets, and
incomplete diagnostic evidence fail verification. Both results are retained in
`tagTableEvidence.baselineCompile` and `compile`; `compilerSucceeded=false` still
means the PLC is not compile-clean even when the declaration change is applied.
With `compile=false`, no compilation or compile-success claim is made; the usual
requirement to compile before saving through `change_apply` remains.

This policy covers declarations and exposed metadata, not unrelated block
contents, so it never authorizes replacing the whole project. `change_restore`
instead re-imports only the imported tables from their retained native exports
(hash-checked; a table the import created is deleted), in place. It refuses with
`StaleRevision` when any captured table differs from what the attempt left, then
verifies every table against the before capture, compiles like the baseline and
saves. Edits outside tag tables made after the attempt are kept. An import not
recorded as applied still refuses with `ScopedRecoveryRequired`, and the archive
stays available for manual recovery. Interrupted applies do not gain whole-project outcome verification from
the scoped fingerprint; unresolved outcomes remain held. This limitation is
reported in the preview and journal.

Natively checked on one owned scratch PLC on 7 November 2026
(`local.tag-table.scoped-import.20261107`,
[record](../verification/tag-table-scope-20261107.md)), including a type change
that breaks a block reading the tag, which fails as `CompileFailed`. A second run
(`local.tag-table.replacement-compile.20261107`) adds the refused in-place rename
and checks that the result's `stages` list checkpoint save, mutation, compile,
readback and final save separately, and that a failed apply still reports
`compile.compilerSucceeded`.

If the client cancels a call or the bridge times out after the request reached the worker, the operation keeps running in TIA: native Openness calls cannot be stopped, and the Host never terminates TIA for it. The call returns `CancelledOutcomeUnknown` or `TimeoutOutcomeUnknown`. Later calls are refused with `PreviousOperationRunning`, and nothing is sent until the operation finishes; then the Host records its late response and continues, and `change_status` shows the real outcome. A call that waits behind another bridge call for longer than the bridge timeout returns `QueueTimeout`; nothing was sent, so it is safe to repeat. An interrupted admitted mutation (`change_apply`, `change_restore`, `simulation_download`, `project_copy` and the other kinds the admission store lists) keeps its mutation admission `dispatchIntent` while the worker runs it, and the worker's own reply settles it as an in-time reply would: `returned`, or a structured failure under the same rule. So the next `change_apply` needs no `engineering_admission_reconcile` once the interrupted one has finished. Until then calls that reach the worker are refused with `PreviousOperationRunning`, `project_save` with `ResourceBusy` whose `awaitingWorkerReplyAdmissionIds` names the admission still awaiting its reply, `engineering_operation_status` of that admission id (`details.mutationAdmission.admissionId` of the interrupted call) shows `awaitingWorkerReply: true` and reconciling it is refused with `PreviousOperationRunning`. `change_status` with `progressOnly: true` reads the change's progress meanwhile without the worker. Only a real interruption still needs reconciliation: a pipe lost before the reply makes the admission `outcomeUnknown`, and a Host that ends first leaves it `dispatchIntent`; `engineering_admission_reconcile` verifies either as before, and nothing is sent again or replayed. Cancellation was natively checked on 7 November 2026 (`local.bridge.cancellation.20261107`, [record](../verification/cancellation-20261107.md)), the settlement from a late reply on 8 December 2026 ([record](../verification/late-reply-settlement-20261208.md)).

A matching repeat of an application that reached a resolved outcome (`applied`, `restored`, `rolled_back` or `not_applied`) returns its recorded result without applying again. A failure before the recovery archive exists (for example the checkpoint save or archive itself) leaves the change `not_applied`: nothing was mutated, so it does not block a new preparation and has nothing to restore. An attempted change that failed or was interrupted cannot be retried automatically, even if its idempotency key is reused. Prepare another change only after reconciling the actual outcome: while a change on the same project is `recovery_required` (or still `checkpointing`, `applying` or `restoring`) in the same TIA process, `change_prepare` and `change_apply` refuse with `RecoveryRequired` and name that change, because the next checkpoint save would persist its failed edits and make it unrestorable. Run `change_restore` on it in an owned instance; otherwise `tia_detach` and start a new instance (which opens the saved files), or restart the worker. Every preview reports the project's unsaved state as `isModified`.

The live scratch fixture `scripts/smoke_write_guards.py` qualified these guards in a newly retrieved checkpoint copy. A wrong preview hash and a stale second plan were rejected before checkpoint or block mutation; both journals remained `prepared` with no stages or archive. An exact successful replay retained the recorded result without rewriting its journal, and a different idempotency key was rejected. The applied fixture compiled and saved, and its recovery archive SHA-256 matched. Evidence: `artifacts/write-guards-final.json` (completed successfully on 2026-10-08).

`change_status` returns the recorded state, stage list, compile diagnostics and recovery archive. The host also supplies `artifactDirectory` so a strict GUID `changeId` can read its saved journal after a host restart. A journal left at `applying`, `checkpointing` or `restoring` records an uncertain outcome; it does not prove that the last native operation completed.

### Many tag edits in one change

Each applied change pays for the whole safety sequence: a project fingerprint at
prepare, during admission, before apply and again after save
([reused](#fingerprint-reuse-between-changes) where the project is provably in the
same saved state), a checkpoint save with a full
`before.zap21` (once per session with [one archive per session](#one-recovery-archive-per-session)), a baseline compile, the compile after the edit and the final save.
On a large project that is minutes per change, and every applied change makes all
other prepared previews stale (`StaleRevision`), so single edits cannot be prepared
ahead. `tag_set` therefore also takes many edits as one change:

```json
{
  "kind": "tag_set",
  "payload": {
    "items": [
      { "tagTableName": "Drives", "memberName": "T350_Old_AddressIn", "attributes": { "Name": "T350_New_AddressIn" } },
      { "tagTableName": "Drives", "memberName": "T350_Old_AddressOut", "attributes": { "Name": "T350_New_AddressOut" } },
      { "tagTablePath": "<exact table path>", "memberName": "Spare", "attributes": { "LogicalAddress": "%M40.0" } }
    ]
  }
}
```

`items` holds 1 to 500 edits and replaces `tagTableName`/`tagTablePath`,
`memberName` and `attributes` at the top of the payload; giving both is refused.
Each item names its table and tag like a single `tag_set` and may set `Name`,
`DataTypeName` and `LogicalAddress`. The tables may differ and may sit in different
tag-table groups, but all must belong to one software scope (the PLC or one
software unit). Other kinds batch too, with a simpler mechanism
([below](#items-on-other-kinds)).

The change runs the sequence once for all items: one fingerprint check, one
checkpoint archive, one baseline compile, one compile after all edits and one save.
The safety properties are those of a single `tag_set`:

- **Preview.** `preview.items` lists every edit with its table path, tag and the
  before and after value of each attribute. The summary result keeps the whole
  list; it does not stop at 50 rows like other arrays. Each distinct table is
  exported once as a backup.
- **All or nothing before the first write.** Preparation refuses the whole change,
  naming `items[n]`, if any item names a missing table or tag, a safety tag
  (`SafetyBoundary`), a `LogicalAddress` inside an F-I/O address range
  (`SafetyBoundary`), an attribute outside the three above, or a name that is
  already taken (`ObjectExists`). Apply repeats every one of these checks for all
  items, and checks that each attribute is writable and convertible, before it
  writes the first tag.
- **Names.** Two items cannot request the same new name, one tag cannot be edited
  by two items, and a new name must be free in the software scope before the
  change. A swap or a chain (A becomes B while B becomes C) is refused, because its
  result would depend on the write order; apply the rename that frees the name as a
  separate change first. A tag may keep its name or change only its case.
- **Fingerprint.** The stale-revision fingerprint covers the requested attributes of
  every item's tag in addition to the project-wide content.
- **Readback.** After the writes, every item is looked up again by its final name:
  the tag exists, a renamed tag's old name is gone, it is not a safety tag and each
  requested attribute has the requested value. The same readback runs again after
  compile and save. Both are journaled as `tag-batch-readback` with one row per item.
- **Failure.** A native failure after the first write leaves the whole change
  `recovery_required`, like any other change; `change_restore` returns the project
  to the state before all items.

`phaseTimings` in the change view and journal now also records the three
fingerprint runs (`prepare-fingerprint`, `stale-revision-fingerprint`,
`after-fingerprint`) next to `checkpoint-save`, `checkpoint-archive` and
`changed-project-save`, so the cost of a change on a given project can be read from
its journal.

The batch rules (shape, bounds, name collisions, complete summary list) are covered
by managed tests. `scripts/qualify_tag_batch.py` ran the route once natively on
10 November 2026 in an owned scratch CPU (TIA V21): nine refusals left the table
unchanged, a batch of five renames (one also readdressed) was applied, read back
after the writes and after save, made an earlier prepared batch stale, and
`change_restore` returned all five tags to their old names. Five single changes
took 17.6 s there and the batch 3.5 s, about the cost of one single change. That
run is not in the evidence store or the feature catalog. It covers Bool tags on
bit memory in one table at PLC-root scope. Tags that blocks reference and software
units are covered by `scripts/qualify_change_batch.py`
(`local.change-batch.items-2.20261111`). The refusals on an F-CPU were checked on
11 November 2026: a batch whose item renames or deletes a real safety tag, or
moves or creates a tag inside a PROFIsafe telegram
(`local.safety.tag-batch.20261111`), or on an F-DI input
(`local.safety.fio-routes.20261111`), is refused as a whole with `SafetyBoundary`
naming the item, and no tag changes. No large project has been timed.

### Renaming a safety tag

Generic tag changes exclude safety tags. The one exception is a rename, asked for
explicitly:

```json
{
  "kind": "tag_set",
  "payload": { "tagTableName": "SafeDriveTags", "memberName": "SafeDrive_ZSW1_0",
               "attributes": { "Name": "SafeDrive_Status" }, "safetyAcknowledged": true }
}
```

- `attributes` must hold `Name` and nothing else. The data type stays excluded
  (`SafetyBoundary`), as does deleting a safety tag. The address moves only with
  `LogicalAddress` alone, into F-I/O user data ([F-I/O addresses](#editing-the-safety-program)).
- It is a single change only. `safetyAcknowledged` beside or inside `items` is
  refused, so a batch never edits a safety tag. On a standard tag, on `tag_delete`,
  `constant_set` or `constant_delete`, or with any value but `true`, the flag is
  refused with `InvalidRequest`. Kinds that do not edit an existing tag ignore it.
- The safety offline program must be writable. If it has a password and TIA is not
  logged on, the change is refused with `SafetyLoginRequired`; this kind takes no
  `safetyCredential` (only the [F-block changes](#editing-the-safety-program) do), and the tool never takes
  a safety password.
- The preview holds `safetyTagRename` (old and new name, data type, address),
  `safetyBefore` (signatures and runtime groups) and a warning. After the write the
  tag is read back under its new name and must still be a safety tag on the same
  address with the same data type (`safety_tag_rename_verified`); the applied
  change records `safetyAfter`.

This does not validate, accept or approve the safety program. `scripts/qualify_safety_drive_tags.py
--safety-tag-rename` ran it natively on 11 November 2026 on an owned scratch F-CPU
with a PROFIsafe telegram, in two runs:

- A tag no safety block used (the telegram's status word,
  `local.safety.tag-rename.20261111`): renamed, compiled and saved; the four
  offline signatures were the same before and after.
- A tag the safety program used (`local.safety.tag-rename-used.20261111`): a Bool
  tag on bit 0 of the telegram's input, read by one F-FBD network of the generated
  main safety block. After the rename the block named the new tag and was
  consistent, the compile reported no new error, and the four offline signatures
  were again the same before and after.

Since 12 November 2026 the renamed tag is a status bit that `safety_drive_tags`
created, read by an F-FBD network that also writes a created control bit
(`local.safety.drive-tags-bool.20261112`).

That is what TIA V21 did in this fixture, not a rule. Other uses of a safety tag
(several blocks, an F-FB interface, F-LAD, F-I/O modules) are not exercised, so
compare `safetyBefore` and `safetyAfter` on every rename and treat a changed
signature as a changed safety program.

### Items on other kinds

These kinds take `{"items": [<one payload of that kind>, ...]}` with 1 to 100 items
in one software scope, and an optional `scopePath` beside `items` that every item
inherits: `constant_set`, `tag_create`, `constant_create`, `tag_delete`,
`constant_delete`, `tag_table_create`, `tag_table_rename`, `block_rename`,
`block_attributes_set`, `type_rename`, `block_number_set`, `group_create`,
`group_rename`, `block_delete`, `call_parameter_set`, `graphical_operand_set`, `graphical_network_patch`,
`graphical_network_insert`, `source_upsert` ([several sources in one change](#several-sources-in-one-change)) and `block_import_xml` ([several LAD blocks in one change](#several-lad-blocks-in-one-change)). A `block_delete` batch checks each item's dependencies against the unchanged project, so a
block that another block of the same batch references is still refused: delete the referencing block in an earlier
change. The call and graphical edits take one item per block (two items naming one block are refused); each item's
block is read back against its own requested XML after the shared compile. To change several networks of one block in one
change, import the whole edited block with `block_import_xml` instead ([several LAD blocks in one change](#several-lad-blocks-in-one-change)). `graphical_typed_edit`, `graph_import` and
`call_connection_set` are not batched. Every kind's documented payload fields are listed in
[`contracts/change-kinds.v1.json`](../../contracts/change-kinds.v1.json), also served as `tia://contracts/change-kinds.v1.json`. Any other field beside `items` is refused, and so is `items` on any
other kind, except `tag_set`, `hardware_port_connect`, `drive_parameter_connect` and `drive_parameter_set`, which take items
of their own: a [cabling list](network-inspection.md#profinet-topology-review-and-device-replacement) for `hardware_port_connect`,
BICO rows on one or more drive objects for [`drive_parameter_connect`](drives.md#connect-bico-interconnections-drive_parameter_connect),
and 1 to 100 drive objects, one per item and without `scopePath`, for
[`drive_parameter_set`](drives.md#several-drive-objects-in-one-change). The drive kinds share one checkpoint, compile and save
in the same way, but check every item themselves before the first write instead of through the software-scope batch below.

```json
{
  "kind": "block_rename",
  "payload": { "items": [ { "blockName": "FcA", "newName": "Fc_Infeed" }, { "blockName": "FcB", "newName": "Fc_Outfeed" } ] }
}
```

Each item is prepared exactly like a single change of its kind, with all of that
kind's checks, against the unchanged project. `preview.items` holds each item's own
preview (effects, warnings, dependency scan) with its index, and the change keeps
each item's backups. The whole change is refused, naming `items[n]`, when any item
is refused, when two items edit the same object or produce the same name, or when
the items span more than one software scope. A name that another item frees still
counts as taken, so the result never depends on the order of writes.

Names are compared where TIA keeps them apart: blocks and data types per namespace
(an item selects its object with `namespace` beside the name when two namespaces of
the scope hold it), tags and constants per software scope, groups per group kind
and parent group. Three kinds have a rule of their own:

- `block_number_set`: two items may not take the same number for blocks of one
  kind (`BlockNumberCollision`), and a number another item frees is still taken.
  In the native run of 11 November 2026, TIA V21 reported `AutoNumber` as not
  writable on the FCs of a software unit, in a namespace and outside it, so an
  item naming such a block was refused with `AttributeNotWritable`.
- `group_create`: two items may not create the same name under one parent. A parent
  that another item creates does not exist yet, so that item is refused with
  `GroupNotFound`; create nested groups in a second change.
- `group_rename`: two sibling groups may not take the same name, and no item may
  name a group inside a group that another item renames, because the outer rename
  changes the inner group's path.

At apply the stale-revision fingerprint is checked once. Then every item is
prepared a second time, with all of its kind's checks and without writing backups,
before the first item is written; a refusal there refuses the whole change with
nothing written. Only then are the items written in order, each reading its own
write back. If TIA itself rejects an item at that point (for example a name it does
not accept), the change ends `recovery_required` with the earlier items written;
the message names the item and says how many were written, and `change_restore`
returns the project to the state before the batch. One exception is the existing
rule for inconsistent blocks: a block that an earlier item renamed has not been
compiled yet, so `change_restore` refuses with `ScopedRecoveryRequired` and the
retained archive is the recovery input, as for a single block change whose compile
fails. The fingerprint covers the
requested attributes of every attribute item, and the change's target blocks and
own objects are the union of its items'.

The items share their lookups instead of repeating them. While the items are
prepared, and again while they are preflighted at apply, the PLC is selected once,
its software scopes are listed once and its blocks are walked once, with each
block's name and namespace read once and its number read on first need. Every item
still runs all of its own checks (target, namespace, group, collisions) against
that shared walk; the per-item backup export stays. Nothing is written while items
are prepared or preflighted, so the walk stays exact. During the writes it is kept
only for `block_number_set` (each verified new number is taken into it),
`block_attributes_set` (which writes nothing it holds) and `block_rename` and
`block_delete` (which drop it right after their write, so their readback and the
next item walk again); every other kind writes with native lookups as before. The
fingerprints, checkpoint, compiles and recovery do not use it. Before this, a batch
of 95 `block_number_set` items on a PLC of about 650 blocks spent about 14 s per item
while preparing.

Other reads are shared the same way, each built when an item first needs it:

- The F-I/O address ranges of the PLC, which `tag_create` (an I/O address),
  `source_upsert` and the call and graphical edits check, are read once instead of
  walking all project hardware once or twice per item. They stay for the writes of
  every kind, since no batch kind writes hardware.
- The tag and constant names of the software scope, which `tag_create`,
  `constant_create` and a renaming `constant_set` check for collisions, are read once
  instead of reading every name of every tag table per item. During the writes they
  stay only for those three kinds, which add each created or renamed name after its
  readback. A rename that changes only the case of the constant's own name keeps the
  native check.
- The dependency scan of `block_delete`, `tag_delete` and `constant_delete` exports
  every block, type and tag table once instead of once per item. Each item is
  checked against that export as the per-item scan would check it: its own block is
  skipped, its own declaration is removed from its table, the count, references and
  refusals are the same. Items are still checked against the unchanged project, so a
  block another item of the batch references is still refused. During the writes the
  export stays: a deleted block's row is removed after its readback, a table that
  lost a tag or constant is exported again before it is next read, and a block that
  has turned inconsistent since its export is exported again too, so its export
  refusal surfaces as it would natively. A PLC with more than 2000 such objects, or a
  walk that hits the traversal limit, is scanned per item natively as before.
- The PLC's data types, which `type_rename` walked about four times per item (target,
  scope, namespace ownership, new-name collision), are walked once.

With reuse on (`--enable-fingerprint-reuse`, [fingerprint reuse between
changes](#fingerprint-reuse-between-changes)), a `source_upsert` batch skips the
apply-time preflight when TIA reports the project in the same saved state right before
the first write as when the items were checked at preparation (same TIA process, path
and `LastModified`, `IsModified` false), and no other worker operation ran in between.
Everything the `source_upsert` checks read is project content, so that save state
stands for all of it; the stale-revision check runs as before. The stage
`batch_items_preflight_skipped` and a readback with role
`batch-items-preflight-skipped` record it; otherwise the `batch-items-preflight` entry
names why it ran (`ranBecause`: `unsavedAtPrepare`, `otherWorkerOperation`,
`saveStateChanged`, `kindNotCovered`). If TIA marks the project modified after a
baseline compile that ran, the preflight still runs with `saveStateChanged`; that has not been
observed natively yet. A reused baseline (below) runs no compile. On 15 December 2026 the preflight of a six-item SCL batch took
142 s after a 148 s preparation. The other batch kinds still preflight every time.

With reuse on, the baseline compile of a standard PLC block change (`block_import_xml`,
`source_upsert`, `graph_import`, `graphical_*`, `call_parameter_set`,
`call_connection_set`) takes the final compile of the previous change instead of
compiling again, when all of these hold: that change is the one this worker last left the
project with, it is an applied block change of the same kinds and not a safety change,
its final compile is complete, error-free and of the same PLC, and the project is in the
saved state that change left both before the checkpoint save and after it. TIA reports
errors again on every compile, so in that state a fresh baseline has no errors either, and
warnings do not decide these kinds. The stage is `baseline_compile_reused` and
`compileBaseline.reusedFrom` names the change; otherwise `compileBaseline.reuseRefused`
says why it compiled. A compile that runs is timed as `baseline-compile` in
`phaseTimings`. Warning rows of the previous change's own blocks may then be listed as
`resolved` in `baselineComparison` without being fixed, because TIA reports a warning only
when it recompiles the object; the verdict does not change. Tag-table imports, which fail on new warnings, safety changes and HMI kinds
keep their own baseline (Classic screen edits reuse theirs as described in the HMI guide).

`phaseTimings` records `batch-items-prepare`, `batch-items-preflight` and
`batch-items-write` with the item count and the shared reads made in that phase:
`plcSelections`, `blockIndexBuilds`, `typeIndexBuilds`, `symbolIndexBuilds`,
`dependencyScanBuilds`, `dependencyExports` (exports of the dependency scan,
including tables exported again) and `fIoRangeReads`. The write entry also carries
`sharedDuringWrites`, which of them stayed on during the writes. Still per item:
the backup export of the item's block, type or tag table, a structured edit's own
export, the native readbacks, and after a `block_rename` or `block_delete` write one
walk of the PLC's blocks.

Deleting data types or groups and the import kinds do not batch: their
dependency scans and nesting make items depend on each other, and the import kinds
already take several objects.

`scripts/qualify_change_batch.py` checks all of this natively in an owned scratch
CPU: every one of these kinds; a `tag_set` batch on tags a compiled block uses (the
block must name the new tags afterwards and stay consistent); the tag kinds again
inside a software unit with `scopePath` beside `items`; the block and data type
kinds in a unit that holds one name in a namespace and in none; and a batch whose
second item TIA rejects after the first was written, which must end
`recovery_required`, block further changes and restore to the state before the
batch. The refusals of a batch that touches a real safety tag or an F-I/O address
are checked on an F-CPU by `scripts/qualify_safety_drive_tags.py` and
`scripts/qualify_fio_tag_routes.py`.

The dependency scan of `tag_delete`, `constant_delete`, `type_delete` and
`block_delete` exports every block, type and tag table of the PLC and looks for the
name. TIA refuses to export the blocks it generates for a safety program (the
runtime group's F-OB `FOB_RTG1`, which TIA reports as a know-how protected SCL OB,
and the blocks in its system block groups), and their native cross-references name
no references either. So on a PLC with a safety program every such delete is
refused with `DependencyCoverageIncomplete`; the message names the block and its
language, protection and consistency. This is deliberate (12 November 2026):
nothing proves those blocks free of the name.

Each export is read with a bound of 64 Mi characters, the same as `block_interface`
and `instance_lookup` use for block exports. Until 3 December 2026 the bound was 4 Mi,
so one large block, such as a language-init FC with thousands of text assignments,
made every such delete in its PLC fail with `DependencyCoverageIncomplete`
(`MaxCharactersInDocument`). An export above 64 Mi characters is still refused that way.

### Fingerprint reuse between changes

A change fingerprint reads the whole project: every device item, software scope and
block with its native fingerprints. One applied change needs that read five times:
at prepare, twice while the Host admits the apply, before the checkpoint
(`StaleRevision`) and for the recorded outcome. Between an applied-and-saved change
and the next one the project is normally untouched, so a Host started with
`--enable-fingerprint-reuse` lets the worker keep its last read and reuse it. It is
**off by default** (maintainer decision of 25 November 2026), and one check below is still open. With reuse on, it applies
under these conditions only:

- TIA reports the project as saved (`IsModified` false) with the same
  `LastModified`, in the same TIA process and at the same project path, as when
  the content was read. It was in that state before and after the read.
- The read is of the same sort: a tag-table import reads block metadata only and a
  `library` change refuses inconsistent data types, so each reads apart; every other
  kind shares the read, so a block import can reuse what an SCL batch left. The target
  blocks must be the same only when the read found an inconsistent block: the target set changes nothing else
  in the read (an inconsistent target refuses, an inconsistent bystander is covered by
  its metadata). Until 15 December 2026 the target blocks always had to match, so a
  series of changes each on another block read the whole project at every prepare
  (field run: six `block_import_xml`, 25 to 30 s each). OPC UA kinds, library changes
  and reconciliation always read in full.
- Nothing but the steps of a prepared change and pure reads ran in between. The
  reads that keep it are listed in `FingerprintContentRules` (`block_read`,
  `block_interface`, `xref_query`, `software_inspect`, `tag_table_read`, `type_read`,
  `call_graph`, `symbol_trace`, `instance_lookup`, `plc_tag_references`, discovery,
  inventory and the HMI reads). They export or list content and write nothing; an
  export that leaves the project modified changes the save state, and the next read
  is full. Until 15 December 2026 any of them dropped the kept read: on the field run
  a `block_read` or `block_interface` between two block imports made every prepare
  read the whole PLC again (24 to 31 s). Every other worker operation drops it, and
  so does the worker itself before it saves, changes or closes a project. Its own
  writes therefore never depend on the save state.

Safety signatures, runtime groups and the safety login state are read fresh every
time, and so are the kind-specific parts such as the requested tag attributes. The
fingerprint value is the one a full read gives for that state, so previews,
`StaleRevision`, `change_restore` and reconciliation compare the same hashes as
before. With reuse, a change that follows another of the same kind reads the
project once (its outcome) instead of five times; `fingerprintContent` in the full
change view and the journal reports `fullReads`, `reusedForSavedState` and
`fullReadReasons`, one reason per full read: `noneKept` (nothing kept, for example
after a `project_save` or a change apply), `saveStateChanged`,
`otherKind`, `otherTargetsWithInconsistentBlocks`, `safetyCoverageChanged`,
`opcUaKind` or `reuseOff`. `nativeFingerprintMilliseconds` is the time the native
block fingerprint calls took, so a slow read can be told apart from a slow walk.

**Should it default on?** Yes, once the one open check below (edits made by hand in the TIA user interface) has passed; until then the default stays off, as decided on 25 November. The field fix batch of 15 December 2026 (2 SCL patches, 3 LAD imports, 1 Classic screen on a large V21 project, about 23 minutes end to end) ran without it and paid for it: every `prepare-fingerprint` of a single-block change took 24 to 25 s and was read again at admission and before the checkpoint, and a `source_upsert` batch spent 38 s in a preflight that repeated every check of its preparation, against 42 s for its write. For comparison, `after-fingerprint` took 16 to 17 s and the checkpoint archive 22.7 to 24 s per change, and a `plc_compile` prepare read only 3 s. With reuse on, the repeated reads of an unchanged saved project are skipped, and a `source_upsert` batch skips that preflight while the project keeps the saved state it had at preparation (offline-tested; not yet observed natively, see [the timing note](../verification/change-speed-20261215.md#2-scl-batch-preflight)). Other batch kinds still preflight. For field batches on an attached TIA in which nobody edits the project by hand while a change runs, start the Host with `--enable-fingerprint-reuse`; leave it off while someone works in the same project in the TIA user interface.

**Incremental outcome fingerprint.** The read for the recorded outcome (the
after-fingerprint) cannot reuse anything kept: the change saved the project. With
reuse on, for the standard PLC block kinds (`block_import_xml`, `source_upsert`,
`graph_import` and the graphical and call edits; not F-blocks) it still walks every
device item, scope and block, but takes a block's native fingerprints from the
read the apply was admitted with when the block is no target and its name, path,
number, language, modification time, protection, consistency and system-group
provenance are unchanged. Targets, new blocks and blocks the write or a compile
touched (an instance DB the compile regenerated gets a new modification time) are
read natively. `fingerprintContent.incrementalAfterFingerprint` reports
`reusedNativeResults`, `readNativeResults` and their time. What this rests on: only
the worker's own checkpoint save, compiles, write and save ran in between, under
its exclusive lease, and a compile rewrites no source. A block whose native
fingerprints changed without a new modification time would keep its admitted
fingerprints; a later full read (`change_restore` after the kept read was dropped)
would then differ and refuse with `StaleRevision`, so the error fails closed. Not
natively measured yet; field estimate in
[change-speed-20261215b](../verification/change-speed-20261215b.md).

What this relies on is TIA's own save state: an edit made outside the worker
between two steps must either turn `IsModified` true or, once saved, change
`LastModified`. `tia_session_status` reports both per project.
`scripts/qualify_fingerprint_reuse.py` checked the scriptable part natively on
10 November 2026 in an owned scratch CPU (TIA V21): an unsaved tag rename, block
source and hardware comment each turned `IsModified` true and nothing was reused
until the next save; every save cleared it and changed `LastModified`, which has
sub-second resolution; a reused read and a full read gave the same fingerprint; a
follow-up change read the project once; a stale preview was still refused. That run
is not in the evidence store.

**Not verified: edits made by hand in the TIA user interface.** The owned instance
is headless, so no script can make them. To check on a workstation: open a copy or
scratch project in TIA with its user interface, attach, and call
`tia_session_status` (`isModified` false). Then, one at a time, rename a tag, edit
a block network, change a module parameter and undo an edit by hand; after each,
`tia_session_status` must report `isModified` true. Save in TIA; it must report
false with a new `lastModified`. Finally prepare a change, edit a block by hand
without saving, and apply: the apply must refuse with `StaleRevision`.

With reuse on, a Classic screen edit (`hmi_classic_screen_edit`) also takes its
saved-content evidence (`hmiEvidence["after-save"]`) from the verified capture
just before the save instead of capturing every screen again: one full capture
(about 35 s on a field project) less. The journal marks it with
`afterSaveCapture: "reused-after-capture"` and the stage
`hmi_saved_screen_content_reused`, and terminal reconciliation accepts that only
with the marker. Evidence: in 46 applied field screen edits (40 up to 30 November,
6 on 7 December 2026) the two captures never differed. Since 8 December a screen edit
can also take its preparation capture from the caller's own capture, its baseline
compile from the previous screen edit's final compile, and skip the pre-import capture;
each only while the project stays in one saved state ([reuse with fingerprint reuse
on](hmi-engineering.md#reuse-with-fingerprint-reuse-on)). Offline tests only.

### One recovery archive per session

Every `change_apply` saves the project and writes a full `before.zap21`. On a
large project that archive is about 100 MB and 22 s per change, and on a TIA
instance the user owns, where `change_restore` does not run, it is only a manual
fallback. A Host started with `--enable-session-archive` (`Start-TiaMcp.ps1
-EnableSessionArchive`) writes that archive once per work session instead: the
first change on a project writes it, and later changes reuse it. It is **off by
default**, because the native qualification runs and their evidence assume that
`change_restore` returns to the state right before each change. With it on, every change still saves the project before it changes
it, and still writes its per-block and per-screen before-exports. The
`RecoveryRequired` lock and the `StaleRevision` check are unchanged.

A change reuses the session archive only while all of these hold:

- The previous change of the chain ended `applied` and saved the project.
- Right before this change's checkpoint save, TIA reports the project in exactly
  the state that change saved: same TIA process, same project path,
  `IsModified` false and the same `LastModified`.
- The archive file still exists and its SHA-256 is unchanged.

Otherwise the change writes a new archive, and that archive starts a new chain.
Any of these breaks the chain:

- an edit made outside the worker, saved or not: in the TIA editor, by another
  client, or by `project_save` of unsaved edits
- a read that leaves the project modified
- a change applied with `save=false`
- a failed change, and any `change_restore`
- a new worker, another TIA process or another project
- a deleted or altered archive

Since 15 December 2026 a Classic screen edit (`hmi_classic_screen_edit`) and a
Classic tag-table import under the tag-tables-only scope (`hmi_classic_import` with
`--enable-fingerprint-reuse`) reuse the session archive too. Their capture covers
the selected HMI only. Their in-place screen rollback uses the before-exports in
their own change directory, which they still write. A retrieval of the shared
archive restores the state before the first change of the chain, so the restore
compares the retrieved HMI content with the "before" capture of the chain's first
change on the same HMI target (`checkpointArchive.hmiRecoveryReference`), not with
the change's own. Such a change writes its own archive instead (`basis`
`otherHmiScopeOnArchive`) when an earlier change of the chain captured another scope
of the same HMI (a tag-table import, then a screen edit), because those captures
cannot be compared. Terminal reconciliation of a screen edit accepts the shared
archive in the creating change's directory, and the in-place rollback of a failed
screen edit checks the copy it made of the shared archive (or the shared archive
when that copy failed).

Some changes always write their own archive:

- Hardware kinds, and HMI kinds whose capture spans every HMI target of the
  project (Unified and text-list kinds, other Classic imports). Their restore
  checks the retrieved project against the change's own before-capture, which an
  older archive would not match.
- The typed step of the PLC component coordinator, because its archive is the
  component's initial checkpoint. It also starts no chain.

Such a change's own archive starts a new chain for the changes after it.

The result and the journal show the decision in `checkpointArchive`:

- A change that wrote its own archive has `reused: false` and a `basis`:
  `noSessionArchive`, `projectChangedOutsideChain`, `saveStateUnavailable`,
  `archiveMissingOrChanged`, `kindNeedsOwnArchive`, `hmiScopeUnknown` or
  `otherHmiScopeOnArchive`.
- A change that reused the archive has `reused: true`, `createdByChangeId` and
  `alsoRollsBack`, and its stages list `recovery_archive_reused` instead of
  `recovery_archive_created`. Its `recoveryArchive` and `recoveryArchiveSha256`
  name the shared archive in the first change's directory. It records no
  `checkpoint-archive` timing.

**Restoring a chain.** On an instance the worker owns, `change_restore` of a
change that reused the archive retrieves the state from before the first change
of the chain. That rolls back every change in `alsoRollsBack` too. Only the
newest change of a chain can be restored. For an earlier change, `change_restore`
refuses with `StaleRevision` and names the later changes in
`laterChangesOnArchive`. For most kinds the fingerprint check would refuse it anyway, but a screen-scoped fingerprint would not. The
restore still archives the current state first and retrieves into a new
directory, so nothing is overwritten. That also holds for a failed change
(`recovery_required`): restoring it discards the earlier, good changes of its
chain as well. A failed change that reused the archive keeps its own copy in its
change directory (`checkpointArchive.copiedFrom`, or `copyFailure` if the copy
failed), so archive retention cannot remove it. To undo a single change of a chain, prepare
the inverse edit from that change's before-exports. `--change-archive-retention-days`
prunes the shared archive with the first change that wrote it. After that,
restoring a later change of the chain refuses with `CheckpointInvalid`.

**Saving.** In the 15 December 2026 field batch on a large V21 project, each
archive took 21.6 to 24.1 s and about 96 MB. The worker was attached to a TIA
instance the user owned, so `change_restore` was not available. Every later
change of the same worker found the project saved with the `LastModified` the
previous change had left. Under this rule, 5 of the 8 archives would have been
skipped, about 111 s and 480 MB. The other three were the first change, the
first change after the worker restarted following a failed import, and the
Classic screen edit. In a longer run, each change after the first saves about
22 s and 100 MB. These figures come from that run's journal timings. The new code
has not been run natively; its rule and its Host and worker options have unit
tests.

## Refresh from unchanged source

To check whether regenerating a block clears compiler findings, start with `plc_compile`; it reports diagnostics without editing anything. If a refresh is still warranted, read the block's own source with `block_read` and `format: "generatedSource"` (the temporary external source is removed again), and apply exactly that text with `source_upsert`, `compile: true`.

The result separates three things:

- **What changed in the block.** The `source-refresh-comparison` readback lists each existing block with its number before and after and whether its interface, body and layout are unchanged, and summarizes `logicChanged`, `interfaceChanged` and `numbersPreserved`. The body comparison ignores serialization IDs, token UIds and `NewLine`/`Blank` layout tokens, which TIA re-flows when it generates source; `layoutUnchanged` reports those separately.
- **What the compiler now reports.** `compile.baselineComparison` lists findings that already existed, were resolved or were introduced ([compile verification](#compile-verification)).
- **What is not proven.** Neither result names a cause. A finding that disappeared after a refresh is an observation, not proof that the refresh fixed a particular defect; report it that way, and keep anything only a user saw separate from what the result confirms.

A block that is already inconsistent is replaced only if it is a standard SCL or STL block: its generated source becomes the backup (`role: "generated-source"`), and its identity, language and modification time are fingerprinted instead of its content. Any other inconsistent target stops `source_upsert` at prepare (`FingerprintUnavailable`); compile it first. An interrupted refresh is reconciled like any interrupted change ([prepare, apply, inspect](#prepare-apply-inspect)). Natively checked on 7 November 2026 (`local.source-refresh.20261107`).

## Patch a block's source

To change a few lines of an SCL or STL code block (FB, FC or OB), send only those lines. Hand-patching a block_read export is not needed, and it risks patching an export that is already stale.

1. Read the block with `block_read`, `format: "generatedSource"`. The result's `source` holds `text`, `lineCount` and `sha256`. `sha256` is the SHA-256 of the generated file bytes.
2. Prepare `source_upsert` with `blockPath` and the edits. `blockPath` is the absolute objectPath, or since 15 December 2026 a path relative to the PLC or `scopePath` as `block_read` takes it (`groups/<group>/<block>` or `blocks/groups/<group>/<block>`); this holds for every change kind's `blockPath`, and for each item of a batch:

   ```json
   {
     "blockPath": "/projects/Fixture/plc/CPU/blocks/FC_Scale",
     "patch": {
       "baseSha256": "<source.sha256>",
       "edits": [
         { "line": 9, "expected": "\t#Out := #In * 2;", "text": "\t#Out := #In * 3;" },
         { "line": 10, "expected": "\t#Ok := TRUE;", "text": null },
         { "line": 5, "expected": "      In : Int;", "insertAfter": ["      Offset : Int;"] }
       ]
     }
   }
   ```

   Edit fields:

   - `line` is the 1-based number in the source you read, and every edit refers to that original numbering.
   - `expected` is the exact current text of that line, without its line break. Whitespace and case count.
   - `text` replaces the line, and `text: null` deletes it.
   - `insertBefore` and `insertAfter` add lines around it.
   - Give one edit per line, and no line break inside any text.
3. Preparation generates the block's source again and checks it before anything else:
   - A different hash refuses with `SourcePatchBaseMismatch`. The block changed since you read it; read it again and rebuild the edits.
   - A different line refuses with `SourcePatchLineMismatch`, naming the edit, the line and its current text.

   The patched text then takes the ordinary `source_upsert` route:
   - `language` and `expectedBlockNames` come from the block.
   - An inconsistent block is handled as above.
   - A patched source that would resolve to another block (another group, namespace or name) refuses with `SourceScopeMismatch`.

   `preview.sourcePatch` shows the edit and line counts, the base and requested source artifacts, and the unified `diff` (also kept in `diffArtifact`). Review the diff before you apply.

A patch covers standard SCL and STL code blocks; send a DB's whole source. TIA still regenerates the whole block from the patched source, so the refresh comparison and compile verification above apply unchanged. Offline-tested only: the byte stability of a generated source across two generations has not been checked natively yet (see `docs/TODO.md`).

## Several sources in one change

`source_upsert` takes `items` like the other batch kinds: `{"scopePath": ..., "items": [<source payload>, <patch payload>, ...]}`, 1 to 100 items. All items run under one fingerprint check, one checkpoint archive, one compile pair and one save, and `change_restore` rolls the whole change back.

- **One group per source.** TIA generates every block of one external source into one block group, which is why a single source whose existing blocks sit in different groups refuses with `GroupMismatch`. Give each group its own item instead. Each item is prepared with all `source_upsert` checks, including its own group check, and imported as its own temporary external source (`TiaMcp_<changeId>_000`, `_001`, ...), which is deleted again right after its generation.
- **No block twice.** Two items may not declare the same block. A refused item refuses the whole change before anything is written.
- **One software scope.** Items in different software scopes refuse with `ScopeMismatch`. Each unit has its own external-source group and namespace, so prepare one change per unit.
- **No SIMATIC_SD.** The `SIMATIC_SD` route imports one new block per change and stays a change of its own.
- **Order matters.** Items are generated in their order before the one compile. Put a block that a later item calls or instantiates in an earlier item.
- **Evidence covers every item.** The fingerprint, the `source-refresh-comparison` readback (rows carry `index`) and the post-save check that every declared block still exists cover every item in its own group.

`sourceRef` works per item, but the inlined sources together must fit the 4 MiB bridge request (`RequestTooLarge`); split larger batches. Offline-tested only; several external sources under one compile have not been run natively yet.

## Several LAD blocks in one change

`block_import_xml` takes `items` like `source_upsert`: `{"scopePath": ..., "items": [<xml payload>, ...]}`, 1 to 100 items, each an ordinary `block_import_xml` payload (`xml` or `xmlRef`, `expectedBlockNames`, optional `groupPath` or `blockPath`, `namespace`). All items run under one fingerprint check, one checkpoint archive, one compile pair, one [content readback](#block-import-content-readback) and one save, and `change_restore` rolls the whole change back.

- **Whole blocks, so any number of networks.** An item replaces the blocks it declares with the supplied SimaticML. Edit every changed network of a block in its `block_read` export and import it once; there is no limit of one network per change. The graphical kinds still batch one item per block, because two edits of one block would have to be applied to one export in order.
- **One group per item.** One document is imported into one block group, as before. Put the blocks of each group into their own item; items may sit in different groups of one software scope. An item that only updates existing blocks finds their group itself: leave out `groupPath`. Items in different scopes refuse with `ScopeMismatch`.
- **No block twice, no number twice.** Two items may not declare the same block, nor the same explicit `Number` for blocks of one kind (`BlockNumberCollision`). Each item is checked against the unchanged project with every single-change check, and checked again before the first write; a refused item refuses the whole change before anything is written.
- **Standard blocks only.** `safetyAcknowledged` is refused beside or inside `items`, and an item with F-blocks refuses with `SafetyBoundary`: F-blocks stay changes of their own.
- **Order matters.** Items are imported in their order before the one compile. Put a block that a later item calls or instantiates in an earlier item.
- **Wiring is checked before anything runs.** Preparation checks every network of every item offline first ([network structure check](#network-structure-check)), so a broken item refuses before any item exports its targets.
- **A refused item is rolled back in place.** If TIA refuses the import of item n at apply, items 0..n-1 are already imported. The failed apply then imports them again from their before-exports ([a refused batch item](#a-refused-batch-item)) and ends `rolled_back`; when it cannot, the change stays `recovery_required` and its message names the item and how many were written. Check each document (for example with `block_read` `render: "text"` of the edited export) before batching it.
- **Evidence covers every item.** The preview lists each item with its effects and its XML by length and SHA-256. The `block-import-content` readback holds one row per block, with the item's `index`, compared with that item's own XML; the `readbackVerified` milestone reports `done`, `differs` or `exportFailed` over all of them as for a single import.

`xmlRef` works per item, but the inlined documents together must fit the 4 MiB bridge request (`RequestTooLarge`); split larger batches.

```json
{
  "kind": "block_import_xml",
  "payload": { "items": [
    { "xmlRef": "upload:...", "expectedBlockNames": ["fc3005_Station"] },
    { "xmlRef": "upload:...", "expectedBlockNames": ["fb1360_Belt", "fc1360_Belt"] },
    { "xmlRef": "upload:...", "expectedBlockNames": ["fc1361_NewBelt"], "groupPath": "groups/04_Stations/groups/1360" }
  ] }
}
```

On a field batch of 5 LAD blocks in different groups, 2 of them with two changed networks, the edits took 6 changes at about 145 s of fixed overhead each (checkpoint, compile, readback, save). As one change they pay that overhead once; each further item adds only its own preparation, preflight, import and readback. The expected saving is roughly 10 to 12 minutes for that batch at today's overhead; it is an estimate, not a measurement, and it shrinks as the fixed overhead per change shrinks. Offline-tested only; several documents under one compile have not been run natively yet.

### Network structure check

`block_import_xml` (single and batch), `safety_import_xml`, `graph_import` and the graphical edits check every `FlgNet` of the document offline at prepare, before any export or write:

- no UId is defined twice in one network (`DuplicateNetworkUid`);
- every `IdentCon` and `NameCon` in `Wires` names a direct child of `Parts`, and an `IdentCon` names an `Access` (`DanglingConnection`).

The refusal names the block, the network (compile unit `ID`), the line, the wire and the UId, and `details` carries `block`, `networkId` and `uid`. On the field run of 15 December 2026 a new Access sat inside another Access's array-index `Component`; the document passed 68 s of preparation and 73 s of preflight, and TIA refused it only at the write ("'IdentCon' does not exist at the object with UID '56'"), with two items already written. Every native FlgNet export in the repository's fixtures passes the check (offline test); it checks wiring only, so TIA still decides instruction and pin compatibility.

### A refused batch item

When TIA refuses item n of a `block_import_xml` batch inside `Blocks.Import`, the failed apply rolls the batch back in place, inside its own exclusive lease:

1. Items n-1 down to 0 are imported again from their `before-*.xml` exports, into the group they were imported into. The SHA-256 of each export is checked first.
2. The PLC is compiled, because TIA exports (and fingerprints) an imported block only once it is consistent. The compile is recorded as the `batch-import-rollback-compile` readback; every restored block must be consistent afterwards.
3. Every target of items 0..n is exported again and must equal its before-export, at the same block path. The refused item's targets are compared as for a [single refused import](#block-import-content-readback); the re-imported ones as the content readback compares an import, because TIA keeps no comment of an OB's `Informative` members through an import.

If all of that holds, the change ends `rolled_back` with the stage `block_import_batch_rolled_back` and a `batch-import-rolled-back` readback, and the next `change_prepare` is not blocked. The checkpoint save has run; the re-imports and the rollback compile are not saved. A refusal at item 0 ends `not_applied` as a single import does.

It covers only batches it can restore exactly: the refused item is the last one dispatched, and every target of a written item existed before (an item that created a block has no before-export; `batch-import-rollback-not-covered` names it). Any other case, and any failure, leaves `recovery_required` with `batch-import-rollback-failed` or `refused-import-unverified` and the reason. `change_restore` then rechecks the targets read-only, also in an attached user-owned TIA, without a fingerprint: import the named `before-*.xml` exports again by hand, compile, and call `change_restore`; equal targets end the change `rolled_back` and release the project without ending the worker. On the field run of 15 December 2026 the same situation ended `recovery_required`, `change_restore` refused with `FingerprintUnavailable` because the written FBs were inconsistent, and only stopping the worker by hand released the project (about 8 minutes). Offline tests only; the rollback has not run natively yet.

## Import a SIMATIC SD document

`source_upsert` with `language: "SIMATIC_SD"` imports one `.s7dcl` document as one new block through `ImportFromDocuments`. The change must compile. It refuses when a block of the declared name already exists; this route does not replace blocks. Since 14 December 2026 a document that `block_read` exported with `format: "simaticSd"` can be sent unchanged:

- **Native header.** The preview scans the declaration after the `{ ... }` pragma that starts a native export. It accepts the keys `S7_Optimized`, `S7_PreferredLanguage` and `S7_Language` (LAD, FBD, SCL or STL), `S7_Version`, `S7_BlockNumber` and `S7_BlockTitle`. Each value must be quote-free, and the keys may be on one line or one per line. Any other key or value leaves the pragma as content, which refuses with `SourceScopeMismatch`. A leading byte order mark is dropped; the import otherwise receives the document as sent.
- **Block number.** `S7_BlockNumber` pins the number, and `preview.blockNumber` shows it. If another block of the same kind (FB, FC, OB or DB) already uses it, prepare refuses with `BlockNumberCollision`, as `block_import_xml` does for `Number`. Remove the line and TIA assigns a free number. To import a copy into the project it was exported from, the block needs a new name and no number line.
- **Texts (`.s7res`).** `S7_BlockTitle` and the MLC ids in the body name multilingual texts in the `.s7res` file exported beside the `.s7dcl`. Pass that file's text as `resources`. Prepare writes it as `requested.s7res` next to `requested.s7dcl`, which is the pair `ImportFromDocuments` reads, and lists it in `preview.backups` with role `simatic-sd-resources`. The apply refuses with `ArtifactChanged` if it changed after the preview. Without `resources`, no `.s7res` is imported. Whether TIA then refuses the document or imports it without those texts has not been checked natively. `resources` is inline text up to 2 MiB; it has no reference form.

The header scan is unit-tested and was run over 32 local V21 `.s7dcl` exports, each of which reads as exactly one declaration. A native import of an unchanged export on an owned fixture has not been run yet ([TODO](../TODO.md#simatic-sd-documents-14-december)).

## Reserved words in SCL sources

TIA cannot generate an SCL source in which a declared name is a reserved SCL identifier written without quotes, such as a UDT member `Counter : Int;`. That failure comes during apply, after the checkpoint, so the change ends `recovery_required`; on 8 December 2026 a field project then needed a TIA restart. `source_upsert` (language `SCL`, including `patch` and every batch item) and `type_source_upsert` therefore check the source offline while preparing, before the change's targets are read (for a `patch`, the patched text right after the block's source was generated), and refuse with `SclReservedIdentifier`. Nothing is written and no `changeId` is issued.

- **Checked:** declared names in `VAR*` sections and `STRUCT` bodies (members, variables, constants, name lists, a name followed by `{ attributes }`), the names of `TYPE` and block declarations, and the first segment of a DB start value after `BEGIN`, also in instance DBs (`Counter := 5;`, `Counter.a := 5;`, `Counter[1] := 5;`).
- **Passes:** quoted names (`"Counter" : Int;`), references in code (`#Counter`, `#s.Counter`, a call parameter `(Counter := 1)`), a later path segment (`s.Counter := 5;`), jump labels, and anything in comments (including multilingual `(/* ... */)`), strings, `REGION` and `TITLE =` titles, header values (`AUTHOR : ...`, `FAMILY : ...`), attribute blocks and initial values (`[TRUE, FALSE]`). A bare reference in code without `#` (`Counter := 1;`) generates and then fails to compile; that rolls back like any compile error and is not checked.
- **The words** are the ones TIA V21 refused natively, not the whole keyword table of the TIA help. As a member or variable name: declaration words (`TYPE`, `VERSION`, `TITLE`, `NAME`, `AUTHOR`, `FAMILY`, `BEGIN`, `VAR`, `END_STRUCT`, ...), the classic data types (`BOOL`, `INT`, `REAL`, `TIME`, `DATE`, `TOD`, `STRING`, `CHAR`, `POINTER`, `ANY`, ...), `TRUE`, `FALSE`, `NULL`, `COUNTER`, `TIMER` and function block numbers (`FB1`). As a `TYPE` or block name also STL instructions and status bits (`A`, `O`, `L`, `T`, `CALL`, `NOP`, ...), some math functions (`ABS`, `SIN`, `SQRT`, `TRUNC`, ...) and addresses (`MW`, `IB`, `MW0`, `T1`, `DB10`). TIA accepts `IF`, `STEP`, `MAX`, `LTIME`, `DTL` and the `IEC_*` types as member names, and the pre-flight lets them through. The probe and the lists are in the [verification record](../verification/scl-reserved-words-20261208.md).
- **The fix:** quote the name where it is declared and in DB start values. References in code stay as they are. `details.identifiers` lists up to 20 hits with `line` (1-based; TIA's own message counts lines from 0), `word`, `quoted` and `position`.

STL/AWL and `SIMATIC_SD` sources are not checked.

## Unresolved symbols

When a block references a tag, block, data type or constant that no longer exists, TIA may refuse to export it as XML. `block_read` then returns `BlockExportUnavailable` with the block's language. SCL, STL and DB blocks can still be read with `format: "generatedSource"`, which does not change them. LAD and FBD blocks have no generated source, but `format: "simaticSd"` exports them as SIMATIC SD documents with the unresolved operands and does not change them; such a document can go back as a new block (see [Import a SIMATIC SD document](#import-a-simatic-sd-document)) (natively checked on an inconsistent LAD block, 14 November 2026).

Every compile result lists `compile.unresolvedSymbols`: each undefined name with its kind, compile target and the location of the message. The list comes from TIA's English compiler messages, so other UI languages list nothing. The worker never picks a replacement. Map each name explicitly: for example, a door or interlock signal needs the confirmed address and type from whoever owns the machine. Then recreate the symbol through an ordinary change such as `tag_table_import_xml`, which also works beside an inconsistent block. Each repair symbol is therefore a journaled change of its own; delete it later with `tag_delete` if it was only needed to make the block editable. Natively checked on 7 November 2026 (`local.unresolved-symbols.20261107`).

### Broken references after a DB restructuring

When a global DB or PLC data type is restructured, the blocks that use it keep the old paths: `"DB9900_GLOBAL".BASIC.Formatwheel.xJogMode` no longer resolves once `Formatwheel` was flattened into `BASIC`. `plc_tag_references` collects these paths in one report instead of one compiler message at a time, and plans the repair as ordinary `source_upsert` changes. Its `request` object:

1. **Report.** `{"mode": "report", "plcPath": "…"}`, optionally `blockPaths` (scan these too), `compileChangeId` (the `changeId` of an applied `plc_compile`; its error rows add the blocks they name and are matched to the paths they quote), `maxBlocks` (default 64, at most 256), `dataBlocks` (up to 64 further DB names a rename will target; the case-only and renumbered candidates of a root that names no block are read anyway) and `limit` (rows in the response, 1 to 500, default 50). The worker reads, without changing the project: the generated source of each inconsistent SCL/STL program block (the temporary external source is deleted again, as for `block_read format=generatedSource`; the project must be offline and writable), the XML of each LAD/FBD one, then the interfaces of the data blocks the code names and the PLC data types their members use, and the PLC's tag, constant, block, type and technology-object names. Everything is written into a hashed capture (`capture {path, sha256}`).
2. **Read the report.** `unresolved` lists each path that does not resolve, with `reason` (`UnknownMember`, `UnknownRoot`, `CaseMismatch`), the `resolvedPrefix` and `missing` member, `count`, `compileMessages` and the occurrences (block, line, column and the path text; LAD/FBD occurrences with their network and `noApplyRoute`). `candidates` are suggestions, never applied: `segmentRemoved` (`"DB9900_GLOBAL".BASIC.xJogMode` for the example above), `segmentInserted`, `sameLeaf`, `caseOnly`, `renumberedRoot` and `identicalMemberPath`; `status` is `suggested`, `ambiguous` or `missing` (the member is gone and needs a decision). `unverifiable` lists paths that reach a member whose type was not read (a system type such as `DTL`, an IEC timer instance, an array DB, a technology object, a protected or unread type): nothing below it is judged. Comments, strings, `REGION` names and network titles are never scanned. Repeat the report offline with `{"mode": "report", "capture": {…}}`.
3. **Plan the rename.** `{"mode": "rename", "capture": {…}, "renames": {"\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode": "\"DB9900_GLOBAL\".BASIC.xJogMode"}}`. Write paths as in SCL without indices. A key may be a prefix: `"\"DB9900_GLOBAL\".BASIC.Formatwheel"` → `"\"DB9900_GLOBAL\".BASIC"` renames every member below it, the longest key wins. An entry is refused when its old path still resolves (a rename repairs only what is broken) or its new path does not resolve. Only occurrences whose current path does not resolve are rewritten, index expressions kept (`arr[#i].Position` → `arr[#i].Pos`); a path with whitespace inside, an indexed segment that would move, or a result that would not resolve is listed under `skipped`. Each planned block returns `edits` (line, column, old and new text), `lineEdits`, a `diff`, the `patchedSource` artifact and `change`, a `source_upsert` payload with `sourceRef` and the block's own name. The patched text is checked by lexing it again and by its block declaration.
4. **Apply.** A planned change replaces the whole block with the captured text, so capture right before planning and do not edit those blocks in the TIA editor in between; each planned block lists its `capturedModifiedDate`. Review each diff, then `change_prepare` the block's `change` and `change_apply` it with `compile: true`. One block per change: `source_upsert` replaces an inconsistent SCL/STL block from its generated source backup ([unresolved symbols](#unresolved-symbols)). Run the report again afterwards. LAD/FBD occurrences stay to change by hand or with `graphical_operand_set`.

Broken paths through locals or parameters (`#axis.OldMember` after a PLC data type change) are not global references and are not found; the compiler messages still name them. Offline tests only: the generated-source text of an inconsistent block, the compiler's wording of a broken member path and the DB exports of a restructured PLC are not natively checked yet ([TODO](../TODO.md)).

## Compile an existing PLC without importing or editing

Use `change_prepare` with `kind: "plc_compile"`, an empty `payload: {}` and the
exact `plcPath` returned by inventory. `scopePath` and mutation payload fields
are refused. The preview identifies the selected PLC software; this operation
does not compile all project devices or establish hardware/runtime correctness.

Apply the returned `changeId` and `previewHash` with a new `idempotencyKey`,
`checkpointSave: true`, `compile: true`, and an explicit `save` choice. The
qualification harnesses require `save: true`. Current in-memory project edits
are saved and archived before compiler dispatch. Compilation can change native
generated state, even though no parameter write or XML import is requested.

The journal records `compile_only_requested`, then `compiler_dispatching`,
`compile_finished`, and (when requested after successful compilation)
`changed_project_saved`; it does not claim `mutation_applied`. Complete compiler
findings, including errors, report `compilerSucceeded=false` without creating a
recovery lock. The warnings are those of the objects this compile recompiled
(`compile.warningsComplete: false`, [compile verification](#compile-verification)),
not a complete warning list. Incomplete diagnostics, infrastructure failures, changed target
identities and uncertain outcomes retain recovery state. Inspect `change_status`
and use explicit recovery; never replay
an uncertain compiler call. Compile-only fingerprints cover exact compiler target
identity and project save state; they do not export inconsistent blocks or claim
source-content preservation. Compilation operates on current source.

Encoder and safety qualification compile before capturing their baseline exports.
Recovery recompiles the restored copy through the same operation. Retained
original requests, ownership, stage order and exact compiler targets are checked;
a same-value parameter write or unchanged XML import is not a fresh compile-only
proof. Historical reports remain unchanged and cannot substitute for the new
baseline policy. [Verification and native limits](../verification/plc-baseline-20261017.md).

## Supported payloads

When a library import selects both a dependency and its consumer, `preview.instantiationOrder`
lists the selected versions in dependency-first order. This prevents Siemens from creating the
dependency in a source folder before its explicit import. `dependencyPathPolicy` keeps existing
target paths when Siemens encounters a dependency path conflict; it never moves a reused object
to the library's folder. Cyclic selected roots are refused during preparation; existing objects
still require the normal identity and reuse checks.

Selectors inside a payload refer to the PLC chosen by the outer `plcPath`, or to exact hardware paths returned by inventory/`engineering_read`.

Block/type/tag-table changes also accept an exact `scopePath` for a standard PLC or software unit and an optional existing `groupPath`, absolute or relative to the scope (`groups/04_Stations`; a group name that needs escaping, such as one with a space, is written escaped as `project_inventory` lists it). Existing objects retain their parent group: omit `groupPath` for an update, or name the current group in any of those spellings (case and escaping do not matter). A different group refuses with `GroupMismatch`, whose message and `details` name the current group. Use `blockPath`, `typePath` or `tagTablePath` for an exact existing target. Rename/delete/graphical operand operations accept `blockPath` without a redundant `blockName`. A short name shared by scopes or namespaces is rejected as ambiguous. Nonempty block/type namespaces appear explicitly in canonical paths as `.../namespaces/<namespace>/<name>`. Source uses the native `NAMESPACE` / `END_NAMESPACE` wrapper; XML's namespace must agree with an exact selected path. Each import targets one scope, group and namespace. See [canonical identities and scope routing](../reference/object-model.md).

| Kind | Payload | Current scope |
|---|---|---|
| `plc_compile` | Empty `{}`; exact top-level `plcPath` | Checkpointed PLC-software compilation, `compile=true`; no parameter writes/imports. Generated native state may change. |
| `device_compile` | `devicePath` (exact device path of the device compiler inventory, `/projects/<project>/devices/<device>`) | Checkpointed compilation of one device's hardware and software, `compile=true`; no other mutation. Findings carry `location`, `hardwarePath` and `parameters`, grouped per module in `messageGroups` ([compile warnings per axis](drives.md#compile-warnings-per-axis)). |
| `project_compile` | Empty `{}` | Checkpointed compilation of every device of the project in inventory order, `compile=true`; the target list must equal the preview at dispatch. |
| `hmi_compile` | `target: { family, hmiPath }` from `library_query` `hmi_targets` | Checkpointed compilation of one HMI target, `compile=true`: Classic HMI software, or the owning device for Unified. |
| `project_simulation_enable` | `enabled: true` or `false` | Sets only `IsSimulationDuringBlockCompilationEnabled`, with checkpoint and a compile of every device: the setting changes how every PLC compiles, so no `plcPath` is needed in a project with several PLCs. Does not start or download to a simulator. |
| `project_attributes_set` | `attributes: {...}` with any of `Author`, `Copyright`, `Family`, `Version` | Project-scoped string attributes that native attribute info reports readable and writable; preview shows before/requested values and apply records verified readback. `Comment` is multilingual and not writable here. |
| `project_languages_set` | Any of `addActive: [...]`, `removeActive: [...]`, `referenceLanguage`, `editingLanguage` (culture names such as `"en-US"`) | Languages must be supported by the project. Removing the current or requested reference/editing language is refused, and both must be active afterwards. Apply adds, sets, then removes, and verifies the full active/reference/editing readback. Removing a language can discard its texts; the checkpoint archive is the way back. |
| `source_upsert` | `language: "SCL"` or `"STL"`/`"AWL"`, `source`, `expectedBlockNames: [...]`; or `language: "SIMATIC_SD"` with one new block and optional `resources` (its `.s7res`); or `blockPath`, `patch: {baseSha256, edits}`; or `items: [...]` of SCL/STL sources or patches | Creates or updates the explicitly declared FB/FC/OB/DB set through a temporary external source, which is deleted again right after generation ([temporary external source](#temporary-external-source)). Existing block languages must be preserved. Absolute references overlapping owned F-I/O refuse before generation because TIA may create implicit safety tags; the lexical scan conservatively includes comments and quoted text. A `patch` edits one SCL/STL code block's generated source by line ([patch a block's source](#patch-a-blocks-source)); `items` carries several sources of one software scope, each generated into its own group, under one checkpoint, compile and rollback ([several sources in one change](#several-sources-in-one-change)). An SCL source that declares a reserved word unquoted refuses with `SclReservedIdentifier` ([reserved words](#reserved-words-in-scl-sources)). A native SIMATIC SD export can be imported unchanged as a new block ([SIMATIC SD document](#import-a-simatic-sd-document)). |
| `block_import_xml` | `xml`, `expectedBlockNames: [...]`; F-blocks: `safetyAcknowledged: true`, optional `safetyCredential`; or `items: [...]` of standard documents | Native SimaticML import for standard FB/FC/OB/DBs; also supports exported LAD/FBD XML round trips. `items` carries documents of several block groups of one software scope under one checkpoint, compile and readback ([several LAD blocks in one change](#several-lad-blocks-in-one-change)). With `safetyAcknowledged` it imports F-LAD/F-FBD/F-DB blocks through the safety route ([editing the safety program](#editing-the-safety-program)). Absolute I/O operands are checked against owned F-I/O before import, including graphical edits and project-ward VCI block imports; an unqualified XML I/O type or offset refuses on a PLC with F-I/O. |
| `graph_import` | `graphRef` (retained GRAPH document) or `path` (inside the Host artifact directory), `expectedBlockNames: [one name]` | Imports one GRAPH v6 block document through the `block_import_xml` route. The Host refuses documents with reader errors, unsupported grammar or empty Interlock/Supervision modules (`EmptyNativeCondition`) first. Requires `compile=true`; the compiled block must re-export unchanged beyond `DocumentInfo` before saving. See the [GRAPH workflow](../reference/graph-host-workflow.md#native-export-and-import). To add, remove or rename steps and transitions, set comments/titles or set contact-series conditions, first run the Host-only `graph_edit` tool on a retained document and import its result handle ([typed edits](../reference/graph-host-workflow.md#typed-edits)); added steps/transitions can fail the exact readback. Verified (`local.graph_changes.20261028`). |
| `graphical_operand_set` | `blockName` or `blockPath`, `networkId`, `accessUid`, `components: [...]`; F-blocks: `safetyAcknowledged: true`, optional `safetyCredential` | Changes selected existing symbolic operand components in a standard LAD/FBD network, or with `safetyAcknowledged` in an F-LAD/F-FBD network ([editing the safety program](#editing-the-safety-program)). See the narrow scope below. |
| `graphical_typed_edit` | Wrapper `model` plus exact `blockPath` or new-block scope/namespace; optional explicit `instances` | Versioned LAD power flow or FBD dataflow, exact declarations and hash-bound native profiles. Boolean/comparison/call/timer/counter families (MOVE, arithmetic, TONR and edge detectors are accepted but have no captured profile yet), supported edits/insertion/creation and coordinated instance effects use mandatory compile and complete native readback. See [typed builders](typed-lad-fbd-builders.md) for the supported target matrix and separate qualification gates. |
| `graphical_network_patch` | `blockName` or `blockPath`, `networkId`, optional `upsertXml: [...]`, optional `removeUids: [...]`; F-blocks: `safetyAcknowledged: true` | With `safetyAcknowledged` also F-LAD/F-FBD. Inserts/replaces explicitly identified native `Access`, `Part`, `Call` or `Wire` fragments; removes explicitly identified supported nodes. The resulting network must retain valid unique UIds and connector references. |
| `graphical_network_insert` | `blockName` or `blockPath`, `afterNetworkId`, `compileUnitXml`; F-blocks: `safetyAcknowledged: true` | With `safetyAcknowledged` also F-LAD/F-FBD. Inserts one complete native `SW.Blocks.CompileUnit` after an existing same-language LAD/FBD network. All incoming object IDs must be explicit and unused. |
| `call_parameter_set` | `blockName` or `blockPath`, `networkId`, `callUid`, `parameterName`, `components: [...]`; F-blocks: `safetyAcknowledged: true` | With `safetyAcknowledged` also F-LAD/F-FBD calls. Changes a single simple symbolic call argument in standard SCL/LAD/FBD. Graphical shared Access nodes and compound expressions are rejected. |
| `call_connection_set` | `blockName` or `blockPath`, `networkId`, `callUid`, `parameterName`, `targetAccessUid` | Reconnects one isolated LAD/FBD call parameter to an existing simple symbolic Access in the same network. Unavailable on V21: TIA imports a network only when every Access is wired exactly once, so prepare refuses every move between existing Accesses with `AccessWiringUnsupported`. |
| `block_rename` | `blockName` or `blockPath`, `newName` | Renames one standard, unprotected block and verifies old/new names in the selected namespace. Compile checks affected references. |
| `block_delete` | `blockName` or `blockPath`, optional `dependencyPolicy: "rejectReferenced"`; F-blocks: `safetyAcknowledged: true`, optional `safetyCredential` | Deletes one standard, unprotected block only after conservative dependency checks at prepare and apply; with `safetyAcknowledged` one unused user F-block ([editing the safety program](#editing-the-safety-program)). The policy defaults to `rejectReferenced`; no cascade deletion is available. |
| `block_number_set` | `blockName` or `blockPath`, `number` (1-65535) | Sets `AutoNumber=false` and `Number` on one standard, unprotected block and reads both back. A number used by another block of the same kind (FB, FC, OB or DB) in the PLC is rejected. |
| `instance_db_create` | `name`, `instanceOfName`, optional `number` (1-65535, else auto-numbered), optional `groupPath` | `PlcBlockComposition.CreateInstanceDB` of one new instance DB in the standard PLC program scope. `instanceOfName` names exactly one unprotected standard FB of that scope; `R_TRIG`/`F_TRIG` are refused because TIA deletes an unreferenced instance DB of them when it compiles; timer/counter storage (`IEC_TIMER`/`IEC_COUNTER`) keeps the `source_upsert` route. Name and DB-number collisions in the PLC, software units and namespaces refuse. Requires `compile=true`; name, number and `InstanceOfName` are read back after creation and again after compile and save. Natively qualified for a user FB instance DB (`local.plc_object_mutations.rerun.20261028`). |
| `block_attributes_set` | `blockName` or `blockPath`, `attributes: {...}` | Writes `HeaderAuthor`, `HeaderFamily`, `HeaderName`, `HeaderVersion` on one standard, unprotected block; OBs also accept `PriorityNumber`, `CyclicTime`, `PhaseOffset` and `ProcessImagePartNumber`. Native attribute metadata must also report each one as writable. |
| `block_protect` / `block_unprotect` | `blockName` or `blockPath`, `credential` (a `protected-credential-reference.v1` from the [Host credential store](../reference/protected-credentials.md)), optional `vaultName` | Know-how protects one standard unprotected block (before-XML backup) or unprotects one standard protected block, with compile, checkpoint and `IsKnowHowProtected` readback. F-blocks, safety units and generated blocks are refused. Plaintext passwords and unknown payload fields are refused; preview and journal hold only the reference and its expected public binding. At apply the Host checks the reference against its vault and hands the secret, sealed to that one apply, to the worker ([credential route](../reference/protected-credentials.md#change-apply-credential-route)); a mismatched, missing, retired or busy credential refuses before the checkpoint. |
| `block_write_protection_set` | `blockName` or `blockPath`, `action: "define"`, `"change"`, `"enable"` or `"disable"`, `credential`, `newCredential` (only for `change`), optional `vaultName` | Native `PlcBlockWriteProtectionProvider` with `IsDefined`/`IsProtected` readback on one standard unprotected block. V21 cannot remove a defined password; `disable` only turns protection off. Same credential route and refusals as above; write protection needs its own credential (`resourceId: "write"`). |
| `type_source_upsert` | `source`, `expectedTypeNames: [...]` | SCL source containing only complete `TYPE` declarations, generated through a temporary external source that is deleted again ([temporary external source](#temporary-external-source)). A reserved word declared unquoted refuses with `SclReservedIdentifier` ([reserved words](#reserved-words-in-scl-sources)). |
| `plc_type_import_xml` | `xml`, `expectedTypeNames: [...]` | Native `SW.Types.PlcStruct` XML import. Protected existing types are rejected. |
| `type_rename` | `typeName` or `typePath`, `newName` | Native rename of one unprotected UDT within its existing group, software scope and namespace. |
| `type_delete` | `typeName` or `typePath`, `dependencyPolicy: "rejectReferenced"` | Deletes one unprotected UDT only after the conservative offline dependency scan succeeds. |
| `tag_table_import_xml` | `xml`, `expectedTableNames: [...]`; or `tagTableName`, `tags: [...]` ([row form](#tag-rows-and-the-hardware-cross-check)) | Native `SW.Tags.PlcTagTable` import. Tag collisions outside the previewed tables are rejected, and so is any imported tag on an absolute I/O address inside the address range of an F-I/O the PLC owns (`SafetyBoundary` at prepare, before anything is imported). |
| `tag_table_create` | `tagTableName`, optional `scopePath`, `groupPath` | Creates one empty tag table; the name must be free in the software scope across all tag-table groups (case-insensitive). |
| `tag_table_rename` | `tagTableName` or `tagTablePath`, `newName` | Renames one tag table; its members stay, and `newName` must be free in the software scope. |
| `tag_table_delete` | `tagTableName` or `tagTablePath` | Deletes one empty user tag table (no tags, no user constants); the default tag table is refused with `DefaultTagTable`, a non-empty table with `TagTableNotEmpty`. |
| `tag_set` | `tagTableName` or `tagTablePath`, `memberName`, `attributes: {...}`; or `items: [{tagTableName or tagTablePath, memberName, attributes}]` ([many edits in one change](#many-tag-edits-in-one-change)) | Edits an existing tag's exposed writable `Name`, `DataTypeName` and/or `LogicalAddress`. A new `LogicalAddress` inside the address range of an F-I/O the PLC owns refuses at prepare with `SafetyBoundary`; nothing is written. With `items`, 1 to 500 such edits in one software scope share one fingerprint check, checkpoint archive, compile and save; a refusal on any item refuses the whole change before a write. A safety tag is refused (`SafetyBoundary`) with two exceptions, each a single `tag_set` with `safetyAcknowledged: true`: `attributes` holding only `Name` [renames it](#renaming-a-safety-tag), and `attributes` holding only `LogicalAddress` moves a tag the safety program uses into F-I/O user data ([F-I/O addresses](#editing-the-safety-program)). |
| `constant_set` | `tagTableName` or `tagTablePath`, `memberName`, `attributes: {...}` | Edits an existing user constant's exposed writable `Name`, `DataTypeName` and/or `Value`. System constants are excluded. |
| `tag_delete` / `constant_delete` | `tagTableName` or `tagTablePath`, `memberName`, `dependencyPolicy: "rejectReferenced"` | Deletes exactly one existing tag or user constant after dependency checks. |
| `tag_create` | `tagTableName` or `tagTablePath`, `name`, `dataTypeName`, `logicalAddress` | Creates one tag in an existing table. Names already used by a tag or constant in the software scope are rejected. An absolute I/O address inside the address range of an F-I/O the PLC owns refuses at prepare with `SafetyBoundary` (TIA would make it a safety tag), before anything is created; a created tag TIA still reports as a safety tag fails verification. Readback is exact, so use native spelling such as `%M0.0`. The F-I/O refusal of `tag_create`, `tag_set`, `tag_table_import_xml`, project-ward `vci_synchronize` and tag-table `library_instantiate` was rechecked natively on an F-CPU with ET 200SP F-DI (`local.safety.fio-routes.20261101`). |
| `constant_create` | `tagTableName` or `tagTablePath`, `name`, `dataTypeName`, `value` | Creates one user constant in an existing table with the same scope-wide name collision check and exact readback. |
| `group_create` | `groupKind: "blocks"`, `"types"` or `"tags"`, `groupPath`, `name`, optional `scopePath` | Creates a user group below the exact existing parent `groupPath`. |
| `group_rename` | `groupKind`, `groupPath`, `name`, optional `scopePath` | Renames the exact existing user group to `name`; generated/root groups are excluded. |
| `group_delete` | `groupKind`, `groupPath`, `dependencyPolicy: "rejectReferenced"`, optional `scopePath` | Deletes only an empty existing user group. |
| `software_unit_create` | `name`, optional `namespacePreset`; outer `plcPath` | Creates one standard software unit and reads back its name and preset. Name collisions with any unit are refused; master-copy instantiation and rename are the kinds below. |
| `software_unit_create_from` | `libraryId` (from `library_open`/`library_list`), `masterCopyPath` (from `library_query`), `name`, optional `onNameConflict: "refuse"` (default) or `"rename"`; outer `plcPath` | Creates one standard unit from a master copy holding exactly one software unit (`PlcUnitComposition.CreateFrom`) and renames it to `name`. When the template's unit name already exists in the PLC, `refuse` refuses at prepare and `rename` inserts with `MasterCopyMode.Rename`. A unit master copy describes only the unit, and `Rename` also renames the copy's members whose names exist in the PLC (observed: block `UnitFb` became `UnitFb_1`, a default tag table `_3` became `_4`). The `createdUnitMembers` readback lists the new unit's blocks, types and tag tables and every `<existing name>_<n>` rename; a renamed block or type fails the apply after the compile (`MutationVerificationFailed`, checkpoint recovery through `change_restore`), a renamed tag table is only reported. So a same-PLC copy works for units without blocks or types. A tag or constant of the copy created as `<name>(<n>)` beside an existing `<name>` (as `library_instantiate` would) fails the same way. The unit's tag tables come along unread, so the master copy is refused at prepare (`SafetyBoundary`) while the PLC owns, or may own, any F-I/O address range, as a tag-table master copy is. A master copy's name and creation date changing after prepare refuses with `StaleRevision`. |
| `software_unit_rename` | `unitPath`, `name` | Renames one standard unit (`PlcUnitBase.Name`) and reads the unit back under the new name. Refused while any unit relation names the unit (`DependencyExists`, listed like `software_unit_delete`), for a name in use and for the current name. |
| `software_unit_relation_set` | `unitPath`, `relatedUnitPath`, `relationType: "SoftwareUnit"`, `action: "add"` or `"remove"` | Adds or removes one relation between two exact standard units of the same PLC. Duplicates, self-relations and relations that would close a cycle are refused; `NonUnitDB`/`TODB` relations are not supported. |
| `software_unit_publication_set` | `objectPath`, `attributes: { "Access": "Published" }` or `"Unpublished"` | Writes the native `Access` (`UnitAccessType`) attribute of one exact unit block or PLC data type when metadata declares it readable and writable, then reads it back. OBs and protected, safety, generated or PLC-root objects are refused. |
| `software_unit_delete` | `unitPath`, optional `dependencyPolicy: "rejectReferenced"` | Deletes one empty standard unit (no blocks, types, tags/constants, user groups, external sources or user text lists). It is refused while any unit relation names it; empty tag tables and the unit's own relations go with it and are listed in the preview. |
| `hardware_add` | `typeIdentifier`, `itemName`, `deviceName`, optional `configureScratchSecurity: true`, optional `failsafeRuntimeAccess: true` | Creates a device with the exact installed catalog identifier. The security option is restricted to newly created CPUs in the current worker-owned scratch project. `failsafeRuntimeAccess` (only with `configureScratchSecurity`) gives the generated runtime user "Full access including fail-safe" instead of "Full access", which an F-CPU compile requires. |
| `hardware_copy_device` | `sourceHardwarePath` (exact device path), `copies` (1..256 rows of `name`, `headModuleName`, `ipAddress`, `subnetName`, optional `ioSystemName`), optional `targetGroupPath` (existing device user group), optional `replaceExisting: true` | Copies one device without PLC software (a SINAMICS drive device, for example) through a temporary project-library master copy: one `Devices.CreateFrom` per copy, device and head module renamed, the explicit address written, subnet and IO system connected; the master copy is deleted on success and on failure. Requires `compile=true`. Name, address, subnet, IO system, group and count errors refuse before the first write; a name collision refuses with `ObjectExists` unless `replaceExisting`, whose preview lists every device it deletes. A failure after the first write stops with `DeviceCopyIncomplete` naming the created and deleted devices; restore the checkpoint. See [drives](drives.md#copy-a-drive-device-hardware_copy_device). |
| `drive_copy_with_technology_objects` | `sourceHardwarePath` (exact drive device path), `copies` (1..32 rows of `name`, `headModuleName`, `ipAddress`, `subnetName`, optional `ioSystemName`, optional `technologyNames` (source `technologyPath` to name), optional `technologyConnections` (up to 16 `to_connect` rows naming the source `technologyPath`)), optional `targetGroupPath`, `technologyObjects` (exact paths), `technologyTargetGroupPath`, `includeSharedTo: true` with `sharedToTargetCopy` (shared `technologyPath` to copy names) | Copies a drive device N times with the technology objects connected to it by exact address (never by name) and binds each copy's objects to the copy's own drive, keeping encoder activation and channel: `hardware_copy_device`, one `to_copy` per object and `to_connect` rows under one checkpoint, per-copy progress and a whole-graph readback. Requires `compile=true`. Safety, protected, unresolved and shared objects are skipped and reported; a shared object needs `includeSharedTo` and an explicit `sharedToTargetCopy` (`SharedTechnologyObjectNotMapped`); a slot on a non-drive target needs a row per copy (`ConnectionTargetRequired`). A failure after the first write stops with `DriveTechnologyCopyIncomplete`; restore the checkpoint. See [drives](drives.md#copy-a-drive-with-its-technology-objects-drive_copy_with_technology_objects). |
| `hardware_plug` | `hardwarePath`, `typeIdentifier`, `name`, `positionNumber` | Uses `CanPlugNew` and `PlugNew` for a selected parent/slot. |
| `hardware_delete` | `hardwarePath` | Deletes a non-built-in pluggable item. CPUs, HMIs and containers holding software are excluded. |
| `hardware_attributes` | `hardwarePath`, `attributes: {...}` | Writes only the bridge's reviewed attribute subset when native metadata also permits read/write, and the item type's [capability profile](network-inspection.md#module-capability-profiles) declares it writable when one exists. On an IO controller's PROFINET interface the subset includes `DeviceReplacementWithoutExchangeableMedium` and `OverwriteDeviceNames` (booleans; overwriting needs device replacement on), not yet written natively ([device replacement](network-inspection.md#profinet-topology-review-and-device-replacement)). |
| `hardware_cpu_parameters` | `hardwarePath`, `attributes: {...}` with any of `CycleMaximumCycleTime`, `CycleMinimumCycleTime`, `CycleEnableMinimumCycleTime`, `CycleCommunicationLoad`, `StartupActionAfterPowerOn`, `StartupComparisonPresetToActualModule`, `StartupConfigurationTimeout`, `TimeSynchronizationNtpV2`, `TimeOfDayLocalTimeZone`, `TimeOfDayActivateDaylightSavingTime`, `PlcAccessControlConfiguration`; optional `protectionLevel` (`ReadAccess`, `HMIAccess` or `NoAccess`) with `credential` (the full-access password's `protected-credential-reference.v1`, [binding](../reference/protected-credentials.md#change-apply-credential-route)) and optional `vaultName`; `attributes` may be empty when `protectionLevel` is given | Writes only reviewed CPU parameters the item declares, with before/after preview, typed readback, device compile and configured-hardware preservation; unchanged requests refuse. `CycleMinimumCycleTime` exists only while `CycleEnableMinimumCycleTime` is true (enabling needs a value). Request the daylight-saving flag together with a zone that changes it. `PlcAccessControlConfiguration` takes only an enabled mode's exact name. Entering an access-level mode needs `protectionLevel` and `credential` in the same change, because V21 compiles those modes only with the full-access password; the Host routes it to that one apply. Full access (with or without fail-safe), a level outside an access-level mode, a missing credential and any other payload field refuse at prepare. V21 refuses the level while UMAC runtime access is enabled on the device, as on every owned scratch CPU, so the protection level is not natively qualified ([record](../verification/cpu-protection-20261030.md)). The other parameters are natively qualified on CPU 1511-1 PN V4.1 ([record](../verification/plcsim-openness-gaps-20261029.md)). |
| `hardware_address_set` | `hardwarePath`, `ioType`, `oldStartAddress`, `startAddress`, optional `safetyAcknowledged` | Changes the start byte of exactly one configured I/O range; `ioType` must match the native inventory value. Length is preserved. Ownership and overlaps are checked again at apply time. Safety hardware is refused unless `safetyAcknowledged: true` selects an F-module of the selected F-PLC ([F-I/O addresses](#editing-the-safety-program)). |
| `hardware_replace` | `hardwarePath`, `typeIdentifier`, optional `acceptLoss: true`, optional `acceptAddressChange: true` with `acknowledgedTags: [...]` | Changes one pluggable module's type with `DeviceItem.ChangeType` to an exact installed catalog identifier. Built-in and software-bearing items are excluded. The preview lists the subtree's addresses and child items; lost ones fail after the write (checkpoint restore) unless `acceptLoss` is true. Lost port interconnections always fail. With `acceptAddressChange`, addresses may move or resize: tags on the module's addresses must be named exactly in `acknowledgedTags` (else `AddressReferenced`), and the readback maps old to new ranges. See [network inspection](network-inspection.md#address-changing-replacement). |
| `hardware_shared_device_access` | `hardwarePath` (a module or submodule of an assigned IO device), `accessType` (`PLC` with `assignmentTargetPath`, or `OutsideOfProject`), optional `externalIoControllers` (with `OutsideOfProject`) | Sets `SharedDeviceAccessConfigured` and `SharedDeviceAssignmentTarget`, from which V21 derives the read-only `SharedDeviceAccessType`. A direct PLC-to-PLC move is refused (set `OutsideOfProject` first). Address ranges keep their type, start and length with at most one owner among the station's I/O-system PLCs, except that `OutsideOfProject` releases the subtree's addresses and `PLC` brings them back owned by the target. See [shared devices](network-inspection.md#shared-devices). |
| `hardware_port_connect` / `hardware_port_disconnect` | `hardwarePath`, `partnerHardwarePath` (both exact port device items); connect also takes a cabling list `items`, each item with `hardwarePath` or `device` + `port`, and `partnerHardwarePath` or `partnerDevice` + `partnerPort` | Connects two free ports or disconnects two linked ports with `NetworkPort.ConnectToPort`/`DisconnectFromPort`; forward and reverse `ConnectedPorts` readback and configured-hardware preservation including all port links. A cabling list connects up to 100 links in one change after refusing self-loops, a port used twice and ports that already have a partner. See [topology review](network-inspection.md#profinet-topology-review-and-device-replacement). |
| `hardware_transfer_area_create` / `hardware_transfer_area_delete` | `hardwarePath` (a PROFINET interface in I-device mode), `name` | Creates one controller-device (`CD`) transfer area with `TransferAreaComposition.Create`, or deletes the area with that exact name. A new I-device compiles only with a transfer area. Name readback and configured-hardware preservation including every I-device interface's transfer areas. See [transfer areas](network-inspection.md#port-topology-module-replacement-and-gsd-export). |
| `network_configure` | `hardwarePath`, optional `nodeName`, optional `subnetName` or `disconnect: true`, optional `attributes: {...}` | Configures an offline network node, connects it to an existing/new subnet, or disconnects it. Apply verifies configured-hardware preservation: only the selected node's requested attributes and subnet may change; `compile` stays optional. |
| `network_mrp_set` | `hardwarePath` (a PROFINET interface), `role` (`NotInRing`, `Manager`, `Client`, `ManagerAuto`), optional `domainName`, optional `createDomain: true` | Sets the `MediaRedundancyRole` of the interface's one MRP instance and optionally moves it into a named MRP domain of its subnet (created first with `createDomain`). A ring role needs both ring ports, and a role that would link a ring port to a non-ring port is refused (`NetworkPrerequisite`). Ring ports stay; close the ring with `hardware_port_connect`. See [media redundancy](network-inspection.md#media-redundancy-mrp). |
| `connection_create` | `hardwarePath` (owner exposing `CommunicationManagement`), `connectionType`, `localInterfacePath`, optional `localNodeName`, `partnerTargetPath`, `partnerInterfacePath`, optional `partnerNodeName` | Creates one connection of an explicit V21 type (`S7Connection`, `TcpConnection`, `UdpConnection`, `IsoConnection`, `IsoOnTcpConnection`, `FdlConnection`, `PtpConnection`, `HmiConnection`) through `ConnectionComposition.Create<T>`. Verifies native type/endpoint equality and an unchanged rest of the owner's connection table. Unspecified partners are not supported; compile is mandatory. |
| `connection_delete` | `hardwarePath`, `connectionName`, optional `connectionId` | Deletes exactly one connection of the owner, matched by `LocalConnectionName` and optional `LocalConnectionId`. Program/HMI consumers are not scanned; the mandatory device compile is the only consumer check. |
| `connection_set` | `hardwarePath`, `connectionName`, optional `connectionId`, `attributes: {...}` | Writes only `LocalActiveEstablishment`, `PartnerActiveEstablishment`, `LocalPort`, `PartnerPort`, `PartnerAddress`, `LocalTsap`, `PartnerTsap`, `LocalLsap`, `PartnerLsap`, each also native read/write. Names and IDs stay read-only. Compile is mandatory. |
| `certificate_create` | `hardwarePath` (CPU with a local certificate store), `usage` (`Tls`, `OpcUaClient`, `OpcUaClientServer`, `OpcUaServer`, `WebServer`), `subjectCommonName`, `subjectAlternativeNames: [{ type: "Dns"/"Email"/"Uri"/"IP", value }]`, `validFromUtc`, `validUntilUtc` | `GetCertificateTemplate(usage)` with exactly these names and UTC validity, then `Certificates.Create`. TIA chooses the issuer. The public export of the new certificate must read back the request. Refused while the global certificate store is enabled. Verified (`local.access.qualify.rerun.20261028`). |
| `certificate_import` | `hardwarePath`, `uploadRef` (committed artifact upload), `format: "der"` or `"pem"` | The Host converts the upload to exact public DER; PFX/PKCS#12, PKCS#7, private keys, surplus data and any other field (including a password) refuse. `Certificates.Import(FileInfo)` of the hash-pinned copy; readback requires one new certificate without a private key and the same SHA-256. Import does not establish trust. |
| `certificate_assign` | `hardwarePath` (store owner CPU), `targetPath` (that CPU or a subitem), `attributeName` (native read-write attribute ending in `Certificate`, for example the web server or OPC UA server certificate), `certificateId` (`null` unassigns), `expectedCertificateId` | Refuses when the current assignment differs from `expectedCertificateId`; `SetAttribute` and Id readback. Attribute names are discovered at runtime, not taken from V21 metadata. |
| `certificate_delete` | `hardwarePath`, `certificateId` | Deletes a local certificate only when no certificate attribute, runtime-managed supported service or UMC trusted id on its device references it and every such reference was readable. Program and online references are not scanned. |
| `hmi_engineering` | `schemaVersion: 1`, `operation`, exact HMI `target`, `expectedContentHash`, plus the operation's fields ([schema](../../contracts/hmi-engineering.v1.schema.json)) | Classic `BackColor`/whole-object XML import; Unified tags, external PLC tags (root tags and global DB members), integrated connections, discrete/analog alarms, data/alarm logs, runtime settings (`StartScreen`), screens, screen items, tag dynamizations, event handlers (bounded raw script, never executed), item properties, faceplate placement and bindings. Every operation stays behind the closed HMI preservation gate; Classic `classic_xml_import`/`BackColor` and Unified `external_tag_create` have their own kinds below. See [HMI engineering](hmi-engineering.md). Not natively qualified. |
| `hmi_text_list_import` | `schemaVersion: 1`, the Unified `hmiDevice` `target`, `expectedContentHash`, `recordId` of an `hmi_text_list_author` or `hmi_text_list_generate_set` record, `outputId` for a set | Imports one retained candidate pair with `HmiTextListComposition.Import`. The Host refuses content V21 would change; the candidate lists must read back exactly and every other list and HMI node unchanged; compiler errors and warnings must not change. Admitted in production for `unified-comfort` and `unified-pc` (natively qualified 31 October, `local.hmi.text-list-import.route.20261031`); see [text-list authoring](../reference/unified-text-list-authoring.md#importing-a-candidate-into-a-project). |
| `hmi_classic_import` | The `hmi_engineering` payload of `classic_xml_import` (exact Classic screen or tag table, `xml`), `scalar_property_set` (exact Classic screen, `properties: { BackColor }`), `classic_tag_table_create` (exact existing Classic tag table as `target`, `xml` the complete export of a new table) or `classic_tag_add` (exact existing Classic tag table as `target`, `name`, `plcTag`, `connection`, `acquisitionCycle`) | The `hmi_engineering` bodies past the preservation gate: compile after the checkpoint, import with `ImportOptions.Override` (`classic_tag_table_create`: `ImportOptions.None` beside the target table, refused when a table or tag name is taken; `classic_tag_add`: the table's export plus a clone of a captured tag of the same PLC data type), target readback, every other export unchanged, compiler errors and warnings unchanged. A failed tag-table import recovers in the open project. Admitted in production on `classic-comfort` (natively qualified 1 November, `local.hmi.classic-import.route.20261101`); `classic_tag_table_create` and `classic_tag_add` on `classic-rt-advanced` only (8 and 15 December 2026); templates, popups, slide-ins, global elements and the rest stay refused. See [HMI engineering](hmi-engineering.md#adding-one-plc-tag-classic_tag_add). |
| `hmi_screen_create` | The `hmi_engineering` payload of `screen_create` (the HMI itself, a new name, Width and Height equal to an existing screen's) or `item_create` (an exact screen, a new name, an allowlisted `itemType`, a rectangle within the screen) | Creates one Unified screen or screen item through the `hmi_engineering` body, with the same compile and preservation rules as `hmi_external_tag_create`; only the created node's typed subtree may appear. Admitted in production on `unified-comfort` and `unified-pc` (natively qualified 2 November, `local.hmi.screen-create.route.20261102`). See [HMI engineering](hmi-engineering.md). |
| `hmi_dynamization_create` | The `hmi_engineering` payload of `dynamization_set` (an exact Unified screen item, one `bindings` entry) | Creates one tag dynamization through the `hmi_engineering` body with the same compile and preservation rules; a PLC-backed tag needs its proven owner. Admitted in production on `unified-comfort` and `unified-pc` (natively qualified 2 November, `local.hmi.dynamization.route.20261102`). See [HMI engineering](hmi-engineering.md). |
| `hmi_event_handler_create` | The `hmi_engineering` payload of `event_handler_set` (an exact Unified screen or item, `eventType`, `script`) | Creates one script event handler through the `hmi_engineering` body with the same compile and preservation rules; the script is stored with CRLF line ends and never executed. Admitted in production on `unified-comfort` and `unified-pc` (natively qualified 2 November, `local.hmi.event-handler.route.20261102`). See [HMI engineering](hmi-engineering.md). |
| `hmi_external_tag_create` | The `hmi_engineering` payload of `external_tag_create` | Creates one PLC-backed Unified tag through the `hmi_engineering` body, with the same compile and preservation rules as `hmi_classic_import`. Admitted in production on `unified-comfort` and `unified-pc` (natively qualified 1 November, `local.hmi.external-tag.route.20261101`). See [HMI engineering](hmi-engineering.md). |
| `cax_import` | `importOption: "MoveToParkingLot"`, `"RetainTiaDevice"` or `"OverwriteTiaDevice"`; `amlRef` (an `automationml:` record) or `path` inside the Host artifact directory plus `expectedSha256` | Imports one hash-pinned AML file through Siemens `CaxProvider.Import`, only in a worker-owned TIA instance: Siemens refuses CAx import inside exclusive access, so apply releases its lease around that call. Requires `compile=true` (device project). Parking-lot and retain imports must leave existing configured hardware rows exact; overwrite is recorded for review only. See [native CAx](../reference/automationml-workflow.md#native-cax-export-and-import). Verified (`local.cax_import.20261028`). |
| `to_create` | `name`, `typeIdentifier`, `version`, optional `parameters: {...}`, optional `unprofiledAcknowledged: true` | Creates a native technology object and applies requested initial scalar parameters within the same recovery checkpoint before its first compile. The CPU/type/version pair must be recorded as accepted in the [technology version profiles](#technology-version-profiles); a recorded refusal refuses with its native text and any other pair needs `unprofiledAcknowledged`. Parameter names, native types and exposed write access can be checked only after creation. The PLC's first motion object needs `compile=true`: the preview flags `firstMotionObject` and `change_apply` refuses `compile=false` with `CompileRequired` before the checkpoint (see [technology version profiles](#technology-version-profiles); rechecked natively, `local.technology.first-motion.20261101`). |
| `to_parameters` | `technologyPath` or unique `name`, `parameters: {...}` | Up to 500 scalar TO parameters with known read/write access and explicit native types; see the scalar-write boundary below. `items` (1..100, one technology object each, all in the selected PLC) writes several objects under one fingerprint check, checkpoint, compile and save. |
| `to_delete` | `technologyPath` or unique `name` | Deletes an existing technology object after an XML backup and project checkpoint. |
| `to_connect` | `technologyPath` or unique `name`, `role` (`actor`, `sensor` + `sensorIndex`, `torque`, `encoder`, `measuringInput`, `outputCam`), one target: `hardwarePath` (module or PROFIdrive telegram), `hardwarePath` + `channelType`/`channelIoType`/`channelNumber`, `hardwarePath` + `channelIndex` (measuring input), `tagName`, `inputHardwarePath` + `outputHardwarePath`, `dbMemberPath`, `inputAddress`/`outputAddress`, or a drive's `hardwarePath` + `driveObjectNumber`/`driveObjectIndex` + `telegramType` (Startdrive); optional `connectOption` (`Default`, `AllowAllModules`) with the two-module, address and telegram targets; sensor/encoder slots: optional `sensorActivation` (boolean; `false` takes no target) and `sensorChannel` (1..2); optional `replaceConnected: true`; or `connections`: 1..16 such rows (each with or inheriting `technologyPath`/`name`) | Connects one slot through the matching V21 `Connect` overload ([role/target matrix](#technology-connections)); a pair without one refuses at prepare with `UnsupportedTarget`. `connections` applies all rows in one checkpoint and compile, validated before the first write, with a per-slot progress and readback in the receipt. A connected slot moves only with `replaceConnected` (`ConnectedSlotNotAcknowledged`, naming the previous target); two actors on one output address answer `DuplicateWriter`; `AllowAllModules` rows carry `compatibilityUnverified` into the receipt. Apply reads back `IsConnected`, the reported module/channel/tag and `Sensor[n].Existent`/`Interface.Number`; the preview, fingerprint and `technologyAfter` reuse the `technology_read` connection rows. Requires `compile=true`. Verified (`local.technology_changes.20261028`, `local.composite_rebind.20261028`). |
| `to_disconnect` | `technologyPath` or unique `name`, `role` (+ `sensorIndex`) | Disconnects one connected slot and verifies `IsConnected=false`. Requires `compile=true`; a TO that is invalid unconnected fails compilation and needs recovery. Verified (`local.technology_changes.20261028`, `local.composite_rebind.20261028`). |
| `to_child_create` | `ownerPath`, `composition` (`OutputCams` or `MeasuringInputs`), `name`, `typeIdentifier`, `version` | Creates one output cam/cam track or measuring input under an existing owner and verifies it at its child path. Verified (`local.technology_changes.20261028`). |
| `to_copy` | `technologyPath` (or unique `name`), `copies: [{ name, number? }]` (1..32), optional `targetGroupPath`, `createTargetGroup`, `keepDriveConnection` with `acknowledgeSharedDriveConnection`, `replaceExisting`, `compareParameters` | Copies one existing technology object (children included) in the same PLC through a temporary project-library master copy and `CreateFrom`: each copy is renamed, set to `AutoNumber=false` and given the DB number the preview lists (requested, else the lowest free one in payload order). Hardware connections are removed and read back disconnected unless `keepDriveConnection`; safety objects refuse; the master copy is always deleted. A real axis copy does not compile unconnected: apply with `compile=false`. Verified (`local.technology.copy.20261208`). See [copy a technology object](#copy-a-technology-object-to_copy). |
| `drive_parameter_set` | `hardwarePath`, `driveObjectNumber` or `driveObjectIndex`, `parameters: [{ name, expected, value }]`, or 1..100 such payloads in `items` | Requires Startdrive. Writes 1..200 scalar parameters on one offline drive object; each `expected` must equal the value object `drive_observe` reports. BICO, Safety Integrated and commissioning/reset/identification parameters are refused; listed parameters are read back, dependent recalculation is not. `items` (one drive object each) writes several drive objects under one fingerprint check, checkpoint, compile and save; every item is checked before the first write. See [drives](drives.md#write-parameters-drive_parameter_set). |
| `drive_parameter_copy` | `source` and each of `targets` (`hardwarePath` plus `driveObjectNumber` or `driveObjectIndex`), `parameters` (exact p-parameter names such as `p0305[0]`) | Requires Startdrive. Copies 1..64 p-parameters from the source drive object to 1..32 targets in one change; rows already equal are not written. Every row of every target is preflighted (scalar, one native type, protected numbers, declared limits) before the first write; written rows are read back and side effects recorded per target. No motor identification or controller calculation ([G-014](../reference/openness-gaps.md#g-014-calculate-motor-and-controller-data-of-a-drive-offline)). Not natively qualified. See [drives](drives.md#copy-motor-data-between-axes-drive_parameter_copy). |
| `drive_parameter_connect` | `target` (`hardwarePath`, `driveObjectNumber` or `driveObjectIndex`, `name` such as `p1055[0]` or `c1055[0]`) and `source` (the same with an r- or p-parameter such as `r722.3`, `{ "constant": n }` or `{ "disconnect": true }`), or 1..64 such rows in `items` | Requires Startdrive. Writes BICO interconnections, constants or disconnections on offline drive objects of one device per row; every row is preflighted (exact names in `DriveObject.Parameters`, protected and safety numbers as target, source or current source, the target's `Value` access, same device, constant type and limits) before the first write; readback compares the reference identity, not display text. See [drives](drives.md#connect-bico-interconnections-drive_parameter_connect). |
| `drive_telegram_set` | `hardwarePath`, `driveObjectNumber`, `operation` (`change`, `insert`, `erase`), `telegramType`, `expectedTelegrams` (that drive object's `snapshot.telegrams` from `drive_observe`); plus `telegramNumber` (change, insert `SupplementaryTelegram`) or `inputSize` and `outputSize` (insert `AdditionalTelegram`, in `Telegram.GetSize` units) | Requires Startdrive and `compile=true` (device project). Changes the number of the only main or supplementary telegram, or inserts/erases the only supplementary or additional telegram, after Startdrive's `CanChangeTelegram`/`CanInsert*` check. Safety telegrams are refused; torque/edge telegrams, size changes and PKW are not supported. Startdrive assigns addresses during the write, so the preview shows the current rows; apply reads back every telegram row, reports the I/O address shift and fails into checkpoint recovery on a collateral telegram change or an address overlap. Existing overlaps refuse at prepare. TO connections and tags are not rebound. Not natively qualified. |
| `db_snapshot_create` | `blockPath` (standard GlobalDB/InstanceDB/ArrayDB), `downloadTicket` | Owned PLCSIM only: goes online on the `plc_online_compare` route, `ValueService.CreateSnapshot()` stores the instance's actual values as the DB snapshot in the project, then offline. The previous snapshot export is backed up and the readback export must differ. No ticket refuses with `PhysicalPlcRefused`. Verified on one global DB in PLCSIM (`local.online.snapshots.20261029`). |
| `db_snapshot_load_actual` | `snapshotRecordId` from `db_snapshot_capture`, `acknowledgeActualValueWrite: true`, `downloadTicket` | Owned PLCSIM only: `ValueService.LoadSnapshotAsActualValues()` writes the stored snapshot into the instance. The Host binds the DB path, project path and snapshot hash from the reopened review; the stored snapshot must still hash equal at prepare and apply (`DbSnapshotChanged`). Apply requires `compile=false` and `save=false`. CPU values are not read back and the checkpoint cannot undo them. Verified on one global DB in PLCSIM (`local.online.snapshots.20261029`). |
| `simulation_download_online` | `downloadTicket`, `softwareScope` (`all` or `changes`), `dataBlockValues` (`keepActualValues` or `reinitialize`), `allowStop`, optional `runtimeCredentialMetadataPath`, `credentialMetadataPath` | Owned PLCSIM only: compiles the PLC and downloads its software online to the instance whose generated card came from it, through `DownloadProvider` on PN/IE / PLCSIM (1). Apply with `compile=false` and `save=false`. Every download configuration is answered from the options or refused; a CPU found in RUN is restarted. A CPU write the checkpoint cannot undo. See [simulation](simulation.md#changed-programs-on-an-existing-owned-instance). |
| `vci_workspace_create` | `groupPath` (from `vci_workspace_inspect`), `name`, `rootPath` (absolute, absent or empty), `language` (exact active project culture) | `WorkspaceComposition.Create(name, root, culture)`; reads back name, root and language. The language is fixed afterwards. Roots overlapping the project directory, the artifact store or another workspace root, drive roots and links are refused. See [VCI workspace changes](../reference/vci-package-workflow.md#native-workspace-changes). Verified (`local.access.qualify.rerun.20261028`). |
| `vci_workspace_delete` | `workspacePath` | `Workspace.Delete()`; the preview lists the mappings removed with it. All root files are backed up first; whether TIA removes them is reported. Verified (`local.access.qualify.rerun.20261028`). |
| `vci_mapping_add` | `workspacePath`, `objectPath`, `mode: "export"` or `"connect"`, `directory` (relative, `""` for the root), `fileName`, `format` (from `GetSupportedFileFormats`) | `ExportObject` writes a new package (existing package files refuse) and must read back `Equal`; `ConnectObject` maps existing files. Objects mapped anywhere and packages owned by another mapping refuse. Verified (`local.vci_mappings.20261028`). |
| `vci_mapping_remove` | `workspacePath`, `objectPath` | `MappedObject.Delete()`; the object stays. Package files are backed up first. Verified (`local.vci_mappings.20261028`). |
| `vci_synchronize` | `workspacePath`, `direction: "ProjectToWorkspace"` or `"WorkspaceToProject"`, `objectPath` or `allMappedObjects: true` (project-to-workspace only, 1..200) | `MappedObject.Synchronize`; status before and after, each mapping must read back `Equal`. Two-sided changes refuse (`VciConflict`). Workspace-ward: only the previewed package files may change (backed up first). Project-ward: workspace files must stay identical, direct-mutation guards apply, `compile=true` required; for a tag table, a package tag on an absolute I/O address inside the address range of an F-I/O the PLC owns refuses at prepare (`SafetyBoundary`), as for `tag_table_import_xml`. Verified (`local.vci_mappings.20261028`). |
| `vci_conflict_resolve` | `workspacePath`, `objectPath`, `comparisonRef` (a `vci_package_compare` record), `packageId`, `take: "native"`, `"remote"` or `"merged"`; `mergedRecordRef` for `merged` | Resolves one reviewed `divergentChange` row (project side = native, workspace side = remote). The Host binds the exact remote package hashes and the bytes to write; the workspace package must equal the reviewed remote side and a fresh export of the object must hash to the reviewed native side (`contentSha256` from `vci_workspace_inspect`). `native`: `Synchronize(ProjectToWorkspace)`. `remote`/`merged`: writes the bound document, then `Synchronize(WorkspaceToProject)` with `compile=true`; a tag-table document with a tag on an F-I/O address refuses at prepare (`SafetyBoundary`). Reads back `Equal`. See [two-sided conflicts](../reference/vci-package-workflow.md#two-sided-conflict-resolution). Verified (`local.vci_git.20261031`). |
| `safety_import_xml` | `xml`, `expectedBlockNames: [...]`, `safetyAcknowledged: true`, optional `safetyCredential` | Dedicated import for consistent, exportable user F-blocks on a safety-enabled PLC. A password-protected safety program needs a TIA login or a `safetyCredential` reference; apply needs `compile: true` and writes a review record ([editing the safety program](#editing-the-safety-program)). |
| `safety_fparameter_set` | `safetyAcknowledged: true`, `parameters: [{ hardwarePath, name, expected, value }]` (1..64) | Writes the F-parameters the [F-parameter allowlist](#f-parameter-allowlist) qualifies for the F-I/O's module type, on F-I/O owned by the selected safety PLC (its central F-source address and solely owned I/O addresses). `expected` must equal the current value; an F-destination address used or planned by another F-I/O refuses (`AddressConflict`). The safety program must already be logged in if protected. The preview shows before/after and the F-I/O `Failsafe_*Signature*` attributes; apply reads back the values and signatures, needs `compile=true` (whole-project device compile) and verifies configured-hardware preservation. It changes the safety signatures and does not validate, approve, assign PROFIsafe addresses or download. Verified for `Failsafe_FDestinationAddress` (`local.safety_changes.20261028`). |
| `safety_drive_tags` | `safetyAcknowledged: true`, `hardwarePath`, `driveObjectNumber` or `driveObjectIndex`, `tagTableName` (root group), `bits: [{ word: "status" or "control", bit: 0..15, name }]` (1..32) | Creates one Bool safety tag per named bit of one drive object's PROFIsafe telegram 30 status word (S_ZSW1, input) or control word (S_STW1, output) on the owning F-PLC, at the addresses Startdrive reports (see `drive_inventory`). Word bit 0..7 is byte n+1, bit 8..15 byte n of the word at `%IW`/`%QW` n (S7 words are big-endian), so status bit 0 of a telegram at `%IW0` is `%I1.0`; the preview lists each address. The route gives no bit a meaning: take the bit assignment from the drive's Safety Integrated documentation. Word tags are not offered (`tags` is refused with `InvalidRequest`): the F-compiler refuses a Word access to a drive's F-I/O. Refuses other telegrams, a name in use, a bit an existing tag already covers (`AddressInUse`, also a Word tag an earlier version created; delete it in TIA first) and addresses outside an F-I/O range of this drive the PLC owns; reads each tag back as a safety tag and compiles the device. Generic tag routes refuse these addresses with `SafetyBoundary`. Verified (`local.safety.drive-tags-bool.20261112`): an F-FBD network of the main safety block reads a created status bit and writes a created control bit and compiles. |
| `safety_fio_status_block_generate` | `safetyAcknowledged: true`, `runtimeGroupName`, optional `safetyCredential` and `vaultName` | Creates or overwrites the global F-I/O status block of one F-runtime group (`RuntimeGroup.GenerateGlobalFIOStatusBlock`), lists every block the call created or changed, compiles every device and writes the safety review record ([F-I/O addresses](#editing-the-safety-program)). Not natively qualified. |
| `testsuite_application_import` | `sourcePath` (absolute `.tat` or `.ttst`), `expectedTestCaseNames: [...]` (optional for `.ttst`), `expectedTestSetNames: [...]` (`.ttst` only) | Strict Test Suite application import (`ImportOptions.None`, no `IgnoreInvalidObject`): existing names refuse, the file is copied byte-exact and the native return plus `Find` readback must match the reviewed names. Sets nothing as scope and runs nothing. See [Test Suite application tests](../reference/testsuite-production-jobs.md#ts-05-application-tests). |
| `testsuite_system_import` | `sourcePath` (absolute `.tst`), `expectedTestCaseNames: [...]` | Strict Test Suite system-test import (`SystemTestCaseComposition.LoadFromFile`, `ImportOptions.None`, no `IgnoreInvalidObject`): existing names refuse, the file is copied byte-exact and the native return plus `Find` readback must match the reviewed names. Sets no OPC UA scope and runs nothing. See [Test Suite system tests](../reference/testsuite-production-jobs.md#ts-06-system-tests). |
| `plc_alarm_text_list_import` | `artifactPath` (.xlsx), `expectedSha256`, `importOption: "None"` or `"Override"`, `expectedTextListNames: [...]`, optional `scopePath` | Native PLC alarm user text-list import into one PLC or software unit. See [PLC alarm and ProDiag imports](#plc-alarm-and-prodiag-imports). |
| `plc_alarm_instance_text_import` | `artifactPath` (.xlsx), `expectedSha256`, optional `scopePath` | Updates texts of existing alarm instances in one PLC or software unit, all workbook languages. |
| `plc_supervision_import` | `artifactPath` (.xlsx), `expectedSha256`, `importOption: "None"` or `"Override"`, optional `scopePath` | Global ProDiag supervision workbook of one PLC or software unit. |
| `plc_alarm_class_import` | `artifactPath` (.dat), `expectedSha256` | Project-wide alarm class import; compiles every device. |
| `plc_supervision_settings_import` | `artifactPath` (.dat), `expectedSha256` | Project-wide ProDiag supervision settings import; compiles every device. |
| `opcua_server_interface_import` | `interfaceName`, `mode: "create"` or `"replace"`, absolute `path`, `expectedSha256` | Creates or replaces one user-defined OPC UA server interface from a hash-bound copy of the file (16 MiB max). It exports a backup first and the native interface afterwards. SIMATIC and generated companion interfaces are refused. See [OPC UA prepared changes](../reference/opc-ua-workflow.md#prepared-native-engineering-changes). |
| `opcua_server_interface_delete` | `interfaceName` | Deletes one user-defined server interface after a backup export and verifies that it is gone. |
| `opcua_server_interface_enable` | `interfaceName`, `enabled: true` or `false` | Sets and reads back the `Enabled` flag of one user-defined server interface. |
| `opcua_reference_namespace_import` / `opcua_reference_namespace_delete` | `namespaceName`; import adds `mode`, `path` and `expectedSha256` | Creates, replaces or deletes one reference namespace. Import reads back its generation settings and a native export. |
| `opcua_role_mapping_set` | `action: "create"` with `roleName`, `definedInNamespace`, optional `projectRole` and `namespacePermissions: [...]`; or `action: "remove"` with `roleName` | Creates one role mapping with all six permission booleans set explicitly for each listed namespace, or removes one mapping. Passwords, certificates and any other fields are refused. |
| `opcua_server_settings_set` | Each `{ expected, value }`: `serverEnabled`, `runtimeLicense` (`NoLicense`, `SimaticOpcUaS71500Small`/`Medium`/`Large`), and while the server is on `port` (1..65535), `autoAcceptClientCertificates` and `alarmsAndConditions`; outer `plcPath` | Turns the CPU's OPC UA server on or off, records its purchased runtime license and sets its port, automatic client-certificate acceptance and Alarms and Conditions, then reads them back. An active server compiles only when a user holds the `OPCUAServerAccess` device right, granted first with `umac_role_set`. `guestAccess` is refused (`UnsupportedCapability`). Device compile required. See [OPC UA prepared changes](../reference/opc-ua-workflow.md#prepared-native-engineering-changes). |
| `webserver_page_set` | `webServerActive: { expected, value }`, `systemWebPages: { expected, value }` and/or `defaultApplication: { expected, value }` (application name or `null`); outer `plcPath` | Sets the CPU's `WebserverActivate` attribute (where writable), its `EnableSystemWebPages` flag and/or the default web application. `expected` must match the current value; page settings need web serving active, now or through `webServerActive` in the same change. Read-back must equal the previewed `webServerAfter` exactly. Device compile required; nothing is downloaded. |
| `webserver_user_pages_generate` | `htmlDirectory`, `defaultPage` (relative), `applicationName`, `override: false`; or `override: true` with `overrideBlocks: [...]`; outer `plcPath` | Generates the user-defined page DBs with `WebserverUserDefinedPages.GenerateBlocks` from a copy of the directory taken at prepare. The returned blocks are the affected set. With `override: true` the overwritten existing blocks must equal `overrideBlocks`. Generated block internals are never edited. PLC compile required. |
| `umac_role_set` | `action: "create"` with `roleName`; `"grant"`/`"revoke"` with `roleName`, `engineeringRights: [...]` and/or `deviceRights: [{ device, identifier }]`; `"assign"`/`"unassign"` with `roleName`, `userName` | Changes custom project roles only. System roles, the anonymous user, passwords, aliases, activation and authentication are refused. A grant naming an unavailable device right is refused with `ObjectNotFound` whose details list the device's available rights (for example `OPCUAServerAccess`). The change is refused if an engineering function right would no longer be held by any active project user. Read-back must equal the previewed `umacAfter` exactly. Device compile required. |
| `library_cleanup` | `source` (project library `libraryId`, `revision`), `types: [typeGuid]` and/or `folderPaths: ["/types/..."]`, `cleanUpMode: "PreserveDefaultVersionOfUnusedTypes"` or `"DeleteUnusedTypes"` | Native `ProjectLibrary.CleanUpLibrary`. The preview lists every version and type it may delete: committed, no use in any project software, not in a master copy, no retained dependent. Incomplete use search refuses. Apply fails if any other library version disappears. Natively qualified for `PreserveDefaultVersionOfUnusedTypes` on selected types (`local.library_preservation.20261028`); `DeleteUnusedTypes` and folder selections are not exercised. See [library management](library-management.md#implemented-operation-groups). |
| `library_harmonize` | `source`, `target: { projectName, plcPath }`, `types` and/or `folderPaths`, `harmonizeNames` and/or `harmonizePaths: true` | Native `HarmonizeProject` for PLC block and data types in one PLC. The preview lists each instance's current and expected name and group path; name collisions refuse. Apply reads back exact names, paths and version links and an unchanged rest of the PLC. Renaming a typed FB also changes the exports that name it (instance DB, calling OB, a parent's multi-instance member). Natively qualified for names (`local.library_preservation.20261028`); differing paths are not constructible in V21. |
| `library_integrate` (PLC recipe) | `action: "plc_component_plan"`, `planOnly: true`, `source`, one `selection`, `target`, `integration`; see [PLC library integration recipes](plc-library-integration-recipes.md) | Every Host not started with `--disable-library-integrate-apply` installs the verified shapes (fresh FB import, new global instance DB, new FBD FC caller or an existing one after its last network) in one `change_apply`: each step is freshly prepared, applied and read back, with one initial checkpoint. The exact additional LAD/FBD FC/FB combinations and the fresh-component FBD OB shape listed in `VerifiedShapes` are also admitted. Unlisted combinations, projects with another language than de-DE and FBs no instance profile covers stay plan only: `change_apply` refuses them with `PlcIntegrationNotQualified` before any import. Natively qualified for those shapes on owned de-DE-only scratch projects (`local.library_integrate.combined_apply.rerun.20261028`). See [combined apply](plc-library-integration-recipes.md#combined-apply). |

Source declarations are parsed outside comments, literals and quoted symbols, including multiple declarations on one line. The title of a `REGION` statement that starts its line is free text up to the end of the line, and a `#`-prefixed local identifier is never a keyword, so a title such as `REGION Sensor Configuration` or a variable `#Type` does not look like a declaration. Their names must match the explicit expected set. Block and type source changes are separate. Number-addressed declarations such as `FUNCTION FC 10` are rejected; use explicit symbolic names. Name collisions are compared without case. Import XML cannot use DTDs, import unlisted top-level object kinds, repeat object IDs, change an existing block's language, or collide with an unpreviewed block number.

Namespaced envelopes are validated separately from short names. Namespace relocation and cross-unit ownership changes are not implicit upserts. Wrong namespaces, conflicting identity selectors and a namespace/name pair owned by another scope are rejected during preparation, before any checkpoint save. Block-number collision checks scan exposed scopes across the PLC.

Use exact native namespace casing: same-name case-only namespace aliases are rejected conservatively rather than previewed as new objects. Four negative-only source/XML/type checks against the final Release binaries passed in `artifacts/object-model-namespace-guards.json`, with unchanged selected native payloads and no apply/save operation.

The worker validates the import envelope and intended scope. It does not claim to be a complete SCL/STL compiler. TIA import/generation and compilation remain authoritative, and failures may leave a partially changed project with recovery artifacts.

### Temporary external source

`source_upsert` (except the `SIMATIC_SD` route) and `type_source_upsert` write the source into the PLC's or software unit's External source files as `TiaMcp_<changeId>` (a batch item: `TiaMcp_<changeId>_000`, `_001`, ...) and generate the blocks or types from it. The worker deletes that source again right after generation, before the compile and the save, so the saved project never contains it:

- **Also on failure.** A generation that fails, for example on a syntax error, still deletes the source, and the change reports TIA's own error.
- **Only what the change created.** The External source files are listed before the source is written; only sources that were not there before are deleted (the same check as `block_read format=generatedSource`). Your own sources stay.
- **Evidence.** A readback row with role `temporary-external-source` names the source and lists `removed` and `leftInProject` (a batch has one row per item, with its `index`). The stage `temporary_source_removed` says it is gone.
- **A source TIA refuses to delete** does not fail the change. The stage is then `temporary_source_left_in_project`, and the row names the source with `deleteFailures` and a `warning`. Delete it by hand under External source files in TIA Portal.
- **Sources left by earlier builds.** Earlier builds never deleted the source, so a project may hold `TiaMcp_<32 hex characters>` sources from successful and failed changes. Nothing uses them; delete them under External source files.

Nothing later in the apply reads the source: the refresh comparison, the post-save block check and the fingerprint read blocks and types only. Offline-tested only; see `docs/TODO.md`.

### Project metadata and languages

The read-only `project_properties` tool returns one open project's author, multilingual comment, copyright, family, version, creation/modification times, last editor, size in KB, modified/primary state, used products, history entries, language settings (supported, active, reference, editing) and text categories. Each list is bounded by `maxItems` and reports truncation; `attributeAccess` shows the native access of the `project_attributes_set` allowlist. Read it before preparing either project kind. `project_simulation_enable`, `project_attributes_set` and `project_languages_set` are project-scoped: they select no PLC and do not require compilation, but `save: true` still requires `compile: true`. For `project_attributes_set` and `project_languages_set` that compiles the PLC selected by the outer `plcPath`; `project_simulation_enable` compiles every device, because enabling or disabling simulation leaves every PLC's blocks to recompile (with one PLC compiled, the others stayed inconsistent and the post-apply fingerprint refused; verified in a two-PLC project in `local.project_simulation.multi_plc.20261101`). `project_properties` (`local.read_contracts.20261028`), `project_simulation_enable` (`local.project_simulation.20261028`) and `project_languages_set` (`local.project_settings.20261028`) are verified. `project_attributes_set` is not: on the qualification project V21 reported all four attributes read-only, so each write was refused with `AttributeNotWritable`.

### Deletion dependencies and user groups

`type_delete`, `tag_delete` and `constant_delete` require the exact policy `rejectReferenced`. `block_delete` uses the same policy and supplies it by default when omitted. The worker exports exposed PLC blocks, UDTs and tag tables across software scopes and looks for the selected symbol as a whole token in native XML attributes and text. Comments and unresolved expressions count as possible dependencies. Only the exact selected block/type declaration, or the selected member declaration inside its exact owning table, is excluded. A same-name object in another unit remains evidence. Protected/unexportable objects, a truncated traversal or more than 2,000 exports reject deletion because dependency absence was not established. The scan is repeated immediately before deletion.

This scan is conservative and does not prove the absence of runtime pointers, external consumers or all indirect references. It does not rewrite references or cascade-delete dependents. `hardware_delete` and `to_delete` retain their separate documented behavior; they are not covered by this symbol dependency policy.

Group creation targets an existing parent; rename/delete target an existing user group. Deletion rejects contained objects and subgroups. Group moves, object moves, namespace relocation, recursive deletion, generated groups and generic safety-unit mutations remain unsupported. Native create/rename/delete outcomes are read back; the whole-project checkpoint remains the recovery mechanism.

The six `software_unit_*` kinds refuse safety units, require `compile=true` and repeat their checks at apply. V21 has no unit copy or move: `PlcUnit` exposes only `Delete`, `PlcUnitComposition` only `Create(String)`, `CreateFrom(MasterCopy[, MasterCopyMode])` and `Find`, and `PlcUnitSystemGroup` holds `Units` and `SafetyUnits` without user groups, so a unit has no other parent in its PLC. A copy is `library_create_master_copy` with `object: { "kind": "softwareUnit", "objectPath": <unitPath> }` followed by `software_unit_create_from`; it creates new objects and is not identity-preserving. Whether TIA rewrites other units' relations on a rename is not established, so referenced units are refused. The change fingerprint already covers each unit's path, namespace preset and relations; for `software_unit_publication_set` it also covers the selected object's `Access` value. `Access` is not named in the V21 PublicAPI documentation; the name comes from native fixture evidence, so the route writes it only through the attribute metadata check. Relations are matched by unit name, as V21 exposes `RelatedObject` as a name. Create, relation, publication and delete are verified (`local.software_units.20261028`); see the [D07 plan](../plans/expansion-plans/software-unit-lifecycle.md).

### PLC alarm and ProDiag imports

These kinds import a file you supply; they do not generate or interpret workbook or DAT content. Prepare copies the file into the change directory and refuses it unless its SHA-256 equals `expectedSha256`; apply imports that copy. Prepare also exports the current state through the same native provider as a preimage. A missing provider (for example ProDiag without its product or license), `LicenseNotFoundException` or `MissingProductsException` refuses at prepare with the native message.

`importOption` is the native `ImportOptions` value. `None` refuses existing text lists at prepare; `Override` replaces each supplied list's complete entry set and leaves unmentioned lists. Never use a partial translation workbook as a replacement list. Instance-text import only updates existing alarms and does not activate languages.

Apply retains the native result state, counts/messages and a copy of the log, then a fresh native export as readback. Text-list import also verifies every `expectedTextListNames` entry by name. `Error`, `Failure` and `ErrorRollback` fail apply with `recovery_required`; `Warning` is accepted and retained but can describe a partial import, so review the log and readback. All five kinds require `compile=true`. The selected PLC is compiled for owner kinds and every device for the two project-wide kinds.

For these kinds the change fingerprint also hashes a fresh native export of the affected artifact type for every PLC/software-unit owner, or the project. XLSX document properties are excluded and DAT files are hashed as bytes. Interruption reconciliation can therefore compare outcomes. Whether the exports are deterministic is not natively qualified: if one is not, apply fails with `StaleRevision` before any write.

The per-FB ProDiag provider, `ImportSupervisionSettingsFromXlsx`, safety units and the text-list library lifecycle are not covered. All five kinds are verified: the text-list import by `local.alarm_text_list.20261028`, the other four by `local.alarm_imports.20261028`. See [PLC alarms and ProDiag plan](../plans/expansion-plans/plc-alarms-prodiag.md).

## Data inspection and nested references

`block_interface` and `type_read` retain the unchanged native XML artifact and its SHA-256 while returning normalized declarations and sections. `block_interface` takes `memberPath` (since 15 December 2026), dot-separated member names such as `Station.Downholder`, compared without case, with array indices ignored: the answer keeps only that member with its whole subtree and its ancestors with only the child on the path, and `memberFilter` reports whether it matched and how many rows it kept. The whole export is still parsed and retained, and `maxItems` then bounds the kept rows; more rows refuse and ask for a deeper member. A large global DB answered 190 KB for one member before. Members expose `pathComponents`, their owning `section`, `declarationKind`, native `dataType`, declared start/default value text and nested `members`. Quoted type names remain declarations; they do not establish a unique UDT/FB identity or namespace. Instance DB metadata retains native `InstanceOfName`/`InstanceOfNumber`, and multi-instance interfaces retain their Input/Output/InOut section layout.

Arrays include literal signed bounds, rank, element type and nested array type declarations. `elementValues` contains only exported `Subelement` overrides, including the native path, start/default value text, XML and line number. Plain integer index tuples are checked against literal bounds. Symbolic bounds, compound/native subelement paths, wrong-rank and out-of-range indices remain explicit through `pathResolved: false` and `unresolvedReason`. Absent elements are not filled with guessed defaults; expressions and byte offsets are not evaluated. Unknown XML remains in the original artifact, and traversal limits remain visible.

`symbol_trace` and `change_impact` match explicit nested symbolic components and literal array indices, including equivalent quoted component spellings. A dot inside a quoted name remains part of that single name, `#` retains local scope and no suffix matching is performed. To disambiguate identical native member names between blocks or units, use `symbol: "<canonical owning block path>::<native symbolic name>"` when native evidence establishes the owner. Variable indices and indirect references are not resolved by these matching rules; caller/read/write evidence continues to come from native cross references.

## Large projects: filters and member cross references

In a large project `project_inventory` and `software_inspect` hit `maxItems` before they reach a late station. Both take filters that are applied before the result bound, so only matching rows count against `maxItems`:

- `groupPath`: group names from the top level separated by `/`, for example `Station 3000/Downholder`. It matches that group and its subgroups below blocks, tags, types and technology objects of the PLC and every software unit. A full group path copied from `software_inspect` `groups[]` (it contains `/plc/`) matches below exactly that path.
- `namePrefix`: a case-insensitive prefix of block names (`project_inventory`) or of block, tag-table, type and technology-object names (`software_inspect`).
- `includeHardware: false` (`project_inventory` only) leaves out device rows. Without it, device rows also count against `maxItems`, so combine it with a block filter.

The walk itself is bounded separately at 200,000 visited objects; `filter.walkTruncated` and `completeness` report when it stops early. `software_inspect` still lists every software scope and unit relation.

Group paths (`softwareScopes[].groups`) never count against `maxItems`. They have their own bound of the same size, shared by all scopes of one read; when it cuts the list, the scope carries `groupsTruncated`, `groupTruncation` gives the count, and `completeness.truncated` is set. `namePrefix` does not narrow group paths, only `groupPath` does. With `include` the group paths are left out, because the call names the sections it wants; `groupCoverage` says which applies. The V19 adapter refuses these filters with `UnsupportedOnTiaVersion`.

`xref_query` on a global DB without `memberPath` lists every member as a source, used or not, down to the array elements of nested UDTs, with the references of each. On a large DB the 2,000-item budget runs out among unused members long before a question like "is `Real[210]` used anywhere?" is answered. Pass `memberPath`, relative to the queried block:

- `Real[210]` or `Real[200..220]`: elements by constant index or range; several dimensions as `Matrix[1..2, 5]`;
- `Station.Downholder.Enable`: a nested member; quote names with dots or spaces, as in `"Station 3000".Enable`.

Only matching locations are returned and counted. Each carries `memberMatch`:

| `memberMatch` | Meaning |
| --- | --- |
| `exact` | The member itself, a deeper member of it, or a constant index inside the range. Proves a use. |
| `indirect` | A variable or expression index, such as `Real[#i]`, that may hit the range. |
| `wholeArray` | The array is used without an index, for example passed as a parameter. |
| `container` | A containing structure, or the whole block, is used as a whole. |

`matchCounts` sums them. Matching uses TIA's referenced-as text of each location and, when that is empty, the symbolic text of its native source. V21 names member sources with their full text, such as `"Alarms".Bit[45]` below `"Alarms".Bit` below the DB; a bare source name is joined to its parent's. No `exact` row together with `completeness.complete: true` means no constant-index use; `indirect`, `wholeArray` and `container` rows are possible uses that the offline cross reference cannot resolve. Pointer, ANY and VARIANT accesses are not visible to it at all. A member of a UDT type also lists the UDT as a reference with access `Declaration`: that row is the type, not a user, but is counted as `container`, or as `exact` when the member itself is queried.

An empty result is complete only when the walk met at least one native source that names the member (`completeness.memberSources`) and could read every native text that contains a requested member name. Otherwise `complete` is `false` with `incompleteReason`: `memberNotSeen` (check the spelling against `block_interface`; a member that does not exist and a source shape the filter cannot read look alike), `unparsedNativeText` or `truncated`.

## Document formats, PLC documents and loadables

These read-only routes are verified (`local.read_contracts.20261028`); its fixture had no PLC documents, and loadables were generated only on a CPU 1518. Each writes into a fresh directory below the export artifacts and returns every written file with its SHA-256.

- `block_read` and `type_read` accept an optional `format`. Without it, they return the existing SimaticML XML export. `format: "simaticSd"` calls `ExportAsDocuments` and returns the native result state and messages. A `Failure` state is an error. `format: "generatedSource"` calls `PlcExternalSourceSystemGroup.GenerateSource` with `GenerateOptions.None` on the PLC's or software unit's external-source group. It covers SCL/STL blocks (`.scl`/`.awl`), DBs (`.db`) and PLC data types (`.udt`) and refuses other languages. The API describes only a generated file. Because the call can leave a source in the project, it requires a primary (writable), offline project and runs under exclusive TIA access; the result reports `projectModifiedBefore`/`projectModifiedAfter`. The worker compares the root of that external-source group before and after the call. It deletes any newly named source the call left there and checks the group again. If a source remains, the call fails with `ProjectSideEffect`. Any removed names are returned in `removedExternalSources`. Know-how-protected objects are refused. Component-window readback refuses `format`.
- `plc_document_inventory` lists native `PlcDocument` objects. V21 exposes them only below PLC data type groups (`PlcTypeGroup.Documents`) of the PLC and its units. The listing is bounded by `maxItems` and reports truncation. Up to 100 exact `exportPaths` are exported as SIMATIC SD files.
- `plc_loadable_generate` calls `LoadableProvider.GenerateLoadable` with an explicit `target`: `plc` or `plcSim` (`TargetOption`). Specify exactly one of `blockPaths` (non-unit program blocks) or `unitPaths` (software units; safety units are excluded). Before the native call, it checks that the selected blocks, and every block and type of the selected units, are consistent. If not, it fails with `CompileRequired` instead of compiling. Use the `plc_compile` change first. The tool never downloads and never connects to a PLC or PLCSIM. The PublicAPI documents no file name or side effects for loadables. Siemens documents loadable generation only for CPU 1518 and its subtypes from firmware V2.8; on other CPUs the PLC software exposes no `LoadableProvider` and the tool refuses with `UnsupportedCapability`.

## LAD/FBD editing

### Reading networks as text

`block_read` takes `blockPath` (and each of `blockPaths`) as the absolute `objectPath` from `project_inventory`, or relative to the selected PLC (or `scopePath`): `groups/04_Stations/groups/1360/fc1360_Belt` and `blocks/groups/...` both resolve below the PLC's blocks. A path that names no block refuses with a message that shows the absolute form and lists the blocks of that name (`details.closestMatches`).

`block_read` with `render: "text"` adds each network as readable text next to the unchanged XML artifact: `networks[]` with `number`, `id`, `language`, `title`, `comment` and `text`. The whole block in one piece is the `textArtifact` file; the response does not repeat it. For example:

```text
Network 3: Downholder enable [LAD, ID 1A]
  TON<Time> #Storage(IN := #Enable AND #Extra, PT := #Preset, ET => #Elapsed)
  "DB3000".Downholder.Enable := (#A OR #B) AND NOT #Inhibit
  CALL "fb30072" "db30072"(Enable := #Enable, Active => #Active)
```

Contacts, `O`/`A`/`X` boxes and comparators become Boolean expressions; negations appear as `NOT`. Coils become assignments (`SET`/`RESET` for set and reset coils). Other instructions and calls are statements with their pin bindings: `:=` for an input, `=>` for an output wired to an operand. An instruction output used by logic appears as `<instance or name#UId>.<pin>`. Unknown instructions are shown by name and pins, not interpreted. SCL networks are rendered as their source text, rebuilt from the exported tokens. STL and other network languages are listed but not rendered; use `format: "generatedSource"`. `culture` selects the title and comment language (default `en-US`, then the first available). The text is a reading aid; the native XML stays authoritative.

The response cuts a network after 16,384 characters (`truncated`); `textArtifact` is a UTF-8 file next to the XML with every network in full. If the rendering fails, the read still succeeds and `textUnavailable` gives the reason.

A block without networks, such as a data block, is rendered as its declared interface instead. `networks` is empty and `interface` holds `text`, `members` (the number of declared members) and `truncated`:

```text
Interface of "DB3000" [GlobalDB]
Static
  Enable : Bool := TRUE {Retain}  // Release of the station
  Item : "SampleType"
    Samples : Array[-2..2] of Int
      [2] := 23
```

Each line is a member with its data type, start value, a retain setting other than `NonRetain` and its comment. Members of structures and PLC data types are indented below their parent, and array elements appear only where the export declares them. These are offline declarations, not runtime values. The same 16,384-character bound applies, and `textArtifact` holds the complete text. `textCoverage` says which of the two forms was rendered. A block with neither networks nor interface members has no text form: no text file is written and `textUnavailable` says so.

To read or search a whole program, use `block_export` instead of one `block_read` per block. It selects blocks like `project_inventory` (`groupPath`, `namePrefix`) and by `kinds` (default `FB,FC,OB`), exports each as XML and as a text file into the exports directory, and returns one row per block with both file names and no block content. A data block's text file is its declared interface (select data blocks with `kinds: "GlobalDB,InstanceDB"`); a block with no text form has no `text` file name and a `textUnavailable` reason. The same rows are written to `index`. Know-how protected blocks and blocks TIA refuses to export are rows with `skipped`. A call exports at most `maxBlocks` blocks (default 200, up to 500) in path order; continue with `nextOffset`. The batch is not atomic: an edit in TIA between two exports is not detected.

To check the I/O of a program:

1. `plc_io_map` joins the configured address ranges with the tags: `ranges` (module, range, tags), `rangesWithoutTags`, `tagsWithoutListedHardware` and `sharedAddresses`. Drive telegrams configured in Startdrive are not in the hardware inventory, so their tags are listed as without hardware; a range without tags may still be used through its hardware identifier.
2. `block_export` writes the blocks to files and returns an `index`.
3. `plc_tag_usage` with that `index` reports `readers` and `writers` per I/Q tag as block and network number, and `absoluteAccesses` for direct `%I`/`%Q` operands. `unusedOnly: true` keeps only tags that no scanned block references. This is static evidence over the exported blocks: protected or skipped blocks, technology objects, HMI, hardware-identifier access and `PEEK`/`POKE` are not seen, so read "unused" as "unused in the scanned code".

For large stations use the compact reads: `project_inventory` with `compact: true` (and `includeBlocks: false` for hardware only) and `hardware_inspect` with `compact: true` return identity and address ranges without repeating full paths and attribute sets. `hardware_inspect` takes a device-item path or a device path (`.../devices/<device>`), which reads every item of that device; an unknown path is refused with `HardwareNotFound` naming both forms.

For tag and I/O lists, `software_inspect` with `include: "tags"` and `compact: true` returns every tag as name, data type and address without spending `maxItems` on blocks and constants. Check `truncation` and each table's `tagsTruncated`: a table that reports fewer tags than its `tagCount` was cut by `maxItems`. `namePrefix` matches tags and constants themselves as well: a table whose own name does not match lists only its matching tags and constants (`namePrefixMatches: "members"`), so `include: "constants"` with a constant prefix finds those constants in any table; a table named by the prefix is listed whole.

`block_read` returns inline `xml` only up to 64 KiB and never together with `render: "text"`, unless `includeXml: true` (up to the worker's 512 KiB). `xmlOmitted` says why, and `artifact.path` always holds the full export for `artifact_read` or as `xmlRef`.

### Find memory written by several blocks

Two blocks that write the same DB element or M tag overwrite each other: for example two functions that both set and reset the same bits of a global error DB clear each other's alarms. With the same `index`, `plc_tag_usage` with `scope: "memory"` and `multipleWritersOnly: true` lists every such element, conflicts first; add `namePrefix` with the DB name to look at one DB.

- Each row names the element (`MwErr.Bit[610]`, `MwErr.Station[2].Alarm`, `MwErr.Bit[620..624]` for a `MOVE_BLK` range, `MwErr.Bit[*]` for writes through a variable index, `MwFlag` with its `%M` address) and `pattern`: `conflict`, `latch` (some blocks only set, others only reset: a legitimate latch, for example alarms set in two places and acknowledged in a third), `review` or `single`.
- `writers` are the blocks whose write surely reaches the element, with kinds (`assign`, `set`, `reset`, `setReset`, `out`, `call`) and locations (`N3`, or `N1 L7` for an SCL line). A write to an enclosing member or the whole array shows `access: "whole"` and the writer's own target in `via`.
- `possibleWriters` are writes that may reach it: through a variable index (`access: "indirect"`, such as a `FOR` loop over the array), an open range, or an `IN_OUT` actual (`inOut`, with the callee's `parameter`). A row whose overlap rests on these alone has `possible: true`.

This is static evidence over the exported blocks. Writes through pointers, `ANY`/`VARIANT`, `PEEK`/`POKE`, absolute DB addresses, `AT` overlays, the HMI or OPC UA, writes a callee makes through its own parameters and an FB's own writes to its instance data are not seen, and protected or skipped blocks are not scanned (`completeness.notCovered`). A single writer is therefore not proven.

### Native edits

`graphical_operand_set` takes the `ID` of one existing `SW.Blocks.CompileUnit`, the `UId` of one existing `Access`, and replacement names for its `Symbol.Component` elements. Obtain these identifiers from the current native XML export.

The implementation supports `LocalVariable` and `GlobalVariable` scalar symbols, preserves the component count, and changes only their `Name` attributes. It preserves wiring, instruction IDs, other attributes, comments and unknown XML. Array/index subelements, new network construction, pin rewiring, instruction replacement and safety networks are not handled by this operation. The existing interface and new operand's compatibility are checked by native compilation.

For example, this replaces one single-component local operand in a known network:

```json
{
  "kind": "graphical_operand_set",
  "payload": {
    "blockName": "TiaMcp_Fixture_LAD",
    "networkId": "1",
    "accessUid": "21",
    "components": ["Enable"]
  }
}
```

IDs in this example are illustrative; use the current export's identifiers. A raw XML round trip remains available through `block_import_xml`, with the same scope checks, preview, checkpoint and compilation workflow.

`graphical_network_patch` extends editing to explicit native fragments in FlgNet/v5. For example, `{"networkId":"1","upsertXml":["<Wire xmlns='http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5' UId='80'><IdentCon UId='21'/><NameCon UId='40' Name='in'/></Wire>"],"removeUids":["79"]}` replaces a selected wire when those Access/Part IDs actually exist. Supply the block selector alongside these fields. Fragment UIds are not generated or remapped, duplicate IDs and dangling connectors are rejected, and a failed patch leaves the original document unchanged. A fragment replaces the explicitly selected node as a whole; all other nodes retain their structure. TIA renumbers UIds and lists Access parts first on every import, so only in-place replacements of existing nodes read back exactly; a patch that adds or removes nodes fails closed with `NativePreservationMismatch` and needs its checkpoint ([qualification](../verification/graphical-changes-20261028.md)).

`renumberUids: true` predicts that renumbering at prepare time. The patched network is reordered and renumbered the way V21 numbers an imported network: Access parts first in their given order, instructions in dependency post-order (each after the instructions feeding it, by destination input `en`/`pre`, `in`, `in1`…`inN`), wires in their given order, and every UId definition from 21 in document order. This is the rule the typed editor's network generation relies on, and every native export in the typed-graphical corpus is already in that order. `preview.uidRenumbering` lists each changed UId. The exact readback check is unchanged: if V21 numbers the network differently, apply still fails with `NativePreservationMismatch` and the checkpoint is needed, so try the patch on a `project_copy` first. Prepare refuses with `UidRenumberingUnpredictable` when no order can be derived: a cycle, a new terminal instruction beside other terminal instructions, or several instruction inputs on pins other than `en`, `pre` and `in`/`inN`. Patches with node changes are not natively qualified.

To add a series contact in front of an existing instruction, patch with `renumberUids: true`:

1. Add a new `Access` for the operand and a new `Part Name="Contact"`, each with an unused UId.
2. Replace the wire that fed the instruction so it ends at the new contact's `in`.
3. Add a wire from the new contact's `out` to the instruction's input, and one from the new Access to the contact's `operand`.

Every Access must be wired exactly once. Read the result with `block_read` `render: "text"` before applying. Other routes are `graphical_typed_edit` with `replaceNetwork` ([typed builders](typed-lad-fbd-builders.md)), for networks the typed profiles fully cover, or `block_import_xml` of the whole block with `xmlRef`, whose readback compares by import and compile, not by UId.

These routes can carry native Boolean branches, comparisons, arithmetic, moves, edge/latch instructions, timers, counters and block calls without inventing instruction schemas. They require valid native XML from the selected language and CPU family; native compilation validates pin names and instruction semantics. A complete-network insertion requires one same-language `SW.Blocks.CompileUnit` with `CompositionName="CompileUnits"`, a unique `ID` and unique nested object IDs. It inserts after `afterNetworkId` and retains existing interfaces, comments, networks and unsupported native elements.

After structured graphical/call changes, native exported readback is compared with the prepared document. Only export provenance and formatting differences are ignored. SimaticML object `ID`s are compared by position, because TIA renumbers them in document order on every export (an inserted network shifts the block title's IDs). A mismatch in interfaces, comments, network structure or unsupported content is a `NativePreservationMismatch`, with artifacts and the checkpoint retained for recovery. Preservation is structural XML equality; original export bytes remain available separately.

### FC/FB call arguments

`engineering_read` with `scope: "calls"` and `blockName` or `blockPath` exports call sites, parameter direction/type, symbolic operand connections and raw native XML. FB calls expose instance versus multi-instance declaration information. Symbolic instance components do not prove the exact engineering target; unsupported expressions and wiring remain unresolved.

For a simple SCL/LAD/FBD argument, use `call_parameter_set` with the current `networkId`, `callUid`, `parameterName` and replacement `components`. Component count and scope are preserved. A graphical argument Access used elsewhere is rejected so another network consumer cannot change accidentally. `call_connection_set` cannot help on V21: moving a wire between existing Accesses would leave one unwired and put the other on two wires, which TIA refuses on import. Branched parameter wires, compound expressions, instance retargeting and safety calls are outside these edit routes.

## Hardware, network and technology inspection

`engineering_read` accepts `scope: "hardware"`, `"network"`, `"technology"`, `"safety"` or `"calls"`, the normal project/PLC selectors, and optional `hardwarePath`, `name` and `maxItems` filters. The calls scope uses `blockName` or `blockPath` as described above.

`cax_export` writes the whole project, or one exact device path from `device_inventory`, as a native AML file with its retained transfer result, and publishes it as an AutomationML document record for `review_page` (kind `automationml`)/`automationml_compare`. It does not save the project. See [native CAx](../reference/automationml-workflow.md#native-cax-export-and-import).

Hardware results include available metadata and the bridge write allowlist. The initial subset contains `Name`, `Author`, `Comment`, `InformationText`, `PlantDesignation`, `LocationIdentifier`, `AdditionalInformation`, `ChannelActivation`, `MeasuringType`, `MeasuringRange`, `InputDelay`, `SubstituteValue`, `DigitalInputDelay`, a digital input channel's `HardwareInterruptRisingEdgeActive` with `HardwareInterruptRisingEdgeInterrupt` (the exact name of a hardware interrupt OB of the module's own PLC; V21 declares the link only while the flag is on, so enable both in one request and omit the link when disabling) and a PROFINET interface's `InterfaceOperatingMode`, a set of `IoController` and `IoDevice` (`"IoController, IoDevice"` makes the CPU an I-device for `hardware_gsd_export`; V21 refuses `IoDevice` alone on an S7-1500 CPU interface). Each must also exist and be readable/writable on the actual target. Some listed names are module-specific and may not be available.

Network writes cover `Address`, `SubnetMask`, `RouterAddress`, `UseRouter`, `UseIpProtocol`, `IpProtocolSelection`, `PnDeviceName`, `PnDeviceNameAutoGeneration`, `PnDeviceNameSetDirectly` and `DhcpClientId`. IP fields require IPv4. Enum values must match their native names. Integral attributes require JSON integers; values are not silently rounded. Security, protection, credentials and safety-control attributes are excluded from generic setters.

For `hardware_address_set`, both start addresses are nonnegative byte integers and `oldStartAddress` plus the native `ioType` must identify exactly one configured range. Every exposed controller of that selected range must resolve to the selected PLC; unknown/shared PLC ownership is rejected. Overlap checks compare ranges of the same I/O direction on that PLC; ranges whose owner is unresolved conservatively count as potential conflicts. Adjacent non-overlapping ranges are allowed, traversal must be complete and integer span overflow is rejected. CPU-specific address limits remain subject to native write metadata and compilation. The route does not rewrite tags that still use old absolute addresses.

TO inspection exposes existing objects' exact `OfSystemLibElement` and `OfSystemLibVersion` values, along with native scalar access metadata when exposed. Preparation rejects an explicitly read-only parameter, and application verifies the converted value by reading it back. Native Siemens restrictions remain authoritative when metadata is absent or changes.

No public method for enumerating every supported CPU-specific type/version combination has been established. `engineering_read` identifies that gap and includes the documented `PID_Compact`, version `3.0`, with an explicit compatibility-unverified label for other CPUs. This version was created, configured and deleted on the local CPU 1511-1 PN V4.1 fixture; the documentation's older `2.3` sample was rejected on that CPU. Consult Siemens' [type/version overview](https://docs.tia.siemens.cloud/r/en-us/v21/technology-objects/overview-of-technology-objects-and-versions) and verify the actual CPU combination before creating another type. See [local hardware/TO evidence](../verification/hardware-to-verification.md).

### Technology version profiles

Because V21 has no such catalog, `to_create` admits pairs from [`contracts/technology-version-profiles.v1.json`](../../contracts/technology-version-profiles.v1.json), which the worker embeds. Each cell names a CPU's exact type identifier (order number and firmware, for example `OrderNumber:6ES7 511-1AL03-0AB0/V4.1`), a technology type, a version and the evidence that created it (`accepted`) or saw V21 refuse it (`refused`, with the native code and message). Preparation and apply check the selected PLC's CPU against it: an accepted cell passes and is named in `preview.technologyProfile`; a refused cell refuses with `TechnologyVersionRefused` and the recorded native text; any other pair refuses with `TechnologyVersionUnprofiled`, listing the accepted versions of that type on that CPU, unless the payload sets `unprofiledAcknowledged: true`. Then Siemens validates the pair at creation and a native refusal leaves the change `recovery_required` for `change_restore`. Versions compare as native `Version` values (`10.0` equals `10.00`).

The shipped cells are the 45 captures of `local.technology.version_profiles.20261031`: CPU 1511-1 PN V4.1 accepts PID_Compact 3.0, PID_3Step 2.3, PID_Temp 1.1, TO_PositioningAxis, TO_SpeedAxis, TO_SynchronousAxis and TO_ExternalEncoder 10.0 and High_Speed_Counter 5.0; CPU 1511C-1 PN V2.6 accepts PID_Compact 2.4, PID_3Step 2.3, PID_Temp 1.1, the same four motion types at 4.0 and High_Speed_Counter 5.0; CPU 1214C DC/DC/DC V4.7 accepts PID_Compact 2.3, PID_3Step 2.3, PID_Temp 1.1, TO_PositioningAxis and TO_CommandTable 8.0. Every newer candidate tried above an accepted version is a recorded refusal, as are TO_Cam, TO_SpeedAxis on the S7-1200, and TO_MeasuringInput and TO_OutputCam at the PLC root, which V21 refuses because "Technology objects of the ... type cannot be created by Openness" (they are children, `to_child_create`). The first motion object of a PLC (TO_PositioningAxis, TO_SpeedAxis, TO_SynchronousAxis, TO_ExternalEncoder, TO_MeasuringInput, TO_OutputCam, TO_Cam or TO_CommandTable while the PLC holds none) adds the know-how protected MC_Servo and MC_Interpolator OBs, which stay inconsistent without a compile; the change could then be neither fingerprinted (`FingerprintUnavailable`) nor restored in place, so `change_apply` refuses it with `compile=false` (`CompileRequired`) before the checkpoint and writes nothing. Later motion objects may be applied without compile. `scripts/probe_technology_versions.py` captured them: CPU 1511-1 PN V4.1, CPU 1511C-1 PN V2.6 and CPU 1214C DC/DC/DC V4.7 in one owned scratch (a CPU missing from the installed catalog is recorded as `notInCatalog`), each create in its own checkpoint without compile, read back and restored (motion cells now compile, since a first motion object without compile is refused); only a create TIA itself refuses becomes a refused cell, other apply failures are recorded as `failedAtApply`; per CPU and family the versions are tried newest first until one is accepted, and the motion families follow the CPU's accepted `TO_PositioningAxis` version. `scripts/technology_version_profiles.py <report> <evidenceId>` merges a curated run into the contract. A cell says only that V21 creates exactly that object at the PLC root; compile, connections, parameters and child objects are separate.

## PLC alarm inspection

`plc_alarm_inspect` reads the alarm configuration of one PLC and each software/safety unit, or only the unit given as `scopePath`. Per scope it returns the user and system text lists from `PlcAlarmTextlistGroup` (object path, name, ID, range, comment per culture) and three native exports: user text lists with their entries (`PlcAlarmTextListProvider.ExportToXlsx`), alarm instance texts with info, additional texts and alarm class (`PlcAlarmTextProvider.ExportInstanceTextsToXlsx`, all active languages) and global ProDiag supervisions (`SupervisionProvider.ExportSupervisionsToXlsx`). Once per call it also exports the project's alarm classes and ProDiag settings as `.dat` (`AlarmClassDataProvider`, `SupervisionSettingsProvider`).

Every export is kept in the artifact directory with its SHA-256, native result state and log path. Worksheet rows come back as exported cell text keyed by column, with the header row included; the column layout is Siemens' and is not interpreted. Text-list items and worksheet rows share the `maxItems` budget, and `rowsTruncated` and `completeness.truncated` mark a cut. Each part reports `observed`, `notExposed` (service absent) or `unavailable` with the native exception message. Typical causes are a scope without user text lists or a missing ProDiag option, and the other parts still run. V21 exposes no entries for system text lists, supervisions owned by single ProDiag FBs are not exported and the `.dat` files are not parsed. The tool has no runtime alarm state or acknowledgement. Explorer captures show the same text lists as `alarmTextList` nodes under `<scope>/alarmTextLists/user|system/<name>`.

## Safety boundary

Safety inspection returns offline login status, signatures, runtime-group names/timing and the reserved F-block number ranges; `safety_validation_inspect` adds F-parameters and activation tests (below). It does not return passwords. The dedicated import and the F-block route of the block kinds ([editing the safety program](#editing-the-safety-program)) check safety access and retain the safety-language boundary. They log on to a password-protected safety program only with a credential reference the user stored locally, and never remove protection, convert F-blocks to standard blocks, disable safety mode, or import generated F-system blocks through an unrestricted route.

Successful import/compilation is engineering evidence. It does not establish acceptance of a safety application or machine commissioning. Safety runtime groups, F-I/O configuration and their complete combinations still require dedicated native integration fixtures before broader mutations are claimed.

### Editing the safety program

The tool can edit F-blocks offline for a person who then reviews the change and
accepts it in TIA. It never accepts, approves, validates or signs a safety program,
never downloads it, never disables safety mode, never writes a safety setting (the
block number ranges included) and never sets, changes or revokes the safety
password. A Host started without `--enable-safety-changes` refuses every request
below with `SafetyChangesDisabled` before the worker sees it. None of this is
natively qualified yet; the checks still to run on an owned F-CPU are listed in
[TODO.md](../TODO.md#safety-program-editing-1-december).

**Find what to change.** `safety_inspect` always reports `blockNumberAssignment`:
`managementMode` and the FB, FC and DB ranges of
`SafetySettings.AssignmentOfBlockNumbers`. Two options add more:

- `includeBlocks: true` adds `standardBlocksInSafetyRanges`, the standard FBs, FCs
  and DBs whose number lies in the range of their kind (the compiler's warning that
  standard blocks lie in the number range reserved for the safety program;
  renumber them with `block_number_set`), and `fBlocks`, every block in an F
  language with type, number, language, consistency, protection, `generated` and
  `runtimeGroupRoles`.
- `fBlockUsage: true` also reads the native cross-references of each F-block and
  sets its `usage`: `runtimeGroup` (a runtime group's main safety block or its
  instance DB), `calledFromSafetyProgram` (reached from those through calls,
  instance DBs or other references), `referencedOutsideSafetyProgram` (referenced
  only by blocks that are not reached, or by standard blocks), `notReferenced`, or
  `unknown` (its cross-references could not be read). `fBlockUsage.unusedUserFBlocks`
  lists the user F-blocks of the two middle classes: candidates for the compiler's
  "F-block is not used in the safety program" warning, not proof. Cross-references
  reflect the last compile, and the generated F-runtime-group OB names none
  ([G-009](../reference/openness-gaps.md#g-009-export-or-cross-reference-the-generated-f-runtime-group-blocks-of-an-f-cpu)).

**Read.** `block_read render=text` renders F-LAD and F-FBD networks like LAD and FBD
([reading networks as text](#reading-networks-as-text)). Safety instructions such as
`ESTOP1` or `ACK_GL` appear as boxes with their instance and wired pins, for example
`ESTOP1 #EStop1_Inst(E_STOP := "EStop_Channel", ACK := #Ack, Q => #Release)`; their
semantics are not interpreted. An F-DB renders as its declared interface.

**Change.** Add `safetyAcknowledged: true` to the payload of one of these kinds:

| Kind | F-block target |
| --- | --- |
| `graphical_operand_set`, `graphical_network_patch`, `graphical_network_insert`, `call_parameter_set` | one F-LAD or F-FBD block |
| `block_import_xml` | F-LAD, F-FBD and F-DB blocks only, never mixed with standard blocks (as `safety_import_xml`) |
| `block_delete` | one unused user F-block (below) |

```json
{
  "kind": "graphical_operand_set",
  "payload": { "blockName": "F_Guard", "networkId": "3", "accessUid": "21",
               "components": ["EStop_Channel_2"], "safetyAcknowledged": true }
}
```

The flag must match the target. An F-block without it refuses with `SafetyBoundary`
and says how to ask for the route; a standard block with it refuses with
`InvalidRequest`. Only user F-LAD, F-FBD and F-DB blocks are changed (F-STL, F-CALL,
library and generated blocks refuse with `UnsupportedSafetyBlock`), and graphical
edits need F-LAD or F-FBD. A batch never changes an F-block: the flag beside or
inside `items` refuses, so every F-block change has its own signatures and review.
`call_connection_set` does not take the flag.

Each F-block change keeps the guards of `safety_import_xml`:

- **Login.** If the safety program has a password and TIA is not logged on to it,
  prepare refuses with `SafetyLoginRequired`, whose details carry `expectedBinding`
  and the steps to store the password. Either log on in TIA yourself (Safety
  Administration) and prepare again, or store the password with the local
  credential CLI under that binding and pass the printed reference as
  `safetyCredential` (optional `vaultName`). The binding names the PLC and its CPU
  item ([credential route](../reference/protected-credentials.md#change-apply-credential-route)).
  The password never enters the chat, a tool argument or the journal. At apply the
  worker logs on once with `LoginToSafetyOfflineProgram`, before the checkpoint, and
  logs off again before it reads the safety state and the outcome fingerprint; it
  logs off only a login it made. A refused login ends as `SafetyLoginFailed` with
  nothing saved and is not retried.
- **F-I/O.** As for `safety_import_xml`, an F-block may access F-I/O, so the F-I/O
  address check of standard blocks does not apply; the F-compile checks it.
- **Compile.** Apply needs `compile: true` and compiles every device of the project,
  which compiles the safety program with the PLC software (there is no separate
  public F-compile, [G-015](../reference/openness-gaps.md#g-015-compile-the-safety-program-on-its-own)).
  The compile baseline rules of every change apply.
- **Signatures and review.** The preview holds `safetyBefore` (the offline
  signatures, login state and runtime groups), `safetyEdit` (the blocks, the action
  and the acceptance statement) and `safetyLogin`. The result holds `safetyAfter`
  and `safetyReview`, which names the review record `safety-review.json` and its
  readable form `safety-review.txt` in the change directory: per F-block the action
  (changed, created, deleted), each changed, added or removed network with its text
  before and after (matched by content, since TIA renumbers network IDs), whether the
  interface changed, every signature before and after with a `changed` flag, and
  `acceptanceRequired: true`. Summary results keep all of these.

`safety_import_xml` now takes `safetyCredential` too, needs `compile: true` and
writes the same review, as do the [F-I/O address changes](#editing-the-safety-program) below. Every change that shows safety signatures (also
`safety_fparameter_set`, `safety_drive_tags` and a safety tag rename) carries
`safetyAcceptance` with the acceptance statement in its preview and result; those
three kinds take no `safetyCredential` and need a TIA login to a protected safety
program.

**F-I/O addresses.** Three more changes take `safetyAcknowledged: true`, each with the
login route, `safetyBefore`, `compile: true` (every device), `safetyAfter`, the
acceptance statement and the review record of the F-block changes (its `details`
name what moved):

- `tag_set` with `attributes` holding only `LogicalAddress` moves a tag the safety
  program uses (a safety tag, or a standard tag a readable user F-block reads or
  writes, as in the case above) into the user data of an F-module or PROFIsafe
  telegram the F-PLC owns, in the same direction. Prepare exports the user F-blocks to
  find the users and refuses a target that `fIoCheck` would not call `fUserData`
  (`SafetyBoundary`), a standard tag no readable F-block uses (`InvalidRequest`) and a
  data type or name beside the address. `preview.safetyAddressChange` holds the
  current and target verdicts, the F-blocks that use the tag and other tags on the
  target. Apply checks the target again, writes and requires the tag to read back on
  the new address as a safety tag with its data type (`SafetyVerificationFailed`).
- `hardware_address_set` changes the start address of an F-module on the selected
  F-PLC's F-source (on the item with `Failsafe_FDestinationAddress` or below it); a
  drive's PROFIsafe telegram stays refused. `preview.safetyAddressChange` lists the
  safety-program operands left on the old range and those on the new one, the F-I/O DB
  and `Failsafe_*Signature*` attributes; apply reads the signatures and the F-I/O DB
  back. `Failsafe_FParameterSignatureWithAddresses` changes with the address.
- `safety_fio_status_block_generate` (`runtimeGroupName`) calls
  `RuntimeGroup.GenerateGlobalFIOStatusBlock`, which creates the runtime group's
  global F-I/O status block or overwrites it: TIA's answer to "the hardware
  configuration of the F-I/O has changed". The readback lists every block the call
  created or changed; an overwritten block's previous version is in the checkpoint
  archive.

**Delete an unused F-block.** `block_delete` with `safetyAcknowledged: true`
deletes one user F-block only when no runtime group names it (main safety block, its
instance DB, F-OB, info DB, pre- or post-processing), it is not generated or
know-how protected, its own cross-references name no other block (a reference whose
direction TIA does not state counts as a use), and the export scan of every other
block, type and tag table finds no mention of it. Any user counts, also a tag, an HMI
or a technology object that the cross-references name. TIA refuses to export the
generated F-runtime-group OB and the blocks of the system block groups; for this
delete only, they are listed in `dependencies.skippedGeneratedSafetyBlocks` instead of
refusing the scan, and the compile of every device after the delete regenerates them
and fails the change if anything still needs the block. Prepare and apply both run
these checks. A standard block delete on an F-CPU keeps the stricter
`DependencyCoverageIncomplete` rule ([dependency scan](#items-on-other-kinds)).
Delete an F-FB's instance DB before the FB, since the instance DB references it.

**Accept in TIA.** Every safety change states: compare the collective and software
offline signatures before and after, review every changed F-block in TIA Portal, and
accept the change there yourself, repeating your acceptance procedure (safety
printout, signature record and the function tests your safety plan requires) before
the program runs on a machine. A compiled and saved change is engineering evidence,
not an acceptance.

### Reviewing the safety program

`safety_review` is a read-only review of one safety program for the person who
checks it before accepting it in TIA. It never logs on, compiles, changes, accepts or
signs anything. Arguments: `projectName`, `plcPath`, `maxItems` (findings inline,
default 50) and `includeChannels` (default `true`). The summary is inline; the full
record (`safety-program-review.v1`) is `safety-review.json` with a readable
`safety-review.txt` in the export directory. The record holds:

- `runtimeGroups` and `signatures` (offline values as TIA reports them).
- `fBlocks`: every user F-LAD/F-FBD block with its `usage` (as `fBlockUsage`), its
  networks as text and `fIoOperands`, the I/O operands it reads or writes with their
  verdict. A know-how protected, inconsistent or unexportable F-block is listed in
  `unreadBlocks` and as a `FBlockNotRead` finding.
- `fIoCheck`: every absolute I/O operand of the F-blocks, directly or through a PLC
  tag, matched with the configured address ranges of the hardware the PLC owns or may
  own. `verdict` is `fUserData` (in the user data of an F-module or of a drive's
  PROFIsafe telegram), `fProfisafeFrame` (in the status/control byte or CRC behind the
  user data), `standardModule` (in a standard module or GSD submodule; critical, the
  item is named), `unassigned` (in no configured range), `straddles` (across two items,
  or user data and frame) or `fModuleSplitUndetermined`. A drive listed by several
  items (an S210's drive control, motor, measuring system and encoder evaluation) is
  one drive with one telegram range ([which drives](drives.md#which-drives-it-finds)). The user data of an F-module
  is derived, not read: the range length minus the PROFIsafe trailer of its
  `Failsafe_F_CRC_Length` (1 status/control byte plus a 3- or 4-byte CRC); without a
  readable CRC length the verdict is `fModuleSplitUndetermined`. A drive's PROFIsafe
  telegram 30 holds its user data in the first word (S_STW1/S_ZSW1). A member of a
  structured tag (`"Tag".member`) is classified at the tag's start address and
  flagged `memberOffsetUnresolved` (a warning). `unusedFIo` lists F-modules and
  telegrams whose user data no operand touches; it is `null` while any user F-block
  is unread or any global operand resolves to no tag, block or F-I/O DB
  (`unresolvedOperands`).
- `acknowledgments`: each acknowledgment input (`ACK`, `ACK_GLOB`, `ACK_REI` and
  inputs starting with `ack`, such as a user F-FB's `ackSafetyFaults`; not `ACK_NEC`
  or `ACK_REQ`) and each coil writing an `ACK_REI` or `ACK_GLOB` member, with the
  class of every operand behind it (through contacts and gates): `fIo`, `fData` (an
  F-DB), `fIoDb`, `standardData` (a standard DB such as a DataFromStandard DB, bit
  memory or a standard tag), `standardIo`, `blockInput` (traced no further) or
  `local`, and an `origin` summary (`standardIo` is critical; an input in a PROFIsafe
  frame, an undetermined split or no module is `ioUnverified`, a warning).
- `diagnosticOutputs`: the outputs `ERROR` and `ACK_REQ` of `FDBACK`, `ACK_REQ` of
  `ESTOP1` and `SFDOOR`, `DISCF` and `ACK_REQ` of `EV1oo2DI` and `DISCF` of
  `TWO_H_EN` (and any wired output of those names): `reported` when a global operand
  or the block's own output receives it, `usedInBlock` when logic or a local that is
  read again does, and `unreported` when it is connected to nothing or written only to
  locals nothing reads (an `UnreportedOutput` finding).
- `driveTelegrams`: each drive's PROFIsafe telegram with the operands on it.
- `unusedFBlocks` (as `fBlockUsage`), `fChannelParameters` (below) and `findings`,
  ordered critical, warning, info.

`safety_inspect` with `fioTagCheck: true` returns the F-I/O part of the same review
(`fioTagCheck.check`, `driveTelegrams`, `unreadBlocks` and the F-I/O findings).

The motivating case: every safety output tag of the main F-block pointed into the
16-bit control word of a standard GSD IO device, while the F-DQ had been moved to
another address. The F-compile did not report it. `fIoCheck` reports each such tag
as `standardModule`, naming the device and its range, and lists the moved F-DQ in
`unusedFIo`.

**Failsafe channel parameters.** `fChannelParameters` lists per F-module the
`Failsafe_*` attributes of the module and, per channel number, those each `Channel`
object of the module and its subitems declares and the module attributes with a
channel suffix (such as `Failsafe_ShortCircuitTest_3`). The V21 public API declares
the value types (`Failsafe_SensorEvaluation` with 1oo1, 1oo2 equivalent and
non-equivalent, `Failsafe_DiscrepancyBehavior`, `Failsafe_DiscrepancyTimeUnlimited`,
`Failsafe_Activated`), but not which object carries them; the review shows what TIA
returns. A native read on 1 December 2026 found them on the `Channel` objects of the
module's submodule item (ET 200SP F-DI 8x24VDC HF: `Failsafe_Activated`,
`Failsafe_SensorEvaluation` as 1 on paired and 0 on single channels,
`Failsafe_DiscrepancyTime`, `Failsafe_DiscrepancyBehavior`, `Failsafe_SensorSupply` and
more; ET 200SP F-DQ 8x24VDC PP HF: `Failsafe_Activated` and
`Failsafe_ActivatedLightTest`, both read-only).

`fChannels` turns that into a channel view per F-module: `pairs1oo2` (channel n with
n plus half the channel count, the ET 200SP F-DI layout; derived, not read),
`channels1oo1`, `deactivated`, per channel the evaluation, discrepancy time and
behavior, sensor supply, the derived bit in the module's user data (channel n is bit n)
and whether a safety-program operand uses it (in a 1oo2 pair the lower channel's bit).
An activated channel that no operand uses is an `UnusedActiveFChannel` finding, only
when every user F-block was read. A channel whose `Failsafe_Activated` is read-only is
always activated on that module (the editor greys the option out), so it is listed under
`unusedAlwaysActiveChannels` for information and is not a finding
([G-016](../reference/openness-gaps.md#g-016-activate-or-deactivate-a-channel-of-an-f-io-module), withdrawn).

**PROFIsafe addresses.** `profisafeAddresses` lists the PROFIsafe destination address
of every F-module on the PLC's ranges (`Failsafe_FDestinationAddress`) and of every
drive object with a PROFIsafe telegram (`p9610`, from `Parameters` or
`ReadParameters`); a shared address is a critical `ProfisafeAddressDuplicate` finding,
an unreadable one a `ProfisafeAddressUnread` warning. Native check in [TODO.md](../TODO.md#safety-program-review-and-f-io-addresses-1-december).

Acknowledgment sources and diagnostic outputs are followed inside one block; the
review names a block input or output and does not trace the caller. It is a reading
aid, not a validation. None of it is natively qualified yet.

### Safety validation and F-I/O inspection

`safety_validation_inspect` is read-only and takes the `safety_inspect` selectors (`projectName`, `plcPath`, optional `blockName`/`blockPath`), `maxItems` (default 2000) and `exportArtifacts`. Its result keeps every `safety_inspect` field, so it can be uploaded to [`safety_evidence_review`](../reference/safety-evidence-review.md) as is; the added sections are compared there as other reported content. It adds:

- `plcFParameters`: the `Failsafe_*` attributes of the PLC DeviceItem that owns `SafetyAdministration`, for example `Failsafe_CentralFSourceAddress`.
- `fIoModules`: every device item in the project that exposes `Failsafe_FDestinationAddress`, with its `Failsafe_*` attributes (F-source/F-destination address, F-monitoring time, F-parameter signatures, F-I/O DB, SIL, CRC length). A module whose `Failsafe_FSourceAddress` differs from the PLC's central F-source address is only counted in `fIoModulesWithOtherFSource`; if either address is unreadable the module is kept with `fSourceAddressMatchesPlc: null`. I-device and shared-device ownership is not resolved.
- `safetyValidation`: Safety Validation Assistant activation tests from `Project.GetService<SafetyValidationAssistant>()`, including user-group paths, author, evaluation device name, overall state, safety functions (test name, description, recorded `TestState`, trace flag), conditions (signal usage, device/signal name, initial/executed/response values) and the native `TestValidity.CheckValidity` state, error count and messages for tests, functions, conditions and trace configurations. Activation tests are project-level; `evaluationDeviceNameMatchesPlc` compares names only. Without the service or assembly the section reports `available: false` and `code: "UnsupportedCapability"`, and a warning marks the scope incomplete.
- With `exportArtifacts: true`: a SimaticML export and an `ActivationTestPrintout` XLSX per activation test, and the `SafetyPrintout` PDF (Microsoft Print to PDF, `DocuInfo_ISO_A4_Portrait`, option `All`) in the export directory, each with path, size and SHA-256. The files are not parsed. A missing service, printer or failed export becomes a warning.

Sensitive attribute names stay excluded. The tool does not log in, execute activation tests, reset test results, change F-parameters or approve the safety program. It is verified on one F-CPU with two F-DI modules (`local.safety_changes.20261028`).

`safety_printout` is the read-only printout tool with explicit options: `printer` (`MicrosoftPrintToPdf` or `MicrosoftXpsDocumentWriter`), `documentLayout` (for example `DocuInfo_ISO_A4_Portrait` or `DocuInfo_Simple_A4_Portrait_Small_Footer`) and `option` (`All` or `Compact`). It refuses with `PrinterUnavailable` when that Windows file printer is not installed and never prints to a physical printer. `activationTestReports: true` adds the activation-test SimaticML exports and XLSX reports as above. Files go to the export directory with SHA-256 and are not parsed. F-parameter changes use the `safety_fparameter_set` change kind.

### F-parameter allowlist

`safety_fparameter_set` writes an F-parameter only when [`contracts/safety-fparameter-allowlist.v1.json`](../../contracts/safety-fparameter-allowlist.v1.json) lists it as `qualified` for the F-I/O's module catalog type and the module declares it readable and writable. The module type is the F-I/O item's own type identifier, else its direct parent's (the F-I/O item of an ET 200SP module has none), and only an order number with firmware (`OrderNumber:.../V...`) or a `GSD:` identity counts; a rack or rail never keys a row, and an F-I/O without such an identity refuses with `UnresolvedHardware`. F-source addresses, signatures, SIL/CRC/version and F-I/O DB assignment are never written, listed or not. The order of refusals is: a never-written name (`UnsupportedAttribute`), a missing or read-only declaration (`AttributeNotWritable`), then a name the allowlist lacks or lists as `pending` for that module type (`UnsupportedAttribute`, with `moduleTypeIdentifier` in the details). Configured-hardware preservation captures every written F-parameter on every device item. The shipped rows are the 77 round trips of `local.safety.fparameter_discovery.20261031` on the ET 200SP F-DI 8x24VDC HF, F-DQ 4x24VDC/2A PM HF, F-AI 4xU 0..10V HF and F-PM-E 24VDC/8A PPM ST and the ET 200MP F-DI 16x24V DC, F-DQ 8x24V DC/2A PPM and F-AI 8xI: `Failsafe_FDestinationAddress`, behavior and reintegration after channel faults, the manual F-monitoring-time assignment, output type, maximum test period, interference frequency suppression, HART gate and the short-circuit test settings, as each module offers them. `Failsafe_FMonitoringtime` becomes writable only after its manual assignment and is not yet listed; `Failsafe_SuppliedChannels_*` of the ET 200MP F-DI changes its channel pair's short-circuit test and stays unlisted.

Rows come from discovery runs, not from code: `scripts/probe_safety_fparameters.py` runs on a Host started with `--safety-fparameter-discovery` (accepted only by Host and worker builds with `-p:SafetyFParameterDiscovery=true`, never by packaged ones), which admits declared-writable F-parameters outside the allowlist or pending in it (marked `fParameterDiscovery` in the preview). It reads every F-I/O's `Failsafe_*` access modes through `safety_validation_inspect`, prepares each writable one alone with a different value, writes the prepared ones of a module in one change, reads them back and restores the checkpoint, splitting a failing batch until each failing parameter stands alone. `scripts/safety_fparameter_allowlist.py <report> <evidenceId>` adds a qualified row for every passed round trip and stops if a resolved module type is not one of the catalog entries the run plugged.

## Recovery

`change_restore` requires the same `changeId` and `previewHash`. Automatic retrieval is limited to a worker-owned TIA instance and an unchanged recorded post-apply state. It validates the checkpoint hash, preflights TIA's 143-character limit for the full retrieved project directory, saves and archives the current applied/failed state, closes only that owned project, and retrieves the checkpoint into a short unique directory under the host's recovery artifacts root. It does not overwrite the original project file or close a user-owned TIA instance. The journal retains the original mutation failure separately from a subsequent recovery failure and records whether the previous project was closed.

After recovery, use the returned recovered project path and fresh inventory; old change selectors belong to the previous project path. After a worker restart, `change_status` supplies journal evidence and the recorded archive SHA-256. `project_retrieve` can explicitly retrieve that archive by exact path and required SHA-256 into an empty worker-owned TIA instance. A user-owned session can use the saved archive for manual recovery. Changes are not silently replayed from disk. An unsuccessful recovery reports `RecoveryRequired` with the available artifacts and observed stage.

The `before.zap21` archive represents the complete saved state immediately before the mutation. With [one archive per session](#one-recovery-archive-per-session), a later change reuses the archive of the first change of its chain, and restoring it rolls the whole chain back. Original block/type/tag/TO exports are supplementary evidence; automatic recovery uses the project archive so dependencies are restored together.

Software-unit recovery was separately qualified in `artifacts/object-model-unit-recovery.json`: a namespaced FC rename was checkpointed, applied, compiled and restored to a new project directory. Native payloads in both units and the alternate namespace matched before/after recovery and after reopening in a fresh TIA instance. The resolver rejected the actual previous project path. This supplements the 46 scope/namespace routing checks in `artifacts/object-model-live-fourth.json`; it does not qualify safety units or every supported CPU profile.

## Project copies, upgrades, read-only open and PLC compare

These routes are verified: `project_open` with `readOnly: true` and `project_copy` by `local.project_settings.20261028`, `plc_compare` by `local.read_contracts.20261028`, `project_upgrade` by `local.project_upgrade.20261031` (`scripts/qualify_project_upgrade.py`: a V14 SP1 archive and V15 and V16 project folders upgraded and reopened, a V16 project V21 refuses for an unsupported TP700 Comfort 15.0 panel, V13 refused), and its interruption and reconciliation by `local.project_upgrade.interruption.20261101` (`scripts/qualify_interruption.py` `pf-*`/`pa-*`).

- `project_open` with `readOnly: true` opens the project as a secondary project (`ProjectOpenMode.Secondary`) and reads back `IsPrimary`; a project TIA reports as primary is closed unsaved (`ReadOnlyOpenUnverified`). On a non-primary project every mutation route refuses with `ReadOnlyProject`; read tools keep working. `tia_session_status` reports `readOnly` per open project. This is the worker's own guard; that Siemens write-protects secondary projects is not established.
- `project_copy` (optional `projectName`) copies the **saved** state of an open project in a worker-owned instance. It archives the source, retrieves the archive as a secondary project into a new unique directory under the host's `artifacts/copies`, checks name and location, and closes the copy. The source stays open and is never saved; unsaved edits are refused (`UnsavedProject`). The result has `source`, `project` (copy name and path), `destination`, the archive hash and `copyClosed`. Open the copy with `project_open` in a fresh `tia_start` instance. `Project.SaveAs` is not used because it saves unsaved edits and moves the open project. The copy runs under shared mutation admission; an unknown outcome is released by `engineering_admission_reconcile` only when the source was not saved since admission and the archive and destination are absent or fingerprint-equal to the source.
- `project_upgrade` (`path`, `expectedSha256`) upgrades a V14–V20 project file (`.ap14`–`.ap20`, V15.1 `.ap15_1`) or archive (`.zap14`–`.zap20`) to V21 in an empty worker-owned instance. V13 and older, V21 and newer are refused by file name before any file is read or native call made (`ProjectVersionUnsupported`); open V21 projects with `project_open` or `project_retrieve`. After the hash check the release is also read from the project marker (its `ProjectCompatibilityVersion`; in an archive, its one top-level project file) and must match the file name, so a renamed older project is refused the same way before the upgrade. A project folder holding another project or archive is refused (`InvalidRequest`), and a locked or unreadable source file is refused as `SourceLocked` without its path. The source is never opened or written. The project file's whole folder, or the archive, is copied into a new unique directory under the host's `artifacts/upgrades`, and TIA upgrades only that copy (`OpenWithUpgrade` for a project, `RetrieveWithUpgrade` for an archive). The source hash (archive bytes, or a sorted manifest of every file in the folder) is checked before and after the copy and after the upgrade; a mismatch fails with `SourceChanged`. The result has `source` (version, format, hashes), `ownedCopy`, `destination`, `project` (the upgraded V21 project, left open, with `isModified`), `upgradeLogs` (TIA's `ConversionLog_*_to_21` files with `succeeded` and error and warning counts), `sourceUnchanged` and `compiled: false`. Nothing is compiled or saved beyond what TIA's upgrade does; read block consistency with `project_inventory`. A native failure is `ProjectUpgradeFailed`; its details carry the native exception type and list the logs and any `.ap21` TIA left, and the owned copy is retained for inspection. V21 refuses a project with a device version it no longer supports this way (`MissingProductsException`, for example a TP700 Comfort 15.0 panel). The route runs under shared mutation admission. A structured failure releases it; a lost reply is released by `engineering_admission_reconcile` only when the source hash is unchanged and the destination is absent, empty or holds the one V21 project at the observed location that its completed upgrade receipt names. A partial copy or an unfinished upgrade (receipt `copying` or `upgrading`) stays held, and its project is not opened. Protected (UMAC) projects are not supported. V21 saves the upgrade of a project folder next to its copy as `<destination>/<folder>_V21/<folder>_V21.ap21`, named after the folder, and the upgrade of an archive as `<destination>/w/<project>_V21/<project>_V21.ap21`, named after the archived project; the worker accepts only that location (`UpgradeVerificationFailed`). TIA's 143-character project directory limit applies to that directory (`ProjectPathTooLong`).
- `plc_compare` compares one PLC (`plcPath`) offline with exactly one target: `targetPlcPath` (another PLC in the same project) or `libraryId` (from `library_list` or `library_open`). It returns the native `PlcSoftware.CompareTo` tree as `root` nodes with `left`, `right`, `state`, `detail` and `children`, bounded by `maxItems` and depth 64, with `completeness.truncated`. There is no online compare.

## Scratch fixtures and qualification

`fixture_sources` returns `kind` and `payload` suitable for `change_prepare`, plus `language`, `expectedBehavior`, and optional artifact metadata. It accepts SCL, STL/AWL, LAD/KOP and FBD/FUP. Each fixture is a standard FC with Bool `Enable` and `Active`, intended to implement `Active := Enable`. The LAD/FBD fixtures also declare an unused Bool input `EnableAlternate` so integration tests can change a symbolic operand to another valid interface member and compile the resulting network.

Fixtures are generated without changing TIA. Their envelopes are checked locally; import, compile, export round-trip and simulated behavior must be qualified on the selected CPU. Integration runs use scratch projects exclusively. Check the saved test results rather than treating a generated fixture as a verified result.

Newer CPU firmware requires confidential-configuration protection before hardware compilation can generate PLC communication certificates. Initial scratch creation uses the typed `PlcMasterSecretConfigurator.Protect` API on the device it just created. A `hardware_add` change can opt into the same handling with `configureScratchSecurity: true`, only in this worker's current scratch project and only for that newly created device. Existing protection is preserved; the bridge does not call `Unprotect` or `Reset`.

For new CPUs exposing user management, the same workflow creates a uniquely named password-authenticated project user and role with the native standard `Full access` right scoped to that new device. It resolves this right from the device's exposed rights and fails if no unique match is available. It does not grant anonymous rights or the separate full-access-including-failsafe right.

The bridge generates random scratch passwords, saves them encrypted with Windows DPAPI for the current Windows user under `scratch-credentials`, and passes them to native APIs as `SecureString` values. Results contain the encrypted credentials' metadata paths and configuration states, never the passwords. Keep these local recovery files with the scratch project: decryption requires the same Windows account context. This workflow does not provide a general password setter or alter protection on discovered user CPUs.

References: [Siemens V21 archive prerequisites](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-for-projects-and-project-data/archiving-and-retrieving-a-project), [technology-object creation](https://docs.tia.siemens.cloud/r/en-us/v21/technology-objects/creating-technology-object).


### Technology scalar-write boundary

`to_parameters` and initial `to_create.parameters` now share the same preflight and
setter routines. Each requested parameter must resolve to its exact name and expose
exactly one `Value` access declaration granting read and write. Missing/duplicate
metadata, read-only or unreadable parameters are refused by scalar preflight before
its explicit Value getter or setter call. Sensitive names remain excluded by the existing shared guard.

The type comes from the current non-null value. A null current value needs exactly
one explicit `SupportedTypes` entry; it is never assumed to be a string. Only the
existing scalar converter's supported types are writable. The preview retains the
resolved type as well as the original before/requested-after values. Native units,
constraints and CPU/TO eligibility are not inferred from a .NET scalar type.

Every batch (at most 500 values) resolves access, type and conversion for all entries
before its first parameter setter. Apply repeats those checks on the fresh target,
rechecks each parameter's access/type before dispatch, and independently reads back
both the resulting type and value. Readback requires read access; a parameter may
legitimately become read-only after the write. Unknown metadata or a changed type
never becomes permission to continue with an inferred value.

This is not an atomic native transaction. Creation already happened before initial
parameters can be inspected. A setter exception, dependent access/type change or
readback failure after dispatch can still leave partial native effects; preserve the
existing checkpoint and reconcile/recover explicitly. The bridge does not replay
failed setters or claim that preflight covers every native constraint.

The repair is [tested with linked production routines and synthetic API shapes](../verification/technology-scalar-access-20261017.md).
Previously accepted targets with missing access/type evidence now refuse. `to_create`
and `to_parameters` were since verified natively on the changed source
(`local.technology_changes.20261028`).


### Shared attribute-write boundary

Hardware/channel attributes, network node attributes, tag/user-constant edits and
configured I/O addresses use the same scalar preflight and apply helpers. Each
requested attribute must be in its existing allowlist and have exactly one
case-sensitive access declaration granting read and write. A non-null current value
supplies its runtime type; a null value needs one explicit supported type. Missing,
ambiguous or unsupported types are not guessed. All requested conversions finish
before the first attribute setter; each setter rechecks access and type, and final
readback compares both exact type and value. Readback only needs read access.

Channel normalization uses the converted preflight values. Address changes retain
independent range/ownership/collision and collateral address-preservation checks.
Network attributes are preflighted before subnet effects and checked again afterward.
The helpers do not make native mutations atomic: failures after an earlier setter
or subnet effect still require the recorded checkpoint and explicit reconciliation.
A tag/constant edit that changes a later requested field's runtime type refuses that
later setter; use separately reviewed changes for dependent type changes.

[Linked-production tests and remaining native gates](../verification/attribute-scalar-access-20261017.md)
cover the source repair. All six changed routes are cataloged as unverified pending
fresh SDK/native checks; historical evidence remains preserved. Previously accepted
objects with missing access or type evidence now refuse.


### Technology parameter-read coverage

`technology_read`, `engineering_read(scope=technology)`, project-model technology
details and requested-parameter mutation evidence share the same access/exclusion
reader. Sensitive names are excluded before explicit metadata or value reads. A
unique `Value` declaration must grant read access; write-only values are not read.
Rows expose `readAccessKnown`, `readable`, `writeAccessKnown`, `writable`, actual
runtime `type`, declared `supportedTypes`, `valueCaptured`, `valueComplete` and
`valueStatus`. Status distinguishes captured, excluded, unknownAccess, notReadable,
metadataLimit, metadataError, readError and displayOnly. A captured native null is
an observation, not a known writable type. Native exception text is withheld.

`parametersComplete` is false for incomplete values, duplicate/missing names or a
truncated parameter scan. Such rows also produce warnings in inspection/evidence.
Engineering technology reads expose per-object warnings and aggregate `scopeComplete`.
Filtering does not bypass the 50,000-entry parameter scan bound; matching rows still
consume the existing output budget. Exact engineering object paths and parameter
scan counts are retained. Neither these fields nor an empty result establish CPU
eligibility, a transactional snapshot or complete native object/service coverage.

Engineering scalar strings retain their full text. Technology inspection keeps the
existing 4,096-character display limit and marks truncated or non-scalar output
incomplete. Native XML export is separate and is not redacted by these JSON rules.
Current family/connected-encoder qualification scripts require the new explicit
complete/readable flags; older observations cannot silently qualify a fresh run.
[Source, tests and remaining native gates](../verification/technology-parameter-read-20261017.md).


### Technology connections

`to_connect` maps each role and target to one V21 `Connect` overload (`Siemens.Engineering.SW.TechnologicalObjects.Motion`);
`actor`, `sensor` and `encoder` share `AxisEncoderHardwareConnectionInterface`:

| Target | actor / sensor / encoder | torque | measuringInput | outputCam |
| --- | --- | --- | --- | --- |
| `hardwarePath` (module, submodule or telegram item) | `Connect(DeviceItem)` | `Connect(DeviceItem)` | refused | refused |
| `hardwarePath` + channel selector | `Connect(Channel)` | refused | `Connect(Channel)` | `Connect(Channel)` |
| `hardwarePath` + `channelIndex` | refused | refused | `Connect(DeviceItem, Int32)` | refused |
| `tagName` | `Connect(PlcTag)` | refused | refused | `Connect(PlcTag)` |
| `inputHardwarePath` + `outputHardwarePath` (+ `connectOption`) | `Connect(DeviceItem, DeviceItem, ConnectOption)` | same | refused | refused |
| `dbMemberPath` | `Connect(String)` | `Connect(String)` | refused | refused |
| `inputAddress` + `outputAddress` (+ `connectOption`) | `Connect(Int32, Int32, ConnectOption)` | same | `inputAddress` only: `Connect(Int32)` | `outputAddress` only: `Connect(Int32)` |
| drive `hardwarePath` + `driveObjectNumber`/`driveObjectIndex` + `telegramType` (+ `connectOption`) | Startdrive `AxisEncoderHardwareConnectionSDRInterface.Connect(Telegram[, ConnectOption])` | Startdrive `TorqueHardwareConnectionSDRInterface.Connect(Telegram[, ConnectOption])` | refused | refused |

The telegram target needs SINAMICS Startdrive: the drive object is selected by the handle `drive_observe` reports, and
`telegramType` is `MainTelegram`, `SupplementaryTelegram` or `TorqueTelegram`; `SafetyTelegram` answers `SafetyBoundary`, as in
`drive_telegram_set`, and a telegram the drive object lacks answers `TelegramNotFound`. The drive object
and its telegrams join the change fingerprint, and apply reads back `IsConnected` with the telegram's input and output start
addresses as the slot's `InputAddress`/`OutputAddress`, which hold bit addresses (telegram byte 256 reads back as 2048).

V21 refuses `Connect` on a connected slot ("Already connected"), and a real axis or encoder does not compile disconnected,
so moving a connected slot disconnects and connects within one checkpoint and compile. Since #361 this needs
`replaceConnected: true`: without it prepare answers `ConnectedSlotNotAcknowledged` and names the previous target in its
details; with it the preview row has `action: replace` and `replaces`, a warning names the previous target, and the
single-slot preview keeps `replacesConnection: true` beside the `connectionsBefore` rows. A slot that already reports
the requested target is `unchanged`; a change in which nothing would change answers `InvalidRequest`.

Connection sets (#361). `connections` holds 1..16 slot rows of one or more objects of one PLC. Every row is parsed and
planned before the first native call: unknown row fields, one slot twice, a `sensorIndex` beyond the object's sensor
interfaces (`SensorIndexOutOfRange`), safety objects and telegrams (`SafetyBoundary`) and two actors writing one output
address (`DuplicateWriter`, checked against every connected actor of the PLC; a slot the change moves releases its
address) refuse with nothing written. Apply then disconnects (replace rows and `sensorActivation: false`), writes
`Sensor[n].Existent` (`Sensor.Existent` for an external encoder), connects, writes `Sensor[n].Interface.Number`
(`sensorChannel`, the encoder number within the telegram) and reads every slot back. A
`technology-connection-progress` readback records each slot's completed steps and the failing step; any failure is a
checkpoint recovery of the whole set. `sensorActivation: false` disconnects a connected encoder and writes Existent
false. Connecting a slot does not set Existent: on a CPU 1511T-1 PN a second sensor connected while `Sensor[2].Existent`
stayed false. An `AllowAllModules` row is `compatibilityUnverified`: the preview warns and the receipt's
`technology-connection-readback` keeps the record with the target's type identifier. V21 reads `ConnectOption` back as
`Default` after an `AllowAllModules` connect, so apply requires a requested `Default` to read back but only records the
option an `AllowAllModules` slot reports. Duplicate writers are checked for actors only; two encoders on one channel are
left to Siemens' compile, which refused it on the qualification fixture. The preview's `connectionPlan`
lists each row's action, previous and planned target and planned address bits; the fingerprint covers every row's
object, its encoder parameters, each telegram row's drive object and the PLC's actor writers. Copy-aware use:
copy drives with `hardware_copy_device` and axes with `to_copy`, then connect the copies in one set; prepare
re-resolves every row, so a path that a copy changed refuses instead of connecting a stale target. To do all three in one change, use
[`drive_copy_with_technology_objects`](drives.md#copy-a-drive-with-its-technology-objects-drive_copy_with_technology_objects).

`technology_connection_catalog` is the read-only view: one row per slot of every technology object of a PLC (state
`connected`, `unconnected`, `ambiguous`, `unreadable` or `notExposed`, the target identity and address bits as
`technology_read` reports them) and a reverse index drive telegram → TO slots by exact address (slot bits = telegram
byte start × 8). Matching is project-wide; the same address on drives of two IO systems reads as ambiguous.
Refused pairs answer `UnsupportedTarget`; a missing or second target, a half address pair or a channel selector without
`hardwarePath` answers `InvalidRequest`. Apply verifies `IsConnected` and the target the slot reports: the module, channel
or tag, `InputModule`/`OutputModule`, `PathToDBMember` (quotes ignored), `InputAddress`/`OutputAddress`, `ChannelIndex` and
a requested `ConnectOption`; any other readback needs checkpoint recovery. A real axis or external encoder compiles only
once connected, so create it with `compile=false`, but only after a compiled motion object exists: the first one adds
`MC_Servo` and `MC_Interpolator`, which stay inconsistent without a compile, so `to_create` refuses it with `compile=false`
(`CompileRequired`, nothing written). V21 cannot export an inconsistent (uncompiled) object, so for such an object
`to_connect`, `to_disconnect`, `to_parameters` and `to_delete` skip the XML backup with a preview warning, and the project
checkpoint archive is the recovery. Siemens decides whether a target suits the
object (telegram, module mode, DB member type); its refusals are recorded per fixture in the
[motion-connection record](../verification/motion-connections-20261030.md).

### Technology object selection

For `to_parameters`, `to_delete`, `to_connect` and `to_disconnect`, use the exact `technologyPath` returned by
`technology_read` or the technology scope of `engineering_read`. Matching is
ordinal and includes escaped group/name segments. A supplied `name` must exactly
match that path's object. A missing path never falls back to a name. Legacy
name-only requests still work when a case-insensitive name is unique across the
selected PLC's technology groups.

Prepare resolves and stores the exact path and native name in the preview payload
before its hash is computed. Fingerprinting, apply and post-edit evidence use this
resolved selection. Moving or renaming the object invalidates that selection;
adding a same-named object elsewhere cannot redirect it. Paths describe a project
revision, not durable native GUIDs. The metadata fingerprint includes path, name,
number, type, version and modification time; it cannot prove unchanged opaque
native content or detect an otherwise indistinguishable replacement.

Selection and fingerprint scans allow at most 50,000 visited objects/groups and
64 group levels; incomplete scans refuse mutations. `to_create` still creates in
the root technology group and rejects `technologyPath`; collision checks run at
preview and immediately before creation. Delete verifies absence at the selected
path after its single native dispatch. A failed call, incomplete verification or
remaining/replaced object requires checkpoint recovery; no automatic replay occurs.
Existing XML backup, checkpoint and compile/save rules still apply. Complete
consumer preservation, native child ownership and CPU/version eligibility remain
separate open gates. [Offline source evidence](../verification/technology-selection-20261017.md).


### Technology child paths

Technology inventory and exact lookup now also follow the documented
`OutputCamMeasuringInputContainer.OutputCams` and `.MeasuringInputs` compositions.
They return `ownerPath` and `composition` with each object. Existing PLC-group paths
remain unchanged. Service children use these paths (names remain URI-escaped):

```text
<owner technologyPath>/children/OutputCams/<child name>
<owner technologyPath>/children/MeasuringInputs/<child name>
```

The same paths reach software inspection, engineering reads, object/capability
lookup, project index, Explorer capture/details, mutation previews and fingerprints.
Legacy name-only selection refuses ambiguity across owners/compositions. Exact
edit/delete selection can address an observed child; root `to_create` does not
create a service-owned child or accept an inferred owner; `to_child_create` takes an
exact `ownerPath` instead. Child creation and `to_connect`/`to_disconnect` are not
natively qualified, and full-effect recovery recipes remain separate work.

The shared 50,000-object/group and 64-level bounds include descendants. Failed
service/collection discovery cannot certify selection, absence or a complete
fingerprint. Explorer retains partial-capture warnings and its own item/depth/byte
limits. These paths are revision-local selection/association paths; they do not
prove durable identity or whether a native object is also exposed through another
composition. Other services, associations, cam content and interpreter mappings are
not expanded. [Source and portable evidence](../verification/technology-children-20261017.md).

### Copy a technology object (`to_copy`)

`to_copy` makes 1..32 copies of one existing technology object of the same PLC, for
example eight axes from one configured axis. The source keeps its own type and
version, so `to_create`'s [technology version profiles](#technology-version-profiles)
do not apply; the source must exist natively.

```json
{"kind": "to_copy", "plcPath": "<plcPath>", "payload": {
  "technologyPath": "<plcPath>/technology/Axis_1",
  "copies": [{"name": "Axis_2", "number": 301}, {"name": "Axis_3", "number": 305}, {"name": "Axis_4"}]}}
```

- **Names.** Every copy name must be unused in the PLC: a block, a child object or the
  source refuses with `ObjectExists`, and so does another top-level technology object
  unless `replaceExisting: true`, which deletes it first (children and safety objects
  are never replaced). Duplicate copy names refuse.
- **DB numbers.** A requested `number` (1..59999) that a DB or technology object
  already holds refuses with `BlockNumberCollision`. Every other copy, and every copied
  child (output cams, measuring inputs) after its copy, takes the lowest free number in
  payload order. `preview.technologyCopy.plan` lists each name, path and number with
  `numberSource` (`requested` or `allocated`); the effects repeat them. The DB-number
  inventory is part of the change fingerprint, so a DB created after the preview
  makes apply refuse.
- **Placement.** Top-level copies go into the source's group, or into
  `targetGroupPath` (`<plcPath>/technology` or `<plcPath>/technology/groups/<escaped>/...`).
  `createTargetGroup: true` creates the last segment of `targetGroupPath` as a new
  technology group; no other tool creates technology groups. A child source (an output
  cam or measuring input) is copied inside its own owner.
- **Connections.** CreateFrom reproduces the source's hardware connections. Apply
  disconnects every connected slot of each copy and its children and reads
  `IsConnected=false` back. A real axis or encoder does not compile unconnected, so
  apply such copies with `compile=false` and connect each copy with `to_connect`
  before compiling. `keepDriveConnection: true` with
  `acknowledgeSharedDriveConnection: true` keeps the connections (several objects on
  one drive); without the acknowledgement it refuses with
  `SharedConnectionNotAcknowledged`.
- **Safety.** F-types, safety TO types and objects in an F-language refuse with
  `SafetyBoundary`; know-how protected sources with `ProtectedObject`.
- **Apply.** One temporary master copy of the source is created in the project
  library root; each copy is `CreateFrom(masterCopy, Rename)`, renamed and renumbered
  (`AutoNumber=false`), and a parameter sample (up to 24 scalars, one array element
  and one non-scalar value in native order, or the request's `compareParameters`)
  must equal the source before any disconnection. The master copy is deleted whether
  the copies succeed or not, and the master-copy list must read back unchanged. The
  receipt's `technology-copy-readback` row lists every copy with path, group, number,
  children, connections and the parameter comparison; the journal's
  `technology-copy-progress` row says which copies were created, so an interrupted
  apply is recovered from the checkpoint with `change_restore` or `project_retrieve`.

Not copied: the PLC program that calls the source, cam content beyond what CreateFrom
copies, and anything in another PLC or project.
[Verification record](../verification/technology-copy-20261208.md).

## Inspection attribute completeness

Shared attribute rows expose `readAccessKnown`, `readable`, `type`, `valueCaptured`,
`valueComplete` and `valueStatus`. Only a complete readable capture is usable for
qualification; absence, duplicate metadata, exclusion, failed getters and display
projections are not values to write back. Incomplete attributes produce warnings.
Metadata discovery is bounded to 4,096 declarations before result paging. Value
rendering is bounded to 512 nodes, depth 16, 64 items per collection and 4,096 UTF-16
code units per string; truncation markers are retained. Engineering projections have
`identityComplete: false`, including named channel/owner summaries. Preserve these
markers through comparisons. Scope flags on other display consumers do not imply
lossless values. Exact native identity and connection-service coverage remain open;
see [executed evidence and limits](../verification/inspection-values-20261017.md).

## Technology connection observations

Selected `technology_read` results and create/parameter mutation evidence expose
`hardwareConnectionCoverage` schema 1, bound to the exact `technologyPath`. Its four
service records distinguish `notVisited`, `notExposed`, `observed`, `incomplete` and
`readError`, with `rowsCaptured` and `scopeComplete`. `complete` remains false: the
scope is axis, encoder, measuring-input and output-cam services only. Null service
or optional slot exposure is not capability or physical-absence proof.

Connection rows retain their service/role, owner-relative `observationPath`, status,
`scopeComplete` and per-field `fieldStatus`. Sensor ordinals identify observations in
one enumeration, not durable endpoints. Only `captured` fields with complete values
are usable as evidence. Generic native object summaries remain display-only;
selected connection values use the explicit reference contract below.

`maxItems` covers service probes, slots, sensor collections, direct fields and
attribute rows as well as parameters; small budgets may produce explicit unvisited
records. Failures retain successful peers and omit exception values. Inspect coverage,
field status and warnings together; an empty connection array alone is inconclusive.
See [checks and native limitations](../verification/technology-connections-20261017.md).

### Connection endpoint references

Supported hardware/tag/block/unit values report `valueSemantics: engineeringReference`
with project-provider `nativeIdentifier`, exact project/selection context and
`identityBasis: projectProviderRoundTrip`. Channel references instead use
`ownerProviderRoundTripAndUniqueNativeChannel`, a verified parent and unique
number/type/ioType selector. Their nativeIdentifier is null. Names and addresses
remain descriptive. Selection PLC context does not assert a hardware owner PLC.

`referenceCoverage` records provider availability, read limits and collisions.
Unavailable/failed providers, identifier drift, ambiguous/missing channels and
incomplete enumeration produce unresolved references and incomplete connection
fields. The independent reference budget is 50,000 native reads; per-value text
remains bounded. `persistenceVerified: false` and `atomicSnapshot: false` retain
cross-session and consistency limitations. Fresh qualification rejects older
name-only projections even if they have matching display fields.

A hardware reference is resolved against one walk of the project's hardware
(`hardwareMembershipStatus`). If that walk fails, the status is `readError` and
`hardwareMembershipError` keeps the exception `type`, the worker's error `code`
when it has one, the first 512 characters of the `message` and up to four inner
exceptions in `causes`. The walk is not
repeated: every hardware and channel reference of that read is unresolved with
reason `hardwareMembershipUnavailable`, while values that need no hardware
path, such as addresses, are still read.

Two sibling hardware items with one name, for example both bus adapters of a
PN/PN coupler, do not fail the walk. Their path names more than one item, so a
reference to either of them, or to anything below them, is unresolved with reason
`hardwarePathAmbiguous`; every other hardware reference of the project resolves as
usual. The status is then `completeWithRepeatedPaths` instead of `complete`, and
`hardwareRepeatedPaths` counts the affected paths. Compile targets keep the strict
rule: a repeated hardware path is refused there with `AmbiguousTarget`.
[Executed checks and native gates](../verification/technology-references-20261017.md).
