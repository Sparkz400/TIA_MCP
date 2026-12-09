using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // A bounded, explicit preservation contract over native configured metadata.
    // This deliberately makes no claim about unexposed vendor payloads or wiring.
    internal static class HardwareEngineeringRules
    {
        private static readonly string[] AddressFields = new[] { "ioType", "startAddress", "lengthBits" };
        internal static bool Applies(string kind) => new[] { "hardware_plug", "hardware_move", "hardware_channel_attributes", "hardware_address_set", "network_io_assign", "hardware_cpu_memory_bytes", "hardware_cpu_parameters",
            "hardware_port_connect", "hardware_port_disconnect", "hardware_replace", "cax_import", "safety_fparameter_set", "network_configure",
            "hardware_transfer_area_create", "hardware_transfer_area_delete", "network_mrp_set", "hardware_shared_device_access",
            DeviceCopyRules.Kind, DriveTechnologyCopyRules.Kind, DeviceGenerationRules.Kind, DriveReplaceRules.Kind }.Contains(kind);

        // A channel's hardware interrupt links exactly one hardware interrupt OB of the module's own PLC. secondaryTypes holds
        // the OB event class of each block with the exact name, null for a block that is no OB.
        internal static void RequireInterruptOb(string name, int plcs, string[] secondaryTypes)
        {
            if (plcs != 1) throw new BridgeException("UnsupportedCapability", "A hardware interrupt OB link requires exactly one PLC in the module's own device; remote, shared and PLC-less modules are not covered.");
            if (secondaryTypes.Length == 0) throw new BridgeException("BlockNotFound", "The module's PLC has no block named " + name + ".");
            if (secondaryTypes.Length > 1) throw new BridgeException("AmbiguousTarget", "More than one block of the module's PLC is named " + name + ".");
            if (secondaryTypes[0] != "HardwareInterrupt") throw new BridgeException("InvalidRequest", name + " is not a hardware interrupt OB (SecondaryType HardwareInterrupt).");
        }

        // Port interconnections join the manifest only for kinds that change or can lose them.
        internal static bool CapturesPorts(string kind) => kind == "hardware_port_connect" || kind == "hardware_port_disconnect" || kind == "hardware_replace" || kind == DriveReplaceRules.Kind;

        // MRP instances (domain, role, ring ports) join the manifest only for the kind that changes them.
        internal static bool CapturesMrp(string kind) => kind == "network_mrp_set";

        // The shared-device attributes join the manifest for the kinds that change them: a sharedDevice assignment (its sharedSubmodules'
        // SharedDeviceAssignmentTarget) and hardware_shared_device_access. A plain assignment sets them on the whole station, unreviewed.
        internal static bool CapturesSharedAccess(string kind, JObject payload) =>
            kind == "hardware_shared_device_access" || kind == "network_io_assign" && payload?.Value<bool?>("sharedDevice") == true;

        // V21 compiles a ring role only while each port link joins two ring ports or two other ports ("Ring port ... is connected to
        // port ..., which is not a ring port", discovery hw3): one link per row, with whether each end is a ring port after the change.
        internal static void RequireRingLinks(IEnumerable<(string Port, bool Ring, string Partner, bool PartnerRing)> links)
        {
            foreach (var link in links.Where(link => link.Ring != link.PartnerRing))
                throw new BridgeException("NetworkPrerequisite", link.Port + (link.Ring ? " would be a ring port" : " would leave the ring") + " while linked to " + link.Partner +
                    (link.PartnerRing ? ", a ring port" : ", which is not a ring port") + "; V21 fails such a link at the device compile. Disconnect it first (hardware_port_disconnect).");
        }

        // V21 SharedDeviceAccessType values a change may request (Unknown is the native unassigned state).
        internal static readonly string[] SharedDeviceAccessTypes = { "PLC", "OutsideOfProject" };

        // NumberOfExternalIoControllers a shared-access change may set. V21 states no maximum in its metadata; 32 is a conservative
        // ceiling well above the IO controllers a shared device admits (2 to 4 for ET 200SP/MP heads), and native validation still applies.
        internal const int MaxExternalIoControllers = 32;

        internal static int RequireExternalIoControllers(JToken value)
        {
            if (value?.Type != JTokenType.Integer || !int.TryParse(value.ToString(), out int count) || count < 1 || count > MaxExternalIoControllers)
                throw new BridgeException("InvalidRequest", "externalIoControllers must be an integer from 1 to " + MaxExternalIoControllers + ".");
            return count;
        }

        // V21 MediaRedundancyRole names an MRP instance takes.
        internal static readonly string[] MediaRedundancyRoles = { "NotInRing", "Manager", "Client", "ManagerAuto" };

        // Addresses and child items of one replaced subtree, read from a preservation manifest.
        internal static JObject ReplaceInventory(JArray rows, string path)
        {
            var tree = rows.OfType<JObject>().Where(row => InTree(row, path)).OrderBy(row => row.Value<string>("path"), StringComparer.Ordinal).ToArray();
            return new JObject { ["typeIdentifier"] = tree.FirstOrDefault(row => row.Value<string>("path") == path)?["typeIdentifier"]?.DeepClone(),
                ["addresses"] = new JArray(tree.SelectMany(row => (row["addresses"] as JArray ?? new JArray()).OfType<JObject>().Select(address => { var copy = (JObject)address.DeepClone(); copy["hardwarePath"] = row["path"].DeepClone(); return copy; }))),
                ["children"] = new JArray(tree.Where(row => row.Value<string>("path") != path).Select(row => row["path"].DeepClone())) };
        }

        private static bool InTree(JToken row, string path) => row.Value<string>("path") == path || row.Value<string>("path").StartsWith(path + "/", StringComparison.Ordinal);

        // Exact V21 attributes of a CPU device item. Openness declares each byte number only while its flag is enabled.
        internal static readonly string[] CpuMemoryByteAttributes = { "SystemMemoryByte", "SystemMemoryByteAddress", "ClockMemoryByte", "ClockMemoryByteAddress" };
        internal static readonly string[] CpuMemoryByteFlags = { "SystemMemoryByte", "ClockMemoryByte" };

        // The settings after the request; a disabled flag has no byte number.
        internal static JObject CpuMemoryBytesAfter(JObject current, JObject requested)
        {
            var effective = (JObject)current.DeepClone();
            foreach (var property in requested.Properties()) effective[property.Name] = property.Value.DeepClone();
            foreach (string flag in CpuMemoryByteFlags)
                if (effective.Value<bool?>(flag) != true) effective.Remove(flag + "Address");
            return effective;
        }

        // Checks the request against the CPU's current native values (flags plus the byte numbers
        // Openness declares). Siemens validates the CPU-specific bit-memory size during the write and compile.
        internal static void RequireCpuMemoryBytes(JObject current, JObject requested)
        {
            if (requested == null || requested.Count == 0) throw new BridgeException("InvalidRequest", "At least one system or clock memory attribute is required.");
            foreach (var property in requested.Properties())
            {
                if (Array.IndexOf(CpuMemoryByteAttributes, property.Name) < 0)
                    throw new BridgeException("UnsupportedAttribute", "Attribute is outside the reviewed CPU memory byte subset: " + property.Name);
                bool address = property.Name.EndsWith("Address", StringComparison.Ordinal);
                if (address ? property.Value.Type != JTokenType.Integer || property.Value.Value<long>() < 0 || property.Value.Value<long>() > ushort.MaxValue : property.Value.Type != JTokenType.Boolean)
                    throw new BridgeException("InvalidRequest", property.Name + (address ? " must be a byte number from 0 to 65535." : " must be a boolean."));
            }
            foreach (string flag in CpuMemoryByteFlags)
            {
                bool enabled = (requested[flag] ?? current[flag])?.Value<bool>() == true;
                if (requested[flag + "Address"] != null && !enabled) throw new BridgeException("InvalidRequest", flag + "Address requires " + flag + " to be enabled.");
                if (enabled && current.Value<bool?>(flag) != true && requested[flag + "Address"] == null)
                    throw new BridgeException("InvalidRequest", "Enabling " + flag + " requires an explicit " + flag + "Address.");
            }
            var effective = CpuMemoryBytesAfter(current, requested);
            if (JToken.DeepEquals(effective, CpuMemoryBytesAfter(current, new JObject()))) throw new BridgeException("InvalidRequest", "The requested system and clock memory settings are unchanged.");
            if (effective["SystemMemoryByteAddress"] != null && effective["ClockMemoryByteAddress"] != null &&
                effective.Value<long>("SystemMemoryByteAddress") == effective.Value<long>("ClockMemoryByteAddress"))
                throw new BridgeException("AddressConflict", "System memory and clock memory must use different bit-memory bytes.");
        }

        // Reviewed V21 CPU parameter attributes: cycle monitoring, minimum cycle time, startup, time synchronization and
        // access protection. The names are the native ones declared on S7-1500 CPU device items (observed 29 October 2026).
        internal static readonly string[] CpuParameterAttributes = {
            "CycleMaximumCycleTime", "CycleMinimumCycleTime", "CycleEnableMinimumCycleTime", "CycleCommunicationLoad",
            "StartupActionAfterPowerOn", "StartupComparisonPresetToActualModule", "StartupConfigurationTimeout",
            "TimeSynchronizationNtpV2", "TimeOfDayLocalTimeZone", "TimeOfDayActivateDaylightSavingTime",
            "PlcAccessControlConfiguration" };

        internal static void RequireCpuParameterRequest(JObject requested)
        {
            if (requested == null || requested.Count == 0) throw new BridgeException("InvalidRequest", "At least one CPU parameter is required.");
            foreach (var property in requested.Properties())
            {
                if (Array.IndexOf(CpuParameterAttributes, property.Name) < 0)
                    throw new BridgeException("UnsupportedAttribute", "Attribute is outside the reviewed CPU parameter subset: " + property.Name);
                if (!(property.Value is JValue) || property.Value.Type == JTokenType.Null)
                    throw new BridgeException("InvalidRequest", property.Name + " must be a non-null scalar.");
                // Like scratch security, this route never removes CPU access protection: only the exact names of the enabled
                // V21 modes are admitted, never Disabled, a number or another spelling the native conversion might accept.
                if (property.Name == "PlcAccessControlConfiguration" && (property.Value.Type != JTokenType.String || Array.IndexOf(EnabledAccessControl, property.Value.Value<string>()) < 0))
                    throw new BridgeException("ProtectionDowngradeRefused", "PlcAccessControlConfiguration accepts only an enabled access-control mode by its exact name: " + string.Join(", ", EnabledAccessControl) + ".");
            }
        }

        private static readonly string[] EnabledAccessControl = { "EnabledWithAccessControl", "EnabledWithAccessControlViaAccessLevel",
            "EnabledWithAccessControlAndCentralUser", "EnabledWithAccessControlViaAccessLevelAndCentralUsers",
            "EnabledWithAccessControlAndLocalWithCentralUsers", "EnabledWithAccessControlViaAccessLevelAndLocalWithCentralUsers" };

        // The CPU protection level (PlcAccessLevelProvider) applies under the access-level modes. V21 compiles a level above full
        // access only with the full-access password (29 October 2026), which only the Host credential route supplies. Full access
        // would remove the protection, so only these levels are admitted.
        internal static readonly string[] ProtectionLevels = { "ReadAccess", "HMIAccess", "NoAccess" };
        private static readonly string[] CpuParameterPayload = { "hardwarePath", "attributes", "protectionLevel", "vaultName", "credential" };

        internal static bool IsAccessLevelMode(string configuration) => configuration != null && configuration.IndexOf("ViaAccessLevel", StringComparison.Ordinal) >= 0;

        // currentConfiguration: the CPU's PlcAccessControlConfiguration before the change, or null where the item does not declare it.
        internal static void RequireCpuProtectionRequest(JObject payload, string currentConfiguration)
        {
            // The allowlist keeps any stray plaintext field out of the preview, journal and response.
            if (payload.Properties().Any(property => Array.IndexOf(CpuParameterPayload, property.Name) < 0))
                throw new BridgeException("CredentialInputInvalid", "hardware_cpu_parameters accepts only hardwarePath, attributes, protectionLevel, vaultName and a protected credential reference; plaintext passwords are never accepted.");
            var requestedToken = payload["attributes"]?["PlcAccessControlConfiguration"];
            string requested = requestedToken?.Type == JTokenType.String ? requestedToken.Value<string>() : null;
            var level = payload["protectionLevel"];
            if (level == null)
            {
                if (payload["credential"] != null || payload["vaultName"] != null)
                    throw new BridgeException("CredentialInputInvalid", "credential and vaultName are accepted only with protectionLevel.");
                if (IsAccessLevelMode(requested) && !IsAccessLevelMode(currentConfiguration))
                    throw new BridgeException("InvalidRequest", "An access-level mode needs protectionLevel and credential, a protected reference to the full-access password: V21 compiles it only with that password.");
                return;
            }
            string name = level.Type == JTokenType.String ? level.Value<string>() : null;
            if (name == "FullAccess" || name == "FullAccessIncludingFailsafe")
                throw new BridgeException("ProtectionDowngradeRefused", "protectionLevel " + name + " removes CPU access protection; only " + string.Join(", ", ProtectionLevels) + " are admitted.");
            if (Array.IndexOf(ProtectionLevels, name) < 0)
                throw new BridgeException("InvalidRequest", "protectionLevel must be one of " + string.Join(", ", ProtectionLevels) + ".");
            if (!IsAccessLevelMode(requested ?? currentConfiguration))
                throw new BridgeException("InvalidRequest", "protectionLevel applies only under an access-level mode of PlcAccessControlConfiguration: " + string.Join(", ", EnabledAccessControl.Where(IsAccessLevelMode)) + ".");
            if (payload["credential"] == null)
                throw new BridgeException("CredentialInputInvalid", "protectionLevel needs credential, a protected reference to the full-access password.");
        }

        // V21 declares CycleMinimumCycleTime only while CycleEnableMinimumCycleTime is true (observed 29 October 2026).
        internal const string MinimumCycleFlag = "CycleEnableMinimumCycleTime", MinimumCycleTime = "CycleMinimumCycleTime";

        // The parameters after the request; a disabled minimum cycle time has no value.
        internal static JObject CpuParametersAfter(JObject current, JObject requested)
        {
            var effective = (JObject)current.DeepClone();
            foreach (var property in requested.Properties()) effective[property.Name] = property.Value.DeepClone();
            if (effective[MinimumCycleFlag]?.Type == JTokenType.Boolean && !effective.Value<bool>(MinimumCycleFlag)) effective.Remove(MinimumCycleTime);
            return effective;
        }

        // Compares the native-normalized request with the CPU's current declared values (including the minimum cycle flag);
        // Siemens validates ranges during the write and compile.
        internal static void RequireCpuParametersChanged(JObject current, JObject normalized)
        {
            var flag = normalized[MinimumCycleFlag] ?? current[MinimumCycleFlag];
            bool enabled = flag?.Type == JTokenType.Boolean && flag.Value<bool>();
            if (normalized[MinimumCycleTime] != null && flag != null && !enabled)
                throw new BridgeException("InvalidRequest", MinimumCycleTime + " requires " + MinimumCycleFlag + " to be enabled.");
            if (enabled && current.Value<bool?>(MinimumCycleFlag) == false && normalized[MinimumCycleTime] == null)
                throw new BridgeException("InvalidRequest", "Enabling " + MinimumCycleFlag + " requires an explicit " + MinimumCycleTime + ".");
            if (JToken.DeepEquals(CpuParametersAfter(current, normalized), CpuParametersAfter(current, new JObject())))
                throw new BridgeException("InvalidRequest", "The requested CPU parameters are unchanged.");
        }

        // Newtonsoft's implicit string conversion keeps a String token for a
        // null native string, although its JSON text is null. Capture the actual
        // JSON value explicitly; preservation equality itself remains strict.
        internal static JValue MetadataString(string value) => value == null ? JValue.CreateNull() : new JValue(value);

        internal static void RequirePreserved(string kind, JObject payload, JArray before, JArray after)
        {
            RequireIdentities(before); RequireIdentities(after);
            if (payload == null) Fail("Hardware preservation payload is absent.");
            var expected = (JArray)before.DeepClone();
            string path = payload.Value<string>("hardwarePath");
            // hardware_port_connect with items (a cabling list): every item's two ports, with the paths recorded at preparation.
            bool linkItems = kind == "hardware_port_connect" && ChangeBatchRules.HasItems(payload);
            var selected = kind == "cax_import" || kind == "safety_fparameter_set" || kind == DeviceCopyRules.Kind || kind == DriveTechnologyCopyRules.Kind || kind == DeviceGenerationRules.Kind || kind == DriveReplaceRules.Kind || linkItems ? null : TargetRow(expected, path);
            if (kind == "cax_import")
            {
                // Siemens keeps every name-conflicting device for MoveToParkingLot and RetainTiaDevice, so existing rows
                // stay exact and only new rows may appear. OverwriteTiaDevice replaces devices as the AML file dictates;
                // no expected manifest exists for it, so its difference is only recorded for review.
                if (payload.Value<string>("importOption") == "OverwriteTiaDevice") return;
                var known = new HashSet<string>(before.Select(row => row.Value<string>("path")), StringComparer.Ordinal);
                foreach (var row in after.Where(row => !known.Contains(row.Value<string>("path")))) expected.Add(row.DeepClone());
            }
            // hardware_copy_device: every row stays except the deleted devices' rows; the copies' rows are new (DeviceCopyRules).
            else if (kind == DeviceCopyRules.Kind || kind == DriveTechnologyCopyRules.Kind) DeviceCopyRules.ExpectCopied(payload, before, after, expected);
            // device_generation_change: the selected device's rows are compared by its own readback (DeviceGenerationRules.Compare); every other row stays.
            else if (kind == DeviceGenerationRules.Kind) DeviceGenerationRules.ExpectChanged(payload, before, after, expected);
            // drive_replace_from_reference: the targets' subtrees are recreated; every other row and every target port link stays (DriveReplaceRules).
            else if (kind == DriveReplaceRules.Kind) DriveReplaceRules.ExpectReplaced(payload, before, after, expected);
            else if (kind == "hardware_plug") ExpectPlugged(payload, before, after, expected, path);
            else if (kind == "hardware_move") selected["positionNumber"] = payload["positionNumber"].DeepClone();
            else if (kind == "hardware_channel_attributes") ExpectChannelAttributes(payload, after, selected, path);
            else if (kind == "safety_fparameter_set")
            {
                foreach (var row in ((JArray)payload["parameters"]).OfType<JObject>())
                    TargetRow(expected, row.Value<string>("hardwarePath"))["attributes"][row.Value<string>("name")] = row["value"].DeepClone();
            }
            else if (kind == "hardware_cpu_memory_bytes")
            {
                var memory = CpuMemoryBytesAfter(new JObject(((JObject)selected["attributes"]).Properties().Where(p => Array.IndexOf(CpuMemoryByteAttributes, p.Name) >= 0)), (JObject)payload["attributes"]);
                foreach (string name in CpuMemoryByteAttributes) ((JObject)selected["attributes"]).Remove(name);
                foreach (var property in memory.Properties()) selected["attributes"][property.Name] = property.Value.DeepClone();
            }
            else if (kind == "hardware_cpu_parameters")
            {
                var attributes = (JObject)selected["attributes"];
                var parameters = CpuParametersAfter(new JObject(attributes.Properties().Where(p => Array.IndexOf(CpuParameterAttributes, p.Name) >= 0)), (JObject)payload["attributes"]);
                foreach (string name in CpuParameterAttributes) attributes.Remove(name);
                foreach (var property in parameters.Properties()) attributes[property.Name] = property.Value.DeepClone();
            }
            else if (kind == "hardware_address_set")
            {
                var address = ((JArray)selected["addresses"]).OfType<JObject>().Single(row => row.Value<string>("ioType") == payload.Value<string>("ioType") && row.Value<int>("startAddress") == payload.Value<int>("oldStartAddress"));
                address["startAddress"] = payload["startAddress"].DeepClone();
            }
            else if (kind == "network_io_assign") ExpectNetworkIoAssign(payload, before, after, expected, selected, path);
            else if (kind == "network_configure") ExpectNetworkConfigured(payload, after, selected, path);
            else if (linkItems)
            {
                if (!(payload["items"] is JArray items) || items.Count == 0) Fail("A cabling list without items cannot prove its links.");
                foreach (var item in ((JArray)payload["items"]).Select(item => item as JObject ?? throw new BridgeException("MutationVerificationFailed", "A cabling list item is not an object.")))
                {
                    string port = item.Value<string>("hardwarePath");
                    ExpectPortLink(kind, item, expected, TargetRow(expected, port), port);
                }
            }
            else if (kind == "hardware_port_connect" || kind == "hardware_port_disconnect") ExpectPortLink(kind, payload, expected, selected, path);
            else if (kind == "hardware_replace") ExpectReplaced(payload, before, after, expected, selected, path);
            else if (kind == "hardware_transfer_area_create" || kind == "hardware_transfer_area_delete") ExpectTransferArea(kind, payload, after, selected, path);
            else if (kind == "network_mrp_set") ExpectMrp(payload, after, expected, selected, path);
            else if (kind == "hardware_shared_device_access") ExpectSharedDeviceAccess(payload, after, expected, selected, path);
            else Fail("Unknown hardware preservation policy.");
            JArray Sorted(JArray rows) => new JArray(rows.Cast<JObject>().OrderBy(row => row.Value<string>("path"), StringComparer.Ordinal));
            if (!JToken.DeepEquals(Sorted(expected), Sorted(after))) Fail("An unrelated configured hardware, channel, address or network field changed; restore the checkpoint before further edits.");
        }

        private static JObject TargetRow(JArray rows, string target) => rows.Cast<JObject>().SingleOrDefault(row => row.Value<string>("path") == target)
            ?? throw new BridgeException("MutationVerificationFailed", "The exact selected hardware path is absent from the preservation manifest.");

        private static void ExpectPlugged(JObject payload, JArray before, JArray after, JArray expected, string path)
        {
            // Logical DeviceItems can be siblings of their physical rack.
            // Native Container identity, not string ancestry, proves placement.
            var modules = after.OfType<JObject>().Where(row => row.Value<string>("name") == payload.Value<string>("name") && row.Value<string>("containerPath") == path &&
                !before.OfType<JObject>().Any(old => old.Value<string>("path") == row.Value<string>("path"))).ToArray();
            if (modules.Length != 1) Fail("Exactly one new module must occupy the reviewed native container.");
            string createdPath = modules[0].Value<string>("path");
            var created = after.OfType<JObject>().Where(row => row.Value<string>("path") == createdPath || row.Value<string>("path").StartsWith(createdPath + "/", StringComparison.Ordinal)).ToArray();
            if (created.Length == 0) Fail("The requested module is absent after plugging.");
            var module = modules[0];
            if (module.Value<int>("positionNumber") != payload.Value<int>("positionNumber") || module.Value<string>("typeIdentifier") != payload.Value<string>("typeIdentifier")) Fail("The created module differs from its reviewed catalog identifier or slot.");
            foreach (var row in created) expected.Add(row.DeepClone());
        }

        private static void ExpectChannelAttributes(JObject payload, JArray after, JObject selected, string path)
        {
            var channel = ((JArray)selected["channels"]).OfType<JObject>().Single(row => row.Value<int>("number") == payload.Value<int>("channelNumber") && row.Value<string>("type") == payload.Value<string>("channelType") && row.Value<string>("ioType") == payload.Value<string>("channelIoType"));
            foreach (var property in ((JObject)payload["attributes"]).Properties()) channel["attributes"][property.Name] = property.Value.DeepClone();
            // V21 undeclares a channel's hardware interrupt OB link while its rising-edge interrupt is off.
            var flag = payload["attributes"]["HardwareInterruptRisingEdgeActive"];
            if (flag != null && (flag.Type == JTokenType.Boolean ? !flag.Value<bool>() : flag.ToString() == "Deactivated")) ((JObject)channel["attributes"]).Remove("HardwareInterruptRisingEdgeInterrupt");
            // TIA applies a technology module's OperatingMode to all its channels and resizes that item's own address ranges in place.
            if (payload["attributes"]["OperatingMode"] != null)
            {
                foreach (var peer in ((JArray)selected["channels"]).OfType<JObject>().Where(row => row["attributes"]?["OperatingMode"] != null))
                    peer["attributes"]["OperatingMode"] = payload["attributes"]["OperatingMode"].DeepClone();
                var addresses = (JArray)selected["addresses"]; var observed = TargetRow(after, path)["addresses"] as JArray;
                if (observed?.Count == addresses.Count)
                    for (int index = 0; index < addresses.Count; index++) addresses[index]["lengthBits"] = observed[index]?["lengthBits"]?.DeepClone();
            }
        }

        private static void ExpectNetworkIoAssign(JObject payload, JArray before, JArray after, JArray expected, JObject selected, string path)
        {
            int connectorIndex = payload.Value<int>("connectorIndex");
            string station = path.Substring(0, path.IndexOf("/items/", StringComparison.Ordinal));
            bool disconnect = payload.Value<bool?>("disconnect") == true, shared = payload.Value<bool?>("sharedDevice") == true;
            // A shared device keeps the selected interface's other connectors assigned to other controllers, whose PLCs may own station addresses.
            var peers = new HashSet<string>((payload["sharedAddressControllerOwnerPaths"] as JArray ?? new JArray()).Select(owner => owner.Value<string>()), StringComparer.Ordinal);
            if (shared == (peers.Count == 0)) Fail("A shared-device assignment, and only one, names the PLCs of the interface's other assigned connectors.");
            var ownersBefore = new HashSet<string>(peers, StringComparer.Ordinal) { payload.Value<string>("addressControllerOwnerPath") };
            var ownersAfter = disconnect ? peers : ownersBefore;
            var sharedItems = (payload["sharedSubmodules"] as JArray ?? new JArray()).Select(item => item.Value<string>()).ToArray();
            foreach (var planned in RemoteIoCompanionContract.ExpectedRows(payload)) expected.Add(planned.DeepClone());
            int sharing = 0;
            foreach (var row in expected.OfType<JObject>().Where(row => row.Value<string>("path").StartsWith(station + "/items/", StringComparison.Ordinal)))
                foreach (var peer in (row["network"]?["connectors"] as JArray ?? new JArray()).OfType<JObject>())
                    if ((row.Value<string>("path") != path || peer.Value<int>("index") != connectorIndex) && peer["system"]?.Value<string>("state") == "assigned")
                    {
                        if (!shared || row.Value<string>("path") != path) Fail("Another remote-station interface/connector is assigned; its address ownership must not be rewritten.");
                        sharing++;
                    }
            if (shared && sharing == 0) Fail("A shared-device assignment needs another assigned connector of the selected interface.");
            var observed = TargetRow(after, path);
            var connector = (JObject)selected["network"]["connectors"][connectorIndex];
            var actual = (JObject)observed["network"]["connectors"][connectorIndex]["system"];
            if (disconnect)
            {
                if (actual.Value<string>("state") != "notAssigned") Fail("The selected connector remains assigned.");
            }
            else
            {
                string controllerPath = payload.Value<string>("controllerHardwarePath");
                int controllerIndex = payload.Value<int>("controllerIndex");
                var owner = TargetRow(expected, controllerPath);
                var current = (JObject)owner["network"]["controllers"][controllerIndex]["system"];
                if (current.Value<string>("state") == "notAssigned")
                {
                    current = (JObject)TargetRow(after, controllerPath)["network"]["controllers"][controllerIndex]["system"];
                    if (current.Value<string>("name") != payload.Value<string>("createIoSystemName") || current.Value<string>("ownerHardwarePath") != controllerPath || current.Value<int>("controllerIndex") != controllerIndex || current.Value<string>("state") != "assigned") Fail("Created I/O system differs from the reviewed controller/name.");
                    owner["network"]["controllers"][controllerIndex]["system"] = current.DeepClone();
                }
                if (!JToken.DeepEquals(current, actual)) Fail("Connector does not reference the exact selected controller's I/O system.");
            }
            connector["system"] = actual.DeepClone();
            // Native address ownership follows the assigned controller. It is the only allowed address change, and only on this
            // remote station; a sharedDevice connection moves only its sharedSubmodules subtrees to the selected PLC, and a sharedDevice
            // disconnect moves the leaving PLC's (its sharedSubmodules) to the remaining PLC: the only one, or remainingOwnerPath.
            bool moving = shared && (!disconnect || sharedItems.Length != 0);
            if (shared && !disconnect && sharedItems.Length == 0) Fail("A sharedDevice connection names its sharedSubmodules.");
            string remaining = payload.Value<string>("remainingOwnerPath");
            if (remaining != null && !(moving && disconnect && peers.Contains(remaining))) Fail("remainingOwnerPath names a remaining PLC of a shared disconnect that gives away sharedSubmodules.");
            if (moving && disconnect && remaining == null && peers.Count != 1) Fail("A shared disconnect with several remaining PLCs names the one that takes its sharedSubmodules (remainingOwnerPath).");
            string selectedOwner = moving && disconnect ? remaining ?? peers.Single() : payload.Value<string>("addressControllerOwnerPath");
            var moved = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in expected.OfType<JObject>().Where(row => row.Value<string>("path").StartsWith(station + "/items/", StringComparison.Ordinal) &&
                before.OfType<JObject>().Any(original => original.Value<string>("path") == row.Value<string>("path"))))
            {
                var actualRow = TargetRow(after, row.Value<string>("path"));
                var addresses = (JArray)row["addresses"]; var seen = actualRow["addresses"] as JArray;
                if (seen?.Count != addresses.Count) Fail("A remote-station item's address ranges changed in number.");
                string named = moving ? sharedItems.FirstOrDefault(item => InTree(row, item)) : null;
                for (int i = 0; i < addresses.Count; i++)
                {
                    var previousOwners = (JArray)addresses[i]["owners"];
                    if (previousOwners.Count > 1 || previousOwners.Any(owner => !ownersBefore.Contains(owner.Value<string>()))) Fail("Prechange remote-station address ownership is shared, foreign or unresolved.");
                    var owners = (JArray)seen[i]["owners"];
                    if (moving)
                    {
                        // Rows outside the sharedSubmodules subtrees and diagnostic (zero-length) addresses stay exact.
                        if (named == null || addresses[i].Value<long>("lengthBits") == 0) continue;
                        if (owners.Count != 1 || owners[0].Value<string>() != selectedOwner || !JToken.DeepEquals(addresses[i]["ioType"], seen[i]["ioType"]) || !JToken.DeepEquals(addresses[i]["lengthBits"], seen[i]["lengthBits"]))
                            Fail("A shared submodule's I/O address must end owned by exactly the selected PLC, with its I/O type and length.");
                        if (!JToken.DeepEquals(previousOwners, owners)) moved.Add(named);
                        // It takes a start address in that PLC's address space (discovery hw4).
                        addresses[i] = seen[i].DeepClone();
                        continue;
                    }
                    if (owners.Count > 1 || owners.Any(owner => !ownersAfter.Contains(owner.Value<string>()))) Fail("Address ownership became shared or differs from the selected PLC address controller.");
                    // An unaddressed range (start -1, no owner; an I-device GSD's transfer areas) takes a start in the assigned PLC's address space.
                    if (!disconnect && previousOwners.Count == 0 && addresses[i].Value<long?>("startAddress") == -1 && owners.Count == 1 && owners[0].Value<string>() == selectedOwner &&
                        JToken.DeepEquals(addresses[i]["ioType"], seen[i]["ioType"]) && JToken.DeepEquals(addresses[i]["lengthBits"], seen[i]["lengthBits"]))
                        addresses[i]["startAddress"] = seen[i]["startAddress"].DeepClone();
                    addresses[i]["owners"] = owners.DeepClone();
                }
                // A named item takes the selected PLC as its assignment target; its subitems keep theirs or follow it.
                var was = row["attributes"]?["SharedDeviceAssignmentTarget"]; var becomes = actualRow["attributes"]?["SharedDeviceAssignmentTarget"];
                bool takes = named != null && was != null && becomes?.Type == JTokenType.String && becomes.Value<string>() == selectedOwner;
                if (takes) row["attributes"]["SharedDeviceAssignmentTarget"] = becomes.DeepClone();
                if (row.Value<string>("path") == named && (!takes || JToken.DeepEquals(was, becomes))) Fail("A sharedSubmodules item does not move its assignment target to the selected PLC: " + named);
            }
            foreach (string item in moving ? sharedItems : Array.Empty<string>())
                if (!moved.Contains(item)) Fail("A sharedSubmodules item moves no I/O address to the selected PLC: " + item);
        }

        private static void ExpectNetworkConfigured(JObject payload, JArray after, JObject selected, string path)
        {
            // Only the selected node's requested attributes and subnet may change; a change TIA couples to them refuses.
            string nodeName = payload.Value<string>("nodeName"), subnet = payload.Value<string>("subnetName");
            JObject Node(JObject row)
            {
                var nodes = (row["network"]?["nodes"] as JArray ?? new JArray()).OfType<JObject>().Where(node => nodeName == null || node.Value<string>("name") == nodeName).Take(2).ToArray();
                return nodes.Length == 1 ? nodes[0] : throw new BridgeException("MutationVerificationFailed", "The selected network node is not exactly one manifest node.");
            }
            var node = Node(selected); var observed = Node(TargetRow(after, path));
            foreach (var property in (payload["attributes"] as JObject ?? new JObject()).Properties()) node["attributes"][property.Name] = property.Value.DeepClone();
            if (subnet != null || payload.Value<bool?>("disconnect") == true)
            {
                // Apply connects to an existing subnet by case-insensitive name; disconnect leaves none.
                if (!string.Equals(observed.Value<string>("subnet"), subnet, StringComparison.OrdinalIgnoreCase)) Fail("The selected node's subnet differs from the request.");
                node["subnet"] = observed["subnet"]?.DeepClone();
            }
        }

        private static void ExpectPortLink(string kind, JObject payload, JArray expected, JObject selected, string path)
        {
            bool connect = kind == "hardware_port_connect";
            string partnerPath = payload.Value<string>("partnerHardwarePath");
            if (partnerPath == path) Fail("A port cannot be linked to itself.");
            void Link(JObject row, string other)
            {
                var links = (row["port"] as JObject)?["connectedPorts"] as JArray ?? throw new BridgeException("MutationVerificationFailed", "A selected port has no captured interconnection list.");
                var paths = links.Select(link => link.Value<string>()).ToList();
                if (paths.Contains(other) == connect) Fail(connect ? "The ports were already connected." : "The ports were not connected.");
                if (connect) paths.Add(other); else paths.Remove(other);
                row["port"]["connectedPorts"] = new JArray(paths.OrderBy(value => value, StringComparer.Ordinal));
            }
            Link(selected, partnerPath);
            Link(TargetRow(expected, partnerPath), path);
        }

        private static void ExpectReplaced(JObject payload, JArray before, JArray after, JArray expected, JObject selected, string path)
        {
            var observed = TargetRow(after, path);
            if (selected.Value<string>("typeIdentifier") == payload.Value<string>("typeIdentifier") || observed.Value<string>("typeIdentifier") != payload.Value<string>("typeIdentifier") ||
                observed.Value<string>("name") != selected.Value<string>("name") || !JToken.DeepEquals(observed["positionNumber"], selected["positionNumber"]) || !JToken.DeepEquals(observed["containerPath"], selected["containerPath"]))
                Fail("The replaced item differs from its reviewed type identifier, or its name, slot or container changed.");
            if (payload.Value<bool?>("acceptLoss") != true)
            {
                var lost = ReplaceLosses(ReplaceInventory(before, path), ReplaceInventory(after, path), payload.Value<bool?>("acceptAddressChange") == true);
                if (lost.Count != 0) Fail("The replacement lost configured addresses or child items; restore the checkpoint, or prepare again with acceptLoss: true. Lost: " + lost.ToString(Newtonsoft.Json.Formatting.None));
            }
            // The new type may bring its own channels, attributes and children; everything outside the subtree stays exact.
            foreach (var row in expected.Where(row => InTree(row, path)).ToArray()) row.Remove();
            foreach (var row in after.Where(row => InTree(row, path))) expected.Add(row.DeepClone());
        }

        private static void ExpectTransferArea(string kind, JObject payload, JArray after, JObject selected, string path)
        {
            // Only the named area of the selected interface may appear or disappear; its other areas stay exact.
            bool create = kind == "hardware_transfer_area_create";
            string name = payload.Value<string>("name");
            JArray Areas(JObject row) => row["network"]?["transferAreas"] as JArray ?? throw new BridgeException("MutationVerificationFailed", "The selected interface has no captured transfer-area list.");
            JArray Others(JArray areas) => new JArray(areas.Where(area => area.Value<string>("name") != name).Select(area => area.DeepClone()));
            var old = Areas(selected); var now = Areas(TargetRow(after, path));
            if (old.Count(area => area.Value<string>("name") == name) != (create ? 0 : 1) || now.Count(area => area.Value<string>("name") == name) != (create ? 1 : 0) || !JToken.DeepEquals(Others(old), Others(now)))
                Fail("The selected interface's transfer areas differ from exactly one " + (create ? "created" : "deleted") + " area named " + name + ".");
            selected["network"]["transferAreas"] = now.DeepClone();
        }

        private static void ExpectMrp(JObject payload, JArray after, JArray expected, JObject selected, string path)
        {
            // Only the selected interface's one MRP instance may take the requested role and domain; its name and ring ports stay.
            JObject Instance(JObject row) => (row["mrp"] as JArray)?.Count == 1 ? (JObject)row["mrp"][0] : throw new BridgeException("MutationVerificationFailed", "The selected interface has no single captured MRP instance.");
            var old = Instance(selected); var now = Instance(TargetRow(after, path));
            if (now.Value<string>("role") != payload.Value<string>("role") || now.Value<string>("domain") != (payload.Value<string>("domainName") ?? old.Value<string>("domain")) ||
                now.Value<string>("name") != old.Value<string>("name") || !JToken.DeepEquals(now["ringPorts"], old["ringPorts"]))
                Fail("The selected interface's MRP instance differs from the requested role and domain, or its name or ring ports changed.");
            selected["mrp"][0] = now.DeepClone();
            // Only createDomain adds a domain name, to every interface row of the selected interface's subnet.
            if (payload.Value<bool?>("createDomain") == true)
            {
                string subnet = selected["mrpDomains"]?.Value<string>("subnet") ?? throw new BridgeException("MutationVerificationFailed", "The selected interface has no captured subnet MRP domains.");
                foreach (var row in expected.OfType<JObject>().Where(row => row["mrpDomains"]?.Value<string>("subnet") == subnet))
                {
                    var names = row["mrpDomains"]["domains"].Values<string>().ToList();
                    if (names.Contains(payload.Value<string>("domainName"))) Fail("The created MRP domain already existed.");
                    row["mrpDomains"]["domains"] = new JArray(names.Concat(new[] { payload.Value<string>("domainName") }).OrderBy(name => name, StringComparer.Ordinal));
                }
            }
        }

        private static void ExpectSharedDeviceAccess(JObject payload, JArray after, JArray expected, JObject selected, string path)
        {
            // The module takes the requested access; its subitems may follow it. Address ranges stay; each may lose or change its one
            // owner among the PLCs whose I/O systems the station's connectors join.
            string access = payload.Value<string>("accessType");
            var controllers = new HashSet<string>((payload["addressControllerOwnerPaths"] as JArray ?? new JArray()).Select(owner => owner.Value<string>()), StringComparer.Ordinal);
            if (TargetRow(after, path)["attributes"]?.Value<string>("SharedDeviceAccessType") != access) Fail("The selected item does not read back the requested SharedDeviceAccessType.");
            if (access == "PLC" && TargetRow(after, path)["attributes"]?.Value<string>("SharedDeviceAssignmentTarget") != payload.Value<string>("assignmentTargetPath")) Fail("The selected item does not read back the requested assignment target.");
            // A direct PLC-to-PLC move is not covered (its start addresses would move unreviewed); prepare refuses it as well.
            if (access == "PLC" && selected["attributes"]?.Value<string>("SharedDeviceAccessType") == "PLC") Fail("A module moves between two PLCs of the station only through OutsideOfProject.");
            // externalIoControllers sets the station interface's NumberOfExternalIoControllers in the same change.
            if (payload["externalIoControllers"] != null)
            {
                var attributes = TargetRow(expected, payload.Value<string>("ioDeviceInterfacePath"))["attributes"] as JObject ?? throw new BridgeException("MutationVerificationFailed", "The IO-device interface has no captured attributes.");
                attributes["NumberOfExternalIoControllers"] = payload["externalIoControllers"].DeepClone();
            }
            foreach (var row in expected.OfType<JObject>().Where(row => InTree(row, path)))
            {
                var now = TargetRow(after, row.Value<string>("path"));
                string was = row["attributes"]?.Value<string>("SharedDeviceAccessType"), becomes = now["attributes"]?.Value<string>("SharedDeviceAccessType");
                if (becomes != was && becomes != access) Fail("A subitem took a SharedDeviceAccessType other than the requested one.");
                if (becomes != null) row["attributes"]["SharedDeviceAccessType"] = becomes;
                // The writable inputs V21 derives the access from may follow in the subtree, only to the values the requested access gives.
                foreach (string name in new[] { "SharedDeviceAccessConfigured", "SharedDeviceAssignmentTarget" })
                {
                    JToken old = row["attributes"]?[name], value = now["attributes"]?[name];
                    JToken wanted = name == "SharedDeviceAccessConfigured" ? new JValue(access == "PLC") : access == "PLC" ? new JValue(payload.Value<string>("assignmentTargetPath")) : JValue.CreateNull();
                    if (old == null && value == null) continue;
                    if (value == null || !JToken.DeepEquals(value, old) && !JToken.DeepEquals(value, wanted)) Fail("A subitem's " + name + " differs from both its value before and the one the requested access gives.");
                    row["attributes"][name] = value.DeepClone();
                }
                var addresses = (JArray)row["addresses"]; var observed = now["addresses"] as JArray ?? new JArray();
                // OutsideOfProject releases the subtree's addresses from this project; PLC gives them back, owned by the target (discovery hw4).
                if (observed.Count != addresses.Count)
                {
                    bool released = access == "OutsideOfProject" && observed.Count == 0;
                    bool restored = access == "PLC" && addresses.Count == 0 && observed.All(address => (address["owners"] as JArray)?.Count == 1 && address["owners"][0].Value<string>() == payload.Value<string>("assignmentTargetPath"));
                    if (!released && !restored) Fail("The selected subtree's address ranges changed.");
                    row["addresses"] = observed.DeepClone();
                    continue;
                }
                for (int i = 0; i < addresses.Count; i++)
                {
                    var owners = observed[i]["owners"] as JArray ?? new JArray();
                    if (!AddressFields.All(key => JToken.DeepEquals(addresses[i][key], observed[i][key])) || owners.Count > 1 || owners.Any(owner => !controllers.Contains(owner.Value<string>())))
                        Fail("A subtree address range changed, or its owner is not one PLC of the station's I/O systems.");
                    addresses[i]["owners"] = owners.DeepClone();
                }
            }
        }

        // An address survives when the subtree still has its ioType and start with at least its length and the same owners;
        // with addressChange, when the address map pairs it with an address of the same item, ioType and owners.
        private static JArray ReplaceLosses(JObject before, JObject after, bool addressChange)
        {
            var lost = new JArray();
            if (addressChange)
                foreach (var row in ReplaceAddressMap(before, after).OfType<JObject>().Where(row => row["before"].Type != JTokenType.Null &&
                    (row["after"].Type == JTokenType.Null || !JToken.DeepEquals(row["before"]["owners"], row["after"]["owners"]))))
                    lost.Add(new JObject { ["address"] = row });
            else
                foreach (var address in before["addresses"].OfType<JObject>())
                    if (!after["addresses"].OfType<JObject>().Any(row => row.Value<string>("ioType") == address.Value<string>("ioType") && row.Value<long>("startAddress") == address.Value<long>("startAddress") &&
                        row.Value<long>("lengthBits") >= address.Value<long>("lengthBits") && JToken.DeepEquals(row["owners"], address["owners"])))
                        lost.Add(new JObject { ["address"] = address.DeepClone() });
            var kept = new HashSet<string>(after["children"].Select(child => child.Value<string>()), StringComparer.Ordinal);
            foreach (var child in before["children"]) if (!kept.Contains(child.Value<string>())) lost.Add(new JObject { ["child"] = child.DeepClone() });
            return lost;
        }

        // Pairs each address of a replaced subtree (ReplaceInventory form) with the new type's address at the same item and ioType,
        // in start order; an unpaired side is null. changed marks a moved, resized, added or removed range.
        internal static JArray ReplaceAddressMap(JObject before, JObject after)
        {
            string Key(JToken address) => address.Value<string>("hardwarePath") + "\n" + address.Value<string>("ioType");
            JToken Range(JToken address) => address == null ? JValue.CreateNull() : new JObject { ["startAddress"] = address["startAddress"].DeepClone(), ["lengthBits"] = address["lengthBits"].DeepClone(), ["owners"] = address["owners"].DeepClone() };
            var map = new JArray();
            foreach (string key in before["addresses"].Concat(after["addresses"]).Select(Key).Distinct().OrderBy(key => key, StringComparer.Ordinal))
            {
                var old = before["addresses"].Where(address => Key(address) == key).OrderBy(address => address.Value<long>("startAddress")).ToArray();
                var now = after["addresses"].Where(address => Key(address) == key).OrderBy(address => address.Value<long>("startAddress")).ToArray();
                for (int i = 0; i < Math.Max(old.Length, now.Length); i++)
                {
                    var was = i < old.Length ? old[i] : null; var becomes = i < now.Length ? now[i] : null;
                    map.Add(new JObject { ["hardwarePath"] = (was ?? becomes)["hardwarePath"].DeepClone(), ["ioType"] = (was ?? becomes)["ioType"].DeepClone(), ["before"] = Range(was), ["after"] = Range(becomes),
                        ["changed"] = was == null || becomes == null || was.Value<long>("startAddress") != becomes.Value<long>("startAddress") || was.Value<long>("lengthBits") != becomes.Value<long>("lengthBits") });
                }
            }
            return map;
        }

        // The referenced tags (path, hardwarePath, ioType, startAddress of their range before) whose range the map shows moved, resized
        // or removed, each with that range's new form (null when removed).
        internal static JArray ChangedReferencedTags(JArray referenced, JArray map)
        {
            var changed = new JArray();
            foreach (var tag in referenced.OfType<JObject>())
            {
                var row = map.OfType<JObject>().FirstOrDefault(entry => entry["before"].Type != JTokenType.Null && entry.Value<string>("hardwarePath") == tag.Value<string>("hardwarePath") &&
                    entry.Value<string>("ioType") == tag.Value<string>("ioType") && entry["before"].Value<long>("startAddress") == tag.Value<long>("startAddress"));
                if (row == null || !row.Value<bool>("changed")) continue;
                var copy = (JObject)tag.DeepClone(); copy["rangeAfter"] = row["after"].DeepClone(); changed.Add(copy);
            }
            return changed;
        }

        // An address-changing replacement needs acknowledgedTags naming exactly the tag paths on the module's addresses.
        internal static bool TagsAcknowledged(JArray referenced, JToken acknowledged)
        {
            if (acknowledged != null && !(acknowledged is JArray list && list.All(tag => tag.Type == JTokenType.String)))
                throw new BridgeException("InvalidRequest", "acknowledgedTags must be an array of exact tag paths.");
            var given = ((JArray)acknowledged ?? new JArray()).Values<string>().OrderBy(tag => tag, StringComparer.Ordinal);
            return referenced.Select(tag => tag.Value<string>("path")).OrderBy(tag => tag, StringComparer.Ordinal).SequenceEqual(given, StringComparer.Ordinal);
        }

        // A module capability profile (contracts/hardware-catalog-profiles.v1.json) declares every item of the module's subtree with
        // each attribute's native access mode. When the nearest profiled item at or above the written one has a profile, the write must
        // be declared writable on the row at its relative path. channel: null for the item's own attributes, else {type, ioType, number}.
        internal static void RequireProfileWritable(JObject profile, string relativePath, JObject channel, IEnumerable<string> names)
        {
            if (profile == null) return;
            var item = (profile["items"] as JArray ?? new JArray()).OfType<JObject>().SingleOrDefault(row => row.Value<string>("relativePath") == relativePath);
            var scope = channel == null ? item : (item?["channels"] as JArray ?? new JArray()).OfType<JObject>().SingleOrDefault(row => row.Value<string>("type") == channel.Value<string>("type") &&
                row.Value<string>("ioType") == channel.Value<string>("ioType") && row.Value<int>("number") == channel.Value<int>("number"));
            foreach (string name in names)
            {
                var declared = (scope?["attributes"] as JArray ?? new JArray()).OfType<JObject>().Where(row => row.Value<string>("name") == name).ToArray();
                if (declared.Length != 1 || (declared[0].Value<string>("accessMode") ?? "").IndexOf("Write", StringComparison.Ordinal) < 0)
                    throw new BridgeException("AttributeNotWritable", "The capability profile of " + profile.Value<string>("typeIdentifier") + " does not declare " + name + " writable on " +
                        (relativePath == "" ? "the module" : relativePath) + (channel == null ? "" : ", this channel") + ".");
            }
        }

        // A profile row's path below its module: item segments joined as in hardware paths, with {module} for a segment equal to the
        // module's own name (TIA names a built-in submodule after its module), so a profile serves every instance name.
        internal static string ProfilePath(IEnumerable<string> segments, string moduleSegment) =>
            string.Join("/", segments.Select(segment => "items/" + (segment == moduleSegment ? "{module}" : segment)));

        // The profile row for an item path. TIA names built-in items in the UI language ("PROFINET interface_1",
        // "PROFINET-Schnittstelle_1") and the bundled profiles were captured on one language, so when no row has the exact path,
        // a row matches structurally: the same depth, each built-in segment by its row's isBuiltIn and positionNumber and every other
        // segment by name. Exactly one such row is used; otherwise the exact path is returned, which then names no row.
        // chain: positionNumber and isBuiltIn of each segment of relativePath, in order.
        internal static string ProfileRowPath(JObject profile, string relativePath, IList<(int Position, bool BuiltIn)> chain)
        {
            var rows = (profile?["items"] as JArray ?? new JArray()).OfType<JObject>().Where(row => row.Value<string>("relativePath") != null)
                .ToDictionary(row => row.Value<string>("relativePath"), StringComparer.Ordinal);
            if (relativePath == null || rows.ContainsKey(relativePath) || chain == null) return relativePath;
            string[] wanted = relativePath.Length == 0 ? Array.Empty<string>() : relativePath.Split('/');
            if (wanted.Length != chain.Count * 2 || !chain.Any(segment => segment.BuiltIn)) return relativePath;
            var matches = rows.Keys.Where(path =>
            {
                string[] parts = path.Split('/');
                if (parts.Length != wanted.Length) return false;
                for (int i = 0; i < chain.Count; i++)
                {
                    if (parts[2 * i] != "items" || wanted[2 * i] != "items") return false;
                    if (!chain[i].BuiltIn) { if (parts[2 * i + 1] != wanted[2 * i + 1]) return false; continue; }
                    if (!rows.TryGetValue(string.Join("/", parts.Take(2 * i + 2)), out var ancestor)) return false;
                    if (ancestor.Value<bool?>("isBuiltIn") != true || ancestor.Value<int?>("positionNumber") != chain[i].Position) return false;
                }
                return true;
            }).ToArray();
            return matches.Length == 1 ? matches[0] : relativePath;
        }

        internal const string ProfileContract = "contracts/hardware-catalog-profiles.v1.json";
        private static readonly Lazy<Dictionary<string, JObject>> BundledProfiles = new Lazy<Dictionary<string, JObject>>(() =>
        {
            using (var stream = typeof(HardwareEngineeringRules).Assembly.GetManifestResourceStream("TiaMcp.HardwareCatalogProfiles.v1.json") ?? throw new InvalidOperationException("The bundled hardware catalog profiles are missing."))
            using (var reader = new System.IO.StreamReader(stream)) return ParseProfiles(reader.ReadToEnd());
        });

        // An OrderNumber: identifier names its firmware; System: and GSD: identifiers do not, so their profiles are told apart by
        // firmwareVersion, which must equal the item's FirmwareVersion attribute.
        internal static string ProfileKey(string typeIdentifier, string firmwareVersion) =>
            typeIdentifier == null ? null : typeIdentifier.StartsWith("OrderNumber:", StringComparison.Ordinal) ? typeIdentifier : firmwareVersion == null ? null : typeIdentifier + "|" + firmwareVersion;

        // Profiles by ProfileKey; a duplicate key or another schema version refuses the whole contract.
        internal static Dictionary<string, JObject> ParseProfiles(string json)
        {
            var root = JObject.Parse(json);
            if (root.Value<int?>("schemaVersion") != 1 || !(root["profiles"] is JArray profiles)) throw new InvalidOperationException("Hardware catalog profiles need schemaVersion 1 and a profiles array.");
            return profiles.OfType<JObject>().ToDictionary(profile => ProfileKey(profile.Value<string>("typeIdentifier") ?? throw new InvalidOperationException("A hardware catalog profile has no typeIdentifier."),
                profile.Value<string>("firmwareVersion")) ?? throw new InvalidOperationException("A versionless hardware catalog profile needs firmwareVersion."), StringComparer.Ordinal);
        }

        internal static JObject Profile(string typeIdentifier, string firmwareVersion) =>
            ProfileKey(typeIdentifier, firmwareVersion) is string key && BundledProfiles.Value.TryGetValue(key, out var profile) ? profile : null;

        internal static IEnumerable<JObject> BundledProfileList => BundledProfiles.Value.Values;

        // Whether hardware_catalog_search names a profile of the entry's type. A versionless catalog entry's Version is no firmware (a GSD
        // entry shows its file name), so only the type is matched; a write still selects the profile by the item's FirmwareVersion.
        internal static bool HasProfiles(IEnumerable<JObject> profiles, string typeIdentifier) => profiles.Any(profile => profile.Value<string>("typeIdentifier") == typeIdentifier);

        // A write to a versionless (System:, GSD:) type that has profiles, but none for the item's firmware (unreadable, or in another
        // format than the profile recorded), fails closed instead of skipping the profile check.
        internal static void RequireVersionlessMatch(IEnumerable<JObject> profiles, string typeIdentifier, string firmwareVersion)
        {
            var known = profiles.Where(profile => profile.Value<string>("typeIdentifier") == typeIdentifier).Select(profile => profile.Value<string>("firmwareVersion")).ToArray();
            if (known.Length != 0 && !known.Contains(firmwareVersion, StringComparer.Ordinal))
                throw new BridgeException("AttributeNotWritable", "The capability profiles of " + typeIdentifier + " cover firmware " + string.Join(", ", known) +
                    "; the item's FirmwareVersion (" + (firmwareVersion ?? "unreadable") + ") matches none, so the write is refused.");
        }

        // Added, removed and changed configured rows by exact path, for review of a CAx import.
        internal static JObject Difference(JArray before, JArray after)
        {
            RequireIdentities(before); RequireIdentities(after);
            var old = before.ToDictionary(row => row.Value<string>("path"), StringComparer.Ordinal);
            var now = after.ToDictionary(row => row.Value<string>("path"), StringComparer.Ordinal);
            JArray Paths(IEnumerable<string> paths) => new JArray(paths.OrderBy(path => path, StringComparer.Ordinal));
            return new JObject { ["added"] = Paths(now.Keys.Where(path => !old.ContainsKey(path))), ["removed"] = Paths(old.Keys.Where(path => !now.ContainsKey(path))),
                ["changed"] = Paths(old.Keys.Where(path => now.ContainsKey(path) && !JToken.DeepEquals(old[path], now[path]))) };
        }

        // Checks the prechange manifest before anything is written, so a manifest the comparison after the write could not use
        // refuses the change at prepare instead of ending it recovery_required (field failure of 1 December 2026: same-named
        // GSD submodules shared one row path). Rows of same-named siblings and their descendants carry [n] paths and their
        // canonicalPath; a payload string that names such a canonical path, or a path below it, cannot be told apart by the
        // change routes (they resolve canonical paths) and refuses with AmbiguousTarget.
        internal static void RequirePreparable(string kind, JObject payload, JArray before)
        {
            if (IdentityFault(before) is string fault)
                throw new BridgeException("HardwarePreservationUnavailable", fault + " Nothing was written; the change cannot prove preservation of the configured hardware.");
            var renamed = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var row in before.OfType<JObject>().Where(row => row["canonicalPath"]?.Type == JTokenType.String))
            {
                string canonical = row.Value<string>("canonicalPath");
                if (!renamed.TryGetValue(canonical, out var paths)) renamed[canonical] = paths = new List<string>();
                paths.Add(row.Value<string>("path"));
            }
            foreach (var text in (payload ?? new JObject()).DescendantsAndSelf().OfType<JValue>().Where(value => value.Type == JTokenType.String).Select(value => (string)value.Value))
            {
                if (renamed.Count == 0 || text == null || !text.StartsWith("/projects/", StringComparison.Ordinal)) continue;
                for (int end = text.Length; end > 0; end = text.LastIndexOf('/', end - 1))
                {
                    if (!renamed.TryGetValue(text.Substring(0, end), out var candidates)) continue;
                    var ordered = candidates.OrderBy(path => path, StringComparer.Ordinal).ToArray();
                    throw new BridgeException("AmbiguousTarget", text + (end == text.Length ? " names" : " lies below") + " hardware whose path same-named sibling items share; its " +
                        ordered.Length + " manifest rows are " + string.Join(", ", ordered.Take(8)) + (ordered.Length > 8 ? ", ..." : "") +
                        ". Change routes select hardware by its canonical path and cannot tell them apart; rename the siblings in TIA Portal first.");
                }
            }
            // Best effort: a plugged module named like an existing child of its container would renumber that sibling group, so no
            // row of the group would keep its path and the comparison after the write would fail. [n] numbering follows the item
            // tree, and the native container can differ from the tree parent (logical items), so both are matched.
            string container = payload?["hardwarePath"]?.Type == JTokenType.String ? payload.Value<string>("hardwarePath") : null;
            bool Child(JObject row)
            {
                string canonical = row["canonicalPath"]?.Type == JTokenType.String ? row.Value<string>("canonicalPath") : row.Value<string>("path");
                int split = canonical.LastIndexOf("/items/", StringComparison.Ordinal);
                return row.Value<string>("containerPath") == container || split > 0 && canonical.Substring(0, split) == container;
            }
            if (kind == "hardware_plug" && container != null && payload["name"]?.Type == JTokenType.String &&
                before.OfType<JObject>().Any(row => Child(row) && row.Value<string>("name") == payload.Value<string>("name")))
                throw new BridgeException("ObjectExists", "The container already holds an item named " + payload.Value<string>("name") + "; plug the module under a name no sibling has.");
        }

        private static void RequireIdentities(JArray rows)
        {
            if (IdentityFault(rows) is string fault) Fail(fault);
        }

        // Why rows cannot serve as a preservation manifest, or null.
        private static string IdentityFault(JArray rows)
        {
            if (rows == null) return "Hardware preservation manifest is absent.";
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in rows)
            {
                if (!(token is JObject row) || row["path"]?.Type != JTokenType.String)
                    return "Every hardware preservation row must be an object with an exact string path.";
                string path = token.Value<string>("path");
                if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl)) return "Hardware preservation paths must be nonempty, control-free and unique.";
                if (!paths.Add(path)) return "Hardware preservation paths must be nonempty, control-free and unique; " + path + " occurs twice.";
            }
            return null;
        }

        private static void Fail(string reason) => throw new BridgeException("MutationVerificationFailed", reason);
    }
}
