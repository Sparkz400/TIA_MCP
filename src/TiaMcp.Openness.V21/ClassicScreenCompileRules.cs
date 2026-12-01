using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Model
{
    // V21 Classic labels the timestamp/size container with its children's Warning state.
    // It is compile metadata, not a diagnostic. Keep original evidence; normalize a clone only.
    internal static class ClassicScreenCompileRules
    {
        internal const string PathFailureText = "Cannot compile. Cannot access the project path.";
        internal const string GenerationSkippedText = "No HMI runtime-relevant changes have been made since the last error-free HMI compilation. New compilation is not necessary.";

        // The compiler could not run; its result says nothing about the project content. The name is historical: on
        // 11 November 2026 one apply got this result for the post-import and for the rollback compile, two minutes apart.
        internal static bool IsTransientPathFailure(JObject result) => result?["targets"] is JArray targets
            && targets.OfType<JObject>().Any(t => (t["messages"] as JArray)?.OfType<JObject>().Any(m =>
                m.Value<string>("state") == "Error" && m.Value<string>("description") == PathFailureText) == true);

        // V21 answers a compile of an HMI without runtime-relevant changes from its last result. Such a result is a valid
        // diagnostics reference (observed 10 November 2026: equal to a later real rollback compile), but generated nothing,
        // so it does not show that the compiler can run in this TIA session.
        internal static bool SkippedGeneration(JObject result) => result?["targets"] is JArray targets
            && targets.OfType<JObject>().Any(t => (t["messages"] as JArray)?.OfType<JObject>().Any(m =>
                m.Value<string>("state") == "Information" && m.Value<string>("description") == GenerationSkippedText) == true);

        /// <summary>Why the compile after the import does not verify the edit, when the reason is the compiler rather than the edit; otherwise null.</summary>
        internal static string FinalCompileUnavailable(JObject compilation) => IsTransientPathFailure(compilation)
            ? "The HMI compiler could not run after the import (\"" + PathFailureText + "\")"
                + (compilation.Value<bool?>("retriedAfterPathFailure") == true ? ", also on its one retry" : "") + ". Its result says nothing about the edited screens. "
                + "Verified screen rollback is attempted; inspect the retained outcome."
            : null;

        internal const string RetryNote = "The first compile after the import ended with \"" + PathFailureText + "\". A fresh capture showed every edited screen equal to its candidate "
            + "and every other screen, template and pop-up equal to the pre-import capture, so the compile was dispatched once more; this is its result. The first attempt is retained as hmiEvidence.finalCompileFirstAttempt.";

        /// <summary>Whether the compile after a screen import gets its one retry: only the exact path failure, and only once
        /// (the stage hmi_final_compile_retry marks the retry). The caller proves the imported scope intact before dispatching it.</summary>
        internal static bool RetriesFinalCompile(JObject compilation, IEnumerable<string> stages)
            => IsTransientPathFailure(compilation) && !(stages ?? Enumerable.Empty<string>()).Contains("hmi_final_compile_retry", StringComparer.Ordinal);

        internal const string CachedAnswerNote = "V21 answered this compile from its last error-free HMI compilation (\"" + GenerationSkippedText + "\"). "
            + "It generated nothing, and its rows may not match a real compile of the same content (observed 30 November 2026 under a cut listing: 1,211 cached against 1,243 real messages).";
        internal const string ListingCutNote = "The compiler stopped listing at its display maximum; messageTotal is its own count from the Information row, and the listed rows are a window of the diagnostics.";

        /// <summary>Marks a compile result for the change summary, without changing a row or a counter: listingCut and messageTotal on each target
        /// whose listing the compiler cut (OverflowTotal), the same at the top with the sum over targets (listed errors plus warnings for an uncut
        /// target), and cachedAnswer with a note when V21 answered from its last compile (SkippedGeneration). Idempotent; adds nothing otherwise.</summary>
        internal static JObject Annotate(JObject compilation)
        {
            if (!(compilation?["targets"] is JArray targets)) return compilation;
            bool cut = false, known = true; long total = 0;
            foreach (var target in targets.OfType<JObject>())
            {
                long? overflow = OverflowTotal(target);
                if (overflow != null) { target["listingCut"] = true; target["messageTotal"] = overflow.Value; cut = true; total += overflow.Value; }
                else if (target["errorCount"]?.Type == JTokenType.Integer && target["warningCount"]?.Type == JTokenType.Integer) total += target.Value<long>("errorCount") + target.Value<long>("warningCount");
                else known = false;
            }
            if (cut)
            {
                compilation["listingCut"] = true;
                if (known) compilation["messageTotal"] = total;
                compilation["listingCutNote"] = ListingCutNote;
            }
            if (SkippedGeneration(compilation)) { compilation["cachedAnswer"] = true; compilation["cachedAnswerNote"] = CachedAnswerNote; }
            return compilation;
        }

        /// <summary>The baseline compile of an HMI change as the change result shows it: counts, a cut listing's total, a cached answer and a retried compiler.</summary>
        internal static JObject BaselineSummary(JObject baseline, bool retriedAfterPathFailure)
        {
            if (baseline == null) return null;
            var annotated = Annotate(new JObject { ["errorCount"] = baseline["errorCount"]?.DeepClone(), ["warningCount"] = baseline["warningCount"]?.DeepClone(), ["targets"] = baseline["targets"]?.DeepClone() });
            annotated.Remove("targets");
            if (retriedAfterPathFailure) annotated["retriedAfterPathFailure"] = true;
            annotated["note"] = "The compile after the checkpoint and before the write; full rows in hmiEvidence.baselineCompile.";
            return annotated;
        }

        internal const int MaxDeltaOwners = 50;
        internal const int MaxDeltaExamples = 10;

        /// <summary>The names an owner hierarchy is matched against first: the last objectPath segment (unescaped) of every captured
        /// regular screen, template and pop-up, plus the given names. Empty for a missing or unknown manifest.</summary>
        internal static HashSet<string> ScopeOwnerNames(JObject manifest, IEnumerable<string> extra = null)
        {
            var names = new HashSet<string>(extra ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            if (manifest?["artifacts"] is JObject artifacts)
                foreach (var property in artifacts.Properties())
                {
                    int slash = property.Name.LastIndexOf('/');
                    if (slash < 0 || slash == property.Name.Length - 1 || !HmiPreservationRules.ClassicScreenEditSegments.Any(s => property.Name.IndexOf(s, StringComparison.Ordinal) >= 0)) continue;
                    try { names.Add(Uri.UnescapeDataString(property.Name.Substring(slash + 1))); }
                    catch (UriFormatException) { }
                }
            return names;
        }

        /// <summary>The errors and warnings a change removed and added, from the compile before the write to the compile after it, grouped by owner.
        /// Rows are compared as NoNewProblems compares them (state, text, owner hierarchy; generated trigger labels and the timestamp wrapper
        /// normalized). A row's owner is the shallowest name of its hierarchy in ownerNames (the captured screens, templates and pop-ups),
        /// otherwise the shallowest non-null owner below the compile root; null when it has none. Counts are exact; at most MaxDeltaOwners
        /// owners (largest change first) with MaxDeltaExamples rows per side are listed. rowsComparable is false when either listing was cut:
        /// the rows are then windows, and a row "added" may be one the baseline window hid. Null unless both are completed compiles of the same targets.</summary>
        internal static JObject FindingDelta(JObject before, JObject after, ICollection<string> ownerNames)
        {
            if (!Completed(before) || !Completed(after)) return null;
            var b = ProblemSet(before); var a = ProblemSet(after);
            if (!b.Keys.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(a.Keys.OrderBy(x => x, StringComparer.Ordinal))) return null;
            var groups = new Dictionary<string, (string Owner, List<JObject> Removed, List<JObject> Added)>(StringComparer.Ordinal);
            void Add(string diagnostic, bool added)
            {
                var row = JArray.Parse(diagnostic);
                var chain = JArray.Parse(row[2].Value<string>()).Select(o => o.Type == JTokenType.String ? o.Value<string>() : null).ToList();
                string root = chain.Count > 0 ? chain[0] : null;
                var below = chain.Skip(1).Where(o => !string.IsNullOrEmpty(o) && o != root).Distinct(StringComparer.Ordinal).ToList();
                string owner = below.FirstOrDefault(o => ownerNames != null && ownerNames.Contains(o)) ?? below.FirstOrDefault();
                string key = owner ?? "\0";
                if (!groups.TryGetValue(key, out var group)) groups[key] = group = (owner, new List<JObject>(), new List<JObject>());
                (added ? group.Added : group.Removed).Add(new JObject { ["state"] = row[0].DeepClone(), ["description"] = row[1].DeepClone(), ["owners"] = new JArray(below) });
            }
            int removedCount = 0, addedCount = 0;
            foreach (string target in a.Keys.OrderBy(x => x, StringComparer.Ordinal))
            {
                var remaining = new List<string>(b[target]);
                var added = new List<string>();
                foreach (string diagnostic in a[target]) if (!remaining.Remove(diagnostic)) added.Add(diagnostic);
                foreach (string diagnostic in remaining) { Add(diagnostic, false); removedCount++; }
                foreach (string diagnostic in added) { Add(diagnostic, true); addedCount++; }
            }
            bool cut = new[] { before, after }.Any(c => c["targets"].Any(t => OverflowTotal(t) != null));
            var ordered = groups.Values.OrderByDescending(g => g.Removed.Count + g.Added.Count).ThenBy(g => g.Owner ?? "", StringComparer.Ordinal).ToList();
            JArray Examples(List<JObject> rows) => new JArray(rows.Take(MaxDeltaExamples));
            var result = new JObject
            {
                ["removed"] = removedCount, ["added"] = addedCount, ["ownerCount"] = ordered.Count,
                ["owners"] = new JArray(ordered.Take(MaxDeltaOwners).Select(g => new JObject { ["owner"] = g.Owner != null ? (JToken)g.Owner : JValue.CreateNull(), ["removed"] = g.Removed.Count, ["added"] = g.Added.Count,
                    ["removedFindings"] = Examples(g.Removed), ["addedFindings"] = Examples(g.Added) })),
                ["rowsComparable"] = !cut,
            };
            if (ordered.Count > MaxDeltaOwners) result["ownersOmitted"] = ordered.Count - MaxDeltaOwners;
            if (SkippedGeneration(before)) result["baselineCachedAnswer"] = true;
            result["note"] = cut
                ? "A listing was cut at the compiler's display maximum, so the rows are windows: an added row may be one the baseline window hid, and a removed row one the final window no longer shows. The compiler totals are in messageTotal."
                : "Errors and warnings that differ between the compile before the write and the compile after it, by owner (screen, template or pop-up where the owner hierarchy names one). Unchanged findings are not listed.";
            return result;
        }

        /// <summary>Null when the rollback compile restored the baseline diagnostics exactly; otherwise the reason, naming a compiler that could not run apart from a real difference.</summary>
        /// <param name="scopeRestored">The full screen, template and pop-up scope was captured after the rollback compile and equals the pre-import capture.</param>
        /// <param name="editSaved">The apply had already saved the edited project (stage changed_project_saved) when it failed.</param>
        internal static string RollbackCompileFailure(JObject baseline, JObject rollback, bool scopeRestored, bool editSaved = false)
        {
            if (IsTransientPathFailure(rollback))
                return "The HMI compiler could not run for the rollback compile (\"" + PathFailureText + "\"), so the restored diagnostics could not be compared with the baseline."
                    + (!scopeRestored ? "" : " Every attempted screen was re-imported and read back, and the screen, template and pop-up scope equals the pre-import capture. The rollback was not saved: "
                        + (editSaved ? "the saved project holds the edit, and closing the project without saving returns to the edit, not to the original screens. The retained recovery archive is the checkpoint."
                            : "the saved project is still the checkpoint. Closing the project without saving returns to it; compile the HMI again after reopening."));
            return Completed(rollback) && ProblemsUnchanged(baseline, rollback) ? null : "Rollback compiler diagnostics do not match the successful baseline.";
        }

        // A returned compiler result with diagnostics is distinct from a compiler
        // that could not run. Keep the complete original tree in the journal.
        internal static bool Completed(JObject result)
        {
            var tree = ComparisonTree(result);
            if (tree == null || !HmiTextListImportRules.CompileProblemsUnchanged(tree, tree) || IsTransientPathFailure(result)) return false;
            long errors = 0, warnings = 0;
            foreach (JObject target in result["targets"])
            {
                var messages = (JArray)target["messages"];
                string text = messages.Last?.Value<string>("description") ?? "";
                // Classic V21 ends an HMI compile that has errors with "Compiling aborted (...)" (observed 9 November 2026,
                // 144 errors / 169 warnings, complete untruncated rows). Its counters are checked exactly like "finished".
                var summary = Regex.Match(text, @"\A(?:Compiling (?:finished|aborted) \(errors: (?<e>[0-9]+); warnings: (?<w>[0-9]+)\)|Compilation completed: (?<e>[0-9]+) errors, (?<w>[0-9]+) warnings\.)\z");
                if (!summary.Success || !long.TryParse(summary.Groups["e"].Value, out long e) || !long.TryParse(summary.Groups["w"].Value, out long w)
                    || e != target.Value<int>("errorCount") || w != target.Value<int>("warningCount")) return false;
                errors += e; warnings += w;
            }
            return errors == result.Value<int>("errorCount") && warnings == result.Value<int>("warningCount");
        }

        internal static bool NoNewProblems(JObject before, JObject after) => NoNewProblems(before, after, null, out _);

        internal static bool NoNewProblems(JObject before, JObject after, ICollection<string> editedScreens, out JArray unmasked)
            => NoNewProblems(before, after, editedScreens, out unmasked, out _);

        // V21 Classic stops listing an HMI compile at 1,000 errors and reports the real number in an Information row (observed
        // 30 November 2026: "Compiling aborted (errors: 1000; warnings: 0)" after "The number of compiler messages (3345) is
        // greater than the maximum number of messages that can be displayed (1000)."). The listed rows are then a window, not
        // the diagnostics: a repair reveals rows the window hid, which a row comparison would call introduced.
        private static readonly Regex Overflow = new Regex(@"\AThe number of compiler messages \((?<total>[0-9]+)\) is greater than the maximum number of messages that can be displayed \((?<shown>[0-9]+)\)\.\z");

        /// <summary>Whether a rollback compile that differs from the baseline rows may still stand: every baseline target's listing was cut
        /// (OverflowTotal) and the rollback compile completed over the same targets. Under a cut listing the rows are a window that a
        /// cached baseline answer and a real compile place differently (observed 30 November 2026: a cached "No HMI runtime-relevant
        /// changes" baseline of 1,211 messages against a real rollback compile of 1,243 for identical restored content), so the
        /// caller must prove the rollback by content instead: every exported screen equal to the pre-import capture.</summary>
        internal static bool CappedRollbackComparable(JObject baseline, JObject rollback)
        {
            if (!Completed(rollback) || IsTransientPathFailure(rollback) || !(baseline?["targets"] is JArray before) || before.Count == 0) return false;
            var after = ((JArray)rollback["targets"]).Select(t => t.Value<string>("target")).OrderBy(x => x, StringComparer.Ordinal);
            return before.All(t => OverflowTotal(t) != null) && before.Select(t => t.Value<string>("target")).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(after);
        }

        /// <summary>Whether a rollback compile that differs from the baseline rows only by warnings outside the attempted screens may stand:
        /// both completed over the same targets, every error row and both error counts are identical, and each added warning names
        /// no attempted screen. V21 reports warnings only for what it recompiles, so a rollback compile of restored screens can list
        /// warnings the baseline compile skipped (observed 30 November 2026 in library faceplate types). The caller proves the rollback
        /// by content: every screen, template and pop-up equal to the pre-import capture. Returns the added warnings, or null.</summary>
        internal static JArray RollbackRevealedWarnings(JObject baseline, JObject rollback, ICollection<string> attemptedScreens)
        {
            if (!Completed(baseline) || !Completed(rollback) || IsTransientPathFailure(rollback) || attemptedScreens == null || attemptedScreens.Count == 0) return null;
            var b = ProblemSet(baseline); var r = ProblemSet(rollback);
            if (!b.Keys.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(r.Keys.OrderBy(x => x, StringComparer.Ordinal))) return null;
            var added = new JArray();
            foreach (var target in r)
            {
                var bt = baseline["targets"].Single(t => t.Value<string>("target") == target.Key);
                var rt = rollback["targets"].Single(t => t.Value<string>("target") == target.Key);
                if (bt.Value<int>("errorCount") != rt.Value<int>("errorCount")) return null;
                var remaining = new List<string>(b[target.Key]);
                foreach (string diagnostic in target.Value)
                {
                    if (remaining.Remove(diagnostic)) continue;
                    if (!OutsideEditedScreens(diagnostic, attemptedScreens, out JArray row)) return null;
                    added.Add(row);
                }
                if (remaining.Any(p => JArray.Parse(p)[0].Value<string>() == "Error")) return null;
            }
            return added;
        }

        /// <summary>The compiler's own message total of a target whose listing was cut at the display maximum; null when the listing is complete.</summary>
        internal static long? OverflowTotal(JToken target)
        {
            long? total = null;
            foreach (var row in (target?["messages"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                if (row.Value<string>("state") != "Information") continue;
                var match = Overflow.Match(row.Value<string>("description") ?? "");
                if (!match.Success || !long.TryParse(match.Groups["total"].Value, out long value)) continue;
                if (total != null) return null; // two overflow rows in one target: not a shape this rule knows
                total = value;
            }
            return total;
        }

        // V21 stops an HMI compile that finds errors ("Compiling aborted") before some later checks. When an edit removes the
        // last error, those checks run and report findings that existed all along (observed 10 November 2026: 110 errors -> 0
        // revealed 18 warnings in other screens and project graphics). With editedScreens given, such a baseline-aborted,
        // now error-free target accepts new warnings whose owner hierarchy names no edited screen and returns them in
        // `unmasked`. Every error, every new finding inside an edited screen, and every other case still fails.
        // A screen edit on a target whose baseline listing was cut (OverflowTotal) cannot be compared row by row. It is accepted
        // only on what the compiler still counts: the error count is not higher, and the compiler's total is not higher (still
        // cut) or the complete after-listing holds no more findings than that total. Such a target is reported in `capped`;
        // the residual risk is that an error introduced in an edited screen is indistinguishable from one the window hid.
        // A tag-table import (editedScreens null) and every uncut baseline keep the row comparison.
        internal static bool NoNewProblems(JObject before, JObject after, ICollection<string> editedScreens, out JArray unmasked, out JArray capped)
        {
            unmasked = new JArray();
            capped = new JArray();
            if (!Completed(before) || !Completed(after)) return false;
            var b = ProblemSet(before); var a = ProblemSet(after);
            if (!b.Keys.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(a.Keys.OrderBy(x => x, StringComparer.Ordinal))) return false;
            foreach (var target in a)
            {
                var bt = before["targets"].Single(t => t.Value<string>("target") == target.Key);
                var at = after["targets"].Single(t => t.Value<string>("target") == target.Key);
                long? totalBefore = OverflowTotal(bt);
                if (totalBefore != null && editedScreens != null && editedScreens.Count > 0)
                {
                    long? totalAfter = OverflowTotal(at);
                    int errorsBefore = bt.Value<int>("errorCount"), errorsAfter = at.Value<int>("errorCount"), warningsAfter = at.Value<int>("warningCount");
                    if (errorsAfter > errorsBefore || (totalAfter != null ? totalAfter > totalBefore : (long)errorsAfter + warningsAfter > totalBefore)) return false;
                    capped.Add(new JObject { ["target"] = target.Key, ["messageTotalBefore"] = totalBefore, ["messageTotalAfter"] = totalAfter,
                        ["listedErrorsBefore"] = errorsBefore, ["listedErrorsAfter"] = errorsAfter, ["warningsAfter"] = warningsAfter,
                        ["afterListingComplete"] = totalAfter == null,
                        ["note"] = "The baseline listing was cut at the compiler's display maximum, so rows were not compared: accepted on counts only. An error introduced in an edited screen cannot be told apart from one the cut listing hid." });
                    continue;
                }
                // Revealed warnings: V21 reports a warning only for an object it recompiles, and an aborted compile skips later checks.
                // Removing errors therefore surfaces warnings elsewhere that existed all along (10 November 2026: 110 errors to 0 revealed
                // 18 warnings; 30 November 2026: 29 errors to 8 revealed 20 "No graphics list assigned" warnings in library faceplate
                // types that a rollback compile of the unchanged screens reported too). Accepted only outside the edited screens and
                // only while the error count does not rise; every new error and every new finding in an edited screen still fails.
                bool unmasking = editedScreens != null && editedScreens.Count > 0 && bt.Value<int>("errorCount") > 0 && at.Value<int>("errorCount") <= bt.Value<int>("errorCount")
                    && (bt["messages"] as JArray)?.Last?.Value<string>("description")?.StartsWith("Compiling aborted (", StringComparison.Ordinal) == true;
                var remaining = new List<string>(b[target.Key]);
                foreach (string diagnostic in target.Value)
                {
                    if (remaining.Remove(diagnostic)) continue;
                    if (!unmasking || !OutsideEditedScreens(diagnostic, editedScreens, out JArray row)) return false;
                    unmasked.Add(row);
                }
                if (at.Value<int>("errorCount") > bt.Value<int>("errorCount") || !unmasking && at.Value<int>("warningCount") > bt.Value<int>("warningCount")) return false;
            }
            return true;
        }

        // A ProblemSet entry is [state, description, owner hierarchy as a JSON array]; only a warning none of whose owners is an edited screen qualifies.
        private static bool OutsideEditedScreens(string diagnostic, ICollection<string> editedScreens, out JArray row)
        {
            row = JArray.Parse(diagnostic);
            if (row.Count != 3 || row[0].Value<string>() != "Warning" || row[2].Type != JTokenType.String) return false;
            var owners = JArray.Parse(row[2].Value<string>());
            return owners.Count > 0 && owners.All(o => o.Type == JTokenType.Null || !editedScreens.Contains(o.Value<string>()));
        }

        /// <summary>The native names of every screen a hmi_classic_screen_edit payload edits (target and additionalScreens),
        /// taken from the last segment of each required objectPath (escaped with Uri.EscapeDataString), never from the optional name.</summary>
        internal static HashSet<string> EditedScreenNames(JObject payload)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var targets = new List<JToken> { payload?["target"] };
            if (payload?["additionalScreens"] is JArray extra) targets.AddRange(extra.Select(m => m["target"]));
            foreach (var target in targets)
            {
                string path = (target as JObject)?.Value<string>("objectPath");
                int slash = path?.LastIndexOf('/') ?? -1;
                string name = slash < 0 ? null : Uri.UnescapeDataString(path.Substring(slash + 1));
                if (string.IsNullOrEmpty(name) || !HmiPreservationRules.ClassicScreenEditSegments.Any(s => path.IndexOf(s, StringComparison.Ordinal) >= 0))
                    throw new ArgumentException("Every edited screen needs an exact screen objectPath.");
                names.Add(name);
            }
            return names;
        }

        private static Dictionary<string, List<string>> ProblemSet(JObject compilation)
        {
            var tree = ComparisonTree(compilation);
            var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            for (int t = 0; t < tree["targets"].Count(); t++)
            {
                var rows = (JArray)tree["targets"][t]["messages"];
                var problems = new List<string>();
                for (int i = 0; i < rows.Count - 1; i++)
                {
                    var row = rows[i]; string state = row.Value<string>("state");
                    if (state != "Error" && state != "Warning") continue;
                    if (string.IsNullOrEmpty(row.Value<string>("description")) && rows[i + 1].Value<int>("depth") > row.Value<int>("depth")) continue;
                    problems.Add(new JArray(state, row["description"], row["path"]).ToString(Formatting.None));
                }
                result.Add(compilation["targets"][t].Value<string>("target"), problems);
            }
            return result;
        }

        internal static bool ProblemsUnchanged(JObject before, JObject after)
        {
            var b = ComparisonTree(before); var a = ComparisonTree(after);
            return b != null && a != null
                && b.Value<int>("errorCount") == a.Value<int>("errorCount")
                && b.Value<int>("warningCount") == a.Value<int>("warningCount")
                && HmiTextListImportRules.CompileProblemsUnchanged(b, a);
        }

        private static JObject ComparisonTree(JObject original)
        {
            if (original == null || !Count(original, "errorCount") || !Count(original, "warningCount")) return null;
            var result = (JObject)original.DeepClone();
            if (!(result["targets"] is JArray targets) || targets.Count == 0 || targets.Any(t => !(t is JObject))) return null;
            if (targets.Any(t => string.IsNullOrWhiteSpace(t.Value<string>("target"))) || targets.Select(t => t.Value<string>("target")).Distinct(StringComparer.Ordinal).Count() != targets.Count) return null;
            foreach (JObject target in targets)
            {
                if (!Count(target, "errorCount") || !Count(target, "warningCount") || !(target["messages"] is JArray messages)
                    || messages.Any(m => !(m is JObject))) return null;
                var ancestors = new List<string>();
                for (int i = 0; i < messages.Count; i++)
                {
                    var row = (JObject)messages[i];
                    if (row["state"]?.Type != JTokenType.String || !new[] { "Success", "Information", "Warning", "Error" }.Contains(row.Value<string>("state"))
                        || row["children"] != null || row["description"]?.Type != JTokenType.String
                        || (row["path"] != null && row["path"].Type != JTokenType.Null && row["path"].Type != JTokenType.String)) return null;
                    int? depth = row.Value<int?>("depth");
                    if (depth == null || depth < 0 || depth > 64 || depth > ancestors.Count) return null;
                    if (ancestors.Count > depth) ancestors.RemoveRange(depth.Value, ancestors.Count - depth.Value);
                    string path = row.Value<string>("path");
                    // Exact observed container shape: root owner -> timestamp/size -> compile-start Information.
                    // The same string as a leaf warning, or elsewhere in the tree, remains a real diagnostic.
                    if (depth == 1 && i > 0 && i + 1 < messages.Count
                        && messages[i - 1].Value<int?>("depth") == 0
                        && string.IsNullOrEmpty(messages[i - 1].Value<string>("description"))
                        && path != null && ancestors.Count == 1 && path == ancestors[0]
                        && messages[i + 1].Value<int?>("depth") == 2
                        && messages[i + 1].Value<string>("state") == "Information"
                        && messages[i + 1].Value<string>("description") == "Software compilation started."
                        && IsTimestampHeader(row.Value<string>("description")))
                        row["state"] = "Information";
                    // Re-importing a screen renames its generated event trigger after the screen's current name
                    // (observed 9 November 2026: "trigger 3074_Setup_Infeed_..." became "trigger 3024_Setup_..."
                    // after an in-place rollback). The owning object path, event, state and text stay significant.
                    if (path == null && ancestors.Count > 0 && !string.IsNullOrEmpty(ancestors[ancestors.Count - 1]))
                    {
                        var trigger = TriggerLabel.Match(row.Value<string>("description"));
                        if (trigger.Success) row["description"] = trigger.Groups["pre"].Value + "<trigger>" + trigger.Groups["post"].Value;
                    }
                    // Native leaf paths are often null; retain their complete owner hierarchy.
                    ancestors.Add(path);
                    row["path"] = new JArray(ancestors).ToString(Formatting.None);
                }
                // Target-level counters are part of the compared summary, not just the aggregate.
                target["target"] = new JArray(target.Value<string>("target"), target.Value<int>("errorCount"), target.Value<int>("warningCount")).ToString(Formatting.None);
            }
            return result;
        }

        private static readonly Regex TriggerLabel = new Regex(@"\A(?<pre>.*\bfor trigger )(?<name>[^,\r\n]+)(?<post>, event '[^']+'\..*)\z", RegexOptions.Singleline);

        private static bool Count(JObject value, string key) => value[key]?.Type == JTokenType.Integer && value.Value<long>(key) >= 0 && value.Value<long>(key) <= int.MaxValue;
        private static bool IsTimestampHeader(string text)
        {
            var match = Regex.Match(text ?? "", @"\ATime stamp: (?<time>[0-9]{2}\.[0-9]{2}\.[0-9]{4} [0-9]{2}:[0-9]{2}) - [0-9]+ bytes used\z");
            return match.Success && DateTime.TryParseExact(match.Groups["time"].Value, "dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        }
    }
}
