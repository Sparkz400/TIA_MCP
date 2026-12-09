#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.Enums;

namespace TiaMcp.Openness.V21
{
    // device_generation_change (#368): change a Startdrive drive device to another catalog type identifier (a firmware step of
    // the same family, or another generation) while its configuration is kept, gated by contracts/device-generation-profiles.v1.json.
    // Two routes, chosen by the profile cell:
    //   inPlace  - DeviceItem.ChangeType(target) on the head module;
    //   recreate - DeviceComposition.CreateWithItem(target) with temporary names, transfer of the drive objects' telegrams and
    //              p-parameters (public DriveObject.Parameters only) and BICO references, deletion of the source device, the source's
    //              names, network identity (subnet, IO system, IP address, PROFINET device name and number), port partners and
    //              I/O start addresses restored.
    // Both routes capture the device's configuration before the write (device items, addresses, network identity, port partners,
    // PROFIsafe destination attributes, every drive object's telegrams and parameter values) and again after it; every difference
    // is classified (DeviceGenerationRules.LossClasses) and fails the change unless acceptLoss lists its class. No dummy items,
    // no position-number heuristics, no AdvancedParameters, no sleeps and no UI automation. Startdrive types stay in NoInlining
    // methods reached through Startdrive(...).
    internal sealed partial class OpennessSession
    {
        private static readonly Lazy<JObject> DeviceGenerationProfiles = new Lazy<JObject>(() => DeviceGenerationRules.ParseProfiles(EmbeddedContract("device-generation-profiles.v1.json")));

        // Attributes that carry the identity of a node or IO connector; read when declared, restored by the recreate route.
        private static readonly string[] GenerationNodeAttributes = { "Address", "SubnetMask", "UseRouter", "RouterAddress", "PnDeviceNameAutoGeneration", "PnDeviceName" };
        private static readonly string[] GenerationConnectorAttributes = { "PnDeviceNumber" };
        private static readonly string[] GenerationSafetyAttributes = { "Failsafe_FDestinationAddress", "Failsafe_FSourceAddress" };

        private sealed class GenerationPlan
        {
            internal DeviceGenerationRules.Request Request;
            internal DeviceCompilation.Entry Source;
            internal DeviceItem Head;
            internal string HeadPath, SourceTypeIdentifier, Step, Route;
            internal JObject Profile, Before, Dcc;
            internal string[] Predicted;
            internal bool SafetyData;
        }

        private void PrepareDeviceGeneration(EngineeringChange change, Project project, JObject preview)
        {
            var plan = Startdrive(() => PlanDeviceGeneration(change, project));
            var view = GenerationPreview(plan);
            preview["generationChange"] = view;
            ((JArray)preview["effects"]).Add(new JObject { ["hardwarePath"] = plan.Source.Path, ["action"] = change.Kind, ["route"] = plan.Route,
                ["typeIdentifierBefore"] = plan.SourceTypeIdentifier, ["typeIdentifierAfter"] = plan.Request.TargetTypeIdentifier });
            var warnings = (JArray)preview["warnings"];
            warnings.Add(plan.Route == DeviceGenerationRules.InPlace
                ? "inPlace: DeviceItem.ChangeType on the head module. V21 exposes no compatibility check before the write; the configuration is captured before and read back after it, and every difference whose class acceptLoss does not list fails the change (MutationVerificationFailed, change_restore)."
                : "recreate: a new device of the target type is created with temporary names, telegrams, p-parameters and BICO references of every drive object are transferred through the public DriveObject.Parameters composition, the source device is deleted and the new device takes its names, network identity, port partners and I/O start addresses. Technology objects, PLC tags and program code that refer to the source are not rebound; the mandatory compile reports a broken reference. Recovery is the whole-project checkpoint.");
            if (plan.SafetyData)
                warnings.Add("The device has a PROFIsafe telegram or a PROFIsafe destination attribute. This kind never writes safety data: a recreated drive has none, so safetyDestination must be accepted; F-parameters, checksums and safety acceptance stay with the safety workflows.");
            warnings.Add("Parameters are compared as Startdrive lists them in DriveObject.Parameters (expert and safety parameters reached only through other compositions are neither compared nor transferred). Offline engineering only: no download, commissioning, motor identification or controller calculation (G-014).");
        }

