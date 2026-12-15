using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Tests;

// source_upsert and type_source_upsert remove the temporary external source they generate from (TemporarySourceRules), the
// same call both apply methods make in OpennessSession.ChangeApply.cs. The external-source group is a list here.
internal static class TemporarySourceTests
{
    private sealed class Source(string name) { public string Name { get; } = name; }

    private sealed class Group
    {
        public List<Source> Sources { get; } = [new Source("UserSource")];
        public HashSet<string> Undeletable { get; } = new(StringComparer.Ordinal);
        public int ListingsBeforeFailure { get; set; } = int.MaxValue;

        public IEnumerable<Source> List()
        {
            if (ListingsBeforeFailure-- <= 0) throw new InvalidOperationException("The group is no longer accessible.");
            return Sources.ToList();
        }

        public void Delete(Source source)
        {
            if (Undeletable.Contains(source.Name)) throw new InvalidOperationException("TIA refused to delete " + source.Name + ".");
            Sources.Remove(source);
        }

        public string Names => string.Join(",", Sources.Select(s => s.Name));
    }

    // One apply's generation: creates the named source, then generates (optionally failing), as ApplySourceUpsert does.
    private static void Apply(Group group, string name, JArray readbacks, Exception? generationFailure = null, List<string>? seenAtGeneration = null) =>
        TemporarySourceRules.Run(name, group.List, s => s.Name, group.Delete, () =>
        {
            group.Sources.Add(new Source(name));
            seenAtGeneration?.Add(group.Names);
            if (generationFailure != null) throw generationFailure;
        }, readbacks.Add);

    private static JObject Row(JArray readbacks, int position = 0) => (JObject)readbacks[position];
    private static string Names(JToken? array) => string.Join(",", ((JArray)array!).Select(n => (string)n!));

    internal static Task NamesCarryTheBatchIndex()
    {
        Check.Equal("TiaMcp_0123abcd", TemporarySourceRules.Name("0123abcd", null));
        Check.Equal("TiaMcp_0123abcd_000", TemporarySourceRules.Name("0123abcd", 0));
        Check.Equal("TiaMcp_0123abcd_001", TemporarySourceRules.Name("0123abcd", 1));
        Check.Equal("TiaMcp_0123abcd_012", TemporarySourceRules.Name("0123abcd", 12));
        return Task.CompletedTask;
    }

    // The source exists while blocks are generated from it and is gone afterwards; the user's own source stays.
    internal static Task SuccessRemovesTheSourceAfterGeneration()
    {
        var group = new Group();
        var readbacks = new JArray();
        var seen = new List<string>();
        Apply(group, "TiaMcp_c1", readbacks, seenAtGeneration: seen);
        Check.Equal("UserSource,TiaMcp_c1", seen.Single());
        Check.Equal("UserSource", group.Names);
        Check.Equal(1, readbacks.Count);
        Check.Equal(TemporarySourceRules.Role, Row(readbacks).Value<string>("role"));
        Check.Equal("TiaMcp_c1", Row(readbacks).Value<string>("name"));
        Check.Equal("TiaMcp_c1", Names(Row(readbacks)["removed"]));
        Check.Equal("", Names(Row(readbacks)["leftInProject"]));
        Check.Equal(null, Row(readbacks)["warning"]);
        Check.Equal(TemporarySourceRules.RemovedStage, TemporarySourceRules.Stage(readbacks));
        return Task.CompletedTask;
    }

