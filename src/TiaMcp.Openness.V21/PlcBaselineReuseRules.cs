#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // The baseline compile of a PLC block change may reuse the final compile of the change this worker last left the project
    // with (15 December 2026: every block_import_xml and source_upsert apply compiled the PLC again right after the previous
    // change's clean compile, in the same saved state). Errors are reported again on every compile (CompileBaselineRules), so
    // an error-free final compile in an unchanged saved state is what a fresh baseline would report; warnings never decide
    // these kinds (CompileBaselineRules.Accepts). The tag-table import, which fails on warnings, and HMI kinds are not covered.
    internal static class PlcBaselineReuseRules
    {
        internal const string Source = "previousChangeFinalCompile";

        /// <summary>Kinds whose baseline and final compile are the selected PLC's software compile (CompileEngineeringChange).</summary>
        internal static readonly HashSet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) {
            "block_import_xml", "source_upsert", "graph_import", "graphical_typed_edit", "graphical_operand_set", "graphical_network_patch",
            "graphical_network_insert", "call_parameter_set", "call_connection_set" };

        internal sealed class AppliedChange
        {
            internal string ChangeId, Kind, State;
            internal bool Safety;
            internal JObject Compilation;
            /// <summary>The save state the change left the project in (RecordToolLeftSaveState).</summary>
            internal FingerprintSaveState LeftState;
        }

        /// <summary>Why the baseline compile must run, or null when the previous change's final compile serves as the baseline.</summary>
        internal static string Refusal(bool enabled, string kind, bool safety, AppliedChange previous, string lastLeftChangeId, string plcPath,
            FingerprintSaveState beforeCheckpoint, FingerprintSaveState now)
        {
            if (!enabled) return "Reuse is off; start the Host with --enable-fingerprint-reuse to use it.";
            if (!Kinds.Contains(kind) || safety) return "This kind compiles another scope or judges warnings; it always compiles its baseline.";
            if (previous == null || string.IsNullOrEmpty(lastLeftChangeId) || previous.ChangeId != lastLeftChangeId)
                return "The project was last left by another operation than an applied change of this worker.";
            if (previous.State != "applied" || !Kinds.Contains(previous.Kind) || previous.Safety)
                return "The previous change is not an applied standard PLC block change.";
            if (!CompilationEvidenceRules.IsCompleted(previous.Compilation) || !CompilationEvidenceRules.IsSuccessful(previous.Compilation))
                return "The previous final compile is missing, incomplete or reported errors; a fresh compile is the reference.";
            var targets = ((JArray)previous.Compilation["targets"]).OfType<JObject>().Select(t => t.Value<string>("target")).ToArray();
            if (string.IsNullOrEmpty(plcPath) || targets.Length != 1 || !string.Equals(targets[0], plcPath, StringComparison.Ordinal))
                return "The previous change compiled another PLC.";
            if (beforeCheckpoint == null || !beforeCheckpoint.SameSavedStateAs(previous.LeftState))
                return "The project changed or was saved since the previous change left it.";
            if (now == null || !now.Saved) return "The project has unsaved edits after the checkpoint.";
            return null;
        }

        /// <summary>The baseline taken from the previous final compile: its counters and rows only, marked as reused.</summary>
        internal static JObject Reused(AppliedChange previous) => new JObject {
            ["errorCount"] = previous.Compilation["errorCount"]?.DeepClone(), ["warningCount"] = previous.Compilation["warningCount"]?.DeepClone(),
            ["targets"] = previous.Compilation["targets"].DeepClone(),
            ["reusedFrom"] = new JObject { ["changeId"] = previous.ChangeId, ["source"] = Source,
                ["note"] = "No compile ran before this write. These are the rows of the error-free final compile of the change that last saved this project, which is unchanged since that save (same TIA process, path and save time; no unsaved edits). Warning rows of that change's own blocks may be listed as resolved after this write: TIA reports a warning only when it recompiles the object. Errors are the same as a fresh compile would report." } };
    }
}
