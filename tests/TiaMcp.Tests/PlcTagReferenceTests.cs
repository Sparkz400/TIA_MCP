using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Model;

namespace TiaMcp.Tests;

/// <summary>plc_tag_references rules: the SCL/STL lexical scan, the symbol model built from native-shaped exports, the grouped
/// report with candidates and the explicit rename plan. Owned fixtures only; no Siemens assembly or TIA.</summary>
internal static class PlcTagReferenceTests
{
    private const string Ns = "http://www.siemens.com/automation/Openness/SW/Interface/v5";

    // A global DB after restructuring: BASIC.Formatwheel was flattened into BASIC. Axis inlines an older UDT_Axis (member Old);
    // the current type export (Pos, Enable) must win.
    private static XDocument GlobalDb() => XDocument.Parse("<Document><SW.Blocks.GlobalDB ID=\"0\"><AttributeList><Interface><Sections xmlns=\"" + Ns + "\"><Section Name=\"Static\">"
        + "<Member Name=\"BASIC\" Datatype=\"Struct\">"
        + "<Member Name=\"xJogMode\" Datatype=\"Bool\" /><Member Name=\"Speed\" Datatype=\"Real\" /><Member Name=\"wFlags\" Datatype=\"Word\" />"
        + "<Member Name=\"Axis\" Datatype=\"&quot;UDT_Axis&quot;\"><Sections><Section Name=\"None\"><Member Name=\"Old\" Datatype=\"Bool\" /></Section></Sections></Member>"
        + "<Member Name=\"arr\" Datatype=\"Array[0..9] of &quot;UDT_Axis&quot;\" />"
        + "<Member Name=\"Stamp\" Datatype=\"DTL\" />"
        + "<Member Name=\"Text\" Datatype=\"String[20]\" />"
        + "</Member>"
        + "<Member Name=\"EXT\" Datatype=\"Struct\"><Member Name=\"Formatwheel\" Datatype=\"Struct\"><Member Name=\"xReady\" Datatype=\"Bool\" /></Member></Member>"
        + "<Member Name=\"Motor\" Datatype=\"&quot;FB_Motor&quot;\"><Sections><Section Name=\"Input\"><Member Name=\"Start\" Datatype=\"Bool\" /></Section>"
        + "<Section Name=\"Static\"><Member Name=\"Running\" Datatype=\"Bool\" /></Section><Section Name=\"Temp\"><Member Name=\"t\" Datatype=\"Int\" /></Section></Sections></Member>"
        + "</Section></Sections></Interface><Name>DB9900_GLOBAL</Name></AttributeList></SW.Blocks.GlobalDB></Document>");

    private static XDocument OtherDb() => XDocument.Parse("<Document><SW.Blocks.GlobalDB ID=\"0\"><AttributeList><Interface><Sections xmlns=\"" + Ns + "\"><Section Name=\"Static\">"
        + "<Member Name=\"Ready\" Datatype=\"Bool\" /></Section></Sections></Interface><Name>DB_B</Name></AttributeList></SW.Blocks.GlobalDB></Document>");

    private static XDocument EmptyInstanceDb() => XDocument.Parse("<Document><SW.Blocks.InstanceDB ID=\"0\"><AttributeList><Interface><Sections xmlns=\"" + Ns + "\">"
        + "</Sections></Interface><Name>T_Delay</Name></AttributeList></SW.Blocks.InstanceDB></Document>");

    private static XDocument Udt() => XDocument.Parse("<Document><SW.Types.PlcStruct ID=\"0\"><AttributeList><Interface><Sections xmlns=\"" + Ns + "\"><Section Name=\"None\">"
        + "<Member Name=\"Pos\" Datatype=\"LReal\" /><Member Name=\"Enable\" Datatype=\"Bool\" /></Section></Sections></Interface><Name>UDT_Axis</Name></AttributeList></SW.Types.PlcStruct></Document>");

    private static PlcSymbolModel Model() => new(
        new Dictionary<string, string> { ["DB9900_GLOBAL"] = "GlobalDB", ["DB_B"] = "GlobalDB", ["T_Delay"] = "InstanceDB", ["DB_Arr"] = "ArrayDB",
            ["DB_Unread"] = "GlobalDB", ["FC_Jog"] = "FC", ["FC_Helper"] = "FC", ["FB_Motor"] = "FB" },
        new Dictionary<string, XDocument> { ["DB9900_GLOBAL"] = GlobalDb(), ["DB_B"] = OtherDb(), ["T_Delay"] = EmptyInstanceDb() },
        new Dictionary<string, string> { ["DB_Unread"] = "export refused" },
        new Dictionary<string, XDocument> { ["UDT_Axis"] = Udt() }, null, new[] { "UDT_Axis", "UDT_Unread" },
        new Dictionary<string, string> { ["Tag_Start"] = "Bool", ["Tag_Axis"] = "\"UDT_Axis\"", ["Tag_Arr"] = "Array[1..4] of Int" },
        new[] { "MAX_AXES" }, new[] { "Axis_1" });

