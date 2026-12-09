using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// Device identity capture/restore rules (DeviceIdentityRules): the restore plan per item (restore or notRestored with the
// reason), structural refusals, telegram plans in both modes, address ranges, overlaps and the readback comparison.
// Synthetic G120C PN identities named like the owned scratch fixture of the native qualification.
internal static class DeviceIdentityChecks
{
    private const string Root = "/projects/Fixture/devices/";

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
        JObject Address(string id, int? start, int bits) => new() { ["id"] = id, ["direction"] = id, ["startAddress"] = start, ["addressUnit"] = "byte", ["length"] = bits };
        JObject Telegram(string id, int number, int bytes, int? input, int? output) => new()
        {
            ["id"] = id, ["type"] = id.Split('#')[0], ["number"] = number, ["inputBytes"] = bytes, ["outputBytes"] = bytes, ["addressesComplete"] = true,
            ["addresses"] = new JArray(Address("Input", input, bytes * 8), Address("Output", output, bytes * 8)),
        };
        JObject Identity(string name, int ip, JArray telegrams, bool template = false, JArray partners = null, string type = "OrderNumber:6SL3210-1KE21-3AF1/4.7.14")
        {
            var identity = new JObject
            {
                ["schemaVersion"] = 1, ["devicePath"] = Root + name, ["deviceName"] = name,
                ["headModule"] = new JObject { ["name"] = name + "_HM", ["typeIdentifier"] = type },
                ["interface"] = new JObject
                {
                    ["indexPath"] = new JArray(0, 1), ["itemName"] = "PROFINET interface", ["typeIdentifier"] = "PN-IF",
                    ["node"] = new JObject { ["name"] = "E1", ["subnetName"] = "DriveNet", ["attributes"] = new JObject { ["Address"] = "192.168.0." + ip, ["SubnetMask"] = "255.255.255.0", ["PnDeviceNameAutoGeneration"] = false, ["PnDeviceName"] = name.ToLowerInvariant() } },
                    ["connector"] = new JObject { ["index"] = 0, ["ioSystem"] = new JObject { ["name"] = "DriveIoSystem", ["number"] = 100, ["subnetName"] = "DriveNet" }, ["attributes"] = new JObject { ["PnDeviceNumber"] = ip - 10 }, ["otherConnectorsAssigned"] = false },
                    ["ports"] = new JArray(
                        new JObject { ["index"] = 0, ["itemName"] = "Port_1", ["partners"] = partners ?? new JArray() },
                        new JObject { ["index"] = 1, ["itemName"] = "Port_2", ["partners"] = new JArray() }),
                },
                ["drives"] = new JArray(new JObject { ["host"] = 0, ["path"] = "/items/Drive", ["typeIdentifier"] = type, ["driveObjects"] = new JArray(new JObject { ["index"] = 0, ["number"] = 1, ["telegrams"] = telegrams, ["fDestinations"] = new JArray() }) }),
            };
            if (template)
            {
                identity["interface"]["node"]["writable"] = new JArray("Address", "SubnetMask", "PnDeviceNameAutoGeneration", "PnDeviceName");
                identity["interface"]["connector"]["writable"] = new JArray("PnDeviceNumber");
                identity["drives"][0]["driveObjects"][0]["startAddressWritable"] = true;
                identity["drives"][0]["driveObjects"][0]["fDestinationWritable"] = new JArray();
            }
            return identity;
        }
        JArray Main(int number, int bytes, int start) => new(Telegram("MainTelegram", number, bytes, start, start));
        var partner = new JArray(new JObject { ["devicePath"] = "/projects/Fixture/devices/PLC_1", ["indexPath"] = new JArray(1, 0, 0), ["path"] = "PLC_1/PROFINET interface_1/Port_1" });
        var reference = Identity("Ref", 40, Main(20, 12, 300), true);
        var target = Identity("T1", 21, Main(1, 4, 256), partners: partner);
        JObject Row(JArray plan, string item) => plan.OfType<JObject>().Single(row => row.Value<string>("item") == item);

