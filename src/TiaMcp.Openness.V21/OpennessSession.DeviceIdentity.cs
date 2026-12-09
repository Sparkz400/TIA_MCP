#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.Enums;

namespace TiaMcp.Openness.V21
{
    // Device identity capture and restore (the decisions are DeviceIdentityRules). A reusable helper for every route that
    // recreates a device and must give it back what told it apart: CaptureDeviceIdentity reads one device (with writability
    // for the template the new device is created from), DeviceIdentityRules.Plan decides per item, RestoreDeviceIdentity writes
    // the plan onto the new device and IdentityReadback compares. Only public V21 members: HardwareObject.Name, Node and
    // IoConnector attributes declared readable and writable (GetAttributeInfos, exact name), Node.ConnectToSubnet,
    // IoConnector.ConnectToIoSystem, NetworkPort.ConnectToPort, TelegramComposition and Telegram members, and the StartAddress and
    // Failsafe_FDestinationAddress attributes when declared. Startdrive members stay in NoInlining methods reached through
    // Startdrive(...), so a worker without Startdrive captures the network identity and reports the drives as unavailable.
    internal sealed partial class OpennessSession
    {
        private static readonly HashSet<string> IdentityConnectorAttributes = new HashSet<string>(new[] { DeviceIdentityRules.DeviceNumberAttribute }, StringComparer.Ordinal);
        private static readonly HashSet<string> IdentityStartAddressAttributes = new HashSet<string>(new[] { DeviceIdentityRules.StartAddressAttribute }, StringComparer.Ordinal);
        private static readonly HashSet<string> IdentityFDestinationAttributes = new HashSet<string>(new[] { DeviceIdentityRules.FDestinationAttribute }, StringComparer.Ordinal);

        /// <summary>The devices of the project (exact paths), read once per capture or restore pass; port partners resolve through it.</summary>
        internal sealed class IdentityContext { internal Project Project; internal List<DeviceCompilation.Entry> Devices; }

        private static IdentityContext NewIdentityContext(Project project) => new IdentityContext { Project = project, Devices = EngineeringDeviceEntries(project) };

        /// <summary>
        /// The identity of one device in the DeviceIdentityRules shape. writability (the template role) adds the node and connector
        /// attributes declared readable and writable and, per drive object, whether every telegram address declares StartAddress
        /// and which safety telegrams declare Failsafe_FDestinationAddress readable and writable.
        /// </summary>
        private static JObject CaptureDeviceIdentity(IdentityContext context, Device device, string devicePath, bool writability)
        {
            var head = HeadModule(device);
            var identity = new JObject { ["schemaVersion"] = DeviceIdentityRules.SchemaVersion, ["devicePath"] = devicePath, ["deviceName"] = device.Name,
                ["headModule"] = head == null ? null : new JObject { ["name"] = head.Name, ["typeIdentifier"] = head.TypeIdentifier } };
            identity["interface"] = CaptureInterfaceIdentity(context, device, writability);
            try { identity["drives"] = Startdrive(() => CaptureDriveIdentity(context.Project, devicePath, writability)); }
            catch (BridgeException error) when (error.Code == "UnsupportedCapability")
            {
                identity["drives"] = null;
                identity["drivesUnavailable"] = error.Message;
            }
            return identity;
        }

