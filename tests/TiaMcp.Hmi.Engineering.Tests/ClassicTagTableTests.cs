using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Model;
using TiaMcp.Openness.V21;

// hmi_classic_tag_tables without TIA: request, selection before export, rows from a native-shaped export, the inline bound.
static class ClassicTagTableTests
{
    static void Assert(bool value, string message = "Tag table assertion failed.") { if (!value) throw new Exception(message); }

    static BridgeException Refusal(string code, Action action)
    {
        try { action(); }
        catch (BridgeException error) when (error.Code == code) { return error; }
        throw new Exception("Expected refusal " + code + ".");
    }

    static ClassicTagTableRules.Request Request(object value) => ClassicTagTableRules.ReadRequest(JObject.FromObject(value));

    // Shaped like a V21 Classic RT Advanced export: root tags carry the link and attribute names TIA exports, structure and
    // array members carry a Name only (observed 8 December 2026), an internal tag has no Connection/ControllerTag.
    static XDocument Table(int extraMembers = 0) => XDocument.Parse("<Document><Engineering version=\"V21\" /><DocumentInfo><Created>2026-12-08T09:44:46Z</Created></DocumentInfo>"
        + "<Hmi.Tag.TagTable ID=\"0\"><AttributeList><Name>StationTags</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.Tag ID=\"1\" CompositionName=\"Tags\"><AttributeList><AcquisitionTriggerMode>Visible</AcquisitionTriggerMode><AddressAccessMode>Symbolic</AddressAccessMode>"
        + "<Coding>Binary</Coding><Length>12</Length><LogicalAddress /><Name>Station</Name></AttributeList><LinkList>"
        + "<AcquisitionCycle TargetID=\"@OpenLink\"><Name>1 s</Name></AcquisitionCycle><Connection TargetID=\"@OpenLink\"><Name>HMI_Connection_1</Name></Connection>"
        + "<ControllerTag TargetID=\"@OpenLink\"><Name>HmiDb.Station</Name></ControllerTag><DataType TargetID=\"@OpenLink\"><Name>StationUdt</Name></DataType>"
        + "<HmiDataType TargetID=\"@OpenLink\"><Name>StationUdt</Name></HmiDataType></LinkList><ObjectList>"
        + "<MultilingualText ID=\"2\" CompositionName=\"Comment\"><ObjectList><MultilingualTextItem ID=\"3\" CompositionName=\"Items\"><AttributeList><Culture>en-US</Culture><Text>c</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText>"
        + "<Hmi.Tag.TagStructureMember ID=\"4\" CompositionName=\"Members\"><AttributeList><AcquisitionTriggerMode>Visible</AcquisitionTriggerMode><LogicalAddress /><Name>Ready</Name></AttributeList></Hmi.Tag.TagStructureMember>"
        + "<Hmi.Tag.TagStructureMember ID=\"5\" CompositionName=\"Members\"><AttributeList><Name>Axis</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember ID=\"6\" CompositionName=\"Members\"><AttributeList><Name>Position</Name></AttributeList></Hmi.Tag.TagStructureMember>"
        + "</ObjectList></Hmi.Tag.TagStructureMember>"
        + "<Hmi.Tag.TagStructureMember ID=\"7\" CompositionName=\"Members\"><AttributeList><Name>Slots</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagArrayMember ID=\"8\" CompositionName=\"Members\"><AttributeList><Name>[0]</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.TagStructureMember ID=\"9\" CompositionName=\"Members\"><AttributeList><Name>Busy</Name></AttributeList></Hmi.Tag.TagStructureMember>"
        + "</ObjectList></Hmi.Tag.TagArrayMember></ObjectList></Hmi.Tag.TagStructureMember>"
        + string.Concat(Enumerable.Range(0, extraMembers).Select(i => "<Hmi.Tag.TagStructureMember><AttributeList><Name>Extra" + i + "</Name></AttributeList></Hmi.Tag.TagStructureMember>"))
        + "</ObjectList></Hmi.Tag.Tag>"
        + "<Hmi.Tag.Tag ID=\"10\" CompositionName=\"Tags\"><AttributeList><AcquisitionTriggerMode>Visible</AcquisitionTriggerMode><LogicalAddress /><Name>SharedValue</Name></AttributeList>"
        + "<LinkList><DataType TargetID=\"@OpenLink\"><Name>Int</Name></DataType><HmiDataType TargetID=\"@OpenLink\"><Name>Int</Name></HmiDataType></LinkList></Hmi.Tag.Tag>"
        + "<Hmi.Tag.Tag ID=\"11\" CompositionName=\"Tags\"><AttributeList><Name /></AttributeList></Hmi.Tag.Tag>"
        + "</ObjectList></Hmi.Tag.TagTable></Document>");

