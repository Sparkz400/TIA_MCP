using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Model;

static class ClassicTagReferenceTests
{
    static void Assert(bool value, string message = "Tag reference assertion failed.") { if (!value) throw new Exception(message); }
    static void Reject(Action action) { try { action(); } catch (ArgumentException) { return; } throw new Exception("Expected refusal."); }

    const string Hmi = "/devices/HMI/hmi/HMI_RT";

    // A native-shaped tag table: a plain tag, a structure tag with nested members, an array member and a quoted-root DB tag.
    static XDocument Tags() => XDocument.Parse("<Document><Hmi.Tag.TagTable><ObjectList>"
        + "<Hmi.Tag.Tag><AttributeList><Name>Plain</Name></AttributeList></Hmi.Tag.Tag>"
        + "<Hmi.Tag.Tag><AttributeList><Name>Renamed</Name></AttributeList></Hmi.Tag.Tag>"
        + "<Hmi.Tag.Tag><AttributeList><Name>db0900_Global_HMI_InstDB_HMI</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>HMI_Status</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>IO</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>InputsPLC_400</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagArrayMember><AttributeList><Name>[6]</Name></AttributeList></Hmi.Tag.TagArrayMember>"
        + "</ObjectList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.TagStructureMember>"
        + "</ObjectList></Hmi.Tag.Tag>"
        + "<Hmi.Tag.Tag><AttributeList><Name>db3100_ProductInfeed_InstDB.HMI</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>Status</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>x</Name></AttributeList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.TagStructureMember>"
        + "</ObjectList></Hmi.Tag.Tag>"
        + "<Hmi.Tag.Tag><AttributeList><Name>Area</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>03_MaFuDrives</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>Speed</Name></AttributeList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.TagStructureMember>"
        + "</ObjectList></Hmi.Tag.Tag>"
        + "<Hmi.Tag.Tag><AttributeList><Name>NewRoot</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>Status</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember><AttributeList><Name>Ready</Name></AttributeList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.TagStructureMember>"
        + "</ObjectList></Hmi.Tag.Tag>"
        + "</ObjectList></Hmi.Tag.TagTable></Document>");

    // Exported text with indentation and CRLF lines, as TIA writes it. The faceplate's interface property is named like a
    // broken tag (a port name, never a reference); the IOField and the function-list parameter carry open links.
    static string Screen(string name, string tag, string valueTag, string portName = "db900_HMI_MainInterface_HMI_SlideIn_dId", string root = "Hmi.Screen.Screen") => string.Join("\r\n", new[] {
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>",
        "<Document>",
        "  <Engineering version=\"V21\" />",
        "  <" + root + " ID=\"0\">",
        "    <AttributeList>",
        "      <Name>" + name + "</Name>",
        "      <Width>800</Width>",
        "      <Height>480</Height>",
        "    </AttributeList>",
        "    <ObjectList>",
        "      <Hmi.Screen.ScreenLayer ID=\"1\">",
        "        <ObjectList>",
        "          <Hmi.Screen.FaceplateContainer ID=\"2\">",
        "            <AttributeList>",
        "              <ObjectName>Faceplate_1</ObjectName><Left>10</Left><Top>10</Top><Width>100</Width><Height>40</Height>",
        "            </AttributeList>",
        "            <ObjectList>",
        "              <Hmi.Screen.InterfacePropertySimple ID=\"3\">",
        "                <AttributeList>",
        "                  <Name>" + portName + "</Name>",
        "                </AttributeList>",
        "                <LinkList>",
        "                  <Tag TargetID=\"@OpenLink\">",
        "                    <Name>" + tag + "</Name>",
        "                  </Tag>",
        "                </LinkList>",
        "              </Hmi.Screen.InterfacePropertySimple>",
        "            </ObjectList>",
        "          </Hmi.Screen.FaceplateContainer>",
        "          <Hmi.Screen.IOField ID=\"4\">",
        "            <AttributeList><ObjectName>Field_1</ObjectName><Left>10</Left><Top>60</Top><Width>100</Width><Height>40</Height></AttributeList>",
        "            <LinkList><Tag TargetID=\"@OpenLink\"><Name>" + tag + "</Name></Tag></LinkList>",
        "            <ObjectList>",
        "              <Hmi.Dynamic.VisibilityAnimation ID=\"5\"><LinkList><Tag TargetID=\"@OpenLink\"><Name>Plain</Name></Tag></LinkList></Hmi.Dynamic.VisibilityAnimation>",
        "              <Hmi.Event.Event ID=\"6\"><AttributeList><Name>Press</Name></AttributeList><ObjectList>",
        "                <Hmi.Event.FunctionListEntry ID=\"7\"><AttributeList><Name>SetBit</Name></AttributeList><ObjectList>",
        "                  <Hmi.Event.FunctionListEntryParameter ID=\"8\"><AttributeList><Name>Tag</Name></AttributeList><LinkList><Value TargetID=\"@OpenLink\"><Name>" + valueTag + "</Name></Value></LinkList></Hmi.Event.FunctionListEntryParameter>",
        "                  <Hmi.Event.FunctionListEntryParameter ID=\"9\"><AttributeList><Name>Constant</Name><Value Type=\"System.Int32\">1</Value></AttributeList></Hmi.Event.FunctionListEntryParameter>",
        "                </ObjectList></Hmi.Event.FunctionListEntry>",
        "              </ObjectList></Hmi.Event.Event>",
        "            </ObjectList>",
        "          </Hmi.Screen.IOField>",
        "        </ObjectList>",
        "      </Hmi.Screen.ScreenLayer>",
        "    </ObjectList>",
        "  </" + root + ">",
        "</Document>",
        "" });

