#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Library.MasterCopies;

namespace TiaMcp.Openness.V21
{
    // hardware_copy_device: N configured copies of one device (a Startdrive drive, or another device without software) in one
    // checkpointed change. A temporary master copy of the source in the project library's master copy folder,
    // DeviceComposition.CreateFrom per copy, the device and its head module renamed, the one IO-device interface's node
    // connected to the named subnet and IO system and addressed with the named IPv4 address, the master copy deleted in a
    // finally block, every copy read back. Every check runs before the first write; the pure decisions are DeviceCopyRules.
    internal sealed partial class OpennessSession
    {
        private sealed class DeviceCopyPlan
        {
            internal DeviceCopyRules.Request Request;
            internal DeviceCompilation.Entry Source;
            internal DeviceCopyRules.ExistingDevice SourceRow;
            internal DeviceItem SourceHead, SourceInterface;
            internal int[] InterfaceIndexPath;
            internal JObject SourceState;
            internal DeviceComposition Container;
            internal string ContainerPath;
            internal string[] CopyPaths;
            internal List<DeviceCompilation.Entry> Deletions = new List<DeviceCompilation.Entry>();
            internal readonly Dictionary<string, Subnet> Subnets = new Dictionary<string, Subnet>(StringComparer.Ordinal);
            internal readonly Dictionary<int, IoSystem> IoSystems = new Dictionary<int, IoSystem>();
            internal JObject Preview;
        }

        private void PrepareDeviceCopy(EngineeringChange change, Project project, JObject preview)
        {
#if DEVICE_COPY_QUALIFICATION
            // Qualification builds only: no MCP route creates a device user group, so the fixture group named by
            // TIAMCP_DEVICE_COPY_FIXTURE_GROUP is created (DeviceUserGroupComposition.Create) when the payload targets it.
            string fixture = Environment.GetEnvironmentVariable("TIAMCP_DEVICE_COPY_FIXTURE_GROUP");
            if (!string.IsNullOrEmpty(fixture) && change.Payload.Value<string>("targetGroupPath") == "/projects/" + Segment(project.Name) + "/groups/" + Segment(fixture)
                && !project.DeviceGroups.Any(group => group.Name == fixture))
                preview["qualificationFixture"] = new JObject { ["createdDeviceUserGroup"] = project.DeviceGroups.Create(fixture).Name, ["route"] = "DeviceUserGroupComposition.Create in a DEVICE_COPY_QUALIFICATION build" };
#endif
            var plan = PlanDeviceCopy(change, project, false);
            // The preview names these paths; the preservation comparison after the write and the apply recheck use them.
            change.Payload["copyDevicePaths"] = new JArray(plan.CopyPaths);
            change.Payload["deletedDevicePaths"] = new JArray(plan.Deletions.Select(entry => entry.Path));
            preview["deviceCopy"] = plan.Preview;
            var effects = (JArray)preview["effects"];
            foreach (var entry in plan.Deletions) effects.Add(new JObject { ["deleteDevicePath"] = entry.Path, ["action"] = change.Kind });
            foreach (var copy in (JArray)plan.Preview["copies"]) effects.Add(new JObject { ["createDevicePath"] = copy["devicePath"].DeepClone(), ["fromDevicePath"] = plan.Source.Path, ["action"] = change.Kind });
            var warnings = (JArray)preview["warnings"];
            warnings.Add("Creates " + plan.CopyPaths.Length + " device(s) from a temporary master copy of " + plan.Source.Path + " in the project library's master copy folder; the master copy is deleted after the copies, on success and on failure. Copies keep the source's configuration (drive objects, parameters, telegrams, I/O addresses); I/O address or telegram conflicts are reported by the compile, never renumbered.");
            if (plan.Deletions.Count != 0)
                warnings.Add("replaceExisting deletes " + plan.Deletions.Count + " existing device(s) before the copies are created: " + string.Join(", ", plan.Deletions.Select(entry => entry.Path)) + ". Recovery uses the whole-project checkpoint.");
            if (plan.Preview["source"].Value<bool>("safetyHardware"))
                warnings.Add("The source holds F-I/O or a PROFIsafe telegram. The copies reproduce its configured safety data, including PROFIsafe addresses that then repeat; nothing here assigns new PROFIsafe addresses, computes checksums or accepts safety functions.");
            warnings.Add("A failure after the first write leaves a partial project: the error names every created and deleted device (DeviceCopyIncomplete) and change_restore returns the checkpoint. Startdrive drives have no device compile service; the compile lists them under notCompiled.");
        }

