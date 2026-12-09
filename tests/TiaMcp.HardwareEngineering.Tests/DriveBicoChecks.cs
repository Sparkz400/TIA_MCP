using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// drive_parameter_connect (BICO write and reconnect): the payload grammar, single and batch rows, safety and protected numbers,
// write access from GetAttributeInfos, the planned status per row and the readback by reference identity, never display text.
// Synthetic handles; no Startdrive objects.
internal static class DriveBicoChecks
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
        JObject Point(string path, string name, string key = "driveObjectIndex", long value = 0) => new JObject { ["hardwarePath"] = path, [key] = value, ["name"] = name };
        JObject Item(JObject target, JObject source) => new JObject { ["target"] = target, ["source"] = source };
        const string a = "/projects/P/devices/DriveA/items/DriveAItem", b = "/projects/P/devices/DriveB/items/DriveBItem";

        // Name grammar pXXXX[i][.b]: the parameter name without the bit is what DriveObject.Parameters lists.
        var bit = DriveBicoRules.Name("r722.3", "x", false);
        Check(bit.Parameter == "r722" && bit.Number == 722 && bit.Index == null && bit.Bit == 3 && bit.Kind == "r", "a bit source names its parameter, number and bit");
        var indexed = DriveBicoRules.Name("p840[1]", "x", true);
        Check(indexed.Parameter == "p840[1]" && indexed.Index == 1 && indexed.Bit == null, "an indexed sink keeps its index in the parameter name");
        var both = DriveBicoRules.Name("r2090[0].15", "x", false);
        Check(both.Parameter == "r2090[0]" && both.Index == 0 && both.Bit == 15, "index and bit together");
        Refuse(() => DriveBicoRules.Name("r722.0", "target", true), "ReadOnlyParameter", "an r-parameter is never a target");
        var cds = DriveBicoRules.Name("c1055[0]", "target", true);
        Check(cds.Kind == "c" && cds.Number == 1055 && cds.Index == 0 && cds.Parameter == "c1055[0]", "a G220 command data set parameter (c1055[0]) is a target");
        var indexedBit = DriveBicoRules.Name("r2050[0].7", "source", false);
        Check(indexedBit.Parameter == "r2050[0]" && indexedBit.Index == 0 && indexedBit.Bit == 7, "an indexed source bit keeps index and bit (r2050[0].7)");
        Refuse(() => DriveBicoRules.Name("p840[0].32", "x", false), "InvalidRequest", "bits above 31 refuse", "0..31");
        Refuse(() => DriveBicoRules.Name("P0840", "x", true), "InvalidRequest", "an upper-case name refuses (exact drive_observe names)");
        Refuse(() => DriveBicoRules.Name("p840[x]", "x", true), "InvalidRequest", "a malformed index refuses");
        Refuse(() => DriveBicoRules.Name("Ramp", "x", false), "InvalidRequest", "a non-parameter source refuses");
        Refuse(() => DriveBicoRules.Name(new JValue(840), "x", false), "InvalidRequest", "a number is not a name");

        // Single and batch payloads.
        var single = DriveBicoRules.Rows(Item(Point(a, "p840[0]"), Point(a, "r722.0")));
        Check(single.Count == 1 && single[0].Kind == DriveBicoRules.Connect && single[0].Source.Name.Bit == 0 && single[0].Target.Key == a + "#DO@0/p840[0]",
            "a single payload connects a target to a source parameter");
        var rows = DriveBicoRules.Rows(new JObject { ["items"] = new JArray(
            Item(Point(a, "p840[0]"), Point(b, "r722.0")),
            Item(Point(a, "p1070[0]"), new JObject { ["constant"] = 0 }),
            Item(Point(b, "p844[0]"), new JObject { ["constant"] = 1 }),
            Item(Point(b, "p2103[0]"), new JObject { ["disconnect"] = true })) });
        Check(rows.Select(r => r.Kind).SequenceEqual(new[] { "connect", "constant", "constant", "disconnect" }) && rows[2].Constant == 1 && rows[3].Label == "items[3]",
            "a batch lists connect, constant and disconnect rows on several drive objects");
        Refuse(() => DriveBicoRules.Rows(new JObject { ["items"] = new JArray(Item(Point(a, "p840[0]"), new JObject { ["constant"] = 0 }), Item(Point(a, "p840[0]"), new JObject { ["constant"] = 1 })) }),
            "InvalidRequest", "a target written by two rows refuses", "one row per target");
        Check(DriveBicoRules.Rows(new JObject { ["items"] = new JArray(Item(Point(a, "p840[0]"), new JObject { ["constant"] = 0 }), Item(Point(b, "p840[0]"), new JObject { ["constant"] = 0 })) }).Count == 2,
            "the same parameter on two drives is two targets");
        Refuse(() => DriveBicoRules.Rows(Item(Point(a, "p840[0]"), Point(a, "p840[0]"))), "InvalidRequest", "a parameter connected to itself refuses", "itself");
        Refuse(() => DriveBicoRules.Rows(new JObject { ["items"] = new JArray(), }), "InvalidRequest", "an empty batch refuses");
        Refuse(() => DriveBicoRules.Rows(new JObject { ["items"] = new JArray(Enumerable.Range(0, 65).Select(i => Item(Point(a, "p" + (1000 + i)), new JObject { ["constant"] = 0 }))) }),
            "InvalidRequest", "more than 64 rows refuse");
        Refuse(() => DriveBicoRules.Rows(new JObject { ["items"] = new JArray(Item(Point(a, "p840[0]"), new JObject { ["constant"] = 0 })), ["target"] = Point(a, "p844[0]") }),
            "InvalidRequest", "items beside other fields refuse", "only items");
        Refuse(() => DriveBicoRules.Rows(new JObject { ["target"] = Point(a, "p840[0]"), ["source"] = new JObject { ["constant"] = 0 }, ["expected"] = 1 }), "InvalidRequest", "an extra field refuses", "exactly target and source");
        Refuse(() => DriveBicoRules.Rows(Item(Point(a, "p840[0]"), new JObject { ["constant"] = "1" })), "InvalidRequest", "a text constant refuses");
        Refuse(() => DriveBicoRules.Rows(Item(Point(a, "p840[0]"), new JObject { ["constant"] = 1, ["disconnect"] = true })), "InvalidRequest", "a constant beside disconnect refuses");
        Refuse(() => DriveBicoRules.Rows(Item(Point(a, "p840[0]"), new JObject { ["disconnect"] = false })), "InvalidRequest", "disconnect: false refuses");
        Refuse(() => DriveBicoRules.Rows(Item(Point(a, "p840[0]"), new JObject { ["hardwarePath"] = a, ["driveObjectIndex"] = 0 })), "InvalidRequest", "a source without name refuses");
        Refuse(() => DriveBicoRules.Rows(Item(new JObject { ["hardwarePath"] = a, ["driveObjectIndex"] = 0, ["driveObjectNumber"] = 1, ["name"] = "p840[0]" }, new JObject { ["constant"] = 0 })),
            "InvalidRequest", "a target with both handles refuses", "exactly one");
        Refuse(() => DriveBicoRules.Rows(Item(Point(a, "r0840"), new JObject { ["constant"] = 0 })), "ReadOnlyParameter", "an r-parameter target refuses in the payload");

        // Protected numbers: target, source and the source a target is connected to now.
        var row = single[0];
        DriveBicoRules.RequireNotProtected(row, 840, 722, 2090);
        Check(true, "an ordinary interconnection passes the protected-number guard");
        Refuse(() => DriveBicoRules.RequireNotProtected(row, 9601, 722, null), "SafetyBoundary", "a Safety Integrated target refuses");
        Refuse(() => DriveBicoRules.RequireNotProtected(row, 922, 722, null), "SafetyBoundary", "the telegram selection target refuses");
        Refuse(() => DriveBicoRules.RequireNotProtected(row, 840, 9720, null), "SafetyBoundary", "a safety source refuses", "source");
        Refuse(() => DriveBicoRules.RequireNotProtected(row, 840, null, 9722), "SafetyBoundary", "a target connected to a safety parameter now refuses", "now");
        Refuse(() => DriveBicoRules.Rows(Item(Point(a, "p922"), new JObject { ["constant"] = 1 })), "SafetyBoundary", "a protected target refuses in the payload, before resolution");
        Refuse(() => DriveBicoRules.Rows(new JObject { ["items"] = new JArray(Item(Point(a, "p1055[0]"), Point(a, "r722.3")), Item(Point(a, "p1056[0]"), Point(a, "r9722.0"))) }),
            "SafetyBoundary", "a safety source in any batch row refuses the whole change", "items[1]");

        // Write access from GetAttributeInfos: one declaration of Value that reads and writes.
        DriveBicoRules.RequireWritable(row, new[] { (true, true) });
        Check(true, "one read-write Value declaration admits the target");
        Refuse(() => DriveBicoRules.RequireWritable(row, new[] { (true, false) }), "ReadOnlyParameter", "a read-only Value refuses");
        Refuse(() => DriveBicoRules.RequireWritable(row, Array.Empty<(bool, bool)>()), "ParameterAccessUnknown", "no Value declaration refuses");
        Refuse(() => DriveBicoRules.RequireWritable(row, new[] { (true, true), (true, true) }), "ParameterAccessUnknown", "two Value declarations refuse");

        // Status and readback compare identity, never display text.
        var source = DriveBicoRules.Identity(a, "DO@0", "r722.0", 722, 0, 0);
        var sameSource = DriveBicoRules.Identity(a, "DO@0", "r722.0", 722, 0, 0);
        var otherDrive = DriveBicoRules.Identity(b, "DO@0", "r722.0", 722, 0, 0);
        var otherBit = DriveBicoRules.Identity(a, "DO@0", "r722.0", 722, 0, 1);
        JObject Scalar(string type, string text) => new JObject { ["kind"] = "scalar", ["type"] = type, ["text"] = text };
        Check(DriveBicoRules.SameIdentity(source, sameSource) && !DriveBicoRules.SameIdentity(source, otherDrive) && !DriveBicoRules.SameIdentity(source, otherBit),
            "a source with the same name on another drive or another bit is a different source");
        Check(!DriveBicoRules.SameIdentity(DriveBicoRules.Identity(null, null, "r722.0", 722, 0, 0), DriveBicoRules.Identity(null, null, "r722.0", 722, 0, 0)),
            "an unresolved drive object never matches, even against itself");
        Check(DriveBicoRules.Status(row, DriveBicoRules.ReferenceValue(sameSource), source) == "unchanged" && DriveBicoRules.Status(row, DriveBicoRules.ReferenceValue(otherDrive), source) == "write"
            && DriveBicoRules.Status(row, Scalar("System.UInt32", "0"), source) == "write", "a connect already in place is unchanged; another source or a constant is rewritten");
        var constant = rows[1];
        Check(DriveBicoRules.Status(constant, Scalar("System.Single", "0"), null) == "unchanged" && DriveBicoRules.Status(constant, Scalar("System.Single", "1"), null) == "write"
            && DriveBicoRules.Status(constant, DriveBicoRules.ReferenceValue(source), null) == "write", "a constant equal to the current value is unchanged");
        var disconnect = rows[3];
        Check(DriveBicoRules.Status(disconnect, DriveBicoRules.ReferenceValue(source), null) == "write", "a disconnect removes an interconnection");
        Refuse(() => DriveBicoRules.Status(disconnect, Scalar("System.UInt32", "0"), null), "InvalidRequest", "a disconnect without an interconnection refuses", "no interconnection");
        Refuse(() => DriveBicoRules.Status(row, new JObject { ["kind"] = "unavailable", ["reason"] = "x" }, source), "UnsupportedParameterValue", "an unavailable current value refuses");
        Check(DriveBicoRules.ReadbackMatches(row, source, DriveBicoRules.ReferenceValue(sameSource)) && !DriveBicoRules.ReadbackMatches(row, source, DriveBicoRules.ReferenceValue(otherDrive))
            && !DriveBicoRules.ReadbackMatches(row, source, Scalar("System.String", "r722.0")), "connect readback compares the identity, not a text that looks like the source");
        Check(DriveBicoRules.ReadbackMatches(constant, null, Scalar("System.UInt32", "0")) && DriveBicoRules.ReadbackMatches(rows[2], null, Scalar("System.Boolean", "True"))
            && !DriveBicoRules.ReadbackMatches(rows[2], null, DriveBicoRules.ReferenceValue(source)) && DriveBicoRules.ReadbackMatches(disconnect, null, Scalar("System.Single", "0")),
            "constant and disconnect readback compare the number, whatever its CLR type");
        return count;
    }
}