        private JObject GenerationPreview(GenerationPlan plan)
        {
            var before = plan.Before;
            int parameters = ((JObject)before["driveObjects"]).Properties().Sum(p => ((JObject)p.Value["parameters"]).Count);
            return new JObject
            {
                ["source"] = new JObject { ["devicePath"] = plan.Source.Path, ["headModulePath"] = plan.Source.Path + plan.HeadPath, ["typeIdentifier"] = plan.SourceTypeIdentifier,
                    ["identifier"] = DeviceGenerationRules.Parts(plan.SourceTypeIdentifier) },
                ["target"] = new JObject { ["typeIdentifier"] = plan.Request.TargetTypeIdentifier, ["identifier"] = DeviceGenerationRules.Parts(plan.Request.TargetTypeIdentifier) },
                ["step"] = plan.Step, ["route"] = plan.Route, ["profile"] = plan.Profile.DeepClone(), ["dcc"] = plan.Dcc.DeepClone(),
                ["delta"] = new JObject
                {
                    ["transferred"] = plan.Route == DeviceGenerationRules.InPlace
                        ? new JArray("Startdrive keeps the device, its items and drive objects in place; the readback proves what survived.")
                        : new JArray("telegram numbers of every drive object", "scalar p-parameters that differ from the new device's values, except protected ones", "BICO references inside the device"),
                    ["restorable"] = plan.Route == DeviceGenerationRules.InPlace ? new JArray()
                        : new JArray("device and head module names", "subnet and IO system membership", "IP address, subnet mask, router and PROFINET device name and number", "port partners", "I/O start addresses of the device items and telegrams"),
                    ["lost"] = new JArray(plan.Predicted),
                    ["lostBasis"] = "The profile cell's expectedLosses (captured natively) plus safetyDestination when the device carries PROFIsafe data; the readback after the write is compared class by class, and a difference in a class acceptLoss does not list fails the change.",
                    ["acceptLoss"] = new JArray(plan.Request.AcceptLoss)
                },
                ["captured"] = new JObject
                {
                    ["deviceItems"] = ((JObject)before["items"]).Count, ["networkInterfaces"] = ((JObject)before["network"]).Count, ["ports"] = ((JObject)before["ports"]).Count,
                    ["safetyItems"] = ((JObject)before["safety"]).Count, ["driveObjects"] = ((JObject)before["driveObjects"]).Count, ["parameters"] = parameters,
                    ["telegrams"] = new JObject(((JObject)before["driveObjects"]).Properties().Select(p => new JProperty(p.Name, p.Value["telegrams"].DeepClone()))),
                    ["network"] = before["network"].DeepClone(), ["portPartners"] = before["ports"].DeepClone(), ["safetyAttributes"] = before["safety"].DeepClone(),
                    ["parameterSha256"] = new JObject(((JObject)before["driveObjects"]).Properties().Select(p => new JProperty(p.Name, GenerationHash(p.Value["parameters"]))))
                }
            };
        }

        private JObject ApplyDeviceGeneration(EngineeringChange change, Project project) => Startdrive(() => RunDeviceGeneration(change, project));

        private JObject DeviceGenerationKindFingerprint(EngineeringChange change, Project project) => Startdrive(() => DeviceGenerationFingerprint(change, project));

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DeviceGenerationFingerprint(EngineeringChange change, Project project)
        {
            var request = DeviceGenerationRules.Parse(change.Payload);
            var source = GenerationDevice(project, request.DevicePath);
            var capture = GenerationCapture(project, source.Item, source.Path);
            foreach (var entry in ((JObject)capture["driveObjects"]).Properties())
                entry.Value["parameters"] = GenerationHash(entry.Value["parameters"]);
            return capture;
        }

