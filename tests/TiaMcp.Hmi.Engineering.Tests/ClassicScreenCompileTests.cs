using Newtonsoft.Json.Linq;
using TiaMcp.Model;

static class ClassicScreenCompileTests
{
    static JObject Row(string description, string path, string state, int depth)
        => new() { ["description"] = description, ["path"] = path, ["state"] = state, ["depth"] = depth };
    static JObject Fixture(string stamp = "03.11.2026 10:08", int bytes = 2883484, string owner = "ControlA", string warning = "The process tag is missing.")
        => new() { ["errorCount"] = 0, ["warningCount"] = 1, ["targets"] = new JArray(new JObject {
            ["target"] = "/hmi/Runtime", ["errorCount"] = 0, ["warningCount"] = 1, ["messagesTruncated"] = false,
            ["messages"] = new JArray(Row("", "Runtime", "Warning", 0), Row($"Time stamp: {stamp} - {bytes} bytes used", "Runtime", "Warning", 1),
                Row("Software compilation started.", null, "Information", 2), Row("", owner, "Warning", 2), Row(warning, null, "Warning", 3),
                Row("Compilation completed: 0 errors, 1 warnings.", null, "Warning", 0)) }) };
    static JObject Completed(JObject value) { value["targets"][0]["messages"].Last["description"] = "Compiling finished (errors: 0; warnings: 1)"; return value; }
    public static void Run(Action<string, Action> check)
    {
        void Assert(bool value) { if (!value) throw new Exception("Classic diagnostic comparison assertion failed"); }
        check("Completed baseline errors remain usable; new diagnostics and incomplete compiler runs refuse", () => {
            var baseline = Fixture(); baseline["errorCount"] = 1; baseline["targets"][0]["errorCount"] = 1;
            var rows = (JArray)baseline["targets"][0]["messages"];
            rows.Insert(rows.Count - 1, Row("Existing unrelated error", null, "Error", 3));
            rows.Last["description"] = "Compiling finished (errors: 1; warnings: 1)";
            Assert(ClassicScreenCompileRules.Completed(baseline));
            Assert(ClassicScreenCompileRules.NoNewProblems(baseline, (JObject)baseline.DeepClone()));
            var aborted = (JObject)baseline.DeepClone(); aborted["targets"][0]["messages"].Last["description"] = "Compiling aborted (errors: 1; warnings: 1)";
            Assert(ClassicScreenCompileRules.Completed(aborted));
            aborted["targets"][0]["messages"].Last["description"] = "Compiling aborted (errors: 2; warnings: 1)";
            Assert(!ClassicScreenCompileRules.Completed(aborted));
            var fixedResult = (JObject)baseline.DeepClone(); var fixedRows = (JArray)fixedResult["targets"][0]["messages"];
            fixedRows.RemoveAt(fixedRows.Count - 2); fixedResult["errorCount"] = 0; fixedResult["targets"][0]["errorCount"] = 0;
            fixedRows.Last["description"] = "Compiling finished (errors: 0; warnings: 1)";
            Assert(ClassicScreenCompileRules.NoNewProblems(baseline, fixedResult));
            Assert(!ClassicScreenCompileRules.NoNewProblems(fixedResult, baseline));
            rows[rows.Count - 2]["description"] = "Cannot compile. Cannot access the project path.";
            Assert(ClassicScreenCompileRules.IsTransientPathFailure(baseline));
            Assert(!ClassicScreenCompileRules.Completed(baseline));
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, baseline));
            Assert(!ClassicScreenCompileRules.Completed(new JObject()));
        });
        check("A compiler that could not run is reported apart from the edit and from a diagnostics difference", () => {
            // Shapes of the 11 November 2026 apply, with synthetic names: the baseline was answered from the last compile,
            // the compile after the import and the rollback compile both stopped at the generator with the path error.
            var baseline = Completed(Fixture());
            ((JArray)baseline["targets"][0]["messages"]).Insert(3, Row(ClassicScreenCompileRules.GenerationSkippedText, null, "Information", 2));
            Assert(ClassicScreenCompileRules.Completed(baseline) && ClassicScreenCompileRules.SkippedGeneration(baseline));
            Assert(!ClassicScreenCompileRules.SkippedGeneration(Completed(Fixture())) && !ClassicScreenCompileRules.SkippedGeneration(null));
            // The same text as a warning, not the compiler's information row, is an ordinary diagnostic.
            Assert(!ClassicScreenCompileRules.SkippedGeneration(Completed(Fixture(warning: ClassicScreenCompileRules.GenerationSkippedText))));

            var failed = Fixture(); failed["errorCount"] = 1; failed["targets"][0]["errorCount"] = 1;
            var rows = (JArray)failed["targets"][0]["messages"];
            rows.RemoveAt(1); rows[0]["state"] = "Error";
            rows.Insert(rows.Count - 1, Row("Internal WARNING (detail: EvaluateStringRelations: stream to patch is null).", null, "Warning", 2));
            rows.Insert(rows.Count - 1, Row(ClassicScreenCompileRules.PathFailureText, null, "Error", 2));
            failed["warningCount"] = 2; failed["targets"][0]["warningCount"] = 2;
            rows.Last["description"] = "Compiling aborted (errors: 1; warnings: 2)"; rows.Last["state"] = "Error";
            Assert(ClassicScreenCompileRules.IsTransientPathFailure(failed) && !ClassicScreenCompileRules.Completed(failed));
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, failed));

            string final = ClassicScreenCompileRules.FinalCompileUnavailable(failed);
            Assert(final != null && final.Contains(ClassicScreenCompileRules.PathFailureText) && final.Contains("says nothing about the edited screens"));
            Assert(ClassicScreenCompileRules.FinalCompileUnavailable(baseline) == null && ClassicScreenCompileRules.FinalCompileUnavailable(null) == null);

            string unverified = ClassicScreenCompileRules.RollbackCompileFailure(baseline, failed, false);
            string restored = ClassicScreenCompileRules.RollbackCompileFailure(baseline, failed, true);
            Assert(unverified.Contains("could not run") && !unverified.Contains("saved project is still the checkpoint"));
            Assert(restored.StartsWith(unverified, StringComparison.Ordinal) && restored.Contains("scope equals the pre-import capture") && restored.Contains("saved project is still the checkpoint"));
            Assert(!restored.Contains("do not match"));
            // A failure after the apply's own save: the saved project is the edit, so "close without saving" must not be advised.
            string afterSave = ClassicScreenCompileRules.RollbackCompileFailure(baseline, failed, true, editSaved: true);
            Assert(afterSave.StartsWith(unverified, StringComparison.Ordinal) && afterSave.Contains("saved project holds the edit") && afterSave.Contains("recovery archive")
                && !afterSave.Contains("saved project is still the checkpoint") && !afterSave.Contains("returns to it"));
            // A real difference keeps the old verdict; an exact match has none. A skipped-generation baseline is a valid reference for both.
            Assert(ClassicScreenCompileRules.RollbackCompileFailure(baseline, Completed(Fixture(owner: "ControlB")), true) == "Rollback compiler diagnostics do not match the successful baseline.");
            Assert(ClassicScreenCompileRules.RollbackCompileFailure(baseline, new JObject(), true) == "Rollback compiler diagnostics do not match the successful baseline.");
            Assert(ClassicScreenCompileRules.RollbackCompileFailure(baseline, Completed(Fixture("03.11.2026 10:10", 2883512)), true) == null);
        });
        check("Classic timestamp/byte-count wrapper is metadata, retained warning locations are significant", () => {
            var before = Fixture(); var copy = before.DeepClone();
            Assert(ClassicScreenCompileRules.ProblemsUnchanged(before, Fixture("03.11.2026 10:10", 2883512)));
            Assert(JToken.DeepEquals(before, copy));
            Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, Fixture(owner: "ControlB")));
            Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, Fixture(warning: "The position or size of the object is invalid.")));
            var count = Fixture(); count["warningCount"] = 2; Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, count));
            count = Fixture(); count["targets"][0]["warningCount"] = 2; Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, count));
        });
        check("Classic generated screen-trigger labels are ignored; owner, event and other text stay significant", () => {
            JObject Trigger(string name, string owner = "3024_Screen", string evt = "Loaded", string text = "The parameter of a function is not available for trigger") {
                var result = Fixture(owner: owner, warning: $"{text} {name}, event '{evt}'. The referenced object does not exist.");
                return result;
            }
            var before = Trigger("3074_Old_Screen");
            Assert(ClassicScreenCompileRules.ProblemsUnchanged(before, Trigger("3024_Screen")));
            Assert(ClassicScreenCompileRules.NoNewProblems(Completed(before), Completed(Trigger("3024_Screen"))));
            Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, Trigger("3024_Screen", owner: "3025_Screen")));
            Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, Trigger("3024_Screen", evt: "Cleared")));
            Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, Trigger("3024_Screen", text: "The tag is invalid for trigger")));
        });
        check("Classic timestamp recognition refuses leaves, changed formats and incomplete diagnostic trees", () => {
            var before = Fixture();
            Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, Fixture("invalid", 2883512)));
            foreach (string damage in new[] { "leaf", "owner", "start", "truncated", "depth", "missingCount" }) {
                var other = Fixture("03.11.2026 10:10", 2883512); var target = other["targets"][0]; var messages = (JArray)target["messages"];
                if (damage == "leaf") messages[2]["depth"] = 1;
                if (damage == "owner") messages[1]["path"] = "Other";
                if (damage == "start") messages[2]["description"] = "Unexpected header";
                if (damage == "truncated") target["messagesTruncated"] = true;
                if (damage == "depth") messages[2]["depth"] = 6;
                if (damage == "missingCount") other.Remove("errorCount");
                Assert(!ClassicScreenCompileRules.ProblemsUnchanged(before, other));
            }
        });
        check("An edit that removes the last error accepts revealed warnings outside its screens only", () => {
            // Baseline: one error in the edited screen; V21 aborts. Candidate: no errors; findings the aborted run never reached appear.
            JObject Result(int errors, string summary, params JObject[] findings)
            {
                int warnings = findings.Count(f => f.Value<string>("state") == "Warning");
                var rows = new JArray(Row("", "Runtime", errors > 0 ? "Error" : "Warning", 0), Row("Software compilation started.", null, "Information", 1));
                foreach (var f in findings) rows.Add(f);
                rows.Add(Row(summary.Replace("{e}", errors.ToString()).Replace("{w}", warnings.ToString()), null, errors > 0 ? "Error" : "Warning", 0));
                return new JObject { ["errorCount"] = errors, ["warningCount"] = warnings, ["targets"] = new JArray(new JObject {
                    ["target"] = "/hmi/Runtime", ["errorCount"] = errors, ["warningCount"] = warnings, ["messagesTruncated"] = false, ["messages"] = rows }) };
            }
            JObject[] In(string screen, string state, string text) => new[] { Row("", screen, state, 1), Row("", "Item_1", state, 2), Row(text, null, state, 3) };
            var edited = new HashSet<string> { "3024_Edited" };
            var baseline = Result(1, "Compiling aborted (errors: {e}; warnings: {w})", In("3024_Edited", "Error", "The tag does not exist.").Concat(In("3031_Other", "Warning", "Known warning.")).ToArray());
            var clean = Result(0, "Compiling finished (errors: {e}; warnings: {w})", In("3031_Other", "Warning", "Known warning.").Concat(In("3004_Other", "Warning", "The position or size of the object is invalid.")).ToArray());
            Assert(ClassicScreenCompileRules.NoNewProblems(baseline, clean, edited, out var unmasked) && unmasked.Count == 1
                && unmasked[0][1].Value<string>() == "The position or size of the object is invalid." && unmasked[0][2].Value<string>().Contains("3004_Other"));
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, clean));
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, clean, new HashSet<string>(), out _));
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, clean, new HashSet<string> { "3004_Other" }, out _));
            var inside = Result(0, "Compiling finished (errors: {e}; warnings: {w})", In("3024_Edited", "Warning", "A new warning in the edited screen.").ToArray());
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, inside, edited, out _));
            // Errors that remain do not stop warnings elsewhere from being revealed (30 November 2026: 29 errors to 8 revealed 20
            // faceplate-type warnings); a new error, a rising error count or a new warning in an edited screen still fails.
            var stillFailing = Result(1, "Compiling aborted (errors: {e}; warnings: {w})", In("3024_Edited", "Error", "The tag does not exist.").Concat(In("3004_Other", "Warning", "Revealed?")).ToArray());
            Assert(ClassicScreenCompileRules.NoNewProblems(baseline, stillFailing, edited, out var stillUnmasked) && stillUnmasked.Count == 1);
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, stillFailing));
            var newError = Result(2, "Compiling aborted (errors: {e}; warnings: {w})", In("3024_Edited", "Error", "The tag does not exist.").Concat(In("3004_Other", "Error", "New error.")).ToArray());
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, newError, edited, out _));
            var editedWarning = Result(1, "Compiling aborted (errors: {e}; warnings: {w})", In("3024_Edited", "Error", "The tag does not exist.").Concat(In("3024_Edited", "Warning", "In the edited screen.")).ToArray());
            Assert(!ClassicScreenCompileRules.NoNewProblems(baseline, editedWarning, edited, out _));
            // A rollback compile may add warnings outside the attempted screens only, with identical errors.
            var rollbackBase = Result(1, "Compiling aborted (errors: {e}; warnings: {w})", In("3024_Edited", "Error", "The tag does not exist.").ToArray());
            Assert(ClassicScreenCompileRules.RollbackRevealedWarnings(rollbackBase, stillFailing, edited)?.Count == 1);
            Assert(ClassicScreenCompileRules.RollbackRevealedWarnings(rollbackBase, editedWarning, edited) == null);
            Assert(ClassicScreenCompileRules.RollbackRevealedWarnings(rollbackBase, newError, edited) == null);
            Assert(ClassicScreenCompileRules.RollbackRevealedWarnings(rollbackBase, Result(0, "Compiling finished (errors: {e}; warnings: {w})", In("3004_Other", "Warning", "W").ToArray()), edited) == null);
            Assert(ClassicScreenCompileRules.RollbackRevealedWarnings(rollbackBase, stillFailing, new HashSet<string>()) == null);
            var finishedBaseline = Result(1, "Compiling finished (errors: {e}; warnings: {w})", In("3024_Edited", "Error", "The tag does not exist.").ToArray());
            Assert(!ClassicScreenCompileRules.NoNewProblems(finishedBaseline, clean, edited, out _));
            // V21 cuts the listing at its display maximum and reports the real total (observed 30 November 2026: 1,000 of 3,345).
            JObject Capped(int listed, long? total, int warnings, params JObject[] findings)
            {
                var rows = new JArray(Row("", "Runtime", "Error", 0), Row("Software compilation started.", null, "Information", 1));
                foreach (var f in findings) rows.Add(f);
                if (total != null) rows.Add(Row($"The number of compiler messages ({total}) is greater than the maximum number of messages that can be displayed (1000).", null, "Information", 1));
                rows.Add(Row($"Compiling aborted (errors: {listed}; warnings: {warnings})", null, "Error", 0));
                return new JObject { ["errorCount"] = listed, ["warningCount"] = warnings, ["targets"] = new JArray(new JObject {
                    ["target"] = "/hmi/Runtime", ["errorCount"] = listed, ["warningCount"] = warnings, ["messagesTruncated"] = false, ["messages"] = rows }) };
            }
            var window = In("3024_Edited", "Error", "The tag does not exist.").Concat(In("3031_Other", "Error", "The tag does not exist.")).ToArray();
            var revealed = In("3031_Other", "Error", "The tag does not exist.").Concat(In("3040_Hidden", "Error", "The tag does not exist.")).ToArray();
            var cappedBefore = Capped(2, 3345, 0, window);
            Assert(ClassicScreenCompileRules.OverflowTotal(cappedBefore["targets"][0]) == 3345 && ClassicScreenCompileRules.OverflowTotal(baseline["targets"][0]) == null);
            Assert(ClassicScreenCompileRules.NoNewProblems(cappedBefore, Capped(2, 3344, 0, revealed), edited, out _, out var capped)
                && capped.Count == 1 && capped[0].Value<long>("messageTotalBefore") == 3345 && capped[0].Value<long>("messageTotalAfter") == 3344);
            Assert(!ClassicScreenCompileRules.NoNewProblems(cappedBefore, Capped(2, 3346, 0, revealed), edited, out _, out _));
            Assert(!ClassicScreenCompileRules.NoNewProblems(cappedBefore, Capped(2, 3344, 0, revealed)));
            Assert(!ClassicScreenCompileRules.NoNewProblems(cappedBefore, Capped(2, 3344, 0, revealed), new HashSet<string>(), out _, out _));
            var underCap = Result(1, "Compiling aborted (errors: {e}; warnings: {w})", In("3040_Hidden", "Error", "The tag does not exist.").Concat(In("3050_Hidden", "Warning", "W")).ToArray());
            Assert(ClassicScreenCompileRules.NoNewProblems(cappedBefore, underCap, edited, out _, out capped) && capped[0].Value<bool>("afterListingComplete"));
            Assert(!ClassicScreenCompileRules.NoNewProblems(Capped(2, 1, 0, window), underCap, edited, out _, out _));
            // A rollback under a cut baseline is proven by content; rows may differ, but only a completed compile over the same targets stands.
            Assert(ClassicScreenCompileRules.RollbackCompileFailure(cappedBefore, Capped(2, 3343, 0, revealed), true) != null
                && ClassicScreenCompileRules.CappedRollbackComparable(cappedBefore, Capped(2, 3343, 0, revealed)));
            Assert(!ClassicScreenCompileRules.CappedRollbackComparable(baseline, clean) && !ClassicScreenCompileRules.CappedRollbackComparable(cappedBefore, new JObject()));
            var otherTarget = Capped(2, 3343, 0, revealed); otherTarget["targets"][0]["target"] = "/hmi/Other";
            Assert(!ClassicScreenCompileRules.CappedRollbackComparable(cappedBefore, otherTarget));
            var twoOverflowRows = Capped(2, 3345, 0, window); ((JArray)twoOverflowRows["targets"][0]["messages"]).Insert(2, Row("The number of compiler messages (5) is greater than the maximum number of messages that can be displayed (1000).", null, "Information", 1));
            Assert(ClassicScreenCompileRules.OverflowTotal(twoOverflowRows["targets"][0]) == null && !ClassicScreenCompileRules.NoNewProblems(twoOverflowRows, Capped(2, 3344, 0, revealed), edited, out _, out _));
            Assert(ClassicScreenCompileRules.EditedScreenNames(new JObject { ["target"] = new JObject { ["objectPath"] = "/hmi/R/screens/folders/302x/3024_A%20B" },
                ["additionalScreens"] = new JArray(new JObject { ["target"] = new JObject { ["objectPath"] = "/hmi/R/screens/B" } }) }).SetEquals(new[] { "3024_A B", "B" }));
            try { ClassicScreenCompileRules.EditedScreenNames(new JObject { ["target"] = new JObject { ["name"] = "A" } }); throw new Exception("Expected a missing-path refusal"); }
            catch (ArgumentException) { }
        });
        check("A compile result reports a cut listing's real total and a cached answer without changing rows or counters", () => {
            JObject Capped(long? total)
            {
                var rows = new JArray(Row("", "Runtime", "Error", 0), Row("Software compilation started.", null, "Information", 1), Row("", "3024_A", "Error", 1), Row("The tag does not exist.", null, "Error", 2));
                if (total != null) rows.Add(Row($"The number of compiler messages ({total}) is greater than the maximum number of messages that can be displayed (1000).", null, "Information", 1));
                rows.Add(Row("Compiling aborted (errors: 1000; warnings: 0)", null, "Error", 0));
                return new JObject { ["errorCount"] = 1000, ["warningCount"] = 0, ["targets"] = new JArray(new JObject {
                    ["target"] = "/hmi/Runtime", ["errorCount"] = 1000, ["warningCount"] = 0, ["messagesTruncated"] = false, ["messages"] = rows }) };
            }
            var cut = Capped(3345); var rowsBefore = cut["targets"][0]["messages"].DeepClone();
            ClassicScreenCompileRules.Annotate(cut);
            Assert(cut.Value<bool>("listingCut") && cut.Value<long>("messageTotal") == 3345 && cut.Value<string>("listingCutNote").Contains("window"));
            Assert(cut["targets"][0].Value<bool>("listingCut") && cut["targets"][0].Value<long>("messageTotal") == 3345);
            Assert(JToken.DeepEquals(rowsBefore, cut["targets"][0]["messages"]) && cut.Value<int>("errorCount") == 1000 && cut["cachedAnswer"] == null);
            var twice = (JObject)cut.DeepClone(); ClassicScreenCompileRules.Annotate(twice); Assert(JToken.DeepEquals(cut, twice));
            // A complete listing gets nothing; a second target adds its listed counts to the top-level total.
            var complete = Capped(null); var copy = complete.DeepClone();
            Assert(JToken.DeepEquals(ClassicScreenCompileRules.Annotate(complete), copy));
            var two = Capped(3345); var other = (JObject)Capped(null)["targets"][0]; other["target"] = "/hmi/Other"; other["errorCount"] = 2; other["warningCount"] = 3;
            ((JArray)two["targets"]).Add(other);
            Assert(ClassicScreenCompileRules.Annotate(two).Value<long>("messageTotal") == 3350 && two["targets"][1]["listingCut"] == null);
            // V21's answer from its last compile is flagged with a note that its rows may differ from a real compile.
            var cached = Completed(Fixture()); ((JArray)cached["targets"][0]["messages"]).Insert(3, Row(ClassicScreenCompileRules.GenerationSkippedText, null, "Information", 2));
            ClassicScreenCompileRules.Annotate(cached);
            Assert(cached.Value<bool>("cachedAnswer") && cached.Value<string>("cachedAnswerNote").Contains("may not match a real compile") && cached["listingCut"] == null);
            Assert(ClassicScreenCompileRules.Completed(cached) && ClassicScreenCompileRules.ProblemsUnchanged(cached, Completed(Fixture())));
            Assert(ClassicScreenCompileRules.Annotate(null) == null && ClassicScreenCompileRules.Annotate(new JObject()).Count == 0);
            // The baseline summary carries counts and the same flags, not the rows.
            var summary = ClassicScreenCompileRules.BaselineSummary(cached, true);
            Assert(summary.Value<bool>("cachedAnswer") && summary.Value<bool>("retriedAfterPathFailure") && summary.Value<int>("warningCount") == 1 && summary["targets"] == null);
            var cutSummary = ClassicScreenCompileRules.BaselineSummary(Capped(3345), false);
            Assert(cutSummary.Value<long>("messageTotal") == 3345 && cutSummary["retriedAfterPathFailure"] == null && cutSummary["cachedAnswer"] == null);
        });
        check("The finding delta lists removed and added findings by screen, bounded, and marks windows of cut listings", () => {
            JObject Result(int errors, params JObject[] findings)
            {
                int warnings = findings.Count(f => f.Value<string>("state") == "Warning" && f.Value<string>("description") != "");
                var rows = new JArray(Row("", "Runtime", errors > 0 ? "Error" : "Warning", 0), Row("Software compilation started.", null, "Information", 1));
                foreach (var f in findings) rows.Add(f);
                rows.Add(Row($"Compiling {(errors > 0 ? "aborted" : "finished")} (errors: {errors}; warnings: {warnings})", null, errors > 0 ? "Error" : "Warning", 0));
                return new JObject { ["errorCount"] = errors, ["warningCount"] = warnings, ["targets"] = new JArray(new JObject {
                    ["target"] = "/hmi/Runtime", ["errorCount"] = errors, ["warningCount"] = warnings, ["messagesTruncated"] = false, ["messages"] = rows }) };
            }
            // Screen -> item -> finding, as the revealed-warning fixtures; and a pop-up under a folder node the rule does not know.
            JObject[] In(string screen, string state, string text, string item = "Item_1") => new[] { Row("", screen, state, 1), Row("", item, state, 2), Row(text, null, state, 3) };
            JObject[] Nested(string folder, string screen, string state, string text) => new[] { Row("", folder, state, 1), Row("", screen, state, 2), Row(text, null, state, 3) };
            var before = Result(3, In("3024_A", "Error", "The tag does not exist.").Concat(In("3024_A", "Error", "The tag does not exist.", "Item_2"))
                .Concat(Nested("Screens", "Popup_1", "Error", "Missing list.")).Concat(In("3031_B", "Warning", "Known warning.")).ToArray());
            var after = Result(1, Nested("Screens", "Popup_1", "Error", "Missing list.").Concat(In("3031_B", "Warning", "Known warning.")).Concat(In("3004_C", "Warning", "Revealed.")).ToArray());
            var names = ClassicScreenCompileRules.ScopeOwnerNames(new JObject { ["artifacts"] = new JObject {
                ["/hmi/R/screens/folders/302x/3024_A"] = new JObject(), ["/hmi/R/screenPopups/Popup_1"] = new JObject(), ["/hmi/R/screens/3004_C"] = new JObject(), ["/hmi/R/tags/T"] = new JObject() } }, new[] { "3031_B" });
            Assert(names.SetEquals(new[] { "3024_A", "Popup_1", "3004_C", "3031_B" }));
            var delta = ClassicScreenCompileRules.FindingDelta(before, after, names);
            Assert(delta.Value<int>("removed") == 2 && delta.Value<int>("added") == 1 && delta.Value<int>("ownerCount") == 2 && delta.Value<bool>("rowsComparable"));
            var owners = (JArray)delta["owners"];
            Assert(owners[0].Value<string>("owner") == "3024_A" && owners[0].Value<int>("removed") == 2 && owners[0].Value<int>("added") == 0
                && owners[0]["removedFindings"][0].Value<string>("description") == "The tag does not exist." && owners[0]["removedFindings"][0]["owners"].Values<string>().SequenceEqual(new[] { "3024_A", "Item_1" }));
            Assert(owners[1].Value<string>("owner") == "3004_C" && owners[1].Value<int>("added") == 1 && owners[1]["addedFindings"][0].Value<string>("state") == "Warning");
            // Without known names the shallowest owner below the root groups the row: the folder node, not the pop-up.
            var unnamed = ClassicScreenCompileRules.FindingDelta(Result(1, Nested("Screens", "Popup_1", "Error", "Missing list.")), Result(0), null);
            Assert(unnamed["owners"][0].Value<string>("owner") == "Screens" && unnamed.Value<int>("removed") == 1);
            Assert(ClassicScreenCompileRules.FindingDelta(Result(1, Nested("Screens", "Popup_1", "Error", "Missing list.")), Result(0), names)["owners"][0].Value<string>("owner") == "Popup_1");
            // The timestamp wrapper shares the root's path and is no owner (the Fixture tree: root, wrapper, owner).
            var fixtureDelta = ClassicScreenCompileRules.FindingDelta(Completed(Fixture()), Completed(Fixture(owner: "ControlB")), null);
            Assert(fixtureDelta.Value<int>("removed") == 1 && fixtureDelta.Value<int>("added") == 1 && fixtureDelta["owners"].Select(o => o.Value<string>("owner")).OrderBy(x => x).SequenceEqual(new[] { "ControlA", "ControlB" }));
            // A finding the root itself owns has no owner; an unchanged result has an empty delta.
            Assert(ClassicScreenCompileRules.FindingDelta(Result(0, Row("Root warning.", null, "Warning", 1)), Result(0), null)["owners"][0]["owner"].Type == JTokenType.Null);
            var same = ClassicScreenCompileRules.FindingDelta(before, (JObject)before.DeepClone(), names);
            Assert(same.Value<int>("removed") == 0 && same.Value<int>("added") == 0 && ((JArray)same["owners"]).Count == 0);
            // Exact counts, bounded lists: the largest owners first, a few rows per side.
            var many = Result(0, Enumerable.Range(0, 70).SelectMany(i => Enumerable.Range(0, i == 0 ? 15 : 1).SelectMany(j => In("S" + i.ToString("00"), "Warning", "W" + j, "I" + j))).ToArray());
            var big = ClassicScreenCompileRules.FindingDelta(Result(0), many, null);
            Assert(big.Value<int>("added") == 84 && big.Value<int>("ownerCount") == 70 && big.Value<int>("ownersOmitted") == 20 && ((JArray)big["owners"]).Count == ClassicScreenCompileRules.MaxDeltaOwners);
            Assert(big["owners"][0].Value<string>("owner") == "S00" && big["owners"][0].Value<int>("added") == 15 && ((JArray)big["owners"][0]["addedFindings"]).Count == ClassicScreenCompileRules.MaxDeltaExamples);
            // A cut listing makes the rows windows; a cached baseline is named. Neither changes the counts.
            var cutAfter = (JObject)after.DeepClone(); ((JArray)cutAfter["targets"][0]["messages"]).Insert(2, Row("The number of compiler messages (3345) is greater than the maximum number of messages that can be displayed (1000).", null, "Information", 1));
            var windowed = ClassicScreenCompileRules.FindingDelta(before, cutAfter, names);
            Assert(!windowed.Value<bool>("rowsComparable") && windowed.Value<string>("note").Contains("windows") && windowed.Value<int>("removed") == 2);
            var cachedBefore = (JObject)before.DeepClone(); ((JArray)cachedBefore["targets"][0]["messages"]).Insert(2, Row(ClassicScreenCompileRules.GenerationSkippedText, null, "Information", 1));
            Assert(ClassicScreenCompileRules.FindingDelta(cachedBefore, after, names).Value<bool>("baselineCachedAnswer"));
            // No delta from a compiler that could not run, an unknown tree or another target.
            var failed = (JObject)after.DeepClone(); ((JArray)failed["targets"][0]["messages"]).Insert(2, Row(ClassicScreenCompileRules.PathFailureText, null, "Error", 1));
            Assert(ClassicScreenCompileRules.FindingDelta(before, failed, names) == null && ClassicScreenCompileRules.FindingDelta(before, new JObject(), names) == null
                && ClassicScreenCompileRules.FindingDelta(null, after, names) == null);
            var moved = (JObject)after.DeepClone(); moved["targets"][0]["target"] = "/hmi/Other";
            Assert(ClassicScreenCompileRules.FindingDelta(before, moved, names) == null);
            Assert(ClassicScreenCompileRules.ScopeOwnerNames(null).Count == 0 && ClassicScreenCompileRules.ScopeOwnerNames(new JObject { ["artifacts"] = new JArray() }).Count == 0);
        });
        check("Only the exact path failure after a screen import is retried, and only once", () => {
            var failed = Fixture(); failed["errorCount"] = 1; failed["targets"][0]["errorCount"] = 1;
            var rows = (JArray)failed["targets"][0]["messages"];
            rows.Insert(rows.Count - 1, Row(ClassicScreenCompileRules.PathFailureText, null, "Error", 2));
            rows.Last["description"] = "Compiling aborted (errors: 1; warnings: 1)";
            var stages = new[] { "recovery_archive_created", "mutation_applied" };
            Assert(ClassicScreenCompileRules.RetriesFinalCompile(failed, stages) && ClassicScreenCompileRules.RetriesFinalCompile(failed, null));
            Assert(!ClassicScreenCompileRules.RetriesFinalCompile(failed, stages.Append("hmi_final_compile_retry")));
            // Ordinary errors, a different compiler text and a cached answer are verdicts, not a compiler that could not run.
            var ordinary = (JObject)failed.DeepClone(); ordinary["targets"][0]["messages"][rows.Count - 2]["description"] = "Cannot compile. The tag does not exist.";
            Assert(!ClassicScreenCompileRules.RetriesFinalCompile(ordinary, stages) && !ClassicScreenCompileRules.RetriesFinalCompile(Completed(Fixture()), stages) && !ClassicScreenCompileRules.RetriesFinalCompile(null, stages));
            var asWarning = (JObject)failed.DeepClone(); asWarning["targets"][0]["messages"][rows.Count - 2]["state"] = "Warning";
            Assert(!ClassicScreenCompileRules.RetriesFinalCompile(asWarning, stages));
            // A second path failure says the retry also failed.
            Assert(!ClassicScreenCompileRules.FinalCompileUnavailable(failed).Contains("retry"));
            var again = (JObject)failed.DeepClone(); again["retriedAfterPathFailure"] = true;
            Assert(ClassicScreenCompileRules.FinalCompileUnavailable(again).Contains("also on its one retry") && ClassicScreenCompileRules.RetryNote.Contains("finalCompileFirstAttempt"));
        });
    }
}
