#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Structure for compile messages without parsing their UI wording (G-013): each flattened message row of
    /// DeviceCompilation.Describe gets its location (the Path texts of the message and its ancestors in the message tree),
    /// the hardware path that location names when exactly one device item carries that name, and the SINAMICS parameter
    /// numbers written in its text (p0611, r0305[1]). The parameter tokens are language independent; the wording around
    /// them is not read. groups then lists the findings per location, so the warnings of many axes can be read per axis.
    /// </summary>
    internal static class CompileMessageRules
    {
        // A lower-case p or r directly followed by 1..5 digits, optionally an [index]; not inside a longer word or number.
        private static readonly Regex Parameter = new Regex(@"(?<![A-Za-z0-9_.])([pr])(\d{1,5})(?:\[(\d{1,4})\])?(?![A-Za-z0-9_])", RegexOptions.CultureInvariant);

        /// <summary>The distinct parameter references of one message text in order of appearance.</summary>
        internal static JArray ParameterReferences(string text)
        {
            var result = new JArray(); var seen = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text)) return result;
            foreach (Match match in Parameter.Matches(text))
            {
                int number = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                int? index = match.Groups[3].Success ? int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) : (int?)null;
                string key = match.Groups[1].Value + number + (index == null ? "" : "[" + index + "]");
                if (!seen.Add(key)) continue;
                result.Add(new JObject { ["kind"] = match.Groups[1].Value, ["number"] = number, ["index"] = index, ["text"] = match.Value });
            }
            return result;
        }

        /// <summary>
        /// Adds location, hardwarePath, hardwarePathCandidates and parameters to every row (rows in depth-first order with
        /// depth, as Describe writes them) and returns the per-location groups of the rows that are not Success or Information.
        /// <paramref name="paths"/> maps one Path text to the hardware paths of the items with that name; null leaves every
        /// hardwarePath unresolved.
        /// </summary>
        internal static JArray Annotate(JArray rows, Func<string, IReadOnlyList<string>> paths)
        {
            var stack = new List<string>();
            foreach (var row in rows.OfType<JObject>())
            {
                int depth = row["depth"]?.Type == JTokenType.Integer ? row.Value<int>("depth") : 0;
                string path = row["path"]?.Type == JTokenType.String ? row.Value<string>("path") : null;
                while (stack.Count > depth) stack.RemoveAt(stack.Count - 1);
                while (stack.Count < depth) stack.Add(null);
                var location = new List<string>();
                foreach (string segment in stack.Concat(new[] { path }))
                    if (!string.IsNullOrWhiteSpace(segment) && (location.Count == 0 || location[location.Count - 1] != segment)) location.Add(segment);
                stack.Add(path);
                // Success and Information rows (one per compiled block) stay as they are, which keeps large compiles small.
                if (!Finding(row)) continue;
                row["location"] = new JArray(location);
                row["parameters"] = ParameterReferences(row["description"]?.Type == JTokenType.String ? row.Value<string>("description") : null);
                var resolved = Resolve(location, paths, out var candidates, out string reason);
                row["hardwarePath"] = resolved == null ? JValue.CreateNull() : new JValue(resolved);
                row["hardwarePathCandidates"] = candidates;
                row["hardwarePathReason"] = reason == null ? JValue.CreateNull() : new JValue(reason);
            }
            return Groups(rows);
        }

        /// <summary>
        /// The device item a location names: the deepest segment that matches item names, narrowed to the paths below a
        /// shallower segment's unique match when the name repeats (the same module name in two stations). Null with a reason
        /// when nothing or more than one item remains; the location is display text, so this is a name match, not an identity.
        /// </summary>
        internal static string Resolve(IReadOnlyList<string> location, Func<string, IReadOnlyList<string>> paths, out JArray candidates, out string reason)
        {
            candidates = new JArray();
            if (paths == null) { reason = "Hardware paths were not resolved for this compile."; return null; }
            for (int i = location.Count - 1; i >= 0; i--)
            {
                var matches = (paths(location[i]) ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToList();
                if (matches.Count == 0) continue;
                for (int j = i - 1; j >= 0 && matches.Count > 1; j--)
                {
                    var outer = (paths(location[j]) ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToList();
                    if (outer.Count != 1) continue;
                    var inside = matches.Where(match => match.StartsWith(outer[0] + "/", StringComparison.Ordinal)).ToList();
                    if (inside.Count > 0) matches = inside;
                }
                if (matches.Count == 1) { reason = null; return matches[0]; }
                foreach (var match in matches.Take(16)) candidates.Add(match);
                reason = "The location name " + location[i] + " matches " + matches.Count + " hardware items.";
                return null;
            }
            reason = location.Count == 0 ? "The message carries no location text." : "No device or device item is named like a location segment.";
            return null;
        }

        private static bool Finding(JObject row)
        {
            string state = row["state"]?.Type == JTokenType.String ? row.Value<string>("state") : null;
            return state != "Success" && state != "Information";
        }

        /// <summary>One group per location for the rows whose state is neither Success nor Information, in first-seen order.</summary>
        internal static JArray Groups(JArray rows)
        {
            var groups = new List<JObject>(); var byKey = new Dictionary<string, JObject>(StringComparer.Ordinal);
            int index = -1;
            foreach (var row in rows.OfType<JObject>())
            {
                index++;
                if (!Finding(row)) continue;
                string state = row.Value<string>("state");
                var location = row["location"] as JArray ?? new JArray();
                // A finding's own row may be a leaf below the module's row: group by the location of the row itself.
                string key = string.Join("\u001f", location.Select(token => (string)token));
                if (!byKey.TryGetValue(key, out var group))
                {
                    group = new JObject { ["location"] = location.DeepClone(), ["hardwarePath"] = row["hardwarePath"]?.DeepClone(),
                        ["errorCount"] = 0, ["warningCount"] = 0, ["parameterNumbers"] = new JArray(), ["messageIndexes"] = new JArray() };
                    byKey.Add(key, group); groups.Add(group);
                }
                if (state == "Error") group["errorCount"] = group.Value<int>("errorCount") + 1;
                else if (state == "Warning") group["warningCount"] = group.Value<int>("warningCount") + 1;
                ((JArray)group["messageIndexes"]).Add(index);
                var numbers = (JArray)group["parameterNumbers"];
                foreach (var parameter in (row["parameters"] as JArray ?? new JArray()).OfType<JObject>())
                    if (!numbers.Any(existing => existing.Value<int>() == parameter.Value<int>("number"))) numbers.Add(parameter.Value<int>("number"));
            }
            foreach (var group in groups)
                group["parameterNumbers"] = new JArray(((JArray)group["parameterNumbers"]).Select(token => token.Value<int>()).OrderBy(number => number));
            return new JArray(groups);
        }
    }
}
