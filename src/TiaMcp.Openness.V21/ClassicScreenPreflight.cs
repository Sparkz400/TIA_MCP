using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Model
{
    internal static class ClassicScreenPreflight
    {
        internal static IEnumerable<XElement> Items(XDocument document) => document.Descendants("Hmi.Screen.ScreenLayer").Elements("ObjectList").Elements();
        internal static string Attribute(XElement item, string name) => (string)item.Element("AttributeList")?.Element(name);
        internal static HashSet<string> References(XDocument document) => new HashSet<string>(document.Descendants("Tag").Elements("Name").Select(x => x.Value), StringComparer.Ordinal);
        internal static bool UsesRoot(string reference, string root) => new[] { root, "\"" + root + "\"" }.Any(name => reference == name
            || reference.StartsWith(name + ".", StringComparison.Ordinal) || reference.StartsWith(name + "[", StringComparison.Ordinal));
        internal static HashSet<string> NativeTags(IEnumerable<XDocument> tables)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tag in tables.SelectMany(d => d.Descendants("Hmi.Tag.Tag")))
            {
                string name = Attribute(tag, "Name");
                if (string.IsNullOrEmpty(name)) continue;
                Walk(tag, name, result); Walk(tag, "\"" + name + "\"", result);
            }
            return result;
        }
        private static void Walk(XElement tag, string path, HashSet<string> result)
        {
            result.Add(path);
            foreach (var child in tag.Element("ObjectList")?.Elements() ?? Enumerable.Empty<XElement>())
                if (child.Name.LocalName == "Hmi.Tag.TagStructureMember" || child.Name.LocalName == "Hmi.Tag.TagArrayMember")
                {
                    string name = Attribute(child, "Name");
                    if (!string.IsNullOrEmpty(name)) Walk(child, path + (name.StartsWith("[", StringComparison.Ordinal) ? "" : ".") + name, result);
                }
        }
        internal static JObject Check(XDocument candidate, XDocument original, IEnumerable<XDocument> baseline, ISet<string> knownTags)
        {
            var root = HmiPreservationRules.ClassicImportRoot(candidate, HmiPreservationRules.ClassicImportRoot(original));
            if (!HmiPreservationRules.ClassicScreenEditRoots.Contains(root.Name.LocalName)) throw new ArgumentException("Preflight accepts Classic regular screens, screen templates and pop-up screens only.");
            var documents = baseline.ToArray();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in candidate.Descendants().Attributes("ID"))
                if (!ids.Add(id.Value)) throw new ArgumentException("Duplicate native XML ID: " + id.Value);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var warnings = new JArray();
            int width = Number(root, "Width"), height = Number(root, "Height");
            var graphics = documents.SelectMany(Items).Where(x => x.Name.LocalName == "Hmi.Screen.GraphicIOField")
                .GroupBy(GraphicName).ToDictionary(g => g.Key, g => new HashSet<string>(g.Select(Size)), StringComparer.Ordinal);
            var languages = new HashSet<string>(original.Descendants("MultilingualTextItem").Select(x => Attribute(x, "Culture")).Where(x => x != null), StringComparer.Ordinal);
            // Items the edit leaves as they are keep their native state: an item already outside the rectangle (observed
            // 30 November 2026: a scrollbar on a Classic RT Advanced screen) is TIA's own content, not the edit's. Each check
            // below exempts only the aspect it checks, and only for a uniquely named item of the same type in the original.
            var before = Items(original).GroupBy(i => Attribute(i, "ObjectName") ?? "").Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
            foreach (var item in Items(candidate))
            {
                string name = Attribute(item, "ObjectName");
                if (string.IsNullOrEmpty(name) || !names.Add(name)) throw new ArgumentException("Missing or duplicate screen-item name: " + name);
                // A native group exports no rectangle of its own; V21 derives it from its members (observed 30 November 2026
                // on Classic RT Advanced screens). Its members were never checked here, so the group is skipped, not guessed.
                if (item.Name.LocalName == "Hmi.Screen.Group" && Attribute(item, "Left") == null && Attribute(item, "Width") == null) continue;
                before.TryGetValue(name, out var native);
                native = native != null && native.Name == item.Name ? native : null;
                bool sameRectangle = native != null && new[] { "Left", "Top", "Width", "Height" }.All(f => Attribute(native, f) == Attribute(item, f));
                if (!sameRectangle)
                {
                    int left = Number(item, "Left"), top = Number(item, "Top"), w = Number(item, "Width"), h = Number(item, "Height");
                    // A native horizontal/vertical Line exports Height or Width 0 (observed in Classic V21); other items need an area.
                    int minimum = item.Name.LocalName == "Hmi.Screen.Line" ? 0 : 1;
                    if (left < 0 || top < 0 || w < minimum || h < minimum || (w < 1 && h < 1) || (long)left + w > width || (long)top + h > height)
                        throw new ArgumentException("Item lies outside the native screen rectangle: " + name);
                }
                var compositions = item.Element("ObjectList")?.Elements().ToArray() ?? Array.Empty<XElement>();
                int font = Array.FindIndex(compositions, x => x.Name.LocalName.StartsWith("Hmi.Globalization.Font", StringComparison.Ordinal) || x.Name.LocalName == "MultilingualText");
                bool sameOrder = native != null && (native.Element("ObjectList")?.Elements().Select(x => x.Name.LocalName) ?? Enumerable.Empty<string>())
                    .SequenceEqual(compositions.Select(x => x.Name.LocalName));
                if (!sameOrder && font >= 0 && compositions.Skip(font).Any(x => x.Name.LocalName == "Hmi.Dynamic.VisibilityAnimation"))
                    throw new ArgumentException("Visibility animations must precede font/caption compositions: " + name + ". Use hmi_classic_screen_compose to normalize that known native ordering.");
                bool sameGraphic = native != null && GraphicName(native) == GraphicName(item) && Size(native) == Size(item);
                if (item.Name.LocalName == "Hmi.Screen.GraphicIOField" && !sameGraphic
                    && (!graphics.TryGetValue(GraphicName(item), out var sizes) || !sizes.Contains(Size(item))))
                    throw new ArgumentException("Graphic dimensions lack a matching native screen prototype: " + name + ". Preserve a known size to avoid resize warnings.");
                var cultures = new HashSet<string>(item.Descendants("MultilingualTextItem").Select(x => Attribute(x, "Culture")), StringComparer.Ordinal);
                if (cultures.Count > 0 && languages.Except(cultures).Any())
                    warnings.Add(new JObject { ["item"] = name, ["code"] = "MissingTranslation", ["cultures"] = new JArray(languages.Except(cultures)) });
            }
            var inherited = new HashSet<string>(documents.SelectMany(References), StringComparer.Ordinal);
            var unresolved = References(candidate).Where(r => !inherited.Contains(r) && !knownTags.Contains(r)).ToArray();
            if (unresolved.Length != 0) throw new ArgumentException("Unresolved native HMI tag references (array indices are taken from HMI exports, never inferred from PLC indices): " + string.Join(", ", unresolved.Take(16)));
            return new JObject { ["itemCount"] = names.Count, ["tagReferenceCount"] = References(candidate).Count, ["warnings"] = warnings,
                ["nativeCompileRequired"] = true, ["visualRuntimeVerified"] = false };
        }
        internal static int Number(XElement item, string name)
        {
            if (!int.TryParse(Attribute(item, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                throw new ArgumentException("Missing/invalid native rectangle field " + name + ".");
            return value;
        }
        private static string GraphicName(XElement item) => (string)item.Element("LinkList")?.Element("PictureList")?.Element("Name") ?? "";
        private static string Size(XElement item) => Attribute(item, "Width") + "x" + Attribute(item, "Height");
    }
}
