using Newtonsoft.Json.Linq;
using TiaMcp.Model;

// Change kinds hmi_classic_import, hmi_external_tag_create and hmi_screen_create: production admission, standing capture notes and the compile rule they share with the text list.
static class GateAdmissionTests
{
    static readonly string[] AllProfiles = { "classic-comfort", "classic-rt-advanced", "classic-basic", "classic-rt-professional", "unified-comfort", "unified-pc" };
    static readonly string[] Kinds = { "hmi_classic_import", "hmi_external_tag_create", "hmi_screen_create", "hmi_dynamization_create", "hmi_event_handler_create" };
    const string Screen = "Siemens.Engineering.Hmi.Screen.Screen", TagTable = "Siemens.Engineering.Hmi.Tag.TagTable";
    static string Family(string profile) => profile.StartsWith("classic-", StringComparison.Ordinal) ? "classic" : "unified";
    static void Assert(bool value, string label) { if (!value) throw new Exception(label); }
    // The natively qualified scope of each kind (1 November 2026): what production admits, with or without a qualification profile.
    static bool Qualified(string kind, string profile, string operation, string type)
        => kind == "hmi_classic_import" ? profile is "classic-comfort" or "classic-rt-advanced" or "classic-basic" && (operation == "scalar_property_set" || operation == "classic_xml_import" && (type == Screen || type == TagTable))
                || profile == "classic-rt-advanced" && operation is "classic_tag_table_create" or "classic_tag_add" && type == TagTable // 8 and 15 December 2026
            : kind == "hmi_external_tag_create" ? profile is "unified-comfort" or "unified-pc" && operation == "external_tag_create"
            : kind == "hmi_screen_create" ? profile is "unified-comfort" or "unified-pc" && operation is "screen_create" or "item_create" // 2 November 2026
            : kind == "hmi_dynamization_create" ? profile is "unified-comfort" or "unified-pc" && operation == "dynamization_set" // 2 November 2026
            : kind == "hmi_event_handler_create" && profile is "unified-comfort" or "unified-pc" && operation == "event_handler_set";
    // Creating a tag table passed native qualification on RT Advanced only; a qualification Host of another kind profile may run it to qualify that profile.
    static bool QualificationOnly(string kind, string profile, string operation, string type, string qualification)
        => kind == "hmi_classic_import" && operation is "classic_tag_table_create" or "classic_tag_add" && type == TagTable && profile is "classic-comfort" or "classic-basic" && qualification == profile;
    static bool Open(string kind, string profile, string operation, string type, string qualification)
    {
        var gate = HmiEngineeringRules.KindGate(kind, Family(profile), profile, operation, type, qualification);
        bool open = gate.Value<bool>("available"), production = gate.Value<string>("admission") == "production";
        Assert(open == (production || gate.Value<string>("admission") == "qualification") && open == (gate.Value<string>("reasonCode") == null), "admission and reason code follow availability: " + gate);
        Assert(gate.Value<string>("admission") != "qualification" || QualificationOnly(kind, profile, operation, type, qualification), "qualification admission only where expected: " + gate);
        Assert(gate.Value<string>("nativeQualification") == (production ? "verified" : "unverified") && !gate.Value<bool>("runtimeVerified") && !string.IsNullOrWhiteSpace(gate.Value<string>("reason")), "verified exactly in production: " + gate);
        return open;
    }

