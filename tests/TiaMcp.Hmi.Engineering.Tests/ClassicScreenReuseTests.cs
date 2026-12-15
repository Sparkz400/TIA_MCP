using Newtonsoft.Json.Linq;
using TiaMcp.Model;
using TiaMcp.Openness.V21;

// ClassicScreenReuseRules (--enable-fingerprint-reuse) and the lease topology cache: each reuse rule, each refusal.
static class ClassicScreenReuseTests
{
    const string Hmi = "/projects/Test/devices/HMI/hmi/Runtime";
    const string Saved1 = "2026-12-08T07:00:00.0000000Z|Utc", Saved2 = "2026-12-08T08:00:00.0000000Z|Utc";

    static FingerprintSaveState State(string saved = Saved1, bool modified = false, int? process = 4242, string path = @"C:\owned\Fixture.ap21")
        => new FingerprintSaveState(process, path, saved, modified);

    // A usable screen-scope capture manifest as HmiPreservationCapture writes it, with two exported screens.
    static JObject Manifest(out Dictionary<string, string> copies)
    {
        var capture = new HmiPreservationCapture("unused", @"C:\owned\Fixture.ap21", "classic", Hmi, "capture", _ => { });
        var artifacts = new JObject
        {
            [Hmi + "/screens/Main"] = new JObject { ["path"] = @"C:\captures\native-0.xml", ["sha256"] = new string('a', 64), ["contentSha256"] = new string('b', 64) },
            [Hmi + "/screenTemplates/Menu"] = new JObject { ["path"] = @"C:\captures\native-1.xml", ["sha256"] = new string('c', 64), ["contentSha256"] = new string('d', 64) }
        };
        copies = artifacts.Properties().ToDictionary(p => p.Name, p => p.Value.Value<string>("sha256"), StringComparer.Ordinal);
        return capture.Manifest("hmi_classic_screen_edit", artifacts, new JArray(HmiPreservationRules.ClassicScreenExportNote),
            new JArray(new JObject { ["family"] = "classic", ["hmiPath"] = Hmi }));
    }

    static JObject Row(string description, string path, string state, int depth)
        => new() { ["description"] = description, ["path"] = path, ["state"] = state, ["depth"] = depth };

    // A complete Classic compile: errors 0 or 1, one warning, optionally TIA's cached answer.
    static JObject Compile(int errors = 0, bool cached = false)
    {
        // The row shape of ClassicScreenCompileTests.Fixture, as V21 Classic returns it.
        var rows = new JArray(Row("", "Runtime", "Warning", 0), Row("Time stamp: 08.12.2026 07:00 - 2883484 bytes used", "Runtime", "Warning", 1),
            Row("Software compilation started.", null, "Information", 2), Row("", "Main", "Warning", 2), Row("The process tag is missing.", null, "Warning", 3));
        if (cached) rows.Insert(3, Row(ClassicScreenCompileRules.GenerationSkippedText, null, "Information", 2));
        for (int i = 0; i < errors; i++) rows.Add(Row("Existing unrelated error " + i, null, "Error", 3));
        rows.Add(Row($"Compiling finished (errors: {errors}; warnings: 1)", null, errors == 0 ? "Warning" : "Error", 0));
        return ClassicScreenCompileRules.Annotate(new JObject { ["errorCount"] = errors, ["warningCount"] = 1, ["compileScope"] = "classicHmiTarget",
            ["runtimeVerified"] = false, ["targets"] = new JArray(new JObject { ["target"] = Hmi, ["errorCount"] = errors, ["warningCount"] = 1,
                ["messagesTruncated"] = false, ["messages"] = rows }) });
    }

