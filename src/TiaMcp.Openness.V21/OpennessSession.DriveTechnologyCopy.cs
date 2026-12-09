#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;

namespace TiaMcp.Openness.V21
{
    // drive_copy_with_technology_objects (#371): one change kind that copies a drive device N times together with the technology
    // objects connected to it and binds each copy's objects to the copy's own drive. Prepare captures the relation graph
    // (technology_read slot rows matched by exact address to Startdrive telegrams, as technology_connection_catalog does) and
    // returns the plan of DriveTechnologyCopyRules: hardware_copy_device, one to_copy per object, to_connect rows. Apply runs those
    // steps through their own planners and apply paths (OpennessSession.HardwareCopy.cs, TechnologyCopy.cs,
    // TechnologyConnectionSet.cs) under the one checkpoint ChangeApply took, journals per-copy progress, and reads the whole graph
    // back. Nothing here copies or connects by itself.
    internal sealed partial class OpennessSession
    {
        private sealed class DriveTechnologyCopyContext
        {
            internal DriveTechnologyCopyRules.Request Request;
            internal PlcSelection Plc;
            internal List<DriveTechnologyCopyRules.TechnologyObject> Objects;
            internal List<TechnologyConnectionRules.CatalogTelegram> Telegrams;
            internal JArray Warnings;
            internal JObject Plan;
        }

        // Every technology object of the PLC (children included) with its slots as technology_read reports them and its encoder parameters.
        private static List<DriveTechnologyCopyRules.TechnologyObject> CaptureDriveTechnologyObjects(PlcSelection plc, JArray warnings)
        {
            var tree = plc.Software.TechnologicalObjectGroup;
            string root = plc.Path + "/technology";
            var budget = new ScanBudget(50000);
            var entries = TechnologyObjects(tree, root, budget).ToList();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "The PLC's technology objects cannot be listed completely, so the drive relation graph would be incomplete.");
            var byPath = entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
            var reader = new TechnologyReferenceReader(plc.Project, plc.Path);
            var result = new List<DriveTechnologyCopyRules.TechnologyObject>();
            foreach (var entry in entries)
            {
                string top = null;
                for (var current = entry; current.Composition != "TechnologicalObjects" && byPath.TryGetValue(current.OwnerPath, out var owner); current = owner) top = owner.Path;
                string language = null;
                try { language = entry.Item.ProgrammingLanguage.ToString(); } catch (EngineeringException) { }
                var row = new DriveTechnologyCopyRules.TechnologyObject
                {
                    Path = entry.Path, Name = entry.Item.Name, OwnerPath = entry.OwnerPath, Composition = entry.Composition, TopLevelPath = top,
                    Type = entry.Item.OfSystemLibElement, Version = entry.Item.OfSystemLibVersion?.ToString(), Number = entry.Item.Number,
                    SafetyReason = TechnologyCopyRules.SafetyReason(entry.Item.OfSystemLibElement, language), Protected = entry.Item.IsKnowHowProtected,
                };
                var slotBudget = new ScanBudget(500);
                var rowWarnings = new JArray();
                foreach (var connection in TechnologyConnections(entry.Item, slotBudget, rowWarnings, entry.Path, out _, reader).OfType<JObject>())
                {
                    var slot = TechnologyConnectionRules.SlotFromRow(entry.Path, connection);
                    int? index = null;
                    if (slot.Slot.StartsWith("sensor[", StringComparison.Ordinal) && int.TryParse(slot.Slot.Substring(7, slot.Slot.Length - 8), out int parsed)) index = parsed;
                    row.Slots.Add(new DriveTechnologyCopyRules.Slot { Name = slot.Slot, Role = (string)connection["role"], SensorIndex = index, Connected = slot.Connected,
                        InputBits = slot.InputBits, OutputBits = slot.OutputBits, Status = (string)connection["status"] });
                }
                if (slotBudget.Truncated) warnings.Add(new JObject { ["path"] = entry.Path, ["message"] = "The connection slots reached their read bound." });
                // Encoder activation and channel, as to_connect's sensorActivation and sensorChannel name them.
                var names = new List<string>();
                foreach (var slot in row.Slots.Where(s => s.Status != "notExposed"))
                    if (slot.Role == "sensor" || slot.Role == "encoder")
                        names.AddRange(new[] { TechnologyConnectionRules.ActivationParameter(slot.Role, slot.SensorIndex), TechnologyConnectionRules.ChannelParameter(slot.Role, slot.SensorIndex) });
                foreach (string name in names)
                {
                    JToken value;
                    try { value = ChangeScalar(ReadTechnologyParameterValue(entry.Item, name, false, out _, out _)); }
                    catch (BridgeException) { value = JValue.CreateNull(); }
                    catch (EngineeringException) { value = JValue.CreateNull(); }
                    row.Parameters[name] = value;
                }
                result.Add(row);
            }
            return result;
        }

