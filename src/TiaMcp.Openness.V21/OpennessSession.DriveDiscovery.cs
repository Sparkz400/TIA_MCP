#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.MC.Drives;

namespace TiaMcp.Openness.V21
{
    // Drive discovery for drive_observe and the drive change kinds. Every device item of every device is asked for
    // Startdrive's DriveObjectContainer, nested items (modules in an ET 200SP rack, submodules of a drive) included, each one
    // guarded on its own so one unreadable item never hides its siblings. Items the device lists only through its Items
    // association (and not under DeviceItems) are visited too. Discovery is bounded by its own lookup budget and never by
    // drive_observe's row budget, so every drive is listed even when the detail of later drives is paged.
    // Startdrive types stay in NoInlining methods reached through Startdrive(...).
    internal sealed partial class OpennessSession
    {
        internal sealed class DriveHost
        {
            internal DeviceItem Item; internal string Path, DevicePath, ReachedBy, SharedWith;
            internal DriveObjectContainer Container; internal List<DriveObject> Objects = new List<DriveObject>();
            internal Exception ObjectsError;
            /// <summary>Later items whose every drive object is listed here (Folded).</summary>
            internal List<string> AlsoListedAt = new List<string>();
            /// <summary>Every drive object of this item is listed at the item SharedWith names.</summary>
            internal bool Folded => SharedWith != null && Objects.Count == 0 && ObjectsError == null;
        }

        /// <summary>Every hardware item exposing a DriveObjectContainer, in hardware order. components (optional) receives the
        /// items without one that expose another Startdrive drive service (ModuleAccessPoint, DriveItemHardwareModule).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<DriveHost> DriveHosts(Project project, ScanBudget lookup, JArray warnings, JArray components, JObject probeErrors = null)
        {
            var hosts = new List<DriveHost>();
            var seen = new HashSet<DeviceItem>();
            string root = "/projects/" + Segment(project.Name);
            foreach (var device in DriveDevices(project, root, lookup, warnings))
            {
                if (lookup.Truncated) break;
                try { foreach (var item in device.Value.DeviceItems.ToList()) DriveVisit(item, device.Key + "/items/" + DriveSegment(item), device.Key, "DeviceItems", 0, seen, hosts, lookup, warnings, components, probeErrors); }
                catch (Exception error) { warnings.Add(InspectionWarning(device.Key, error)); }
                // An item the device associates (HardwareObject.Items) but does not compose under DeviceItems is visited as well;
                // its path follows its Parent chain. Nothing is visited twice.
                try
                {
                    foreach (var item in device.Value.Items.ToList())
                        if (!seen.Contains(item)) DriveVisit(item, DriveParentPath(item, device.Key), device.Key, "Device.Items", 0, seen, hosts, lookup, warnings, components, probeErrors);
                }
                // An extra probe: its failure is tallied, not a warning, so it cannot make an otherwise complete drive read partial.
                catch (Exception error)
                {
                    if (probeErrors != null) { string key = "Device.Items:" + error.GetType().Name; probeErrors[key] = (probeErrors.Value<int?>(key) ?? 0) + 1; }
                }
            }
            // Several items of one drive can expose containers that list the same drive objects (an S210's drive control, motor,
            // measuring system and encoder evaluation items); each object is reported once, at the first item, and the others
            // point there (DriveObjectRules.FirstSightings).
            var listed = new List<(DriveHost Host, DriveObject Object)>();
            var sightings = new List<DriveObjectRules.Sighting>();
            foreach (var host in hosts)
            {
                try
                {
                    var objects = host.Container.DriveObjects.ToList();
                    var device = DriveDeviceOf(host.Item);
                    foreach (var driveObject in objects) { listed.Add((host, driveObject)); sightings.Add(DriveSighting(driveObject, device)); }
                }
                catch (Exception error) { host.ObjectsError = error; }
            }
            var first = DriveObjectRules.FirstSightings(sightings);
            for (int i = 0; i < listed.Count; i++)
            {
                var host = listed[i].Host;
                if (first[i] == i) { host.Objects.Add(listed[i].Object); continue; }
                var owner = listed[first[i]].Host;
                if (owner != host) host.SharedWith = host.SharedWith ?? owner.Path;
            }
            // An item whose every drive object is listed at another item is folded into that item when every drive is listed.
            foreach (var host in hosts.Where(host => host.Folded))
                hosts.First(owner => owner.Path == host.SharedWith).AlsoListedAt.Add(host.Path);
            return hosts;
        }

        // The native Device an item belongs to, or null when its Parent chain cannot be read.
        private static Device DriveDeviceOf(DeviceItem item)
        {
            IEngineeringObject current = item;
            for (int depth = 0; current != null && depth < 66; depth++)
            {
                if (current is Device device) return device;
                try { current = current.Parent; } catch (Exception) { return null; }
            }
            return null;
        }

