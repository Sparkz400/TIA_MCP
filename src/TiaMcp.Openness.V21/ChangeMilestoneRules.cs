#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // #219: what a user needs first: is the project edit done, which step got how far, and what this does not cover.
    internal static class ChangeMilestoneRules
    {
        /// <summary>The progress view of a change. <paramref name="readbacks"/> are the change's readback rows: an unequal block_import_xml
        /// content readback (role block-import-content) gives readbackVerified its own status, the block and the first difference.</summary>
        internal static JObject From(string state, JArray stages, JObject compilation, JArray readbacks = null)
        {
            bool Has(string stage) => stages.Any(s => (string)s == stage);
            bool HasSuffix(string suffix) => stages.Any(s => ((string)s ?? "").EndsWith(suffix, System.StringComparison.Ordinal));
            bool failed = state == "recovery_required" || state == "rolled_back" || state == "not_applied";
            string Step(bool done, bool reachedLater) => done ? "done" : failed && !reachedLater ? "notReached" : state == "prepared" ? "pending" : "notReached";
            // not_applied is only set once nothing was written (a refused import whose targets re-export unchanged, say), although
            // the stages may show the recovery archive created; any other failed change keeps counting it, as it may have written.
            bool mutated = state != "not_applied" && (Has("mutation_applied") || HasSuffix("_imported") || HasSuffix("_created") || Has("compile_only_requested"));
            bool compiled = Has("compile_finished");
            bool saved = Has("changed_project_saved") || Has("scoped_restore_saved");
            // A readback is a stage ending in _verified, also when it ran after the save. A compile-only kind writes nothing to read back
            // (skipped). An applied kind whose check runs inside its mutation and records no stage of its own is notRecorded, not notReached.
            bool readback = (HasSuffix("_verified") || HasSuffix("_verified_after_save")) && !Has("scoped_restore_compile_verified") || HasSuffix("verified_content");
            // An unequal content readback outranks any other verified stage of the same change: that stage did not check the content.
            var content = UnequalContentReadback(readbacks);
            var readbackRow = content != null && state == "applied" ? ContentReadbackRow(content)
                : ReadbackRow(readback ? "done" : state == "applied" ? (Has("compile_only_requested") ? "skipped" : "notRecorded") : Step(false, saved),
                    stages.Select(st => (string)st).FirstOrDefault(st => st != null && (st.EndsWith("_verified", StringComparison.Ordinal) || st.EndsWith("_verified_after_save", StringComparison.Ordinal) || st.EndsWith("verified_content", StringComparison.Ordinal))));
            var milestones = new JArray(
                Row("prepared", state == "preparing" ? "pending" : "done"),
                Row("checkpointSaved", Step(Has("prechange_project_saved"), mutated)),
                Row("recoveryArchiveCreated", Step(Has("recovery_archive_created") || Has("recovery_archive_reused"), mutated)),
                Row("projectChanged", Step(mutated, compiled)),
                readbackRow,
                Row("compiled", compilation == null && state == "applied" ? "skipped" : Step(compiled, saved)),
                Row("compilerSucceeded", compilation?["compilerSucceeded"] == null ? "unknown" : compilation.Value<bool>("compilerSucceeded") ? "yes" : "no"),
                Row("saved", Step(saved, false)));
            return new JObject {
                ["projectEditComplete"] = state == "applied" && saved || state == "restored",
                ["state"] = state, ["milestones"] = milestones,
                ["summary"] = state == "applied" ? (saved ? "The project edit is applied and saved." : "The project edit is applied but not saved.") +
                        (compilation?["compilerSucceeded"]?.Type == JTokenType.Boolean && !compilation.Value<bool>("compilerSucceeded") ? " The project still has compiler errors; see compile.baselineComparison." : "") +
                        (content != null ? " " + ContentReadbackSentence(content) : "")
                    : state == "restored" ? "The change was restored."
                    : state == "not_applied" ? "The change failed before the project was changed; prepare a new change."
                    : failed ? "The project edit did not complete; inspect recovery before anything else."
                    : state == "prepared" ? "Prepared only; nothing in the project has changed." : "In progress: " + state + ".",
                ["notCovered"] = "This reports the project edit only. Repository changes, MCP qualification and the build actually running in this Host are separate; see host_build_identity." };
        }

        // A replayed apply reports these recorded outcomes; anything else was attempted and needs explicit recovery.
        internal const string RefusedImportUnchangedStage = "block_import_refused_targets_unchanged";
        // A block_import_xml batch refused at one item whose earlier items were imported again from their before-exports and read back.
        internal const string BatchImportRolledBackStage = "block_import_batch_rolled_back";
        // A Classic tag-table import whose recheck found every captured tag table equal to the before capture (RecheckClassicTagTableImport).
        internal const string HmiRecheckUnchangedStage = "hmi_import_recheck_unchanged";

        /// <summary>What change_restore does with a block import that threw inside Blocks.Import (VerifyRefusedBlockImport) or a Classic
        /// tag-table import (RecheckClassicTagTableImport): "recheck" while it is recovery_required, "readback" once a check ended it
        /// not_applied, or a refused block_import_xml batch rolled_back, null for every other change.</summary>
        internal static string RefusedImportRestoreRoute(string state, bool refusedImport, IEnumerable<JToken> stages) =>
            !refusedImport ? null : state == "recovery_required" ? "recheck"
            : state == "not_applied" && stages.Any(s => (string)s == RefusedImportUnchangedStage || (string)s == HmiRecheckUnchangedStage) ? "readback"
            : state == "rolled_back" && stages.Any(s => (string)s == BatchImportRolledBackStage) ? "readback" : null;

        /// <summary>Whether change_restore admits the archive retrieval: for every other change, and after a recheck that did not
        /// show the targets unchanged in a worker-owned instance. An attached instance only rechecks; a readback only reads.</summary>
        internal static bool AdmitsArchiveRetrieval(string refusedImportRoute, bool ownsPortal) =>
            refusedImportRoute == null || refusedImportRoute == "recheck" && ownsPortal;

        internal static bool IsResolvedOutcome(string state) => state == "applied" || state == "restored" || state == "rolled_back" || state == "not_applied";

        // While a change is in one of these states, its TIA process may hold its unsaved edits: no other checkpoint save may run.
        internal static bool IsUnresolved(string state) => state == "recovery_required" || state == "checkpointing" || state == "applying" || state == "restoring";

        /// <summary>True when the change is already restored and the caller only reports it. The previewHash is checked first.</summary>
        internal static bool RestoreAlreadyDone(string state, string requestedPreviewHash, string previewHash)
        {
            if (requestedPreviewHash != previewHash) throw new BridgeException("PreviewMismatch", "Wrong previewHash.");
            return state == "restored";
        }

        internal static void RequireRestorable(string state, bool ownsPortal, Func<bool> archiveIntact, Func<JObject> view)
        {
            if (!ownsPortal) throw new BridgeException("OwnedSessionRequired", "Automatic archive retrieval is limited to worker-owned TIA instances. The checkpoint archive is available for manual recovery in a user-owned instance.", view());
            if (state != "applied" && state != "recovery_required") throw new BridgeException("InvalidChangeState", "This change has no applied state to recover.");
            if (!archiveIntact()) throw new BridgeException("CheckpointInvalid", "The recorded recovery archive is missing or its hash has changed.");
        }

        internal static void RequireSameAttachment(int? preparedProcessId, int? currentProcessId)
        {
            if (preparedProcessId != currentProcessId) throw new BridgeException("SessionChanged", "Change belongs to a different TIA attachment.");
        }

        internal static void RequireSameProject(string projectPath, string changeProjectPath)
        {
            if (!string.Equals(projectPath, changeProjectPath, StringComparison.OrdinalIgnoreCase)) throw new BridgeException("ProjectChanged", "Change belongs to a different project file.");
        }

        internal static void RequireOffline(string devicePath, bool offline)
        {
            if (!offline) throw new BridgeException("OfflineRequired", "Offline engineering changes require the target to be offline. No disconnect or CPU action was performed: " + devicePath);
        }

        /// <summary>The progress of a change read from its saved journal (change_status after a worker restart), or null while the journal
        /// shows a step in flight (checkpointing, applying, restoring): its outcome is uncertain and progress would read as still running.</summary>
        internal static JObject FromJournal(JObject journal)
        {
            string state = journal?["state"]?.Type == JTokenType.String ? journal.Value<string>("state") : null;
            if (state == null || state == "checkpointing" || state == "applying" || state == "restoring") return null;
            return From(state, journal["stages"] as JArray ?? new JArray(), journal["compile"] as JObject, journal["readbacks"] as JArray);
        }

        internal const string ContentReadbackRole = "block-import-content";
        private const int MaxListedBlocks = 10;

        private static JObject Row(string name, string status) => new JObject { ["milestone"] = name, ["status"] = status };

        // The same status values as before, with the reason a user otherwise had to look up: notRecorded is not a failure.
        private static JObject ReadbackRow(string status, string stage)
        {
            var row = Row("readbackVerified", status);
            row["reason"] = status == "done" ? "Read back after the write (stage " + stage + ")."
                : status == "notRecorded" ? "This change kind checks its result inside the write (for example that the imported objects exist) and records no separate content readback; block_import_xml reads its blocks back only after a compile (compile: true). The compile and the saved project are the remaining checks."
                : status == "skipped" ? "A compile-only change writes nothing to read back."
                : status == "pending" ? "Runs after the write."
                : "The change stopped before a readback.";
            return row;
        }

        // The block rows of block_import_xml content readbacks that were not equal; null when there is none (or no row to name).
        private static JObject[] UnequalContentReadback(JArray readbacks)
        {
            var rows = readbacks?.OfType<JObject>()
                .Where(r => r.Value<string>("role") == ContentReadbackRole && r["equal"]?.Type == JTokenType.Boolean && !r.Value<bool>("equal"))
                .SelectMany(r => (r["blocks"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                .Where(b => b["equal"]?.Type != JTokenType.Boolean || !b.Value<bool>("equal")).ToArray();
            return rows == null || rows.Length == 0 ? null : rows;
        }

        // differs: a block was exported and is not the supplied one; exportFailed: no exported block differs, but TIA refused to export
        // at least one block, which was therefore not compared (other blocks may have compared equal). Both are reported, never failed:
        // TIA imported and compiled the change. The rows stay below the summary's 1 KiB string bound.
        private static JObject ContentReadbackRow(JObject[] rows)
        {
            var row = Row("readbackVerified", rows.Any(r => r["exportFailure"] == null) ? "differs" : "exportFailed");
            row["reason"] = ContentReadbackSentence(rows) + " TIA imported and compiled the change and the readback does not fail it; compare the supplied XML with the re-export (readbacks, role "
                + ContentReadbackRole + ") before relying on it.";
            row["blocks"] = new JArray(rows.Take(MaxListedBlocks).Select(r =>
            {
                var block = new JObject { ["block"] = Clip(r.Value<string>("block"), 128) };
                if (r["exportFailure"] != null) block["exportFailure"] = Clip(r.Value<string>("exportFailure"), 400);
                else block["firstDifference"] = Clip(r.Value<string>("firstDifference"), 400);
                return block;
            }));
            if (rows.Length > MaxListedBlocks) row["blocksOmitted"] = rows.Length - MaxListedBlocks;
            return row;
        }

        private static string ContentReadbackSentence(JObject[] rows)
        {
            var differing = rows.Where(r => r["exportFailure"] == null).ToArray();
            var refused = rows.Where(r => r["exportFailure"] != null).ToArray();
            string Name(JObject r) => "'" + Clip(r.Value<string>("block"), 128) + "'";
            if (differing.Length == 0)
                return "The content readback could not export block " + Name(refused[0]) + " (" + Clip(refused[0].Value<string>("exportFailure"), 300) + "), so its content was not compared"
                    + (refused.Length > 1 ? "; " + (refused.Length - 1) + " more block(s) could not be exported either." : ".");
            return "The content readback found a difference in block " + Name(differing[0]) + ": " + Clip(differing[0].Value<string>("firstDifference"), 300) + "."
                + (differing.Length > 1 ? " " + (differing.Length - 1) + " more block(s) differ." : "")
                + (refused.Length > 0 ? " " + refused.Length + " block(s) could not be exported." : "");
        }

        private static string Clip(string value, int length) => value == null ? "(none)" : value.Length <= length ? value : value.Substring(0, length) + "...";
    }
}
