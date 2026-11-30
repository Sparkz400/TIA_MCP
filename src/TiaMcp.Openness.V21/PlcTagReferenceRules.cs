#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Model
{
    /// <summary>The evidence a PLC reference report or rename plan reads: the scanned blocks (generated SCL/STL source or the native
    /// XML of a LAD/FBD block), the symbol model and an optional compiler result. Filled from a capture's hashed files.</summary>
    internal sealed class PlcReferenceEvidence
    {
        internal sealed class Block
        {
            internal string Name, Path, Kind, Language, Source, SourceSha256, Unscanned, ModifiedDate;
            internal bool SourceBom;
            internal XDocument Xml;
            internal bool Textual => Source != null;
        }

        internal string PlcPath;
        internal readonly List<Block> Blocks = new List<Block>();
        internal PlcSymbolModel Model;
        internal JObject Compilation;
    }

    /// <summary>Broken global references of PLC blocks after a data block or type restructuring, found offline in captured evidence.
    /// report: every global path that does not resolve against the current DB, PLC data type and tag declarations, grouped by
    /// path with block, line and column, plus candidates that are suggestions only. rename: an explicit, reviewed {old: new} map
    /// rewrites only those paths in SCL/STL sources, outside comments and strings, and returns per block the patched source, a
    /// token and line edit list, a diff and a source_upsert payload. LAD/FBD occurrences are listed with noApplyRoute.</summary>
    internal static class PlcTagReferenceRules
    {
        internal const int MaxRenames = 4096;
        private const int InlineOccurrences = 10, MaxCandidates = 8;

        internal sealed class Occurrence
        {
            internal PlcReferenceEvidence.Block Block;
            internal string[] Names;
            internal string Text;
            internal int Line, Column, Network;
            internal bool Clean, Indexed, Call;
            internal PlcSymbolModel.Resolution Resolution;
            internal string Key => PlcPath.Format(Names);
        }

        internal sealed class CompileFinding
        {
            internal string[] Names;
            internal string Description, Target;
            internal JArray Location;
        }

        // ---------------------------------------------------------------- collection

        internal static List<Occurrence> Occurrences(PlcReferenceEvidence evidence)
        {
            var result = new List<Occurrence>();
            foreach (var block in evidence.Blocks.Where(b => b.Unscanned == null))
            {
                if (block.Textual)
                    foreach (var reference in PlcSourceScanner.Scan(block.Source))
                        result.Add(new Occurrence { Block = block, Names = reference.Names, Text = reference.Text, Line = reference.Line, Column = reference.Column,
                            Clean = reference.Clean, Indexed = reference.Indexed, Call = reference.Call });
                else if (block.Xml != null)
                    foreach (var reference in GraphicalReferences(block.Xml))
                        result.Add(new Occurrence { Block = block, Names = reference.Key, Text = PlcPath.Format(reference.Key), Network = reference.Value, Clean = true });
            }
            foreach (var occurrence in result) occurrence.Resolution = evidence.Model.Resolve(occurrence.Names);
            return result;
        }

        /// <summary>Global operands of a native LAD/FBD export: Access Scope="GlobalVariable" symbols (direct components only; index
        /// accesses are their own operands), global call instances and called block names, each with its 1-based network.</summary>
        internal static List<KeyValuePair<string[], int>> GraphicalReferences(XDocument document)
        {
            var result = new List<KeyValuePair<string[], int>>();
            var units = document.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit").ToList();
            for (int n = 0; n < units.Count; n++)
            {
                foreach (var element in units[n].Descendants())
                {
                    string local = element.Name.LocalName;
                    if ((local == "Access" || local == "Instance") && (string)element.Attribute("Scope") == "GlobalVariable")
                    {
                        var holder = local == "Access" ? element.Elements().FirstOrDefault(e => e.Name.LocalName == "Symbol") : element;
                        var names = holder?.Elements().Where(e => e.Name.LocalName == "Component").Select(e => (string)e.Attribute("Name")).ToArray();
                        if (names != null && names.Length > 0 && names.All(x => !string.IsNullOrEmpty(x))) result.Add(new KeyValuePair<string[], int>(names, n + 1));
                    }
                    else if (local == "CallInfo" && !string.IsNullOrEmpty((string)element.Attribute("Name")) && (string)element.Attribute("BlockType") != null)
                        result.Add(new KeyValuePair<string[], int>(new[] { (string)element.Attribute("Name") }, n + 1));
                }
            }
            return result;
        }

        /// <summary>Global paths named in the error rows of a plc_compile result, with the message and its location chain. Message
        /// text is the TIA UI language; only quoted paths are read from it, nothing else is interpreted.</summary>
        internal static List<CompileFinding> CompileFindings(JObject compilation)
        {
            var result = new List<CompileFinding>();
            foreach (var target in (compilation?["targets"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var parents = new List<string>();
                foreach (var row in (target["messages"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    int depth = row.Value<int?>("depth") ?? 0;
                    if (parents.Count > depth) parents.RemoveRange(depth, parents.Count - depth);
                    while (parents.Count < depth) parents.Add(null);
                    parents.Add(row.Value<string>("path"));
                    if (row.Value<string>("state") != "Error") continue;
                    string description = row.Value<string>("description") ?? "";
                    foreach (var reference in PlcSourceScanner.Scan(description, true))
                        result.Add(new CompileFinding { Names = reference.Names, Description = description, Target = target.Value<string>("target"),
                            Location = new JArray(parents.Where(p => !string.IsNullOrEmpty(p))) });
                }
            }
            return result;
        }

        /// <summary>The location texts of all compiler error rows, so a capture can add the blocks they name to its scan.</summary>
        internal static HashSet<string> CompileErrorLocations(JObject compilation)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in (compilation?["targets"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var parents = new List<string>();
                foreach (var row in (target["messages"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    int depth = row.Value<int?>("depth") ?? 0;
                    if (parents.Count > depth) parents.RemoveRange(depth, parents.Count - depth);
                    while (parents.Count < depth) parents.Add(null);
                    parents.Add(row.Value<string>("path"));
                    if (row.Value<string>("state") == "Error") foreach (var p in parents.Where(p => !string.IsNullOrEmpty(p))) result.Add(p);
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- report

        private sealed class Group
        {
            internal string[] Names;
            internal PlcSymbolModel.Resolution Resolution;
            internal readonly List<Occurrence> Occurrences = new List<Occurrence>();
            internal readonly List<CompileFinding> Messages = new List<CompileFinding>();
        }

        internal static JObject Report(PlcReferenceEvidence evidence, int inlineLimit, out JObject full)
        {
            var occurrences = Occurrences(evidence);
            var unresolved = new Dictionary<string, Group>(StringComparer.Ordinal);
            var unverifiable = new Dictionary<string, Group>(StringComparer.Ordinal);
            foreach (var occurrence in occurrences.Where(o => o.Resolution.Status != PlcSymbolModel.Resolved))
            {
                var groups = occurrence.Resolution.Status == PlcSymbolModel.Unresolved ? unresolved : unverifiable;
                if (!groups.TryGetValue(occurrence.Key, out var group)) groups.Add(occurrence.Key, group = new Group { Names = occurrence.Names, Resolution = occurrence.Resolution });
                group.Occurrences.Add(occurrence);
            }
            var findings = CompileFindings(evidence.Compilation);
            int messagePaths = 0;
            foreach (var finding in findings)
            {
                var resolution = evidence.Model.Resolve(finding.Names);
                if (resolution.Status == PlcSymbolModel.Resolved) continue;
                messagePaths++;
                var groups = resolution.Status == PlcSymbolModel.Unresolved ? unresolved : unverifiable;
                string key = PlcPath.Format(finding.Names);
                if (!groups.TryGetValue(key, out var group)) groups.Add(key, group = new Group { Names = finding.Names, Resolution = resolution });
                group.Messages.Add(finding);
            }
            var rows = new JArray();
            foreach (var group in unresolved.Values.OrderByDescending(g => g.Occurrences.Count + g.Messages.Count).ThenBy(g => PlcPath.Format(g.Names), StringComparer.Ordinal))
            {
                var candidates = Candidates(evidence.Model, group.Names, group.Resolution, out string status, out int total);
                int depth = group.Resolution.Depth;
                var row = new JObject
                {
                    ["path"] = PlcPath.Format(group.Names),
                    ["reason"] = group.Resolution.Reason,
                    ["rootKind"] = group.Resolution.RootKind,
                    ["resolvedPrefix"] = depth > 0 ? PlcPath.Format(group.Names.Take(depth)) : null,
                    ["missing"] = group.Names[Math.Min(depth, group.Names.Length - 1)],
                    ["count"] = group.Occurrences.Count,
                    ["compileMessages"] = group.Messages.Count,
                    ["blockCount"] = group.Occurrences.Select(o => o.Block.Name).Distinct(StringComparer.Ordinal).Count(),
                    ["status"] = status,
                    ["candidates"] = candidates,
                    ["candidateTotal"] = total,
                    ["occurrences"] = new JArray(group.Occurrences.Select(OccurrenceRow)),
                };
                if (group.Messages.Count > 0) row["messages"] = new JArray(group.Messages.Take(5).Select(MessageRow));
                if (group.Occurrences.Count == 0) row["note"] = "Named only by the compiler: no scanned block holds this path. Scan the block the message names (blockPaths).";
                rows.Add(row);
            }
            var opaque = new JArray(unverifiable.Values.OrderByDescending(g => g.Occurrences.Count + g.Messages.Count).ThenBy(g => PlcPath.Format(g.Names), StringComparer.Ordinal)
                .Select(g => new JObject { ["path"] = PlcPath.Format(g.Names), ["reason"] = g.Resolution.Reason, ["rootKind"] = g.Resolution.RootKind,
                    ["verifiedPrefix"] = PlcPath.Format(g.Names.Take(Math.Max(1, g.Resolution.Depth))), ["count"] = g.Occurrences.Count, ["compileMessages"] = g.Messages.Count,
                    ["blocks"] = new JArray(g.Occurrences.Select(o => o.Block.Name).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal)) }));
            var blocks = new JArray(evidence.Blocks.Select(b =>
            {
                var own = occurrences.Where(o => o.Block == b).ToList();
                var row = new JObject { ["name"] = b.Name, ["path"] = b.Path, ["kind"] = b.Kind, ["language"] = b.Language,
                    ["scanned"] = b.Unscanned == null, ["evidence"] = b.Textual ? "generatedSource" : b.Xml != null ? "nativeXml" : null,
                    ["references"] = own.Count, ["unresolved"] = own.Count(o => o.Resolution.Status == PlcSymbolModel.Unresolved),
                    ["unverifiable"] = own.Count(o => o.Resolution.Status == PlcSymbolModel.Unverifiable),
                    ["applyRoute"] = b.Textual ? "source_upsert" : "noApplyRoute" };
                if (b.Unscanned != null) row["unscannedReason"] = b.Unscanned;
                return row;
            }));
            var summary = new JObject
            {
                ["blocksScanned"] = evidence.Blocks.Count(b => b.Unscanned == null),
                ["blocksUnscanned"] = evidence.Blocks.Count(b => b.Unscanned != null),
                ["references"] = occurrences.Count,
                ["resolved"] = occurrences.Count(o => o.Resolution.Status == PlcSymbolModel.Resolved),
                ["unresolved"] = occurrences.Count(o => o.Resolution.Status == PlcSymbolModel.Unresolved),
                ["unverifiable"] = occurrences.Count(o => o.Resolution.Status == PlcSymbolModel.Unverifiable),
                ["distinctUnresolvedPaths"] = unresolved.Count,
                ["distinctUnverifiablePaths"] = unverifiable.Count,
                ["compileMessagePaths"] = messagePaths,
                ["compileEvidence"] = evidence.Compilation != null,
                ["symbolModelTruncated"] = evidence.Model.Truncated,
                ["byStatus"] = new JObject(new[] { "suggested", "ambiguous", "missing" }.Select(s => new JProperty(s, rows.Count(r => r.Value<string>("status") == s)))),
            };
            full = new JObject { ["schemaVersion"] = 1, ["plcPath"] = evidence.PlcPath, ["summary"] = summary, ["unresolved"] = rows, ["unverifiable"] = opaque, ["blocks"] = blocks };
            var inline = new JArray(rows.Take(inlineLimit).Select(r =>
            {
                var copy = (JObject)r.DeepClone();
                var all = (JArray)copy["occurrences"];
                if (all.Count > InlineOccurrences) { copy["occurrences"] = new JArray(all.Take(InlineOccurrences)); copy["occurrencesTruncated"] = true; }
                return copy;
            }));
            return new JObject { ["summary"] = summary.DeepClone(), ["unresolved"] = inline, ["unresolvedTruncated"] = rows.Count > inlineLimit,
                ["unverifiable"] = new JArray(opaque.Take(inlineLimit)), ["blocks"] = blocks.DeepClone() };
        }

        private static JObject OccurrenceRow(Occurrence o)
        {
            var row = new JObject { ["block"] = o.Block.Name, ["blockPath"] = o.Block.Path, ["language"] = o.Block.Language };
            if (o.Block.Textual) { row["line"] = o.Line; row["column"] = o.Column; row["text"] = o.Text; }
            else { row["network"] = o.Network; row["noApplyRoute"] = true; }
            if (o.Call) row["call"] = true;
            if (!o.Clean) row["rewritable"] = false;
            return row;
        }

        private static JObject MessageRow(CompileFinding f) => new JObject { ["description"] = f.Description, ["location"] = f.Location.DeepClone(), ["target"] = f.Target };

        // ---------------------------------------------------------------- candidates

        private static readonly HashSet<string> Structural = new HashSet<string>(new[] { "caseOnly", "segmentRemoved", "segmentInserted" }, StringComparer.Ordinal);

        /// <summary>Suggestions for an unresolved path, never applied: caseOnly, segmentRemoved (the path with members left out, e.g. a
        /// flattened structure), segmentInserted, sameLeaf (the leaf elsewhere under the same root), renumberedRoot, identicalMemberPath
        /// (the same member path under another root). status: suggested (one), ambiguous (several), missing (none).</summary>
        internal static JArray Candidates(PlcSymbolModel model, string[] names, PlcSymbolModel.Resolution resolution, out string status, out int total)
        {
            var found = new List<KeyValuePair<string[], string>>();
            string[] rest = names.Skip(1).ToArray();
            if (resolution.Depth == 0)
            {
                foreach (var root in model.Roots.Keys.Where(k => !string.Equals(k, names[0], StringComparison.Ordinal) && string.Equals(k, names[0], StringComparison.OrdinalIgnoreCase)))
                    found.Add(Pair(new[] { root }.Concat(rest).ToArray(), "caseOnly"));
                if (found.Count == 0)
                    foreach (var root in model.Roots.Keys.Where(k => Renumbered(k, names[0])).OrderBy(k => k, StringComparer.Ordinal))
                    {
                        var candidate = new[] { root }.Concat(rest).ToArray();
                        if (rest.Length == 0 || model.Resolve(candidate).Status != PlcSymbolModel.Unresolved) found.Add(Pair(candidate, "renumberedRoot"));
                    }
                if (found.Count == 0 && rest.Length > 0)
                    foreach (var root in model.StructuredRoots.Where(r => r != names[0]))
                    {
                        var candidate = new[] { root }.Concat(rest).ToArray();
                        if (model.Resolve(candidate).Status == PlcSymbolModel.Resolved) found.Add(Pair(candidate, "identicalMemberPath"));
                    }
            }
            else
            {
                var paths = model.MemberPaths(names[0]).ToList();
                foreach (var path in paths.Where(p => p.Length == names.Length && !p.SequenceEqual(names, StringComparer.Ordinal) && p.SequenceEqual(names, StringComparer.OrdinalIgnoreCase)))
                    found.Add(Pair(path, "caseOnly"));
                if (found.Count == 0)
                {
                    string leaf = names[names.Length - 1];
                    foreach (var path in paths.Where(p => string.Equals(p[p.Length - 1], leaf, StringComparison.Ordinal)))
                        found.Add(Pair(path, IsSubsequence(path, names) ? "segmentRemoved" : IsSubsequence(names, path) ? "segmentInserted" : "sameLeaf"));
                }
                if (found.Count == 0 && rest.Length > 0)
                    foreach (var root in model.StructuredRoots.Where(r => r != names[0]))
                    {
                        var candidate = new[] { root }.Concat(rest).ToArray();
                        if (model.Resolve(candidate).Status == PlcSymbolModel.Resolved) found.Add(Pair(candidate, "identicalMemberPath"));
                    }
            }
            total = found.Count;
            status = total == 0 ? "missing" : total == 1 ? "suggested" : "ambiguous";
            int structural = found.Count(f => Structural.Contains(f.Value));
            var ordered = found.OrderBy(f => Structural.Contains(f.Value) ? 0 : 1).ThenBy(f => Math.Abs(f.Key.Length - names.Length))
                .ThenBy(f => PlcPath.Format(f.Key), StringComparer.Ordinal).Take(MaxCandidates);
            var result = new JArray();
            foreach (var f in ordered)
            {
                string confidence = total == 1 ? (Structural.Contains(f.Value) ? "high" : "medium")
                    : structural == 1 && Structural.Contains(f.Value) ? "medium" : "ambiguous";
                result.Add(new JObject { ["path"] = PlcPath.Format(f.Key), ["relation"] = f.Value, ["confidence"] = confidence });
            }
            return result;
        }

        private static KeyValuePair<string[], string> Pair(string[] path, string relation) => new KeyValuePair<string[], string>(path, relation);

        /// <summary>True when <paramref name="shorter"/> is <paramref name="longer"/> with one or more names left out, root kept.</summary>
        internal static bool IsSubsequence(string[] shorter, string[] longer)
        {
            if (shorter.Length >= longer.Length || shorter.Length == 0 || shorter[0] != longer[0]) return false;
            int j = 0;
            foreach (string name in longer) if (j < shorter.Length && string.Equals(shorter[j], name, StringComparison.Ordinal)) j++;
            return j == shorter.Length;
        }

        private static readonly Regex Digits = new Regex(@"\d+", RegexOptions.CultureInvariant);

        /// <summary>The same name with exactly one number changed (DB9900_GLOBAL and DB9901_GLOBAL).</summary>
        internal static bool Renumbered(string a, string b)
        {
            if (string.Equals(a, b, StringComparison.Ordinal) || Digits.Replace(a, "#") != Digits.Replace(b, "#")) return false;
            var x = Digits.Matches(a).Cast<Match>().Select(m => m.Value).ToArray();
            var y = Digits.Matches(b).Cast<Match>().Select(m => m.Value).ToArray();
            return x.Length == y.Length && x.Where((v, i) => v != y[i]).Count() == 1;
        }

        // ---------------------------------------------------------------- rename

        private sealed class Entry
        {
            internal string Old, New;
            internal string[] OldNames, NewNames;
            internal string Status, Reason;
            internal int Rewritten, Skipped, Graphical;
        }

        /// <summary>Plans the explicit map: per SCL/STL block the patched source, token and line edits, a diff and a source_upsert
        /// payload (one block per change). Only occurrences whose current path does not resolve are rewritten; the new path must
        /// resolve. <paramref name="write"/> stores a patched source and returns its artifact {path, sha256, bytes}.</summary>
        internal static JObject RenamePlan(PlcReferenceEvidence evidence, JObject renames, Func<PlcReferenceEvidence.Block, string, JObject> write)
        {
            if (renames == null || renames.Count == 0 || renames.Count > MaxRenames)
                throw new ArgumentException("renames must be an object of 1 to " + MaxRenames + " {\"old path\": \"new path\"} entries.");
            var entries = new List<Entry>();
            foreach (var property in renames.Properties())
            {
                var entry = new Entry { Old = property.Name, New = property.Value.Type == JTokenType.String ? (string)property.Value : null };
                entries.Add(entry);
                entry.OldNames = PlcPath.Parse(entry.Old);
                entry.NewNames = entry.New == null ? null : PlcPath.Parse(entry.New);
                if (entry.OldNames == null || entry.NewNames == null) { entry.Status = "refused"; entry.Reason = "InvalidPath: write a global path as in SCL, without indices or slices (\"DB\".member.member)."; continue; }
                if (entry.OldNames.SequenceEqual(entry.NewNames, StringComparer.Ordinal)) { entry.Status = "refused"; entry.Reason = "Unchanged"; continue; }
                var old = evidence.Model.Resolve(entry.OldNames);
                if (old.Status == PlcSymbolModel.Resolved) { entry.Status = "refused"; entry.Reason = "OldPathResolves: a rename repairs only a path that no longer resolves."; continue; }
                var target = evidence.Model.Resolve(entry.NewNames);
                if (target.Status != PlcSymbolModel.Resolved)
                {
                    entry.Status = "refused";
                    entry.Reason = (target.Status == PlcSymbolModel.Unresolved ? "NewPathUnresolved: " : "NewPathUnverifiable: ") + target.Reason;
                    continue;
                }
                entry.Status = "accepted";
            }
            var accepted = entries.Where(e => e.Status == "accepted").OrderByDescending(e => e.OldNames.Length).ToList();
            var blocks = new JArray();
            var changes = new JArray();
            int rewritten = 0, skipped = 0;
            foreach (var block in evidence.Blocks.Where(b => b.Unscanned == null))
            {
                if (!block.Textual)
                {
                    var graphical = new JArray();
                    foreach (var reference in GraphicalReferences(block.Xml))
                    {
                        var entry = Match(accepted, reference.Key);
                        if (entry == null) continue;
                        entry.Graphical++;
                        graphical.Add(new JObject { ["network"] = reference.Value, ["text"] = PlcPath.Format(reference.Key),
                            ["replacement"] = PlcPath.Format(entry.NewNames.Concat(reference.Key.Skip(entry.OldNames.Length))) });
                    }
                    if (graphical.Count > 0)
                        blocks.Add(new JObject { ["block"] = block.Name, ["blockPath"] = block.Path, ["language"] = block.Language, ["status"] = "noApplyRoute",
                            ["occurrences"] = graphical, ["note"] = "LAD/FBD operands are not rewritten here; change them in TIA or with graphical_operand_set." });
                    continue;
                }
                var row = PlanBlock(evidence, block, accepted, write, out int done, out int left);
                rewritten += done; skipped += left;
                if (row == null) continue;
                blocks.Add(row);
                if (row["change"] != null) changes.Add(row["change"].DeepClone());
            }
            var entryRows = new JArray(entries.Select(e =>
            {
                var r = new JObject { ["old"] = e.Old, ["new"] = e.New, ["status"] = e.Status };
                if (e.Reason != null) r["reason"] = e.Reason;
                if (e.Status == "accepted") { r["rewritten"] = e.Rewritten; r["skipped"] = e.Skipped; r["graphicalOccurrences"] = e.Graphical; }
                return r;
            }));
            return new JObject
            {
                ["entries"] = entryRows,
                ["notFound"] = new JArray(entries.Where(e => e.Status == "accepted" && e.Rewritten + e.Skipped + e.Graphical == 0).Select(e => e.Old)),
                ["blocks"] = blocks,
                ["changes"] = changes,
                ["summary"] = new JObject { ["entries"] = entries.Count, ["accepted"] = accepted.Count, ["refused"] = entries.Count - accepted.Count,
                    ["occurrencesRewritten"] = rewritten, ["occurrencesSkipped"] = skipped, ["blocksPlanned"] = changes.Count,
                    ["blocksNoApplyRoute"] = blocks.Count(b => b.Value<string>("status") == "noApplyRoute"),
                    ["blocksRefused"] = blocks.Count(b => b.Value<string>("status") == "refused") },
            };
        }

        private static Entry Match(List<Entry> accepted, string[] names)
            => accepted.FirstOrDefault(e => e.OldNames.Length <= names.Length && e.OldNames.SequenceEqual(names.Take(e.OldNames.Length), StringComparer.Ordinal));

        private sealed class Edit
        {
            internal int Start, End;
            internal string Text;
        }

        private static JObject PlanBlock(PlcReferenceEvidence evidence, PlcReferenceEvidence.Block block, List<Entry> accepted,
            Func<PlcReferenceEvidence.Block, string, JObject> write, out int rewritten, out int skippedCount)
        {
            rewritten = 0; skippedCount = 0;
            string source = block.Source;
            var references = PlcSourceScanner.Scan(source);
            var edits = new List<Edit>();
            var skipped = new JArray();
            var expectedKeys = new List<string>();
            var touched = new List<Entry>();
            foreach (var reference in references)
            {
                var names = reference.Names;
                var entry = Match(accepted, names);
                if (entry == null) { expectedKeys.Add(reference.Key); continue; }
                string reason = null;
                var newNames = entry.NewNames.Concat(names.Skip(entry.OldNames.Length)).ToArray();
                var current = evidence.Model.Resolve(names);
                PlcSymbolModel.Resolution target = null;
                if (!reference.Clean) reason = "WhitespaceInPath";
                else if (current.Status != PlcSymbolModel.Unresolved) reason = "OccurrenceResolves";
                else if ((target = evidence.Model.Resolve(newNames)).Status == PlcSymbolModel.Unresolved) reason = "WouldNotResolve: " + target.Reason + " at " + PlcPath.Format(newNames.Take(target.Depth + 1));
                else if (entry.OldNames.Length != entry.NewNames.Length && reference.Segments.Take(entry.OldNames.Length - 1).Any(s => s.Index != null)) reason = "IndexedSegmentMoved";
                if (reason != null)
                {
                    entry.Skipped++; skippedCount++;
                    expectedKeys.Add(reference.Key);
                    skipped.Add(new JObject { ["line"] = reference.Line, ["column"] = reference.Column, ["text"] = reference.Text, ["reason"] = reason });
                    continue;
                }
                var segments = reference.Segments;
                if (entry.OldNames.Length == entry.NewNames.Length)
                {
                    for (int i = 0; i < entry.OldNames.Length; i++)
                        if (!string.Equals(segments[i].Name, entry.NewNames[i], StringComparison.Ordinal))
                            edits.Add(new Edit { Start = segments[i].NameStart, End = segments[i].NameEnd, Text = i == 0 ? PlcPath.Quote(entry.NewNames[i]) : PlcPath.Member(entry.NewNames[i]) });
                }
                else edits.Add(new Edit { Start = segments[0].NameStart, End = segments[entry.OldNames.Length - 1].NameEnd, Text = PlcPath.Format(entry.NewNames) });
                entry.Rewritten++; rewritten++;
                touched.Add(entry);
                expectedKeys.Add(PlcPath.Format(newNames));
            }
            if (edits.Count == 0 && skipped.Count == 0) return null;
            var row = new JObject { ["block"] = block.Name, ["blockPath"] = block.Path, ["language"] = block.Language, ["baseSourceSha256"] = block.SourceSha256, ["capturedModifiedDate"] = block.ModifiedDate };
            if (edits.Count == 0) { row["status"] = "unchanged"; row["skipped"] = skipped; return row; }
            edits = edits.OrderBy(e => e.Start).ToList();
            for (int i = 1; i < edits.Count; i++)
                if (edits[i].Start < edits[i - 1].End) return Refuse(row, skipped, "OverlappingEdits", touched, ref rewritten, ref skippedCount);
            var patched = new StringBuilder(source);
            foreach (var edit in Enumerable.Reverse(edits)) patched.Remove(edit.Start, edit.End - edit.Start).Insert(edit.Start, edit.Text);
            string text = patched.ToString();
            // Re-lexing the result must find the same references, with only the planned ones changed.
            var after = PlcSourceScanner.Scan(text).Select(r => r.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (!after.SequenceEqual(expectedKeys.OrderBy(k => k, StringComparer.Ordinal), StringComparer.Ordinal))
                return Refuse(row, skipped, "RescanMismatch", touched, ref rewritten, ref skippedCount);
            string[] declared;
            try { declared = TiaMcp.Openness.V21.EngineeringSources.DeclaredBlocks(text); }
            catch (Exception error) { return Refuse(row, skipped, "DeclarationUnreadable: " + error.Message, touched, ref rewritten, ref skippedCount); }
            if (declared.Length != 1 || !string.Equals(declared[0], block.Name, StringComparison.Ordinal))
                return Refuse(row, skipped, "DeclarationMismatch", touched, ref rewritten, ref skippedCount);
            var lineStarts = PlcSourceScanner.LineStarts(source);
            var tokenEdits = new JArray(edits.Select(e =>
            {
                int line = Array.BinarySearch(lineStarts, e.Start);
                if (line < 0) line = ~line - 1;
                return new JObject { ["line"] = line + 1, ["column"] = e.Start - lineStarts[line] + 1, ["length"] = e.End - e.Start,
                    ["old"] = source.Substring(e.Start, e.End - e.Start), ["new"] = e.Text };
            }));
            var lineEdits = LineEdits(source, text);
            var artifact = write(block, text);
            row["status"] = "planned";
            row["edits"] = tokenEdits;
            row["lineEdits"] = lineEdits;
            row["diff"] = Diff(block.Name, lineEdits);
            row["patchedSource"] = artifact;
            if (skipped.Count > 0) row["skipped"] = skipped;
            row["change"] = new JObject { ["kind"] = "source_upsert", ["plcPath"] = evidence.PlcPath, ["block"] = block.Name,
                ["payload"] = new JObject { ["language"] = block.Language == "STL" ? "STL" : "SCL", ["sourceRef"] = artifact["path"].DeepClone(), ["expectedBlockNames"] = new JArray(block.Name) } };
            return row;
        }

        private static JObject Refuse(JObject row, JArray skipped, string reason, List<Entry> touched, ref int rewritten, ref int skippedCount)
        {
            foreach (var entry in touched) { entry.Rewritten--; entry.Skipped++; }
            skippedCount += touched.Count; rewritten -= touched.Count;
            row["status"] = "refused";
            row["reason"] = reason;
            if (skipped.Count > 0) row["skipped"] = skipped;
            return row;
        }

        /// <summary>Changed lines, 1-based. Edits never add or remove a line break, so lines correspond one to one.</summary>
        internal static JArray LineEdits(string before, string after)
        {
            var a = before.Split('\n');
            var b = after.Split('\n');
            if (a.Length != b.Length) throw new InvalidOperationException("A reference edit changed the line count.");
            var result = new JArray();
            for (int i = 0; i < a.Length; i++)
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                    result.Add(new JObject { ["line"] = i + 1, ["before"] = a[i].TrimEnd('\r'), ["after"] = b[i].TrimEnd('\r') });
            return result;
        }

        internal static string Diff(string name, JArray lineEdits)
        {
            var text = new StringBuilder();
            text.Append("--- ").Append(name).Append(" (current)\n+++ ").Append(name).Append(" (renamed)\n");
            foreach (var edit in lineEdits.OfType<JObject>())
            {
                int line = edit.Value<int>("line");
                text.Append("@@ -").Append(line).Append(",1 +").Append(line).Append(",1 @@\n-").Append(edit.Value<string>("before")).Append("\n+").Append(edit.Value<string>("after")).Append('\n');
            }
            return text.ToString();
        }
    }
}