        private static string GenerationHash(JToken token)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(token.ToString(Formatting.None))).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private static DeviceCompilation.Entry GenerationDevice(Project project, string path)
        {
            var source = EngineeringDeviceEntries(project).SingleOrDefault(entry => entry.Path == path);
            if (source != null) return source;
            throw new BridgeException("HardwareNotFound", "No device matches hardwarePath (an exact device path from device_inventory).");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private GenerationPlan PlanDeviceGeneration(EngineeringChange change, Project project)
        {
            var request = DeviceGenerationRules.Parse(change.Payload);
            var plan = new GenerationPlan { Request = request, Source = GenerationDevice(project, request.DevicePath) };
            var device = plan.Source.Item;
            if (device.DeviceItems.Any(item => HardwareSubtreeHasSoftware(item, 0)))
                throw new BridgeException("SoftwareBearingHardware", "The device carries PLC or HMI software; device_generation_change covers Startdrive drive devices.");
            var budget = new ScanBudget(50000);
            if (!DriveHosts(project, budget, new JArray(), null).Any(host => host.DevicePath == plan.Source.Path))
                throw new BridgeException("UnsupportedCapability", "The device exposes no Startdrive DriveObjectContainer; device_generation_change covers Startdrive drive devices.");
            plan.Head = HeadModule(device) ?? throw new BridgeException("UnsupportedCapability", "The device has no single head module (DeviceItemClassifications.HM) among its top-level items.");
            plan.HeadPath = "/items/" + Segment(plan.Head.Name);
            plan.SourceTypeIdentifier = plan.Head.TypeIdentifier;
            plan.Step = DeviceGenerationRules.Step(plan.SourceTypeIdentifier, request.TargetTypeIdentifier);
            ValidateCatalogIdentifier(request.TargetTypeIdentifier);
            var admission = DeviceGenerationRules.Admit(DeviceGenerationProfiles.Value, request, plan.SourceTypeIdentifier);
            if (!admission.Value<bool>("admitted")) throw new BridgeException(admission.Value<string>("code"), admission.Value<string>("message"), (JObject)admission["details"]);
            plan.Profile = (JObject)admission["profile"];
            plan.Route = plan.Profile.Value<string>("route");
            plan.Dcc = GenerationDcc(device);
            if (plan.Dcc.Value<bool>("chartsDetected"))
                throw new BridgeException(plan.Dcc.Value<bool>("optionInstalled") ? "UnsupportedCapability" : "DccOptionMissing",
                    "The device exposes Drive Control Chart (DCC) services; this kind does not transfer DCC charts and never drops them. Nothing was prepared.", plan.Dcc);
            if (plan.Profile.Value<bool>("requiresDcc") && !plan.Dcc.Value<bool>("optionInstalled"))
                throw new BridgeException("DccOptionMissing", "The generation profile's target requires the DCC option, which is not installed. Nothing was prepared.", plan.Dcc);
            plan.Before = GenerationCapture(project, device, plan.Source.Path);
            plan.SafetyData = ((JObject)plan.Before["safety"]).Count != 0
                || ((JObject)plan.Before["driveObjects"]).Properties().Any(p => p.Value["telegrams"].Any(row => row.Value<string>("type") == "SafetyTelegram"));
            plan.Predicted = DeviceGenerationRules.PredictedLosses(plan.Profile, plan.SafetyData);
            DeviceGenerationRules.RequirePredictedAccepted(plan.Predicted, request.AcceptLoss);
            return plan;
        }

        // DCC: the TIA product options of the owned process (TiaPortalProcess.InstalledSoftware) and every service info of the device's
        // items whose type name names a drive control chart. Without the DCC option its services are not installed, so charts cannot be
        // listed; a profile cell that needs DCC refuses then.
        private JObject GenerationDcc(Device device)
        {
            bool option = false; string status;
            try
            {
                // Through PortalProcesses: the worker lifecycle guard forbids raw TiaPortalProcess use anywhere else.
                var software = _processId.HasValue ? PortalProcesses.InstalledSoftware(_processId.Value, 200) : null;
                option = software != null && software.Products.Any(product => product.Name?.IndexOf("DCC", StringComparison.OrdinalIgnoreCase) >= 0
                    || product.Options.Any(o => o.Name?.IndexOf("DCC", StringComparison.OrdinalIgnoreCase) >= 0));
                status = software == null ? "processNotFound" : software.ProductsError != null ? "readError: " + software.ProductsError : "read";
            }
            catch (Exception error) { status = "readError: " + error.GetType().Name; }
            var services = new JArray();
            var budget = new ScanBudget(5000);
            foreach (var entry in Items(device.DeviceItems, "", budget, 0))
            {
                try
                {
                    foreach (var info in ((IEngineeringServiceProvider)entry.Item).GetServiceInfos())
                        if (info?.Type?.Name?.IndexOf("DriveControlChart", StringComparison.Ordinal) >= 0) services.Add(entry.Path + ":" + info.Type.Name);
                }
                catch (Exception) { }
            }
            return new JObject { ["optionInstalled"] = option, ["productsStatus"] = status, ["chartsDetected"] = services.Count != 0, ["chartServices"] = services,
                ["basis"] = "TiaPortalProcess.InstalledSoftware (product and option names containing DCC) and GetServiceInfos() of every item of the device (a service type named DriveControlChart*)." };
        }

        // ---------------------------------------------------------------------------------------------------------------------
        // Capture: the device's configuration as one comparable object, keyed by paths relative to the device path.

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject GenerationCapture(Project project, Device device, string devicePath)
        {
            var budget = new ScanBudget(50000);
            var hardware = DeviceItems(project, budget).ToArray();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Hardware lookup for the generation capture is incomplete.");
            var head = HeadModule(device);
            var items = new JObject(); var network = new JObject(); var ports = new JObject(); var safety = new JObject();
            foreach (var entry in hardware.Where(entry => entry.Path.StartsWith(devicePath + "/items/", StringComparison.Ordinal)))
            {
                string rel = entry.Path.Substring(devicePath.Length);
                var item = entry.Item;
                items[rel] = new JObject { ["name"] = item.Name, ["typeIdentifier"] = item.TypeIdentifier, ["positionNumber"] = item.PositionNumber, ["classification"] = item.Classification.ToString(),
                    ["addresses"] = new JArray(item.Addresses.Select(address => new JObject { ["ioType"] = address.IoType.ToString(), ["startAddress"] = address.StartAddress, ["lengthBits"] = address.Length })) };
                var service = item.GetService<NetworkInterface>();
                if (service != null)
                {
                    var nodes = new JArray(service.Nodes.Select(node =>
                    {
                        var row = new JObject { ["name"] = node.Name, ["subnet"] = node.ConnectedSubnet?.Name };
                        foreach (string name in GenerationNodeAttributes) if (Declares(node, name)) row[name] = GenerationText(node.GetAttribute(name));
                        return row;
                    }));
                    var connectors = new JArray(service.IoConnectors.Select(connector =>
                    {
                        var row = new JObject { ["ioSystem"] = connector.ConnectedToIoSystem == null ? null : connector.ConnectedToIoSystem.Name + "#" + connector.ConnectedToIoSystem.Number.ToString(CultureInfo.InvariantCulture) };
                        foreach (string name in GenerationConnectorAttributes) if (Declares(connector, name)) row[name] = GenerationText(connector.GetAttribute(name));
                        return row;
                    }));
                    network[rel] = new JObject { ["nodes"] = nodes, ["ioConnectors"] = connectors };
                }
                var port = item.GetService<NetworkPort>();
                if (port != null)
                    ports[rel] = new JArray(port.ConnectedPorts.Select(partner => NetworkOwnerReference(partner, hardware).Value<string>("ownerHardwarePath") ?? "unresolved").OrderBy(text => text, StringComparer.Ordinal));
                var attributes = new JObject();
                foreach (string name in GenerationSafetyAttributes) if (Declares(item, name)) attributes[name] = GenerationText(item.GetAttribute(name));
                if (attributes.Count != 0) safety[rel] = attributes;
            }
            var objects = new JObject();
            foreach (var host in DriveHosts(project, new ScanBudget(50000), new JArray(), null).Where(host => host.DevicePath == devicePath && host.SharedWith == null))
            {
                string rel = host.Path.Substring(devicePath.Length);
                var all = host.Container.DriveObjects.ToList();
                var numbers = DriveObjectNumbers(all, new Exception[all.Count]);
                bool byIndex = DriveObjectRules.ByIndex(numbers);
                for (int i = 0; i < all.Count; i++)
                {
                    if (!host.Objects.Contains(all[i])) continue;
                    var values = CaptureDriveSnapshot(all[i], out bool complete);
                    objects[rel + "#" + DriveObjectRules.DriveId(byIndex, numbers[i], i)] = new JObject
                    {
                        ["telegrams"] = DriveTelegramRows(all[i]), ["parametersComplete"] = complete,
                        ["parameters"] = new JObject(values.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new JProperty(pair.Key, pair.Value)))
                    };
                }
            }
            return new JObject
            {
                ["device"] = new JObject { ["name"] = device.Name, ["headModuleName"] = head?.Name, ["headModuleType"] = head?.TypeIdentifier, ["headModuleFirmware"] = head == null ? null : FirmwareVersion(head) },
                ["items"] = items, ["network"] = network, ["ports"] = ports, ["safety"] = safety, ["driveObjects"] = objects
            };
        }

