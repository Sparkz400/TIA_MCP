using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Tests;

// The safety program review of safety_review (SafetyProgramRules): operands with their access, acknowledgment sources, diagnostic
// outputs that are not passed on, F-I/O verdicts and a drive's PROFIsafe telegram. The F-FBD block is synthetic, hand-written in the
// FlgNet v5 shape of a native export (as SafetyReviewTests); the hardware, tags and DB names are invented. No native evidence.
internal static class SafetyProgramReviewTests
{
    private const string Flg = "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5";

    private static string Network(string id, string parts, string wires) => $"""
        <SW.Blocks.CompileUnit ID="{id}" CompositionName="CompileUnits"><AttributeList><NetworkSource>
        <FlgNet xmlns="{Flg}"><Parts>{parts}</Parts><Wires>{wires}</Wires></FlgNet></NetworkSource><ProgrammingLanguage>F_FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
        """;

    private static string Global(string uid, string name, string? member = null) =>
        $"""<Access Scope="GlobalVariable" UId="{uid}"><Symbol><Component Name="{name}" />{(member == null ? "" : $"<Component Name=\"{member}\" />")}</Symbol></Access>""";
    private static string Local(string uid, string name, string? member = null) =>
        $"""<Access Scope="LocalVariable" UId="{uid}"><Symbol><Component Name="{name}" />{(member == null ? "" : $"<Component Name=\"{member}\" />")}</Symbol></Access>""";
    private static string Instruction(string uid, string name, string instance) =>
        $"""<Part Name="{name}" Version="1.0" UId="{uid}"><Instance Scope="LocalVariable" UId="{uid}9"><Component Name="{instance}" /></Instance></Part>""";
    private static string In(string from, string to, string pin) => $"""<Wire UId="w{from}{to}{pin}"><IdentCon UId="{from}" /><NameCon UId="{to}" Name="{pin}" /></Wire>""";
    private static string Out(string from, string pin, string to) => $"""<Wire UId="w{from}{pin}{to}"><NameCon UId="{from}" Name="{pin}" /><IdentCon UId="{to}" /></Wire>""";

    internal static string MainBlock() => $"""
        <Document><SW.Blocks.FB ID="0"><AttributeList><Interface><Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5">
        <Section Name="Input"><Member Name="AckIn" Datatype="Bool" /></Section>
        <Section Name="Output"><Member Name="Fault" Datatype="Bool" /></Section>
        <Section Name="Static"><Member Name="EStop_Inst" Datatype="ESTOP1" /><Member Name="Fdb_Inst" Datatype="FDBACK" /><Member Name="AckGl_Inst" Datatype="ACK_GL" /></Section>
        <Section Name="Temp"><Member Name="tmpError" Datatype="Bool" /><Member Name="tmpUsed" Datatype="Bool" /></Section></Sections></Interface>
        <Name>F_Main</Name><ProgrammingLanguage>F_FBD</ProgrammingLanguage></AttributeList><ObjectList>
        {Network("1",
            Global("21", "In_EStop") + Global("22", "DataFromStandard", "AckEStop") + Global("23", "Out_MainContactor") + Global("24", "DataFromSafety", "EStopAckReq") + Instruction("25", "ESTOP1", "EStop_Inst"),
            In("21", "25", "E_STOP") + In("22", "25", "ACK") + Out("25", "Q", "23") + Out("25", "ACK_REQ", "24"))}
        {Network("2",
            Global("31", "In_Feedback") + Local("32", "AckIn") + Global("33", "Out_Valve") + Local("34", "tmpError") + Global("36", "Drive_Sto") + Instruction("35", "FDBACK", "Fdb_Inst"),
            In("36", "35", "ON") + In("31", "35", "FDB") + In("32", "35", "ACK") + Out("35", "Q", "33") + Out("35", "ERROR", "34"))}
        {Network("3",
            Global("41", "In_AckButton") + Global("42", "F_Data", "Enable") + """<Part Name="A" UId="43"><TemplateValue Name="Card" Type="Cardinality">2</TemplateValue></Part>""" + Instruction("44", "ACK_GL", "AckGl_Inst"),
            In("41", "43", "in1") + In("42", "43", "in2") + """<Wire UId="w45"><NameCon UId="43" Name="out" /><NameCon UId="44" Name="ACK_GLOB" /></Wire>""")}
        {Network("4",
            Global("51", "In_EStop") + Global("52", "Drive_Sto") + """<Access Scope="GlobalVariable" UId="53"><Address Area="Output" Type="Bool" BitOffset="2728" /></Access>""" +
            """<Part Name="Contact" UId="54" /><Part Name="Coil" UId="55" /><Part Name="Coil" UId="56" />""",
            """<Wire UId="w60"><Powerrail /><NameCon UId="54" Name="in" /></Wire>""" + In("51", "54", "operand") +
            """<Wire UId="w61"><NameCon UId="54" Name="out" /><NameCon UId="55" Name="in" /><NameCon UId="56" Name="in" /></Wire>""" + In("52", "55", "operand") + In("53", "56", "operand"))}
        {Network("5",
            Global("71", "DataFromStandard", "AckAll") + Local("72", "Fault") +
            """<Call UId="73"><CallInfo Name="F_Valve" BlockType="FB"><Instance Scope="GlobalVariable" UId="74"><Component Name="F_Valve_DB" /></Instance><Parameter Name="ackSafetyFaults" Section="Input" Type="Bool" /><Parameter Name="Fault" Section="Output" Type="Bool" /></CallInfo></Call>""",
            In("71", "73", "ackSafetyFaults") + Out("73", "Fault", "72"))}
        </ObjectList></SW.Blocks.FB></Document>
        """;