    // CRLF lines as TIA writes generated sources. Comments, strings, the REGION name and pragmas hold path-like text that is not code.
    private static readonly string Scl = string.Join("\r\n", new[] {
        "FUNCTION \"FC_Jog\" : Void",                                                              // 1
        "{ S7_Optimized_Access := 'TRUE' }",                                                       // 2
        "VERSION : 0.1",                                                                           // 3
        "   VAR_TEMP ",                                                                            // 4
        "      i : Int;",                                                                          // 5
        "      inst : \"UDT_Axis\";",                                                              // 6
        "   END_VAR",                                                                              // 7
        "",                                                                                        // 8
        "BEGIN",                                                                                   // 9
        "\tREGION Jog \"mode\" isn't it",                                                          // 10
        "\t    \"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode := TRUE;",                             // 11
        "\t    // \"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode in a comment",                      // 12
        "\t    (* \"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode *) /* \"DB_B\".Gone */",            // 13
        "\t    #msg := '\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode $'quoted$' $$';",             // 14
        "\t    IF \"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode AND \"Tag_Start\" THEN",           // 15
        "\t        \"DB9900_GLOBAL\".BASIC.arr[\"DB9900_GLOBAL\".BASIC.Formatwheel.iIdx].Pos := 1.0;", // 16
        "\t        \"DB9900_GLOBAL\".BASIC.Gone := T#5s;",                                         // 17
        "\t        \"FC_Helper\"();",                                                              // 18
        "\t        \"DB9900_GLOBAL\".BASIC.Stamp.YEAR := 16#07E8;",                                // 19
        "\t        \"DB9900_GLOBAL\".BASIC.Axis.Old := FALSE;",                                    // 20
        "\t        \"DB9900_GLOBAL\".BASIC.wFlags.%X3 := TRUE;",                                   // 21
        "\t        \"db9900_global\".BASIC.Speed := 0.0;",                                         // 22
        "\t        #inst.\"x y\" := \"Tag_Start\"; #\"local q\".z := WSTRING#'a\"b';",             // 23
        "\t        \"DB9900_GLOBAL\".BASIC.arr[#i].Position := 2.0;",                              // 24
        "\t        \"DB9900_GLOBAL\".BASIC.arr[2].Gone := TOD#12:00:00;",                          // 25
        "\t        \"DB9900_GLOBAL\" .BASIC.Formatwheel.xJogMode := FALSE;",                       // 26
        "\t        \"DB_B\".EXT.Formatwheel.xReady := { pragma '\"DB_B\".x' } TRUE;",             // 27
        "\t        \"DB9901_GLOBAL\".BASIC.Speed := \"DB9900_GLOBAL\".BASIC.Drive.Enable;",       // 28
        "\t        \"T_Delay\".Q := \"DB_Arr\"[1].x OR \"DB_Unread\".a OR \"Axis_1\".Position > 0.0 OR \"Tag_Axis\".Pos > 0.0;", // 29
        "\t    END_IF;",                                                                           // 30
        "\tEND_REGION",                                                                            // 31
        "END_FUNCTION",                                                                            // 32
        "" });

    private static readonly string Stl = string.Join("\r\n", new[] {
        "FUNCTION \"FC_Stl\" : Void",
        "VERSION : 0.1",
        "BEGIN",
        "NETWORK",
        "TITLE = Jog 'network' \"title\"",
        "      A     \"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode; // \"X\".y",
        "      =     \"Tag_Start\";",
        "      CALL  \"FC_Helper\"",
        "END_FUNCTION",
        "" });

