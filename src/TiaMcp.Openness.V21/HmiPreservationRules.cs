#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Globalization;

namespace TiaMcp.Model
{
    /// <summary>HMI preservation deliberately does not reuse PLC XML normalization.</summary>
    internal static class HmiPreservationRules
    {
        internal const int PolicyVersion = 1;
        // v2 (30 November 2026) adds screen templates and pop-up screens to the edited and compared scope; v1 covered regular screens only.
        internal const string ClassicScreenPolicy = "classic-screens-templates-popups-selected-hmi-v2";
        // The root elements and inventory path segments of the three Classic screen kinds the bounded screen edit imports, in the same order.
        internal static readonly string[] ClassicScreenEditRoots = { "Hmi.Screen.Screen", "Hmi.Screen.ScreenTemplate", "Hmi.Screen.ScreenPopup" };
        internal static readonly string[] ClassicScreenEditSegments = { "/screens/", "/screenTemplates/", "/screenPopups/" };
        internal const string ClassicScreenExportNote = "Only regular screens, screen templates and pop-up screens of the selected Classic HMI are exported and compared. Graphic lists, images, tag tables, connections, scripts, text lists, slide-ins, global/overview screens, alarms, libraries and other HMI targets are not compared. Screen references are retained in XML; their external dependency content is not verified. This is not whole-HMI preservation or runtime verification.";
        internal const long MaxDocumentBytes = 64L * 1024 * 1024;
        // The two coverage notes every Unified capture records; hmi_text_list_import and hmi_external_tag_create accept exactly these (HmiEngineeringRules.StandingNotes).
        internal const string UnifiedTagTableExportNote = "Unified tag tables were exported using their documented native composition export. Export stability, full dependency closure and unrelated-resource preservation remain unqualified.";
        internal const string UnifiedTypedReadbackNote = "Unified typed readback compares the public V21 object model (screens, items, dynamizations, event handlers with hashed script code, parts, translations, tags, alarms, logs, audit, runtime settings, groups, lists, script modules) per node. V21 has no Screen.Export, so payloads without a public getter remain uncompared; this readback is not natively qualified.";
        // The coverage note every Classic capture records once per target; hmi_classic_import accepts exactly it (HmiEngineeringRules.StandingNotes).
        internal const string ClassicExportNote = "All exposed Classic screen/template/popup/slide-in/global/overview, tag-table, connection, cycle, script and text/graphic-list exports are captured. The installed HmiTarget has no public alarm composition; embedded/resource dependency closure and export stability still need exact-profile native qualification.";
        // A Classic tag-table import cannot write graphic lists, so its capture leaves them out while their native export stays
        // blocked (HmiNativeExportSafety); every other Classic export is still captured and compared.
        internal const string ClassicTagTablePolicy = "classic-tag-table-import-without-graphic-lists-v1";
        // With --enable-fingerprint-reuse a Classic tag-table import captures only the tag tables of its own HMI: the import writes
        // one table (classic_tag_table_create adds one beside it), and tag names are unique across an HMI's tables.
        internal const string ClassicTagTablesOnlyPolicy = "classic-tag-tables-selected-hmi-v1";
        internal const string ClassicTagTablesOnlyNote = "Only the Classic tag tables of the selected HMI are exported and compared (Host --enable-fingerprint-reuse). Screens, templates, pop-ups, slide-ins, global/overview screens, connections, cycles, scripts, text and graphic lists and other HMI targets are not exported or compared; a tag-table import writes none of them, and references to its tags are checked only by the compile comparison. This is not whole-HMI preservation.";
        internal const string ClassicGraphicListExcludedNote = "Classic graphic lists are not exported or compared: their native export is blocked after an HmiOpenLink conversion failure terminated TIA Portal. A tag-table import does not write graphic lists; their content and references to them are not verified by this capture.";

        internal static string Hash(string value)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
        }

        // TIA's Unified export helper keeps its process ID and port in the export folder while it runs (route run hr5): process
        // metadata that a capture finds only when it races the helper. Exactly these two names; anything else stays content.
        internal static bool IsExportHelperFile(string relative) => relative == ".ile/ItLikeEs.pid" || relative == ".ile/ItLikeEs.port";

        // XDocument.ToString drops the XML declaration that TIA's exports carry and RequireExactDocument compares (route run hr1).
        internal static void WriteXml(XDocument document, string path) => document.Save(path, SaveOptions.DisableFormatting);