    private const string Display = "/projects/P/devices/Display/items/Rack/items/Head/items/Control";
    private const string Fdq = "/projects/P/devices/Et200/items/Rack/items/FDQ";
    private const string Fdi = "/projects/P/devices/Et200/items/Rack/items/FDI";
    private const string Drive = "/projects/P/devices/Drive/items/Drive";

    internal static SafetyProgramRules.Context Context()
    {
        var context = new SafetyProgramRules.Context();
        foreach (var (name, address) in new[] { ("In_EStop", "%I10.0"), ("In_Feedback", "%I10.1"), ("In_AckButton", "%I10.2"), ("Out_MainContactor", "%Q300.5"), ("Out_Valve", "%Q340.0"), ("Drive_Sto", "%Q100.0") })
            context.Tags[name] = (address, !name.StartsWith("Out_Main", StringComparison.Ordinal));
        context.Blocks["DataFromStandard"] = "DB"; context.Blocks["DataFromSafety"] = "DB"; context.Blocks["F_Data"] = "F_DB"; context.Blocks["F00010_FDI"] = "F_DB";
        context.FIoDbNames.Add("F00010_FDI");
        SafetyIoRules.Range F(string path, string io, int start, int bytes) { var (user, basis) = SafetyIoRules.FModuleUserData(bytes * 8, "ThreeByteCRC");
            return new SafetyIoRules.Range { Path = path, ModulePath = path, ModuleName = path.Split('/').Last(), Kind = SafetyIoRules.KindFModule, IoType = io, StartByte = start, LengthBits = bytes * 8, UserDataBytes = user, SplitBasis = basis }; }
        context.Ranges = new List<SafetyIoRules.Range>
        {
            new() { Path = Display, Name = "Control", Kind = SafetyIoRules.KindStandard, IoType = "Output", StartByte = 300, LengthBits = 16 },
            F(Fdq, "Output", 340, 5), F(Fdq, "Input", 340, 4), F(Fdi, "Input", 10, 6), F(Fdi, "Output", 10, 4),
            new() { Path = Drive + "/telegram", ModulePath = Drive, ModuleName = "Drive", Kind = SafetyIoRules.KindFDriveTelegram, IoType = "Output", StartByte = 100, LengthBits = 48, TelegramNumber = 30, DriveObject = "Drive_1", UserDataBytes = 2 },
            new() { Path = Drive + "/telegram", ModulePath = Drive, ModuleName = "Drive", Kind = SafetyIoRules.KindFDriveTelegram, IoType = "Input", StartByte = 100, LengthBits = 48, TelegramNumber = 30, DriveObject = "Drive_1", UserDataBytes = 2 },
        };
        return context;
    }