        private static string GenerationText(object value) => value == null ? null : value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value.ToString();

        // ---------------------------------------------------------------------------------------------------------------------
        // Apply.

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject RunDeviceGeneration(EngineeringChange change, Project project)
        {
            var plan = PlanDeviceGeneration(change, project);
            // The capture of prepare (fingerprinted) and of apply must agree; the stale-revision check proves it, this keeps the before side exact.
            var steps = new JArray();
            var result = new JObject { ["route"] = plan.Route, ["profile"] = plan.Profile.DeepClone(), ["steps"] = steps };
            change.Readbacks.Add(new JObject { ["role"] = "device-generation-readback", ["generation"] = result });
            File.WriteAllText(Path.Combine(change.Directory, "generation-before.json"), plan.Before.ToString(Formatting.None), new UTF8Encoding(false));
            if (plan.Route == DeviceGenerationRules.InPlace) GenerationInPlace(plan, steps);
            else GenerationRecreate(project, plan, steps, result);
            change.Stages.Add("generation_route_completed");
            var device = GenerationDevice(project, plan.Source.Path).Item;
            var after = GenerationCapture(project, device, plan.Source.Path);
            File.WriteAllText(Path.Combine(change.Directory, "generation-after.json"), after.ToString(Formatting.None), new UTF8Encoding(false));
            var comparison = DeviceGenerationRules.Compare(plan.Before, after, plan.HeadPath, plan.Request.TargetTypeIdentifier);
            result["comparison"] = comparison;
            result["device"] = new JObject { ["before"] = plan.Before["device"].DeepClone(), ["after"] = after["device"].DeepClone() };
            result["captureFiles"] = new JArray("generation-before.json", "generation-after.json");
            DeviceGenerationRules.RequireAccepted(comparison, plan.Request.AcceptLoss);
            change.Stages.Add("generation_readback_compared");
            return result;
        }