        private List<TechnologyConnectionRules.CatalogTelegram> DriveTechnologyTelegrams(Project project, JArray warnings)
            => Startdrive(() => CatalogDriveTelegrams(project, warnings));

        private EngineeringChange DriveTechnologyStep(EngineeringChange parent, int index, string kind, JObject payload, JObject preview)
        {
            string directory = Path.Combine(parent.Directory, "steps", index + "-" + kind);
            Directory.CreateDirectory(directory);
            // The step shares the parent's readbacks, so its own progress rows (technology-copy-progress, technology-connection-progress)
            // land in the change journal; its own journal file only mirrors them.
            return new EngineeringChange
            {
                Id = parent.Id + "-step" + index, Kind = kind, Payload = payload, Preview = preview ?? new JObject(), Selector = parent.Selector,
                Directory = directory, Journal = Path.Combine(directory, "step-journal.json"), State = "applying", ProjectPath = parent.ProjectPath,
                ProjectName = parent.ProjectName, PreparedProcessId = parent.PreparedProcessId, Readbacks = parent.Readbacks,
            };
        }

        // Prepare and apply plan identically; apply rechecks the plan against the reviewed one before the first write.
        private DriveTechnologyCopyContext PlanDriveTechnologyCopy(EngineeringChange change, Project project, bool apply)
        {
            var request = DriveTechnologyCopyRules.Parse(change.Payload, apply);
            var plc = SelectPlc(change.Selector);
            // The device part is planned by hardware_copy_device's own planner: names, addresses, subnet, IO system, group.
            var devicePayload = (JObject)request.DevicePayload.DeepClone();
            if (apply) foreach (string field in DriveTechnologyCopyRules.RecordedFields) devicePayload[field] = change.Payload[field]?.DeepClone();
            var device = PlanDeviceCopy(DriveTechnologyStep(change, 0, DeviceCopyRules.Kind, devicePayload, null), project, apply);
            var source = new DriveTechnologyCopyRules.SourceDevice { DevicePath = device.Source.Path, HeadModuleName = device.SourceHead.Name, CopyDevicePaths = device.CopyPaths };
            var warnings = new JArray();
            var objects = CaptureDriveTechnologyObjects(plc, warnings);
            var telegrams = DriveTechnologyTelegrams(project, warnings);
            var sourceWarning = warnings.OfType<JObject>().FirstOrDefault(w => DriveTechnologyCopyRules.Under((string)w["path"], source.DevicePath) || w["path"] == null || w["path"].Type == JTokenType.Null);
            if (sourceWarning != null)
                throw new BridgeException("ObservationIncomplete", "The source drive's telegrams cannot be read completely (" + sourceWarning["message"] + "); the relation graph would be incomplete. Nothing was written.", new JObject { ["warnings"] = warnings });
            var tree = plc.Software.TechnologicalObjectGroup;
            string root = plc.Path + "/technology";
            var existing = TechnologyCopyInventory(plc, tree, root);
            var children = objects.Where(o => o.TopLevelPath == null).ToDictionary(o => o.Path,
                o => (IReadOnlyList<string>)objects.Where(c => c.TopLevelPath == o.Path).Select(c => c.Path.Substring(o.Path.Length + 1)).ToList(), StringComparer.Ordinal);
            var plan = DriveTechnologyCopyRules.Plan(request, source, objects, telegrams, existing, children);
            if (!apply)
            {
                // Native checks the plan cannot make: each source object and target group as to_copy resolves them, and every
                // explicit target that exists already (a target on a copied drive is resolved when its row is applied).
                var samples = new JObject();
                foreach (var step in ((JArray)plan["steps"]).OfType<JObject>().Where(s => (string)s["kind"] == "to_copy"))
                {
                    var context = ResolveTechnologyCopy(DriveTechnologyStep(change, step.Value<int>("index"), "to_copy", (JObject)step["payload"].DeepClone(), null), true);
                    samples[(string)step["payload"]["technologyPath"]] = new JArray(TechnologyCopySample(context.Source.Item, (JObject)step["payload"]));
                }
                foreach (var copy in request.Copies)
                    for (int j = 0; j < copy.Connections.Count; j++)
                    {
                        var row = (JObject)copy.Connections[j].DeepClone();
                        if (!TechnologyConnectionRules.TargetFields.Any(field => row[field] != null)) continue;
                        string hardware = row.Value<string>("hardwarePath") ?? row.Value<string>("inputHardwarePath");
                        if (hardware != null && source.CopyDevicePaths.Any(path => DriveTechnologyCopyRules.Under(hardware, path))) continue;
                        try
                        {
                            var entry = FindTechnologyEntry(tree, root, new JObject { ["technologyPath"] = row["technologyPath"].DeepClone() }, true);
                            PlanTechnologySlot(entry.Item, TechnologyConnectionSlot(entry.Item, row), project, plc, row);
                        }
                        catch (BridgeException error) { throw new BridgeException(error.Code, "copies[" + copy.Index + "].technologyConnections[" + j + "]: " + error.Message, error.Details); }
                    }
                plan["parameterSamples"] = samples;
            }
            plan["observationWarnings"] = warnings;
            return new DriveTechnologyCopyContext { Request = request, Plc = plc, Objects = objects, Telegrams = telegrams, Warnings = warnings, Plan = plan };
        }

