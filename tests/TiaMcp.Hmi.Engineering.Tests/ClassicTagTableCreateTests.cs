using Newtonsoft.Json.Linq;
using TiaMcp.Model;

// hmi_classic_import operation classic_tag_table_create: request shape, the created table's document, name conflicts and its path.
static class ClassicTagTableCreateTests
{
    static JObject Request(string xml, string objectPath = "/devices/HMI/hmi/RT/tagTables/Station_A") => new JObject
    {
        ["schemaVersion"] = 1, ["operation"] = "classic_tag_table_create", ["expectedContentHash"] = new string('a', 64), ["xml"] = xml,
        ["target"] = new JObject { ["family"] = "classic", ["projectCopyId"] = "c", ["sessionGeneration"] = "g", ["hmiPath"] = "/devices/HMI/hmi/RT", ["objectPath"] = objectPath, ["kind"] = "hmiTagTable" }
    };

    internal static void Run(Action<string, Action> check)
    {
        void Assert(bool value, string label) { if (!value) throw new Exception(label); }
        void Refuse(Action action, string fragment, string label)
        {
            try { action(); }
            catch (ArgumentException error) { if (fragment == null || error.Message.Contains(fragment)) return; throw new Exception(label + ": unexpected message " + error.Message); }
            throw new Exception("Expected a refusal: " + label);
        }

        check("classic_tag_table_create takes one Classic tag-table export document, inline or by xmlRef, and nothing else", () => {
            string table = ClassicStationScreenTests.TagTable("Station_B", "StationB_DB.HMI");
            HmiEngineeringRules.RequireRequest(Request(table));
            Refuse(() => HmiEngineeringRules.RequireRequest(Request(ClassicStationScreenTests.PrototypeScreen())), "exactly one exported Hmi.Tag.TagTable", "a screen document");
            Refuse(() => HmiEngineeringRules.RequireRequest(Request("<Document><Hmi.Tag.TagTable>")), null, "malformed XML");
            var named = Request(table); named["name"] = "Station_B";
            Refuse(() => HmiEngineeringRules.RequireRequest(named), null, "a separate name");
            var unified = Request(table); unified["target"]["family"] = "unified";
            Refuse(() => HmiEngineeringRules.RequireRequest(unified), null, "a Unified target");
            var screenTarget = Request(table); screenTarget["target"]["kind"] = "hmiScreen";
            Refuse(() => HmiEngineeringRules.RequireRequest(screenTarget), null, "a screen as target");
            var noXml = Request(table); noXml.Remove("xml");
            Refuse(() => HmiEngineeringRules.RequireRequest(noXml), null, "no document");
            // xmlRef: the Host inlines the referenced file as xml and records inputReference beside it.
            var inlined = Request(table); inlined["inputReference"] = new JObject { ["field"] = "xml", ["reference"] = "upload:u", ["origin"] = "upload", ["bytes"] = table.Length, ["sha256"] = new string('b', 64) };
            HmiEngineeringRules.RequireRequest(inlined);
            var bareReference = Request(table); bareReference.Remove("xml"); bareReference["inputReference"] = inlined["inputReference"].DeepClone();
            Refuse(() => HmiEngineeringRules.RequireRequest(bareReference), null, "inputReference without inlined xml");
        });
        check("The created table's document names one table and unique tags", () => {
            var described = ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml(ClassicStationScreenTests.TagTable("Station_B", "StationB_DB.HMI")));
            Assert(described.Table == "Station_B" && described.Tags.SequenceEqual(new[] { "StationB_DB.HMI", "Proto" }), "table and root tags");
            Refuse(() => ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml(ClassicStationScreenTests.TagTable("Station_B", "proto"))), "more than once", "tags differing in case");
            Refuse(() => ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml(ClassicStationScreenTests.TagTable(" Station_B"))), "surrounding spaces", "padded table name");
            Refuse(() => ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml("<Document><Engineering version=\"V21\" /><Hmi.Tag.TagTable ID=\"0\"><AttributeList><Name /></AttributeList></Hmi.Tag.TagTable></Document>")), "plain Name", "empty name");
            var empty = ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml("<Document><Engineering version=\"V21\" /><Hmi.Tag.TagTable ID=\"0\"><AttributeList><Name>Empty</Name></AttributeList></Hmi.Tag.TagTable></Document>"));
            Assert(empty.Table == "Empty" && empty.Tags.Length == 0, "an empty table");
        });
        check("A table or tag name the HMI already uses refuses, ignoring case", () => {
            var document = new ClassicTagTableCreateRules.TableDocument { Table = "Station_B", Tags = new[] { "StationB_DB.HMI", "Shared" } };
            Assert(ClassicTagTableCreateRules.Conflict(document, new[] { "Station_A", "Default tag table" }, new[] { "StationA_DB.HMI" }) == null, "no conflict");
            Assert(ClassicTagTableCreateRules.Conflict(document, new[] { "station_b" }, Array.Empty<string>())?.Contains("already has a tag table named Station_B") == true, "existing table");
            string clash = ClassicTagTableCreateRules.Conflict(document, new[] { "Station_A" }, new[] { "SHARED", "Other" });
            Assert(clash != null && clash.Contains("Shared") && !clash.Contains("Other"), "existing tag: " + clash);
        });
        check("The created table's path is the target table's folder plus its own name", () => {
            Assert(ClassicTagTableCreateRules.SiblingPath("/devices/HMI/hmi/RT/tagTables/Station_A", "Station_A", "Station_B") == "/devices/HMI/hmi/RT/tagTables/Station_B", "root folder");
            Assert(ClassicTagTableCreateRules.SiblingPath("/devices/HMI/hmi/RT/tagTables/folders/Lines/Station_A", "Station_A", "Station_B") == "/devices/HMI/hmi/RT/tagTables/folders/Lines/Station_B", "user folder");
            Refuse(() => ClassicTagTableCreateRules.SiblingPath("/devices/HMI/hmi/RT/screens/Station_A", "Station_A", "Station_B"), "existing Classic tag table", "a screen path");
            Refuse(() => ClassicTagTableCreateRules.SiblingPath("/devices/HMI/hmi/RT/tagTables/Station_A", "Station_C", "Station_B"), "existing Classic tag table", "another table's segment");
        });
    }
}
