#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using static TiaMcp.Openness.V21.ChangeArguments;
using Siemens.Engineering;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;

namespace TiaMcp.Openness.V21
{
    // to_connect (issue #361): one slot (the single-slot payload) or 1..16 slots of one or several technology objects
    // (connections: [...]) in one change, one checkpoint and one compile. Every row is resolved and validated before the first
    // native call: the object and slot (re-resolved by path, so objects a preceding to_copy created are found), the target and
    // its Connect overload, the sensor index, the encoder activation and channel parameters (exact name, write access), the
    // replace acknowledgement, duplicate actor writers across the PLC and the AllowAllModules compatibility warning. Apply
    // re-plans, compares the actions with the preview, then disconnects, writes activation, connects and writes the channel in
    // that order and reads every slot back; the technology-connection-progress readback says which slots were done when a
    // native call failed (recovery is change_restore of the one checkpoint). Pure rules: TechnologyConnectionRules.cs.
    internal sealed partial class OpennessSession
    {
        private sealed class ConnectionRowPlan
        {
            internal TechnologyConnectionRules.Row Row;
            internal TechnologyEntry Entry;
            internal object Slot;
            internal SlotConnectPlan Target;
            internal string Action;
            internal JObject Previous, Activation, Channel, Compatibility;
            internal object ActivationValue, ChannelValue;
        }

        // Plans every row against the current project without a native write; bind (at prepare) writes the resolved path and
        // name into each row, so apply and the fingerprint re-resolve exactly that object.
        private List<ConnectionRowPlan> PlanTechnologyConnectionRows(EngineeringChange change, Project project, PlcSelection plc, bool bind)
        {
            var rows = TechnologyConnectionRules.Rows(change.Payload);
            var group = plc.Software.TechnologicalObjectGroup;
            string root = plc.Path + "/technology";
            var plans = new List<ConnectionRowPlan>();
            foreach (var row in rows)
            {
                string at = TechnologyConnectionRules.IsArray(change.Payload) ? "connections[" + row.Index + "]: " : "";
                var entry = bind ? BindTechnologySelection(group, root, row.Payload) : FindTechnologyEntry(group, root, row.Payload, true);
                string language = null;
                try { language = entry.Item.ProgrammingLanguage.ToString(); } catch (EngineeringException) { }
                string safety = TechnologyCopyRules.SafetyReason(entry.Item.OfSystemLibElement, language);
                if (safety != null) throw new BridgeException("SafetyBoundary", at + safety + " Connections and encoder settings of safety technology objects require the safety workflow.");
                if (row.Role == "sensor")
                {
                    var sensors = entry.Item.GetService<AxisHardwareConnectionProvider>()?.SensorInterface;
                    if (sensors != null && row.SensorIndex >= sensors.Count)
                        throw new BridgeException("SensorIndexOutOfRange", at + "sensorIndex " + row.SensorIndex + " is outside the " + sensors.Count + " sensor interface(s) of " + entry.Path + " (0.." + (sensors.Count - 1) + ").",
                            new JObject { ["sensorIndex"] = row.SensorIndex, ["sensorCount"] = sensors.Count });
                }
                var slot = TechnologyConnectionSlot(entry.Item, row.Payload);
                var plan = new ConnectionRowPlan { Row = row, Entry = entry, Slot = slot, Previous = TechnologySlotSummary(slot) };
                plan.Target = row.Form == null ? null : PlanTechnologySlot(entry.Item, slot, project, plc, row.Payload);
                bool connected = TechnologySlotConnected(slot);
                plan.Action = TechnologyConnectionRules.Action(row, connected, plan.Target != null && connected && plan.Target.Reports(), TechnologySlotTargetText(plan.Previous));
                if (row.SensorActivation != null)
                    plan.Activation = PlanEncoderParameter(entry.Item, TechnologyConnectionRules.ActivationParameter(row.Role, row.SensorIndex), new JValue(row.SensorActivation.Value), at, out plan.ActivationValue);
                if (row.SensorChannel != null)
                {
                    plan.Channel = PlanEncoderParameter(entry.Item, TechnologyConnectionRules.ChannelParameter(row.Role, row.SensorIndex), new JValue(row.SensorChannel.Value), at, out plan.ChannelValue);
                    // AxisEncoderHardwareConnectionInterface.Channel is the connected HW Channel object, not a number; its runtime
                    // access mode is recorded, and the channel number is written through the TO parameter.
                    plan.Channel["route"] = "parameter";
                    plan.Channel["channelAttributeAccess"] = SlotAttributeAccess(slot, "Channel");
                }
                plan.Compatibility = TechnologyConnectionRules.Compatibility(row, plan.Target?.Evidence);
                plans.Add(plan);
            }
            TechnologyConnectionRules.RequireDistinctSlots(plans.Select(p => (p.Row.Index, p.Entry.Path, p.Row.Slot)).ToList());
            if (plans.All(p => (p.Action == "unchanged" || p.Action == "none") && !ParameterChanges(p.Activation) && !ParameterChanges(p.Channel)))
                throw new BridgeException("InvalidRequest", "Every slot already reports the requested target, activation and channel; nothing would change.");
            // Duplicate actor writers across the PLC: rows that move or release a slot free its address first.
            var released = new HashSet<string>(plans.Where(p => p.Action == "replace" || p.Action == "disconnect").Select(p => p.Entry.Path + "\n" + p.Row.Slot), StringComparer.Ordinal);
            var planned = plans.Where(p => p.Row.Role == "actor" && (p.Action == "connect" || p.Action == "replace") && p.Target.OutputBits != null)
                .Select(p => new TechnologyConnectionRules.Writer { Index = p.Row.Index, TechnologyPath = p.Entry.Path, Slot = p.Row.Slot, OutputBits = p.Target.OutputBits.Value });
            TechnologyConnectionRules.RequireSingleWriter(TechnologyActorWriters(plc), planned, released);
            return plans;
        }