    private static XDocument Lad() => XDocument.Parse("<Document><SW.Blocks.FC ID=\"0\"><ObjectList>"
        + "<SW.Blocks.CompileUnit ID=\"1\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\"><Parts>"
        + "<Access Scope=\"GlobalVariable\" UId=\"21\"><Symbol><Component Name=\"DB9900_GLOBAL\" /><Component Name=\"BASIC\" /><Component Name=\"Formatwheel\" /><Component Name=\"xJogMode\" /></Symbol></Access>"
        + "<Access Scope=\"LocalVariable\" UId=\"22\"><Symbol><Component Name=\"temp\" /></Symbol></Access>"
        + "</Parts></FlgNet></NetworkSource></AttributeList></SW.Blocks.CompileUnit>"
        + "<SW.Blocks.CompileUnit ID=\"2\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\"><Parts>"
        + "<Call UId=\"30\"><CallInfo Name=\"FC_Helper\" BlockType=\"FC\" /></Call>"
        + "</Parts></FlgNet></NetworkSource></AttributeList></SW.Blocks.CompileUnit>"
        + "</ObjectList></SW.Blocks.FC></Document>");

    private static PlcReferenceEvidence Evidence(JObject? compilation = null)
    {
        var evidence = new PlcReferenceEvidence { PlcPath = "/projects/P/devices/PLC_1/items/PLC_1/plc/PLC_1", Model = Model(), Compilation = compilation };
        evidence.Blocks.Add(new PlcReferenceEvidence.Block { Name = "FC_Jog", Path = "/plc/blocks/FC_Jog", Kind = "FC", Language = "SCL", Source = Scl, SourceSha256 = "base", SourceBom = true, ModifiedDate = "2026-11-30T12:00:00.0000000Z" });
        evidence.Blocks.Add(new PlcReferenceEvidence.Block { Name = "FC_Stl", Path = "/plc/blocks/FC_Stl", Kind = "FC", Language = "STL", Source = Stl, SourceSha256 = "stl" });
        evidence.Blocks.Add(new PlcReferenceEvidence.Block { Name = "FC_Lad", Path = "/plc/blocks/FC_Lad", Kind = "FC", Language = "LAD", Xml = Lad() });
        evidence.Blocks.Add(new PlcReferenceEvidence.Block { Name = "FC_Graph", Path = "/plc/blocks/FC_Graph", Kind = "FB", Language = "GRAPH", Unscanned = "LanguageNotScanned" });
        return evidence;
    }

    private static void True(bool value, string label) { if (!value) throw new InvalidOperationException(label); }

    internal static Task Scanner()
    {
        var references = PlcSourceScanner.Scan(Scl);
        var keys = references.Select(r => r.Key).ToList();
        // Nothing from the header, comments (12, 13), the string (14), the REGION name (10), the pragma (27) or locals (23).
        True(references.All(r => r.Line >= 11 && r.Line != 12 && r.Line != 13 && r.Line != 14), "Only code lines hold references.");
        True(!keys.Contains("\"FC_Jog\"") && !keys.Contains("\"UDT_Axis\"") && !keys.Contains("\"mode\"") && !keys.Contains("\"x y\"") && !keys.Contains("\"local q\""), "Declarations, free text and locals are not references.");
        Check.Equal(3, keys.Count(k => k == "\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode"));
        var first = references.First(r => r.Line == 11);
        Check.Equal(6, first.Column);
        Check.Equal("\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode", first.Text);
        True(first.Clean && !first.Indexed && !first.Call, "A plain path.");
        var indexed = references.First(r => r.Line == 16 && r.Segments.Count == 4 && r.Segments[2].Name == "arr");
        Check.Equal("[\"DB9900_GLOBAL\".BASIC.Formatwheel.iIdx]", indexed.Segments[2].Index);
        True(references.Any(r => r.Line == 16 && r.Key == "\"DB9900_GLOBAL\".BASIC.Formatwheel.iIdx"), "An index holds its own reference.");
        True(references.Single(r => r.Line == 18).Call, "A block call.");
        var slice = references.Single(r => r.Line == 21);
        Check.Equal("%X3", slice.Slice);
        Check.Equal("\"DB9900_GLOBAL\".BASIC.wFlags", slice.Key);
        True(!references.Single(r => r.Line == 26).Clean, "Whitespace in a path is not rewritable.");
        Check.Equal(1, references.Count(r => r.Line == 27));
        Check.Equal(1, references.Count(r => r.Line == 23));
        // STL: the TITLE text and the comment are not code; CALL without parentheses still names the block.
        var stl = PlcSourceScanner.Scan(Stl).Select(r => r.Key).ToList();
        True(stl.SequenceEqual(new[] { "\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode", "\"Tag_Start\"", "\"FC_Helper\"" }), string.Join(",", stl));
        // A compiler message is read as code throughout.
        Check.Equal("\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode", PlcSourceScanner.Scan("Tag \"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode not defined.", true).Single().Key);
        // Multi-dimensional indices, nested references, quoted members and unterminated text.
        var nested = PlcSourceScanner.Scan("\"A\".m[1, \"B\".i].\"c d\"[2] := 0;", true);
        Check.Equal(2, nested.Count);
        Check.Equal("\"A\".m.\"c d\"", nested[0].Key);
        Check.Equal("[1, \"B\".i]", nested[0].Segments[1].Index);
        Check.Equal(0, PlcSourceScanner.Scan("\"unterminated := 1;", true).Count);
        // Members named Title or Region are not the keywords: the rest of their line is still code.
        Check.Equal("\"DB\".x", PlcSourceScanner.Scan("#cfg.Title := \"DB\".x;", true).Single().Key);
        Check.Equal("\"DB\".y", PlcSourceScanner.Scan("#a.Region := \"DB\".y; x := 1; REGION := 2;", true).Single().Key);
        Check.Equal(0, PlcSourceScanner.Scan("  REGION it's \"DB\".z\n", true).Count);
        Check.Equal(0, PlcSourceScanner.Scan("x := 'it$'s \"A\".b'; (* \"C\" *)", true).Count);
        return Task.CompletedTask;
    }

