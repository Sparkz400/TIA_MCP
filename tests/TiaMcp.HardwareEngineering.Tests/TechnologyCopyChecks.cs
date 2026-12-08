using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// The to_copy rules (TechnologyCopyRules): payload shape, safety refusal, the copy plan against a synthetic PLC inventory
// (names, requested and allocated DB numbers, children, replaceExisting), group paths, the parameter sample and comparison.
// Synthetic names and numbers; nothing here is native evidence.
internal static class TechnologyCopyChecks
{
    private const string Root = "/projects/P/devices/S/items/PLC_1/plc/PLC_1/technology";

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refuse(Action action, string code, string label, string text = null)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code && (text == null || error.Message.Contains(text))) { Check(true, label); return; }
            catch (BridgeException error) { throw new InvalidOperationException("Expected " + code + " but got " + error.Code + " (" + error.Message + "): " + label); }
            throw new InvalidOperationException("Expected " + code + ": " + label);
        }
        JObject Payload(params object[] copies) => new JObject { ["technologyPath"] = Root + "/Axis_1", ["copies"] = new JArray(copies) };
        JObject Copy(string name, int? number = null) => number == null ? new JObject { ["name"] = name } : new JObject { ["name"] = name, ["number"] = number };
        var existing = new List<TechnologyCopyRules.ExistingObject>
        {
            new() { Name = "Axis_1", Path = Root + "/Axis_1", Kind = "technology", Number = 1 },
            new() { Name = "Cam_1", Path = Root + "/Axis_1/children/OutputCams/Cam_1", Kind = "technologyChild", Number = 2 },
            new() { Name = "Axis_9", Path = Root + "/groups/Line/Axis_9", Kind = "technology", Number = 9 },
            new() { Name = "F_Axis", Path = Root + "/F_Axis", Kind = "technology", Number = 40, Safety = true },
            new() { Name = "Main", Path = "/p/blocks/Main", Kind = "block", Number = null },
            new() { Name = "Data", Path = "/p/blocks/Data", Kind = "block", Number = 3 },
            new() { Name = "Data5", Path = "/p/blocks/Data5", Kind = "block", Number = 5 },
        };
        JObject Plan(JObject payload, IReadOnlyList<string> children = null) => TechnologyCopyRules.Plan(payload, "Axis_1", Root + "/Axis_1", existing, children);

        // Payload shape.
        Refuse(() => TechnologyCopyRules.ValidatePayload(Payload()), "InvalidRequest", "an empty copy list is refused", "1 to 32");
        Refuse(() => TechnologyCopyRules.ValidatePayload(new JObject { ["technologyPath"] = "x" }), "InvalidRequest", "a payload without copies is refused");
        Refuse(() => TechnologyCopyRules.ValidatePayload(new JObject { ["copies"] = new JArray(Copy("A")) }), "InvalidRequest", "a payload without a source is refused");
        Refuse(() => TechnologyCopyRules.ValidatePayload(new JObject { ["technologyPath"] = "x", ["copies"] = new JArray(Enumerable.Range(0, 33).Select(i => (object)Copy("A" + i)).ToArray()) }),
            "InvalidRequest", "more than 32 copies are refused");
        Refuse(() => TechnologyCopyRules.ValidatePayload(new JObject { ["technologyPath"] = "x", ["copies"] = new JArray(Copy("A")), ["compile"] = true }), "InvalidRequest",
            "an unknown payload field is refused (compile is an apply argument)", "compile");
        Refuse(() => TechnologyCopyRules.ValidatePayload(Payload(new JObject { ["name"] = "A", ["group"] = "x" })), "InvalidRequest", "an unknown copy field is refused");
        Refuse(() => TechnologyCopyRules.ValidatePayload(Payload(Copy(" A"))), "InvalidRequest", "a copy name with surrounding blanks is refused");
        Refuse(() => TechnologyCopyRules.ValidatePayload(Payload(Copy("A\"B"))), "InvalidRequest", "a copy name with a quote is refused");
        Refuse(() => TechnologyCopyRules.ValidatePayload(Payload(Copy("A", 0))), "InvalidRequest", "DB number 0 is out of range", "1 to 59999");
        Refuse(() => TechnologyCopyRules.ValidatePayload(Payload(Copy("A", 60000))), "InvalidRequest", "DB number 60000 is out of range");
        Refuse(() => TechnologyCopyRules.ValidatePayload(Payload(new JObject { ["name"] = "A", ["number"] = 7.5 })), "InvalidRequest", "a fractional DB number is refused");
        var keep = Payload(Copy("A")); keep["keepDriveConnection"] = true;
        Refuse(() => TechnologyCopyRules.ValidatePayload(keep), "SharedConnectionNotAcknowledged", "keepDriveConnection without acknowledgement is refused");
        keep["acknowledgeSharedDriveConnection"] = true;
        TechnologyCopyRules.ValidatePayload(keep);
        Check(TechnologyCopyRules.Flag(keep, "keepDriveConnection"), "keepDriveConnection with acknowledgement is accepted");
        var ack = Payload(Copy("A")); ack["acknowledgeSharedDriveConnection"] = true;
        Refuse(() => TechnologyCopyRules.ValidatePayload(ack), "InvalidRequest", "an acknowledgement without keepDriveConnection is refused");
        var group = Payload(Copy("A")); group["createTargetGroup"] = true;
        Refuse(() => TechnologyCopyRules.ValidatePayload(group), "InvalidRequest", "createTargetGroup without targetGroupPath is refused");
        var compare = Payload(Copy("A")); compare["compareParameters"] = new JArray("x", "x");
        Refuse(() => TechnologyCopyRules.ValidatePayload(compare), "InvalidRequest", "duplicate compareParameters are refused");

        // Safety.
        Check(TechnologyCopyRules.SafetyReason("F_TO_Axis", null) != null && TechnologyCopyRules.SafetyReason("TO_SafetyCam", null) != null
            && TechnologyCopyRules.SafetyReason("TO_PositioningAxis", "F_DB") != null, "F-types, safety types and F-language objects are safety objects");
        Check(TechnologyCopyRules.SafetyReason("TO_PositioningAxis", "DB") == null && TechnologyCopyRules.SafetyReason("TO_OutputCam", null) == null
            && TechnologyCopyRules.SafetyReason("PID_Compact", "SCL") == null, "standard technology objects are not safety objects");

        // Names.
        Refuse(() => Plan(Payload(Copy("Axis_2"), Copy("axis_2"))), "InvalidRequest", "duplicate copy names (ignoring case) are refused", "distinct");
        Refuse(() => Plan(Payload(Copy("AXIS_1"))), "ObjectExists", "a copy cannot take the source's name");
        Refuse(() => Plan(Payload(Copy("main"))), "ObjectExists", "a copy name used by a block is refused", "/p/blocks/Main");
        Refuse(() => Plan(Payload(Copy("Axis_9"))), "ObjectExists", "a copy name used by a technology object is refused without replaceExisting", "replaceExisting");
        Refuse(() => Plan(Payload(Copy("Cam_1"))), "ObjectExists", "a copy name used by a child object is refused");

        // Numbers: requested as given, the rest lowest free in payload order; DBs and technology objects (children included) reserve.
        var plan = Plan(Payload(Copy("Axis_2"), Copy("Axis_3", 4), Copy("Axis_4")));
        var numbers = plan["copies"].Select(c => c.Value<int>("number")).ToArray();
        Check(numbers.SequenceEqual(new[] { 6, 4, 7 }), "allocation skips DB, TO and child numbers and requested numbers, in payload order: " + string.Join(",", numbers));
        Check(plan["copies"].Select(c => c.Value<string>("numberSource")).SequenceEqual(new[] { "allocated", "requested", "allocated" }), "each copy says whether its number was requested or allocated");
        Check(plan["copies"][0].Value<string>("name") == "Axis_2" && plan["copies"][2].Value<int>("index") == 2, "plan rows keep payload order and index");
        Check(JToken.DeepEquals(plan, Plan(Payload(Copy("Axis_2"), Copy("Axis_3", 4), Copy("Axis_4")))), "the plan is deterministic");
        Refuse(() => Plan(Payload(Copy("Axis_2", 3))), "BlockNumberCollision", "a requested number used by a DB is refused", "/p/blocks/Data");
        Refuse(() => Plan(Payload(Copy("Axis_2", 2))), "BlockNumberCollision", "a requested number used by a child technology object is refused");
        Refuse(() => Plan(Payload(Copy("Axis_2", 9))), "BlockNumberCollision", "a requested number used by a technology object is refused");
        Refuse(() => Plan(Payload(Copy("Axis_2", 12), Copy("Axis_3", 12))), "InvalidRequest", "two copies requesting one number are refused");
        // A DB created after preparation that takes an allocated number changes the plan, so apply refuses PreviewStale.
        existing.Add(new() { Name = "Late", Path = "/p/blocks/Late", Kind = "block", Number = 6 });
        Check(!JToken.DeepEquals(plan, Plan(Payload(Copy("Axis_2"), Copy("Axis_3", 4), Copy("Axis_4")))), "a newly used DB number changes the plan (stale preview)");
        existing.RemoveAt(existing.Count - 1);

        // Children are numbered after their copy.
        var withChildren = Plan(Payload(Copy("Axis_2"), Copy("Axis_3", 20)), new[] { "children/OutputCams/Cam_1" });
        Check(withChildren["copies"][0].Value<int>("number") == 4 && withChildren["copies"][0]["children"][0].Value<int>("number") == 6
            && withChildren["copies"][1].Value<int>("number") == 20 && withChildren["copies"][1]["children"][0].Value<int>("number") == 7
            && withChildren["copies"][0]["children"][0].Value<string>("sourceChild") == "children/OutputCams/Cam_1", "every copied child gets the next free number after its copy");
        var full = new HashSet<int>(Enumerable.Range(1, TechnologyCopyRules.MaxNumber - 1));
        Check(TechnologyCopyRules.Allocate(new int?[] { null }, full)[0][0] == TechnologyCopyRules.MaxNumber, "the last free number is allocated");
        Refuse(() => TechnologyCopyRules.Allocate(new int?[] { null, null }, full), "BlockNumberCollision", "an exhausted range is refused", "copies[1]");

        // replaceExisting.
        var replace = Payload(Copy("Axis_9"), Copy("Axis_5", 9)); replace["replaceExisting"] = true;
        var replaced = Plan(replace);
        Check(replaced["replaces"].Count() == 1 && replaced["replaces"][0].Value<string>("technologyPath") == Root + "/groups/Line/Axis_9",
            "replaceExisting lists the same-name technology object as a deletion");
        Check(replaced["copies"][1].Value<int>("number") == 9 && replaced["copies"][0].Value<int>("number") == 4, "a replaced object's number becomes free");
        var replaceChild = Payload(Copy("Cam_1")); replaceChild["replaceExisting"] = true;
        Refuse(() => Plan(replaceChild), "UnsupportedCapability", "replaceExisting does not delete a child object");
        var replaceSafety = Payload(Copy("F_Axis")); replaceSafety["replaceExisting"] = true;
        Refuse(() => Plan(replaceSafety), "SafetyBoundary", "replaceExisting does not delete a safety object");
        var replaceBlock = Payload(Copy("Data")); replaceBlock["replaceExisting"] = true;
        Refuse(() => Plan(replaceBlock), "ObjectExists", "replaceExisting never deletes a block");

        // Group paths.
        Check(TechnologyCopyRules.GroupSegments(Root, Root).Length == 0, "the technology root is a group path");
        Check(TechnologyCopyRules.GroupSegments(Root, Root + "/groups/Line/groups/Station%201").SequenceEqual(new[] { "Line", "Station 1" }), "nested escaped group paths resolve to names");
        Refuse(() => TechnologyCopyRules.GroupSegments(Root, "/projects/P/other/technology"), "TargetMismatch", "a group path of another PLC is refused");
        Refuse(() => TechnologyCopyRules.GroupSegments(Root, Root + "/groups/Line/Axis_1"), "TargetMismatch", "a path that is not a group is refused");
        Refuse(() => TechnologyCopyRules.GroupSegments(Root, Root + "/groups/Station 1"), "TargetMismatch", "an unescaped group segment is refused");

        // Parameter sample: complete scalars without internal names, plus the first array element and the first non-scalar value.
        var sample = new TechnologyCopyRules.ParameterSample(2);
        Check(!sample.Offer("_Internal", "captured") && !sample.Offer("Actor.Type", "captured") && !sample.Offer("Units.LengthUnit", "readError")
            && !sample.Offer("Sensor[1].Type", "captured") && !sample.Offer("Mechanics.LeadScrew", "captured") && sample.Offer("CamData", "displayOnly"),
            "the sample completes with its scalars (an array element counts as one), one array element and one opaque value");
        Check(sample.Names.SequenceEqual(new[] { "Actor.Type", "Sensor[1].Type", "CamData" }), "the sample keeps native order: " + string.Join(",", sample.Names));

        // Comparison: complete scalars must be equal; display-only values are observed.
        JObject Row(string name, JToken value, string status) => new() { ["name"] = name, ["value"] = value, ["type"] = "System.Double",
            ["valueCaptured"] = true, ["valueComplete"] = status == "captured", ["valueStatus"] = status };
        var source = new JArray(Row("A", 1.5, "captured"), Row("B", new JObject { ["items"] = 2 }, "displayOnly"), Row("C", 3.0, "captured"));
        var equal = TechnologyCopyRules.CompareParameters(source, new JArray(Row("A", 1.5, "captured"), Row("B", new JObject { ["items"] = 3 }, "displayOnly"), Row("C", 3.0, "captured")));
        Check(equal.Value<int>("equal") == 2 && equal.Value<int>("observedOnly") == 1 && !equal["mismatches"].Any()
            && equal["rows"][1].Value<string>("status") == "observedDifferent", "an equal copy has no mismatch; a differing opaque value is only observed");
        var differs = TechnologyCopyRules.CompareParameters(source, new JArray(Row("A", 2.5, "captured"), Row("B", new JObject { ["items"] = 2 }, "displayOnly")));
        Check(differs["mismatches"].Values<string>().SequenceEqual(new[] { "A", "C" }) && differs["rows"][2].Value<string>("status") == "missingInCopy",
            "a differing scalar and a parameter missing in the copy are mismatches");
        return count;
    }
}