        private DeviceCopyPlan PlanDeviceCopy(EngineeringChange change, Project project, bool apply)
        {
            var request = DeviceCopyRules.Parse(change.Payload, apply);
            var plan = new DeviceCopyPlan { Request = request };
            string root = "/projects/" + Segment(project.Name);
            if (!request.SourcePath.StartsWith(root + "/", StringComparison.Ordinal)) throw new BridgeException("InvalidRequest", "sourceHardwarePath belongs to another project; a copy stays in the selected project.");
            var devices = EngineeringDeviceEntries(project);
            plan.Source = devices.SingleOrDefault(entry => entry.Path == request.SourcePath);
            if (plan.Source == null)
            {
                var budget = new ScanBudget(50000);
                if (DeviceItems(project, budget).Any(entry => entry.Path == request.SourcePath))
                    throw new BridgeException("InvalidRequest", "sourceHardwarePath names a device item; give the device path (" + DeviceCopyRules.DevicePathOf(request.SourcePath) + ").");
                throw new BridgeException("HardwareNotFound", "No device matches sourceHardwarePath (an exact device path from device_inventory).");
            }
            var source = plan.Source.Item;
            if (source.DeviceItems.Any(item => HardwareSubtreeHasSoftware(item, 0)))
                throw new BridgeException("SoftwareBearingHardware", "The source device carries PLC or HMI software; hardware_copy_device copies devices without software, such as drives.");
            plan.SourceHead = HeadModule(source) ?? throw new BridgeException("UnsupportedCapability", "The source device has no single head module (DeviceItemClassifications.HM) among its top-level items, so its copies cannot be renamed.");
            plan.SourceInterface = CopyInterface(source, out plan.InterfaceIndexPath);
            var sourceNode = plan.SourceInterface.GetService<NetworkInterface>().Nodes.Single();
            if (!Writable(sourceNode, "Address"))
                throw new BridgeException("AttributeNotWritable", "The source interface's node declares no readable and writable Address (the IP address may be set on the device instead of in the project); a copy could not be addressed.");
            string mask = Declares(sourceNode, "SubnetMask") ? Convert.ToString(sourceNode.GetAttribute("SubnetMask"), System.Globalization.CultureInfo.InvariantCulture) : null;
            plan.SourceState = DeviceCopyState(source, plan.SourceHead, plan.SourceInterface);
            bool safety = source.DeviceItems.Any(item => { try { EnsureNoSafetyHardware(item); return false; } catch (BridgeException) { return true; } });
            plan.SourceRow = new DeviceCopyRules.ExistingDevice { Path = plan.Source.Path, Name = source.Name, HeadModuleName = plan.SourceHead.Name, HeadModuleType = plan.SourceHead.TypeIdentifier };

            // Where the copies go: the named device user group, else beside the source.
            plan.ContainerPath = DeviceCopyRules.ContainerPath(request);
            plan.Container = DeviceComposition(project, root, plan.ContainerPath);
            plan.CopyPaths = request.Copies.Select(copy => DeviceCopyRules.CopyPath(request, copy)).ToArray();

            // Subnets and IO systems by exact name; an IO system must belong to the named subnet.
            foreach (var copy in request.Copies)
            {
                if (!plan.Subnets.ContainsKey(copy.SubnetName))
                {
                    var subnets = project.Subnets.Where(subnet => subnet.Name == copy.SubnetName).Take(2).ToArray();
                    if (subnets.Length == 0) throw new BridgeException("SubnetNotFound", "copies[" + copy.Index + "].subnetName " + copy.SubnetName + " names no subnet of the project; create it first (network_configure). A copy never creates a subnet.");
                    if (subnets.Length > 1) throw new BridgeException("AmbiguousTarget", "Several subnets are named " + copy.SubnetName + ".");
                    plan.Subnets[copy.SubnetName] = subnets[0];
                }
                if (copy.IoSystemName == null) continue;
                var systems = plan.Subnets[copy.SubnetName].IoSystems.Where(system => system.Name == copy.IoSystemName).Take(2).ToArray();
                if (systems.Length == 0) throw new BridgeException("IoSystemNotFound", "copies[" + copy.Index + "].ioSystemName " + copy.IoSystemName + " names no IO system on subnet " + copy.SubnetName + ".");
                if (systems.Length > 1) throw new BridgeException("AmbiguousTarget", "Several IO systems on subnet " + copy.SubnetName + " are named " + copy.IoSystemName + ".");
                plan.IoSystems[copy.Index] = systems[0];
            }
            foreach (var copy in request.Copies)
                if (DeviceCopyRules.Ipv4Refusal(copy.IpAddress, mask) is string reason)
                    throw new BridgeException("InvalidIpAddress", "copies[" + copy.Index + "].ipAddress " + reason, new JObject { ["ipAddress"] = copy.IpAddress, ["copy"] = copy.Index, ["subnetMask"] = mask });

            // Collisions with existing devices, and what replaceExisting would delete.
            var names = new HashSet<string>(request.Copies.Select(copy => copy.Name), StringComparer.OrdinalIgnoreCase);
            var heads = new HashSet<string>(request.Copies.Select(copy => copy.HeadModuleName), StringComparer.OrdinalIgnoreCase);
            var existing = new List<DeviceCopyRules.ExistingDevice>();
            foreach (var entry in devices)
            {
                var head = HeadModule(entry.Item);
                var row = new DeviceCopyRules.ExistingDevice { Path = entry.Path, Name = entry.Item.Name, HeadModuleName = head?.Name, HeadModuleType = head?.TypeIdentifier };
                if (names.Contains(row.Name) || row.HeadModuleName != null && heads.Contains(row.HeadModuleName))
                {
                    row.HasSoftware = entry.Item.DeviceItems.Any(item => HardwareSubtreeHasSoftware(item, 0));
                    row.HasSafety = entry.Item.DeviceItems.Any(item => { try { EnsureNoSafetyHardware(item); return false; } catch (BridgeException) { return true; } });
                }
                existing.Add(row);
            }
            var deletions = DeviceCopyRules.Deletions(request, plan.SourceRow, existing);
            plan.Deletions = deletions.Select(row => devices.Single(entry => entry.Path == (string)row["devicePath"])).ToList();
            var deleted = new HashSet<string>(plan.Deletions.Select(entry => entry.Path), StringComparer.Ordinal);

            // A copy's address must be free on its subnet (nodes of deleted devices do not count).
            var addresses = new List<DeviceCopyRules.SubnetAddress>();
            var hardwareBudget = new ScanBudget(50000);
            var hardware = DeviceItems(project, hardwareBudget).ToArray();
            if (hardwareBudget.Truncated) throw new BridgeException("TraversalLimit", "Cannot establish every node address of the project.");
            foreach (var entry in hardware)
            {
                var network = entry.Item.GetService<NetworkInterface>();
                if (network == null) continue;
                foreach (var node in network.Nodes)
                {
                    var subnet = node.ConnectedSubnet;
                    if (subnet == null || !plan.Subnets.Values.Any(candidate => Equals(candidate, subnet)) || !Declares(node, "Address")) continue;
                    addresses.Add(new DeviceCopyRules.SubnetAddress { SubnetName = subnet.Name, Address = Convert.ToString(node.GetAttribute("Address"), System.Globalization.CultureInfo.InvariantCulture), DevicePath = DeviceCopyRules.DevicePathOf(entry.Path) });
                }
            }
            DeviceCopyRules.RequireFreeAddresses(request, addresses, deleted);

            // Apply rechecks against the paths the preview named.
            if (apply)
            {
                var (copyPaths, deletionPaths) = DeviceCopyRules.RecordedPaths(change.Payload);
                if (!copyPaths.SequenceEqual(plan.CopyPaths, StringComparer.Ordinal) || !deletionPaths.SequenceEqual(plan.Deletions.Select(entry => entry.Path), StringComparer.Ordinal))
                    throw new BridgeException("PreviewStale", "The copy or deletion paths differ from the prepared preview; prepare the change again.");
            }

            string IoOwner(IoSystem system) => hardware.FirstOrDefault(entry => entry.Item.GetService<NetworkInterface>()?.IoControllers.Any(controller => Equals(controller.IoSystem, system)) == true)?.Path;
            plan.Preview = new JObject
            {
                ["source"] = new JObject { ["devicePath"] = plan.Source.Path, ["state"] = plan.SourceState.DeepClone(), ["subnetMask"] = mask, ["safetyHardware"] = safety },
                ["containerPath"] = plan.ContainerPath,
                ["targetGroupPath"] = request.TargetGroupPath,
                ["replaceExisting"] = request.ReplaceExisting,
                ["copies"] = new JArray(request.Copies.Select(copy => new JObject
                {
                    ["index"] = copy.Index, ["devicePath"] = plan.CopyPaths[copy.Index], ["name"] = copy.Name, ["headModuleName"] = copy.HeadModuleName,
                    ["ipAddress"] = copy.IpAddress, ["subnetName"] = copy.SubnetName, ["ioSystemName"] = copy.IoSystemName,
                    ["ioSystemOwnerPath"] = copy.IoSystemName == null ? null : IoOwner(plan.IoSystems[copy.Index])
                })),
                ["deletions"] = deletions,
                ["masterCopy"] = "A temporary master copy of the source in the project library's master copy folder (MasterCopyComposition.Create); every copy is DeviceComposition.CreateFrom of it; MasterCopy.Delete runs in a finally block on success and on failure.",
                ["interfaceSelection"] = "The source's one device item with a NetworkInterface that has an IO connector and one node; the copy's interface is the item at the same position, with the same type identifier."
            };
            return plan;
        }