        private void PrepareDriveTechnologyCopy(EngineeringChange change, Project project, JObject preview)
        {
            var context = PlanDriveTechnologyCopy(change, project, false);
            var plan = context.Plan;
            // The copy paths the preview names: the hardware preservation comparison and the apply recheck read them.
            change.Payload["copyDevicePaths"] = new JArray(((JArray)plan["copies"]).Select(c => c["devicePath"].DeepClone()));
            change.Payload["deletedDevicePaths"] = new JArray();
            preview["driveTechnologyCopy"] = plan;
            var effects = (JArray)preview["effects"];
            var warnings = (JArray)preview["warnings"];
            foreach (var copy in ((JArray)plan["copies"]).OfType<JObject>())
            {
                effects.Add(new JObject { ["createDevicePath"] = copy["devicePath"].DeepClone(), ["fromDevicePath"] = plan["source"]["devicePath"].DeepClone(), ["action"] = change.Kind });
                foreach (var target in ((JArray)copy["technologyObjects"]).OfType<JObject>())
                    effects.Add(new JObject { ["createTechnologyObject"] = target["name"].DeepClone(), ["technologyPath"] = target["technologyPath"].DeepClone(), ["number"] = target["number"].DeepClone(),
                        ["copyOf"] = target["sourceTechnologyPath"].DeepClone(), ["boundTo"] = copy["devicePath"].DeepClone(), ["action"] = change.Kind });
            }
            int steps = ((JArray)plan["steps"]).Count;
            warnings.Add("Runs " + steps + " steps of existing kinds under this change's one checkpoint: hardware_copy_device, one to_copy per technology object (copies are disconnected), then to_connect rows that bind each copy's slots to its own drive's telegram; every step reads back, then the whole relation graph is read again. A failure after the first write stops the change (DriveTechnologyCopyIncomplete, with per-copy progress); change_restore returns the checkpoint.");
            var skipped = (JArray)plan["skipped"];
            if (skipped.Count > 0)
                warnings.Add(skipped.Count + " technology object(s) connected to the source drive are not copied: " + string.Join(", ", skipped.Select(s => s["technologyPath"] + " (" + s["reason"] + ")")) + ". Safety objects are never copied; shared objects need includeSharedTo and sharedToTargetCopy.");
            foreach (var copy in ((JArray)plan["copies"]).OfType<JObject>())
                foreach (var target in ((JArray)copy["technologyObjects"]).OfType<JObject>().Where(t => ((JArray)t["strippedConnections"]).Count > 0))
                    warnings.Add(target["technologyPath"] + " (copy of a shared object) loses its connection(s) to another drive: " + string.Join(", ", target["strippedConnections"].Select(s => (string)s["slot"])) + "; the source keeps them.");
            if (((JArray)plan["observationWarnings"]).Count > 0)
                warnings.Add("Some connection or drive observations were incomplete outside the source drive (observationWarnings); slots that could not be read are classified unreadable, never guessed.");
            warnings.Add("Copies keep the source's drive configuration; TIA assigns the copied telegrams' I/O addresses, and the readback requires each copy's slot to match exactly its own drive's telegram. Safety settings of a drive are copied as configured, not accepted. A copied object is not validated motion behaviour.");
        }

