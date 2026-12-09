#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        private void PrepareTechnologyConnection(EngineeringChange change, Project project, PlcSelection plc, TechnologyEntry entry, JObject preview)
        {
            // to_connect plans every row (here the one single-slot row) in OpennessSession.TechnologyConnectionSet.cs.
            if (change.Kind == "to_connect") { PrepareTechnologyConnectionRows(change, project, plc, preview, null); return; }
            var slot = TechnologyConnectionSlot(entry.Item, change.Payload);
            if (!TechnologySlotConnected(slot)) throw new BridgeException("NotConnected", "The selected technology connection is not connected.");
            var warnings = new JArray();
            var rows = TechnologyConnections(entry.Item, new ScanBudget(500), warnings, entry.Path, out var coverage, new TechnologyReferenceReader(plc.Project, plc.Path));
            preview["connectionsBefore"] = new JObject { ["rows"] = rows, ["coverage"] = coverage, ["warnings"] = warnings };
        }

        private void ApplyTechnologyConnection(EngineeringChange change, Project project)
        {
            if (change.Kind == "to_connect") { ApplyTechnologyConnectionRows(change, project); return; }
            var plc = SelectPlc(change.Selector);
            var technology = RequiredTechnologyObject(plc, change.Payload);
            DisconnectTechnologySlot(TechnologyConnectionSlot(technology, change.Payload));
        }

        private static void DisconnectTechnologySlot(object slot)
        {
            if (slot is AxisEncoderHardwareConnectionInterface axis) axis.Disconnect();
            else if (slot is TorqueHardwareConnectionInterface torque) torque.Disconnect();
            else if (slot is MeasuringInputHardwareConnectionProvider measuring) measuring.Disconnect();
            else ((OutputCamHardwareConnectionProvider)slot).Disconnect();
            if (TechnologySlotConnected(slot)) throw new BridgeException("MutationVerificationFailed", "The technology connection still reports connected; checkpoint recovery is required.");
        }

        // Role names match the technology_read hardwareConnections rows.
        private static object TechnologyConnectionSlot(TechnologicalInstanceDB technology, JObject payload)
        {
            string role = ChangeText(payload, "role", 32);
            if (role != "sensor" && payload["sensorIndex"] != null) throw new BridgeException("InvalidRequest", "sensorIndex applies only to role sensor.");
            object slot;
            switch (role)
            {
                case "actor": slot = technology.GetService<AxisHardwareConnectionProvider>()?.ActorInterface; break;
                case "torque": slot = technology.GetService<AxisHardwareConnectionProvider>()?.TorqueInterface; break;
                case "sensor":
                {
                    int index = HardwareIndex(payload, "sensorIndex");
                    var sensors = technology.GetService<AxisHardwareConnectionProvider>()?.SensorInterface;
                    slot = sensors == null || index >= sensors.Count ? null : sensors[index];
                    break;
                }
                case "encoder": slot = technology.GetService<EncoderHardwareConnectionProvider>()?.SensorInterface; break;
                case "measuringInput": slot = technology.GetService<MeasuringInputHardwareConnectionProvider>(); break;
                case "outputCam": slot = technology.GetService<OutputCamHardwareConnectionProvider>(); break;
                default: throw new BridgeException("InvalidRequest", "role must be actor, sensor, torque, encoder, measuringInput or outputCam.");
            }
            return slot ?? throw new BridgeException("UnsupportedCapability", "The selected technology object exposes no " + role + " hardware connection.");
        }

        /// <summary>A resolved to_connect target: the native Connect call, the readback predicate (the slot reports exactly this
        /// target and a requested ConnectOption), a description, the compatibility evidence and the planned addresses (bits) where known.</summary>
        private sealed class SlotConnectPlan
        {
            internal Action Connect;
            internal Func<bool> Reports;
            internal Func<string> Mismatch;
            internal JObject Target = new JObject(), Evidence = new JObject();
            internal int? InputBits, OutputBits;
        }

        // Resolves the exact target and the matching V21 Connect overload without a native write.
        private SlotConnectPlan PlanTechnologySlot(TechnologicalInstanceDB technology, object slot, Project project, PlcSelection plc, JObject payload)
        {
            string form = TechnologyTargetForm(ChangeText(payload, "role", 32), payload);
            if (form == "telegram")
            {
                ConnectOption? telegramOption = payload["connectOption"] == null ? (ConnectOption?)null : (ConnectOption)Enum.Parse(typeof(ConnectOption), ChangeText(payload, "connectOption", 32) is "Default" or "AllowAllModules" ? (string)payload["connectOption"]
                    : throw new BridgeException("InvalidRequest", "connectOption must be Default or AllowAllModules."));
                return PlanTechnologyTelegram(technology, slot, project, payload, telegramOption);
            }
            object target = form == "tag" ? TechnologyConnectionTag(plc, payload) : form == "channel" ? HardwareChannel(project, payload)
                : form == "hardware" || form == "channelIndex" ? ChangeHardware(project, payload).Item : null;
            DeviceItem input = form == "modules" ? ChangeHardware(project, payload, "inputHardwarePath").Item : null;
            DeviceItem output = form == "modules" ? ChangeHardware(project, payload, "outputHardwarePath").Item : null;
            string member = form == "dbMember" ? ChangeText(payload, "dbMemberPath", 1024) : null;
            int channelIndex = form == "channelIndex" ? HardwareIndex(payload, "channelIndex") : -1;
            int inputAddress = payload["inputAddress"] != null ? HardwareIndex(payload, "inputAddress") : -1, outputAddress = payload["outputAddress"] != null ? HardwareIndex(payload, "outputAddress") : -1;
            string optionText = payload["connectOption"] == null ? "Default" : ChangeText(payload, "connectOption", 32);
            if (optionText != "Default" && optionText != "AllowAllModules") throw new BridgeException("InvalidRequest", "connectOption must be Default or AllowAllModules.");
            var option = (ConnectOption)Enum.Parse(typeof(ConnectOption), optionText);
            Action connect;
            switch (slot)
            {
                case AxisEncoderHardwareConnectionInterface s:
                    connect = form == "channel" ? () => s.Connect((Channel)target) : form == "tag" ? () => s.Connect((PlcTag)target) : form == "hardware" ? () => s.Connect((DeviceItem)target)
                        : form == "modules" ? () => s.Connect(input, output, option) : form == "dbMember" ? () => s.Connect(member) : (Action)(() => s.Connect(inputAddress, outputAddress, option));
                    break;
                case TorqueHardwareConnectionInterface s:
                    connect = form == "hardware" ? () => s.Connect((DeviceItem)target) : form == "modules" ? () => s.Connect(input, output, option)
                        : form == "dbMember" ? () => s.Connect(member) : (Action)(() => s.Connect(inputAddress, outputAddress, option));
                    break;
                case MeasuringInputHardwareConnectionProvider s:
                    connect = form == "channel" ? () => s.Connect((Channel)target) : form == "channelIndex" ? () => s.Connect((DeviceItem)target, channelIndex) : (Action)(() => s.Connect(inputAddress));
                    break;
                default:
                    var cam = (OutputCamHardwareConnectionProvider)slot;
                    connect = form == "channel" ? () => cam.Connect((Channel)target) : form == "tag" ? () => cam.Connect((PlcTag)target) : (Action)(() => cam.Connect(outputAddress));
                    break;
            }
            Func<string, object> read = field => TechnologySlotValue(slot, field);
            var plan = new SlotConnectPlan { Connect = connect };
            plan.Reports = () =>
            {
                // TIA may quote DB and member names in its readback.
                bool reported = form == "modules" ? Equals(read("InputModule"), input) && Equals(read("OutputModule"), output)
                    : form == "dbMember" ? string.Equals((read("PathToDBMember") as string)?.Replace("\"", ""), member.Replace("\"", ""), StringComparison.Ordinal)
                    : form == "addresses" ? (inputAddress < 0 || Equals(read("InputAddress"), inputAddress)) && (outputAddress < 0 || Equals(read("OutputAddress"), outputAddress))
                    : TechnologySlotTargets(slot).Any(linked => Equals(linked, target));
                return TechnologySlotConnected(slot) && reported && !(form == "channelIndex" && ((MeasuringInputHardwareConnectionProvider)slot).ChannelIndex != channelIndex)
                    && (payload["connectOption"] == null || TechnologyOptionReported(slot, option));
            };
            plan.Mismatch = () => "The connection readback does not report the requested " + form + " target (connectOption " + optionText + "); the slot reads "
                + TechnologySlotSummary(slot).ToString(Newtonsoft.Json.Formatting.None) + ". Checkpoint recovery is required.";
            plan.Target["form"] = form;
            foreach (string field in TechnologyConnectionRules.TargetFields.Concat(new[] { "connectOption" }))
                if (payload[field] != null) plan.Target[field] = payload[field].DeepClone();
            // The module the connection reads from and writes to: its type is the AllowAllModules evidence, and its output start
            // address (bytes x 8) the planned writer address of an actor.
            var module = form == "modules" ? output : target as DeviceItem;
            if (module != null) plan.Evidence["targetTypeIdentifier"] = SlotRead(() => module.TypeIdentifier) as string;
            if (form == "modules") plan.Evidence["inputTypeIdentifier"] = SlotRead(() => input.TypeIdentifier) as string;
            if (target is Channel channelTarget) plan.Evidence["channel"] = new JObject { ["type"] = SlotRead(() => channelTarget.Type.ToString()) as string,
                ["ioType"] = SlotRead(() => channelTarget.IoType.ToString()) as string, ["number"] = SlotRead(() => channelTarget.Number) as int? };
            if (form == "addresses")
            {
                plan.InputBits = inputAddress >= 0 ? inputAddress : (int?)null; plan.OutputBits = outputAddress >= 0 ? outputAddress : (int?)null;
                plan.Evidence["inputAddressBits"] = plan.InputBits; plan.Evidence["outputAddressBits"] = plan.OutputBits;
            }
            else if (module != null && (form == "hardware" || form == "modules"))
            {
                var outputs = SlotRead(() => module.Addresses.Where(a => a.IoType.ToString() == "Output").Select(a => a.StartAddress).ToArray()) as int[];
                if (outputs?.Length == 1 && outputs[0] >= 0) plan.OutputBits = outputs[0] * 8;
            }
            return plan;
        }

        // A requested Default must read back; AllowAllModules is a permission for the Connect call, and the receipt records the option the
        // slot reads back (technology-connection-readback after.connectOption) instead of requiring it.
        private static bool TechnologyOptionReported(object slot, ConnectOption requested)
            => requested == ConnectOption.AllowAllModules || Equals(TechnologySlotValue(slot, "ConnectOption"), requested);

        // A native read for evidence only: a refusal reads as null.
        private static object SlotRead(Func<object> read)
        {
            try { return read(); } catch (Exception) { return null; }
        }

        // A property that does not apply to this connection type throws; it reads as null.
        private static object TechnologySlotValue(object slot, string field)
        {
            try
            {
                if (slot is AxisEncoderHardwareConnectionInterface axis)
                    return field == "InputModule" ? axis.InputModule : field == "OutputModule" ? axis.OutputModule : field == "InputAddress" ? axis.InputAddress
                        : field == "OutputAddress" ? axis.OutputAddress : field == "PathToDBMember" ? axis.PathToDBMember : (object)axis.ConnectOption;
                if (slot is TorqueHardwareConnectionInterface torque)
                    return field == "InputModule" ? torque.InputModule : field == "OutputModule" ? torque.OutputModule : field == "InputAddress" ? torque.InputAddress
                        : field == "OutputAddress" ? torque.OutputAddress : field == "PathToDBMember" ? torque.PathToDBMember : (object)torque.ConnectOption;
                if (slot is MeasuringInputHardwareConnectionProvider measuring && field == "InputAddress") return measuring.InputAddress;
                if (slot is OutputCamHardwareConnectionProvider cam && field == "OutputAddress") return cam.OutputAddress;
            }
            catch (Exception) { }
            return null;
        }

        private static PlcTag TechnologyConnectionTag(PlcSelection plc, JObject payload)
        {
            string name = ChangeText(payload, "tagName", 128);
            var budget = new ScanBudget(50000);
            var matches = TagTables(plc.Software.TagTableGroup, plc.Path + "/tags", budget).SelectMany(table => table.Item.Tags.Where(item => item.Name == name)).Take(2).ToArray();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Cannot establish a complete tag selection within the scan bound.");
            if (matches.Length != 1) throw new BridgeException(matches.Length == 0 ? "TagNotFound" : "AmbiguousTarget", "tagName must select exactly one tag in the selected PLC's tag tables.");
            return matches[0];
        }

        private static bool TechnologySlotConnected(object slot)
            => slot is AxisEncoderHardwareConnectionInterface axis ? axis.IsConnected : slot is TorqueHardwareConnectionInterface torque ? torque.IsConnected
                : slot is MeasuringInputHardwareConnectionProvider measuring ? measuring.IsConnected : ((OutputCamHardwareConnectionProvider)slot).IsConnected;

        private static IEnumerable<object> TechnologySlotTargets(object slot)
        {
            var reads = slot is AxisEncoderHardwareConnectionInterface axis ? new Func<object>[] { () => axis.Channel, () => axis.InputModule, () => axis.OutputModule, () => axis.InputOutputModule, () => axis.OutputTag }
                : slot is TorqueHardwareConnectionInterface torque ? new Func<object>[] { () => torque.InputModule, () => torque.OutputModule, () => torque.InputOutputModule }
                : slot is MeasuringInputHardwareConnectionProvider measuring ? new Func<object>[] { () => measuring.Channel, () => measuring.InputModule }
                : slot is OutputCamHardwareConnectionProvider output ? new Func<object>[] { () => output.Channel, () => output.OutputTag } : Array.Empty<Func<object>>();
            foreach (var read in reads)
            {
                object value;
                try { value = read(); } catch (Exception) { continue; } // a property that does not apply to this connection type throws
                yield return value;
            }
        }

        private void PrepareTechnologyChildCreate(EngineeringChange change, JArray effects)
        {
            var payload = change.Payload;
            var owner = TechnologyChildOwner(SelectPlc(change.Selector), payload);
            ChangeText(payload, "typeIdentifier", 128);
            if (!Version.TryParse(ChangeText(payload, "version", 32), out _)) throw new BridgeException("InvalidRequest", "version must be a dotted numeric version supported by this CPU.");
            effects.Add(new JObject { ["createTechnologyObject"] = payload["name"], ["ownerPath"] = owner.Path, ["composition"] = payload["composition"],
                ["typeIdentifier"] = payload["typeIdentifier"], ["version"] = payload["version"] });
        }

        private void ApplyTechnologyChildCreate(EngineeringChange change)
        {
            var payload = change.Payload;
            var plc = SelectPlc(change.Selector);
            var owner = TechnologyChildOwner(plc, payload);
            string name = payload.Value<string>("name"), composition = payload.Value<string>("composition");
            var container = owner.Item.GetService<OutputCamMeasuringInputContainer>();
            (composition == "OutputCams" ? container.OutputCams : container.MeasuringInputs).Create(name, payload.Value<string>("typeIdentifier"), new Version(payload.Value<string>("version")));
            string path = owner.Path + "/children/" + composition + "/" + Uri.EscapeDataString(name);
            if (FindTechnologyEntry(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", new JObject { ["technologyPath"] = path }, false) == null)
                throw new BridgeException("MutationVerificationFailed", "The created child is not observed at " + path + "; checkpoint recovery is required.");
        }

        // Checked at prepare and again immediately before creation.
        private static TechnologyEntry TechnologyChildOwner(PlcSelection plc, JObject payload)
        {
            string name = ChangeText(payload, "name", 128), composition = ChangeText(payload, "composition", 32);
            if (composition != "OutputCams" && composition != "MeasuringInputs") throw new BridgeException("InvalidRequest", "composition must be OutputCams or MeasuringInputs.");
            var group = plc.Software.TechnologicalObjectGroup;
            string root = plc.Path + "/technology";
            if (FindTechnologyEntry(group, root, new JObject { ["name"] = name }, false) != null) throw new BridgeException("ObjectExists", "Technology object already exists.");
            var owner = FindTechnologyEntry(group, root, new JObject { ["technologyPath"] = ChangeText(payload, "ownerPath", 4096) }, true);
            if (owner.Item.GetService<OutputCamMeasuringInputContainer>() == null)
                throw new BridgeException("UnsupportedCapability", "The owner technology object exposes no OutputCamMeasuringInputContainer.");
            return owner;
        }
    }
}
