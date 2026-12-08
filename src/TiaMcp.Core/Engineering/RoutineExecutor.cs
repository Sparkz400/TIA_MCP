using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcp.Core.Engineering;

/// <summary>The result of one call the executor makes: the tool's JSON result, or its coded refusal.</summary>
public sealed record RoutineCall(JsonObject? Result, string? ErrorCode = null, string? ErrorMessage = null, JsonObject? ErrorDetails = null)
{
    public bool Ok => ErrorCode is null;
    public static RoutineCall Failed(string code, string message, JsonObject? details = null) => new(null, code, message, details);
}

/// <summary>The existing tools a routine runs through. The Host routes them through the same code as the MCP tools
/// (change_prepare with its Host-side gates, change_apply, project_save, tia_session_status), so a routine elevates no gate.</summary>
public interface IRoutineChannel
{
    Task<RoutineCall> SessionAsync(CancellationToken cancellationToken);
    Task<RoutineCall> PrepareAsync(RoutineStep step, string? projectName, string? plcPath, CancellationToken cancellationToken);
    Task<RoutineCall> ApplyAsync(string changeId, string previewHash, string idempotencyKey, bool compile, CancellationToken cancellationToken);
    Task<RoutineCall> SaveAsync(string? projectName, CancellationToken cancellationToken);
}

/// <summary>How one run is executed. ContinueOnFailure overrides the routine's default only; a step's own value wins.</summary>
public sealed record RoutineRunOptions(bool DryRun = false, bool NoSave = false, bool? ContinueOnFailure = null, string? ProjectName = null,
    string? PlcPath = null, string Entry = "cli");

/// <summary>
/// Runs a validated routine: every step through change_prepare and change_apply (checkpointSave=true, save=false, a unique
/// idempotency key runId/stepId), in order, in the one attached session; then one project_save when the policy asks for it and no
/// required step failed. Never retries a step, never restores a change, never saves on failure. Every step result is appended to a
/// flushed journal (routines/runId/journal.jsonl) that routine_status reads after a crash or restart.
/// </summary>
public sealed class RoutineExecutor(IRoutineChannel channel, string artifactsDirectory, Action<string>? log = null, TimeProvider? time = null)
{
    public const int ExitSucceeded = 0, ExitFailed = 1, ExitConfiguration = 2;
    private static readonly Regex RunIdPattern = new("\\A[0-9]{8}-[0-9]{6}-[0-9a-f]{12}\\z", RegexOptions.CultureInvariant);
    // Refusals that concern the session, not the step: the run halts whatever the failure policy says, because every later step would
    // meet the same state (an unresolved change refuses all preparations) or because the outcome of the call is unknown.
    public static readonly IReadOnlySet<string> SessionFailures = new HashSet<string>(StringComparer.Ordinal)
    {
        "RecoveryRequired", "ResourceBusy", "NotAttached", "PreviousOperationRunning", "QueueTimeout", "TimeoutOutcomeUnknown", "WorkerUnavailable",
        "WorkerExited", "BridgeError", "NativeWorkersDisabled", "OperationCancelled", "ProjectNotFound", "AdmissionOutcomeUnknown",
    };
    private readonly TimeProvider clock = time ?? TimeProvider.System;

    public static string RoutinesDirectory(string artifactsDirectory) => Path.Combine(Path.GetFullPath(artifactsDirectory), "routines");

