# Routines: ordered change steps with one save

A routine is a JSON file that lists change steps of different kinds in a fixed order. The routine runner prepares and applies each step through the normal
[`change_prepare` / `change_apply`](engineering-workflows.md#prepare-apply-inspect) path, with a preview, a checkpoint, and an idempotency key for each step. It then saves the project once at the end.

There are two ways to run a routine:

- `TiaMcp.Host.exe --routine <file>` from a shell or a scheduler;
- the MCP tool `routine_run`, for clients that cannot start a process.

Both entries use the same Core executor (`RoutineExecutor`) and return the same summary.

The runner only orchestrates. It adds no change kind and no worker capability, and no step can get past a gate:

- safety payloads still need `--enable-safety-changes` and `safetyAcknowledged`;
- online access to real PLCs (`plc_physical_*`) is no change kind, so no step reaches it, and the Host refuses those
  operations without `--physical-plc-online` for the routine verb as for the MCP server.

A composite kind is one step. For example, [`drive_copy_with_technology_objects`](drives.md#copy-a-drive-with-its-technology-objects-drive_copy_with_technology_objects) copies a drive with its technology objects and rebinds their connections under its own single checkpoint, whereas a routine of `hardware_copy_device`, `to_copy` and `to_connect` steps would need the copies' paths before they exist and takes one checkpoint per step.

## The routine file

The contract is [`contracts/routine.v1.schema.json`](../../contracts/routine.v1.schema.json), served as the MCP resource `tia://contracts/routine.v1.schema.json`. An example:

```json
{
  "schemaVersion": 1,
  "name": "nightly-drive-refresh",
  "project": { "projectName": "Plant", "plcPath": "PLC_1" },
  "save": "once",
  "continueOnFailure": false,
  "steps": [
    { "id": "table", "kind": "tag_table_create", "payload": { "tagTableName": "Drives" } },
    { "id": "ready", "kind": "tag_create", "payload": { "tagTableName": "Drives", "name": "DriveReady", "dataTypeName": "Bool", "logicalAddress": "%M10.0" } },
    { "id": "ramp", "kind": "drive_parameter_set", "continueOnFailure": true, "note": "Ramp-up time",
      "payload": { "hardwarePath": "...", "driveObjectNumber": 2, "parameters": [{ "name": "p1120[0]", "expected": { "kind": "scalar", "text": "10" }, "value": 12.5 }] } }
  ]
}
```

| Member | Meaning |
| --- | --- |
| `schemaVersion` | Always `1` |
| `name` | 1 to 128 characters: letters, digits, space, `_ . ( ) -` |
| `description` | Optional free text |
| `project` | Optional `projectName` and/or `plcPath`. These are used for every step that has no `plcPath` of its own. |
| `save` | `once` (default) or `never` |
| `continueOnFailure` | The default policy for each step (default `false`) |
| `steps` | 1 to 200 steps, run in order |
| `steps[].id` | 1 to 64 characters (letters, digits, `_ . -`), unique ignoring case. It is also part of the idempotency key. |
| `steps[].kind` | A change kind from [`contracts/change-kinds.v1.json`](../../contracts/change-kinds.v1.json) |
| `steps[].payload` | The `change_prepare` payload of that kind. The worker checks its shape at prepare time, as for a direct call. |
| `steps[].plcPath`, `steps[].scopePath` | Optional; passed to `change_prepare` |
| `steps[].compile` | Passed to `change_apply` (default `true`). The step is applied with `save: false` either way. |
| `steps[].continueOnFailure`, `steps[].note` | The step's own policy, and a free-text note copied into the summary |

### What the runner refuses before any step runs

The runner refuses the whole file with `InvalidRoutine`, before it connects or prepares anything. The response lists every problem in `problems`. It refuses:

- a file over 4 MiB, or a file that is not UTF-8 JSON;
- duplicate JSON members, and members the schema does not define (so a `command` member is refused);
- more than 200 steps;
- duplicate step ids;
- an unknown kind;
- a member named like a secret (`password`, `token`, `secret`, `apiKey`, ...) that holds a value. Reference a stored credential instead; see [protected credentials](../reference/protected-credentials.md).
- an absolute file path outside the Host's `--artifacts` directory. Upload files with `artifact_upload` and use their artifact paths instead.

There is no shell or command step, and no read step:

- `drive_observe`, the block reads and the other inspection tools are MCP read tools, not change kinds. A routine that names one is refused with that reason. Run reads before or after the routine.
- `project_save` is not a step: the routine's `save` decides whether the runner saves.

## How a run proceeds

1. **Preflight.** The runner reads `tia_session_status` and selects the project:
   - the one the routine or the options name;
   - otherwise the only open project.

   It refuses the run, and runs no step, in these cases:
   - the routine and the options name different projects or PLCs, or the named project is not open: `RoutineProjectMismatch`, exit 2;
   - the project is read-only: `ReadOnlyProject`, exit 2;
   - no TIA is attached: `RoutineSessionRequired`, exit 1;
   - a save is requested but the session cannot save. `project_save` saves only worker-owned instances (`tia_start`, or `--open`), so this refusal is `RoutineSaveUnavailable`, exit 2. For a TIA you attached to, pass `noSave` or use `"save": "never"`.
2. **Each step, in order:**
   1. `change_prepare` (kind, payload, projectName, plcPath, scopePath).
   2. `change_apply` with:
      - the prepared `previewHash`;
      - the idempotency key `<runId>/<stepId>`;
      - `checkpointSave: true`, the step's `compile`, and `save: false`.

   Every step gets its own changeId. The journal records the changeId before the apply is dispatched.
3. **Failure policy.** A step fails when preparation is refused or the apply does not reach `applied`. Its policy is resolved in this order: the step's `continueOnFailure`, then the `continueOnFailure` option, then the routine default.
   - If the policy says continue, the failure is recorded and the next step runs.
   - Otherwise the run halts. The remaining steps are reported as `skipped`, and `haltedAt` names the failing step.
   - Some failures halt the run whatever the policy says, because every later step would meet them too. These are session failures:
     - `RecoveryRequired`, `ResourceBusy` and `PreviousOperationRunning`;
     - `NotAttached`, `ProjectNotFound` and `NativeWorkersDisabled`;
     - `WorkerUnavailable`, `WorkerExited` and `BridgeError`;
     - `QueueTimeout`, `TimeoutOutcomeUnknown`, `AdmissionOutcomeUnknown` and `OperationCancelled`.

     An apply that ends `recovery_required` or with an unknown outcome also halts the run. Its changeId is listed in `unresolvedChanges`.
4. **Final save.** When `save` is `once`, the run is not a dry run, `--no-save`/`noSave` is not set, and no step that stops the run failed, the runner calls `project_save` once. `save.skippedReason` says why a save did not happen: `dryRun`, `savePolicyNever`, `noSave`, `requiredStepFailed` or `cancelled`.

The runner never retries a step, never calls `change_restore`, and never saves anywhere other than this final save. A failed run leaves each change in its normal state. To recover one, use `change_status` and `change_restore` with the reported changeId.

### What "save once" means on disk

`change_apply` always takes a checkpoint, and with `checkpointSave: true` the worker saves the project before it writes the recovery archive. So in a routine, the checkpoint of step *k* persists the in-memory edits of steps 1 to *k-1*. The final `project_save` persists the edits made after the last checkpoint.

The summary shows this for each applied step in `persistence`:

| Value | Meaning |
| --- | --- |
| `checkpointSaveOf:<stepId>` | A later step's checkpoint wrote this step's edits to disk |
| `finalSave` | The final save wrote them |
| `unsaved` | They are only in memory: the run halted, or the save was skipped |

`checkpointSaves` counts the steps whose checkpoint save ran (`savedBeforeApply`), including a first step on a project that had nothing unsaved. An `unsaved` edit is lost if the project is closed without saving, for example by `project_close` with `discardUnsaved` or by `tia_detach` of an owned instance. Save it in TIA, or recover it through the change's own archive.

### Dry run

With `--routine-dry-run` (CLI) or `dryRun: true` (MCP), the runner prepares every step and applies none. Each preview is checked against the current project. A step that depends on an earlier step (for example a tag in a table that the routine creates) therefore fails to prepare. That failure is reported, not worked around. A prepared change that is never applied expires like any other.

## Command line

```powershell
TiaMcp.Host.exe --routine C:\routines\nightly.routine.json --open D:\Projects\Plant\Plant.ap21 `
  --worker <TiaMcp.Openness.V21.exe> --artifacts D:\TiaMcpArtifacts [--routine-dry-run] [--no-save] [--continue-on-failure] [--routine-json]
TiaMcp.Host.exe --routine C:\routines\nightly.routine.json --attach Plant --no-save --worker ... --artifacts ...
```

`--routine <file>` must be the first argument. Exactly one session option is required:

| Option | Session |
| --- | --- |
| `--open <absolute .ap21 path>` | Starts a worker-owned TIA (`tia_start`) and opens the project. The final save is possible. At the end the instance is detached: it closes without saving whatever is still unsaved, and exits. |
| `--attach <processId or projectName>` | Attaches to a running TIA. A project name must match exactly one running instance's open project (otherwise `RoutineProjectMismatch`). TIA asks you to confirm the Openness access as usual. `project_save` cannot save a user-owned instance, so a run with save `once` is refused unless you pass `--no-save` or the routine says `"save": "never"`. Save in TIA afterwards; the edits of the earlier steps are already on disk through the checkpoints. |

The other options:

- `--routine-dry-run`: prepare only.
- `--no-save`: skip the final save.
- `--continue-on-failure`: the default policy for steps without their own (it overrides the routine default).
- `--routine-json`: no human log on stderr.

All other arguments are the normal [Host options](deployment.md#host-options), so every gate applies as it does for the MCP server:

- `--worker`, `--artifacts`, the timeouts;
- `--enable-safety-changes`, `--physical-plc-online` and the others.

The CLI refuses some arguments:

- `--change-directory`: changes always live under `<--artifacts>/changes`, so `change_status` and `change_restore` find them;
- `--no-native-workers`;
- `--tia-version 19`;
- `--diagnose`, `--check-openness-registration` and `--addin-handoff`.

The summary JSON goes to stdout, including `exitCode` and `connection` (the mode, processId, project and the detach result). A human log goes to stderr.

| Exit code | Meaning |
| --- | --- |
| `0` | The run completed as configured: `completed`, or `completedWithFailures` when only continue-on-failure steps failed. The save, if one was requested, succeeded. |
| `1` | A step that stops the run failed, the final save failed, or the session failed (`RoutineSessionRequired`, attach or open refused, worker lost) |
| `2` | The routine or the arguments are invalid (`InvalidRoutine`, `InvalidRoutineCommand`; no worker is started), or the routine contradicts the session (`RoutineProjectMismatch`, `ReadOnlyProject`, `RoutineSaveUnavailable`) |

## MCP tools

- `routine_run`:
  - Arguments: `routine` (the JSON document), and optionally `dryRun`, `noSave`, `continueOnFailure`, `projectName` and `plcPath`.
  - It runs in the session this Host already has: attach or start TIA and open the project first.
  - The tool result is the summary. `isError` is set when `exitCode` is not 0.
  - Only one routine runs at a time per Host; a second call is refused with `RoutineRunning`.
- `routine_status`:
  - With a `runId`, it returns the retained summary of that run.
  - Without one, it returns the newest runs (`maxItems`, default 20).
  - After a crash, it rebuilds what the journal recorded. A step whose apply was dispatched but never finished shows `outcomeUnknown`; inspect it with `change_status` and never apply it again blindly.
  - A last line cut off mid-write is reported as `journalTailCorrupt`.
  - An unknown run is `RoutineNotFound`, and an unreadable journal is `RoutineJournalUnreadable`.

## Journal and retained files

Each run writes `<artifacts>/routines/<runId>/`, where the runId has the form `yyyyMMdd-HHmmss-<12 hex>`:

- `routine.json`: the exact bytes that were run. Its SHA-256 is in `summary.routine.sha256`.
- `journal.jsonl`: append-only, one record per line, flushed to disk before the next action. The records are `run_started`, `preflight` or `preflight_refused`, `step_prepared` (before the apply is dispatched), `step_finished`, `save_finished` and `run_finished` (with the full summary). A journal that cannot be written stops the run with `RoutineJournalUnavailable`.
- `summary.json`: the final summary.

Each step's change keeps its own journal under `<artifacts>/changes/<changeId>/`, and its `journal.json` carries the routine's idempotency key. See the [operation journal reference](../reference/engineering-operation-journal.md#routine-runs).

## Differences from the Siemens Mass Operation Tool

The Siemens Mass Operation Tool runs routines as a JSON list of operations with one save at the end. This runner shares that shape, with these deliberate differences:

- **No command-prompt step, and no automatic TLS acceptance.**
- **Steps are change kinds.** The runner validates them against the versioned change-kind catalog, not a hard-coded operation map, so a new change kind is available without a runner change.
- **No routine-level rollback is claimed.** Each step has its own checkpoint archive, and recovery is a separate, explicit `change_restore`.
- **"Save once" is not "nothing reaches the disk until the end".** The checkpoints of later steps save earlier steps (see [above](#what-save-once-means-on-disk)).
- **One project per run.** There are no cross-project routines and no parallel steps.

## Limits

- The runner saves only a worker-owned instance. With `--attach`, use `--no-save` and save in TIA.
- The run is synchronous. It does not resume after a crash: `routine_status` shows where the run stopped, and a new run starts from the first step. Already applied steps are prepared again against the changed project.
- A step's payload is checked only when that step is prepared. A dry run catches payload errors only for steps that do not depend on earlier steps.
- Native qualification is recorded in [routine-20261208](../verification/routine-20261208.md).
