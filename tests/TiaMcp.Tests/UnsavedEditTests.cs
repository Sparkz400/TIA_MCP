using System.Text.Json.Nodes;
using TiaMcp.Core.Engineering;
using TiaMcp.Openness.V21;

namespace TiaMcp.Tests;

internal static class UnsavedEditTests
{
    private const string Path = @"C:\p\P.ap21";
    private const string Saved1 = "2026-11-30T10:00:00.0000000|Local", Saved2 = "2026-11-30T11:00:00.0000000|Local";

    private static FingerprintSaveState Now(bool modified, string lastModified = Saved1, int? process = 100, string path = Path) => new(process, path, lastModified, modified);
    private static ToolLeftSaveState Left(bool modified, string lastModified = Saved1, int? process = 100, string path = Path) =>
        new(new FingerprintSaveState(process, path, lastModified, modified), "change_apply", "c1", "tag_set");

    private static bool? Verdict(FingerprintSaveState now, ToolLeftSaveState? left, out string basis)
    {
        var result = UnsavedEditRules.Assess(now, left, "prepare");
        basis = (string)result["basis"]!;
        var value = result["unsavedEditsNotByThisTool"]!;
        return value.Type == Newtonsoft.Json.Linq.JTokenType.Null ? null : (bool)value;
    }

    internal static Task UnsavedEditsAreJudgedOnTheSaveStateThisSessionLeft()
    {
        // No unsaved edits: nothing of anyone else is saved, whatever this session did before.
        Check.Equal<bool?>(false, Verdict(Now(false), null, out var basis)); Check.Equal("noUnsavedEdits", basis);
        Check.Equal<bool?>(false, Verdict(Now(false), Left(true), out _));
        // Unsaved edits and no change or save of this session on the project: not this tool's.
        Check.Equal<bool?>(true, Verdict(Now(true), null, out basis)); Check.Equal("noChangeOfThisSession", basis);
        // This session left it saved; now it is modified: someone else edited it.
        Check.Equal<bool?>(true, Verdict(Now(true), Left(false), out basis)); Check.Equal("thisSessionLeftItSaved", basis);
        // Saved elsewhere since (LastModified changed), then edited: not this tool's, even if this session had left unsaved edits.
        Check.Equal<bool?>(true, Verdict(Now(true, Saved2), Left(true), out basis)); Check.Equal("savedSinceThisSessionLeftIt", basis);
        Check.Equal<bool?>(true, Verdict(Now(true, Saved2), Left(false), out basis)); Check.Equal("savedSinceThisSessionLeftIt", basis);
        // This session left unsaved edits itself (save=false, a failed change): edits on top cannot be told apart.
        Check.Equal<bool?>(null, Verdict(Now(true), Left(true), out basis)); Check.Equal("thisSessionLeftUnsavedEdits", basis);
        // Windows paths compare without case.
        Check.Equal<bool?>(null, Verdict(Now(true, path: @"c:\P\p.AP21"), Left(true), out _));
        // A record of another TIA process, an unknown process or another project does not count.
        Check.Equal<bool?>(true, Verdict(Now(true), Left(true, process: 101), out basis)); Check.Equal("noChangeOfThisSession", basis);
        Check.Equal<bool?>(true, Verdict(Now(true, process: null), Left(true, process: null), out _));
        Check.Equal<bool?>(true, Verdict(Now(true), Left(true, path: @"C:\p\Other.ap21"), out _));
        return Task.CompletedTask;
    }

    internal static Task UnsavedEditAssessmentNamesItsSignalAndMoment()
    {
        var result = UnsavedEditRules.Assess(Now(true), Left(false), "checkpoint");
        Check.Equal("checkpoint", (string)result["moment"]!);
        Check.Equal(Saved1, (string)result["lastModified"]!);
        Check.Equal("c1", (string)result["lastLeftByThisSession"]!["changeId"]!);
        Check.Equal(true, ((string)result["note"]!).Contains("checkpointSave saved them", StringComparison.Ordinal));
        Check.Equal(true, ((string)UnsavedEditRules.Assess(Now(true), null, "prepare")["note"]!).Contains("Ask the user", StringComparison.Ordinal));
        Check.Equal(true, ((string)UnsavedEditRules.Assess(Now(true), null, "save")["note"]!).Contains("project_save saved them", StringComparison.Ordinal));
        Check.Equal(true, UnsavedEditRules.Signal.Contains("IsModified", StringComparison.Ordinal) && UnsavedEditRules.Signal.Contains("LastModified", StringComparison.Ordinal));
        Check.Equal("change_apply", (string)result["lastLeftByThisSession"]!["source"]!);
        Check.Equal(false, (bool)result["lastLeftByThisSession"]!["isModified"]!);
        // Every note stays within the Host summary's string bound, so compaction never hides it.
        foreach (string moment in new[] { "prepare", "checkpoint", "save" })
            foreach (var (now, left) in new[] { (Now(false), (ToolLeftSaveState?)null), (Now(true), null), (Now(true), Left(false)), (Now(true, Saved2), Left(true)), (Now(true), Left(true)) })
                if (((string)UnsavedEditRules.Assess(now, left, moment)["note"]!).Length > ChangeResultCompaction.MaxString)
                    throw new InvalidOperationException("Unsaved-edit note exceeds the summary bound: " + moment);
        return Task.CompletedTask;
    }

    internal static Task ChangeSummaryKeepsTheUnsavedEditVerdict()
    {
        var view = new JsonObject
        {
            ["changeId"] = "c1", ["state"] = "prepared", ["previewHash"] = "h1",
            ["preview"] = new JsonObject { ["kind"] = "tag_set", ["isModified"] = true },
            ["projectSave"] = new JsonObject
            {
                ["isModifiedAtPrepare"] = true, ["savedBeforeApply"] = false, ["savedAfterApply"] = false, ["unsavedEditsNotByThisTool"] = true,
                ["unsavedEdits"] = new JsonObject { ["signal"] = UnsavedEditRules.Signal, ["atPrepare"] = JsonNode.Parse(UnsavedEditRules.Assess(Now(true), null, "prepare").ToString()), ["atCheckpoint"] = null },
            },
        };
        var summary = ChangeResultCompaction.Compact(view)!;
        Check.Equal(true, summary["projectSave"]!["unsavedEditsNotByThisTool"]!.GetValue<bool>());
        Check.Equal("noChangeOfThisSession", summary["projectSave"]!["unsavedEdits"]!["atPrepare"]!["basis"]!.GetValue<string>());
        Check.Equal(false, summary["projectSave"]!["unsavedEdits"]!["atPrepare"]!["note"] is JsonObject); // Not replaced by an omission marker.
        // An undetermined verdict stays an explicit null, not a missing field.
        view["projectSave"]!["unsavedEditsNotByThisTool"] = null;
        var undetermined = ChangeResultCompaction.Compact(view)!["projectSave"]!.AsObject();
        Check.Equal(true, undetermined.ContainsKey("unsavedEditsNotByThisTool"));
        Check.Equal(null, undetermined["unsavedEditsNotByThisTool"]);
        return Task.CompletedTask;
    }
}