    // Batch items _000 and _001 each remove their own source; the parent reports both rows with their index.
    internal static Task BatchItemsRemoveTheirOwnSources()
    {
        var group = new Group();
        var parent = new JArray();
        for (int index = 0; index < 2; index++)
        {
            var member = new JArray();
            var seen = new List<string>();
            Apply(group, TemporarySourceRules.Name("c2", index), member, seenAtGeneration: seen);
            // Item 1 is generated after item 0's source was already removed.
            Check.Equal(index == 0 ? "UserSource,TiaMcp_c2_000" : "UserSource,TiaMcp_c2_001", seen.Single());
            TemporarySourceRules.Collect(member, parent, index);
        }
        Check.Equal("UserSource", group.Names);
        Check.Equal(2, parent.Count);
        Check.Equal("TiaMcp_c2_000|0", Row(parent, 0).Value<string>("name") + "|" + Row(parent, 0).Value<int>("index"));
        Check.Equal("TiaMcp_c2_001|1", Row(parent, 1).Value<string>("name") + "|" + Row(parent, 1).Value<int>("index"));
        Check.Equal("TiaMcp_c2_001", Names(Row(parent, 1)["removed"]));
        Check.Equal(TemporarySourceRules.RemovedStage, TemporarySourceRules.Stage(parent));
        // Rows of other roles stay with the member.
        var other = new JArray(new JObject { ["role"] = "batch-items-applied" });
        TemporarySourceRules.Collect(other, parent, 2);
        Check.Equal(2, parent.Count);
        return Task.CompletedTask;
    }

    // A generation that fails (a syntax error in the source) still removes the source, and its own exception surfaces unchanged.
    internal static Task FailingGenerationStillRemovesTheSource()
    {
        var group = new Group();
        var readbacks = new JArray();
        var failure = new InvalidOperationException("Syntax error in line 12.");
        Exception? caught = null;
        try { Apply(group, "TiaMcp_c3", readbacks, failure); }
        catch (Exception error) { caught = error; }
        Check.Equal(true, ReferenceEquals(failure, caught));
        Check.Equal("UserSource", group.Names);
        Check.Equal("TiaMcp_c3", Names(Row(readbacks)["removed"]));
        Check.Equal(TemporarySourceRules.RemovedStage, TemporarySourceRules.Stage(readbacks));

        // A batch whose item 1 fails: item 0's and item 1's sources are both gone, and the parent reports both.
        group = new Group();
        var parent = new JArray();
        caught = null;
        for (int index = 0; index < 2 && caught == null; index++)
        {
            var member = new JArray();
            try { Apply(group, TemporarySourceRules.Name("c4", index), member, index == 1 ? failure : null); }
            catch (Exception error) { caught = error; }
            finally { TemporarySourceRules.Collect(member, parent, index); }
        }
        Check.Equal(true, ReferenceEquals(failure, caught));
        Check.Equal("UserSource", group.Names);
        Check.Equal("TiaMcp_c4_000,TiaMcp_c4_001", string.Join(",", parent.Select(r => (string)r["name"]!)));
        Check.Equal(TemporarySourceRules.RemovedStage, TemporarySourceRules.Stage(parent));

        // A creation that fails before any source exists leaves nothing to remove and records no stage.
        group = new Group();
        readbacks = new JArray();
        try { TemporarySourceRules.Run("TiaMcp_c5", group.List, s => s.Name, group.Delete, () => throw failure, readbacks.Add); }
        catch (InvalidOperationException) { }
        Check.Equal("UserSource", group.Names);
        Check.Equal("", Names(Row(readbacks)["removed"]) + Names(Row(readbacks)["leftInProject"]));
        Check.Equal(null, TemporarySourceRules.Stage(readbacks));
        return Task.CompletedTask;
    }