        private JObject ApplyDeviceCopy(EngineeringChange change, Project project)
        {
            var plan = PlanDeviceCopy(change, project, true);
            var request = plan.Request;
            var created = new JArray(); var deleted = new JArray();
            var masterCopies = project.ProjectLibrary.MasterCopyFolder.MasterCopies;
            int masterCopiesBefore = masterCopies.Count;
            MasterCopy master = null; string masterName = null; Exception failure = null; int failedCopy = -1;
            var masterRow = new JObject { ["created"] = false, ["deleted"] = false, ["masterCopiesBefore"] = masterCopiesBefore };
            try
            {
                foreach (var entry in plan.Deletions)
                {
                    entry.Item.Delete();
                    deleted.Add(entry.Path);
                }
                master = masterCopies.Create((IMasterCopySource)plan.Source.Item);
                masterName = master.Name;
                masterRow["created"] = true; masterRow["name"] = masterName;
                foreach (var copy in request.Copies)
                {
                    failedCopy = copy.Index;
                    var device = plan.Container.CreateFrom(master);
                    var row = new JObject { ["index"] = copy.Index, ["createdAs"] = device.Name };
                    created.Add(row);
                    device.Name = copy.Name;
                    row["renamedTo"] = device.Name;
                    var head = HeadModule(device) ?? throw new BridgeException("MutationVerificationFailed", "The copy has no single head module.");
                    head.Name = copy.HeadModuleName;
                    var network = CopyInterfaceAt(device, plan).GetService<NetworkInterface>();
                    var node = network.Nodes.Single();
                    var connector = network.IoConnectors.First();
                    var subnet = plan.Subnets[copy.SubnetName];
                    if (node.ConnectedSubnet != null && !Equals(node.ConnectedSubnet, subnet))
                    {
                        if (connector.ConnectedToIoSystem != null) connector.DisconnectFromIoSystem();
                        node.DisconnectFromSubnet();
                    }
                    if (node.ConnectedSubnet == null) node.ConnectToSubnet(subnet);
                    plan.IoSystems.TryGetValue(copy.Index, out var system);
                    if (connector.ConnectedToIoSystem != null && !Equals(connector.ConnectedToIoSystem, system)) connector.DisconnectFromIoSystem();
                    if (system != null && connector.ConnectedToIoSystem == null) connector.ConnectToIoSystem(system);
                    // The address last: connecting a subnet can assign one of its own.
                    ApplyAttributes(node, new JObject { ["Address"] = copy.IpAddress }, NetworkWriteAttributes);
                    row["completed"] = true;
                    failedCopy = -1;
#if DEVICE_COPY_QUALIFICATION
                    // Qualification builds only (MSBuild property DeviceCopyQualification=true): fail after this many copies.
                    if (int.TryParse(Environment.GetEnvironmentVariable("TIAMCP_DEVICE_COPY_FAIL_AFTER"), out int failAfter) && copy.Index + 1 == failAfter)
                        throw new BridgeException("QualificationFaultInjected", "Injected failure after copy " + failAfter + " (qualification build).");
#endif
                }
                failedCopy = -1;
            }
            catch (Exception error) { failure = error; }
            finally
            {
                if (master != null)
                {
                    try { master.Delete(); masterRow["deleted"] = true; }
                    catch (Exception error) { masterRow["deleteFailure"] = NativeFailureText.Chain(error); }
                }
                masterRow["masterCopiesAfter"] = masterCopies.Count;
                masterRow["nameStillListed"] = masterName != null && masterCopies.Any(copy => copy.Name == masterName);
            }
            var details = new JObject { ["createdDevices"] = created, ["deletedDevices"] = deleted, ["masterCopy"] = masterRow,
                ["remediation"] = "The project is partially changed. Call change_restore with this changeId to return to the checkpoint; do not repeat the copy first." };
            if (failure != null)
            {
                details["failedCopy"] = failedCopy < 0 ? null : (JToken)failedCopy;
                details["cause"] = new JObject { ["code"] = (failure as BridgeException)?.Code ?? "EngineeringError", ["message"] = failure.Message };
                throw new BridgeException("DeviceCopyIncomplete", "The device copy failed " + (failedCopy >= 0 ? "at copies[" + failedCopy + "]" : created.Count == 0 ? "before the first copy" : "after copies[" + (created.Count - 1) + "]") + ", with " +
                    deleted.Count + " deletion(s) and " + created.Count(row => row.Value<bool?>("completed") == true) + " completed copy(ies): " + failure.Message +
                    (masterRow.Value<bool>("deleted") || master == null ? "" : " The master copy could not be deleted.") + " Restore the checkpoint.", details);
            }
            if (!masterRow.Value<bool>("deleted") || masterRow.Value<bool>("nameStillListed") || masterRow.Value<int>("masterCopiesAfter") != masterCopiesBefore)
                throw new BridgeException("MasterCopyCleanupFailed", "The temporary master copy " + masterName + " is still in the project library. Restore the checkpoint.", details);
            return DeviceCopyReadback(project, plan, details);
        }