        // The plan in telegram mode target.
        var plan = DeviceIdentityRules.Plan(target, reference, "target");
        Check(Row(plan, "deviceName")["expected"].Value<string>() == "T1" && Row(plan, "headModuleName")["expected"].Value<string>() == "T1_HM" && Row(plan, "subnet")["expected"].Value<string>() == "DriveNet",
            "names and the subnet are restored to the target's");
        Check(Row(plan, "node.Address")["expected"].Value<string>() == "192.168.0.21" && Row(plan, "node.Address").Value<string>("action") == "restore"
            && Row(plan, "connector.PnDeviceNumber")["expected"].Value<int>() == 11 && Row(plan, "ioSystem")["expected"].Value<string>("name") == "DriveIoSystem",
            "IP address, device number and IO system are restored to the target's");
        Check(Row(plan, "port[0]")["expected"].ToString(Newtonsoft.Json.Formatting.None) == "[{\"devicePath\":\"/projects/Fixture/devices/PLC_1\",\"indexPath\":[1,0,0]}]" && Row(plan, "port[0]").Value<string>("portName") == "Port_1"
            && ((JArray)Row(plan, "port[1]")["expected"]).Count == 0, "port partners are restored by device path and item position; an unconnected port stays unconnected");
        var telegrams = Row(plan, "telegrams[0/0]");
        Check(telegrams["ops"].Count() == 2 && telegrams["ops"][0].Value<string>("op") == "change" && telegrams["ops"][0].Value<int>("number") == 1 && telegrams["ops"][1].Value<string>("op") == "resizeIfDiffers"
            && telegrams["expected"][0].Value<int>("number") == 1 && telegrams["expected"][0]["addresses"][0].Value<int>("startAddress") == 256 && telegrams.Value<string>("startAddresses") == "restore",
            "telegrams target: the target's telegram number comes back (change, then resize check) and its start addresses are restored");

        // notRestored instead of a write the template does not expose.
        var narrow = (JObject)reference.DeepClone();
        narrow["interface"]["node"]["writable"] = new JArray("Address");
        narrow["interface"]["connector"]["writable"] = new JArray();
        narrow["drives"][0]["driveObjects"][0]["startAddressWritable"] = false;
        var limited = DeviceIdentityRules.Plan(target, narrow, "target");
        Check(Row(limited, "node.PnDeviceName").Value<string>("action") == "notRestored" && Row(limited, "node.PnDeviceName").Value<string>("reason").Contains("PnDeviceName", StringComparison.Ordinal)
            && Row(limited, "connector.PnDeviceNumber").Value<string>("action") == "notRestored" && Row(limited, "telegrams[0/0]").Value<string>("startAddresses") == "notRestored"
            && Row(limited, "node.Address").Value<string>("action") == "restore",
            "an attribute the template does not declare readable and writable is notRestored with the reason, never written");
        var generating = (JObject)reference.DeepClone();
        generating["interface"]["node"]["writable"] = new JArray("Address", "PnDeviceNameAutoGeneration");
        Check(Row(DeviceIdentityRules.Plan(target, generating, "target"), "node.PnDeviceName").Value<string>("action") == "restore",
            "a directly set PROFINET device name is restored after generation is switched off, although a generating template does not declare the name writable");
        var generated = (JObject)target.DeepClone();
        generated["interface"]["node"]["attributes"]["PnDeviceNameAutoGeneration"] = true;
        Check(Row(DeviceIdentityRules.Plan(generated, generating, "target"), "node.PnDeviceName").Value<string>("action") == "notRestored", "a generated PROFINET device name is not written");
        var unknownPartner = Identity("T1", 21, Main(1, 4, 256), partners: new JArray(new JObject { ["devicePath"] = null, ["indexPath"] = null, ["path"] = "elsewhere" }));
        Check(Row(DeviceIdentityRules.Plan(unknownPartner, reference, "target"), "port[0]").Value<string>("action") == "notRestored", "a port partner without device path and position is notRestored");
        var safety = Identity("T1", 21, Main(1, 4, 256));
        safety["drives"][0]["driveObjects"][0]["fDestinations"] = new JArray(new JObject { ["telegram"] = "SafetyTelegram", ["value"] = 1021 });
        Check(Row(DeviceIdentityRules.Plan(safety, reference, "target"), "fDestination[0/0/SafetyTelegram]").Value<string>("action") == "notRestored", "a PROFIsafe destination the template cannot write is notRestored");
        var safeTemplate = (JObject)reference.DeepClone(); safeTemplate["drives"][0]["driveObjects"][0]["fDestinationWritable"] = new JArray("SafetyTelegram");
        Check(Row(DeviceIdentityRules.Plan(safety, safeTemplate, "target"), "fDestination[0/0/SafetyTelegram]")["expected"].Value<int>() == 1021, "an exposed PROFIsafe destination is restored to the target's value");
        var unexposed = Identity("T1", 21, Main(1, 4, 256)); unexposed["drives"][0]["driveObjects"][0]["fDestinationUnexposed"] = new JArray("SafetyTelegram");
        Check(Row(DeviceIdentityRules.Plan(unexposed, safeTemplate, "target"), "fDestination[0/0/SafetyTelegram]").Value<string>("action") == "notRestored", "a PROFIsafe destination the target does not expose is notRestored");
        var noDrives = Identity("T1", 21, Main(1, 4, 256)); noDrives["drives"] = null; noDrives["drivesUnavailable"] = "SINAMICS Startdrive Openness is not installed.";
        Check(Row(DeviceIdentityRules.Plan(noDrives, reference, "target"), "telegrams").Value<string>("action") == "notRestored", "without Startdrive the telegrams are notRestored, not guessed");