        private static bool ParameterChanges(JObject parameter) => parameter != null && !JToken.DeepEquals(parameter["before"], parameter["after"]);

        private static JObject PlanEncoderParameter(TechnologicalInstanceDB technology, string name, JValue requested, string at, out object converted)
        {
            object before;
            Type type;
            try { before = ReadTechnologyParameterValue(technology, name, true, out _, out type); }
            catch (BridgeException error) { throw new BridgeException(error.Code, at + error.Message + " (the encoder parameter of this slot)", error.Details); }
            converted = ConvertChangeValue(requested, type);
            return new JObject { ["parameter"] = name, ["type"] = type.FullName, ["before"] = ChangeScalar(before), ["after"] = ChangeScalar(converted) };
        }

        private static string SlotAttributeAccess(object slot, string name)
        {
            try { return (slot as IEngineeringObject)?.GetAttributeInfos()?.FirstOrDefault(info => info.Name == name)?.AccessMode.ToString(); }
            catch (Exception) { return null; }
        }

        // The slot's state as plain values (bits for addresses; hardware by name and type, as the preview names the previous target).
        private static JObject TechnologySlotSummary(object slot)
        {
            var row = new JObject { ["connected"] = TechnologySlotConnected(slot) };
            foreach (string field in new[] { "InputAddress", "OutputAddress" })
            {
                var value = TechnologySlotValue(slot, field);
                row[char.ToLowerInvariant(field[0]) + field.Substring(1) + "Bits"] = value is int number ? (JToken)number : JValue.CreateNull();
            }
            var option = TechnologySlotValue(slot, "ConnectOption");
            row["connectOption"] = option?.ToString();
            row["pathToDbMember"] = TechnologySlotValue(slot, "PathToDBMember") as string;
            var targets = new JArray();
            foreach (var target in TechnologySlotTargets(slot).Where(t => t != null))
            {
                if (target is Siemens.Engineering.HW.DeviceItem item) targets.Add(new JObject { ["kind"] = "hardware", ["name"] = SlotRead(() => item.Name) as string, ["typeIdentifier"] = SlotRead(() => item.TypeIdentifier) as string });
                else if (target is Siemens.Engineering.HW.Channel channel) targets.Add(new JObject { ["kind"] = "channel", ["number"] = SlotRead(() => channel.Number) as int?,
                    ["module"] = SlotRead(() => (channel.Parent as Siemens.Engineering.HW.DeviceItem)?.Name) as string });
                else if (target is Siemens.Engineering.SW.Tags.PlcTag tag) targets.Add(new JObject { ["kind"] = "tag", ["name"] = SlotRead(() => tag.Name) as string });
            }
            row["targets"] = targets;
            return row;
        }