        private void ApplyDriveTechnologyCopy(EngineeringChange change, Project project)
        {
            var context = PlanDriveTechnologyCopy(change, project, true);
            var reviewed = (JObject)change.Preview["driveTechnologyCopy"].DeepClone();
            var samples = (JObject)reviewed["parameterSamples"];
            reviewed.Remove("parameterSamples");
            if (!JToken.DeepEquals(context.Plan, reviewed))
                throw new BridgeException("PreviewStale", "The relation graph or the copy plan differs from the reviewed preview; prepare the change again. Nothing was written.");
            var plan = context.Plan;
            var steps = ((JArray)plan["steps"]).OfType<JObject>().ToList();
            var progress = new JObject
            {
                ["role"] = "drive-technology-copy-progress", ["sourceDevicePath"] = plan["source"]["devicePath"].DeepClone(),
                ["steps"] = new JArray(steps.Select(s => new JObject { ["index"] = s["index"].DeepClone(), ["kind"] = s["kind"].DeepClone(), ["state"] = "pending" })),
                ["copies"] = new JArray(((JArray)plan["copies"]).OfType<JObject>().Select(c => new JObject
                {
                    ["index"] = c["index"].DeepClone(), ["name"] = c["name"].DeepClone(), ["devicePath"] = c["devicePath"].DeepClone(), ["device"] = "pending",
                    ["technologyObjects"] = new JArray(((JArray)c["technologyObjects"]).OfType<JObject>().Select(t => new JObject
                        { ["technologyPath"] = t["technologyPath"].DeepClone(), ["sourceTechnologyPath"] = t["sourceTechnologyPath"].DeepClone(), ["state"] = "pending" })),
                })),
                ["restore"] = "Until outcome reads verified the project may hold a partial copy: call change_restore with this changeId to return to the checkpoint; do not repeat the change first.",
            };
            change.Readbacks.Add(progress);
            WriteChangeJournal(change);
            var copyRows = ((JArray)progress["copies"]).OfType<JObject>().ToList();
            void Objects(Func<JObject, bool> match, string state)
            {
                foreach (var row in copyRows.SelectMany(c => ((JArray)c["technologyObjects"]).OfType<JObject>()).Where(match)) row["state"] = state;
            }
            int current = 0;
            string stage = "deviceCopy";
            try
            {
                foreach (var step in steps)
                {
                    current = step.Value<int>("index");
                    var stepRow = (JObject)progress["steps"][current];
                    stepRow["state"] = "running";
                    WriteChangeJournal(change);
                    string kind = (string)step["kind"];
                    var payload = (JObject)step["payload"].DeepClone();
                    EngineeringChange sub;
                    if (kind == DeviceCopyRules.Kind)
                    {
                        stage = "deviceCopy";
                        foreach (string field in DriveTechnologyCopyRules.RecordedFields) payload[field] = change.Payload[field].DeepClone();
                        sub = DriveTechnologyStep(change, current, kind, payload, null);
                        change.Readbacks.Add(new JObject { ["role"] = "device-copy-readback", ["copy"] = ApplyDeviceCopy(sub, project) });
                        foreach (var copy in copyRows) copy["device"] = "verified";
                        // Before any connection: every telegram a row names exists on its copy, alone at its addresses.
                        stage = "copyTelegrams";
                        var telegrams = DriveTechnologyTelegrams(project, new JArray());
                        var mismatches = DriveTechnologyCopyRules.CheckCopyTelegrams(plan, telegrams);
                        if (mismatches.Count > 0)
                            throw new BridgeException("MutationVerificationFailed", "A copied drive's telegram does not match the plan or shares its addresses with another telegram, first: " + mismatches[0].ToString(Newtonsoft.Json.Formatting.None) + ".",
                                new JObject { ["mismatches"] = mismatches });
                    }
                    else if (kind == "to_copy")
                    {
                        stage = "technologyCopy";
                        string sourcePath = (string)payload["technologyPath"];
                        sub = DriveTechnologyStep(change, current, kind, payload, null);
                        // The objects copied by earlier steps now exist, so to_copy's own plan must equal the reviewed one.
                        var fresh = ResolveTechnologyCopy(sub, false).Plan;
                        if (!JToken.DeepEquals(fresh["copies"], step["plan"]["copies"]) || !JToken.DeepEquals(fresh["replaces"], step["plan"]["replaces"]))
                            throw new BridgeException("MutationVerificationFailed", "to_copy of " + sourcePath + " plans other names or numbers than the reviewed step (" + fresh["copies"].ToString(Newtonsoft.Json.Formatting.None) + ").",
                                new JObject { ["reviewed"] = step["plan"].DeepClone(), ["observed"] = fresh.DeepClone() });
                        sub.Preview = new JObject { ["technologyCopy"] = new JObject { ["plan"] = fresh, ["parameterSample"] = samples?[sourcePath]?.DeepClone() ?? new JArray() } };
                        ApplyTechnologyCopy(sub, project);
                        Objects(row => (string)row["sourceTechnologyPath"] == sourcePath, "copied");
                    }
                    else
                    {
                        stage = "connect";
                        sub = DriveTechnologyStep(change, current, kind, payload, new JObject { ["connectionPlan"] = new JObject { ["rows"] = step["expectedActions"].DeepClone() } });
                        ApplyTechnologyConnectionRows(sub, project);
                        var paths = new HashSet<string>(((JArray)payload["connections"]).Select(r => (string)r["technologyPath"]), StringComparer.Ordinal);
                        Objects(row => paths.Contains((string)row["technologyPath"]), "connected");
                    }
                    foreach (var name in sub.Stages.Values<string>()) change.Stages.Add("step" + current + "_" + name);
                    stepRow["state"] = "verified";
                    change.Stages.Add("drive_technology_copy_step_" + current + "_verified");
                    WriteChangeJournal(change);
                }
                // The whole graph again: every copy bound to its own drive by exact address, nothing else connected, sources unchanged.
                stage = "readback";
                current = -1;
                var warnings = new JArray();
                var after = CaptureDriveTechnologyObjects(context.Plc, warnings);
                var telegramsAfter = DriveTechnologyTelegrams(project, warnings);
                var verification = DriveTechnologyCopyRules.Verify(plan, context.Objects, context.Telegrams, after, telegramsAfter);
                verification["role"] = "drive-technology-copy-readback";
                verification["observationWarnings"] = warnings;
                change.Readbacks.Add(verification);
                foreach (var copy in ((JArray)verification["copies"]).OfType<JObject>())
                    foreach (var row in ((JArray)copy["technologyObjects"]).OfType<JObject>())
                        Objects(p => (string)p["technologyPath"] == (string)row["technologyPath"], row.Value<bool>("verified") ? "verified" : "readbackMismatch");
                var found = (JArray)verification["mismatches"];
                if (found.Count > 0)
                    throw new BridgeException("MutationVerificationFailed", found.Count + " relation-graph readback field(s) differ from the plan, first: " + found[0].ToString(Newtonsoft.Json.Formatting.None) + ". Restore the checkpoint.",
                        new JObject { ["mismatches"] = found.DeepClone() });
                progress["outcome"] = "verified";
                change.Stages.Add("drive_technology_copy_verified");
                change.TechnologyAfter = new JObject { ["sourceDevicePath"] = plan["source"]["devicePath"].DeepClone(), ["copies"] = verification["copies"].DeepClone() };
                WriteChangeJournal(change);
            }
            catch (Exception error)
            {
                progress["outcome"] = "failed";
                if (current >= 0 && current < steps.Count) progress["steps"][current]["state"] = "failed";
                foreach (var row in ((JArray)progress["steps"]).OfType<JObject>().Where(r => (string)r["state"] == "pending")) row["state"] = "notStarted";
                foreach (var copy in copyRows.Where(c => (string)c["device"] == "pending")) copy["device"] = stage == "deviceCopy" ? "unknown" : "notStarted";
                var cause = new JObject { ["code"] = (error as BridgeException)?.Code ?? "EngineeringError", ["message"] = error.Message, ["details"] = (error as BridgeException)?.Details?.DeepClone() };
                progress["failure"] = new JObject { ["stage"] = stage, ["step"] = current < 0 ? null : (JToken)current, ["cause"] = cause };
                WriteChangeJournal(change);
                var details = new JObject { ["progress"] = progress.DeepClone(), ["failedStep"] = current < 0 ? null : (JToken)current, ["stage"] = stage, ["cause"] = cause,
                    ["remediation"] = "The project is partially changed. Call change_restore with this changeId to return to the checkpoint; do not repeat the change first." };
                string summary = " Per-copy progress: " + string.Join("; ", copyRows.Select(c => c["name"] + " device " + c["device"] + ", " + string.Join(", ",
                    ((JArray)c["technologyObjects"]).Select(t => t["technologyPath"].ToString().Split('/').Last() + " " + t["state"])))) + ". Restore the checkpoint.";
                if (stage == "readback" || stage == "copyTelegrams") throw new BridgeException("MutationVerificationFailed", error.Message + summary, details);
                throw new BridgeException("DriveTechnologyCopyIncomplete", "The drive copy with technology objects stopped at step " + current + " (" + stage + "): " + error.Message + summary, details);
            }
        }