    internal static Task OperandsInstructionsAndAssignmentsAreRead()
    {
        var block = SafetyProgramRules.Analyze(XDocument.Parse(MainBlock()));
        Check.Equal("F_Main", block.Name); Check.Equal("F_FBD", block.Language); Check.Equal(5, block.Networks);
        Check.Equal("Input", block.Interface["AckIn"]); Check.Equal("Temp", block.Interface["tmpError"]);
        string Access(int network, string text) => block.Usages.Single(u => u.Network == network && u.Text == text).Access;
        Check.Equal("read", Access(1, "\"In_EStop\"")); Check.Equal("write", Access(1, "\"Out_MainContactor\""));
        Check.Equal("write", Access(2, "#tmpError")); Check.Equal("read", Access(3, "\"F_Data\".Enable"));
        Check.Equal("read", Access(4, "\"In_EStop\"")); Check.Equal("write", Access(4, "\"Drive_Sto\"")); Check.Equal("write", Access(4, "%Q341.0"));
        Check.Equal("ESTOP1,FDBACK,ACK_GL,F_Valve", string.Join(",", block.Instructions.Select(i => i.Name)));
        Check.Equal("#EStop_Inst", block.Instructions[0].Instance); Check.Equal("\"F_Valve_DB\"", block.Instructions[3].Instance);
        var ackGlob = block.Instructions[2].Inputs["ACK_GLOB"];
        Check.Equal("\"In_AckButton\",\"F_Data\".Enable", string.Join(",", ackGlob.Select(s => s.Text)));
        Check.Equal(true, ackGlob.All(s => s.Via == "logic"));
        Check.Equal(2, block.Assignments.Count);
        Check.Equal("\"In_EStop\"", block.Assignments[0].Sources.Single().Text);
        Check.Equal("%IW10", SafetyProgramRules.Absolute(XElement.Parse("""<Address Area="Input" Type="Word" BitOffset="80" />""")));
        Check.Equal("%QD4", SafetyProgramRules.Absolute(XElement.Parse("""<Address Area="Output" Type="DInt" BitOffset="32" />""")));
        Check.Equal("%M1.3", SafetyProgramRules.Absolute(XElement.Parse("""<Address Area="Memory" Type="Bool" BitOffset="11" />""")));
        Check.Equal(true, SafetyProgramRules.IsAcknowledgmentPin("ackSafetyFaults") && SafetyProgramRules.IsAcknowledgmentPin("ACK_GLOB") && !SafetyProgramRules.IsAcknowledgmentPin("ACK_NEC") && !SafetyProgramRules.IsAcknowledgmentPin("ACK_REQ"));
        return Task.CompletedTask;
    }

    internal static Task AcknowledgmentsAndDiagnosticOutputsAreClassified()
    {
        var block = SafetyProgramRules.Analyze(XDocument.Parse(MainBlock()));
        var context = Context();
        var acks = SafetyProgramRules.Acknowledgments(block, context).Cast<JObject>().ToArray();
        Check.Equal("ESTOP1.ACK:standardData,FDBACK.ACK:blockInput,ACK_GL.ACK_GLOB:safetyData,F_Valve.ackSafetyFaults:standardData",
            string.Join(",", acks.Select(a => a.Value<string>("instruction") + "." + a.Value<string>("pin") + ":" + a.Value<string>("origin"))));
        Check.Equal("fIo,fData", string.Join(",", acks[2]["sources"]!.Select(s => s.Value<string>("class"))));
        Check.Equal("standardData", acks[0]["sources"]![0]!.Value<string>("class"));
        var outputs = SafetyProgramRules.DiagnosticRows(block, context).Cast<JObject>().ToArray();
        Check.Equal("ESTOP1.ACK_REQ:reported,FDBACK.ACK_REQ:unreported,FDBACK.ERROR:unreported",
            string.Join(",", outputs.Select(o => o.Value<string>("instruction") + "." + o.Value<string>("pin") + ":" + o.Value<string>("status"))));
        Check.Equal(true, outputs[2].Value<string>("message")!.Contains("#tmpError", StringComparison.Ordinal));
        Check.Equal(true, outputs[1].Value<string>("message")!.Contains("connected to nothing", StringComparison.Ordinal));
        // The same ERROR passed to the block's own output, or read again through the instance, is not unreported.
        var passed = SafetyProgramRules.Analyze(XDocument.Parse(MainBlock().Replace("""<Component Name="tmpError" />""", """<Component Name="Fault" />""")));
        Check.Equal("reported", SafetyProgramRules.DiagnosticRows(passed, context).Cast<JObject>().Single(o => o.Value<string>("pin") == "ERROR").Value<string>("status"));
        var viaInstance = SafetyProgramRules.Analyze(XDocument.Parse(MainBlock().Replace(Global("71", "DataFromStandard", "AckAll"), Local("71", "Fdb_Inst", "ACK_REQ"))));
        Check.Equal("usedInBlock", SafetyProgramRules.DiagnosticRows(viaInstance, context).Cast<JObject>().Single(o => o.Value<string>("pin") == "ACK_REQ" && o.Value<string>("instruction") == "FDBACK").Value<string>("status"));
        var readLocal = SafetyProgramRules.Analyze(XDocument.Parse(MainBlock().Replace(Global("71", "DataFromStandard", "AckAll"), Local("71", "tmpError"))));
        Check.Equal("usedInBlock", SafetyProgramRules.DiagnosticRows(readLocal, context).Cast<JObject>().Single(o => o.Value<string>("pin") == "ERROR").Value<string>("status"));
        return Task.CompletedTask;
    }

