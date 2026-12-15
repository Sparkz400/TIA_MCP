# HMI engineering and preservation

## Bounded Classic screen editing

`change_prepare` kind `hmi_classic_screen_edit` accepts `classic_xml_import` of one
existing, unlinked regular screen, screen template or pop-up screen on
`classic-rt-advanced`. It uses the existing change lifecycle and the same payload
schema as `hmi_classic_import`. It does not create screens, edit slide-ins, global
elements or the overview, import tag tables or modify graphic lists. Templates and
pop-ups use the same owning-composition import as screens (`ScreenTemplates.Import`,
`ScreenPopups.Import`; V21's user folders derive from the root folders); this was
added on 30 November 2026 and is checked natively on one project, not qualified.
[Broken tag references and renames](#broken-tag-references-and-renames) plans
batches of this kind.

This is an explicit narrower contract: every regular screen, template and pop-up of
the selected HMI is exported before preparation, immediately before applying, after
compile/save, and during recovery. Only the selected screens may differ. Each native
readback must match the prepared XML under the existing Classic import comparison.
A separate `scopePolicy` (`classic-screens-templates-popups-selected-hmi-v2`; v1
covered regular screens only) participates in the content hash, so a screen-only
hash cannot stand in for a whole-HMI hash. Journals written under v1 cannot be
reconciled in place by a v2 worker; `change_restore` still applies to them.
A failed export or a changed/added/removed peer screen refuses verification.
The stale-change fingerprint binds project path, last save time, unsaved-state flag
and the declared screen hash. It does not fingerprint PLC or hardware payloads,
so an inconsistent unrelated PLC block does not demand a PLC compile for a screen
edit. Those contents are outside this workflow's equality claim.

The preview and manifests list excluded coverage: graphic lists and image content,
tag tables, connections, scripts, text lists, screen templates/popups/slide-ins,
global/overview screens, alarms, libraries and other HMIs. Their references remain
in screen XML, but their content is not compared. `complete` remains false and
`wholeHmiPreservationVerified` is false; a successful scoped comparison is not
whole-HMI preservation, dependency closure or runtime qualification.

Preparation retains the native screen backup and candidate. Apply still requires
`checkpointSave=true`, `compile=true`, `save=true`, the exact preview hash and an
idempotency key. It archives the project, compiles before and after import, rejects
new compiler errors/warnings, and verifies the target XML and peer-screen preservation after compile and again
after save. The Classic comparator ignores only the observed timestamp/byte-count
header in its exact container position (the original diagnostic evidence is kept).
Real error/warning text, full owner hierarchy and aggregate/target counters must
match. Unknown headers, leaf diagnostics, malformed trees and truncated evidence
remain significant or refuse comparison. Archive
recovery remains restricted to worker-owned TIA instances; project authentication
requirements still apply. Profile-wide native qualification is reported as
unverified; local fixture evidence must be reported separately.

### Screen failure recovery without closing TIA

`hmi_classic_screen_edit` has a bounded in-place recovery path in both attached and
worker-owned projects. After a returned import, readback or compile failure, the
worker attempts **one restoration of the retained pre-import screen**, while it
still holds the original native exclusive-access lease. It does not retry the
candidate. The checkpoint and original XML hashes must match, and every peer
screen must still equal the pre-import capture before restoration starts.
The restored screen is re-exported, the HMI is compiled against the recorded
baseline diagnostics, all regular screens are compared, and the restored project
is saved and compared again. Only then does the journal report `rolled_back` and
permit a new preparation in the same TIA process. The original failure remains in
the response and journal. A verified failure before the import reports
`not_applied`. Missing artifacts, changed peers, incomplete native reads or a
failed restoration remain `recovery_required`; no unrelated edit is discarded.

When the rollback compile itself cannot run (`Cannot compile. Cannot access the project
path.`), the restored diagnostics cannot be compared, so the change stays
`recovery_required` and nothing is saved. The worker still exports and compares every
regular screen. If they equal the pre-import capture, the journal has
`hmiEvidence.rollbackCompilerUnavailable: true`, the stage
`hmi_rollback_scope_verified_unsaved` and a `recoveryFailure` that says so: the open
project holds the original screens unsaved. If the apply failed before its own save
(no `changed_project_saved` stage), the saved project is still the checkpoint: closing
the project without saving returns to it, and the HMI should be compiled again after
reopening. If the apply had already saved, the saved project holds the edit and only
the retained recovery archive is the checkpoint; the message says which case applies.
The journal does not become `rolled_back`, so the change still has to be resolved
before a new preparation.

A client timeout is different from an import failure: TIA may finish after the
client stops waiting. Inspect the retained change journal before taking any next
action. While the Host stays connected to the worker, the worker's own reply settles
the apply's admission when the import ends, so the next `change_apply` needs no
reconciliation; until then `change_status` with `progressOnly: true` shows the progress
and calls that need the worker are refused with `PreviousOperationRunning`
([interrupted calls](engineering-workflows.md#prepare-apply-inspect)).
Reconciliation remains for a real interruption, when the Host restarted or lost the
worker before the reply. For a terminal `applied` or verified `rolled_back` Classic screen change,
`engineering_admission_reconcile` can then run attached to the **still-open original
project**. It rechecks the terminal stages and compiler evidence, retained
checkpoint/input/export hashes, complete declared screen scope and exact project
save fingerprint under native exclusive access. Unsaved edits, changed saved
state, a nonterminal journal or incomplete evidence keep the lock held. The
reconciliation performs no import, save or replay. `ResourceBusy` includes the
blocking admission, engineering operation and component window IDs
(`blockingAdmissionIds`, `blockingOperationIds`, `blockingComponentWindowIds`) and the
reconciliation tool name. Other operation kinds
retain their existing isolated recovery rules.

For large screen sets, give `change_apply` and `change_restore` a longer deadline: they
get the larger of `--long-timeout-seconds` (default 900) and `--timeout-seconds` (the
launchers' `-TimeoutSeconds`). Set a client tool timeout longer than that (for example,
`--timeout-seconds 1800` and Codex `tool_timeout_sec = 1860`).
Checkpointing, full HMI compilation and native preservation exports can exceed five
minutes, and a field Classic screen apply has outlasted 900 s. The final
fingerprint reuses the just-verified saved capture under the same exclusive lease;
it does not repeat another full export with no intervening write. Longer waiting
does not authorize a retry or weaken verification.

### Where a screen change spends its time

Each full capture exports every regular screen, template and pop-up of the HMI. On a
field HMI with 139 of them (28.5 MB of XML) one capture took 22–35 s, about as long as
the checkpoint archive; hashing and parsing take about 1 s of it, the native exports the
rest. Until 30 November 2026 every applied change made five: at preparation, at the
admission before the checkpoint, after the baseline compile (pre-import), after the
final compile and after the save; a rollback adds three more. Stage timings are in the
journal's `phaseTimings` (`capture-<stage>`).

The admission capture is now skipped when it cannot find anything the pre-import
capture would not find too. When the project has no unsaved edits (`IsModified` false)
and still has the path and save time it had at preparation, which also had no unsaved
edits, the admission fingerprint (mutation admission, dispatch and the stale-revision
check) takes the prepared content hash, and `hmiEvidence.admissionContentProof` is
`deferred-to-pre-import`. The pre-import capture after the checkpoint and the baseline
compile must then equal the prepared capture exactly; otherwise the change stops with
`StaleRevision` before any screen is imported and ends `not_applied`. An edit made since
preparation and a change by the baseline compile cannot be told apart at that point, so
both refuse; in 44 field applies on 30 November the baseline compile never changed the
capture. With unsaved edits, another save time or another path the admission exports
the scope as before (`captured-at-admission`), and a later difference is recorded in
`baselineCompileChangedCapture` as before. Every capture after a compile, import or save
remains, and so does the rule that every screen, template and pop-up other than the
edited ones must be unchanged. What changes is the order: on the deferred path the
checkpoint save runs before the content proof, so an edit TIA did not report through
`IsModified` would be saved into the checkpoint before the change refuses. Nothing is
imported either way.

The [recovery verification record](../verification/classic-screen-recovery-20261103.md)
separates managed failure checks from the native still-open-project lock-release
test and records remaining evidence limits.

The captures were not the only cost. On 8 December 2026 three screens imported in two
changes on a field project took about 55 minutes, 13 s of it in the imports. The two
journals span about 19 and 22 minutes from preparation to save, and 6 and 12 minutes of
that had no phase (this includes the wait between preparation and apply). Each walk of
the project's device tree took 60–70 s there (3–6 s on the same machine the days
before; the cause is not known), and an apply made about ten, in those gaps and inside
the timed captures and compiles: three offline checks (admission, dispatch, apply), the
HMI discovery, and the target lookup of every compile, capture and import. The offline check of the admitted project now runs
once per mutation lease, which admission, dispatch and apply share; nothing else runs
while the lease is held, and TIA's editor is locked. The HMI target and discovery
locations are kept for the lease and reused only while their native objects still answer
with the same names; a target that no longer answers is looked up again. The screens
themselves are still read again after every compile, import and save. `phaseTimings`
now names the steps between the old phases as well:

| Phase | What it times |
| --- | --- |
| `host-queue` | From the Host receiving the call to sending `mutation_begin` |
| `worker-queue` | From the Host sending it to the worker reading it, with the previous operation's garbage collection |
| `admission-exclusive-access` | Taking TIA's exclusive access |
| `admission-record` | The Host writing its admission record, between `mutation_begin` and `mutation_dispatch` |
| `admission-offline-check`, `dispatch-offline-check`, `apply-offline-check` | The offline check; `reusedAdmissionProof` says whether it took the admission's |
| `admission-fingerprint`, `dispatch-fingerprint` | The change fingerprint at admission and dispatch |
| `resolve-hmi-target`, `resolve-screen-N` | Finding the HMI, and each screen before its import |
| `compile-hmi-resolve-target`, `capture-<stage>-resolve-target` | Finding the HMI for a compile or capture |

The worker no longer runs its full garbage collection after `mutation_begin`, which
delayed the dispatch while the lease was held; the dispatch or end collects.

#### Reuse with fingerprint reuse on

A Host started with `--enable-fingerprint-reuse` also reuses three results when the
evidence behind them cannot have changed: the same TIA process, HMI session and project
path, the same save time, and no unsaved edits (`IsModified` false). Each decision is in
`hmiEvidence.reuse` (`used`, and the reason when not).

- **Preparation takes the caller's capture** (`reuse.beforeCapture`). The worker keeps
  the receipt of the last `hmi_classic_screen_capture` or `hmi_content_fingerprint` of a
  screen-edit scope that ran on a saved project and left it in that saved state. A
  `change_prepare` whose `expectedContentHash` is that capture's content hash, for the
  same HMI, copies its exports into the change, hashes every copy again and requires the
  recorded hashes and the content hash to come out the same; the manifest says
  `reusedCapture`. Any other operation in between, except the reads of the capture
  workflow (status, inspect, compose, capture, fingerprint, tag references, tag tables,
  prepare), drops the receipt. Until 15 December `hmi_classic_tag_tables` dropped it:
  that day a field screen edit read its tag tables between the capture and the prepare,
  and the prepare captured again (34 s, reason "This worker keeps no screen capture").
- **The baseline compile takes the previous final compile** (`reuse.baselineCompile`,
  stage `hmi_baseline_compile_reused`). Only the final compile of the applied screen
  edit that last saved this project, for the same HMI and session, without errors, and
  only when the project is still in the save state that change left. Its rows and
  counters are the baseline (`reusedFrom` names the change); the compile after the
  import is real and is compared with it as before. With errors the baseline compiles
  again: a kept error row could hide one the write brings back.
- **The pre-import capture is skipped** (`reuse.preImportCapture`, stage
  `hmi_pre_import_capture_skipped`). Only when the admission was deferred (see above),
  the baseline was reused or TIA answered it from its last result (no generation, no
  retry), and the project was saved before the checkpoint and is still saved after the
  baseline. `admissionContentProof` then says `save-state-unchanged-since-prepare`: the
  screens being overwritten rest on TIA's save state alone, not on a capture. The
  capture after the import still compares every other screen, template and pop-up with
  the prepared capture. A screen edit right after a PLC change cannot skip it: the
  previous change is not a screen edit, so the baseline compiles for real and may
  generate screen content. On 15 December that baseline compile took 12 s and the
  pre-import capture 34 s; in all 11 field screen edits since 3 December the
  pre-import capture equalled the preparation capture (`baselineCompileChangedCapture`
  false), but skipping it after a real compile is not implemented and needs the
  maintainer's decision.

The checkpoint archive, one full capture before the write and one after it, the precise
readback, the compile finding delta and every refusal remain in every case.

Since 15 December 2026 a fourth result is reused: an applied screen edit that saved
keeps its verified capture (the one its save wrote, `afterSaveCapture`
`reused-after-capture`) as the receipt, so the next screen edit of that HMI copies it at
preparation (about 2 s instead of a 35 s export). Pass the previous change's
`hmi.contentHash` as `expectedContentHash`; the same save-state rules apply. A
`change_prepare` keeps its own capture too, so a preparation refused for a stale hash
and prepared again copies it. A refused preparation returns the hashes only
([below](#classic-tag-table-imports-with-fingerprint-reuse-on)).

Also since 15 December 2026 the pre-import capture (when it is not skipped) and the
capture after the import are **assembled** with reuse on. They export only the edited
screens, templates and pop-ups and every object whose export names one of them (a
screen that uses an edited template, opens an edited pop-up or activates an edited
screen: the exact name as an element or attribute value). Every other entry is carried
over from the reference capture (the preparation capture, or the pre-import capture for
the capture after the import) with its recorded hashes. The manifest keeps the full
artifact set, the policy `classic-screens-templates-popups-selected-hmi-v2` and the full
content hash, so the stale check, the comparison after the import, the after-save
fingerprint, the next preparation's reuse and terminal reconciliation compare exactly as
before. `hmiEvidence.captureScope` lists the exported objects with the reason, and the
manifest's `assembled` says how many were exported and carried. On 15 December the two
captures exported all 140 objects of the field HMI in 34 s each for a 4-screen edit; no
other object named those screens, so each would have exported 4 (export median 178 ms).

This is a coverage reduction: an object outside that set that changed between the
reference capture and the capture after the import is not detected by these two
captures. That includes a baseline compile that changes such an object, which the
pre-import capture used to detect (it did not happen in 13 field journals). A Classic
screen import writes only its own screen, and an edit outside the worker changes the save
state that every reuse rule checks. The reduction carries across a chain: the next
preparation copies the kept capture after the import, which is assembled, so an object
outside every edited set is exported again only by a capture that is not copied (after a
save state change, a drop of the kept capture or a worker restart). The failure, rollback,
compile-retry, recovery and terminal-reconciliation captures still export every object,
so a rollback or reconciliation compares the carried entries with fresh exports; a missed
drift makes those comparisons refuse, not pass.

#### Classic tag-table imports with fingerprint reuse on

Before 15 December 2026 a single `hmi_classic_import` of a tag table exported the whole
Classic HMI seven or more times. A field journal from that day (one HMI with 247 Classic
objects, 38 of them tag tables) shows 74 s and 75 s at preparation (capture and
fingerprint), 78 s, 83 s and 77 s at admission, dispatch and stale-revision check, and
80 s after the baseline compile. A successful apply then adds the capture after the import
and the after-fingerprint, so the captures alone take about 10 minutes.

With `--enable-fingerprint-reuse` a tag-table import (`classic_xml_import`,
`classic_tag_table_create` or `classic_tag_add` on a Classic tag table) changes in these ways.

- **Only tag tables are captured.** Scope policy `classic-tag-tables-selected-hmi-v1`
  covers every tag table of the selected HMI and nothing else. The import writes one
  table, and a created table appears beside it. Tag names are unique across an HMI's
  tables, so a name collision could only reach another table, and every table is
  compared. **Coverage reduction:** screens, templates, pop-ups, slide-ins,
  global and overview screens, connections, cycles, scripts, text and graphic lists and
  other HMI targets are no longer exported or compared for this kind. A broken tag
  reference shows only through the compile comparison. The note
  `ClassicTagTablesOnlyNote` is in every manifest's `missingCoverage`. On that field HMI
  the 38 tag tables took 28 s to export, 21.7 s of it for one large table.
- **The scope is fixed per change.** The policy recorded in the change's "before" capture
  decides its pre-import, after, recovery and restore captures, also after a worker
  restart. The policy is part of the content hash, so a hash from another scope never
  matches. `hmi_content_fingerprint` with kind `hmi_classic_import` and the change's
  `operation` returns this scope's hash when the Host runs with reuse on.
- **The target's own hash is accepted.** For `hmi_classic_import`, `expectedContentHash`
  may be the scope's `contentHash` or the target table's `contentSha256`, as
  `hmi_classic_tag_tables` returns it. This applies with reuse off too. The target is
  bound exactly, and the rest of the scope is compared before and after the write either
  way.
- **The preparation captures once.** Its fingerprint takes the "before" capture under
  the same exclusive access. A kept capture of the same scope and saved state is copied
  instead (`reuse.beforeCapture`), from `hmi_content_fingerprint`, from an earlier
  preparation or from the last applied and saved import.
- **The admission defers to the pre-import capture.** The admission, dispatch and
  stale-revision fingerprints take the prepared hash when preparation saw a saved project
  (`IsModified` false) and the project has the same process, path, save time and HMI
  session now. `admissionContentProof` is then `deferred-to-pre-import`, and the capture
  after the checkpoint and the baseline compile must equal the prepared capture. A
  difference stops the change with `StaleRevision` before anything is imported. As with
  any import failure after the checkpoint, the change then ends `recovery_required`, and
  `change_restore` returns to the checkpoint. In any
  other state the admission captures once, and dispatch and the stale-revision check
  reuse that capture within the lease.
- **The saved content is the verified after capture.** Only the save runs in between, so
  the after-fingerprint takes the hash of the "after" capture: stage
  `hmi_saved_content_reused`, `afterSaveCapture` `reused-after-capture`. That capture is
  then kept for the next preparation.

The capture after the baseline compile and the capture after the import still run, as
do the checkpoint archive, the target's exact readback, the compile comparison and every
refusal. **Expected** cost of a single tag-table import on that field HMI, from the
per-export timings of the 15 December capture (not measured after this change):
preparation about 30 s, or about 2 s with a kept capture. Apply captures take about 60 s
(pre-import and after) instead of about 8 minutes. The checkpoint archive (about 24 s)
and the two HMI compiles are unchanged.

A `StaleRevision` refusal of a preparation no longer carries the whole baseline (about
150 KB on that HMI). It carries `contentHash` (also at `baseline.contentHash`, for the
two-pass pattern), `targetContentSha256` for `hmi_classic_import`, the scope policy,
the artifact count and the manifest path. The full baseline stays in the change journal.

The public Classic object model has no modification marker for a screen or tag table
([G-020](../reference/openness-gaps.md#g-020-tell-whether-a-classic-hmi-object-changed-without-exporting-it)),
so every comparison still needs a native export of each object it covers.

### Preparing the screen change

The `hmi_classic_screen_capture` tool returns the scope hash directly. The
older single-screen route also supports a two-pass preparation pattern: a first
prepare with a deliberately nonmatching 64-character hash returns `StaleRevision`
and the captured baseline, without applying an edit. Reprepare the reviewed
candidate with that baseline's `contentHash`. Use the full current screen identity
from `hmi_inspect`, including project-copy and session fields.

Local checks and native-copy evidence are tracked in the
[3 November verification record](../verification/classic-screen-edit-20261103.md).

### Capture, composition and batching

The [workflow continuation](../verification/classic-screen-workflow-draft-20261103.md)
records native two-screen success, later-member failure with reverse-order
restoration, lost-response reconciliation in the still-open project and a fresh
read-write reopen on an owned RT Advanced fixture. This is bounded fixture
evidence; profile-wide, visual and runtime qualification remain unverified.

1. Call `hmi_classic_screen_capture` with the exact project and HMI identity. It
   also takes `projectPath` and `hmiPath` alone, without `target` (since 15 December
   2026; for example after a worker restart, when an earlier identity is stale): the
   worker resolves the one HMI at that exact path or refuses, and `identity` in the
   answer is the identity it resolved. It
   returns the regular-screen `contentHash` and a hashed capture receipt; the receipt
   at `capture.path` lists every native XML artifact with its path and SHA-256.
   `includeTags=false` omits structured-tag exports. By default the answer names
   each screen and template only by its path below `identity.hmiPath`;
   `detail: "full"` returns the per-screen artifact maps inline. To read
   named tag tables without the screens, see
   [reading tag tables without a screen capture](#reading-tag-tables-without-a-screen-capture).
2. Optionally call `hmi_classic_screen_compose` with that receipt, `screenPath`,
   and explicit `components`/`removeItems`. Components clone native screen items;
   replacements preserve native permissions, events and unknown content. Existing
   scalars, tags, typed constants and explicitly selected captions are supported;
   see the area authoring options below. Unsupported formatting/annotations refuse.
   A `station` layout builds a whole device view in the same call; see
   [station views from a layout spec](#station-views-from-a-layout-spec).
3. Prepare `hmi_classic_screen_edit` with the capture hash and the usual first
   `target`/`xml`, optionally adding one to seven `additionalScreens` entries.
   Every member must be an existing regular screen, template or pop-up of the same
   HMI, project copy and session, and its XML the native export of that kind. Each `xml` may instead be `xmlArtifact: {path, sha256, bytes?}`,
   including the complete artifact reference returned by composition. The optional
   integer byte count must match the retained file. The path
   must be absolute and inside the Host artifact root. Changed bytes, malformed
   references, symbolic links and junctions refuse before native preparation.
   Every member also accepts `xmlRef` (since 15 December 2026; before, only the first), as described under
   [large Classic exports](#large-classic-exports-by-reference).
   The Host inlines every member's XML into one bridge request, which is limited to
   4 MiB. Requests carry XML as it is apart from JSON's own escapes (since 30 November
   2026; before, each `<`, `>`, `"` and non-ASCII character took six bytes, about 1.4
   times the XML), so roughly 3.7 MiB of screen XML fits one batch. A larger batch is
   refused before anything is sent with `ScreenBatchTooLarge`; its details list each
   member's request bytes and `suggestedBatches`, an ordered split into batches that fit
   (member 1 is `target`, then `additionalScreens` in order). Each batch is then its own
   change with its own checkpoint, compile pair and recovery.
4. Review and apply the single prepared change. One project checkpoint and one
   baseline/final compile pair cover the batch. Each attempted member has a
   durable dispatch and readback receipt. Failure restores the attempted prefix
   in reverse order, then verifies the complete declared screen scope and save.

Capture/composition and recovery also refuse linked retained artifacts. Terminal
reconciliation requires every batch member receipt; removing the list cannot
select the legacy single-screen compatibility path. A failed or incomplete
restoration retains ownership.

`change_status(progressOnly=true)` reads diagnostic phase timing without waiting
for the worker. It always reports `outcomeVerified=false` and
`automaticRetryAllowed=false`. Normal status is compact; use
`includeDetails=true` for retained XML and full preservation evidence. Neither
progress nor cached observations authorize retry. Observation reuse ends with
the native exclusive-access lease and is invalidated by imports, compilation
and saves.

### Area authoring and previews

Both tool `request` arguments and `change_prepare.payload` are JSON **objects**,
not JSON-encoded strings. The advertised schemas enforce that shape.

Capture accepts `tagReferences: ["\"Area.HMI\".Belts[0].Ready"]` to export only
tables containing matching native root tags. Omit it for all tables. Preparation
automatically selects tables for newly introduced references. Member names and
array indices always come from native exports; unresolved members still refuse.

An optional `area` object bundles source review with the screen capture:

```json
{
  "plcPath": "<exact PLC path>",
  "blockFolderPath": "<exact PLC-root user block folder>",
  "typePaths": ["<exact HMI UDT path>"],
  "prototypeScreens": ["<exact existing screen path>"],
  "hmiTagRoots": ["Area.HMI"]
}
```

`areaPreparation.artifact` retains up to 64 area blocks/groups, selected type
exports, declaration/call evidence, exact HMI member paths and a reusable native
control index. Inconsistent/protected blocks are explicit findings. This is a
review bundle: it does not infer parameter indices, manual IDs, signal meaning or
runtime permission from names. Software-unit area folders are not yet supported.

Composition adds these optional fields:

- `layers: [{sourceScreenPath, sourceLayer}]` copies an empty native layer shell,
  including its metadata, into an existing blank screen. Duplicate layers refuse.
- `captions: [{compositionName, culture, text}]` selects one native multilingual
  caption. Plain text and one `body/p` paragraph are supported with formatting
  attributes retained; multi-run/unknown markup refuses.
- `interfaceValues: {propertyName: value}` replaces existing typed constants.
- `eventParameters: [{eventName, functionName, parameterName, value}]` replaces
  an existing typed constant, for example `OpenScreen` / `ScreenNo`. No event or
  script is created/executed.
- `visibility: {sourceScreenPath, sourceItem, tag, rangeStart, rangeEnd}` clones
  a captured visibility animation onto a prototype without an existing one.

Composition returns `previewArtifact` (self-contained HTML), `layoutArtifact`
(JSON) and `layoutWarningCount` beside the import XML. Since 8 December 2026 the XML
is saved unformatted: indentation inside rich text (`<Text><body><p>`) would become
part of the native text. The approximate preview
switches languages and supplied visibility values without connecting to TIA or
executing project scripts. It reports possible text overflow, overlap, missing
translations and operating-permission review. These are advisory; native
faceplate internals, shared templates, graphics and font rendering are not
reproduced. Preview is bounded to 512 items and declares truncation explicitly.

The parser cache holds only hash-revalidated immutable files, returns independent
document copies, and is bounded. Native observations never survive their lease
or a compile/import/save boundary. Every full capture after such a boundary
remains: removing one requires separate native evidence. The admission export
before the checkpoint is deferred to the pre-import capture only as described
under [where a screen change spends its time](#where-a-screen-change-spends-its-time). Per-export,
tag-preflight, checkpoint-save/archive and final-save timings identify the next
measured optimization opportunity.

### Station views from a layout spec

A station (device) view shows the values and states of one device: panels with a
header, rows of a label and one to three output values, status lamps and indicators.
`hmi_classic_screen_compose` builds it from `station`, a layout spec, in the same
read-only call as `components` (8 December 2026). Every item is cloned from a house
prototype on a captured screen and bound to a member of one structured HMI tag, for
example the tag of an instance DB's `HMI` member. The result is the usual XML,
preview and layout findings, and it feeds `change_prepare` kind
`hmi_classic_screen_edit` unchanged. Capture with tags (no `includeTags=false`;
`tagReferences` naming the root is enough): the member paths are checked against the
captured tag exports. A table for a new device can first be created with
[`classic_tag_table_create`](#creating-a-classic-tag-table). Evidence:
[verification record](../verification/classic-station-screen-20261208.md).

```json
{
  "capture": {"path": "<capture receipt>", "sha256": "<sha256>"},
  "screenPath": "<exact path of the blank target screen>",
  "station": {
    "tagRoot": "Pump_B_DB.HMI",
    "culture": "de-DE",
    "namePrefix": "PumpB",
    "prototypes": {
      "panel": {"sourceScreenPath": "<prototype screen>", "sourceItem": "Proto_Panel"},
      "header": {"sourceScreenPath": "<prototype screen>", "sourceItem": "Proto_Header"},
      "headline": {"sourceScreenPath": "<prototype screen>", "sourceItem": "Proto_Headline"},
      "label": {"sourceScreenPath": "<prototype screen>", "sourceItem": "Proto_Label"},
      "field": {"sourceScreenPath": "<prototype screen>", "sourceItem": "Proto_Value"},
      "separator": {"sourceScreenPath": "<prototype screen>", "sourceItem": "Proto_Line"},
      "indicator": {"sourceScreenPath": "<prototype screen>", "sourceItem": "Proto_State"}
    },
    "panels": [
      {"left": 10, "top": 10, "width": 500, "title": "Messwerte", "columns": 3, "rows": [
        {"headers": ["L1", "L2", "L3"]},
        {"label": "Strom", "fields": [
          {"member": "Values.Current[0]", "format": "999.9", "unit": "A"},
          {"member": "Values.Current[1]", "format": "999.9", "unit": "A"},
          {"member": "Values.Current[2]", "format": "999.9", "unit": "A"}]},
        {"label": "Leistung", "fields": [{"member": "Values.Power", "format": "s9999.99", "unit": "kW"}]}]},
      {"left": 520, "top": 10, "width": 490, "title": "Zustand", "rows": [
        {"cells": [{"indicator": {"text": "Läuft", "member": "Status.Running",
                                  "on": {"backColor": "0, 160, 0", "foreColor": "255, 255, 255"}}},
                   {"indicator": {"text": "Störung", "member": "Status.Fault",
                                  "on": {"backColor": "255, 0, 0", "foreColor": "255, 255, 255"}}}]},
        {"note": "Werte der Pumpe B"}]}
    ]
  }
}
```

Fields of `station`:

- `tagRoot`: the exact native name of one HMI tag in the captured tag exports, without
  quotes. A name that is not a plain identifier (letters, digits, underscores), such as
  the dotted `Pump_B_DB.HMI`, is quoted in every member reference:
  `"Pump_B_DB.HMI".Values.Power`. No tag of that name, or more than one, refuses.
- `culture`: the one culture that receives the texts, for example `de-DE`. Every other
  culture of a text is left empty; each prototype text needs exactly one entry for it.
- `namePrefix`: letters, digits and underscores. Items are named
  `<namePrefix>_<role>_<n>`; a name the screen already uses refuses.
- `layer` (optional): the index of an existing screen layer, default 0. A screen
  without layers gets one layer: `Index` 0, empty `Name`, `VisibleES` true.
- `prototypes`: one `{sourceScreenPath, sourceItem, attributes?}` per role that the
  layout uses. `panel` is a rectangle, `header` a button (optional), `headline` and
  `label` text fields, `field` an output IO field (`Mode` `Output`; an input field
  would let operators write the member), `separator` a line, `led` a faceplate
  instance with one text interface property, `indicator` a text field with one range
  appearance animation. `field`, `led` and `indicator` must carry exactly one tag link,
  which takes the member; the other roles must carry none, since it would be copied to
  every item. `attributes` restyles existing scalar attributes of the prototype
  (Booleans are written in lower case); the attributes the layout sets (`ObjectName`,
  `Left`, `Top`, `Width`, `Height`, line end points, `FormatPattern`, `FieldLength`,
  `Mode`) refuse there. Annotated or formatted prototype text refuses.
- `panels`: 1 to 16 panels `{left, top, width, title, rows, height?, columns?,
  fieldWidth?, fieldGap?, labelWidth?, rowHeight?, separators?, cellColumns?}`. A panel
  is the rectangle, the header button and the headline (30 px high, inset 10 px), then
  its rows from top to bottom. Values sit in 1 to 3 right-aligned columns
  (`fieldWidth` default 100, `fieldGap` default 5); a row with fewer values fills the
  rightmost columns. `labelWidth` defaults to the space left of the first column,
  `rowHeight` to 40 and `height` to what the rows need (a smaller height refuses).
  A panel outside the screen refuses.

Each row is one of:

- `{label?, fields: [{member, format, unit?}]}`: a label and one to three output fields.
  `format` is a Classic `FormatPattern` (`9`/`0` digits, optional leading `s` for the
  sign, optional decimals); `FieldLength` is set to its length, sign included. `unit`
  (at most 16 characters) goes into `Unit`; fields are right aligned.
- `{headers: [text, ...]}`: column titles above the value columns, 35 px high.
- `{note: text}`: a full-width text.
- `{cells: [cell or null, ...]}`: up to `cellColumns` (default 2) cells side by side,
  `{led: {text, member}}` or `{indicator: {text, member, on?, off?}}`. An LED keeps
  its prototype's size and gets `text` as plain text. An indicator keeps its first two
  ranges, set to the values 0 (`off`) and 1 (`on`), each with optional
  `{backColor, foreColor}` in canonical RGB such as `255, 0, 0`; further ranges are
  removed. Its font is the prototype's.

A separator line is drawn between two consecutive field or note rows unless
`separators` is false; each line sets `Left`, `Top`, `Width`, `Height` 0 and its
`StartLeft`/`EndLeft`/`StartTop`/`EndTop` together, since an inconsistent line once
terminated TIA. Texts of headlines, labels, headers, notes and indicators are written
as `<Text><body><p>text</p></body></Text>` without whitespace, other cultures as an
empty `<p />`. A member path is dotted segments with optional `[n]` indices, and it
must name a leaf member below the root in the captured export; a structure, an index
outside the exported array or an unknown member refuses. IDs and tab indexes are
renumbered as for cloned components. A view is bounded to 32 rows per panel and
512 items.

The response adds `station`: `itemCount`, `tagRoot`, `rootReference`, `culture`,
`memberReferences` in layout order, and advisory `findings` that do not refuse:
`PanelOverlap`, `LabelOverlapsField`, `PossibleValueOverflow` (digits, sign and unit at
the prototype's font size against the field width) and `LedWiderThanCell`. The
preflight and preview then run as for components.

### Reading tag tables without a screen capture

To see what a few Classic tags are bound to, a screen capture is the wrong tool: it
exports every screen and every tag table. On a field HMI with 139 screens and 38 tag
tables, `hmi_classic_screen_capture includeTags:true` took about 2 minutes and returned
about 92 KB. `hmi_classic_tag_tables` (since 8 December 2026) exports only the tables
you name and no screen. Export stays the route because the public Classic tag exposes
nothing but its name ([G-011](../reference/openness-gaps.md#g-011-read-the-connection-plc-tag-and-data-type-of-a-classic-hmi-tag)).

1. Call it with the exact project and HMI identity from `hmi_inspect section=devices`
   and one of `tableNames` (exact, case-sensitive), `tablePrefix` or `allTables: true`
   (since 15 December 2026; at most 64 tables, above that it refuses with
   `TraversalLimit` and lists every table name, so you can then select). `tagNames` keeps
   only those root tags and lists the ones not found; `maxBytes` bounds the answer.
2. The table names are read before anything is exported. An unknown name, or a
   prefix that matches nothing, refuses with `ObjectNotFound` and lists the available
   names; `differOnlyInCase` is a hint, never a match.
3. Per table you get its export artifact and, per tag, `connection`, `plcTag`,
   `dataType`, `hmiDataType`, `acquisitionCycle`, `acquisitionMode`, `accessMode` and
   `logicalAddress` where the export has them, and `members`: the flattened member
   paths of a structured or array tag, spelled as the tag-reference check spells them.
   Members have no data type of their own in the export. When the answer is cut,
   `detailArtifact` has every row.

Nothing is compiled, saved or changed, and no exclusive access is taken. The
artifacts have the shape of a capture's `tagArtifacts`, and an unchanged table gives
the same `contentSha256` in both. `tagCoverage` lists only the tables read and no
capture receipt is written: screen composition and `hmi_classic_tag_references` still
work from a capture, and the reference report still needs one with every table, so a
partial read is never taken for complete evidence.

On 8 December 2026, on an owned RT Advanced fixture (four screens, two tag tables, one
with a tag bound to an instance of a PLC UDT), reading both tables took 0.55 to 0.59 s
against 1.46 to 1.57 s for the full capture in the same TIA, about 2.7 times less. Of
the worker's 0.52 to 0.56 s, the two exports took 0.15 to 0.17 s and resolving the HMI
the rest; the first call took 0.98 s, 0.80 s of it resolving. The structured tag
returned its connection, PLC tag, data type, acquisition cycle and all five member
paths. Both artifacts had the capture's `contentSha256`, and an unknown or
case-mismatched name refused before any export. TIA's own export gives the members a
name, scaling and start values but no link list, so no data type, connection or PLC
tag of their own. The tag got into the fixture through `hmi_classic_import` with
synthesized members; TIA imported it but added those member attributes, so the change
ended `recovery_required` with `NativePreservationMismatch` and was never saved. Every
read above is of the open, unsaved fixture copy. The fixture is too small for
`maxBytes` to cut anything, so truncation is tested offline only. A capture exports
every screen and table and this tool only the tables named, so the gap should widen on
a large HMI, but RT Comfort/Basic, array tags and large HMIs are not measured yet
([TODO](../TODO.md)).

### Broken tag references and renames

The Classic compiler reports a missing tag as "The tag does not exist" without its
name. `hmi_classic_tag_references` names them, offline, from one capture:

1. Call `hmi_classic_screen_capture` with `includeTemplates: true` and without
   `includeTags: false` or `tagReferences`: the report needs every tag table.
   The capture already holds regular screens, templates and pop-ups;
   `includeTemplates` also exports the slide-ins into `templates`. They stay
   outside `contentHash`, which keeps authorizing `hmi_classic_screen_edit`.
2. Call `hmi_classic_tag_references` with `mode: "report"` and the capture
   receipt. A reference is the `Name` of a `LinkList` `Tag` or `Value` open link
   (`TargetID="@OpenLink"`): item properties, animations, faceplate interface
   bindings and function-list parameters. Names under `AttributeList`, such as a
   faceplate interface property name, are never references. A name resolves when
   the exported tag tables contain it as a tag, a structure member
   (`Hmi.Tag.TagStructureMember`), an array member (`Hmi.Tag.TagArrayMember`,
   for example `db0900_HMI.Status.IO.Inputs[6]`) or with a quoted root
   (`"db3100_Infeed.HMI".Status.x`). A `Value` link that names a captured screen,
   template or pop-up counts as resolved; other unresolved `Value`-only names
   carry a note, because a function-list parameter can name a text list, graphic
   list or script. Each unresolved name lists its count, `reason`
   (`UnknownRoot` or `UnknownMember`), every screen, item and link context, and
   candidates: `renumberedSibling` (a resolvable name that differs in exactly one
   number, such as `02_MaFuDrives` and `03_MaFuDrives`) and `identicalMemberPath`
   (the same member path under another root), each `high`, `medium` or
   `ambiguous`. Candidates are never applied. The response carries the first
   `limit` names; `reportArtifact` holds all of them.
3. Review a map of exact names and call `mode: "rename"` with
   `renames: {"oldName": "newName"}`, optionally `screenPaths` and
   `maxScreensPerBatch`. An entry whose new name is not in the tag export is
   refused as a whole. In each regular screen only the `Name` text of matching
   open links changes; a line diff (every changed line equals the original with
   `Name` texts blanked) and a structural comparison of the two documents verify
   that nothing else did, and each screen passes the same preflight as
   preparation. A screen that fails either is listed as `refused`, not batched.
4. The plan returns per-document counts, `remainingOccurrences`, `notFound`,
   the rewritten `xmlArtifact`s and `batches`. Each batch's `payload` is a
   complete `change_prepare` payload of kind `hmi_classic_screen_edit` with the
   capture's `expectedContentHash`. Batches hold at most 8 screens and 3.75 MiB of
   JSON-encoded request: the Host inlines every screen's XML into the bridge
   request, whose JSON escaping turns `<`, `>` and `"` into six bytes each, so the
   4 MiB bridge limit is reached well before 4 MiB of XML.
5. Prepare and apply batch 1 as usual (capture hash, preflight, baseline and final
   compile, verified rollback, journal). Applying it changes the content hash:
   capture and plan again with the same map before the next batch. Renamed screens
   no longer contain the old names and drop out.

Templates and pop-ups are rewritten and batched like regular screens. Slide-ins
are reported as `noApplyRoute`: this kind does not import them, so their
occurrences stay to change by hand.

### Compiler diagnostics and completion

The screen route accepts a completed baseline with existing diagnostics. The
final compile may retain or remove them; a new diagnostic, changed ownership,
increased count, unknown summary or truncated result refuses. Rollback must
restore the **exact** baseline diagnostics, including pre-existing errors.

One exception covers findings an aborted compile never reached. V21 stops an HMI
compile that finds errors (`Compiling aborted (…)`) before some later checks. When the
edit removes the last error, those checks run and report findings that were there all
along. On 10 November 2026 a 3024–3027 batch took 110 errors to 0 and revealed 18
warnings in other screens and project graphics. So when the baseline aborted with
errors and the final compile has no more errors than it, a new **warning** is accepted if
its owner hierarchy names none of the edited screens (until 30 November 2026 only when the
final compile had no errors at all; that day 29 errors to 8 revealed 20 "No graphics list
assigned" warnings in library faceplate types). The warning count may then rise. A rollback
compile may likewise add warnings outside the attempted screens when its errors equal the
baseline's; the rollback is then proven by content and records `rollbackRevealedWarnings`. The change
result lists each accepted warning in `compile.unmaskedWarnings`. A new error, or any
new finding inside an edited screen, still refuses.

A second exception covers a baseline whose listing the compiler cut. V21 stops listing an
HMI compile at 1,000 errors and adds an Information row with the real total, for example
`The number of compiler messages (3345) is greater than the maximum number of messages
that can be displayed (1000).` The listed rows are then a window: a repair reveals rows the
window hid, and a row comparison would call them new. For `hmi_classic_screen_edit` only,
such a target is judged on counts instead: the listed error count must not rise, and the
compiler's total must not rise (while still cut) or the complete after-listing must hold
no more errors and warnings than the baseline total. The result lists each such target in
`compile.cappedVerification` with both totals. This is weaker than the row comparison:
an error introduced in an edited screen cannot be told apart from one the cut listing hid,
so review the edited screens yourself. Tag-table imports and uncut baselines keep the row
comparison, and the rollback still requires the exact baseline rows.
Currently recognized screen completion summaries are the observed English
`Compiling finished (errors: …; warnings: …)` and `Compilation completed: … errors,
… warnings.` shapes; unknown/localized summaries refuse without importing.

The exact observed `Cannot compile. Cannot access the project path.` result can
trigger one compiler retry before any screen import, after a fresh capture
proves the original screen scope unchanged. Both attempts are retained. A second
failure stops with `BaselineCompileUnavailable`; no candidate is replayed.

That result means the compiler could not run. It says nothing about the screens. V21
answers a compile of an HMI without runtime-relevant changes from its last result
(`No HMI runtime-relevant changes have been made … New compilation is not necessary.`).
Such a baseline is a valid diagnostics reference, but it generated nothing, so it does
not show that the compiler can run in this TIA session; the journal records it as
`hmiEvidence.baselineCompileSkippedGeneration: true`. The path failure can therefore
first appear in the compile after the import. On 11 November 2026 it did, and again in
the rollback compile two minutes later; on 30 November 2026 it hit the compile after a
successful 4-screen import. Its cause is not identified and it is not detected before
the import. The compile after the import is therefore retried once, for this exact
result only: a fresh capture must first show every edited screen equal to its candidate
and every other screen, template and pop-up equal to the pre-import capture (otherwise
`PreservationMismatch`). The journal keeps the first attempt as
`hmiEvidence.finalCompileFirstAttempt` and the capture as
`hmiEvidence.finalCompileRetryScope`, adds the stage `hmi_final_compile_retry`, and the
retried result carries `compile.retriedAfterPathFailure: true` with `compile.retryNote`.
The retried compile is judged by the ordinary rules. When it fails the same way, the
change reports `CompileFailed` with `compile.compilerUnavailable: true` and a message
naming the compiler and the retry, and rollback proceeds as described under
[screen failure recovery](#screen-failure-recovery-without-closing-tia). Ordinary
errors, any other compiler text, and the rollback compile are never retried. See the
[11 November record](../verification/classic-screen-compile-path-failure-20261111.md).

For inconsistent PLC source use `change_prepare(kind="plc_compile", payload={},
plcPath="<exact path>")`; for one HMI use `kind="hmi_compile"` and `payload.target`.
These checkpointed compile-only operations report completed diagnostics with
`compilerSucceeded=false` when ordinary errors remain. Their fingerprint covers
compiler identity/project save state, not source preservation. Native exceptions,
incomplete results and infrastructure failures still retain recovery state.

Progress is refreshed after journal state transitions. The nonblocking Host
view overlays a recorded final state from the journal, but continues to return
`outcomeVerified=false` and cannot authorize replay. A recovery in progress is
not reported finished merely because its intermediate state is `recovery_required`.

See the [4 November verification record](../verification/classic-screen-smoothing-20261104.md)
for test coverage and current native qualification limits.

#### What the change result reports about compiles

The summary of every change result (`change_apply`, `change_status`) carries these
report-only fields; none of them changes a verdict:

- `compile.listingCut: true` and `compile.messageTotal` when V21 cut a listing at its display
  maximum, from its `The number of compiler messages (N) is greater than …` row; each
  cut target carries the same pair. `messageTotal` sums the compiler's own total of each
  cut target and the listed errors plus warnings of the others. A caller no longer has to
  open the journal to see that 1,000 listed errors stand for 3,345 messages.
- `compile.cachedAnswer: true` with `compile.cachedAnswerNote` when V21 answered from its
  last compile (`No HMI runtime-relevant changes …`), for example on `hmi_compile`. Such a
  result generated nothing, and its rows may not match a real compile of the same content:
  on 30 November 2026, under a cut listing, a cached baseline listed 1,211 messages and a
  real compile of identical content 1,243. The journal's baseline, final and rollback
  compiles of `hmi_classic_screen_edit` and the admitted HMI kinds carry the same flags;
  the baseline of `hmi_text_list_import` does not, but its `compile.baseline` does.
- `compile.warningsComplete: false` with `compile.warningsNote` on every compile result,
  for every change kind: TIA compiles changes only and the public API has no rebuild-all
  (Openness gap G-012), so the warnings cover only what this compile recompiled, and a
  cached answer recompiled nothing. Zero warnings is not "no warnings"; "Software (rebuild
  all)" in the TIA Portal editor lists them all. See
  [compile verification](engineering-workflows.md#compile-verification).
- `compile.baseline` for HMI change kinds with a compile before the write: its error and
  warning counts, `listingCut`/`messageTotal`, `cachedAnswer` and
  `retriedAfterPathFailure` (the retry before the import). The rows stay in
  `hmiEvidence.baselineCompile`.
- `compile.findingDelta` for the same kinds: the errors and warnings the change removed
  and added, compared like the verification compares them, grouped by owner. The owner is
  the shallowest name in the message's owner hierarchy that is a captured regular screen,
  template or pop-up (or an edited screen); otherwise the shallowest owner below the
  compile root, or `null`. Counts are exact; the worker lists at most 50 owners (largest
  change first) with 10 findings per side, the summary 15 owners with 2 findings per side
  and texts cut at 160 characters (`detail=full` has the worker's list, the journal every
  row). `rowsComparable: false` means a listing was cut, so the rows are windows: an added
  row may be one the baseline window hid. `baselineCachedAnswer: true` names a cached
  baseline. `hmi_compile` has no compile before it and therefore no delta. The owner
  derivation follows the observed trees (screen, then item, then message) and has not been
  checked natively against every owner kind.

## Temporary Classic graphic-list export containment

Classic `GraphicList.Export` is temporarily blocked with `HmiNativeExportBlocked` after
two V21 Update 3 diagnostic reports identified the same `InvalidCastException` in
`HmiOpenLinkService.TryConvertToHmiOpenLink` during a read-only graphic-list export.
The reference conversion attempted to cast `System.String` to `HmiOpenLink`; no
repair or safe list-name discriminator has been natively qualified.

Whole-HMI preservation checks all discovered Classic HMI targets for graphic lists before any
preservation export. A nonempty composition refuses the capture and the change,
including a Unified change in a mixed project. This does not skip lists or accept
partial preservation. Classic graphic-list `hmi_inspect` source exports and the
generic Classic object exporter are blocked too; metadata inspection and Unified
graphic-list exports are unaffected by this particular guard. There is no caller
override. The separate bounded screen workflow never requests graphic-list export.

One exception (9 November 2026): `hmi_classic_import` of a Classic tag table
(`hmiTagTable`, decided from the resolved native object; `classic_xml_import`, and since
8 December 2026 `classic_tag_table_create` with a tag table as target) captures every other
Classic export but leaves graphic lists out under scope policy
`classic-tag-table-import-without-graphic-lists-v1`. Each Classic target records the
excluded graphic-list note next to the standing Classic note. The policy is part of the
content hash, so a hash from this scope does not match a whole-HMI capture. A tag-table
import does not write graphic lists. Their content and references to them are not
verified. Screen imports and every other kind still refuse while lists exist. With
`--enable-fingerprint-reuse` the tag-table import captures only the HMI's tag tables
(`classic-tag-tables-selected-hmi-v1`, see
[tag-table imports with fingerprint reuse on](#classic-tag-table-imports-with-fingerprint-reuse-on)).
Its apply accepts compiler findings that disappear, as the bounded screen edit does:
new tags resolve "tag does not exist" findings in screens that already reference them.
Any new or worsened error or warning still fails the change. Every HMI change kind lists up to 20,000 compiler rows, so a large baseline is compared in full.

Each capture writes `capture-progress.jsonl` beside `manifest.json`. Start records
are flushed before native dispatch; completion records follow successful operations.
A missing completion identifies an operation whose result is not established, not
permission to retry it. The manifest uses project identity cached before capture,
retains the first exception and partial artifact set, and never grants a content
hash after failure. Diagnostic write failures are retained separately where possible.
Preparation refuses a failed capture before further target reads or exports.

The offline regression tests cover refusal before dispatch, loss of the project
getter, diagnostic I/O failures, partial-scope rejection and unchanged successful
hash rules. The compiled-worker metadata guard also rejects any remaining direct
Classic `GraphicList.Export` call without loading Siemens assemblies. These checks
contain the known route; they do not qualify a native fix, prove other exports safe,
or reopen this route. Any native investigation must use an explicitly authorized
disposable fixture or project copy.

On 3 November 2026, two explicitly authorized tests on a disposable project copy
reproduced the same Siemens invalid cast using a standalone Openness program,
without the MCP Host or worker: `WithUserInterface` with `ExportOptions.None`, and
`WithoutUserInterface` with `ExportOptions.WithDefaults`. Both terminated only the
test TIA instance. Both diagnostic reports recorded read-only export and
`IsModified=False`. Excluding defaults and running headless are therefore **not
qualified remedies**. These tests did not exercise screen import. The separate bounded screen workflow
now has local native import, compile, save/reopen and authenticated checkpoint
readback evidence in the verification record linked above.

Offline inspection identifies a plausible converter contract violation: the
installed library converter can return a string for a requested `HmiOpenLink`,
while its caller casts the returned value to that reference type. This explains
the observed exception but does not establish a supported connector workaround,
project corruption, or a particular vendor update as a fix. Siemens binaries and
the active connector installation were not changed. Private project data, crash
archives and vendor implementation excerpts stay in local investigation artifacts.

Classic ordinary screen inspection now uses the six public screen scopes and retains optional `screenRole` metadata (`regular`, `template`, `popup`, `slideIn`, `globalElements`, `overview`). `coverage.screenScopes` distinguishes complete, absent, unavailable and truncated scopes. Explorer nodes remain `hmiScreen`; their exact paths separate roles and folders. Additional Classic roles route details to screen metadata, while regular screens retain the existing item route. Added-role item parsing and ordinary source export remain unsupported/unqualified; these observations confer no mutation authority. See [offline verification](../verification/classic-screen-inventory-20261023.md).

The `hmi_engineering` change kind uses the existing `change_prepare`, `change_apply`, `change_status` and `change_restore` lifecycle. Payloads follow [hmi-engineering.v1.schema.json](../../contracts/hmi-engineering.v1.schema.json). This implementation contains family-specific operation bodies and fail-closed preservation gates. An implemented body is not native qualification or current target availability.

Unified text lists are imported by the separate change kind `hmi_text_list_import`, the first HMI write the closed preservation gate admits in production (31 October 2026; natively qualified on `unified-comfort` and `unified-pc`); see [importing a text-list candidate](../reference/unified-text-list-authoring.md#importing-a-candidate-into-a-project).

Several `hmi_engineering` operations have their own change kinds, which take the same payload and fix its family and operation; a mismatch refuses with `InvalidRequest`. Each passed native qualification and production admits it on these profiles ([1 November](../verification/hmi-gate-route-20261101.md), [2 November](../verification/hmi-unified-authoring-20261102.md)):

- `hmi_classic_import`: Classic `classic_xml_import` of a screen or tag table, and the screen `BackColor` `scalar_property_set`, on `classic-comfort`, `classic-rt-advanced` and `classic-basic` (the last two since 2 November, qualified on seeded fixtures without a start screen). Templates, popups, slide-ins, global elements, overview, scripts, lists, cycles and connections stay refused. `classic_tag_table_create` (8 December 2026, [creating a Classic tag table](#creating-a-classic-tag-table)) is admitted on `classic-rt-advanced` only; on `classic-comfort` and `classic-basic` it opens only on a qualification Host for that profile. `classic_tag_add` (15 December 2026, [adding one PLC tag](#adding-one-plc-tag-classic_tag_add)) is admitted on `classic-rt-advanced` only, without a native run of its own: it writes through the `classic_xml_import` route of the table.
- `hmi_external_tag_create`: Unified `external_tag_create` on `unified-comfort` and `unified-pc`.
- `hmi_screen_create`: Unified `screen_create` and `item_create` on `unified-comfort` and `unified-pc` (2 November 2026). Preservation lets only the created node's own typed subtree appear.
- `hmi_dynamization_create`: Unified `dynamization_set` (one new tag dynamization of `ProcessValue`, or `Visible`/`Enabled` by a Bool tag) on `unified-comfort` and `unified-pc` (2 November 2026). A PLC-backed tag needs its proven owner and declaration; a tag without PLC tag, address and a connection of its HMI is internal. Only the dynamization's typed node may appear; the item's node and every other node stay identical.
- `hmi_event_handler_create`: Unified `event_handler_set` (one new script handler of a screen or item, for an event without a handler) on `unified-comfort` and `unified-pc` (2 November 2026). The script is stored with CRLF line ends, the form V21 keeps, and never executed; only the handler's typed node may appear.

Every other profile, operation and Classic object type stays behind the gate; `--hmi-change-qualification <profile>` ([Host options](deployment.md#host-options)) remains for qualification runs and changes no qualified profile's admission. Under kind `hmi_engineering` every operation stays refused. As for the text list, the capture is accepted with exactly the family's standing coverage notes (Classic: one export note per HMI; Unified: the two tag-table and typed-readback notes), and a capture failure, any other note or an HMI of the other family refuses. Apply compiles the HMI after the checkpoint and captures the compiled state (stage `hmi_baseline_compiled`), journals `hmi_native_write_started` before the write, and compares preservation with the compiled capture. The compiler's errors and warnings must stay as the baseline compile found them; `hmi_engineering` keeps requiring a successful compile. Native qualification ran through `scripts/qualify_hmi_gate_route.py` and the `ci-*`/`et-*` scenarios of `scripts/qualify_interruption.py` (`local.hmi.classic-import.route.20261101`, `local.hmi.classic-import.interruption.20261101`, `local.hmi.external-tag.route.20261101`, `local.hmi.external-tag.interruption.20261101`). WinCC RT Professional is not exposed by V21 Openness ([record](../verification/hmi-rt-professional-20261025.md)).

## Implemented candidates

| Family | Operation | Native implementation and boundary |
| --- | --- | --- |
| Classic | `scalar_property_set` | Exact standalone screen `BackColor`, canonical decimal RGB such as `224, 240, 255`. Export the whole screen, patch its exact export-local root/property, import through its original typed screen composition, then re-export and compare all content. Native library type instances are rejected: Classic screen XML alone cannot preserve their library identity. Rename is deliberately outside this scalar allowlist. Change kind `hmi_classic_import` carries this operation on `classic-comfort` (production since 1 November). |
| Classic | `classic_xml_import` | `xml` is a complete native export of exactly the target object: one UTF-8 `Hmi.*` root of the same native type and exported `Name`, no DTD. Targets: screens, templates, popups, slide-ins, global elements and overview (`hmiScreen`), tag tables (`hmiTagTable`), text/graphic lists (`hmiResource`), VB scripts (`hmiScript`), connections (`hmiConnection`) and cycles. Cycles have no inspection kind: address them as `hmiCycle` with objectPath `<hmiPath>/cycles/<escaped name>`, their preservation-manifest key. Prepare retains the current export as backup. Apply imports with `ImportOptions.Override` through the owning composition (`ScreenComposition`, `ScreenTemplateComposition`, `ScreenPopupComposition`, `ScreenSlideinComposition`, `HmiTarget.ImportScreenGlobalElements`/`ImportScreenOverview`, `TagTableComposition`, `TextListComposition`, `GraphicListComposition`, `VBScriptComposition`, `CycleComposition`, `ConnectionComposition`), re-finds the same identity and requires its re-export to equal the supplied document apart from `DocumentInfo`, export-local object IDs and formatting (the PLC import readback rule; IDs are serialization numbers of one export). The whole-HMI preservation check then requires every other export to be unchanged apart from `DocumentInfo/Created`. Library-linked screens and VB scripts are refused. Under `hmi_engineering` the operation is refused for every profile; change kind `hmi_classic_import` admits screens and tag tables on `classic-comfort` (production since 1 November). |
| Classic | `classic_tag_table_create` | Target an existing Classic tag table (`hmiTagTable`); `xml` is one complete `Hmi.Tag.TagTable` export document of a new table, for example a renamed copy of an existing table's export. V21 `TagTableComposition` has `Import(FileInfo, ImportOptions)`, `CreateFrom(MasterCopy)` and `Find(String)` but no `Create(string)`, so the body imports the document with `ImportOptions.None` into the target table's folder. A table or tag name the HMI already uses refuses, ignoring case. Only change kind `hmi_classic_import` carries it; see [creating a Classic tag table](#creating-a-classic-tag-table). |
| Classic | `classic_tag_add` | Target an existing Classic tag table (`hmiTagTable`); `name`, `plcTag` (a data block member path), `connection` and `acquisitionCycle`. The worker builds the table's import document from its export and a captured tag of the same PLC data type; see [adding one PLC tag](#adding-one-plc-tag-classic_tag_add). |
| Classic | Other operation kinds | Explicit unsupported outcome. Typed screen-item and primitive tag creation APIs are absent from the inspected Classic V21 surface; separate preserving XML adapters and dependency qualification remain necessary. |
| Unified | `scalar_property_set`, `item_properties_set` | Exact native item `Enabled`, `Visible`, and bounded `TabIndex`, using native current types and precise readback. |
| Unified | `tag_create` | Exact native tag table; primitive internal tags only; reject duplicate HMI namespace names and verify name/type and absent external connection/PLC tag. |
| Unified | `external_tag_create` | Exact native tag table, exact same-HMI `hmiConnection`, and either an exact root PLC `tag` identity or an exact root global DB identity (`kind: "block"`) with an unquoted `memberPath` such as `["Motor", "Speed"]`. Prepare proves the PLC owner from native `CommunicationManagement` endpoints, plus the exact scalar type; DB members are read from the DB's native export and must be unique with no array on the path. Apply sets `Connection` then `PlcTag` (`DB.Member` spelling), and never writes the natively derived DataType/PlcName. Readback must show `SymbolicAccess`. Arrays, quoted names, whole UDT values, instance/array DBs and software-unit declarations are not mapped. Change kind `hmi_external_tag_create` carries this operation on `unified-comfort` and `unified-pc` (production since 1 November). [Verification](../verification/hmi-external-tag-create-20261026.md) (prepare-only, root tags). |
| Unified | `connection_create` | Target the HMI itself (`kind: "hmiDevice"`), `name`. Prepare requires the name to be new and exactly one valid native `CommunicationManagement` HMI endpoint pair with that `LocalConnectionName` and one partner PLC. Apply calls `HmiSoftware.Connections.Create(name)`; `Partner`, `Station` and `Node` are read-only, so readback must show `Partner` equal to the proven PLC name and a nonempty `CommunicationDriver`. Non-integrated driver/address authoring is not offered. |
| Unified | `object_create` | Target the HMI itself, `composition` (`DiscreteAlarms`, `AnalogAlarms`, `DataLogs`, `AlarmLogs`), `name`, optional `properties` from that family's allowlist. Uses the composition's documented `Create(name)` and sets each property through its typed setter with exact readback. |
| Unified | `object_properties_set` | Exact alarm (`hmiAlarm`), data/alarm log or runtime settings (`hmiModelNode` at its `hmi_inspect` `section=model` path, e.g. `<hmiPath>/runtimeSettings`), `properties`. Allowlists: alarms `RaisedStateTag`, `RaisedStateTagBitNumber` (discrete), `TriggerMode` (discrete), `Condition` (analog), `AlarmClass`, `Priority`, `Origin`, `Area`; logs `Settings.LogMaxSize`, `Settings.StorageFolder`; runtime settings `StartScreen`, `ScreenResolution`. `RaisedStateTag`, `AlarmClass` and `StartScreen` must name an existing tag, alarm class or top-level screen of the same HMI. Text/graphic lists and script modules have no V21 `Create` or writable typed property and are not offered. |
| Unified | `screen_create` | Target the HMI itself (`kind: "hmiDevice"`), new `name`, `properties` with exactly `Width` and `Height`. The size must equal that of an existing top-level screen of the same HMI; no device-resolution table is guessed. Apply calls `HmiSoftware.Screens.Create(name)` and sets both typed setters with exact readback. Screen groups are not searched or targeted. |
| Unified | `item_create` | Exact `hmiScreen`, new `name`, `itemType` (`HmiRectangle`, `HmiText`, `HmiButton`, `HmiIOField`, `HmiBar`, `HmiGauge`, `HmiSlider`, `HmiToggleSwitch`) and a `placement` rectangle wholly within the screen. Apply calls `ScreenItems.Create<T>(name)` and sets `Left`/`Top`/`Width`/`Height` with exact readback. Other item types, faceplates and styling are not offered. |
| Unified | `dynamization_set` | Exact `hmiScreenItem`, one `bindings` entry: `property` (`ProcessValue`, or `Visible`/`Enabled` with a `Bool` tag), exact same-HMI `tagIdentity`, `dataType`. Create-only: refused when the property already has a dynamization. Apply calls `Dynamizations.Create<TagDynamization>(property)`, sets `Tag`, and requires readback of the property, type `Tag`, the tag name and no indirect addressing. PLC-backed tags need the same proven owner and declaration as faceplate bindings. Script, resource-list, flashing and expression dynamizations are not offered. |
| Unified | `event_handler_set` | Exact `hmiScreen` or `hmiScreenItem`, `eventType` (a member of that object's native event enum, such as `Tapped` or `Loaded`) and `script`. Create-only: refused when the event already has a handler. V21 has no system-function list for Unified handlers, so `script` is untrusted raw JavaScript: at most 16384 characters, no control characters except tab/CR/LF, stored verbatim as `Script.ScriptCode` with exact readback. The bridge never executes, evaluates or syntax-checks it. Property-event handlers and custom web/widget container events are not offered. |
| Unified | `item_place` | Existing top-level faceplate container, explicit integer rectangle wholly within its native screen; exact rectangle readback. Nested coordinate systems and faceplate type lifecycle require separate qualification. |
| Unified | `existing_binding_set`, `explicit_binding_set` | Existing faceplate interface and exact same-HMI tag identity; native interface existence, existing-value guard, tag type and ownership checks. A PLC-backed tag (nonempty `Connection`/`PlcTag`) is bound only when the bridge proves its connection's single native endpoint owner, `SymbolicAccess`, and the exact root tag or global DB member declaration and type; every other nonempty connection stays blocked. Caller assertions and matching names never authorize binding. |

### Creating a Classic tag table

`hmi_classic_import` operation `classic_tag_table_create` (8 December 2026) adds one new
Classic tag table, for example the table of a new device that is a copy of an existing
station's table with its root tag renamed and linked to the new instance DB:

```json
{
  "schemaVersion": 1,
  "operation": "classic_tag_table_create",
  "target": {"family": "classic", "kind": "hmiTagTable", "projectCopyId": "<from hmi_inspect>", "sessionGeneration": "<from hmi_inspect>",
             "hmiPath": "<hmiPath>", "objectPath": "<hmiPath>/tagTables/Pump_A"},
  "expectedContentHash": "<hmi_content_fingerprint contentHash, kind hmi_classic_import, operation classic_tag_table_create>",
  "xml": "<the complete Hmi.Tag.TagTable export of the new table Pump_B>"
}
```

- `target` is the exact identity of an existing Classic tag table; the new table is
  created beside it, in the same folder (the root tag folder or a user folder).
  `xmlRef` may replace `xml`, as [below](#large-classic-exports-by-reference).
- `xml` is one complete `Hmi.Tag.TagTable` export document: one table with a plain
  `Name` and at most 4096 tags with unique names. Other fields such as `name` refuse.
- V21 `TagTableComposition` has `Import(FileInfo, ImportOptions)`,
  `CreateFrom(MasterCopy)` and `Find(String)` and no `Create(string)` (checked in the
  installed public assembly metadata). This is a route the project had not implemented,
  not an Openness gap.
- Prepare refuses with `HmiNameConflict` when the HMI already has a table or a tag of a
  name in the document, compared ignoring case, and with `XmlScopeMismatch` when the
  document is not one tag table or the target identity does not name the resolved
  table. Apply checks the names again, imports with `ImportOptions.None` through the
  folder's `TagTableComposition.Import`, re-finds the table by name and requires its
  re-export to equal the document apart from `DocumentInfo`, export-local IDs and
  formatting, as for `classic_xml_import`.
- Capture, checkpoint, compile, save and recovery are those of a tag-table
  `classic_xml_import`, including the capture policy without graphic lists. The
  preservation comparison allows exactly one new export, the created table's, and
  every other export must stay identical.
- Admission: production on `classic-rt-advanced`; on `classic-comfort` and
  `classic-basic` only on a qualification Host for that profile. Evidence:
  [verification record](../verification/classic-station-screen-20261208.md).

### Adding one PLC tag (classic_tag_add)

`hmi_classic_import` operation `classic_tag_add` (15 December 2026) adds one PLC-backed
tag to an existing Classic tag table. The caller never writes tag XML, `Length` or
members:

```json
{
  "schemaVersion": 1,
  "operation": "classic_tag_add",
  "target": {"family": "classic", "kind": "hmiTagTable", "projectCopyId": "<from hmi_inspect>", "sessionGeneration": "<from hmi_inspect>",
             "hmiPath": "<hmiPath>", "objectPath": "<hmiPath>/tagTables/Axes"},
  "expectedContentHash": "<hmi_classic_tag_tables contentSha256 of the table, or hmi_content_fingerprint with operation classic_tag_add>",
  "name": "Axis2_Status",
  "plcTag": "Axis2_DB.Status",
  "connection": "HMI_Connection_1",
  "acquisitionCycle": "1 s"
}
```

- `plcTag` is a data block member path spelled as `hmi_classic_tag_tables` reports
  `plcTag`: `DB_Name.Member.Sub`, a quoted block name (`"My.DB".Member`) and one
  `[index]` per segment are accepted. PLC tag-table tags, arrays, anonymous structs
  and strings are refused (`PlcMemberUnsupported`); use `classic_xml_import` for them.
  `change_prepare`'s `plcPath` selects the PLC when the project has several.
- Before anything is imported, prepare refuses:
  - a tag name the HMI already uses, ignoring case (`HmiNameConflict`);
  - an unknown connection or acquisition cycle (`ObjectNotFound`);
  - a member the data block's own SimaticML export does not have (`PlcMemberUnsupported`);
  - a member, one of its ancestors or a member below it (for example a PLC data type
    member) with `ExternalAccessible=false`, "Accessible from HMI/OPC UA" in the
    editor (`PlcMemberNotHmiAccessible`, with the member paths). Allow HMI access in
    the PLC first; that is a PLC change.
- The data type and the member names come from the data block export. `Length`,
  `Coding` and the member tree come from a **reference tag**: a captured PLC-linked,
  symbolic tag of the same `DataType` whose member names equal the PLC member's (a tag
  out of step with its data type would carry a stale `Length`). The target table is
  searched first, then every other table of the capture. Without one, prepare refuses
  with `HmiReferenceTagMissing`; add the first tag of that type with `classic_xml_import`
  and no `Length` (TIA derives it, see [below](#classic-import-readback-and-tag-length)).
- The import document is the table's export plus a clone of the reference tag with
  the requested name, `ControllerTag`, `Connection` and `AcquisitionCycle`, new
  export-local IDs, and without the reference's texts (comment, `TagValue`) and other
  child objects such as logging. The preview's `addedTag` names the reference tag, the
  copied attributes (scaling, limits) and what was left out; review them.
- Apply, readback, compile, save and recovery are those of `classic_xml_import` of the
  table, including the [tag-table recovery](#tag-table-import-recovery-without-closing-tia).
- Admission: production on `classic-rt-advanced`. The write is the `classic_xml_import`
  route of a tag table, qualified on that profile; `classic_tag_add` itself has not had a
  native run on an owned fixture yet ([TODO](../TODO.md)).

### Classic import readback and tag Length

Every Classic import (screen edit, `classic_xml_import`, `classic_tag_table_create`,
`classic_tag_add`, and their rollbacks) re-exports the written object and compares it
with the document as the PLC import does: `DocumentInfo`, export-local IDs and
formatting are ignored. For a tag-table document (`classic_xml_import` of a table,
`classic_tag_table_create`, `classic_tag_add`) two rules apply on both sides before that
comparison; a screen document is compared without them:

- A `MultilingualText` whose texts are all empty counts as absent, and so does an
  `ObjectList` left without elements. V21 adds an empty `TagValue` text (items for each
  project language with empty `Text`) to an imported tag that the document did not
  have (field, 15 December 2026); it carries the same content as none. A text with
  content still has to match.
- A PLC-linked root tag whose document has no `Length` is compared without the
  `Length` TIA wrote: TIA derives it from the PLC data type.

A wrong `Length` must never reach the importer: on 15 December 2026 V21 refused a tag
whose data type has 80 bytes with `Length` 84 ("Cannot set the length ...") and then
TIA Portal ended. So `classic_xml_import` of a tag table and `classic_tag_table_create`
check every PLC-linked tag that is new or whose `DataType` or `Length` differs from the
before-export: its `Length` must equal that of a captured tag of the same `DataType`.
Otherwise prepare refuses with `HmiTagLengthUnproven` and names the captured values.
Omit `Length` instead, or use `classic_tag_add`. `String` and `WString` tags are not
checked, because their `Length` is the declared string size.

### Tag-table import recovery without closing TIA

Before 15 December 2026 a failed tag-table import stayed `recovery_required`, tied to the
TIA process: `change_restore` only retrieved the archive into a worker-owned copy, and
`project_save` refuses a user-owned TIA, so the user had to save by hand and restart TIA.
A tag-table import (`classic_xml_import` or `classic_tag_add` of a table,
`classic_tag_table_create`) now recovers in the open project, attached or owned:

- **In the failed apply**, still under its exclusive access, the worker captures the tag
  tables. Equal to the before capture (the compiled pre-import capture when there is
  one): the change ends `not_applied` (stage `hmi_failure_before_import_verified`).
  When only the target table differs (or only the created table appeared), the target
  is imported again from its retained before export (a created table is deleted), read
  back, all tables are captured and must equal the before capture, the project is saved
  and the change ends `rolled_back` (stages `hmi_rollback_imported`,
  `hmi_rollback_saved`, `hmi_rollback_verified`). The rollback does not compile; the
  content comparison is its proof. Anything else, or any failure, stays
  `recovery_required` with `recoveryFailure`.
- **Later, `change_restore`** on a `recovery_required` tag-table import first rechecks
  in place, also in an attached user-owned TIA, without importing or saving:
  - all tables equal to the before capture: `not_applied` (readback
    `hmi-recheck-unchanged`, stage `hmi_import_recheck_unchanged`); the project is
    released;
  - only the target differs and equals the prepared document under the readback rules
    above, every other table unchanged: `applied` (readback `hmi-recheck-intended`,
    stage `hmi_import_recheck_intended_verified`). The edit is in the open project but
    neither compiled nor saved by the change; save it with the next change's checkpoint
    or by hand.
  - anything else: a `hmi-recheck-unverified` readback; an attached instance gets
    `RecoveryRequired`, a worker-owned one goes on to the archive retrieval. Import the
    retained before export by hand and call `change_restore` again.

  The admission of this recheck reads no fingerprint and plans no retrieval (resource
  effect `refusedImportReadback`), as for a refused block import ([block import content readback](engineering-workflows.md#block-import-content-readback)).

### Large Classic exports by reference

A native Classic export is often too large to send inline; a tag table with structured tags can exceed several hundred KB. `hmi_classic_import` and `hmi_classic_screen_edit` accept `xmlRef` instead of `xml` for `classic_xml_import`, and `hmi_classic_import` also for `classic_tag_table_create`:

- a committed upload, `upload:<id>` from `artifact_upload_begin`/`chunk`/`commit`, or
- a file below the Host artifact directory, relative to it or absolute, such as a `hmi_classic_screen_capture` export you edited.

The Host reads at most 2 MiB of UTF-8 text, inlines it as `xml` and records `inputReference` with the reference, byte count and SHA-256. The preview hash covers the inlined text as it does inline `xml`. `xml`, `xmlArtifact` and `xmlRef` are mutually exclusive. Since 15 December 2026 `xmlRef` also takes `{path, sha256, bytes?}`, the shape of `xmlArtifact` and of artifact results, and is refused with `ArtifactChanged` unless the file still has that hash; and each `additionalScreens` member takes `xmlRef` in either shape too, besides `xml` or `xmlArtifact`. A path outside the artifact directory refuses with `ArtifactPathDenied`, whose message names the directory. The same mechanism serves `source_upsert` and `block_import_xml` ([large inputs](engineering-workflows.md#large-inputs-and-summary-results)).

No request field can override native qualification or preservation availability. Unknown fields, mixed operation payloads, client qualification flags, stale identities, metadata hashes and incomplete required scope are rejected. Basic, Comfort, RT Advanced, RT Professional, Unified Comfort and Unified PC remain separate profiles; no support is inherited merely from shared API types. Diagnostics retain observed profile, catalog identifier, runtime version and native assembly identity where available.

## Preservation

Classic capture exports every exposed screen, template, popup, slide-in, global element, overview, tag table, connection, cycle, script and text/graphic list through public APIs. Slide-ins have no name and are keyed by `SlideinType`, as in inspection paths. Folder traversal, file count and bytes are bounded. Capture spans all discovered HMI targets, so another HMI with repeated member names is a separate preservation identity. Native failures retain partial artifacts, exact failure information and an incomplete/failed manifest; they never become a complete content fingerprint. Scripts are exported as content and never executed.

The native-export budget is 2048 files, 64 MiB per file and 512 MiB in total across
the project. The XML parser uses the same 64 MiB document bound. This accommodates
the independently observed 49.79 MiB tag-table export; exceeding a bound still
refuses the entire preservation scope. These capacity changes do not repair the
graphic-list export failure or qualify a screen-editing workflow.

Raw SHA-256 is retained for every export. The sole current Classic content normalization of the whole-HMI comparison changes `/Document/DocumentInfo/Created`, with its observed scalar timestamp shape, to a fixed export-time marker. Only the `classic_xml_import` target's own readback uses the broader import rule above. Unchanged V21 Update 2 native exports before repeated read and fresh reopen established that this field is export metadata. No GUIDs, IDs, unknown nodes, events, bindings, translations, library version references, resource content, whitespace or product metadata are removed. Nested `Created` fields remain content. Pure negative tests enforce these boundaries. An unexpected native normalization fails preservation.

Unified tag tables use documented native composition export. Installed V21 metadata exposes no `HmiScreen.Export`. The Unified manifest therefore also records a SHA-256 for every node of the typed object-model walk that `hmi_inspect` `section=model` uses. The keys are the node's inspection path, and each target's `typed-model.json` is retained. The walk covers screens, items, dynamizations, events with hashed script code, parts, translations, tags, alarms, logs, audit trails, runtime settings, groups, lists and script modules. It is bounded to 45000 nodes and 64 MiB; a truncated walk fails the capture. The existing preservation rules decide what may differ:

- `tag_create` and `external_tag_create` (also under `hmi_external_tag_create`): only the target table's export files and the created tag's own node subtree.
- Classic `scalar_property_set` and `classic_xml_import` (also under `hmi_classic_import`): only the target object's own export; every other export and the artifact set must stay identical.
- Classic `classic_tag_table_create` (under `hmi_classic_import`): exactly one new export, the created table's, beside the target table; every other export must stay identical.
- Classic `classic_tag_add` (under `hmi_classic_import`): only the target table's export, as for `classic_xml_import` of that table.
- `connection_create` and `object_create`: only the created object's own new node subtree (for example `<hmiPath>/connections/<name>`).
- `screen_create`, `item_create`, `dynamization_set` and `event_handler_set`: only the created node's own subtree: `<hmiPath>/screens/<name>`, `<screen>/items/<name>`, `<item>/dynamizations/<property>` or `<owner>/eventHandlers/<eventType>`. The owning screen or item node must stay identical.
- `object_properties_set`: only the target node; parts such as log `Settings` are part of that node's readback.
- Item property and placement operations: only the target item's node.
- Binding operations: the target item and its bound `interface` entries.

Every other node and export must be identical. Typed readback cannot observe payloads without a public getter, and failed getters are listed as missing coverage. The manifest therefore stays incomplete and these mutations remain unavailable under `hmi_engineering` until exact-profile native fixtures qualify the coverage; the three separate kinds accept exactly the standing notes instead. This readback is compiled against the V21 PublicAPI only and is not natively qualified.

The Classic HmiTarget surface has no public alarm composition. Full resource and dependency coverage and operation-specific stable exports must still be established before claiming a complete affected preservation scope. An archive is a recovery artifact, not proof that all unrelated native content was compared.

## Change lifecycle and recovery

Preparation validates the exact project/session/HMI/object identity, immutable expected native-content fingerprint, operation shape, dependencies and typed destination, then retains the before exports and intended full-document/scalar effect. It does not obtain write eligibility from explorer metadata. Apply requires `checkpointSave=true`, `compile=true` and `save=true`; the existing lifecycle revalidates target fingerprints and prepared file hashes, durably records the idempotency key, saves current edits and creates a hashed recovery archive before dispatching one mutation.

After native mutation, precise readback, the affected HMI compiler, unrelated-content comparison and save are required. State and artifacts flow through the existing journal. Native failures retain the changed project and archive in `recovery_required` unless the bounded Classic screen recovery or the [tag-table recovery](#tag-table-import-recovery-without-closing-tia) above verifies an in-place restoration; a worker interruption has an unknown outcome and is never automatically replayed. General archive recovery retrieves the archive into a new owned location and compares complete recovered HMI content with its recorded baseline before reporting HMI equality. Native qualification must separately prove save/fresh-reopen, recovery/fresh-reopen and visual behavior.

## Library handoff

[hmi-library-handoff.v1.schema.json](../../contracts/hmi-library-handoff.v1.schema.json) is the explicit boundary. The library subsystem supplies an already-resolved source type/version, family, library revision and complete dependency closure. The HMI adapter validates the exact destination, placement, interface/tag mapping and preservation requirements. When a resolved native version is supplied by the library executor, the guard compares its actual type/version GUIDs with the handoff. A handoff remains a prerequisite and cannot override unavailable preservation. Type lifecycle, transfer, release, publication and updates remain in the library subsystem and execute in its existing resource-aware change.

## Validation and acceptance

Operation-specific `requiredGates` also include a clean baseline HMI compile, stale target/dependency rejection, idempotent apply and interrupted-write recovery. Scalar and item updates require exact property deltas; tag creation requires namespace uniqueness and internal-tag isolation; placement requires screen bounds and preserved faceplate identity; bindings require exact typed ownership and either the existing-value guard or dependency closure. Reporting these prerequisites does not qualify or enable any operation.

The scalar patch and sole timestamp normalization accept a single plain XML text node with no attributes. Comments, processing instructions and CDATA inside those fields are rejected because replacing the value would erase unqualified native payload. Such nodes elsewhere remain significant content.

Run `dotnet run --project tests/TiaMcp.Hmi.Engineering.Tests/TiaMcp.Hmi.Engineering.Tests.csproj` for the Siemens-independent request, ownership, strict XML patch/preservation and negative normalization suite. These tests do not qualify native engineering. Native acceptance records belong to `artifacts/hmi-native-*` and the HMI qualification report, with exact binary, catalog/runtime and input/output hashes.

Open engineering gates remain operation-specific: complete preservation/dependency scope, exact scalar or binding effect, all unrelated content, native compilation, save/reopen, archive retrieval equality, representative visual inspection, stale-target behavior and interrupted-write recovery. The capability result continues to publish `engineeringVerified`, `preservationVerified`, `persistenceVerified`, `recoveryVerified` and `runtimeVerified` separately. Missing or blocked evidence is never a passing gate.