    // A source TIA refuses to delete is reported by name and never thrown, on success and behind a generation failure.
    internal static Task FailedRemovalIsRecordedNotThrown()
    {
        var group = new Group();
        group.Undeletable.Add("TiaMcp_c6");
        var readbacks = new JArray();
        Apply(group, "TiaMcp_c6", readbacks);
        Check.Equal("UserSource,TiaMcp_c6", group.Names);
        Check.Equal("", Names(Row(readbacks)["removed"]));
        Check.Equal("TiaMcp_c6", Names(Row(readbacks)["leftInProject"]));
        Check.Equal("TIA refused to delete TiaMcp_c6.", Row(readbacks)["deleteFailures"]![0]!.Value<string>("failure"));
        Check.Equal(true, Row(readbacks).Value<string>("warning")!.Contains("TiaMcp_c6", StringComparison.Ordinal));
        Check.Equal(TemporarySourceRules.LeftStage, TemporarySourceRules.Stage(readbacks));

        group = new Group();
        group.Undeletable.Add("TiaMcp_c7");
        readbacks = new JArray();
        var failure = new InvalidOperationException("Syntax error in line 3.");
        Exception? caught = null;
        try { Apply(group, "TiaMcp_c7", readbacks, failure); }
        catch (Exception error) { caught = error; }
        Check.Equal(true, ReferenceEquals(failure, caught));
        Check.Equal("TiaMcp_c7", Names(Row(readbacks)["leftInProject"]));

        // A group that can no longer be listed after generation: the change's source counts as left.
        group = new Group { ListingsBeforeFailure = 1 };
        readbacks = new JArray();
        caught = null;
        try { Apply(group, "TiaMcp_c8", readbacks, failure); }
        catch (Exception error) { caught = error; }
        Check.Equal(true, ReferenceEquals(failure, caught));
        Check.Equal("The group is no longer accessible.", Row(readbacks).Value<string>("listFailure"));
        Check.Equal("TiaMcp_c8", Names(Row(readbacks)["leftInProject"]));
        Check.Equal(TemporarySourceRules.LeftStage, TemporarySourceRules.Stage(readbacks));

        // In a batch, one item's leftover decides the parent's stage.
        var parent = new JArray();
        TemporarySourceRules.Collect(new JArray(new JObject { ["role"] = TemporarySourceRules.Role, ["removed"] = new JArray("TiaMcp_c9_000"), ["leftInProject"] = new JArray() }), parent, 0);
        TemporarySourceRules.Collect(new JArray(new JObject { ["role"] = TemporarySourceRules.Role, ["removed"] = new JArray(), ["leftInProject"] = new JArray("TiaMcp_c9_001") }), parent, 1);
        Check.Equal(TemporarySourceRules.LeftStage, TemporarySourceRules.Stage(parent));
        // Neither stage reads as a project change or a readback to the milestones.
        var milestones = ChangeMilestoneRules.From("prepared", new JArray(TemporarySourceRules.RemovedStage, TemporarySourceRules.LeftStage), null);
        Check.Equal("pending", (string)milestones["milestones"]!.Single(m => (string)m["milestone"]! == "projectChanged")["status"]!);
        return Task.CompletedTask;
    }

    // A block XML import that TIA refused and whose targets re-exported unchanged (VerifyRefusedBlockImport) reads as
    // checkpointed but not changed, and its stage is not taken for a readback of a change.
    internal static Task RefusedImportReadsAsNotChanged()
    {
        var view = ChangeMilestoneRules.From("not_applied", new JArray("prechange_project_saved", "recovery_archive_created", "baseline_compile_finished",
            "block_import_refused_targets_unchanged", "change_finished_with_failure"), null);
        string Status(string name) => (string)view["milestones"]!.Single(m => (string)m["milestone"]! == name)["status"]!;
        Check.Equal("done", Status("recoveryArchiveCreated"));
        Check.Equal("notReached", Status("projectChanged"));
        Check.Equal("notReached", Status("readbackVerified"));
        Check.Equal("The change failed before the project was changed; prepare a new change.", (string)view["summary"]!);
        // A failure that may have written keeps counting the archive stage as reached.
        var unresolved = ChangeMilestoneRules.From("recovery_required", new JArray("prechange_project_saved", "recovery_archive_created", "baseline_compile_finished",
            "change_finished_with_failure"), null);
        Check.Equal("done", (string)unresolved["milestones"]!.Single(m => (string)m["milestone"]! == "projectChanged")["status"]!);
        return Task.CompletedTask;
    }

