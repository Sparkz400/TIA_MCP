using TiaMcp.Openness.V21;
using FingerprintException = TiaMcp.Openness.V21.BridgeException;

namespace TiaMcp.Tests;

internal static class EngineeringFingerprintTests
{
    private const string Plc = "/projects/Fixture/devices/Station/items/CPU/plc/PLC_1";
    private const string Generated = Plc + "/blocks/systemGroups/System/groups/Safety/DB1_C";

    internal static Task ProtectedNativeGeneratedBlocksDoNotRequestChecksums()
    {
        foreach (bool consistent in new[] { true, false })
        {
            var content = EngineeringFingerprintRules.ReadBlockContent<string>(true, true, consistent, true, Generated,
                () => throw new InvalidOperationException("Native checksum unavailable for generated DB1_C"));
            Check.Equal("protectedGeneratedMetadata", content.Mode);
            Check.Equal<string?>(null, content.Payload);
        }
        return Task.CompletedTask;
    }

    internal static async Task UserFingerprintFailuresCannotBecomeGeneratedExclusions()
    {
        foreach (string path in new[] { Plc + "/blocks/DB1_C", Plc + "/blocks/groups/systemGroups/DB1_C",
            Plc + "/blocks/groups/Safety/DB1_C", Generated })
        {
            var nativeFailure = new InvalidOperationException("Native user checksum failure");
            var actual = await Check.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(
                EngineeringFingerprintRules.ReadBlockContent<string>(false, true, true, true, path, () => throw nativeFailure)));
            Check.Equal(true, ReferenceEquals(nativeFailure, actual));
            var inconsistency = await Check.ThrowsAsync<FingerprintException>(() => Task.FromResult(
                EngineeringFingerprintRules.ReadBlockContent<string>(false, false, false, true, path, () => null!)));
            Check.Equal("FingerprintUnavailable", inconsistency.Code);
        }
        // Native membership alone cannot skip an editable/unprotected system block.
        await Check.ThrowsAsync<FingerprintException>(() => Task.FromResult(
            EngineeringFingerprintRules.ReadBlockContent<string>(true, false, false, true, Generated, () => "unexpected")));
        // Missing owning-PLC safety signatures cannot authorize reduced payload coverage.
        await Check.ThrowsAsync<FingerprintException>(() => Task.FromResult(
            EngineeringFingerprintRules.ReadBlockContent<string>(true, true, false, false, Generated, () => "unexpected")));
        // Only a source_upsert target named as generated-source backed may be inconsistent; a consistent one keeps its native fingerprints.
        var replaced = EngineeringFingerprintRules.ReadBlockContent<string>(false, false, false, true, Plc + "/blocks/FC_1", () => throw new InvalidOperationException("not read"), true, true);
        Check.Equal("inconsistentTargetGeneratedSource", replaced.Mode);
        Check.Equal<string?>(null, replaced.Payload);
        Check.Equal("nativeFingerprints", EngineeringFingerprintRules.ReadBlockContent<string>(false, false, true, true, Plc + "/blocks/FC_1", () => "native", true, true).Mode);
        await Check.ThrowsAsync<FingerprintException>(() => Task.FromResult(
            EngineeringFingerprintRules.ReadBlockContent<string>(false, false, false, true, Plc + "/blocks/FC_1", () => null!, true, false)));
        // A contradictory canonical path must fail rather than broaden the exclusion.
        await Check.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(
            EngineeringFingerprintRules.ReadBlockContent<string>(true, true, true, true, Plc + "/blocks/DB1_C", () => "unexpected")));
    }

    internal static async Task ProtectedInWorkTestInstancesUseNativeFingerprintsOnly()
    {
        var plain = EngineeringFingerprintRules.ReadInWorkBlockContent(false, () => "export", () => throw new InvalidOperationException("unprotected blocks are exported"));
        Check.Equal("nativeExport", plain.Mode);
        Check.Equal("export", plain.Payload);
        var protectedBlock = EngineeringFingerprintRules.ReadInWorkBlockContent(true, () => throw new InvalidOperationException("protected blocks cannot be exported"), () => "fingerprints");
        Check.Equal("protectedNativeFingerprints", protectedBlock.Mode);
        Check.Equal("fingerprints", protectedBlock.Payload);
        var missing = await Check.ThrowsAsync<FingerprintException>(() => Task.FromResult(
            EngineeringFingerprintRules.ReadInWorkBlockContent(true, () => "export", () => null!)));
        Check.Equal("LibraryContentFingerprintUnavailable", missing.Code);
    }

    internal static async Task LibraryChangesRefuseInheritedInconsistentTypes()
    {
        string path = Plc + "/types/Broken";
        var refused = await Check.ThrowsAsync<FingerprintException>(() => Task.FromResult(
            EngineeringFingerprintRules.RequireConsistentType("library", () => false, path, "entry")));
        Check.Equal("InheritedDiagnostics", refused.Code);
        Check.Equal("entry", EngineeringFingerprintRules.RequireConsistentType("library", () => true, path, "entry"));
        // Other change kinds keep their type policy and never read native consistency.
        Check.Equal("entry", EngineeringFingerprintRules.RequireConsistentType<string>("source_upsert", () => throw new InvalidOperationException("not read"), path, "entry"));
    }

    private static FingerprintSaveState Saved(string lastModified = "2026-11-10T10:00:00.0000000|Utc", bool modified = false, int? process = 100, string path = @"C:\p\P.ap21") =>
        new(process, path, lastModified, modified);

    internal static Task KeptProjectContentNeedsTheSameSavedState()
    {
        var cache = new FingerprintContentCache<string>();
        Check.Equal(true, cache.Store(Saved(), Saved(), "tag_set\n", "content"));
        Check.Equal("content", cache.Find(Saved(), "tag_set\n"));
        Check.Equal("content", cache.Find(Saved(path: @"c:\P\p.AP21"), "tag_set\n")); // Windows paths compare without case.
        // Unsaved edits, a later save, another TIA process, another project, kind or target set all read in full.
        Check.Equal<string?>(null, cache.Find(Saved(modified: true), "tag_set\n"));
        Check.Equal<string?>(null, cache.Find(Saved("2026-11-10T10:00:01.0000000|Utc"), "tag_set\n"));
        Check.Equal<string?>(null, cache.Find(Saved("2026-11-10T10:00:00.0000000|Local"), "tag_set\n"));
        Check.Equal<string?>(null, cache.Find(Saved(process: 101), "tag_set\n"));
        Check.Equal<string?>(null, cache.Find(Saved(process: null), "tag_set\n"));
        Check.Equal<string?>(null, cache.Find(Saved(path: @"C:\p\Other.ap21"), "tag_set\n"));
        Check.Equal<string?>(null, cache.Find(Saved(), "source_upsert\nFC1"));
        Check.Equal<string?>(null, cache.Find(null!, "tag_set\n"));
        // The journal names why a read was not reused.
        Check.Equal<string?>(null, cache.MissReason(Saved(), "tag_set\n"));
        Check.Equal("saveStateChanged", cache.MissReason(Saved(modified: true), "tag_set\n"));
        Check.Equal("otherKind", cache.MissReason(Saved(), "source_upsert\nFC1"));
        cache.Clear();
        Check.Equal("noneKept", cache.MissReason(Saved(), "tag_set\n"));
        Check.Equal<string?>(null, cache.Find(Saved(), "tag_set\n"));
        return Task.CompletedTask;
    }

    internal static Task ProjectContentReadDuringAChangeIsNotKept()
    {
        var cache = new FingerprintContentCache<string>();
        Check.Equal(true, cache.Store(Saved(), Saved(), "tag_set\n", "old"));
        // Modified before or after the read, or saved during it: nothing is kept, and the earlier entry is gone too.
        Check.Equal(false, cache.Store(Saved(modified: true), Saved(), "tag_set\n", "new"));
        Check.Equal<string?>(null, cache.Find(Saved(), "tag_set\n"));
        Check.Equal(false, cache.Store(Saved(), Saved(modified: true), "tag_set\n", "new"));
        Check.Equal(false, cache.Store(Saved(), Saved("2026-11-10T10:00:05.0000000|Utc"), "tag_set\n", "new"));
        Check.Equal(false, cache.Store(Saved(process: null), Saved(process: null), "tag_set\n", "new"));
        Check.Equal(false, cache.Store(Saved(), Saved(), "tag_set\n", null!));
        Check.Equal<string?>(null, cache.Find(Saved(), "tag_set\n"));
        // One entry: a newer store replaces the earlier one.
        cache.Store(Saved(), Saved(), "tag_set\n", "a");
        cache.Store(Saved("2026-11-10T11:00:00.0000000|Utc"), Saved("2026-11-10T11:00:00.0000000|Utc"), "tag_set\n", "b");
        Check.Equal<string?>(null, cache.Find(Saved(), "tag_set\n"));
        Check.Equal("b", cache.Find(Saved("2026-11-10T11:00:00.0000000|Utc"), "tag_set\n"));
        return Task.CompletedTask;
    }

    internal static Task OnlyPreparedChangeStepsKeepProjectContent()
    {
        static bool Keeps(string operation, string? kind = null, string? mutation = null, string? changeId = null, string? admitted = null, string? admittedId = null) =>
            FingerprintContentRules.Keeps(operation, kind!, mutation!, changeId!, admitted!, admittedId!);
        const string id = "0123456789abcdef0123456789abcdef";
        Check.Equal(true, Keeps("change_prepare", kind: "tag_set"));
        Check.Equal(true, Keeps("change_status") && Keeps("session_status"));
        Check.Equal(true, Keeps("mutation_begin", mutation: "change_apply", changeId: id));
        Check.Equal(true, Keeps("mutation_dispatch", admitted: "change_apply", admittedId: id) && Keeps("mutation_end", admitted: "change_apply", admittedId: id));
        // Library changes, other admitted mutations and every other operation drop it.
        Check.Equal(false, Keeps("change_prepare", kind: "library_integrate") || Keeps("change_prepare"));
        Check.Equal(false, Keeps("mutation_begin", mutation: "change_apply", changeId: "lib-1") || Keeps("mutation_begin", mutation: "scratch_create")
            || Keeps("mutation_begin", mutation: "change_apply"));
        Check.Equal(false, Keeps("mutation_dispatch", admitted: "project_retrieve", admittedId: id) || Keeps("mutation_dispatch") || Keeps("mutation_end", admitted: "change_apply", admittedId: "lib-1"));
        foreach (string other in new[] { "block_read", "software_inspect", "project_open", "attach", "detach", "start", "watch_apply_native", "translation_stage", "plc_loadable_generate", "" })
            Check.Equal(false, Keeps(other, kind: "tag_set", mutation: "change_apply", changeId: id, admitted: "change_apply", admittedId: id));
        // The kind and the target blocks are part of what was read.
        Check.Equal(FingerprintContentRules.Variant("source_upsert", new[] { "Fc2", "FC1" }), FingerprintContentRules.Variant("source_upsert", new[] { "fc1", "FC2", "fc2" }));
        Check.Equal(false, FingerprintContentRules.Variant("source_upsert", new[] { "FC1" }) == FingerprintContentRules.Variant("source_upsert", new[] { "FC1", "FC2" }));
        Check.Equal(false, FingerprintContentRules.Variant("tag_set", null!) == FingerprintContentRules.Variant("tag_delete", null!));
        Check.Equal(false, FingerprintContentRules.Variant("source_upsert", new[] { "FC1" }) == FingerprintContentRules.Variant("source_upsert", new[] { "FC1" }, new[] { "FC1" }));
        return Task.CompletedTask;
    }

    // 15 December: six block_import_xml changes in a row, each on another block, read the whole project at every prepare.
    // A read without an inconsistent block serves every target set; with one, only the target set it was made for.
    internal static Task KeptProjectContentServesOtherTargetsWithoutInconsistentBlocks()
    {
        string fc1 = FingerprintContentRules.Variant("block_import_xml", new[] { "FC1" }), fc2 = FingerprintContentRules.Variant("block_import_xml", new[] { "FC2" });
        Check.Equal(true, FingerprintContentRules.ServesTargets(fc1, fc2, 0));
        Check.Equal(true, FingerprintContentRules.ServesTargets(fc1, fc1, 2));
        Check.Equal(false, FingerprintContentRules.ServesTargets(fc1, fc2, 1));
        Check.Equal(false, FingerprintContentRules.ServesTargets(null!, fc2, 1));
        // Kinds share the read except a tag-table import (block metadata only) and a library change (refuses inconsistent types).
        Check.Equal(FingerprintContentRules.ContentKind("source_upsert", false), FingerprintContentRules.ContentKind("block_import_xml", false));
        Check.Equal(false, FingerprintContentRules.ContentKind("tag_table_import", true) == FingerprintContentRules.ContentKind("tag_set", false));
        Check.Equal(false, FingerprintContentRules.ContentKind("library", false) == FingerprintContentRules.ContentKind("tag_set", false));
        return Task.CompletedTask;
    }

    // 15 December: a six-item source_upsert batch prepared every item for 148 s and again in the apply's preflight for 142 s.
    internal static Task BatchPreflightIsSkippedOnlyInTheSavedStateOfPreparation()
    {
        static string? Reason(bool on = true, string kind = "source_upsert", FingerprintSaveState? prepared = null, long preparedDrops = 3, FingerprintSaveState? now = null, long nowDrops = 3) =>
            FingerprintContentRules.BatchPreflightRunReason(on, kind, prepared ?? Saved(), preparedDrops, now ?? Saved(), nowDrops);
        Check.Equal<string?>(null, Reason());
        Check.Equal("reuseOff", Reason(on: false));
        Check.Equal("kindNotCovered", Reason(kind: "tag_create"));
        Check.Equal("unsavedAtPrepare", Reason(prepared: Saved(modified: true)));
        Check.Equal("unsavedAtPrepare", Reason(prepared: Saved(process: null)));
        Check.Equal("otherWorkerOperation", Reason(nowDrops: 4));
        Check.Equal("saveStateChanged", Reason(now: Saved(modified: true)));
        Check.Equal("saveStateChanged", Reason(now: Saved("2026-11-10T10:00:01.0000000|Utc")));
        Check.Equal("saveStateChanged", Reason(now: Saved(process: 101)));
        Check.Equal("saveStateChanged", FingerprintContentRules.BatchPreflightRunReason(true, "source_upsert", Saved(), 3, null!, 3));
        return Task.CompletedTask;
    }

    internal static Task PlcBaselineReusesOnlyTheCleanCompileOfTheUnchangedProject()
    {
        static Newtonsoft.Json.Linq.JObject Compile(int errors = 0, string target = Plc, bool truncated = false)
        {
            var messages = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["path"] = "Main (OB1)", ["state"] = "Warning", ["depth"] = 0, ["description"] = "Unused tag." });
            for (int i = 0; i < errors; i++) messages.Add(new Newtonsoft.Json.Linq.JObject { ["path"] = "", ["state"] = "Error", ["depth"] = 0, ["description"] = "Error " + i });
            return new Newtonsoft.Json.Linq.JObject { ["errorCount"] = errors, ["warningCount"] = 1, ["targets"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject {
                ["target"] = target, ["state"] = errors == 0 ? "Warning" : "Error", ["errorCount"] = errors, ["warningCount"] = 1, ["messagesTruncated"] = truncated, ["messages"] = messages }) };
        }
        static string? Refusal(bool on = true, string kind = "source_upsert", bool safety = false, string lastLeft = "c1", string plc = Plc,
            FingerprintSaveState? beforeCheckpoint = null, FingerprintSaveState? now = null, Action<PlcBaselineReuseRules.AppliedChange>? alter = null, bool none = false)
        {
            var previous = new PlcBaselineReuseRules.AppliedChange { ChangeId = "c1", Kind = "block_import_xml", State = "applied", Compilation = Compile(), LeftState = Saved() };
            alter?.Invoke(previous);
            return PlcBaselineReuseRules.Refusal(on, kind, safety, none ? null! : previous, lastLeft, plc, beforeCheckpoint ?? Saved(), now ?? Saved());
        }
        static void True(bool condition, string what) { if (!condition) throw new InvalidOperationException("Expected: " + what); }
        Check.Equal<string?>(null, Refusal());
        Check.Equal<string?>(null, Refusal(kind: "block_import_xml", alter: c => c.Kind = "source_upsert"));
        True(Refusal(on: false) != null, "off by default");
        True(Refusal(kind: "tag_table_import") != null && Refusal(kind: "hmi_classic_screen_edit") != null && Refusal(safety: true) != null, "kind not covered");
        True(Refusal(none: true) != null && Refusal(lastLeft: "c0") != null && Refusal(lastLeft: null!) != null, "not the change that last left the project");
        True(Refusal(alter: c => c.State = "rolled_back") != null && Refusal(alter: c => c.Kind = "safety_import_xml") != null && Refusal(alter: c => c.Safety = true) != null, "not an applied standard block change");
        True(Refusal(alter: c => c.Compilation = Compile(errors: 1)) != null, "errors keep a fresh compile");
        True(Refusal(alter: c => c.Compilation = Compile(truncated: true)) != null && Refusal(alter: c => c.Compilation = null!) != null, "incomplete or no compile");
        True(Refusal(plc: Plc + "2") != null, "another PLC");
        True(Refusal(beforeCheckpoint: Saved("2026-11-10T10:00:01.0000000|Utc")) != null && Refusal(beforeCheckpoint: Saved(modified: true)) != null
            && Refusal(beforeCheckpoint: Saved(process: 101)) != null, "saved or edited since");
        True(Refusal(now: Saved(modified: true)) != null, "unsaved after the checkpoint");
        var previous = new PlcBaselineReuseRules.AppliedChange { ChangeId = "c1", Kind = "block_import_xml", State = "applied", Compilation = Compile(), LeftState = Saved() };
        var reused = PlcBaselineReuseRules.Reused(previous);
        Check.Equal("c1", (string)reused["reusedFrom"]!["changeId"]!);
        // The reused baseline judges the next compile exactly like a fresh one: complete, same scope, nothing introduced.
        True(CompileBaselineRules.Compare(reused, Compile()).Value<bool>("verified"), "reused baseline compares");
        return Task.CompletedTask;
    }

    internal static Task NativeFingerprintValuesAndMissingProvidersStayDistinct()
    {
        var observed = EngineeringFingerprintRules.ReadBlockContent(false, false, true, false, Plc + "/blocks/User", () => "native:1");
        var changed = EngineeringFingerprintRules.ReadBlockContent(false, false, true, false, Plc + "/blocks/User", () => "native:2");
        var missing = EngineeringFingerprintRules.ReadBlockContent<string>(false, false, true, false, Plc + "/blocks/User", () => null!);
        Check.Equal("nativeFingerprints", observed.Mode);
        Check.Equal("native:1", observed.Payload);
        Check.Equal("native:2", changed.Payload);
        Check.Equal(false, observed.Payload == changed.Payload);
        Check.Equal("metadataNoNativeProvider", missing.Mode);
        Check.Equal<string?>(null, missing.Payload);
        // #221: an inconsistent bystander is metadata-only and never read; an inconsistent target still refuses.
        var bystander = EngineeringFingerprintRules.ReadBlockContent<string>(false, false, false, false, Plc + "/blocks/Broken", () => throw new InvalidOperationException("not read"), target: false);
        Check.Equal("inconsistentMetadataOnly", bystander.Mode);
        return Task.CompletedTask;
    }

    // 15 December: block_read and block_interface ran between consecutive block imports and each prepare read the whole PLC again.
    internal static Task PureReadsKeepProjectContentWithReuseOn()
    {
        foreach (string read in new[] { "block_read", "block_interface", "xref_query", "software_inspect", "tag_table_read", "hmi_classic_tag_tables", "hmi_classic_screen_capture" })
            Check.Equal(true, FingerprintContentRules.KeepsAcrossRead(read));
        // Writes, saves, opens, attaches and online operations still drop it.
        foreach (string? other in new[] { "project_save", "project_open", "attach", "detach", "start", "change_restore", "plc_loadable_generate", "project_archive", "watch_apply_native", "", null })
            Check.Equal(false, FingerprintContentRules.KeepsAcrossRead(other!));
        return Task.CompletedTask;
    }

    internal static Task IncrementalAfterFingerprintTakesOnlyUnchangedBystanders()
    {
        static Newtonsoft.Json.Linq.JObject Entry(string name = "FC1", string modified = "2026-12-15T07:25:00.0000000Z", bool consistent = true, int number = 1, string mode = "nativeFingerprints") =>
            new() { ["name"] = name, ["path"] = Plc + "/blocks/" + name, ["number"] = number, ["language"] = "LAD", ["modified"] = modified, ["protected"] = false,
                ["consistent"] = consistent, ["nativeSystemGroup"] = false, ["fingerprintMode"] = mode, ["fingerprints"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["id"] = "Code", ["value"] = "1" }) };
        static Newtonsoft.Json.Linq.JObject Now(Newtonsoft.Json.Linq.JObject entry) { var now = (Newtonsoft.Json.Linq.JObject)entry.DeepClone(); now.Remove("fingerprintMode"); now.Remove("fingerprints"); return now; }
        var admitted = Entry();
        Check.Equal(true, IncrementalFingerprintRules.Reuses(admitted, Now(admitted), target: false));
        Check.Equal(true, IncrementalFingerprintRules.Reuses(Entry(mode: "metadataNoNativeProvider"), Now(admitted), target: false));
        // A target, a block the change or its compile touched (new modification time, number, consistency), or one without an admitted native result reads again.
        Check.Equal(false, IncrementalFingerprintRules.Reuses(admitted, Now(admitted), target: true));
        Check.Equal(false, IncrementalFingerprintRules.Reuses(admitted, Now(Entry(modified: "2026-12-15T07:26:00.0000000Z")), target: false));
        Check.Equal(false, IncrementalFingerprintRules.Reuses(admitted, Now(Entry(number: 2)), target: false));
        Check.Equal(false, IncrementalFingerprintRules.Reuses(Entry(consistent: false, mode: "inconsistentMetadataOnly"), Now(Entry()), target: false));
        Check.Equal(false, IncrementalFingerprintRules.Reuses(null!, Now(admitted), target: false));
        // A new block has no admitted entry; the index is by path.
        var index = IncrementalFingerprintRules.Index(new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["blocks"] = new Newtonsoft.Json.Linq.JArray(admitted, Entry("FB2")) }));
        Check.Equal(2, index.Count);
        Check.Equal(false, index.ContainsKey(Plc + "/blocks/FC3"));
        return Task.CompletedTask;
    }
}