    public static void Run(Action<string, Action> check)
    {
        void Assert(bool value, string what = "Reuse assertion failed") { if (!value) throw new Exception(what); }

        check("An assembled screen capture exports the edited objects and those naming them, and carries the rest", () => {
            // 15 December: pre-import and "after" each exported all 140 screens, templates and pop-ups in 34 s for a 4-screen edit.
            Assert(ClassicScreenCaptureScope.Applies(true, "hmi_classic_screen_edit", "pre-import") && ClassicScreenCaptureScope.Applies(true, "hmi_classic_screen_edit", "after"), "hot stages assembled");
            foreach (string stage in new[] { "before", "fingerprint", "failure", "rollback", "rollback-after-save", "compile-retry", "final-compile-retry", "recovery", "terminal-reconcile", "after-save" })
                Assert(!ClassicScreenCaptureScope.Applies(true, "hmi_classic_screen_edit", stage), stage + " stays full");
            Assert(!ClassicScreenCaptureScope.Applies(false, "hmi_classic_screen_edit", "after") && !ClassicScreenCaptureScope.Applies(true, "hmi_classic_import", "after"), "off or other kind stays full");
            var exports = new Dictionary<string, string>
            {
                [@"C:\c\main.xml"] = "<Document><Hmi.Screen.Screen><AttributeList><Name>Main</Name></AttributeList><LinkList><Template><Name>Menu</Name></Template></LinkList></Hmi.Screen.Screen></Document>",
                [@"C:\c\menu.xml"] = "<Document><Hmi.Screen.ScreenTemplate><AttributeList><Name>Menu</Name></AttributeList></Hmi.Screen.ScreenTemplate></Document>",
                [@"C:\c\other.xml"] = "<Document><Hmi.Screen.Screen><AttributeList><Name>Other</Name></AttributeList><Value>MenuX</Value></Hmi.Screen.Screen></Document>",
                [@"C:\c\amp.xml"] = "<Document><Value>A &amp; B</Value></Document>"
            };
            var reference = new JObject { ["artifacts"] = new JObject {
                [Hmi + "/screens/Main"] = new JObject { ["path"] = @"C:\c\main.xml", ["sha256"] = "1", ["contentSha256"] = "1" },
                [Hmi + "/screenTemplates/Menu"] = new JObject { ["path"] = @"C:\c\menu.xml", ["sha256"] = "2", ["contentSha256"] = "2" },
                [Hmi + "/screens/Other"] = new JObject { ["path"] = @"C:\c\other.xml", ["sha256"] = "3", ["contentSha256"] = "3" },
                [Hmi + "/screens/Amp"] = new JObject { ["path"] = @"C:\c\amp.xml", ["sha256"] = "4", ["contentSha256"] = "4" } } };
            // Editing the template exports it and the screen that uses it; a longer name containing it (MenuX) does not count.
            var rows = ClassicScreenCaptureScope.Objects(new[] { Hmi + "/screenTemplates/Menu" }, new[] { "Menu" }, reference, path => exports[path]);
            Assert(rows.Count == 2 && (string)rows[0]["path"] == Hmi + "/screenTemplates/Menu" && (string)rows[0]["reason"] == "edited", "edited first");
            Assert((string)rows[1]["path"] == Hmi + "/screens/Main" && (string)rows[1]["reason"] == "references" && (string)rows[1]["names"][0] == "Menu", "referencing screen");
            // Names are matched in their escaped XML form.
            Assert(ClassicScreenCaptureScope.Objects(new[] { Hmi + "/screens/X" }, new[] { "A & B" }, reference, path => exports[path]).Count == 2, "escaped name");
            var exported = new HashSet<string>(rows.Select(r => (string)r["path"]));
            // Listed objects and objects the reference does not hold are exported; the rest is carried with its recorded hashes.
            Assert(ClassicScreenCaptureScope.Carried(exported, reference, Hmi + "/screens/Main") == null, "listed exported");
            Assert(ClassicScreenCaptureScope.Carried(exported, reference, Hmi + "/screens/New") == null, "unknown exported");
            var carried = ClassicScreenCaptureScope.Carried(exported, reference, Hmi + "/screens/Other");
            Assert(carried != null && (string)carried["contentSha256"] == "3" && !ReferenceEquals(carried, reference["artifacts"][Hmi + "/screens/Other"]), "carried copy");
        });
        check("A kept capture is reused at preparation only for the same content, target, session and saved state", () => {
            var manifest = Manifest(out _);
            string hash = manifest.Value<string>("contentHash");
            Assert(hash != null && ClassicScreenReuseRules.Keeps(State(), State(), manifest), "usable capture kept");
            var receipt = new ClassicScreenReuseRules.CaptureReceipt { ContentHash = hash, HmiPath = Hmi, Family = "classic", SessionGeneration = "s1",
                SavedState = State(), Manifest = manifest, Operation = "hmi_classic_screen_capture" };
            string Refusal(bool enabled = true, ClassicScreenReuseRules.CaptureReceipt kept = null, string expected = null, string hmiPath = Hmi, string family = "classic",
                string session = "s1", FingerprintSaveState now = null, bool noReceipt = false)
                => ClassicScreenReuseRules.CaptureRefusal(enabled, noReceipt ? null : kept ?? receipt, expected ?? hash, hmiPath, family, session, now ?? State());
            Assert(Refusal() == null, "same state reuses");
            Assert(Refusal(enabled: false) != null, "off by default");
            Assert(Refusal(noReceipt: true) != null, "nothing kept");
            Assert(Refusal(expected: new string('e', 64)) != null, "other expectedContentHash");
            Assert(Refusal(hmiPath: Hmi + "2") != null && Refusal(family: "unified") != null, "other target");
            Assert(Refusal(session: "s2") != null && Refusal(session: "") != null, "other session generation");
            Assert(Refusal(now: State(modified: true)) != null, "unsaved edits now");
            Assert(Refusal(now: State(saved: Saved2)) != null, "saved since the capture");
            Assert(Refusal(now: State(process: 4243)) != null, "another TIA process");
            Assert(Refusal(now: State(path: @"C:\owned\Moved.ap21")) != null, "moved project");
            var failed = (JObject)manifest.DeepClone(); failed["nativeFailure"] = new JObject { ["message"] = "export failed" };
            Assert(Refusal(kept: new ClassicScreenReuseRules.CaptureReceipt { ContentHash = hash, HmiPath = Hmi, Family = "classic", SessionGeneration = "s1", SavedState = State(), Manifest = failed }) != null, "failed capture");
            var gap = (JObject)manifest.DeepClone(); ((JArray)gap["missingCoverage"]).Add("unexported screen");
            Assert(Refusal(kept: new ClassicScreenReuseRules.CaptureReceipt { ContentHash = hash, HmiPath = Hmi, Family = "classic", SessionGeneration = "s1", SavedState = State(), Manifest = gap }) != null, "incomplete scope");
        });

        check("Only a capture of a project saved, in one saved state, before and after it is kept", () => {
            var manifest = Manifest(out _);
            Assert(!ClassicScreenReuseRules.Keeps(State(modified: true), State(modified: true), manifest), "modified project");
            Assert(!ClassicScreenReuseRules.Keeps(State(), State(saved: Saved2), manifest), "saved during the capture");
            Assert(!ClassicScreenReuseRules.Keeps(State(), State(modified: true), manifest), "capture left the project modified");
            Assert(!ClassicScreenReuseRules.Keeps(null, State(), manifest) && !ClassicScreenReuseRules.Keeps(State(), null, manifest), "unreadable state");
            Assert(!ClassicScreenReuseRules.Keeps(State(), State(), null), "no manifest");
        });

        check("Any operation outside the capture workflow's reads drops the kept capture", () => {
            foreach (string read in new[] { "hmi_classic_screen_capture", "hmi_content_fingerprint", "hmi_classic_screen_compose", "hmi_inspect", "change_prepare", "change_status", "session_status", "hmi_classic_tag_tables", "mutation_end" })
                Assert(ClassicScreenReuseRules.KeepsCapture(read), read + " keeps");
            foreach (string write in new[] { "mutation_begin", "mutation_dispatch", "project_save", "project_open", "project_close", "attach", "detach", "change_restore", "hmi_text_list_export", "block_read", "", null })
                Assert(!ClassicScreenReuseRules.KeepsCapture(write), (write ?? "null") + " drops");
        });

        check("Copied exports stand for a fresh capture only with every recorded SHA-256 and the content hash they reproduce", () => {
            var manifest = Manifest(out var copies);
            Assert(ClassicScreenReuseRules.CopyRefusal(manifest, copies) == null, "exact copies");
            var changed = new Dictionary<string, string>(copies) { [Hmi + "/screens/Main"] = new string('f', 64) };
            Assert(ClassicScreenReuseRules.CopyRefusal(manifest, changed) != null, "changed copy");
            var missing = new Dictionary<string, string>(copies); missing.Remove(Hmi + "/screens/Main");
            Assert(ClassicScreenReuseRules.CopyRefusal(manifest, missing) != null, "missing copy");
            var extra = new Dictionary<string, string>(copies) { [Hmi + "/screens/Other"] = new string('a', 64) };
            Assert(ClassicScreenReuseRules.CopyRefusal(manifest, extra) != null, "extra copy");
            var tampered = (JObject)manifest.DeepClone(); tampered["artifacts"][Hmi + "/screens/Main"]["contentSha256"] = new string('0', 64);
            Assert(ClassicScreenReuseRules.CopyRefusal(tampered, copies) != null, "hashes no longer reproduce the content hash");
            Assert(ClassicScreenReuseRules.CopyRefusal(null, copies) != null && ClassicScreenReuseRules.CopyRefusal(manifest, null) != null, "nothing to compare");
        });

        check("The baseline reuses the previous final compile only for the unchanged project that change saved, without errors", () => {
            var previous = new ClassicScreenReuseRules.AppliedChange { ChangeId = "c1", Kind = "hmi_classic_screen_edit", State = "applied", HmiPath = Hmi,
                Family = "classic", SessionGeneration = "s1", Compilation = Compile(), LeftState = State() };
            string Refusal(bool enabled = true, string lastLeft = "c1", string hmiPath = Hmi, string family = "classic", string session = "s1",
                FingerprintSaveState beforeCheckpoint = null, FingerprintSaveState now = null, Action<ClassicScreenReuseRules.AppliedChange> alter = null, bool none = false)
            {
                var candidate = new ClassicScreenReuseRules.AppliedChange { ChangeId = previous.ChangeId, Kind = previous.Kind, State = previous.State, HmiPath = previous.HmiPath,
                    Family = previous.Family, SessionGeneration = previous.SessionGeneration, Compilation = (JObject)previous.Compilation.DeepClone(), LeftState = previous.LeftState };
                alter?.Invoke(candidate);
                return ClassicScreenReuseRules.BaselineRefusal(enabled, none ? null : candidate, lastLeft, hmiPath, family, session, beforeCheckpoint ?? State(), now ?? State());
            }
            Assert(Refusal() == null, "unchanged since the previous save");
            Assert(Refusal(enabled: false) != null, "off by default");
            Assert(Refusal(none: true) != null && Refusal(lastLeft: "c0") != null && Refusal(lastLeft: null) != null, "not the change that last left the project");
            Assert(Refusal(alter: c => c.Kind = "hmi_classic_import") != null && Refusal(alter: c => c.State = "rolled_back") != null, "not an applied screen edit");
            Assert(Refusal(hmiPath: Hmi + "2") != null && Refusal(family: "unified") != null, "another HMI");
            Assert(Refusal(session: "s2") != null, "session generation changed");
            Assert(Refusal(alter: c => c.Compilation = Compile(errors: 1)) != null, "previous compile with errors keeps a fresh compile");
            Assert(Refusal(alter: c => c.Compilation["targets"][0]["messages"].Last["description"] = "Compiling finished (errors: 0; warnings: 7)") != null, "incomplete compile");
            Assert(Refusal(alter: c => c.Compilation = null) != null, "no compile");
            Assert(Refusal(beforeCheckpoint: State(saved: Saved2)) != null, "saved since the previous change");
            Assert(Refusal(beforeCheckpoint: State(modified: true)) != null, "edited since the previous change");
            Assert(Refusal(beforeCheckpoint: State(process: 1)) != null, "another TIA process");
            Assert(Refusal(now: State(modified: true)) != null, "modified after the checkpoint");
        });

        check("A reused baseline carries the previous rows and counters only, marked, and compares like a compiled one", () => {
            var final = Compile();
            final["findingDelta"] = new JObject(); final["baseline"] = new JObject(); final["baselineComparison"] = new JObject(); final["compilerSucceeded"] = true;
            var baseline = ClassicScreenReuseRules.ReusedBaseline(new ClassicScreenReuseRules.AppliedChange { ChangeId = "c1", Compilation = final });
            Assert(baseline["findingDelta"] == null && baseline["baseline"] == null && baseline["baselineComparison"] == null && baseline["compilerSucceeded"] == null, "previous verdicts dropped");
            Assert(baseline["reusedFrom"].Value<string>("changeId") == "c1" && baseline["reusedFrom"].Value<string>("source") == ClassicScreenReuseRules.ReusedFinalCompile, "marked as reused");
            Assert(ClassicScreenCompileRules.Completed(baseline), "complete");
            Assert(ClassicScreenCompileRules.NoNewProblems(baseline, Compile()), "same findings pass");
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, Compile(errors: 1)), "a new error still fails");
        });

        check("The pre-import capture is skipped only after a deferred admission and a baseline that generated nothing", () => {
            string Refusal(bool enabled = true, string admission = ClassicScreenAdmissionRules.Deferred, bool reused = false, bool skipped = true, bool retried = false,
                FingerprintSaveState beforeCheckpoint = null, FingerprintSaveState now = null, bool noState = false)
                => ClassicScreenReuseRules.PreImportRefusal(enabled, admission, reused, skipped, retried, noState ? null : beforeCheckpoint ?? State(), now ?? State());
            Assert(Refusal() == null, "cached baseline");
            Assert(Refusal(reused: true, skipped: false) == null, "reused baseline");
            Assert(Refusal(enabled: false) != null, "off by default");
            Assert(Refusal(admission: ClassicScreenAdmissionRules.Captured) != null && Refusal(admission: null) != null, "admission exported or unknown");
            Assert(Refusal(skipped: false) != null, "a real compile keeps the capture");
            Assert(Refusal(retried: true) != null, "retried baseline");
            Assert(Refusal(beforeCheckpoint: State(modified: true)) != null && Refusal(noState: true) != null, "unsaved edits at the checkpoint");
            Assert(Refusal(now: State(modified: true)) != null, "the compile left the project modified");
            Assert(ClassicScreenReuseRules.PreImportSkipNote.Contains("save-state marker alone"), "the skip names what it rests on");
        });

        check("Terminal reconciliation accepts a journal that reused its baseline and skipped the pre-import capture, and still compares compiles", () => {
            // As the worker journals it: no preImport, no hmi_baseline_compiled, the baseline taken from the previous final compile.
            JObject Terminal(bool rollback, JObject compile = null)
            {
                var baseline = ClassicScreenReuseRules.ReusedBaseline(new ClassicScreenReuseRules.AppliedChange { ChangeId = "c1", Compilation = Compile() });
                var reused = new[] { "recovery_archive_created", ClassicScreenReuseRules.BaselineReusedStage, ClassicScreenReuseRules.PreImportSkippedStage, "hmi_native_write_started" };
                return new JObject {
                    ["kind"] = "hmi_classic_screen_edit", ["state"] = rollback ? "rolled_back" : "applied", ["afterFingerprint"] = new string('a', 64),
                    ["preview"] = new JObject { ["payload"] = new JObject { ["operation"] = "classic_xml_import" } },
                    ["compile"] = rollback ? Compile() : compile ?? Compile(),
                    ["stages"] = new JArray(reused.Concat(rollback ? new[] { "hmi_rollback_imported", "hmi_rollback_compiled", "hmi_rollback_saved", "hmi_rollback_verified" }
                        : new[] { "hmi_precise_readback_verified", "compile_finished", "hmi_unrelated_content_preserved", "changed_project_saved", "hmi_saved_screen_content_verified" })),
                    ["hmiEvidence"] = new JObject { ["baselineCompile"] = baseline, ["admissionContentProof"] = ClassicScreenReuseRules.SaveStateProof,
                        ["rollbackCompile"] = rollback ? compile ?? Compile() : Compile(), ["after-save"] = Manifest(out _), ["rollback-after-save"] = Manifest(out _) } };
            }
            void Refused(JObject journal) { try { ClassicScreenRecoveryRules.TerminalManifest(journal); } catch (ArgumentException) { return; } throw new Exception("Expected a terminal refusal"); }
            Assert(ClassicScreenRecoveryRules.TerminalManifest(Terminal(false)) != null && ClassicScreenRecoveryRules.TerminalManifest(Terminal(true)) != null, "reuse stages reconcile");
            Refused(Terminal(false, Compile(errors: 1)));
            Refused(Terminal(true, Compile(errors: 1)));
        });

        check("Lease topology survives content invalidation while its objects answer, and never another lease", () => {
            var lease = new HmiLeaseObservations(); int walks = 0; bool alive = true;
            string Walk() => "target-" + ++walks;
            Assert(lease.Topology("t", Walk, _ => alive) == "target-1" && lease.Topology("t", Walk, _ => alive) == "target-1" && walks == 1, "one walk per lease");
            lease.Invalidate();
            Assert(lease.Topology("t", Walk, _ => alive) == "target-1" && walks == 1, "content invalidation keeps the location");
            alive = false;
            Assert(lease.Topology("t", Walk, _ => alive) == "target-2" && walks == 2, "a dead object is walked again");
            alive = true;
            Assert(lease.Topology("t", Walk, _ => throw new InvalidOperationException("disposed")) == "target-3" && walks == 3, "a throwing check counts as dead");
            Assert(lease.Topology<string>("missing", () => null, _ => true) == null && lease.Topology("missing", Walk, _ => true) == "target-4", "a missing target is not kept");
            try { lease.Topology<string>("failure", () => throw new InvalidOperationException(), _ => true); } catch (InvalidOperationException) { }
            Assert(lease.Topology("failure", Walk, _ => true) == "target-5", "a failed walk is not kept");
            Assert(new HmiLeaseObservations().Topology("t", Walk, _ => true) == "target-6", "a new lease walks again");
            Assert(lease.TopologyReuses == 2 && lease.TopologyReads == 6, "reads and reuses are counted (a walk that threw is not)");
        });
    }
}
