using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Model
{
    /// <summary>Tag references of Classic RT Advanced screens, templates, pop-ups and slide-ins, read offline from captured native
    /// exports. A reference is the Name of an open link only: LinkList/Tag or LinkList/Value with TargetID="@OpenLink". AttributeList
    /// names (faceplate interface property names, function-list parameter names) are never references. Resolution uses the native
    /// HMI tag-table export (ClassicScreenPreflight.NativeTags: roots, quoted roots, structure and array members). A rename rewrites
    /// only the Name text of such links in the exported text, verified line by line and by a structural comparison.</summary>
    internal static class ClassicTagReferenceRules
    {
        internal const string OpenLink = "@OpenLink";
        /// <summary>The bridge refuses a request above 4 MiB of JSON-encoded UTF-8 (BridgeProtocol.MaxRequestBytes). The Host inlines
        /// every batch member's XML into the change_prepare request; 256 KiB stay for identities and the rest of the request.</summary>
        internal const long RequestByteBudget = 4L * 1024 * 1024 - 256 * 1024;
        internal const int MaxRenames = 4096, MaxNameLength = 4096;

        internal sealed class Link
        {
            internal string Name, LinkKind, Item, ItemType, Context;
        }

        /// <summary>The capture's tag-table artifacts when they cover every table (tagCoverage "all tables"); null after
        /// includeTags=false (no artifacts) or tagReferences (tagCoverage is then the array of selected references).</summary>
        internal static JArray CompleteTagArtifacts(JObject manifest)
        {
            var coverage = manifest?["tagCoverage"];
            var artifacts = manifest?["tagArtifacts"] as JArray;
            return coverage?.Type == JTokenType.String && (string)coverage == "all tables" && artifacts != null && artifacts.Count > 0 ? artifacts : null;
        }

        /// <summary>The Name elements of the open links of one export, in document order.</summary>
        internal static IEnumerable<XElement> LinkNames(XDocument document)
            => document.Descendants("LinkList").Elements()
                .Where(e => (e.Name.LocalName == "Tag" || e.Name.LocalName == "Value") && (string)e.Attribute("TargetID") == OpenLink)
                .Elements("Name");

        internal static IEnumerable<Link> Links(XDocument document)
        {
            foreach (var name in LinkNames(document))
            {
                var link = name.Parent;
                var owner = link.Parent?.Parent ?? link;
                var top = owner.AncestorsAndSelf().LastOrDefault(e => e.Parent != null && e.Parent == document.Root) ?? owner;
                var item = owner.AncestorsAndSelf().FirstOrDefault(e => e.Element("AttributeList")?.Element("ObjectName") != null);
                var stop = item ?? top;
                var segments = owner.AncestorsAndSelf().TakeWhile(e => e != stop).Reverse()
                    .Where(e => e.Name.LocalName != "ObjectList")
                    .Select(e => ShortName(e.Name.LocalName) + ((string)e.Element("AttributeList")?.Element("Name") is string n ? ":" + n : ""));
                yield return new Link { Name = name.Value, LinkKind = link.Name.LocalName == "Tag" ? "tag" : "value",
                    Item = (string)item?.Element("AttributeList")?.Element("ObjectName"), ItemType = ShortName(stop.Name.LocalName),
                    Context = string.Join("/", segments) };
            }
        }

        private static string ShortName(string name) => name.Substring(name.LastIndexOf('.') + 1);

        /// <summary>screen, template, popup or slidein from the native inventory path below hmiPath; other for anything else.</summary>
        internal static string DocumentKind(string path, string hmiPath)
        {
            string rest = hmiPath != null && path.StartsWith(hmiPath + "/", StringComparison.Ordinal) ? path.Substring(hmiPath.Length) : path;
            return rest.StartsWith("/screens/", StringComparison.Ordinal) ? "screen"
                : rest.StartsWith("/screenTemplates/", StringComparison.Ordinal) ? "template"
                : rest.StartsWith("/screenPopups/", StringComparison.Ordinal) ? "popup"
                : rest.StartsWith("/screenSlideins/", StringComparison.Ordinal) ? "slidein" : "other";
        }

        /// <summary>The names of the captured screen objects themselves, so a function-list Value link that names a screen or
        /// pop-up is not reported as a missing tag.</summary>
        internal static HashSet<string> ObjectNames(IEnumerable<XDocument> documents)
            => new HashSet<string>(documents.Select(d => d.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("Hmi.", StringComparison.Ordinal)))
                .Where(e => e != null).Select(e => (string)e.Element("AttributeList")?.Element("Name")).Where(n => !string.IsNullOrEmpty(n)), StringComparer.Ordinal);

        private sealed class Unresolved
        {
            internal int Count, Tag, Value;
            internal readonly HashSet<string> Documents = new HashSet<string>(StringComparer.Ordinal);
            internal readonly Dictionary<string, JObject> Occurrences = new Dictionary<string, JObject>(StringComparer.Ordinal);
        }

        /// <summary>The broken-reference report: every open link whose name does not resolve against the native tag export,
        /// aggregated by name with each document, item and link context, plus resolved counts. The full report goes to an
        /// artifact; the response carries the first inlineLimit names with at most five occurrences each.</summary>
        internal static JObject Report(IReadOnlyDictionary<string, XDocument> documents, string hmiPath, ISet<string> nativeTags, int inlineLimit, out JObject full)
        {
            var objects = ObjectNames(documents.Values);
            var unresolved = new Dictionary<string, Unresolved>(StringComparer.Ordinal);
            var rows = new JArray();
            int references = 0, resolved = 0, resolvedAsObject = 0;
            var kinds = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var document in documents.OrderBy(d => d.Key, StringComparer.Ordinal))
            {
                string kind = DocumentKind(document.Key, hmiPath);
                kinds[kind] = (kinds.TryGetValue(kind, out int k) ? k : 0) + 1;
                int count = 0, ok = 0, missing = 0;
                var distinct = new HashSet<string>(StringComparer.Ordinal);
                foreach (var link in Links(document.Value))
                {
                    count++;
                    if (nativeTags.Contains(link.Name)) { ok++; continue; }
                    if (link.LinkKind == "value" && objects.Contains(link.Name)) { ok++; resolvedAsObject++; continue; }
                    missing++; distinct.Add(link.Name);
                    if (!unresolved.TryGetValue(link.Name, out var entry)) unresolved.Add(link.Name, entry = new Unresolved());
                    entry.Count++; if (link.LinkKind == "tag") entry.Tag++; else entry.Value++;
                    entry.Documents.Add(document.Key);
                    string key = document.Key + "\n" + link.Item + "\n" + link.ItemType + "\n" + link.Context + "\n" + link.LinkKind;
                    if (entry.Occurrences.TryGetValue(key, out var occurrence)) occurrence["count"] = occurrence.Value<int>("count") + 1;
                    else entry.Occurrences.Add(key, new JObject { ["path"] = document.Key, ["documentKind"] = kind, ["item"] = link.Item,
                        ["itemType"] = link.ItemType, ["context"] = link.Context, ["linkKind"] = link.LinkKind, ["count"] = 1 });
                }
                references += count; resolved += ok;
                rows.Add(new JObject { ["path"] = document.Key, ["kind"] = kind, ["references"] = count, ["resolved"] = ok,
                    ["unresolved"] = missing, ["distinctUnresolved"] = distinct.Count });
            }
            var index = unresolved.Count == 0 ? null : new CandidateIndex(nativeTags);
            var names = new JArray();
            foreach (var pair in unresolved.OrderByDescending(p => p.Value.Count).ThenBy(p => p.Key, StringComparer.Ordinal))
            {
                Split(pair.Key, out string root, out string rest);
                var row = new JObject { ["name"] = pair.Key, ["count"] = pair.Value.Count,
                    ["linkKinds"] = new JObject { ["tag"] = pair.Value.Tag, ["value"] = pair.Value.Value },
                    ["reason"] = rest.Length > 0 && nativeTags.Contains(root) ? "UnknownMember" : "UnknownRoot",
                    ["documentCount"] = pair.Value.Documents.Count,
                    ["occurrences"] = new JArray(pair.Value.Occurrences.Values.OrderBy(o => o.Value<string>("path"), StringComparer.Ordinal)
                        .ThenBy(o => o.Value<string>("item"), StringComparer.Ordinal).ThenBy(o => o.Value<string>("context"), StringComparer.Ordinal)) };
                if (pair.Value.Value > 0 && pair.Value.Tag == 0)
                    row["note"] = "Only function-list Value links use this name; such a parameter may name a non-tag object (text list, graphic list, script) that this report cannot resolve.";
                index.Suggest(pair.Key, 5, row);
                names.Add(row);
            }
            var summary = new JObject { ["documents"] = new JObject(kinds.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new JProperty(p.Key, p.Value))),
                ["references"] = references, ["resolvedReferences"] = resolved, ["resolvedValueLinksToScreenObjects"] = resolvedAsObject,
                ["unresolvedReferences"] = references - resolved, ["distinctUnresolvedNames"] = unresolved.Count, ["nativeTagNameCount"] = nativeTags.Count };
            full = new JObject { ["schemaVersion"] = 1, ["summary"] = summary, ["unresolved"] = names,
                ["documents"] = new JArray(rows.Where(r => r.Value<int>("references") > 0)),
                ["documentsWithoutReferences"] = rows.Count(r => r.Value<int>("references") == 0) };
            var inline = new JArray(names.Take(inlineLimit).Select(n =>
            {
                var copy = (JObject)n.DeepClone();
                var occurrences = (JArray)copy["occurrences"];
                copy["occurrenceRows"] = occurrences.Count;
                copy["occurrences"] = new JArray(occurrences.Take(5));
                return copy;
            }));
            return new JObject { ["summary"] = summary.DeepClone(), ["unresolved"] = inline, ["unresolvedTruncated"] = names.Count > inlineLimit,
                ["documentsWithUnresolved"] = new JArray(rows.Where(r => r.Value<int>("unresolved") > 0)
                    .Select(r => new JObject { ["path"] = r["path"], ["kind"] = r["kind"], ["unresolved"] = r["unresolved"], ["distinctUnresolved"] = r["distinctUnresolved"] })) };
        }

        /// <summary>The root (with its quotes when quoted) and the member path that follows it ("" for a plain tag).</summary>
        internal static void Split(string name, out string root, out string rest)
        {
            int end = name.StartsWith("\"", StringComparison.Ordinal) ? name.IndexOf('"', 1) + 1 : name.IndexOfAny(new[] { '.', '[' });
            if (end <= 0 || end > name.Length) { root = name; rest = ""; return; }
            root = name.Substring(0, end); rest = name.Substring(end);
        }

        private static readonly Regex DigitRun = new Regex("[0-9]+", RegexOptions.CultureInvariant);
        internal static string Skeleton(string name) => DigitRun.Replace(name, "#");

        /// <summary>Suggestions only, never applied: a resolvable name that differs from the broken one in exactly one number
        /// (renumbered sibling, such as 02_MaFuDrives and 03_MaFuDrives), or the identical member path under another root.</summary>
        internal sealed class CandidateIndex
        {
            private readonly Dictionary<string, List<string>> bySkeleton = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<string>> byMemberPath = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            internal CandidateIndex(IEnumerable<string> names)
            {
                foreach (string name in names)
                {
                    Add(bySkeleton, Skeleton(name), name);
                    Split(name, out string root, out string rest);
                    if (rest.Length > 0) Add(byMemberPath, rest, root);
                }
            }
            private static void Add(Dictionary<string, List<string>> map, string key, string value)
            {
                if (!map.TryGetValue(key, out var list)) map.Add(key, list = new List<string>());
                list.Add(value);
            }
            internal void Suggest(string broken, int limit, JObject row)
            {
                var runs = DigitRun.Matches(broken).Cast<Match>().Select(m => m.Value).ToArray();
                var renumbered = (bySkeleton.TryGetValue(Skeleton(broken), out var same) ? same : new List<string>())
                    .Where(c => c != broken && OneRunDiffers(runs, c)).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
                Split(broken, out string root, out string rest);
                bool quoted = root.StartsWith("\"", StringComparison.Ordinal);
                var moved = (rest.Length > 0 && byMemberPath.TryGetValue(rest, out var roots) ? roots : new List<string>())
                    .Where(r => r != root && r.StartsWith("\"", StringComparison.Ordinal) == quoted).Select(r => r + rest)
                    .Except(renumbered, StringComparer.Ordinal).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
                var candidates = new JArray();
                foreach (string name in renumbered.Take(limit))
                    candidates.Add(new JObject { ["name"] = name, ["basis"] = "renumberedSibling", ["confidence"] = renumbered.Count == 1 ? "high" : "ambiguous" });
                foreach (string name in moved.Take(Math.Max(0, limit - candidates.Count)))
                    candidates.Add(new JObject { ["name"] = name, ["basis"] = "identicalMemberPath", ["confidence"] = moved.Count == 1 ? "medium" : "ambiguous" });
                row["candidates"] = candidates;
                row["candidateCounts"] = new JObject { ["renumberedSibling"] = renumbered.Count, ["identicalMemberPath"] = moved.Count };
            }
            private static bool OneRunDiffers(string[] runs, string candidate)
            {
                var other = DigitRun.Matches(candidate);
                if (other.Count != runs.Length) return false;
                int differing = 0;
                for (int i = 0; i < runs.Length; i++) if (other[i].Value != runs[i]) differing++;
                return differing == 1;
            }
        }

        /// <summary>The explicit exact-string rename map. An entry whose new name is not in the native tag export is refused,
        /// never partially applied.</summary>
        internal static Dictionary<string, string> RequireRenames(JObject renames, ISet<string> nativeTags, out JArray refused)
        {
            if (renames == null || renames.Count < 1 || renames.Count > MaxRenames)
                throw new ArgumentException("renames must be an object of 1 to " + MaxRenames + " exact {oldName: newName} strings.");
            var accepted = new Dictionary<string, string>(StringComparer.Ordinal);
            refused = new JArray();
            foreach (var property in renames.Properties())
            {
                if (property.Value.Type != JTokenType.String) throw new ArgumentException("Every rename target must be a string: " + property.Name);
                string from = property.Name, to = (string)property.Value;
                foreach (string name in new[] { from, to })
                    if (name.Length == 0 || name.Length > MaxNameLength || name.Any(char.IsControl))
                        throw new ArgumentException("Rename names must be nonempty, at most " + MaxNameLength + " characters and free of control characters.");
                if (from == to) refused.Add(new JObject { ["old"] = from, ["new"] = to, ["reason"] = "SameName" });
                else if (!nativeTags.Contains(to)) refused.Add(new JObject { ["old"] = from, ["new"] = to, ["reason"] = "NewNameNotInNativeTagExport" });
                else accepted.Add(from, to);
            }
            return accepted;
        }

        private static readonly Regex LinkNameText = new Regex("<(?<kind>Tag|Value)\\s+TargetID=\"@OpenLink\"\\s*>(?<gap>\\s*)<Name>(?<name>[^<]*)</Name>", RegexOptions.CultureInvariant);
        private static readonly Regex AnyNameText = new Regex("<Name>[^<]*</Name>", RegexOptions.CultureInvariant);

        /// <summary>Rewrites the exported text in place: only the Name text of open links whose exact name is a rename key.
        /// Refuses when the text layout of an open link is not the one this rewrite recognizes, or when the result differs from
        /// the original anywhere else.</summary>
        internal static string Rewrite(string xml, IReadOnlyDictionary<string, string> renames, out Dictionary<string, int> replaced)
        {
            var original = HmiPreservationRules.ReadXml(xml);
            int expected = LinkNames(original).Count(), matched = 0;
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            string result = LinkNameText.Replace(xml, m =>
            {
                matched++;
                var group = m.Groups["name"];
                string name = Decode(group.Value);
                if (!renames.TryGetValue(name, out string target)) return m.Value;
                counts[name] = (counts.TryGetValue(name, out int n) ? n : 0) + 1;
                return m.Value.Substring(0, group.Index - m.Index) + Encode(target, group.Value) + m.Value.Substring(group.Index - m.Index + group.Length);
            });
            if (matched != expected)
                throw new ArgumentException("The export contains " + expected + " open links but the text rewrite recognized " + matched + "; this link layout is not rewritten.");
            Verify(xml, result, renames, counts.Values.Sum());
            replaced = counts;
            return result;
        }

        private static string Decode(string raw) => XElement.Parse("<n>" + raw + "</n>").Value;

        private static string Encode(string value, string raw)
        {
            bool quoteEntity = raw.Contains("&quot;") || raw.IndexOf('"') < 0, aposEntity = raw.Contains("&apos;");
            var text = new StringBuilder();
            foreach (char c in value)
                text.Append(c == '&' ? "&amp;" : c == '<' ? "&lt;" : c == '>' ? "&gt;" : c == '"' && quoteEntity ? "&quot;" : c == '\'' && aposEntity ? "&apos;" : c.ToString());
            return text.ToString();
        }

        /// <summary>Two independent checks of a rewrite. Lines: the same line count, and every differing line equals its original
        /// once all Name texts are blanked. Structure: the same node sequence, names, attributes and texts, except the Name text of
        /// open links, which must change from a rename key to exactly its target, expected times.</summary>
        internal static void Verify(string originalXml, string candidateXml, IReadOnlyDictionary<string, string> renames, int expected)
        {
            var before = originalXml.Split('\n'); var after = candidateXml.Split('\n');
            if (before.Length != after.Length) throw new ArgumentException("The rewrite changed the line count.");
            for (int i = 0; i < before.Length; i++)
                if (before[i] != after[i] && AnyNameText.Replace(before[i], "<Name></Name>") != AnyNameText.Replace(after[i], "<Name></Name>"))
                    throw new ArgumentException("The rewrite changed line " + (i + 1) + " outside Name texts.");
            var a = HmiPreservationRules.ReadXml(originalXml); var b = HmiPreservationRules.ReadXml(candidateXml);
            if ((a.Declaration?.ToString() ?? "") != (b.Declaration?.ToString() ?? "")) throw new ArgumentException("The rewrite changed the XML declaration.");
            var links = new HashSet<XElement>(LinkNames(a));
            var left = a.DescendantNodes().ToList(); var right = b.DescendantNodes().ToList();
            if (left.Count != right.Count) throw new ArgumentException("The rewrite changed the node structure.");
            int changed = 0;
            for (int i = 0; i < left.Count; i++)
            {
                var x = left[i]; var y = right[i];
                if (x.NodeType != y.NodeType) throw new ArgumentException("The rewrite changed the node structure.");
                if (x is XElement ex)
                {
                    var ey = (XElement)y;
                    if (ex.Name != ey.Name || !ex.Attributes().Select(t => t.Name + "=" + t.Value).SequenceEqual(ey.Attributes().Select(t => t.Name + "=" + t.Value), StringComparer.Ordinal))
                        throw new ArgumentException("The rewrite changed an element or attribute.");
                }
                else if (x is XText tx)
                {
                    string vy = ((XText)y).Value;
                    if (tx.Value == vy) continue;
                    if (tx.Parent != null && links.Contains(tx.Parent) && renames.TryGetValue(tx.Value, out string target) && target == vy) { changed++; continue; }
                    throw new ArgumentException("The rewrite changed text outside an open-link Name.");
                }
                else if (x.ToString() != y.ToString()) throw new ArgumentException("The rewrite changed a comment or processing instruction.");
            }
            if (changed != expected) throw new ArgumentException("The rewrite changed " + changed + " open-link names; " + expected + " were expected.");
        }

        /// <summary>An upper bound of the UTF-8 bytes System.Text.Json writes for this string with its default encoder, as the Host
        /// encodes a bridge request: HTML-sensitive ASCII and every non-ASCII UTF-16 unit become \uXXXX.</summary>
        internal static long EncodedJsonStringBytes(string value)
        {
            long bytes = 2;
            foreach (char c in value)
                bytes += c == '\n' || c == '\r' || c == '\t' || c == '\b' || c == '\f' || c == '\\' ? 2
                    : c < 0x20 || c > 0x7E || c == '"' || c == '&' || c == '\'' || c == '<' || c == '>' || c == '+' || c == '`' ? 6 : 1;
            return bytes;
        }

        /// <summary>Greedy batches in the given order: at most maxScreens members and budget encoded bytes each. Every size must
        /// already fit the budget on its own.</summary>
        internal static List<List<int>> Batches(IReadOnlyList<long> sizes, int maxScreens, long budget)
        {
            if (maxScreens < 1 || maxScreens > ClassicScreenBatchRules.MaxScreens) throw new ArgumentException("maxScreensPerBatch must be 1 to " + ClassicScreenBatchRules.MaxScreens + ".");
            var result = new List<List<int>>();
            List<int> current = null; long used = 0;
            for (int i = 0; i < sizes.Count; i++)
            {
                if (sizes[i] > budget) throw new ArgumentException("A batch member exceeds the request byte budget on its own.");
                if (current == null || current.Count == maxScreens || used + sizes[i] > budget) { result.Add(current = new List<int>()); used = 0; }
                current.Add(i); used += sizes[i];
            }
            return result;
        }

        /// <summary>The rename plan over captured exports: refused and unknown entries, one row per document that uses an accepted
        /// old name, rewritten regular screens (preflighted like hmi_classic_screen_edit preparation) and change_prepare payloads in
        /// byte- and count-bounded batches. Templates, pop-ups and slide-ins are counted but have no apply route. write stores a
        /// candidate and returns its {path, bytes, sha256} artifact reference.</summary>
        internal static JObject RenamePlan(IReadOnlyDictionary<string, string> sources, IReadOnlyDictionary<string, XDocument> documents, string hmiPath,
            ISet<string> nativeTags, JObject renames, JObject identity, string contentHash, int maxScreens, long budget, Func<string, string, JObject> write, ISet<string> selected = null)
        {
            var accepted = RequireRenames(renames, nativeTags, out var refused);
            var screens = documents.Where(d => DocumentKind(d.Key, hmiPath) == "screen").ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);
            var found = new Dictionary<string, int>(StringComparer.Ordinal);
            var remaining = new Dictionary<string, int>(StringComparer.Ordinal);
            var rows = new JArray();
            var writable = new List<Tuple<string, JObject, string, long>>();
            foreach (var document in documents.OrderBy(d => d.Key, StringComparer.Ordinal))
            {
                var uses = Links(document.Value).Where(l => accepted.ContainsKey(l.Name)).GroupBy(l => l.Name, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
                if (uses.Count == 0) continue;
                foreach (var use in uses) found[use.Key] = (found.TryGetValue(use.Key, out int f) ? f : 0) + use.Value;
                string kind = DocumentKind(document.Key, hmiPath);
                var row = new JObject { ["path"] = document.Key, ["kind"] = kind,
                    ["replacements"] = new JObject(uses.OrderBy(u => u.Key, StringComparer.Ordinal).Select(u => new JProperty(u.Key, u.Value))),
                    ["replacementCount"] = uses.Values.Sum() };
                rows.Add(row);
                string reason = null;
                // hmi_classic_screen_edit imports what its capture scope holds (policy v2: regular screens, templates, pop-ups).
                if (!sources.ContainsKey(document.Key)) { row["status"] = "noApplyRoute"; reason = "hmi_classic_screen_edit imports regular screens, screen templates and pop-ups only; change this " + kind + " in TIA Portal."; }
                else if (selected != null && !selected.Contains(document.Key)) { row["status"] = "notSelected"; reason = "Not listed in screenPaths."; }
                else
                {
                    try
                    {
                        string xml = Rewrite(sources[document.Key], accepted, out var replaced);
                        if (!replaced.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(uses.OrderBy(p => p.Key, StringComparer.Ordinal)))
                            throw new ArgumentException("The text rewrite and the parsed open links disagree on the replacement counts.");
                        var candidate = HmiPreservationRules.ReadXml(xml);
                        var preflight = ClassicScreenPreflight.Check(candidate, document.Value, screens.Values, nativeTags);
                        long bytes = EncodedJsonStringBytes(xml);
                        if (xml.Length > ClassicScreenBatchRules.MaxXmlLength || bytes > budget)
                            throw new ArgumentException("The rewritten screen alone exceeds the change request bound (" + bytes + " encoded bytes, " + xml.Length + " characters).");
                        row["status"] = "rewritten"; row["encodedRequestBytes"] = bytes;
                        row["xmlArtifact"] = write(document.Key, xml);
                        row["preflight"] = new JObject { ["itemCount"] = preflight["itemCount"], ["warningCount"] = ((JArray)preflight["warnings"]).Count };
                        writable.Add(Tuple.Create(document.Key, row, (string)document.Value.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("Hmi.", StringComparison.Ordinal))?.Element("AttributeList")?.Element("Name"), bytes));
                        continue;
                    }
                    catch (ArgumentException error) { row["status"] = "refused"; reason = error.Message; }
                    catch (System.Xml.XmlException error) { row["status"] = "refused"; reason = error.Message; }
                }
                row["reason"] = reason;
                foreach (var use in uses) remaining[use.Key] = (remaining.TryGetValue(use.Key, out int r) ? r : 0) + use.Value;
            }
            var batches = new JArray();
            int number = 0;
            foreach (var members in Batches(writable.Select(w => w.Item4).ToList(), maxScreens, budget))
            {
                var payload = new JObject { ["schemaVersion"] = 1, ["operation"] = "classic_xml_import", ["expectedContentHash"] = contentHash };
                var extra = new JArray();
                foreach (int i in members)
                {
                    var target = (JObject)identity.DeepClone();
                    target["objectPath"] = writable[i].Item1; target["kind"] = "hmiScreen"; target["name"] = writable[i].Item3;
                    var artifact = writable[i].Item2["xmlArtifact"].DeepClone();
                    if (payload["target"] == null) { payload["target"] = target; payload["xmlArtifact"] = artifact; }
                    else extra.Add(new JObject { ["target"] = target, ["xmlArtifact"] = artifact });
                    writable[i].Item2["batch"] = number + 1;
                }
                if (extra.Count > 0) payload["additionalScreens"] = extra;
                batches.Add(new JObject { ["batch"] = ++number, ["screens"] = new JArray(members.Select(i => writable[i].Item1)),
                    ["encodedRequestBytes"] = members.Sum(i => writable[i].Item4), ["ready"] = number == 1, ["kind"] = "hmi_classic_screen_edit", ["payload"] = payload });
            }
            return new JObject {
                ["renames"] = new JObject { ["requested"] = renames.Count, ["accepted"] = accepted.Count, ["refused"] = refused,
                    ["notFound"] = new JArray(accepted.Keys.Where(k => !found.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal)) },
                ["replacementCount"] = rows.Where(r => r.Value<string>("status") == "rewritten").Sum(r => r.Value<int>("replacementCount")),
                ["documents"] = rows,
                ["remainingOccurrences"] = new JObject(remaining.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new JProperty(p.Key, p.Value))),
                ["batches"] = batches, ["maxScreensPerBatch"] = maxScreens, ["requestByteBudget"] = budget };
        }
    }
}