        // What FirstSightings compares; a read Startdrive refuses leaves its field null, so it never merges by structure.
        private static DriveObjectRules.Sighting DriveSighting(DriveObject driveObject, Device device)
        {
            var sighting = new DriveObjectRules.Sighting { Native = driveObject, Device = device };
            try { sighting.Number = driveObject.DriveObjectNumber; } catch (Exception) { }
            try
            {
                sighting.Telegrams = DriveObjectRules.TelegramSignature(driveObject.Telegrams.ToList().Select(telegram => (telegram.Type.ToString(), telegram.TelegramNumber,
                    (IEnumerable<(string, int, int)>)telegram.Addresses.ToList().Select(address => (address.IoType.ToString(), address.StartAddress, address.Length)).ToList())).ToList());
            }
            catch (Exception) { }
            return sighting;
        }

        /// <summary>Every drive object of the walked hardware once, at the first item (in walk order) whose container lists it, as
        /// DriveHosts reports it. The safety reads (PROFIsafe telegram ranges, p9610) use it, so a drive reached through several
        /// items is one drive and its telegram one range. A container whose objects cannot be listed throws, as before.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<(HardwareEntry Entry, DriveObject Drive)> DistinctDriveObjects(IEnumerable<HardwareEntry> hardware)
        {
            var listed = new List<(HardwareEntry Entry, DriveObject Drive)>();
            var sightings = new List<DriveObjectRules.Sighting>();
            foreach (var entry in hardware)
            {
                DriveObjectContainer container;
                try { container = entry.Item.GetService<DriveObjectContainer>(); } catch (Exception) { continue; } // an item that is no drive
                if (container == null) continue;
                var device = DriveDeviceOf(entry.Item);
                foreach (var drive in container.DriveObjects.ToList()) { listed.Add((entry, drive)); sightings.Add(DriveSighting(drive, device)); }
            }
            var first = DriveObjectRules.FirstSightings(sightings);
            return listed.Where((_, i) => first[i] == i).ToList();
        }

        private static string DriveSegment(DeviceItem item) => Segment(item.Name);

        // The canonical path of an item reached through an association: its DeviceItem parents up to the device.
        private static string DriveParentPath(DeviceItem item, string devicePath)
        {
            var names = new List<string>();
            IEngineeringObject current = item;
            for (int depth = 0; current is DeviceItem deviceItem && depth < 66; depth++) { names.Add(Segment(deviceItem.Name)); current = deviceItem.Parent; }
            names.Reverse();
            return devicePath + "/items/" + string.Join("/items/", names);
        }

        private static IEnumerable<KeyValuePair<string, Device>> DriveDevices(Project project, string root, ScanBudget lookup, JArray warnings)
        {
            var result = new List<KeyValuePair<string, Device>>();
            void Devices(Func<IEnumerable<Device>> read, string parent)
            {
                try { foreach (var device in read().ToList()) { if (!lookup.Take()) return; result.Add(new KeyValuePair<string, Device>(parent + "/" + Segment(device.Name), device)); } }
                catch (Exception error) { warnings.Add(InspectionWarning(parent, error)); }
            }
            void Groups(Func<IEnumerable<DeviceUserGroup>> read, string parent, int depth)
            {
                if (depth > 64) { lookup.Truncated = true; return; }
                try
                {
                    foreach (var group in read().ToList())
                    {
                        if (!lookup.Take()) return;
                        string path = parent + "/" + Segment(group.Name);
                        Devices(() => group.Devices, path + "/devices");
                        Groups(() => group.Groups, path + "/groups", depth + 1);
                    }
                }
                catch (Exception error) { warnings.Add(InspectionWarning(parent, error)); }
            }
            Devices(() => project.Devices, root + "/devices");
            Devices(() => project.UngroupedDevicesGroup.Devices, root + "/ungrouped");
            Groups(() => project.DeviceGroups, root + "/groups", 0);
            return result;
        }

        private static void DriveVisit(DeviceItem item, string path, string devicePath, string reachedBy, int depth, HashSet<DeviceItem> seen, List<DriveHost> hosts,
            ScanBudget lookup, JArray warnings, JArray components, JObject probeErrors)
        {
            if (depth > 64) { lookup.Truncated = true; return; }
            if (!seen.Add(item) || !lookup.Take()) return;
            DriveObjectContainer container = null;
            try { container = item.GetService<DriveObjectContainer>(); }
            catch (Exception error) { warnings.Add(InspectionWarning(path, error)); }
            if (container != null) hosts.Add(new DriveHost { Item = item, Path = path, DevicePath = devicePath, ReachedBy = reachedBy, Container = container });
            else if (components != null) DriveComponentProbe(item, path, devicePath, reachedBy, components, probeErrors);
            List<DeviceItem> children;
            try { children = item.DeviceItems.ToList(); }
            catch (Exception error) { warnings.Add(InspectionWarning(path + "/items", error)); return; }
            foreach (var child in children)
            {
                string childPath;
                try { childPath = path + "/items/" + DriveSegment(child); }
                catch (Exception error) { warnings.Add(InspectionWarning(path + "/items", error)); continue; }
                DriveVisit(child, childPath, devicePath, reachedBy, depth + 1, seen, hosts, lookup, warnings, components, probeErrors);
            }
        }