    internal static Task Paths()
    {
        True(PlcPath.Parse("\"DB\".a.\"b c\"")!.SequenceEqual(new[] { "DB", "a", "b c" }), "Quoted members parse.");
        True(PlcPath.Parse("  \"DB\".a  ")!.SequenceEqual(new[] { "DB", "a" }), "Surrounding whitespace is ignored.");
        Check.Equal<string[]?>(null, PlcPath.Parse("\"DB\".a[1]"));
        Check.Equal<string[]?>(null, PlcPath.Parse("\"DB\".a.%X1"));
        Check.Equal<string[]?>(null, PlcPath.Parse("DB.a"));
        Check.Equal<string[]?>(null, PlcPath.Parse("\"DB\".a; \"X\""));
        Check.Equal("\"DB\".a.\"b c\".x1", PlcPath.Format(new[] { "DB", "a", "b c", "x1" }));
        True(PlcTagReferenceRules.Renumbered("DB9900_GLOBAL", "DB9901_GLOBAL") && !PlcTagReferenceRules.Renumbered("DB9900_GLOBAL", "DB9900_LOCAL")
            && !PlcTagReferenceRules.Renumbered("DB1_A2", "DB2_A3"), "Exactly one number differs.");
        True(PlcTagReferenceRules.IsSubsequence(new[] { "D", "B", "x" }, new[] { "D", "B", "F", "x" }) && !PlcTagReferenceRules.IsSubsequence(new[] { "E", "x" }, new[] { "D", "x", "y" }), "Subsequence keeps the root.");
        return Task.CompletedTask;
    }

    internal static Task Model_()
    {
        var model = Model();
        string Status(params string[] names) { var r = model.Resolve(names); return r.Status + "/" + r.Reason; }
        Check.Equal("resolved/", Status("DB9900_GLOBAL", "BASIC", "xJogMode"));
        Check.Equal("resolved/", Status("DB9900_GLOBAL", "BASIC", "arr", "Pos"));
        Check.Equal("resolved/", Status("DB9900_GLOBAL", "BASIC", "Axis", "Enable"));
        // The current type export wins over the member the DB export inlined.
        Check.Equal("unresolved/UnknownMember", Status("DB9900_GLOBAL", "BASIC", "Axis", "Old"));
        Check.Equal("resolved/", Status("DB9900_GLOBAL", "Motor", "Start"));
        Check.Equal("resolved/", Status("DB9900_GLOBAL", "Motor", "Running"));
        Check.Equal("unresolved/UnknownMember", Status("DB9900_GLOBAL", "Motor", "t"));
        Check.Equal("unverifiable/SystemType", Status("DB9900_GLOBAL", "BASIC", "Stamp", "YEAR"));
        Check.Equal("unresolved/UnknownMember", Status("DB9900_GLOBAL", "BASIC", "xJogMode", "x"));
        Check.Equal("unresolved/CaseMismatch", Status("DB9900_GLOBAL", "basic", "xJogMode"));
        Check.Equal("unresolved/CaseMismatch", Status("db9900_global"));
        Check.Equal("unresolved/UnknownRoot", Status("Nope", "x"));
        Check.Equal("unverifiable/NoExportedMembers", Status("T_Delay", "Q"));
        Check.Equal("unverifiable/ArrayDb", Status("DB_Arr", "x"));
        Check.Equal("unverifiable/InterfaceNotRead: export refused", Status("DB_Unread", "a"));
        Check.Equal("unverifiable/TechnologyObject", Status("Axis_1", "Position"));
        Check.Equal("resolved/", Status("Tag_Axis", "Pos"));
        Check.Equal("resolved/", Status("FC_Helper"));
        Check.Equal("resolved/", Status("MAX_AXES"));
        Check.Equal("resolved/", Status("UDT_Axis"));
        Check.Equal("resolved/", Status("UDT_Unread"));
        True(PlcSymbolModel.QuotedTypes(GlobalDb()).OrderBy(x => x).SequenceEqual(new[] { "FB_Motor", "UDT_Axis" }), "Quoted member types are listed for the capture.");
        True(PlcSymbolModel.IsElementary("String[20]") && PlcSymbolModel.IsElementary("HW_IO") && !PlcSymbolModel.IsElementary("DTL"), "Elementary types.");
        return Task.CompletedTask;
    }