        internal static XDocument ReadXml(string xml)
        {
            if (xml == null || Encoding.UTF8.GetByteCount(xml) > MaxDocumentBytes)
                throw new ArgumentException("HMI export exceeds the 64 MiB preservation bound.");
            using (var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxDocumentBytes }))
                return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }

        // The exact exported owner ID and qualified property name are mandatory.
        // No XPath, same-name lookup, GUID removal, event stripping or translated-text
        // normalization is accepted. An export ID is local to this one artifact.
        internal static XDocument PatchClassicScalar(XDocument original, string nativeOwnerType, string exportedOwnerId,
            string qualifiedPropertyName, string expected, string replacement)
        {
            if (original == null) throw new ArgumentNullException(nameof(original));
            if (nativeOwnerType != "Hmi.Screen.Screen" || qualifiedPropertyName != "BackColor")
                throw new ArgumentException("The Classic scalar allowlist is the exported screen BackColor property only.");
            if (string.IsNullOrWhiteSpace(exportedOwnerId)) throw new ArgumentException("An observed export-local object ID is required.");
            ClassicColor(replacement);
            var result = new XDocument(original);
            var owner = result.Descendants().Where(e => e.Name == XName.Get(nativeOwnerType) && e.Attribute("ID")?.Value == exportedOwnerId).ToArray();
            if (owner.Length != 1) throw new ArgumentException("The exact export-local HMI owner must occur once.");
            var property = owner[0].Elements("AttributeList").Elements(XName.Get(qualifiedPropertyName)).ToArray();
            if (property.Length != 1 || !IsPlainScalar(property[0]) || property[0].Value != expected)
                throw new ArgumentException("The exact scalar property is missing, ambiguous, non-scalar, or stale.");
            property[0].Value = replacement;
            return result;
        }

        // A Classic import document carries exactly one exported object; with current, it must be
        // that object's native type and exported name. The envelope is Engineering/DocumentInfo only.
        internal static XElement ClassicImportRoot(XDocument document, XElement current = null)
        {
            if (document?.Root?.Name != XName.Get("Document")) throw new ArgumentException("A Classic import requires a native /Document export.");
            if (document.Declaration?.Encoding is string encoding && !string.Equals(encoding, "utf-8", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A Classic import document must be UTF-8.");
            var roots = document.Root.Elements().Where(e => e.Name != XName.Get("Engineering") && e.Name != XName.Get("DocumentInfo")).ToArray();
            if (roots.Length != 1 || roots[0].Name.Namespace != XNamespace.None || !roots[0].Name.LocalName.StartsWith("Hmi.", StringComparison.Ordinal))
                throw new ArgumentException("A Classic import document must contain exactly one exported Hmi.* engineering object.");
            Func<XElement, string[]> names = e => e.Elements("AttributeList").Elements("Name").Select(n => n.Value).ToArray();
            if (current != null && (roots[0].Name != current.Name || !names(roots[0]).SequenceEqual(names(current))))
                throw new ArgumentException("The supplied document does not describe the exact current Classic object type and name.");
            return roots[0];
        }

        internal static int[] ClassicColor(string value)
        {
            var parts = (value ?? "").Split(',');
            if (parts.Length != 3) throw new ArgumentException("Classic BackColor requires an explicit RGB triple, for example 204, 204, 204.");
            var result = new int[3];
            for (int i = 0; i < parts.Length; i++)
                if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out result[i]) || result[i] < 0 || result[i] > 255)
                    throw new ArgumentException("Each Classic BackColor RGB component must be an integer from 0 through 255.");
            if (value != string.Join(", ", result.Select(v => v.ToString(CultureInfo.InvariantCulture))))
                throw new ArgumentException("Classic BackColor requires canonical decimal RGB spelling, for example 204, 204, 204.");
            return result;
        }

        internal static void RequireExactDocument(XDocument expected, XDocument actual)
        {
            // No native normalizations have been qualified for either family.
            // Retain whitespace, namespaces, unknown payloads, bindings, events,
            // translations, resource IDs and library type/version identities.
            // XNode.DeepEquals excludes the XML declaration.
            if (expected.Declaration?.ToString() != actual.Declaration?.ToString() || !XNode.DeepEquals(expected, actual))
                throw new ArgumentException("PreservationMismatch: HMI export differs from the exact prepared document; no normalization is qualified.");
        }

        internal static XDocument NormalizeClassicExport(XDocument document)
        {
            var copy = new XDocument(document);
            if (copy.Root?.Name != XName.Get("Document")) throw new ArgumentException("Unknown Classic export document root.");
            var metadata = copy.Root.Elements("DocumentInfo").ToArray();
            if (metadata.Length > 1) throw new ArgumentException("Ambiguous Classic export metadata envelope.");
            var timestamps = metadata.SelectMany(e => e.Elements("Created")).ToArray();
            if (timestamps.Length > 1) throw new ArgumentException("Ambiguous Classic export creation timestamp.");
            if (timestamps.Length == 1)
            {
                var timestamp = timestamps[0];
                if (!IsPlainScalar(timestamp) || !DateTimeOffset.TryParse(timestamp.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                    throw new ArgumentException("Unrecognized native export timestamp shape; do not normalize unknown payload.");
                // Sole normalization: public export-time metadata, proven by retained
                // unchanged V21 Update 2 tag-table exports before/after native reopen.
                // A Created field anywhere else remains engineering content.
                timestamp.Value = "export-time-metadata";
            }
            return copy;
        }

        // Assigning XElement.Value would silently erase comments, processing
        // instructions and CDATA boundaries. Such payloads are not an observed
        // native scalar and cannot be consumed by a patch or normalization.
        private static bool IsPlainScalar(XElement element)
            => !element.HasAttributes && element.Nodes().Count() == 1 && element.FirstNode?.GetType() == typeof(XText);

        internal static string ClassicContentHash(string xml) => ClassicContentHash(ReadXml(xml));

        // For a document already read with ReadXml; NormalizeClassicExport works on a copy, so the document is left unchanged.
        internal static string ClassicContentHash(XDocument document)
            => Hash(NormalizeClassicExport(document).ToString(SaveOptions.DisableFormatting));

        internal static void RequireClassicDocumentPreservation(XDocument expected, XDocument actual)
            => RequireExactDocument(NormalizeClassicExport(expected), NormalizeClassicExport(actual));

        /// <summary>The two documents the readback of a Classic import compares; for a tag-table document (tag table, created table, added tag)
        /// (OpennessSession.RequireClassicReadback): the re-export must equal the supplied document as EngineeringSources.RequireNativePreservation compares (DocumentInfo, export-local IDs, formatting
        /// ignored), after two rules on both sides; any other document (a screen) is compared unchanged. A MultilingualText whose texts are all empty is dropped, and with it an
        /// ObjectList left without elements: V21 adds an empty TagValue text (de/en/nl items with empty Text) to an imported tag
        /// that the document omitted (field, 15 December 2026), and an empty text carries the same content as none. A PLC-linked
        /// root tag whose supplied element has no Length keeps none in the readback either: TIA derives it from the PLC data type.</summary>
        internal static XDocument[] ClassicReadbackForms(XDocument expected, XDocument actual)
        {
            var supplied = new XDocument(expected);
            var exported = new XDocument(actual);
            // Tag tables only: screen readback stays strict.
            if (supplied.Root?.Elements().Any(e => e.Name.LocalName == "Hmi.Tag.TagTable") != true) return new[] { supplied, exported };
            var derived = new HashSet<string>(RootTags(supplied).Where(t => TagText(t, "Length") == null && t.Elements("LinkList").Elements("ControllerTag").Any())
                .Select(t => TagText(t, "Name")).Where(n => n != null), StringComparer.Ordinal);
            foreach (var tag in RootTags(exported).Where(t => derived.Contains(TagText(t, "Name") ?? "")))
                tag.Elements("AttributeList").Elements("Length").Remove();
            DropEmptyTexts(supplied);
            DropEmptyTexts(exported);
            return new[] { supplied, exported };
        }

        private static string TagText(XElement tag, string attribute) => tag.Elements("AttributeList").Elements(attribute).FirstOrDefault()?.Value;

        private static IEnumerable<XElement> RootTags(XDocument document)
            => document.Root?.Elements().Where(e => e.Name.LocalName == "Hmi.Tag.TagTable").Elements("ObjectList").Elements("Hmi.Tag.Tag") ?? Enumerable.Empty<XElement>();

        private static void DropEmptyTexts(XDocument document)
        {
            foreach (var text in document.Descendants().Where(e => e.Name.LocalName == "MultilingualText").ToList())
                if (text.Descendants().Where(e => e.Name.LocalName == "Text").All(t => string.IsNullOrWhiteSpace(t.Value))) text.Remove();
            foreach (var list in document.Descendants().Where(e => e.Name.LocalName == "ObjectList" && !e.HasElements).ToList()) list.Remove();
        }

        internal static string ScopeHash(string family, IDictionary<string, string> nativeArtifactHashes, bool complete, string scopePolicy = null)
        {
            HmiRecipeRules.RequireFamily(family);
            if (!complete) throw new ArgumentException("PreservationUnavailable: incomplete HMI exports/readback cannot establish a content fingerprint.");
            if (nativeArtifactHashes == null || nativeArtifactHashes.Count == 0 || nativeArtifactHashes.Count > 50000)
                throw new ArgumentException("A bounded, nonempty complete native-artifact manifest is required.");
            if (scopePolicy != null && scopePolicy != ClassicScreenPolicy && scopePolicy != ClassicTagTablePolicy && scopePolicy != ClassicTagTablesOnlyPolicy) throw new ArgumentException("Unknown preservation scope policy.");
            var text = new StringBuilder("hmi-preservation-v1\n" + family + "\n" + (scopePolicy == null ? "" : scopePolicy + "\n"));
            foreach (var pair in nativeArtifactHashes.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Any(char.IsControl) || pair.Value == null || pair.Value.Length != 64
                    || pair.Value.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("Invalid native artifact identity or SHA-256.");
                text.Append(pair.Key.Length).Append(':').Append(pair.Key).Append(':').Append(pair.Value.ToLowerInvariant()).Append('\n');
            }
            return Hash(text.ToString());
        }

        internal static void RequireUnrelatedPreserved(IDictionary<string, string> before, IDictionary<string, string> after,
            IEnumerable<string> intendedChangedPaths, IEnumerable<string> intendedCreatedPaths)
        {
            var changed = new HashSet<string>(intendedChangedPaths ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var created = new HashSet<string>(intendedCreatedPaths ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            if (changed.Overlaps(created) || changed.Any(p => !before.ContainsKey(p)) || created.Any(before.ContainsKey))
                throw new ArgumentException("The prepared preservation delta is contradictory.");
            if (!new HashSet<string>(before.Keys.Concat(created), StringComparer.Ordinal).SetEquals(after.Keys))
                throw new ArgumentException("PreservationMismatch: an unrelated HMI native artifact was created or removed.");
            foreach (var pair in before)
                if (!changed.Contains(pair.Key) && !string.Equals(pair.Value, after[pair.Key], StringComparison.Ordinal))
                    throw new ArgumentException("PreservationMismatch: unrelated HMI content changed: " + pair.Key);
        }

        // Artifacts at or below the given roots may change, appear or disappear; every other artifact must stay identical.
        internal static void RequireUnrelatedPreservedOutsideSubtrees(IDictionary<string, string> before, IDictionary<string, string> after, params string[] roots)
        {
            if (roots == null || roots.Length == 0 || roots.Any(r => string.IsNullOrEmpty(r) || r.EndsWith("/", StringComparison.Ordinal)))
                throw new ArgumentException("The prepared preservation delta is contradictory.");
            Func<KeyValuePair<string, string>, bool> outside = pair => !roots.Any(r => pair.Key == r || pair.Key.StartsWith(r + "/", StringComparison.Ordinal));
            RequireUnrelatedPreserved(before.Where(outside).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
                after.Where(outside).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal), Array.Empty<string>(), Array.Empty<string>());
        }

        // A created object may add only its own typed-readback subtree, which must appear and never pre-exist.
        internal static void RequireOnlyCreatedSubtree(IDictionary<string, string> before, IDictionary<string, string> after, string createdObjectPath)
        {
            Func<string, bool> created = path => path == createdObjectPath || path.StartsWith(createdObjectPath + "/", StringComparison.Ordinal);
            if (string.IsNullOrEmpty(createdObjectPath) || before.Keys.Any(created)) throw new ArgumentException("The prepared preservation delta is contradictory.");
            if (!after.ContainsKey(createdObjectPath)) throw new ArgumentException("PreservationMismatch: the created HMI object is absent from the typed readback.");
            RequireUnrelatedPreserved(before, after, Array.Empty<string>(), after.Keys.Where(created));
        }

        // A tag-table export directory has no qualified per-file layout: every file under the
        // created tag's table export may change or appear; any other artifact must stay identical.
        // The created object's own typed-readback subtree may appear, but never pre-exist.
        internal static void RequireUnrelatedPreservedOutside(IDictionary<string, string> before, IDictionary<string, string> after, string exportPrefix, string createdObjectPath = "")
        {
            if (string.IsNullOrEmpty(exportPrefix) || !exportPrefix.EndsWith("/export/", StringComparison.Ordinal))
                throw new ArgumentException("The prepared preservation delta is contradictory.");
            Func<string, bool> inside = path => path.StartsWith(exportPrefix, StringComparison.Ordinal);
            Func<string, bool> created = path => !string.IsNullOrEmpty(createdObjectPath) && (path == createdObjectPath || path.StartsWith(createdObjectPath + "/", StringComparison.Ordinal));
            if (!after.Keys.Any(inside)) throw new ArgumentException("PreservationMismatch: the changed tag table no longer exports any native artifact.");
            if (before.Keys.Any(created)) throw new ArgumentException("The prepared preservation delta is contradictory.");
            RequireUnrelatedPreserved(before, after, before.Keys.Where(inside), after.Keys.Where(k => (inside(k) || created(k)) && !before.ContainsKey(k)));
        }
    }
}
