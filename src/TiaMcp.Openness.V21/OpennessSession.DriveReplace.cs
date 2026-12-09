#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;
using TiaMcp.Analysis;

namespace TiaMcp.Openness.V21
{
    // drive_replace_from_reference (#372): replaces the configuration of existing drives with the configuration of a reference
    // drive while each target keeps its identity (SINAMICS SDC's "Update"). Prepare captures the reference and every target
    // (DeviceIdentity), plans per target the deletion, the recreation from the reference, the renames and every restored identity
    // item, and refuses before any write what cannot be restored or would collide (other head-module type, telegram differences
    // without a public operation, address overlaps, unacknowledged address changes or tags, connected technology objects, safety
    // without acknowledgement). Apply creates one temporary master copy of the reference in the project library, then per target:
    // delete, Devices.CreateFrom, restore the identity, read it back; the master copy is deleted in a finally block. A target that
    // fails stops the change (DriveReplaceIncomplete) with per-target outcomes; the whole-project checkpoint restores it. The
    // pure decisions are DriveReplaceRules and DeviceIdentityRules.
    internal sealed partial class OpennessSession
    {
        private sealed class DriveReplacePlan
        {
            internal DriveReplaceRules.Request Request;
            internal string Root;
            internal DeviceCompilation.Entry Reference;
            internal List<DeviceCompilation.Entry> Targets = new List<DeviceCompilation.Entry>();
            internal JObject ReferenceIdentity;
            internal List<JObject> Identities = new List<JObject>();
            internal List<JArray> Plans = new List<JArray>();
            internal JObject Preview;
        }

        private void PrepareDriveReplace(EngineeringChange change, Project project, JObject preview)
        {
            var plan = PlanDriveReplace(change, project);
            preview["driveReplace"] = plan.Preview;
            var effects = (JArray)preview["effects"];
            foreach (var target in plan.Targets)
            {
                effects.Add(new JObject { ["deleteDevicePath"] = target.Path, ["action"] = change.Kind });
                effects.Add(new JObject { ["createDevicePath"] = target.Path, ["fromDevicePath"] = plan.Reference.Path, ["action"] = change.Kind });
            }
            var warnings = (JArray)preview["warnings"];
            warnings.Add("Deletes " + plan.Targets.Count + " device(s) and recreates each from a temporary master copy of " + plan.Reference.Path + ": " + string.Join(", ", plan.Targets.Select(target => target.Path)) +
                ". Each target takes the reference's configuration (drive objects, parameters, functions) and gets its own identity back (preview.driveReplace.targets[].restore); items listed under notRestored are not exposed as writable and keep what the recreated device has.");
            warnings.Add("Replacing a device changes its object identities inside TIA Portal. PLC references to the targets' addresses (tags, absolute accesses, technology objects) are reported in preview.driveReplace.targets[].affectedAddresses, never changed: compile and check them after the change.");
            warnings.Add("A failure after the first deletion stops the change with DriveReplaceIncomplete; its details list every target as replaced, failed (with the stage) or skipped, and change_restore returns the checkpoint. The master copy is deleted on success and on failure.");
            if (plan.Request.SafetyAcknowledged)
                warnings.Add("Safety: the recreated targets take the reference's Safety Integrated configuration; their PROFIsafe destination addresses are restored where exposed. Nothing recalculates checksums or accepts safety functions: recalculate and accept them in TIA Portal (or drive_safety_checksum_recalculate) before use.");
            if (plan.Request.TelegramMode == "reference")
                warnings.Add("telegrams: reference gives every target the reference's telegram set; each telegram keeps the target's start address where the same telegram and direction exist, and TIA Portal assigns the others. The changed ranges are listed per target.");
        }