        // The fingerprint: every device, subnet and group (as hardware_copy_device), every technology object with its slot states and
        // encoder parameters, every drive telegram with its addresses, and every DB number in use.
        private JObject DriveTechnologyCopyFingerprint(EngineeringChange change, Project project)
        {
            var plc = SelectPlc(change.Selector);
            var warnings = new JArray();
            var objects = CaptureDriveTechnologyObjects(plc, warnings);
            var telegrams = DriveTechnologyTelegrams(project, warnings);
            var blocks = TechnologyCopyBlocks(plc);
            return new JObject
            {
                ["deviceCopy"] = DeviceCopyFingerprint(project),
                ["technologyObjects"] = new JArray(objects.Select(o => (object)new JObject { ["path"] = o.Path, ["name"] = o.Name, ["number"] = o.Number, ["type"] = o.Type, ["version"] = o.Version,
                    ["slots"] = new JArray(o.Slots.Select(s => (object)new JArray(s.Name, s.Status, s.Connected, s.InputBits, s.OutputBits)).ToArray()), ["parameters"] = o.Parameters.DeepClone() }).ToArray()),
                ["telegrams"] = new JArray(telegrams.Select(t => (object)new JArray(t.Key, t.Type, t.Number, t.InputByte, t.OutputByte)).ToArray()),
                ["dataBlockNumbers"] = new JArray(blocks.Where(block => block.Number != null).OrderBy(block => block.Number).ThenBy(block => block.Path, StringComparer.Ordinal)
                    .Select(block => new JArray(block.Number, block.Path))),
                ["technologyGroups"] = new JArray(EngineeringGroupPaths(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", 0)),
                ["warnings"] = warnings.Count,
            };
        }
    }
}