    public async Task<JsonObject> RunAsync(RoutineDocument routine, byte[] routineBytes, RoutineRunOptions options, CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        string runId = started.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        string directory = Path.Combine(RoutinesDirectory(artifactsDirectory), runId);
        Directory.CreateDirectory(directory);
        string copy = Path.Combine(directory, "routine.json");
        File.WriteAllBytes(copy, routineBytes);
        using var journal = new RoutineJournal(Path.Combine(directory, "journal.jsonl"), clock);
        bool continueDefault = options.ContinueOnFailure ?? routine.ContinueOnFailure;
        var summary = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["runId"] = runId,
            ["entry"] = options.Entry,
            ["routine"] = new JsonObject { ["name"] = routine.Name, ["sha256"] = routine.Sha256, ["bytes"] = routine.Bytes, ["stepCount"] = routine.Steps.Count, ["retainedCopy"] = copy },
            ["options"] = new JsonObject
            {
                ["dryRun"] = options.DryRun,
                ["noSave"] = options.NoSave,
                ["savePolicy"] = routine.Save,
                ["continueOnFailureDefault"] = continueDefault,
                ["continueOnFailureOverride"] = options.ContinueOnFailure
            },
            ["startedAtUtc"] = Stamp(started),
            ["journalPath"] = journal.Path,
            ["summaryPath"] = Path.Combine(directory, "summary.json"),
        };
        journal.Append("run_started", new JsonObject { ["runId"] = runId, ["routine"] = summary["routine"]!.DeepClone(), ["options"] = summary["options"]!.DeepClone(), ["entry"] = options.Entry });
        Log($"routine {routine.Name} ({routine.Steps.Count} steps) run {runId}{(options.DryRun ? " (dry run)" : "")}");
        var steps = new JsonArray();
        summary["steps"] = steps;
        // Preflight: the session and its project, before any step runs.
        var preflight = await Preflight(routine, options, cancellationToken);
        summary["session"] = preflight.Session;
        if (preflight.Refusal is { } refusal)
        {
            journal.Append("preflight_refused", refusal.DeepClone().AsObject());
            foreach (var step in routine.Steps) steps.Add(StepRow(step, routine, options, "not_run"));
            return Finish(summary, journal, "refused", refusal, null, null, ExitConfigurationOrFailure(refusal));
        }
        journal.Append("preflight", new JsonObject { ["session"] = preflight.Session.DeepClone() });
        string? project = preflight.ProjectName, plc = preflight.PlcPath;
        JsonObject? halt = null;
        bool requiredFailed = false;
        var unresolved = new JsonArray();
        foreach (var step in routine.Steps)
        {
            var row = StepRow(step, routine, options, "pending");
            steps.Add(row);
            if (halt is not null) { row["state"] = "skipped"; row["skippedBecause"] = "the run halted at step " + halt["stepId"]!.GetValue<string>(); continue; }
            if (cancellationToken.IsCancellationRequested)
            {
                halt = new JsonObject { ["stepId"] = step.Id, ["code"] = "OperationCancelled", ["message"] = "The run was cancelled before this step started." };
                row["state"] = "skipped"; row["skippedBecause"] = "the run was cancelled";
                requiredFailed = true;
                continue;
            }
            var stepClock = Stopwatch.StartNew();
            row["startedAtUtc"] = Stamp(clock.GetUtcNow());
            Log($"step {step.Index + 1}/{routine.Steps.Count} {step.Id}: prepare {step.Kind}");
            var prepared = await Call(() => channel.PrepareAsync(step, project, step.PlcPath ?? plc, cancellationToken));
            if (!prepared.Ok || prepared.Result?["changeId"]?.GetValue<string>() is not string changeId || prepared.Result["previewHash"]?.GetValue<string>() is not string previewHash)
            {
                var failure = Failure("prepare", prepared);
                Fail(row, failure, stepClock);
                journal.Append("step_finished", row.DeepClone().AsObject());
                Log($"step {step.Id}: prepare refused {failure["code"]}: {failure["message"]}");
                if (!StepFailureContinues(routine, step, options, failure, out var reason)) { halt = Halt(step, failure, reason); requiredFailed = true; }
                continue;
            }
            row["changeId"] = changeId;
            row["previewHash"] = previewHash;
            if (prepared.Result["preview"]?["warnings"] is JsonArray warnings && warnings.Count > 0) row["previewWarnings"] = Bounded(warnings);
            if (options.DryRun)
            {
                row["state"] = "prepared";
                row["changeState"] = prepared.Result["state"]?.DeepClone();
                row["durationMilliseconds"] = stepClock.ElapsedMilliseconds;
                journal.Append("step_finished", row.DeepClone().AsObject());
                Log($"step {step.Id}: prepared {changeId} (dry run, not applied)");
                continue;
            }
            string key = runId + "/" + step.Id;
            row["idempotencyKey"] = key;
            // Durable before the write: after a crash the journal names the change to inspect with change_status.
            journal.Append("step_prepared", new JsonObject { ["stepId"] = step.Id, ["index"] = step.Index, ["kind"] = step.Kind, ["changeId"] = changeId, ["previewHash"] = previewHash, ["idempotencyKey"] = key });
            Log($"step {step.Id}: apply {changeId}");
            var applied = await Call(() => channel.ApplyAsync(changeId, previewHash, key, step.Compile, cancellationToken));
            var view = applied.Ok ? applied.Result : applied.ErrorDetails;
            string? changeState = view?["state"]?.GetValue<string>();
            row["changeState"] = changeState;
            if (view?["projectSave"] is JsonObject projectSave)
            {
                row["savedBeforeApply"] = projectSave["savedBeforeApply"]?.DeepClone();
                row["savedAfterApply"] = projectSave["savedAfterApply"]?.DeepClone();
            }
            if (view?["compile"] is JsonObject compile) row["compile"] = CompileSummary(compile);
            if (view?["journalPath"] is JsonValue changeJournal) row["changeJournalPath"] = changeJournal.DeepClone();
            if (applied.Ok && changeState == "applied")
            {
                row["state"] = "applied";
                row["durationMilliseconds"] = stepClock.ElapsedMilliseconds;
                journal.Append("step_finished", row.DeepClone().AsObject());
                Log($"step {step.Id}: applied");
                continue;
            }
            var applyFailure = applied.Ok
                ? new JsonObject { ["phase"] = "apply", ["code"] = "UnexpectedChangeState", ["message"] = "change_apply returned state " + (changeState ?? "(none)") + " instead of applied." }
                : Failure("apply", applied);
            Fail(row, applyFailure, stepClock);
            // Without a state the outcome is unknown; recovery_required leaves the project partially changed. Both stop the run.
            bool unknown = changeState is null or "recovery_required" or "checkpointing" or "applying";
            if (unknown) unresolved.Add(new JsonObject { ["stepId"] = step.Id, ["changeId"] = changeId, ["changeState"] = changeState ?? "unknown" });
            journal.Append("step_finished", row.DeepClone().AsObject());
            Log($"step {step.Id}: apply failed {applyFailure["code"]} (change state {changeState ?? "unknown"})");
            if (unknown)
            {
                halt = Halt(step, applyFailure, "the change ended " + (changeState ?? "with an unknown outcome") + "; recover it explicitly (change_status, change_restore) before anything else runs");
                requiredFailed = true;
            }
            else if (!StepFailureContinues(routine, step, options, applyFailure, out var reason)) { halt = Halt(step, applyFailure, reason); requiredFailed = true; }
        }
        var save = await FinalSave(routine, options, project, requiredFailed, halt, cancellationToken);
        journal.Append("save_finished", save.DeepClone().AsObject());
        Persistence(steps, save);
        if (unresolved.Count > 0) summary["unresolvedChanges"] = unresolved;
        bool saveFailed = save["error"] is not null;
        bool anyFailed = steps.OfType<JsonObject>().Any(s => s["state"]?.GetValue<string>() == "failed");
        string outcome = requiredFailed || saveFailed ? "failed" : anyFailed ? "completedWithFailures" : "completed";
        return Finish(summary, journal, outcome, null, halt, save, requiredFailed || saveFailed ? ExitFailed : ExitSucceeded);
    }

    private sealed record PreflightResult(JsonObject Session, JsonObject? Refusal, string? ProjectName, string? PlcPath);

    private async Task<PreflightResult> Preflight(RoutineDocument routine, RoutineRunOptions options, CancellationToken cancellationToken)
    {
        var session = new JsonObject();
        JsonObject Refuse(string code, string message, int exit) => new() { ["code"] = code, ["message"] = message, ["exitCode"] = exit };
        if (routine.ProjectName is { } fromRoutine && options.ProjectName is { } fromOptions && !string.Equals(fromRoutine, fromOptions, StringComparison.Ordinal))
            return new(session, Refuse("RoutineProjectMismatch", $"The routine names project \"{fromRoutine}\" but the run was asked for \"{fromOptions}\"; nothing ran.", ExitConfiguration), null, null);
        if (routine.PlcPath is { } routinePlc && options.PlcPath is { } optionPlc && !string.Equals(routinePlc, optionPlc, StringComparison.Ordinal))
            return new(session, Refuse("RoutineProjectMismatch", $"The routine names PLC \"{routinePlc}\" but the run was asked for \"{optionPlc}\"; nothing ran.", ExitConfiguration), null, null);
        var status = await Call(() => channel.SessionAsync(cancellationToken));
        if (!status.Ok || status.Result is null)
            return new(session, Refuse(status.ErrorCode ?? "RoutineSessionRequired", "The session status could not be read: " + status.ErrorMessage, ExitFailed), null, null);
        var result = status.Result;
        bool attached = result["attached"]?.GetValue<bool>() == true;
        bool owned = result["ownsPortalProcess"]?.GetValue<bool>() == true;
        session["attached"] = attached;
        session["processId"] = result["processId"]?.DeepClone();
        session["ownsPortalProcess"] = owned;
        if (!attached) return new(session, Refuse("RoutineSessionRequired", "No TIA session is attached; attach to or open the project first (tia_attach/tia_start and project_open, or the CLI's --attach/--open). Nothing ran.", ExitFailed), null, null);
        var projects = (result["projects"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        string? wanted = routine.ProjectName ?? options.ProjectName;
        JsonObject? selected;
        if (wanted is not null)
        {
            selected = projects.FirstOrDefault(p => string.Equals(p["name"]?.GetValue<string>(), wanted, StringComparison.Ordinal));
            if (selected is null)
                return new(session, Refuse("RoutineProjectMismatch", $"The routine's project \"{wanted}\" is not open in the attached session (open: {string.Join(", ", projects.Select(p => p["name"]?.GetValue<string>()))}). Nothing ran.", ExitConfiguration), null, null);
        }
        else if (projects.Count == 1) selected = projects[0];
        else return new(session, Refuse(projects.Count == 0 ? "RoutineSessionRequired" : "RoutineProjectMismatch",
            projects.Count == 0 ? "The attached session has no open project. Nothing ran." : "Several projects are open; name one in the routine's project.projectName or the run options. Nothing ran.",
            projects.Count == 0 ? ExitFailed : ExitConfiguration), null, null);
        session["projectName"] = selected["name"]?.DeepClone();
        session["projectPath"] = selected["path"]?.DeepClone();
        session["isModifiedAtStart"] = selected["isModified"]?.DeepClone();
        if (selected["readOnly"]?.GetValue<bool>() == true)
            return new(session, Refuse("ReadOnlyProject", "The project is open read-only; a routine changes a writable project only. Nothing ran.", ExitConfiguration), null, null);
        // project_save saves only a worker-owned instance; refuse before any step rather than fail the save after all of them.
        if (routine.Save == RoutineDocument.SaveOnce && !options.NoSave && !options.DryRun && !owned)
            return new(session, Refuse("RoutineSaveUnavailable", "save: \"once\" ends with project_save, which saves only a worker-owned TIA instance (tia_start + project_open, the CLI's --open). " +
                "This session is attached to a user-owned TIA: run with --no-save (noSave) or save: \"never\" and save in TIA. Nothing ran.", ExitConfiguration), null, null);
        return new(session, null, selected["name"]?.GetValue<string>(), routine.PlcPath ?? options.PlcPath);
    }

    private async Task<JsonObject> FinalSave(RoutineDocument routine, RoutineRunOptions options, string? project, bool requiredFailed, JsonObject? halt, CancellationToken cancellationToken)
    {
        var save = new JsonObject { ["policy"] = routine.Save, ["requested"] = routine.Save == RoutineDocument.SaveOnce && !options.NoSave && !options.DryRun, ["performed"] = false, ["saved"] = false };
        string? skipped = options.DryRun ? "dryRun" : routine.Save == RoutineDocument.SaveNever ? "savePolicyNever" : options.NoSave ? "noSave"
            : requiredFailed ? "requiredStepFailed" : cancellationToken.IsCancellationRequested ? "cancelled" : null;
        if (skipped is not null)
        {
            save["skippedReason"] = skipped;
            save["note"] = skipped == "requiredStepFailed"
                ? "No final save: step " + halt?["stepId"]?.GetValue<string>() + " failed and its policy stops the run. Changes applied before it remain in memory (and on disk where a later checkpoint saved them); see each step's persistence."
                : "No final save was requested for this run.";
            Log("final save skipped: " + skipped);
            return save;
        }
        Log("final save: project_save");
        var result = await Call(() => channel.SaveAsync(project, cancellationToken));
        save["performed"] = true;
        if (!result.Ok)
        {
            save["error"] = new JsonObject { ["code"] = result.ErrorCode, ["message"] = result.ErrorMessage };
            Log("final save failed: " + result.ErrorCode + ": " + result.ErrorMessage);
            return save;
        }
        save["saved"] = result.Result?["saved"]?.DeepClone() ?? false;
        save["modifiedBefore"] = result.Result?["modifiedBefore"]?.DeepClone();
        save["isModifiedAfter"] = result.Result?["isModifiedAfter"]?.DeepClone();
        save["note"] = save["saved"]?.GetValue<bool>() == true ? "One project_save persisted every applied step." : "project_save found no unsaved edits; nothing was written.";
        Log("final save: " + (save["saved"]?.GetValue<bool>() == true ? "saved" : "nothing to save"));
        return save;
    }

    // Each applied step's edits reach the disk either through the checkpoint save of a later step (change_apply saves the in-memory
    // edits before its recovery archive) or through the final save; otherwise they stay unsaved in memory.
    private static void Persistence(JsonArray steps, JsonObject save)
    {
        var rows = steps.OfType<JsonObject>().ToList();
        bool finalSaved = save["saved"]?.GetValue<bool>() == true;
        for (int index = 0; index < rows.Count; index++)
        {
            if (rows[index]["state"]?.GetValue<string>() != "applied" && rows[index]["changeState"]?.GetValue<string>() is not "recovery_required") continue;
            var later = rows.Skip(index + 1).FirstOrDefault(r => r["savedBeforeApply"]?.GetValue<bool>() == true);
            rows[index]["persistence"] = later is not null ? "checkpointSaveOf:" + later["id"]!.GetValue<string>() : finalSaved ? "finalSave" : "unsaved";
        }
    }

    private static bool StepFailureContinues(RoutineDocument routine, RoutineStep step, RoutineRunOptions options, JsonObject failure, out string reason)
    {
        string code = failure["code"]?.GetValue<string>() ?? "";
        if (SessionFailures.Contains(code)) { reason = code + " concerns the session, not the step; every later step would meet it"; return false; }
        if (routine.Continues(step, options.ContinueOnFailure)) { reason = ""; return true; }
        reason = "continueOnFailure is false for this step";
        return false;
    }

    private static JsonObject Halt(RoutineStep step, JsonObject failure, string reason) =>
        new() { ["stepId"] = step.Id, ["index"] = step.Index, ["code"] = failure["code"]?.DeepClone(), ["message"] = failure["message"]?.DeepClone(), ["reason"] = reason };

    private static JsonObject StepRow(RoutineStep step, RoutineDocument routine, RoutineRunOptions options, string state)
    {
        var row = new JsonObject
        {
            ["index"] = step.Index,
            ["id"] = step.Id,
            ["kind"] = step.Kind,
            ["state"] = state,
            ["continueOnFailure"] = routine.Continues(step, options.ContinueOnFailure),
            ["compile"] = step.Compile
        };
        if (step.Note is not null) row["note"] = step.Note;
        if (step.PlcPath is not null) row["plcPath"] = step.PlcPath;
        return row;
    }

    private static void Fail(JsonObject row, JsonObject failure, Stopwatch stepClock)
    {
        row["state"] = "failed";
        row["failure"] = failure;
        row["durationMilliseconds"] = stepClock.ElapsedMilliseconds;
    }

    private static JsonObject Failure(string phase, RoutineCall call)
    {
        var failure = new JsonObject { ["phase"] = phase, ["code"] = call.ErrorCode ?? "UnexpectedResult", ["message"] = Bound(call.ErrorMessage ?? "The result had no changeId or previewHash.") };
        if (call.ErrorDetails?["state"] is JsonValue state) failure["changeState"] = state.DeepClone();
        if (call.ErrorDetails?["changeId"] is JsonValue changeId) failure["changeId"] = changeId.DeepClone();
        return failure;
    }

    private static JsonObject CompileSummary(JsonObject compile)
    {
        var summary = new JsonObject();
        foreach (var name in new[] { "state", "errorCount", "warningCount", "compilerSucceeded", "warningsComplete" })
            if (compile[name] is JsonValue value) summary[name] = value.DeepClone();
        return summary;
    }

    private static JsonArray Bounded(JsonArray items) => new(items.Take(20).Select(item => (JsonNode?)JsonValue.Create(Bound(item?.ToJsonString() ?? "null"))).ToArray());
    private static string Bound(string text) => text.Length <= 2048 ? text : text[..2048] + "...";

    private static int ExitConfigurationOrFailure(JsonObject refusal) => refusal["exitCode"]?.GetValue<int>() ?? ExitFailed;

    private JsonObject Finish(JsonObject summary, RoutineJournal journal, string outcome, JsonObject? refusal, JsonObject? halt, JsonObject? save, int exitCode)
    {
        var steps = summary["steps"]!.AsArray().OfType<JsonObject>().ToList();
        summary["outcome"] = outcome;
        summary["exitCode"] = exitCode;
        if (refusal is not null) { refusal.Remove("exitCode"); summary["refusal"] = refusal; }
        summary["haltedAt"] = halt;
        summary["save"] = save ?? new JsonObject { ["policy"] = summary["options"]!["savePolicy"]!.DeepClone(), ["requested"] = false, ["performed"] = false, ["saved"] = false, ["skippedReason"] = "refused" };
        string[] Ids(string state) => steps.Where(s => s["state"]?.GetValue<string>() == state).Select(s => s["id"]!.GetValue<string>()).ToArray();
        summary["applied"] = new JsonArray(Ids("applied").Select(id => (JsonNode?)id).ToArray());
        summary["prepared"] = new JsonArray(Ids("prepared").Select(id => (JsonNode?)id).ToArray());
        summary["failed"] = new JsonArray(Ids("failed").Select(id => (JsonNode?)id).ToArray());
        summary["skipped"] = new JsonArray(Ids("skipped").Concat(Ids("not_run")).Select(id => (JsonNode?)id).ToArray());
        summary["checkpointSaves"] = steps.Count(s => s["savedBeforeApply"]?.GetValue<bool>() == true);
        summary["automaticRetry"] = false;
        summary["automaticRecovery"] = false;
        summary["note"] = "Each step ran through change_prepare and change_apply (checkpointSave=true, save=false); the checkpoint of every applied step saved the project's earlier in-memory edits before its recovery archive. " +
            "The routine itself saves once at the end, only when no required step failed. Nothing was retried or restored: recover a failed change explicitly with change_status and change_restore.";
        summary["finishedAtUtc"] = Stamp(clock.GetUtcNow());
        journal.Append("run_finished", new JsonObject { ["summary"] = summary.DeepClone() });
        string summaryPath = summary["summaryPath"]!.GetValue<string>();
        File.WriteAllText(summaryPath + ".new", summary.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(summaryPath + ".new", summaryPath, overwrite: true);
        Log($"routine {summary["routine"]!["name"]}: {outcome} (exit {exitCode}); journal {journal.Path}");
        return summary;
    }

    private static async Task<RoutineCall> Call(Func<Task<RoutineCall>> call)
    {
        try { return await call(); }
        catch (OperationCanceledException) { return RoutineCall.Failed("OperationCancelled", "The call was cancelled; its outcome is unknown until change_status reports it."); }
        catch (BridgeException error) { return RoutineCall.Failed(error.Code, error.Message); }
    }

    private void Log(string line) => log?.Invoke(line);
    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>A run's state from its retained journal: the final summary when it finished, otherwise what the journal recorded,
    /// with interrupted=true and every step whose change was dispatched but not finished marked outcomeUnknown.</summary>
    public static JsonObject Status(string artifactsDirectory, string runId)
    {
        if (!RunIdPattern.IsMatch(runId ?? "")) throw new BridgeException("InvalidRequest", "runId must be a routine run id such as 20261208-101500-0123456789ab.");
        string directory = Path.Combine(RoutinesDirectory(artifactsDirectory), runId);
        string path = Path.Combine(directory, "journal.jsonl");
        if (!File.Exists(path)) throw new BridgeException("RoutineNotFound", "No retained routine run " + runId + " under this Host's artifacts.");
        if (new FileInfo(path).Length > 64L * 1024 * 1024) throw new BridgeException("RoutineJournalUnreadable", "The routine journal exceeds 64 MiB.");
        var records = new List<JsonObject>();
        bool tailCorrupt = false;
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        for (int index = 0; index < lines.Length; index++)
        {
            if (lines[index].Length == 0) continue;
            try { records.Add(JsonNode.Parse(lines[index])!.AsObject()); }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                // A crash can cut the last line; any earlier damage is not a crash and refuses the read.
                if (index == lines.Length - 1) { tailCorrupt = true; break; }
                throw new BridgeException("RoutineJournalUnreadable", "Line " + (index + 1) + " of the routine journal is not JSON.");
            }
        }
        if (records.LastOrDefault(r => r["record"]?.GetValue<string>() == "run_finished")?["summary"] is JsonObject finished)
        {
            var result = finished.DeepClone().AsObject();
            result["interrupted"] = false;
            result["journalRecords"] = records.Count;
            return result;
        }
        var started = records.FirstOrDefault(r => r["record"]?.GetValue<string>() == "run_started");
        var steps = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var record in records)
        {
            string? kind = record["record"]?.GetValue<string>();
            if (kind == "step_prepared" && record["stepId"]?.GetValue<string>() is string prepared)
            {
                if (!steps.ContainsKey(prepared)) order.Add(prepared);
                steps[prepared] = new JsonObject
                {
                    ["id"] = prepared,
                    ["index"] = record["index"]?.DeepClone(),
                    ["kind"] = record["kind"]?.DeepClone(),
                    ["state"] = "outcomeUnknown",
                    ["changeId"] = record["changeId"]?.DeepClone(),
                    ["previewHash"] = record["previewHash"]?.DeepClone(),
                    ["idempotencyKey"] = record["idempotencyKey"]?.DeepClone(),
                    ["note"] = "change_apply was dispatched but its result was not journaled. Inspect change_status with this changeId; never apply the step again blindly."
                };
            }
            else if (kind == "step_finished" && record["id"]?.GetValue<string>() is string finishedStep)
            {
                if (!steps.ContainsKey(finishedStep)) order.Add(finishedStep);
                var row = record.DeepClone().AsObject();
                row.Remove("record"); row.Remove("sequence"); row.Remove("atUtc");
                steps[finishedStep] = row;
            }
        }
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["runId"] = runId,
            ["interrupted"] = true,
            ["outcome"] = "interrupted",
            ["routine"] = started?["routine"]?.DeepClone(),
            ["options"] = started?["options"]?.DeepClone(),
            ["startedAtUtc"] = started?["atUtc"]?.DeepClone(),
            ["steps"] = new JsonArray(order.Select(id => (JsonNode?)steps[id]).ToArray()),
            ["saveRecorded"] = records.Any(r => r["record"]?.GetValue<string>() == "save_finished"),
            ["journalPath"] = path,
            ["journalRecords"] = records.Count,
            ["journalTailCorrupt"] = tailCorrupt,
            ["note"] = "The run did not finish (Host or worker stopped). Steps not listed did not start. Inspect each outcomeUnknown change with change_status before running anything else; nothing is resumed or retried automatically.",
        };
    }

    /// <summary>The newest retained runs (at most max), newest first, with their outcome when they finished.</summary>
    public static JsonObject List(string artifactsDirectory, int max)
    {
        string root = RoutinesDirectory(artifactsDirectory);
        var runs = new JsonArray();
        if (Directory.Exists(root))
            foreach (var directory in Directory.EnumerateDirectories(root).Select(Path.GetFileName).Where(name => RunIdPattern.IsMatch(name ?? "")).Order(StringComparer.Ordinal).Reverse().Take(max))
            {
                var row = new JsonObject { ["runId"] = directory };
                string summary = Path.Combine(root, directory!, "summary.json");
                try
                {
                    if (File.Exists(summary) && new FileInfo(summary).Length <= 64L * 1024 * 1024 && JsonNode.Parse(File.ReadAllText(summary)) is JsonObject finished)
                    {
                        row["routine"] = finished["routine"]?["name"]?.DeepClone();
                        row["outcome"] = finished["outcome"]?.DeepClone();
                        row["exitCode"] = finished["exitCode"]?.DeepClone();
                        row["finishedAtUtc"] = finished["finishedAtUtc"]?.DeepClone();
                    }
                    else row["outcome"] = "unfinished";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { row["outcome"] = "unreadable"; }
                runs.Add(row);
            }
        return new JsonObject { ["runs"] = runs, ["directory"] = root, ["note"] = "Pass a runId to routine_status for its steps; unfinished runs are reconstructed from their journal." };
    }

    /// <summary>Append-only JSON Lines, flushed to disk after every record so a crash keeps every finished step.</summary>
    private sealed class RoutineJournal(string path, TimeProvider clock) : IDisposable
    {
        private readonly FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        private int sequence;
        public string Path { get; } = path;

        public void Append(string record, JsonObject body)
        {
            var line = new JsonObject { ["record"] = record, ["sequence"] = ++sequence, ["atUtc"] = Stamp(clock.GetUtcNow()) };
            foreach (var (key, value) in body) line[key] = value?.DeepClone();
            byte[] bytes = Encoding.UTF8.GetBytes(line.ToJsonString() + "\n");
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        public void Dispose() => stream.Dispose();
    }
}