        // Every copy at its previewed path with the requested names, address, subnet and IO system; the source as before; the
        // deleted devices gone. Device and head module rows come from device_inventory's row builder.
        private JObject DeviceCopyReadback(Project project, DeviceCopyPlan plan, JObject details)
        {
            var devices = EngineeringDeviceEntries(project);
            string projectPath = project.Path?.FullName;
            var copies = new JArray(); var mismatches = new JArray();
            foreach (var copy in plan.Request.Copies)
            {
                string path = plan.CopyPaths[copy.Index];
                var matches = devices.Where(entry => entry.Path == path).ToArray();
                if (matches.Length != 1) { mismatches.Add(new JObject { ["copy"] = copy.Index, ["devicePath"] = path, ["field"] = "device", ["observed"] = matches.Length }); continue; }
                var device = matches[0].Item;
                var head = HeadModule(device);
                var item = head == null ? null : CopyInterfaceAt(device, plan);
                var state = head == null ? new JObject() : DeviceCopyState(device, head, item);
                plan.IoSystems.TryGetValue(copy.Index, out var system);
                var expected = new JObject { ["name"] = copy.Name, ["headModuleName"] = copy.HeadModuleName, ["headModuleType"] = plan.SourceHead.TypeIdentifier,
                    ["address"] = copy.IpAddress, ["subnetName"] = copy.SubnetName, ["ioSystemName"] = copy.IoSystemName };
                foreach (var property in expected.Properties())
                    if (!JToken.DeepEquals(property.Value, state[property.Name]))
                        mismatches.Add(new JObject { ["copy"] = copy.Index, ["field"] = property.Name, ["expected"] = property.Value.DeepClone(), ["observed"] = state[property.Name]?.DeepClone() });
                if (item != null)
                {
                    var network = item.GetService<NetworkInterface>();
                    if (!Equals(network.Nodes.Single().ConnectedSubnet, plan.Subnets[copy.SubnetName]))
                        mismatches.Add(new JObject { ["copy"] = copy.Index, ["field"] = "subnetIdentity" });
                    var connected = network.IoConnectors.First().ConnectedToIoSystem;
                    if (!Equals(connected, system) || system != null && !system.ConnectedIoDevices.Any(candidate => Equals(candidate, network.IoConnectors.First()))
                        || network.IoConnectors.Skip(1).Any(connector => connector.ConnectedToIoSystem != null))
                        mismatches.Add(new JObject { ["copy"] = copy.Index, ["field"] = "ioSystemIdentity" });
                }
                var rows = new JArray(InventoryNativeRow(device, device.Name, device.Name, "device", path, null, projectPath, null));
                if (head != null) rows.Add(InventoryNativeRow(head, head.Name, device.Name, "headModule", path + "/items/" + Segment(head.Name), path, projectPath, null));
                copies.Add(new JObject { ["index"] = copy.Index, ["devicePath"] = path, ["state"] = state, ["inventory"] = rows });
            }
            var source = devices.SingleOrDefault(entry => entry.Path == plan.Source.Path);
            var sourceHead = source == null ? null : HeadModule(source.Item);
            var sourceAfter = sourceHead == null ? null : DeviceCopyState(source.Item, sourceHead, CopyInterfaceAt(source.Item, plan));
            if (sourceAfter == null || !JToken.DeepEquals(sourceAfter, plan.SourceState))
                mismatches.Add(new JObject { ["field"] = "source", ["expected"] = plan.SourceState.DeepClone(), ["observed"] = sourceAfter });
            foreach (var entry in plan.Deletions)
                if (devices.Any(candidate => candidate.Path == entry.Path) && !plan.CopyPaths.Contains(entry.Path, StringComparer.Ordinal))
                    mismatches.Add(new JObject { ["field"] = "deletion", ["devicePath"] = entry.Path });
            var result = new JObject { ["source"] = new JObject { ["devicePath"] = plan.Source.Path, ["before"] = plan.SourceState.DeepClone(), ["after"] = sourceAfter, ["unchanged"] = sourceAfter != null && JToken.DeepEquals(sourceAfter, plan.SourceState) },
                ["copies"] = copies, ["deletedDevices"] = details["deletedDevices"].DeepClone(), ["createdDevices"] = details["createdDevices"].DeepClone(), ["masterCopy"] = details["masterCopy"].DeepClone() };
            if (mismatches.Count != 0)
            {
                details["readback"] = result; details["mismatches"] = mismatches;
                throw new BridgeException("MutationVerificationFailed", mismatches.Count + " device copy readback field(s) differ from the request, first: " + mismatches[0].ToString(Newtonsoft.Json.Formatting.None) + ". Restore the checkpoint.", details);
            }
            return result;
        }

