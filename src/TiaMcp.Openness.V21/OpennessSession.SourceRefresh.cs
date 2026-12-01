using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // #216: after a compiled source_upsert, compare each existing block's native export before and after, so a refresh
        // from unchanged source shows whether number, interface or body changed. An observation, not a verdict: compiler
        // findings are compared by compile.baselineComparison, and no cause is inferred. A batch compares every item's
        // blocks in that item's own group; each row then names the item's index.
        private void CompareSourceRefresh(EngineeringChange change)
        {
            var plc = SelectPlc(change.Selector);
            var blocks = new JArray();
            foreach (var target in change.BatchMembers ?? new List<EngineeringChange> { change })
            {
                var find = CreateBlockFinder(plc, target);
                foreach (var backup in target.Backups.OfType<JObject>().Where(b => b["blockName"] != null))
                {
                    var row = CompareRefreshedBlock(target, find, backup);
                    if (target.BatchIndex is int index) row["index"] = index;
                    blocks.Add(row);
                }
            }
            var present = blocks.OfType<JObject>().Where(b => b.Value<bool>("present") && b.Value<string>("comparison") != "notComparable").ToList();
            change.Readbacks.Add(new JObject { ["role"] = "source-refresh-comparison", ["blocks"] = blocks,
                ["logicChanged"] = present.Any(b => !b.Value<bool>("bodyUnchanged")),
                ["interfaceChanged"] = present.Any(b => !b.Value<bool>("interfaceUnchanged")),
                ["numbersPreserved"] = present.All(b => b.Value<string>("numberBefore") == b.Value<string>("numberAfter")),
                ["note"] = "Native exports before and after, compared without serialization IDs and token UIds; body ignores NewLine/Blank layout tokens, which layoutUnchanged reports. Compiler findings that disappeared or remained are in compile.baselineComparison; neither proves a cause." });
            change.Stages.Add("source_refresh_compared");
        }

        private static JObject CompareRefreshedBlock(EngineeringChange target, Func<string, bool, BlockEntry> find, JObject backup)
        {
            string name = backup.Value<string>("blockName");
            var block = find(name, false);
            if (block == null) return new JObject { ["blockName"] = name, ["present"] = false };
            if (backup.Value<string>("role") == "generated-source")
            {
                // The block was inconsistent before the change, so only its generated source exists as "before"; a native
                // XML comparison is impossible. The block's state after the change is recorded as observed.
                var row = new JObject { ["blockName"] = name, ["present"] = true, ["before"] = backup["artifact"].DeepClone(), ["beforeFormat"] = "generatedSource",
                    ["consistentAfter"] = block.Item.IsConsistent, ["comparison"] = "notComparable" };
                if (block.Item.IsConsistent)
                {
                    string exported = Path.Combine(target.Directory, "after-refresh-" + Guid.NewGuid().ToString("N") + ".xml");
                    block.Item.Export(new FileInfo(exported), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                    row["after"] = ChangeArtifact(exported);
                }
                return row;
            }
            string after = Path.Combine(target.Directory, "after-refresh-" + Guid.NewGuid().ToString("N") + ".xml");
            block.Item.Export(new FileInfo(after), ExportOptions.WithDefaults, DocumentInfoOptions.None);
            var old = SourceRefreshRules.Parts(File.ReadAllText(backup["artifact"].Value<string>("path")));
            var now = SourceRefreshRules.Parts(File.ReadAllText(after));
            return new JObject { ["blockName"] = name, ["present"] = true,
                ["numberBefore"] = old.Number, ["numberAfter"] = now.Number,
                ["interfaceUnchanged"] = old.Interface == now.Interface, ["bodyUnchanged"] = old.Body == now.Body, ["layoutUnchanged"] = old.Formatted == now.Formatted,
                ["before"] = backup["artifact"].DeepClone(), ["after"] = ChangeArtifact(after) };
        }
    }
}