    internal static Task ReviewFindsStandardIoFramesAndUnusedObjects()
    {
        var context = Context();
        var blocks = new List<SafetyProgramRules.ReviewedBlock>
        {
            new() { Name = "F_Main", Path = "/p/blocks/F_Main", Language = "F_FBD", Usage = "runtimeGroup", Document = XDocument.Parse(MainBlock()), Networks = new JArray(new JObject { ["number"] = 1, ["text"] = "ESTOP1 ..." }) },
        };
        var usage = new JObject { ["unusedUserFBlocks"] = new JArray("F_Old") };
        var channels = new JArray(SafetyProgramRules.ChannelParameters(Fdi, "FDI", new JObject { ["Failsafe_FSIL"] = "SIL3" }, Array.Empty<(int, string, string, string, JObject)>()));
        var review = SafetyProgramRules.Review("/projects/P/devices/F/items/Rack/items/CPU/plc/F", new JArray(new JObject { ["name"] = "RTG1", ["mainSafetyBlockName"] = "F_Main" }),
            new JArray(new JObject { ["type"] = "CollectiveOfflineSignature", ["value"] = 1 }), blocks, context, usage, channels, "2026-12-01T00:00:00Z");
        Check.Equal(SafetyProgramRules.Schema, review.Value<string>("schema"));
        var findings = ((JArray)review["findings"]!).Cast<JObject>().ToArray();
        Check.Equal("critical", findings[0].Value<string>("severity"));
        Check.Equal(true, findings.Any(f => f.Value<string>("code") == "FIoOperand.standardModule" && f.Value<string>("tagName") == "Out_MainContactor"));
        Check.Equal(true, findings.Any(f => f.Value<string>("code") == "FIoOperand.fProfisafeFrame" && f.Value<string>("logicalAddress") == "%Q341.0"));
        Check.Equal(2, findings.Count(f => f.Value<string>("code") == "UnreportedOutput"));
        Check.Equal(true, findings.Any(f => f.Value<string>("code") == "UnusedFBlock" && f.Value<string>("block") == "F_Old"));
        Check.Equal(true, findings.Any(f => f.Value<string>("code") == "Acknowledgment.standardData"));
        Check.Equal(false, findings.Any(f => f.Value<string>("code") == "UnusedFIo"));
        var main = ((JArray)review["fBlocks"]!).Cast<JObject>().Single();
        Check.Equal(true, ((JArray)main["fIoOperands"]!).Any(o => o.Value<string>("tagName") == "Out_MainContactor" && o.Value<string>("access") == "write" && o.Value<string>("verdict") == "standardModule"));
        Check.Equal(true, ((JArray)main["fIoOperands"]!).Any(o => o.Value<string>("tagName") == "In_EStop" && o.Value<string>("access") == "read" && o.Value<string>("verdict") == "fUserData"));
        var drive = ((JArray)review["driveTelegrams"]!).Cast<JObject>().Single();
        Check.Equal(30, drive.Value<int>("telegramNumber"));
        Check.Equal("Drive_Sto", drive["operands"]!.Single().Value<string>("tagName"));
        Check.Equal(true, review.Value<bool>("acceptanceRequired"));
        var summary = SafetyProgramRules.Summary(review, 3);
        Check.Equal(3, ((JArray)summary["findings"]!).Count); Check.Equal(true, summary.Value<bool>("findingsTruncated"));
        string text = SafetyProgramRules.Text(review);
        Check.Equal(true, text.Contains("[CRITICAL] FIoOperand.standardModule: Tag Out_MainContactor: %Q300.5", StringComparison.Ordinal));
        Check.Equal(true, text.Contains("ACCEPTANCE:", StringComparison.Ordinal));
        // An unread F-block: named, and no F-I/O reported as unused.
        blocks.Add(new() { Name = "F_Protected", Path = "/p/blocks/F_Protected", Language = "F_FBD", Unread = "know-how protected" });
        var partial = SafetyProgramRules.Review("/p", new JArray(), new JArray(), blocks, context, null, null, "2026-12-01T00:00:00Z");
        Check.Equal(true, ((JArray)partial["findings"]!).Any(f => f.Value<string>("code") == "FBlockNotRead" && f.Value<string>("block") == "F_Protected"));
        Check.Equal(JTokenType.Null, partial["fIoCheck"]!["unusedFIo"]!.Type);
        // Unused F-I/O: an F-DI nobody reads.
        context.Ranges.Add(new SafetyIoRules.Range { Path = "/p/FDI2", ModulePath = "/p/FDI2", ModuleName = "FDI2", Kind = SafetyIoRules.KindFModule, IoType = "Input", StartByte = 20, LengthBits = 48, UserDataBytes = 2 });
        var withUnused = SafetyProgramRules.Review("/p", new JArray(), new JArray(), blocks.Take(1).ToList(), context, null, null, "2026-12-01T00:00:00Z");
        Check.Equal(true, ((JArray)withUnused["findings"]!).Any(f => f.Value<string>("code") == "UnusedFIo" && f.Value<string>("modulePath") == "/p/FDI2"));
        return Task.CompletedTask;
    }

