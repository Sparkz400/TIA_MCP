#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of drive_copy_with_technology_objects (issue #371): one source drive device copied N times together with the
    /// technology objects connected to it, each copy's objects rebound to the copy's own drive. The relation graph TO -> drive is
    /// only what was captured natively: a technology_read slot matched by exact address to a Startdrive telegram
    /// (TechnologyConnectionRules.Matches, the technology_connection_catalog match). No ownership is inferred from names.
    /// The plan is a list of steps of existing kinds (hardware_copy_device, to_copy per object, to_connect in rows of at most
    /// 16) that OpennessSession.DriveTechnologyCopy.cs applies under one checkpoint, and the expectations its readback checks.
    /// Siemens-free, so tests/TiaMcp.HardwareEngineering.Tests/DriveTechnologyCopyChecks.cs runs every refusal offline.
    /// </summary>
    internal static class DriveTechnologyCopyRules
    {
        internal const string Kind = "drive_copy_with_technology_objects";
        internal const int MaxCopies = TechnologyCopyRules.MaxCopies;
        internal const int MaxTechnologyObjects = 64;

        internal static readonly string[] RecordedFields = DeviceCopyRules.RecordedFields;
        private static readonly string[] RequestFields = { "sourceHardwarePath", "copies", "targetGroupPath", "technologyObjects", "technologyTargetGroupPath",
            "includeSharedTo", "sharedToTargetCopy" };
        private static readonly string[] DeviceCopyFields = { "name", "headModuleName", "ipAddress", "subnetName", "ioSystemName" };
        private static readonly string[] CopyFields = DeviceCopyFields.Concat(new[] { "technologyNames", "technologyConnections" }).ToArray();

        /// <summary>Slot order inside one object as the plan lists rows: actor, sensors, torque, encoder, then the rest.</summary>
        private static int SlotOrder(string slot) => slot == "actor" ? 0 : slot.StartsWith("sensor[", StringComparison.Ordinal) ? 1 : slot == "torque" ? 2 : slot == "encoder" ? 3 : 4;

        internal sealed class CopyOptions
        {
            internal int Index;
            internal string Name, HeadModuleName;
            internal Dictionary<string, string> TechnologyNames = new Dictionary<string, string>(StringComparer.Ordinal);
            internal List<JObject> Connections = new List<JObject>();
        }

        internal sealed class Request
        {
            internal string SourcePath, TechnologyTargetGroupPath;
            internal JObject DevicePayload;
            internal DeviceCopyRules.Request Device;
            internal List<CopyOptions> Copies;
            internal List<string> TechnologyObjects;
            internal bool IncludeShared;
            internal Dictionary<string, List<string>> SharedMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        }

        /// <summary>One connection slot of one technology object as technology_read reports it.</summary>
        internal sealed class Slot
        {
            internal string Name, Role, Status;
            internal int? SensorIndex;
            internal bool? Connected;
            internal int? InputBits, OutputBits;
        }

        /// <summary>One technology object (or child object) of the PLC with its slots and encoder parameters.</summary>
        internal sealed class TechnologyObject
        {
            internal string Path, Name, OwnerPath, Composition, Type, Version, SafetyReason;
            /// <summary>For a child object: the path of the top-level object it belongs to; null for a top-level object.</summary>
            internal string TopLevelPath;
            internal int? Number;
            internal bool Protected = false;
            internal List<Slot> Slots = new List<Slot>();
            /// <summary>Sensor[n].Existent and Sensor[n].Interface.Number (or Sensor.* of an external encoder) as read; null when unreadable.</summary>
            internal JObject Parameters = new JObject();
        }

        /// <summary>The source device and where its copies go (DeviceCopyRules.CopyPath).</summary>
        internal sealed class SourceDevice
        {
            internal string DevicePath, HeadModuleName;
            internal string[] CopyDevicePaths;
        }

        // ---- Request ----

        /// <summary>Checks the payload shape. recorded: the bridge's recorded copy paths are present (apply) and accepted.</summary>
        internal static Request Parse(JObject payload, bool recorded)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            foreach (var property in payload.Properties())
            {
                if (Array.IndexOf(RecordedFields, property.Name) >= 0)
                {
                    if (!recorded) throw new BridgeException("InvalidRequest", property.Name + " is recorded by the bridge at preparation; omit it.");
                    continue;
                }
                if (Array.IndexOf(RequestFields, property.Name) < 0)
                    throw new BridgeException("InvalidRequest", Kind + " accepts " + string.Join(", ", RequestFields) + "; unknown field: " + property.Name + ".");
            }
            if (!(payload["copies"] is JArray copies)) throw new BridgeException("InvalidRequest", "copies must be an array with one entry per drive copy.");
            if (copies.Count < 1 || copies.Count > MaxCopies)
                throw new BridgeException("DeviceCopyCountOutOfRange", "copies lists " + copies.Count + " entries; one change copies a drive with its technology objects 1.." + MaxCopies + " times (the to_copy bound).",
                    new JObject { ["count"] = copies.Count, ["minimum"] = 1, ["maximum"] = MaxCopies });
            // The device part is exactly a hardware_copy_device payload; its rules check names, addresses and the group.
            var device = new JObject();
            foreach (string field in new[] { "sourceHardwarePath", "targetGroupPath" }) if (payload[field] != null) device[field] = payload[field].DeepClone();
            var deviceCopies = new JArray();
            var request = new Request { Copies = new List<CopyOptions>() };
            for (int i = 0; i < copies.Count; i++)
            {
                if (!(copies[i] is JObject row)) throw new BridgeException("InvalidRequest", "copies[" + i + "] must be an object.");
                var unknown = row.Properties().FirstOrDefault(p => Array.IndexOf(CopyFields, p.Name) < 0);
                if (unknown != null) throw new BridgeException("InvalidRequest", "copies[" + i + "] accepts " + string.Join(", ", CopyFields) + "; unknown field: " + unknown.Name + ".");
                deviceCopies.Add(new JObject(row.Properties().Where(p => Array.IndexOf(DeviceCopyFields, p.Name) >= 0).Select(p => new JProperty(p.Name, p.Value.DeepClone()))));
                var options = new CopyOptions { Index = i };
                if (row["technologyNames"] != null)
                {
                    if (!(row["technologyNames"] is JObject names)) throw new BridgeException("InvalidRequest", "copies[" + i + "].technologyNames must map a source technologyPath to the copy's name.");
                    foreach (var name in names.Properties())
                    {
                        if (name.Value.Type != JTokenType.String) throw new BridgeException("InvalidRequest", "copies[" + i + "].technologyNames[" + name.Name + "] must be a name.");
                        options.TechnologyNames[name.Name] = (string)name.Value;
                    }
                }
                if (row["technologyConnections"] != null)
                {
                    if (!(row["technologyConnections"] is JArray rows) || rows.Count > TechnologyConnectionRules.MaxRows || rows.Any(r => !(r is JObject)))
                        throw new BridgeException("InvalidRequest", "copies[" + i + "].technologyConnections must list up to " + TechnologyConnectionRules.MaxRows + " to_connect rows naming the source technologyPath.");
                    options.Connections.AddRange(rows.Cast<JObject>().Select(r => (JObject)r.DeepClone()));
                }
                request.Copies.Add(options);
            }
            device["copies"] = deviceCopies;
            request.DevicePayload = device;
            request.Device = DeviceCopyRules.Parse(device, false);
            if (request.Device.ReplaceExisting) throw new BridgeException("InvalidRequest", "replaceExisting is not offered here; delete earlier copies first.");
            request.SourcePath = request.Device.SourcePath;
            foreach (var options in request.Copies) { options.Name = request.Device.Copies[options.Index].Name; options.HeadModuleName = request.Device.Copies[options.Index].HeadModuleName; }
            if (payload["technologyObjects"] != null)
            {
                if (!(payload["technologyObjects"] is JArray selected) || selected.Count < 1 || selected.Count > MaxTechnologyObjects || selected.Any(t => t.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)t)))
                    throw new BridgeException("InvalidRequest", "technologyObjects must list 1.." + MaxTechnologyObjects + " exact technology object paths (technology_read).");
                request.TechnologyObjects = selected.Values<string>().ToList();
                var twice = request.TechnologyObjects.GroupBy(p => p, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
                if (twice != null) throw new BridgeException("InvalidRequest", "technologyObjects lists " + twice.Key + " twice.");
            }
            if (payload["technologyTargetGroupPath"] != null)
            {
                if (payload["technologyTargetGroupPath"].Type != JTokenType.String || string.IsNullOrWhiteSpace((string)payload["technologyTargetGroupPath"]))
                    throw new BridgeException("InvalidRequest", "technologyTargetGroupPath must be an exact existing technology group path.");
                request.TechnologyTargetGroupPath = (string)payload["technologyTargetGroupPath"];
            }
            if (payload["includeSharedTo"] != null)
            {
                if (payload["includeSharedTo"].Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", "includeSharedTo must be true or false.");
                request.IncludeShared = payload.Value<bool>("includeSharedTo");
            }
            if (payload["sharedToTargetCopy"] != null)
            {
                if (!request.IncludeShared) throw new BridgeException("InvalidRequest", "sharedToTargetCopy applies only with includeSharedTo: true.");
                if (!(payload["sharedToTargetCopy"] is JObject map) || !map.HasValues)
                    throw new BridgeException("InvalidRequest", "sharedToTargetCopy must map each shared technologyPath to the copy names that get a copy of it.");
                foreach (var entry in map.Properties())
                {
                    if (!(entry.Value is JArray names) || names.Count < 1 || names.Any(n => n.Type != JTokenType.String))
                        throw new BridgeException("InvalidRequest", "sharedToTargetCopy[" + entry.Name + "] must list 1..n copy names.");
                    var list = names.Values<string>().ToList();
                    foreach (string name in list)
                        if (!request.Copies.Any(c => string.Equals(c.Name, name, StringComparison.Ordinal)))
                            throw new BridgeException("InvalidRequest", "sharedToTargetCopy[" + entry.Name + "] names " + name + ", which is not a copy of this change.");
                    if (list.Distinct(StringComparer.Ordinal).Count() != list.Count) throw new BridgeException("InvalidRequest", "sharedToTargetCopy[" + entry.Name + "] names a copy twice.");
                    request.SharedMap[entry.Name] = list;
                }
            }
            return request;
        }

        // ---- Relation graph ----

        /// <summary>True when an item path lies in the device at devicePath.</summary>
        internal static bool Under(string path, string devicePath) => path != null && (path == devicePath || path.StartsWith(devicePath + "/", StringComparison.Ordinal));

        /// <summary>
        /// The relation of one slot: unconnected, unreadable (connection state not observed), sourceDrive (exactly one telegram of
        /// the source device at its exact addresses), otherDrive (exactly one telegram of another drive), nonDrive (connected,
        /// no drive telegram at its addresses: a module channel, tag, DB member or address), ambiguous (several telegrams) or
        /// unsupportedTelegram (a source telegram to_connect cannot name: a repeated type or one without axis data).
        /// </summary>
        internal static string Relation(Slot slot, IReadOnlyList<TechnologyConnectionRules.CatalogTelegram> matches, string sourceDevicePath)
        {
            if (slot.Status == "notExposed") return "notExposed";
            if (slot.Connected == null) return "unreadable";
            if (slot.Connected == false) return "unconnected";
            if (matches.Count > 1) return "ambiguous";
            if (matches.Count == 0) return "nonDrive";
            var telegram = matches[0];
            if (!Under(telegram.HardwarePath, sourceDevicePath)) return "otherDrive";
            return telegram.TelegramId != telegram.Type || Array.IndexOf(TechnologyConnectionRules.TelegramTypes, telegram.Type) < 0 ? "unsupportedTelegram" : "sourceDrive";
        }

        private static TechnologyConnectionRules.CatalogSlot CatalogSlot(TechnologyObject owner, Slot slot)
            => new TechnologyConnectionRules.CatalogSlot { TechnologyPath = owner.Path, Slot = slot.Name, Connected = slot.Connected, InputBits = slot.InputBits, OutputBits = slot.OutputBits };

        private static JObject TelegramRow(TechnologyConnectionRules.CatalogTelegram telegram) => new JObject
        {
            ["hardwarePath"] = telegram.HardwarePath, ["driveId"] = telegram.DriveId, ["telegramId"] = telegram.TelegramId, ["telegramType"] = telegram.Type,
            ["telegramNumber"] = telegram.Number, ["inputAddressBits"] = telegram.InputByte >= 0 ? telegram.InputByte * 8 : null, ["outputAddressBits"] = telegram.OutputByte >= 0 ? telegram.OutputByte * 8 : null,
        };

        /// <summary>One relation-graph entry per top-level technology object with at least one slot on the source drive: its slots
        /// (and its children's) with the relation and matched telegram, its class and the reason it cannot be copied, if any.</summary>
        internal static List<JObject> Graph(IReadOnlyList<TechnologyObject> objects, IReadOnlyList<TechnologyConnectionRules.CatalogTelegram> telegrams, string sourceDevicePath)
        {
            var result = new List<JObject>();
            foreach (var top in objects.Where(o => o.TopLevelPath == null))
            {
                var members = new[] { top }.Concat(objects.Where(o => o.TopLevelPath == top.Path)).ToList();
                var slots = new JArray();
                foreach (var member in members)
                    foreach (var slot in member.Slots)
                    {
                        var matches = TechnologyConnectionRules.Matches(CatalogSlot(member, slot), telegrams);
                        string relation = Relation(slot, matches, sourceDevicePath);
                        var row = new JObject { ["technologyPath"] = member.Path, ["child"] = member.TopLevelPath != null, ["slot"] = slot.Name, ["role"] = slot.Role, ["sensorIndex"] = slot.SensorIndex,
                            ["connected"] = slot.Connected, ["inputAddressBits"] = slot.InputBits, ["outputAddressBits"] = slot.OutputBits, ["relation"] = relation };
                        if (matches.Count > 0) row["telegrams"] = new JArray(matches.Select(m => (object)TelegramRow(m)).ToArray());
                        slots.Add(row);
                    }
                var rows = slots.OfType<JObject>().ToList();
                // In the graph: a slot matched to a telegram of the source device, alone (sourceDrive) or among others (ambiguous).
                if (!rows.Any(r => r["telegrams"] is JArray matched && matched.Any(t => Under((string)t["hardwarePath"], sourceDevicePath)))) continue;
                string cls, reason = null;
                bool Has(Func<JObject, bool> test) => rows.Any(test);
                if (top.SafetyReason != null) { cls = "safety"; reason = top.SafetyReason + " Safety technology objects are never copied; it is skipped and reported."; }
                else if (top.Protected) { cls = "protected"; reason = "A know-how protected technology object is not copied."; }
                else if (Has(r => (string)r["relation"] is "unreadable" or "ambiguous" or "unsupportedTelegram"))
                { cls = "unresolved"; reason = "A connection slot is unreadable, matches several drive telegrams or a telegram to_connect cannot name; its copy could not be bound exactly."; }
                else if (Has(r => r.Value<bool>("child") && r.Value<bool?>("connected") == true))
                { cls = "connectedChildren"; reason = "A child object (output cam, measuring input) is connected; copied children get names TIA chooses, so their connections cannot be planned."; }
                else if (Has(r => !r.Value<bool>("child") && (string)r["relation"] == "otherDrive"))
                { cls = "shared"; reason = "Connected to the source drive and to another drive; copied only with includeSharedTo and an explicit sharedToTargetCopy entry, and then without the other drive's connections."; }
                else cls = "associated";
                result.Add(new JObject
                {
                    ["technologyPath"] = top.Path, ["name"] = top.Name, ["typeIdentifier"] = top.Type, ["version"] = top.Version, ["number"] = top.Number, ["groupPath"] = top.OwnerPath,
                    ["children"] = new JArray(members.Skip(1).Select(m => m.Path)), ["class"] = cls, ["reason"] = reason, ["slots"] = slots, ["parameters"] = top.Parameters.DeepClone(),
                });
            }
            return result;
        }

        // ---- Plan ----

        /// <summary>The copy's drive host path: the source host path with the device path and the head module segment replaced.</summary>
        internal static string CopyHostPath(string sourceHostPath, SourceDevice source, int copy, string copyHeadModuleName)
        {
            string head = source.DevicePath + "/items/" + DeviceCopyRules.Segment(source.HeadModuleName);
            string copyDevice = source.CopyDevicePaths[copy];
            if (sourceHostPath == head || sourceHostPath.StartsWith(head + "/", StringComparison.Ordinal))
                return copyDevice + "/items/" + DeviceCopyRules.Segment(copyHeadModuleName) + sourceHostPath.Substring(head.Length);
            return copyDevice + sourceHostPath.Substring(source.DevicePath.Length);
        }

        private static JObject DriveHandle(string driveId)
        {
            if (driveId != null && driveId.StartsWith("DO@", StringComparison.Ordinal) && int.TryParse(driveId.Substring(3), out int index)) return new JObject { ["driveObjectIndex"] = index };
            if (driveId != null && driveId.StartsWith("DO", StringComparison.Ordinal) && int.TryParse(driveId.Substring(2), out int number)) return new JObject { ["driveObjectNumber"] = number };
            throw new BridgeException("UnsupportedCapability", "The drive object handle " + driveId + " cannot be named in a to_connect row.");
        }

        private static JToken Parameter(JObject parameters, string name) => parameters?[name];

        /// <summary>
        /// The reviewable plan: the relation graph, the selected and skipped objects, per copy the object names, paths and
        /// connection rows, the steps (hardware_copy_device, one to_copy per object, to_connect in rows of at most 16) and the
        /// expectations the readback checks. existing is the PLC's blocks and technology objects (to_copy's inventory) and
        /// children the child paths below each source object (relative, as to_copy's plan lists them).
        /// </summary>
        internal static JObject Plan(Request request, SourceDevice source, IReadOnlyList<TechnologyObject> objects, IReadOnlyList<TechnologyConnectionRules.CatalogTelegram> telegrams,
            IEnumerable<TechnologyCopyRules.ExistingObject> existing, IReadOnlyDictionary<string, IReadOnlyList<string>> children)
        {
            var graph = Graph(objects, telegrams, source.DevicePath);
            var byPath = graph.ToDictionary(g => (string)g["technologyPath"], StringComparer.Ordinal);
            var objectsByPath = objects.GroupBy(o => o.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var skipped = new JArray();
            var selected = new List<JObject>();
            var sourceTelegrams = telegrams.Where(t => Under(t.HardwarePath, source.DevicePath)).ToList();
            if (sourceTelegrams.Count == 0)
                throw new BridgeException("NoAssociatedTechnologyObjects", "The source device has no Startdrive drive telegram, so no technology object can be bound to it; use hardware_copy_device for a device copy alone.");

            // Explicit rows per (object, copy): slot -> row.
            var explicitRows = new Dictionary<string, Dictionary<int, Dictionary<string, TechnologyConnectionRules.Row>>>(StringComparer.Ordinal);
            foreach (var copy in request.Copies)
                for (int j = 0; j < copy.Connections.Count; j++)
                {
                    string at = "copies[" + copy.Index + "].technologyConnections[" + j + "]";
                    var raw = copy.Connections[j];
                    if (raw["technologyPath"]?.Type != JTokenType.String) throw new BridgeException("InvalidRequest", at + " must name the source object by technologyPath.");
                    if (raw["name"] != null) throw new BridgeException("InvalidRequest", at + " names the source object by technologyPath only.");
                    if (raw["replaceConnected"] != null) throw new BridgeException("InvalidRequest", at + ": a copied object's slots are disconnected before rows are applied; replaceConnected does not apply.");
                    TechnologyConnectionRules.Row parsed;
                    try { parsed = TechnologyConnectionRules.Rows(new JObject { ["connections"] = new JArray(raw.DeepClone()) })[0]; }
                    catch (BridgeException error) { throw new BridgeException(error.Code, at + ": " + error.Message.Replace("connections[0]: ", ""), error.Details); }
                    string path = (string)raw["technologyPath"];
                    if (!explicitRows.TryGetValue(path, out var perCopy)) explicitRows[path] = perCopy = new Dictionary<int, Dictionary<string, TechnologyConnectionRules.Row>>();
                    if (!perCopy.TryGetValue(copy.Index, out var bySlot)) perCopy[copy.Index] = bySlot = new Dictionary<string, TechnologyConnectionRules.Row>(StringComparer.Ordinal);
                    if (bySlot.ContainsKey(parsed.Slot)) throw new BridgeException("InvalidRequest", at + " names " + parsed.Slot + " of " + path + " a second time for this copy.");
                    bySlot[parsed.Slot] = parsed;
                }

            // Which objects are copied, for which copies.
            var candidates = request.TechnologyObjects ?? graph.Select(g => (string)g["technologyPath"]).ToList();
            foreach (string key in request.SharedMap.Keys)
            {
                if (!byPath.TryGetValue(key, out var entry) || (string)entry["class"] != "shared")
                    throw new BridgeException("InvalidRequest", "sharedToTargetCopy names " + key + ", which is not a technology object shared by the source drive and another drive.");
                if (request.TechnologyObjects != null && !request.TechnologyObjects.Contains(key, StringComparer.Ordinal))
                    throw new BridgeException("InvalidRequest", "sharedToTargetCopy names " + key + ", which technologyObjects does not select.");
            }
            var copiesOf = new Dictionary<string, List<CopyOptions>>(StringComparer.Ordinal);
            foreach (string path in candidates)
            {
                bool named = request.TechnologyObjects != null;
                if (!byPath.TryGetValue(path, out var entry))
                {
                    if (!objectsByPath.TryGetValue(path, out var known)) throw new BridgeException("TechnologyObjectNotFound", "technologyObjects names " + path + ", which is not a technology object of the selected PLC.");
                    throw new BridgeException("TechnologyObjectNotAssociated", path + (known.TopLevelPath != null ? " is a child object; it is copied with its owner." : " has no connection to a drive telegram of " + source.DevicePath + " (exact address match); only captured connections decide what belongs to the drive."),
                        new JObject { ["technologyPath"] = path });
                }
                string cls = (string)entry["class"], reason = (string)entry["reason"];
                JObject Skip(string code) => new JObject { ["technologyPath"] = path, ["name"] = entry["name"], ["class"] = cls, ["reason"] = code, ["message"] = reason };
                if (cls == "safety") { if (named) throw new BridgeException("SafetyBoundary", path + ": " + reason); skipped.Add(Skip("safety")); continue; }
                if (cls == "protected") { if (named) throw new BridgeException("ProtectedObject", path + ": " + reason); skipped.Add(Skip("knowHowProtected")); continue; }
                if (cls == "unresolved") { if (named) throw new BridgeException("ConnectionUnresolved", path + ": " + reason, new JObject { ["slots"] = entry["slots"].DeepClone() }); skipped.Add(Skip("unresolvedConnection")); continue; }
                if (cls == "connectedChildren") { if (named) throw new BridgeException("UnsupportedCapability", path + ": " + reason); skipped.Add(Skip("connectedChildObject")); continue; }
                List<CopyOptions> targets = request.Copies;
                if (cls == "shared")
                {
                    if (!request.IncludeShared)
                    {
                        if (named) throw new BridgeException("SharedTechnologyObjectNotMapped", path + " is shared by the source drive and another drive; set includeSharedTo: true and name the copies that get it in sharedToTargetCopy. Nothing is guessed.",
                            new JObject { ["technologyPath"] = path, ["slots"] = entry["slots"].DeepClone() });
                        skipped.Add(Skip("sharedWithOtherDrive")); continue;
                    }
                    if (!request.SharedMap.TryGetValue(path, out var names))
                        throw new BridgeException("SharedTechnologyObjectNotMapped", path + " is shared by the source drive and another drive; includeSharedTo needs an explicit sharedToTargetCopy entry naming the copies that get it.",
                            new JObject { ["technologyPath"] = path, ["slots"] = entry["slots"].DeepClone() });
                    targets = request.Copies.Where(c => names.Contains(c.Name, StringComparer.Ordinal)).ToList();
                }
                // Slots no drive mapping covers need an explicit target per copy; none at all skips an object that was not named.
                var open = ((JArray)entry["slots"]).OfType<JObject>().Where(r => !r.Value<bool>("child") && (string)r["relation"] == "nonDrive").Select(r => (string)r["slot"]).ToList();
                explicitRows.TryGetValue(path, out var given);
                var missing = targets.SelectMany(c => open.Where(slot => given == null || !given.TryGetValue(c.Index, out var bySlot) || !bySlot.ContainsKey(slot)).Select(slot => c.Name + " " + slot)).ToList();
                if (missing.Count > 0)
                {
                    bool none = open.Count > 0 && targets.All(c => given == null || !given.ContainsKey(c.Index));
                    if (none && !named) { var row = Skip("connectionTargetRequired"); row["message"] = "Connected to targets that are not drive telegrams (" + string.Join(", ", open) + "); give each copy a target in copies[].technologyConnections to copy it."; skipped.Add(row); continue; }
                    throw new BridgeException("ConnectionTargetRequired", path + " has slots connected to targets that are not drive telegrams; every copy that gets it needs an explicit target row: missing " + string.Join(", ", missing) + ".",
                        new JObject { ["technologyPath"] = path, ["missing"] = new JArray(missing) });
                }
                copiesOf[path] = targets;
                selected.Add(entry);
            }
            foreach (var pair in explicitRows)
            {
                if (!copiesOf.TryGetValue(pair.Key, out var targets))
                    throw new BridgeException("InvalidRequest", "copies[].technologyConnections names " + pair.Key + ", which this change does not copy (see the skipped list or technologyObjects).");
                foreach (var perCopy in pair.Value)
                {
                    if (!targets.Any(c => c.Index == perCopy.Key))
                        throw new BridgeException("InvalidRequest", "copies[" + perCopy.Key + "].technologyConnections names " + pair.Key + ", which that copy does not get (sharedToTargetCopy).");
                    var slots = ((JArray)byPath[pair.Key]["slots"]).OfType<JObject>().Where(r => !r.Value<bool>("child")).ToDictionary(r => (string)r["slot"], StringComparer.Ordinal);
                    foreach (var slot in perCopy.Value.Keys)
                    {
                        if (!slots.TryGetValue(slot, out var observed) || (string)observed["relation"] == "notExposed")
                            throw new BridgeException("InvalidRequest", "copies[" + perCopy.Key + "].technologyConnections names " + slot + " of " + pair.Key + ", which the object does not expose.");
                        if ((string)observed["relation"] == "sourceDrive")
                            throw new BridgeException("InvalidRequest", "copies[" + perCopy.Key + "].technologyConnections names " + slot + " of " + pair.Key + ", which is rebound to the copy's drive automatically.");
                    }
                }
            }
            if (selected.Count == 0)
                throw new BridgeException("NoAssociatedTechnologyObjects", "No technology object connected to " + source.DevicePath + " can be copied with it" + (skipped.Count == 0 ? "." : "; skipped: " +
                    string.Join(", ", skipped.Select(s => s["technologyPath"] + " (" + s["reason"] + ")")) + ".") + " Use hardware_copy_device for a device copy alone.", new JObject { ["skipped"] = skipped });

            // Names and numbers: the copy of object T for drive copy C is T_C unless technologyNames says otherwise.
            foreach (var copy in request.Copies)
                foreach (string key in copy.TechnologyNames.Keys)
                    if (!copiesOf.TryGetValue(key, out var targets) || !targets.Contains(copy))
                        throw new BridgeException("InvalidRequest", "copies[" + copy.Index + "].technologyNames names " + key + ", which this copy does not get.");
            var planned = new List<(CopyOptions Copy, JObject Source, string Name)>();
            foreach (var entry in selected)
                foreach (var copy in copiesOf[(string)entry["technologyPath"]])
                    planned.Add((copy, entry, copy.TechnologyNames.TryGetValue((string)entry["technologyPath"], out var given) ? given : (string)entry["name"] + "_" + copy.Name));
            var duplicate = planned.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null)
                throw new BridgeException("DuplicateCopyName", "Two technology object copies would be named " + duplicate.Key + " (" + string.Join(", ", duplicate.Select(p => p.Source["name"] + " for " + p.Copy.Name)) + "); set copies[].technologyNames.",
                    new JObject { ["name"] = duplicate.Key });
            var simulated = existing.ToList();
            var steps = new JArray { new JObject { ["index"] = 0, ["kind"] = DeviceCopyRules.Kind, ["payload"] = request.DevicePayload.DeepClone() } };
            var copyObjects = new Dictionary<int, JArray>();
            foreach (var copy in request.Copies) copyObjects[copy.Index] = new JArray();
            foreach (var entry in selected)
            {
                string path = (string)entry["technologyPath"], name = (string)entry["name"];
                var rows = planned.Where(p => p.Source == entry).ToList();
                var payload = new JObject { ["technologyPath"] = path, ["copies"] = new JArray(rows.Select(p => new JObject { ["name"] = p.Name })) };
                if (request.TechnologyTargetGroupPath != null) payload["targetGroupPath"] = request.TechnologyTargetGroupPath;
                children.TryGetValue(path, out var sourceChildren);
                sourceChildren = sourceChildren ?? Array.Empty<string>();
                // Allocate, then fix every number in the payload: the step applied later is the one reviewed here.
                var allocated = TechnologyCopyRules.Plan(payload, name, path, simulated, sourceChildren);
                foreach (var row in ((JArray)allocated["copies"]).OfType<JObject>()) payload["copies"][row.Value<int>("index")]["number"] = row["number"].DeepClone();
                var plan = TechnologyCopyRules.Plan(payload, name, path, simulated, sourceChildren);
                string group = request.TechnologyTargetGroupPath ?? (string)entry["groupPath"];
                foreach (var row in ((JArray)plan["copies"]).OfType<JObject>())
                {
                    var p = rows[row.Value<int>("index")];
                    string copyPath = group + "/" + Uri.EscapeDataString(p.Name);
                    row["technologyPath"] = copyPath;
                    simulated.Add(new TechnologyCopyRules.ExistingObject { Name = p.Name, Path = copyPath, Kind = "technology", Number = row.Value<int>("number") });
                    foreach (var child in (row["children"] as JArray ?? new JArray()).OfType<JObject>())
                        simulated.Add(new TechnologyCopyRules.ExistingObject { Name = null, Path = copyPath + "/" + child.Value<string>("sourceChild"), Kind = "technologyChild", Number = child.Value<int>("number") });
                    copyObjects[p.Copy.Index].Add(new JObject { ["sourceTechnologyPath"] = path, ["name"] = p.Name, ["technologyPath"] = copyPath, ["number"] = row["number"].DeepClone(),
                        ["children"] = row["children"]?.DeepClone() });
                }
                steps.Add(new JObject { ["index"] = steps.Count, ["kind"] = "to_copy", ["payload"] = payload, ["plan"] = plan });
            }

            // Connection rows per copy, and what the readback expects of every slot and encoder parameter.
            var connectionRows = new List<(JObject Row, string Action)>();
            var copies = new JArray();
            foreach (var copy in request.Copies)
            {
                var copyRow = new JObject { ["index"] = copy.Index, ["name"] = copy.Name, ["devicePath"] = source.CopyDevicePaths[copy.Index], ["technologyObjects"] = copyObjects[copy.Index] };
                foreach (var target in copyObjects[copy.Index].OfType<JObject>())
                {
                    string sourcePath = (string)target["sourceTechnologyPath"], copyPath = (string)target["technologyPath"];
                    var entry = byPath[sourcePath];
                    var parameters = (JObject)entry["parameters"];
                    var expectedSlots = new JObject();
                    var expectedParameters = (JObject)parameters.DeepClone();
                    var stripped = new JArray();
                    explicitRows.TryGetValue(sourcePath, out var given);
                    Dictionary<string, TechnologyConnectionRules.Row> mine = null;
                    given?.TryGetValue(copy.Index, out mine);
                    foreach (var slot in ((JArray)entry["slots"]).OfType<JObject>().Where(r => !r.Value<bool>("child")).OrderBy(r => SlotOrder((string)r["slot"])))
                    {
                        string name = (string)slot["slot"], role = (string)slot["role"], relation = (string)slot["relation"];
                        int? sensorIndex = slot.Value<int?>("sensorIndex");
                        bool encoder = role == "sensor" || role == "encoder";
                        string activation = encoder ? TechnologyConnectionRules.ActivationParameter(role, sensorIndex) : null;
                        string channel = encoder ? TechnologyConnectionRules.ChannelParameter(role, sensorIndex) : null;
                        if (mine != null && mine.TryGetValue(name, out var row))
                        {
                            var payload = (JObject)row.Payload.DeepClone();
                            payload["technologyPath"] = copyPath;
                            // An encoder row with a target keeps the source's activation and channel unless it names its own.
                            if (encoder && row.Form != null && row.SensorActivation == null && Parameter(parameters, activation)?.Type == JTokenType.Boolean && Parameter(parameters, activation).Value<bool>())
                                payload["sensorActivation"] = true;
                            if (encoder && row.Form != null && row.SensorChannel == null && Parameter(parameters, channel)?.Type == JTokenType.Integer && Parameter(parameters, channel).Value<long>() is long sourceChannel
                                && sourceChannel >= 1 && sourceChannel <= TechnologyConnectionRules.MaxSensorChannel)
                                payload["sensorChannel"] = (int)sourceChannel;
                            // The copied slot is disconnected by to_copy, so a row without a target changes parameters only.
                            connectionRows.Add((payload, row.Form == null ? "none" : "connect"));
                            expectedSlots[name] = new JObject { ["expect"] = row.Form != null ? "connected" : "unconnected", ["source"] = "explicit", ["sourceRelation"] = relation };
                            if (row.SensorActivation != null) expectedParameters[activation] = row.SensorActivation.Value;
                            if (row.SensorChannel != null) expectedParameters[channel] = row.SensorChannel.Value;
                            continue;
                        }
                        if (relation == "sourceDrive")
                        {
                            var telegram = (JObject)slot["telegrams"][0];
                            string host = CopyHostPath((string)telegram["hardwarePath"], source, copy.Index, copy.HeadModuleName);
                            var payload = new JObject { ["technologyPath"] = copyPath, ["role"] = role };
                            if (role == "sensor") payload["sensorIndex"] = sensorIndex;
                            payload["hardwarePath"] = host;
                            foreach (var handle in DriveHandle((string)telegram["driveId"]).Properties()) payload[handle.Name] = handle.Value;
                            payload["telegramType"] = telegram["telegramType"].DeepClone();
                            if (encoder && Parameter(parameters, activation)?.Type == JTokenType.Boolean && Parameter(parameters, activation).Value<bool>()) payload["sensorActivation"] = true;
                            if (encoder && Parameter(parameters, channel)?.Type == JTokenType.Integer && Parameter(parameters, channel).Value<long>() is long number && number >= 1 && number <= TechnologyConnectionRules.MaxSensorChannel)
                                payload["sensorChannel"] = (int)number;
                            connectionRows.Add((payload, "connect"));
                            expectedSlots[name] = new JObject { ["expect"] = "telegram", ["source"] = "drive", ["hardwarePath"] = host, ["driveId"] = telegram["driveId"].DeepClone(),
                                ["telegramId"] = telegram["telegramId"].DeepClone(), ["telegramType"] = telegram["telegramType"].DeepClone(), ["telegramNumber"] = telegram["telegramNumber"].DeepClone(),
                                ["sourceTelegram"] = telegram.DeepClone() };
                            continue;
                        }
                        if (relation == "otherDrive")
                        {
                            // A shared object's connection to another drive is removed from the copy; an encoder is also switched off.
                            stripped.Add(new JObject { ["slot"] = name, ["telegrams"] = slot["telegrams"].DeepClone() });
                            if (encoder && Parameter(parameters, activation)?.Type == JTokenType.Boolean && Parameter(parameters, activation).Value<bool>())
                            {
                                var payload = new JObject { ["technologyPath"] = copyPath, ["role"] = role };
                                if (role == "sensor") payload["sensorIndex"] = sensorIndex;
                                payload["sensorActivation"] = false;
                                connectionRows.Add((payload, "none"));
                                expectedParameters[activation] = false;
                            }
                            expectedSlots[name] = new JObject { ["expect"] = "unconnected", ["source"] = "strippedOtherDrive" };
                            continue;
                        }
                        if (relation != "notExposed") expectedSlots[name] = new JObject { ["expect"] = "unconnected", ["source"] = relation == "unconnected" ? "unconnectedInSource" : relation };
                    }
                    target["expectedSlots"] = expectedSlots;
                    target["expectedParameters"] = expectedParameters;
                    target["strippedConnections"] = stripped;
                }
                copies.Add(copyRow);
            }
            for (int start = 0; start < connectionRows.Count; start += TechnologyConnectionRules.MaxRows)
            {
                var chunk = connectionRows.Skip(start).Take(TechnologyConnectionRules.MaxRows).ToList();
                var payload = new JObject { ["connections"] = new JArray(chunk.Select(c => (object)c.Row).ToArray()) };
                // Offline check of every row as to_connect will parse it.
                TechnologyConnectionRules.Rows((JObject)payload.DeepClone());
                steps.Add(new JObject { ["index"] = steps.Count, ["kind"] = "to_connect", ["payload"] = payload,
                    ["expectedActions"] = new JArray(chunk.Select(c => (object)new JObject { ["technologyPath"] = c.Row["technologyPath"].DeepClone(), ["action"] = c.Action }).ToArray()) });
            }
            return new JObject
            {
                ["source"] = new JObject { ["devicePath"] = source.DevicePath, ["headModuleName"] = source.HeadModuleName, ["telegrams"] = new JArray(sourceTelegrams.Select(t => (object)TelegramRow(t)).ToArray()) },
                ["relationRule"] = "A technology object belongs to the source drive when one of its slots is connected, by exact input and output address (bits = telegram byte start x 8), to exactly one Startdrive telegram of the source device; names are never compared.",
                ["relationGraph"] = new JArray(graph.Select(g => (object)g).ToArray()),
                ["selected"] = new JArray(selected.Select(s => s["technologyPath"]).ToArray()),
                ["skipped"] = skipped,
                ["copies"] = copies,
                ["steps"] = steps,
                ["order"] = "hardware_copy_device, then one to_copy per object (copies disconnected), then to_connect rows (at most 16 per step); one checkpoint before the first step, every step read back, then the whole relation graph read again.",
            };
        }

        // ---- Readback ----

        /// <summary>Checks the copied drives' telegrams before any connection: every telegram a row names exists exactly once at the
        /// predicted host path and drive object with the source telegram's type and number, and no other telegram of the project
        /// shares its addresses (which would make the exact-address relation ambiguous).</summary>
        internal static JArray CheckCopyTelegrams(JObject plan, IReadOnlyList<TechnologyConnectionRules.CatalogTelegram> telegrams)
        {
            var mismatches = new JArray();
            foreach (var copy in ((JArray)plan["copies"]).OfType<JObject>())
                foreach (var target in ((JArray)copy["technologyObjects"]).OfType<JObject>())
                    foreach (var slot in ((JObject)target["expectedSlots"]).Properties().Where(p => (string)p.Value["expect"] == "telegram"))
                    {
                        var expected = (JObject)slot.Value;
                        var found = telegrams.Where(t => t.HardwarePath == (string)expected["hardwarePath"] && t.DriveId == (string)expected["driveId"] && t.TelegramId == (string)expected["telegramId"]).ToList();
                        if (found.Count != 1) { mismatches.Add(new JObject { ["copy"] = copy["index"], ["technologyPath"] = target["technologyPath"], ["slot"] = slot.Name, ["field"] = "copyTelegram", ["expected"] = expected.DeepClone(), ["observed"] = found.Count }); continue; }
                        var telegram = found[0];
                        if (telegram.Type != (string)expected["telegramType"] || !JToken.DeepEquals(telegram.Number == null ? JValue.CreateNull() : new JValue(telegram.Number), expected["telegramNumber"] ?? JValue.CreateNull()))
                            mismatches.Add(new JObject { ["copy"] = copy["index"], ["technologyPath"] = target["technologyPath"], ["slot"] = slot.Name, ["field"] = "copyTelegramType", ["expected"] = expected.DeepClone(), ["observed"] = TelegramRow(telegram) });
                        var twins = telegrams.Where(t => !ReferenceEquals(t, telegram) && t.InputByte == telegram.InputByte && t.OutputByte == telegram.OutputByte && (t.InputByte >= 0 || t.OutputByte >= 0)).ToList();
                        if (twins.Count > 0)
                            mismatches.Add(new JObject { ["copy"] = copy["index"], ["technologyPath"] = target["technologyPath"], ["slot"] = slot.Name, ["field"] = "copyTelegramAddressShared",
                                ["observed"] = TelegramRow(telegram), ["sharedWith"] = new JArray(twins.Select(t => (object)TelegramRow(t)).ToArray()) });
                    }
            return mismatches;
        }

        private static JObject SlotState(Slot slot) => new JObject { ["connected"] = slot.Connected, ["inputAddressBits"] = slot.InputBits, ["outputAddressBits"] = slot.OutputBits, ["status"] = slot.Status };

        /// <summary>
        /// The readback after every step: per copy and object every slot as expected (a drive slot matched by exact address to
        /// exactly the planned telegram of its own copy, an explicit row's slot connected, every other slot unconnected) and every
        /// encoder parameter as expected; every object that existed before with its slots and parameters unchanged; the source
        /// drive's telegrams unchanged. Returns { copies, source, mismatches }.
        /// </summary>
        internal static JObject Verify(JObject plan, IReadOnlyList<TechnologyObject> before, IReadOnlyList<TechnologyConnectionRules.CatalogTelegram> telegramsBefore,
            IReadOnlyList<TechnologyObject> after, IReadOnlyList<TechnologyConnectionRules.CatalogTelegram> telegramsAfter)
        {
            var mismatches = new JArray();
            var afterByPath = after.GroupBy(o => o.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var copies = new JArray();
            var copyPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var copy in ((JArray)plan["copies"]).OfType<JObject>())
            {
                var rows = new JArray();
                foreach (var target in ((JArray)copy["technologyObjects"]).OfType<JObject>())
                {
                    string path = (string)target["technologyPath"];
                    copyPaths.Add(path);
                    void Miss(string slot, string field, JToken expected, JToken observed)
                        => mismatches.Add(new JObject { ["copy"] = copy["index"], ["copyName"] = copy["name"], ["technologyPath"] = path, ["slot"] = slot, ["field"] = field, ["expected"] = expected, ["observed"] = observed });
                    if (!afterByPath.TryGetValue(path, out var found) || found.Count != 1) { Miss(null, "technologyObject", path, found?.Count ?? 0); rows.Add(new JObject { ["technologyPath"] = path, ["verified"] = false }); continue; }
                    var item = found[0];
                    int start = mismatches.Count;
                    if (!string.Equals(item.Name, (string)target["name"], StringComparison.Ordinal)) Miss(null, "name", target["name"], item.Name);
                    if (item.Number != target.Value<int?>("number")) Miss(null, "number", target["number"], item.Number);
                    var expectedSlots = (JObject)target["expectedSlots"];
                    var slots = new JObject();
                    foreach (var slot in item.Slots)
                    {
                        var expected = expectedSlots[slot.Name] as JObject;
                        var state = SlotState(slot);
                        slots[slot.Name] = state;
                        string expect = expected?.Value<string>("expect") ?? "unconnected";
                        if (slot.Status == "notExposed" && expected == null) continue;
                        if (expect == "telegram")
                        {
                            var matches = TechnologyConnectionRules.Matches(CatalogSlot(item, slot), telegramsAfter);
                            state["telegrams"] = new JArray(matches.Select(m => (object)TelegramRow(m)).ToArray());
                            if (slot.Connected != true || matches.Count != 1 || matches[0].HardwarePath != (string)expected["hardwarePath"] || matches[0].DriveId != (string)expected["driveId"] || matches[0].TelegramId != (string)expected["telegramId"])
                                Miss(slot.Name, "driveTelegram", new JObject { ["hardwarePath"] = expected["hardwarePath"], ["driveId"] = expected["driveId"], ["telegramId"] = expected["telegramId"] }, state.DeepClone());
                        }
                        else if (expect == "connected") { if (slot.Connected != true) Miss(slot.Name, "connected", true, state.DeepClone()); }
                        else if (slot.Connected != false && !(slot.Connected == null && slot.Status == "notExposed")) Miss(slot.Name, "unplannedConnection", false, state.DeepClone());
                    }
                    foreach (var name in expectedSlots.Properties().Select(p => p.Name).Where(n => item.Slots.All(s => s.Name != n))) Miss(name, "slot", expectedSlots[name].DeepClone(), null);
                    var parameters = new JObject();
                    foreach (var parameter in ((JObject)target["expectedParameters"]).Properties())
                    {
                        var value = item.Parameters[parameter.Name];
                        parameters[parameter.Name] = value?.DeepClone();
                        if (!JToken.DeepEquals(value ?? JValue.CreateNull(), parameter.Value)) Miss(parameter.Name, "parameter", parameter.Value.DeepClone(), value?.DeepClone());
                    }
                    rows.Add(new JObject { ["technologyPath"] = path, ["sourceTechnologyPath"] = target["sourceTechnologyPath"], ["name"] = item.Name, ["number"] = item.Number,
                        ["slots"] = slots, ["parameters"] = parameters, ["verified"] = mismatches.Count == start });
                }
                copies.Add(new JObject { ["index"] = copy["index"], ["name"] = copy["name"], ["devicePath"] = copy["devicePath"], ["technologyObjects"] = rows,
                    ["verified"] = rows.All(r => r.Value<bool>("verified")) && !mismatches.OfType<JObject>().Any(m => m["copy"]?.Value<int>() == copy.Value<int>("index")) });
            }
            // Everything that existed before: unchanged slots and parameters (the sources included).
            int sourceStart = mismatches.Count;
            foreach (var old in before)
            {
                if (!afterByPath.TryGetValue(old.Path, out var found) || found.Count != 1) { mismatches.Add(new JObject { ["technologyPath"] = old.Path, ["field"] = "existingObject", ["observed"] = found?.Count ?? 0 }); continue; }
                var now = found[0];
                foreach (var slot in old.Slots)
                {
                    var match = now.Slots.FirstOrDefault(s => s.Name == slot.Name);
                    if (match == null || !JToken.DeepEquals(SlotState(slot), SlotState(match)))
                        mismatches.Add(new JObject { ["technologyPath"] = old.Path, ["slot"] = slot.Name, ["field"] = "existingSlot", ["expected"] = SlotState(slot), ["observed"] = match == null ? null : SlotState(match) });
                }
                if (!JToken.DeepEquals(old.Parameters, now.Parameters))
                    mismatches.Add(new JObject { ["technologyPath"] = old.Path, ["field"] = "existingParameters", ["expected"] = old.Parameters.DeepClone(), ["observed"] = now.Parameters.DeepClone() });
            }
            string sourceDevice = (string)plan["source"]["devicePath"];
            var sourceBefore = telegramsBefore.Where(t => Under(t.HardwarePath, sourceDevice)).Select(t => (object)TelegramRow(t)).ToArray();
            var sourceAfter = telegramsAfter.Where(t => Under(t.HardwarePath, sourceDevice)).Select(t => (object)TelegramRow(t)).ToArray();
            if (!JToken.DeepEquals(new JArray(sourceBefore), new JArray(sourceAfter)))
                mismatches.Add(new JObject { ["field"] = "sourceTelegrams", ["expected"] = new JArray(sourceBefore), ["observed"] = new JArray(sourceAfter) });
            bool unchanged = mismatches.Count == sourceStart;
            // No technology object other than the planned copies and their copied children may appear; copied children are disconnected.
            var known = new HashSet<string>(before.Select(o => o.Path), StringComparer.Ordinal);
            foreach (var extra in after.Where(o => !known.Contains(o.Path)))
            {
                if (copyPaths.Contains(extra.Path)) continue;
                if (extra.TopLevelPath == null || !copyPaths.Contains(extra.TopLevelPath)) { mismatches.Add(new JObject { ["technologyPath"] = extra.Path, ["field"] = "unplannedObject" }); continue; }
                foreach (var slot in extra.Slots.Where(s => s.Connected == true))
                    mismatches.Add(new JObject { ["technologyPath"] = extra.Path, ["slot"] = slot.Name, ["field"] = "unplannedConnection", ["expected"] = false, ["observed"] = SlotState(slot) });
            }
            return new JObject
            {
                ["copies"] = copies,
                ["source"] = new JObject { ["devicePath"] = sourceDevice, ["telegrams"] = new JArray(sourceAfter), ["unchanged"] = unchanged },
                ["mismatches"] = mismatches,
            };
        }
    }
}