        // Names, head module type, address, subnet and IO system of a device as one comparable object.
        private static JObject DeviceCopyState(Device device, DeviceItem head, DeviceItem item)
        {
            var network = item?.GetService<NetworkInterface>();
            var node = network?.Nodes.FirstOrDefault();
            var state = new JObject { ["name"] = device.Name, ["headModuleName"] = head.Name, ["headModuleType"] = head.TypeIdentifier,
                ["address"] = node != null && Declares(node, "Address") ? Convert.ToString(node.GetAttribute("Address"), System.Globalization.CultureInfo.InvariantCulture) : null,
                ["subnetName"] = node?.ConnectedSubnet?.Name, ["ioSystemName"] = network?.IoConnectors.FirstOrDefault()?.ConnectedToIoSystem?.Name };
            if (node != null && Declares(node, "PnDeviceName")) state["pnDeviceName"] = Convert.ToString(node.GetAttribute("PnDeviceName"), System.Globalization.CultureInfo.InvariantCulture);
            return state;
        }

        // The single top-level item classified as head module, or null.
        private static DeviceItem HeadModule(Device device)
        {
            var heads = device.DeviceItems.Where(item => item.Classification == DeviceItemClassifications.HM).Take(2).ToArray();
            return heads.Length == 1 ? heads[0] : null;
        }