        private static void GenerationInPlace(GenerationPlan plan, JArray steps)
        {
            var row = new JObject { ["step"] = "DeviceItem.ChangeType", ["hardwarePath"] = plan.Source.Path + plan.HeadPath, ["typeIdentifier"] = plan.Request.TargetTypeIdentifier };
            steps.Add(row);
            try { plan.Head.ChangeType(plan.Request.TargetTypeIdentifier); row["outcome"] = "returned"; }
            catch (Exception error)
            {
                row["outcome"] = "threw"; row["error"] = NativeFailureText.Chain(error);
                throw new BridgeException("GenerationRouteRefused", "DeviceItem.ChangeType on the head module failed: " + error.Message + " Restore the checkpoint with change_restore.", new JObject { ["steps"] = steps.DeepClone() });
            }
        }

        // recreate: create, transfer, delete the source, take over its identity. A failure after the first write stops with
        // GenerationIncomplete naming every completed step; change_restore returns the checkpoint.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void GenerationRecreate(Project project, GenerationPlan plan, JArray steps, JObject result)
        {
            var source = plan.Source.Item;
            string root = "/projects/" + Segment(project.Name);
            int cut = plan.Source.Path.LastIndexOf('/');
            string containerPath = plan.Source.Path.Substring(0, cut);
            var container = DeviceComposition(project, root, containerPath);
            string deviceName = source.Name, headName = plan.Head.Name;
            string tempDevice = GenerationFreeName(project, deviceName + "_gen"), tempHead = headName + "_gen";
            string Step(string name, Func<string> action)
            {
                var row = new JObject { ["step"] = name };
                steps.Add(row);
                try { row["outcome"] = action() ?? "done"; return (string)row["outcome"]; }
                catch (Exception error)
                {
                    row["outcome"] = "threw"; row["error"] = NativeFailureText.Chain(error);
                    throw new BridgeException("GenerationIncomplete", "The recreate route failed at step " + name + ": " + error.Message + " The project is partially changed; restore the checkpoint with change_restore.",
                        new JObject { ["steps"] = steps.DeepClone() });
                }
            }
            Device target = null;
            Step("DeviceComposition.CreateWithItem", () => { target = container.CreateWithItem(plan.Request.TargetTypeIdentifier, tempHead, tempDevice); return target.Name; });
            var targetHead = HeadModule(target) ?? throw new BridgeException("GenerationIncomplete", "The created device has no single head module. Restore the checkpoint.", new JObject { ["steps"] = steps.DeepClone() });
            if (targetHead.TypeIdentifier != plan.Request.TargetTypeIdentifier)
                throw new BridgeException("GenerationIncomplete", "The created head module reports " + targetHead.TypeIdentifier + ". Restore the checkpoint.", new JObject { ["steps"] = steps.DeepClone() });
            string tempPath = containerPath + "/" + Segment(target.Name);

            // Drive objects of the new device, keyed like the source capture (the head segment carries the source's name).
            var transfer = new JArray(); result["transfer"] = transfer;
            var targets = GenerationDriveObjects(project, tempPath, "/items/" + Segment(tempHead), plan.HeadPath);
            foreach (var entry in ((JObject)plan.Before["driveObjects"]).Properties())
            {
                if (!targets.TryGetValue(entry.Name, out var targetObject)) { transfer.Add(new JObject { ["driveObject"] = entry.Name, ["outcome"] = "noTargetDriveObject" }); continue; }
                var row = new JObject { ["driveObject"] = entry.Name };
                transfer.Add(row);
                Step("telegrams " + entry.Name, () => GenerationTelegrams(targetObject, (JArray)entry.Value["telegrams"], row));
                Step("parameters " + entry.Name, () => GenerationParameters(targetObject, (JObject)entry.Value["parameters"], targets, row));
            }

            Step("Device.Delete (source)", () => { source.Delete(); return "deleted"; });
            Step("rename", () => { target.Name = deviceName; targetHead.Name = headName; return target.Name + "/" + targetHead.Name; });
            var hardware = DeviceItems(project, new ScanBudget(50000)).ToArray();
            string path = plan.Source.Path;
            Step("network identity", () => GenerationNetwork(project, hardware, path, (JObject)plan.Before["network"]));
            Step("port partners", () => GenerationPorts(hardware, path, (JObject)plan.Before["ports"]));
            Step("I/O start addresses", () => GenerationAddresses(project, path, plan.Before));
        }

