using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;

namespace TiaMcp.Openness.V21
{
    // Unsaved edits a checkpoint save would persist although this tool did not make them (UnsavedEditRules).
    internal sealed partial class OpennessSession
    {
        // Per project path: the save state this worker session last left it in. Records of another TIA process are ignored by the rules.
        private readonly Dictionary<string, ToolLeftSaveState> _toolLeftSaveStates = new Dictionary<string, ToolLeftSaveState>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Records the project's save state as this worker session leaves it. Never fails the operation that calls it.</summary>
        private void RecordToolLeftSaveState(Project project, string source, string changeId = null, string kind = null)
        {
            try
            {
                var state = ProjectSaveState(project);
                if (!string.IsNullOrEmpty(state.ProjectPath)) _toolLeftSaveStates[state.ProjectPath] = new ToolLeftSaveState(state, source, changeId, kind);
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { /* A closed or disposed project leaves no record; the next assessment reports what it finds. */ }
        }

        /// <summary>A read that left a saved project modified (some native exports do) records that this tool modified it.</summary>
        private void RecordIfThisReadModified(Project project, bool modifiedBefore, string source)
        {
            if (modifiedBefore) return;
            bool modifiedAfter;
            try { modifiedAfter = project.IsModified; }
            catch (Exception error) when (!(error is OutOfMemoryException)) { return; }
            if (modifiedAfter) RecordToolLeftSaveState(project, source);
        }

        /// <summary>Whether the project's unsaved edits are not this tool's; a failed read is reported, never thrown.</summary>
        private JObject AssessUnsavedEdits(Project project, string moment)
        {
            try
            {
                var now = ProjectSaveState(project);
                _toolLeftSaveStates.TryGetValue(now.ProjectPath ?? "", out var left);
                return UnsavedEditRules.Assess(now, left, moment);
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                return new JObject { ["moment"] = moment, ["unsavedEditsNotByThisTool"] = null, ["basis"] = "saveStateUnavailable", ["note"] = "The project's save state could not be read: " + error.Message };
            }
        }
    }
}