        // The source's one IO-device interface: a device item whose NetworkInterface has an IO connector and exactly one node.
        private static DeviceItem CopyInterface(Device device, out int[] indexPath)
        {
            var found = new List<(DeviceItem Item, int[] Path)>();
            void Walk(DeviceItemComposition items, List<int> path, int depth)
            {
                if (depth > 64) throw new BridgeException("TraversalLimit", "The source device nests deeper than 64 levels.");
                int index = 0;
                foreach (var item in items)
                {
                    path.Add(index++);
                    var network = item.GetService<NetworkInterface>();
                    if (network != null && network.IoConnectors.Count > 0) found.Add((item, path.ToArray()));
                    Walk(item.DeviceItems, path, depth + 1);
                    path.RemoveAt(path.Count - 1);
                }
            }
            Walk(device.DeviceItems, new List<int>(), 0);
            if (found.Count != 1)
                throw new BridgeException("UnsupportedCapability", "The source device must have exactly one interface that can be an IO device (a NetworkInterface with an IO connector); it has " + found.Count + ": " +
                    string.Join(", ", found.Select(row => row.Item.Name)) + ".");
            var network = found[0].Item.GetService<NetworkInterface>();
            // A SINAMICS G120C PN interface has two IO connectors (the second for a shared device); the copy assigns the first,
            // as network_io_assign's connectorIndex 0, and refuses a source whose other connectors belong to an IO system.
            if (network.Nodes.Count != 1 || network.IoConnectors.Count < 1)
                throw new BridgeException("UnsupportedCapability", "The source interface " + found[0].Item.Name + " has " + network.Nodes.Count + " nodes and " + network.IoConnectors.Count + " IO connectors; a copy needs one node and at least one IO connector.");
            if (network.IoConnectors.Skip(1).Any(connector => connector.ConnectedToIoSystem != null))
                throw new BridgeException("UnsupportedCapability", "The source interface " + found[0].Item.Name + " is assigned to an IO system through a connector other than its first (shared device); a copy assigns only the first.");
            indexPath = found[0].Path;
            return found[0].Item;
        }