        // Missing identity, structure and non-PROFINET devices.
        Refuse(() => DeviceIdentityRules.Plan(null, reference, "target"), "InvalidRequest", "a missing identity is refused");
        Refuse(() => DeviceIdentityRules.Plan(target, null, "target"), "InvalidRequest", "a missing template identity is refused");
        Refuse(() => DeviceIdentityRules.Plan(target, reference, "both"), "InvalidRequest", "an unknown telegram mode is refused");
        var noInterface = (JObject)reference.DeepClone(); noInterface["interface"] = null;
        Refuse(() => DeviceIdentityRules.Plan(target, noInterface, "target"), "IdentityStructureMismatch", "a target with a PROFINET interface cannot be restored on a template without one");
        var plain = Identity("T9", 29, Main(20, 12, 400)); plain["interface"] = null;
        var plainPlan = DeviceIdentityRules.Plan(plain, reference, "target");
        Check(!plainPlan.OfType<JObject>().Any(row => row.Value<string>("item") == "subnet" || row.Value<string>("item").StartsWith("port[", StringComparison.Ordinal)) && Row(plainPlan, "deviceName").Value<string>("action") == "restore",
            "a target without an IO-device interface plans its names and drives only (no network item is invented)");
        var moved = (JObject)reference.DeepClone(); moved["interface"]["indexPath"] = new JArray(0, 2);
        Refuse(() => DeviceIdentityRules.Plan(target, moved, "target"), "IdentityStructureMismatch", "another interface position is refused", "[0,1]");
        var headless = (JObject)reference.DeepClone(); headless["headModule"] = null;
        Refuse(() => DeviceIdentityRules.Plan(target, headless, "target"), "IdentityStructureMismatch", "a template without head module is refused");
        var twoObjects = (JObject)reference.DeepClone(); ((JArray)twoObjects["drives"][0]["driveObjects"]).Add(new JObject { ["index"] = 1, ["telegrams"] = new JArray() });
        Refuse(() => DeviceIdentityRules.Plan(target, twoObjects, "target"), "IdentityStructureMismatch", "another drive object count is refused");
        var shared = Identity("T1", 21, Main(1, 4, 256)); shared["interface"]["connector"]["otherConnectorsAssigned"] = true;
        Refuse(() => DeviceIdentityRules.Plan(shared, reference, "target"), "UnsupportedCapability", "a shared-device assignment through a second IO connector is refused");