        private static string TechnologySlotTargetText(JObject summary)
        {
            if (summary.Value<bool>("connected") != true) return null;
            var parts = ((JArray)summary["targets"]).OfType<JObject>().Select(t => t.Value<string>("kind") + " " + (t.Value<string>("name") ?? t.Value<string>("module") + " channel " + t["number"])).Distinct().ToList();
            if (summary.Value<string>("pathToDbMember") != null) parts.Add("DB member " + summary.Value<string>("pathToDbMember"));
            parts.Add("input/output bits " + summary["inputAddressBits"] + "/" + summary["outputAddressBits"]);
            return string.Join(", ", parts);
        }

        /// <summary>Every connected actor slot of the PLC's technology objects with its output address (bits).</summary>
        private static List<TechnologyConnectionRules.Writer> TechnologyActorWriters(PlcSelection plc)
        {
            var writers = new List<TechnologyConnectionRules.Writer>();
            var budget = new ScanBudget(50000);
            foreach (var entry in TechnologyObjects(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", budget))
            {
                AxisEncoderHardwareConnectionInterface actor;
                try { actor = entry.Item.GetService<AxisHardwareConnectionProvider>()?.ActorInterface; } catch (Exception) { continue; }
                if (actor == null || !TechnologySlotConnected(actor)) continue;
                if (TechnologySlotValue(actor, "OutputAddress") is int bits && bits >= 0)
                    writers.Add(new TechnologyConnectionRules.Writer { TechnologyPath = entry.Path, Slot = "actor", OutputBits = bits });
            }
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "The PLC's technology objects cannot be listed completely for the duplicate-writer check.");
            return writers;
        }

        private JObject PlanPreviewRow(ConnectionRowPlan plan) => new JObject
        {
            ["index"] = plan.Row.Index, ["technologyPath"] = plan.Entry.Path, ["technologyObject"] = plan.Entry.Item.Name, ["role"] = plan.Row.Role,
            ["sensorIndex"] = plan.Row.SensorIndex, ["slot"] = plan.Row.Slot, ["action"] = plan.Action,
            ["target"] = plan.Target?.Target, ["previous"] = plan.Previous,
            // A replace or disconnect names what it removes.
            ["replaces"] = plan.Action == "replace" || plan.Action == "disconnect" ? TechnologySlotTargetText(plan.Previous) : null,
            ["plannedAddressBits"] = plan.Target == null ? null : new JObject { ["input"] = plan.Target.InputBits, ["output"] = plan.Target.OutputBits },
            ["sensorActivation"] = plan.Activation, ["sensorChannel"] = plan.Channel, ["compatibility"] = plan.Compatibility,
        };

        // Prepare: single-slot (effects null: PrepareTechnologyEdit already backed up the one object and adds its effect) or array form.
        private void PrepareTechnologyConnectionRows(EngineeringChange change, Project project, PlcSelection plc, JObject preview, JArray effects)
        {
            var plans = PlanTechnologyConnectionRows(change, project, plc, true);
            var warnings = (JArray)preview["warnings"];
            var rows = new JArray(plans.Select(PlanPreviewRow));
            preview["connectionPlan"] = new JObject { ["form"] = TechnologyConnectionRules.IsArray(change.Payload) ? "array" : "single", ["rows"] = rows,
                ["order"] = "disconnect (replace, sensorActivation false), activation, connect, channel; every slot is read back after the last write" };
            foreach (var plan in plans.Where(p => p.Compatibility != null))
                warnings.Add("connections[" + plan.Row.Index + "] " + plan.Entry.Path + " " + plan.Row.Slot + ": AllowAllModules is compatibilityUnverified; the receipt keeps this warning.");
            foreach (var plan in plans.Where(p => p.Action == "replace" || p.Action == "disconnect"))
                warnings.Add("connections[" + plan.Row.Index + "] " + plan.Entry.Path + " " + plan.Row.Slot + (plan.Action == "replace" ? " replaces " : " disconnects ") + TechnologySlotTargetText(plan.Previous) + ".");
            if (!TechnologyConnectionRules.IsArray(change.Payload))
            {
                var plan = plans[0];
                preview["replacesConnection"] = plan.Action == "replace";
                var before = new JArray();
                preview["connectionsBefore"] = new JObject { ["rows"] = TechnologyConnections(plan.Entry.Item, new ScanBudget(500), before, plan.Entry.Path, out var single, new TechnologyReferenceReader(plc.Project, plc.Path)),
                    ["coverage"] = single, ["warnings"] = before };
                return;
            }
            var objects = plans.GroupBy(p => p.Entry.Path, StringComparer.Ordinal).Select(g => g.First().Entry).ToList();
            change.TechnologyPath = objects[0].Path;
            var connectionsBefore = new JArray();
            for (int i = 0; i < objects.Count; i++)
            {
                var entry = objects[i];
                string beforePath = Path.Combine(change.Directory, "before-to-" + i + ".xml");
                // As PrepareTechnologyEdit: V21 exports no inconsistent object, and a real axis stays inconsistent until connected.
                if (!change.PreflightOnly && entry.Item.IsConsistent)
                {
                    entry.Item.Export(new FileInfo(beforePath), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                    change.Backups.Add(ChangeArtifact(beforePath));
                }
                else if (!change.PreflightOnly) warnings.Add("The technology object " + entry.Path + " is inconsistent (not compiled) and V21 cannot export it, so no XML backup precedes this write; the project checkpoint archive is the recovery.");
                var rowWarnings = new JArray();
                connectionsBefore.Add(new JObject { ["technologyPath"] = entry.Path, ["rows"] = TechnologyConnections(entry.Item, new ScanBudget(500), rowWarnings, entry.Path, out var coverage, new TechnologyReferenceReader(plc.Project, plc.Path)),
                    ["coverage"] = coverage, ["warnings"] = rowWarnings });
                effects.Add(new JObject { ["technologyObject"] = entry.Item.Name, ["technologyPath"] = entry.Path, ["action"] = change.Kind });
            }
            preview["connectionsBefore"] = connectionsBefore;
        }

        private void ApplyTechnologyConnectionRows(EngineeringChange change, Project project)
        {
            var plc = SelectPlc(change.Selector);
            var plans = PlanTechnologyConnectionRows(change, project, plc, false);
            var previewRows = (change.Preview["connectionPlan"]?["rows"] as JArray) ?? new JArray();
            if (previewRows.Count != plans.Count || plans.Where((p, i) => previewRows[i].Value<string>("action") != p.Action || previewRows[i].Value<string>("technologyPath") != p.Entry.Path).Any())
                throw new BridgeException("PreviewStale", "The planned connection actions differ from the preview; prepare the change again. Nothing was written.");
            var slots = new JArray(plans.Select(p => (object)new JObject { ["index"] = p.Row.Index, ["technologyPath"] = p.Entry.Path, ["slot"] = p.Row.Slot,
                ["action"] = p.Action, ["state"] = "pending", ["done"] = new JArray() }).ToArray());
            var progress = new JObject { ["role"] = "technology-connection-progress", ["slots"] = slots };
            change.Readbacks.Add(progress);
            int current = -1; string step = null;
            void Done(int i, string what) { ((JArray)slots[i]["done"]).Add(what); slots[i]["state"] = what; }
            try
            {
                // 1. Disconnect every slot the change replaces or switches off, so a swap between two objects never meets
                //    V21's "Already connected" refusal.
                for (current = 0; current < plans.Count; current++)
                    if (plans[current].Action == "replace" || plans[current].Action == "disconnect") { step = "disconnect"; DisconnectTechnologySlot(plans[current].Slot); Done(current, "disconnected"); }
                // 2. Encoder activation ("Use encoder"): before the connection, and after the disconnect of a false row.
                for (current = 0; current < plans.Count; current++)
                    if (ParameterChanges(plans[current].Activation)) { step = "activation"; WriteEncoderParameter(plans[current].Entry.Item, plans[current].Activation, plans[current].ActivationValue); Done(current, "activationWritten"); }
                // 3. Connect.
                for (current = 0; current < plans.Count; current++)
                {
                    var plan = plans[current];
                    if (plan.Action != "connect" && plan.Action != "replace") continue;
                    step = "connect";
                    plan.Target.Connect();
                    if (!plan.Target.Reports()) throw new BridgeException("MutationVerificationFailed", plan.Target.Mismatch());
                    Done(current, "connected");
                }
                // 4. Encoder channel within the telegram.
                for (current = 0; current < plans.Count; current++)
                    if (ParameterChanges(plans[current].Channel)) { step = "channel"; WriteEncoderParameter(plans[current].Entry.Item, plans[current].Channel, plans[current].ChannelValue); Done(current, "channelWritten"); }
                current = -1;
            }
            catch (Exception error)
            {
                if (current >= 0 && current < plans.Count)
                {
                    slots[current]["state"] = "failed";
                    slots[current]["failedStep"] = step;
                    slots[current]["failure"] = NativeFailureText.Chain(error);
                }
                progress["outcome"] = "failed";
                throw;
            }
            // Readback of every slot, then the writers of the whole PLC: no two actors may share an output address.
            var readback = new JArray();
            foreach (var plan in plans)
            {
                var summary = TechnologySlotSummary(plan.Slot);
                bool ok = plan.Action == "disconnect" ? summary.Value<bool>("connected") == false
                    : plan.Target != null && plan.Action != "none" ? plan.Target.Reports() : true;
                var row = new JObject { ["index"] = plan.Row.Index, ["technologyPath"] = plan.Entry.Path, ["slot"] = plan.Row.Slot, ["action"] = plan.Action,
                    ["after"] = summary, ["previous"] = plan.Previous, ["target"] = plan.Target?.Target, ["compatibility"] = plan.Compatibility };
                if (plan.Activation != null) row["sensorActivation"] = ReadEncoderParameter(plan.Entry.Item, plan.Activation, ref ok);
                if (plan.Channel != null) row["sensorChannel"] = ReadEncoderParameter(plan.Entry.Item, plan.Channel, ref ok);
                row["verified"] = ok;
                slots[plan.Row.Index]["state"] = ok ? "verified" : "readbackMismatch";
                readback.Add(row);
            }
            progress["outcome"] = readback.All(r => r.Value<bool>("verified")) ? "verified" : "readbackMismatch";
            change.Readbacks.Add(new JObject { ["role"] = "technology-connection-readback", ["slots"] = readback,
                ["compatibilityWarnings"] = new JArray(plans.Where(p => p.Compatibility != null).Select(p => (object)p.Compatibility.DeepClone()).ToArray()) });
            if (progress.Value<string>("outcome") != "verified")
                throw new BridgeException("MutationVerificationFailed", "A connection slot does not read back as planned (technology-connection-readback); checkpoint recovery is required.");
            var released = new HashSet<string>(plans.Select(p => p.Entry.Path + "\n" + p.Row.Slot), StringComparer.Ordinal);
            var written = plans.Where(p => p.Row.Role == "actor" && p.Action != "disconnect" && TechnologySlotConnected(p.Slot) && TechnologySlotValue(p.Slot, "OutputAddress") is int)
                .Select(p => new TechnologyConnectionRules.Writer { Index = p.Row.Index, TechnologyPath = p.Entry.Path, Slot = p.Row.Slot, OutputBits = (int)TechnologySlotValue(p.Slot, "OutputAddress") });
            try { TechnologyConnectionRules.RequireSingleWriter(TechnologyActorWriters(plc), written, released); }
            catch (BridgeException error) when (error.Code == "DuplicateWriter")
            { throw new BridgeException("MutationVerificationFailed", error.Message.Replace(" Nothing was written.", "") + " Found after the write; checkpoint recovery is required.", error.Details); }
        }

        private static void WriteEncoderParameter(TechnologicalInstanceDB technology, JObject planned, object value)
        {
            string name = planned.Value<string>("parameter");
            ReadTechnologyParameterValue(technology, name, true, out var parameter, out var type);
            if (type != value.GetType()) throw new BridgeException("PreviewStale", "The type of " + name + " changed after preparation.");
            parameter.Value = value;
        }

        private static JObject ReadEncoderParameter(TechnologicalInstanceDB technology, JObject planned, ref bool ok)
        {
            string name = planned.Value<string>("parameter");
            var value = ChangeScalar(ReadTechnologyParameterValue(technology, name, false, out _, out _));
            bool equal = JToken.DeepEquals(value, planned["after"]);
            ok &= equal;
            return new JObject { ["parameter"] = name, ["before"] = planned["before"], ["requested"] = planned["after"], ["value"] = value, ["equal"] = equal };
        }

        // The to_connect fingerprint: per row object its connection rows and encoder parameters, per telegram row the drive object and
        // its telegrams, and the PLC's actor writers (another object's actor wiring decides the duplicate-writer check).
        private JObject TechnologyConnectionFingerprint(EngineeringChange change, Project project)
        {
            var plc = SelectPlc(change.Selector);
            var rows = TechnologyConnectionRules.Rows((JObject)change.Payload.DeepClone());
            var group = plc.Software.TechnologicalObjectGroup;
            string root = plc.Path + "/technology";
            var objects = new JObject();
            var drives = new JArray();
            var parameters = new JArray();
            foreach (var row in rows)
            {
                var entry = FindTechnologyEntry(group, root, row.Payload, true);
                if (objects[entry.Path] == null)
                {
                    var budget = new ScanBudget(500);
                    objects[entry.Path] = TechnologyConnections(entry.Item, budget, new JArray(), entry.Path, out _, new TechnologyReferenceReader(plc.Project, plc.Path));
                    if (budget.Truncated) throw new BridgeException("TraversalLimit", "Cannot establish a complete technology connection fingerprint within the scan bound.");
                }
                foreach (string name in new[] { row.SensorActivation != null ? TechnologyConnectionRules.ActivationParameter(row.Role, row.SensorIndex) : null,
                    row.SensorChannel != null ? TechnologyConnectionRules.ChannelParameter(row.Role, row.SensorIndex) : null }.Where(n => n != null))
                {
                    var parameter = entry.Item.Parameters.Find(name);
                    parameters.Add(new JObject { ["technologyPath"] = entry.Path, ["name"] = name, ["value"] = parameter == null ? null : EngineeringParameterInfo(parameter)["value"] });
                }
                if (row.Form == "telegram")
                {
                    var rowChange = new EngineeringChange { Payload = row.Payload };
                    drives.Add(new JObject { ["index"] = row.Index, ["driveObject"] = Startdrive(() => DriveObjectFingerprint(rowChange, project)),
                        ["driveTelegrams"] = Startdrive(() => DriveTelegramFingerprint(rowChange, project)) });
                }
            }
            return new JObject { ["objects"] = objects, ["encoderParameters"] = parameters, ["drives"] = drives,
                ["actorWriters"] = new JArray(TechnologyActorWriters(plc).Select(w => (object)(w.TechnologyPath + "=" + w.OutputBits)).ToArray()) };
        }

        // technologyAfter of the array form: every object the rows name, as technology_read reports its connections.
        private void CaptureTechnologyConnectionEvidence(EngineeringChange change)
        {
            try
            {
                var plc = SelectPlc(change.Selector);
                var group = plc.Software.TechnologicalObjectGroup;
                string root = plc.Path + "/technology";
                var items = new JArray();
                foreach (string path in TechnologyConnectionRules.Rows((JObject)change.Payload.DeepClone()).Select(r => (string)r.Payload["technologyPath"]).Distinct(StringComparer.Ordinal))
                {
                    var entry = FindTechnologyEntry(group, root, new JObject { ["technologyPath"] = path }, true);
                    var budget = new ScanBudget(500);
                    var warnings = new JArray();
                    var connections = TechnologyConnections(entry.Item, budget, warnings, entry.Path, out var coverage, new TechnologyReferenceReader(plc.Project, plc.Path));
                    items.Add(new JObject { ["name"] = entry.Item.Name, ["path"] = entry.Path, ["typeIdentifier"] = entry.Item.OfSystemLibElement,
                        ["version"] = entry.Item.OfSystemLibVersion?.ToString(), ["hardwareConnections"] = connections, ["hardwareConnectionCoverage"] = coverage,
                        ["warnings"] = warnings, ["truncated"] = budget.Truncated });
                }
                change.TechnologyAfter = new JObject { ["items"] = items };
            }
            catch (Exception error) { change.TechnologyAfter = new JObject { ["unresolved"] = true, ["reason"] = error.Message }; }
        }
    }
}