        private DriveReplacePlan PlanDriveReplace(EngineeringChange change, Project project)
        {
            var request = DriveReplaceRules.Parse(change.Payload);
            var plan = new DriveReplacePlan { Request = request, Root = "/projects/" + Segment(project.Name) };
            foreach (string path in new[] { request.ReferencePath }.Concat(request.Targets))
                if (!path.StartsWith(plan.Root + "/", StringComparison.Ordinal)) throw new BridgeException("InvalidRequest", path + " belongs to another project; the reference and its targets stay in the selected project.");
            var context = NewIdentityContext(project);
            DeviceCompilation.Entry Find(string path, string field)
            {
                var entry = context.Devices.SingleOrDefault(candidate => candidate.Path == path);
                if (entry != null) return entry;
                if (DeviceItems(project, new ScanBudget(50000)).Any(candidate => candidate.Path == path))
                    throw new BridgeException("InvalidRequest", field + " names a device item; give the device path (" + DeviceCopyRules.DevicePathOf(path) + ").");
                throw new BridgeException("HardwareNotFound", "No device matches " + field + " " + path + " (an exact device path from device_inventory).");
            }
            plan.Reference = Find(request.ReferencePath, "referenceHardwarePath");
            plan.Targets = request.Targets.Select((path, i) => Find(path, "targetHardwarePaths[" + i + "]")).ToList();
            DriveReplaceRules.Device Row(DeviceCompilation.Entry entry)
            {
                var head = HeadModule(entry.Item);
                return new DriveReplaceRules.Device { Path = entry.Path, Name = entry.Item.Name, HeadModuleName = head?.Name, HeadModuleType = head?.TypeIdentifier,
                    HasSoftware = entry.Item.DeviceItems.Any(item => HardwareSubtreeHasSoftware(item, 0)),
                    HasSafety = entry.Item.DeviceItems.Any(item => { try { EnsureNoSafetyHardware(item); return false; } catch (BridgeException) { return true; } }) };
            }
            var targetRows = DriveReplaceRules.CheckDevices(request, Row(plan.Reference), plan.Targets.Select(Row).ToList());
            foreach (var target in plan.Targets) DeviceComposition(project, plan.Root, target.Path.Substring(0, target.Path.LastIndexOf('/')));

            // Identities and the restore plan per target.
            plan.ReferenceIdentity = CaptureDeviceIdentity(context, plan.Reference.Item, plan.Reference.Path, true);
            foreach (var target in plan.Targets)
            {
                var identity = CaptureDeviceIdentity(context, target.Item, target.Path, false);
                var items = DeviceIdentityRules.Plan(identity, plan.ReferenceIdentity, request.TelegramMode);
                var unsafeF = items.OfType<JObject>().FirstOrDefault(row => row.Value<string>("item").StartsWith("fDestination[", StringComparison.Ordinal) && row.Value<string>("action") == "notRestored");
                if (unsafeF != null)
                    throw new BridgeException("SafetyBoundary", target.Path + ": its PROFIsafe destination address (" + unsafeF.Value<string>("item") + ") cannot be restored: " + unsafeF.Value<string>("reason") +
                        " The recreated drive would carry the reference's address. Nothing was deleted.", new JObject { ["devicePath"] = target.Path, ["item"] = unsafeF.DeepClone() });
                plan.Identities.Add(identity);
                plan.Plans.Add(items);
            }
            var telegramChecks = plan.Plans.Any(items => items.OfType<JObject>().Any(row => (row["ops"] as JArray)?.Count > 0))
                ? Startdrive(() => DriveReplaceTelegramFeasibility(project, plan.Reference.Path, plan.Plans)) : new JArray();

            // Address ranges: what each target occupies now and after the plan; overlaps and changes refuse before any write.
            var budget = new ScanBudget(50000);
            var hardware = DeviceItems(project, budget).ToArray();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Cannot establish every configured address range of the project.");
            var itemPaths = new Dictionary<DeviceItem, string>();
            foreach (var entry in hardware) if (!itemPaths.ContainsKey(entry.Item)) itemPaths.Add(entry.Item, entry.Path);
            string OwnerPath(IEngineeringInstance owner)
            {
                for (int depth = 0; owner != null && depth < 64; depth++, owner = owner.Parent)
                    if (owner is DeviceItem item && itemPaths.TryGetValue(item, out string path)) return path;
                return null;
            }
            var others = new JArray();
            foreach (var entry in hardware)
                foreach (var address in entry.Item.Addresses)
                    others.Add(new JObject { ["devicePath"] = DeviceCopyRules.DevicePathOf(entry.Path), ["path"] = entry.Path, ["ioType"] = address.IoType.ToString(), ["startAddress"] = address.StartAddress, ["lengthBits"] = address.Length,
                        ["owners"] = new JArray(address.AddressControllers.Select(owner => OwnerPath(owner)).Where(path => path != null).Distinct().OrderBy(path => path, StringComparer.Ordinal)) });
            // Startdrive telegram addresses live in Telegram.Addresses, not in DeviceItem.Addresses (observed 9 December on a G120C PN):
            // every drive's telegram ranges join the comparison, without a resolved controller (so any byte overlap counts).
            foreach (var row in Startdrive(() => DriveTelegramRanges(project)).OfType<JObject>()) others.Add(row);
            var targetPaths = new HashSet<string>(plan.Targets.Select(target => target.Path), StringComparer.Ordinal);
            var planned = new JArray(); var allChanged = new JArray(); var allChangedTags = new JArray();
            var perTarget = new List<JObject>();
            for (int i = 0; i < plan.Targets.Count; i++)
            {
                string path = plan.Targets[i].Path;
                var owners = new JArray(others.OfType<JObject>().Where(row => row.Value<string>("devicePath") == path).SelectMany(row => row["owners"].Values<string>()).Distinct().OrderBy(owner => owner, StringComparer.Ordinal));
                var current = new JArray(); var after = new JArray(); var changed = new JArray();
                foreach (var item in plan.Plans[i].OfType<JObject>().Where(row => row.Value<string>("item").StartsWith("telegrams[", StringComparison.Ordinal)))
                {
                    string name = item.Value<string>("item"), key = name.Substring(10, name.Length - 11);
                    var now = DeviceIdentityRules.Ranges(DeviceIdentityRules.ItemValue(plan.Identities[i], name) as JArray);
                    var next = (JArray)item["ranges"];
                    JObject Stamp(JObject row) { var copy = (JObject)row.DeepClone(); copy["devicePath"] = path; copy["driveObject"] = key; copy["range"] = key + ":" + row.Value<string>("telegram") + "/" + row.Value<string>("address"); copy["owners"] = owners.DeepClone(); return copy; }
                    foreach (var row in now.OfType<JObject>()) current.Add(Stamp(row));
                    foreach (var row in next.OfType<JObject>()) { var stamped = Stamp(row); after.Add(stamped); planned.Add(stamped.DeepClone()); }
                    foreach (var row in DeviceIdentityRules.ChangedRanges(now, next).OfType<JObject>())
                    {
                        row["devicePath"] = path; row["driveObject"] = key; row["range"] = key + ":" + row.Value<string>("range");
                        changed.Add(row); allChanged.Add(row.DeepClone());
                    }
                }
                JArray tags; string tagsUnavailable = null;
                try { tags = TagsOnAddresses(project, new HardwareEntry { Path = path }); }
                catch (BridgeException error) when (error.Code == "UnresolvedIoOwnership" || error.Code == "TraversalLimit") { tags = new JArray(); tagsUnavailable = error.Message; }
                foreach (var tag in TagsOnTelegramRanges(project, hardware, current).OfType<JObject>())
                    if (!tags.OfType<JObject>().Any(known => known.Value<string>("path") == tag.Value<string>("path"))) tags.Add(tag);
                var changedTags = DriveReplaceRules.TagsOnChangedRanges(tags, changed);
                foreach (var tag in changedTags) allChangedTags.Add(tag.DeepClone());
                perTarget.Add(new JObject { ["current"] = current, ["planned"] = after, ["changed"] = changed, ["referencedTags"] = tags, ["changedReferencedTags"] = changedTags, ["referencedTagsUnavailable"] = tagsUnavailable, ["owners"] = owners });
            }
            var conflicts = DeviceIdentityRules.Overlaps(planned, others, targetPaths);
            if (conflicts.Count != 0)
                throw new BridgeException("AddressConflict", conflicts.Count + " planned telegram address range(s) of the targets overlap configured I/O, first " + conflicts[0].Value<string>("devicePath") + " " + conflicts[0].Value<string>("range") +
                    " with " + conflicts[0].Value<string>("otherPath") + ". Nothing was deleted. Move the other ranges first (hardware_address_set, drive_telegram_set) or keep each drive's telegrams (telegrams: target).", new JObject { ["conflicts"] = conflicts });
            DriveReplaceRules.RequireAddressDecision(request, allChanged, allChangedTags);

            // Technology objects connected to a target lose that connection with the deleted device: refused, never rebound here.
            var technology = TechnologyObjectsOnDevices(context, hardware, targetPaths, perTarget.SelectMany(row => row["current"]).OfType<JObject>().ToArray());
            DriveReplaceRules.RequireNoTechnology(technology);

            var parameters = request.CompareParameters.Length == 0 ? new JArray() : Startdrive(() => CompareDriveParameters(project, plan.Reference.Path, new[] { plan.Reference.Path }, request.CompareParameters));
            var missing = request.CompareParameters.Where(name => !parameters.OfType<JObject>().Any(row => row.Value<string>("name") == name)).ToArray();
            if (missing.Length != 0) throw new BridgeException("InvalidRequest", "compareParameters names parameters no drive object of the reference has: " + string.Join(", ", missing) + ".");

            plan.Preview = new JObject
            {
                ["reference"] = new JObject { ["devicePath"] = plan.Reference.Path, ["headModuleType"] = plan.ReferenceIdentity["headModule"]?["typeIdentifier"]?.DeepClone(), ["identity"] = plan.ReferenceIdentity.DeepClone() },
                ["telegrams"] = request.TelegramMode,
                ["allowDifferentHeadModule"] = request.AllowDifferentHeadModule,
                ["acceptAddressChange"] = request.AcceptAddressChange,
                ["compareParameters"] = new JArray(request.CompareParameters),
                ["telegramFeasibility"] = telegramChecks,
                ["targets"] = new JArray(plan.Targets.Select((target, i) =>
                {
                    var row = (JObject)targetRows[i];
                    row["delete"] = target.Path;
                    row["recreateFrom"] = plan.Reference.Path;
                    row["renameTo"] = new JObject { ["deviceName"] = plan.Identities[i]["deviceName"].DeepClone(), ["headModuleName"] = plan.Identities[i]["headModule"]?["name"]?.DeepClone() };
                    row["restore"] = new JArray(plan.Plans[i].OfType<JObject>().Where(item => item.Value<string>("action") == "restore").Select(item => item.DeepClone()));
                    row["notRestored"] = new JArray(plan.Plans[i].OfType<JObject>().Where(item => item.Value<string>("action") == "notRestored").Select(item => item.DeepClone()));
                    row["affectedAddresses"] = perTarget[i];
                    row["identity"] = plan.Identities[i].DeepClone();
                    return row;
                })),
                ["masterCopy"] = "One temporary master copy of the reference in the project library's master copy folder (MasterCopyComposition.Create); every target is DeviceComposition.CreateFrom of it in the target's own container; MasterCopy.Delete runs in a finally block on success and on failure.",
                ["order"] = "Per target, in the listed order: delete, create from the master copy, rename (through a transient unique name), subnet, IO system, node attributes, device number, telegram operations, start addresses, PROFIsafe destination addresses, port partners; then the target's identity is read back before the next target starts.",
            };
            return plan;
        }