        // Telegram plans.
        var refSet = new JArray(Telegram("MainTelegram", 20, 12, 300, 300), Telegram("AdditionalTelegram", 999, 4, 312, 312));
        var targetSet = new JArray(Telegram("MainTelegram", 1, 4, 256, 256), Telegram("SupplementaryTelegram", 750, 8, 260, 260));
        var keep = DeviceIdentityRules.TelegramPlan(refSet, targetSet, "target", "T1");
        Check(string.Join(",", keep["ops"].Select(op => op.Value<string>("op") + ":" + op.Value<string>("type"))) == "erase:AdditionalTelegram,change:MainTelegram,insert:SupplementaryTelegram,resizeIfDiffers:MainTelegram"
            && keep["ops"][2].Value<int>("number") == 750, "telegrams target: erase, number change, insert, then the resize check, in that order");
        var take = DeviceIdentityRules.TelegramPlan(refSet, targetSet, "reference", "T1");
        Check(take["ops"].Count() == 0 && take["expected"][0].Value<int>("number") == 20 && take["expected"][0]["addresses"][0].Value<int>("startAddress") == 256
            && take["expected"][1]["addresses"][0]["startAddress"].Type == JTokenType.Null && take["expected"][1]["addresses"][0].Value<bool>("startAssignedOnApply"),
            "telegrams reference: the reference's set keeps the target's start where the telegram exists, the rest is assigned on apply");
        var changed = DeviceIdentityRules.ChangedRanges(DeviceIdentityRules.Ranges(targetSet), DeviceIdentityRules.Ranges((JArray)take["expected"]));
        Check(changed.Count == 6 && changed.OfType<JObject>().Count(row => row.Value<string>("change") == "resized") == 2 && changed.OfType<JObject>().Count(row => row.Value<string>("change") == "added") == 2
            && changed.OfType<JObject>().Count(row => row.Value<string>("change") == "removed") == 2, "changed ranges name resized, added and removed telegram ranges");
        Check(DeviceIdentityRules.ChangedRanges(DeviceIdentityRules.Ranges(targetSet), DeviceIdentityRules.Ranges((JArray)keep["expected"])).Count == 0, "telegrams target changes no range");
        Refuse(() => DeviceIdentityRules.TelegramPlan(new JArray(Telegram("SafetyTelegram", 30, 6, 100, 100)), new JArray(), "target", "T1"), "SafetyBoundary", "a PROFIsafe telegram difference is refused");
        Check(DeviceIdentityRules.TelegramPlan(new JArray(Telegram("SafetyTelegram", 30, 6, 100, 100)), new JArray(Telegram("SafetyTelegram", 30, 6, 120, 120)), "target", "T1")["ops"].Count() == 0,
            "an equal PROFIsafe telegram needs no operation");
        Refuse(() => DeviceIdentityRules.TelegramPlan(new JArray(Telegram("MainTelegram", 1, 4, 0, 0)), new JArray(Telegram("MainTelegram", 1, 4, 0, 0), Telegram("SupplementaryTelegram#2", 1, 4, 8, 8)), "target", "T1"),
            "UnsupportedCapability", "repeated telegram types are refused");
        Refuse(() => DeviceIdentityRules.TelegramPlan(new JArray(Telegram("MainTelegram", 1, 4, 0, 0)), new JArray(), "target", "T1"), "UnsupportedCapability", "a main telegram cannot be erased", "erases only");
        Refuse(() => DeviceIdentityRules.TelegramPlan(new JArray(Telegram("TorqueTelegram", 1, 4, 0, 0)), new JArray(Telegram("TorqueTelegram", 2, 4, 0, 0)), "target", "T1"), "UnsupportedCapability", "a torque telegram number is not changeable");