    static JArray Rows(XDocument table) { int budget = ClassicTagTableRules.MaxMembersPerCall; return ClassicTagTableRules.Tags(table, ref budget); }

    static JArray Tables(params (string Name, JArray Tags)[] tables) => new JArray(tables.Select(t => new JObject { ["name"] = t.Name,
        ["objectPath"] = "/devices/HMI/hmi/HMI_RT/tagTables/" + t.Name, ["artifact"] = new JObject { ["path"] = "C:\\a\\" + t.Name + ".xml", ["sha256"] = new string('a', 64) }, ["tags"] = t.Tags }));

    public static void Run(Action<string, Action> check)
    {
        check("Tag tables: a request selects by exact names or by prefix, never both or neither, before any TIA access", () => {
            var names = Request(new { tableNames = new[] { "B", "A", "B" } });
            Assert(names.TableNames.SequenceEqual(new[] { "B", "A" }) && names.TablePrefix == null && names.TagNames == null && names.MaxBytes == ClassicTagTableRules.DefaultInlineBytes);
            var prefix = Request(new { tablePrefix = "Station", tagNames = new[] { "Station" }, maxBytes = 4096 });
            Assert(prefix.TablePrefix == "Station" && prefix.TableNames == null && prefix.TagNames.Contains("Station") && prefix.MaxBytes == 4096);
            Refusal("InvalidRequest", () => Request(new { }));
            Refusal("InvalidRequest", () => Request(new { tableNames = new[] { "A" }, tablePrefix = "A" }));
            Refusal("InvalidRequest", () => Request(new { tableNames = Array.Empty<string>() }));
            Refusal("InvalidRequest", () => Request(new { tableNames = new[] { "" } }));
            Refusal("InvalidRequest", () => Request(new { tableNames = Enumerable.Range(0, ClassicTagTableRules.MaxTables + 1).Select(i => "T" + i).ToArray() }));
            Refusal("InvalidRequest", () => Request(new { tablePrefix = "" }));
            Refusal("InvalidRequest", () => Request(new { tableNames = new[] { "A" }, maxBytes = 4095 }));
            Refusal("InvalidRequest", () => Request(new { tableNames = new[] { "A" }, maxBytes = ClassicTagTableRules.MaxInlineBytes + 1 }));
            Refusal("InvalidRequest", () => Request(new { tableNames = new[] { "A" }, tagNames = Array.Empty<string>() }));
            Refusal("InvalidRequest", () => ClassicTagTableRules.ReadRequest(new JObject { ["tableNames"] = new JArray(1) }));
            Assert(Request(new { allTables = true }).AllTables);
            Refusal("InvalidRequest", () => Request(new { allTables = false }));
            Refusal("InvalidRequest", () => Request(new { allTables = true, tablePrefix = "A" }));
        });

        check("Tag tables: unknown names and an empty prefix match refuse with the available names; nothing else is selected", () => {
            var inventory = new[] { "Standard-Variablentabelle", "StationTags", "Alarms", "StationTags_Old" };
            Assert(ClassicTagTableRules.Select(inventory, Request(new { tableNames = new[] { "StationTags", "Alarms" } })).SequenceEqual(new[] { 1, 2 }), "Request order is kept.");
            Assert(ClassicTagTableRules.Select(inventory, Request(new { tablePrefix = "Station" })).SequenceEqual(new[] { 1, 3 }), "A prefix selects in inventory order.");
            var unknown = Refusal("ObjectNotFound", () => ClassicTagTableRules.Select(inventory, Request(new { tableNames = new[] { "StationTags", "stationtags", "Missing" } })));
            Assert(unknown.Message.Contains("stationtags") && unknown.Message.Contains("Missing") && !unknown.Message.Contains("StationTags,"));
            Assert(unknown.Details["unknownTableNames"].Values<string>().SequenceEqual(new[] { "stationtags", "Missing" })
                && unknown.Details["differOnlyInCase"].Values<string>().SequenceEqual(new[] { "StationTags" })
                && unknown.Details.Value<int>("availableTableCount") == 4 && unknown.Details["availableTableNames"].Values<string>().First() == "Alarms", "Matching stays exact; case only hints.");
            var none = Refusal("ObjectNotFound", () => ClassicTagTableRules.Select(inventory, Request(new { tablePrefix = "station" })));
            Assert(none.Details.Value<string>("tablePrefix") == "station");
        });

        check("Tag tables: a name in two folders selects both; more than 64 tables refuse before export", () => {
            var inventory = new[] { "Shared", "Other", "Shared" };
            Assert(ClassicTagTableRules.Select(inventory, Request(new { tableNames = new[] { "Shared" } })).SequenceEqual(new[] { 0, 2 }));
            var many = Enumerable.Range(0, ClassicTagTableRules.MaxTables + 1).Select(i => "Station" + i).ToArray();
            var refused = Refusal("TraversalLimit", () => ClassicTagTableRules.Select(many, Request(new { tablePrefix = "Station" })));
            Assert(refused.Details.Value<int>("selectedTableCount") == ClassicTagTableRules.MaxTables + 1);
            Assert(refused.Details.Value<int>("availableTableCount") == many.Length, "The refusal lists the names it read.");
            Assert(ClassicTagTableRules.Select(inventory, Request(new { allTables = true })).SequenceEqual(new[] { 0, 1, 2 }), "allTables selects every table in inventory order.");
            Refusal("TraversalLimit", () => ClassicTagTableRules.Select(many, Request(new { allTables = true })));
            Refusal("ObjectNotFound", () => ClassicTagTableRules.Select(Array.Empty<string>(), Request(new { allTables = true })));
            Assert(ClassicTagTableRules.Select(many.Take(ClassicTagTableRules.MaxTables).ToArray(), Request(new { tablePrefix = "Station" })).Count == ClassicTagTableRules.MaxTables);
        });

        check("Tag tables: each tag's connection, PLC tag, types, acquisition and flattened member paths come from the export", () => {
            var rows = Rows(Table());
            Assert(rows.Count == 2, "A tag without a name is skipped, as NativeTags skips it.");
            var station = (JObject)rows[0];
            Assert(station.Value<string>("name") == "Station" && station.Value<string>("connection") == "HMI_Connection_1" && station.Value<string>("plcTag") == "HmiDb.Station"
                && station.Value<string>("dataType") == "StationUdt" && station.Value<string>("hmiDataType") == "StationUdt" && station.Value<string>("acquisitionCycle") == "1 s"
                && station.Value<string>("acquisitionMode") == "Visible" && station.Value<string>("accessMode") == "Symbolic" && station["logicalAddress"] == null);
            Assert(station["members"].Values<string>().SequenceEqual(new[] { "Station.Ready", "Station.Axis", "Station.Axis.Position", "Station.Slots", "Station.Slots[0]", "Station.Slots[0].Busy" })
                && station.Value<int>("memberCount") == 6, "Members flatten in document order; an array member appends directly.");
            var internalTag = (JObject)rows[1];
            Assert(internalTag.Value<string>("dataType") == "Int" && internalTag["connection"] == null && internalTag["plcTag"] == null
                && internalTag["members"] == null && internalTag.Value<int>("memberCount") == 0, "An internal tag has no connection and no members; absent links stay absent.");
        });

        check("Tag tables: the rows name exactly the tags the existing tag-reference checks resolve from the same export", () => {
            var document = Table(3);
            var listed = new HashSet<string>(Rows(document).SelectMany(r => new[] { r.Value<string>("name") }.Concat(r["members"]?.Values<string>() ?? Enumerable.Empty<string>())), StringComparer.Ordinal);
            var native = ClassicScreenPreflight.NativeTags(new[] { document });
            Assert(listed.SetEquals(native.Where(n => !n.StartsWith("\"", StringComparison.Ordinal))), "Unquoted NativeTags and the rows differ.");
            Assert(native.Count == 2 * listed.Count, "Every listed path also resolves quoted.");
            // The capture's partial-evidence rule: a tagCoverage array (as this tool returns) never counts as all tables.
            var manifest = new JObject { ["tagCoverage"] = new JArray("StationTags"), ["tagArtifacts"] = new JArray(new JObject { ["path"] = "x", ["sha256"] = new string('a', 64) }) };
            Assert(ClassicTagReferenceRules.CompleteTagArtifacts(manifest) == null, "hmi_classic_tag_references must keep refusing scoped tag evidence.");
        });

        check("Tag tables: real-sized structured tags are listed whole; depth and the per-call member budget refuse", () => {
            var station = (JObject)Rows(Table(300))[0];
            Assert(station.Value<int>("memberCount") == 306 && station["members"].Values<string>().Last() == "Station.Extra299", "No 256-member cut as in hmi_inspect.");
            XElement deep = new XElement("Hmi.Tag.TagStructureMember", new XElement("AttributeList", new XElement("Name", "Leaf")));
            for (int i = 0; i < ClassicTagTableRules.MaxMemberDepth; i++)
                deep = new XElement("Hmi.Tag.TagStructureMember", new XElement("AttributeList", new XElement("Name", "L" + i)), new XElement("ObjectList", deep));
            var tooDeep = new XDocument(new XElement("Document", new XElement("Hmi.Tag.Tag", new XElement("AttributeList", new XElement("Name", "Deep")), new XElement("ObjectList", deep))));
            Refusal("TraversalLimit", () => Rows(tooDeep));
            int budget = 5;
            Refusal("TraversalLimit", () => ClassicTagTableRules.Tags(Table(), ref budget));
            budget = 6;
            Assert(ClassicTagTableRules.Tags(Table(), ref budget).Count == 2 && budget == 0, "The budget counts every member exactly once.");
        });

        check("Tag tables: the inline answer keeps headers, whole rows, then rows without members, within maxBytes", () => {
            var rows = Rows(Table(200));
            var plain = new JArray(Enumerable.Range(0, 120).Select(i => (JToken)new JObject { ["name"] = "Plain" + i, ["dataType"] = "Int", ["memberCount"] = 0 }));
            var tables = Tables(("StationTags", rows), ("Plain", plain));
            var all = ClassicTagTableRules.Inline(tables, Request(new { tableNames = new[] { "StationTags", "Plain" }, maxBytes = ClassicTagTableRules.MaxInlineBytes }), out bool cut, out int bytes, out JArray notFound);
            Assert(!cut && notFound == null && all.Count == 2 && all[0].Value<int>("tagsShown") == 2 && all[1].Value<int>("tagsShown") == 120 && all[0]["tags"][0]["members"].Count() == 206);
            Assert(Math.Abs(bytes - ClassicTagTableRules.Size(all)) < 16, "inlineBytes measures the returned tables.");

            var small = ClassicTagTableRules.Inline(tables, Request(new { tablePrefix = "S", maxBytes = 4096 }), out cut, out bytes, out _);
            var compact = (JObject)small[0]["tags"][0];
            Assert(cut && compact["members"] == null && compact.Value<bool>("membersOmitted") && compact.Value<int>("memberCount") == 206, "A row too large keeps its name and member count.");
            Assert(small[1].Value<int>("tagCount") == 120 && small[1].Value<int>("tagsShown") < 120 && small[1]["artifact"] != null, "Headers stay; rows stop at the bound.");
            Assert(ClassicTagTableRules.Size(small) <= 4096 + 16 && bytes <= 4096, "The bound holds.");
            int shownBeforeStop = small[1].Value<int>("tagsShown");
            Assert(small[1]["tags"].Select(t => t.Value<string>("name")).SequenceEqual(Enumerable.Range(0, shownBeforeStop).Select(i => "Plain" + i)), "Rows stop in order; none are skipped.");

            var filtered = ClassicTagTableRules.Inline(tables, Request(new { tablePrefix = "S", tagNames = new[] { "Station", "Plain7", "Nope" } }), out cut, out _, out notFound);
            Assert(!cut && filtered[0].Value<int>("matchedTags") == 1 && filtered[1].Value<int>("matchedTags") == 1 && filtered[1]["tags"].Single().Value<string>("name") == "Plain7"
                && filtered[0]["tags"].Single()["members"].Count() == 206 && notFound.Values<string>().SequenceEqual(new[] { "Nope" }), "tagNames keeps only those root tags and lists the missing ones.");
        });
    }
}
