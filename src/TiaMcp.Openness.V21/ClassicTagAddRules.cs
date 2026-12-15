#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.Model
{
    /// <summary>hmi_classic_import operation classic_tag_add without Siemens objects: one PLC-backed tag added to an existing Classic
    /// tag table. The caller names the tag, the PLC member, the connection and the acquisition cycle, never Length or members. The
    /// member's data type and HMI access come from the data block's own SimaticML export; Length, Coding and the member tree come from
    /// a captured tag of the same data type (the "reference tag") whose member names equal the PLC member's. The result is the target
    /// table's before-export plus that clone, an export-shaped document for the classic_xml_import route and its exact readback.
    /// Also the Length check of hand-built tag-table documents: a wrong Length made V21 refuse the import and then end TIA Portal
    /// (field, 15 December 2026), so a Length that no captured tag proves never reaches the importer.</summary>
    internal static class ClassicTagAddRules
    {
        internal const string Operation = "classic_tag_add";
        internal const int MaxNameLength = 128, MaxPlcTagLength = 1024;
        private static readonly Regex Segment = new Regex("^(?<name>[^.\\[\\]\"]+)(\\[(?<index>-?[0-9]+)\\])?$", RegexOptions.CultureInvariant);

        internal sealed class PlcTag
        {
            internal string Block;
            internal string[] Members;
        }

        internal sealed class PlcMember
        {
            /// <summary>The native Datatype of the addressed value (the element type for an indexed array element).</summary>
            internal string DataType;
            /// <summary>The HMI DataType link name: a PLC data type unquoted, an elementary type as is.</summary>
            internal string HmiDataType;
            /// <summary>Member paths below the addressed value, as the HMI tag's member tree names them; arrays are not descended.</summary>
            internal HashSet<string> Members;
            /// <summary>The addressed member, its ancestors or members below it with ExternalAccessible=false (HMI cannot reach them).</summary>
            internal List<string> NotAccessible;
        }

        /// <summary>"DB.member.sub" or "DB.array[3].sub" as hmi_classic_tag_tables reports plcTag; the block name may be quoted.
        /// shortcut: data block members only (no PLC tag-table tags, no dots or quotes in member names); classic_xml_import covers the rest.</summary>
        internal static PlcTag ParsePlcTag(string plcTag)
        {
            if (string.IsNullOrWhiteSpace(plcTag) || plcTag.Length > MaxPlcTagLength || plcTag != plcTag.Trim() || plcTag.Any(char.IsControl))
                throw new ArgumentException("plcTag must be a data block member path such as DB_Name.Member.Sub of at most " + MaxPlcTagLength + " characters.");
            string block, rest;
            if (plcTag[0] == '"')
            {
                int end = plcTag.IndexOf('"', 1);
                if (end < 2 || end + 1 >= plcTag.Length || plcTag[end + 1] != '.') throw new ArgumentException("plcTag with a quoted block name must read \"Block\".Member.");
                block = plcTag.Substring(1, end - 1); rest = plcTag.Substring(end + 2);
            }
            else
            {
                int dot = plcTag.IndexOf('.');
                if (dot < 1) throw new ArgumentException("classic_tag_add takes a data block member (DB_Name.Member); PLC tag-table tags and whole blocks use classic_xml_import.");
                block = plcTag.Substring(0, dot); rest = plcTag.Substring(dot + 1);
            }
            var members = rest.Split('.');
            if (block.IndexOfAny(new[] { '[', ']', '"' }) >= 0 || members.Any(m => !Segment.IsMatch(m)))
                throw new ArgumentException("plcTag segments must be plain member names, each optionally with one [index].");
            return new PlcTag { Block = block, Members = members };
        }

        /// <summary>The addressed member of a data block's SimaticML export (global or instance DB; local names compared ordinally).</summary>
        internal static PlcMember ResolveMember(XDocument blockExport, PlcTag path)
        {
            var sections = blockExport.Descendants().FirstOrDefault(e => e.Name.LocalName == "Sections");
            if (sections == null) throw new ArgumentException("The data block " + path.Block + " export has no interface.");
            IEnumerable<XElement> candidates = sections.Elements().Where(e => e.Name.LocalName == "Section").SelectMany(Members);
            var chain = new List<XElement>();
            string dataType = null;
            foreach (string segment in path.Members)
            {
                var match = Segment.Match(segment);
                string name = match.Groups["name"].Value;
                var member = candidates.FirstOrDefault(m => (string)m.Attribute("Name") == name)
                    ?? throw new ArgumentException("The data block " + path.Block + " has no member " + string.Join(".", chain.Select(m => (string)m.Attribute("Name")).Concat(new[] { name })) + ".");
                chain.Add(member);
                dataType = (string)member.Attribute("Datatype") ?? "";
                if (match.Groups["index"].Success)
                {
                    int of = dataType.IndexOf(" of ", StringComparison.OrdinalIgnoreCase);
                    if (!dataType.StartsWith("Array", StringComparison.OrdinalIgnoreCase) || of < 0) throw new ArgumentException(segment + " indexes a member that is no array.");
                    dataType = dataType.Substring(of + 4).Trim();
                }
                candidates = Children(member);
            }
            var last = chain[chain.Count - 1];
            if (dataType.StartsWith("Array", StringComparison.OrdinalIgnoreCase) || dataType.StartsWith("Struct", StringComparison.OrdinalIgnoreCase)
                || dataType.StartsWith("String", StringComparison.OrdinalIgnoreCase) || dataType.StartsWith("WString", StringComparison.OrdinalIgnoreCase) || dataType.Length == 0)
                throw new ArgumentException("classic_tag_add covers members of a PLC data type or an elementary type; " + (dataType.Length == 0 ? "this member has no data type" : dataType)
                    + " (arrays, anonymous structs and strings, whose HMI Length varies) uses classic_xml_import.");
            var notAccessible = chain.Where(NotAccessible).Select(m => string.Join(".", chain.TakeWhile(c => c != m).Concat(new[] { m }).Select(c => (string)c.Attribute("Name")))).ToList();
            var members = new HashSet<string>(StringComparer.Ordinal);
            Walk(last, path.Members[path.Members.Length - 1], "", members, notAccessible, 0);
            bool quoted = dataType.Length > 2 && dataType[0] == '"' && dataType[dataType.Length - 1] == '"';
            return new PlcMember { DataType = dataType, HmiDataType = quoted ? dataType.Substring(1, dataType.Length - 2) : dataType, Members = members, NotAccessible = notAccessible };
        }

        private static IEnumerable<XElement> Members(XElement section) => section.Elements().Where(e => e.Name.LocalName == "Member");

        private static IEnumerable<XElement> Children(XElement member) => Members(member)
            .Concat(member.Elements().Where(e => e.Name.LocalName == "Sections").SelectMany(s => s.Elements()).Where(s => s.Name.LocalName == "Section").SelectMany(Members));

        private static bool NotAccessible(XElement member) => member.Elements().Where(e => e.Name.LocalName == "AttributeList").Elements()
            .Any(a => (string)a.Attribute("Name") == "ExternalAccessible" && string.Equals(a.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase));

        private static void Walk(XElement owner, string ownerName, string prefix, HashSet<string> members, List<string> notAccessible, int depth)
        {
            if (depth > 32) throw new ArgumentException("The PLC member nests deeper than 32 levels.");
            if (((string)owner.Attribute("Datatype") ?? "").StartsWith("Array", StringComparison.OrdinalIgnoreCase) && depth > 0) return;
            foreach (var child in Children(owner))
            {
                string path = prefix + (prefix.Length == 0 ? "" : ".") + (string)child.Attribute("Name");
                members.Add(path);
                if (NotAccessible(child)) notAccessible.Add(ownerName + "." + path);
                Walk(child, ownerName, path, members, notAccessible, depth + 1);
            }
        }

        /// <summary>The member paths of a Classic tag element as the PLC walk names them: struct members by name, array members not descended.</summary>
        internal static HashSet<string> TagMembers(XElement tag)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            void Walk(XElement owner, string prefix, int depth)
            {
                if (depth > 32) throw new ArgumentException("A Classic HMI tag nests members deeper than 32 levels.");
                var children = owner.Elements("ObjectList").Elements().Where(IsMember).ToArray();
                if (children.Any(c => (TextOf(c, "Name") ?? "").StartsWith("[", StringComparison.Ordinal))) return;
                foreach (var child in children)
                {
                    string path = prefix + (prefix.Length == 0 ? "" : ".") + TextOf(child, "Name");
                    result.Add(path);
                    Walk(child, path, depth + 1);
                }
            }
            Walk(tag, "", 0);
            return result;
        }

        private static bool IsMember(XElement e) => e.Name.LocalName == "Hmi.Tag.TagStructureMember" || e.Name.LocalName == "Hmi.Tag.TagArrayMember";

        internal static string TextOf(XElement owner, string attribute) => owner.Elements("AttributeList").Elements(attribute).FirstOrDefault()?.Value;
        internal static string Link(XElement tag, string link) => tag.Elements("LinkList").Elements(link).Elements("Name").FirstOrDefault()?.Value;

        /// <summary>The first usable reference tag in the given order: PLC-linked, symbolic, the same DataType and HmiDataType, and
        /// exactly the PLC member's member names (a tag out of step with its PLC data type would carry a stale Length). Null when none.</summary>
        internal static XElement FindReference(IEnumerable<XElement> tags, PlcMember member, out int skipped)
        {
            skipped = 0;
            foreach (var tag in tags)
            {
                if (Link(tag, "DataType") != member.HmiDataType || Link(tag, "ControllerTag") == null || Link(tag, "Connection") == null) continue;
                if (Link(tag, "HmiDataType") is string hmiType && hmiType != member.HmiDataType) continue;
                if (TextOf(tag, "AddressAccessMode") == "Absolute" || !string.IsNullOrEmpty(TextOf(tag, "LogicalAddress"))) { skipped++; continue; }
                if (!TagMembers(tag).SetEquals(member.Members)) { skipped++; continue; }
                return tag;
            }
            return null;
        }

        /// <summary>The import document: the target table's export plus a clone of the reference tag with the requested name and links.
        /// The clone keeps only the reference's attributes and member tree: texts (comments, the TagValue) and every other child object
        /// are left out, so nothing of another tag's description, logging or alarms is copied. Export-local IDs continue the table's.</summary>
        internal static XDocument Compose(XDocument tableExport, XElement reference, string name, string plcTag, string connection, string cycle, out List<string> notCopied)
        {
            var document = new XDocument(tableExport);
            var root = HmiPreservationRules.ClassicImportRoot(document);
            if (root.Name.LocalName != "Hmi.Tag.TagTable") throw new ArgumentException("classic_tag_add needs a Classic tag table as target.");
            var clone = new XElement(reference);
            notCopied = new List<string>();
            foreach (var list in clone.DescendantsAndSelf("ObjectList").ToList())
                foreach (var child in list.Elements().Where(e => !IsMember(e)).ToList())
                {
                    notCopied.Add(child.Name.LocalName + (child.Attribute("CompositionName") is XAttribute c ? " " + c.Value : ""));
                    child.Remove();
                }
            foreach (var list in clone.DescendantsAndSelf("ObjectList").Where(l => !l.HasElements).ToList()) list.Remove();
            var names = clone.Elements("AttributeList").Elements("Name").ToArray();
            if (names.Length != 1) throw new ArgumentException("The reference tag has no single Name.");
            names[0].Value = name;
            SetLink(clone, "AcquisitionCycle", cycle);
            SetLink(clone, "Connection", connection);
            SetLink(clone, "ControllerTag", plcTag);
            long next = document.Descendants().Attributes("ID").Select(a => long.TryParse(a.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long v) ? v : -1).DefaultIfEmpty(-1).Max() + 1;
            foreach (var id in clone.DescendantsAndSelf().Attributes("ID")) id.Value = (next++).ToString("X", CultureInfo.InvariantCulture);
            var objects = root.Element("ObjectList");
            if (objects == null) root.Add(objects = new XElement("ObjectList"));
            var lastTag = objects.Elements("Hmi.Tag.Tag").LastOrDefault();
            if (lastTag != null) lastTag.AddAfterSelf(clone); else objects.Add(clone);
            return document;
        }

        // Links keep the export's alphabetical order; a missing one is inserted before the first link that sorts after it.
        private static void SetLink(XElement tag, string link, string value)
        {
            var links = tag.Element("LinkList");
            if (links == null) (tag.Element("AttributeList") ?? throw new ArgumentException("The reference tag has no AttributeList.")).AddAfterSelf(links = new XElement("LinkList"));
            var existing = links.Elements(link).ToArray();
            if (existing.Length > 1) throw new ArgumentException("The reference tag has more than one " + link + " link.");
            var element = new XElement(link, new XAttribute("TargetID", "@OpenLink"), new XElement("Name", value));
            if (existing.Length == 1) { existing[0].ReplaceWith(element); return; }
            var after = links.Elements().FirstOrDefault(e => string.CompareOrdinal(e.Name.LocalName, link) > 0);
            if (after != null) after.AddBeforeSelf(element); else links.Add(element);
        }

        /// <summary>Why a hand-built tag-table document must not reach the importer, or null. Each PLC-linked root tag with a Length that
        /// is new or differs from the same-named tag of <paramref name="before"/> (null for a new table) needs a captured PLC-linked tag of
        /// the same DataType with that Length. String types are not checked: their Length is the declared string size, not the type's.</summary>
        internal static string LengthRefusal(XElement supplied, XElement before, IEnumerable<XElement> references)
        {
            var existing = (before?.Elements("ObjectList").Elements("Hmi.Tag.Tag") ?? Enumerable.Empty<XElement>())
                .GroupBy(t => TextOf(t, "Name") ?? "", StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            Dictionary<string, Dictionary<string, string>> proven = null;
            foreach (var tag in supplied.Elements("ObjectList").Elements("Hmi.Tag.Tag"))
            {
                string name = TextOf(tag, "Name"), length = TextOf(tag, "Length"), type = Link(tag, "DataType");
                if (length == null || type == null || Link(tag, "ControllerTag") == null) continue;
                if (type.StartsWith("String", StringComparison.OrdinalIgnoreCase) || type.StartsWith("WString", StringComparison.OrdinalIgnoreCase)) continue;
                if (name != null && existing.TryGetValue(name, out var old) && Link(old, "DataType") == type && TextOf(old, "Length") == length) continue;
                if (proven == null)
                {
                    proven = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                    foreach (var reference in references.Where(r => Link(r, "ControllerTag") != null))
                        if (Link(reference, "DataType") is string referenceType && TextOf(reference, "Length") is string referenceLength)
                        {
                            if (!proven.TryGetValue(referenceType, out var lengths)) proven[referenceType] = lengths = new Dictionary<string, string>(StringComparer.Ordinal);
                            if (!lengths.ContainsKey(referenceLength)) lengths[referenceLength] = TextOf(reference, "Name");
                        }
                }
                if (proven.TryGetValue(type, out var known) && known.ContainsKey(length)) continue;
                return known != null
                    ? "Tag " + name + ": Length " + length + " differs from the Length of data type " + type + " in the captured tags (" + string.Join(", ", known.Select(k => k.Key + " in " + k.Value)) + "). TIA refuses such an import and can end TIA Portal; copy the Length of a captured tag, omit Length (TIA derives it from the PLC data type) or use classic_tag_add."
                    : "Tag " + name + ": no captured PLC-linked tag of data type " + type + " proves Length " + length + ". A wrong Length makes TIA refuse the import and can end TIA Portal; omit Length (TIA derives it from the PLC data type) or use classic_tag_add.";
            }
            return null;
        }
    }
}