        // Overlaps: same I/O type, overlapping bytes, shared owner or none; ranges of deleted devices do not count.
        JObject Range(string device, string io, int start, int bits, params string[] owners) => new() { ["devicePath"] = device, ["path"] = device + "/items/x", ["ioType"] = io, ["startAddress"] = start, ["lengthBits"] = bits, ["owners"] = new JArray(owners) };
        var plannedRanges = new JArray(Range(Root + "T1", "Input", 256, 96, "PLC"));
        Check(DeviceIdentityRules.Overlaps(plannedRanges, new JArray(Range(Root + "Other", "Input", 260, 16, "PLC")), new[] { Root + "T1" }).Count == 1, "an overlap with another device's range under one controller is found");
        Check(DeviceIdentityRules.Overlaps(plannedRanges, new JArray(Range(Root + "Other", "Output", 260, 16, "PLC")), new[] { Root + "T1" }).Count == 0, "another I/O type does not overlap");
        Check(DeviceIdentityRules.Overlaps(plannedRanges, new JArray(Range(Root + "Other", "Input", 268, 16, "PLC")), new[] { Root + "T1" }).Count == 0, "adjacent ranges do not overlap");
        Check(DeviceIdentityRules.Overlaps(plannedRanges, new JArray(Range(Root + "Other", "Input", 260, 16, "PLC_2")), new[] { Root + "T1" }).Count == 0, "ranges of different controllers do not conflict");
        Check(DeviceIdentityRules.Overlaps(plannedRanges, new JArray(Range(Root + "T1", "Input", 256, 32, "PLC")), new[] { Root + "T1" }).Count == 0, "the target's own current ranges do not count (it is deleted first)");
        Check(DeviceIdentityRules.Overlaps(new JArray(Range(Root + "T1", "Input", 256, 96, "PLC"), Range(Root + "T2", "Input", 264, 16, "PLC")), new JArray(), new[] { Root + "T1", Root + "T2" }).Count == 1,
            "two planned ranges overlapping each other are found");
        var unassigned = Range(Root + "T1", "Input", 0, 96, "PLC"); unassigned["startAddress"] = null;
        Check(DeviceIdentityRules.Overlaps(new JArray(unassigned), new JArray(Range(Root + "Other", "Input", 0, 16, "PLC")), new[] { Root + "T1" }).Count == 0, "a start assigned on apply occupies nothing yet");

        // Readback comparison.
        var after = (JObject)target.DeepClone();
        var same = DeviceIdentityRules.Compare(plan, after);
        Check(((JArray)same["mismatches"]).Count == 0 && ((JArray)same["restored"]).Count == plan.Count, "an identical identity read back restores every item");
        after["interface"]["node"]["attributes"]["Address"] = "192.168.0.99";
        after["drives"][0]["driveObjects"][0]["telegrams"][0]["addresses"][0]["startAddress"] = 300;
        var differs = DeviceIdentityRules.Compare(plan, after);
        Check(((JArray)differs["mismatches"]).Select(row => row.Value<string>("item")).OrderBy(item => item, StringComparer.Ordinal).SequenceEqual(new[] { "node.Address", "telegrams[0/0]" }),
            "a different IP address or start address read back is a mismatch");
        var notRestored = DeviceIdentityRules.Compare(limited, after);
        Check(((JArray)notRestored["notRestored"]).OfType<JObject>().Any(row => row.Value<string>("item") == "connector.PnDeviceNumber") && !((JArray)notRestored["mismatches"]).OfType<JObject>().Any(row => row.Value<string>("item") == "telegrams[0/0]"),
            "notRestored items are reported with what they hold, never as a mismatch; start addresses not restored are not compared");
        Check(DeviceIdentityRules.StartAddressWrites((JArray)take["expected"]).Count == 2, "only known start addresses are written after the telegram operations");
        Check(DeviceIdentityRules.TelegramType("SupplementaryTelegram#2") == "SupplementaryTelegram" && DeviceIdentityRules.DriveKey(1, 2) == "1/2", "telegram type and drive key helpers");
        return count;
    }
}
