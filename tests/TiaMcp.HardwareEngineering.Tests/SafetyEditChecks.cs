using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// F-block edits through the ordinary block kinds (SafetyEditRules): the route, the delete rule, the safety program usage and the
// reserved block number ranges of safety_inspect. Synthetic block names and paths; no native evidence.
internal static class SafetyEditChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        string Refused(Action action) { try { action(); } catch (BridgeException error) { return error.Code; } return null; }
        string Message(Action action) { try { action(); } catch (BridgeException error) { return error.Message; } return null; }
        static JObject Payload(JToken acknowledged = null)
        {
            var payload = new JObject { ["blockName"] = "F_Main", ["networkId"] = "3" };
            if (acknowledged != null) payload["safetyAcknowledged"] = acknowledged;
            return payload;
        }

        // The blocks a generating call (the global F-I/O status block) created, changed or removed.
        var listBefore = new[] { new SafetyEditRules.BlockRow { Path = "/p/F_Main", Name = "F_Main", Language = "F_FBD", Number = 1, Modified = "t1" },
            new SafetyEditRules.BlockRow { Path = "/p/F_Status", Name = "F_Status", Language = "F_FBD", Number = 5, Modified = "t1" },
            new SafetyEditRules.BlockRow { Path = "/p/Old", Name = "Old", Language = "F_DB", Number = 9, Modified = "t1" } };
        var listAfter = new[] { new SafetyEditRules.BlockRow { Path = "/p/F_Main", Name = "F_Main", Language = "F_FBD", Number = 1, Modified = "t1" },
            new SafetyEditRules.BlockRow { Path = "/p/F_Status", Name = "F_Status", Language = "F_FBD", Number = 5, Modified = "t2" },
            new SafetyEditRules.BlockRow { Path = "/p/F_StatusDB", Name = "F_StatusDB", Language = "F_DB", Number = 6, Modified = "t2" } };
        var listChanges = SafetyEditRules.BlockListChanges(listBefore, listAfter);
        Check(string.Join(",", listChanges["created"].Select(row => (string)row["name"])) == "F_StatusDB" && string.Join(",", listChanges["changed"].Select(row => (string)row["name"])) == "F_Status"
            && string.Join(",", listChanges["removed"].Select(row => (string)row["name"])) == "Old", "a generating call's created, changed and removed blocks are listed by path");
        Check(SafetyEditRules.BlockListChanges(listBefore, listBefore).Properties().All(property => !property.Value.HasValues), "an unchanged block list lists nothing");

        // Asking for the route.
        foreach (string kind in SafetyEditRules.Kinds)
        {
            Check(SafetyEditRules.Requested(kind, Payload(true), false), kind + " with safetyAcknowledged=true asks for the F-block route");
            Check(!SafetyEditRules.Requested(kind, Payload(), false), kind + " without the flag is a standard change");
        }
        foreach (JToken value in new JToken[] { false, "true", 1, JValue.CreateNull() })
            Check(Refused(() => SafetyEditRules.Requested("graphical_operand_set", Payload(value), false)) == "InvalidRequest", "safetyAcknowledged " + value.ToString(Newtonsoft.Json.Formatting.None) + " is refused");
        foreach (string kind in new[] { "call_connection_set", "block_rename", "block_number_set", "source_upsert" })
            Check(Refused(() => SafetyEditRules.Requested(kind, Payload(true), false)) == "InvalidRequest", kind + " does not take safetyAcknowledged");
        var batch = new JObject { ["items"] = new JArray(Payload()), ["safetyAcknowledged"] = true };
        Check(Refused(() => SafetyEditRules.Requested("graphical_network_patch", batch, false)) == "InvalidRequest", "safetyAcknowledged beside items is refused");
        Check(Refused(() => SafetyEditRules.Requested("block_delete", Payload(true), true)) == "InvalidRequest", "safetyAcknowledged inside a batch item is refused");
        Check(!SafetyEditRules.Requested("block_delete", new JObject { ["items"] = new JArray(Payload()) }, false), "a batch without the flag is not asked for the F-block route");

        // The route follows the target's language.
        Check(Refused(() => SafetyEditRules.RequireRoute("graphical_operand_set", "F_Main", "F_FBD", true)) == null, "an F-FBD block takes the route when asked for");
        Check(Refused(() => SafetyEditRules.RequireRoute("graphical_network_insert", "F_Lad", "F_LAD", true)) == null, "an F-LAD block takes the route when asked for");
        Check(Refused(() => SafetyEditRules.RequireRoute("block_delete", "F_Data", "F_DB", true)) == null, "an F-DB may be deleted through the route");
        Check(Refused(() => SafetyEditRules.RequireRoute("graphical_operand_set", "F_Main", "F_FBD", false)) == "SafetyBoundary", "an F-block without the flag is refused");
        Check(Message(() => SafetyEditRules.RequireRoute("graphical_operand_set", "F_Main", "F_FBD", false)).Contains("safetyAcknowledged: true"), "the refusal says how to ask for the route");
        Check(Refused(() => SafetyEditRules.RequireRoute("graphical_operand_set", "FB_Std", "FBD", true)) == "InvalidRequest", "a standard block with the flag is refused");
        Check(Refused(() => SafetyEditRules.RequireRoute("block_delete", "F_Call", "F_CALL", true)) == "UnsupportedSafetyBlock", "an F_CALL block is never changed");
        Check(Refused(() => SafetyEditRules.RequireRoute("graphical_operand_set", "F_Stl", "F_STL", true)) == "UnsupportedSafetyBlock", "an F_STL block is never changed");
        Check(Refused(() => SafetyEditRules.RequireRoute("graphical_operand_set", "F_Lib", "F_FBD_LIB", true)) == "UnsupportedSafetyBlock", "an F library block is never changed");
        Check(Refused(() => SafetyEditRules.RequireRoute("graphical_network_patch", "F_Data", "F_DB", true)) == "UnsupportedLanguage", "a graphical edit refuses an F-DB");
        Check(Refused(() => SafetyEditRules.RequireRoute("call_connection_set", "F_Main", "F_FBD", false)) == "SafetyBoundary", "call_connection_set never edits an F-block");

        // Block XML imports: all F-blocks or none.
        Check(SafetyEditRules.ImportRoute("safety_import_xml", false, new[] { true, true }), "safety_import_xml imports F-blocks");
        Check(SafetyEditRules.ImportRoute("block_import_xml", true, new[] { true }), "block_import_xml with the flag imports F-blocks");
        Check(!SafetyEditRules.ImportRoute("block_import_xml", false, new[] { false, false }), "block_import_xml without the flag imports standard blocks");
        Check(Refused(() => SafetyEditRules.ImportRoute("block_import_xml", false, new[] { true })) == "SafetyBoundary", "F-blocks without the flag are refused");
        Check(Refused(() => SafetyEditRules.ImportRoute("block_import_xml", true, new[] { true, false })) == "SafetyBoundary", "mixed F and standard blocks are refused");
        Check(Refused(() => SafetyEditRules.ImportRoute("block_import_xml", true, new[] { false })) == "InvalidRequest", "the flag on standard blocks only is refused");
        Check(Refused(() => SafetyEditRules.ImportRoute("safety_import_xml", false, new[] { false })) == "SafetyBoundary", "safety_import_xml still refuses standard blocks");
        Check(Refused(() => SafetyEditRules.ImportRoute("graph_import", false, new[] { true })) == "SafetyBoundary", "graph_import refuses F-blocks");

        // Safety program usage from cross-references: roots, reachability, unread blocks.
        string[] blocks = { "main", "mainIdb", "called", "calledIdb", "calledFb", "orphanCaller", "orphanCallee", "unused", "unread", "unreadButCalled" };
        var edges = new List<(string, string)> { ("main", "called"), ("main", "calledIdb"), ("calledIdb", "calledFb"), ("orphanCaller", "orphanCallee"), ("called", "unreadButCalled"),
            ("unused", "unused"), (null, "unused"), ("standardReader", "orphanCaller") };
        var usage = SafetyEditRules.Usage(blocks, new[] { "main", "mainIdb", "notAnFBlock" }, edges, new HashSet<string> { "unread", "unreadButCalled" });
        Check(usage["main"] == SafetyEditRules.UsageRuntimeGroup && usage["mainIdb"] == SafetyEditRules.UsageRuntimeGroup, "runtime-group blocks are roots");
        Check(usage["called"] == SafetyEditRules.UsageCalled && usage["calledIdb"] == SafetyEditRules.UsageCalled && usage["calledFb"] == SafetyEditRules.UsageCalled,
            "a block reached from a main safety block, through an instance DB to its FB, is called from the safety program");
        Check(usage["orphanCallee"] == SafetyEditRules.UsageReferencedOnly && usage["orphanCaller"] == SafetyEditRules.UsageReferencedOnly,
            "a block used only by an unreached block (or a standard reader) is referenced outside the safety program");
        Check(usage["unused"] == SafetyEditRules.UsageUnreferenced, "a block nobody else references is not referenced (self references and unresolved ends ignored)");
        Check(usage["unread"] == SafetyEditRules.UsageUnknown, "a block whose cross-references could not be read is unknown, never unused");
        Check(usage["unreadButCalled"] == SafetyEditRules.UsageCalled, "positive evidence of a call wins over an unread block's own references");
        Check(!usage.ContainsKey("notAnFBlock") && !usage.ContainsKey("standardReader"), "only the listed F-blocks are classified");

        // Users of an F-block in one reference: another block, or a non-block object (tag, HMI, technology object) by its key.
        const string fdb = "/b/F_Data";
        Check(SafetyEditRules.UserOf(fdb, ("/b/F_Main", "k1"), (fdb, "k2"), ("/b/F_Main", "k1"), (fdb, "k2")) == "/b/F_Main", "a block reading the F-block is its user");
        Check(SafetyEditRules.UserOf(fdb, (null, "hmi:Screen_1/Field"), (fdb, "k2"), (null, "hmi:Screen_1/Field"), (fdb, "k2")) == "hmi:Screen_1/Field", "an HMI or tag user without a block counts by its key");
        Check(SafetyEditRules.UserOf(fdb, (fdb, "k2"), ("/b/F_Other", "k3"), (fdb, "k2"), ("/b/F_Other", "k3")) == null, "what the F-block itself uses is not a use of it");
        Check(SafetyEditRules.UserOf(fdb, (fdb, "k2"), (fdb, "k4"), (fdb, "k2"), (fdb, "k4")) == null, "a reference inside the block is not a use");
        Check(SafetyEditRules.UserOf(fdb, null, null, (fdb, "k2"), (null, "tag:EStop")) == "tag:EStop" && SafetyEditRules.UserOf(fdb, null, null, ("/b/Std", "k5"), (fdb, "k2")) == "/b/Std",
            "without a stated direction either end counts as a user");
        Check(SafetyEditRules.UserOf(fdb, null, null, ("/b/A", "k6"), ("/b/B", "k7")) == null, "a reference between other objects is not a use");

        // Delete: only an unreferenced user F-block outside every runtime group.
        Check(SafetyEditRules.DeleteRefusal("F_Old", "F_FBD", false, false, Array.Empty<string>(), SafetyEditRules.UsageUnreferenced) == null, "an unreferenced user F-FB may be deleted");
        Check(SafetyEditRules.DeleteRefusal("F_OldDb", "F_DB", false, false, null, SafetyEditRules.UsageUnreferenced) == null, "an unreferenced F-DB may be deleted");
        foreach (var (label, language, protectedBlock, generated, roles, state) in new[] {
            ("called", "F_FBD", false, false, Array.Empty<string>(), SafetyEditRules.UsageCalled),
            ("referenced", "F_LAD", false, false, Array.Empty<string>(), SafetyEditRules.UsageReferencedOnly),
            ("unknown usage", "F_LAD", false, false, Array.Empty<string>(), SafetyEditRules.UsageUnknown),
            ("missing usage", "F_LAD", false, false, Array.Empty<string>(), null),
            ("runtime group main block", "F_FBD", false, false, new[] { "RTG1.mainSafetyBlockName" }, SafetyEditRules.UsageUnreferenced),
            ("generated block", "F_FBD", false, true, Array.Empty<string>(), SafetyEditRules.UsageUnreferenced),
            ("know-how protected block", "F_FBD", true, false, Array.Empty<string>(), SafetyEditRules.UsageUnreferenced),
            ("F_CALL block", "F_CALL", false, false, Array.Empty<string>(), SafetyEditRules.UsageUnreferenced),
            ("standard block", "FBD", false, false, Array.Empty<string>(), SafetyEditRules.UsageUnreferenced) })
            Check(SafetyEditRules.DeleteRefusal("F_X", language, protectedBlock, generated, roles, state) != null, "a " + label + " is not deleted");
        var group = new JObject { ["name"] = "RTG1", ["mainSafetyBlockName"] = "Main_Safety_RTG1", ["mainSafetyBlockInstanceDbName"] = "Main_Safety_RTG1_DB", ["fObName"] = "FOB_RTG1",
            ["infoDbName"] = "RTG1SysInfo", ["preProcessingName"] = "", ["postProcessingName"] = null };
        Check(SafetyEditRules.RuntimeGroupBlocks(group).Select(row => row.Role).SequenceEqual(new[] { "mainSafetyBlockName", "mainSafetyBlockInstanceDbName", "fObName", "infoDbName" }),
            "runtime-group roles list every named block and skip empty names");

        // Reserved block number ranges and the standard blocks inside them.
        var ranges = new[] { new SafetyEditRules.NumberRange { Kind = "FB", From = 100, To = 199 }, new SafetyEditRules.NumberRange { Kind = "FC", From = 200, To = 299 },
            new SafetyEditRules.NumberRange { Kind = "DB", From = 300, To = 399 } };
        var rows = new[] {
            ("/b/FB_Vendor", "FB_Vendor", "FB", 150, "SCL"), ("/b/FC_Vendor", "FC_Vendor", "FC", 299, "LAD"), ("/b/DB_Inst", "DB_Inst", "InstanceDB", 300, "DB"),
            ("/b/DB_Global", "DB_Global", "GlobalDB", 400, "DB"), ("/b/F_Main", "F_Main", "FB", 120, "F_FBD"), ("/b/F_Db", "F_Db", "GlobalDB", 310, "F_DB"),
            ("/b/OB_Main", "OB_Main", "OB", 150, "LAD"), ("/b/FC_Low", "FC_Low", "FC", 199, "SCL"), ("/b/FB_Edge", "FB_Edge", "FB", 100, "STL") };
        var inRange = SafetyEditRules.StandardBlocksInRanges(ranges, rows);
        Check(inRange.Select(row => row.Value<string>("name")).SequenceEqual(new[] { "DB_Inst", "FB_Edge", "FB_Vendor", "FC_Vendor" }),
            "standard FBs, FCs and DBs inside their own kind's range are listed by kind and number; F-blocks, OBs and other kinds' numbers are not");
        Check(inRange.Single(row => row.Value<string>("name") == "DB_Inst").Value<string>("range") == "DB 300..399", "each row names the range it lies in");
        var broken = new[] { new SafetyEditRules.NumberRange { Kind = "FB", From = 200, To = 100 }, new SafetyEditRules.NumberRange { Kind = "FC", From = null, To = 299 } };
        Check(SafetyEditRules.StandardBlocksInRanges(broken, rows).Count == 0 && SafetyEditRules.RangeRows(broken).All(row => !row.Value<bool>("valid")), "unreadable or inverted ranges match nothing and say so");
        Check(SafetyEditRules.NumberKind("ArrayDB") == "DB" && SafetyEditRules.NumberKind("OB") == null, "every data block kind counts as DB, OBs have no range");

        // The statement every safety change carries.
        Check(SafetyEditRules.AcceptanceStatement.Contains("does not validate, accept, approve or sign") && SafetyEditRules.AcceptanceStatement.Contains("accept the change there yourself"),
            "the acceptance statement says the tool does not accept and the person must");
        return count;
    }
}
