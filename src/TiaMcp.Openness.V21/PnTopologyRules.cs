using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // PROFINET topology of one IO system: the review of its configured port interconnections against the IO controller's
    // device-replacement option (hardware_inspect topology: true), the checks of a cabling list applied as
    // hardware_port_connect items, and the request rules for the controller's replacement attributes (hardware_attributes).
    // Siemens-free, so tests/TiaMcp.HardwareEngineering.Tests runs every decision offline.
    internal static class PnTopologyRules
    {
        // Dynamic V21 attributes of an IO-controller PROFINET interface item, both System.Boolean ReadWrite in the captured
        // capability profiles of the CPU 1511-1 PN and CPU 1214C interfaces (contracts/hardware-catalog-profiles.v1.json).
        // The editor shows them as "Support device replacement without exchangeable medium" and "Permit overwriting of
        // PROFINET device names".
        internal const string DeviceReplacement = "DeviceReplacementWithoutExchangeableMedium";
        internal const string OverwriteDeviceNames = "OverwriteDeviceNames";
        internal static readonly string[] ReplacementAttributes = { DeviceReplacement, OverwriteDeviceNames };

        internal const int MaxLinks = 100;
        private static readonly string[] LinkFields = { "hardwarePath", "partnerHardwarePath", "device", "port", "partnerDevice", "partnerPort" };

        /// <summary>One requested link of a cabling list: each end is an exact port path, or a device name plus a port
        /// name (Port_1) or interface/port name (PROFINET interface_1/Port_1). A name end may also carry the path the
        /// bridge resolved at preparation; that path must still match.</summary>
        internal sealed class LinkRequest
        {
            internal string HardwarePath, PartnerHardwarePath, Device, Port, PartnerDevice, PartnerPort;
            internal bool ByName => Device != null;
            internal bool PartnerByName => PartnerDevice != null;
        }

        /// <summary>The links of a hardware_port_connect payload with items. Beside items the payload carries nothing.</summary>
        internal static LinkRequest[] ParseLinks(JObject payload)
        {
            var other = payload.Properties().Select(p => p.Name).FirstOrDefault(name => name != "items");
            if (other != null) throw new BridgeException("InvalidRequest", "A hardware_port_connect payload with items carries only items; move " + other + " into each item.");
            if (!(payload["items"] is JArray array) || array.Count < 1 || array.Count > MaxLinks)
                throw new BridgeException("InvalidRequest", "items must be an array of 1.." + MaxLinks + " links.");
            var links = new LinkRequest[array.Count];
            for (int index = 0; index < array.Count; index++)
            {
                if (!(array[index] is JObject item) || item.Count == 0) throw new BridgeException("InvalidRequest", "items[" + index + "] must be a nonempty object.");
                var unknown = item.Properties().Select(p => p.Name).FirstOrDefault(name => Array.IndexOf(LinkFields, name) < 0);
                if (unknown != null) throw new BridgeException("InvalidRequest", "items[" + index + "] has the unknown field " + unknown + "; a link takes " + string.Join(", ", LinkFields) + ".");
                var link = new LinkRequest
                {
                    HardwarePath = Text(item, "hardwarePath", 4096, index), PartnerHardwarePath = Text(item, "partnerHardwarePath", 4096, index),
                    Device = Text(item, "device", 256, index), Port = Text(item, "port", 512, index),
                    PartnerDevice = Text(item, "partnerDevice", 256, index), PartnerPort = Text(item, "partnerPort", 512, index),
                };
                if ((link.Device == null) != (link.Port == null) || (link.PartnerDevice == null) != (link.PartnerPort == null))
                    throw new BridgeException("InvalidRequest", "items[" + index + "] names a device without its port, or a port without its device.");
                if (link.HardwarePath == null && !link.ByName || link.PartnerHardwarePath == null && !link.PartnerByName)
                    throw new BridgeException("InvalidRequest", "items[" + index + "] needs each end as hardwarePath/partnerHardwarePath or as device+port/partnerDevice+partnerPort.");
                links[index] = link;
            }
            return links;
        }

        private static string Text(JObject item, string name, int length, int index)
        {
            var value = item[name];
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type != JTokenType.String || string.IsNullOrWhiteSpace(value.Value<string>()) || value.Value<string>().Length > length)
                throw new BridgeException("InvalidRequest", "items[" + index + "]." + name + " must be a nonempty string of at most " + length + " characters.");
            return value.Value<string>();
        }

        /// <summary>A port item of the project, as the name resolution sees it.</summary>
        /// <param name="Path">The port item's exact hardware path.</param>
        /// <param name="Name">The port item's name, such as Port_1.</param>
        /// <param name="InterfaceName">The name of the interface item owning the port.</param>
        /// <param name="DeviceNames">The device (station) name and the names of the port's ancestor items above the interface,
        /// any of which a cabling list may use as the device: the IO device name the editor shows is the head module's.</param>
        internal sealed class PortCandidate
        {
            internal string Path, Name, InterfaceName;
            internal string[] DeviceNames;
        }

        /// <summary>The exact port path a device name plus port name selects: the port's name, or its interface and port name
        /// joined by a slash. Exactly one port must match.</summary>
        internal static string ResolvePort(IReadOnlyList<PortCandidate> ports, string device, string port, string where)
        {
            var onDevice = ports.Where(candidate => candidate.DeviceNames.Contains(device, StringComparer.Ordinal)).ToArray();
            if (onDevice.Length == 0) throw new BridgeException("ObjectNotFound", where + ": no device named " + device + " has a network port.");
            var matches = onDevice.Where(candidate => candidate.Name == port || candidate.InterfaceName + "/" + candidate.Name == port).ToArray();
            string known = string.Join(", ", onDevice.Select(candidate => candidate.InterfaceName + "/" + candidate.Name).Distinct().OrderBy(name => name, StringComparer.Ordinal).Take(16));
            if (matches.Length == 0) throw new BridgeException("ObjectNotFound", where + ": device " + device + " has no port " + port + ". Its ports: " + known + ".");
            if (matches.Length > 1)
                throw new BridgeException("AmbiguousTarget", where + ": " + device + " " + port + " matches " + matches.Length + " ports (" + string.Join(", ", matches.Select(m => m.Path).Take(8)) +
                    "); name the interface as well (interface/port) or give the exact hardwarePath.");
            return matches[0].Path;
        }

        /// <summary>Refuses a cabling list that would not connect each pair of free ports exactly once: a port linked to
        /// itself, a port used by two items (as either end, which covers A-B listed again as B-A), or a port that already
        /// has a partner. Alternative partner ports (tool changers) are not reviewed, so only free ports are connected.</summary>
        /// <param name="links">Per item its two resolved exact port paths.</param>
        /// <param name="currentPartners">The configured partner port paths of a port before the change.</param>
        internal static void RequireConnectable(IReadOnlyList<(string Port, string Partner)> links, Func<string, IReadOnlyCollection<string>> currentPartners)
        {
            var used = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int index = 0; index < links.Count; index++)
            {
                var (port, partner) = links[index];
                if (port == partner) throw new BridgeException("InvalidRequest", "items[" + index + "] links port " + port + " to itself. Nothing was written.");
                foreach (string end in new[] { port, partner })
                {
                    if (used.TryGetValue(end, out int first))
                        throw new BridgeException("InvalidRequest", "items[" + first + "] and items[" + index + "] both use port " + end + "; a port takes one partner. Nothing was written.");
                    used.Add(end, index);
                    var existing = currentPartners(end);
                    if (existing != null && existing.Count != 0)
                        throw new BridgeException("InvalidRequest", "items[" + index + "]: port " + end + " is already connected to " + string.Join(", ", existing) +
                            "; remove that link first with hardware_port_disconnect. Nothing was written.");
                }
            }
        }

        /// <summary>Checks a hardware_attributes request touching the replacement attributes of a PROFINET interface.</summary>
        /// <param name="requested">The requested attributes (all of them; only the replacement ones are checked here).</param>
        /// <param name="isIoControllerInterface">The target is a PROFINET interface with an IO controller.</param>
        /// <param name="currentReplacement">The interface's DeviceReplacementWithoutExchangeableMedium before the change, null when undeclared.</param>
        internal static void RequireReplacementRequest(JObject requested, bool isIoControllerInterface, bool? currentReplacement)
        {
            var names = ReplacementAttributes.Where(name => requested[name] != null).ToArray();
            if (names.Length == 0) return;
            if (!isIoControllerInterface)
                throw new BridgeException("UnsupportedCapability", string.Join(" and ", names) + " belong to the PROFINET interface of an IO controller; the selected item is none.");
            foreach (string name in names)
                if (requested[name].Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", name + " must be true or false.");
            // The editor offers overwriting of device names only beneath device replacement without exchangeable medium.
            bool replacementAfter = requested[DeviceReplacement]?.Value<bool>() ?? currentReplacement == true;
            if (requested[OverwriteDeviceNames]?.Value<bool>() == true && !replacementAfter)
                throw new BridgeException("InvalidRequest", OverwriteDeviceNames + " true needs " + DeviceReplacement + " true on the same interface.");
        }

        /// <summary>The topology review of one IO system (hardware_inspect topology: true).</summary>
        /// <param name="input">controller: {interfacePath, deviceName, ioSystems: [{name, number}], attributes: {name: {declared, writable, value}}};
        /// interfaces: [{path, deviceName, role (controller, ioDevice or other), ports: [{path, name, partners: [path],
        /// unresolvedPartners}]}], every interface the bounded walk reached from the controller and the IO devices;
        /// complete: false when the walk stopped at its bound.</param>
        internal static JObject Review(JObject input)
        {
            var controller = (JObject)input["controller"];
            var interfaces = ((JArray)input["interfaces"]).OfType<JObject>().ToArray();
            bool walkComplete = input.Value<bool?>("complete") == true;
            var replacementInfo = controller["attributes"]?[DeviceReplacement] as JObject;
            string replacement = replacementInfo?.Value<bool?>("declared") != true ? "notDeclared"
                : replacementInfo["value"]?.Type == JTokenType.Boolean ? (replacementInfo.Value<bool>("value") ? "enabled" : "disabled") : "unreadable";
            string controllerPath = controller.Value<string>("interfacePath");

            // Each interface's ports join internally (its switch); a link joins two interfaces.
            var portOwner = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in interfaces)
                foreach (var port in Ports(row)) portOwner[port.Value<string>("path")] = row.Value<string>("path");
            var reached = new HashSet<string>(StringComparer.Ordinal) { controllerPath };
            var queue = new Queue<string>(); queue.Enqueue(controllerPath);
            var byPath = interfaces.GroupBy(row => row.Value<string>("path"), StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            while (queue.Count > 0)
            {
                if (!byPath.TryGetValue(queue.Dequeue(), out var row)) continue;
                foreach (string partner in Ports(row).SelectMany(port => Partners(port)))
                    if (portOwner.TryGetValue(partner, out string owner) && reached.Add(owner)) queue.Enqueue(owner);
            }

            var devices = new JArray();
            int wouldWarn = 0, unverified = 0, configured = 0, incomplete = 0;
            foreach (var row in interfaces.Where(row => row.Value<string>("role") == "ioDevice").OrderBy(row => row.Value<string>("deviceName"), StringComparer.Ordinal).ThenBy(row => row.Value<string>("path"), StringComparer.Ordinal))
            {
                var ports = Ports(row).ToArray();
                bool linked = ports.Any(port => Partners(port).Any());
                bool unresolved = ports.Any(port => port.Value<int?>("unresolvedPartners") > 0);
                bool reachable = reached.Contains(row.Value<string>("path"));
                string verdict =
                    ports.Length == 0 ? "noPortsListed"
                    : unresolved || (!walkComplete && linked && !reachable) ? "incomplete"
                    : replacement == "disabled" ? "notApplicable"
                    : replacement != "enabled" ? "unknown"
                    : !linked ? "wouldWarn"
                    : reachable ? "configured" : "unverified";
                if (verdict == "wouldWarn") wouldWarn++; else if (verdict == "unverified") unverified++; else if (verdict == "configured") configured++; else if (verdict == "incomplete" || verdict == "noPortsListed") incomplete++;
                devices.Add(new JObject
                {
                    ["deviceName"] = row["deviceName"]?.DeepClone(), ["interfacePath"] = row["path"]?.DeepClone(),
                    ["ports"] = new JArray(ports.Select(port => new JObject { ["path"] = port["path"]?.DeepClone(), ["name"] = port["name"]?.DeepClone(),
                        ["partners"] = new JArray(Partners(port)), ["unresolvedPartners"] = port.Value<int?>("unresolvedPartners") ?? 0 })),
                    ["freePorts"] = new JArray(ports.Where(port => !Partners(port).Any() && !(port.Value<int?>("unresolvedPartners") > 0)).Select(port => port["path"]?.DeepClone())),
                    ["hasConfiguredPartner"] = linked, ["reachableFromController"] = reachable, ["verdict"] = verdict,
                });
            }
            var controllerRow = byPath.TryGetValue(controllerPath ?? "", out var own) ? own : null;
            bool complete = walkComplete && incomplete == 0;
            var result = new JObject
            {
                ["controller"] = new JObject
                {
                    ["interfacePath"] = controllerPath, ["deviceName"] = controller["deviceName"]?.DeepClone(), ["ioSystems"] = controller["ioSystems"]?.DeepClone() ?? new JArray(),
                    ["attributes"] = controller["attributes"]?.DeepClone() ?? new JObject(), ["deviceReplacement"] = replacement,
                    ["ports"] = new JArray((controllerRow == null ? Enumerable.Empty<JObject>() : Ports(controllerRow)).Select(port => new JObject { ["path"] = port["path"]?.DeepClone(), ["name"] = port["name"]?.DeepClone(), ["partners"] = new JArray(Partners(port)) })),
                },
                ["devices"] = devices,
                ["otherInterfaces"] = new JArray(interfaces.Where(row => row.Value<string>("role") == "other").Select(row => new JObject { ["deviceName"] = row["deviceName"]?.DeepClone(), ["interfacePath"] = row["path"]?.DeepClone(),
                    ["reachableFromController"] = reached.Contains(row.Value<string>("path")) })),
                ["summary"] = new JObject { ["ioDevices"] = devices.Count, ["wouldWarn"] = wouldWarn, ["unverified"] = unverified, ["configured"] = configured, ["incomplete"] = incomplete, ["complete"] = complete },
                ["verdicts"] = new JObject
                {
                    ["wouldWarn"] = "Device replacement without exchangeable medium is enabled and no port of the device's interface has a configured partner: the hardware compile warns that the function cannot be used without configuring the topology.",
                    ["unverified"] = "The device has configured partners, but no chain of configured links reaches the controller interface. Whether the compile accepts this is not known offline.",
                    ["configured"] = "A chain of configured port links joins the device to the controller interface.",
                    ["notApplicable"] = "Device replacement without exchangeable medium is disabled on the controller interface; the topology is reported for review only.",
                    ["unknown"] = "The controller interface does not declare (or did not read) " + DeviceReplacement + "; no prediction is made.",
                    ["incomplete"] = "A partner port did not resolve to a project item, or the bounded walk stopped before it reached the controller; no prediction is made.",
                    ["noPortsListed"] = "The device interface lists no ports (NetworkInterface.Ports), for example when its ports sit on a bus adapter the interface does not list; no prediction is made. Counted under incomplete.",
                },
                ["limitations"] = new JArray(
                    "The prediction mirrors the compile warning from configured data only; the exact compile rule is not published, so the device compile remains the authority.",
                    "Whether an IO device itself supports device replacement (its GSD) is not read; a device that does not support it may not warn.",
                    "Alternative partner ports (tool changers), port options and cable data are not reviewed; physical cabling is never observed."),
            };
            if (replacement == "enabled" && wouldWarn + unverified > 0)
                result["remedies"] = new JArray(
                    new JObject { ["action"] = "Configure the topology", ["kind"] = "hardware_port_connect", ["payload"] = "{\"items\": [{\"device\", \"port\", \"partnerDevice\", \"partnerPort\"}, ...]} from a reviewed cabling list; freePorts lists the free ports of each device." },
                    new JObject { ["action"] = "Switch device replacement off", ["kind"] = "hardware_attributes", ["payload"] = new JObject { ["hardwarePath"] = controllerPath, ["attributes"] = new JObject { [DeviceReplacement] = false } } });
            return result;
        }

        private static IEnumerable<JObject> Ports(JObject row) => (row["ports"] as JArray ?? new JArray()).OfType<JObject>();

        private static IEnumerable<string> Partners(JObject port) => (port["partners"] as JArray ?? new JArray()).Where(value => value.Type == JTokenType.String).Select(value => value.Value<string>());
    }
}
