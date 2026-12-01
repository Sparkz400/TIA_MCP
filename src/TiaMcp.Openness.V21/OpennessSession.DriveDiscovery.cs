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
            // Several items of one drive can expose containers that list the same drive objects; each object is reported once,
            // at the first item, and the others point there.
            var owners = new Dictionary<DriveObject, string>();
            foreach (var host in hosts)
            {
                try
                {
                    foreach (var driveObject in host.Container.DriveObjects.ToList())
                    {
                        if (owners.TryGetValue(driveObject, out string owner)) { host.SharedWith = host.SharedWith ?? owner; continue; }
                        owners.Add(driveObject, host.Path); host.Objects.Add(driveObject);
                    }
                }
                catch (Exception error) { host.ObjectsError = error; }
            }
            return hosts;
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
