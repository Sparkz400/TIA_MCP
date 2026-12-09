using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// The drive_copy_with_technology_objects rules (DriveTechnologyCopyRules, #371): payload shape, the relation graph from exact
// address matches (never names), the shared/safety/unresolved/connection-target policy, names and DB numbers across steps,
// connection rows with encoder activation and channel, chunking, and the readback. Synthetic paths and numbers; nothing here
// is native evidence.
internal static class DriveTechnologyCopyChecks
{
    private const string Project = "/projects/P";
    private const string Source = Project + "/devices/Drive";
    private const string Other = Project + "/devices/Other";
    private const string Tech = Project + "/devices/S/items/PLC_1/plc/PLC_1/technology";

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refuse(Action action, string code, string label, string text = null)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code && (text == null || error.Message.Contains(text, StringComparison.Ordinal))) { Check(true, label); return; }
            catch (BridgeException error) { throw new InvalidOperationException("Expected " + code + " (" + label + "), observed " + error.Code + ": " + error.Message); }
            throw new InvalidOperationException("Expected " + code + ": " + label);
        }

        JObject Copy(int n) => new() { ["name"] = "Drive_" + n, ["headModuleName"] = "Axis_" + n, ["ipAddress"] = "192.168.0." + (20 + n), ["subnetName"] = "PN/IE_1" };
        JObject Payload(params JObject[] copies) => new() { ["sourceHardwarePath"] = Source, ["copies"] = new JArray(copies) };
        DriveTechnologyCopyRules.Slot Slot(string name, string role, bool? connected, int? bits = null, int? index = null, string status = "observed")
            => new() { Name = name, Role = role, SensorIndex = index, Connected = connected, InputBits = bits, OutputBits = bits, Status = status };
        TechnologyConnectionRules.CatalogTelegram Telegram(string host, string drive, int start, string type = "MainTelegram", string id = null)
            => new() { HardwarePath = host, DriveId = drive, TelegramId = id ?? type, Type = type, Number = 1, InputByte = start, OutputByte = start };
        DriveTechnologyCopyRules.TechnologyObject Axis(string name, int number, string safety = null, params DriveTechnologyCopyRules.Slot[] slots)
        {
            var axis = new DriveTechnologyCopyRules.TechnologyObject { Path = Tech + "/" + name, Name = name, OwnerPath = Tech, Composition = "TechnologicalObjects", Type = "TO_PositioningAxis",
                Version = "10.0", Number = number, SafetyReason = safety };
            axis.Slots.AddRange(slots);
            foreach (var slot in slots.Where(s => s.Role == "sensor"))
            {
                axis.Parameters[TechnologyConnectionRules.ActivationParameter("sensor", slot.SensorIndex)] = slot.SensorIndex == 0 || slot.Connected == true;
                axis.Parameters[TechnologyConnectionRules.ChannelParameter("sensor", slot.SensorIndex)] = 1;
            }
            return axis;
        }
        DriveTechnologyCopyRules.SourceDevice SourceDevice(int copies) => new() { DevicePath = Source, HeadModuleName = "Axis",
            CopyDevicePaths = Enumerable.Range(1, copies).Select(n => Project + "/devices/Drive_" + n).ToArray() };

        // Source drive: two drive objects; another drive; a TM channel at 8000 bits that no drive telegram has.
        var telegrams = new List<TechnologyConnectionRules.CatalogTelegram>
        {
            Telegram(Source + "/items/Axis", "DO1", 256), Telegram(Source + "/items/Axis", "DO2", 280),
            Telegram(Other + "/items/OtherAxis", "DO1", 300),
        };
        var posAxis = Axis("PosAxis", 1, null, Slot("actor", "actor", true, 256 * 8), Slot("sensor[0]", "sensor", true, 8000, 0), Slot("sensor[1]", "sensor", false, null, 1), Slot("torque", "torque", null, null, null, "notExposed"));
        var cam = new DriveTechnologyCopyRules.TechnologyObject { Path = Tech + "/PosAxis/children/OutputCams/Cam_1", Name = "Cam_1", OwnerPath = Tech + "/PosAxis", Composition = "OutputCams",
            TopLevelPath = Tech + "/PosAxis", Type = "TO_OutputCam", Number = 2 };
        cam.Slots.Add(Slot("outputCam", "outputCam", false));
        var speedAxis = Axis("SpeedAxis", 3, null, Slot("actor", "actor", true, 280 * 8));
        speedAxis.Type = "TO_SpeedAxis";
        var shared = Axis("SharedAxis", 4, null, Slot("actor", "actor", true, 300 * 8), Slot("sensor[0]", "sensor", true, 280 * 8, 0));
        var safety = Axis("F_Axis", 5, "A safety technology object.", Slot("actor", "actor", true, 256 * 8));
        var unrelated = Axis("Unrelated", 6, null, Slot("actor", "actor", true, 300 * 8));
        var objects = new List<DriveTechnologyCopyRules.TechnologyObject> { posAxis, cam, speedAxis, shared, safety, unrelated };
        var existing = objects.Select(o => new TechnologyCopyRules.ExistingObject { Name = o.Name, Path = o.Path, Kind = o.TopLevelPath == null ? "technology" : "technologyChild", Number = o.Number }).ToList();
        existing.Add(new TechnologyCopyRules.ExistingObject { Name = "Main", Path = "/p/blocks/Main", Kind = "block", Number = 1 });
        existing.Add(new TechnologyCopyRules.ExistingObject { Name = "Data", Path = "/p/blocks/Data", Kind = "block", Number = 7 });
        var children = new Dictionary<string, IReadOnlyList<string>> { [posAxis.Path] = new[] { "children/OutputCams/Cam_1" } };
        JObject Plan(JObject payload, int copies, List<DriveTechnologyCopyRules.TechnologyObject> with = null, List<TechnologyConnectionRules.CatalogTelegram> at = null)
            => DriveTechnologyCopyRules.Plan(DriveTechnologyCopyRules.Parse(payload, false), SourceDevice(copies), with ?? objects, at ?? telegrams, existing, children);
        JObject SensorRow(string path, int channelStart) => new() { ["technologyPath"] = path, ["role"] = "sensor", ["sensorIndex"] = 0, ["inputAddress"] = channelStart, ["outputAddress"] = channelStart };

        // Payload shape.
        var request = DriveTechnologyCopyRules.Parse(Payload(Copy(1), Copy(2)), false);
        Check(request.Copies.Count == 2 && request.Copies[1].Name == "Drive_2" && request.Copies[1].HeadModuleName == "Axis_2" && request.Device.Copies.Length == 2, "the device part is a hardware_copy_device payload");
        Refuse(() => DriveTechnologyCopyRules.Parse(Payload(), false), "DeviceCopyCountOutOfRange", "no copy is refused");
        Refuse(() => DriveTechnologyCopyRules.Parse(Payload(Enumerable.Range(1, 33).Select(Copy).ToArray()), false), "DeviceCopyCountOutOfRange", "33 copies exceed the to_copy bound", "1..32");
        var unknown = Payload(Copy(1)); unknown["keepDriveConnection"] = true;
        Refuse(() => DriveTechnologyCopyRules.Parse(unknown, false), "InvalidRequest", "an unknown field is refused", "keepDriveConnection");
        var replace = Payload(Copy(1)); replace["replaceExisting"] = true;
        Refuse(() => DriveTechnologyCopyRules.Parse(replace, false), "InvalidRequest", "replaceExisting is not offered");
        var recorded = Payload(Copy(1)); recorded["copyDevicePaths"] = new JArray(Project + "/devices/Drive_1");
        Refuse(() => DriveTechnologyCopyRules.Parse(recorded, false), "InvalidRequest", "recorded copy paths are refused from the caller", "recorded");
        Check(DriveTechnologyCopyRules.Parse(recorded, true).Copies.Count == 1, "recorded copy paths are accepted at apply");
        var badCopy = Payload(Copy(1)); badCopy["copies"][0]["number"] = 5;
        Refuse(() => DriveTechnologyCopyRules.Parse(badCopy, false), "InvalidRequest", "an unknown copy field is refused", "number");
        var mapOnly = Payload(Copy(1)); mapOnly["sharedToTargetCopy"] = new JObject { [shared.Path] = new JArray("Drive_1") };
        Refuse(() => DriveTechnologyCopyRules.Parse(mapOnly, false), "InvalidRequest", "a shared mapping without includeSharedTo is refused", "includeSharedTo");
        var badMap = Payload(Copy(1)); badMap["includeSharedTo"] = true; badMap["sharedToTargetCopy"] = new JObject { [shared.Path] = new JArray("Drive_9") };
        Refuse(() => DriveTechnologyCopyRules.Parse(badMap, false), "InvalidRequest", "a shared mapping to an unknown copy is refused", "Drive_9");
        var twice = Payload(Copy(1)); twice["technologyObjects"] = new JArray(speedAxis.Path, speedAxis.Path);
        Refuse(() => DriveTechnologyCopyRules.Parse(twice, false), "InvalidRequest", "an object selected twice is refused", "twice");
        var manyRows = Payload(Copy(1)); manyRows["copies"][0]["technologyConnections"] = new JArray(Enumerable.Range(0, 17).Select(i => (object)SensorRow(posAxis.Path, i)).ToArray());
        Refuse(() => DriveTechnologyCopyRules.Parse(manyRows, false), "InvalidRequest", "more than 16 explicit rows per copy are refused", "16");

        // The relation graph: exact addresses decide; names never do.
        var graph = DriveTechnologyCopyRules.Graph(objects, telegrams, Source).ToDictionary(g => (string)g["name"]);
        Check(graph.Count == 4 && !graph.ContainsKey("Unrelated") && !graph.ContainsKey("Cam_1"), "only objects with a slot on the source drive's telegrams are in the graph");
        Check((string)graph["PosAxis"]["class"] == "associated" && (string)graph["SpeedAxis"]["class"] == "associated" && (string)graph["SharedAxis"]["class"] == "shared" && (string)graph["F_Axis"]["class"] == "safety",
            "objects are classed associated, shared and safety");
        var posSlots = ((JArray)graph["PosAxis"]["slots"]).OfType<JObject>().ToDictionary(s => (string)s["slot"]);
        Check((string)posSlots["actor"]["relation"] == "sourceDrive" && (string)posSlots["actor"]["telegrams"][0]["driveId"] == "DO1" && (string)posSlots["sensor[0]"]["relation"] == "nonDrive"
            && (string)posSlots["sensor[1]"]["relation"] == "unconnected" && (string)posSlots["torque"]["relation"] == "notExposed" && posSlots["outputCam"].Value<bool>("child"),
            "each slot carries its relation and matched telegram; children's slots are listed");
        var renamed = Axis("Drive_Axis", 9, null, Slot("actor", "actor", true, 999 * 8));
        Check(DriveTechnologyCopyRules.Graph(new List<DriveTechnologyCopyRules.TechnologyObject> { renamed }, telegrams, Source).Count == 0, "an object named like the drive but not connected to it is not associated");
        Check(DriveTechnologyCopyRules.Relation(Slot("actor", "actor", null), new List<TechnologyConnectionRules.CatalogTelegram>(), Source) == "unreadable", "an unreadable slot is never guessed");
        var twin = new List<TechnologyConnectionRules.CatalogTelegram>(telegrams) { Telegram(Other + "/items/OtherAxis", "DO2", 280) };
        Check((string)DriveTechnologyCopyRules.Graph(objects, twin, Source).First(g => (string)g["name"] == "SpeedAxis")["class"] == "unresolved", "a slot matching two telegrams is unresolved");
        var supplementary = new List<TechnologyConnectionRules.CatalogTelegram>(telegrams) { Telegram(Source + "/items/Axis", "DO1", 500, "AdditionalTelegram") };
        var extra = Axis("Extra", 11, null, Slot("actor", "actor", true, 500 * 8));
        Check((string)DriveTechnologyCopyRules.Graph(new List<DriveTechnologyCopyRules.TechnologyObject> { extra }, supplementary, Source)[0]["class"] == "unresolved", "a slot on a telegram to_connect cannot name is unresolved");

        // Default plan: associated objects with every slot on drive telegrams are copied; the others are skipped and reported.
        var plan = Plan(Payload(Copy(1), Copy(2)), 2);
        var skipped = ((JArray)plan["skipped"]).OfType<JObject>().ToDictionary(s => (string)s["name"], s => (string)s["reason"]);
        Check(plan["selected"].Values<string>().SequenceEqual(new[] { speedAxis.Path }), "by default only SpeedAxis is copied");
        Check(skipped["PosAxis"] == "connectionTargetRequired" && skipped["SharedAxis"] == "sharedWithOtherDrive" && skipped["F_Axis"] == "safety" && skipped.Count == 3,
            "skips are reported with reasons: connection target required, shared, safety");
        var steps = ((JArray)plan["steps"]).OfType<JObject>().ToList();
        Check(steps.Select(s => (string)s["kind"]).SequenceEqual(new[] { "hardware_copy_device", "to_copy", "to_connect" }), "steps: device copy, to_copy, to_connect");
        Check(!steps[0]["payload"]!.Children<JProperty>().Any(p => p.Name == "technologyObjects") && (string)steps[0]["payload"]["copies"][1]["headModuleName"] == "Axis_2", "the device step is exactly a hardware_copy_device payload");
        Check(steps[1]["payload"]["copies"].Select(c => (string)c["name"]).SequenceEqual(new[] { "SpeedAxis_Drive_1", "SpeedAxis_Drive_2" }), "copy names are <object>_<copy> by default");
        Check(steps[1]["payload"]["copies"].Select(c => (int)c["number"]).SequenceEqual(new[] { 2, 8 }) || steps[1]["payload"]["copies"].Select(c => (int)c["number"]).SequenceEqual(new[] { 8, 9 }),
            "copy numbers are fixed in the step payload");
        var rows = (JArray)steps[2]["payload"]["connections"];
        Check(rows.Count == 2 && (string)rows[0]["hardwarePath"] == Project + "/devices/Drive_1/items/Axis_1" && (int)rows[0]["driveObjectNumber"] == 2 && (string)rows[0]["telegramType"] == "MainTelegram"
            && (string)rows[1]["hardwarePath"] == Project + "/devices/Drive_2/items/Axis_2" && (string)rows[0]["technologyPath"] == Tech + "/SpeedAxis_Drive_1",
            "each copy's actor is bound to its own drive object's telegram");
        Check(steps[2]["expectedActions"].All(a => (string)a["action"] == "connect"), "drive rows are planned as connect");
        var expected = (JObject)plan["copies"][1]["technologyObjects"][0]["expectedSlots"]["actor"];
        Check((string)expected["expect"] == "telegram" && (string)expected["hardwarePath"] == Project + "/devices/Drive_2/items/Axis_2" && (string)expected["driveId"] == "DO2", "the readback expects the copy's own telegram");
        Check(DriveTechnologyCopyRules.CopyHostPath(Source + "/items/Axis/items/Sub", SourceDevice(2), 1, "Axis_2") == Project + "/devices/Drive_2/items/Axis_2/items/Sub"
            && DriveTechnologyCopyRules.CopyHostPath(Source + "/items/Rack", SourceDevice(2), 0, "Axis_1") == Project + "/devices/Drive_1/items/Rack", "host paths map the device and head module segments");

        // Explicit targets for slots that are not drive telegrams; encoder activation and channel follow the source.
        var withTargets = Payload(Copy(1), Copy(2));
        withTargets["copies"][0]["technologyConnections"] = new JArray(SensorRow(posAxis.Path, 2112));
        withTargets["copies"][1]["technologyConnections"] = new JArray(SensorRow(posAxis.Path, 2176));
        plan = Plan(withTargets, 2);
        Check(plan["selected"].Values<string>().SequenceEqual(new[] { posAxis.Path, speedAxis.Path }), "with a target per copy PosAxis is copied");
        var connections = ((JArray)plan["steps"].Last()["payload"]["connections"]).OfType<JObject>().ToList();
        var posRows = connections.Where(r => ((string)r["technologyPath"]).Contains("PosAxis_Drive_2")).ToList();
        Check(posRows.Count == 2 && (string)posRows[0]["role"] == "actor" && (string)posRows[0]["hardwarePath"] == Project + "/devices/Drive_2/items/Axis_2" && (int)posRows[0]["driveObjectNumber"] == 1,
            "PosAxis_Drive_2's actor is bound to Drive_2 DO1");
        Check((int)posRows[1]["inputAddress"] == 2176 && posRows[1].Value<bool>("sensorActivation") && (int)posRows[1]["sensorChannel"] == 1, "the explicit encoder row keeps the source's activation and channel");
        var posCopy = ((JArray)plan["copies"][0]["technologyObjects"]).OfType<JObject>().First(t => (string)t["name"] == "PosAxis_Drive_1");
        Check((string)posCopy["expectedSlots"]["sensor[0]"]["expect"] == "connected" && (string)posCopy["expectedSlots"]["sensor[1]"]["expect"] == "unconnected" && posCopy["expectedSlots"]["torque"] == null
            && posCopy["expectedParameters"]["Sensor[1].Existent"].Value<bool>(), "expected slots and encoder parameters per copy");
        var toCopy = ((JArray)plan["steps"]).OfType<JObject>().Where(s => (string)s["kind"] == "to_copy").ToList();
        var numbers = toCopy.SelectMany(s => ((JArray)s["plan"]["copies"]).OfType<JObject>().SelectMany(c => new[] { (int)c["number"] }.Concat((c["children"] as JArray ?? new JArray()).Select(ch => (int)ch["number"])))).ToList();
        Check(numbers.Count == 6 && numbers.Distinct().Count() == 6 && !numbers.Intersect(existing.Where(e => e.Number != null).Select(e => e.Number!.Value)).Any(), "DB numbers (children included) are distinct across steps and free");
        Check(toCopy[0]["plan"]["copies"][0]["children"]![0]!["sourceChild"]!.ToString() == "children/OutputCams/Cam_1", "copied children are planned with numbers");
        var partial = Payload(Copy(1), Copy(2));
        partial["copies"][0]["technologyConnections"] = new JArray(SensorRow(posAxis.Path, 2112));
        Refuse(() => Plan(partial, 2), "ConnectionTargetRequired", "a target for only some copies is refused", "Drive_2 sensor[0]");
        var named = Payload(Copy(1)); named["technologyObjects"] = new JArray(posAxis.Path);
        Refuse(() => Plan(named, 1), "ConnectionTargetRequired", "a named object without targets is refused");
        var onDrive = Payload(Copy(1));
        onDrive["copies"][0]["technologyConnections"] = new JArray(new JObject { ["technologyPath"] = speedAxis.Path, ["role"] = "actor", ["inputAddress"] = 8, ["outputAddress"] = 8 });
        Refuse(() => Plan(onDrive, 1), "InvalidRequest", "an explicit row for a drive slot is refused", "automatically");
        var replaceRow = Payload(Copy(1)); var r0 = SensorRow(posAxis.Path, 2112); r0["replaceConnected"] = true; replaceRow["copies"][0]["technologyConnections"] = new JArray(r0);
        Refuse(() => Plan(replaceRow, 1), "InvalidRequest", "replaceConnected does not apply", "replaceConnected");
        var notCopied = Payload(Copy(1)); notCopied["copies"][0]["technologyConnections"] = new JArray(SensorRow(unrelated.Path, 2112));
        Refuse(() => Plan(notCopied, 1), "InvalidRequest", "a row for an object not copied is refused", "does not copy");
        var duplicateSlot = Payload(Copy(1)); duplicateSlot["copies"][0]["technologyConnections"] = new JArray(SensorRow(posAxis.Path, 2112), SensorRow(posAxis.Path, 2176));
        Refuse(() => Plan(duplicateSlot, 1), "InvalidRequest", "a slot named twice for one copy is refused", "second time");
        var unexposed = Payload(Copy(1)); unexposed["copies"][0]["technologyConnections"] = new JArray(SensorRow(posAxis.Path, 2112), new JObject { ["technologyPath"] = posAxis.Path, ["role"] = "torque", ["inputAddress"] = 8, ["outputAddress"] = 8 });
        Refuse(() => Plan(unexposed, 1), "InvalidRequest", "a row for a slot the object does not expose is refused", "does not expose");

        // Shared objects: refused when named, copied only with an explicit mapping, without the other drive's connection.
        var namedShared = Payload(Copy(1), Copy(2)); namedShared["technologyObjects"] = new JArray(shared.Path);
        Refuse(() => Plan(namedShared, 2), "SharedTechnologyObjectNotMapped", "a named shared object without includeSharedTo is refused", "includeSharedTo");
        var unmapped = Payload(Copy(1), Copy(2)); unmapped["includeSharedTo"] = true;
        Refuse(() => Plan(unmapped, 2), "SharedTechnologyObjectNotMapped", "includeSharedTo without a mapping entry is refused", "sharedToTargetCopy");
        var mapped = Payload(Copy(1), Copy(2)); mapped["includeSharedTo"] = true; mapped["sharedToTargetCopy"] = new JObject { [shared.Path] = new JArray("Drive_2") };
        plan = Plan(mapped, 2);
        var sharedCopies = ((JArray)plan["copies"]).OfType<JObject>().SelectMany(c => ((JArray)c["technologyObjects"]).OfType<JObject>()).Where(t => (string)t["sourceTechnologyPath"] == shared.Path).ToList();
        Check(sharedCopies.Count == 1 && (string)sharedCopies[0]["name"] == "SharedAxis_Drive_2", "the shared object is copied only for the mapped copy");
        Check((string)sharedCopies[0]["expectedSlots"]["actor"]["source"] == "strippedOtherDrive" && (string)sharedCopies[0]["expectedSlots"]["sensor[0]"]["driveId"] == "DO2"
            && (string)sharedCopies[0]["strippedConnections"][0]["slot"] == "actor", "the copy keeps the source drive's slot and loses the other drive's");
        var notShared = Payload(Copy(1)); notShared["includeSharedTo"] = true; notShared["sharedToTargetCopy"] = new JObject { [speedAxis.Path] = new JArray("Drive_1") };
        Refuse(() => Plan(notShared, 1), "InvalidRequest", "a mapping for an object that is not shared is refused", "not a technology object shared");

        // Safety, unknown and unrelated objects.
        var namedSafety = Payload(Copy(1)); namedSafety["technologyObjects"] = new JArray(safety.Path);
        Refuse(() => Plan(namedSafety, 1), "SafetyBoundary", "a named safety object is refused");
        var namedUnrelated = Payload(Copy(1)); namedUnrelated["technologyObjects"] = new JArray(unrelated.Path);
        Refuse(() => Plan(namedUnrelated, 1), "TechnologyObjectNotAssociated", "an object without a connection to the source drive is refused", "exact address");
        var namedChild = Payload(Copy(1)); namedChild["technologyObjects"] = new JArray(cam.Path);
        Refuse(() => Plan(namedChild, 1), "TechnologyObjectNotAssociated", "a child object is copied with its owner only", "child");
        var namedMissing = Payload(Copy(1)); namedMissing["technologyObjects"] = new JArray(Tech + "/Nope");
        Refuse(() => Plan(namedMissing, 1), "TechnologyObjectNotFound", "an unknown object is refused");
        var namedTwin = Payload(Copy(1)); namedTwin["technologyObjects"] = new JArray(speedAxis.Path);
        Refuse(() => Plan(namedTwin, 1, null, twin), "ConnectionUnresolved", "a named object with an ambiguous slot is refused");
        Refuse(() => Plan(Payload(Copy(1)), 1, new List<DriveTechnologyCopyRules.TechnologyObject> { safety, unrelated }), "NoAssociatedTechnologyObjects", "nothing copyable refers to hardware_copy_device", "safety");
        Refuse(() => Plan(Payload(Copy(1)), 1, objects, new List<TechnologyConnectionRules.CatalogTelegram> { telegrams[2] }), "NoAssociatedTechnologyObjects", "a source without telegrams is refused", "no Startdrive");

        // Names.
        var clash = Payload(Copy(1), Copy(2)); clash["copies"][1]["technologyNames"] = new JObject { [speedAxis.Path] = "SpeedAxis_Drive_1" };
        Refuse(() => Plan(clash, 2), "DuplicateCopyName", "two copies with one name are refused", "SpeedAxis_Drive_1");
        var taken = Payload(Copy(1)); taken["copies"][0]["technologyNames"] = new JObject { [speedAxis.Path] = "Unrelated" };
        Refuse(() => Plan(taken, 1), "ObjectExists", "a name that exists is refused by to_copy's rules", "Unrelated");
        var wrongName = Payload(Copy(1)); wrongName["copies"][0]["technologyNames"] = new JObject { [shared.Path] = "X" };
        Refuse(() => Plan(wrongName, 1), "InvalidRequest", "a name for an object the copy does not get is refused", "does not get");
        var custom = Payload(Copy(1)); custom["copies"][0]["technologyNames"] = new JObject { [speedAxis.Path] = "Line 2 axis" };
        Check((string)Plan(custom, 1)["copies"][0]["technologyObjects"][0]["technologyPath"] == Tech + "/Line%202%20axis", "a given name is escaped in the copy path");

        // Chunking: at most 16 rows per to_connect step.
        plan = Plan(Payload(Enumerable.Range(1, 17).Select(Copy).ToArray()), 17);
        var connectSteps = ((JArray)plan["steps"]).OfType<JObject>().Where(s => (string)s["kind"] == "to_connect").ToList();
        Check(connectSteps.Count == 2 && ((JArray)connectSteps[0]["payload"]["connections"]).Count == 16 && ((JArray)connectSteps[1]["payload"]["connections"]).Count == 1, "17 rows become two to_connect steps");

        // Readback: copy telegrams before connecting, then the whole graph.
        plan = Plan(withTargets, 2);
        var after = new List<TechnologyConnectionRules.CatalogTelegram>(telegrams)
        {
            Telegram(Project + "/devices/Drive_1/items/Axis_1", "DO1", 320), Telegram(Project + "/devices/Drive_1/items/Axis_1", "DO2", 344),
            Telegram(Project + "/devices/Drive_2/items/Axis_2", "DO1", 368), Telegram(Project + "/devices/Drive_2/items/Axis_2", "DO2", 392),
        };
        Check(DriveTechnologyCopyRules.CheckCopyTelegrams(plan, after).Count == 0, "copied telegrams are found at the predicted paths");
        Check(DriveTechnologyCopyRules.CheckCopyTelegrams(plan, telegrams).Count == 4, "a missing copy telegram is reported per slot");
        var crowded = new List<TechnologyConnectionRules.CatalogTelegram>(after) { Telegram(Other + "/items/OtherAxis", "DO3", 320) };
        Check(DriveTechnologyCopyRules.CheckCopyTelegrams(plan, crowded).OfType<JObject>().Any(m => (string)m["field"] == "copyTelegramAddressShared"), "a copy telegram sharing its addresses is reported");
        List<DriveTechnologyCopyRules.TechnologyObject> Copied(Func<string, int, DriveTechnologyCopyRules.Slot, DriveTechnologyCopyRules.Slot> tweak = null)
        {
            var result = objects.Select(o => o).ToList();
            foreach (var copy in ((JArray)plan["copies"]).OfType<JObject>())
                foreach (var target in ((JArray)copy["technologyObjects"]).OfType<JObject>())
                {
                    var source = objects.First(o => o.Path == (string)target["sourceTechnologyPath"]);
                    int index = (int)copy["index"];
                    var item = new DriveTechnologyCopyRules.TechnologyObject { Path = (string)target["technologyPath"], Name = (string)target["name"], Number = (int)target["number"], OwnerPath = Tech,
                        Composition = "TechnologicalObjects", Parameters = (JObject)target["expectedParameters"].DeepClone() };
                    foreach (var slot in source.Slots)
                    {
                        var expect = (JObject)target["expectedSlots"][slot.Name];
                        DriveTechnologyCopyRules.Slot copied;
                        if (expect == null) copied = Slot(slot.Name, slot.Role, slot.Connected, null, slot.SensorIndex, slot.Status);
                        else if ((string)expect["expect"] == "telegram")
                        {
                            var telegram = after.First(t => t.HardwarePath == (string)expect["hardwarePath"] && t.DriveId == (string)expect["driveId"]);
                            copied = Slot(slot.Name, slot.Role, true, telegram.InputByte * 8, slot.SensorIndex);
                        }
                        else if ((string)expect["expect"] == "connected") copied = Slot(slot.Name, slot.Role, true, 2112 + 64 * index, slot.SensorIndex);
                        else copied = Slot(slot.Name, slot.Role, false, null, slot.SensorIndex);
                        item.Slots.Add(tweak?.Invoke(item.Name, index, copied) ?? copied);
                    }
                    result.Add(item);
                    foreach (var child in (target["children"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        var copiedChild = new DriveTechnologyCopyRules.TechnologyObject { Path = item.Path + "/children/OutputCams/Cam_" + (10 + index), Name = "Cam_" + (10 + index), TopLevelPath = item.Path, Number = (int)child["number"] };
                        copiedChild.Slots.Add(Slot("outputCam", "outputCam", false));
                        result.Add(copiedChild);
                    }
                }
            return result;
        }
        var verified = DriveTechnologyCopyRules.Verify(plan, objects, telegrams, Copied(), after);
        Check(((JArray)verified["mismatches"]).Count == 0 && verified["copies"].All(c => c.Value<bool>("verified")) && verified["source"].Value<bool>("unchanged"), "a complete copy verifies; TIA-named copied children are accepted");
        var wrongDrive = DriveTechnologyCopyRules.Verify(plan, objects, telegrams, Copied((name, index, slot) => name == "SpeedAxis_Drive_2" && slot.Name == "actor" ? Slot("actor", "actor", true, 280 * 8) : null), after);
        Check(wrongDrive["mismatches"].Any(m => (string)m["field"] == "driveTelegram" && (string)m["copyName"] == "Drive_2") && !verified["copies"].Any(c => !c.Value<bool>("verified"))
            && !wrongDrive["copies"][1].Value<bool>("verified") && wrongDrive["copies"][0].Value<bool>("verified"), "a copy bound to the source drive fails only its own copy");
        var dangling = DriveTechnologyCopyRules.Verify(plan, objects, telegrams, Copied((name, index, slot) => name == "PosAxis_Drive_1" && slot.Name == "sensor[1]" ? Slot("sensor[1]", "sensor", true, 4096, 1) : null), after);
        Check(dangling["mismatches"].Any(m => (string)m["field"] == "unplannedConnection" && (string)m["slot"] == "sensor[1]"), "an unplanned connection on a copy is reported");
        var changedSource = Copied();
        changedSource[changedSource.IndexOf(speedAxis)] = Axis("SpeedAxis", 3, null, Slot("actor", "actor", false));
        Check(DriveTechnologyCopyRules.Verify(plan, objects, telegrams, changedSource, after)["mismatches"].Any(m => (string)m["field"] == "existingSlot" && (string)m["technologyPath"] == speedAxis.Path),
            "a changed source slot is reported");
        var movedTelegram = after.Select(t => t.HardwarePath == Source + "/items/Axis" && t.DriveId == "DO1" ? Telegram(t.HardwarePath, t.DriveId, 600) : t).ToList();
        var moved = DriveTechnologyCopyRules.Verify(plan, objects, telegrams, Copied(), movedTelegram);
        Check(moved["mismatches"].Any(m => (string)m["field"] == "sourceTelegrams") && !moved["source"].Value<bool>("unchanged"), "a changed source telegram is reported");
        var badParameter = Copied();
        badParameter.First(o => o.Name == "PosAxis_Drive_2").Parameters["Sensor[1].Existent"] = false;
        Check(DriveTechnologyCopyRules.Verify(plan, objects, telegrams, badParameter, after)["mismatches"].Any(m => (string)m["field"] == "parameter" && (string)m["slot"] == "Sensor[1].Existent"), "a lost encoder activation is reported");
        var stray = Copied(); stray.Add(Axis("Stray", 50, null));
        Check(DriveTechnologyCopyRules.Verify(plan, objects, telegrams, stray, after)["mismatches"].Any(m => (string)m["field"] == "unplannedObject"), "an unplanned object is reported");
        var missing = Copied().Where(o => o.Name != "SpeedAxis_Drive_1").ToList();
        Check(DriveTechnologyCopyRules.Verify(plan, objects, telegrams, missing, after)["mismatches"].Any(m => (string)m["field"] == "technologyObject"), "a missing copy is reported");
        return count;
    }
}