        // The copy's item at the source interface's position, with the same type identifier.
        private static DeviceItem CopyInterfaceAt(Device device, DeviceCopyPlan plan)
        {
            DeviceItem item = null;
            var items = device.DeviceItems;
            foreach (int index in plan.InterfaceIndexPath)
            {
                if (index >= items.Count) { item = null; break; }
                item = items[index];
                items = item.DeviceItems;
            }
            if (item == null || item.TypeIdentifier != plan.SourceInterface.TypeIdentifier || item.GetService<NetworkInterface>() is not NetworkInterface network || network.Nodes.Count != 1 || network.IoConnectors.Count < 1)
                throw new BridgeException("MutationVerificationFailed", "The copy has no interface at the source interface's position with its type identifier, one node and an IO connector.");
            return item;
        }

        // The device composition at a container path: the project's devices, the ungrouped devices or a device user group's devices.
        private static DeviceComposition DeviceComposition(Project project, string root, string containerPath)
        {
            if (containerPath == root + "/devices") return project.Devices;
            if (containerPath == root + "/ungrouped") return project.UngroupedDevicesGroup.Devices;
            if (containerPath.StartsWith(root + "/groups/", StringComparison.Ordinal) && containerPath.EndsWith("/devices", StringComparison.Ordinal))
            {
                var segments = containerPath.Substring(root.Length + 1, containerPath.Length - root.Length - 1 - "/devices".Length).Split('/');
                DeviceUserGroup group = null;
                IEnumerable<DeviceUserGroup> groups = project.DeviceGroups;
                for (int i = 0; i + 1 < segments.Length && segments[i] == "groups"; i += 2)
                {
                    var matches = groups.Where(candidate => Segment(candidate.Name) == segments[i + 1]).Take(2).ToArray();
                    if (matches.Length != 1) { group = null; break; }
                    group = matches[0]; groups = group.Groups;
                    if (i + 2 == segments.Length) return group.Devices;
                }
            }
            throw new BridgeException("GroupNotFound", "No device user group matches " + containerPath.Substring(0, containerPath.Length - (containerPath.EndsWith("/devices", StringComparison.Ordinal) ? "/devices".Length : 0)) + " in this project.");
        }