    internal static void Run(Action<string, Action> check)
    {
        check("Production admits exactly each kind's natively qualified profiles, operations and Classic import types", () => {
            int opened = 0;
            foreach (string kind in Kinds)
                foreach (string profile in AllProfiles)
                    foreach (string operation in HmiEngineeringRules.Operations)
                        foreach (string type in new[] { Screen, TagTable, null })
                        {
                            bool open = Open(kind, profile, operation, type, null);
                            Assert(open == Qualified(kind, profile, operation, type), "production: " + kind + " " + profile + " " + operation + " " + type);
                            Assert(open || HmiEngineeringRules.KindGate(kind, Family(profile), profile, operation, type).Value<string>("reasonCode") == "HmiPreservationUnavailable", "reason code");
                            opened += open ? 1 : 0;
                        }
            Assert(opened == 3 * (3 + 2) + 1 + 1 + 2 * 3 + 2 * 2 * 3 + 2 * 3 + 2 * 3, "three Classic profiles: BackColor (three types), screen and tag-table import; tag-table create and tag add on RT Advanced; external_tag_create on two profiles (three types each); screen_create and item_create on two profiles (three types each); dynamization_set and event_handler_set on two profiles (three types each): " + opened);
            foreach (string kind in new[] { "hmi_engineering", "hmi_text_list_import", "invented", null })
                Reject(() => HmiEngineeringRules.KindGate(kind, "classic", "classic-comfort", "classic_xml_import", Screen), "unknown kind " + kind);
        });
        check("A qualification profile changes no admission and opens nothing beyond the qualified scope", () => {
            foreach (string kind in Kinds)
                foreach (string profile in AllProfiles)
                    foreach (string qualification in new[] { profile, "classic-comfort", "unified-pc" })
                        foreach (string operation in HmiEngineeringRules.Operations)
                            foreach (string type in new[] { Screen, TagTable, null })
                                Assert(Open(kind, profile, operation, type, qualification) == (Qualified(kind, profile, operation, type) || QualificationOnly(kind, profile, operation, type, qualification)), "with qualification " + qualification + ": " + kind + " " + profile + " " + operation);
            Assert(HmiEngineeringRules.KindGate("hmi_classic_import", "classic", "classic-comfort", "classic_xml_import", Screen, "classic-comfort").Value<string>("admission") == "production", "a qualification Host does not change a qualified profile's admission");
            Assert(HmiEngineeringRules.KindGate("hmi_classic_import", "classic", "classic-rt-professional", "classic_xml_import", Screen, "classic-rt-professional").Value<string>("reason").Contains("passed native qualification on classic-comfort and classic-rt-advanced and classic-basic only"), "RT Professional");
            Assert(HmiEngineeringRules.QualificationProfiles.OrderBy(p => p, StringComparer.Ordinal).SequenceEqual(new[] { "classic-basic", "classic-comfort", "classic-rt-advanced", "unified-comfort", "unified-pc" }), "flag profiles");
        });
        check("Creating a Classic tag table: RT Advanced only, a tag table as target, its reasons name the scope", () => {
            const string create = "classic_tag_table_create";
            foreach (string type in new[] { Screen, "Siemens.Engineering.Hmi.Tag.TagTableGroup", "Siemens.Engineering.Hmi.Tag.Tag", "", null })
            {
                var closed = HmiEngineeringRules.KindGate("hmi_classic_import", "classic", "classic-rt-advanced", create, type, "classic-rt-advanced");
                Assert(!closed.Value<bool>("available") && closed.Value<string>("reason").Contains("classic_tag_table_create with an existing tag table as target"), "target type " + type);
            }
            var comfort = HmiEngineeringRules.KindGate("hmi_classic_import", "classic", "classic-comfort", create, TagTable);
            Assert(!comfort.Value<bool>("available") && comfort.Value<string>("reason").Contains("classic_tag_table_create of change kind hmi_classic_import passed native qualification on classic-rt-advanced only"), "Comfort production: " + comfort);
            var gate = HmiEngineeringRules.Gate("classic", "classic-rt-advanced", create);
            Assert(gate.Value<string>("reason").Contains("hmi_classic_import") && gate.Value<string>("reason").Contains("only on classic-rt-advanced and only with an existing tag table as target"), "carrier reason: " + gate);
            Assert(HmiEngineeringRules.TargetKinds(create, "classic").SequenceEqual(new[] { "hmiTagTable" }), "target kind");
            Assert(new[] { "exactDocumentDelta", "newTableNamespaceUnique", "newTagNamespaceUnique" }.All(g => HmiEngineeringRules.RequiredGates(create).Values<string>().Contains(g)), "required gates");
            HmiEngineeringRules.RequireKind("hmi_classic_import", new JObject { ["operation"] = create, ["target"] = new JObject { ["family"] = "classic" } });
            Reject(() => HmiEngineeringRules.RequireKind("hmi_classic_screen_edit", new JObject { ["operation"] = create, ["target"] = new JObject { ["family"] = "classic" }, ["xml"] = "<a/>" }), "create under the screen-edit kind");
        });
        check("Classic import opens only for screens and tag tables", () => {
            foreach (string type in new[] { "Siemens.Engineering.Hmi.Screen.ScreenTemplate", "Siemens.Engineering.Hmi.Screen.ScreenPopup", "Siemens.Engineering.Hmi.Screen.ScreenSlidein",
                "Siemens.Engineering.Hmi.Screen.ScreenGlobalElements", "Siemens.Engineering.Hmi.Screen.ScreenOverview", "Siemens.Engineering.Hmi.RuntimeScripting.VBScript",
                "Siemens.Engineering.Hmi.TextGraphicList.TextList", "Siemens.Engineering.Hmi.Cycle.Cycle", "Siemens.Engineering.Hmi.Communication.Connection", "Siemens.Engineering.Hmi.Screen.screen", "", null })
            {
                var gate = HmiEngineeringRules.KindGate("hmi_classic_import", "classic", "classic-comfort", "classic_xml_import", type, "classic-comfort");
                Assert(!gate.Value<bool>("available") && gate.Value<string>("reasonCode") == "HmiPreservationUnavailable" && gate.Value<string>("reason").Contains("screen or tag table"), "closed: " + type);
            }
        });
        check("Operations outside the kind stay closed and refuse as a request", () => {
            foreach (string operation in HmiEngineeringRules.Operations.Except(new[] { "classic_xml_import", "scalar_property_set" }))
                Assert(!Open("hmi_classic_import", "classic-comfort", operation, Screen, "classic-comfort"), "Classic " + operation);
            foreach (string operation in HmiEngineeringRules.Operations.Where(o => o != "external_tag_create"))
                Assert(!Open("hmi_external_tag_create", "unified-comfort", operation, null, "unified-comfort"), "Unified " + operation);
            JObject Payload(string family, string operation) => new JObject { ["operation"] = operation, ["target"] = new JObject { ["family"] = family } };
            HmiEngineeringRules.RequireKind("hmi_classic_import", Payload("classic", "classic_xml_import"));
            HmiEngineeringRules.RequireKind("hmi_classic_import", Payload("classic", "scalar_property_set"));
            HmiEngineeringRules.RequireKind("hmi_external_tag_create", Payload("unified", "external_tag_create"));
            HmiEngineeringRules.RequireKind("hmi_engineering", Payload("unified", "screen_create"));
            HmiEngineeringRules.RequireKind("hmi_screen_create", Payload("unified", "screen_create"));
            HmiEngineeringRules.RequireKind("hmi_screen_create", Payload("unified", "item_create"));
            Reject(() => HmiEngineeringRules.RequireKind("hmi_screen_create", Payload("unified", "dynamization_set")), "a dynamization under the screen kind");
            Reject(() => HmiEngineeringRules.RequireKind("hmi_screen_create", Payload("classic", "screen_create")), "a Classic screen under the screen kind");
            HmiEngineeringRules.RequireKind("hmi_dynamization_create", Payload("unified", "dynamization_set"));
            Reject(() => HmiEngineeringRules.RequireKind("hmi_dynamization_create", Payload("unified", "existing_binding_set")), "a faceplate binding under the dynamization kind");
            Reject(() => HmiEngineeringRules.RequireKind("hmi_dynamization_create", Payload("unified", "event_handler_set")), "an event handler under the dynamization kind");
            HmiEngineeringRules.RequireKind("hmi_event_handler_create", Payload("unified", "event_handler_set"));
            Reject(() => HmiEngineeringRules.RequireKind("hmi_event_handler_create", Payload("classic", "event_handler_set")), "a Classic event handler");
            Reject(() => HmiEngineeringRules.RequireKind("hmi_classic_import", Payload("classic", "tag_create")), "Classic tag_create");
            Reject(() => HmiEngineeringRules.RequireKind("hmi_classic_import", Payload("unified", "scalar_property_set")), "Unified scalar under the Classic kind");
            Reject(() => HmiEngineeringRules.RequireKind("hmi_external_tag_create", Payload("unified", "tag_create")), "internal tag");
            Reject(() => HmiEngineeringRules.RequireKind("hmi_external_tag_create", Payload("classic", "external_tag_create")), "Classic external tag");
            Reject(() => HmiEngineeringRules.RequireKind("hmi_external_tag_create", null), "no payload");
            Assert(HmiEngineeringRules.IsAdmittedKind("hmi_classic_import") && HmiEngineeringRules.IsAdmittedKind("hmi_external_tag_create") && HmiEngineeringRules.IsAdmittedKind("hmi_screen_create") && !HmiEngineeringRules.IsAdmittedKind("hmi_engineering")
                && !HmiEngineeringRules.IsAdmittedKind("hmi_text_list_import") && !HmiEngineeringRules.IsAdmittedKind(null), "admitted kinds");
            Assert(HmiEngineeringRules.IsFingerprintKind("hmi_screen_create") && HmiEngineeringRules.IsFingerprintKind("hmi_classic_import")
                && HmiEngineeringRules.IsFingerprintKind("hmi_text_list_import") && HmiEngineeringRules.IsFingerprintKind("hmi_classic_screen_edit")
                && !HmiEngineeringRules.IsFingerprintKind("hmi_not_a_kind") && !HmiEngineeringRules.IsFingerprintKind("hmi_compile") && !HmiEngineeringRules.IsFingerprintKind(null),
                "fingerprint kinds: known HMI change kinds only (an unknown hmi_* name was fingerprinted natively on 26 November)");
        });
        check("The hmi_engineering gate names the qualified kind and exact profile scope", () => {
            Assert(HmiEngineeringRules.Gate("classic", "classic-comfort", "scalar_property_set").Value<string>("reason").Contains("hmi_classic_import"), "Classic BackColor");
            Assert(HmiEngineeringRules.Gate("classic", "classic-comfort", "classic_xml_import").Value<string>("reason").Contains("hmi_classic_import"), "Classic import");
            Assert(HmiEngineeringRules.Gate("unified", "unified-pc", "external_tag_create").Value<string>("reason").Contains("hmi_external_tag_create"), "Unified external tag");
            string scalarReason = HmiEngineeringRules.Gate("classic", "classic-basic", "scalar_property_set").Value<string>("reason");
            string importReason = HmiEngineeringRules.Gate("classic", "classic-basic", "classic_xml_import").Value<string>("reason");
            const string classicProfiles = "only on classic-comfort or classic-rt-advanced or classic-basic";
            Assert(scalarReason.Contains(classicProfiles) && !scalarReason.Contains("screen or tag table"), "the Classic scalar names its profile scope");
            Assert(importReason.Contains(classicProfiles + " and only for a screen or tag table"), "the Classic import names its profile and type scope");
            Assert(HmiEngineeringRules.Gate("unified", "unified-pc", "external_tag_create").Value<string>("reason").Contains("only on unified-comfort or unified-pc"), "the Unified kind names its profiles");
            Assert(new[] { "screen_create", "item_create" }.All(o => HmiEngineeringRules.Gate("unified", "unified-pc", o).Value<string>("reason").Contains("Change kind hmi_screen_create")), "the Unified screen kind");
            Assert(HmiEngineeringRules.Gate("unified", "unified-pc", "dynamization_set").Value<string>("reason").Contains("Change kind hmi_dynamization_create"), "the Unified dynamization kind");
            Assert(HmiEngineeringRules.Gate("unified", "unified-pc", "event_handler_set").Value<string>("reason").Contains("Change kind hmi_event_handler_create"), "the Unified event-handler kind");
            foreach (var (family, operation) in new[] { ("unified", "scalar_property_set"), ("unified", "classic_xml_import"), ("unified", "tag_create"), ("classic", "external_tag_create"), ("classic", "screen_create"), ("unified", "explicit_binding_set"), ("unified", "object_create") })
                Assert(!HmiEngineeringRules.Gate(family, "x", operation).Value<string>("reason").Contains("Change kind"), "no kind for " + family + " " + operation);
        });
        check("Event-handler scripts are written with CRLF line ends, as V21 stores them; a lone CR refuses", () => {
            Assert(HmiEngineeringRules.NativeScriptText("a\nb\n") == "a\r\nb\r\n" && HmiEngineeringRules.NativeScriptText("a\r\nb") == "a\r\nb"
                && HmiEngineeringRules.NativeScriptText("a\r\n\nb") == "a\r\n\r\nb" && HmiEngineeringRules.NativeScriptText("x") == "x", "CRLF form");
            JObject Handler(string script) => new JObject { ["schemaVersion"] = 1, ["operation"] = "event_handler_set", ["eventType"] = "Tapped", ["script"] = script, ["expectedContentHash"] = new string('a', 64),
                ["target"] = new JObject { ["family"] = "unified", ["projectCopyId"] = "c", ["sessionGeneration"] = "g", ["hmiPath"] = "/h", ["objectPath"] = "/h/screens/S" } };
            HmiEngineeringRules.RequireRequest(Handler("// a\nb();\r\n"));
            Reject(() => HmiEngineeringRules.RequireRequest(Handler("// a\rb();")), "a lone CR");
            Reject(() => HmiEngineeringRules.RequireRequest(Handler(new string('/', HmiEngineeringRules.MaxScriptLength - 1) + "\n")), "the CRLF form over the bound");
        });
        check("Standing notes only: exactly the kind's notes of one family, no failure, a valid hash", () => {
            JObject Manifest(string family, int targets, params string[] notes) => new JObject { ["family"] = family, ["nativeFailure"] = null, ["observedArtifactsHash"] = new string('e', 64),
                ["targets"] = new JArray(Enumerable.Range(0, targets).Select(i => new JObject { ["family"] = family, ["hmiPath"] = "/d/hmi/H" + i })), ["missingCoverage"] = new JArray(notes) };
            string classic = HmiPreservationRules.ClassicExportNote, table = HmiPreservationRules.UnifiedTagTableExportNote, typed = HmiPreservationRules.UnifiedTypedReadbackNote;
            Assert(HmiEngineeringRules.ScopeAccepted("hmi_classic_import", Manifest("classic", 2, classic, classic)), "two Classic targets");
            Assert(HmiEngineeringRules.ScopeAccepted("hmi_external_tag_create", Manifest("unified", 2, table, typed, table, typed)), "two Unified targets");
            Assert(HmiEngineeringRules.ScopeAccepted("hmi_screen_create", Manifest("unified", 2, table, typed, table, typed)) && !HmiEngineeringRules.ScopeAccepted("hmi_screen_create", Manifest("classic", 1, classic)), "the screen kind takes the Unified notes");
            Assert(HmiEngineeringRules.ScopeAccepted("hmi_text_list_import", Manifest("unified", 1, table, typed)) && HmiTextListImportRules.ScopeAccepted(Manifest("unified", 1, table, typed)), "text list unchanged");
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_classic_import", Manifest("classic", 1, classic, "Another gap.")), "an extra note");
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_external_tag_create", Manifest("unified", 1, table, "2 Unified typed attribute read(s) failed; their readError markers are compared, their values are not. See typed-model.json.", typed)), "a typed read error");
            var failed = Manifest("classic", 1, classic); failed["nativeFailure"] = new JObject { ["message"] = "x" };
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_classic_import", failed), "a capture failure");
            var mixed = Manifest("classic", 1, classic, table, typed); ((JArray)mixed["targets"]).Add(new JObject { ["family"] = "unified" });
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_classic_import", mixed), "mixed families");
            var classicOnly = Manifest("classic", 1, classic); ((JArray)classicOnly["targets"]).Add(new JObject { ["family"] = "unified" });
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_classic_import", classicOnly), "a Unified target without its notes");
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_classic_import", Manifest("unified", 1, table, typed)) && !HmiEngineeringRules.ScopeAccepted("hmi_external_tag_create", Manifest("classic", 1, classic)), "the other family's capture");
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_external_tag_create", Manifest("unified", 1, table, typed, classic)), "a Classic note under the Unified kind");
            var unhashed = Manifest("classic", 1, classic); unhashed["observedArtifactsHash"] = "abc";
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_classic_import", unhashed) && !HmiEngineeringRules.ScopeAccepted("hmi_classic_import", null) && !HmiEngineeringRules.ScopeAccepted("hmi_classic_import", Manifest("classic", 0)), "no hash, no manifest, no target");
            Assert(HmiEngineeringRules.StandingNotes("hmi_engineering") == null && !HmiEngineeringRules.ScopeAccepted("hmi_engineering", Manifest("classic", 1, classic)), "hmi_engineering requires a complete capture");
        });
        check("The compile rule accepts the observed Classic and Unified trees and refuses an added warning", () => {
            JObject Tree(string target, params (int Depth, string State, string Text, string Path)[] rows) => new JObject { ["targets"] = new JArray(new JObject { ["target"] = target, ["messagesTruncated"] = false,
                ["messages"] = new JArray(rows.Select(r => new JObject { ["state"] = r.State, ["description"] = r.Text, ["path"] = r.Path, ["depth"] = r.Depth })) }) };
            // Run artifacts/hc/eh_18df891c (TP700 Comfort, HMI_RT_1): the 6-row and the 5-row tree of one target.
            const string rt1 = "/projects/P/devices/HmiDevice_A/items/HMI_RT_1/hmi/HMI_RT_1", done = "Compiling finished (errors: 0; warnings: 0)";
            var six = Tree(rt1, (0, "Information", "Time stamp: 11/1/2026 10:39 AM - 89800 bytes used of 12582912 bytes, maximum", "HmiDevice_A"), (1, "Information", "Software compilation started.", null),
                (1, "Information", "No HMI runtime-relevant changes have been made since the last error-free HMI compilation. New compilation is not necessary.", null), (1, "Information", "Number of tags: 2", null),
                (1, "Information", "Software compilation completed (device version: 17.0.0.0).", null), (0, "Success", done, null));
            var five = Tree(rt1, (0, "Information", "Time stamp: 11/1/2026 10:41 AM - 89812 bytes used of 12582912 bytes, maximum", "HmiDevice_A"), (1, "Information", "Software compilation started.", null),
                (1, "Information", "No HMI runtime-relevant changes have been made since the last error-free HMI compilation. New compilation is not necessary.", null),
                (1, "Information", "Software compilation completed (device version: 17.0.0.0).", null), (0, "Success", done, null));
            Assert(HmiTextListImportRules.CompileProblemsUnchanged(six, five) && HmiTextListImportRules.CompileProblemsUnchanged(five, six), "Classic Information rows and time stamps are ignored");
            // Run artifacts/hd/uc/native (MTP700 Unified Comfort, compileAfter of HMI_RT_1, flattened by depth).
            var unified = Tree("/projects/P/devices/HmiDevice_A", (0, "Information", "", "HmiDevice_A"), (1, "Information", "", "Hardware configuration"),
                (2, "Information", "Hardware was not compiled. The configuration is up-to-date.", null), (1, "Information", "Software compilation started.", null),
                (1, "Information", "Software compilation completed.", null), (0, "Success", done, null));
            Assert(HmiTextListImportRules.CompileProblemsUnchanged(unified, unified), "the clean Unified tree");
            var warned = Tree(rt1, (0, "Warning", "", "HmiDevice_A"), (1, "Information", "Software compilation started.", null), (1, "Warning", "Tag 'QualificationTags_SharedValue' is not used.", "Tags"),
                (1, "Information", "Software compilation completed (device version: 17.0.0.0).", null), (0, "Success", "Compiling finished (errors: 0; warnings: 1)", null));
            Assert(!HmiTextListImportRules.CompileProblemsUnchanged(six, warned), "an added Classic warning");
            var unifiedWarned = Tree("/projects/P/devices/HmiDevice_A", (0, "Warning", "", "HmiDevice_A"), (1, "Warning", "", "Tags"), (2, "Warning", "The PLC tag of HMI tag 'SharedSignal' has no access.", null),
                (0, "Success", "Compiling finished (errors: 0; warnings: 1)", null));
            Assert(!HmiTextListImportRules.CompileProblemsUnchanged(unified, unifiedWarned), "an added Unified warning");
            Assert(!HmiTextListImportRules.CompileProblemsUnchanged(six, Tree("/projects/P/devices/HmiDevice_B/items/HMI_RT_2/hmi/HMI_RT_2", (0, "Success", done, null))), "another compile target");
        });
    }

    static void Reject(Action action, string label)
    {
        try { action(); } catch (ArgumentException) { return; }
        throw new Exception("Expected a refusal: " + label);
    }
}
