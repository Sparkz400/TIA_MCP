using Newtonsoft.Json.Linq;
using TiaMcp.Model;
using TiaMcp.Openness.V21;

static class ClassicScreenEditTests
{
    public static void Run(Action<string, Action> check)
    {
        const string kind = "hmi_classic_screen_edit", hmi = "/projects/Test/devices/HMI/hmi/Runtime";
        void Assert(bool value) { if (!value) throw new Exception("Screen scope assertion failed"); }
        check("Screen edit admits only existing RT Advanced screens, templates and pop-ups through XML import", () => {
            foreach (string family in new[] { "classic", "unified" })
            foreach (string profile in new[] { "classic-rt-advanced", "classic-basic", "classic-comfort", "unified-pc" })
            foreach (string operation in new[] { "classic_xml_import", "scalar_property_set", "screen_create" })
            foreach (string type in new[] { "Siemens.Engineering.Hmi.Screen.Screen", "Siemens.Engineering.Hmi.Screen.ScreenTemplate", "Siemens.Engineering.Hmi.Screen.ScreenPopup", "Siemens.Engineering.Hmi.Screen.ScreenSlidein", "Siemens.Engineering.Hmi.Tag.TagTable", "Siemens.Engineering.Hmi.TextGraphicList.GraphicList" }) {
                var gate = HmiEngineeringRules.KindGate(kind, family, profile, operation, type);
                Assert(gate.Value<bool>("available") == (family == "classic" && profile == "classic-rt-advanced" && operation == "classic_xml_import" && HmiEngineeringRules.ClassicScreenEditTypes.Contains(type)));
                Assert(gate.Value<string>("nativeQualification") == "unverified");
            }
        });
        check("Screen scope is explicit and cannot authorize whole-HMI import or vice versa", () => {
            var capture = new HmiPreservationCapture("unused", "copy.ap21", "classic", hmi, "test", _ => { });
            var artifacts = new JObject { [hmi + "/screens/Main"] = new JObject { ["sha256"] = new string('a', 64) } };
            var targets = new JArray(new JObject { ["family"] = "classic", ["hmiPath"] = hmi });
            var bounded = capture.Manifest(kind, artifacts, new JArray(HmiPreservationRules.ClassicScreenExportNote), targets);
            Assert(!bounded.Value<bool>("complete") && HmiEngineeringRules.ScopeAccepted(kind, bounded));
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_classic_import", bounded));
            var full = capture.Manifest("hmi_classic_import", artifacts, new JArray(HmiPreservationRules.ClassicExportNote), targets);
            Assert(!HmiEngineeringRules.ScopeAccepted(kind, full));
            Assert(bounded.Value<string>("contentHash") != full.Value<string>("contentHash"));
            foreach (string damage in new[] { "scope", "target", "extraTarget", "extraGap", "artifact", "empty", "failure" }) {
                var bad = (JObject)bounded.DeepClone();
                if (damage == "scope") bad.Remove("scopePolicy");
                if (damage == "target") bad["targets"][0]["hmiPath"] = hmi + "Other";
                if (damage == "extraTarget") ((JArray)bad["targets"]).Add(targets[0].DeepClone());
                if (damage == "extraGap") ((JArray)bad["missingCoverage"]).Add("unexported screen");
                if (damage == "artifact") bad["artifacts"][hmi + "/tagTables/Other"] = artifacts.Properties().First().Value.DeepClone();
                if (damage == "empty") bad["artifacts"] = new JObject();
                if (damage == "failure") bad["nativeFailure"] = new JObject { ["message"] = "export failed" };
                Assert(!HmiEngineeringRules.ScopeAccepted(kind, bad));
            }
        });
        check("Policy v2 scope and batches admit templates and pop-ups, each with the export of its own kind", () => {
            var capture = new HmiPreservationCapture("unused", "copy.ap21", "classic", hmi, "test", _ => { });
            var artifact = new JObject { ["sha256"] = new string('a', 64) };
            var artifacts = new JObject { [hmi + "/screens/Main"] = artifact, [hmi + "/screenTemplates/Menu"] = artifact.DeepClone(),
                [hmi + "/screenPopups/folders/Basic/PopUp_Message"] = artifact.DeepClone() };
            var targets = new JArray(new JObject { ["family"] = "classic", ["hmiPath"] = hmi });
            var manifest = capture.Manifest(kind, artifacts, new JArray(HmiPreservationRules.ClassicScreenExportNote), targets);
            Assert(HmiEngineeringRules.ScopeAccepted(kind, manifest) && manifest.Value<string>("scopePolicy") == "classic-screens-templates-popups-selected-hmi-v2");
            var slideIn = (JObject)manifest.DeepClone(); slideIn["artifacts"][hmi + "/screenSlideins/Top"] = artifact.DeepClone();
            Assert(!HmiEngineeringRules.ScopeAccepted(kind, slideIn));
            JObject Member(string path, string root) => new JObject { ["target"] = new JObject { ["family"] = "classic", ["projectCopyId"] = "c", ["sessionGeneration"] = "s",
                ["hmiPath"] = hmi, ["objectPath"] = hmi + path, ["kind"] = "hmiScreen" }, ["xml"] = "<Document><" + root + "><AttributeList><Name>X</Name></AttributeList></" + root + "></Document>" };
            var payload = Member("/screenTemplates/folders/Sub/3001_Menu", "Hmi.Screen.ScreenTemplate");
            payload["additionalScreens"] = new JArray(Member("/screenPopups/PopUp_Message", "Hmi.Screen.ScreenPopup"), Member("/screens/Main", "Hmi.Screen.Screen"));
            Assert(ClassicScreenBatchRules.Members(payload).Length == 3);
            Assert(ClassicScreenCompileRules.EditedScreenNames(payload).SetEquals(new[] { "3001_Menu", "PopUp_Message", "Main" }));
            foreach (var (path, root) in new[] { ("/screenTemplates/Menu", "Hmi.Screen.Screen"), ("/screens/Main", "Hmi.Screen.ScreenPopup"), ("/screenSlideins/Top", "Hmi.Screen.ScreenSlidein") }) {
                bool refused = false;
                try { ClassicScreenBatchRules.Members(Member(path, root)); } catch (ArgumentException) { refused = true; }
                Assert(refused);
            }
        });
        check("Screen preservation refuses changed, added and removed peers", () => {
            var before = new Dictionary<string, string> { ["screen"] = "a", ["peer"] = "b" };
            var after = new Dictionary<string, string>(before) { ["screen"] = "changed" };
            HmiPreservationRules.RequireUnrelatedPreserved(before, after, new[] { "screen" }, Array.Empty<string>());
            foreach (string mutation in new[] { "changed", "added", "removed" }) {
                var bad = new Dictionary<string, string>(after);
                if (mutation == "changed") bad["peer"] = "changed";
                if (mutation == "added") bad["new"] = "added";
                if (mutation == "removed") bad.Remove("peer");
                bool rejected = false;
                try { HmiPreservationRules.RequireUnrelatedPreserved(before, bad, new[] { "screen" }, Array.Empty<string>()); }
                catch (ArgumentException) { rejected = true; }
                Assert(rejected);
            }
        });
        check("Screen fingerprint binds project state and content without requiring PLC payloads", () => {
            string Hash(string path, string saved, bool dirty, char content, bool independent = false)
                => HmiEngineeringRules.ClassicScreenFingerprint(path, saved, dirty, new string(content, 64), independent);
            string original = Hash("copy.ap21", "save1", false, 'a');
            Assert(original != Hash("other.ap21", "save1", false, 'a'));
            Assert(original != Hash("copy.ap21", "save2", false, 'a'));
            Assert(original != Hash("copy.ap21", "save1", true, 'a'));
            Assert(original != Hash("copy.ap21", "save1", false, 'b'));
            Assert(Hash("copy.ap21", "save1", false, 'a', true) == Hash("recovered.ap21", "save2", true, 'a', true));
            Assert(Hash("copy.ap21", "save1", false, 'a', true) != Hash("recovered.ap21", "save2", true, 'b', true));
        });
        check("Admission defers the screen export only for a prepared, unmodified project at its prepared save time", () => {
            string prepared = new string('a', 64);
            string baseFingerprint = HmiEngineeringRules.ClassicScreenFingerprint("copy.ap21", "save1", false, prepared, false);
            string Deferred(string state = "prepared", string path = "copy.ap21", string saved = "save1", bool dirty = false, bool independent = false, string fingerprint = null, string content = null)
                => ClassicScreenAdmissionRules.DeferredContentHash(state, fingerprint ?? baseFingerprint, content ?? prepared, path, saved, dirty, independent);
            Assert(Deferred() == prepared);
            // The deferred hash reproduces the prepared fingerprint, so mutation begin, dispatch and the stale check agree.
            Assert(HmiEngineeringRules.ClassicScreenFingerprint("copy.ap21", "save1", false, Deferred(), false) == baseFingerprint);
            Assert(Deferred(dirty: true) == null);                   // unsaved edits now
            Assert(Deferred(saved: "save2") == null);                // saved since preparation
            Assert(Deferred(path: "moved.ap21") == null);            // another project or location
            Assert(Deferred(independent: true) == null);             // recovery comparison of a retrieved copy
            foreach (string state in new[] { "preparing", "checkpointing", "applying", "applied", "rolled_back", "recovery_required", null })
                Assert(Deferred(state: state) == null);              // preparation itself, and every outcome or restore check
            Assert(Deferred(fingerprint: HmiEngineeringRules.ClassicScreenFingerprint("copy.ap21", "save1", true, prepared, false)) == null); // prepared with unsaved edits
            Assert(Deferred(fingerprint: "") == null && Deferred(content: "") == null && Deferred(content: "not-a-hash") == null);
            Assert(Deferred(saved: "") == null);
        });
        check("A deferred admission refuses at the pre-import capture when the scope differs from the prepared one", () => {
            string prepared = new string('a', 64), other = new string('b', 64);
            Assert(ClassicScreenAdmissionRules.PreImportStaleReason(ClassicScreenAdmissionRules.Deferred, prepared, prepared) == null);
            Assert(ClassicScreenAdmissionRules.PreImportStaleReason(ClassicScreenAdmissionRules.Deferred, prepared, other)?.Contains("No screen was imported") == true);
            Assert(ClassicScreenAdmissionRules.PreImportStaleReason(ClassicScreenAdmissionRules.Deferred, prepared, null) != null);
            // An admission that exported the scope keeps the earlier rule: a difference after the checkpoint is the compiler's and is recorded.
            Assert(ClassicScreenAdmissionRules.PreImportStaleReason(ClassicScreenAdmissionRules.Captured, prepared, other) == null);
            Assert(ClassicScreenAdmissionRules.PreImportStaleReason(null, prepared, other) == null);
        });
    }
}
