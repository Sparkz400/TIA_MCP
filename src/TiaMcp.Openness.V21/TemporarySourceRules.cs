#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // source_upsert and type_source_upsert generate their blocks and types through a temporary external source. That source is
    // tool scratch, not part of the user's project: it is removed again right after generation, on success and on failure, so
    // neither the change's final save nor the next change's checkpoint save writes it into the project. Nothing later in the
    // apply reads it: the refresh comparison, the post-save check and the fingerprint read blocks and types only.
    internal static class TemporarySourceRules
    {
        internal const string Role = "temporary-external-source";
        internal const string RemovedStage = "temporary_source_removed";
        internal const string LeftStage = "temporary_source_left_in_project";

        // TiaMcp_<changeId>; a batch item, whose members share the change id, adds its three-digit index (_000, _001).
        internal static string Name(string changeId, int? batchIndex) =>
            "TiaMcp_" + changeId + (batchIndex is int index ? "_" + index.ToString("000", CultureInfo.InvariantCulture) : "");

        // Runs use (create the source, generate from it), then removes every source of the group that was not there before, the
        // before/after comparison of block_read format=generatedSource (OpennessSession.Documents.cs, GenerateSourceFile). The
        // removal runs in finally and never throws: an exception of use propagates unchanged, and a source that could not be
        // removed is named in the row handed to record. A group that cannot be listed before use fails the change, so nothing
        // is created that could not be found again.
        internal static void Run<T>(string name, Func<IEnumerable<T>> current, Func<T, string> nameOf, Action<T> delete, Action use, Action<JObject> record)
        {
            var before = new HashSet<string>(current().Select(nameOf), StringComparer.Ordinal);
            try { use(); }
            finally { record(Remove(name, before, current, nameOf, delete)); }
        }

        internal static JObject Remove<T>(string name, ISet<string> before, Func<IEnumerable<T>> current, Func<T, string> nameOf, Action<T> delete)
        {
            var row = new JObject { ["role"] = Role, ["name"] = name };
            var removed = new JArray();
            var deleteFailures = new JArray();
            JArray left;
            try
            {
                foreach (var source in current().Where(s => !before.Contains(nameOf(s))).ToList())
                {
                    string sourceName = nameOf(source);
                    try { delete(source); removed.Add(sourceName); }
                    // Any failure is recorded, never thrown: this runs while a generation failure may be propagating.
                    catch (Exception error) { deleteFailures.Add(new JObject { ["name"] = sourceName, ["failure"] = error.Message }); }
                }
                left = new JArray(current().Select(nameOf).Where(n => !before.Contains(n)).ToArray());
            }
            catch (Exception error)
            {
                // The group could not be read again: what is left is unknown, so the change's own source is reported as left.
                row["listFailure"] = error.Message;
                left = removed.Any(n => (string)n == name) ? new JArray() : new JArray(name);
            }
            row["removed"] = removed;
            row["leftInProject"] = left;
            if (deleteFailures.Count > 0) row["deleteFailures"] = deleteFailures;
            if (left.Count > 0)
                row["warning"] = "The temporary external source " + string.Join(", ", left.Select(n => (string)n)) + " could not be removed and stays in the PLC's External source files; a save keeps it in the project. Delete it there in TIA Portal.";
            return row;
        }

        // The change's stage from its temporary-source rows: any source left wins over removals; no row with a source, no stage.
        internal static string Stage(JArray readbacks)
        {
            var rows = readbacks.OfType<JObject>().Where(r => r.Value<string>("role") == Role).ToList();
            if (rows.Any(r => (r["leftInProject"] as JArray)?.Count > 0)) return LeftStage;
            return rows.Any(r => (r["removed"] as JArray)?.Count > 0) ? RemovedStage : null;
        }

        // A batch item's rows are the parent's evidence (a member's own readbacks are not reported), each with the item's index.
        internal static void Collect(JArray memberReadbacks, JArray parentReadbacks, int index)
        {
            foreach (var row in memberReadbacks.OfType<JObject>().Where(r => r.Value<string>("role") == Role))
            {
                var copy = (JObject)row.DeepClone();
                copy["index"] = index;
                parentReadbacks.Add(copy);
            }
        }
    }
}