        private JObject ApplyDriveReplace(EngineeringChange change, Project project)
        {
            var plan = PlanDriveReplace(change, project);
            // Apply rechecks against the plan the preview showed: any difference is a stale preview, before the first write.
            if (!JToken.DeepEquals(plan.Preview, change.Preview?["driveReplace"]))
                throw new BridgeException("PreviewStale", "The replacement plan differs from the prepared preview; prepare the change again. Nothing was deleted.");
            var masterCopies = project.ProjectLibrary.MasterCopyFolder.MasterCopies;
            int masterCopiesBefore = masterCopies.Count;
            MasterCopy master = null; string masterName = null; Exception failure = null;
            int completed = 0, failedIndex = -1; string stage = null;
            var masterRow = new JObject { ["created"] = false, ["deleted"] = false, ["masterCopiesBefore"] = masterCopiesBefore };
            var results = new JArray();
            try
            {
                stage = "masterCopy";
                master = masterCopies.Create((IMasterCopySource)plan.Reference.Item);
                masterName = master.Name;
                masterRow["created"] = true; masterRow["name"] = masterName;
                for (int i = 0; i < plan.Targets.Count; i++)
                {
                    failedIndex = i;
                    var target = plan.Targets[i];
                    var row = new JObject { ["index"] = i, ["devicePath"] = target.Path };
                    results.Add(row);
                    stage = "delete";
                    target.Item.Delete();
                    row["deleted"] = true;
#if DRIVE_REPLACE_QUALIFICATION
                    // Qualification builds only (MSBuild property DriveReplaceQualification=true): fail right after this target's deletion.
                    if (int.TryParse(Environment.GetEnvironmentVariable("TIAMCP_DRIVE_REPLACE_FAIL_AFTER_DELETE"), out int failAfter) && i + 1 == failAfter)
                        throw new BridgeException("QualificationFaultInjected", "Injected failure after deleting target " + failAfter + " (qualification build).");
#endif
                    stage = "create";
                    var container = DeviceComposition(project, plan.Root, target.Path.Substring(0, target.Path.LastIndexOf('/')));
                    var device = container.CreateFrom(master);
                    row["createdAs"] = device.Name;
                    stage = "restore";
                    row["restore"] = RestoreDeviceIdentity(project, device, plan.Identities[i], plan.Plans[i]);
                    stage = "readback";
                    var compared = IdentityReadback(project, target.Path, plan.Plans[i], out _);
                    row["identity"] = compared;
                    if (((JArray)compared["mismatches"]).Count != 0)
                        throw new BridgeException("MutationVerificationFailed", "The identity of " + target.Path + " differs after the restore, first: " + compared["mismatches"][0].ToString(Newtonsoft.Json.Formatting.None) + ".", new JObject { ["identity"] = compared });
                    row["outcome"] = "replaced";
                    completed++;
                    failedIndex = -1; stage = null;
                }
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
            var details = new JObject { ["targets"] = DriveReplaceRules.Outcomes(targets: plan.Request.Targets, completed: completed, failedIndex: failure == null ? -1 : failedIndex, failedStage: stage),
                ["results"] = results, ["masterCopy"] = masterRow,
                ["remediation"] = "The project is partially changed. Call change_restore with this changeId to return to the checkpoint; do not repeat the replacement first." };
            if (failure != null)
            {
                details["cause"] = new JObject { ["code"] = (failure as BridgeException)?.Code ?? "EngineeringError", ["message"] = failure.Message, ["details"] = (failure as BridgeException)?.Details?.DeepClone() };
                string where = failedIndex >= 0 ? "at target " + failedIndex + " (" + plan.Targets[failedIndex].Path + ", stage " + stage + ")" : "before the first target";
                throw new BridgeException("DriveReplaceIncomplete", "The drive replacement failed " + where + " after " + completed + " replaced target(s): " + failure.Message +
                    (masterRow.Value<bool>("deleted") || master == null ? "" : " The master copy could not be deleted.") + " Restore the checkpoint.", details);
            }
            if (!masterRow.Value<bool>("deleted") || masterRow.Value<bool>("nameStillListed") || masterRow.Value<int>("masterCopiesAfter") != masterCopiesBefore)
                throw new BridgeException("MasterCopyCleanupFailed", "The temporary master copy " + masterName + " is still in the project library. Restore the checkpoint.", details);
            return DriveReplaceReadback(project, plan, details);
        }

        // After every target: each target's identity once more (a later target's deletion and restore touch shared port links),
        // the reference unchanged, the listed parameters equal to the reference's, device_inventory rows per target.
        private JObject DriveReplaceReadback(Project project, DriveReplacePlan plan, JObject details)
        {
            var mismatches = new JArray(); var targets = new JArray(); var notRestored = new JArray();
            string projectPath = project.Path?.FullName;
            var devices = EngineeringDeviceEntries(project);
            for (int i = 0; i < plan.Targets.Count; i++)
            {
                string path = plan.Targets[i].Path;
                var compared = IdentityReadback(project, path, plan.Plans[i], out var after);
                foreach (var row in ((JArray)compared["mismatches"]).OfType<JObject>()) { row["devicePath"] = path; mismatches.Add(row.DeepClone()); }
                foreach (var row in ((JArray)compared["notRestored"]).OfType<JObject>()) { row["devicePath"] = path; notRestored.Add(row.DeepClone()); }
                var entry = devices.SingleOrDefault(candidate => candidate.Path == path);
                var rows = new JArray();
                if (entry != null)
                {
                    rows.Add(InventoryNativeRow(entry.Item, entry.Item.Name, entry.Item.Name, "device", path, null, projectPath, null));
                    var head = HeadModule(entry.Item);
                    if (head != null) rows.Add(InventoryNativeRow(head, head.Name, entry.Item.Name, "headModule", path + "/items/" + Segment(head.Name), path, projectPath, null));
                }
                var result = (JObject)((JArray)details["results"])[i];
                targets.Add(new JObject { ["index"] = i, ["devicePath"] = path, ["outcome"] = "replaced", ["createdAs"] = result["createdAs"]?.DeepClone(), ["restore"] = result["restore"]?.DeepClone(),
                    ["identity"] = compared, ["identityAfter"] = after, ["inventory"] = rows });
            }
            var context = NewIdentityContext(project);
            var reference = context.Devices.SingleOrDefault(candidate => candidate.Path == plan.Reference.Path);
            var referenceAfter = reference == null ? null : CaptureDeviceIdentity(context, reference.Item, reference.Path, true);
            bool referenceUnchanged = referenceAfter != null && JToken.DeepEquals(referenceAfter, plan.ReferenceIdentity);
            if (!referenceUnchanged) mismatches.Add(new JObject { ["item"] = "reference", ["devicePath"] = plan.Reference.Path, ["expected"] = plan.ReferenceIdentity.DeepClone(), ["observed"] = referenceAfter });
            var parameters = plan.Request.CompareParameters.Length == 0 ? new JArray()
                : Startdrive(() => CompareDriveParameters(project, plan.Reference.Path, plan.Targets.Select(target => target.Path).ToArray(), plan.Request.CompareParameters));
            foreach (var row in parameters.OfType<JObject>().Where(row => row.Value<bool>("equal") != true))
                mismatches.Add(new JObject { ["item"] = "parameter", ["devicePath"] = row["devicePath"].DeepClone(), ["driveObject"] = row["driveObject"].DeepClone(), ["name"] = row["name"].DeepClone(), ["expected"] = row["reference"].DeepClone(), ["observed"] = row["target"]?.DeepClone() });
            var readback = new JObject { ["reference"] = new JObject { ["devicePath"] = plan.Reference.Path, ["unchanged"] = referenceUnchanged },
                ["targets"] = targets, ["outcomes"] = details["targets"].DeepClone(), ["notRestored"] = notRestored, ["parameters"] = parameters, ["masterCopy"] = details["masterCopy"].DeepClone() };
            if (mismatches.Count != 0)
            {
                details["readback"] = readback; details["mismatches"] = mismatches;
                throw new BridgeException("MutationVerificationFailed", mismatches.Count + " drive replacement readback item(s) differ, first: " + mismatches[0].ToString(Newtonsoft.Json.Formatting.None) + ". Restore the checkpoint.", details);
            }
            return readback;
        }

        // Every telegram operation of the plans checked on the reference's drive objects, which the recreated targets copy: Startdrive's
        // own feasibility checks (CanChangeTelegram, CanInsert...). A resize depends on the telegram after the number change, so it is
        // checked at apply.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JArray DriveReplaceTelegramFeasibility(Project project, string referencePath, List<JArray> plans)
        {
            var hosts = DriveHosts(project, new ScanBudget(50000), new JArray(), null).Where(host => host.DevicePath == referencePath).ToList();
            var rows = new JArray();
            foreach (var items in plans)
                foreach (var item in items.OfType<JObject>().Where(row => (row["ops"] as JArray)?.Count > 0))
                {
                    string name = item.Value<string>("item"), key = name.Substring(10, name.Length - 11);
                    var parts = key.Split('/');
                    var driveObject = hosts[int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture)].Objects[int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)];
                    foreach (var op in ((JArray)item["ops"]).OfType<JObject>())
                    {
                        var type = (Siemens.Engineering.MC.Drives.Enums.TelegramType)Enum.Parse(typeof(Siemens.Engineering.MC.Drives.Enums.TelegramType), op.Value<string>("type"));
                        var composition = driveObject.Telegrams;
                        string kind = op.Value<string>("op");
                        bool? possible = kind == "change" ? composition.Single(telegram => telegram.Type == type).CanChangeTelegram(op.Value<int>("number"))
                            : kind == "insert" ? (type == Siemens.Engineering.MC.Drives.Enums.TelegramType.AdditionalTelegram ? composition.CanInsertAdditionalTelegram(op.Value<int>("inputWords"), op.Value<int>("outputWords"))
                                : type == Siemens.Engineering.MC.Drives.Enums.TelegramType.MainTelegram ? composition.CanInsertMainTelegram(op.Value<int>("number"))
                                : type == Siemens.Engineering.MC.Drives.Enums.TelegramType.TorqueTelegram ? composition.CanInsertTorqueTelegram(op.Value<int>("number"))
                                : composition.CanInsertSupplementaryTelegram(op.Value<int>("number")))
                            : (bool?)null;
                        // An insert is checked on the reference as it is; a slot the same plan erases first may make it possible only then.
                        bool erasesFirst = ((JArray)item["ops"]).OfType<JObject>().Any(other => other.Value<string>("op") == "erase");
                        if (possible == false && !(kind == "insert" && erasesFirst))
                            throw new BridgeException("TelegramChangeRefused", name + ": Startdrive refuses " + kind + " " + op.Value<string>("type") + " on the reference's drive object, so the recreated target could not take its telegram set back. Nothing was deleted.",
                                new JObject { ["item"] = name, ["op"] = op.DeepClone() });
                        rows.Add(new JObject { ["item"] = name, ["op"] = op.DeepClone(), ["possible"] = possible.HasValue ? (JToken)possible.Value : JValue.CreateNull(),
                            ["checkedAt"] = possible.HasValue ? (erasesFirst && kind == "insert" ? "prepare (on the reference before its erase; apply checks again)" : "prepare") : "apply" });
                    }
                }
            return rows;
        }