        private static string GenerationFreeName(Project project, string name)
        {
            var names = new HashSet<string>(EngineeringDeviceEntries(project).Select(entry => entry.Item.Name), StringComparer.OrdinalIgnoreCase);
            string candidate = name;
            for (int n = 2; names.Contains(candidate); n++) candidate = name + n.ToString(CultureInfo.InvariantCulture);
            return candidate;
        }

        // The new device's drive objects keyed "<relative host path>#<driveId>", with its temporary head segment replaced by the source's.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, DriveObject> GenerationDriveObjects(Project project, string devicePath, string tempHead, string sourceHead)
        {
            var result = new Dictionary<string, DriveObject>(StringComparer.Ordinal);
            foreach (var host in DriveHosts(project, new ScanBudget(50000), new JArray(), null).Where(host => host.DevicePath == devicePath && host.SharedWith == null))
            {
                string rel = host.Path.Substring(devicePath.Length);
                if (rel == tempHead || rel.StartsWith(tempHead + "/", StringComparison.Ordinal)) rel = sourceHead + rel.Substring(tempHead.Length);
                var all = host.Container.DriveObjects.ToList();
                var numbers = DriveObjectNumbers(all, new Exception[all.Count]);
                bool byIndex = DriveObjectRules.ByIndex(numbers);
                for (int i = 0; i < all.Count; i++)
                    if (host.Objects.Contains(all[i])) result[rel + "#" + DriveObjectRules.DriveId(byIndex, numbers[i], i)] = all[i];
            }
            return result;
        }

        // Telegram numbers by type as the source had them: a different number through CanChangeTelegram/TelegramNumber, a missing
        // supplementary, torque or additional telegram inserted. Safety telegrams are never written; a telegram the source lacks stays.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string GenerationTelegrams(DriveObject target, JArray source, JObject row)
        {
            var actions = new JArray(); row["telegrams"] = actions;
            foreach (var telegram in source.OfType<JObject>())
            {
                string typeName = telegram.Value<string>("type");
                int number = telegram.Value<int>("number");
                var action = new JObject { ["type"] = typeName, ["number"] = number };
                actions.Add(action);
                if (typeName == "SafetyTelegram") { action["outcome"] = "notTransferred: safety"; continue; }
                if (!Enum.TryParse(typeName, out TelegramType type)) { action["outcome"] = "notTransferred: unknown type"; continue; }
                var present = target.Telegrams.Where(t => t.Type == type).ToArray();
                if (present.Length == 1)
                {
                    if (present[0].TelegramNumber == number) { action["outcome"] = "equal"; continue; }
                    if (!present[0].CanChangeTelegram(number)) { action["outcome"] = "notTransferred: CanChangeTelegram false"; continue; }
                    present[0].TelegramNumber = number;
                    action["outcome"] = "changed";
                }
                else if (present.Length == 0)
                {
                    var composition = target.Telegrams;
                    if (type == TelegramType.SupplementaryTelegram && composition.CanInsertSupplementaryTelegram(number)) { composition.InsertSupplementaryTelegram(number); action["outcome"] = "inserted"; }
                    else if (type == TelegramType.TorqueTelegram && composition.CanInsertTorqueTelegram(number)) { composition.InsertTorqueTelegram(number); action["outcome"] = "inserted"; }
                    else if (type == TelegramType.AdditionalTelegram && composition.CanInsertAdditionalTelegram(telegram.Value<int>("inputBytes") / 2, telegram.Value<int>("outputBytes") / 2))
                    { composition.InsertAdditionalTelegram(telegram.Value<int>("inputBytes") / 2, telegram.Value<int>("outputBytes") / 2); action["outcome"] = "inserted"; }
                    else action["outcome"] = "notTransferred: cannot insert";
                }
                else action["outcome"] = "notTransferred: ambiguous";
            }
            return actions.Count(a => ((string)a["outcome"]).StartsWith("notTransferred", StringComparison.Ordinal)) + " not transferred";
        }

