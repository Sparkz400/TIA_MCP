using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Model;

// hmi_classic_import operation classic_tag_add, the Length check of hand-built tag tables, the Classic readback normalization and
// the in-place recovery comparisons of tag-table imports.
static class ClassicTagAddTests
{
    static JObject Request() => new JObject
    {
        ["schemaVersion"] = 1, ["operation"] = "classic_tag_add", ["expectedContentHash"] = new string('a', 64),
        ["name"] = "Axis2_Status", ["plcTag"] = "Axis2_DB.Status", ["connection"] = "HMI_Connection_1", ["acquisitionCycle"] = "1 s",
        ["target"] = new JObject { ["family"] = "classic", ["projectCopyId"] = "c", ["sessionGeneration"] = "g", ["hmiPath"] = "/devices/HMI/hmi/RT", ["objectPath"] = "/devices/HMI/hmi/RT/tagTables/Axes", ["kind"] = "hmiTagTable" }
    };

    static string Accessible(bool value) => "<AttributeList><BooleanAttribute Name=\"ExternalAccessible\" SystemDefined=\"true\">" + (value ? "true" : "false") + "</BooleanAttribute></AttributeList>";

    // An instance DB export shaped as V21 writes it: the UDT member expanded inline below Sections/Section Name="None".
    internal static XDocument Block(bool readyAccessible = true, bool statusAccessible = true) => XDocument.Parse(
        "<Document><SW.Blocks.InstanceDB ID=\"0\"><AttributeList><Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\">"
        + "<Section Name=\"Input\"><Member Name=\"Enable\" Datatype=\"Bool\">" + Accessible(true) + "</Member></Section>"
        + "<Section Name=\"Static\"><Member Name=\"Status\" Datatype=\"&quot;Servo_Status&quot;\">" + Accessible(statusAccessible) + "<Sections><Section Name=\"None\">"
        + "<Member Name=\"Ready\" Datatype=\"Bool\">" + Accessible(readyAccessible) + "</Member>"
        + "<Member Name=\"Position\" Datatype=\"Real\">" + Accessible(true) + "</Member>"
        + "<Member Name=\"Codes\" Datatype=\"Array[0..3] of Int\">" + Accessible(true) + "</Member>"
        + "<Member Name=\"Drive\" Datatype=\"Struct\">" + Accessible(true) + "<Member Name=\"Torque\" Datatype=\"Real\">" + Accessible(true) + "</Member></Member>"
        + "</Section></Sections></Member>"
        + "<Member Name=\"Name\" Datatype=\"String[20]\">" + Accessible(true) + "</Member>"
        + "<Member Name=\"Axes\" Datatype=\"Array[1..2] of &quot;Servo_Status&quot;\">" + Accessible(true) + "</Member>"
        + "</Section></Sections></Interface><Name>Axis2_DB</Name></AttributeList></SW.Blocks.InstanceDB></Document>");

    static string Member(string name, string inner = "") => "<Hmi.Tag.TagStructureMember ID=\"0\" CompositionName=\"Members\"><AttributeList><Name>" + name + "</Name></AttributeList>"
        + (inner.Length > 0 ? "<ObjectList>" + inner + "</ObjectList>" : "") + "</Hmi.Tag.TagStructureMember>";
    static string Array(string name, params string[] elements) => "<Hmi.Tag.TagArrayMember ID=\"0\" CompositionName=\"Members\"><AttributeList><Name>" + name + "</Name></AttributeList><ObjectList>"
        + string.Concat(elements.Select(e => Member(e))) + "</ObjectList></Hmi.Tag.TagArrayMember>";
    static string Text(string composition, string text) => "<MultilingualText ID=\"0\" CompositionName=\"" + composition + "\"><ObjectList>"
        + string.Concat(new[] { "de-DE", "en-US", "nl-NL" }.Select(c => "<MultilingualTextItem ID=\"0\" CompositionName=\"Items\"><AttributeList><Culture>" + c + "</Culture><Text>" + text + "</Text></AttributeList></MultilingualTextItem>"))
        + "</ObjectList></MultilingualText>";

