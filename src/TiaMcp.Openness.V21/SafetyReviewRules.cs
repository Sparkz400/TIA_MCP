#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>The review record of one safety change (safety-change-review.v1): which F-blocks and networks changed, the safety
    /// signatures before and after, and the reminder that the person accepts the change in TIA. Pure: it compares exported XML and
    /// signature rows and never calls native APIs. It is a reading aid for that review, not a validation or an acceptance.</summary>
    internal static class SafetyReviewRules
    {
        internal const string Schema = "safety-change-review.v1";

        /// <summary>Network differences of one block, matched by content in order (TIA renumbers network IDs on import, so IDs are not
        /// identity). Networks are compared by language, title and rendered text; an unmatched pair at the same place is "changed".</summary>
        internal static JObject BlockChanges(XDocument before, XDocument after, string culture = null)
        {
            var old = before == null ? Array.Empty<GraphicalNetworkText.Network>() : GraphicalNetworkText.Render(before, culture, int.MaxValue);
            var now = after == null ? Array.Empty<GraphicalNetworkText.Network>() : GraphicalNetworkText.Render(after, culture, int.MaxValue);
            string Key(GraphicalNetworkText.Network n) => (n.Language ?? "") + "\n" + (n.Title ?? "") + "\n" + (n.Comment ?? "") + "\n" + n.Text;
            var a = old.Select(Key).ToArray();
            var b = now.Select(Key).ToArray();
            // Longest common subsequence of network contents.
            var lcs = new int[a.Length + 1, b.Length + 1];
            for (int i = a.Length - 1; i >= 0; i--)
                for (int j = b.Length - 1; j >= 0; j--)
                    lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            var rows = new JArray();
            int unchanged = 0, x = 0, y = 0;
            var removed = new List<GraphicalNetworkText.Network>();
            var added = new List<GraphicalNetworkText.Network>();
            void Flush()
            {
                int paired = Math.Min(removed.Count, added.Count);
                for (int k = 0; k < paired; k++) rows.Add(Row("changed", removed[k], added[k]));
                foreach (var n in removed.Skip(paired)) rows.Add(Row("removed", n, null));
                foreach (var n in added.Skip(paired)) rows.Add(Row("added", null, n));
                removed.Clear(); added.Clear();
            }
            while (x < a.Length || y < b.Length)
            {
                if (x < a.Length && y < b.Length && a[x] == b[y]) { Flush(); unchanged++; x++; y++; }
                else if (y < b.Length && (x == a.Length || lcs[x, y + 1] >= lcs[x + 1, y])) added.Add(now[y++]);
                else removed.Add(old[x++]);
            }
            Flush();
            string oldInterface = before == null ? null : GraphicalNetworkText.RenderInterface(before, culture, int.MaxValue)?.Text;
            string newInterface = after == null ? null : GraphicalNetworkText.RenderInterface(after, culture, int.MaxValue)?.Text;
            return new JObject { ["networksBefore"] = old.Length, ["networksAfter"] = now.Length, ["unchangedNetworks"] = unchanged, ["networkChanges"] = rows,
                ["interfaceChanged"] = !string.Equals(oldInterface, newInterface, StringComparison.Ordinal),
                ["interfaceBefore"] = oldInterface == newInterface ? null : oldInterface, ["interfaceAfter"] = oldInterface == newInterface ? null : newInterface };
        }

        private static JObject Row(string status, GraphicalNetworkText.Network before, GraphicalNetworkText.Network after) => new JObject
        {
            ["status"] = status, ["numberBefore"] = before?.Number, ["numberAfter"] = after?.Number,
            ["language"] = (after ?? before).Language, ["title"] = (after ?? before).Title,
            ["textBefore"] = before?.Text, ["textAfter"] = after?.Text,
        };

        /// <summary>Signature rows of ReadSafety ({type, value}) before and after, by type; changed is true when a value differs or a type appears or disappears.</summary>
        internal static JArray SignatureChanges(JObject safetyBefore, JObject safetyAfter)
        {
            var before = Signatures(safetyBefore);
            var after = Signatures(safetyAfter);
            return new JArray(before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal).OrderBy(type => type, StringComparer.Ordinal).Select(type =>
            {
                before.TryGetValue(type, out var old); after.TryGetValue(type, out var now);
                return new JObject { ["type"] = type, ["before"] = old?.DeepClone(), ["after"] = now?.DeepClone(), ["changed"] = !JToken.DeepEquals(old, now) };
            }));
        }

        private static Dictionary<string, JToken> Signatures(JObject safety)
        {
            var result = new Dictionary<string, JToken>(StringComparer.Ordinal);
            foreach (var row in (safety?["signatures"] as JArray ?? new JArray()).OfType<JObject>())
                if (row["type"]?.Type == JTokenType.String) result[row.Value<string>("type")] = row["value"];
            return result;
        }

        /// <summary>The review record. blocks: one row per F-block with name, path, action (changed, created, deleted) and the BlockChanges fields.</summary>
        internal static JObject Review(string changeId, string kind, string plcPath, JArray blocks, JObject safetyBefore, JObject safetyAfter, string observedAtUtc)
        {
            var signatures = SignatureChanges(safetyBefore, safetyAfter);
            return new JObject
            {
                ["schema"] = Schema, ["changeId"] = changeId, ["kind"] = kind, ["plcPath"] = plcPath, ["observedAtUtc"] = observedAtUtc,
                ["blocks"] = blocks ?? new JArray(),
                ["signatures"] = signatures,
                ["signaturesChanged"] = signatures.Any(row => row.Value<bool>("changed")),
                ["loggedOnAfter"] = safetyAfter?["isLoggedOn"]?.DeepClone(),
                ["acceptanceRequired"] = true,
                ["acceptance"] = SafetyEditRules.AcceptanceStatement,
                ["scope"] = "Network differences compare the rendered text of the exported networks before and after the change (block_read render=text); the native XML exports beside this record stay authoritative. Signatures are the offline values TIA reports; their meaning is TIA's.",
            };
        }

        /// <summary>The review as plain text for a person, next to the JSON record.</summary>
        internal static string Text(JObject review)
        {
            var text = new StringBuilder();
            text.AppendLine("Safety change review " + review.Value<string>("changeId") + " (" + review.Value<string>("kind") + ")");
            text.AppendLine("PLC: " + review.Value<string>("plcPath"));
            text.AppendLine();
            text.AppendLine("Safety signatures (offline):");
            foreach (var row in (review["signatures"] as JArray ?? new JArray()).OfType<JObject>())
                text.AppendLine("  " + row.Value<string>("type") + ": " + Value(row["before"]) + " -> " + Value(row["after"]) + (row.Value<bool>("changed") ? "  CHANGED" : "  unchanged"));
            text.AppendLine();
            foreach (var block in (review["blocks"] as JArray ?? new JArray()).OfType<JObject>())
            {
                text.AppendLine("F-block " + block.Value<string>("name") + " (" + block.Value<string>("action") + ", " + block.Value<string>("programmingLanguage") + ")");
                if (block.Value<bool?>("interfaceChanged") == true) text.AppendLine("  Interface changed.");
                foreach (var change in (block["networkChanges"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    text.AppendLine("  Network " + (Value(change["numberAfter"]) is var after && after != "-" ? after : Value(change["numberBefore"])) + " " + change.Value<string>("status")
                        + (string.IsNullOrWhiteSpace(change.Value<string>("title")) ? "" : ": " + change.Value<string>("title")));
                    // An added or removed network has no text on one side: in memory a JValue of type String holding null, not JTokenType.Null.
                    if (change.Value<string>("textBefore") is string removed) foreach (var line in removed.Split('\n')) text.AppendLine("    - " + line.TrimEnd('\r'));
                    if (change.Value<string>("textAfter") is string added) foreach (var line in added.Split('\n')) text.AppendLine("    + " + line.TrimEnd('\r'));
                }
                if (block["unchangedNetworks"] != null) text.AppendLine("  Unchanged networks: " + block.Value<int>("unchangedNetworks"));
                text.AppendLine();
            }
            foreach (var detail in (review["details"] as JArray ?? new JArray()).OfType<JObject>())
                text.AppendLine("Detail " + detail.Value<string>("role") + ": " + detail.ToString(Newtonsoft.Json.Formatting.None));
            if (review["details"] is JArray { Count: > 0 }) text.AppendLine();
            text.AppendLine("ACCEPTANCE REQUIRED: " + review.Value<string>("acceptance"));
            return text.ToString();
        }

        private static string Value(JToken token) => token == null || token.Type == JTokenType.Null ? "-" : token.ToString(Newtonsoft.Json.Formatting.None).Trim('"');
    }
}
