using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ModelContextProtocol;
using TiaMcp.Host;

/// <summary>plc_tag_usage scope=memory: writers of global DB elements and M tags, over native V21 exports of an owned scratch
/// (fixtures/tag-usage/native-owned-v21: SCL, LAD and FBD) and hand-written edge cases.</summary>
internal static class MemoryWriterChecks
{
    private static JsonObject Row(JsonObject report, string target) =>
        report["elements"]!.AsArray().Select(row => row!.AsObject()).SingleOrDefault(row => row["target"]!.GetValue<string>() == target)
        ?? throw new InvalidOperationException("No row " + target);
    private static bool HasRow(JsonObject report, string target) => report["elements"]!.AsArray().Any(row => row!["target"]!.GetValue<string>() == target);
    private static JsonObject[] List(JsonObject row, string name) => row[name] is JsonArray array ? [.. array.Select(entry => entry!.AsObject())] : [];
    private static JsonObject Writer(JsonObject row, string block, string list = "writers") => List(row, list).Single(entry => entry["block"]!.GetValue<string>() == block);
    private static string[] Strings(JsonNode? node) => node is JsonArray array ? [.. array.Select(item => item!.GetValue<string>())] : [];
    private static string? Text(JsonObject entry, string name) => entry[name]?.GetValue<string>();

    // Hand-written SimaticML in the shapes the native exports show.
    private const string Interface = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
    private static XDocument Fc(string name, string units, string inOut = "") => XDocument.Parse(
        "<Document><SW.Blocks.FC ID=\"0\"><AttributeList><Interface><Sections xmlns=\"" + Interface + "\"><Section Name=\"Input\" /><Section Name=\"InOut\">" + inOut
        + "</Section></Sections></Interface><Name>" + name + "</Name></AttributeList><ObjectList>" + units + "</ObjectList></SW.Blocks.FC></Document>");
    private static string Scl(params string[] statements) =>
        "<SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><StructuredText xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4\">"
        + "<NewLine Num=\"1\" />" + string.Concat(statements) + "</StructuredText></NetworkSource></AttributeList></SW.Blocks.CompileUnit>";
    private static string Flg(string parts, string wires) =>
        "<SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\"><Parts>"
        + parts + "</Parts><Wires>" + wires + "</Wires></FlgNet></NetworkSource></AttributeList></SW.Blocks.CompileUnit>";
    private static string Lit(string value) => "<Access Scope=\"LiteralConstant\"><Constant><ConstantValue>" + value + "</ConstantValue></Constant></Access>";
    private static string Loc(string name) => "<Access Scope=\"LocalVariable\"><Symbol><Component Name=\"" + name + "\" /></Symbol></Access>";
    private static string Comp(string name, params string[] indices) => indices.Length == 0 ? "<Component Name=\"" + name + "\" />"
        : "<Component Name=\"" + name + "\"><Token Text=\"[\" />" + string.Join("<Token Text=\",\" />", indices) + "<Token Text=\"]\" /></Component>";
    private static string Glob(params string[] parts) => "<Access Scope=\"GlobalVariable\"><Symbol>" + string.Join("<Token Text=\".\" />", parts) + "</Symbol></Access>";
    private static string Abs(string area, string type, int bitOffset) => "<Access Scope=\"GlobalVariable\"><Symbol><Address Area=\"" + area + "\" Type=\"" + type + "\" BitOffset=\"" + bitOffset + "\" /></Symbol></Access>";
    private static string Set(string target, string value, string token = ":=") => target + "<Blank Num=\"1\" /><Token Text=\"" + token + "\" /><Blank Num=\"1\" />" + value + "<Token Text=\";\" /><NewLine Num=\"1\" />";

