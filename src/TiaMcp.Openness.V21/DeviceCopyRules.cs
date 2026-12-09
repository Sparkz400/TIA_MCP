#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of the hardware_copy_device change kind: payload shape, copy count, names, IPv4 addresses, the paths the
    /// copies get, name collisions with existing devices and the replaceExisting decision. No Siemens types: the worker reads
    /// the project and passes plain rows, so tests/TiaMcp.HardwareEngineering.Tests checks every refusal offline.
    /// </summary>
    internal static class DeviceCopyRules
    {
        internal const string Kind = "hardware_copy_device";

        /// <summary>The bound of Siemens' Mass Operation Tool "Copy Drive"; the worker enforces it, not a client.</summary>
        internal const int MaxCopies = 256;
        internal const int MaxNameLength = 128;

        /// <summary>Fields the bridge records in the payload at preparation (the copy and deletion paths the preview names); a caller may not supply them.</summary>
        internal static readonly string[] RecordedFields = { "copyDevicePaths", "deletedDevicePaths" };
        private static readonly string[] RequestFields = { "sourceHardwarePath", "copies", "targetGroupPath", "replaceExisting" };
        private static readonly string[] CopyFields = { "name", "headModuleName", "ipAddress", "subnetName", "ioSystemName" };

        internal sealed class Copy
        {
            internal int Index; internal string Name, HeadModuleName, IpAddress, SubnetName, IoSystemName;
        }

        internal sealed class Request
        {
            internal string SourcePath, TargetGroupPath; internal bool ReplaceExisting; internal Copy[] Copies;
        }

        /// <summary>One existing device of the project as the worker reads it: exact device path, names, head module type,
        /// whether it carries software (a PLC or HMI) or safety hardware.</summary>
        internal sealed class ExistingDevice
        {
            internal string Path, Name, HeadModuleName, HeadModuleType; internal bool HasSoftware, HasSafety;
        }

        /// <summary>A configured IPv4 node address on one subnet and the device path that owns the node.</summary>
        internal sealed class SubnetAddress
        {
            internal string SubnetName, Address, DevicePath;
        }

        /// <summary>Checks the payload shape. recorded: the bridge's own fields from preparation are present (apply) and accepted.</summary>
        internal static Request Parse(JObject payload, bool recorded)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            foreach (var property in payload.Properties())
            {
                if (Array.IndexOf(RecordedFields, property.Name) >= 0)
                {
                    if (!recorded) throw new BridgeException("InvalidRequest", property.Name + " is recorded by the bridge at preparation; omit it.");
                    continue;
                }
                if (Array.IndexOf(RequestFields, property.Name) < 0)
                    throw new BridgeException("InvalidRequest", "hardware_copy_device accepts sourceHardwarePath, copies, optional targetGroupPath and optional replaceExisting; unknown field: " + property.Name + ".");
            }
            var request = new Request { SourcePath = ProjectPath(payload, "sourceHardwarePath", true) };
            request.TargetGroupPath = ProjectPath(payload, "targetGroupPath", false);
            if (request.TargetGroupPath != null && request.TargetGroupPath.IndexOf("/groups/", StringComparison.Ordinal) < 0)
                throw new BridgeException("InvalidRequest", "targetGroupPath names a device user group: /projects/<project>/groups/<group>[/groups/<subgroup>...].");
            if (payload["replaceExisting"] != null)
            {
                if (payload["replaceExisting"].Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", "replaceExisting must be true or false.");
                request.ReplaceExisting = payload.Value<bool>("replaceExisting");
            }
            if (!(payload["copies"] is JArray copies)) throw new BridgeException("InvalidRequest", "copies must be an array with one entry per copy.");
            if (copies.Count < 1 || copies.Count > MaxCopies)
                throw new BridgeException("DeviceCopyCountOutOfRange", "copies lists " + copies.Count + " entries; a change creates 1.." + MaxCopies + " copies, each named explicitly.",
                    new JObject { ["count"] = copies.Count, ["minimum"] = 1, ["maximum"] = MaxCopies });
            request.Copies = copies.Select((token, i) => ParseCopy(token, i)).ToArray();
            RequireDistinct(request.Copies, copy => copy.Name, "name");
            RequireDistinct(request.Copies, copy => copy.HeadModuleName, "headModuleName");
            var repeated = request.Copies.GroupBy(copy => copy.IpAddress, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
            if (repeated != null)
                throw new BridgeException("AddressConflict", "copies " + string.Join(" and ", repeated.Select(copy => "[" + copy.Index + "]")) + " request the same ipAddress " + repeated.Key + ".",
                    new JObject { ["ipAddress"] = repeated.Key, ["copies"] = new JArray(repeated.Select(copy => copy.Index)) });
            return request;
        }

        private static Copy ParseCopy(JToken token, int index)
        {
            string label = "copies[" + index + "]";
            if (!(token is JObject row)) throw new BridgeException("InvalidRequest", label + " must be an object.");
            var unknown = row.Properties().FirstOrDefault(property => Array.IndexOf(CopyFields, property.Name) < 0);
            if (unknown != null) throw new BridgeException("InvalidRequest", label + " accepts name, headModuleName, ipAddress, subnetName and optional ioSystemName; unknown field: " + unknown.Name + ".");
            var copy = new Copy { Index = index, Name = Name(row, "name", label), HeadModuleName = Name(row, "headModuleName", label), SubnetName = Name(row, "subnetName", label) };
            // Never the next free address: the reference tool guessed it and had to fix that later.
            if (row["ipAddress"] == null || row["ipAddress"].Type == JTokenType.Null)
                throw new BridgeException("InvalidIpAddress", label + ".ipAddress is required: every copy names its own IPv4 address; none is guessed.");
            if (row["ipAddress"].Type != JTokenType.String) throw new BridgeException("InvalidIpAddress", label + ".ipAddress must be an IPv4 address text such as 192.168.0.20.");
            copy.IpAddress = (string)row["ipAddress"];
            if (Ipv4Refusal(copy.IpAddress, null) is string reason) throw new BridgeException("InvalidIpAddress", label + ".ipAddress " + reason, new JObject { ["ipAddress"] = copy.IpAddress, ["copy"] = index });
            if (row["ioSystemName"] != null && row["ioSystemName"].Type != JTokenType.Null) copy.IoSystemName = Name(row, "ioSystemName", label);
            return copy;
        }

        private static string Name(JObject row, string field, string label)
        {
            var token = row[field];
            if (token == null || token.Type != JTokenType.String) throw new BridgeException("InvalidRequest", label + "." + field + " is required and must be a string.");
            string value = (string)token;
            if (value.Length == 0 || value.Length > MaxNameLength || value.Trim() != value || value.Any(char.IsControl))
                throw new BridgeException("InvalidRequest", label + "." + field + " must be 1.." + MaxNameLength + " characters without leading or trailing blanks or control characters.");
            return value;
        }

        private static string ProjectPath(JObject payload, string field, bool required)
        {
            var token = payload[field];
            if (token == null || token.Type == JTokenType.Null)
            {
                if (required) throw new BridgeException("InvalidRequest", field + " is required: the exact device path from device_inventory or the device compiler inventory (/projects/<project>/devices/<device>).");
                return null;
            }
            if (token.Type != JTokenType.String || ((string)token).Length > 4096 || !((string)token).StartsWith("/projects/", StringComparison.Ordinal))
                throw new BridgeException("InvalidRequest", field + " must be an exact object path starting with /projects/.");
            return (string)token;
        }

        // Device names and head module names are compared case-insensitively, as TIA Portal and hardware_add do.
        private static void RequireDistinct(Copy[] copies, Func<Copy, string> key, string field)
        {
            var repeated = copies.GroupBy(key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
            if (repeated != null)
                throw new BridgeException("DuplicateCopyName", "copies " + string.Join(" and ", repeated.Select(copy => "[" + copy.Index + "]")) + " request the same " + field + " " + repeated.Key + ".",
                    new JObject { ["field"] = field, ["value"] = repeated.Key, ["copies"] = new JArray(repeated.Select(copy => copy.Index)) });
        }

        /// <summary>Why text is not a usable unicast IPv4 node address, or null. Strict dotted decimal (four parts 0..255, no
        /// leading zeros); refuses 0.0.0.0/8, loopback, multicast, reserved and broadcast addresses, and with a valid subnet
        /// mask the network and broadcast address of that network.</summary>
        internal static string Ipv4Refusal(string text, string mask)
        {
            if (!TryParseIpv4(text, out uint address)) return "must be a dotted-decimal IPv4 address (four numbers 0..255 without leading zeros), not " + Quote(text) + ".";
            uint first = address >> 24;
            if (first == 0) return "lies in 0.0.0.0/8, which no node can use.";
            if (first == 127) return "is a loopback address.";
            if (first >= 224) return first < 240 ? "is a multicast address." : "is a reserved or broadcast address.";
            if (mask != null && TryParseIpv4(mask, out uint bits) && IsMask(bits) && bits != uint.MaxValue)
            {
                if ((address & ~bits) == 0) return "is the network address of its subnet (mask " + mask + ").";
                if ((address & ~bits) == ~bits) return "is the broadcast address of its subnet (mask " + mask + ").";
            }
            return null;
        }

        internal static bool TryParseIpv4(string text, out uint address)
        {
            address = 0;
            if (string.IsNullOrEmpty(text)) return false;
            var parts = text.Split('.');
            if (parts.Length != 4) return false;
            foreach (var part in parts)
            {
                if (part.Length == 0 || part.Length > 3 || !part.All(c => c >= '0' && c <= '9') || (part.Length > 1 && part[0] == '0')) return false;
                int value = int.Parse(part, CultureInfo.InvariantCulture);
                if (value > 255) return false;
                address = (address << 8) | (uint)value;
            }
            return true;
        }

        private static bool IsMask(uint bits) => bits != 0 && ((~bits + 1) & ~bits) == 0;

        private static string Quote(string text) => text == null ? "null" : "\"" + text + "\"";

        internal static string Segment(string value) => Uri.EscapeDataString(value ?? "");

        /// <summary>The path of the device composition the copies are created in: the target group's devices, else the source's own container (copies become siblings of the source, as in Siemens' tool).</summary>
        internal static string ContainerPath(Request request)
        {
            if (request.TargetGroupPath != null) return request.TargetGroupPath + "/devices";
            int slash = request.SourcePath.LastIndexOf('/');
            return request.SourcePath.Substring(0, slash);
        }

        internal static string CopyPath(Request request, Copy copy) => ContainerPath(request) + "/" + Segment(copy.Name);

        /// <summary>
        /// The existing devices the copies collide with (exact device name or head module name, case-insensitive). Without
        /// replaceExisting every collision refuses with ObjectExists. With it, each colliding device is planned for deletion
        /// unless it is the source, carries software (a PLC or HMI) or safety hardware, or its head module type differs from the
        /// source's: a copy replaces only an earlier copy of the same kind of device, never something else.
        /// </summary>
        internal static JArray Deletions(Request request, ExistingDevice source, IReadOnlyList<ExistingDevice> existing)
        {
            var rows = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var conflicts = new JArray();
            foreach (var copy in request.Copies)
            {
                foreach (var device in existing)
                {
                    var reasons = new List<string>();
                    if (string.Equals(device.Name, copy.Name, StringComparison.OrdinalIgnoreCase)) reasons.Add("name");
                    if (device.HeadModuleName != null && string.Equals(device.HeadModuleName, copy.HeadModuleName, StringComparison.OrdinalIgnoreCase)) reasons.Add("headModuleName");
                    if (reasons.Count == 0) continue;
                    conflicts.Add(new JObject { ["copy"] = copy.Index, ["devicePath"] = device.Path, ["deviceName"] = device.Name, ["headModuleName"] = device.HeadModuleName, ["collidesOn"] = new JArray(reasons) });
                    if (!request.ReplaceExisting) continue;
                    if (device.Path == source.Path)
                        throw new BridgeException("InvalidRequest", "copies[" + copy.Index + "] collides with the source device itself; a copy never replaces its source. Choose another name.", new JObject { ["conflicts"] = conflicts });
                    if (device.HasSoftware)
                        throw new BridgeException("SoftwareBearingHardware", "copies[" + copy.Index + "] collides with " + device.Path + ", which carries PLC or HMI software; replaceExisting deletes only earlier copies of a device without software.", new JObject { ["conflicts"] = conflicts });
                    if (device.HasSafety)
                        throw new BridgeException("SafetyBoundary", "copies[" + copy.Index + "] collides with " + device.Path + ", which holds F-I/O or a PROFIsafe telegram; replaceExisting does not delete safety hardware.", new JObject { ["conflicts"] = conflicts });
                    if (!string.Equals(device.HeadModuleType, source.HeadModuleType, StringComparison.Ordinal))
                        throw new BridgeException("ReplaceTargetMismatch", "copies[" + copy.Index + "] collides with " + device.Path + " (head module " + (device.HeadModuleType ?? "none") +
                            "), not a device of the source's head module type " + source.HeadModuleType + "; replaceExisting replaces only devices of that type.", new JObject { ["conflicts"] = conflicts });
                    if (!rows.TryGetValue(device.Path, out var row))
                        rows[device.Path] = row = new JObject { ["devicePath"] = device.Path, ["deviceName"] = device.Name, ["headModuleName"] = device.HeadModuleName, ["headModuleType"] = device.HeadModuleType, ["replacedBy"] = new JArray() };
                    ((JArray)row["replacedBy"]).Add(new JObject { ["copy"] = copy.Index, ["collidesOn"] = new JArray(reasons) });
                }
            }
            if (!request.ReplaceExisting && conflicts.Count != 0)
                throw new BridgeException("ObjectExists", conflicts.Count + " copy name collision(s) with existing devices, first: copies[" + conflicts[0]["copy"] + "] and " + conflicts[0]["devicePath"] +
                    ". Choose other names, or set replaceExisting: true to delete those devices first (listed in the preview).", new JObject { ["conflicts"] = conflicts });
            return new JArray(rows.Values.OrderBy(row => (string)row["devicePath"], StringComparer.Ordinal));
        }

        /// <summary>Refuses a copy address another node on the copy's subnet already uses. Nodes of devices this change deletes do not count.</summary>
        internal static void RequireFreeAddresses(Request request, IEnumerable<SubnetAddress> addresses, ICollection<string> deletedDevicePaths)
        {
            var used = addresses.Where(row => !deletedDevicePaths.Contains(row.DevicePath)).ToArray();
            foreach (var copy in request.Copies)
            {
                var owner = used.FirstOrDefault(row => string.Equals(row.SubnetName, copy.SubnetName, StringComparison.Ordinal) && row.Address == copy.IpAddress);
                if (owner != null)
                    throw new BridgeException("AddressInUse", "copies[" + copy.Index + "].ipAddress " + copy.IpAddress + " is already used on subnet " + copy.SubnetName + " by " + owner.DevicePath + ".",
                        new JObject { ["copy"] = copy.Index, ["ipAddress"] = copy.IpAddress, ["subnetName"] = copy.SubnetName, ["usedBy"] = owner.DevicePath });
            }
        }

        /// <summary>The device a hardware path belongs to: the path before its first /items/ segment.</summary>
        internal static string DevicePathOf(string itemPath)
        {
            int index = itemPath?.IndexOf("/items/", StringComparison.Ordinal) ?? -1;
            return index < 0 ? itemPath : itemPath.Substring(0, index);
        }

        /// <summary>The recorded copy and deletion paths of a prepared payload, for the preservation comparison.</summary>
        internal static (string[] Copies, string[] Deletions) RecordedPaths(JObject payload)
        {
            string[] Read(string field)
            {
                if (!(payload?[field] is JArray rows) || rows.Any(row => row.Type != JTokenType.String))
                    throw new BridgeException("MutationVerificationFailed", "The prepared payload lacks the recorded " + field + "; the copy cannot be compared with its preview.");
                return rows.Values<string>().ToArray();
            }
            return (Read("copyDevicePaths"), Read("deletedDevicePaths"));
        }

        /// <summary>
        /// The configured-hardware manifest after the copy: every row of the manifest before stays exact, except the rows of the
        /// deleted devices, which must be gone, and every new row belongs to one of the copies, each of which must have rows.
        /// </summary>
        internal static void ExpectCopied(JObject payload, JArray before, JArray after, JArray expected)
        {
            var (copies, deletions) = RecordedPaths(payload);
            bool Under(string path, string device) => path == device || path.StartsWith(device + "/", StringComparison.Ordinal);
            foreach (string device in deletions)
            {
                if (!before.OfType<JObject>().Any(row => Under(row.Value<string>("path"), device)))
                    throw new BridgeException("MutationVerificationFailed", "The deleted device " + device + " had no rows in the manifest before the change.");
                foreach (var row in expected.OfType<JObject>().Where(row => Under(row.Value<string>("path"), device)).ToArray()) row.Remove();
            }
            var known = new HashSet<string>(before.Select(row => row.Value<string>("path")), StringComparer.Ordinal);
            foreach (var row in after.OfType<JObject>())
            {
                string path = row.Value<string>("path");
                if (copies.Any(copy => Under(path, copy)))
                {
                    if (known.Contains(path) && !deletions.Any(device => Under(path, device)))
                        throw new BridgeException("MutationVerificationFailed", "A copy's row " + path + " already existed before the change.");
                    expected.Add(row.DeepClone());
                }
            }
            foreach (string copy in copies)
                if (!after.OfType<JObject>().Any(row => Under(row.Value<string>("path"), copy)))
                    throw new BridgeException("MutationVerificationFailed", "The copy " + copy + " has no configured hardware rows after the change.");
        }
    }
}
