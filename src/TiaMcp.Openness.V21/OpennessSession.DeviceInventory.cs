using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // Spool only inventory fields, rather than putting all channel/software metadata in MCP.
        private JObject CaptureDeviceInventory(JObject args)
        {
            var project = SelectProject(args);
            string wanted = args.Value<string>("devicePath");
            bool modifiedBefore = project.IsModified;
            int maximum = IndexInteger(args, "maxVisited", 50000, 100, 50000);
            var budget = new ScanBudget(maximum); var warnings = new JArray();
            var file = new FileInfo(Path.Combine(ArtifactDirectory(args), "device-inventory-" + Guid.NewGuid().ToString("N") + ".jsonl"));
            int count = 0; long bytes = 0; var started = DateTime.UtcNow;
            string projectPath = project.Path == null ? null : project.Path.FullName;
            if (projectPath == null) throw new BridgeException("ProjectIdentityUnavailable", "A project file path is required for inventory provenance.");
            string root = "/projects/" + Segment(project.Name);
            var siblings = new JArray();
            using (var stream = new FileStream(file.FullName, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                Action<JObject> emit = row =>
                {
                    if (budget.Truncated) return;
                    string line = row.ToString(Formatting.None);
                    int size = Encoding.UTF8.GetByteCount(line) + 1;
                    // One oversized row is replaced by its identity with every field marked readError, instead of ending the capture.
                    if (size > 96 * 1024)
                    {
                        warnings.Add(row.Value<string>("path") + ": the row exceeds the 96 KiB row bound; its fields are reported as readError.");
                        line = DeviceInventoryRules.OversizedRow(row).ToString(Formatting.None); size = Encoding.UTF8.GetByteCount(line) + 1;
                    }
                    if (bytes + size > 48L * 1024 * 1024)
                    { budget.Truncated = true; warnings.Add("Inventory reached its 48 MiB spool bound."); return; }
                    writer.WriteLine(line); bytes += size; count++;
                };
                var context = new InventoryContext { ProjectPath = projectPath, Budget = budget, Emit = emit, Warnings = warnings, Siblings = siblings };
                InventoryDevices(project.Devices, root + "/devices", context, wanted);
                InventoryDevices(project.UngroupedDevicesGroup.Devices, root + "/ungrouped", context, wanted);
                InventoryGroups(project.DeviceGroups, root + "/groups", context, 0, wanted);
            }
            if (wanted != null && count == 0 && !budget.Truncated && warnings.Count == 0)
                throw new BridgeException("DeviceNotFound", "No device matches the exact devicePath.");
            var result = Envelope();
            result["project"] = ProjectInfo(project); result["capturedAtUtc"] = started.ToString("O", CultureInfo.InvariantCulture);
            var artifact = FileArtifact(file); artifact["mediaType"] = "application/x-ndjson";
            result["artifact"] = artifact; result["rowCount"] = count;
            result["coverage"] = new JObject { ["scopeComplete"] = !budget.Truncated && warnings.Count == 0,
                ["truncated"] = budget.Truncated, ["visitedItems"] = budget.Used, ["maxVisited"] = maximum, ["warnings"] = warnings,
                ["devicePath"] = wanted, ["projectModifiedBefore"] = modifiedBefore, ["projectModifiedAfter"] = project.IsModified,
                ["sameNamedSiblings"] = siblings,
                ["scope"] = "Configured devices and device items, including built-in submodules. Field availability is independent of traversal completeness. Capture is not transactional." };
            RecordIfThisReadModified(project, modifiedBefore, "device_inventory");
            return result;
        }

        private sealed class InventoryContext
        {
            internal string ProjectPath; internal ScanBudget Budget; internal Action<JObject> Emit; internal JArray Warnings, Siblings;
            // #366 project_estate_inventory: also sees each visited device item with its row path (null for device_inventory).
            internal Action<DeviceItem, string> Visit;
        }

        private static void InventoryGroups(IEnumerable<DeviceUserGroup> groups, string root, InventoryContext context, int depth, string wanted)
        {
            if (depth > 64) { context.Budget.Truncated = true; return; }
            try
            {
                foreach (var group in groups)
                {
                    if (!context.Budget.Take()) return;
                    string path = root + "/" + Segment(group.Name);
                    InventoryDevices(group.Devices, path + "/devices", context, wanted);
                    InventoryGroups(group.Groups, path + "/groups", context, depth + 1, wanted);
                }
            }
            catch (Exception error) { context.Warnings.Add(root + ": " + error.GetType().Name); }
        }

        private static void InventoryDevices(IEnumerable<Device> devices, string root, InventoryContext context, string wanted)
        {
            List<Device> list;
            try { list = devices.ToList(); }
            catch (Exception error) { context.Warnings.Add(root + ": the devices could not be listed (" + error.GetType().Name + "); they are missing."); return; }
            for (int i = 0; i < list.Count; i++)
            {
                if (!context.Budget.Take()) return;
                var device = list[i];
                string name, path;
                try { name = device.Name; path = root + "/" + Segment(name); }
                catch (Exception error) { context.Warnings.Add(root + "/#" + i + ": the device name could not be read (" + error.GetType().Name + "); this device is missing."); continue; }
                if (wanted != null && !string.Equals(path, wanted, StringComparison.Ordinal)) continue;
                try { context.Emit(InventoryNativeRow(device, name, name, "device", path, null, context.ProjectPath, null)); }
                catch (Exception error) { context.Warnings.Add(path + ": the row could not be built (" + error.GetType().Name + ")."); }
                IEnumerable<DeviceItem> items;
                try { items = device.DeviceItems; }
                catch (Exception error) { context.Warnings.Add(path + ": the device items could not be read (" + error.GetType().Name + "); this device's items are missing."); continue; }
                InventoryItems(items, path, path, name, context, 0);
            }
        }

        // root is the parent's row path (unique); canonicalRoot its canonical path, which same-named ancestors may share.
        private static void InventoryItems(IEnumerable<DeviceItem> items, string root, string canonicalRoot, string deviceName, InventoryContext context, int depth)
        {
            if (depth > 64) { context.Budget.Truncated = true; return; }
            List<DeviceItem> list;
            try { list = items.ToList(); }
            catch (Exception error) { context.Warnings.Add(root + ": the device items could not be listed (" + error.GetType().Name + "); this subtree is missing."); return; }
            // One item whose name, classification or children cannot be read used to end the whole sibling loop with one
            // warning, so every later module of the rack was missing. Each item is now guarded on its own and named.
            var names = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                try { names[i] = list[i].Name; }
                catch (Exception error) { names[i] = null; context.Warnings.Add(root + "/items/#" + i + ": the item name could not be read (" + error.GetType().Name + ")."); }
            }
            var canonical = names.Select((name, i) => name == null ? "%23" + i : Segment(name)).ToArray();
            var unique = HardwarePathRules.UniqueSiblingSegments(canonical);
            for (int i = 0; i < list.Count; i++)
            {
                if (!context.Budget.Take()) return;
                var item = list[i];
                string path = root + "/items/" + unique[i], canonicalPath = canonicalRoot + "/items/" + canonical[i];
                if (unique[i] != canonical[i] && Array.IndexOf(canonical, canonical[i]) == i && context.Siblings.Count < 64)
                    context.Siblings.Add(new JObject { ["canonicalPath"] = canonicalPath, ["paths"] = new JArray(Enumerable.Range(0, list.Count)
                        .Where(j => canonical[j] == canonical[i]).Select(j => root + "/items/" + unique[j])) });
                string kind;
                try { kind = DeviceInventoryRules.Kind(item.Classification.ToString(), item.IsBuiltIn); }
                catch (Exception error) { kind = "unknown"; context.Warnings.Add(path + ": the item classification could not be read (" + error.GetType().Name + "); the row reports kind unknown."); }
                try { context.Emit(InventoryNativeRow(item, names[i] ?? "#" + i, deviceName, kind, path, root, context.ProjectPath, path == canonicalPath ? null : canonicalPath)); }
                catch (Exception error) { context.Warnings.Add(path + ": the row could not be built (" + error.GetType().Name + ")."); }
                if (context.Visit != null)
                {
                    try { context.Visit(item, path); }
                    catch (Exception error) { context.Warnings.Add(path + ": the item could not be read (" + error.GetType().Name + ")."); }
                }
                IEnumerable<DeviceItem> children;
                try { children = item.DeviceItems; }
                catch (Exception error) { context.Warnings.Add(path + ": the subitems could not be read (" + error.GetType().Name + "); this subtree is missing."); continue; }
                InventoryItems(children, path, canonicalPath, deviceName, context, depth + 1);
            }
        }

        private static JObject InventoryNativeRow(IEngineeringObject target, string name, string deviceName,
            string kind, string path, string parentPath, string projectPath, string canonicalPath)
        {
            var fields = new JObject(); HashSet<string> names = null;
            try { names = new HashSet<string>(target.GetAttributeInfos().Select(a => a.Name), StringComparer.Ordinal); }
            catch { /* Each field explicitly records unavailable attribute metadata below. */ }
            foreach (var pair in new[] { new[] { "plantDesignation", "PlantDesignation" }, new[] { "locationIdentifier", "LocationIdentifier" },
                new[] { "productDesignation", "ProductDesignation" }, new[] { "mlfb", "OrderNumber" }, new[] { "firmware", "FirmwareVersion" },
                new[] { "hardwareRevision", "HardwareRevision" }, new[] { "slot", "PositionNumber" }, new[] { "typeIdentifier", "TypeIdentifier" } })
            {
                string source = path + "@" + pair[1];
                if (names == null) { fields[pair[0]] = InventoryMissing("readError", source, "Attribute metadata could not be read."); continue; }
                if (!names.Contains(pair[1])) { fields[pair[0]] = InventoryMissing("notExposed", source, "This engineering object does not expose this attribute."); continue; }
                try { fields[pair[0]] = InventoryValue(target.GetAttribute(pair[1]), source); }
                catch (Exception error) { fields[pair[0]] = InventoryMissing("readError", source, error.GetType().Name); }
            }
            fields["ip"] = InventoryMissing("notExposed", path, "No IP address exposed on this object.");
            if (target is DeviceItem item)
            {
                try
                {
                    var network = item.GetService<NetworkInterface>();
                    if (network != null)
                    {
                        var values = new List<string>(); int visited = 0;
                        foreach (var node in network.Nodes)
                        {
                            if (++visited > 64) throw new InvalidOperationException("Network node bound exceeded.");
                            if (!node.GetAttributeInfos().Any(a => a.Name == "Address")) continue;
                            var address = Convert.ToString(node.GetAttribute("Address"), CultureInfo.InvariantCulture);
                            IPAddress parsed;
                            // Numeric PROFIBUS/MPI addresses must not be interpreted as IPv4 integers.
                            if ((address.Contains(".") || address.Contains(":")) && IPAddress.TryParse(address, out parsed) && address != "0.0.0.0") values.Add(address);
                        }
                        fields["ip"] = values.Count > 0 ? InventoryValue(string.Join("; ", values.Distinct()), path + "@NetworkInterface.Nodes.Address") :
                            InventoryMissing("notConfigured", path, "No configured IPv4/IPv6 address on this interface.");
                    }
                }
                catch (Exception error) { fields["ip"] = InventoryMissing("readError", path, error.GetType().Name); }
            }
            var row = new JObject { ["rowId"] = path, ["name"] = name, ["deviceName"] = deviceName, ["kind"] = kind,
                ["path"] = path, ["parentPath"] = parentPath, ["projectPath"] = projectPath, ["configured"] = fields };
            if (canonicalPath != null) row["canonicalPath"] = canonicalPath;
            return row;
        }

        private static JObject InventoryValue(object value, string source)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(text)) return InventoryMissing("notConfigured", source, "The source returned an empty value.");
            if (text.Length > 4096) return InventoryMissing("readError", source, "Value exceeds the 4096 character field bound; it was not silently truncated.");
            return new JObject { ["value"] = text, ["state"] = "available", ["source"] = source, ["reason"] = null };
        }
        private static JObject InventoryMissing(string state, string source, string reason) =>
            new JObject { ["value"] = null, ["state"] = state, ["source"] = source, ["reason"] = reason };
    }
}
