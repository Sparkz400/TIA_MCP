#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of the drive_replace_from_reference change kind (#372): payload shape, which devices may be replaced from the
    /// reference (same head-module type unless allowDifferentHeadModule, no PLC software, safety only with safetyAcknowledged),
    /// the address-change and tag acknowledgements, the per-target outcomes and the configured-hardware preservation policy.
    /// The identity items and telegram plans are DeviceIdentityRules. No Siemens types: tests/TiaMcp.HardwareEngineering.Tests
    /// checks every refusal offline.
    /// </summary>
    internal static class DriveReplaceRules
    {
        internal const string Kind = "drive_replace_from_reference";
        internal const int MaxTargets = 64;
        internal const int MaxParameters = 64;

        private static readonly string[] Fields = { "referenceHardwarePath", "targetHardwarePaths", "acknowledgeReplace", "allowDifferentHeadModule", "telegrams",
            "acceptAddressChange", "acknowledgedTags", "compareParameters", "safetyAcknowledged" };
        private static readonly Regex ParameterName = new Regex(@"^[pr][0-9]{1,5}(\[[0-9]{1,4}\])?$", RegexOptions.CultureInvariant);

        internal const string FingerprintScope = " drive_replace_from_reference additionally covers every device path with its name and head module name and type, every subnet with its IO systems, every device user group path, the number of project-library master copies, and the captured identity of the reference and every target (names, interface node attributes, IO system and device number, port partners, telegram rows with start addresses, PROFIsafe destination addresses); the configured-hardware manifest covers every item and port interconnection.";

        internal sealed class Request
        {
            internal string ReferencePath, TelegramMode = "target";
            internal string[] Targets, CompareParameters = Array.Empty<string>();
            internal bool AllowDifferentHeadModule, AcceptAddressChange, SafetyAcknowledged;
            internal JArray AcknowledgedTags;
        }

        /// <summary>A device of the project as the worker reads it: exact path, names, head module type, software and safety.</summary>
        internal sealed class Device
        {
            internal string Path, Name, HeadModuleName, HeadModuleType; internal bool HasSoftware, HasSafety;
        }

        internal static Request Parse(JObject payload)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            var unknown = payload.Properties().FirstOrDefault(property => Array.IndexOf(Fields, property.Name) < 0);
            if (unknown != null)
                throw new BridgeException("InvalidRequest", Kind + " accepts referenceHardwarePath, targetHardwarePaths, acknowledgeReplace and optional allowDifferentHeadModule, telegrams, acceptAddressChange, acknowledgedTags, compareParameters and safetyAcknowledged; unknown field: " + unknown.Name + ".");
            var request = new Request { ReferencePath = Path(payload["referenceHardwarePath"], "referenceHardwarePath") };
            if (!(payload["targetHardwarePaths"] is JArray targets) || targets.Count < 1 || targets.Count > MaxTargets)
                throw new BridgeException("InvalidRequest", "targetHardwarePaths must list 1.." + MaxTargets + " exact device paths of the drives to replace.");
            request.Targets = targets.Select((token, i) => Path(token, "targetHardwarePaths[" + i + "]")).ToArray();
            var repeated = request.Targets.GroupBy(path => path, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
            if (repeated != null) throw new BridgeException("InvalidRequest", "targetHardwarePaths lists " + repeated.Key + " more than once.");
            if (request.Targets.Contains(request.ReferencePath, StringComparer.Ordinal))
                throw new BridgeException("InvalidRequest", "targetHardwarePaths lists the reference itself; a replacement never replaces its reference.");
            // Deletes and recreates every target: only an explicit acknowledgement admits it.
            if (payload["acknowledgeReplace"]?.Type != JTokenType.Boolean || !payload.Value<bool>("acknowledgeReplace"))
                throw new BridgeException("ReplaceNotAcknowledged", Kind + " deletes every target device and recreates it from the reference; set acknowledgeReplace: true after reviewing the preview's targets.");
            request.AllowDifferentHeadModule = Flag(payload, "allowDifferentHeadModule");
            request.AcceptAddressChange = Flag(payload, "acceptAddressChange");
            if (payload["safetyAcknowledged"] != null && (payload["safetyAcknowledged"].Type != JTokenType.Boolean || !payload.Value<bool>("safetyAcknowledged")))
                throw new BridgeException("InvalidRequest", "safetyAcknowledged must be true when present.");
            request.SafetyAcknowledged = payload["safetyAcknowledged"] != null;
            if (payload["telegrams"] != null)
            {
                if (payload["telegrams"].Type != JTokenType.String || Array.IndexOf(DeviceIdentityRules.TelegramModes, (string)payload["telegrams"]) < 0)
                    throw new BridgeException("InvalidRequest", "telegrams must be target (each drive keeps its telegram set and start addresses) or reference (the reference's telegram set).");
                request.TelegramMode = (string)payload["telegrams"];
            }
            if (payload["acknowledgedTags"] != null)
            {
                if (!request.AcceptAddressChange) throw new BridgeException("InvalidRequest", "acknowledgedTags applies only with acceptAddressChange: true.");
                if (!(payload["acknowledgedTags"] is JArray tags) || tags.Any(tag => tag.Type != JTokenType.String)) throw new BridgeException("InvalidRequest", "acknowledgedTags must be an array of PLC tag paths.");
                request.AcknowledgedTags = tags;
            }
            if (payload["compareParameters"] != null)
            {
                if (!(payload["compareParameters"] is JArray names) || names.Count < 1 || names.Count > MaxParameters || names.Any(name => name.Type != JTokenType.String || !ParameterName.IsMatch((string)name)))
                    throw new BridgeException("InvalidRequest", "compareParameters must list 1.." + MaxParameters + " parameter names such as p1082 or p1082[0], as drive_observe reports them.");
                request.CompareParameters = names.Values<string>().Distinct(StringComparer.Ordinal).ToArray();
            }
            return request;
        }

        private static bool Flag(JObject payload, string field)
        {
            var token = payload[field];
            if (token == null) return false;
            if (token.Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", field + " must be true or false.");
            return (bool)token;
        }

        private static string Path(JToken token, string field)
        {
            if (token == null || token.Type != JTokenType.String || ((string)token).Length > 4096 || !((string)token).StartsWith("/projects/", StringComparison.Ordinal))
                throw new BridgeException("InvalidRequest", field + " must be an exact device path from device_inventory (/projects/<project>/devices/<device>).");
            return (string)token;
        }

        /// <summary>
        /// Refuses what may not be replaced before anything is read further: software on the reference or a target, a reference
        /// without one head module, targets of another head-module type (unless allowDifferentHeadModule, then each is marked),
        /// and safety hardware on any of them without safetyAcknowledged. Returns one row per target.
        /// </summary>
        internal static JArray CheckDevices(Request request, Device reference, IReadOnlyList<Device> targets)
        {
            if (reference.HasSoftware) throw new BridgeException("SoftwareBearingHardware", "The reference " + reference.Path + " carries PLC or HMI software; " + Kind + " replaces drives and other devices without software.");
            if (reference.HeadModuleType == null) throw new BridgeException("UnsupportedCapability", "The reference " + reference.Path + " has no single head module (DeviceItemClassifications.HM), so no target can be matched to it.");
            var software = targets.FirstOrDefault(target => target.HasSoftware);
            if (software != null) throw new BridgeException("SoftwareBearingHardware", "The target " + software.Path + " carries PLC or HMI software; " + Kind + " never deletes such a device.", new JObject { ["devicePath"] = software.Path });
            var different = targets.Where(target => !string.Equals(target.HeadModuleType, reference.HeadModuleType, StringComparison.Ordinal)).ToArray();
            if (different.Length != 0 && !request.AllowDifferentHeadModule)
                throw new BridgeException("ReplaceTargetMismatch", different.Length + " target(s) have another head-module type than the reference (" + reference.HeadModuleType + "), first " + different[0].Path + " (" + (different[0].HeadModuleType ?? "none") +
                    "). Nothing was deleted. Replace only drives of the reference's type, or set allowDifferentHeadModule: true; the preview then marks each.",
                    new JObject { ["referenceHeadModuleType"] = reference.HeadModuleType, ["targets"] = new JArray(different.Select(target => new JObject { ["devicePath"] = target.Path, ["headModuleType"] = target.HeadModuleType })) });
            var safety = new[] { reference }.Concat(targets).Where(device => device.HasSafety).ToArray();
            if (safety.Length != 0 && !request.SafetyAcknowledged)
                throw new BridgeException("SafetyBoundary", safety[0].Path + " holds F-I/O or a PROFIsafe telegram. Replacing it recreates its safety configuration from the reference and must restore its PROFIsafe destination address; prepare again with safetyAcknowledged: true (the Host admits that only with --enable-safety-changes). Nothing was deleted.",
                    new JObject { ["safetyDevices"] = new JArray(safety.Select(device => device.Path)) });
            return new JArray(targets.Select((target, index) => new JObject { ["index"] = index, ["devicePath"] = target.Path, ["deviceName"] = target.Name, ["headModuleName"] = target.HeadModuleName,
                ["headModuleType"] = target.HeadModuleType, ["differentHeadModule"] = !string.Equals(target.HeadModuleType, reference.HeadModuleType, StringComparison.Ordinal), ["safetyHardware"] = target.HasSafety }));
        }

        /// <summary>Every planned address change needs acceptAddressChange; with it, every PLC tag on a changed range must be listed in acknowledgedTags (exactly).</summary>
        internal static void RequireAddressDecision(Request request, JArray changedRanges, JArray changedTags)
        {
            if (changedRanges.Count != 0 && !request.AcceptAddressChange)
                throw new BridgeException("AddressChangeNotAccepted", changedRanges.Count + " telegram address range(s) of the targets would move, resize, appear or disappear (first " + changedRanges[0].Value<string>("devicePath") + " " + changedRanges[0].Value<string>("range") +
                    ": " + changedRanges[0].Value<string>("change") + "). Nothing was deleted. Review preview-style details and prepare again with acceptAddressChange: true, or keep each drive's telegrams (telegrams: target).",
                    new JObject { ["changedRanges"] = changedRanges.DeepClone() });
            if (request.AcceptAddressChange && changedTags.Count != 0 && !HardwareEngineeringRules.TagsAcknowledged(changedTags, request.AcknowledgedTags))
                throw new BridgeException("AddressReferenced", "PLC tags use telegram addresses of the targets that this replacement moves or resizes. Prepare again with acknowledgedTags listing exactly these tag paths; the tags are reported, never changed.",
                    new JObject { ["referencedTags"] = changedTags.DeepClone() });
        }

        /// <summary>Tags (TagsOnAddresses rows: hardwarePath, ioType, startAddress, lengthBits) whose range overlaps one of the changed ranges' old range.</summary>
        internal static JArray TagsOnChangedRanges(JArray tags, JArray changedRanges)
        {
            var result = new JArray();
            foreach (var tag in (tags ?? new JArray()).OfType<JObject>())
            {
                int start = tag.Value<int>("startAddress"), bytes = (tag.Value<int>("lengthBits") + 7) / 8;
                bool hit = changedRanges.OfType<JObject>().Any(range =>
                {
                    var old = range["before"] as JObject;
                    if (old == null || old["startAddress"]?.Type != JTokenType.Integer || old["lengthBits"]?.Type != JTokenType.Integer) return false;
                    if (range.Value<string>("devicePath") != null && !(tag.Value<string>("hardwarePath") ?? "").StartsWith(range.Value<string>("devicePath") + "/", StringComparison.Ordinal)) return false;
                    if (!string.Equals(range.Value<string>("ioType"), tag.Value<string>("ioType"), StringComparison.Ordinal)) return false;
                    int s = old.Value<int>("startAddress"), b = (old.Value<int>("lengthBits") + 7) / 8;
                    return start < s + b && s < start + bytes;
                });
                if (hit) result.Add(tag.DeepClone());
            }
            return result;
        }

        /// <summary>The device whose range (rows with devicePath, ioType, startAddress in bytes, lengthBits) holds a technology object's
        /// bit address of that I/O type, or null.</summary>
        internal static string RangeOwner(object bitAddress, string ioType, IEnumerable<JObject> ranges)
        {
            if (!(bitAddress is int bits) || bits < 0) return null;
            int start = bits / 8;
            return ranges.FirstOrDefault(range => range.Value<string>("ioType") == ioType && range["startAddress"]?.Type == JTokenType.Integer && range["lengthBits"]?.Type == JTokenType.Integer
                && start >= range.Value<int>("startAddress") && start < range.Value<int>("startAddress") + (range.Value<int>("lengthBits") + 7) / 8)?.Value<string>("devicePath");
        }

        /// <summary>A technology object connected to a target loses that connection when the device is deleted: refused before any write,
        /// never rebound here.</summary>
        internal static void RequireNoTechnology(JArray connections)
        {
            if (connections.Count == 0) return;
            var first = (JObject)connections[0];
            throw new BridgeException("TechnologyObjectConnected", connections.Count + " technology object connection(s) use a target, first " + first.Value<string>("technologyPath") + " (" + first.Value<string>("slot") + ") on " + first.Value<string>("devicePath") +
                ". Deleting the device drops that connection. Nothing was deleted. Disconnect it first, replace, then connect it again.", new JObject { ["connections"] = connections.DeepClone() });
        }

        /// <summary>
        /// Per-target outcomes after an apply that stopped at failedIndex (-1: none failed): the targets before it replaced, the failed
        /// one with the stage it reached, the rest skipped. deleted tells whether the failed target was already deleted.
        /// </summary>
        internal static JArray Outcomes(IReadOnlyList<string> targets, int completed, int failedIndex, string failedStage)
        {
            var rows = new JArray();
            for (int i = 0; i < targets.Count; i++)
            {
                string state = i < completed ? "replaced" : i == failedIndex ? "failed" : "skipped";
                var row = new JObject { ["index"] = i, ["devicePath"] = targets[i], ["outcome"] = state };
                if (i == failedIndex) row["stage"] = failedStage;
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// The configured-hardware manifest after the replacement: every row outside the targets stays exact (the reference, the
        /// port partners and the IO controllers included). The rows of each target are replaced by its rows after the change,
        /// which must exist, and every port row of a target keeps its interconnections at the same path.
        /// </summary>
        internal static void ExpectReplaced(JObject payload, JArray before, JArray after, JArray expected)
        {
            if (!(payload?["targetHardwarePaths"] is JArray targets) || targets.Count == 0 || targets.Any(token => token.Type != JTokenType.String))
                throw new BridgeException("MutationVerificationFailed", "The payload lacks targetHardwarePaths; the replacement cannot be compared with its preview.");
            bool Under(string path, string device) => path == device || path.StartsWith(device + "/", StringComparison.Ordinal);
            foreach (string device in targets.Values<string>())
            {
                var old = before.OfType<JObject>().Where(row => Under(row.Value<string>("path"), device)).ToArray();
                if (old.Length == 0) throw new BridgeException("MutationVerificationFailed", "The replaced device " + device + " had no rows in the manifest before the change.");
                foreach (var row in expected.OfType<JObject>().Where(row => Under(row.Value<string>("path"), device)).ToArray()) row.Remove();
                var now = after.OfType<JObject>().Where(row => Under(row.Value<string>("path"), device)).ToArray();
                if (now.Length == 0) throw new BridgeException("MutationVerificationFailed", "The replaced device " + device + " has no configured hardware rows after the change.");
                foreach (var row in now) expected.Add(row.DeepClone());
                foreach (var port in old.Where(row => row["port"] != null))
                {
                    var match = now.FirstOrDefault(row => row.Value<string>("path") == port.Value<string>("path"));
                    if (match == null || !JToken.DeepEquals(match["port"], port["port"]))
                        throw new BridgeException("MutationVerificationFailed", "The port " + port.Value<string>("path") + " of the replaced device lost or changed its interconnections; restore the checkpoint.");
                }
            }
        }
    }
}
