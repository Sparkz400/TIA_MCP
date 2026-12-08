using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace TiaMcp.Model
{
    /// <summary>Creating a Classic HMI tag table from a complete native export document (hmi_classic_import operation
    /// classic_tag_table_create). V21's TagTableComposition has Import(FileInfo, ImportOptions) and CreateFrom(MasterCopy) but no
    /// Create(name), so the document is imported with ImportOptions.None beside an existing table. The document must be
    /// export-shaped (typically a renamed copy of an existing table's export): the native re-export of the new table must equal
    /// it apart from DocumentInfo, export-local IDs and formatting, as for classic_xml_import.</summary>
    internal static class ClassicTagTableCreateRules
    {
        internal const int MaxTags = 4096;
        internal const int MaxNameLength = 128;

        internal sealed class TableDocument
        {
            internal string Table { get; set; }
            internal string[] Tags { get; set; }
        }

        /// <summary>The new table's name and its root tag names; refuses anything but one exported Hmi.Tag.TagTable.</summary>
        internal static TableDocument Describe(XDocument document)
        {
            var root = HmiPreservationRules.ClassicImportRoot(document);
            if (root.Name.LocalName != "Hmi.Tag.TagTable") throw new ArgumentException("classic_tag_table_create imports exactly one exported Hmi.Tag.TagTable; screens and other objects use classic_xml_import.");
            string table = Name(root, "The tag table");
            var tags = root.Elements("ObjectList").Elements("Hmi.Tag.Tag").Select(t => Name(t, "Every tag")).ToArray();
            if (tags.Length > MaxTags) throw new ArgumentException("A created tag table is bounded to " + MaxTags + " tags.");
            var duplicate = tags.GroupBy(t => t, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null) throw new ArgumentException("The document names tag " + duplicate.Key + " more than once.");
            return new TableDocument { Table = table, Tags = tags };
        }

        /// <summary>A conflict with the HMI's existing tables or tags (names compared ignoring case, as the TIA editor does),
        /// or null. Import with ImportOptions.None would refuse an existing table natively; a clashing tag name is refused here
        /// before anything is written.</summary>
        internal static string Conflict(TableDocument document, IEnumerable<string> existingTables, IEnumerable<string> existingTags)
        {
            if (existingTables.Contains(document.Table, StringComparer.OrdinalIgnoreCase))
                return "The HMI already has a tag table named " + document.Table + "; classic_xml_import overwrites an existing table.";
            var tags = new HashSet<string>(existingTags, StringComparer.OrdinalIgnoreCase);
            var clashes = document.Tags.Where(tags.Contains).Take(16).ToArray();
            return clashes.Length == 0 ? null : "The HMI already has tags with these names (rename them in the document): " + string.Join(", ", clashes);
        }

        /// <summary>The created table's identity path: the anchor table's folder plus the new table's segment.</summary>
        internal static string SiblingPath(string anchorPath, string anchorSegment, string createdSegment)
        {
            if (string.IsNullOrEmpty(anchorPath) || string.IsNullOrEmpty(anchorSegment) || string.IsNullOrEmpty(createdSegment)
                || !anchorPath.EndsWith("/" + anchorSegment, StringComparison.Ordinal) || anchorPath.IndexOf("/tagTables/", StringComparison.Ordinal) < 0)
                throw new ArgumentException("The target must be the exact identity of an existing Classic tag table.");
            return anchorPath.Substring(0, anchorPath.Length - anchorSegment.Length) + createdSegment;
        }

        private static string Name(XElement element, string label)
        {
            var names = element.Elements("AttributeList").Elements("Name").ToArray();
            string value = names.Length == 1 && !names[0].HasElements && !names[0].HasAttributes ? names[0].Value : null;
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxNameLength || value.Any(char.IsControl) || value != value.Trim())
                throw new ArgumentException(label + " needs exactly one plain Name of 1 to " + MaxNameLength + " characters without surrounding spaces.");
            return value;
        }
    }
}
