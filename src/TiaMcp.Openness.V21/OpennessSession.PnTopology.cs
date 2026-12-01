using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;

namespace TiaMcp.Openness.V21
{
    // PROFINET topology: hardware_inspect topology: true (the review of one IO system's port interconnections) and
    // hardware_port_connect with items (a cabling list connected in one change). The decisions are PnTopologyRules.
    internal sealed partial class OpennessSession
    {
        private const int TopologyInterfaceLimit = 1024;

        private JObject HardwareTopologyReview(JObject args)
        {
            var project = SelectProject(args);
            string wanted = args.Value<string>("hardwarePath");
            if (string.IsNullOrWhiteSpace(wanted)) throw new BridgeException("InvalidRequest", "topology: true needs hardwarePath: the IO controller's PROFINET interface, its CPU item or its device.");
            if (args.Value<bool?>("compact") == true) throw new BridgeException("InvalidRequest", "topology and compact cannot be combined.");
            var lookup = new ScanBudget(50000);
            var hardware = DeviceItems(project, lookup).ToArray();
            if (lookup.Truncated) throw new BridgeException("TraversalLimit", "Hardware lookup for the topology review exceeds 50000 items.");
            string selection = HardwarePathRules.SelectionMode(wanted, hardware.Select(entry => entry.Path));
            if (selection == "none") throw new BridgeException("HardwareNotFound", HardwarePathRules.NotFoundMessage);
            var controllers = hardware.Where(entry => (HardwarePathRules.Selected(selection, wanted, entry.Path) || entry.Path.StartsWith(wanted + "/items/", StringComparison.Ordinal))
                && entry.Item.GetService<NetworkInterface>()?.IoControllers.Any(controller => controller.IoSystem != null) == true).ToArray();
            if (controllers.Length == 0) throw new BridgeException("UnsupportedCapability", "hardwarePath holds no PROFINET interface with an IO controller that owns an IO system.");
            if (controllers.Length > 1)
                throw new BridgeException("AmbiguousTarget", "hardwarePath holds " + controllers.Length + " IO-controller interfaces with an IO system; select one: " + string.Join(", ", controllers.Select(entry => entry.Path).Take(8)) + ".");
            var selected = controllers[0];
            var index = new Dictionary<DeviceItem, string>();
            var duplicates = new HashSet<DeviceItem>();
            foreach (var entry in hardware) if (index.ContainsKey(entry.Item)) duplicates.Add(entry.Item); else index.Add(entry.Item, entry.Path);
            string PathOf(IEngineeringInstance item) => item is DeviceItem device && !duplicates.Contains(device) && index.TryGetValue(device, out string path) ? path : null;

            var network = selected.Item.GetService<NetworkInterface>();
            var systems = network.IoControllers.Select(controller => controller.IoSystem).Where(system => system != null).ToArray();
            var roles = new Dictionary<string, string>(StringComparer.Ordinal) { [selected.Path] = "controller" };
            var queue = new Queue<DeviceItem>(); queue.Enqueue(selected.Item);
            int unresolvedDevices = 0;
            foreach (var connector in systems.SelectMany(system => system.ConnectedIoDevices))
            {
                var owner = OwnerItem(connector);
                string path = PathOf(owner);
                if (path == null) { unresolvedDevices++; continue; }
                if (!roles.ContainsKey(path)) { roles[path] = "ioDevice"; queue.Enqueue(owner); }
            }
            var interfaces = new JArray();
            bool complete = unresolvedDevices == 0;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (queue.Count > 0)
            {
                var item = queue.Dequeue();
                string path = PathOf(item);
                if (!visited.Add(path)) continue;
                if (visited.Count > TopologyInterfaceLimit) { complete = false; break; }
                var ports = new JArray();
                foreach (var port in item.GetService<NetworkInterface>()?.Ports ?? Enumerable.Empty<NetworkPort>())
                {
                    var partners = new JArray();
                    int unresolved = 0;
                    foreach (var partner in port.ConnectedPorts)
                    {
                        string partnerPath = PathOf(partner.OwnedBy);
                        if (partnerPath == null) { unresolved++; continue; }
                        partners.Add(partnerPath);
                        var partnerInterface = partner.Interface?.OwnedBy as DeviceItem;
                        string interfacePath = PathOf(partnerInterface);
                        if (interfacePath == null) { unresolved++; continue; }
                        if (!roles.ContainsKey(interfacePath)) { roles[interfacePath] = "other"; queue.Enqueue(partnerInterface); }
                    }
                    var portItem = port.OwnedBy as DeviceItem;
                    ports.Add(new JObject { ["path"] = PathOf(portItem), ["name"] = portItem?.Name, ["partners"] = new JArray(partners.Values<string>().OrderBy(value => value, StringComparer.Ordinal)), ["unresolvedPartners"] = unresolved });
                }
                interfaces.Add(new JObject { ["path"] = path, ["deviceName"] = DeviceNameOf(item), ["itemName"] = (item.Parent as DeviceItem)?.Name, ["role"] = roles[path], ["ports"] = ports });
            }
            var attributes = new JObject();
            foreach (string name in PnTopologyRules.ReplacementAttributes)
            {
                bool declared = Declares(selected.Item, name);
                var row = new JObject { ["declared"] = declared, ["writable"] = declared && Writable(selected.Item, name) };
                if (declared)
                    try { row["value"] = ChangeScalar(selected.Item.GetAttribute(name)); }
                    catch (Exception error) { row["value"] = JValue.CreateNull(); row["readError"] = error.Message; }
                attributes[name] = row;
            }
            var review = PnTopologyRules.Review(new JObject
            {
                ["controller"] = new JObject { ["interfacePath"] = selected.Path, ["deviceName"] = DeviceNameOf(selected.Item), ["attributes"] = attributes,
                    ["ioSystems"] = new JArray(systems.Select(system => new JObject { ["name"] = system.Name, ["number"] = system.Number, ["ioDevices"] = system.ConnectedIoDevices.Count })) },
                ["interfaces"] = interfaces, ["complete"] = complete,
            });
            if (unresolvedDevices != 0) review["summary"]["unresolvedIoDevices"] = unresolvedDevices;
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            result["topologyReview"] = review;
            result["completeness"] = new JObject { ["complete"] = review["summary"].Value<bool>("complete"),
                ["scope"] = "The selected IO controller interface's IO systems: every assigned IO device interface with its ports and native ConnectedPorts, and every interface reached through configured port links (at most " + TopologyInterfaceLimit + "). Offline configuration only; physical cabling is not observed." };
            return result;
        }