    internal static Task Report()
    {
        var compilation = new JObject { ["targets"] = new JArray(new JObject { ["target"] = "PLC_1", ["messages"] = new JArray(
            new JObject { ["path"] = "PLC_1", ["depth"] = 0, ["state"] = "Error", ["description"] = "Program blocks" },
            new JObject { ["path"] = "FC_Jog", ["depth"] = 1, ["state"] = "Error", ["description"] = "" },
            new JObject { ["path"] = "", ["depth"] = 2, ["state"] = "Error", ["description"] = "Tag \"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode not defined." },
            new JObject { ["path"] = "", ["depth"] = 2, ["state"] = "Error", ["description"] = "Tag \"DB9900_GLOBAL\".BASIC.OnlyInMessage not defined." },
            new JObject { ["path"] = "", ["depth"] = 2, ["state"] = "Warning", ["description"] = "Tag \"DB9900_GLOBAL\".BASIC.Warned not defined." }) }) };
        var result = PlcTagReferenceRules.Report(Evidence(compilation), 50, out var full);
        var rows = ((JArray)full["unresolved"]!).OfType<JObject>().ToDictionary(r => r.Value<string>("path")!);
        var jog = rows["\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode"];
        // Lines 11, 15 and 26 of the SCL block, one STL and one LAD occurrence; comments and strings do not count.
        Check.Equal(5, jog.Value<int>("count"));
        Check.Equal(1, jog.Value<int>("compileMessages"));
        Check.Equal(3, jog.Value<int>("blockCount"));
        Check.Equal("UnknownMember", jog.Value<string>("reason"));
        Check.Equal("\"DB9900_GLOBAL\".BASIC", jog.Value<string>("resolvedPrefix"));
        Check.Equal("Formatwheel", jog.Value<string>("missing"));
        Check.Equal("suggested", jog.Value<string>("status"));
        Check.Equal("\"DB9900_GLOBAL\".BASIC.xJogMode", jog["candidates"]![0]!.Value<string>("path"));
        Check.Equal("segmentRemoved", jog["candidates"]![0]!.Value<string>("relation"));
        Check.Equal("high", jog["candidates"]![0]!.Value<string>("confidence"));
        var lad = jog["occurrences"]!.OfType<JObject>().Single(o => o.Value<string>("block") == "FC_Lad");
        Check.Equal(1, lad.Value<int>("network"));
        True(lad.Value<bool>("noApplyRoute"), "LAD occurrences have no apply route.");
        True(jog["occurrences"]!.OfType<JObject>().Any(o => o.Value<int?>("line") == 26 && o.Value<bool?>("rewritable") == false), "The spaced path is listed but not rewritable.");
        Check.Equal("missing", rows["\"DB9900_GLOBAL\".BASIC.Formatwheel.iIdx"].Value<string>("status"));
        Check.Equal("missing", rows["\"DB9900_GLOBAL\".BASIC.Gone"].Value<string>("status"));
        Check.Equal("missing", rows["\"DB9900_GLOBAL\".BASIC.Axis.Old"].Value<string>("status"));
        var caseRow = rows["\"db9900_global\".BASIC.Speed"];
        Check.Equal("CaseMismatch", caseRow.Value<string>("reason"));
        Check.Equal("caseOnly", caseRow["candidates"]![0]!.Value<string>("relation"));
        Check.Equal("high", caseRow["candidates"]![0]!.Value<string>("confidence"));
        var renumbered = rows["\"DB9901_GLOBAL\".BASIC.Speed"];
        Check.Equal("UnknownRoot", renumbered.Value<string>("reason"));
        Check.Equal("renumberedRoot", renumbered["candidates"]![0]!.Value<string>("relation"));
        Check.Equal("medium", renumbered["candidates"]![0]!.Value<string>("confidence"));
        var other = rows["\"DB_B\".EXT.Formatwheel.xReady"];
        Check.Equal("identicalMemberPath", other["candidates"]![0]!.Value<string>("relation"));
        Check.Equal("\"DB9900_GLOBAL\".EXT.Formatwheel.xReady", other["candidates"]![0]!.Value<string>("path"));
        var ambiguous = rows["\"DB9900_GLOBAL\".BASIC.Drive.Enable"];
        Check.Equal("ambiguous", ambiguous.Value<string>("status"));
        Check.Equal(2, ambiguous.Value<int>("candidateTotal"));
        True(ambiguous["candidates"]!.All(c => c.Value<string>("confidence") == "ambiguous"), "Several candidates are all ambiguous.");
        Check.Equal("\"DB9900_GLOBAL\".BASIC.arr.Position", rows.Keys.Single(k => k.EndsWith("Position", StringComparison.Ordinal)));
        var onlyMessage = rows["\"DB9900_GLOBAL\".BASIC.OnlyInMessage"];
        Check.Equal(0, onlyMessage.Value<int>("count"));
        True(onlyMessage["note"] != null, "A path only the compiler named says so.");
        True(!rows.ContainsKey("\"DB9900_GLOBAL\".BASIC.Warned"), "Warnings are not findings.");
        True(!rows.Keys.Any(k => k.Contains("Tag_Start") || k.Contains("FC_Helper") || k.Contains("Tag_Axis")), "Resolved references are not reported.");
        var opaque = ((JArray)full["unverifiable"]!).OfType<JObject>().ToDictionary(r => r.Value<string>("path")!, r => r.Value<string>("reason"));
        Check.Equal("SystemType", opaque["\"DB9900_GLOBAL\".BASIC.Stamp.YEAR"]);
        Check.Equal("NoExportedMembers", opaque["\"T_Delay\".Q"]);
        Check.Equal("ArrayDb", opaque["\"DB_Arr\".x"]);
        Check.Equal("TechnologyObject", opaque["\"Axis_1\".Position"]);
        var summary = (JObject)full["summary"]!;
        Check.Equal(3, summary.Value<int>("blocksScanned"));
        Check.Equal(1, summary.Value<int>("blocksUnscanned"));
        Check.Equal(summary.Value<int>("references"), summary.Value<int>("resolved") + summary.Value<int>("unresolved") + summary.Value<int>("unverifiable"));
        var blocks = ((JArray)full["blocks"]!).OfType<JObject>().ToDictionary(b => b.Value<string>("name")!);
        Check.Equal("noApplyRoute", blocks["FC_Lad"].Value<string>("applyRoute"));
        Check.Equal("source_upsert", blocks["FC_Stl"].Value<string>("applyRoute"));
        Check.Equal("LanguageNotScanned", blocks["FC_Graph"].Value<string>("unscannedReason"));
        // The response is bounded; the artifact holds everything.
        var small = PlcTagReferenceRules.Report(Evidence(), 1, out _);
        Check.Equal(1, ((JArray)small["unresolved"]!).Count);
        True(small.Value<bool>("unresolvedTruncated"), "A cut response says so.");
        True(PlcTagReferenceRules.CompileErrorLocations(compilation).Contains("FC_Jog"), "Error locations name the block.");
        Check.Equal(0, result["summary"]!.Value<int>("blocksScanned") - 3);
        return Task.CompletedTask;
    }