        private static JObject CaptureInterfaceIdentity(IdentityContext context, Device device, bool writability)
        {
            var item = IdentityInterface(device, out int[] indexPath);
            if (item == null) return null;
            var network = item.GetService<NetworkInterface>();
            var node = network.Nodes.Single();
            var attributes = new JObject();
            var unreadable = new JArray();
            foreach (string name in DeviceIdentityRules.NodeWriteOrder)
            {
                if (!Declares(node, name)) continue;
                // An attribute declared readable can still refuse in the current mode (DhcpClientId without DHCP): it is reported, not restored.
                try { attributes[name] = ChangeScalar(node.GetAttribute(name)); }
                catch (EngineeringException) { unreadable.Add(name); }
            }
            var nodeRow = new JObject { ["name"] = node.Name, ["subnetName"] = node.ConnectedSubnet?.Name, ["attributes"] = attributes };
            if (unreadable.Count != 0) nodeRow["unreadable"] = unreadable;
            if (writability) nodeRow["writable"] = new JArray(DeviceIdentityRules.NodeWriteOrder.Where(name => Writable(node, name)));
            var connector = network.IoConnectors.First();
            var system = connector.ConnectedToIoSystem;
            var connectorAttributes = new JObject();
            if (Declares(connector, DeviceIdentityRules.DeviceNumberAttribute))
                connectorAttributes[DeviceIdentityRules.DeviceNumberAttribute] = ChangeScalar(connector.GetAttribute(DeviceIdentityRules.DeviceNumberAttribute));
            var connectorRow = new JObject { ["index"] = 0,
                ["ioSystem"] = system == null ? null : new JObject { ["name"] = system.Name, ["number"] = system.Number, ["subnetName"] = system.Subnet?.Name },
                ["attributes"] = connectorAttributes, ["otherConnectorsAssigned"] = network.IoConnectors.Skip(1).Any(other => other.ConnectedToIoSystem != null) };
            if (writability) connectorRow["writable"] = new JArray(IdentityConnectorAttributes.Where(name => Writable(connector, name)));
            var ports = new JArray();
            int index = 0;
            foreach (var port in network.Ports)
            {
                ports.Add(new JObject { ["index"] = index++, ["itemName"] = port.OwnedBy?.Name,
                    ["partners"] = new JArray(port.ConnectedPorts.Select(partner => PortReference(context, partner))) });
            }
            return new JObject { ["indexPath"] = new JArray(indexPath), ["itemName"] = item.Name, ["typeIdentifier"] = item.TypeIdentifier, ["node"] = nodeRow, ["connector"] = connectorRow, ["ports"] = ports };
        }

        // A partner port by its device path and the index path of its item: stable across a device's replacement, unlike the object.
        private static JObject PortReference(IdentityContext context, NetworkPort partner)
        {
            var item = partner.OwnedBy;
            Device owner = null;
            var path = item == null ? null : ItemIndexPath(item, out owner);
            var entry = path == null ? null : context.Devices.FirstOrDefault(candidate => Equals(candidate.Item, owner));
            return new JObject { ["devicePath"] = entry?.Path, ["indexPath"] = path == null ? null : new JArray(path), ["path"] = PortName(partner) };
        }

        /// <summary>The positions of an item from its device down (DeviceItems.IndexOf at each level), or null for an item its
        /// parents do not compose (reached only through an association).</summary>
        private static int[] ItemIndexPath(DeviceItem item, out Device device)
        {
            device = null;
            var path = new List<int>();
            DeviceItem current = item;
            for (int depth = 0; current != null && depth < 64; depth++)
            {
                var parent = current.Parent;
                if (parent is DeviceItem upper)
                {
                    int index = upper.DeviceItems.IndexOf(current);
                    if (index < 0) return null;
                    path.Insert(0, index);
                    current = upper;
                    continue;
                }
                if (parent is Device owner)
                {
                    int index = owner.DeviceItems.IndexOf(current);
                    if (index < 0) return null;
                    path.Insert(0, index);
                    device = owner;
                    return path.ToArray();
                }
                return null;
            }
            return null;
        }

        private static DeviceItem ItemAt(Device device, JToken indexPath)
        {
            if (device == null || !(indexPath is JArray positions) || positions.Count == 0) return null;
            DeviceItem item = null;
            var items = device.DeviceItems;
            foreach (var position in positions)
            {
                int index = position.Value<int>();
                if (index < 0 || index >= items.Count) return null;
                item = items[index];
                items = item.DeviceItems;
            }
            return item;
        }

