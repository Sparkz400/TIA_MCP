using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// drive_observe's parameter sources and reference comparison, the drive_parameter_copy payload rules, the compile message
// locations and parameter references, and the device inventory row rules. Synthetic rows in the drive_observe shape; the
// axis names follow a rack of ET 200SP-hosted drives (field report of 1 December 2026), not any customer project.
internal static class DriveMotorDataChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refuse(Action action, string code, string label, string text = null)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code && (text == null || error.Message.Contains(text))) { Check(true, label); return; }
            throw new InvalidOperationException("Expected " + code + ": " + label);
        }

        // p versus r and the offline write candidate rule.
        Check(DriveMotorDataRules.Kind("p0305[0]") == "p" && DriveMotorDataRules.Kind("r0305") == "r" && DriveMotorDataRules.Kind("p") == null
            && DriveMotorDataRules.Kind("parameter") == null && DriveMotorDataRules.Kind(null) == null, "p and r parameters are told apart by their name");
        Check(DriveMotorDataRules.WriteCandidate("p0305[0]", DriveMotorDataRules.FromParameters, "scalar", false, out var reason) && reason == null,
            "a scalar p-parameter of Parameters is an offline write candidate");
        Check(!DriveMotorDataRules.WriteCandidate("r0305", DriveMotorDataRules.FromParameters, "scalar", false, out reason) && reason.Contains("read-only"), "an r-parameter is read-only");
        Check(!DriveMotorDataRules.WriteCandidate("p0305[0]", DriveMotorDataRules.FromReadParameters, "scalar", false, out reason) && reason.Contains("ReadParameters"),
            "a parameter read only through ReadParameters is not a write candidate");
        Check(!DriveMotorDataRules.WriteCandidate("p0840[0]", DriveMotorDataRules.FromParameters, "reference", false, out reason) && reason.Contains("BICO"), "a BICO sink is not a write candidate");
        Check(!DriveMotorDataRules.WriteCandidate("p0340[0]", DriveMotorDataRules.FromParameters, "scalar", true, out reason) && reason.Contains("dedicated"), "a protected number is not a write candidate");
        Check(DriveWriteRules.Protected(340) && DriveWriteRules.Protected(3900) && !DriveWriteRules.Protected(305) && !DriveWriteRules.Protected(611) && !DriveWriteRules.Protected(1460),
            "the controller calculation (p0340) and quick commissioning (p3900) stay protected; motor data and gains do not");

        // Nearest order number and firmware: self first, then parents, then the device; each value names where it came from.
        var identity = DriveMotorDataRules.NearestIdentity(new List<(string, string, string)>
        {
            ("/d/items/Rack/items/Axis_1/items/Drive", null, null), ("/d/items/Rack/items/Axis_1", "6SL0000-0AA00-0AA0", null), ("/d/items/Rack", null, "V3.0"), ("/d", "6ES7000-0AA00-0AA0", "V9.9")
        });
        Check((string)identity["orderNumber"] == "6SL0000-0AA00-0AA0" && (string)identity["orderNumberSource"] == "/d/items/Rack/items/Axis_1"
            && (string)identity["firmware"] == "V3.0" && (string)identity["firmwareSource"] == "/d/items/Rack", "order number and firmware come from the nearest item exposing each");
        var none = DriveMotorDataRules.NearestIdentity(new List<(string, string, string)> { ("/d/items/A", " ", null) });
        Check(none["orderNumber"].Type == JTokenType.Null && none["orderNumberSource"].Type == JTokenType.Null, "a blank attribute is not an identity");

        // Reference keys follow drive_observe's driveId.
        Check(DriveMotorDataRules.ReferenceKey(new JObject { ["hardwarePath"] = "/a", ["driveObjectNumber"] = 2 }) == "/a#DO2"
            && DriveMotorDataRules.ReferenceKey(new JObject { ["hardwarePath"] = "/a", ["driveObjectIndex"] = 0 }) == "/a#DO@0" && DriveMotorDataRules.ReferenceKey(null) == null,
            "a reference names its drive object as DO<number> or DO@<index>");
        Refuse(() => DriveMotorDataRules.ReferenceKey(new JObject { ["hardwarePath"] = "", ["driveObjectNumber"] = 2 }), "InvalidRequest", "a reference without hardwarePath is refused");
        Refuse(() => DriveMotorDataRules.ReferenceKey(new JObject { ["hardwarePath"] = "/a" }), "InvalidRequest", "a reference without handle is refused", "exactly one");
        Refuse(() => DriveMotorDataRules.ReferenceKey(new JObject { ["hardwarePath"] = "/a", ["driveObjectNumber"] = 2, ["x"] = 1 }), "InvalidRequest", "a reference with extra fields is refused");

        // Comparison: one correctly configured reference axis, one matching axis, one with wrong motor data, one lacking a number.
        JObject Value(string type, string text) => new JObject { ["kind"] = "scalar", ["type"] = type, ["text"] = text };
        JObject Param(string name, int number, JObject value) => new JObject { ["name"] = name, ["number"] = number, ["arrayIndex"] = 0, ["value"] = value };
        JObject Drive(string path, string driveId, bool complete, params JObject[] rows)
        {
            var sources = new JObject();
            foreach (var row in rows)
                sources[(string)row["name"]] = new JObject { ["kind"] = DriveMotorDataRules.Kind((string)row["name"]), ["source"] = DriveMotorDataRules.FromParameters,
                    ["offlineWriteCandidate"] = DriveMotorDataRules.Kind((string)row["name"]) == "p" && (string)row["value"]["kind"] == "scalar" };
            return new JObject { ["key"] = DriveMotorDataRules.Key(path, driveId), ["hardwarePath"] = path, ["driveId"] = driveId, ["parameters"] = new JArray(rows), ["sources"] = sources, ["complete"] = complete };
        }
        const string single = "System.Single";
        var reference = Drive("/r/Axis_1", "DO2", true, Param("p0305[0]", 305, Value(single, "2.6")), Param("p0318[0]", 318, Value(single, "2.4")), Param("p0611[0]", 611, Value(single, "30")));
        var same = Drive("/r/Axis_2", "DO2", true, Param("p0305[0]", 305, Value(single, "2.6")), Param("p0318[0]", 318, Value(single, "2.4")), Param("p0611[0]", 611, Value(single, "30")));
        var wrong = Drive("/r/Axis_3", "DO2", true, Param("p0305[0]", 305, Value(single, "0")), Param("p0318[0]", 318, Value(single, "2.4")), Param("p0611[0]", 611, Value(single, "0")));
        var display = Drive("/r/Drive_1", "DO@0", true, Param("r0305", 305, Value(single, "0")), Param("p0318[0]", 318, Value(single, "2.4")));
        var partial = Drive("/r/Axis_4", "DO2", false, Param("p0305[0]", 305, Value(single, "2.6")), Param("p0318[0]", 318, Value(single, "2.4")), Param("p0611[0]", 611, Value(single, "30")));
        var comparison = DriveMotorDataRules.Compare(new List<JObject> { reference, same, wrong, display, partial }, "/r/Axis_1#DO2", new[] { 611, 305, 318 });
        var byKey = ((JArray)comparison["drives"]).ToDictionary(row => (string)row["key"]);
        Check((string)comparison["status"] == "compared" && ((JArray)comparison["drives"]).Count == 4 && !byKey.ContainsKey("/r/Axis_1#DO2"),
            "every drive but the reference is compared");
        Check((string)byKey["/r/Axis_2#DO2"]["status"] == "matches" && ((JArray)byKey["/r/Axis_2#DO2"]["differences"]).Count == 0, "an axis with the reference's motor data matches");
        var differences = (JArray)byKey["/r/Axis_3#DO2"]["differences"];
        Check((string)byKey["/r/Axis_3#DO2"]["status"] == "differs" && differences.Select(row => (string)row["name"]).SequenceEqual(new[] { "p0305[0]", "p0611[0]" })
            && (string)differences[0]["reference"]["text"] == "2.6" && (string)differences[0]["value"]["text"] == "0"
            && ((JArray)byKey["/r/Axis_3#DO2"]["copyCandidates"]).Select(t => (string)t).SequenceEqual(new[] { "p0305[0]", "p0611[0]" }),
            "an axis with unset motor data lists each difference with both values and as copy candidates");
        var displayRow = byKey["/r/Drive_1#DO@0"];
        Check((string)displayRow["status"] == "differs" && ((JArray)displayRow["missing"]).Select(t => (string)t).SequenceEqual(new[] { "p0305[0]", "p0611[0]" })
            && ((JArray)displayRow["onlyOnThisDrive"]).Select(t => (string)t).SequenceEqual(new[] { "r0305" }) && ((JArray)displayRow["copyCandidates"]).Count == 0,
            "a drive with r0305 instead of p0305 is never matched by number alone: its names are missing and extra");
        Check((string)byKey["/r/Axis_4#DO2"]["status"] == "matchesObservedRows" && (int)comparison["summary"]["matching"] == 1 && (int)comparison["summary"]["differing"] == 2
            && (int)comparison["summary"]["matchingObservedRowsOnly"] == 1, "a paged drive matches its observed rows only, never the whole reference");
        Check(((JArray)comparison["parameterNumbers"]).Select(t => (int)t).SequenceEqual(new[] { 305, 318, 611 }), "the compared numbers are listed in order");
        var bico = Drive("/r/Axis_5", "DO2", true, Param("p0305[0]", 305, new JObject { ["kind"] = "reference", ["driveId"] = "DO1", ["parameterName"] = "r0001" }));
        var withBico = DriveMotorDataRules.Compare(new List<JObject> { reference, bico }, "/r/Axis_1#DO2", new[] { 305 });
        Check(((JArray)withBico["drives"][0]["notComparable"]).Select(t => (string)t).Contains("p0305[0]"), "a non-scalar value is not comparable, never equal or different");
        var lost = DriveMotorDataRules.Compare(new List<JObject> { same }, "/r/Axis_1#DO2", new[] { 305 });
        Check((string)lost["status"] == "referenceNotObserved" && ((JArray)lost["drives"]).Count == 0, "a reference outside the observed page says so instead of comparing");

        // drive_parameter_copy payload rules.
        JObject Handle(string path, string key = "driveObjectNumber", long value = 2) => new JObject { ["hardwarePath"] = path, [key] = value };
        JObject Payload(JArray names, params JObject[] targets) => new JObject { ["source"] = Handle("/r/Axis_1"), ["parameters"] = names, ["targets"] = new JArray(targets) };
        var parsed = DriveMotorDataRules.CopyPayload(Payload(new JArray("p0305[0]", "p0611[0]"), Handle("/r/Axis_3"), Handle("/r/Axis_4", "driveObjectIndex", 0)));
        Check(parsed.Names.SequenceEqual(new[] { "p0305[0]", "p0611[0]" }) && parsed.Targets.Length == 2 && DriveMotorDataRules.HandleKey(parsed.Targets[1]) == "/r/Axis_4#DO@0",
            "a copy names the source, the parameters and the targets by drive_observe's handles");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray("r0305"), Handle("/r/Axis_3"))), "ReadOnlyParameter", "an r-parameter is never copied");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray("p0305[0]", "p0301[0]"), Handle("/r/Axis_3"))), "InvalidRequest", "the motor code is not copied with motor data", "recalculate");
        Check(DriveMotorDataRules.Number("p0305[0]") == 305 && DriveMotorDataRules.Number("r0611") == 611 && DriveMotorDataRules.Number("p") == null && DriveMotorDataRules.Number("p0305[x]") == null,
            "the parameter number is read from the name");
        var codeRef = Drive("/r/Axis_1", "DO2", true, Param("p0301[0]", 301, Value("System.UInt32", "12345")), Param("p0305[0]", 305, Value(single, "2.6")));
        var codeOther = Drive("/r/Axis_3", "DO2", true, Param("p0301[0]", 301, Value("System.UInt32", "0")), Param("p0305[0]", 305, Value(single, "0")));
        var codeCompare = DriveMotorDataRules.Compare(new List<JObject> { codeRef, codeOther }, "/r/Axis_1#DO2", new[] { 301, 305 });
        Check(((JArray)codeCompare["drives"][0]["differences"]).Count == 2 && ((JArray)codeCompare["drives"][0]["copyCandidates"]).Select(t => (string)t).SequenceEqual(new[] { "p0305[0]" }),
            "a differing motor code is reported but never a copy candidate");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray("p0305[0]", "p0305[0]"), Handle("/r/Axis_3"))), "InvalidRequest", "a repeated parameter is refused", "Duplicate");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray(), Handle("/r/Axis_3"))), "InvalidRequest", "no parameters are refused");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray("p0305[0]"))), "InvalidRequest", "no targets are refused");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray("p0305[0]"), Handle("/r/Axis_1"))), "InvalidRequest", "the source as target is refused", "repeats");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray("p0305[0]"), Handle("/r/Axis_3"), Handle("/r/Axis_3"))), "InvalidRequest", "a repeated target is refused", "repeats");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray("p0305[0]"), new JObject { ["hardwarePath"] = "/r/Axis_3", ["driveObjectNumber"] = 2, ["driveObjectIndex"] = 0 })),
            "InvalidRequest", "a target with both handles is refused", "exactly one");
        Refuse(() => DriveMotorDataRules.CopyPayload(new JObject { ["source"] = Handle("/r/Axis_1"), ["parameters"] = new JArray("p0305[0]"), ["targets"] = new JArray(Handle("/x")), ["compile"] = true }),
            "InvalidRequest", "an unknown payload field is refused", "exactly source");
        Refuse(() => DriveMotorDataRules.CopyPayload(Payload(new JArray("p0305[0]"), Enumerable.Range(0, 33).Select(i => Handle("/t" + i)).ToArray())), "InvalidRequest", "more than 32 targets are refused");
        Check(DriveMotorDataRules.CopyStatus("p0305[0]", Value(single, "2.6"), Value(single, "0")) == "write" && DriveMotorDataRules.CopyStatus("p0305[0]", Value(single, "2.6"), Value(single, "2.6")) == "unchanged",
            "a differing row is written and an equal row is left alone");
        Refuse(() => DriveMotorDataRules.CopyStatus("p0840[0]", new JObject { ["kind"] = "reference" }, Value(single, "0")), "UnsupportedParameterValue", "a BICO source value is not copied");
        Refuse(() => DriveMotorDataRules.CopyStatus("p0840[0]", Value(single, "0"), new JObject { ["kind"] = "unavailable" }), "UnsupportedParameterValue", "an unavailable target value is not overwritten");

        // Compile messages: parameter references without the UI wording, location by the message tree, hardware path by unique name.
        var refs = CompileMessageRules.ParameterReferences("Thermische Zeitkonstante p0611 sehr klein; Stillstandsstrom (p318) weicht von p305[1] ab; r0305 und p0611 erneut; IP4 x1p2 0p3");
        Check(refs.Select(r => (string)r["text"]).SequenceEqual(new[] { "p0611", "p318", "p305[1]", "r0305" }) && (int)refs[0]["number"] == 611 && (int)refs[2]["index"] == 1 && (string)refs[3]["kind"] == "r",
            "parameter references are read in any UI language, once each, never inside other words");
        Check(CompileMessageRules.ParameterReferences(null).Count == 0 && CompileMessageRules.ParameterReferences("p123456").Count == 0, "no text or a six-digit token gives no reference");
        var names = new Dictionary<string, string[]>
        {
            ["Station"] = new[] { "/projects/P/devices/Station" },
            ["Axis_1"] = new[] { "/projects/P/devices/Station/items/Rack_0/items/Axis_1" },
            ["Drive"] = new[] { "/projects/P/devices/Station/items/Rack_0/items/Axis_1/items/Drive", "/projects/P/devices/Other/items/Drive" },
            ["Twice"] = new[] { "/projects/P/devices/A/items/Twice", "/projects/P/devices/B/items/Twice" },
        };
        Func<string, IReadOnlyList<string>> lookup = name => names.TryGetValue(name, out var paths) ? paths : Array.Empty<string>();
        var messages = new JArray(
            new JObject { ["description"] = "", ["path"] = "Station", ["state"] = "Warning", ["depth"] = 0 },
            new JObject { ["description"] = "", ["path"] = "Axis_1", ["state"] = "Warning", ["depth"] = 1 },
            new JObject { ["description"] = "Thermal time constant p0611 not set.", ["path"] = "", ["state"] = "Warning", ["depth"] = 2 },
            new JObject { ["description"] = "Standstill current p0318 differs from p0305.", ["path"] = "", ["state"] = "Warning", ["depth"] = 2 },
            new JObject { ["description"] = "Compiled.", ["path"] = "Block_1", ["state"] = "Success", ["depth"] = 1 },
            new JObject { ["description"] = "", ["path"] = "Twice", ["state"] = "Error", ["depth"] = 1 },
            new JObject { ["description"] = "Something about p1460.", ["path"] = "Drive", ["state"] = "Warning", ["depth"] = 2 });
        var groups = CompileMessageRules.Annotate(messages, lookup);
        Check((string)messages[2]["hardwarePath"] == "/projects/P/devices/Station/items/Rack_0/items/Axis_1" && ((JArray)messages[2]["location"]).Select(t => (string)t).SequenceEqual(new[] { "Station", "Axis_1" })
            && ((JArray)messages[3]["parameters"]).Select(p => (int)p["number"]).SequenceEqual(new[] { 318, 305 }), "a finding below a module row names that module's hardware path and its parameters");
        Check(messages[4]["location"] == null && messages[4]["parameters"] == null, "Success rows stay as they were");
        Check(messages[5]["hardwarePath"].Type == JTokenType.Null && ((JArray)messages[5]["hardwarePathCandidates"]).Count == 2 && ((string)messages[5]["hardwarePathReason"]).Contains("2 hardware items"),
            "a name two items share is ambiguous and lists its candidates");
        Check((string)messages[6]["hardwarePath"] == "/projects/P/devices/Station/items/Rack_0/items/Axis_1/items/Drive",
            "a repeated name is narrowed by the unique location above it");
        var x195 = groups.OfType<JObject>().Single(g => (string)g["hardwarePath"] == "/projects/P/devices/Station/items/Rack_0/items/Axis_1");
        Check((int)x195["warningCount"] == 3 && ((JArray)x195["parameterNumbers"]).Select(t => (int)t).SequenceEqual(new[] { 305, 318, 611 })
            && ((JArray)x195["messageIndexes"]).Select(t => (int)t).SequenceEqual(new[] { 1, 2, 3 }), "messageGroups collect one module's warnings and parameter numbers");
        Check(groups.Count == 4 && groups.OfType<JObject>().Any(g => (int)g["errorCount"] == 1), "each location has its own group, errors counted apart");
        var unresolved = new JArray(new JObject { ["description"] = "p0611", ["path"] = "Axis_1", ["state"] = "Warning", ["depth"] = 0 });
        CompileMessageRules.Annotate(unresolved, null);
        Check(unresolved[0]["hardwarePath"].Type == JTokenType.Null && ((string)unresolved[0]["hardwarePathReason"]).Contains("not resolved") && ((JArray)unresolved[0]["parameters"]).Count == 1,
            "without a hardware index the parameters are still read and the path says why it is missing");

        // Device inventory rows.
        Check(DeviceInventoryRules.Kind("CPU", false) == "cpu" && DeviceInventoryRules.Kind("HM", false) == "headModule" && DeviceInventoryRules.Kind("None", true) == "builtIn"
            && DeviceInventoryRules.Kind("None", false) == "module", "inventory kinds follow classification and built-in flag");
        var big = new JObject { ["rowId"] = "/p/d/items/M", ["name"] = "M", ["deviceName"] = "d", ["kind"] = "module", ["path"] = "/p/d/items/M", ["parentPath"] = "/p/d", ["projectPath"] = "p.ap21",
            ["configured"] = new JObject { ["mlfb"] = new JObject { ["value"] = new string('x', 120000), ["state"] = "available", ["source"] = "/p/d/items/M@OrderNumber", ["reason"] = null } } };
        var small = DeviceInventoryRules.OversizedRow(big);
        Check((string)small["path"] == "/p/d/items/M" && (string)small["configured"]["mlfb"]["state"] == "readError" && small["configured"]["mlfb"]["value"].Type == JTokenType.Null
            && (string)small["configured"]["mlfb"]["source"] == "/p/d/items/M@OrderNumber" && small.ToString().Length < 2000, "an oversized row keeps its identity with every field marked readError");
        return count;
    }
}
