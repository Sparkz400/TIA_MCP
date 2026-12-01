using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// PnTopologyRules: the topology review of one IO system, the cabling list of hardware_port_connect items and the
// device-replacement attribute request of hardware_attributes. Synthetic fixture names only.
internal static class PnTopologyChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refused(Action action, string code, string label, string fragment = null)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code && (fragment == null || error.Message.Contains(fragment, StringComparison.Ordinal))) { count++; Console.WriteLine("PASS " + label); return; }
            throw new InvalidOperationException("Not refused with " + code + ": " + label);
        }

        // Review: controller C with Port_1/Port_2; A links to C; B links to A only (reachable through A); D has no link;
        // E links only to F, an interface outside the IO system that nothing joins to C.
        const string root = "/projects/P/devices/";
        string Iface(string device) => root + device + "/items/Head/items/PN";
        string Port(string device, int n) => Iface(device) + "/items/Port_" + n;
        JObject PortRow(string device, int n, params string[] partners) => new JObject { ["path"] = Port(device, n), ["name"] = "Port_" + n, ["partners"] = new JArray(partners), ["unresolvedPartners"] = 0 };
        JObject Interface(string device, string role, params JObject[] ports) => new JObject { ["path"] = Iface(device), ["deviceName"] = device, ["role"] = role, ["ports"] = new JArray(ports) };
        JObject Input(object replacementValue, bool declared = true, bool complete = true) => new JObject
        {
            ["controller"] = new JObject { ["interfacePath"] = Iface("C"), ["deviceName"] = "C", ["ioSystems"] = new JArray(new JObject { ["name"] = "IoSys", ["number"] = 100 }),
                ["attributes"] = new JObject { [PnTopologyRules.DeviceReplacement] = declared ? new JObject { ["declared"] = true, ["writable"] = true, ["value"] = replacementValue as JToken ?? JToken.FromObject(replacementValue) } : new JObject { ["declared"] = false } } },
            ["interfaces"] = new JArray(
                Interface("C", "controller", PortRow("C", 1, Port("A", 1)), PortRow("C", 2)),
                Interface("A", "ioDevice", PortRow("A", 1, Port("C", 1)), PortRow("A", 2, Port("B", 1))),
                Interface("B", "ioDevice", PortRow("B", 1, Port("A", 2)), PortRow("B", 2)),
                Interface("D", "ioDevice", PortRow("D", 1), PortRow("D", 2)),
                Interface("E", "ioDevice", PortRow("E", 1, Port("F", 1))),
                Interface("F", "other", PortRow("F", 1, Port("E", 1)))),
            ["complete"] = complete,
        };
        string Verdict(JObject review, string device) => review["devices"].Single(row => row.Value<string>("deviceName") == device).Value<string>("verdict");

        var enabled = PnTopologyRules.Review(Input(true));
        Check(enabled["controller"].Value<string>("deviceReplacement") == "enabled", "Review reads the controller's DeviceReplacementWithoutExchangeableMedium");
        Check(Verdict(enabled, "D") == "wouldWarn", "A device without any configured partner would warn when replacement is enabled");
        Check(Verdict(enabled, "A") == "configured" && Verdict(enabled, "B") == "configured", "A device joined to the controller by a chain of links, directly or through another device, is configured");
        Check(Verdict(enabled, "E") == "unverified", "A device whose links do not reach the controller is unverified, not configured");
        Check(enabled["summary"].Value<int>("wouldWarn") == 1 && enabled["summary"].Value<int>("ioDevices") == 4 && enabled["summary"].Value<bool>("complete"), "The summary counts the verdicts of the IO devices only");
        Check(enabled["devices"].Single(row => row.Value<string>("deviceName") == "D")["freePorts"].Count() == 2, "freePorts lists the ports without a partner for the cabling list");
        Check(enabled["remedies"] is JArray remedies && remedies.Count == 2 && remedies[1]["payload"]["attributes"].Value<bool>(PnTopologyRules.DeviceReplacement) == false,
            "Both remedies are offered: the cabling list, or switching device replacement off on the controller interface");
        Check(enabled["controller"]["ports"].Count() == 2 && enabled["otherInterfaces"].Single().Value<bool>("reachableFromController") == false, "The controller's ports and the other reached interfaces are reported");

        var disabled = PnTopologyRules.Review(Input(false));
        Check(disabled["devices"].All(row => row.Value<string>("verdict") == "notApplicable") && disabled["remedies"] == null, "With replacement disabled no device would warn and no remedy is offered");
        var undeclared = PnTopologyRules.Review(Input(true, declared: false));
        Check(undeclared["controller"].Value<string>("deviceReplacement") == "notDeclared" && undeclared["devices"].All(row => row.Value<string>("verdict") == "unknown"), "An undeclared replacement attribute predicts nothing");
        var unreadable = PnTopologyRules.Review(Input(JValue.CreateNull()));
        Check(unreadable["controller"].Value<string>("deviceReplacement") == "unreadable" && Verdict(unreadable, "D") == "unknown", "An unreadable replacement value predicts nothing");

        var partial = Input(true, complete: false);
        var cut = PnTopologyRules.Review(partial);
        Check(Verdict(cut, "E") == "incomplete" && Verdict(cut, "D") == "wouldWarn" && !cut["summary"].Value<bool>("complete"), "A truncated walk makes an unreached linked device incomplete, never configured or unverified");
        var unresolved = Input(true);
        unresolved["interfaces"][1]["ports"][1]["unresolvedPartners"] = 1;
        var withUnresolved = PnTopologyRules.Review(unresolved);
        Check(Verdict(withUnresolved, "A") == "incomplete" && !withUnresolved["summary"].Value<bool>("complete"), "A partner outside the resolved project makes the device incomplete and the review incomplete");

        var portless = Input(true);
        ((JArray)portless["interfaces"]).Add(Interface("G", "ioDevice"));
        var withPortless = PnTopologyRules.Review(portless);
        Check(Verdict(withPortless, "G") == "noPortsListed" && withPortless["summary"].Value<int>("wouldWarn") == 1 && !withPortless["summary"].Value<bool>("complete"),
            "A device interface listing no ports predicts nothing and makes the review incomplete, never wouldWarn");

        // Cabling list parsing.
        JObject Items(params JObject[] items) => new JObject { ["items"] = new JArray(items) };
        var byName = new JObject { ["device"] = "D", ["port"] = "Port_1", ["partnerDevice"] = "B", ["partnerPort"] = "PN/Port_2" };
        var parsed = PnTopologyRules.ParseLinks(Items(byName, new JObject { ["hardwarePath"] = Port("E", 2), ["partnerHardwarePath"] = Port("C", 2) }));
        Check(parsed.Length == 2 && parsed[0].ByName && parsed[0].PartnerByName && !parsed[1].ByName && parsed[1].HardwarePath == Port("E", 2), "A cabling list mixes name ends and exact path ends");
        Refused(() => PnTopologyRules.ParseLinks(new JObject { ["items"] = new JArray(byName), ["hardwarePath"] = "x" }), "InvalidRequest", "A payload with items carries nothing else");
        Refused(() => PnTopologyRules.ParseLinks(Items()), "InvalidRequest", "An empty cabling list is refused");
        Refused(() => PnTopologyRules.ParseLinks(new JObject { ["items"] = new JArray(Enumerable.Range(0, PnTopologyRules.MaxLinks + 1).Select(_ => byName.DeepClone())) }), "InvalidRequest", "More than MaxLinks links are refused");
        Refused(() => PnTopologyRules.ParseLinks(Items(new JObject { ["device"] = "D", ["partnerDevice"] = "B", ["partnerPort"] = "Port_1" })), "InvalidRequest", "A device without its port is refused");
        Refused(() => PnTopologyRules.ParseLinks(Items(new JObject { ["hardwarePath"] = Port("D", 1) })), "InvalidRequest", "A link without a partner end is refused");
        Refused(() => PnTopologyRules.ParseLinks(Items(new JObject { ["hardwarePath"] = Port("D", 1), ["partnerHardwarePath"] = Port("B", 2), ["cableLength"] = 50 })), "InvalidRequest", "An unknown field in a link is refused", "cableLength");
        Refused(() => PnTopologyRules.ParseLinks(Items(new JObject { ["hardwarePath"] = 5, ["partnerHardwarePath"] = Port("B", 2) })), "InvalidRequest", "A non-string end is refused");

        // Name resolution: device (station) or head-module name plus port or interface/port name; exactly one match.
        PnTopologyRules.PortCandidate Candidate(string device, string head, string iface, string port) => new PnTopologyRules.PortCandidate
            { Path = root + device + "/items/" + head + "/items/" + iface + "/items/" + port, Name = port, InterfaceName = iface, DeviceNames = new[] { head, device } };
        var candidates = new[] { Candidate("Station_1", "Valves", "PN", "Port_1"), Candidate("Station_1", "Valves", "PN", "Port_2"),
            Candidate("Station_2", "Plc", "X1", "Port_1"), Candidate("Station_2", "Plc", "X2", "Port_1") };
        Check(PnTopologyRules.ResolvePort(candidates, "Valves", "Port_2", "items[0].hardwarePath") == candidates[1].Path, "A head-module name and port name resolve to the one port");
        Check(PnTopologyRules.ResolvePort(candidates, "Station_1", "PN/Port_1", "items[0].hardwarePath") == candidates[0].Path, "A station name and interface/port name resolve to the one port");
        Refused(() => PnTopologyRules.ResolvePort(candidates, "Plc", "Port_1", "items[0].hardwarePath"), "AmbiguousTarget", "A port name on two interfaces of one device is ambiguous", "interface/port");
        Check(PnTopologyRules.ResolvePort(candidates, "Plc", "X2/Port_1", "items[0].hardwarePath") == candidates[3].Path, "Naming the interface resolves the ambiguity");
        Refused(() => PnTopologyRules.ResolvePort(candidates, "Valves", "Port_3", "items[0].hardwarePath"), "ObjectNotFound", "An unknown port is refused with the device's ports", "PN/Port_1");
        Refused(() => PnTopologyRules.ResolvePort(candidates, "Missing", "Port_1", "items[0].hardwarePath"), "ObjectNotFound", "An unknown device is refused");

        // Collision checks against the unchanged project and across items.
        var free = new Dictionary<string, string[]>();
        IReadOnlyCollection<string> Partners(string port) => free.TryGetValue(port, out var value) ? value : Array.Empty<string>();
        PnTopologyRules.RequireConnectable(new List<(string, string)> { ("a1", "b1"), ("b2", "c1") }, Partners);
        count++; Console.WriteLine("PASS Distinct free ports connect");
        Refused(() => PnTopologyRules.RequireConnectable(new List<(string, string)> { ("a1", "a1") }, Partners), "InvalidRequest", "A self-loop is refused", "itself");
        Refused(() => PnTopologyRules.RequireConnectable(new List<(string, string)> { ("a1", "b1"), ("b1", "a1") }, Partners), "InvalidRequest", "A link listed again in reverse is refused", "both use port");
        Refused(() => PnTopologyRules.RequireConnectable(new List<(string, string)> { ("a1", "b1"), ("c1", "a1") }, Partners), "InvalidRequest", "One port in two links is refused", "items[0] and items[1]");
        free["b1"] = new[] { "Station_9/PN/Port_1" };
        Refused(() => PnTopologyRules.RequireConnectable(new List<(string, string)> { ("a1", "b1") }, Partners), "InvalidRequest", "A port that already has a partner is refused", "hardware_port_disconnect");

        // Device-replacement attributes of hardware_attributes.
        PnTopologyRules.RequireReplacementRequest(new JObject { ["Comment"] = "x" }, false, null);
        count++; Console.WriteLine("PASS Requests without replacement attributes are not checked here");
        PnTopologyRules.RequireReplacementRequest(new JObject { [PnTopologyRules.DeviceReplacement] = false }, true, true);
        PnTopologyRules.RequireReplacementRequest(new JObject { [PnTopologyRules.DeviceReplacement] = true, [PnTopologyRules.OverwriteDeviceNames] = true }, true, false);
        PnTopologyRules.RequireReplacementRequest(new JObject { [PnTopologyRules.OverwriteDeviceNames] = true }, true, true);
        count++; Console.WriteLine("PASS Replacement off, replacement on with overwriting, and overwriting under enabled replacement are admitted");
        Refused(() => PnTopologyRules.RequireReplacementRequest(new JObject { [PnTopologyRules.DeviceReplacement] = false }, false, null), "UnsupportedCapability", "Replacement attributes on an item without an IO controller are refused");
        Refused(() => PnTopologyRules.RequireReplacementRequest(new JObject { [PnTopologyRules.DeviceReplacement] = "false" }, true, true), "InvalidRequest", "A non-boolean replacement value is refused");
        Refused(() => PnTopologyRules.RequireReplacementRequest(new JObject { [PnTopologyRules.OverwriteDeviceNames] = true }, true, false), "InvalidRequest", "Overwriting device names without device replacement is refused");
        Refused(() => PnTopologyRules.RequireReplacementRequest(new JObject { [PnTopologyRules.DeviceReplacement] = false, [PnTopologyRules.OverwriteDeviceNames] = true }, true, true), "InvalidRequest", "Overwriting device names while switching replacement off is refused");
        Check(PnTopologyRules.ReplacementAttributes.All(name => !name.StartsWith("Failsafe", StringComparison.Ordinal) && !name.StartsWith("F_", StringComparison.Ordinal)), "The widened hardware_attributes names hold no F-parameter");

        // The attribute names are the ones the captured capability profiles declare ReadWrite on IO-controller interfaces.
        using var stream = typeof(PnTopologyRules).Assembly.GetManifestResourceStream("TiaMcp.HardwareCatalogProfiles.v1.json");
        var profiles = JObject.Parse(new StreamReader(stream).ReadToEnd());
        var declaring = profiles["profiles"].SelectMany(profile => profile["items"]).Where(item => item["attributes"].Any(attribute => attribute.Value<string>("name") == PnTopologyRules.DeviceReplacement)).ToArray();
        Check(declaring.Length >= 2 && declaring.All(item => PnTopologyRules.ReplacementAttributes.All(name => item["attributes"].Any(attribute => attribute.Value<string>("name") == name && attribute.Value<string>("accessMode") == "ReadWrite" && attribute.Value<string>("type") == "System.Boolean"))),
            "Both replacement attributes are declared ReadWrite System.Boolean on the profiled IO-controller interfaces");
        return count;
    }
}