        /// <summary>The device's one interface that can be an IO device (a NetworkInterface with an IO connector and one node), or null
        /// for a device without one; several refuse.</summary>
        private static DeviceItem IdentityInterface(Device device, out int[] indexPath)
        {
            var found = new List<(DeviceItem Item, int[] Path)>();
            void Walk(DeviceItemComposition items, List<int> path, int depth)
            {
                if (depth > 64) throw new BridgeException("TraversalLimit", "The device " + device.Name + " nests deeper than 64 levels.");
                int position = 0;
                foreach (var item in items)
                {
                    path.Add(position++);
                    var network = item.GetService<NetworkInterface>();
                    if (network != null && network.IoConnectors.Count > 0) found.Add((item, path.ToArray()));
                    Walk(item.DeviceItems, path, depth + 1);
                    path.RemoveAt(path.Count - 1);
                }
            }
            Walk(device.DeviceItems, new List<int>(), 0);
            indexPath = null;
            if (found.Count == 0) return null;
            if (found.Count > 1)
                throw new BridgeException("UnsupportedCapability", "The device " + device.Name + " has " + found.Count + " interfaces that can be IO devices (" + string.Join(", ", found.Select(row => row.Item.Name)) + "); an identity covers exactly one.");
            if (found[0].Item.GetService<NetworkInterface>().Nodes.Count != 1)
                throw new BridgeException("UnsupportedCapability", "The interface " + found[0].Item.Name + " of " + device.Name + " has no single node; an identity covers one node.");
            indexPath = found[0].Path;
            return found[0].Item;
        }

        // Drive items of the device in discovery order; per drive object its telegram rows (drive_observe shape) and the PROFIsafe
        // destination address of each safety telegram that declares Failsafe_FDestinationAddress readable.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JArray CaptureDriveIdentity(Project project, string devicePath, bool writability)
        {
            var hosts = DriveHosts(project, new ScanBudget(50000), new JArray(), null).Where(host => host.DevicePath == devicePath).ToList();
            var rows = new JArray();
            for (int h = 0; h < hosts.Count; h++)
            {
                var host = hosts[h];
                if (host.ObjectsError != null)
                    throw new BridgeException("DriveTelegramsUnread", "The drive objects of " + host.Path + " could not be read: " + host.ObjectsError.Message);
                var objects = new JArray();
                for (int o = 0; o < host.Objects.Count; o++)
                {
                    var driveObject = host.Objects[o];
                    var row = new JObject { ["index"] = o, ["number"] = DriveRead(() => driveObject.DriveObjectNumber), ["telegrams"] = DriveTelegramRows(driveObject) };
                    var fDestinations = new JArray(); var unexposed = new JArray(); var writableF = new JArray();
                    bool startWritable = true;
                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var telegram in driveObject.Telegrams)
                    {
                        string type = telegram.Type.ToString(), id = type;
                        for (int n = 2; !ids.Add(id); n++) id = type + "#" + n;
                        if (writability) foreach (var address in telegram.Addresses) if (!Writable(address, DeviceIdentityRules.StartAddressAttribute)) startWritable = false;
                        if (telegram.Type != TelegramType.SafetyTelegram) continue;
                        if (Declares(telegram, DeviceIdentityRules.FDestinationAttribute) && telegram.GetAttributeInfos().Count(info => info.Name == DeviceIdentityRules.FDestinationAttribute) == 1)
                            fDestinations.Add(new JObject { ["telegram"] = id, ["value"] = ChangeScalar(telegram.GetAttribute(DeviceIdentityRules.FDestinationAttribute)) });
                        else unexposed.Add(id);
                        if (writability && Writable(telegram, DeviceIdentityRules.FDestinationAttribute)) writableF.Add(id);
                    }
                    row["fDestinations"] = fDestinations;
                    if (unexposed.Count != 0) row["fDestinationUnexposed"] = unexposed;
                    if (writability) { row["startAddressWritable"] = startWritable; row["fDestinationWritable"] = writableF; }
                    objects.Add(row);
                }
                rows.Add(new JObject { ["host"] = h, ["path"] = host.Path.Substring(Math.Min(devicePath.Length, host.Path.Length)), ["typeIdentifier"] = host.Item.TypeIdentifier, ["driveObjects"] = objects });
            }
            return rows;
        }

