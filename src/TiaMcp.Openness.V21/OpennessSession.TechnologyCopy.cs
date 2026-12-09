#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;

namespace TiaMcp.Openness.V21
{
    // to_copy (#355): N configured copies of one technology object in one checkpointed change. One temporary master copy of the
    // source in the project library, TechnologicalInstanceDBComposition.CreateFrom(master, Rename) per copy, then the planned name,
    // AutoNumber=false and the planned DB number (children CreateFrom copies with it get planned numbers too), the hardware
    // connections CreateFrom reproduces disconnected unless keepDriveConnection, sampled parameters compared with the source, and a
    // native readback. The master copy is always deleted. A failed copy stops the change (recovery_required, change_restore); the
    // journal's technology-copy-progress row says which copies were created. The pure rules are in TechnologyCopyRules.
    internal sealed partial class OpennessSession
    {
        private sealed class TechnologyCopyContext
        {
            internal PlcSelection Plc;
            internal TechnologyEntry Source;
            internal List<TechnologyEntry> SourceChildren;
            internal string RootPath, TargetGroupPath, TargetOwnerPath, TargetComposition, CreateGroupName;
            internal TechnologicalInstanceDBGroup TargetGroup, CreateGroupParent;
            internal JObject Plan;
        }

        private static readonly HashSet<string> TechnologyCopyNameAttribute = new HashSet<string>(new[] { "Name" }, StringComparer.Ordinal);

        private TechnologyCopyContext ResolveTechnologyCopy(EngineeringChange change, bool bind)
        {
            var payload = change.Payload;
            TechnologyCopyRules.ValidatePayload(payload);
            var plc = SelectPlc(change.Selector);
            var tree = plc.Software.TechnologicalObjectGroup;
            string root = plc.Path + "/technology";
            var source = bind ? BindTechnologySelection(tree, root, payload)
                : FindTechnologyEntry(tree, root, new JObject { ["technologyPath"] = payload["technologyPath"].DeepClone() }, true);
            var item = source.Item;
            string type = item.OfSystemLibElement;
            Version version = item.OfSystemLibVersion;
            if (string.IsNullOrEmpty(type) || version == null) throw new BridgeException("UnsupportedCapability", "The source technology object's type and version cannot be read.");
            string language = null;
            try { language = item.ProgrammingLanguage.ToString(); } catch (EngineeringException) { }
            string safety = TechnologyCopyRules.SafetyReason(type, language);
            if (safety != null) throw new BridgeException("SafetyBoundary", safety + " Safety technology objects are never copied.");
            if (item.IsKnowHowProtected) throw new BridgeException("ProtectedObject", "A know-how protected technology object is not copied.");
            var context = new TechnologyCopyContext { Plc = plc, Source = source, RootPath = root };
            var budget = new ScanBudget(50000);
            context.SourceChildren = TechnologyTree(source, budget, 0).Skip(1).ToList();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "The source's child objects cannot be listed completely.");
            if (source.Composition == "TechnologicalObjects")
            {
                if (!(item.Parent is TechnologicalInstanceDBGroup)) throw new BridgeException("UnsupportedCapability", "The source's parent is not a technology object group.");
                context.TargetGroupPath = payload.Value<string>("targetGroupPath") ?? source.OwnerPath;
                var names = TechnologyCopyRules.GroupSegments(root, context.TargetGroupPath);
                bool create = TechnologyCopyRules.Flag(payload, "createTargetGroup");
                var parent = TechnologyGroupAt(tree, create ? names.Take(names.Length - 1) : names);
                if (create)
                {
                    if (names.Length == 0) throw new BridgeException("InvalidRequest", "createTargetGroup cannot create the technology root.");
                    if (parent == null) throw new BridgeException("GroupNotFound", "The parent group of targetGroupPath does not exist; createTargetGroup creates only its last group.");
                    context.CreateGroupName = names[names.Length - 1];
                    if (parent.Groups.Any(group => string.Equals(group.Name, context.CreateGroupName, StringComparison.OrdinalIgnoreCase)))
                        throw new BridgeException("ObjectExists", "The technology group " + context.CreateGroupName + " already exists; leave createTargetGroup out to copy into it.");
                    context.CreateGroupParent = parent;
                }
                else
                {
                    context.TargetGroup = parent ?? throw new BridgeException("GroupNotFound", "targetGroupPath names no existing technology object group: " + context.TargetGroupPath);
                    // The root's runtime type is not TechnologicalInstanceDBSystemGroup in V21 (native, 9 December 2026), so the root is
                    // recognised by its path; any group below it must be a user group.
                    if (names.Length > 0 && !(context.TargetGroup is TechnologicalInstanceDBUserGroup))
                        throw new BridgeException("GeneratedObject", "Copies go into the technology root or a user group only; " + context.TargetGroupPath + " is a " + context.TargetGroup.GetType().Name + ".");
                }
                context.TargetComposition = "TechnologicalObjects";
            }
            else
            {
                // A child (output cam, cam track, measuring input) is copied inside its own owner.
                if (payload["targetGroupPath"] != null || payload["createTargetGroup"] != null)
                    throw new BridgeException("InvalidRequest", "A child technology object is copied inside its owner; targetGroupPath applies to top-level objects only.");
                context.TargetOwnerPath = source.OwnerPath;
                context.TargetComposition = source.Composition;
                context.TargetGroupPath = source.OwnerPath + "/children/" + source.Composition;
            }
            var existing = TechnologyCopyInventory(plc, tree, root);
            context.Plan = TechnologyCopyRules.Plan(payload, item.Name, source.Path, existing,
                context.SourceChildren.Select(child => child.Path.Substring(source.Path.Length + 1)).ToList());
            foreach (var copy in ((JArray)context.Plan["copies"]).OfType<JObject>())
                copy["technologyPath"] = TechnologyCopyPath(context, copy.Value<string>("name"));
            return context;
        }

