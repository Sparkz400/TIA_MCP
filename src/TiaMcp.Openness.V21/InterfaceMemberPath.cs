#nullable disable
using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>block_interface memberPath: keeps only the rows on one dot-separated member path (names compared without case, array
    /// indices and quotes ignored), the selected member with its whole subtree, and its ancestors with only the child on the path.
    /// On 15 December a large global DB answered with 190 KB for one member.</summary>
    internal static class InterfaceMemberPath
    {
        internal static string[] Parse(string memberPath)
        {
            var segments = string.IsNullOrWhiteSpace(memberPath) || memberPath.Length > 512 ? null : CrossReferenceMemberFilter.Parse(memberPath.Trim());
            if (segments == null || segments.Length == 0 || segments.Any(segment => segment.Name.Length == 0))
                throw new BridgeException("InvalidRequest", "memberPath must be 1-512 characters of dot-separated member names, e.g. Station.Downholder or Axis[3].Position.");
            return segments.Select(segment => segment.Name).ToArray();
        }

        /// <summary>The rows on the path below these rows (InspectionMembers shape: name, members); empty when nothing matches.</summary>
        internal static JArray Filter(JArray rows, string[] segments, int depth = 0)
        {
            var kept = new JArray();
            foreach (var row in (rows ?? new JArray()).OfType<JObject>())
            {
                if (!string.Equals(row.Value<string>("name"), segments[depth], StringComparison.OrdinalIgnoreCase)) continue;
                if (depth == segments.Length - 1) { kept.Add(row.DeepClone()); continue; }
                var children = Filter(row["members"] as JArray, segments, depth + 1);
                if (children.Count == 0) continue;
                var copy = (JObject)row.DeepClone();
                copy["members"] = children;
                kept.Add(copy);
            }
            return kept;
        }

        /// <summary>How many rows a filtered result holds, children included.</summary>
        internal static int Count(JArray rows) => (rows ?? new JArray()).OfType<JObject>().Sum(row => 1 + Count(row["members"] as JArray));
    }
}
