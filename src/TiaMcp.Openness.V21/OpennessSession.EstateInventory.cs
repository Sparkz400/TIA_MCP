#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.MC.Drives;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    // #366 project_estate_inventory: the worker half of one estate step. The Host loops over the project files and calls
    // project_estate_inventory_input once per file; each call opens that one file in the owned, otherwise empty Portal, reads
    // its device, drive and network identity with the readers device_inventory and drive_observe use, and closes it again.
    // The original is never opened: a project's saved folder is copied into an owned working copy (an archive is retrieved
    // into one), which is read, closed without saving and deleted. Nothing is saved, compiled, upgraded or changed.
    internal sealed partial class OpennessSession
    {
        internal const int EstateMaxItems = 50000;

        private void RequireEstatePortal()
        {
            EnsureAttached();
            if (!_ownsPortal) throw new BridgeException("OwnedSessionRequired", "project_estate_inventory opens project files only in a worker-owned TIA instance; an attached user TIA is never used to open other projects.",
                new JObject { ["remediation"] = "tia_detach, then tia_start, then repeat the inventory." });
            if (_portal.Projects.Count != 0)
                throw new BridgeException("ProjectIsolationRequired", "project_estate_inventory needs an owned Portal with no project open: each file is opened, read and closed on its own.",
                    new JObject { ["openProjects"] = new JArray(_portal.Projects.Select(p => p.Path?.FullName ?? p.Name)), ["remediation"] = "project_close the open project (or tia_detach and tia_start), then repeat." });
        }

        // The portal context of the run: the owned process and the TIA products and options installed for it (never a project's).
        private JObject EstateContext(JObject args)
        {
            RequireEstatePortal();
            var result = Envelope();
            var products = new JArray();
            string processPath = null;
            try
            {
                // TiaPortalProcess.Dispose ends TIA, so the process is read only inside PortalProcesses, into plain views.
                var software = _processId.HasValue ? PortalProcesses.InstalledSoftware(_processId.Value, 200) : null;
                processPath = software?.ExecutablePath;
                foreach (var product in software?.Products ?? new List<PortalProductView>())
                    products.Add(new JObject { ["name"] = product.Name, ["version"] = product.Version,
                        ["options"] = new JArray(product.Options.Select(o => new JObject { ["name"] = o.Name, ["version"] = o.Version })) });
                if (software?.ProductsError != null) { result["productsStatus"] = "readError"; result["productsError"] = software.ProductsError; }
                else result["productsStatus"] = software == null ? "processNotFound" : "read";
            }
            catch (Exception error) when (!(error is BridgeException)) { result["productsStatus"] = "readError"; result["productsError"] = error.Message; }
            result["portal"] = new JObject { ["processId"] = _processId, ["ownsPortal"] = _ownsPortal, ["path"] = processPath, ["installedSoftware"] = products,
                ["source"] = "TiaPortal.GetProcesses() for the owned process: TiaPortalProcess.InstalledSoftware (TiaPortalProduct Name, Version, Options)" };
            return result;
        }

        private JObject EstateInput(JObject args)
        {
            RequireEstatePortal();
            string path = ChangeText(args, "path", 4096);
            if (!ProjectPathIsAbsolute(path)) throw new BridgeException("InvalidRequest", "An absolute project path on the TIA host is required.");
            path = Path.GetFullPath(path);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension != ".ap21" && extension != ".zap21")
                throw new BridgeException("UnsupportedInput", "The estate inventory opens V21 projects (.ap21) and project archives (.zap21) only.");
            if (!File.Exists(path)) throw new BridgeException("InputNotFound", "The project file does not exist on the TIA host.");
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new BridgeException("UnsupportedInput", "A linked project file is not opened.");
            string mode = args.Value<string>("openMode") ?? "originalReadOnly";
            if (mode != "workingCopy" && mode != "originalReadOnly") throw new BridgeException("InvalidRequest", "openMode must be workingCopy or originalReadOnly.");
            int max = args.Value<int?>("maxItems") ?? 5000;
            if (max < 100 || max > EstateMaxItems) throw new BridgeException("InvalidRequest", "maxItems must be 100.." + EstateMaxItems + ".");
            bool devices = args.Value<bool?>("includeDevices") != false, drives = args.Value<bool?>("includeDrives") != false, network = args.Value<bool?>("includeNetwork") != false;
            var result = Envelope();
            result["path"] = path; result["saved"] = false; result["compiled"] = false; result["upgraded"] = false;
            result["kind"] = extension == ".zap21" ? "projectArchive" : "project";
            string root = Path.Combine(ArtifactDirectory(args), "w_" + Guid.NewGuid().ToString("N").Substring(0, 12));
            var project = EstateOpen(path, extension == ".zap21", mode, root, result);
            Exception failure = null;
            try
            {
                result["readOnly"] = !project.IsPrimary;
                result["projectName"] = project.Name;
                result["projectVersion"] = EstateText(() => project.Version);
                result["modifiedInMemoryBefore"] = project.IsModified;
                var used = new JArray();
                try { foreach (var product in project.UsedProducts) { if (used.Count >= 200) break; used.Add(new JObject { ["name"] = product.Name, ["version"] = product.Version }); } }
                catch (Exception error) { result["usedProductsError"] = error.Message; }
                result["usedProducts"] = used;
                EstateRead(project, devices, network, drives, max, result);
                result["modifiedInMemoryAfter"] = project.IsModified;
            }
            catch (Exception error) { failure = error; }
            result["closed"] = false;
            try { project.Close(); result["closed"] = true; }
            catch (Exception error) { result["closeFailure"] = error.Message; }
            if (result.Value<bool>("closed")) TryDeleteSweepCopy(root, result);
            if (failure != null) throw EstateFailure(failure, result);
            return result;
        }

        // Opens one input: by default (originalReadOnly) the original project file as a secondary, read-only project, which V21
        // reads in full and leaves byte-identical (9 December 2026); workingCopy copies the saved folder into root and opens the
        // copy primary; an archive is retrieved into root. No UMAC login is ever answered.
        private Project EstateOpen(string path, bool archive, string mode, string root, JObject result)
        {
            if (!archive)
            {
                System.Collections.Generic.IReadOnlyList<ProjectLockRules.PortalView> holders;
                try { holders = ProjectLockRules.Holders(path, VisiblePortals(), _processId); }
                catch (Exception) { holders = new ProjectLockRules.PortalView[0]; }
                if (holders.Count > 0)
                    throw new BridgeException("ProjectLocked", "Another TIA Portal (process " + string.Join(", ", holders.Select(h => h.ProcessId)) + ") has the project open; its saved folder may not be consistent, so it was not copied or opened.",
                        new JObject { ["opened"] = false, ["closed"] = false, ["lockHolders"] = new JArray(holders.Select(h => h.ProcessId)) });
            }
            var prompt = new UmacPrompt(null, null, null);
            var openMode = mode == "originalReadOnly" ? ProjectOpenMode.Secondary : ProjectOpenMode.Primary;
            Project project;
            try
            {
                Directory.CreateDirectory(root);
                if (archive)
                {
                    result["openedFrom"] = "ownedArchiveRetrieval";
                    project = _portal.Projects.Retrieve(new FileInfo(path), new DirectoryInfo(Path.Combine(root, "r")), prompt.Answer, openMode);
                }
                else if (mode == "originalReadOnly")
                {
                    result["openedFrom"] = "originalReadOnly";
                    project = _portal.Projects.Open(new FileInfo(path), prompt.Answer, openMode);
                }
                else
                {
                    var file = new FileInfo(path);
                    string copyPath = Path.Combine(root, file.Directory.Name, file.Name);
                    result["copiedFiles"] = CopyProjectFolder(file.Directory, new DirectoryInfo(Path.Combine(root, file.Directory.Name)));
                    foreach (string copied in Directory.GetFiles(Path.Combine(root, file.Directory.Name), "*", SearchOption.AllDirectories))
                        File.SetAttributes(copied, File.GetAttributes(copied) & ~FileAttributes.ReadOnly);
                    result["openedFrom"] = "ownedWorkingCopy";
                    project = _portal.Projects.Open(new FileInfo(copyPath), prompt.Answer, openMode);
                }
            }
            catch (Exception error)
            {
                TryDeleteSweepCopy(root, result);
                var details = new JObject { ["opened"] = false, ["closed"] = false, ["openedFrom"] = result["openedFrom"]?.DeepClone(), ["nativeMessage"] = error.Message, ["nativeType"] = error.GetType().FullName };
                if (error is BridgeException bridge) throw new BridgeException(bridge.Code, bridge.Message, details);
                if (EstatePortalLost(error)) throw new BridgeException("PortalLost", "The owned TIA Portal is no longer available: " + error.Message, details);
                if (prompt.Requests > 0) throw new BridgeException("UmacCredentialRequired", "The project is UMAC-protected; the estate inventory answers no login and read nothing. Open it with project_open and a stored login, then use device_inventory and drive_inventory.", details);
                throw new BridgeException("InputOpenFailed", "TIA could not open the project: " + error.Message, details);
            }
            result["opened"] = true;
            result["openMode"] = mode;
            return project;
        }

        // Devices and items through device_inventory's traversal (same paths and attribute rows, compacted), the network
        // interfaces of every visited item, and Startdrive drive identity through drive_observe's discovery.
        private void EstateRead(Project project, bool devices, bool network, bool drives, int max, JObject result)
        {
            string projectPath = project.Path?.FullName ?? "";
            string root = "/projects/" + Segment(project.Name);
            var warnings = new JArray();
            var items = new JArray(); var interfaces = new JArray();
            var budget = new ScanBudget(max);
            if (devices || network)
            {
                var context = new InventoryContext { ProjectPath = projectPath, Budget = budget, Warnings = warnings, Siblings = new JArray(),
                    Emit = row => { if (devices) items.Add(EstateItemRow(row)); } };
                context.Visit = (item, path) =>
                {
                    // Visit follows the item's own row: complete its identity, then read its interface.
                    if (devices && items.Count > 0 && items[items.Count - 1] is JObject last && (string)last["path"] == path) EstateUnlisted(item, last);
                    if (network) EstateInterface(item, path, interfaces);
                };
                InventoryDevices(project.Devices, root + "/devices", context, null);
                InventoryDevices(project.UngroupedDevicesGroup.Devices, root + "/ungrouped", context, null);
                InventoryGroups(project.DeviceGroups, root + "/groups", context, 0, null);
            }
            result["items"] = items;
            result["interfaces"] = interfaces;
            result["itemsVisited"] = budget.Used;
            result["itemsTruncated"] = budget.Truncated;
            result["devicesRead"] = devices; result["networkRead"] = network; result["drivesRead"] = drives;
            if (drives)
            {
                try { result["drives"] = Startdrive(() => EstateDrives(project, max, warnings, result)); }
                catch (BridgeException error) when (error.Code == "UnsupportedCapability")
                {
                    result["drives"] = new JArray();
                    result["drivesStatus"] = "unavailable";
                    warnings.Add(new JObject { ["path"] = root, ["message"] = error.Message, ["code"] = error.Code });
                }
            }
            result["warnings"] = warnings;
        }

        // The identity fields of a device_inventory row; the rest of its configured fields are not part of the estate.
        private static JObject EstateItemRow(JObject row)
        {
            var configured = row["configured"] as JObject ?? new JObject();
            var fields = new JObject();
            foreach (string key in new[] { "mlfb", "firmware", "typeIdentifier", "hardwareRevision" })
                if (configured[key] is JObject field) fields[key] = new JObject { ["value"] = field["value"], ["state"] = field["state"], ["source"] = field["source"] };
            return new JObject { ["path"] = row["path"], ["parentPath"] = row["parentPath"], ["name"] = row["name"], ["deviceName"] = row["deviceName"], ["kind"] = row["kind"], ["configured"] = fields };
        }

        // A SINAMICS G120C head item answers GetAttribute("OrderNumber"/"FirmwareVersion") although GetAttributeInfos does not list
        // them, so device_inventory reports them notExposed (9 December 2026). Read such an unlisted identity attribute by name; the
        // value is native, and its state says how it was reached.
        private static void EstateUnlisted(DeviceItem item, JObject row)
        {
            foreach (var pair in new[] { new[] { "mlfb", "OrderNumber" }, new[] { "firmware", "FirmwareVersion" } })
            {
                if (!(row["configured"]?[pair[0]] is JObject field) || (string)field["state"] != "notExposed") continue;
                string value = DriveObjectAttribute(item, pair[1]);
                if (value == null) continue;
                row["configured"][pair[0]] = new JObject { ["value"] = value, ["state"] = "available", ["source"] = field["source"], ["readBy"] = "unlistedAttribute" };
            }
        }

        // One row per network interface item: its native classification (InterfaceType, InterfaceOperatingMode, IO connectors and
        // controllers) and every node's address and PROFINET device name. The Host decides from these which are commissioning-only.
        private static void EstateInterface(DeviceItem item, string path, JArray interfaces)
        {
            var service = item.GetService<NetworkInterface>();
            if (service == null || interfaces.Count >= 5000) return;
            var row = new JObject { ["itemPath"] = path, ["label"] = EstateText(() => item.Name) };
            row["interfaceType"] = EstateText(() => service.InterfaceType.ToString());
            row["operatingMode"] = EstateText(() => service.InterfaceOperatingMode.ToString());
            row["ioConnectors"] = EstateCount(() => service.IoConnectors.Count);
            row["ioControllers"] = EstateCount(() => service.IoControllers.Count);
            row["classification"] = EstateText(() => item.Classification.ToString());
            var nodes = new JArray();
            try
            {
                foreach (var node in service.Nodes)
                {
                    if (nodes.Count >= 16) { row["nodesTruncated"] = true; break; }
                    HashSet<string> names;
                    try { names = new HashSet<string>(node.GetAttributeInfos().Select(a => a.Name), StringComparer.Ordinal); }
                    catch (Exception) { names = new HashSet<string>(StringComparer.Ordinal); }
                    JToken Attribute(string name) => names.Contains(name) ? EstateText(() => Convert.ToString(node.GetAttribute(name), CultureInfo.InvariantCulture)) : null;
                    var entry = new JObject
                    {
                        ["name"] = EstateText(() => node.Name), ["nodeType"] = EstateText(() => node.NodeType.ToString()),
                        ["address"] = Attribute("Address"), ["addressExposed"] = names.Contains("Address"),
                        ["pnDeviceName"] = Attribute("PnDeviceName"), ["pnDeviceNameExposed"] = names.Contains("PnDeviceName"),
                        ["pnDeviceNameAutoGeneration"] = Attribute("PnDeviceNameAutoGeneration"),
                        ["subnet"] = EstateText(() => node.ConnectedSubnet?.Name),
                    };
                    nodes.Add(entry);
                }
            }
            catch (Exception error) { row["nodesError"] = error.Message; }
            row["nodes"] = nodes;
            interfaces.Add(row);
        }

        // Typed drive identity: every item exposing a DriveObjectContainer (drive_observe's discovery), the nearest order number
        // and firmware attributes (DriveHostIdentity), and each drive object's DriveObjectNumber. No parameter is read.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JArray EstateDrives(Project project, int max, JArray warnings, JObject result)
        {
            var lookup = new ScanBudget(max);
            var hosts = DriveHosts(project, lookup, warnings, null);
            var rows = new JArray();
            foreach (var host in hosts)
            {
                var row = new JObject { ["hardwarePath"] = host.Path, ["devicePath"] = host.DevicePath, ["name"] = DriveRead(() => host.Item.Name),
                    ["typeIdentifier"] = DriveRead(() => host.Item.TypeIdentifier), ["classification"] = EstateText(() => host.Item.Classification.ToString()),
                    ["reachedBy"] = host.ReachedBy, ["driveObjectsListedAt"] = host.SharedWith, ["identity"] = DriveHostIdentity(host.Item, host.Path) };
                if (host.ObjectsError != null) { warnings.Add(InspectionWarning(host.Path, host.ObjectsError)); row["driveObjectsError"] = host.ObjectsError.Message; }
                else
                {
                    try
                    {
                        var all = host.Container.DriveObjects.ToList();
                        var errors = new Exception[all.Count];
                        var numbers = DriveObjectNumbers(all, errors);
                        bool byIndex = DriveObjectRules.ByIndex(numbers);
                        var objects = new JArray();
                        for (int i = 0; i < all.Count; i++)
                        {
                            if (!host.Objects.Contains(all[i])) continue;
                            objects.Add(new JObject { ["driveId"] = DriveObjectRules.DriveId(byIndex, numbers[i], i), ["driveObjectNumber"] = byIndex ? null : (JToken)numbers[i],
                                ["driveObjectIndex"] = byIndex ? (JToken)i : null, ["numberError"] = errors[i]?.Message });
                        }
                        row["driveObjects"] = objects;
                        row["driveObjectCount"] = all.Count;
                    }
                    catch (Exception error) { warnings.Add(InspectionWarning(host.Path, error)); row["driveObjectsError"] = error.Message; }
                }
                rows.Add(row);
            }
            result["drivesLookupVisited"] = lookup.Used;
            result["drivesTruncated"] = lookup.Truncated;
            return rows;
        }

        private static JToken EstateText(Func<string> read)
        {
            try { string value = read(); return string.IsNullOrWhiteSpace(value) ? null : value; }
            catch (Exception) { return null; }
        }

        private static JToken EstateCount(Func<int> read)
        {
            try { return read(); }
            catch (Exception) { return null; }
        }

        private static bool EstatePortalLost(Exception error)
        {
            for (var current = error; current != null; current = current.InnerException)
                if (current is EngineeringObjectDisposedException || current is NonRecoverableException) return true;
            return false;
        }

        // A failure after the open keeps whether the input was opened and closed again, so the Host can report it per input.
        private static BridgeException EstateFailure(Exception error, JObject result)
        {
            var details = new JObject();
            foreach (string key in new[] { "kind", "opened", "closed", "closeFailure", "openedFrom", "openMode", "projectName", "projectVersion", "readOnly", "workingCopyDeleted", "workingCopy" })
                if (result[key] != null) details[key] = result[key].DeepClone();
            if (error is BridgeException bridge)
            {
                if (bridge.Details != null) foreach (var property in bridge.Details.Properties()) if (details[property.Name] == null) details[property.Name] = property.Value.DeepClone();
                return new BridgeException(bridge.Code, bridge.Message, details);
            }
            details["nativeMessage"] = error.Message; details["nativeType"] = error.GetType().FullName;
            if (EstatePortalLost(error)) return new BridgeException("PortalLost", "The owned TIA Portal is no longer available: " + error.Message, details);
            return new BridgeException("InputReadFailed", "Reading the project failed: " + error.Message, details);
        }
    }
}
