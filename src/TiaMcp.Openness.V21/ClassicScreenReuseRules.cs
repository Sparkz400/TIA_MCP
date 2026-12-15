#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Model
{
    /// <summary>When hmi_classic_screen_edit may use evidence this worker already holds instead of reading it again
    /// (--enable-fingerprint-reuse; off by default). Each rule returns null when the reuse is allowed, otherwise why not;
    /// the caller then reads as before, so a refused reuse never refuses the change.</summary>
    /// <remarks>
    /// Every rule needs the same TIA process, project path and HMI session generation, and a project TIA reports as saved
    /// (IsModified false) at the same LastModified as when the reused evidence was read (<see cref="FingerprintSaveState"/>).
    /// The worker drops a kept capture before every operation that is not a read of the capture workflow, so its own writes,
    /// saves, opens, closes and attaches never rely on the marker; the marker alone covers edits made outside the worker.
    /// What each reuse still proves and what it rests on is named in the journal (hmiEvidence.reuse).
    /// </remarks>
    internal static class ClassicScreenReuseRules
    {
        /// <summary>hmiEvidence.reuse.beforeCapture: preparation took its "before" capture from the caller's capture receipt.</summary>
        internal const string ReusedCaptureReceipt = "reused-capture-receipt";
        /// <summary>hmiEvidence.reuse.preImportCapture: the pre-import capture was not taken; the prepare capture is the reference.</summary>
        internal const string SkippedPreImport = "skipped-unchanged-since-prepare";
        /// <summary>hmiEvidence.reuse.baselineCompile: no baseline compile ran; the previous change's final compile is the baseline.</summary>
        internal const string ReusedFinalCompile = "reused-previous-final-compile";
        /// <summary>hmiEvidence.admissionContentProof once a deferred proof was settled by the save state instead of the pre-import capture.</summary>
        internal const string SaveStateProof = "save-state-unchanged-since-prepare";
        internal const string BaselineReusedStage = "hmi_baseline_compile_reused";
        internal const string PreImportSkippedStage = "hmi_pre_import_capture_skipped";

        /// <summary>A complete screen capture this worker took (hmi_classic_screen_capture or hmi_content_fingerprint), kept in memory only.</summary>
        internal sealed class CaptureReceipt
        {
            internal string ContentHash, HmiPath, Family, SessionGeneration, Directory, Operation, CapturedAtUtc;
            internal FingerprintSaveState SavedState;
            internal JObject Manifest;
        }

        // Reads of the capture workflow (capture, compose, inspect, tag tables, prepare and status). Every other worker operation drops
        // the kept capture first, so no write, save, open, close, attach or apply of this worker is ever covered by the save-state marker.
        // hmi_classic_tag_tables only exports the named HMI tag tables; on 15 December it ran between the capture and the
        // prepare of a screen edit and dropped the capture, so the prepare captured again (34 s).
        private static readonly HashSet<string> CaptureWorkflowReads = new HashSet<string>(StringComparer.Ordinal)
        {
            "bridge_info", "session_status", "change_status", "discover", "hmi_inspect", "hmi_references", "hmi_capabilities",
            "hmi_classic_tag_references", "hmi_classic_tag_tables", "hmi_classic_screen_compose", "hmi_classic_screen_capture", "hmi_content_fingerprint", "change_prepare",
            // Releases the lease after a dispatched apply, which may have kept its saved capture (KeepAppliedClassicCapture); it writes nothing.
            "mutation_end"
        };

        /// <summary>Whether the worker keeps its last screen capture across this operation.</summary>
        internal static bool KeepsCapture(string operation) => operation != null && CaptureWorkflowReads.Contains(operation);

        /// <summary>A receipt is kept only for a usable capture of the kind's scope (by default the screen scope) of a project that was
        /// saved, in the same saved state, both before and after the capture (a capture that left the project modified, or ran across a
        /// save, is not kept). hmi_classic_import keeps captures of its tag-tables-only scope (ClassicImportReuseRules).</summary>
        internal static bool Keeps(FingerprintSaveState before, FingerprintSaveState after, JObject manifest,
            string kind = ScreenKind, string policy = HmiPreservationRules.ClassicScreenPolicy)
            => before != null && before.SameSavedStateAs(after) && Usable(kind, policy, manifest);

        /// <summary>Why preparation may not take its "before" capture from the kept receipt, or null when it may. For hmi_classic_import
        /// expectedContentHash may also be the target table's own hash (ClassicImportReuseRules.Matches) and the policy is its scope.</summary>
        internal static string CaptureRefusal(bool enabled, CaptureReceipt receipt, string expectedContentHash, string hmiPath, string family,
            string sessionGeneration, FingerprintSaveState now, string kind = ScreenKind, string targetObjectPath = null, string policy = HmiPreservationRules.ClassicScreenPolicy)
        {
            if (!enabled) return "Reuse is off; start the Host with --enable-fingerprint-reuse to use it.";
            if (receipt == null) return "This worker keeps no HMI capture: none was taken, or a later operation dropped it.";
            if (receipt.Manifest?.Value<string>("scopePolicy") != policy) return "The kept capture has another scope policy than this change.";
            if (!ClassicImportReuseRules.Matches(kind, receipt.Manifest, targetObjectPath, expectedContentHash))
                return "The kept capture has another content hash than expectedContentHash.";
            if (!string.Equals(receipt.HmiPath, hmiPath, StringComparison.Ordinal) || !string.Equals(receipt.Family, family, StringComparison.Ordinal))
                return "The kept capture belongs to another HMI target.";
            if (string.IsNullOrEmpty(sessionGeneration) || !string.Equals(receipt.SessionGeneration, sessionGeneration, StringComparison.Ordinal))
                return "The HMI session generation changed since the capture (attach, open, close or restore).";
            if (now == null || !now.Saved) return "The project has unsaved edits now, or its save state cannot be read.";
            if (!now.SameSavedStateAs(receipt.SavedState)) return "The project was saved, moved or reopened since the capture.";
            if (!Usable(kind, policy, receipt.Manifest)) return "The kept capture is not a complete capture of this change's scope.";
            return null;
        }

        /// <summary>Why the copies of the kept capture's exports may not stand for a fresh capture, or null: every artifact must be
        /// copied with its recorded SHA-256, and the recorded per-artifact hashes must reproduce the content hash.</summary>
        internal static string CopyRefusal(JObject manifest, IDictionary<string, string> copiedSha256)
        {
            var artifacts = manifest?["artifacts"] as JObject;
            if (artifacts == null || copiedSha256 == null || artifacts.Count != copiedSha256.Count) return "The copied exports do not match the kept capture.";
            foreach (var artifact in artifacts.Properties())
                if (!copiedSha256.TryGetValue(artifact.Name, out string hash) || !string.Equals(hash, artifact.Value.Value<string>("sha256"), StringComparison.OrdinalIgnoreCase))
                    return "A copied export differs from the kept capture: " + artifact.Name;
            string recomputed;
            try
            {
                recomputed = HmiPreservationRules.ScopeHash(manifest.Value<string>("family"), artifacts.Properties().ToDictionary(p => p.Name,
                    p => p.Value.Value<string>("contentSha256") ?? p.Value.Value<string>("sha256"), StringComparer.Ordinal), true, manifest.Value<string>("scopePolicy"));
            }
            catch (ArgumentException error) { return "The kept capture's hashes are unusable: " + error.Message; }
            return string.Equals(recomputed, manifest.Value<string>("contentHash"), StringComparison.Ordinal) ? null : "The kept capture's hashes do not reproduce its content hash.";
        }

        private const string ScreenKind = "hmi_classic_screen_edit";

        private static bool Usable(string kind, string policy, JObject manifest)
            => manifest != null && !(manifest["nativeFailure"] is JObject) && !string.IsNullOrEmpty(manifest.Value<string>("contentHash"))
                && string.Equals(manifest.Value<string>("contentHash"), manifest.Value<string>("observedArtifactsHash"), StringComparison.Ordinal)
                && policy != null && manifest.Value<string>("scopePolicy") == policy
                && HmiEngineeringRules.ScopeAccepted(kind, manifest);

        /// <summary>The previous change this worker applied, as the baseline compile reuse needs it.</summary>
        internal sealed class AppliedChange
        {
            internal string ChangeId, Kind, State, HmiPath, Family, SessionGeneration;
            internal JObject Compilation;
            /// <summary>The save state the change left the project in (RecordToolLeftSaveState).</summary>
            internal FingerprintSaveState LeftState;
        }

        /// <summary>Why the baseline compile may not reuse the previous change's final compile, or null when it may: the previous
        /// change is the one this worker last left the project with, an applied screen edit of the same HMI with a complete,
        /// error-free final compile, and the project is unchanged since its save (same saved state right before this checkpoint
        /// save and still unmodified now). With errors a fresh compile stays the reference: a kept error row could hide one
        /// the write brings back, and TIA itself answers from its last result only after an error-free compile
        /// (<see cref="ClassicScreenCompileRules.GenerationSkippedText"/>).</summary>
        internal static string BaselineRefusal(bool enabled, AppliedChange previous, string lastLeftChangeId, string hmiPath, string family,
            string sessionGeneration, FingerprintSaveState beforeCheckpoint, FingerprintSaveState now)
        {
            if (!enabled) return "Reuse is off; start the Host with --enable-fingerprint-reuse to use it.";
            if (previous == null || string.IsNullOrEmpty(lastLeftChangeId) || previous.ChangeId != lastLeftChangeId)
                return "The project was last left by another operation than an applied change of this worker.";
            if (previous.Kind != "hmi_classic_screen_edit" || previous.State != "applied") return "The previous change is not an applied Classic screen edit.";
            if (!string.Equals(previous.HmiPath, hmiPath, StringComparison.Ordinal) || !string.Equals(previous.Family, family, StringComparison.Ordinal))
                return "The previous change compiled another HMI.";
            if (string.IsNullOrEmpty(sessionGeneration) || !string.Equals(previous.SessionGeneration, sessionGeneration, StringComparison.Ordinal))
                return "The HMI session generation changed since the previous change.";
            if (!ClassicScreenCompileRules.Completed(previous.Compilation) || ClassicScreenCompileRules.IsTransientPathFailure(previous.Compilation))
                return "The previous final compile is not complete.";
            if (previous.Compilation.Value<int?>("errorCount") != 0) return "The previous final compile reported errors; a fresh compile is the reference.";
            if (beforeCheckpoint == null || !beforeCheckpoint.SameSavedStateAs(previous.LeftState))
                return "The project changed or was saved since the previous change left it.";
            if (now == null || !now.Saved) return "The project has unsaved edits after the checkpoint.";
            return null;
        }

        /// <summary>The baseline taken from the previous final compile: its counters, rows and scope only, marked as reused.</summary>
        internal static JObject ReusedBaseline(AppliedChange previous)
        {
            var compilation = previous.Compilation;
            var baseline = new JObject { ["errorCount"] = compilation["errorCount"]?.DeepClone(), ["warningCount"] = compilation["warningCount"]?.DeepClone(),
                ["targets"] = compilation["targets"]?.DeepClone(), ["compileScope"] = compilation["compileScope"]?.DeepClone(), ["runtimeVerified"] = false };
            ClassicScreenCompileRules.Annotate(baseline);
            baseline["reusedFrom"] = new JObject { ["changeId"] = previous.ChangeId, ["source"] = ReusedFinalCompile,
                ["note"] = "No compile ran before this write. These are the rows of the final compile of the change that last saved this project, which is unchanged since that save (same TIA process, path, save time and session generation; no unsaved edits)." };
            return baseline;
        }

        /// <summary>Why the pre-import capture must be taken, or null when it may be skipped: the admission deferred its content
        /// proof (same saved state as at preparation), the baseline compile generated nothing (TIA's cached answer) or did not run
        /// (reused), it was not retried, and the project is still in the saved state it had right before the checkpoint save.
        /// A real compile always keeps the capture: it may change generated screen content.</summary>
        internal static string PreImportRefusal(bool enabled, string admissionContentProof, bool baselineReused, bool baselineSkippedGeneration,
            bool baselineRetried, FingerprintSaveState beforeCheckpoint, FingerprintSaveState now)
        {
            if (!enabled) return "Reuse is off; start the Host with --enable-fingerprint-reuse to use it.";
            if (admissionContentProof != ClassicScreenAdmissionRules.Deferred) return "The admission did not defer its content proof (the project was not in its prepared saved state).";
            if (baselineRetried) return "The baseline compile was retried after a path failure.";
            if (!baselineReused && !baselineSkippedGeneration) return "The baseline compile generated the HMI and may have changed screen content.";
            if (beforeCheckpoint == null || !beforeCheckpoint.Saved) return "The project had unsaved edits at the checkpoint.";
            if (now == null || !now.Saved) return "The project has unsaved edits after the baseline compile.";
            return null;
        }

        /// <summary>What a skipped pre-import capture leaves the change resting on; recorded with the skip.</summary>
        internal const string PreImportSkipNote = "The pre-import capture was not taken: the project kept the saved state it had at preparation (same TIA process, path and save time, no unsaved edits), and the baseline compile generated nothing. " +
            "The prepare capture is the reference for the unrelated-content check and rollback. The screens this change overwrites are covered by that save-state marker alone: an edit to them made since preparation without saving would show as unsaved edits and keeps the capture.";
    }

    /// <summary>With --enable-fingerprint-reuse, the pre-import and "after" captures of hmi_classic_screen_edit export only the edited
    /// objects and the objects whose export names one of them (a screen that uses an edited template, opens an edited pop-up or
    /// activates an edited screen); every other entry is carried over from the reference capture (before, or pre-import for "after")
    /// without exporting it again. The manifest keeps the full artifact set, the screen scope policy and the full content hash, so the
    /// stale check, the unrelated-content check, the after-save fingerprint, the next preparation's reuse and terminal reconciliation
    /// compare as before. On 15 December each of these captures exported 140 objects in 34 s.</summary>
    /// <remarks>Coverage reduction: an object outside that set that changed between the reference capture and this one (by the
    /// write, the compile or an edit outside the worker) is not detected by these two captures. A Classic screen import writes only
    /// its own screen; edits outside the worker change the save state, which the reuse rules check. The reduction carries across a
    /// chain, since the next preparation copies the kept "after" capture (KeepAppliedClassicCapture). The failure, rollback, compile
    /// retry, recovery and terminal reconciliation captures stay full and compare every object, so a missed drift refuses there.</remarks>
    internal static class ClassicScreenCaptureScope
    {
        internal const string Note = "Assembled capture (--enable-fingerprint-reuse): the objects listed in hmiEvidence.captureScope were exported; every other screen, template and pop-up is carried over from the reference capture with its recorded hashes and was not exported again. The failure, rollback, recovery and terminal-reconciliation captures export every object.";

        /// <summary>Whether this capture stage is assembled.</summary>
        internal static bool Applies(bool enabled, string kind, string stage) => enabled && kind == "hmi_classic_screen_edit" && (stage == "pre-import" || stage == "after");

        /// <summary>The objects exported by an assembled capture, with why: the edited objects, and every object of the reference
        /// capture whose export contains an edited object's exact name as an element value or an attribute value.</summary>
        internal static JArray Objects(IEnumerable<string> editedPaths, IEnumerable<string> editedNames, JObject reference, Func<string, string> readExport)
        {
            var edited = new HashSet<string>(editedPaths, StringComparer.Ordinal);
            var rows = new JArray(edited.OrderBy(p => p, StringComparer.Ordinal).Select(p => (object)new JObject { ["path"] = p, ["reason"] = "edited" }).ToArray());
            var tokens = editedNames.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal)
                .SelectMany(n => new[] { (n, ">" + System.Security.SecurityElement.Escape(n) + "<"), (n, "\"" + System.Security.SecurityElement.Escape(n) + "\"") }).ToArray();
            foreach (var artifact in ((reference?["artifacts"] as JObject) ?? new JObject()).Properties().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                if (edited.Contains(artifact.Name)) continue;
                string text = readExport(artifact.Value.Value<string>("path"));
                var names = tokens.Where(t => text.IndexOf(t.Item2, StringComparison.Ordinal) >= 0).Select(t => t.Item1).Distinct(StringComparer.Ordinal).ToArray();
                if (names.Length > 0) rows.Add(new JObject { ["path"] = artifact.Name, ["reason"] = "references", ["names"] = new JArray(names) });
            }
            return rows;
        }

        /// <summary>The entry an assembled capture carries over for identity, or null when it must export it: a listed object, or one
        /// the reference capture does not hold.</summary>
        internal static JObject Carried(ISet<string> exported, JObject reference, string identity)
            => exported.Contains(identity) || !(reference?["artifacts"]?[identity] is JObject kept) ? null : (JObject)kept.DeepClone();
    }
}
