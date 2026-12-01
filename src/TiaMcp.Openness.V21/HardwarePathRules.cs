using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>Pure rules for the canonical hardware paths that device_inventory and hardware_inspect build from native names
    /// (/projects/P/devices/D/items/I/items/J, each segment escaped with Uri.EscapeDataString).</summary>
    internal static class HardwarePathRules
    {
        /// <summary>Sibling device items may share a name, and so a canonical path: a PC station's IE CP and its WinCC RT Advanced
        /// application both carry the station name (observed 30 November 2026). device_inventory needs one row identity per item,
        /// so every member of a same-named group gets "[n]" (1-based, native order) after its escaped segment; unique names keep
        /// their canonical segment. Escaped segments never contain '[' (it escapes to %5B), so a suffixed segment cannot collide
        /// with a real name.</summary>
        internal static string[] UniqueSiblingSegments(IReadOnlyList<string> escapedSegments)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string segment in escapedSegments) counts[segment] = counts.TryGetValue(segment, out int count) ? count + 1 : 1;
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var result = new string[escapedSegments.Count];
            for (int i = 0; i < escapedSegments.Count; i++)
            {
                string segment = escapedSegments[i];
                if (counts[segment] == 1) { result[i] = segment; continue; }
                seen[segment] = seen.TryGetValue(segment, out int n) ? n + 1 : 1;
                result[i] = segment + "[" + seen[segment] + "]";
            }
            return result;
        }

        /// <summary>Unique row paths for the hardware preservation manifest. canonicalPaths are the device-item paths of
        /// OpennessTraversal.DeviceItems in its depth-first pre-order (each item before its children). Siblings are the items of
        /// one parent item, or the top-level items of one device; same-named siblings get "[n]" as in UniqueSiblingSegments and
        /// every descendant inherits its parent's row path, so two same-named parents with same-named children still differ.
        /// Unique names keep their canonical path. A native order that does not change keeps every path; a same-named sibling
        /// added or removed renumbers its group, which the preservation comparison then reports.</summary>
        internal static string[] UniqueManifestPaths(IReadOnlyList<string> canonicalPaths)
        {
            const string items = "/items/";
            int count = canonicalPaths.Count;
            var parents = new int[count]; var segments = new string[count]; var roots = new string[count];
            var stack = new List<int>();
            for (int i = 0; i < count; i++)
            {
                string path = canonicalPaths[i] ?? throw new ArgumentException("A hardware path is null.");
                int split = path.LastIndexOf(items, StringComparison.Ordinal);
                if (split <= 0) throw new ArgumentException("Not a device-item path: " + path);
                // Escaped segments contain no '/', so the parent path is everything before the last "/items/". An item with an
                // empty name has an empty segment (a path ending in "/items/") and is an ordinary sibling.
                string parentPath = path.Substring(0, split);
                segments[i] = path.Substring(split + items.Length);
                while (stack.Count != 0 && !string.Equals(canonicalPaths[stack[stack.Count - 1]], parentPath, StringComparison.Ordinal)) stack.RemoveAt(stack.Count - 1);
                parents[i] = stack.Count == 0 ? -1 : stack[stack.Count - 1];
                roots[i] = parentPath;
                stack.Add(i);
            }
            // Top-level items group by their device path; nested items by their parent's index, never by its (shared) canonical path.
            var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string key = parents[i] < 0 ? "device:" + roots[i] : "item:" + parents[i];
                if (!groups.TryGetValue(key, out var members)) groups[key] = members = new List<int>();
                members.Add(i);
            }
            var unique = new string[count];
            foreach (var members in groups.Values)
            {
                var suffixed = UniqueSiblingSegments(members.Select(i => segments[i]).ToArray());
                for (int k = 0; k < members.Count; k++) unique[members[k]] = suffixed[k];
            }
            var result = new string[count];
            for (int i = 0; i < count; i++) result[i] = (parents[i] < 0 ? roots[i] : result[parents[i]]) + items + unique[i];
            return result;
        }

        /// <summary>How hardware_inspect reads hardwarePath: "all" without one, "item" when it is an exact device-item path (every
        /// same-named sibling on that path is returned), "device" when it is a device path whose items lie below it, else "none".</summary>
        internal static string SelectionMode(string wanted, IEnumerable<string> itemPaths)
        {
            if (string.IsNullOrWhiteSpace(wanted)) return "all";
            bool device = false;
            foreach (string path in itemPaths)
            {
                if (string.Equals(path, wanted, StringComparison.Ordinal)) return "item";
                device |= IsBelowDevice(path, wanted);
            }
            return device ? "device" : "none";
        }

        internal static bool Selected(string mode, string wanted, string itemPath)
        {
            switch (mode)
            {
                case "all": return true;
                case "item": return string.Equals(itemPath, wanted, StringComparison.Ordinal);
                case "device": return IsBelowDevice(itemPath, wanted);
                default: return false;
            }
        }

        /// <summary>A device path ends at its device segment; device items follow it as /items/...</summary>
        internal static bool IsBelowDevice(string itemPath, string devicePath)
            => itemPath != null && !string.IsNullOrEmpty(devicePath) && devicePath.IndexOf("/items/", StringComparison.Ordinal) < 0
               && itemPath.StartsWith(devicePath + "/items/", StringComparison.Ordinal);

        internal const string NotFoundMessage = "No hardware item matches hardwarePath. Pass a device-item path (.../devices/<device>/items/<item>) " +
            "or a device path (.../devices/<device>) for all of its items, as project_inventory or device_inventory list them; " +
            "a device_inventory path with a [n] suffix is a row identity, use its canonicalPath here.";
    }
}