    internal static string Tag(string name, string plcTag, string length = "80", string type = "Servo_Status", string extra = "", string members = null, string access = "Symbolic") =>
        "<Hmi.Tag.Tag ID=\"0\" CompositionName=\"Tags\"><AttributeList><AcquisitionTriggerMode>Visible</AcquisitionTriggerMode><AddressAccessMode>" + access + "</AddressAccessMode><Coding>Binary</Coding>"
        + (length == null ? "" : "<Length>" + length + "</Length>") + "<LinearScaling>false</LinearScaling><LogicalAddress /><Name>" + name + "</Name></AttributeList><LinkList>"
        + "<AcquisitionCycle TargetID=\"@OpenLink\"><Name>100 ms</Name></AcquisitionCycle><Connection TargetID=\"@OpenLink\"><Name>HMI_Connection_1</Name></Connection>"
        + "<ControllerTag TargetID=\"@OpenLink\"><Name>" + plcTag + "</Name></ControllerTag><DataType TargetID=\"@OpenLink\"><Name>" + type + "</Name></DataType>"
        + "<HmiDataType TargetID=\"@OpenLink\"><Name>" + type + "</Name></HmiDataType></LinkList><ObjectList>" + extra
        + (members ?? Member("Ready") + Member("Position") + Array("Codes", "[0]", "[1]", "[2]", "[3]") + Member("Drive", Member("Torque")))
        + "</ObjectList></Hmi.Tag.Tag>";

    internal static string Table(params string[] tags)
    {
        int id = 0;
        return System.Text.RegularExpressions.Regex.Replace("<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><Hmi.Tag.TagTable ID=\"0\"><AttributeList><Name>Axes</Name></AttributeList><ObjectList>"
            + string.Concat(tags) + "</ObjectList></Hmi.Tag.TagTable></Document>", "ID=\"0\"", _ => "ID=\"" + (id++).ToString("X") + "\"");
    }

    static XElement Root(string xml) => HmiPreservationRules.ClassicImportRoot(HmiPreservationRules.ReadXml(xml));
    static IEnumerable<XElement> Tags(string xml) => HmiPreservationRules.ReadXml(xml).Descendants("Hmi.Tag.Tag");

    // Equal as the worker's readback compares (ClassicReadbackForms, then EngineeringSources.RequireNativePreservation renumbers IDs).
    static bool ReadbackEqual(string expected, string actual)
    {
        var forms = HmiPreservationRules.ClassicReadbackForms(HmiPreservationRules.ReadXml(expected), HmiPreservationRules.ReadXml(actual));
        foreach (var form in forms) form.Descendants().Attributes("ID").Remove();
        return XNode.DeepEquals(forms[0].Root, forms[1].Root);
    }

