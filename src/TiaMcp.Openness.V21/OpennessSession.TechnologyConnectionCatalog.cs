#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.MC.Drives;

namespace TiaMcp.Openness.V21
{
    // technology_connection_catalog (issue #361): read-only. One row per connection slot of every technology object of one PLC,
    // built from the same hardwareConnections rows technology_read returns (so the two cannot disagree), and the reverse index
    // drive object -> TO slots, matched by exact address: a slot's InputAddress/OutputAddress (bits) against each drive
    // telegram's Telegram.Addresses (byte start x 8). No name matching and no inference from the telegram type. The drive scan
    // is Startdrive's; Startdrive types stay in the NoInlining method reached through Startdrive(...).
    internal sealed partial class OpennessSession
    {
        private JObject TechnologyConnectionCatalog(JObject args)
        {
            var plc = SelectInspectionPlc(args, "technologyPath");
            var budget = new ScanBudget(Limit(args, 500));
            var warnings = new JArray();
            var objects = TechnologyObjects(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", budget).ToList();
            var slots = new List<TechnologyConnectionRules.CatalogSlot>();
            var rows = new List<JObject>();
            var reader = new TechnologyReferenceReader(plc.Project, plc.Path);
            foreach (var entry in objects)
            {
                var objectWarnings = new JArray();
                var connections = TechnologyConnections(entry.Item, budget, objectWarnings, entry.Path, out var coverage, reader);
                foreach (var warning in objectWarnings) warnings.Add(warning);
                var services = (JArray)coverage["services"];
                foreach (var row in connections.OfType<JObject>())
                {
                    var slot = TechnologyConnectionRules.SlotFromRow(entry.Path, row);
                    slots.Add(slot);
                    rows.Add(new JObject
                    {
                        ["technologyPath"] = entry.Path, ["technologyObject"] = entry.Item.Name, ["typeIdentifier"] = entry.Item.OfSystemLibElement,
                        ["slot"] = slot.Slot, ["role"] = row["role"], ["observationPath"] = row["observationPath"], ["observationStatus"] = row["status"],
                        ["connected"] = slot.Connected, ["inputAddressBits"] = slot.InputBits, ["outputAddressBits"] = slot.OutputBits,
                        ["target"] = TechnologyConnectionRules.TargetFromRow(row),
                    });
                }
                // A service that is not exposed has no slot rows; the catalog says so instead of leaving it out.
                foreach (var service in services.OfType<JObject>().Where(s => s.Value<string>("status") != "observed" && s.Value<string>("status") != "incomplete"))
                    rows.Add(new JObject { ["technologyPath"] = entry.Path, ["technologyObject"] = entry.Item.Name, ["typeIdentifier"] = entry.Item.OfSystemLibElement,
                        ["slot"] = service["service"], ["role"] = null, ["observationPath"] = entry.Path + "/hardwareConnections/" + service["service"],
                        ["observationStatus"] = service["status"], ["state"] = service.Value<string>("status") == "notExposed" ? "notExposed" : "unreadable" });
            }
            var drives = new JObject { ["status"] = "notScanned" };
            List<TechnologyConnectionRules.CatalogTelegram> telegrams = null;
            try
            {
                var driveWarnings = new JArray();
                telegrams = Startdrive(() => CatalogDriveTelegrams(plc.Project, driveWarnings));
                drives = new JObject { ["status"] = driveWarnings.Count == 0 ? "observed" : "incomplete", ["telegramCount"] = telegrams.Count, ["warnings"] = driveWarnings };
            }
            catch (BridgeException error) when (error.Code == "UnsupportedCapability") { drives = new JObject { ["status"] = "unavailable", ["reason"] = error.Message }; }
            int slotIndex = 0;
            foreach (var row in rows)
            {
                if (row["state"] != null) continue;
                var slot = slots[slotIndex++];
                var matches = telegrams == null ? new List<TechnologyConnectionRules.CatalogTelegram>() : TechnologyConnectionRules.Matches(slot, telegrams);
                row["state"] = (string)row["observationStatus"] == "notExposed" ? "notExposed" : TechnologyConnectionRules.State(slot, matches.Count);
                row["driveMatch"] = telegrams == null ? new JObject { ["status"] = "driveScanUnavailable" } : new JObject
                {
                    ["status"] = TechnologyConnectionRules.MatchStatus(slot, matches.Count),
                    ["telegrams"] = new JArray(matches.Select(t => (object)new JObject { ["hardwarePath"] = t.HardwarePath, ["driveId"] = t.DriveId, ["telegramId"] = t.TelegramId,
                        ["telegramType"] = t.Type, ["telegramNumber"] = t.Number }).ToArray()),
                };
            }
            var result = Envelope();
            result["project"] = ProjectInfo(plc.Project);
            result["plcPath"] = plc.Path;
            result["technologyObjectCount"] = objects.Count;
            result["slots"] = new JArray(rows.Cast<object>().ToArray());
            result["driveIndex"] = telegrams == null ? new JArray() : TechnologyConnectionRules.ReverseIndex(slots, telegrams);
            result["drives"] = drives;
            result["warnings"] = warnings;
            result["completeness"] = InspectionCoverage(budget, warnings, "Every connection slot of the PLC's technology objects as technology_read reports it, and every Startdrive drive telegram of the project matched by exact address.",
                "A catalog is observation, not proof of electrical compatibility or machine safety",
                "Drive telegram addresses are matched project-wide; the IO controller owning an address is not resolved, so the same address on drives of two PLCs reads as ambiguous",
                "Addresses are matched exactly at the telegram start; a slot connected to part of a telegram reads as unmatched",
                "Connections to modules, channels, tags and DB members are reported as technology_read renders them; only drive telegrams are reverse-indexed");
            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<TechnologyConnectionRules.CatalogTelegram> CatalogDriveTelegrams(Project project, JArray warnings)
        {
            var result = new List<TechnologyConnectionRules.CatalogTelegram>();
            var lookup = new ScanBudget(50000);
            foreach (var host in DriveHosts(project, lookup, warnings, null))
            {
                if (host.ObjectsError != null) { warnings.Add(InspectionWarning(host.Path, host.ObjectsError)); continue; }
                try
                {
                    var all = host.Container.DriveObjects.ToList();
                    var handles = DriveObjectNumbers(all, new Exception[all.Count]);
                    bool byIndex = DriveObjectRules.ByIndex(handles);
                    for (int i = 0; i < all.Count; i++)
                    {
                        if (!host.Objects.Contains(all[i])) continue;
                        var ids = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var telegram in all[i].Telegrams)
                        {
                            string type = telegram.Type.ToString(), id = type;
                            for (int n = 2; !ids.Add(id); n++) id = type + "#" + n;
                            int? Start(string io) => telegram.Addresses.Where(a => a.IoType.ToString() == io).Select(a => (int?)a.StartAddress).FirstOrDefault();
                            result.Add(new TechnologyConnectionRules.CatalogTelegram { HardwarePath = host.Path, DriveId = DriveObjectRules.DriveId(byIndex, handles[i], i),
                                TelegramId = id, Type = type, Number = telegram.TelegramNumber, InputByte = Start("Input"), OutputByte = Start("Output") });
                        }
                    }
                }
                catch (Exception error) { warnings.Add(InspectionWarning(host.Path, error)); }
            }
            if (lookup.Truncated) warnings.Add(new JObject { ["path"] = null, ["message"] = "Drive discovery reached its traversal bound; later drives are not indexed." });
            return result;
        }
    }
}
