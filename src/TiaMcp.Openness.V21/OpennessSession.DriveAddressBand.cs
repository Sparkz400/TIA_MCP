#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.SW;

namespace TiaMcp.Openness.V21
{
    // IO address bands for drives (#370 part 3). drive_io_address_band_plan (read-only) collects every configured Input and Output
    // range of the project: DeviceItem.Addresses of every hardware item and Telegram.Addresses of every Startdrive drive object
    // (which DeviceItem.Addresses does not list), each with the PLCs owning it (Address.AddressControllers walked up to the CPU
    // item with PlcSoftware; unresolved owners count as related to every PLC). It reports the occupied bands, every overlap, and
    // for the selected drives a free range of a requested size and alignment with one planned start per telegram address.
    // drive_address_band_move writes explicit telegram start addresses through the public StartAddress attribute (as the device
    // identity restore of drive_replace_from_reference does): every planned range is checked against the band before the first
    // write and again at apply, the writes follow DriveAddressBandRules.WriteOrder, and apply reads the whole band back. Nothing
    // flips a device's IO-device state to reserve addresses, nothing automates the UI. The pure decisions are DriveAddressBandRules.
    internal sealed partial class OpennessSession
    {
        private sealed class AddressBandPlan
        {
            internal DriveAddressBandRules.MoveRequest Request;
            internal JArray Band;
            internal List<JObject> Planned;
            internal JArray Others;
            internal List<int> Order;
            internal JObject Preview;
        }

        // ------------------------------------------------------------ band collection