    internal static Task StructuredTagsUnresolvedGlobalsAndUnverifiedAcknowledgments()
    {
        var context = Context();
        context.Tags["Drive_Telegram"] = ("%Q100.0", true);
        context.Tags["Ack_Frame"] = ("%I12.0", false);
        // A member of a structured tag is classified at the tag's start address and flagged; an ACK from the F-DI's frame is unverified I/O, not standard I/O.
        var document = MainBlock().Replace(Global("52", "Drive_Sto"), Global("52", "Drive_Telegram", "S_STW1_Bit0")).Replace(Global("22", "DataFromStandard", "AckEStop"), Global("22", "Ack_Frame"));
        var block = SafetyProgramRules.Analyze(XDocument.Parse(document));
        var operands = SafetyProgramRules.IoOperands(block, context).ToArray();
        Check.Equal("S_STW1_Bit0", operands.Single(o => o.TagName == "Drive_Telegram").Member);
        var check = SafetyIoRules.Check(operands, context.Ranges, Array.Empty<string>());
        var member = ((JArray)check["operands"]!).Cast<JObject>().Single(row => row.Value<string>("tagName") == "Drive_Telegram");
        Check.Equal("fUserData", member.Value<string>("verdict")); Check.Equal("warning", member.Value<string>("severity"));
        Check.Equal(true, member.Value<bool>("memberOffsetUnresolved"));
        var ack = SafetyProgramRules.Acknowledgments(block, context).Cast<JObject>().Single(a => a.Value<string>("instruction") == "ESTOP1");
        Check.Equal("ioUnverified", ack.Value<string>("origin"));
        var review = SafetyProgramRules.Review("/p", new JArray(), new JArray(), new List<SafetyProgramRules.ReviewedBlock> { new() { Name = "F_Main", Document = XDocument.Parse(document) } }, context, null, null, "2026-12-01T00:00:00Z");
        var finding = ((JArray)review["findings"]!).Cast<JObject>().Single(f => f.Value<string>("code") == "Acknowledgment.ioUnverified");
        Check.Equal("warning", finding.Value<string>("severity"));
        // A global operand that is no tag, block or F-I/O DB leaves unused F-I/O undetermined.
        var unresolvedDocument = MainBlock().Replace(Global("71", "DataFromStandard", "AckAll"), Global("71", "Missing_Symbol"));
        var unresolved = SafetyProgramRules.Review("/p", new JArray(), new JArray(), new List<SafetyProgramRules.ReviewedBlock> { new() { Name = "F_Main", Document = XDocument.Parse(unresolvedDocument) } }, context, null, null, "2026-12-01T00:00:00Z");
        Check.Equal(JTokenType.Null, unresolved["fIoCheck"]!["unusedFIo"]!.Type);
        Check.Equal(true, unresolved["fIoCheck"]!.Value<string>("unusedFIoUndetermined")!.Contains("\"Missing_Symbol\"", StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    internal static Task ChannelViewPairsAndUnusedActiveChannels()
    {
        var context = Context();
        // F-DI: sensor evaluation 1 (1oo2) on channels 0, 1, 2, 4, 5, 6 and 0 (1oo1) on 3 and 7, as read natively; F-DQ: channels 0, 3 and 4 active.
        var fdi = SafetyProgramRules.ChannelParameters(Fdi, "FDI", new JObject { ["Failsafe_FDestinationAddress"] = 65534 }, Enumerable.Range(0, 8).Select(n => (n, "Input", "Digital", Fdi + "/channels/" + n,
            new JObject { ["Failsafe_Activated"] = 1, ["Failsafe_SensorEvaluation"] = n == 3 || n == 7 ? 0 : 1, ["Failsafe_DiscrepancyTime"] = 50, ["Failsafe_SensorSupply"] = n })));
        var fdq = SafetyProgramRules.ChannelParameters(Fdq, "FDQ", new JObject(), Enumerable.Range(0, 8).Select(n => (n, "Output", "Digital", Fdq + "/channels/" + n,
            new JObject { ["Failsafe_Activated"] = n == 0 || n == 3 || n == 4 ? "Active" : "Deactivated" })));
        var operands = new[] { "%I10.0", "%I10.1", "%I10.2", "%Q340.0" }.Select(a => new SafetyIoRules.Operand { Block = "F_Main", LogicalAddress = a, Access = "read" });
        var rows = ((JArray)SafetyIoRules.Check(operands, context.Ranges, Array.Empty<string>())["operands"]!).Cast<JObject>().ToArray();
        var view = SafetyProgramRules.ChannelReview(new JArray(fdi, fdq), context.Ranges, rows, true).Cast<JObject>().ToArray();
        Check.Equal("[[0,4],[1,5],[2,6]]", view[0]["pairs1oo2"]!.ToString(Newtonsoft.Json.Formatting.None));
        Check.Equal("[3,7]", view[0]["channels1oo1"]!.ToString(Newtonsoft.Json.Formatting.None));
        Check.Equal("3,7", string.Join(",", view[0]["unusedActiveChannels"]!.Select(c => c.Value<int>("number"))));
        Check.Equal("%I10.4", view[0]["channels"]![4]!.Value<string>("derivedAddress"));
        Check.Equal(true, view[0]["channels"]![4]!.Value<bool>("usedBySafetyProgram"));
        Check.Equal("[1,2,5,6,7]", view[1]["deactivated"]!.ToString(Newtonsoft.Json.Formatting.None));
        Check.Equal("3,4", string.Join(",", view[1]["unusedActiveChannels"]!.Select(c => c.Value<int>("number"))));
        Check.Equal("1oo2", SafetyProgramRules.Evaluation("Value1oo2EvaluationEquivalent")); Check.Equal("1oo1", SafetyProgramRules.Evaluation("Value1oo1Evaluation"));
        Check.Equal(0, ((JArray)SafetyProgramRules.ChannelReview(new JArray(fdq), context.Ranges, rows, false)[0]!["unusedActiveChannels"]!).Count);
        // A module whose channels are always activated (Failsafe_Activated read-only, the editor shows "always activated"):
        // unused active channels are listed for information only, not as findings.
        var fixedFdq = SafetyProgramRules.ChannelParameters(Fdq, "FDQ", new JObject(), Enumerable.Range(0, 8).Select(n => (n, "Output", "Digital", Fdq + "/channels/" + n,
            new JObject { ["Failsafe_Activated"] = "Active", ["Failsafe_Activated@access"] = "Read" })));
        var fixedView = (JObject)SafetyProgramRules.ChannelReview(new JArray(fixedFdq), context.Ranges, rows, true)[0]!;
        Check.Equal(0, ((JArray)fixedView["unusedActiveChannels"]!).Count);
        Check.Equal("1,2,3,4,5,6,7", string.Join(",", fixedView["unusedAlwaysActiveChannels"]!.Select(c => c.Value<int>("number"))));
        Check.Equal(true, fixedView["channels"]![3]!.Value<bool>("activationFixed"));
        var fixedReview = SafetyProgramRules.Review("/p", new JArray(), new JArray(), new List<SafetyProgramRules.ReviewedBlock> { new() { Name = "F_Main", Document = XDocument.Parse(MainBlock()) } }, context, null,
            new JArray(fixedFdq), "2026-12-01T00:00:00Z", new JArray());
        Check.Equal(false, ((JArray)fixedReview["findings"]!).Any(f => f.Value<string>("code") == "UnusedActiveFChannel"));
        // PROFIsafe destination addresses: unique, a duplicate and an unreadable one.
        var unique = SafetyProgramRules.DestinationCheck(new JArray(new JObject { ["path"] = Fdi, ["address"] = 65534 }, new JObject { ["path"] = Fdq, ["address"] = 65533 }, new JObject { ["path"] = Drive, ["address"] = 65530 }));
        Check.Equal(0, ((JArray)unique["duplicates"]!).Count);
        var clash = SafetyProgramRules.DestinationCheck(new JArray(new JObject { ["path"] = Fdi, ["address"] = 65534 }, new JObject { ["path"] = Drive, ["address"] = 65534 }, new JObject { ["path"] = Fdq, ["address"] = null }));
        Check.Equal("65534:" + Fdi + "," + Drive, string.Join(";", clash["duplicates"]!.Select(d => d.Value<long>("address") + ":" + string.Join(",", d["paths"]!.Values<string>()))));
        Check.Equal(Fdq, clash["unreadable"]![0]!.Value<string>());
        var review = SafetyProgramRules.Review("/p", new JArray(), new JArray(), new List<SafetyProgramRules.ReviewedBlock> { new() { Name = "F_Main", Document = XDocument.Parse(MainBlock()) } }, context, null,
            new JArray(fdi, fdq), "2026-12-01T00:00:00Z", new JArray(new JObject { ["path"] = Fdi, ["address"] = 7 }, new JObject { ["path"] = Drive, ["address"] = 7 }));
        var codes = ((JArray)review["findings"]!).Select(f => f.Value<string>("code")).ToArray();
        Check.Equal(true, codes.Contains("ProfisafeAddressDuplicate") && codes.Contains("UnusedActiveFChannel"));
        return Task.CompletedTask;
    }

    internal static Task ChannelParametersGroupPerChannel()
    {
        var module = new JObject { ["Failsafe_FSIL"] = "SIL3", ["Failsafe_ShortCircuitTest_0"] = "Active", ["Failsafe_ShortCircuitTest_4"] = "Deactivated", ["Failsafe_SensorEvaluation"] = "Value1oo2EvaluationEquivalent" };
        var channels = new[] { (0, "Input", "Digital", "/p/FDI/channels/0", new JObject { ["Failsafe_Activated"] = "Active", ["Failsafe_DiscrepancyBehavior"] = "SupplyValue0" }),
            (4, "Input", "Digital", "/p/FDI/channels/4", new JObject { ["Failsafe_Activated"] = "Active" }) };
        var row = SafetyProgramRules.ChannelParameters("/p/FDI", "FDI", module, channels);
        Check.Equal("SIL3", row["moduleAttributes"]!.Value<string>("Failsafe_FSIL"));
        Check.Equal("Value1oo2EvaluationEquivalent", row["moduleAttributes"]!.Value<string>("Failsafe_SensorEvaluation"));
        var rows = ((JArray)row["channels"]!).Cast<JObject>().ToArray();
        Check.Equal("0,4", string.Join(",", rows.Select(r => r.Value<int>("number"))));
        Check.Equal("Active", rows[0]["moduleAttributes"]!.Value<string>("Failsafe_ShortCircuitTest_0"));
        Check.Equal("SupplyValue0", rows[0]["channelAttributes"]!.Value<string>("Failsafe_DiscrepancyBehavior"));
        Check.Equal("Failsafe_Activated,Failsafe_DiscrepancyBehavior,Failsafe_SensorEvaluation,Failsafe_ShortCircuitTest", string.Join(",", row["evaluationAttributesFound"]!.Select(t => (string)t!)));
        return Task.CompletedTask;
    }
}