        private static string TechnologyCopyPath(TechnologyCopyContext context, string name)
            => (context.TargetComposition == "TechnologicalObjects" ? context.TargetGroupPath : context.TargetOwnerPath + "/children/" + context.TargetComposition) + "/" + Uri.EscapeDataString(name);

        private static TechnologicalInstanceDBGroup TechnologyGroupAt(TechnologicalInstanceDBGroup root, IEnumerable<string> names)
        {
            var group = root;
            foreach (string name in names)
            {
                var matches = group.Groups.Where(child => string.Equals(child.Name, name, StringComparison.Ordinal)).Take(2).ToArray();
                if (matches.Length != 1) return null;
                group = matches[0];
            }
            return group;
        }

        // Every technology object (children included) and every block of every scope with its DB number. The blocks come from one
        // BatchBlockIndex walk (OpennessSession.BatchLookups.cs), the same index block_number_set's collision check reads.
        private static List<TechnologyCopyRules.ExistingObject> TechnologyCopyInventory(PlcSelection plc, TechnologicalInstanceDBGroup tree, string root)
        {
            var rows = new List<TechnologyCopyRules.ExistingObject>();
            var budget = new ScanBudget(50000);
            foreach (var entry in TechnologyObjects(tree, root, budget))
            {
                string language = null;
                try { language = entry.Item.ProgrammingLanguage.ToString(); } catch (EngineeringException) { }
                rows.Add(new TechnologyCopyRules.ExistingObject { Name = entry.Item.Name, Path = entry.Path, Number = entry.Item.Number,
                    Kind = entry.Composition == "TechnologicalObjects" ? "technology" : "technologyChild",
                    Safety = TechnologyCopyRules.SafetyReason(entry.Item.OfSystemLibElement, language) != null });
            }
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "The technology objects cannot be listed completely.");
            foreach (var block in TechnologyCopyBlocks(plc))
                rows.Add(new TechnologyCopyRules.ExistingObject { Name = block.Name, Path = block.Path, Kind = "block", Number = block.Number });
            return rows;
        }

        private sealed class TechnologyCopyBlock { internal string Name, Path; internal int? Number; }

        private static List<TechnologyCopyBlock> TechnologyCopyBlocks(PlcSelection plc)
        {
            // Inside an enclosing batch the existing index is reused; otherwise one is built for this read and dropped after it.
            BatchLookupScope scope = _batchLookups != null && ReferenceEquals(_batchLookups.Project, plc.Project) ? null : BeginBatchLookups(plc.Project);
            try
            {
                var index = CachedBlocks(plc) ?? throw new BridgeException("TraversalLimit", "The PLC's blocks cannot be listed completely, so free DB numbers cannot be established.");
                return index.All.Select(row => new TechnologyCopyBlock { Name = row.Name, Path = row.Path,
                    Number = row.NumberKind == "DB" ? (int?)index.Number(row) : null }).ToList();
            }
            finally { scope?.Dispose(); }
        }

        private void PrepareTechnologyCopy(EngineeringChange change, JObject preview, JArray effects)
        {
            var context = ResolveTechnologyCopy(change, true);
            var payload = change.Payload;
            var source = context.Source;
            change.TechnologyPath = source.Path;
            bool keep = TechnologyCopyRules.Flag(payload, "keepDriveConnection");
            var reader = new TechnologyReferenceReader(context.Plc.Project, context.Plc.Path);
            var connectionWarnings = new JArray();
            var connections = TechnologyCopyConnections(new[] { source }.Concat(context.SourceChildren), connectionWarnings, reader);
            var connected = new JArray(connections.OfType<JObject>().Where(TechnologyRowConnected).Select(row => new JObject {
                ["technologyPath"] = row["technologyPath"], ["role"] = row["role"], ["observationPath"] = row["observationPath"] }));
            var warnings = (JArray)preview["warnings"];
            var sample = TechnologyCopySample(source.Item, payload);
            var copies = (JArray)context.Plan["copies"];
            preview["technologyCopy"] = new JObject
            {
                ["source"] = new JObject { ["technologyPath"] = source.Path, ["name"] = source.Item.Name, ["typeIdentifier"] = source.Item.OfSystemLibElement,
                    ["version"] = source.Item.OfSystemLibVersion.ToString(), ["number"] = source.Item.Number, ["composition"] = source.Composition, ["ownerPath"] = source.OwnerPath,
                    ["children"] = new JArray(context.SourceChildren.Select(child => new JObject { ["technologyPath"] = child.Path, ["name"] = child.Item.Name,
                        ["typeIdentifier"] = child.Item.OfSystemLibElement, ["number"] = child.Item.Number })) },
                ["target"] = new JObject { ["groupPath"] = context.TargetGroupPath, ["composition"] = context.TargetComposition, ["ownerPath"] = context.TargetOwnerPath,
                    ["createGroup"] = context.CreateGroupName != null },
                ["plan"] = context.Plan.DeepClone(),
                ["keepDriveConnection"] = keep,
                ["driveConnectionPresent"] = connected.Count > 0,
                ["connectedSlots"] = connected,
                ["connectionsBefore"] = new JObject { ["rows"] = connections, ["warnings"] = connectionWarnings },
                ["parameterSample"] = new JArray(sample),
                ["masterCopy"] = "A temporary master copy of the source is created in the project library root and deleted after the copies, also when a copy fails."
            };
            foreach (var replaced in ((JArray)context.Plan["replaces"]).OfType<JObject>())
                effects.Add(new JObject { ["deleteTechnologyObject"] = replaced["name"], ["technologyPath"] = replaced["technologyPath"], ["reason"] = "replaceExisting" });
            if (context.CreateGroupName != null) effects.Add(new JObject { ["createTechnologyGroup"] = context.CreateGroupName, ["groupPath"] = context.TargetGroupPath });
            foreach (var copy in copies.OfType<JObject>())
                effects.Add(new JObject { ["createTechnologyObject"] = copy["name"], ["technologyPath"] = copy["technologyPath"], ["number"] = copy["number"],
                    ["numberSource"] = copy["numberSource"], ["copyOf"] = source.Path });
            warnings.Add("Each copy is created from a temporary project-library master copy of the source (CreateFrom), renamed, set to AutoNumber=false and given the DB number listed here; " +
                "the master copy is deleted afterwards. Same project only; the PLC program that calls the source is not copied.");
            if (context.SourceChildren.Count > 0)
                warnings.Add("The source has " + context.SourceChildren.Count + " child object(s); CreateFrom copies them with each copy under names TIA chooses, and they take the DB numbers listed under plan.copies[].children.");
            if (connected.Count > 0 && !keep)
                warnings.Add("The source has " + connected.Count + " connected hardware slot(s). CreateFrom reproduces them; apply disconnects every one on each copy and its children and reads IsConnected=false back. " +
                    "A real axis or encoder does not compile unconnected: apply with compile=false, then connect each copy (to_connect) before compiling.");
            if (keep)
                warnings.Add("keepDriveConnection: every copy keeps the source's drive and hardware connections, so several objects share one drive or encoder. TIA may refuse to compile that; it is never a valid machine configuration by itself.");
            if (((JArray)context.Plan["replaces"]).Count > 0)
                warnings.Add("replaceExisting deletes the listed technology objects (with their children) before the copies are created; references to them are not rebound.");
            warnings.Add("A copied technology object is not validated motion behaviour; compilation is engineering evidence only.");
        }

        // Sampled parameter names: the request's compareParameters, else TechnologyCopyRules.ParameterSample over the source in native order.
        private static List<string> TechnologyCopySample(TechnologicalInstanceDB source, JObject payload)
        {
            if (payload["compareParameters"] is JArray requested)
            {
                foreach (string name in requested.Values<string>()) ReadTechnologyParameterValue(source, name, false, out _, out _);
                return requested.Values<string>().ToList();
            }
            var sample = new TechnologyCopyRules.ParameterSample();
            int visited = 0;
            foreach (var parameter in source.Parameters)
            {
                if (++visited > 5000) break;
                string name = parameter.Name;
                if (IsSensitiveAttribute(name ?? "")) continue;
                if (sample.Offer(name, TechnologyParameterInfo(parameter, InspectionValue).Value<string>("valueStatus"))) break;
            }
            return sample.Names;
        }

        private static JArray TechnologyCopyParameters(TechnologicalInstanceDB technology, IEnumerable<string> names)
            => new JArray(names.Select(name =>
            {
                var parameter = technology.Parameters.Find(name);
                return parameter == null || !string.Equals(parameter.Name, name, StringComparison.Ordinal)
                    ? new JObject { ["name"] = name, ["valueStatus"] = "notFound", ["valueCaptured"] = false, ["valueComplete"] = false }
                    : TechnologyParameterInfo(parameter, InspectionValue);
            }));

        private static JArray TechnologyCopyConnections(IEnumerable<TechnologyEntry> entries, JArray warnings, TechnologyReferenceReader reader)
        {
            var rows = new JArray();
            var budget = new ScanBudget(5000);
            foreach (var entry in entries)
                foreach (var row in TechnologyConnections(entry.Item, budget, warnings, entry.Path, out _, reader).OfType<JObject>())
                {
                    row["technologyPath"] = entry.Path;
                    rows.Add(row);
                }
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "The technology connections cannot be read completely.");
            return rows;
        }

        private static bool TechnologyRowConnected(JObject row) => row["isConnected"]?.Type == JTokenType.Boolean && row.Value<bool>("isConnected");

        // Every hardware connection slot of one technology object, in the order apply disconnects them: sensors and torque before the actor.
        private static IEnumerable<KeyValuePair<string, object>> TechnologyCopySlots(TechnologicalInstanceDB technology)
        {
            var axis = technology.GetService<AxisHardwareConnectionProvider>();
            if (axis != null)
            {
                int index = 0;
                foreach (var sensor in axis.SensorInterface ?? Enumerable.Empty<AxisEncoderHardwareConnectionInterface>())
                {
                    if (sensor != null) yield return new KeyValuePair<string, object>("sensor/" + index, sensor);
                    index++;
                }
                if (axis.TorqueInterface != null) yield return new KeyValuePair<string, object>("torque", axis.TorqueInterface);
                if (axis.ActorInterface != null) yield return new KeyValuePair<string, object>("actor", axis.ActorInterface);
            }
            var encoder = technology.GetService<EncoderHardwareConnectionProvider>()?.SensorInterface;
            if (encoder != null) yield return new KeyValuePair<string, object>("encoder", encoder);
            var measuring = technology.GetService<MeasuringInputHardwareConnectionProvider>();
            if (measuring != null) yield return new KeyValuePair<string, object>("measuringInput", measuring);
            var output = technology.GetService<OutputCamHardwareConnectionProvider>();
            if (output != null) yield return new KeyValuePair<string, object>("outputCam", output);
        }

        private static JArray DisconnectTechnologyCopy(IEnumerable<TechnologyEntry> entries)
        {
            var rows = new JArray();
            foreach (var entry in entries)
                foreach (var slot in TechnologyCopySlots(entry.Item).ToList())
                {
                    if (!TechnologySlotConnected(slot.Value)) continue;
                    if (slot.Value is AxisEncoderHardwareConnectionInterface axis) axis.Disconnect();
                    else if (slot.Value is TorqueHardwareConnectionInterface torque) torque.Disconnect();
                    else if (slot.Value is MeasuringInputHardwareConnectionProvider measuring) measuring.Disconnect();
                    else ((OutputCamHardwareConnectionProvider)slot.Value).Disconnect();
                    if (TechnologySlotConnected(slot.Value))
                        throw new BridgeException("MutationVerificationFailed", "The " + slot.Key + " connection of " + entry.Path + " still reports connected after Disconnect; checkpoint recovery is required.");
                    rows.Add(new JObject { ["technologyPath"] = entry.Path, ["slot"] = slot.Key, ["isConnected"] = false });
                }
            return rows;
        }

        private void ApplyTechnologyCopy(EngineeringChange change, Project project)
        {
            var context = ResolveTechnologyCopy(change, false);
            var preview = (JObject)change.Preview["technologyCopy"];
            if (!JToken.DeepEquals(context.Plan, preview["plan"]))
                throw new BridgeException("PreviewStale", "The copy plan (names, numbers, replaced objects) differs from the preview; prepare the change again. Nothing was written.");
            bool keep = TechnologyCopyRules.Flag(change.Payload, "keepDriveConnection");
            var sample = preview["parameterSample"].Values<string>().ToList();
            var source = context.Source;
            var progress = new JObject { ["role"] = "technology-copy-progress", ["sourcePath"] = source.Path, ["masterCopy"] = null,
                ["deletions"] = new JArray(((JArray)context.Plan["replaces"]).OfType<JObject>().Select(row => new JObject { ["technologyPath"] = row["technologyPath"], ["state"] = "pending" })),
                ["group"] = context.CreateGroupName == null ? null : new JObject { ["groupPath"] = context.TargetGroupPath, ["state"] = "pending" },
                ["copies"] = new JArray(((JArray)context.Plan["copies"]).OfType<JObject>().Select(copy => new JObject { ["index"] = copy["index"], ["name"] = copy["name"],
                    ["technologyPath"] = copy["technologyPath"], ["number"] = copy["number"], ["state"] = "pending" })),
                ["restore"] = "Until every copy reads completed and the master copy deleted, the project holds a partial copy: call change_restore with this changeId to return to the checkpoint." };
            change.Readbacks.Add(progress);
            WriteChangeJournal(change);
            var tree = context.Plc.Software.TechnologicalObjectGroup;
            foreach (var deletion in ((JArray)progress["deletions"]).OfType<JObject>())
            {
                DeleteTechnologySelection(tree, context.RootPath, new JObject { ["technologyPath"] = deletion["technologyPath"].DeepClone() });
                deletion["state"] = "deleted";
                change.Stages.Add("technology_copy_replaced_object_deleted");
                WriteChangeJournal(change);
            }
            var group = context.TargetGroup;
            if (context.CreateGroupName != null)
            {
                group = context.CreateGroupParent.Groups.Create(context.CreateGroupName);
                if (!string.Equals(group.Name, context.CreateGroupName, StringComparison.Ordinal))
                    throw new BridgeException("MutationVerificationFailed", "The created technology group reads back as " + group.Name + "; checkpoint recovery is required.");
                progress["group"]["state"] = "created";
                change.Stages.Add("technology_copy_group_created");
                WriteChangeJournal(change);
            }
            TechnologicalInstanceDBComposition composition;
            if (context.TargetComposition == "TechnologicalObjects") composition = group.TechnologicalObjects;
            else
            {
                var owner = FindTechnologyEntry(tree, context.RootPath, new JObject { ["technologyPath"] = context.TargetOwnerPath }, true);
                var container = owner.Item.GetService<OutputCamMeasuringInputContainer>() ?? throw new BridgeException("UnsupportedCapability", "The owner exposes no OutputCamMeasuringInputContainer.");
                composition = context.TargetComposition == "OutputCams" ? container.OutputCams : container.MeasuringInputs;
            }
            var masters = project.ProjectLibrary.MasterCopyFolder.MasterCopies;
            var mastersBefore = masters.Select(master => master.Name).ToList();
            MasterCopy masterCopy = null;
            Exception primary = null;
            var readbacks = new JArray();
            try
            {
                masterCopy = masters.Create((IMasterCopySource)source.Item);
                progress["masterCopy"] = new JObject { ["name"] = masterCopy.Name, ["state"] = "created" };
                change.Stages.Add("technology_copy_master_created");
                WriteChangeJournal(change);
                foreach (var row in ((JArray)progress["copies"]).OfType<JObject>())
                {
                    var planned = ((JArray)context.Plan["copies"]).OfType<JObject>().First(copy => copy.Value<int>("index") == row.Value<int>("index"));
                    try { readbacks.Add(CopyTechnologyObject(change, context, composition, masterCopy, planned, row, keep, sample)); }
                    catch (Exception error)
                    {
                        row["state"] = "failed";
                        row["failure"] = error.Message;
                        foreach (var later in ((JArray)progress["copies"]).OfType<JObject>().Where(other => other.Value<string>("state") == "pending")) later["state"] = "notStarted";
                        WriteChangeJournal(change);
                        throw new BridgeException((error as BridgeException)?.Code ?? "EngineeringError",
                            "copies[" + row.Value<int>("index") + "] (" + row.Value<string>("name") + ") failed: " + error.Message + " No later copy was started; the copies before it exist until change_restore returns the project to its checkpoint.");
                    }
                }
            }
            catch (Exception error) { primary = error; }
            finally
            {
                if (masterCopy != null)
                {
                    try
                    {
                        masterCopy.Delete();
                        progress["masterCopy"]["state"] = "deleted";
                        change.Stages.Add("technology_copy_master_deleted");
                    }
                    catch (Exception error)
                    {
                        progress["masterCopy"]["state"] = "deleteFailed";
                        progress["masterCopy"]["failure"] = error.Message;
                        primary = primary ?? new BridgeException("MutationVerificationFailed", "The temporary master copy could not be deleted: " + error.Message + " Checkpoint recovery is required.");
                    }
                }
                var mastersAfter = masters.Select(master => master.Name).ToList();
                if (primary == null && !mastersAfter.SequenceEqual(mastersBefore))
                    primary = new BridgeException("MutationVerificationFailed", "The project library's master copies differ from before the copy; checkpoint recovery is required.");
                WriteChangeJournal(change);
            }
            if (primary != null) throw primary is BridgeException ? primary : new BridgeException("EngineeringError", primary.Message);
            // Every copy again, after the master copy is gone: exact path, name, number and connection state.
            foreach (var readback in readbacks.OfType<JObject>())
            {
                var entry = FindTechnologyEntry(tree, context.RootPath, new JObject { ["technologyPath"] = readback["technologyPath"].DeepClone() }, false)
                    ?? throw new BridgeException("MutationVerificationFailed", "The copy " + readback["technologyPath"] + " is not found after the master copy was deleted.");
                if (entry.Item.Number != readback.Value<int>("number") || !string.Equals(entry.Item.Name, readback.Value<string>("name"), StringComparison.Ordinal))
                    throw new BridgeException("MutationVerificationFailed", "The copy " + readback["technologyPath"] + " changed after the master copy was deleted.");
            }
            change.Stages.Add("technology_copies_verified");
            var result = new JObject { ["role"] = "technology-copy-readback", ["sourcePath"] = source.Path, ["keepDriveConnection"] = keep, ["copies"] = readbacks };
            change.Readbacks.Add(result);
            change.TechnologyAfter = new JObject { ["copies"] = readbacks.DeepClone(), ["sourcePath"] = source.Path };
        }

        private JObject CopyTechnologyObject(EngineeringChange change, TechnologyCopyContext context, TechnologicalInstanceDBComposition composition, MasterCopy master,
            JObject planned, JObject row, bool keep, List<string> sample)
        {
            int index = planned.Value<int>("index");
            string name = planned.Value<string>("name"), path = planned.Value<string>("technologyPath");
            row["state"] = "dispatching";
            WriteChangeJournal(change);
            var created = composition.CreateFrom(master, MasterCopyMode.Rename);
            row["createdAs"] = created.Name;
            row["state"] = "created";
            change.Stages.Add("technology_copy_" + index + "_created");
            WriteChangeJournal(change);
            created.Name = name;
            if (!string.Equals(created.Name, name, StringComparison.Ordinal))
                throw new BridgeException("MutationVerificationFailed", "The copy reads back the name " + created.Name + " instead of " + name + ".");
            var entry = FindTechnologyEntry(context.Plc.Software.TechnologicalObjectGroup, context.RootPath, new JObject { ["technologyPath"] = path }, false)
                ?? throw new BridgeException("MutationVerificationFailed", "The renamed copy is not found at " + path + ".");
            var budget = new ScanBudget(50000);
            var children = TechnologyTree(entry, budget, 0).Skip(1).ToList();
            var plannedChildren = (planned["children"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            if (children.Count != plannedChildren.Count || children.Where((child, c) => child.Path.Substring(entry.Path.Length + 1).Split('/')[1]
                    != plannedChildren[c].Value<string>("sourceChild").Split('/')[1]).Any())
                throw new BridgeException("MutationVerificationFailed", "The copy has " + children.Count + " child object(s) where the source has " + plannedChildren.Count + "; checkpoint recovery is required.");
            // The copy and its children carry TIA's automatic numbers now. Any of them that holds a number another one of them is
            // planned to take moves to a temporary free number first, so no assignment collides within this copy.
            var targets = new List<KeyValuePair<TechnologicalInstanceDB, int>> { new KeyValuePair<TechnologicalInstanceDB, int>(created, planned.Value<int>("number")) };
            targets.AddRange(children.Select((child, c) => new KeyValuePair<TechnologicalInstanceDB, int>(child.Item, plannedChildren[c].Value<int>("number"))));
            var desired = new HashSet<int>(targets.Select(target => target.Value));
            if (targets.Any(target => target.Key.Number != target.Value && targets.Any(other => !ReferenceEquals(other.Key, target.Key) && other.Value == target.Key.Number)))
            {
                var reserved = new HashSet<int>(TechnologyCopyInventory(context.Plc, context.Plc.Software.TechnologicalObjectGroup, context.RootPath).Where(o => o.Number != null).Select(o => o.Number.Value));
                int temporary = TechnologyCopyRules.MaxNumber;
                foreach (var target in targets.Where(target => target.Key.Number != target.Value))
                {
                    while (reserved.Contains(temporary) || desired.Contains(temporary)) temporary--;
                    ApplyAttributes(target.Key, new JObject { ["AutoNumber"] = false, ["Number"] = temporary }, BlockNumberAttributes);
                    reserved.Add(temporary);
                }
            }
            foreach (var target in targets)
                ApplyAttributes(target.Key, new JObject { ["AutoNumber"] = false, ["Number"] = target.Value }, BlockNumberAttributes);
            row["state"] = "numbered";
            WriteChangeJournal(change);
            // The sample is compared before any disconnection: a disconnect may legitimately reset connection-derived values.
            var comparison = TechnologyCopyRules.CompareParameters(TechnologyCopyParameters(context.Source.Item, sample), TechnologyCopyParameters(created, sample));
            row["parameters"] = new JObject { ["compared"] = comparison["compared"], ["equal"] = comparison["equal"], ["observedOnly"] = comparison["observedOnly"], ["mismatches"] = comparison["mismatches"] };
            if (((JArray)comparison["mismatches"]).Count > 0)
                throw new BridgeException("MutationVerificationFailed", "Sampled parameters of the copy differ from the source: " + string.Join(", ", comparison["mismatches"].Values<string>()) + ".");
            var tree = new[] { entry }.Concat(children).ToList();
            var disconnected = keep ? new JArray() : DisconnectTechnologyCopy(tree);
            if (!keep && disconnected.Count > 0) change.Stages.Add("technology_copy_" + index + "_disconnected");
            // Readback as technology_read reports it: identity, number, group and every connection row of the copy and its children.
            var warnings = new JArray();
            var connections = TechnologyCopyConnections(tree, warnings, new TechnologyReferenceReader(context.Plc.Project, context.Plc.Path));
            bool connected = connections.OfType<JObject>().Any(TechnologyRowConnected);
            if (!keep && connected) throw new BridgeException("MutationVerificationFailed", "A connection of the copy still reads back connected; checkpoint recovery is required.");
            if (created.Number != planned.Value<int>("number") || created.AutoNumber)
                throw new BridgeException("MutationVerificationFailed", "The copy's DB number reads back as " + created.Number + " instead of " + planned["number"] + ".");
            if (created.OfSystemLibElement != context.Source.Item.OfSystemLibElement || !Equals(created.OfSystemLibVersion, context.Source.Item.OfSystemLibVersion))
                throw new BridgeException("MutationVerificationFailed", "The copy's type or version differs from the source.");
            var readback = new JObject { ["index"] = index, ["name"] = created.Name, ["technologyPath"] = entry.Path, ["groupPath"] = entry.OwnerPath, ["composition"] = entry.Composition,
                ["number"] = created.Number, ["autoNumber"] = created.AutoNumber, ["typeIdentifier"] = created.OfSystemLibElement, ["version"] = created.OfSystemLibVersion.ToString(),
                ["createdAs"] = row["createdAs"],
                ["children"] = new JArray(children.Select(child => new JObject { ["technologyPath"] = child.Path, ["name"] = child.Item.Name, ["number"] = child.Item.Number,
                    ["typeIdentifier"] = child.Item.OfSystemLibElement })),
                ["driveConnectionPresent"] = connected, ["disconnected"] = disconnected, ["hardwareConnections"] = connections, ["connectionWarnings"] = warnings,
                ["parameters"] = comparison };
            row["state"] = "completed";
            row["driveConnectionPresent"] = connected;
            change.Stages.Add("technology_copy_" + index + "_verified");
            WriteChangeJournal(change);
            return readback;
        }

        // The fingerprint part the technology identity rows do not hold: the source tree's connection state, every DB number in use
        // and the existing objects whose names the copies would take.
        private JObject TechnologyCopyFingerprint(EngineeringChange change)
        {
            var plc = SelectPlc(change.Selector);
            var tree = plc.Software.TechnologicalObjectGroup;
            string root = plc.Path + "/technology";
            var source = FindTechnologyEntry(tree, root, new JObject { ["technologyPath"] = change.Payload["technologyPath"].DeepClone() }, true);
            var budget = new ScanBudget(50000);
            var entries = TechnologyTree(source, budget, 0).ToList();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Cannot establish a complete technology copy fingerprint within the scan bound.");
            var names = new HashSet<string>(((change.Payload["copies"] as JArray) ?? new JArray()).OfType<JObject>().Select(copy => copy.Value<string>("name") ?? ""), StringComparer.OrdinalIgnoreCase);
            var blocks = TechnologyCopyBlocks(plc);
            return new JObject {
                ["sourceConnections"] = TechnologyCopyConnections(entries, new JArray(), new TechnologyReferenceReader(plc.Project, plc.Path)),
                ["dataBlockNumbers"] = new JArray(blocks.Where(block => block.Number != null).OrderBy(block => block.Number).ThenBy(block => block.Path, StringComparer.Ordinal)
                    .Select(block => new JArray(block.Number, block.Path))),
                ["nameHolders"] = new JArray(blocks.Where(block => names.Contains(block.Name)).Select(block => block.Path).OrderBy(path => path, StringComparer.Ordinal)),
                ["technologyGroups"] = new JArray(EngineeringGroupPaths(tree, root, 0)) };
        }
    }
}