        // Scalar p-parameters that differ from the new object's values (unprotected), two passes so that a value depending on another
        // one written later gets a second chance; then BICO references to drive objects of the same device. Every row's outcome is listed.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string GenerationParameters(DriveObject target, JObject source, Dictionary<string, DriveObject> objects, JObject row)
        {
            var sourceValues = source.Properties().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
            var targetValues = CaptureDriveSnapshot(target, out _);
            var transferPlan = DeviceGenerationRules.TransferPlan(sourceValues, targetValues);
            row["plan"] = new JObject { ["scalar"] = transferPlan["scalar"].DeepClone(), ["bico"] = transferPlan["bico"].DeepClone(), ["equal"] = transferPlan["equal"].DeepClone(),
                ["notTransferred"] = transferPlan["notTransferred"].DeepClone() };
            var pending = ((JArray)transferPlan["scalar"]).Select(token => (string)token).ToList();
            var failures = new JObject(); int written = 0;
            for (int pass = 0; pass < 2 && pending.Count != 0; pass++)
            {
                var retry = new List<string>();
                foreach (string name in pending)
                {
                    try
                    {
                        var parameter = target.Parameters.Find(name);
                        if (parameter == null) { failures[name] = "not found"; continue; }
                        var current = DriveValue(parameter, out object before);
                        if (JToken.DeepEquals(current, sourceValues[name])) { written++; failures.Remove(name); continue; }
                        var text = sourceValues[name].Value<string>("text");
                        parameter.Value = before == null ? text : before.GetType().IsEnum ? Enum.Parse(before.GetType(), text) : Convert.ChangeType(text, before.GetType(), CultureInfo.InvariantCulture);
                        written++; failures.Remove(name);
                    }
                    catch (Exception error) { failures[name] = error.GetType().Name + ": " + error.Message; retry.Add(name); }
                }
                pending = retry;
            }
            var bicoFailures = new JObject(); int connected = 0;
            foreach (string name in ((JArray)transferPlan["bico"]).Select(token => (string)token))
            {
                try
                {
                    var reference = (JObject)sourceValues[name];
                    string owner = reference.Value<string>("driveId"), sourceName = reference.Value<string>("parameterName");
                    var sourceObject = objects.FirstOrDefault(pair => pair.Key.EndsWith("#" + owner, StringComparison.Ordinal)).Value;
                    if (sourceObject == null || sourceName == null) { bicoFailures[name] = "source " + owner + "/" + sourceName + " not in the new device"; continue; }
                    var targetParameter = DriveBicoParameter(target, DriveBicoRules.Name(name, name, true), name, false);
                    var sourceParameter = DriveBicoParameter(sourceObject, DriveBicoRules.Name(sourceName, sourceName, false), sourceName, true);
                    targetParameter.Value = sourceParameter;
                    connected++;
                }
                catch (Exception error) { bicoFailures[name] = error.GetType().Name + ": " + error.Message; }
            }
            row["parameters"] = new JObject { ["written"] = written, ["failed"] = failures, ["bicoConnected"] = connected, ["bicoFailed"] = bicoFailures };
            return written + " written, " + failures.Count + " failed, " + connected + " BICO connected, " + bicoFailures.Count + " BICO failed";
        }

