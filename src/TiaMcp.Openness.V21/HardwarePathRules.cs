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