        // The device item owning a native IO connector, interface or port.
        private static DeviceItem OwnerItem(IEngineeringObject item)
        {
            for (int depth = 0; item != null && depth < 32; depth++)
            {
                if (item is DeviceItem device) return device;
                if (item is IoConnector connector) item = connector.Parent;
                else if (item is NetworkInterface network) item = network.OwnedBy;
                else if (item is NetworkPort port) item = port.OwnedBy;
                else return null;
            }
            return null;
        }

        private static string DeviceNameOf(IEngineeringInstance item)
        {
            for (int depth = 0; item != null && depth < 64; depth++, item = item.Parent)
                if (item is Device device) return device.Name;
            return null;
        }

        // Every port item of the project for name resolution: device (station) name and the names of the items above its interface.
        private static PnTopologyRules.PortCandidate[] PortCandidates(IEnumerable<HardwareEntry> hardware)
        {
            var result = new List<PnTopologyRules.PortCandidate>();
            foreach (var entry in hardware)
            {
                var port = entry.Item.GetService<NetworkPort>();
                if (port == null) continue;
                var names = new List<string>();
                // The port's own interface (NetworkPort.Interface); a bus adapter's port sits under the adapter, not the interface.
                var owner = port.Interface?.OwnedBy as DeviceItem ?? entry.Item.Parent as DeviceItem;
                string interfaceName = owner?.Name;
                IEngineeringInstance cursor = owner?.Parent;
                for (int depth = 0; cursor != null && depth < 64; depth++, cursor = cursor.Parent)
                {
                    if (cursor is DeviceItem ancestor) names.Add(ancestor.Name);
                    else if (cursor is Device device) { names.Add(device.Name); break; }
                }
                result.Add(new PnTopologyRules.PortCandidate { Path = entry.Path, Name = entry.Item.Name, InterfaceName = interfaceName, DeviceNames = names.ToArray() });
            }
            return result.ToArray();
        }

        private sealed class PortLink { internal string Path, PartnerPath; internal NetworkPort Port, Partner; }