        /// <summary>
        /// Writes the plan's restore items onto <paramref name="device"/>, created from the plan's template: names (through a
        /// transient unique name, so the old name is never taken twice), subnet, IO system, node attributes in write order,
        /// connector attributes, telegrams and start addresses, PROFIsafe destination addresses, then port partners. Writes only
        /// where the value differs. Returns one row per item: written, unchanged or notRestored.
        /// </summary>
        private JArray RestoreDeviceIdentity(Project project, Device device, JObject identity, JArray plan)
        {
            var rows = new JArray();
            JObject Item(string key) => plan.OfType<JObject>().FirstOrDefault(row => row.Value<string>("item") == key);
            void Done(string key, bool written) => rows.Add(new JObject { ["item"] = key, ["result"] = written ? "written" : "unchanged" });
            foreach (var row in plan.OfType<JObject>().Where(row => row.Value<string>("action") == "notRestored"))
                rows.Add(new JObject { ["item"] = row["item"].DeepClone(), ["result"] = "notRestored", ["reason"] = row["reason"]?.DeepClone() });

            string name = identity.Value<string>("deviceName");
            bool renamed = device.Name != name;
            if (renamed) { device.Name = "TiaMcp" + Guid.NewGuid().ToString("N"); device.Name = name; }
            Done("deviceName", renamed);
            if (identity["headModule"] is JObject headRow && Item("headModuleName") != null)
            {
                var head = HeadModule(device) ?? throw new BridgeException("MutationVerificationFailed", "The recreated device has no single head module.");
                string headName = headRow.Value<string>("name");
                bool headRenamed = head.Name != headName;
                if (headRenamed) { head.Name = "TiaMcp" + Guid.NewGuid().ToString("N"); head.Name = headName; }
                Done("headModuleName", headRenamed);
            }

            NetworkInterface network = null;
            if (identity["interface"] is JObject own)
            {
                var item = ItemAt(device, own["indexPath"]);
                network = item?.GetService<NetworkInterface>();
                if (network == null || item.TypeIdentifier != own.Value<string>("typeIdentifier") || network.Nodes.Count != 1 || network.IoConnectors.Count < 1)
                    throw new BridgeException("MutationVerificationFailed", "The recreated device has no IO-device interface at " + own["indexPath"].ToString(Newtonsoft.Json.Formatting.None) + " with type " + own.Value<string>("typeIdentifier") + ".");
                var node = network.Nodes.Single();
                var connector = network.IoConnectors.First();
                string subnetName = own["node"].Value<string>("subnetName");
                Subnet subnet = null;
                if (subnetName != null)
                {
                    var subnets = project.Subnets.Where(candidate => candidate.Name == subnetName).Take(2).ToArray();
                    if (subnets.Length != 1) throw new BridgeException("SubnetNotFound", "The subnet " + subnetName + " of the replaced device is no longer unique in the project.");
                    subnet = subnets[0];
                }
                bool subnetChanged = !Equals(node.ConnectedSubnet, subnet);
                if (subnetChanged)
                {
                    foreach (var other in network.IoConnectors) if (other.ConnectedToIoSystem != null) other.DisconnectFromIoSystem();
                    if (node.ConnectedSubnet != null) node.DisconnectFromSubnet();
                    if (subnet != null) node.ConnectToSubnet(subnet);
                }
                Done("subnet", subnetChanged);
                var wanted = own["connector"]?["ioSystem"] as JObject;
                IoSystem system = null;
                if (wanted != null)
                {
                    var systems = (subnet?.IoSystems ?? Enumerable.Empty<IoSystem>()).Where(candidate => candidate.Name == wanted.Value<string>("name") && candidate.Number == wanted.Value<int>("number")).Take(2).ToArray();
                    if (systems.Length != 1) throw new BridgeException("IoSystemNotFound", "The IO system " + wanted.Value<string>("name") + " (" + wanted["number"] + ") of the replaced device is not on its subnet.");
                    system = systems[0];
                }
                foreach (var other in network.IoConnectors.Skip(1)) if (other.ConnectedToIoSystem != null) other.DisconnectFromIoSystem();
                bool systemChanged = !Equals(connector.ConnectedToIoSystem, system);
                if (systemChanged)
                {
                    if (connector.ConnectedToIoSystem != null) connector.DisconnectFromIoSystem();
                    if (system != null) connector.ConnectToIoSystem(system);
                }
                Done("ioSystem", systemChanged);
                // The address after the subnet: connecting a subnet can assign an address of its own. A generated PROFINET device
                // name follows the head module, so it is compared, never written while generation is on.
                foreach (string attribute in DeviceIdentityRules.NodeWriteOrder)
                {
                    var row = Item("node." + attribute);
                    if (row == null || row.Value<string>("action") != "restore") continue;
                    if (attribute == "PnDeviceName" && Declares(node, "PnDeviceNameAutoGeneration") && node.GetAttribute("PnDeviceNameAutoGeneration") is bool generated && generated) { Done("node." + attribute, false); continue; }
                    bool differs = !JToken.DeepEquals(ChangeScalar(node.GetAttribute(attribute)), row["expected"]);
                    if (differs) ApplyAttributes(node, new JObject { [attribute] = row["expected"].DeepClone() }, NetworkWriteAttributes);
                    Done("node." + attribute, differs);
                }
                foreach (var row in plan.OfType<JObject>().Where(row => row.Value<string>("item").StartsWith("connector.", StringComparison.Ordinal) && row.Value<string>("action") == "restore"))
                {
                    string attribute = row.Value<string>("item").Substring("connector.".Length);
                    bool differs = !JToken.DeepEquals(ChangeScalar(connector.GetAttribute(attribute)), row["expected"]);
                    if (differs) ApplyAttributes(connector, new JObject { [attribute] = row["expected"].DeepClone() }, IdentityConnectorAttributes);
                    Done(row.Value<string>("item"), differs);
                }
            }

            if (identity["drives"] is JArray drives && drives.Count != 0)
                foreach (var row in Startdrive(() => RestoreDriveIdentity(project, identity.Value<string>("devicePath"), plan))) rows.Add(row);

            if (network != null)
            {
                var devices = EngineeringDeviceEntries(project);
                var ports = network.Ports.ToList();
                foreach (var row in plan.OfType<JObject>().Where(row => row.Value<string>("item").StartsWith("port[", StringComparison.Ordinal) && row.Value<string>("action") == "restore"))
                {
                    string key = row.Value<string>("item");
                    int index = int.Parse(key.Substring(5, key.Length - 6), System.Globalization.CultureInfo.InvariantCulture);
                    if (index >= ports.Count) throw new BridgeException("MutationVerificationFailed", "The recreated interface has no port " + index + ".");
                    var port = ports[index];
                    var partners = new List<NetworkPort>();
                    foreach (var partner in ((JArray)row["expected"]).OfType<JObject>())
                    {
                        var owner = devices.SingleOrDefault(entry => entry.Path == partner.Value<string>("devicePath"));
                        var partnerPort = ItemAt(owner?.Item, partner["indexPath"])?.GetService<NetworkPort>()
                            ?? throw new BridgeException("MutationVerificationFailed", "The port partner " + partner.ToString(Newtonsoft.Json.Formatting.None) + " of " + key + " no longer resolves.");
                        partners.Add(partnerPort);
                    }
                    bool changed = false;
                    foreach (var current in port.ConnectedPorts.ToList())
                        if (!partners.Any(partner => Equals(partner, current))) { port.DisconnectFromPort(current); changed = true; }
                    foreach (var partner in partners)
                        if (!port.ConnectedPorts.Contains(partner)) { port.ConnectToPort(partner); changed = true; }
                    Done(key, changed);
                }
            }
            return rows;
        }