        /// <summary>The normalized band of the project (DriveAddressBandRules.Normalize). withDrives false skips the Startdrive scan.</summary>
        private static JArray CollectAddressBand(Project project, bool withDrives = true)
        {
            var budget = new ScanBudget(50000);
            var hardware = DeviceItems(project, budget).ToArray();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Cannot establish every configured address range of the project.");
            var plcs = new Dictionary<DeviceItem, string>();
            foreach (var plc in PlcItems(hardware))
                if (!plcs.ContainsKey(plc.Item)) plcs.Add(plc.Item, plc.Path + "/plc/" + Segment(((PlcSoftware)plc.Item.GetService<SoftwareContainer>().Software).Name));
            var raw = new List<JObject>();
            foreach (var entry in hardware)
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var address in entry.Item.Addresses)
                {
                    string io = address.IoType.ToString(), id = io;
                    for (int n = 2; !ids.Add(id); n++) id = io + "#" + n;
                    raw.Add(new JObject { ["source"] = DriveAddressBandRules.ItemSource, ["devicePath"] = DeviceCopyRules.DevicePathOf(entry.Path), ["path"] = entry.Path, ["range"] = id,
                        ["ioType"] = io, ["startAddress"] = address.StartAddress, ["lengthBits"] = address.Length, ["owners"] = AddressOwners(address, plcs) });
                }
            }
            if (withDrives) raw.AddRange(Startdrive(() => DriveBandTelegramRanges(project, plcs)));
            return DriveAddressBandRules.Normalize(raw);
        }

        // The PLC software paths owning an address; empty when any controller cannot be resolved to a PLC of the project.
        private static JArray AddressOwners(Address address, Dictionary<DeviceItem, string> plcs)
        {
            try
            {
                var owners = new List<string>();
                foreach (IEngineeringInstance controller in address.AddressControllers)
                {
                    string owner = null;
                    IEngineeringInstance cursor = controller;
                    for (int depth = 0; cursor != null && depth < 64 && owner == null; depth++, cursor = cursor.Parent)
                        if (cursor is DeviceItem item) plcs.TryGetValue(item, out owner);
                    if (owner == null) return new JArray();
                    owners.Add(owner);
                }
                return new JArray(owners.Distinct(StringComparer.Ordinal).OrderBy(owner => owner, StringComparer.Ordinal));
            }
            catch (Exception) { return new JArray(); /* Unresolved ownership is conservative: it conflicts with every PLC. */ }
        }

        // Every Startdrive telegram address of the project as raw band rows, with the drive object handle drive_observe reports.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<JObject> DriveBandTelegramRanges(Project project, Dictionary<DeviceItem, string> plcs)
        {
            var rows = new List<JObject>();
            var lookup = new ScanBudget(50000);
            foreach (var host in DriveHosts(project, lookup, new JArray(), null))
            {
                if (host.ObjectsError != null)
                    throw new BridgeException("DriveTelegramsUnread", "The drive objects of " + host.Path + " could not be read, so its telegram addresses cannot be part of the band: " + host.ObjectsError.Message);
                if (host.Objects.Count == 0) continue;
                var all = host.Container.DriveObjects.ToList();
                var numbers = DriveObjectNumbers(all, new Exception[all.Count]);
                bool byIndex = DriveObjectRules.ByIndex(numbers);
                foreach (var driveObject in host.Objects)
                {
                    int index = all.IndexOf(driveObject);
                    if (index < 0) throw new BridgeException("DriveTelegramsUnread", "A drive object of " + host.Path + " is not listed in its own container; its handle cannot be established.");
                    string driveId = DriveObjectRules.DriveId(byIndex, numbers[index], index);
                    var telegramIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var telegram in driveObject.Telegrams)
                    {
                        string type = telegram.Type.ToString(), id = type;
                        for (int n = 2; !telegramIds.Add(id); n++) id = type + "#" + n;
                        var addressIds = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var address in telegram.Addresses)
                        {
                            string io = address.IoType.ToString(), addressId = io;
                            for (int n = 2; !addressIds.Add(addressId); n++) addressId = io + "#" + n;
                            var row = new JObject { ["source"] = DriveAddressBandRules.TelegramSource, ["devicePath"] = host.DevicePath, ["path"] = host.Path, ["hardwarePath"] = host.Path,
                                ["driveId"] = driveId, ["telegram"] = id, ["telegramType"] = type, ["telegramNumber"] = telegram.TelegramNumber, ["address"] = addressId, ["range"] = driveId + ":" + id + "/" + addressId,
                                ["ioType"] = io, ["startAddress"] = address.StartAddress, ["lengthBits"] = address.Length, ["owners"] = AddressOwners(address, plcs) };
                            if (byIndex) row[DriveObjectRules.Index] = index; else row[DriveObjectRules.Number] = numbers[index].Value;
                            rows.Add(row);
                        }
                    }
                }
            }
            if (lookup.Truncated) throw new BridgeException("TraversalLimit", "Drive discovery reached its traversal bound; the band would miss telegram addresses.");
            return rows;
        }

        // ------------------------------------------------------------ read-only plan

        private JObject DriveIoAddressBandPlan(JObject args)
        {
            var project = SelectProject(args);
            var request = DriveAddressBandRules.ParsePlan(args);
            var drives = new JObject { ["status"] = "observed" };
            JArray band;
            try { band = CollectAddressBand(project); }
            catch (BridgeException error) when (error.Code == "UnsupportedCapability")
            {
                if (request.Drives.Length != 0) throw;
                band = CollectAddressBand(project, false);
                drives = new JObject { ["status"] = "unavailable", ["reason"] = error.Message };
            }
            string plcPath = args.Value<string>("plcPath");
            int projectRanges = band.Count;
            if (!string.IsNullOrWhiteSpace(plcPath))
            {
                var plc = SelectPlc(args);
                request.Owner = plc.Path;
                band = new JArray(band.OfType<JObject>().Where(row => row.Value<bool>("ownerResolved") == false || row["owners"].Values<string>().Contains(plc.Path, StringComparer.Ordinal)).Select(row => row.DeepClone()));
            }
            var plan = DriveAddressBandRules.Plan(band, request);
            int limit = Limit(args, 2000);
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            result["plcPath"] = request.Owner;
            result["drives"] = drives;
            result["rangeCount"] = band.Count;
            result["projectRangeCount"] = projectRanges;
            result["unresolvedOwnerCount"] = band.OfType<JObject>().Count(row => !row.Value<bool>("ownerResolved"));
            result["ranges"] = new JArray(band.Take(limit).Select(row => row.DeepClone()));
            result["rangesTruncated"] = band.Count > limit;
            result["bands"] = new JObject { ["Input"] = DriveAddressBandRules.Bands(band, "Input"), ["Output"] = DriveAddressBandRules.Bands(band, "Output") };
            foreach (var property in plan.Properties()) result[property.Name] = property.Value.DeepClone();
            result["basis"] = "Configured offline Input and Output ranges: DeviceItem.Addresses of every hardware item and Telegram.Addresses of every Startdrive drive object, start in bytes, length in bits. " +
                "Two ranges of one I/O type overlap when their bytes overlap and they share an owning PLC (Address.AddressControllers) or either owner is unresolved. The proposal ignores the selected drives' own ranges (they move) " +
                "and ranges owned only by other PLCs. Read-only: nothing is reserved; prepare drive_address_band_move with changePayload plus acceptAddressChange to move the drives.";
            return result;
        }

        // ------------------------------------------------------------ change kind

        private AddressBandPlan PlanAddressBandMove(EngineeringChange change, Project project, bool apply)
        {
            var request = DriveAddressBandRules.ParseMove(change.Payload);
            var plan = new AddressBandPlan { Request = request, Band = CollectAddressBand(project) };
            plan.Planned = DriveAddressBandRules.Planned(plan.Band, request, apply, out plan.Others);
            DriveAddressBandRules.RequireNoConflicts(plan.Planned, plan.Others, apply);
            plan.Order = DriveAddressBandRules.WriteOrder(plan.Planned);
            Startdrive(() => RequireTelegramStartsWritable(project, plan.Planned));

            var budget = new ScanBudget(50000);
            var hardware = DeviceItems(project, budget).ToArray();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Cannot establish every hardware item of the project for the tag and technology-object checks.");
            JArray Ranges(bool next) => new JArray(plan.Planned.Select(row => new JObject { ["devicePath"] = row["devicePath"].DeepClone(), ["ioType"] = row["ioType"].DeepClone(),
                ["startAddress"] = next ? row["startAddress"].DeepClone() : row["currentStartAddress"].DeepClone(), ["lengthBits"] = row["lengthBits"].DeepClone(), ["range"] = row["range"].DeepClone() }));
            var tags = new JArray();
            foreach (var (position, ranges) in new[] { ("old", Ranges(false)), ("new", Ranges(true)) })
                foreach (var tag in TagsOnTelegramRanges(project, hardware, ranges).OfType<JObject>())
                {
                    var known = tags.OfType<JObject>().FirstOrDefault(row => row.Value<string>("path") == tag.Value<string>("path"));
                    if (known != null) { if (known.Value<string>("on") != position) known["on"] = "old and new"; continue; }
                    tag["on"] = position;
                    tags.Add(tag);
                }
            DriveAddressBandRules.RequireTagDecision(request, tags);
            var devices = new HashSet<string>(plan.Planned.Select(row => row.Value<string>("devicePath")), StringComparer.Ordinal);
            var technology = TechnologyObjectsOnDevices(NewIdentityContext(project), hardware, devices, Ranges(false).OfType<JObject>().ToArray());
            if (technology.Count != 0)
            {
                var first = (JObject)technology[0];
                throw new BridgeException("TechnologyObjectConnected", technology.Count + " technology object connection(s) use a drive whose telegram addresses would move, first " + first.Value<string>("technologyPath") + " (" + first.Value<string>("slot") + ") on " +
                    first.Value<string>("devicePath") + ". Moving its addresses under a connected technology object is not qualified. Nothing was written. Disconnect it (to_disconnect), move, then connect it again (to_connect).",
                    new JObject { ["connections"] = technology });
            }

            var overlapsBefore = DriveAddressBandRules.Overlaps(plan.Band);
            var movedKeys = new HashSet<string>(plan.Planned.Select(row => row.Value<string>("key")), StringComparer.Ordinal);
            plan.Preview = new JObject
            {
                ["moves"] = new JArray(plan.Planned.Select(row => new JObject { ["index"] = row["index"].DeepClone(), ["key"] = row["key"].DeepClone(), ["devicePath"] = row["devicePath"].DeepClone(),
                    ["hardwarePath"] = row["hardwarePath"].DeepClone(), ["driveId"] = row["driveId"].DeepClone(), ["telegram"] = row["telegram"].DeepClone(), ["telegramNumber"] = row["telegramNumber"].DeepClone(),
                    ["address"] = row["address"].DeepClone(), ["ioType"] = row["ioType"].DeepClone(), ["lengthBits"] = row["lengthBits"].DeepClone(), ["lengthBytes"] = row["lengthBytes"].DeepClone(),
                    ["from"] = row["currentStartAddress"].DeepClone(), ["to"] = row["startAddress"].DeepClone(), ["owners"] = row["owners"].DeepClone() })),
                ["writeOrder"] = new JArray(plan.Order.Select(position => plan.Planned[position]["index"].DeepClone())),
                ["overlapsBefore"] = overlapsBefore,
                // Overlaps one side of which moves: the planned ranges are free of conflicts, so the move resolves them.
                ["overlapsResolvedByMove"] = new JArray(overlapsBefore.OfType<JObject>().Where(row => plan.Planned.Any(moved =>
                        moved.Value<string>("devicePath") == row.Value<string>("devicePath") && moved.Value<string>("range") == row.Value<string>("range")
                        || moved.Value<string>("path") == row.Value<string>("otherPath") && moved.Value<string>("range") == row.Value<string>("otherRange")))
                    .Select(row => row.DeepClone())),
                ["plannedConflicts"] = new JArray(),
                ["referencedTags"] = tags,
                ["acknowledgedTags"] = request.AcknowledgedTags?.DeepClone() ?? new JArray(),
                ["technologyConnections"] = new JArray(),
                ["bandRangeCount"] = plan.Band.Count,
                ["movedRangeCount"] = movedKeys.Count,
            };
            return plan;
        }

        private void PrepareDriveAddressBandMove(EngineeringChange change, Project project, JObject preview)
        {
            var plan = PlanAddressBandMove(change, project, false);
            preview["addressBandMove"] = plan.Preview;
            var effects = (JArray)preview["effects"];
            foreach (var row in plan.Planned)
            {
                var effect = new JObject { ["hardwarePath"] = row["hardwarePath"].DeepClone() };
                if (row[DriveObjectRules.Number] != null) effect[DriveObjectRules.Number] = row[DriveObjectRules.Number].DeepClone(); else effect[DriveObjectRules.Index] = row[DriveObjectRules.Index].DeepClone();
                effect["telegram"] = row["telegram"].DeepClone(); effect["address"] = row["address"].DeepClone(); effect["ioType"] = row["ioType"].DeepClone();
                effect["before"] = row["currentStartAddress"].DeepClone(); effect["after"] = row["startAddress"].DeepClone(); effect["lengthBits"] = row["lengthBits"].DeepClone(); effect["action"] = change.Kind;
                effects.Add(effect);
            }
            var warnings = (JArray)preview["warnings"];
            warnings.Add("Moves " + plan.Planned.Count + " telegram address range(s) to explicit start addresses (preview.addressBandMove.moves) in the order preview.addressBandMove.writeOrder, so no write lands on a range that has not moved away yet. Every planned range was checked against every configured Input and Output range of the project (device items and Startdrive telegrams); apply checks again before the first write and reads the whole band back.");
            warnings.Add("PLC tags, program accesses, HMI connections and technology objects that use the old absolute addresses are not changed. Tags on an old or new range are listed in preview.addressBandMove.referencedTags and must be acknowledged; compile and check the program after the change.");
            warnings.Add("A failure after the first write stops with AddressMovePartial listing every move as moved, failed or skipped; change_restore returns the checkpoint. Offline project only: no download.");
        }

        private JObject ApplyDriveAddressBandMove(EngineeringChange change, Project project)
        {
            var plan = PlanAddressBandMove(change, project, true);
            if (!JToken.DeepEquals(plan.Preview, change.Preview?["addressBandMove"]))
                throw new BridgeException("PreviewStale", "The address band move differs from the prepared preview (band, order, tags or connections); prepare the change again. Nothing was written.");
            int completed = 0, failedAt = -1; Exception failure = null;
            try
            {
                for (int step = 0; step < plan.Order.Count; step++)
                {
                    failedAt = step;
#if ADDRESS_BAND_QUALIFICATION
                    // Qualification builds only (MSBuild property AddressBandQualification=true): fail before the n-th write (1-based).
                    if (int.TryParse(Environment.GetEnvironmentVariable("TIAMCP_ADDRESS_BAND_FAIL_AT_MOVE"), out int failAt) && step + 1 == failAt)
                        throw new BridgeException("QualificationFaultInjected", "Injected failure before move step " + failAt + " (qualification build).");
#endif
                    var row = plan.Planned[plan.Order[step]];
                    Startdrive(() => { WriteTelegramStart(project, row); return true; });
                    completed++;
                }
                failedAt = -1;
            }
            catch (Exception error) { failure = error; }
            if (failure != null)
            {
                var details = new JObject
                {
                    ["moves"] = DriveAddressBandRules.Outcomes(plan.Planned, plan.Order, completed, failedAt),
                    ["cause"] = new JObject { ["code"] = (failure as BridgeException)?.Code ?? "EngineeringError", ["message"] = failure.Message, ["details"] = (failure as BridgeException)?.Details?.DeepClone() },
                    ["remediation"] = "The project is partially changed. Call change_restore with this changeId to return to the checkpoint; do not repeat the move first.",
                };
                throw new BridgeException("AddressMovePartial", "The address band move failed at step " + failedAt + " after " + completed + " of " + plan.Order.Count + " move(s): " + failure.Message + " Restore the checkpoint.", details);
            }
            var after = CollectAddressBand(project);
            var mismatches = DriveAddressBandRules.ReadbackMismatches(plan.Band, after, plan.Planned);
            var movedKeys = new HashSet<string>(plan.Planned.Select(row => row.Value<string>("key")), StringComparer.Ordinal);
            var movedAfter = new JArray(after.OfType<JObject>().Where(row => movedKeys.Contains(row.Value<string>("key"))).Select(row => row.DeepClone()));
            var othersAfter = new JArray(after.OfType<JObject>().Where(row => !movedKeys.Contains(row.Value<string>("key"))).Select(row => row.DeepClone()));
            var conflictsAfter = DeviceIdentityRules.Overlaps(movedAfter, othersAfter, new HashSet<string>(StringComparer.Ordinal));
            var readback = new JObject
            {
                ["moves"] = DriveAddressBandRules.Outcomes(plan.Planned, plan.Order, plan.Order.Count, -1),
                ["movedRanges"] = movedAfter,
                ["mismatches"] = mismatches,
                ["conflictsAfter"] = conflictsAfter,
                ["overlapsAfter"] = DriveAddressBandRules.Overlaps(after),
                ["bandRangeCount"] = after.Count,
            };
            if (mismatches.Count != 0 || conflictsAfter.Count != 0)
                throw new BridgeException("MutationVerificationFailed", (mismatches.Count != 0 ? mismatches.Count + " range(s) of the band differ from the plan after the move, first " + mismatches[0].ToString(Newtonsoft.Json.Formatting.None)
                    : conflictsAfter.Count + " moved range(s) overlap configured I/O after the move") + ". Restore the checkpoint.", new JObject { ["readback"] = readback });
            return readback;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Address BandTelegramAddress(Project project, JObject row)
        {
            string handle = row[DriveObjectRules.Number] != null ? DriveObjectRules.Number : DriveObjectRules.Index;
            var driveObject = ChangeDriveObject(project, new JObject { ["hardwarePath"] = row["hardwarePath"].DeepClone(), [handle] = row[handle].DeepClone() });
            return TelegramAddress(driveObject, row.Value<string>("telegram"), row.Value<string>("address"))
                ?? throw new BridgeException("ObjectNotFound", "Drive object " + row.Value<string>("driveId") + " of " + row.Value<string>("hardwarePath") + " has no telegram address " + row.Value<string>("telegram") + "/" + row.Value<string>("address") + ".");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool RequireTelegramStartsWritable(Project project, List<JObject> planned)
        {
            foreach (var row in planned)
                if (!Writable(BandTelegramAddress(project, row), DeviceIdentityRules.StartAddressAttribute))
                    throw new BridgeException("AttributeNotWritable", "moves[" + row.Value<int>("index") + "]: the telegram address " + row.Value<string>("key") + " does not declare StartAddress readable and writable. Nothing was written.");
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void WriteTelegramStart(Project project, JObject row)
        {
            var address = BandTelegramAddress(project, row);
            if (address.StartAddress != row.Value<int>("currentStartAddress"))
                throw new BridgeException("PreviewStale", row.Value<string>("key") + " starts at " + address.StartAddress + " before its write, not at " + row.Value<int>("currentStartAddress") + ".");
            ApplyAttributes(address, new JObject { [DeviceIdentityRules.StartAddressAttribute] = row["startAddress"].DeepClone() }, IdentityStartAddressAttributes);
        }

        // The fingerprint: the whole band (every Input and Output range with start, length and owners).
        private JArray DriveAddressBandFingerprint(Project project) => CollectAddressBand(project);
    }
}
