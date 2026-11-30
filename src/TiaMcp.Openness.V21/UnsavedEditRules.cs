#nullable disable
using System;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>The save state a change, save or project-dirtying read of this worker session left a project in.</summary>
    internal sealed class ToolLeftSaveState
    {
        internal readonly FingerprintSaveState State;
        internal readonly string Source, ChangeId, Kind;

        internal ToolLeftSaveState(FingerprintSaveState state, string source, string changeId, string kind)
        { State = state; Source = source; ChangeId = changeId; Kind = kind; }
    }

    // change_apply's checkpointSave saves every unsaved edit of the project, also those the user made in the TIA editor at the same
    // time. This says, at change_prepare and again right before the checkpoint save, whether such edits are there.
    //
    // Signal: TIA's Project.IsModified and Project.LastModified (FingerprintSaveState), read the same way for every change kind.
    // Change fingerprints are not compared: hmi_classic_screen_edit fingerprints its screen scope (ClassicScreenCapturedFingerprint),
    // the other kinds the project content (EngineeringFingerprint), so the values of two kinds can never be compared.
    // A save changes LastModified, so a save this worker did not record still separates the edits made before it from those after it.
    internal static class UnsavedEditRules
    {
        internal const string Signal = "TIA's Project.IsModified and Project.LastModified, compared with the values the last change_apply, project_save or project-dirtying read of this worker session left for this project in this TIA process; the same for every change kind (change fingerprints differ by kind and are not compared).";

        /// <summary>now: the project's current save state; left: what this worker session last left it in (or null).
        /// moment: "prepare" (change_prepare), "checkpoint" (change_apply, right before its checkpoint save) or "save" (project_save).</summary>
        internal static JObject Assess(FingerprintSaveState now, ToolLeftSaveState left, string moment)
        {
            if (now == null) throw new ArgumentNullException(nameof(now));
            // A record of another TIA process or project says nothing about this one.
            if (left != null && (left.State == null || left.State.ProcessId == null || left.State.ProcessId != now.ProcessId
                || !string.Equals(left.State.ProjectPath, now.ProjectPath, StringComparison.OrdinalIgnoreCase))) left = null;
            bool? notByThisTool;
            string basis;
            if (!now.IsModified) { notByThisTool = false; basis = "noUnsavedEdits"; }
            else if (left == null) { notByThisTool = true; basis = "noChangeOfThisSession"; }
            else if (!string.Equals(left.State.LastModified, now.LastModified, StringComparison.Ordinal)) { notByThisTool = true; basis = "savedSinceThisSessionLeftIt"; }
            else if (!left.State.IsModified) { notByThisTool = true; basis = "thisSessionLeftItSaved"; }
            else { notByThisTool = null; basis = "thisSessionLeftUnsavedEdits"; }
            return new JObject
            {
                ["moment"] = moment,
                ["isModified"] = now.IsModified,
                ["lastModified"] = now.LastModified,
                ["unsavedEditsNotByThisTool"] = notByThisTool,
                ["basis"] = basis,
                ["lastLeftByThisSession"] = left == null ? null : new JObject
                {
                    ["source"] = left.Source, ["changeId"] = left.ChangeId, ["kind"] = left.Kind,
                    ["isModified"] = left.State.IsModified, ["lastModified"] = left.State.LastModified
                },
                ["note"] = Note(basis, moment)
            };
        }

        private static string Note(string basis, string moment)
        {
            string saves = moment == "checkpoint"
                ? " checkpointSave saved them into the project and its recovery archive before this change; restoring the archive keeps them."
                : moment == "save" ? " project_save saved them with the rest of the project."
                : " Applying this change with checkpointSave=true saves them into the project and its recovery archive. Ask the user whether those edits may be saved before applying.";
            switch (basis)
            {
                case "noUnsavedEdits": return "The project had no unsaved edits, so no edit of someone else is saved with it.";
                case "noChangeOfThisSession": return "The project has unsaved edits that no change, save or recorded read of this worker session left in this TIA process: most likely the TIA editor, another Openness client or an earlier session made them." + saves;
                case "savedSinceThisSessionLeftIt": return "The project has unsaved edits made after it was saved outside this worker session (its last-saved time changed): they are not this tool's." + saves;
                case "thisSessionLeftItSaved": return "This worker session last left the project saved; the unsaved edits came later, from the TIA editor or another client." + saves;
                default: return "This worker session itself left unsaved edits (a change applied with save=false, a failed change or a read that modifies the project); edits made on top of them cannot be told apart through the save state." + saves;
            }
        }
    }
}