    internal static Task RefusedImportRestoreRoutes()
    {
        var finished = new JArray("recovery_archive_created", ChangeMilestoneRules.RefusedImportUnchangedStage, "change_finished_with_failure");
        var stages = new JArray("recovery_archive_created", "change_finished_with_failure");
        Check.Equal("recheck", ChangeMilestoneRules.RefusedImportRestoreRoute("recovery_required", true, stages));
        Check.Equal("readback", ChangeMilestoneRules.RefusedImportRestoreRoute("not_applied", true, finished));
        Check.Equal<string?>(null, ChangeMilestoneRules.RefusedImportRestoreRoute("not_applied", true, stages));
        Check.Equal<string?>(null, ChangeMilestoneRules.RefusedImportRestoreRoute("recovery_required", false, stages));
        Check.Equal<string?>(null, ChangeMilestoneRules.RefusedImportRestoreRoute("applied", true, stages));
        // A refused block_import_xml batch whose written items were imported again and read back is a readback too.
        var rolledBack = new JArray("recovery_archive_created", ChangeMilestoneRules.BatchImportRolledBackStage, "change_finished_with_failure");
        Check.Equal("readback", ChangeMilestoneRules.RefusedImportRestoreRoute("rolled_back", true, rolledBack));
        Check.Equal<string?>(null, ChangeMilestoneRules.RefusedImportRestoreRoute("rolled_back", true, stages));
        // An attached instance only rechecks or reads back; a worker-owned one may go on to the retrieval after a recheck.
        Check.Equal(true, ChangeMilestoneRules.AdmitsArchiveRetrieval(null, false));
        Check.Equal(true, ChangeMilestoneRules.AdmitsArchiveRetrieval("recheck", true));
        Check.Equal(false, ChangeMilestoneRules.AdmitsArchiveRetrieval("recheck", false));
        Check.Equal(false, ChangeMilestoneRules.AdmitsArchiveRetrieval("readback", true));
        return Task.CompletedTask;
    }

    // 15 December 2026: a block_import_xml batch refused at items[2] after items 0..1 were imported. Which batches the failed apply rolls back in place.
    internal static Task RefusedBatchImportRollbackPlans()
    {
        static BatchImportRollbackRules.Member Item(bool dispatched, bool returned, string[] names, string[]? backedUp = null) =>
            new() { Dispatched = dispatched, Returned = returned, BlockNames = names, BackedUpBlocks = backedUp ?? names };
        var field = BatchImportRollbackRules.Decide(new[] { Item(true, true, new[] { "FB1" }), Item(true, true, new[] { "FB2", "FB3" }), Item(true, false, new[] { "FB4" }), Item(false, false, new[] { "FC5" }) });
        Check.Equal<string?>(null, field.Refusal);
        Check.Equal(2, field.RefusedIndex);
        Check.Equal("0,1", string.Join(",", field.Written));
        // Refused at the first item: nothing to import again, the read-back decides (not_applied).
        var first = BatchImportRollbackRules.Decide(new[] { Item(true, false, new[] { "FB1" }), Item(false, false, new[] { "FB2" }) });
        Check.Equal<string?>(null, first.Refusal);
        Check.Equal(0, first.Written.Length);
        // A written item that created a block has no before-export: not covered, the change stays recovery_required.
        var created = BatchImportRollbackRules.Decide(new[] { Item(true, true, new[] { "FB1", "FC9" }, new[] { "FB1" }), Item(true, false, new[] { "FB2" }) });
        Check.Equal(true, created.Refusal?.Contains("FC9", StringComparison.Ordinal) == true);
        // Every item returned (the failure came after the writes), or items out of order: not covered.
        Check.Equal(true, BatchImportRollbackRules.Decide(new[] { Item(true, true, new[] { "FB1" }), Item(true, true, new[] { "FB2" }) }).Refusal != null);
        Check.Equal(true, BatchImportRollbackRules.Decide(new[] { Item(true, true, new[] { "FB1" }), Item(true, false, new[] { "FB2" }), Item(true, true, new[] { "FB3" }) }).Refusal != null);
        return Task.CompletedTask;
    }
}