        // The fingerprint: every device with its head module, every subnet with its IO systems, every device user group.
        private JObject DeviceCopyFingerprint(Project project)
        {
            var devices = new JArray(EngineeringDeviceEntries(project).Select(entry =>
            {
                var head = HeadModule(entry.Item);
                return new JObject { ["path"] = entry.Path, ["name"] = entry.Item.Name, ["headModuleName"] = head?.Name, ["headModuleType"] = head?.TypeIdentifier };
            }));
            var subnets = new JArray(project.Subnets.Select(subnet => new JObject { ["name"] = subnet.Name, ["ioSystems"] = new JArray(subnet.IoSystems.Select(system => system.Name + "#" + system.Number)) }));
            var groups = new JArray();
            void Walk(IEnumerable<DeviceUserGroup> items, string path, int depth)
            {
                if (depth > 64) throw new BridgeException("TraversalLimit", "Device user groups nest deeper than 64 levels.");
                foreach (var group in items) { string own = path + "/" + Segment(group.Name); groups.Add(own); Walk(group.Groups, own + "/groups", depth + 1); }
            }
            Walk(project.DeviceGroups, "/projects/" + Segment(project.Name) + "/groups", 0);
            return new JObject { ["devices"] = devices, ["subnets"] = subnets, ["groups"] = groups, ["masterCopies"] = project.ProjectLibrary.MasterCopyFolder.MasterCopies.Count };
        }
    }
}