        // Subnet, IO system, node attributes and IO connector attributes of every interface, as captured.
        private static string GenerationNetwork(Project project, HardwareEntry[] hardware, string devicePath, JObject captured)
        {
            int restored = 0;
            foreach (var entry in captured.Properties())
            {
                var item = hardware.FirstOrDefault(row => row.Path == devicePath + entry.Name)?.Item ?? throw new BridgeException("MutationVerificationFailed", "The new device has no interface at " + entry.Name + ".");
                var service = item.GetService<NetworkInterface>() ?? throw new BridgeException("MutationVerificationFailed", "The item at " + entry.Name + " has no NetworkInterface.");
                var nodes = (JArray)entry.Value["nodes"];
                for (int i = 0; i < nodes.Count && i < service.Nodes.Count; i++)
                {
                    var node = service.Nodes[i]; var row = (JObject)nodes[i];
                    string subnetName = row.Value<string>("subnet");
                    if (subnetName != null && node.ConnectedSubnet?.Name != subnetName)
                    {
                        if (node.ConnectedSubnet != null) node.DisconnectFromSubnet();
                        node.ConnectToSubnet(project.Subnets.Single(subnet => subnet.Name == subnetName));
                    }
                    // PnDeviceNameAutoGeneration before PnDeviceName: a fixed name needs the generation off.
                    foreach (string name in GenerationNodeAttributes)
                    {
                        if (row[name] == null || !Writable(node, name)) continue;
                        object current = node.GetAttribute(name);
                        if (GenerationText(current) == row.Value<string>(name)) continue;
                        node.SetAttribute(name, current is bool ? (object)bool.Parse(row.Value<string>(name)) : current == null || current is string ? row.Value<string>(name)
                            : Convert.ChangeType(row.Value<string>(name), current.GetType(), CultureInfo.InvariantCulture));
                        restored++;
                    }
                }
                var connectors = (JArray)entry.Value["ioConnectors"];
                for (int i = 0; i < connectors.Count && i < service.IoConnectors.Count; i++)
                {
                    var connector = service.IoConnectors[i]; var row = (JObject)connectors[i];
                    string system = row.Value<string>("ioSystem");
                    string current = connector.ConnectedToIoSystem == null ? null : connector.ConnectedToIoSystem.Name + "#" + connector.ConnectedToIoSystem.Number.ToString(CultureInfo.InvariantCulture);
                    if (system != current)
                    {
                        if (connector.ConnectedToIoSystem != null) connector.DisconnectFromIoSystem();
                        if (system != null)
                            connector.ConnectToIoSystem(project.Subnets.SelectMany(subnet => subnet.IoSystems).Single(candidate => candidate.Name + "#" + candidate.Number.ToString(CultureInfo.InvariantCulture) == system));
                        restored++;
                    }
                    foreach (string name in GenerationConnectorAttributes)
                    {
                        if (row[name] == null || !Writable(connector, name)) continue;
                        object value = connector.GetAttribute(name);
                        if (GenerationText(value) == row.Value<string>(name)) continue;
                        connector.SetAttribute(name, Convert.ChangeType(row.Value<string>(name), value.GetType(), CultureInfo.InvariantCulture));
                        restored++;
                    }
                }
            }
            return restored + " restored";
        }

        private static string GenerationPorts(HardwareEntry[] hardware, string devicePath, JObject captured)
        {
            int connected = 0;
            foreach (var entry in captured.Properties())
            {
                var port = hardware.FirstOrDefault(row => row.Path == devicePath + entry.Name)?.Item.GetService<NetworkPort>();
                foreach (string partnerPath in entry.Value.Select(token => (string)token))
                {
                    var partner = hardware.FirstOrDefault(row => row.Path == partnerPath)?.Item.GetService<NetworkPort>();
                    if (port == null || partner == null || port.ConnectedPorts.Contains(partner)) continue;
                    port.ConnectToPort(partner);
                    connected++;
                }
            }
            return connected + " connected";
        }

        // The device items' address ranges by position in their item's address list, as captured; the telegram addresses of a drive
        // object are the same native ranges seen from Startdrive and follow them.
        private static string GenerationAddresses(Project project, string devicePath, JObject before)
        {
            int moved = 0;
            var hardware = DeviceItems(project, new ScanBudget(50000)).Where(row => row.Path.StartsWith(devicePath + "/items/", StringComparison.Ordinal)).ToArray();
            foreach (var entry in ((JObject)before["items"]).Properties())
            {
                var item = hardware.FirstOrDefault(row => row.Path == devicePath + entry.Name)?.Item;
                var wanted = (JArray)entry.Value["addresses"];
                if (item == null || wanted.Count == 0) continue;
                var addresses = item.Addresses.ToArray();
                for (int i = 0; i < wanted.Count && i < addresses.Length; i++)
                {
                    int start = wanted[i].Value<int>("startAddress");
                    if (addresses[i].IoType.ToString() != wanted[i].Value<string>("ioType") || addresses[i].StartAddress == start || start < 0) continue;
                    addresses[i].StartAddress = start;
                    moved++;
                }
            }
            return moved + " moved";
        }
    }
}