        // hardware_port_connect with items: every link is resolved, checked against the unchanged project and against the other
        // items, and a name end records its resolved path in the item, so the preview, apply and preservation use exact paths.
        private PortLink[] PreparePortLinks(EngineeringChange change, Project project, JObject preview)
        {
            var requests = PnTopologyRules.ParseLinks(change.Payload);
            var budget = new ScanBudget(50000);
            var hardware = DeviceItems(project, budget).ToArray();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Hardware lookup for the port links exceeds 50000 items.");
            var byPath = hardware.GroupBy(entry => entry.Path, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            var candidates = requests.Any(link => link.ByName || link.PartnerByName) ? PortCandidates(hardware) : null;
            var items = (JArray)change.Payload["items"];
            var links = new PortLink[requests.Length];
            for (int index = 0; index < requests.Length; index++)
            {
                var request = requests[index];
                string End(string recorded, bool byName, string device, string port, string key)
                {
                    string where = "items[" + index + "]." + key;
                    if (!byName) return recorded;
                    string resolved = PnTopologyRules.ResolvePort(candidates, device, port, where);
                    if (recorded != null && recorded != resolved)
                        throw new BridgeException("PreviewStale", where + " " + device + " " + port + " now resolves to " + resolved + ", not to the recorded " + recorded + ". Prepare again.");
                    items[index][key] = resolved;
                    return resolved;
                }
                var link = new PortLink { Path = End(request.HardwarePath, request.ByName, request.Device, request.Port, "hardwarePath"),
                    PartnerPath = End(request.PartnerHardwarePath, request.PartnerByName, request.PartnerDevice, request.PartnerPort, "partnerHardwarePath") };
                NetworkPort Port(string path)
                {
                    if (!byPath.TryGetValue(path, out var entries)) throw new BridgeException("HardwareNotFound", "items[" + index + "]: no hardware item matches " + path + ".");
                    if (entries.Length != 1) throw new BridgeException("AmbiguousTarget", "items[" + index + "]: " + entries.Length + " hardware items share the path " + path + ".");
                    return entries[0].Item.GetService<NetworkPort>() ?? throw new BridgeException("UnsupportedCapability", "items[" + index + "]: the hardware item exposes no native NetworkPort: " + path);
                }
                link.Port = Port(link.Path);
                link.Partner = link.Path == link.PartnerPath ? link.Port : Port(link.PartnerPath);
                links[index] = link;
            }
            var native = links.SelectMany(link => new[] { (link.Path, link.Port), (link.PartnerPath, link.Partner) }).GroupBy(pair => pair.Item1, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Item2, StringComparer.Ordinal);
            PnTopologyRules.RequireConnectable(links.Select(link => (link.Path, link.PartnerPath)).ToList(),
                path => native[path].ConnectedPorts.Select(partner => PortName(partner)).ToArray());
            if (preview != null)
            {
                foreach (var (link, index) in links.Select((link, index) => (link, index)))
                    ((JArray)preview["effects"]).Add(new JObject { ["index"] = index, ["hardwarePath"] = link.Path, ["partnerHardwarePath"] = link.PartnerPath, ["action"] = "connect",
                        ["port"] = PortName(link.Port), ["partnerPort"] = PortName(link.Partner) });
                ((JArray)preview["warnings"]).Add("All " + links.Length + " links share one checkpoint archive, one device compile and one save. Every link joins two free ports; port options, cable data and alternative partners stay unchanged. " +
                    "A failure after the first link leaves the change recovery_required; restore the checkpoint.");
            }
            return links;
        }

        private void ApplyPortLinks(EngineeringChange change, Project project)
        {
            // The checks run again against the project as it is now, before the first link is written.
            var links = PreparePortLinks(change, project, null);
            for (int index = 0; index < links.Length; index++)
            {
                try
                {
                    links[index].Port.ConnectToPort(links[index].Partner);
                    if (!links[index].Port.ConnectedPorts.Contains(links[index].Partner) || !links[index].Partner.ConnectedPorts.Contains(links[index].Port))
                        throw new BridgeException("MutationVerificationFailed", "Native forward/reverse ConnectedPorts readback does not show the link.");
                }
                catch (Exception error)
                {
                    var bridge = error as BridgeException;
                    throw new BridgeException(bridge?.Code ?? "EngineeringError", "items[" + index + "]: " + error.Message + " " +
                        (index == 0 ? "No link was written before it." : "Links 0.." + (index - 1) + " were already written; recover from the checkpoint."));
                }
            }
            // Every link reads back once more after the last write: a later link must not have replaced an earlier one.
            var readback = new JArray();
            foreach (var link in links)
            {
                bool connected = link.Port.ConnectedPorts.Contains(link.Partner) && link.Partner.ConnectedPorts.Contains(link.Port);
                if (!connected) throw new BridgeException("MutationVerificationFailed", "The link " + link.Path + " - " + link.PartnerPath + " no longer reads back after the last write.");
                readback.Add(new JObject { ["hardwarePath"] = link.Path, ["partnerHardwarePath"] = link.PartnerPath, ["connected"] = true,
                    ["partners"] = new JArray(link.Port.ConnectedPorts.Select(PortName)), ["partnerPartners"] = new JArray(link.Partner.ConnectedPorts.Select(PortName)) });
            }
            change.Readbacks.Add(new JObject { ["role"] = "port-links", ["links"] = readback });
        }
    }
}
