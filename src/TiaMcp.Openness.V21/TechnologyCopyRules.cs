#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of the to_copy change kind (OpennessSession.TechnologyCopy.cs): payload shape, the safety refusal, the copy
    /// plan (names against the PLC's blocks and technology objects, requested DB numbers and the deterministic allocation of the
    /// rest), the target group path and the sampled parameter comparison. Siemens-free, so
    /// tests/TiaMcp.HardwareEngineering.Tests/TechnologyCopyChecks.cs runs them offline.
    /// </summary>
    internal static class TechnologyCopyRules
    {
        internal const int MaxCopies = 32;
        internal const int MaxCompareParameters = 64;
        // DB numbers valid on S7-1200 and S7-1500 alike; TIA still validates the number on assignment and apply reads it back.
        internal const int MinNumber = 1, MaxNumber = 59999;
        // Default parameter sample: this many complete scalar values, plus the first array element and the first non-scalar value.
        internal const int SampleScalars = 24;

        internal static readonly string[] PayloadFields = { "technologyPath", "name", "copies", "targetGroupPath", "createTargetGroup",
            "keepDriveConnection", "acknowledgeSharedDriveConnection", "replaceExisting", "compareParameters" };
        private static readonly string[] CopyFields = { "name", "number" };

        internal const string NumberingRule = "Requested numbers are used as given; every other copy, and every child object CreateFrom copies with it, takes "
            + "in payload order the lowest DB number from 1 to 59999 that no data block (any scope, system groups included), no technology object "
            + "(children included) and no other copy uses. A technology object that replaceExisting deletes first frees its own number.";

        /// <summary>One object of the PLC the plan must not collide with: a block (number only for DB-kind blocks) or a technology object.</summary>
        internal sealed class ExistingObject
        {
            internal string Name, Path;
            /// <summary>block, technology (top level, in a technology group) or technologyChild (output cam, cam track, measuring input).</summary>
            internal string Kind;
            internal int? Number;
            internal bool Safety;
        }

        /// <summary>Checks the payload shape; native identities are resolved by the caller.</summary>
        internal static void ValidatePayload(JObject payload)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            var unknown = payload.Properties().Select(p => p.Name).Where(name => Array.IndexOf(PayloadFields, name) < 0).ToArray();
            if (unknown.Length > 0) throw new BridgeException("InvalidRequest", "to_copy does not accept " + string.Join(", ", unknown) + "; fields: " + string.Join(", ", PayloadFields) + ".");
            if (payload["technologyPath"] == null && payload["name"] == null) throw new BridgeException("InvalidRequest", "An exact technologyPath or a unique source name is required.");
            var copies = payload["copies"] as JArray ?? throw new BridgeException("InvalidRequest", "copies must be an array of { name, number? }.");
            if (copies.Count < 1 || copies.Count > MaxCopies) throw new BridgeException("InvalidRequest", "copies must hold 1 to " + MaxCopies + " entries.");
            foreach (var token in copies)
            {
                var copy = token as JObject ?? throw new BridgeException("InvalidRequest", "Each copy must be an object { name, number? }.");
                var extra = copy.Properties().Select(p => p.Name).Where(name => Array.IndexOf(CopyFields, name) < 0).ToArray();
                if (extra.Length > 0) throw new BridgeException("InvalidRequest", "A copy takes only name and number; unknown: " + string.Join(", ", extra) + ".");
                CopyName(copy);
                if (copy["number"] != null && copy["number"].Type != JTokenType.Null)
                {
                    if (copy["number"].Type != JTokenType.Integer) throw new BridgeException("InvalidRequest", "A copy's number must be an integer.");
                    long number = copy.Value<long>("number");
                    if (number < MinNumber || number > MaxNumber) throw new BridgeException("InvalidRequest", "A copy's number must be from " + MinNumber + " to " + MaxNumber + ".");
                }
            }
            foreach (string flag in new[] { "createTargetGroup", "keepDriveConnection", "acknowledgeSharedDriveConnection", "replaceExisting" })
                if (payload[flag] != null && payload[flag].Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", flag + " must be true or false.");
            if (Flag(payload, "createTargetGroup") && payload["targetGroupPath"] == null) throw new BridgeException("InvalidRequest", "createTargetGroup needs targetGroupPath.");
            if (payload["targetGroupPath"] != null && (payload["targetGroupPath"].Type != JTokenType.String || string.IsNullOrWhiteSpace((string)payload["targetGroupPath"]) || ((string)payload["targetGroupPath"]).Length > 4096))
                throw new BridgeException("InvalidRequest", "targetGroupPath must be an exact technology group path.");
            bool keep = Flag(payload, "keepDriveConnection"), acknowledged = Flag(payload, "acknowledgeSharedDriveConnection");
            if (keep && !acknowledged)
                throw new BridgeException("SharedConnectionNotAcknowledged", "keepDriveConnection makes every copy share the source's drive and hardware connections; set acknowledgeSharedDriveConnection: true to request it.");
            if (acknowledged && !keep) throw new BridgeException("InvalidRequest", "acknowledgeSharedDriveConnection applies only with keepDriveConnection: true.");
            if (payload["compareParameters"] != null)
            {
                var names = payload["compareParameters"] as JArray;
                if (names == null || names.Count < 1 || names.Count > MaxCompareParameters || names.Any(n => n.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)n) || ((string)n).Length > 256))
                    throw new BridgeException("InvalidRequest", "compareParameters must hold 1 to " + MaxCompareParameters + " exact parameter names.");
                if (names.Values<string>().Distinct(StringComparer.Ordinal).Count() != names.Count) throw new BridgeException("InvalidRequest", "compareParameters names must be distinct.");
            }
        }

        internal static bool Flag(JObject payload, string name) => payload[name]?.Type == JTokenType.Boolean && payload.Value<bool>(name);

        private static string CopyName(JObject copy)
        {
            if (copy["name"]?.Type != JTokenType.String) throw new BridgeException("InvalidRequest", "Each copy needs a name.");
            string name = (string)copy["name"];
            if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Trim() != name || name.Any(char.IsControl) || name.IndexOf('"') >= 0)
                throw new BridgeException("InvalidRequest", "A copy name must be 1 to 128 characters without surrounding blanks, control characters or quotes.");
            return name;
        }

        /// <summary>Why a technology object counts as safety-relevant (and is never copied), or null. F-types, safety types and
        /// objects in an F programming language are refused: a copy would silently duplicate safety-relevant data.</summary>
        internal static string SafetyReason(string typeIdentifier, string programmingLanguage)
        {
            string type = typeIdentifier ?? "";
            if (type.StartsWith("F_", StringComparison.OrdinalIgnoreCase) || type.StartsWith("TO_F_", StringComparison.OrdinalIgnoreCase)
                || type.IndexOf("Safe", StringComparison.OrdinalIgnoreCase) >= 0)
                return "The technology object type " + type + " is safety-related.";
            if ((programmingLanguage ?? "").StartsWith("F_", StringComparison.Ordinal))
                return "The technology object belongs to the safety program (programming language " + programmingLanguage + ").";
            return null;
        }

        /// <summary>
        /// The copy plan: per copy its name, number (requested or allocated) and the technology objects replaceExisting deletes first.
        /// Refuses before any mutation: duplicate names or numbers in the payload, a name used by a block or (without replaceExisting)
        /// by a technology object, a requested number used by a DB or technology object, and replacing the source, a child object or
        /// a safety object.
        /// </summary>
        internal static JObject Plan(JObject payload, string sourceName, string sourcePath, IEnumerable<ExistingObject> existing, IReadOnlyList<string> sourceChildren = null)
        {
            ValidatePayload(payload);
            var objects = existing.ToList();
            bool replace = Flag(payload, "replaceExisting");
            var copies = ((JArray)payload["copies"]).Cast<JObject>().ToList();
            var names = copies.Select(CopyName).ToList();
            var duplicate = names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null) throw new BridgeException("InvalidRequest", "Two copies are named " + duplicate.Key + "; copy names must be distinct (names are compared ignoring case).");
            var replaced = new List<ExistingObject>();
            foreach (string name in names)
            {
                if (string.Equals(name, sourceName, StringComparison.OrdinalIgnoreCase)) throw new BridgeException("ObjectExists", "A copy cannot take the source's name " + sourceName + ".");
                var holders = objects.Where(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
                var block = holders.FirstOrDefault(o => o.Kind == "block");
                if (block != null) throw new BridgeException("ObjectExists", "The copy name " + name + " is already used by the block " + block.Path + ".");
                if (holders.Count == 0) continue;
                if (!replace) throw new BridgeException("ObjectExists", "The copy name " + name + " is already used by the technology object " + holders[0].Path
                    + (holders.Count == 1 && holders[0].Kind == "technology" && !holders[0].Safety ? "; set replaceExisting: true to delete it first." : "; choose another name."));
                if (holders.Count > 1) throw new BridgeException("AmbiguousTarget", "More than one technology object is named " + name + ".");
                var holder = holders[0];
                if (holder.Kind != "technology") throw new BridgeException("UnsupportedCapability", "replaceExisting deletes only top-level technology objects; " + holder.Path + " is a child object.");
                if (string.Equals(holder.Path, sourcePath, StringComparison.Ordinal)) throw new BridgeException("InvalidRequest", "replaceExisting cannot delete the source.");
                if (holder.Safety) throw new BridgeException("SafetyBoundary", "replaceExisting does not delete the safety-related technology object " + holder.Path + ".");
                // Its children are deleted with it; their names and numbers stay reserved (conservative).
                replaced.Add(holder);
            }
            var replacedPaths = new HashSet<string>(replaced.Select(r => r.Path), StringComparer.Ordinal);
            // Numbers of every DB-kind block and technology object stay reserved, except the own numbers of the objects replaced first.
            var used = new HashSet<int>(objects.Where(o => o.Number != null && !(o.Kind == "technology" && replacedPaths.Contains(o.Path))).Select(o => o.Number.Value));
            var requested = copies.Select(c => c["number"] == null || c["number"].Type == JTokenType.Null ? (int?)null : c.Value<int>("number")).ToList();
            var twice = requested.Where(n => n != null).GroupBy(n => n.Value).FirstOrDefault(g => g.Count() > 1);
            if (twice != null) throw new BridgeException("InvalidRequest", "Two copies request DB number " + twice.Key + ".");
            for (int i = 0; i < requested.Count; i++)
                if (requested[i] is int number && used.Contains(number))
                {
                    var holder = objects.First(o => o.Number == number && !(o.Kind == "technology" && replacedPaths.Contains(o.Path)));
                    throw new BridgeException("BlockNumberCollision", "copies[" + i + "] requests DB number " + number + ", already used by " + holder.Path + ".");
                }
            var children = sourceChildren ?? Array.Empty<string>();
            var numbers = Allocate(requested, used, children.Count);
            var plan = new JArray();
            for (int i = 0; i < copies.Count; i++)
            {
                var row = new JObject { ["index"] = i, ["name"] = names[i], ["number"] = numbers[i][0], ["numberSource"] = requested[i] == null ? "allocated" : "requested" };
                // CreateFrom copies the source's children too, and they need DB numbers no later copy is planned to take.
                if (children.Count > 0) row["children"] = new JArray(children.Select((child, c) => new JObject { ["sourceChild"] = child, ["number"] = numbers[i][c + 1] }));
                plan.Add(row);
            }
            return new JObject { ["copies"] = plan,
                ["replaces"] = new JArray(replaced.Select(r => new JObject { ["name"] = r.Name, ["technologyPath"] = r.Path, ["number"] = r.Number })),
                ["numbering"] = new JObject { ["rule"] = NumberingRule, ["reservedNumbers"] = used.Count, ["highestReserved"] = used.Count == 0 ? 0 : used.Max() } };
        }

        /// <summary>Per copy its own number (requested as given, else the lowest free one) followed by one number per source child
        /// (always the lowest free ones), copies in payload order. Throws when the range is exhausted.</summary>
        internal static int[][] Allocate(IReadOnlyList<int?> requested, ISet<int> used, int childrenPerCopy = 0)
        {
            var taken = new HashSet<int>(used);
            foreach (var number in requested) if (number != null) taken.Add(number.Value);
            var result = new int[requested.Count][];
            int next = MinNumber;
            int Next(int index)
            {
                while (next <= MaxNumber && taken.Contains(next)) next++;
                if (next > MaxNumber) throw new BridgeException("BlockNumberCollision", "No free DB number from " + MinNumber + " to " + MaxNumber + " is left for copies[" + index + "].");
                taken.Add(next);
                return next;
            }
            for (int i = 0; i < requested.Count; i++)
            {
                result[i] = new int[1 + childrenPerCopy];
                result[i][0] = requested[i] ?? Next(i);
                for (int c = 1; c <= childrenPerCopy; c++) result[i][c] = Next(i);
            }
            return result;
        }

        /// <summary>The group names below the technology root that a technology group path names, outermost first; an empty array
        /// for the root itself. Path segments are escaped as technology_read writes them.</summary>
        internal static string[] GroupSegments(string rootPath, string groupPath)
        {
            if (string.Equals(groupPath, rootPath, StringComparison.Ordinal)) return Array.Empty<string>();
            if (groupPath == null || !groupPath.StartsWith(rootPath + "/groups/", StringComparison.Ordinal))
                throw new BridgeException("TargetMismatch", "targetGroupPath must be " + rootPath + " or a group below it (" + rootPath + "/groups/<name>...).");
            var parts = groupPath.Substring(rootPath.Length + 1).Split('/');
            if (parts.Length % 2 != 0) throw new BridgeException("TargetMismatch", "targetGroupPath must alternate groups/<name>.");
            var names = new List<string>();
            for (int i = 0; i < parts.Length; i += 2)
            {
                if (parts[i] != "groups" || parts[i + 1].Length == 0) throw new BridgeException("TargetMismatch", "targetGroupPath must alternate groups/<name>.");
                string name = Uri.UnescapeDataString(parts[i + 1]);
                if (Uri.EscapeDataString(name) != parts[i + 1] || string.IsNullOrWhiteSpace(name) || name.Length > 128)
                    throw new BridgeException("TargetMismatch", "targetGroupPath segments must be escaped exactly as technology_read reports them.");
                names.Add(name);
            }
            return names.ToArray();
        }

        /// <summary>Builds the default parameter sample while the source's parameters are read in native order.</summary>
        internal sealed class ParameterSample
        {
            private readonly int _scalars;
            private int _scalarCount;
            private bool _array, _opaque;
            internal readonly List<string> Names = new List<string>();
            internal ParameterSample(int scalars = SampleScalars) { _scalars = scalars; }
            internal bool Complete => _scalarCount >= _scalars && _array && _opaque;

            /// <summary>Offers one parameter row (name and technology_read valueStatus); returns true once the sample is complete.</summary>
            internal bool Offer(string name, string valueStatus)
            {
                if (string.IsNullOrEmpty(name) || Names.Contains(name)) return Complete;
                bool captured = valueStatus == "captured", displayOnly = valueStatus == "displayOnly";
                if (!captured && !displayOnly) return Complete;
                if (!_array && name.IndexOf('[') >= 0) { _array = true; Names.Add(name); if (captured) _scalarCount++; return Complete; }
                if (!_opaque && displayOnly) { _opaque = true; Names.Add(name); return Complete; }
                // Internal parameters (leading underscore) are left out of the scalar part: they need not be configuration.
                if (captured && _scalarCount < _scalars && !name.StartsWith("_", StringComparison.Ordinal)) { _scalarCount++; Names.Add(name); }
                return Complete;
            }
        }

        /// <summary>Compares technology_read parameter rows of the source and one copy by name. A complete scalar value that differs is
        /// a mismatch; a display-only value (an array or structure) is reported as observed, equal or not, without failing.</summary>
        internal static JObject CompareParameters(JArray sourceRows, JArray copyRows)
        {
            var copies = copyRows.OfType<JObject>().GroupBy(r => r.Value<string>("name"), StringComparer.Ordinal).ToDictionary(g => g.Key ?? "", g => g.First(), StringComparer.Ordinal);
            var rows = new JArray();
            int equal = 0, observed = 0;
            var mismatches = new JArray();
            foreach (var source in sourceRows.OfType<JObject>())
            {
                string name = source.Value<string>("name");
                copies.TryGetValue(name ?? "", out var copy);
                bool complete = source.Value<bool?>("valueComplete") == true && copy?.Value<bool?>("valueComplete") == true;
                bool same = copy != null && source.Value<bool?>("valueCaptured") == true && copy.Value<bool?>("valueCaptured") == true
                    && JToken.DeepEquals(source["value"], copy["value"]) && source.Value<string>("type") == copy.Value<string>("type");
                string status = copy == null ? "missingInCopy" : complete ? (same ? "equal" : "different") : (same ? "observedEqual" : "observedDifferent");
                var row = new JObject { ["name"] = name, ["status"] = status, ["source"] = source["value"]?.DeepClone(), ["copy"] = copy?["value"]?.DeepClone(),
                    ["type"] = source["type"]?.DeepClone(), ["sourceValueStatus"] = source["valueStatus"]?.DeepClone(), ["copyValueStatus"] = copy?["valueStatus"]?.DeepClone() };
                rows.Add(row);
                if (status == "equal") equal++;
                else if (status == "observedEqual" || status == "observedDifferent") observed++;
                else mismatches.Add(name);
            }
            return new JObject { ["compared"] = rows.Count, ["equal"] = equal, ["observedOnly"] = observed, ["mismatches"] = mismatches, ["rows"] = rows,
                ["rule"] = "Complete scalar values must be equal (type and value); display-only values (arrays, structures, truncated text) are reported as observed, not asserted." };
        }
    }
}