        // A drive component (a power unit, motor or encoder item, or the module access point of a drive module) without drive
        // objects of its own: listed so a project whose drives sit in another station or device can be traced. Probe failures
        // stay in the row and never make the drive coverage partial.
        private static void DriveComponentProbe(DeviceItem item, string path, string devicePath, string reachedBy, JArray components, JObject probeErrors)
        {
            if (components.Count >= 2000) return;
            var services = new JArray(); var errors = new JObject(); string componentName = null, typeName = null;
            try
            {
                var module = item.GetService<DriveItemHardwareModule>();
                if (module != null)
                {
                    services.Add("DriveItemHardwareModule");
                    try { componentName = module.ComponentName; typeName = module.TypeName; } catch (Exception error) { errors["DriveItemHardwareModule"] = error.GetType().Name; }
                }
            }
            catch (Exception error) { errors["DriveItemHardwareModule"] = error.GetType().Name; }
            try { if (item.GetService<ModuleAccessPoint>() != null) services.Add("ModuleAccessPoint"); }
            catch (Exception error) { errors["ModuleAccessPoint"] = error.GetType().Name; }
            // A probe that fails on an item exposing no drive service is tallied by exception type, not listed per item,
            // so a product that refuses the probe on every module cannot flood the result.
            if (services.Count == 0)
            {
                if (probeErrors != null)
                    foreach (var error in errors.Properties())
                    {
                        string key = error.Name + ":" + (string)error.Value;
                        probeErrors[key] = (probeErrors.Value<int?>(key) ?? 0) + 1;
                    }
                return;
            }
            components.Add(new JObject { ["hardwarePath"] = path, ["devicePath"] = devicePath, ["reachedBy"] = reachedBy, ["name"] = DriveRead(() => item.Name),
                ["typeIdentifier"] = DriveRead(() => item.TypeIdentifier), ["orderNumber"] = DriveAttribute(item, "OrderNumber"), ["services"] = services,
                ["componentName"] = componentName, ["typeName"] = typeName, ["serviceErrors"] = errors.Count == 0 ? null : errors });
        }

        /// <summary>The nearest order number and firmware: the item itself, then its parent items, then the device.</summary>
        private static JObject DriveHostIdentity(DeviceItem item, string path)
        {
            var chain = new List<(string Path, string OrderNumber, string Firmware)>();
            IEngineeringObject current = item; string currentPath = path;
            for (int depth = 0; current != null && depth < 66; depth++)
            {
                if (current is DeviceItem deviceItem) chain.Add((currentPath, DriveAttribute(deviceItem, "OrderNumber"), DriveAttribute(deviceItem, "FirmwareVersion")));
                else if (current is Device device) { chain.Add((currentPath, DriveObjectAttribute(device, "OrderNumber"), DriveObjectAttribute(device, "FirmwareVersion"))); break; }
                else break;
                try { current = current.Parent; } catch (Exception) { break; }
                int cut = currentPath.LastIndexOf("/items/", StringComparison.Ordinal);
                currentPath = cut > 0 ? currentPath.Substring(0, cut) : currentPath;
            }
            return DriveMotorDataRules.NearestIdentity(chain);
        }

        private static string DriveObjectAttribute(IEngineeringObject target, string name)
        {
            try { object value = target.GetAttribute(name); string text = value == null ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture); return string.IsNullOrWhiteSpace(text) ? null : text; }
            catch (Exception) { return null; }
        }

        /// <summary>The drive host of an exact hardware path: the DeviceItems walk first (every existing payload's path), then
        /// discovery, which also finds items reached only through a device's Items association.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private DriveHost DriveHostAt(Project project, JObject payload)
        {
            string path = ChangeText(payload, "hardwarePath", 4096);
            HardwareEntry entry = null;
            try { entry = ChangeHardware(project, payload); }
            catch (BridgeException error) when (error.Code == "HardwareNotFound") { }
            if (entry != null)
                return new DriveHost { Item = entry.Item, Path = entry.Path, ReachedBy = "DeviceItems",
                    Container = entry.Item.GetService<DriveObjectContainer>() ?? throw new BridgeException("UnsupportedCapability", "The selected hardware item exposes no Startdrive DriveObjectContainer service.") };
            var lookup = new ScanBudget(50000);
            var host = DriveHosts(project, lookup, new JArray(), null).FirstOrDefault(candidate => candidate.Path == path);
            if (host != null) return host;
            if (lookup.Truncated) throw new BridgeException("TraversalLimit", "Drive lookup reached its traversal bound; the hardware path could not be resolved.");
            throw new BridgeException("HardwareNotFound", "No hardware item matches hardwarePath.");
        }
    }
}
