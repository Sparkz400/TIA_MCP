using Newtonsoft.Json.Linq;
using TiaMcp.Model;
using TiaMcp.Openness.V21;

// ClassicImportReuseRules (--enable-fingerprint-reuse): the tag-tables-only scope of hmi_classic_import, the target-hash
// expectedContentHash, the deferred admission and the short StaleRevision details.
static class ClassicImportReuseTests
{
    const string Hmi = "/projects/Test/devices/HMI/hmi/Runtime";
    const string Table = Hmi + "/tagTables/Motors", Other = Hmi + "/tagTables/Valves";
    const string Saved1 = "2026-12-15T07:00:00.0000000Z|Utc", Saved2 = "2026-12-15T08:00:00.0000000Z|Utc";

    static FingerprintSaveState State(string saved = Saved1, bool modified = false, int? process = 4242, string path = @"C:\owned\Fixture.ap21")
        => new FingerprintSaveState(process, path, saved, modified);

    static JObject Artifact(char sha, char content) => new() { ["path"] = @"C:\captures\native.xml", ["sha256"] = new string(sha, 64), ["contentSha256"] = new string(content, 64) };

    // A tag-tables-only capture as CaptureClassicTagTableScope writes it.
    static JObject Manifest(JObject artifacts = null, JArray missing = null)
    {
        var capture = new HmiPreservationCapture("unused", @"C:\owned\Fixture.ap21", "classic", Hmi, "before", _ => { });
        return capture.Manifest("hmi_classic_import", artifacts ?? new JObject { [Table] = Artifact('a', 'b'), [Other] = Artifact('c', 'd') },
            missing ?? new JArray(HmiPreservationRules.ClassicTagTablesOnlyNote), new JArray(new JObject { ["family"] = "classic", ["hmiPath"] = Hmi }),
            HmiPreservationRules.ClassicTagTablesOnlyPolicy);
    }