    internal static async Task Run(Action<bool, string> check, string artifacts)
    {
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "fixtures/tag-usage/native-owned-v21/manifest.json"))) repo = Path.GetDirectoryName(repo) ?? throw new InvalidOperationException("Native tag-usage fixture absent");
        string fixtures = Path.Combine(repo, "fixtures/tag-usage/native-owned-v21");
        string[] files = Directory.GetFiles(fixtures, "*.xml").Order(StringComparer.Ordinal).ToArray();
        var blocks = files.Select(file => MemoryWriterScan.Scan(TagUsageScan.Load(file))).ToList();
        var software = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtures, "tags.json"))).RootElement;
        var (memoryTags, ioTags) = MemoryWriterScan.Tags(software);
        check(memoryTags.Count == 4 && ioTags.Count == 0 && memoryTags.Single(tag => tag.Name == "MwWord") is { Start: 96, End: 112 }
            && memoryTags.Single(tag => tag.Name == "MwByte") is { Start: 104, End: 112 } && memoryTags.Single(tag => tag.Name == "Tag__639323201480535511") is { Start: 81, End: 82 },
            "M tags are read with the bits they cover");

        // Native V21 exports: SCL (MwSclConst, MwSclIndex), LAD (MwLadSet, MwLadSet2) and FBD (MwFbdReset, MwFbdSr).
        var report = MemoryWriterScan.Report(blocks, memoryTags, ioTags, null, false);
        if (Environment.GetEnvironmentVariable("TIA_DUMP_MEMORY_WRITERS") == "1") Console.WriteLine(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var summary = report["summary"]!;
        check(summary["elements"]!.GetValue<int>() == 20 && summary["multipleWriters"]!.GetValue<int>() == 6 && summary["possiblyMultipleWriters"]!.GetValue<int>() == 9
            && summary["latch"]!.GetValue<int>() == 1 && summary["review"]!.GetValue<int>() == 2 && summary["omitted"]!.GetValue<int>() == 0 && report["unresolvedCallActuals"]!.GetValue<int>() == 0,
            "The native scratch has 20 written elements, 6 with two or more certain writers and 9 more through a variable index or IN_OUT");

        var bit610 = Row(report, "MwErr.Bit[610]");
        var sclConst = Writer(bit610, "MwSclConst");
        check(bit610["pattern"]!.GetValue<string>() == "conflict" && bit610["possible"]!.GetValue<bool>() && bit610["area"]!.GetValue<string>() == "DB"
            && Strings(sclConst["kinds"]).SequenceEqual(["set", "reset"]) && Strings(sclConst["at"]).SequenceEqual(["N1 L3", "N1 L7"]) && Text(sclConst, "access") is null
            && Text(Writer(bit610, "MwSclIndex", "possibleWriters"), "access") == "indirect" && Text(Writer(bit610, "MwSclIndex", "possibleWriters"), "via") == "MwErr.Bit[#i]"
            && Text(Writer(bit610, "MwLadSet", "possibleWriters"), "via") == "MwErr.Bit[#Idx]",
            "SCL ':= TRUE/FALSE' on a constant index is an exact set/reset with its line; a FOR loop's variable index is a possible writer, marked indirect");
        var bit611 = Row(report, "MwErr.Bit[611]");
        check(bit611["pattern"]!.GetValue<string>() == "conflict" && bit611["possible"] is null && bit611["blocks"]!.GetValue<int>() == 3
            && Strings(Writer(bit611, "MwLadSet")["kinds"]).SequenceEqual(["assign"]) && Strings(Writer(bit611, "MwLadSet")["at"]).SequenceEqual(["N2"]),
            "A LAD coil and an SCL set/reset of the same element are a certain conflict, located by network");
        var bit612 = Row(report, "MwErr.Bit[612]");
        check(bit612["pattern"]!.GetValue<string>() == "conflict" && bit612["possible"]!.GetValue<bool>() && Strings(Writer(bit612, "MwFbdReset")["kinds"]).SequenceEqual(["assign"]),
            "An FBD assignment box writes its operand");
        var bit700 = Row(report, "MwErr.Bit[700]");
        check(bit700["pattern"]!.GetValue<string>() == "latch" && bit700["possible"] is null && List(bit700, "writers").Length == 3
            && Strings(Writer(bit700, "MwLadSet")["kinds"]).SequenceEqual(["set"]) && Strings(Writer(bit700, "MwLadSet2")["kinds"]).SequenceEqual(["set"])
            && Strings(Writer(bit700, "MwFbdReset")["kinds"]).SequenceEqual(["reset"]) && List(bit700, "possibleWriters").Length == 2,
            "Two LAD set coils and one FBD reset coil on one bit are a latch, not a conflict; variable-index writers stay listed apart");
        check(Strings(Writer(Row(report, "MwErr.Bit[900]"), "MwFbdSr")["kinds"]).SequenceEqual(["setReset"]), "An FBD SR box writes its operand as set/reset");
        var range = Writer(Row(report, "MwErr.Bit[620..624]"), "MwSclIndex");
        check(Text(range, "access") == "range" && Strings(range["kinds"]).SequenceEqual(["out"]) && Strings(range["at"]).SequenceEqual(["N1 L6"]),
            "MOVE_BLK with a constant COUNT writes the range from its OUT element");
        var any = Row(report, "MwErr.Bit[*]");
        check(any["possible"]!.GetValue<bool>() && List(any, "writers").Length == 0 && List(any, "possibleWriters").Length == 2 && Text(Writer(any, "MwLadSet", "possibleWriters"), "via") == "MwErr.Bit[#Idx]",
            "Variable-index writes share one [*] row, each writer with its own index");
        var alarm = Row(report, "MwErr.Station[2].Alarm");
        check(alarm["pattern"]!.GetValue<string>() == "conflict" && Text(Writer(alarm, "MwSclIndex"), "access") == "whole" && Text(Writer(alarm, "MwSclIndex"), "via") == "MwErr.Station[2]"
            && Row(report, "MwErr.Station[2]")["pattern"]!.GetValue<string>() == "single",
            "A whole UDT array element written in one block meets its member written in another; the member row lists both, the whole row only the whole write");
        var slice = Row(report, "MwErr.Wd[3].%X4");
        check(slice["pattern"]!.GetValue<string>() == "conflict" && Text(Writer(slice, "MwLadSet"), "via") == "MwErr.Wd[3]" && Strings(Writer(slice, "MwLadSet")["at"]).SequenceEqual(["N4"])
            && Strings(Writer(slice, "MwSclIndex")["kinds"]).SequenceEqual(["set"]), "A LAD MOVE into a word meets an SCL bit slice of it");
        var value = Row(report, "MwErr.Value");
        check(value["pattern"]!.GetValue<string>() == "review" && value["possible"]!.GetValue<bool>() && List(value, "writers").Length == 0
            && Text(Writer(value, "MwLadSet", "possibleWriters"), "parameter") == "MwInc.Io" && Strings(Writer(value, "MwSclConst", "possibleWriters")["at"]).SequenceEqual(["N1 L12"]),
            "IN_OUT actuals in LAD (Section InOut) and SCL (callee interface) are possible writes");
        var total = Row(report, "MwErr.Total");
        check(Text(Writer(total, "MwSclIndex", "possibleWriters"), "parameter") == "MwCount.Io" && Text(Writer(total, "MwSclConst", "possibleWriters"), "parameter") == "MwCount.Io",
            "IN_OUT through a single-instance and a multi-instance FB call resolve to the FB's interface");
        check(Strings(Writer(Row(report, "MwCountDb"), "MwSclConst")["kinds"]).SequenceEqual(["call"]), "An FB call writes its global instance DB");
        var flag = Row(report, "MwFlag");
        check(flag["area"]!.GetValue<string>() == "M" && flag["address"]!.GetValue<string>() == "%M10.0" && flag["pattern"]!.GetValue<string>() == "conflict"
            && Strings(Writer(flag, "MwLadSet")["at"]).SequenceEqual(["N3"]) && Strings(Writer(flag, "MwSclConst")["at"]).SequenceEqual(["N1 L14"]), "An M tag written in LAD and SCL");
        var mwByte = Row(report, "MwByte");
        check(mwByte["address"]!.GetValue<string>() == "%MB13" && Text(Writer(mwByte, "MwSclIndex"), "via") == "MwWord" && Text(Writer(mwByte, "MwSclIndex"), "access") == "whole"
            && List(Row(report, "MwWord"), "writers").Select(entry => entry["block"]!.GetValue<string>()).SequenceEqual(["MwSclIndex"]),
            "M tags meet by address: %MW12 covers %MB13, which keeps its own row");
        check(Row(report, "Tag__639323201480535511")["address"]!.GetValue<string>() == "%M10.1", "V21 turns an absolute %M10.1 into a tag; its row carries the address");
        check(report["elements"]![0]!["pattern"]!.GetValue<string>() == "conflict" && report["elements"]![0]!["possible"] is null
            && report["elements"]!.AsArray().Last()!["pattern"]!.GetValue<string>() == "single", "Certain conflicts come first, single writers last");

        var only = MemoryWriterScan.Report(blocks, memoryTags, ioTags, "mwerr", true);
        check(only["elements"]!.AsArray().All(row => row!["target"]!.GetValue<string>().StartsWith("MwErr.", StringComparison.Ordinal) && row["blocks"]!.GetValue<int>() >= 2)
            && only["elements"]!.AsArray().Count == 13 && only["summary"]!["elements"]!.GetValue<int>() == 15, "namePrefix selects a DB case-insensitively; multipleWritersOnly drops single writers");
        var byAddress = MemoryWriterScan.Report(blocks, memoryTags, ioTags, "%MB1", false);
        check(byAddress["elements"]!.AsArray().Select(row => row!["target"]!.GetValue<string>()).SequenceEqual(["MwByte"]), "namePrefix also matches an M address");
        var capped = MemoryWriterScan.Report(blocks, memoryTags, ioTags, null, false, maxElements: 2, maxWriters: 1);
        check(capped["elements"]!.AsArray().Count == 2 && capped["summary"]!["omitted"]!.GetValue<int>() == 18 && capped["elements"]![0]!["writersOmitted"]!.GetValue<int>() == 1
            && capped["elements"]![0]!["possibleWritersOmitted"]!.GetValue<int>() == 1, "Rows and writers per row are capped with omitted counts");

        // Hand-written cases.
        var cases = new List<MemoryWriterScan.Block>
        {
            MemoryWriterScan.Scan(Fc("WholeArr", Scl(Set(Glob(Comp("Db"), Comp("Arr")), Loc("x"))))),
            MemoryWriterScan.Scan(Fc("OneEl", Scl(Set(Glob(Comp("Db"), Comp("Arr", Lit("3"))), Lit("TRUE")), Set(Glob(Comp("Db"), Comp("Count")), Lit("1"), "+=")))),
            MemoryWriterScan.Scan(Fc("Grid12", Scl(Set(Glob(Comp("Db"), Comp("Grid", Lit("1"), Lit("2"))), Loc("x"))))),
            MemoryWriterScan.Scan(Fc("Grid13", Scl(Set(Glob(Comp("Db"), Comp("Grid", Lit("1"), Lit("3"))), Loc("x"))))),
            MemoryWriterScan.Scan(Fc("SetA", Scl(Set(Glob(Comp("Db"), Comp("Flag")), Lit("TRUE")), Set(Glob(Comp("Db"), Comp("Mixed")), Lit("TRUE"))))),
            MemoryWriterScan.Scan(Fc("SetB", Scl(Set(Glob(Comp("Db"), Comp("Flag")), Lit("TRUE"))))),
            MemoryWriterScan.Scan(Fc("OwnA", Scl(Set(Glob(Comp("Db"), Comp("Both")), Lit("TRUE")), Set(Glob(Comp("Db"), Comp("Both")), Lit("FALSE")), Set(Glob(Comp("Db"), Comp("Mixed")), Lit("TRUE")), Set(Glob(Comp("Db"), Comp("Mixed")), Lit("FALSE"))))),
            MemoryWriterScan.Scan(Fc("OwnB", Scl(Set(Glob(Comp("Db"), Comp("Both")), Lit("TRUE")), Set(Glob(Comp("Db"), Comp("Both")), Lit("FALSE"))))),
            // FILL_BLK with a variable COUNT: an open range from Fill[10].
            MemoryWriterScan.Scan(Fc("OpenFill", Scl("<Access Scope=\"Call\"><Instruction Name=\"FILL_BLK\"><Token Text=\"(\" /><Parameter Name=\"COUNT\"><Token Text=\":=\" />" + Loc("n")
                + "</Parameter><Token Text=\",\" /><Parameter Name=\"OUT\"><Token Text=\"=&gt;\" />" + Glob(Comp("Db"), Comp("Fill", Lit("10"))) + "</Parameter><Token Text=\")\" /></Instruction></Access><Token Text=\";\" />"))),
            MemoryWriterScan.Scan(Fc("FillEl", Scl(Set(Glob(Comp("Db"), Comp("Fill", Lit("3"))), Loc("x")), Set(Glob(Comp("Db"), Comp("Fill", Lit("50"))), Loc("x")), Set(Glob(Comp("Db"), Comp("Fill", Lit("102"))), Loc("x"))))),
            // LAD MOVE_BLK with a constant COUNT (pin names follow the SCL parameters; not a native export).
            MemoryWriterScan.Scan(Fc("LadBlk", Flg("<Access Scope=\"LiteralConstant\" UId=\"21\"><Constant><ConstantType>UDInt</ConstantType><ConstantValue>4</ConstantValue></Constant></Access>"
                + "<Access Scope=\"GlobalVariable\" UId=\"22\"><Symbol><Component Name=\"Db\" /><Component Name=\"Fill\" AccessModifier=\"Array\"><Access Scope=\"LiteralConstant\"><Constant><ConstantType>DInt</ConstantType><ConstantValue>100</ConstantValue></Constant></Access></Component></Symbol></Access>"
                + "<Part Name=\"MOVE_BLK\" UId=\"30\" />",
                "<Wire UId=\"40\"><Powerrail /><NameCon UId=\"30\" Name=\"en\" /></Wire><Wire UId=\"41\"><IdentCon UId=\"21\" /><NameCon UId=\"30\" Name=\"count\" /></Wire><Wire UId=\"42\"><NameCon UId=\"30\" Name=\"out\" /><IdentCon UId=\"22\" /></Wire>"))),
            // LAD FB call on a global instance; another block writes a member of that instance.
            MemoryWriterScan.Scan(Fc("LadFb", Flg("<Call UId=\"30\"><CallInfo Name=\"Motor\" BlockType=\"FB\"><Instance Scope=\"GlobalVariable\" UId=\"31\"><Component Name=\"MotorDb\" /></Instance><Parameter Name=\"Run\" Section=\"Input\" Type=\"Bool\" /></CallInfo></Call>",
                "<Wire UId=\"40\"><Powerrail /><NameCon UId=\"30\" Name=\"en\" /></Wire>"))),
            MemoryWriterScan.Scan(Fc("SclMember", Scl(Set(Glob(Comp("MotorDb"), Comp("Run")), Loc("x"))))),
            // M area: absolute %M20.0, word slices, a byte inside the word, and I/Q writes that stay with scope io.
            MemoryWriterScan.Scan(Fc("Mem", Scl(Set(Abs("Memory", "Bool", 160), Loc("x")), Set(Glob(Comp("mWord"), "<Token Text=\"%X3\" />"), Loc("x")),
                Set(Glob(Comp("mWord"), "<Token Text=\"%B1\" />"), Loc("x")), Set(Glob(Comp("oLamp")), Loc("x")), Set(Abs("Output", "Bool", 8), Loc("x"))))),
            MemoryWriterScan.Scan(Fc("Mem2", Scl(Set(Glob(Comp("mByte")), Loc("x"))))),
            // SCL call actuals: IN_OUT of a callee in the index is a possible write, an input is not, a callee outside the index is counted.
            MemoryWriterScan.Scan(Fc("Callee", "", "<Member Name=\"Io\" Datatype=\"Int\" />")),
            MemoryWriterScan.Scan(Fc("Caller", Scl("<Access Scope=\"Call\"><CallInfo BlockType=\"FC\"><Instance Scope=\"GlobalVariable\"><Component Name=\"Callee\" /></Instance><Token Text=\"(\" />"
                + "<Parameter Name=\"Io\"><Token Text=\":=\" />" + Glob(Comp("Db"), Comp("Shared")) + "</Parameter><Token Text=\",\" /><Parameter Name=\"In\"><Token Text=\":=\" />" + Glob(Comp("Db"), Comp("Input")) + "</Parameter>"
                + "<Token Text=\")\" /></CallInfo></Access><Token Text=\";\" />",
                "<Access Scope=\"Call\"><CallInfo BlockType=\"FC\"><Instance Scope=\"GlobalVariable\"><Component Name=\"Missing\" /></Instance><Token Text=\"(\" /><Parameter Name=\"P\"><Token Text=\":=\" />"
                + Glob(Comp("Db"), Comp("Elsewhere")) + "</Parameter><Token Text=\")\" /></CallInfo></Access><Token Text=\";\" />"))),
        };
        var tags = new[] { MemoryWriterScan.ParseMemoryTag("mWord", "Word", "%MW30")!, MemoryWriterScan.ParseMemoryTag("mByte", "Byte", "%MB31")! };
        check(MemoryWriterScan.ParseMemoryTag("q", "Bool", "%Q0.0") is null && MemoryWriterScan.ParseMemoryTag("r", "Real", "%MD4") is { Start: 32, End: 64 }
            && MemoryWriterScan.ParseMemoryTag("b", "Bool", "%M2.7") is { Start: 23, End: 24 }, "M addresses parse with the width of their type");
        var hand = MemoryWriterScan.Report(cases, tags, new HashSet<string>(["oLamp"], StringComparer.OrdinalIgnoreCase), null, false);
        var element = Row(hand, "Db.Arr[3]");
        check(element["pattern"]!.GetValue<string>() == "conflict" && Text(Writer(element, "WholeArr"), "access") == "whole" && Strings(Writer(element, "OneEl")["kinds"]).SequenceEqual(["set"])
            && List(Row(hand, "Db.Arr"), "writers").Length == 1, "A whole-array write meets each element written elsewhere");
        check(Strings(Writer(Row(hand, "Db.Count"), "OneEl")["kinds"]).SequenceEqual(["assign"]), "A compound assignment ('+=') is an assignment");
        check(Row(hand, "Db.Grid[1,2]")["blocks"]!.GetValue<int>() == 1 && Row(hand, "Db.Grid[1,3]")["blocks"]!.GetValue<int>() == 1, "Multi-dimensional constant indices meet only when every index matches");
        check(Row(hand, "Db.Flag")["pattern"]!.GetValue<string>() == "review" && Row(hand, "Db.Both")["pattern"]!.GetValue<string>() == "conflict"
            && Row(hand, "Db.Mixed")["pattern"]!.GetValue<string>() == "review",
            "Set-only blocks without a reset are a review; two blocks that each set and reset conflict; one owner plus a setter is a review");
        var open = Row(hand, "Db.Fill[10..?]");
        check(open["possible"] is null && Text(Writer(open, "OpenFill"), "access") == "range" && !List(Row(hand, "Db.Fill[3]"), "possibleWriters").Any()
            && Text(Writer(Row(hand, "Db.Fill[50]"), "OpenFill", "possibleWriters"), "access") == "range" && Row(hand, "Db.Fill[50]")["possible"]!.GetValue<bool>(),
            "A FILL_BLK with a variable COUNT is an open range: a possible writer of elements from its start, never before it");
        var ladRange = Row(hand, "Db.Fill[100..103]");
        check(Text(Writer(ladRange, "LadBlk"), "access") == "range" && !List(ladRange, "writers").Any(entry => entry["block"]!.GetValue<string>() == "FillEl")
            && Text(Writer(Row(hand, "Db.Fill[102]"), "LadBlk"), "access") == "range", "A LAD MOVE_BLK writes COUNT elements; an element inside keeps its own row");
        var member = Row(hand, "MotorDb.Run");
        check(member["pattern"]!.GetValue<string>() == "conflict" && Strings(Writer(member, "LadFb")["kinds"]).SequenceEqual(["call"]) && Text(Writer(member, "LadFb"), "via") == "MotorDb",
            "A LAD FB call writes its whole global instance, which meets a member written elsewhere");
        check(Row(hand, "%M20.0")["address"]!.GetValue<string>() == "%M20.0" && Row(hand, "mWord.%X3")["address"]!.GetValue<string>() == "%M31.3"
            && Row(hand, "mWord.%B1")["address"]!.GetValue<string>() == "%MB30" && Text(Writer(Row(hand, "mWord.%X3"), "Mem2"), "via") == "mByte"
            && !List(Row(hand, "mWord.%B1"), "writers").Any(entry => entry["block"]!.GetValue<string>() == "Mem2"),
            "Word slices count bytes from the most significant: %X3 is %M31.3, %B1 is %MB30; %MB31 meets only the first");
        check(!HasRow(hand, "oLamp") && !hand["elements"]!.AsArray().Any(row => row!["target"]!.GetValue<string>().StartsWith("%Q", StringComparison.Ordinal)),
            "I/Q tags and absolute I/Q addresses stay with scope io");
        check(Text(Writer(Row(hand, "Db.Shared"), "Caller", "possibleWriters"), "parameter") == "Callee.Io" && !HasRow(hand, "Db.Input") && !HasRow(hand, "Db.Elsewhere")
            && hand["unresolvedCallActuals"]!.GetValue<int>() == 1, "An SCL IN_OUT actual is a possible write; inputs are not; a callee outside the index is counted");

        // The tool: index files under the artifact directory, tags from software_inspect, the io scope unchanged.
        string exports = Path.Combine(artifacts, "exports");
        Directory.CreateDirectory(exports);
        foreach (string file in files) File.Copy(file, Path.Combine(exports, Path.GetFileName(file)));
        string index = Path.Combine(exports, "block-export-memory.json");
        File.WriteAllText(index, JsonSerializer.Serialize(new { directory = exports, blocks = files.Select(file => new { name = Path.GetFileNameWithoutExtension(file), xml = Path.GetFileName(file) }) }));
        int inspected = 0;
        var bridge = new FakeBridge((operation, _) => { inspected++; return operation == "software_inspect" ? software : throw new InvalidOperationException(operation); });
        var tools = new TiaTools(bridge, new HostOptions("", artifacts, null, 60, false, "", null));
        var result = await tools.PlcTagUsage(index, CancellationToken.None, scope: "memory", namePrefix: "MwErr", multipleWritersOnly: true);
        var content = result.StructuredContent!.Value;
        check(result.IsError != true && content.GetProperty("elements").GetArrayLength() == 13 && content.GetProperty("blocksScanned").GetInt32() == 10
            && content.GetProperty("completeness").GetProperty("notCovered").GetArrayLength() == 7 && !content.GetProperty("completeness").GetProperty("complete").GetBoolean()
            && !content.TryGetProperty("tags", out _) && inspected == 1, "plc_tag_usage scope=memory reports elements with its completeness notes");
        var io = (await tools.PlcTagUsage(index, CancellationToken.None)).StructuredContent!.Value;
        check(io.TryGetProperty("tags", out _) && io.TryGetProperty("absoluteAccesses", out _) && !io.TryGetProperty("elements", out _) && io.GetProperty("summary").GetProperty("ioTags").GetInt32() == 0,
            "The default scope is the unchanged I/Q report");
        foreach (var (scope, unused, multiple) in new[] { ("registers", false, false), ("memory", true, false), ("io", false, true), (null, false, true) })
        {
            bool refused = false;
            try { await tools.PlcTagUsage(index, CancellationToken.None, unusedOnly: unused, scope: scope, multipleWritersOnly: multiple); }
            catch (McpException) { refused = true; }
            check(refused, $"plc_tag_usage refuses scope={scope ?? "null"} with unusedOnly={unused}, multipleWritersOnly={multiple}");
        }
    }
}