    static XDocument Parse(string xml) => HmiPreservationRules.ReadXml(xml);

    public static void Run(Action<string, Action> check)
    {
        var tags = ClassicScreenPreflight.NativeTags(new[] { Tags() });

        check("Resolution needs a capture of every tag table; a narrowed or tagless capture is refused", () => {
            var artifacts = new JArray(new JObject { ["path"] = "C:/a/native-0.xml", ["sha256"] = new string('c', 64) });
            Assert(ClassicTagReferenceRules.CompleteTagArtifacts(new JObject { ["tagCoverage"] = "all tables", ["tagArtifacts"] = artifacts }) != null);
            Assert(ClassicTagReferenceRules.CompleteTagArtifacts(new JObject { ["tagCoverage"] = new JArray("\"Area.HMI\".Belts[0].Ready"), ["tagArtifacts"] = artifacts }) == null);
            Assert(ClassicTagReferenceRules.CompleteTagArtifacts(new JObject { ["tagCoverage"] = "all tables", ["tagArtifacts"] = new JArray() }) == null);
            Assert(ClassicTagReferenceRules.CompleteTagArtifacts(new JObject()) == null && ClassicTagReferenceRules.CompleteTagArtifacts(null) == null);
        });

        check("Open links are LinkList Tag/Value names only; faceplate port names and constants are not references", () => {
            var links = ClassicTagReferenceRules.Links(Parse(Screen("Main", "Missing.Status", "Broken.Value"))).ToList();
            Assert(links.Count == 4, "four open links expected, got " + links.Count);
            Assert(links.All(l => l.Name != "db900_HMI_MainInterface_HMI_SlideIn_dId" && l.Name != "Tag" && l.Name != "Constant"));
            var port = links[0];
            Assert(port.Item == "Faceplate_1" && port.ItemType == "FaceplateContainer" && port.Context == "InterfacePropertySimple:db900_HMI_MainInterface_HMI_SlideIn_dId" && port.LinkKind == "tag");
            Assert(links[1].Item == "Field_1" && links[1].Context == "" && links[2].Context == "VisibilityAnimation");
            Assert(links[3].LinkKind == "value" && links[3].Context == "Event:Press/FunctionListEntry:SetBit/FunctionListEntryParameter:Tag", links[3].Context);
            var local = Parse(Screen("Main", "A", "B").Replace("<Tag TargetID=\"@OpenLink\"><Name>A</Name>", "<Tag TargetID=\"12\"><Name>A</Name>"));
            Assert(ClassicTagReferenceRules.Links(local).Count() == 3, "a local TargetID link is not an open-link name");
        });

        check("Native tag export resolves structure members, array members and quoted roots", () => {
            foreach (string name in new[] { "db0900_Global_HMI_InstDB_HMI.HMI_Status.IO.InputsPLC_400[6]", "\"db3100_ProductInfeed_InstDB.HMI\".Status.x", "\"Plain\"", "Area.03_MaFuDrives.Speed" })
                Assert(tags.Contains(name), name);
            Assert(!tags.Contains("db0900_Global_HMI_InstDB_HMI.HMI_Status.IO.InputsPLC_400[7]") && !tags.Contains("db3100_ProductInfeed_InstDB.HMI.Status.y"));
        });

        check("The report lists unresolved names with locations, counts, reasons and unapplied candidates", () => {
            var documents = new Dictionary<string, XDocument>(StringComparer.Ordinal) {
                [Hmi + "/screens/Main"] = Parse(Screen("Main", "Area.02_MaFuDrives.Speed", "\"db3100_ProductInfeed_InstDB.HMI\".Status.x")),
                [Hmi + "/screens/folders/Sub/screens/Other"] = Parse(Screen("Other", "OldRoot.Status.Ready", "Popup_1")),
                [Hmi + "/screenPopups/Popup_1"] = Parse(Screen("Popup_1", "db0900_Global_HMI_InstDB_HMI.HMI_Status.IO.InputsPLC_400[6]", "UnknownScript", root: "Hmi.Screen.ScreenPopup")),
                [Hmi + "/screenTemplates/Template_1"] = Parse(Screen("Template_1", "Area.02_MaFuDrives.Speed", "Plain", root: "Hmi.Screen.ScreenTemplate")) };
            var result = ClassicTagReferenceRules.Report(documents, Hmi, tags, 1, out var full);
            var summary = full["summary"];
            Assert(summary.Value<int>("references") == 16 && summary.Value<int>("unresolvedReferences") == 7 && summary.Value<int>("distinctUnresolvedNames") == 3, summary.ToString());
            Assert(summary.Value<int>("resolvedValueLinksToScreenObjects") == 1, "a Value link naming a captured pop-up resolves as a screen object");
            Assert(summary["documents"].Value<int>("screen") == 2 && summary["documents"].Value<int>("popup") == 1 && summary["documents"].Value<int>("template") == 1);
            var names = ((JArray)full["unresolved"]).ToDictionary(n => n.Value<string>("name"), n => (JObject)n);
            Assert(!names.ContainsKey("db900_HMI_MainInterface_HMI_SlideIn_dId"));
            var renumbered = names["Area.02_MaFuDrives.Speed"];
            Assert(renumbered.Value<int>("count") == 4 && renumbered.Value<int>("documentCount") == 2 && renumbered.Value<string>("reason") == "UnknownMember");
            Assert(renumbered["candidates"][0].Value<string>("name") == "Area.03_MaFuDrives.Speed" && renumbered["candidates"][0].Value<string>("basis") == "renumberedSibling"
                && renumbered["candidates"][0].Value<string>("confidence") == "high");
            var occurrence = renumbered["occurrences"].First(o => o.Value<string>("documentKind") == "template" && o.Value<string>("item") == "Faceplate_1");
            Assert(occurrence.Value<int>("count") == 1 && occurrence.Value<string>("linkKind") == "tag");
            var moved = names["OldRoot.Status.Ready"];
            Assert(moved.Value<string>("reason") == "UnknownRoot" && moved["candidates"].Single().Value<string>("name") == "NewRoot.Status.Ready"
                && moved["candidates"].Single().Value<string>("confidence") == "medium");
            var script = names["UnknownScript"];
            Assert(script["linkKinds"].Value<int>("value") == 1 && script["note"] != null && ((JArray)script["candidates"]).Count == 0);
            Assert(((JArray)result["unresolved"]).Count == 1 && result.Value<bool>("unresolvedTruncated") && result["unresolved"][0].Value<string>("name") == "Area.02_MaFuDrives.Speed");
            Assert(((JArray)result["documentsWithUnresolved"]).Count == 4);
        });

        check("Candidates keep the broken name's quoting and flag ambiguity", () => {
            var index = new ClassicTagReferenceRules.CandidateIndex(ClassicScreenPreflight.NativeTags(new[] { XDocument.Parse("<Document>"
                + "<Hmi.Tag.Tag><AttributeList><Name>A_01</Name></AttributeList><ObjectList><Hmi.Tag.TagStructureMember><AttributeList><Name>x</Name></AttributeList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.Tag>"
                + "<Hmi.Tag.Tag><AttributeList><Name>A_02</Name></AttributeList><ObjectList><Hmi.Tag.TagStructureMember><AttributeList><Name>x</Name></AttributeList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.Tag>"
                + "</Document>") }));
            var row = new JObject(); index.Suggest("\"A_03\".x", 5, row);
            Assert(row["candidates"].Count() == 2 && row["candidates"].All(c => c.Value<string>("name").StartsWith("\"A_0", StringComparison.Ordinal) && c.Value<string>("confidence") == "ambiguous"), row.ToString());
            row = new JObject(); index.Suggest("A_09_7.y", 5, row);
            Assert(row["candidates"].Count() == 0);
        });

        check("Rename rewrites only open-link Name text, in place, with the export's escaping", () => {
            string source = Screen("Main", "Missing.Status", "Missing.Status", portName: "Missing.Status").Replace("<Name>Plain</Name></Tag>", "<Name>&quot;Old.DB&quot;.Status.x</Name></Tag>");
            var renames = new Dictionary<string, string>(StringComparer.Ordinal) { ["Missing.Status"] = "Renamed", ["\"Old.DB\".Status.x"] = "\"db3100_ProductInfeed_InstDB.HMI\".Status.x" };
            string rewritten = ClassicTagReferenceRules.Rewrite(source, renames, out var counts);
            Assert(counts["Missing.Status"] == 3 && counts["\"Old.DB\".Status.x"] == 1);
            Assert(rewritten.Contains("<Name>Missing.Status</Name>"), "the interface property name keeps its text");
            Assert(rewritten.Contains("<Name>&quot;db3100_ProductInfeed_InstDB.HMI&quot;.Status.x</Name>"));
            var before = source.Split('\n'); var after = rewritten.Split('\n');
            Assert(before.Length == after.Length && Enumerable.Range(0, before.Length).Count(i => before[i] != after[i]) == 4);
            Assert(rewritten.Contains("\r\n") && rewritten.StartsWith("<?xml", StringComparison.Ordinal));
            string unchanged = ClassicTagReferenceRules.Rewrite(source, new Dictionary<string, string> { ["Absent"] = "Plain" }, out var none);
            Assert(unchanged == source && none.Count == 0);
        });

        check("Rename verification refuses any other difference and unrecognized link layouts", () => {
            string source = Screen("Main", "Old", "Old");
            var renames = new Dictionary<string, string>(StringComparer.Ordinal) { ["Old"] = "Plain" };
            string rewritten = ClassicTagReferenceRules.Rewrite(source, renames, out _);
            ClassicTagReferenceRules.Verify(source, rewritten, renames, 3);
            Reject(() => ClassicTagReferenceRules.Verify(source, rewritten, renames, 2));
            Reject(() => ClassicTagReferenceRules.Verify(source, rewritten.Replace("<Left>10</Left><Top>60</Top>", "<Left>11</Left><Top>60</Top>"), renames, 3));
            Reject(() => ClassicTagReferenceRules.Verify(source, rewritten.Replace("<Name>Press</Name>", "<Name>Plain</Name>"), renames, 3));
            Reject(() => ClassicTagReferenceRules.Verify(source, rewritten.Replace("ID=\"4\"", "ID=\"44\""), renames, 3));
            Reject(() => ClassicTagReferenceRules.Verify(source, rewritten.Replace("\r\n          <Hmi.Screen.IOField", "<Hmi.Screen.IOField"), renames, 3));
            Reject(() => ClassicTagReferenceRules.Verify(source, rewritten.Replace("<Name>Plain</Name></Tag></LinkList></Hmi.Dynamic", "<Name>Other</Name></Tag></LinkList></Hmi.Dynamic"), renames, 3));
            Reject(() => ClassicTagReferenceRules.Rewrite(source.Replace("<Tag TargetID=\"@OpenLink\"><Name>Old</Name>", "<Tag Extra=\"1\" TargetID=\"@OpenLink\"><Name>Old</Name>"), renames, out _));
        });

        check("Rename maps are explicit: unknown new names and identities are refused, never partly applied", () => {
            var accepted = ClassicTagReferenceRules.RequireRenames(new JObject { ["A"] = "Plain", ["B"] = "Nowhere.x", ["C"] = "C" }, tags, out var refused);
            Assert(accepted.Count == 1 && accepted["A"] == "Plain");
            Assert(refused.Count == 2 && refused.Any(r => r.Value<string>("reason") == "NewNameNotInNativeTagExport") && refused.Any(r => r.Value<string>("reason") == "SameName"));
            Reject(() => ClassicTagReferenceRules.RequireRenames(new JObject(), tags, out _));
            Reject(() => ClassicTagReferenceRules.RequireRenames(new JObject { ["A"] = 1 }, tags, out _));
            Reject(() => ClassicTagReferenceRules.RequireRenames(new JObject { ["A\n"] = "Plain" }, tags, out _));
        });

        check("Batch sizing uses the JSON-encoded request bytes the Host sends to the worker", () => {
            string xml = Screen("Main", "\"Quoted.DB\".Status", "Ä+`'&<>\\") + "\u0001\uD83D\uDE00";
            string encoded = JsonSerializer.Serialize(new JsonObject { ["xml"] = xml }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            long actual = System.Text.Encoding.UTF8.GetByteCount(encoded) - "{\"xml\":}".Length;
            long estimate = ClassicTagReferenceRules.EncodedJsonStringBytes(xml);
            Assert(estimate >= actual && estimate - actual <= xml.Length / 100 + 16, "estimate " + estimate + " vs encoded " + actual);
            Assert(estimate > System.Text.Encoding.UTF8.GetByteCount(xml) * 3 / 2, "angle brackets and quotes are escaped to six bytes");
            var batches = ClassicTagReferenceRules.Batches(new long[] { 100, 100, 100, 100, 100, 100, 100, 100, 100, 900, 50 }, 8, 1000);
            Assert(batches.Select(b => b.Count).SequenceEqual(new[] { 8, 2, 1 }), string.Join(",", batches.Select(b => b.Count)));
            Assert(ClassicTagReferenceRules.Batches(new long[] { 400, 400, 400 }, 8, 1000).Select(b => b.Count).SequenceEqual(new[] { 2, 1 }));
            Reject(() => ClassicTagReferenceRules.Batches(new long[] { 1001 }, 8, 1000));
            Reject(() => ClassicTagReferenceRules.Batches(new long[] { 1 }, 9, 1000));
            Assert(ClassicTagReferenceRules.RequestByteBudget < 4L * 1024 * 1024);
        });

        check("The rename plan rewrites regular screens into prepared batches and counts what it cannot apply", () => {
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            var documents = new Dictionary<string, XDocument>(StringComparer.Ordinal);
            void Add(string path, string xml) { documents[path] = Parse(xml); if (!path.Contains("/screenSlideins/")) sources[path] = xml; }
            for (int i = 1; i <= 3; i++) Add(Hmi + "/screens/S" + i, Screen("S" + i, i == 3 ? "Plain" : "Area.02_MaFuDrives.Speed", "Area.02_MaFuDrives.Speed"));
            Add(Hmi + "/screenTemplates/T", Screen("T", "Area.02_MaFuDrives.Speed", "Plain", root: "Hmi.Screen.ScreenTemplate"));
            Add(Hmi + "/screenSlideins/Top", Screen("Top", "Area.02_MaFuDrives.Speed", "Plain", root: "Hmi.Screen.ScreenSlidein"));
            var identity = new JObject { ["schemaVersion"] = 2, ["family"] = "classic", ["projectCopyId"] = "copy", ["sessionGeneration"] = "session",
                ["hmiPath"] = Hmi, ["objectPath"] = Hmi, ["kind"] = "hmiDevice", ["name"] = "HMI_RT" };
            var written = new Dictionary<string, string>(StringComparer.Ordinal);
            var renames = new JObject { ["Area.02_MaFuDrives.Speed"] = "Area.03_MaFuDrives.Speed", ["Absent"] = "Plain", ["Bad"] = "Nowhere" };
            var plan = ClassicTagReferenceRules.RenamePlan(sources, documents, Hmi, tags, renames, identity, new string('a', 64), 2, 1_000_000,
                (path, xml) => { written[path] = xml; return new JObject { ["path"] = "C:/artifacts/" + written.Count + ".xml", ["sha256"] = new string('b', 64), ["bytes"] = xml.Length }; });
            Assert(plan["renames"].Value<int>("accepted") == 2 && plan["renames"]["notFound"].Single().Value<string>() == "Absent" && ((JArray)plan["renames"]["refused"]).Count == 1);
            var rows = ((JArray)plan["documents"]).ToDictionary(r => r.Value<string>("path"), r => (JObject)r);
            // Templates and pop-ups are in the capture scope (policy v2) and are rewritten; a slide-in has no import route.
            Assert(rows.Count == 5 && rows[Hmi + "/screens/S1"].Value<int>("replacementCount") == 3 && rows[Hmi + "/screens/S3"].Value<int>("replacementCount") == 1);
            Assert(rows[Hmi + "/screenTemplates/T"].Value<string>("status") == "rewritten" && rows[Hmi + "/screenSlideins/Top"].Value<string>("status") == "noApplyRoute"
                && plan["remainingOccurrences"].Value<int>("Area.02_MaFuDrives.Speed") == 2);
            Assert(plan.Value<int>("replacementCount") == 9 && written.Count == 4 && written.Values.All(x => !x.Contains("02_MaFuDrives")));
            var batches = (JArray)plan["batches"];
            Assert(batches.Count == 2 && batches[0].Value<bool>("ready") && !batches[1].Value<bool>("ready"));
            var payload = (JObject)batches[0]["payload"];
            Assert(payload.Value<string>("operation") == "classic_xml_import" && payload.Value<string>("expectedContentHash") == new string('a', 64));
            // Ordinal path order puts the template first: /screenTemplates/ sorts before /screens/.
            Assert(payload["target"].Value<string>("objectPath") == Hmi + "/screenTemplates/T" && payload["target"].Value<string>("kind") == "hmiScreen" && payload["target"].Value<string>("name") == "T");
            Assert(((JArray)payload["additionalScreens"]).Single()["target"].Value<string>("objectPath") == Hmi + "/screens/S1" && payload["xml"] == null);
            Assert(identity.Value<string>("objectPath") == Hmi, "the capture identity stays untouched");
            // The payload shape passes the batch rules once the Host has inlined the artifacts.
            var inlined = (JObject)payload.DeepClone(); inlined.Remove("xmlArtifact"); inlined["xml"] = written[Hmi + "/screenTemplates/T"];
            foreach (JObject member in inlined["additionalScreens"]) { member.Remove("xmlArtifact"); member["xml"] = written[member["target"].Value<string>("objectPath")]; }
            Assert(ClassicScreenBatchRules.Members(inlined).Length == 2);
            HmiEngineeringRules.RequireRequest(inlined);
            HmiEngineeringRules.RequireKind("hmi_classic_screen_edit", inlined);
            var selected = ClassicTagReferenceRules.RenamePlan(sources, documents, Hmi, tags, renames, identity, new string('a', 64), 8, 1_000_000,
                (path, xml) => new JObject { ["path"] = path }, new HashSet<string> { Hmi + "/screens/S2" });
            Assert(((JArray)selected["batches"]).Single()["screens"].Single().Value<string>() == Hmi + "/screens/S2"
                && ((JArray)selected["documents"]).Count(r => r.Value<string>("status") == "notSelected") == 3);
            var tooLarge = ClassicTagReferenceRules.RenamePlan(sources, documents, Hmi, tags, renames, identity, new string('a', 64), 8, 1000, (path, xml) => new JObject());
            Assert(((JArray)tooLarge["batches"]).Count == 0 && ((JArray)tooLarge["documents"]).Count(r => r.Value<string>("status") == "refused") == 4);
        });

        check("A rewritten screen that fails the screen preflight is refused, not batched", () => {
            string broken = Screen("S1", "Old", "Old").Replace("<Left>10</Left><Top>60</Top>", "<Left>900</Left><Top>60</Top>");
            var sources = new Dictionary<string, string> { [Hmi + "/screens/S1"] = broken };
            // The native original is in bounds; only the rewritten candidate moves an item out, which the preflight refuses
            // (an item that keeps its original geometry is exempt since 30 November 2026).
            var documents = new Dictionary<string, XDocument> { [Hmi + "/screens/S1"] = Parse(Screen("S1", "Old", "Old")) };
            var plan = ClassicTagReferenceRules.RenamePlan(sources, documents, Hmi, tags, new JObject { ["Old"] = "Plain" }, new JObject(), new string('a', 64), 8, 1_000_000, (p, x) => new JObject());
            Assert(((JArray)plan["batches"]).Count == 0 && plan["documents"][0].Value<string>("status") == "refused" && plan["documents"][0].Value<string>("reason").Contains("outside"));
        });
    }
}