    public static void Run(Action<string, Action> check)
    {
        void Assert(bool value, string what = "Import reuse assertion failed") { if (!value) throw new Exception(what); }

        check("A Classic import keeps its recorded scope policy; only a new tag-table import picks one, tag tables only with reuse on", () => {
            Assert(ClassicImportReuseRules.Policy(null, true, true) == HmiPreservationRules.ClassicTagTablesOnlyPolicy, "reuse on");
            Assert(ClassicImportReuseRules.Policy(null, false, true) == HmiPreservationRules.ClassicTagTablePolicy, "reuse off keeps the whole HMI without graphic lists");
            Assert(ClassicImportReuseRules.Policy(null, true, false) == null && ClassicImportReuseRules.Policy(null, false, false) == null, "screen targets keep the whole HMI");
            // A restarted worker or a flipped flag never changes a change's scope: recovery compares the same objects as preparation.
            Assert(ClassicImportReuseRules.Policy(new JObject { ["scopePolicy"] = HmiPreservationRules.ClassicTagTablePolicy }, true, true) == HmiPreservationRules.ClassicTagTablePolicy, "recorded policy wins");
            Assert(ClassicImportReuseRules.Policy(new JObject { ["scopePolicy"] = HmiPreservationRules.ClassicTagTablesOnlyPolicy }, false, true) == HmiPreservationRules.ClassicTagTablesOnlyPolicy, "recorded policy wins with reuse off");
            Assert(ClassicImportReuseRules.Policy(new JObject(), true, true) == null, "a whole-HMI before capture stays whole");
        });

        check("The tag-tables-only capture authorizes hmi_classic_import only with its own note, one HMI and tag tables alone", () => {
            var manifest = Manifest();
            Assert(manifest.Value<string>("contentHash") is { Length: 64 } && manifest.Value<string>("contentHash") == manifest.Value<string>("observedArtifactsHash"), "hash set");
            Assert(HmiEngineeringRules.ScopeAccepted("hmi_classic_import", manifest), "accepted");
            Assert(!HmiEngineeringRules.ScopeAccepted("hmi_classic_screen_edit", manifest) && !HmiEngineeringRules.ScopeAccepted("hmi_engineering", manifest), "other kinds refuse it");
            Assert(HmiEngineeringRules.AllowsResolvedCompileProblems("hmi_classic_import", manifest), "new tags may resolve findings, as with the wider tag-table scope");
            var screen = Manifest(new JObject { [Table] = Artifact('a', 'b'), [Hmi + "/screens/Main"] = Artifact('c', 'd') });
            Assert(screen["contentHash"]?.Type == JTokenType.Null && !HmiEngineeringRules.ScopeAccepted("hmi_classic_import", screen), "a screen in the scope refuses");
            var gap = Manifest(missing: new JArray(HmiPreservationRules.ClassicTagTablesOnlyNote, "unexported table"));
            Assert(gap["contentHash"]?.Type == JTokenType.Null, "another gap refuses");
            var whole = Manifest(missing: new JArray(HmiPreservationRules.ClassicExportNote));
            Assert(whole["contentHash"]?.Type == JTokenType.Null, "the whole-HMI note is not this scope's");
            var hashes = new Dictionary<string, string> { [Table] = new string('b', 64), [Other] = new string('d', 64) };
            Assert(HmiPreservationRules.ScopeHash("classic", hashes, true, HmiPreservationRules.ClassicTagTablesOnlyPolicy)
                != HmiPreservationRules.ScopeHash("classic", hashes, true, HmiPreservationRules.ClassicTagTablePolicy), "the policy is part of the hash");
        });

        check("expectedContentHash may be the import target's own hash, never another object's or for a screen edit", () => {
            var manifest = Manifest();
            string whole = manifest.Value<string>("contentHash"), target = new string('b', 64);
            Assert(ClassicImportReuseRules.Matches("hmi_classic_import", manifest, Table, whole), "whole hash");
            Assert(ClassicImportReuseRules.Matches("hmi_classic_import", manifest, Table, target), "target's contentSha256");
            Assert(ClassicImportReuseRules.Matches("hmi_classic_import", manifest, Table, target.ToUpperInvariant()), "hex case");
            Assert(!ClassicImportReuseRules.Matches("hmi_classic_import", manifest, Table, new string('d', 64)), "another table's hash");
            Assert(!ClassicImportReuseRules.Matches("hmi_classic_import", manifest, Table, new string('a', 64)), "the raw file hash when contentSha256 exists");
            Assert(!ClassicImportReuseRules.Matches("hmi_classic_import", manifest, Hmi + "/tagTables/Absent", target), "target not captured");
            Assert(!ClassicImportReuseRules.Matches("hmi_classic_screen_edit", manifest, Table, target), "screen edits bind the whole scope");
            Assert(!ClassicImportReuseRules.Matches("hmi_classic_import", manifest, Table, null) && !ClassicImportReuseRules.Matches("hmi_classic_import", null, Table, target), "nothing to match");
        });

        check("A kept tag-table capture serves a later import preparation of the same target state, policy, session and saved state", () => {
            var manifest = Manifest();
            Assert(ClassicScreenReuseRules.Keeps(State(), State(), manifest, "hmi_classic_import", HmiPreservationRules.ClassicTagTablesOnlyPolicy), "kept");
            Assert(!ClassicScreenReuseRules.Keeps(State(), State(), manifest), "not as a screen capture");
            var receipt = new ClassicScreenReuseRules.CaptureReceipt { ContentHash = manifest.Value<string>("contentHash"), HmiPath = Hmi, Family = "classic",
                SessionGeneration = "s1", SavedState = State(), Manifest = manifest, Operation = "change_apply" };
            string Refusal(string expected, string kind = "hmi_classic_import", string policy = HmiPreservationRules.ClassicTagTablesOnlyPolicy, FingerprintSaveState now = null)
                => ClassicScreenReuseRules.CaptureRefusal(true, receipt, expected, Hmi, "classic", "s1", now ?? State(), kind, Table, policy);
            Assert(Refusal(new string('b', 64)) == null, "target hash reuses");
            Assert(Refusal(receipt.ContentHash) == null, "whole hash reuses");
            Assert(Refusal(new string('e', 64)) != null, "stale target");
            Assert(Refusal(receipt.ContentHash, policy: HmiPreservationRules.ClassicTagTablePolicy) != null, "another scope policy");
            Assert(Refusal(receipt.ContentHash, kind: "hmi_classic_screen_edit", policy: HmiPreservationRules.ClassicScreenPolicy) != null, "a screen edit cannot use it");
            Assert(Refusal(receipt.ContentHash, now: State(saved: Saved2)) != null && Refusal(receipt.ContentHash, now: State(modified: true)) != null, "saved since or unsaved edits");
        });

        check("The admission takes the prepared hash only while reuse is on and the project keeps its prepared saved state and session", () => {
            string hash = new string('f', 64);
            string Deferred(bool enabled = true, string state = "prepared", bool independent = false, FingerprintSaveState prepared = null, string preparedSession = "s1",
                FingerprintSaveState now = null, string session = "s1", bool noPrepared = false)
                => ClassicImportReuseRules.DeferredContentHash(enabled, state, independent, noPrepared ? null : prepared ?? State(), preparedSession, now ?? State(), session, hash);
            Assert(Deferred() == hash, "unchanged saved state defers");
            Assert(Deferred(enabled: false) == null, "reuse off");
            Assert(Deferred(state: "applying") == null && Deferred(state: "applied") == null, "only the admission of a prepared change");
            Assert(Deferred(independent: true) == null, "a location-independent comparison carries no save state");
            Assert(Deferred(noPrepared: true) == null && Deferred(prepared: State(modified: true)) == null, "preparation saw unsaved edits");
            Assert(Deferred(now: State(modified: true)) == null && Deferred(now: State(saved: Saved2)) == null, "edited or saved since");
            Assert(Deferred(now: State(process: 1)) == null && Deferred(now: State(path: @"C:\owned\Other.ap21")) == null, "another process or project");
            Assert(Deferred(session: "s2") == null && Deferred(session: "") == null, "another HMI session");
            Assert(ClassicImportReuseRules.PreImportStaleReason(ClassicScreenAdmissionRules.Deferred, hash, new string('0', 64)) != null, "a deferred proof refuses on a difference");
            Assert(ClassicImportReuseRules.PreImportStaleReason(ClassicScreenAdmissionRules.Deferred, hash, hash) == null, "equal");
            Assert(ClassicImportReuseRules.PreImportStaleReason(ClassicScreenAdmissionRules.Captured, hash, new string('0', 64)) == null, "a captured admission keeps the earlier rule");
            Assert(ClassicImportReuseRules.PreImportStaleReason(null, hash, new string('0', 64)) == null, "reuse off");
        });

        check("A stale prepare returns the hashes to prepare again, not the whole baseline", () => {
            var artifacts = new JObject();
            for (int i = 0; i < 300; i++) artifacts[Hmi + "/tagTables/T" + i] = Artifact('a', 'b');
            artifacts[Table] = Artifact('a', 'c');
            var manifest = Manifest(artifacts);
            var details = ClassicImportReuseRules.StaleDetails("hmi_classic_import", manifest, Table, new string('e', 64), new JObject { ["path"] = @"C:\x\manifest.json" }, @"C:\x\journal.json");
            Assert(details["baseline"].Value<string>("contentHash") == manifest.Value<string>("contentHash"), "two-pass pattern keeps baseline.contentHash");
            Assert(details.Value<string>("targetContentSha256") == new string('c', 64) && details.Value<int>("artifactCount") == 301, "target hash and count");
            Assert(details.ToString().Length < 2000 && details.SelectTokens("$..artifacts").Count() == 0, "no artifact listing");
            var screen = ClassicImportReuseRules.StaleDetails("hmi_classic_screen_edit", manifest, Table, new string('e', 64), null, null);
            Assert(screen["targetContentSha256"] == null, "screen edits bind the whole scope");
        });
    }
}