    internal static void Run(Action<string, Action> check)
    {
        void Assert(bool value, string label) { if (!value) throw new Exception(label); }
        void Refuse(Action action, string fragment, string label)
        {
            try { action(); }
            catch (ArgumentException error) { if (fragment == null || error.Message.Contains(fragment)) return; throw new Exception(label + ": unexpected message " + error.Message); }
            throw new Exception("Expected a refusal: " + label);
        }

        check("classic_tag_add takes name, plcTag, connection and acquisitionCycle of a Classic tag table, never xml, Length or members", () => {
            HmiEngineeringRules.RequireRequest(Request());
            foreach (string field in new[] { "name", "plcTag", "connection", "acquisitionCycle" })
            {
                var missing = Request(); missing.Remove(field);
                Refuse(() => HmiEngineeringRules.RequireRequest(missing), null, "without " + field);
            }
            var xml = Request(); xml["xml"] = Table();
            Refuse(() => HmiEngineeringRules.RequireRequest(xml), "xml is not applicable", "an xml document");
            var typed = Request(); typed["dataType"] = "Servo_Status";
            Refuse(() => HmiEngineeringRules.RequireRequest(typed), null, "a caller data type");
            var unified = Request(); unified["target"]["family"] = "unified";
            Refuse(() => HmiEngineeringRules.RequireRequest(unified), null, "a Unified target");
            var screen = Request(); screen["target"]["kind"] = "hmiScreen";
            Refuse(() => HmiEngineeringRules.RequireRequest(screen), null, "a screen as target");
            var padded = Request(); padded["name"] = " Axis2";
            Refuse(() => HmiEngineeringRules.RequireRequest(padded), "surrounding spaces", "a padded name");
            var cycleElsewhere = new JObject { ["schemaVersion"] = 1, ["operation"] = "classic_xml_import", ["expectedContentHash"] = new string('a', 64), ["xml"] = Table(), ["acquisitionCycle"] = "1 s", ["target"] = Request()["target"].DeepClone() };
            Refuse(() => HmiEngineeringRules.RequireRequest(cycleElsewhere), "acquisitionCycle is not applicable", "acquisitionCycle on classic_xml_import");
            HmiEngineeringRules.RequireKind("hmi_classic_import", Request());
            Assert(HmiEngineeringRules.RequiredGates("classic_tag_add").Values<string>().Contains("plcMemberHmiAccessible"), "gates");
        });
        check("plcTag is a data block member path; a quoted block and one index per segment are accepted", () => {
            var path = ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status.Ready");
            Assert(path.Block == "Axis2_DB" && path.Members.SequenceEqual(new[] { "Status", "Ready" }), "plain");
            path = ClassicTagAddRules.ParsePlcTag("\"Axis.DB\".Axes[1].Ready");
            Assert(path.Block == "Axis.DB" && path.Members.SequenceEqual(new[] { "Axes[1]", "Ready" }), "quoted with index");
            Refuse(() => ClassicTagAddRules.ParsePlcTag("Motor_On"), "data block member", "a PLC tag-table tag");
            Refuse(() => ClassicTagAddRules.ParsePlcTag("DB.a..b"), null, "an empty segment");
            Refuse(() => ClassicTagAddRules.ParsePlcTag("DB.a[x]"), null, "a symbolic index");
            Refuse(() => ClassicTagAddRules.ParsePlcTag("DB.\"a\""), null, "a quoted member");
        });
        check("The PLC member's data type, member names and HMI access come from the data block export", () => {
            var member = ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status"));
            Assert(member.DataType == "\"Servo_Status\"" && member.HmiDataType == "Servo_Status" && member.NotAccessible.Count == 0, "UDT member");
            Assert(member.Members.SetEquals(new[] { "Ready", "Position", "Codes", "Drive", "Drive.Torque" }), "member names, arrays not descended: " + string.Join(",", member.Members));
            var leaf = ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status.Position"));
            Assert(leaf.HmiDataType == "Real" && leaf.Members.Count == 0, "elementary member");
            var element = ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Axes[2]"));
            Assert(element.HmiDataType == "Servo_Status", "array element type");
            var hidden = ClassicTagAddRules.ResolveMember(Block(readyAccessible: false), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status"));
            Assert(hidden.NotAccessible.SequenceEqual(new[] { "Status.Ready" }), "a UDT member not accessible from HMI: " + string.Join(",", hidden.NotAccessible));
            var parent = ClassicTagAddRules.ResolveMember(Block(statusAccessible: false), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status.Position"));
            Assert(parent.NotAccessible.SequenceEqual(new[] { "Status" }), "an inaccessible ancestor: " + string.Join(",", parent.NotAccessible));
            Refuse(() => ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status.Missing")), "has no member Status.Missing", "unknown member");
            Refuse(() => ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Name")), "strings", "a string member");
            Refuse(() => ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status.Codes")), "arrays", "a whole array");
            Refuse(() => ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status.Drive")), "anonymous structs", "an anonymous struct");
            Refuse(() => ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status[1]")), "no array", "an index on a non-array");
        });
        check("The reference tag must match the data type and the PLC member names and be symbolic", () => {
            var member = ClassicTagAddRules.ResolveMember(Block(), ClassicTagAddRules.ParsePlcTag("Axis2_DB.Status"));
            string stale = Tag("Old_Status", "Old_DB.Status", members: Member("Ready") + Member("Position"));
            string absolute = Tag("Abs_Status", "Abs_DB.Status", access: "Absolute");
            string good = Tag("Axis1_Status", "Axis1_DB.Status");
            var found = ClassicTagAddRules.FindReference(Tags(Table(Tag("Other", "X.Y", type: "Other_Type"), stale, absolute, good)), member, out int skipped);
            Assert(ClassicTagAddRules.TextOf(found, "Name") == "Axis1_Status" && skipped == 2, "first usable tag, two skipped: " + skipped);
            Assert(ClassicTagAddRules.FindReference(Tags(Table(stale)), member, out _) == null, "none");
        });
        check("The composed table is the before-export plus a clone with the requested name and links, unique IDs and no copied texts", () => {
            string before = Table(Tag("Axis1_Status", "Axis1_DB.Status", extra: Text("Comment", "Axis 1 status") + "<Hmi.Logging.LoggingTag ID=\"0\" CompositionName=\"LoggingTags\" />"), Tag("Speed", "Axis1_DB.Speed", "4", "Real", members: ""));
            var reference = Tags(before).First();
            var document = ClassicTagAddRules.Compose(HmiPreservationRules.ReadXml(before), reference, "Axis2_Status", "Axis2_DB.Status", "HMI_Connection_1", "1 s", out var notCopied);
            var tags = document.Descendants("Hmi.Tag.Tag").ToArray();
            Assert(tags.Length == 3 && ClassicTagAddRules.TextOf(tags[2], "Name") == "Axis2_Status", "appended after the last tag");
            Assert(XNode.DeepEquals(tags[0], Tags(before).First()) && XNode.DeepEquals(tags[1], Tags(before).Last()), "existing tags untouched");
            Assert(ClassicTagAddRules.Link(tags[2], "ControllerTag") == "Axis2_DB.Status" && ClassicTagAddRules.Link(tags[2], "AcquisitionCycle") == "1 s"
                && ClassicTagAddRules.Link(tags[2], "Connection") == "HMI_Connection_1" && ClassicTagAddRules.Link(tags[2], "DataType") == "Servo_Status" && ClassicTagAddRules.TextOf(tags[2], "Length") == "80", "links and Length");
            Assert(!tags[2].Descendants("MultilingualText").Any() && !tags[2].Descendants("Hmi.Logging.LoggingTag").Any() && notCopied.Contains("MultilingualText Comment") && notCopied.Contains("Hmi.Logging.LoggingTag LoggingTags"), "texts and other objects left out: " + string.Join(",", notCopied));
            Assert(ClassicTagAddRules.TagMembers(tags[2]).SetEquals(ClassicTagAddRules.TagMembers(reference)), "member tree kept");
            var ids = document.Descendants().Attributes("ID").Select(a => a.Value).ToArray();
            Assert(ids.Distinct().Count() == ids.Length, "unique IDs");
            Assert(ClassicTagAddRules.LengthRefusal(HmiPreservationRules.ClassicImportRoot(document), Root(before), Tags(before)) == null, "the clone's Length is proven");
            // A reference without an AcquisitionCycle link gets one, in the export's alphabetical order.
            var bare = XElement.Parse(Tag("Axis1_Status", "Axis1_DB.Status")); bare.Element("LinkList").Element("AcquisitionCycle").Remove();
            var added = ClassicTagAddRules.Compose(HmiPreservationRules.ReadXml(before), bare, "Axis3_Status", "Axis3_DB.Status", "HMI_Connection_1", "1 s", out _).Descendants("Hmi.Tag.Tag").Last();
            Assert(added.Element("LinkList").Elements().First().Name.LocalName == "AcquisitionCycle", "inserted link order");
        });
        check("A Length no captured tag of the same data type proves refuses before the import; unchanged tags and strings are not checked", () => {
            string reference = Tag("Axis1_Status", "Axis1_DB.Status");
            string before = Table(reference);
            Assert(ClassicTagAddRules.LengthRefusal(Root(Table(reference, Tag("Axis2_Status", "Axis2_DB.Status"))), Root(before), Tags(before)) == null, "proven by a captured tag");
            string wrong = ClassicTagAddRules.LengthRefusal(Root(Table(reference, Tag("Axis2_Status", "Axis2_DB.Status", "84"))), Root(before), Tags(before));
            Assert(wrong != null && wrong.Contains("Length 84 differs") && wrong.Contains("80 in Axis1_Status"), "the field's wrong Length: " + wrong);
            string unproven = ClassicTagAddRules.LengthRefusal(Root(Table(Tag("New", "N_DB.V", "12", "New_Type"))), null, Enumerable.Empty<XElement>());
            Assert(unproven != null && unproven.Contains("omit Length"), "no reference: " + unproven);
            Assert(ClassicTagAddRules.LengthRefusal(Root(Table(Tag("New", "N_DB.V", null, "New_Type"))), null, Enumerable.Empty<XElement>()) == null, "an omitted Length");
            Assert(ClassicTagAddRules.LengthRefusal(Root(Table(Tag("Text", "N_DB.Name", "22", "String", members: ""))), null, Enumerable.Empty<XElement>()) == null, "a string");
            string odd = Table(Tag("Axis1_Status", "Axis1_DB.Status", "84"));
            Assert(ClassicTagAddRules.LengthRefusal(Root(odd), Root(odd), Enumerable.Empty<XElement>()) == null, "an unchanged existing tag");
        });
        check("The Classic readback treats TIA's empty texts as absent and a Length the document omitted as derived", () => {
            string supplied = Table(Tag("Axis2_Status", "Axis2_DB.Status"));
            string exported = Table(Tag("Axis2_Status", "Axis2_DB.Status", extra: Text("TagValue", "")));
            Assert(ReadbackEqual(supplied, exported), "the empty TagValue (field, 15 December 2026)");
            string scalar = Table(Tag("Speed", "Axis1_DB.Speed", "4", "Real", members: ""));
            string scalarExported = Table(Tag("Speed", "Axis1_DB.Speed", "4", "Real", extra: Text("TagValue", "<body><p></p></body>"), members: ""));
            Assert(ReadbackEqual(scalar, scalarExported), "a scalar tag whose only object is the empty text");
            Assert(!ReadbackEqual(supplied, Table(Tag("Axis2_Status", "Axis2_DB.Status", extra: Text("Comment", "x")))), "a text with content still differs");
            Assert(ReadbackEqual(Table(Tag("Axis2_Status", "Axis2_DB.Status", null)), exported), "a TIA-derived Length");
            Assert(!ReadbackEqual(supplied, Table(Tag("Axis2_Status", "Axis2_DB.Status", "84"))), "a different Length still differs");
            Assert(!ReadbackEqual(supplied, Table(Tag("Axis2_Status", "Axis2_DB.Status", members: Member("Ready")))), "a different member tree still differs");
            string Internal(string length) => Table(Tag("Counter", "x", length, "Int", members: "").Replace("<ControllerTag TargetID=\"@OpenLink\"><Name>x</Name></ControllerTag>", ""));
            Assert(!ReadbackEqual(Internal(null), Internal("2")), "an internal tag's Length is not TIA-derived");
            string Screen(string objects) => "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><Hmi.Screen.Screen ID=\"0\"><AttributeList><Name>Main</Name></AttributeList><ObjectList>" + objects + "</ObjectList></Hmi.Screen.Screen></Document>";
            Assert(!ReadbackEqual(Screen(""), Screen(Text("Comment", ""))), "screen readback stays strict");
        });
        check("In-place recovery: unchanged captures end not_applied; only the target table or the created table may differ", () => {
            var before = new Dictionary<string, string> { ["/t/A"] = "1", ["/t/B"] = "2" };
            Assert(ClassicTagTableRecoveryRules.Unchanged(before, new Dictionary<string, string>(before)), "equal");
            var targetChanged = new Dictionary<string, string> { ["/t/A"] = "9", ["/t/B"] = "2" };
            Assert(!ClassicTagTableRecoveryRules.Unchanged(before, targetChanged), "changed");
            ClassicTagTableRecoveryRules.RequireOnlyTarget(before, targetChanged, "/t/A", null);
            Refuse(() => ClassicTagTableRecoveryRules.RequireOnlyTarget(before, new Dictionary<string, string> { ["/t/A"] = "1", ["/t/B"] = "9" }, "/t/A", null), "unrelated", "another table changed");
            ClassicTagTableRecoveryRules.RequireOnlyTarget(before, new Dictionary<string, string> { ["/t/A"] = "1", ["/t/B"] = "2", ["/t/C"] = "3" }, "/t/A", "/t/C");
            Refuse(() => ClassicTagTableRecoveryRules.RequireOnlyTarget(before, targetChanged, "/t/A", "/t/C"), null, "create changed its anchor");
            Assert(ClassicTagTableRecoveryRules.TagTablePolicy(HmiPreservationRules.ClassicTagTablesOnlyPolicy) && ClassicTagTableRecoveryRules.TagTablePolicy(HmiPreservationRules.ClassicTagTablePolicy)
                && !ClassicTagTableRecoveryRules.TagTablePolicy(null), "only tag-table captures recover in place");
            var manifest = new JObject { ["artifacts"] = new JObject { ["/t/A"] = new JObject { ["contentSha256"] = "1" }, ["/t/B"] = new JObject { ["sha256"] = "2" } } };
            Assert(ClassicTagTableRecoveryRules.Unchanged(before, ClassicTagTableRecoveryRules.Hashes(manifest)), "hashes from a manifest");
        });
    }
}
