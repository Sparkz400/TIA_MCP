using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// hardware_copy_device: payload shape and copy count, names, IPv4 addresses, copy paths, collisions and the replaceExisting
// decision, address uniqueness per subnet, the configured-hardware preservation policy, and a source guard that the
// temporary master copy is deleted in a finally block. Synthetic devices named like the owned scratch fixture.
internal static class DeviceCopyChecks
{
    private const string Root = "/projects/Fixture";
    private const string Source = Root + "/devices/Drive";

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refuse(Action action, string code, string label, string text = null)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code && (text == null || error.Message.Contains(text, StringComparison.Ordinal))) { Check(true, label); return; }
            catch (BridgeException error) { throw new InvalidOperationException("Expected " + code + " (" + label + "), observed " + error.Code + ": " + error.Message); }
            throw new InvalidOperationException("Expected " + code + ": " + label);
        }
        JObject Copy(int n, string ip = null) => new() { ["name"] = "Drive_" + n, ["headModuleName"] = "Axis_" + n, ["ipAddress"] = ip ?? "192.168.0." + (20 + n), ["subnetName"] = "PN/IE_1", ["ioSystemName"] = "PROFINET IO-System" };
        JObject Payload(params JObject[] copies) => new() { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(copies) };

        // Shape and count.
        var request = DeviceCopyRules.Parse(Payload(Copy(1), Copy(2), Copy(3)), false);
        Check(request.Copies.Length == 3 && request.Copies[2].Name == "Drive_3" && request.Copies[1].IpAddress == "192.168.0.22" && !request.ReplaceExisting && request.TargetGroupPath == null,
            "three explicit copies parse with names, addresses and no replacement");
        Refuse(() => DeviceCopyRules.Parse(Payload(), false), "DeviceCopyCountOutOfRange", "no copy is refused");
        Refuse(() => DeviceCopyRules.Parse(Payload(Enumerable.Range(1, 257).Select(n => Copy(n, "10." + (n / 250) + "." + (n % 250 + 1) + ".1")).ToArray()), false), "DeviceCopyCountOutOfRange", "257 copies are refused", "1..256");
        Check(DeviceCopyRules.Parse(Payload(Enumerable.Range(1, 256).Select(n => Copy(n, "10." + (n / 250) + "." + (n % 250 + 1) + ".1")).ToArray()), false).Copies.Length == 256, "256 copies are the upper bound");
        Refuse(() => DeviceCopyRules.Parse(new JObject { ["copies"] = new JArray(Copy(1)) }, false), "InvalidRequest", "a missing source is refused");
        Refuse(() => DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = "Drive", ["copies"] = new JArray(Copy(1)) }, false), "InvalidRequest", "a source that is no exact path is refused");
        Refuse(() => DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(Copy(1)), ["count"] = 3 }, false), "InvalidRequest", "no hidden count or name pattern", "count");
        var extra = Copy(1); extra["port"] = "P1";
        Refuse(() => DeviceCopyRules.Parse(Payload(extra), false), "InvalidRequest", "an unknown copy field is refused", "port");
        Refuse(() => DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(Copy(1)), ["replaceExisting"] = "yes" }, false), "InvalidRequest", "replaceExisting must be a boolean");
        Refuse(() => DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(Copy(1)), ["targetGroupPath"] = Root + "/devices" }, false), "InvalidRequest", "a target that is no user group is refused");
        Check(DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(Copy(1)), ["targetGroupPath"] = Root + "/groups/Line%201" }, false).TargetGroupPath == Root + "/groups/Line%201",
            "a device user group path is accepted as target");

        // Bridge-recorded fields: refused from a caller, accepted at apply.
        var recorded = Payload(Copy(1)); recorded["copyDevicePaths"] = new JArray(Root + "/devices/Drive_1"); recorded["deletedDevicePaths"] = new JArray();
        Refuse(() => DeviceCopyRules.Parse(recorded, false), "InvalidRequest", "a caller cannot supply the recorded copy paths", "recorded by the bridge");
        Check(DeviceCopyRules.Parse(recorded, true).Copies.Length == 1, "apply accepts the paths recorded at preparation");
        var (copyPaths, deletedPaths) = DeviceCopyRules.RecordedPaths(recorded);
        Check(copyPaths.Single() == Root + "/devices/Drive_1" && deletedPaths.Length == 0, "the recorded paths read back");
        Refuse(() => DeviceCopyRules.RecordedPaths(Payload(Copy(1))), "MutationVerificationFailed", "a payload without recorded paths cannot be compared");

        // Names.
        var shout = Copy(2); shout["name"] = "DRIVE_1";
        Refuse(() => DeviceCopyRules.Parse(Payload(Copy(1), shout), false), "DuplicateCopyName", "two copies with one device name (case-insensitive) are refused", "name");
        var head = Copy(2); head["headModuleName"] = "axis_1";
        Refuse(() => DeviceCopyRules.Parse(Payload(Copy(1), head), false), "DuplicateCopyName", "two copies with one head module name are refused", "headModuleName");
        foreach (var bad in new JToken[] { "", " Drive", "Drive\t1", new string('x', 129), 5 })
        {
            var row = Copy(1); row["name"] = bad;
            Refuse(() => DeviceCopyRules.Parse(Payload(row), false), "InvalidRequest", "an unusable name is refused: " + bad.ToString(Newtonsoft.Json.Formatting.None));
        }
        var noSubnet = Copy(1); noSubnet.Remove("subnetName");
        Refuse(() => DeviceCopyRules.Parse(Payload(noSubnet), false), "InvalidRequest", "every copy names its subnet", "subnetName");
        var noIo = Copy(1); noIo.Remove("ioSystemName");
        Check(DeviceCopyRules.Parse(Payload(noIo), false).Copies[0].IoSystemName == null, "the IO system is optional");

        // Addresses: required, strict, never guessed.
        var noIp = Copy(1); noIp.Remove("ipAddress");
        Refuse(() => DeviceCopyRules.Parse(Payload(noIp), false), "InvalidIpAddress", "a missing address refuses instead of guessing the next free one", "none is guessed");
        foreach (var ip in new[] { "192.168.0", "192.168.0.256", "192.168.000.1", "192.168.0.1 ", "::1", "0.1.2.3", "127.0.0.1", "224.0.0.1", "255.255.255.255", "240.0.0.1" })
            Refuse(() => DeviceCopyRules.Parse(Payload(Copy(1, ip)), false), "InvalidIpAddress", "an unusable address is refused: " + ip);
        Check(DeviceCopyRules.Ipv4Refusal("192.168.0.0", "255.255.255.0").Contains("network address") && DeviceCopyRules.Ipv4Refusal("192.168.0.255", "255.255.255.0").Contains("broadcast")
            && DeviceCopyRules.Ipv4Refusal("192.168.0.255", "255.255.0.0") == null && DeviceCopyRules.Ipv4Refusal("192.168.0.0", "not a mask") == null,
            "with the source's subnet mask, the network and broadcast addresses are refused");
        Refuse(() => DeviceCopyRules.Parse(Payload(Copy(1), Copy(2, "192.168.0.21")), false), "AddressConflict", "two copies with one address are refused");

        // Paths.
        Check(DeviceCopyRules.CopyPath(request, request.Copies[0]) == Root + "/devices/Drive_1", "a copy is created beside the source by default");
        var grouped = DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(Copy(1)), ["targetGroupPath"] = Root + "/groups/Line" }, false);
        grouped.Copies[0].Name = "Drive 1/A";
        Check(DeviceCopyRules.CopyPath(grouped, grouped.Copies[0]) == Root + "/groups/Line/devices/Drive%201%2FA", "a copy in a user group gets an escaped path below that group's devices");
        Check(DeviceCopyRules.DevicePathOf(Root + "/devices/Drive/items/Axis/items/PROFINET%20interface") == Source && DeviceCopyRules.DevicePathOf(Source) == Source, "a hardware path names its device");

        // Collisions and replaceExisting.
        var sourceRow = new DeviceCopyRules.ExistingDevice { Path = Source, Name = "Drive", HeadModuleName = "Axis", HeadModuleType = "OrderNumber:6SL3210-1KE12-3AF2/4.7.14" };
        DeviceCopyRules.ExistingDevice Device(string name, string head, string type = null, bool software = false, bool safety = false) =>
            new() { Path = Root + "/devices/" + name, Name = name, HeadModuleName = head, HeadModuleType = type ?? sourceRow.HeadModuleType, HasSoftware = software, HasSafety = safety };
        var plc = Device("PLC_1", "PLC_1", "OrderNumber:6ES7 511-1AL03-0AB0/V4.1", software: true);
        Check(DeviceCopyRules.Deletions(request, sourceRow, new[] { sourceRow, plc }).Count == 0, "no collision plans no deletion");
        var earlier = Device("Drive_2", "Axis_9");
        var byHead = Device("Old", "Axis_3");
        Refuse(() => DeviceCopyRules.Deletions(request, sourceRow, new[] { sourceRow, plc, earlier }), "ObjectExists", "a device name collision refuses without replaceExisting", "replaceExisting");
        Refuse(() => DeviceCopyRules.Deletions(request, sourceRow, new[] { sourceRow, byHead }), "ObjectExists", "a head module name collision refuses without replaceExisting");
        var replace = DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(Copy(1), Copy(2), Copy(3)), ["replaceExisting"] = true }, false);
        var planned = DeviceCopyRules.Deletions(replace, sourceRow, new[] { sourceRow, plc, earlier, byHead });
        Check(planned.Count == 2 && (string)planned[0]["devicePath"] == Root + "/devices/Drive_2" && (int)planned[0]["replacedBy"][0]["copy"] == 1
            && (string)planned[1]["devicePath"] == Root + "/devices/Old" && (string)planned[1]["replacedBy"][0]["collidesOn"][0] == "headModuleName",
            "replaceExisting lists every device it deletes with the copy and field it collides on");
        var self = DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(new JObject { ["name"] = "Drive", ["headModuleName"] = "X", ["ipAddress"] = "192.168.0.30", ["subnetName"] = "PN/IE_1" }), ["replaceExisting"] = true }, false);
        Refuse(() => DeviceCopyRules.Deletions(self, sourceRow, new[] { sourceRow }), "InvalidRequest", "a copy never replaces its source", "source");
        var onPlc = DeviceCopyRules.Parse(new JObject { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(new JObject { ["name"] = "PLC_1", ["headModuleName"] = "X", ["ipAddress"] = "192.168.0.30", ["subnetName"] = "PN/IE_1" }), ["replaceExisting"] = true }, false);
        Refuse(() => DeviceCopyRules.Deletions(onPlc, sourceRow, new[] { sourceRow, plc }), "SoftwareBearingHardware", "replaceExisting never deletes a PLC");
        Refuse(() => DeviceCopyRules.Deletions(replace, sourceRow, new[] { sourceRow, Device("Drive_2", "Axis_9", safety: true) }), "SafetyBoundary", "replaceExisting never deletes safety hardware");
        Refuse(() => DeviceCopyRules.Deletions(replace, sourceRow, new[] { sourceRow, Device("Drive_2", "Axis_9", "OrderNumber:6ES7 155-6AU01-0BN0/V4.1") }), "ReplaceTargetMismatch", "replaceExisting replaces only the source's head module type");

        // Addresses in use on the copy's subnet; a deleted device's address is free.
        var used = new[] { new DeviceCopyRules.SubnetAddress { SubnetName = "PN/IE_1", Address = "192.168.0.22", DevicePath = Root + "/devices/Drive_2" },
            new DeviceCopyRules.SubnetAddress { SubnetName = "PN/IE_2", Address = "192.168.0.21", DevicePath = Root + "/devices/Other" } };
        Refuse(() => DeviceCopyRules.RequireFreeAddresses(request, used, new HashSet<string>()), "AddressInUse", "an address another node of the subnet uses is refused", "Drive_2");
        DeviceCopyRules.RequireFreeAddresses(request, used, new HashSet<string> { Root + "/devices/Drive_2" });
        Check(true, "the address of a device replaceExisting deletes is free; the same address on another subnet does not count");

        // Configured-hardware preservation: unchanged rows stay, deleted devices go, only the copies' rows are new.
        JObject Row(string path, string address = "") => new() { ["path"] = path, ["name"] = path.Split('/').Last(), ["attributes"] = new JObject { ["x"] = address } };
        var before = new JArray(Row(Root + "/devices/PLC_1/items/PLC_1"), Row(Source + "/items/Axis"), Row(Source + "/items/Axis/items/PN", "192.168.0.10"), Row(Root + "/devices/Drive_2/items/Axis_9"));
        var preservedPayload = new JObject { ["copyDevicePaths"] = new JArray(Root + "/devices/Drive_1", Root + "/devices/Drive_2"), ["deletedDevicePaths"] = new JArray(Root + "/devices/Drive_2") };
        var after = new JArray(Row(Root + "/devices/PLC_1/items/PLC_1"), Row(Source + "/items/Axis"), Row(Source + "/items/Axis/items/PN", "192.168.0.10"),
            Row(Root + "/devices/Drive_1/items/Axis_1"), Row(Root + "/devices/Drive_1/items/Axis_1/items/PN", "192.168.0.21"), Row(Root + "/devices/Drive_2/items/Axis_2"));
        HardwareEngineeringRules.RequirePreserved(DeviceCopyRules.Kind, preservedPayload, before, after);
        Check(true, "preservation accepts the copies' new rows and the replaced device's removed rows");
        var changedSource = (JArray)after.DeepClone(); changedSource[2]["attributes"]["x"] = "192.168.0.99";
        Refuse(() => HardwareEngineeringRules.RequirePreserved(DeviceCopyRules.Kind, preservedPayload, before, changedSource), "MutationVerificationFailed", "a changed source row fails preservation", "unrelated");
        var stray = (JArray)after.DeepClone(); stray.Add(Row(Root + "/devices/Unplanned/items/X"));
        Refuse(() => HardwareEngineeringRules.RequirePreserved(DeviceCopyRules.Kind, preservedPayload, before, stray), "MutationVerificationFailed", "a device the preview did not name fails preservation");
        var missing = new JArray(after.Take(3).Select(row => row.DeepClone()));
        Refuse(() => HardwareEngineeringRules.RequirePreserved(DeviceCopyRules.Kind, preservedPayload, before, missing), "MutationVerificationFailed", "a copy without rows fails preservation", "no configured hardware rows");
        var kept = (JArray)after.DeepClone(); kept.Add(Row(Root + "/devices/Old/items/Axis_3"));
        var deletedOld = new JObject { ["copyDevicePaths"] = new JArray(Root + "/devices/Drive_1", Root + "/devices/Drive_2"), ["deletedDevicePaths"] = new JArray(Root + "/devices/Drive_2", Root + "/devices/Old") };
        Refuse(() => HardwareEngineeringRules.RequirePreserved(DeviceCopyRules.Kind, deletedOld, before, kept), "MutationVerificationFailed", "a planned deletion without rows before fails", "had no rows");
        Check(HardwareEngineeringRules.Applies(DeviceCopyRules.Kind) && CompileOnlyRules.CompilesEveryDevice(DeviceCopyRules.Kind),
            "the copy joins the configured-hardware preservation (so it requires compile=true) and compiles every device");

        // Source guard: the master copy is created once, before the loop, and deleted in a finally block whatever happens.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "src", "TiaMcp.Openness.V21", "OpennessSession.HardwareCopy.cs"))) directory = directory.Parent;
        string source = File.ReadAllText(Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository root not found."), "src", "TiaMcp.Openness.V21", "OpennessSession.HardwareCopy.cs"));
        int create = source.IndexOf("masterCopies.Create(", StringComparison.Ordinal), loop = source.IndexOf("foreach (var copy in request.Copies)", create, StringComparison.Ordinal);
        int final = source.IndexOf("finally", loop, StringComparison.Ordinal), delete = source.IndexOf("master.Delete()", final, StringComparison.Ordinal);
        Check(create > 0 && loop > create && final > loop && delete > final && source.IndexOf("CreateFrom(master)", loop, StringComparison.Ordinal) is int from && from > loop && from < final
            && System.Text.RegularExpressions.Regex.Matches(source, @"master\.Delete\(\)").Count == 1,
            "one master copy before the copy loop, CreateFrom per copy, and its only Delete in the finally block");
        Check(source.Contains("\"DeviceCopyIncomplete\"", StringComparison.Ordinal) && source.Contains("[\"createdDevices\"]", StringComparison.Ordinal) && source.Contains("[\"deletedDevices\"]", StringComparison.Ordinal),
            "a failure after the first write names the created and deleted devices");
        return count;
    }
}