        // The telegram operations, start addresses and PROFIsafe destination addresses of the plan on the recreated device's drive objects.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JArray RestoreDriveIdentity(Project project, string devicePath, JArray plan)
        {
            var rows = new JArray();
            var hosts = DriveHosts(project, new ScanBudget(50000), new JArray(), null).Where(host => host.DevicePath == devicePath).ToList();
            DriveObject Object(string key)
            {
                var parts = key.Split('/');
                int h = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), o = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                if (h >= hosts.Count || o >= hosts[h].Objects.Count) throw new BridgeException("MutationVerificationFailed", "The recreated device has no drive object " + key + ".");
                return hosts[h].Objects[o];
            }
            foreach (var item in plan.OfType<JObject>().Where(row => row.Value<string>("item").StartsWith("telegrams[", StringComparison.Ordinal)))
            {
                string name = item.Value<string>("item"), key = name.Substring(10, name.Length - 11);
                var driveObject = Object(key);
                var done = new JArray();
                foreach (var op in (item["ops"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    var type = (TelegramType)Enum.Parse(typeof(TelegramType), op.Value<string>("type"));
                    string kind = op.Value<string>("op");
                    // A fresh composition per operation: one taken before an insert does not list the new telegram (7 November).
                    var composition = driveObject.Telegrams;
                    if (kind == "erase") composition.EraseTelegram(type);
                    else if (kind == "change")
                    {
                        var telegram = composition.Single(candidate => candidate.Type == type);
                        int number = op.Value<int>("number");
                        if (telegram.TelegramNumber != number)
                        {
                            if (!telegram.CanChangeTelegram(number)) throw new BridgeException("TelegramChangeRefused", "Startdrive refuses telegram number " + number + " for the " + type + " of drive object " + key + ".");
                            telegram.TelegramNumber = number;
                        }
                    }
                    else if (kind == "insert")
                    {
                        bool possible;
                        if (type == TelegramType.AdditionalTelegram)
                        {
                            int input = op.Value<int>("inputWords"), output = op.Value<int>("outputWords");
                            possible = composition.CanInsertAdditionalTelegram(input, output);
                            if (possible) composition.InsertAdditionalTelegram(input, output);
                        }
                        else
                        {
                            int number = op.Value<int>("number");
                            possible = type == TelegramType.MainTelegram ? composition.CanInsertMainTelegram(number) : type == TelegramType.TorqueTelegram ? composition.CanInsertTorqueTelegram(number) : composition.CanInsertSupplementaryTelegram(number);
                            if (possible)
                            {
                                if (type == TelegramType.MainTelegram) composition.InsertMainTelegram(number);
                                else if (type == TelegramType.TorqueTelegram) composition.InsertTorqueTelegram(number);
                                else composition.InsertSupplementaryTelegram(number);
                            }
                        }
                        if (!possible) throw new BridgeException("TelegramChangeRefused", "Startdrive refuses to insert the " + type + " on drive object " + key + ".");
                    }
                    else if (kind == "resizeIfDiffers")
                    {
                        var telegram = composition.Single(candidate => candidate.Type == type);
                        foreach (var direction in new[] { AddressIoType.Input, AddressIoType.Output })
                        {
                            int want = op.Value<int>(direction == AddressIoType.Input ? "inputBytes" : "outputBytes");
                            if (telegram.GetSizeInBytes(direction) == want) continue;
                            if (!telegram.CanChangeSize(direction, want / 2, false) || !telegram.ChangeSize(direction, want / 2, false))
                                throw new BridgeException("TelegramChangeRefused", "Startdrive refuses to resize the " + direction + " channel of the " + type + " of drive object " + key + " to " + want + " bytes.");
                        }
                    }
                    done.Add(op.DeepClone());
                }
                rows.Add(new JObject { ["item"] = name, ["result"] = done.Count == 0 ? "unchanged" : "written", ["ops"] = done });
                if (item.Value<string>("startAddresses") != "restore") continue;
                int moved = 0;
                foreach (var write in DeviceIdentityRules.StartAddressWrites(item["expected"] as JArray).OfType<JObject>())
                {
                    var address = TelegramAddress(driveObject, write.Value<string>("telegram"), write.Value<string>("address"))
                        ?? throw new BridgeException("MutationVerificationFailed", "Drive object " + key + " has no address " + write.Value<string>("telegram") + "/" + write.Value<string>("address") + " after the telegram operations.");
                    if (address.StartAddress == write.Value<int>("startAddress")) continue;
                    ApplyAttributes(address, new JObject { [DeviceIdentityRules.StartAddressAttribute] = write["startAddress"].DeepClone() }, IdentityStartAddressAttributes);
                    moved++;
                }
                rows.Add(new JObject { ["item"] = name + ".startAddresses", ["result"] = moved == 0 ? "unchanged" : "written", ["written"] = moved });
            }
            foreach (var item in plan.OfType<JObject>().Where(row => row.Value<string>("item").StartsWith("fDestination[", StringComparison.Ordinal) && row.Value<string>("action") == "restore"))
            {
                string name = item.Value<string>("item");
                var parts = name.Substring(13, name.Length - 14).Split('/');
                var telegram = TelegramById(Object(parts[0] + "/" + parts[1]), parts[2]) ?? throw new BridgeException("MutationVerificationFailed", name + ": the recreated drive object has no " + parts[2] + ".");
                bool differs = !JToken.DeepEquals(ChangeScalar(telegram.GetAttribute(DeviceIdentityRules.FDestinationAttribute)), item["expected"]);
                if (differs) ApplyAttributes(telegram, new JObject { [DeviceIdentityRules.FDestinationAttribute] = item["expected"].DeepClone() }, IdentityFDestinationAttributes);
                rows.Add(new JObject { ["item"] = name, ["result"] = differs ? "written" : "unchanged" });
            }
            return rows;
        }

        // The telegram with a drive_observe id (type, or type#n for the n-th of one type) on a fresh composition.
        private static Telegram TelegramById(DriveObject driveObject, string id)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var telegram in driveObject.Telegrams)
            {
                string type = telegram.Type.ToString(), own = type;
                for (int n = 2; !ids.Add(own); n++) own = type + "#" + n;
                if (own == id) return telegram;
            }
            return null;
        }

        private static Address TelegramAddress(DriveObject driveObject, string telegramId, string addressId)
        {
            var telegram = TelegramById(driveObject, telegramId);
            if (telegram == null) return null;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var address in telegram.Addresses)
            {
                string io = address.IoType.ToString(), own = io;
                for (int n = 2; !ids.Add(own); n++) own = io + "#" + n;
                if (own == addressId) return address;
            }
            return null;
        }

        /// <summary>The identity of the device at devicePath read back and compared with the plan (DeviceIdentityRules.Compare).</summary>
        private static JObject IdentityReadback(Project project, string devicePath, JArray plan, out JObject after)
        {
            var context = NewIdentityContext(project);
            var entry = context.Devices.SingleOrDefault(candidate => candidate.Path == devicePath);
            if (entry == null) { after = null; return new JObject { ["restored"] = new JArray(), ["notRestored"] = new JArray(), ["mismatches"] = new JArray(new JObject { ["item"] = "device", ["expected"] = devicePath, ["observed"] = null }) }; }
            after = CaptureDeviceIdentity(context, entry.Item, devicePath, false);
            return DeviceIdentityRules.Compare(plan, after);
        }
    }
}
