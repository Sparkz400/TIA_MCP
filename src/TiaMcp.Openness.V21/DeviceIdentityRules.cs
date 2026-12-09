#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of the device identity capture and restore (OpennessSession.DeviceIdentity.cs). A device's identity is what
    /// tells it apart from another device of the same configuration: its name and head-module name, the IO-device interface's
    /// node (subnet, IP address, PROFINET device name and its generation mode), the IO system and PROFINET device number of the
    /// first IO connector, the partners of every port, and for a Startdrive drive the telegram set with its start addresses and
    /// the PROFIsafe destination address (Failsafe_FDestinationAddress) of a safety telegram.
    ///
    /// Plan compares the identity of a device that is replaced with the identity of the template the replacement is created
    /// from (captured with its writable attributes) and lists every item with the value it must have afterwards: restore when
    /// the template declares the attribute readable and writable (exact name, one declaration), notRestored with the reason
    /// otherwise. Nothing is restored by writing an attribute the device does not expose. Compare checks an identity read back
    /// after the restore against that plan.
    ///
    /// Used by drive_replace_from_reference (#372); a generation or firmware change (#368) reuses it with the new device as
    /// the template. No Siemens types: tests/TiaMcp.HardwareEngineering.Tests checks every decision offline.
    /// </summary>
    internal static class DeviceIdentityRules
    {
        internal const int SchemaVersion = 1;

        /// <summary>Node attributes an identity carries, in the order a restore writes them: the IP protocol first, then the
        /// address, mask and router, then the PROFINET device name mode and the name (generated names follow the head module).</summary>
        internal static readonly string[] NodeWriteOrder =
            { "UseIpProtocol", "IpProtocolSelection", "DhcpClientId", "Address", "SubnetMask", "UseRouter", "RouterAddress", "PnDeviceNameSetDirectly", "PnDeviceNameAutoGeneration", "PnDeviceName" };

        internal const string DeviceNumberAttribute = "PnDeviceNumber";
        internal const string FDestinationAttribute = "Failsafe_FDestinationAddress";
        internal const string StartAddressAttribute = "StartAddress";

        /// <summary>telegrams: "target" keeps each replaced drive's own telegram set and start addresses (the PLC interface stays as
        /// it was); "reference" takes the template's telegram set, with the replaced drive's start address wherever the same
        /// telegram and direction exist, so ranges can move or resize.</summary>
        internal static readonly string[] TelegramModes = { "target", "reference" };

        private static readonly string[] ErasableTypes = { "SupplementaryTelegram", "AdditionalTelegram", "TorqueTelegram" };
        private static readonly string[] ChangeableTypes = { "MainTelegram", "SupplementaryTelegram" };
        private static readonly string[] ResizableTypes = { "MainTelegram", "SupplementaryTelegram", "AdditionalTelegram" };
        private static readonly string[] InsertableTypes = { "MainTelegram", "SupplementaryTelegram", "AdditionalTelegram", "TorqueTelegram" };

        internal static string DriveKey(int host, int driveObject) => host.ToString(CultureInfo.InvariantCulture) + "/" + driveObject.ToString(CultureInfo.InvariantCulture);

        /// <summary>The telegram type of a drive_observe telegram id (MainTelegram, SupplementaryTelegram#2, ...).</summary>
        internal static string TelegramType(string id)
        {
            int hash = id?.IndexOf('#') ?? -1;
            return hash < 0 ? id : id.Substring(0, hash);
        }

        /// <summary>
        /// Every identity item of <paramref name="identity"/> with the value it must have after the device is recreated from
        /// <paramref name="template"/>: action restore, or notRestored with the reason. Structural differences that leave no
        /// place to restore an item to (no single head module, another interface position or type, other drive hosts or drive
        /// objects) refuse with IdentityStructureMismatch; telegram differences no public operation can bridge refuse with
        /// UnsupportedCapability or, for a PROFIsafe telegram, SafetyBoundary.
        /// </summary>
        internal static JArray Plan(JObject identity, JObject template, string telegramMode)
        {
            if (identity == null || template == null) throw new BridgeException("InvalidRequest", "An identity plan needs the captured identity and the template's identity.");
            if (Array.IndexOf(TelegramModes, telegramMode) < 0) throw new BridgeException("InvalidRequest", "telegrams must be target or reference.");
            string device = identity.Value<string>("devicePath");
            var items = new JArray();
            void Add(string item, JToken expected, bool restorable, string reason, JObject extra = null)
            {
                var row = new JObject { ["item"] = item, ["expected"] = expected?.DeepClone() ?? JValue.CreateNull(), ["action"] = restorable ? "restore" : "notRestored" };
                if (!restorable) row["reason"] = reason;
                if (extra != null) foreach (var property in extra.Properties()) row[property.Name] = property.Value.DeepClone();
                items.Add(row);
            }
            Add("deviceName", identity["deviceName"], true, null);
            if (identity["headModule"] is JObject head)
            {
                if (!(template["headModule"] is JObject))
                    throw Mismatch(device, "The template has no single head module, so the head module name " + head.Value<string>("name") + " has nowhere to go.");
                Add("headModuleName", head["name"], true, null);
            }

            var own = identity["interface"] as JObject;
            var other = template["interface"] as JObject;
            if (own != null)
            {
                if (other == null)
                    throw Mismatch(device, "The device has an IO-device interface (" + own.Value<string>("itemName") + "); the template has none, so its network identity has nowhere to go.");
                if (!JToken.DeepEquals(own["indexPath"], other["indexPath"]) || own.Value<string>("typeIdentifier") != other.Value<string>("typeIdentifier"))
                    throw Mismatch(device, "The IO-device interface sits at " + own["indexPath"].ToString(Newtonsoft.Json.Formatting.None) + " with type " + own.Value<string>("typeIdentifier") +
                        "; the template's sits at " + other["indexPath"].ToString(Newtonsoft.Json.Formatting.None) + " with type " + other.Value<string>("typeIdentifier") + ".");
                var node = (JObject)own["node"];
                Add("subnet", node["subnetName"], true, null);
                var nodeWritable = Names(other["node"]?["writable"]);
                var attributes = node["attributes"] as JObject ?? new JObject();
                foreach (string name in NodeWriteOrder)
                {
                    if (attributes[name] == null) continue;
                    // A node declares PnDeviceName writable only while the name is not generated: a name set directly is restored
                    // after PnDeviceNameAutoGeneration is restored to false, even though a generating template does not declare it.
                    bool writable = nodeWritable.Contains(name) || (name == "PnDeviceName" && attributes.Value<bool?>("PnDeviceNameAutoGeneration") == false && nodeWritable.Contains("PnDeviceNameAutoGeneration"));
                    Add("node." + name, attributes[name], writable, "The template's node does not declare " + name + " readable and writable.");
                }
                foreach (string name in Names(node["unreadable"]).OrderBy(name => name, StringComparer.Ordinal))
                    Add("node." + name, null, false, "The replaced device's node declares " + name + " readable but refused to read it, so its value is unknown.");
                var connector = (JObject)own["connector"];
                // A G120C PN has a second IO connector for a shared device; only the first is restored, as hardware_copy_device assigns it.
                if (connector?.Value<bool?>("otherConnectorsAssigned") == true)
                    throw new BridgeException("UnsupportedCapability", (device ?? "The device") + " is assigned to an IO system through an IO connector other than its first (shared device); an identity restores the first connector only.", new JObject { ["devicePath"] = device });
                Add("ioSystem", connector?["ioSystem"], true, null);
                var connectorWritable = Names(other["connector"]?["writable"]);
                foreach (var property in (connector?["attributes"] as JObject ?? new JObject()).Properties())
                    Add("connector." + property.Name, property.Value, connectorWritable.Contains(property.Name), "The template's IO connector does not declare " + property.Name + " readable and writable.");
                var templatePorts = (other["ports"] as JArray ?? new JArray()).OfType<JObject>().Select(port => port.Value<int>("index")).ToArray();
                foreach (var port in (own["ports"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    int index = port.Value<int>("index");
                    // A partner reached only through an association has no device path or index path, so it cannot be found again.
                    bool addressable = (port["partners"] as JArray ?? new JArray()).OfType<JObject>().All(partner => partner["devicePath"]?.Type == JTokenType.String && partner["indexPath"] is JArray);
                    Add("port[" + index.ToString(CultureInfo.InvariantCulture) + "]", Partners(port["partners"]), templatePorts.Contains(index) && addressable,
                        addressable ? "The template's interface has no port " + index.ToString(CultureInfo.InvariantCulture) + "." : "A partner of this port has no device path and item position, so it cannot be found again.",
                        new JObject { ["portName"] = port["itemName"] });
                }
            }

            var drives = identity["drives"] as JArray;
            if (drives != null && drives.Count != 0)
            {
                if (!(template["drives"] is JArray templateDrives) || templateDrives.Count != drives.Count)
                    throw Mismatch(device, "The device has " + drives.Count + " Startdrive drive item(s); the template has " + ((template["drives"] as JArray)?.Count ?? 0) + ".");
                for (int h = 0; h < drives.Count; h++)
                {
                    var objects = (JArray)drives[h]["driveObjects"];
                    var templateObjects = (JArray)templateDrives[h]["driveObjects"];
                    if (objects.Count != templateObjects.Count)
                        throw Mismatch(device, "Drive item " + h + " has " + objects.Count + " drive object(s); the template's has " + templateObjects.Count + ".");
                    for (int o = 0; o < objects.Count; o++)
                    {
                        string key = DriveKey(h, o);
                        var mine = (JObject)objects[o]; var theirs = (JObject)templateObjects[o];
                        var plan = TelegramPlan((JArray)theirs["telegrams"], (JArray)mine["telegrams"], telegramMode, device + " drive object " + key);
                        bool startWritable = theirs.Value<bool?>("startAddressWritable") == true;
                        Add("telegrams[" + key + "]", plan["expected"], true, null, new JObject { ["ops"] = plan["ops"], ["ranges"] = plan["ranges"], ["mode"] = telegramMode,
                            ["startAddresses"] = startWritable ? "restore" : "notRestored",
                            ["startAddressesReason"] = startWritable ? null : "The template's telegram addresses do not all declare StartAddress readable and writable." });
                        var writableF = Names(theirs["fDestinationWritable"]);
                        foreach (var f in (mine["fDestinations"] as JArray ?? new JArray()).OfType<JObject>())
                        {
                            string telegram = f.Value<string>("telegram");
                            Add("fDestination[" + key + "/" + telegram + "]", f["value"], writableF.Contains(telegram),
                                "The template's " + telegram + " does not declare " + FDestinationAttribute + " readable and writable.");
                        }
                        foreach (var telegram in (mine["fDestinationUnexposed"] as JArray ?? new JArray()).Values<string>())
                            Add("fDestination[" + key + "/" + telegram + "]", null, false, "The replaced drive's " + telegram + " does not declare " + FDestinationAttribute + " readable, so its PROFIsafe destination address is unknown.");
                    }
                }
            }
            else if (identity["drivesUnavailable"]?.Type == JTokenType.String)
                Add("telegrams", null, false, identity.Value<string>("drivesUnavailable"));
            return items;
        }

        private static BridgeException Mismatch(string device, string reason) =>
            new BridgeException("IdentityStructureMismatch", (device ?? "The device") + ": " + reason + " The identity cannot be restored on a device created from this template.", new JObject { ["devicePath"] = device });

        private static HashSet<string> Names(JToken token) =>
            new HashSet<string>((token as JArray ?? new JArray()).Where(value => value.Type == JTokenType.String).Select(value => (string)value), StringComparer.Ordinal);

        /// <summary>Port partners as {devicePath, indexPath}, sorted; the display path is not part of the identity.</summary>
        internal static JArray Partners(JToken partners) => new JArray((partners as JArray ?? new JArray()).OfType<JObject>()
            .Select(partner => new JObject { ["devicePath"] = partner["devicePath"]?.DeepClone(), ["indexPath"] = partner["indexPath"]?.DeepClone() })
            .OrderBy(partner => partner.ToString(Newtonsoft.Json.Formatting.None), StringComparer.Ordinal));

        /// <summary>
        /// The telegram operations that give a drive object created from the template the wanted telegram set, and the rows and
        /// ranges it then has. reference: the template's telegram rows (drive_observe shape); target: the replaced drive's.
        /// Mode target: the expected rows are the target's; the operations erase what only the template has, change numbers,
        /// insert what only the target has and resize where sizes still differ (checked at apply). Mode reference: no operation;
        /// the expected rows are the template's, each address with the target's start where the same telegram and address id
        /// exist, else startAddress null (TIA assigns it; startAssignedOnApply). A PROFIsafe telegram must be identical on both,
        /// and repeated telegram types (id#2) are refused: neither has an unambiguous operation.
        /// </summary>
        internal static JObject TelegramPlan(JArray reference, JArray target, string mode, string label)
        {
            var theirs = Index(reference, label);
            var mine = Index(target, label);
            foreach (string id in theirs.Keys.Union(mine.Keys).Where(id => TelegramType(id) == "SafetyTelegram"))
            {
                theirs.TryGetValue(id, out var a); mine.TryGetValue(id, out var b);
                if (a == null || b == null || !JToken.DeepEquals(a["number"], b["number"]) || !JToken.DeepEquals(a["inputBytes"], b["inputBytes"]) || !JToken.DeepEquals(a["outputBytes"], b["outputBytes"]))
                    throw new BridgeException("SafetyBoundary", label + ": the PROFIsafe telegram differs between the template and the replaced drive; a replacement never inserts, erases or changes a safety telegram.",
                        new JObject { ["template"] = a?.DeepClone(), ["target"] = b?.DeepClone() });
            }
            var ops = new JArray();
            JArray expected;
            if (mode == "reference")
            {
                expected = (JArray)reference.DeepClone();
                foreach (var row in expected.OfType<JObject>())
                {
                    mine.TryGetValue(row.Value<string>("id"), out var own);
                    foreach (var address in (row["addresses"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        var match = (own?["addresses"] as JArray)?.OfType<JObject>().FirstOrDefault(candidate => candidate.Value<string>("id") == address.Value<string>("id"));
                        address["startAddress"] = match?["startAddress"]?.DeepClone() ?? JValue.CreateNull();
                        if (match == null || match["startAddress"]?.Type != JTokenType.Integer) address["startAssignedOnApply"] = true;
                    }
                }
            }
            else
            {
                expected = (JArray)target.DeepClone();
                foreach (string id in theirs.Keys.Where(id => !mine.ContainsKey(id)).OrderBy(id => id, StringComparer.Ordinal))
                {
                    string type = TelegramType(id);
                    if (Array.IndexOf(ErasableTypes, type) < 0)
                        throw new BridgeException("UnsupportedCapability", label + ": the template has a " + type + " the replaced drive lacks, and V21 erases only supplementary, additional and torque telegrams.", new JObject { ["telegram"] = id });
                    ops.Add(new JObject { ["op"] = "erase", ["telegram"] = id, ["type"] = type });
                }
                foreach (string id in mine.Keys.Where(theirs.ContainsKey).OrderBy(id => id, StringComparer.Ordinal))
                {
                    string type = TelegramType(id);
                    var want = mine[id]; var have = theirs[id];
                    bool number = !JToken.DeepEquals(want["number"], have["number"]);
                    if (number)
                    {
                        if (Array.IndexOf(ChangeableTypes, type) < 0)
                            throw new BridgeException("UnsupportedCapability", label + ": " + id + " has number " + have["number"] + " on the template and " + want["number"] + " on the replaced drive; V21 changes the number of main and supplementary telegrams only.", new JObject { ["telegram"] = id });
                        ops.Add(new JObject { ["op"] = "change", ["telegram"] = id, ["type"] = type, ["number"] = want["number"].DeepClone() });
                    }
                    bool sizes = !JToken.DeepEquals(want["inputBytes"], have["inputBytes"]) || !JToken.DeepEquals(want["outputBytes"], have["outputBytes"]);
                    if (number || sizes)
                    {
                        if (Array.IndexOf(ResizableTypes, type) >= 0)
                            ops.Add(new JObject { ["op"] = "resizeIfDiffers", ["telegram"] = id, ["type"] = type, ["inputBytes"] = want["inputBytes"].DeepClone(), ["outputBytes"] = want["outputBytes"].DeepClone() });
                        else if (sizes)
                            throw new BridgeException("UnsupportedCapability", label + ": " + id + " has other sizes on the template than on the replaced drive, and V21 resizes only main, supplementary and additional telegrams.", new JObject { ["telegram"] = id });
                    }
                }
                foreach (string id in mine.Keys.Where(id => !theirs.ContainsKey(id)).OrderBy(id => id, StringComparer.Ordinal))
                {
                    string type = TelegramType(id);
                    if (Array.IndexOf(InsertableTypes, type) < 0)
                        throw new BridgeException("UnsupportedCapability", label + ": the replaced drive has a " + type + " the template lacks, and V21 inserts no telegram of that type.", new JObject { ["telegram"] = id });
                    var row = mine[id];
                    var op = new JObject { ["op"] = "insert", ["telegram"] = id, ["type"] = type };
                    if (type == "AdditionalTelegram")
                    {
                        op["inputWords"] = row.Value<int>("inputBytes") / 2;
                        op["outputWords"] = row.Value<int>("outputBytes") / 2;
                    }
                    else op["number"] = row["number"].DeepClone();
                    ops.Add(op);
                }
                // Erase first, then number changes, inserts and the size checks: the order Startdrive needs to keep the slots free.
                ops = new JArray(ops.OfType<JObject>().OrderBy(op => Array.IndexOf(new[] { "erase", "change", "insert", "resizeIfDiffers" }, op.Value<string>("op"))));
            }
            return new JObject { ["mode"] = mode, ["ops"] = ops, ["expected"] = expected, ["ranges"] = Ranges(expected) };
        }

        private static Dictionary<string, JObject> Index(JArray rows, string label)
        {
            var result = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var row in (rows ?? new JArray()).OfType<JObject>())
            {
                string id = row.Value<string>("id");
                if (id == null || id.IndexOf('#') >= 0)
                    throw new BridgeException("UnsupportedCapability", label + ": the drive object has several telegrams of type " + TelegramType(id) + "; no telegram operation selects one of them.", new JObject { ["telegram"] = id });
                result[id] = row;
            }
            return result;
        }

        /// <summary>One row per telegram address: telegram id, address id, I/O type, start byte (null: assigned on apply) and length in bits.</summary>
        internal static JArray Ranges(JArray telegrams) => new JArray((telegrams ?? new JArray()).OfType<JObject>().SelectMany(row => (row["addresses"] as JArray ?? new JArray()).OfType<JObject>()
            .Select(address => new JObject { ["telegram"] = row["id"].DeepClone(), ["address"] = address["id"].DeepClone(), ["ioType"] = address["direction"]?.Type == JTokenType.String ? address["direction"].DeepClone() : address["id"].DeepClone(),
                ["startAddress"] = address["startAddress"]?.DeepClone() ?? JValue.CreateNull(), ["lengthBits"] = address["length"]?.DeepClone() ?? JValue.CreateNull() })));

        /// <summary>The ranges a drive object occupies after the plan that differ from the ones it occupies now: moved, resized, added
        /// (a telegram or direction only the plan has; a start assigned on apply counts as moved) or removed.</summary>
        internal static JArray ChangedRanges(JArray current, JArray planned)
        {
            string Key(JToken row) => row.Value<string>("telegram") + "/" + row.Value<string>("address");
            var before = (current ?? new JArray()).OfType<JObject>().ToDictionary(Key, StringComparer.Ordinal);
            var after = (planned ?? new JArray()).OfType<JObject>().ToDictionary(Key, StringComparer.Ordinal);
            var changed = new JArray();
            foreach (string key in before.Keys.Union(after.Keys).OrderBy(key => key, StringComparer.Ordinal))
            {
                before.TryGetValue(key, out var x); after.TryGetValue(key, out var y);
                string reason = x == null ? "added" : y == null ? "removed"
                    : !JToken.DeepEquals(x["lengthBits"], y["lengthBits"]) ? "resized"
                    : !JToken.DeepEquals(x["startAddress"], y["startAddress"]) ? "moved" : null;
                if (reason == null) continue;
                changed.Add(new JObject { ["range"] = key, ["ioType"] = (y ?? x)["ioType"].DeepClone(), ["change"] = reason,
                    ["before"] = x == null ? null : new JObject { ["startAddress"] = x["startAddress"].DeepClone(), ["lengthBits"] = x["lengthBits"].DeepClone() },
                    ["after"] = y == null ? null : new JObject { ["startAddress"] = y["startAddress"].DeepClone(), ["lengthBits"] = y["lengthBits"].DeepClone() } });
            }
            return changed;
        }

        /// <summary>
        /// Byte overlaps of the planned ranges (rows with devicePath, ioType, startAddress, lengthBits and owners: the hardware
        /// paths of the IO controllers that own them) with every other configured range and with each other. Two ranges of
        /// one I/O type conflict when their bytes overlap and they share an owner or either has none, as drive_telegram_set
        /// decides. Ranges of excludedDevices (the devices the change deletes) do not count; ranges without a known start or
        /// with no length occupy nothing.
        /// </summary>
        internal static JArray Overlaps(JArray planned, JArray others, ICollection<string> excludedDevices)
        {
            bool Usable(JObject row, out int start, out int bytes)
            {
                start = 0; bytes = 0;
                if (row["startAddress"]?.Type != JTokenType.Integer || row["lengthBits"]?.Type != JTokenType.Integer) return false;
                long s = row.Value<long>("startAddress"), bits = row.Value<long>("lengthBits");
                if (s < 0 || bits <= 0 || s > int.MaxValue) return false;
                start = (int)s; bytes = (int)((bits + 7) / 8);
                return (long)start + bytes - 1 <= int.MaxValue;
            }
            string[] Owners(JObject row) => (row["owners"] as JArray ?? new JArray()).Values<string>().ToArray();
            bool Related(JObject a, JObject b) { var x = Owners(a); var y = Owners(b); return x.Length == 0 || y.Length == 0 || x.Intersect(y, StringComparer.Ordinal).Any(); }
            var conflicts = new JArray();
            var plannedRows = (planned ?? new JArray()).OfType<JObject>().ToArray();
            var otherRows = (others ?? new JArray()).OfType<JObject>().Where(row => !excludedDevices.Contains(row.Value<string>("devicePath"))).ToArray();
            for (int i = 0; i < plannedRows.Length; i++)
            {
                var mine = plannedRows[i];
                if (!Usable(mine, out int start, out int bytes)) continue;
                foreach (var other in otherRows.Concat(plannedRows.Skip(i + 1)))
                {
                    if (other.Value<string>("ioType") != mine.Value<string>("ioType") || !Usable(other, out int otherStart, out int otherBytes) || !Related(mine, other)) continue;
                    if (start + bytes <= otherStart || otherStart + otherBytes <= start) continue;
                    conflicts.Add(new JObject { ["devicePath"] = mine["devicePath"]?.DeepClone(), ["range"] = mine["range"]?.DeepClone(), ["ioType"] = mine["ioType"].DeepClone(),
                        ["startAddress"] = start, ["lengthBits"] = mine["lengthBits"].DeepClone(),
                        ["otherPath"] = other["path"]?.DeepClone() ?? other["devicePath"]?.DeepClone(), ["otherRange"] = other["range"]?.DeepClone(),
                        ["otherStartAddress"] = otherStart, ["otherLengthBits"] = other["lengthBits"].DeepClone(), ["planned"] = plannedRows.Contains(other) });
                }
            }
            return conflicts;
        }

        /// <summary>The value an identity holds for one plan item (null when the identity lacks it).</summary>
        internal static JToken ItemValue(JObject identity, string item)
        {
            JToken Missing() => JValue.CreateNull();
            if (identity == null) return Missing();
            if (item == "deviceName") return identity["deviceName"] ?? Missing();
            if (item == "headModuleName") return identity["headModule"]?["name"] ?? Missing();
            var own = identity["interface"] as JObject;
            if (item == "subnet") return own?["node"]?["subnetName"] ?? Missing();
            if (item.StartsWith("node.", StringComparison.Ordinal)) return own?["node"]?["attributes"]?[item.Substring(5)] ?? Missing();
            if (item == "ioSystem") return own?["connector"]?["ioSystem"] ?? Missing();
            if (item.StartsWith("connector.", StringComparison.Ordinal)) return own?["connector"]?["attributes"]?[item.Substring(10)] ?? Missing();
            if (item.StartsWith("port[", StringComparison.Ordinal))
            {
                int index = int.Parse(item.Substring(5, item.Length - 6), CultureInfo.InvariantCulture);
                var port = (own?["ports"] as JArray)?.OfType<JObject>().FirstOrDefault(row => row.Value<int>("index") == index);
                return port == null ? Missing() : Partners(port["partners"]);
            }
            if (item.StartsWith("telegrams[", StringComparison.Ordinal) || item.StartsWith("fDestination[", StringComparison.Ordinal))
            {
                bool telegrams = item[0] == 't';
                var parts = item.Substring(telegrams ? 10 : 13, item.Length - (telegrams ? 11 : 14)).Split('/');
                int h = int.Parse(parts[0], CultureInfo.InvariantCulture), o = int.Parse(parts[1], CultureInfo.InvariantCulture);
                var drives = identity["drives"] as JArray;
                if (drives == null || h >= drives.Count) return Missing();
                var objects = drives[h]["driveObjects"] as JArray;
                if (objects == null || o >= objects.Count) return Missing();
                if (telegrams) return objects[o]["telegrams"] ?? Missing();
                return (objects[o]["fDestinations"] as JArray)?.OfType<JObject>().FirstOrDefault(row => row.Value<string>("telegram") == parts[2])?["value"] ?? Missing();
            }
            return Missing();
        }

        /// <summary>
        /// Checks an identity read back after the restore against the plan. Every restore item must hold its expected value
        /// (telegram rows: same telegrams, numbers, sizes and address lengths, and every start address the plan knows unless
        /// start addresses are notRestored); a notRestored item is reported with what it holds now. Returns
        /// { restored, notRestored, mismatches }.
        /// </summary>
        internal static JObject Compare(JArray plan, JObject after)
        {
            var restored = new JArray(); var notRestored = new JArray(); var mismatches = new JArray();
            foreach (var row in (plan ?? new JArray()).OfType<JObject>())
            {
                string item = row.Value<string>("item");
                var observed = ItemValue(after, item);
                bool equal = item.StartsWith("telegrams[", StringComparison.Ordinal)
                    ? TelegramsMatch(row["expected"] as JArray, observed as JArray, row.Value<string>("startAddresses") != "notRestored")
                    : JToken.DeepEquals(Normalize(row["expected"]), Normalize(observed));
                if (row.Value<string>("action") == "notRestored")
                    notRestored.Add(new JObject { ["item"] = item, ["reason"] = row["reason"]?.DeepClone(), ["expected"] = row["expected"]?.DeepClone(), ["observed"] = observed.DeepClone(), ["equal"] = equal });
                else if (equal) restored.Add(item);
                else mismatches.Add(new JObject { ["item"] = item, ["expected"] = row["expected"]?.DeepClone(), ["observed"] = observed.DeepClone() });
            }
            return new JObject { ["restored"] = restored, ["notRestored"] = notRestored, ["mismatches"] = mismatches };
        }

        private static JToken Normalize(JToken value) => value == null || value.Type == JTokenType.Null ? JValue.CreateNull() : value;

        /// <summary>Same telegram ids, types, numbers and byte sizes; same address ids and lengths; equal start addresses wherever
        /// the expected row has one (and starts is true).</summary>
        internal static bool TelegramsMatch(JArray expected, JArray observed, bool starts)
        {
            if (expected == null || observed == null || expected.Count != observed.Count) return false;
            foreach (var want in expected.OfType<JObject>())
            {
                var have = observed.OfType<JObject>().FirstOrDefault(row => row.Value<string>("id") == want.Value<string>("id"));
                if (have == null) return false;
                foreach (string field in new[] { "type", "number", "inputBytes", "outputBytes" })
                    if (!JToken.DeepEquals(Normalize(want[field]), Normalize(have[field]))) return false;
                var wantAddresses = want["addresses"] as JArray ?? new JArray();
                var haveAddresses = have["addresses"] as JArray ?? new JArray();
                if (wantAddresses.Count != haveAddresses.Count) return false;
                foreach (var address in wantAddresses.OfType<JObject>())
                {
                    var match = haveAddresses.OfType<JObject>().FirstOrDefault(row => row.Value<string>("id") == address.Value<string>("id"));
                    if (match == null || !JToken.DeepEquals(Normalize(address["length"]), Normalize(match["length"]))) return false;
                    if (starts && address["startAddress"]?.Type == JTokenType.Integer && !JToken.DeepEquals(address["startAddress"], match["startAddress"])) return false;
                }
            }
            return true;
        }

        /// <summary>The start addresses an apply writes after the telegram operations: every expected address with a known start,
        /// as {telegram, address, startAddress}.</summary>
        internal static JArray StartAddressWrites(JArray expected) => new JArray((expected ?? new JArray()).OfType<JObject>().SelectMany(row => (row["addresses"] as JArray ?? new JArray()).OfType<JObject>()
            .Where(address => address["startAddress"]?.Type == JTokenType.Integer)
            .Select(address => new JObject { ["telegram"] = row["id"].DeepClone(), ["address"] = address["id"].DeepClone(), ["startAddress"] = address["startAddress"].DeepClone() })));
    }
}