    internal static Task Rename()
    {
        var written = new Dictionary<string, string>();
        JObject Write(PlcReferenceEvidence.Block block, string text) { written[block.Name] = text; return new JObject { ["path"] = "C:/artifacts/exports/" + block.Name + ".scl", ["sha256"] = "x" }; }
        var renames = new JObject
        {
            ["\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode"] = "\"DB9900_GLOBAL\".BASIC.xJogMode",
            ["\"DB9900_GLOBAL\".BASIC.Formatwheel"] = "\"DB9900_GLOBAL\".EXT.Formatwheel",
            ["\"db9900_global\".BASIC.Speed"] = "\"DB9900_GLOBAL\".BASIC.Speed",
            ["\"DB9900_GLOBAL\".BASIC.arr.Position"] = "\"DB9900_GLOBAL\".BASIC.arr.Pos",
            ["\"DB9900_GLOBAL\".BASIC.arr.Gone"] = "\"DB9900_GLOBAL\".BASIC.Speed",
            ["\"DB9900_GLOBAL\".BASIC.Speed"] = "\"DB9900_GLOBAL\".BASIC.wFlags",
            ["\"DB9900_GLOBAL\".BASIC.Gone"] = "\"DB9900_GLOBAL\".BASIC.Nowhere",
            ["\"DB9900_GLOBAL\".BASIC.Axis.Old"] = "\"DB9900_GLOBAL\".BASIC.Stamp.YEAR",
            ["\"DB9900_GLOBAL\".BASIC.arr[1]"] = "\"DB9900_GLOBAL\".BASIC.xJogMode",
            ["\"DB_B\".Gone"] = "\"DB_B\".Gone",
            ["\"DB_B\".NeverUsed"] = "\"DB_B\".Ready",
        };
        var plan = PlcTagReferenceRules.RenamePlan(Evidence(), renames, Write);
        var entries = ((JArray)plan["entries"]!).OfType<JObject>().ToDictionary(e => e.Value<string>("old")!);
        Check.Equal("accepted", entries["\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode"].Value<string>("status"));
        True(entries["\"DB9900_GLOBAL\".BASIC.Speed"].Value<string>("reason")!.StartsWith("OldPathResolves", StringComparison.Ordinal), "A valid path is never renamed.");
        True(entries["\"DB9900_GLOBAL\".BASIC.Gone"].Value<string>("reason")!.StartsWith("NewPathUnresolved", StringComparison.Ordinal), "The new path must exist.");
        True(entries["\"DB9900_GLOBAL\".BASIC.Axis.Old"].Value<string>("reason")!.StartsWith("NewPathUnverifiable", StringComparison.Ordinal), "The new path must be verifiable.");
        True(entries["\"DB9900_GLOBAL\".BASIC.arr[1]"].Value<string>("reason")!.StartsWith("InvalidPath", StringComparison.Ordinal), "Keys carry no indices.");
        Check.Equal("Unchanged", entries["\"DB_B\".Gone"].Value<string>("reason"));
        True(((JArray)plan["notFound"]!).Select(x => (string)x!).SequenceEqual(new[] { "\"DB_B\".NeverUsed" }), "Unused entries are listed.");

        var blocks = ((JArray)plan["blocks"]!).OfType<JObject>().ToDictionary(b => b.Value<string>("block")!);
        var jog = blocks["FC_Jog"];
        Check.Equal("planned", jog.Value<string>("status"));
        Check.Equal("base", jog.Value<string>("baseSourceSha256"));
        Check.Equal("2026-11-30T12:00:00.0000000Z", jog.Value<string>("capturedModifiedDate"));
        var after = written["FC_Jog"].Split("\r\n");
        var before = Scl.Split("\r\n");
        Check.Equal(before.Length, after.Length);
        Check.Equal("\t    \"DB9900_GLOBAL\".BASIC.xJogMode := TRUE;", after[10]);
        for (int line = 12; line <= 14; line++) Check.Equal(before[line - 1], after[line - 1]);
        Check.Equal(before[9], after[9]);
        Check.Equal("\t    IF \"DB9900_GLOBAL\".BASIC.xJogMode AND \"Tag_Start\" THEN", after[14]);
        // The nested reference took the shorter prefix entry, which does not resolve there, so it stays.
        Check.Equal(before[15], after[15]);
        Check.Equal("\t        \"DB9900_GLOBAL\".BASIC.Speed := 0.0;", after[21]);
        Check.Equal("\t        \"DB9900_GLOBAL\".BASIC.arr[#i].Pos := 2.0;", after[23]);
        Check.Equal(before[24], after[24]);
        Check.Equal(before[25], after[25]);
        var skipped = ((JArray)jog["skipped"]!).OfType<JObject>().ToDictionary(s => s.Value<int>("line"), s => s.Value<string>("reason")!);
        True(skipped[16].StartsWith("WouldNotResolve", StringComparison.Ordinal), "A rename whose result does not resolve is skipped.");
        Check.Equal("IndexedSegmentMoved", skipped[25]);
        Check.Equal("WhitespaceInPath", skipped[26]);
        var lineEdits = ((JArray)jog["lineEdits"]!).OfType<JObject>().Select(e => e.Value<int>("line")).ToArray();
        True(lineEdits.SequenceEqual(new[] { 11, 15, 22, 24 }), string.Join(",", lineEdits));
        var tokens = ((JArray)jog["edits"]!).OfType<JObject>().ToList();
        Check.Equal(4, tokens.Count);
        Check.Equal("\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode", tokens[0].Value<string>("old"));
        Check.Equal("\"DB9900_GLOBAL\".BASIC.xJogMode", tokens[0].Value<string>("new"));
        Check.Equal(11, tokens[0].Value<int>("line"));
        Check.Equal(6, tokens[0].Value<int>("column"));
        Check.Equal("\"db9900_global\"", tokens[2].Value<string>("old"));
        Check.Equal("Position", tokens[3].Value<string>("old"));
        True(jog.Value<string>("diff")!.Contains("+\t    \"DB9900_GLOBAL\".BASIC.xJogMode := TRUE;"), "The diff shows the change.");
        var change = (JObject)jog["change"]!;
        Check.Equal("source_upsert", change.Value<string>("kind"));
        Check.Equal("SCL", change["payload"]!.Value<string>("language"));
        Check.Equal("C:/artifacts/exports/FC_Jog.scl", change["payload"]!.Value<string>("sourceRef"));
        Check.Equal("FC_Jog", change["payload"]!["expectedBlockNames"]![0]!.Value<string>());
        Check.Equal("STL", blocks["FC_Stl"]["change"]!["payload"]!.Value<string>("language"));
        Check.Equal("      A     \"DB9900_GLOBAL\".BASIC.xJogMode; // \"X\".y", written["FC_Stl"].Split("\r\n")[5]);
        Check.Equal("noApplyRoute", blocks["FC_Lad"].Value<string>("status"));
        Check.Equal("\"DB9900_GLOBAL\".BASIC.xJogMode", blocks["FC_Lad"]["occurrences"]![0]!.Value<string>("replacement"));
        Check.Equal(2, ((JArray)plan["changes"]!).Count);
        Check.Equal(3, entries["\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode"].Value<int>("rewritten"));
        Check.Equal(1, entries["\"DB9900_GLOBAL\".BASIC.Formatwheel.xJogMode"].Value<int>("graphicalOccurrences"));
        // A renamed path that changes quoting keeps the source lexically identical outside the edit.
        var quoted = new PlcReferenceEvidence { PlcPath = "/plc", Model = Model() };
        quoted.Blocks.Add(new PlcReferenceEvidence.Block { Name = "FC_Q", Path = "/q", Kind = "FC", Language = "SCL",
            Source = "FUNCTION \"FC_Q\" : Void\nBEGIN\n\"DB_B\".\"Old one\" := \"DB_B\".\"Old one\"; // \"DB_B\".\"Old one\"\nEND_FUNCTION\n" });
        var quotedPlan = PlcTagReferenceRules.RenamePlan(quoted, new JObject { ["\"DB_B\".\"Old one\""] = "\"DB_B\".Ready" }, Write);
        Check.Equal("\"DB_B\".Ready := \"DB_B\".Ready; // \"DB_B\".\"Old one\"", written["FC_Q"].Split('\n')[2]);
        Check.Equal("planned", quotedPlan["blocks"]![0]!.Value<string>("status"));
        // A source whose block declaration would not match is refused, not planned.
        var wrong = new PlcReferenceEvidence { PlcPath = "/plc", Model = Model() };
        wrong.Blocks.Add(new PlcReferenceEvidence.Block { Name = "FC_Other", Path = "/o", Kind = "FC", Language = "SCL",
            Source = "FUNCTION \"FC_Q\" : Void\nBEGIN\n\"DB_B\".Gone := TRUE;\nEND_FUNCTION\n" });
        var wrongPlan = PlcTagReferenceRules.RenamePlan(wrong, new JObject { ["\"DB_B\".Gone"] = "\"DB_B\".Ready" }, Write);
        Check.Equal("refused", wrongPlan["blocks"]![0]!.Value<string>("status"));
        Check.Equal(0, ((JArray)wrongPlan["changes"]!).Count);
        Check.Equal(0, wrongPlan["summary"]!.Value<int>("occurrencesRewritten"));
        try { PlcTagReferenceRules.RenamePlan(Evidence(), new JObject(), Write); throw new InvalidOperationException("An empty map must be refused."); }
        catch (ArgumentException) { }
        return Task.CompletedTask;
    }
}
