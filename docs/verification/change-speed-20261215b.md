# Change speed, second pass (15 December 2026)

The [first pass](change-speed-20261215.md) left fixed costs in every change on a large TIA V21 field
project (Host flags `--enable-fingerprint-reuse --enable-session-archive`, attached UI instance). This
pass removes four of them, so that a typical offline fix batch (a few PLC blocks, a few Classic
screens and tag tables) gets closer to 5–10 minutes.

The "before" figures come from the field change journals (`phaseTimings`). The "after" figures are
projected from the same journals. None of the changes has run natively yet. Offline tests check them,
and the worker builds against the installed V21 API.

| Item | Before (field journal) | After (projected) |
|------|------------------------|-------------------|
| 1. Screen edit, captures during apply | `capture-pre-import` 34.4 s, `capture-after` 34.4 s (140 artifacts, median export 178 ms) | about 1–3 s each for a 4-screen edit: only the edited screens and the objects that name them are exported |
| 2. HMI checkpoint archive | 22–24 s and about 100 MB per `hmi_classic_import` / `hmi_classic_screen_edit` (`basis: kindNeedsOwnArchive`) | 0 s after the first HMI change of the same scope in a session archive chain |
| 3a. PLC prepare fingerprint | 31.4 s whenever a `block_read` or `block_interface` ran between two imports | about 0 s: these reads keep the kept project read |
| 3b. PLC after-fingerprint | 31.3 s (496 blocks with native fingerprints) | the metadata walk plus native fingerprints for the targets and the changed blocks only; the split is not measured yet (`nativeFingerprintMilliseconds` now reports it) |
| 4. Small API fixes | `block_interface` returned 190 KB for one member of a large global DB | the `memberPath` filter returns that member only |

Per change, items 1 and 2 take about 90 s off a screen edit (24 + 33 + 33 s) and about 23 s off a
tag-table import. Item 3a takes about 31 s off each PLC block change that follows a block read.
Item 3b saves at most the native fingerprint time of the unchanged blocks, which is most of its 31 s
if those native calls dominate the walk. For a batch of four block imports with reads in between,
two 4-screen edits and two tag-table imports, the projected saving is about 6–8 minutes.

## 1. Assembled screen capture

The field journal of one 4-screen edit shows the apply exporting
all 140 Classic screens, templates and pop-ups twice: before the import (`capture-pre-import`) and
after it (`capture-after`). No other object named the four screens.

With fingerprint reuse on, the apply now exports only these objects at those two stages:

- the edited screens;
- every object whose export in the reference capture names an edited screen (as an element text or
  a quoted attribute value).

Every other artifact is copied from the reference capture: the pre-import capture for the after
stage, the prepare capture for the pre-import stage. The manifest keeps the full artifact set, the
same scope policy and the same hash rule, so every comparison and the gate are unchanged.
`manifest.assembled` lists what was exported and what was carried over, and `hmiEvidence.captureScope`
lists the objects and why each one was chosen.

**Coverage change.** A change to an object which neither is an edited screen nor names one goes
unseen at these two stages. That includes a baseline compile that changes such an object, which the
pre-import capture used to detect (`baselineCompileChangedCapture` was false in 13 of 13 field
journals). The reduction carries across a chain: the next preparation copies the kept "after"
capture, which is now assembled, so such an object is exported again only by a capture that is not
copied (after a save state change, a drop of the kept capture or a worker restart). The failure,
rollback, retry, recovery and reconcile captures still export everything; a missed drift makes
their comparison refuse, so it fails closed.

## 2. Session archive for HMI changes

`hmi_classic_screen_edit` and `hmi_classic_import` now reuse the session archive under the rules the
PLC kinds already follow: the project must be in the saved state the archive was taken from, or in
the saved state a change of this Host left. Two more conditions apply:

- **Selected-HMI scope.** Only a screen edit under the screen policy, or a tag-table import under the
  tag-table policy, qualifies.
- **First scope per HMI.** The first HMI change on an HMI in the chain fixes its kind and policy. A
  change with another kind or policy on that HMI takes its own archive
  (`otherHmiScopeOnArchive`). A change without an HMI path or content hash also takes its own archive
  (`hmiScopeUnknown`).

The in-place rollback evidence stays small and separate: the before-exports in the change
directory. Recovery from the archive compares with the content hash of the first change in the
chain (`checkpointArchive.hmiRecoveryReference`), because a restore returns the HMI to that state. A
Classic screen recovery finds a reused archive in the directory of the change that created it.

**Coverage change.** Restoring a reused archive also rolls back the later changes in the chain, as
for PLC changes (`alsoRollsBack`).

## 3. PLC fingerprints

**Reads keep the kept read.** A small set of reads now leave the kept project read in place:
`block_read`, `block_interface`, `xref_query`, `software_inspect`, `tag_table_read`, `type_read`,
the HMI inspection tools, and the other reads listed in
[engineering workflows](../guides/engineering-workflows.md#fingerprint-reuse-between-changes).
Every other operation still drops it.

Before, a block export between two imports forced the next prepare to read the whole PLC again
(31.4 s). These reads use no save, compile or write, so the save-state key still describes the
project.

**Incremental after-fingerprint.** For the standard PLC block kinds, the outcome read takes a
block's native fingerprints from the read the apply was admitted with. Three conditions apply:

- the block is not a target;
- its metadata is unchanged (name, path, number, language, modification time, protection,
  consistency and system-group provenance);
- its admitted read used native fingerprints or the no-provider metadata mode.

Targets, new blocks and changed blocks are read natively. The fingerprint value is the one a full
read gives when those assumptions hold. A drift the metadata does not show would surface as
`StaleRevision` at the next full read, so it fails closed. F-blocks and tag-table imports read in
full as before.

## 4. Small API fixes

- **`block_interface` `memberPath`.** Takes dot-separated member names, compared without case, with
  array indices ignored. It keeps that member with its subtree and its ancestors, reports
  `memberFilter`, and bounds the kept rows by `maxItems`. The export is still parsed whole and
  retained.
- **`xmlRef` shape.** `xmlRef` takes a string or `{path, sha256, bytes?}`, the shape artifact
  results and `xmlArtifact` use. The object form is refused with `ArtifactChanged` unless the file
  still has that hash. `hmi_classic_screen_edit` takes `xmlRef` in each `additionalScreens` member
  too. `ArtifactPathDenied` names the artifact directory and the upload alternative. A screen
  artifact outside it now refuses with that code instead of `HmiCandidateUnavailable`.
- **`hmi_classic_tag_tables` `allTables: true`.** Selects every table, up to 64. Above that, the
  `TraversalLimit` refusal lists every table name.

## Checks

- `dotnet build TiaMcp.slnx -c Release`: no errors.
- TiaMcp.Tests 481/481, TiaMcp.Hmi.Engineering.Tests 168/168, TiaMcp.Inventory.Tests passed.
- `scripts/test_hmi_classic_screen_host.py` (47 checks), the MCP surface check against
  `contracts/mcp-surface.v1.json` (333 checks), and `scripts/test_contracts.py` passed.
- `change_kinds --check`, `error_registry --check` and `tool_reference --check` passed.

Still open: a native run on an owned fixture (see [TODO](../TODO.md#change-speed-on-a-large-project-15-december)).
