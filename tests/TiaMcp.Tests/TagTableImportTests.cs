using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Core.Engineering;
using TiaMcp.Openness.V21;
using TagException = TiaMcp.Openness.V21.BridgeException;

namespace TiaMcp.Tests;

internal static class TagTableImportTests
{
    static XElement Table(params XElement[] tags) => new("SW.Tags.PlcTagTable", new XAttribute("ID", "0"),
        new XElement("AttributeList", new XElement("Name", "Signals")), new XElement("ObjectList", tags));
    static XElement Tag(string name, string address = "%M0.0") => new("SW.Tags.PlcTag", new XAttribute("ID", "1"), new XAttribute("CompositionName", "Tags"),
        new XElement("AttributeList", new XElement("Name", name), new XElement("DataTypeName", "Bool"), new XElement("LogicalAddress", address)));

    internal static async Task ReadbackAndPreservation()
    {
        var before = Table(Tag("Existing")); var request = Table(Tag("Existing"), Tag("Added", "%M0.1"));
        var after = Table(Tag("Existing"), Tag("Added", "%M0.1"));
        TagTableImportRules.Verify(before, request, after);
        var omission = await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.RequireExistingMembers(before, Table(Tag("Added", "%M0.1")))));
        Check.Equal("TagScopeMismatch", omission.Code);
        var missing = await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.Verify(before, request, Table(Tag("Added", "%M0.1")))));
        Check.Equal("ImportVerificationFailed", missing.Code);
        var drift = await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.Verify(before, request, Table(Tag("Existing", "%M4.0"), Tag("Added", "%M0.1")))));
        Check.Equal("NativePreservationMismatch", drift.Code);
        await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.Verify(before, request, Table(Tag("Existing"), Tag("Added", "%M0.2")))));
        await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.Verify(before, request, Table(Tag("Existing"), Tag("Added(1)", "%M0.1")))));
        var comment = new XElement("ObjectList", new XElement("MultilingualText", new XAttribute("CompositionName", "Comment"),
            new XElement("ObjectList", new XElement("MultilingualTextItem", new XAttribute("CompositionName", "Items"),
                new XElement("AttributeList", new XElement("Culture", "en-GB"), new XElement("Text", "Expected comment"))))));
        request.Element("ObjectList")!.Elements().Last().Add(comment);
        after.Element("ObjectList")!.Elements().Last().Add(new XElement(comment));
        TagTableImportRules.Verify(before, request, after);
        after.Descendants("Text").Single().Value = "Changed comment";
        await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.Verify(before, request, after)));
        var tableComment = new XElement(comment.Elements().Single());
        var titledBefore = Table(Tag("Existing")); titledBefore.Element("ObjectList")!.Add(new XElement(tableComment));
        var titledAfter = Table(Tag("Existing"), Tag("Added", "%M0.1")); titledAfter.Element("ObjectList")!.Add(new XElement(tableComment));
        var plainRequest = Table(Tag("Existing"), Tag("Added", "%M0.1"));
        TagTableImportRules.Verify(titledBefore, plainRequest, titledAfter);
        titledAfter.Descendants("Text").Single().Value = "Unexpected table change";
        await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.Verify(titledBefore, plainRequest, titledAfter)));
        plainRequest.Element("ObjectList")!.Add(new XElement(tableComment));
        await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.Verify(before, plainRequest, titledAfter)));
        var hidden = Table(new XElement("SW.Blocks.FB", new XElement("AttributeList", new XElement("Name", "Hidden"))));
        await Check.ThrowsAsync<TagException>(() => Task.Run(() => TagTableImportRules.Validate(new XDocument(new XElement("Document", hidden)))));
    }

    internal static Task ContentFingerprint()
    {
        var first = Table(Tag("One"), Tag("Two", "%M1.0"));
        var reordered = Table(Tag("Two", "%M1.0"), Tag("One"));
        reordered.DescendantsAndSelf().Attributes("ID").ToList().ForEach(a => a.Value = "999");
        Check.Equal(TagTableImportRules.Canonical(first), TagTableImportRules.Canonical(reordered));
        reordered.Descendants("LogicalAddress").First().Value = "%M2.0";
        Check.Equal(false, TagTableImportRules.Canonical(first) == TagTableImportRules.Canonical(reordered));
        return Task.CompletedTask;
    }

    static JObject Compile(params string[] problems)
    {
        var messages = new JArray(new JObject { ["state"] = problems.Length > 0 ? "Error" : "Success", ["depth"] = 0, ["path"] = "UnrelatedBlock", ["description"] = "" });
        foreach (string problem in problems) messages.Add(new JObject { ["state"] = "Error", ["depth"] = 1, ["path"] = "4", ["description"] = problem });
        messages.Add(new JObject { ["state"] = problems.Length > 0 ? "Error" : "Information", ["depth"] = 0, ["path"] = null,
            ["description"] = $"Compiling finished (errors: {problems.Length}; warnings: 0)" });
        return new JObject { ["errorCount"] = problems.Length, ["warningCount"] = 0, ["targets"] = new JArray(new JObject {
            ["target"] = "/plc/Fixture", ["state"] = problems.Length > 0 ? "Error" : "Success", ["errorCount"] = problems.Length,
            ["warningCount"] = 0, ["messagesTruncated"] = false, ["messages"] = messages }) };
    }

    internal static Task CompileDelta()
    {
        Check.Equal(true, TagTableImportRules.NoNewCompileProblems(Compile("Existing error"), Compile("Existing error")));
        Check.Equal(true, TagTableImportRules.NoNewCompileProblems(Compile("Existing error"), Compile()));
        Check.Equal(false, TagTableImportRules.NoNewCompileProblems(Compile("Existing error"), Compile("New error")));
        Check.Equal(false, TagTableImportRules.NoNewCompileProblems(Compile("Existing error"), Compile("Existing error", "Existing error")));
        var truncated = Compile("Existing error"); truncated["targets"]![0]!["messagesTruncated"] = true;
        Check.Equal(false, TagTableImportRules.NoNewCompileProblems(truncated, Compile("Existing error")));
        var moved = Compile("Existing error"); moved["targets"]![0]!["messages"]![0]!["path"] = "DifferentBlock";
        Check.Equal(false, TagTableImportRules.NoNewCompileProblems(Compile("Existing error"), moved));
        var incomplete = Compile("Existing error"); ((JArray)incomplete["targets"]![0]!["messages"]!).RemoveAt(1);
        Check.Equal(false, TagTableImportRules.NoNewCompileProblems(incomplete, incomplete));
        var otherTarget = Compile("Existing error"); otherTarget["targets"]![0]!["target"] = "/plc/Other";
        Check.Equal(false, TagTableImportRules.NoNewCompileProblems(Compile("Existing error"), otherTarget));
        return Task.CompletedTask;
    }

    internal static Task CompileBaselineClassification()
    {
        var unchanged = CompileBaselineRules.Compare(Compile("Duplicate IP", "Other device"), Compile("Duplicate IP", "Other device"));
        Check.Equal(true, unchanged.Value<bool>("verified"));
        Check.Equal(2, unchanged.Value<int>("existingCount"));
        var resolved = CompileBaselineRules.Compare(Compile("Duplicate IP", "Other device"), Compile("Duplicate IP"));
        Check.Equal(true, resolved.Value<bool>("verified"));
        Check.Equal(1, resolved.Value<int>("resolvedCount"));
        Check.Equal("Other device", resolved["resolved"]![0]![1]!.Value<string>());
        var introduced = CompileBaselineRules.Compare(Compile("Duplicate IP"), Compile("Duplicate IP", "Target error"));
        Check.Equal(false, introduced.Value<bool>("verified"));
        Check.Equal(true, introduced.Value<bool>("complete"));
        Check.Equal("Target error", introduced["introduced"]![0]![1]!.Value<string>());
        var worsened = CompileBaselineRules.Compare(Compile("Duplicate IP"), Compile("Duplicate IP", "Duplicate IP"));
        Check.Equal(1, worsened.Value<int>("introducedCount"));
        var otherTarget = Compile("Duplicate IP"); otherTarget["targets"]![0]!["target"] = "/plc/Other";
        var scope = CompileBaselineRules.Compare(Compile("Duplicate IP"), otherTarget);
        Check.Equal(false, scope.Value<bool>("scopeUnchanged"));
        Check.Equal(false, scope.Value<bool>("verified"));
        // Accepts: a new error fails, a clean compile passes, and a new warning beside an unchanged error passes.
        Check.Equal(false, CompileBaselineRules.Accepts(Compile("Duplicate IP"), Compile("Duplicate IP", "Target error"), introduced));
        Check.Equal(true, CompileBaselineRules.Accepts(Compile("Duplicate IP"), Compile(), CompileBaselineRules.Compare(Compile("Duplicate IP"), Compile())));
        var warned = Compile("Duplicate IP", "New warning");
        warned["targets"]![0]!["messages"]![2]!["state"] = "Warning";
        foreach (var node in new[] { warned, (JObject)warned["targets"]![0]! }) { node["errorCount"] = 1; node["warningCount"] = 1; }
        warned["targets"]![0]!["messages"]!.Last!["description"] = "Compiling finished (errors: 1; warnings: 1)";
        var warning = CompileBaselineRules.Compare(Compile("Duplicate IP"), warned);
        Check.Equal(false, warning.Value<bool>("verified"));
        Check.Equal(0, warning.Value<int>("introducedErrorCount"));
        Check.Equal(true, CompileBaselineRules.Accepts(Compile("Duplicate IP"), warned, warning));
        Check.Equal(false, CompileBaselineRules.Accepts(Compile("Duplicate IP"), Compile("Duplicate IP"), CompileBaselineRules.Compare(null, Compile("Duplicate IP"))));
        return Task.CompletedTask;
    }

    // The decision log is a record of an applied change: no file-system failure of its append may fail the change.
    internal static Task IntentLogWriteFailuresNeverFailAnAppliedChange()
    {
        Check.Equal(true, IntentRules.IsLogWriteFailure(new IOException("disk full")));
        Check.Equal(true, IntentRules.IsLogWriteFailure(new DirectoryNotFoundException()));
        Check.Equal(true, IntentRules.IsLogWriteFailure(new UnauthorizedAccessException("read-only")));
        Check.Equal(false, IntentRules.IsLogWriteFailure(new InvalidOperationException()));
        Check.Equal(false, IntentRules.IsLogWriteFailure(new ArgumentException()));
        // The two cases the TODO named, as the file system raises them: a read-only log and a directory in its place.
        string directory = Path.Combine(Path.GetTempPath(), "intent-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string log = Path.Combine(directory, "intent-decisions.jsonl");
            File.WriteAllText(log, "");
            File.SetAttributes(log, FileAttributes.ReadOnly);
            Exception? readOnly = null;
            try { File.AppendAllLines(log, ["x"]); } catch (Exception error) { readOnly = error; }
            File.SetAttributes(log, FileAttributes.Normal);
            File.Delete(log);
            Directory.CreateDirectory(log);
            Exception? occupied = null;
            try { File.AppendAllLines(log, ["x"]); } catch (Exception error) { occupied = error; }
            Check.Equal(true, readOnly is not null && IntentRules.IsLogWriteFailure(readOnly));
            Check.Equal(true, occupied is not null && IntentRules.IsLogWriteFailure(occupied));
        }
        finally { Directory.Delete(directory, true); }
        return Task.CompletedTask;
    }

    // TIA reports a warning only for an object it recompiles, so a warning of another object is revealed, not introduced.
    internal static Task WarningsOutsideTheChangesOwnObjectsAreRevealed()
    {
        static JObject Result(params (string State, string Object, string Text)[] findings)
        {
            var messages = new JArray();
            foreach (var group in findings.GroupBy(f => f.Object))
            {
                messages.Add(new JObject { ["depth"] = 0, ["path"] = "PLC_1", ["state"] = group.First().State, ["description"] = "" });
                messages.Add(new JObject { ["depth"] = 1, ["path"] = "Program blocks", ["state"] = group.First().State, ["description"] = "" });
                messages.Add(new JObject { ["depth"] = 2, ["path"] = group.Key, ["state"] = group.First().State, ["description"] = "" });
                foreach (var finding in group) messages.Add(new JObject { ["depth"] = 3, ["path"] = "3", ["state"] = finding.State, ["description"] = finding.Text });
            }
            int errors = findings.Count(f => f.State == "Error"), warnings = findings.Length - errors;
            return new JObject { ["errorCount"] = errors, ["warningCount"] = warnings, ["targets"] = new JArray(new JObject {
                ["target"] = "/plc/PLC_1", ["state"] = errors > 0 ? "Error" : warnings > 0 ? "Warning" : "Success", ["errorCount"] = errors, ["warningCount"] = warnings, ["messagesTruncated"] = false, ["messages"] = messages }) };
        }
        var before = Result();
        var after = Result(("Warning", "Belt (DB85)", "MaxSpeed too large"), ("Warning", "Gate (FC1)", "Accuracy may be lost"));
        // Without declared own objects nothing changes: both are introduced.
        var plain = CompileBaselineRules.Compare(before, after);
        Check.Equal(2, plain.Value<int>("introducedCount"));
        Check.Equal(0, plain.Value<int>("revealedCount"));
        Check.Equal(false, plain.Value<bool>("verified"));
        // The change wrote Gate: its warning is introduced, the other object's warning is revealed.
        var own = CompileBaselineRules.Compare(before, after, new[] { "gate" });
        Check.Equal(1, own.Value<int>("introducedCount"));
        Check.Equal("Accuracy may be lost", own["introduced"]![0]![1]!.Value<string>());
        Check.Equal(1, own.Value<int>("revealedCount"));
        Check.Equal("MaxSpeed too large", own["revealed"]![0]![1]!.Value<string>());
        Check.Equal(CompileBaselineRules.RevealedNote, own.Value<string>("revealedNote"));
        Check.Equal(false, own.Value<bool>("verified"));
        // A change that wrote neither (a tag table) has only revealed warnings and stays verified.
        var other = CompileBaselineRules.Compare(before, after, new[] { "Tags" });
        Check.Equal(0, other.Value<int>("introducedCount"));
        Check.Equal(2, other.Value<int>("revealedCount"));
        Check.Equal(true, other.Value<bool>("verified"));
        // "Gate" does not own "GateKeeper (FC2)", and a plain name segment matches exactly.
        var prefix = CompileBaselineRules.Compare(before, Result(("Warning", "GateKeeper (FC2)", "W"), ("Warning", "Tags", "T")), new[] { "Gate", "Tags" });
        Check.Equal(1, prefix.Value<int>("revealedCount"));
        Check.Equal("W", prefix["revealed"]![0]![1]!.Value<string>());
        Check.Equal("T", prefix["introduced"]![0]![1]!.Value<string>());
        // An error in another object is never revealed: it is introduced and fails the change.
        var error = CompileBaselineRules.Compare(before, Result(("Error", "Belt (DB85)", "Tag not found")), new[] { "Tags" });
        Check.Equal(1, error.Value<int>("introducedErrorCount"));
        Check.Equal(0, error.Value<int>("revealedCount"));
        Check.Equal(false, error.Value<bool>("verified"));
        Check.Equal(false, CompileBaselineRules.Accepts(before, Result(("Error", "Belt (DB85)", "Tag not found")), error));
        // An existing warning stays existing whoever owns it.
        var same = CompileBaselineRules.Compare(after, after, new[] { "Tags" });
        Check.Equal(2, same.Value<int>("existingCount"));
        Check.Equal(0, same.Value<int>("revealedCount"));
        return Task.CompletedTask;
    }

    internal static Task SourceRefreshParts()
    {
        static string Block(string number, string member, string code) =>
            $"<Document><SW.Blocks.FC ID=\"0\"><AttributeList><Interface><Sections><Section Name=\"Input\"><Member Name=\"{member}\" Datatype=\"Bool\" /></Section></Sections></Interface>" +
            $"<Number>{number}</Number><ProgrammingLanguage>SCL</ProgrammingLanguage></AttributeList><ObjectList><SW.Blocks.CompileUnit ID=\"3\"><AttributeList><NetworkSource>{code}</NetworkSource></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>";
        var before = SourceRefreshRules.Parts(Block("1", "a", "x"));
        var reserialized = SourceRefreshRules.Parts(Block("1", "a", "x").Replace("ID=\"3\"", "ID=\"9\""));
        Check.Equal(before.Interface, reserialized.Interface);
        Check.Equal(before.Body, reserialized.Body);
        Check.Equal("1", before.Number);
        Check.Equal(false, before.Interface == SourceRefreshRules.Parts(Block("1", "b", "x")).Interface);
        Check.Equal(before.Body, SourceRefreshRules.Parts(Block("1", "b", "x")).Body);
        Check.Equal(false, before.Body == SourceRefreshRules.Parts(Block("1", "a", "y")).Body);
        Check.Equal(false, before.Body == SourceRefreshRules.Parts(Block("2", "a", "x")).Body);
        var spaced = SourceRefreshRules.Parts(Block("1", "a", "x").Replace("<NetworkSource>x</NetworkSource>", "<NetworkSource><Blank Num=\"2\" UId=\"7\" />x</NetworkSource>"));
        Check.Equal(before.Body, spaced.Body);
        Check.Equal(false, before.Formatted == spaced.Formatted);
        return Task.CompletedTask;
    }

    internal static Task UnresolvedSymbols()
    {
        var compile = Compile("Tag \"UnresolvedFlag\" not defined.", "Data type 'Int' cannot be converted implicitly into data type 'Bool'.");
        var symbols = UnresolvedSymbolRules.From(compile);
        Check.Equal(1, symbols.Count);
        Check.Equal("Tag", symbols[0]!["kind"]!.Value<string>());
        Check.Equal("UnresolvedFlag", symbols[0]!["name"]!.Value<string>());
        Check.Equal("UnrelatedBlock", symbols[0]!["location"]![0]!.Value<string>());
        Check.Equal(0, UnresolvedSymbolRules.From(Compile()).Count);
        return Task.CompletedTask;
    }

    internal static async Task ConfirmedIntent()
    {
        var intent = JObject.Parse("""{"decisions":[{"id":"door-reset","source":"user, 7 Nov","statement":"Reset is only allowed with the door closed.","target":"Servos","symbols":["Reset","DoorOpen"]}],"observedFacts":["Drive1 telegram 1 at byte 256"],"assumptions":["SS1 ramp time is set in the drive"]}""");
        var recorded = IntentRules.Normalize(intent);
        Check.Equal("door-reset", recorded["decisions"]![0]!["id"]!.Value<string>());
        Check.Equal(true, recorded["verificationScope"]!["machineSafetyBehavior"]!.Value<string>()!.StartsWith("Not verified", StringComparison.Ordinal));
        var earlier = new[] { JObject.Parse("""{"id":"door-reset","changeId":"c1","statement":"Reset is only allowed with the door closed.","target":"Servos"}""") };
        IntentRules.Compare(recorded, earlier);
        Check.Equal(1, ((JArray)recorded["previouslyConfirmed"]!).Count);
        Check.Equal(0, ((JArray)recorded["conflicts"]!).Count);
        var changed = IntentRules.Normalize(JObject.Parse("""{"decisions":[{"id":"door-reset","source":"user","statement":"Reset is always allowed.","target":"Servos"}]}"""));
        IntentRules.Compare(changed, earlier);
        Check.Equal("c1", changed["conflicts"]![0]!["earlierChangeId"]!.Value<string>());
        await Check.ThrowsAsync<TiaMcp.Openness.V21.BridgeException>(() => Task.Run(() => IntentRules.Normalize(JObject.Parse("""{"decisions":[{"id":"a","source":"u"}]}"""))));
        await Check.ThrowsAsync<TiaMcp.Openness.V21.BridgeException>(() => Task.Run(() => IntentRules.Normalize(JObject.Parse("""{"guess":"door switch is probably X1"}"""))));
    }

    internal static Task ChangeMilestones()
    {
        static JArray Stages(params string[] s) => new(s);
        var done = ChangeMilestoneRules.From("applied", Stages("prechange_project_saved", "recovery_archive_created", "baseline_compile_finished", "mutation_applied", "compile_finished", "changed_project_saved"),
            new JObject { ["compilerSucceeded"] = false });
        Check.Equal(true, done.Value<bool>("projectEditComplete"));
        Check.Equal(true, done.Value<string>("summary")!.Contains("still has compiler errors"));
        var failed = ChangeMilestoneRules.From("recovery_required", Stages("prechange_project_saved", "recovery_archive_created", "mutation_applied", "compile_finished", "change_finished_with_failure"),
            new JObject { ["compilerSucceeded"] = false });
        Check.Equal(false, failed.Value<bool>("projectEditComplete"));
        Check.Equal("notReached", failed["milestones"]!.Single(m => m.Value<string>("milestone") == "saved")!.Value<string>("status"));
        var prepared = ChangeMilestoneRules.From("prepared", Stages(), null);
        Check.Equal(false, prepared.Value<bool>("projectEditComplete"));
        Check.Equal(true, prepared.Value<string>("summary")!.StartsWith("Prepared only", StringComparison.Ordinal));
        var notApplied = ChangeMilestoneRules.From("not_applied", Stages("change_finished_with_failure"), null);
        Check.Equal(true, notApplied.Value<string>("summary")!.StartsWith("The change failed before the project was changed", StringComparison.Ordinal));
        // readbackVerified reports what ran: a verified stage (also one after the save), no readback for a compile, or none recorded.
        static string Readback(JObject progress) => progress["milestones"]!.Single(m => m.Value<string>("milestone") == "readbackVerified").Value<string>("status")!;
        string[] head = ["prechange_project_saved", "recovery_archive_created"];
        Check.Equal("done", Readback(ChangeMilestoneRules.From("applied", Stages([.. head, "mutation_applied", "attribute_readback_verified", "changed_project_saved"]), null)));
        Check.Equal("done", Readback(ChangeMilestoneRules.From("applied", Stages([.. head, "mutation_applied", "compile_finished", "changed_project_saved", "source_blocks_verified_after_save"]), new JObject { ["compilerSucceeded"] = true })));
        Check.Equal("skipped", Readback(ChangeMilestoneRules.From("applied", Stages([.. head, "compile_only_requested", "compile_finished", "changed_project_saved"]), new JObject { ["compilerSucceeded"] = true })));
        Check.Equal("notRecorded", Readback(ChangeMilestoneRules.From("applied", Stages([.. head, "mutation_applied", "changed_project_saved"]), null)));
        Check.Equal("notRecorded", Readback(done));
        Check.Equal("notReached", Readback(failed));
        Check.Equal("notReached", Readback(ChangeMilestoneRules.From("recovery_required", Stages([.. head, "compile_only_requested", "compile_finished", "change_finished_with_failure"]), new JObject { ["compilerSucceeded"] = false })));
        Check.Equal("pending", Readback(prepared));
        // A block_import_xml batch (no batch_items_verified stage): notRecorded without compile, done once its content compared equal.
        Check.Equal("notRecorded", Readback(ChangeMilestoneRules.From("applied", Stages([.. head, "batch_items_preflighted", "changed_project_saved"]), null)));
        Check.Equal("done", Readback(ChangeMilestoneRules.From("applied", Stages([.. head, "batch_items_preflighted", "compile_finished", "block_import_content_verified", "changed_project_saved"]), new JObject { ["compilerSucceeded"] = true })));
        return Task.CompletedTask;
    }

    // An unequal block_import_xml content readback is its own outcome, named with the block and the first difference, in the
    // live view, in a journal read after a worker restart, and in the Host's summary.
    internal static Task BlockImportReadbackMilestones()
    {
        static JArray Stages(params string[] s) => new(s);
        string[] applied = ["prechange_project_saved", "recovery_archive_created", "baseline_compile_finished", "mutation_applied", "compile_finished", "changed_project_saved"];
        var compiled = new JObject { ["compilerSucceeded"] = true };
        const string Difference = "/SW.Blocks.OB/AttributeList[0]/Interface[5]/Sections[0]/Section[0]/Member[0]: 1 child elements supplied, 0 exported";
        static JObject Block(string name, string? difference = null, string? exportFailure = null)
        {
            var row = new JObject { ["block"] = name, ["equal"] = difference == null && exportFailure == null };
            if (difference != null) row["firstDifference"] = difference;
            if (exportFailure != null) row["exportFailure"] = exportFailure;
            return row;
        }
        static JArray Content(params JObject[] blocks) => new(new JObject
        {
            ["role"] = "block-import-content", ["blocks"] = new JArray(blocks.Cast<object>().ToArray()),
            ["equal"] = blocks.All(b => b.Value<bool>("equal")), ["rule"] = "..."
        });
        static JObject Milestone(JObject progress) => (JObject)progress["milestones"]!.Single(m => m.Value<string>("milestone") == "readbackVerified");

        // Equal: the stage decides, nothing is added to the summary.
        var equal = ChangeMilestoneRules.From("applied", Stages([.. applied, "block_import_content_verified"]), compiled, Content(Block("Main")));
        Check.Equal("done", Milestone(equal).Value<string>("status"));
        Check.Equal("The project edit is applied and saved.", equal.Value<string>("summary"));

        // A difference: its own status, the block and its first difference in the milestone and the summary.
        var differs = ChangeMilestoneRules.From("applied", Stages(applied), compiled, Content(Block("Main", Difference)));
        var row = Milestone(differs);
        Check.Equal("differs", row.Value<string>("status"));
        Check.Equal("Main", row["blocks"]![0]!.Value<string>("block"));
        Check.Equal(Difference, row["blocks"]![0]!.Value<string>("firstDifference"));
        Check.Equal(true, row.Value<string>("reason")!.Contains("found a difference in block 'Main': " + Difference, StringComparison.Ordinal));
        Check.Equal("The project edit is applied and saved. The content readback found a difference in block 'Main': " + Difference + ".", differs.Value<string>("summary"));
        Check.Equal(true, differs.Value<bool>("projectEditComplete"));

        // A batch: one row holds every item's blocks; one differing block of the second item still reports differs and names it.
        var first = Block("Fc3005"); first["index"] = 0;
        var second = Block("Fb1360", Difference); second["index"] = 1;
        var batch = Milestone(ChangeMilestoneRules.From("applied", Stages([.. applied, "batch_items_preflighted"]), compiled, Content(first, second)));
        Check.Equal("differs", batch.Value<string>("status"));
        Check.Equal("Fb1360", batch["blocks"]!.Single()!.Value<string>("block"));

        // An export TIA refused: a different status and wording, nothing claims a difference.
        var refused = ChangeMilestoneRules.From("applied", Stages(applied), compiled, Content(Block("Main", exportFailure: "The block is inconsistent.")));
        Check.Equal("exportFailed", Milestone(refused).Value<string>("status"));
        Check.Equal("The block is inconsistent.", Milestone(refused)["blocks"]![0]!.Value<string>("exportFailure"));
        Check.Equal(true, refused.Value<string>("summary")!.Contains("could not export block 'Main' (The block is inconsistent.), so its content was not compared.", StringComparison.Ordinal));
        Check.Equal(false, refused.Value<string>("summary")!.Contains("difference", StringComparison.Ordinal));

        // One block equal, one refused: still exportFailed, naming only the refused block.
        var partly = ChangeMilestoneRules.From("applied", Stages(applied), compiled, Content(Block("Equal"), Block("Refused", exportFailure: "refused")));
        Check.Equal("exportFailed", Milestone(partly).Value<string>("status"));
        Check.Equal("Refused", Milestone(partly)["blocks"]!.Single()!.Value<string>("block"));

        // Both: the difference leads, the refused export is counted.
        var mixed = ChangeMilestoneRules.From("applied", Stages(applied), compiled, Content(Block("Main", Difference), Block("Other", exportFailure: "refused")));
        Check.Equal("differs", Milestone(mixed).Value<string>("status"));
        Check.Equal(2, ((JArray)Milestone(mixed)["blocks"]!).Count);
        Check.Equal(true, mixed.Value<string>("summary")!.EndsWith(Difference + ". 1 block(s) could not be exported.", StringComparison.Ordinal));

        // Another verified stage of the same change does not hide an unequal content readback.
        Check.Equal("differs", Milestone(ChangeMilestoneRules.From("applied", Stages([.. applied, "attribute_readback_verified"]), compiled, Content(Block("Main", Difference)))).Value<string>("status"));

        // No readback (compile: false): notRecorded, and its reason no longer speaks of a difference or a refused export.
        var uncompiled = Milestone(ChangeMilestoneRules.From("applied", Stages("prechange_project_saved", "recovery_archive_created", "mutation_applied", "changed_project_saved"), null));
        Check.Equal("notRecorded", uncompiled.Value<string>("status"));
        Check.Equal(true, uncompiled.Value<string>("reason")!.Contains("only after a compile", StringComparison.Ordinal));
        Check.Equal(false, uncompiled.Value<string>("reason")!.Contains("difference", StringComparison.Ordinal));

        // A change that stopped keeps its step status; the summary does not repeat the readback.
        var stopped = ChangeMilestoneRules.From("recovery_required", Stages([.. applied[..^1], "change_finished_with_failure"]), compiled, Content(Block("Main", Difference)));
        Check.Equal("notReached", Milestone(stopped).Value<string>("status"));
        Check.Equal(false, stopped.Value<string>("summary")!.Contains("content readback", StringComparison.Ordinal));

        // Long texts and many blocks stay below the summary's 1 KiB string bound and 50-item array bound.
        var many = Enumerable.Range(0, 12).Select(i => Block("B" + i + new string('n', 300), "/SW.Blocks.FB" + new string('x', 5000))).ToArray();
        var large = ChangeMilestoneRules.From("applied", Stages(applied), compiled, Content(many));
        Check.Equal(10, ((JArray)Milestone(large)["blocks"]!).Count);
        Check.Equal(2, Milestone(large).Value<int>("blocksOmitted"));
        Check.Equal(true, large.Value<string>("summary")!.Length < ChangeResultCompaction.MaxString);
        Check.Equal(true, Milestone(large).Value<string>("reason")!.Length < ChangeResultCompaction.MaxString);
        Check.Equal(true, Milestone(large)["blocks"]!.All(b => b.Value<string>("firstDifference")!.Length < ChangeResultCompaction.MaxString && b.Value<string>("block")!.Length < ChangeResultCompaction.MaxString));
        Check.Equal(true, large.Value<string>("summary")!.Contains("11 more block(s) differ.", StringComparison.Ordinal));

        // change_status after a worker restart reads the journal: the same progress, none for a step the journal shows in flight.
        var journal = new JObject { ["changeId"] = "c1", ["kind"] = "block_import_xml", ["state"] = "applied", ["stages"] = Stages(applied), ["compile"] = compiled, ["readbacks"] = Content(Block("Main", Difference)) };
        Check.Equal("differs", Milestone(ChangeMilestoneRules.FromJournal(journal)!).Value<string>("status"));
        foreach (var inFlight in new[] { "checkpointing", "applying", "restoring" })
            Check.Equal(null, ChangeMilestoneRules.FromJournal(new JObject { ["state"] = inFlight, ["stages"] = Stages(applied) }));
        Check.Equal(null, ChangeMilestoneRules.FromJournal(new JObject { ["stages"] = Stages(applied) }));
        Check.Equal("notReached", Milestone(ChangeMilestoneRules.FromJournal(new JObject { ["state"] = "rolled_back" })!).Value<string>("status"));

        // The Host's summary drops readbacks to a count; the difference survives in progress, for a live view and a journal envelope.
        foreach (var view in new[]
        {
            new JObject { ["changeId"] = "c1", ["state"] = "applied", ["preview"] = new JObject { ["kind"] = "block_import_xml" }, ["progress"] = differs, ["readbacks"] = Content(Block("Main", Difference)) },
            new JObject { ["changeId"] = "c1", ["journal"] = journal, ["recoveredFromDisk"] = true, ["progress"] = ChangeMilestoneRules.FromJournal(journal) },
        })
        {
            var summary = ChangeResultCompaction.Compact(System.Text.Json.Nodes.JsonNode.Parse(view.ToString()))!;
            Check.Equal("summary", summary["responseDetail"]!.GetValue<string>());
            var milestone = summary["progress"]!["milestones"]!.AsArray().Single(m => m!["milestone"]!.GetValue<string>() == "readbackVerified")!;
            Check.Equal("differs", milestone["status"]!.GetValue<string>());
            Check.Equal("Main", milestone["blocks"]![0]!["block"]!.GetValue<string>());
            Check.Equal(Difference, milestone["blocks"]![0]!["firstDifference"]!.GetValue<string>());
            Check.Equal(true, summary["progress"]!["summary"]!.GetValue<string>().Contains(Difference, StringComparison.Ordinal));
        }
        return Task.CompletedTask;
    }

    internal static Task ChangeLifecycleRules()
    {
        // A not_applied change no longer blocks preparation, and a replayed apply of any resolved outcome returns its view.
        foreach (var state in new[] { "applied", "restored", "rolled_back", "not_applied" })
        {
            Check.Equal(true, ChangeMilestoneRules.IsResolvedOutcome(state));
            Check.Equal(false, ChangeMilestoneRules.IsUnresolved(state));
        }
        foreach (var state in new[] { "recovery_required", "checkpointing", "applying", "restoring" })
        {
            Check.Equal(false, ChangeMilestoneRules.IsResolvedOutcome(state));
            Check.Equal(true, ChangeMilestoneRules.IsUnresolved(state));
        }
        return Task.CompletedTask;
    }

    internal static async Task RestorePreChecks()
    {
        static async Task Refused(string code, Action action) =>
            Check.Equal(code, (await Check.ThrowsAsync<TagException>(() => { action(); return Task.CompletedTask; })).Code);
        // A wrong previewHash is refused even when the change is already restored.
        await Refused("PreviewMismatch", () => ChangeMilestoneRules.RestoreAlreadyDone("restored", "wrong", "hash"));
        Check.Equal(true, ChangeMilestoneRules.RestoreAlreadyDone("restored", "hash", "hash"));
        Check.Equal(false, ChangeMilestoneRules.RestoreAlreadyDone("applied", "hash", "hash"));
        var view = new JObject { ["state"] = "applied" };
        var owned = await Check.ThrowsAsync<TagException>(() => { ChangeMilestoneRules.RequireRestorable("applied", false, () => true, () => view); return Task.CompletedTask; });
        Check.Equal("OwnedSessionRequired", owned.Code);
        Check.Equal(view, owned.Details);
        await Refused("InvalidChangeState", () => ChangeMilestoneRules.RequireRestorable("not_applied", true, () => true, () => view));
        await Refused("CheckpointInvalid", () => ChangeMilestoneRules.RequireRestorable("recovery_required", true, () => false, () => view));
        ChangeMilestoneRules.RequireRestorable("recovery_required", true, () => true, () => view);
        await Refused("SessionChanged", () => ChangeMilestoneRules.RequireSameAttachment(10, 11));
        await Refused("SessionChanged", () => ChangeMilestoneRules.RequireSameAttachment(10, null));
        ChangeMilestoneRules.RequireSameAttachment(10, 10);
        await Refused("ProjectChanged", () => ChangeMilestoneRules.RequireSameProject("D:/p/a.ap21", "D:/p/b.ap21"));
        ChangeMilestoneRules.RequireSameProject("D:/P/A.ap21", "d:/p/a.ap21");
        await Refused("OfflineRequired", () => ChangeMilestoneRules.RequireOffline("/projects/p/devices/PLC_1/items/CPU", false));
        ChangeMilestoneRules.RequireOffline("/projects/p/devices/PLC_1/items/CPU", true);
    }

    internal static Task DecisionLogSkipsTornLines()
    {
        string line = IntentRules.Line("D:/p/a.ap21", "c1", JObject.Parse("""{"id":"door-reset","statement":"Reset only with the door closed.","target":"Servos"}"""));
        var decisions = IntentRules.DecisionsOf(new[] { line, "", "{\"projectPath\":\"D:", IntentRules.Line("D:/other.ap21", "c2", JObject.Parse("""{"id":"x","statement":"s"}""")) }, "d:/P/A.ap21");
        Check.Equal(1, decisions.Count);
        Check.Equal("c1", decisions[0].Value<string>("changeId"));
        return Task.CompletedTask;
    }
}