        // Every telegram address range of every Startdrive drive of the project, as overlap rows (devicePath, path, ioType, start, length).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JArray DriveTelegramRanges(Project project)
        {
            var rows = new JArray();
            foreach (var host in DriveHosts(project, new ScanBudget(50000), new JArray(), null))
            {
                if (host.ObjectsError != null) throw new BridgeException("DriveTelegramsUnread", "The drive objects of " + host.Path + " could not be read, so its telegram addresses cannot be checked for overlaps: " + host.ObjectsError.Message);
                for (int o = 0; o < host.Objects.Count; o++)
                    foreach (var range in DeviceIdentityRules.Ranges(DriveTelegramRows(host.Objects[o])).OfType<JObject>())
                    {
                        range["devicePath"] = host.DevicePath; range["path"] = host.Path; range["range"] = o + ":" + range.Value<string>("telegram") + "/" + range.Value<string>("address"); range["owners"] = new JArray();
                        rows.Add(range);
                    }
            }
            return rows;
        }

        // PLC tags of every PLC of the project whose logical address overlaps one of the ranges (telegram ranges have no resolved
        // controller, so a tag of another PLC at the same address is listed too: reported, never changed).
        private static JArray TagsOnTelegramRanges(Project project, HardwareEntry[] hardware, JArray ranges)
        {
            var tags = new JArray();
            var usable = ranges.OfType<JObject>().Where(range => range["startAddress"]?.Type == JTokenType.Integer && range["lengthBits"]?.Type == JTokenType.Integer).ToArray();
            if (usable.Length == 0) return tags;
            var budget = new ScanBudget(50000);
            foreach (var plc in PlcItems(hardware))
            {
                var software = (PlcSoftware)plc.Item.GetService<SoftwareContainer>().Software;
                foreach (var scope in SoftwareScopes(new PlcSelection { Project = project, Software = software, Path = plc.Path + "/plc/" + Segment(software.Name) }, budget))
                    foreach (var table in TagTables(scope.Tags, scope.Path + "/tags", budget))
                        foreach (var tag in table.Item.Tags)
                        {
                            if (!budget.Take()) throw new BridgeException("TraversalLimit", "PLC tag lookup for the telegram addresses is incomplete.");
                            var attributes = BatchedAttributeReads.Tag(tag);
                            var address = OfflineEvidence.ParseIoAddress(attributes.LogicalAddress);
                            var range = address == null ? null : usable.FirstOrDefault(row => row.Value<string>("ioType") == address.Direction
                                && OfflineEvidence.IoAddressOverlapsNativeRange(address, row.Value<int>("startAddress"), row.Value<int>("lengthBits")));
                            if (range != null) tags.Add(new JObject { ["path"] = table.Path + "/tags/" + Segment(attributes.Name), ["logicalAddress"] = attributes.LogicalAddress,
                                ["hardwarePath"] = range.Value<string>("devicePath") + "/telegrams/" + range.Value<string>("range"), ["ioType"] = address.Direction,
                                ["startAddress"] = (int)(address.StartBit / 8), ["lengthBits"] = address.WidthBits, ["plcPath"] = plc.Path });
                        }
            }
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "PLC tag lookup for the telegram addresses is incomplete.");
            return tags;
        }

        // Listed parameters of the reference's drive objects (in discovery order) against the same drive object of each device.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JArray CompareDriveParameters(Project project, string referencePath, IEnumerable<string> devicePaths, string[] names)
        {
            var hosts = DriveHosts(project, new ScanBudget(50000), new JArray(), null);
            List<DriveObject> Objects(string device) => hosts.Where(host => host.DevicePath == device).SelectMany(host => host.Objects).ToList();
            var reference = Objects(referencePath);
            var rows = new JArray();
            foreach (string path in devicePaths)
            {
                var objects = Objects(path);
                for (int i = 0; i < reference.Count; i++)
                    foreach (string name in names)
                    {
                        var source = reference[i].Parameters.Find(name);
                        if (source == null) continue;
                        var parameter = i < objects.Count ? objects[i].Parameters.Find(name) : null;
                        var expected = DriveValue(source, out _);
                        var observed = parameter == null ? null : DriveValue(parameter, out _);
                        rows.Add(new JObject { ["devicePath"] = path, ["driveObject"] = i, ["name"] = name, ["reference"] = expected, ["target"] = observed, ["equal"] = observed != null && JToken.DeepEquals(expected, observed) });
                    }
            }
            return rows;
        }

        // Technology objects of every PLC whose axis actor, torque or sensor slot, or encoder sensor, is connected to one of the
        // devices: by the connected module's owning device, or by an input/output address inside one of the devices' ranges.
        private static JArray TechnologyObjectsOnDevices(IdentityContext context, HardwareEntry[] hardware, ICollection<string> devicePaths, IReadOnlyList<JObject> ranges)
        {
            var targets = context.Devices.Where(entry => devicePaths.Contains(entry.Path)).ToList();
            string DeviceOf(object value)
            {
                int depth = 0;
                for (var cursor = value as IEngineeringInstance; cursor != null && depth < 64; cursor = cursor.Parent, depth++)
                    if (cursor is Device device) return targets.FirstOrDefault(entry => Equals(entry.Item, device))?.Path;
                return null;
            }
            string RangeOf(object bits, string ioType) => DriveReplaceRules.RangeOwner(bits, ioType, ranges);
            var rows = new JArray();
            var budget = new ScanBudget(50000);
            foreach (var plc in PlcItems(hardware))
            {
                if (!(plc.Item.GetService<SoftwareContainer>()?.Software is PlcSoftware software)) continue;
                foreach (var entry in TechnologyObjects(software.TechnologicalObjectGroup, plc.Path + "/plc/" + Segment(software.Name) + "/technology", budget))
                {
                    var slots = new List<(string Slot, object Value)>();
                    try
                    {
                        var axis = entry.Item.GetService<AxisHardwareConnectionProvider>();
                        if (axis != null)
                        {
                            slots.Add(("actor", axis.ActorInterface));
                            slots.Add(("torque", axis.TorqueInterface));
                            int index = 0;
                            foreach (var sensor in axis.SensorInterface) slots.Add(("sensor" + index++, sensor));
                        }
                    }
                    catch (Exception) { /* A technology object without these slots throws; it has no drive connection to lose. */ }
                    try
                    {
                        var encoder = entry.Item.GetService<EncoderHardwareConnectionProvider>();
                        if (encoder != null) slots.Add(("encoder", encoder.SensorInterface));
                    }
                    catch (Exception) { /* As above. */ }
                    foreach (var (slot, value) in slots)
                    {
                        if (value == null) continue;
                        bool connected;
                        try { connected = TechnologySlotConnected(value); } catch (Exception) { continue; }
                        if (!connected) continue;
                        string device = TechnologySlotTargets(value).Select(DeviceOf).FirstOrDefault(path => path != null)
                            ?? RangeOf(TechnologySlotValue(value, "OutputAddress"), "Output") ?? RangeOf(TechnologySlotValue(value, "InputAddress"), "Input");
                        if (device != null) rows.Add(new JObject { ["technologyPath"] = entry.Path, ["slot"] = slot, ["devicePath"] = device });
                    }
                }
            }
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "The technology objects of the project cannot be listed completely for the connection check.");
            return rows;
        }

        // The fingerprint: devices, subnets, groups and master copies as hardware_copy_device covers them, and the identity of the
        // reference and every target.
        private JObject DriveReplaceFingerprint(EngineeringChange change, Project project)
        {
            var request = DriveReplaceRules.Parse(change.Payload);
            var context = NewIdentityContext(project);
            var identities = new JArray();
            foreach (string path in new[] { request.ReferencePath }.Concat(request.Targets))
            {
                var entry = context.Devices.SingleOrDefault(candidate => candidate.Path == path);
                identities.Add(entry == null ? (JToken)JValue.CreateNull() : CaptureDeviceIdentity(context, entry.Item, path, path == request.ReferencePath));
            }
            return new JObject { ["devices"] = DeviceCopyFingerprint(project), ["identities"] = identities };
        }
    }
}
