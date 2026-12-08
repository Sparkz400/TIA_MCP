using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Model
{
    // A station (device) view from a layout spec: panels of rows, each item cloned from a captured house prototype and bound to a
    // member of one structured HMI tag. Rules learned natively on Classic RT Advanced (8 December 2026):
    // - rich text is <Text><body><p>..</p></body></Text> without whitespace; only the requested culture gets text, the others stay empty;
    // - a line sets Left/Top/Width/Height and StartLeft/EndLeft/StartTop/EndTop together (an inconsistent line once terminated TIA);
    // - a screen without layers gets one layer (Index 0, empty Name, VisibleES true);
    // - a tag name that is not a plain identifier (a dotted DB.Member name) is quoted in a member reference;
    // - an output field's FieldLength is the length of its FormatPattern, sign included.
    // IDs and tab indexes are renumbered by Compose afterwards, as for cloned components.
    internal static partial class ClassicScreenComposer
    {
        internal const int StationMaxPanels = 16, StationMaxRows = 32, StationMaxItems = 512;
        private const int HeaderHeight = 30, Inset = 10, BottomMargin = 5, DefaultRowHeight = 40, HeaderRowHeight = 35, DefaultFieldWidth = 100, FieldGap = 5, CellGap = 10;
        private static readonly Dictionary<string, (string Element, string Label)> StationPrototypes = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["panel"] = ("Hmi.Screen.Rectangle", "a rectangle"), ["header"] = ("Hmi.Screen.Button", "a button"), ["headline"] = ("Hmi.Screen.TextField", "a text field"),
            ["label"] = ("Hmi.Screen.TextField", "a text field"), ["field"] = ("Hmi.Screen.IOField", "an output IO field"), ["separator"] = ("Hmi.Screen.Line", "a line"),
            ["led"] = ("Hmi.Screen.FaceplateInstance", "a faceplate instance"), ["indicator"] = ("Hmi.Screen.TextField", "a text field with a range appearance animation")
        };
        private static readonly Regex PlainName = new Regex("^[A-Za-z0-9_]{1,128}$", RegexOptions.CultureInvariant);
        private static readonly Regex MemberSegment = new Regex(@"^[A-Za-z0-9_]{1,128}(\[[0-9]{1,6}\])*$", RegexOptions.CultureInvariant);
        private static readonly Regex Format = new Regex(@"^s?[09]{1,12}(\.[09]{1,12})?$", RegexOptions.CultureInvariant);

        private sealed class Station
        {
            internal XDocument Result;
            internal JObject Prototypes;
            internal IReadOnlyDictionary<string, XDocument> Sources;
            internal Dictionary<string, XElement> Cache = new Dictionary<string, XElement>(StringComparer.Ordinal);
            internal string Culture, Prefix, RootReference;
            internal Dictionary<string, bool> Members;
            internal XElement Layer;
            internal HashSet<string> Names;
            internal int Count;
            internal JArray References = new JArray(), Findings = new JArray();
        }

        /// <summary>Adds the station view of request.station to the composed screen; returns its summary (items, member references,
        /// advisory layout findings). Every member path must resolve to a leaf of the one structured root tag in the captured export.</summary>
        internal static JObject AddStation(XDocument result, IReadOnlyDictionary<string, XDocument> sources, JObject spec, IEnumerable<XDocument> tagTables)
        {
            Fields(spec, "tagRoot", "culture", "namePrefix", "layer", "prototypes", "panels");
            string root = StationText(spec, "tagRoot", 256);
            if (root.IndexOf('"') >= 0) throw new ArgumentException("tagRoot must be the exact native HMI tag name, without quotes.");
            var station = new Station { Result = result, Sources = sources, Culture = StationText(spec, "culture", 16), Prefix = StationText(spec, "namePrefix", 40),
                Prototypes = spec["prototypes"] as JObject ?? throw new ArgumentException("station.prototypes must be an object."),
                RootReference = PlainName.IsMatch(root) ? root : "\"" + root + "\"" };
            if (!PlainName.IsMatch(station.Prefix)) throw new ArgumentException("namePrefix may contain letters, digits and underscores only.");
            if (station.Prototypes.Properties().Any(p => !StationPrototypes.ContainsKey(p.Name))) throw new ArgumentException("station.prototypes accepts only: " + string.Join(", ", StationPrototypes.Keys) + ".");
            station.Members = StationMembers(root, tagTables);
            station.Names = new HashSet<string>(ClassicScreenPreflight.Items(result).Select(i => ClassicScreenPreflight.Attribute(i, "ObjectName") ?? ""), StringComparer.Ordinal);
            station.Layer = StationLayer(result, spec);
            if (!(spec["panels"] is JArray panels) || panels.Count < 1 || panels.Count > StationMaxPanels || panels.Any(p => !(p is JObject)))
                throw new ArgumentException("station.panels must hold 1 to " + StationMaxPanels + " panel objects.");
            var root2 = Unique(result.Descendants("Hmi.Screen.Screen"), "Screen");
            int screenWidth = ClassicScreenPreflight.Number(root2, "Width"), screenHeight = ClassicScreenPreflight.Number(root2, "Height");
            var placed = new List<(int Left, int Top, int Right, int Bottom, int Index)>();
            for (int index = 0; index < panels.Count; index++)
            {
                var panel = (JObject)panels[index];
                var box = AddPanel(station, panel, index);
                if (box.Left < 0 || box.Top < 0 || box.Left + box.Width > screenWidth || box.Top + box.Height > screenHeight)
                    throw new ArgumentException("Panel " + index + " lies outside the " + screenWidth + "x" + screenHeight + " screen.");
                foreach (var other in placed.Where(o => o.Left < box.Left + box.Width && box.Left < o.Right && o.Top < box.Top + box.Height && box.Top < o.Bottom))
                    station.Findings.Add(new JObject { ["code"] = "PanelOverlap", ["panel"] = index, ["otherPanel"] = other.Index });
                placed.Add((box.Left, box.Top, box.Left + box.Width, box.Top + box.Height, index));
            }
            if (station.Count > StationMaxItems) throw new ArgumentException("A station view is bounded to " + StationMaxItems + " screen items.");
            return new JObject { ["itemCount"] = station.Count, ["tagRoot"] = root, ["rootReference"] = station.RootReference, ["culture"] = station.Culture,
                ["memberReferences"] = station.References, ["findings"] = station.Findings,
                ["resolution"] = "Every member path resolved to a leaf member of the one captured structured tag " + root + "." };
        }

        private static (int Left, int Top, int Width, int Height) AddPanel(Station s, JObject panel, int index)
        {
            Fields(panel, "left", "top", "width", "height", "title", "labelWidth", "fieldWidth", "fieldGap", "columns", "rowHeight", "separators", "cellColumns", "rows");
            int left = Integer(panel, "left", 0, 100000), top = Integer(panel, "top", 0, 100000), width = Integer(panel, "width", 4 * Inset, 100000);
            int rowHeight = Integer(panel, "rowHeight", 20, 400, DefaultRowHeight), fieldWidth = Integer(panel, "fieldWidth", 10, 2000, DefaultFieldWidth), gap = Integer(panel, "fieldGap", 0, 200, FieldGap);
            int cellColumns = Integer(panel, "cellColumns", 1, 4, 2);
            bool separators = panel["separators"] == null || (panel["separators"].Type == JTokenType.Boolean ? (bool)panel["separators"] : throw new ArgumentException("separators must be a Boolean."));
            var rows = panel["rows"] as JArray ?? new JArray();
            if (rows.Count > StationMaxRows || rows.Any(r => !(r is JObject))) throw new ArgumentException("Panel " + index + " rows must be at most " + StationMaxRows + " objects.");
            int maxFields = rows.OfType<JObject>().Select(r => (r["fields"] as JArray)?.Count ?? (r["headers"] as JArray)?.Count ?? 0).DefaultIfEmpty(0).Max();
            int columns = Integer(panel, "columns", 1, 3, Math.Max(1, maxFields));
            if (maxFields > columns) throw new ArgumentException("Panel " + index + " has a row with more fields than its " + columns + " columns.");
            int contentLeft = left + Inset, contentWidth = width - 2 * Inset, contentRight = contentLeft + contentWidth;
            int firstColumn = contentRight - columns * fieldWidth - (columns - 1) * gap;
            int labelWidth = Integer(panel, "labelWidth", 10, contentWidth, Math.Max(10, firstColumn - gap - contentLeft));
            if (firstColumn < contentLeft) throw new ArgumentException("Panel " + index + " is too narrow for " + columns + " columns of width " + fieldWidth + ".");
            Func<int, int> column = i => contentRight - (columns - i) * fieldWidth - (columns - 1 - i) * gap;
            int contentHeight = rows.OfType<JObject>().Sum(r => r["headers"] != null ? HeaderRowHeight : rowHeight);
            int height = Integer(panel, "height", HeaderHeight + contentHeight + BottomMargin, 100000, HeaderHeight + contentHeight + BottomMargin);
            string title = StationText(panel, "title", 256);

            Add(s, "panel", left, top, width, height);
            if (s.Prototypes["header"] != null) Add(s, "header", left, top, width, HeaderHeight);
            RichText(Add(s, "headline", left + Inset, top, width - 2 * Inset, HeaderHeight), s.Culture, title);
            int y = top + HeaderHeight;
            bool previousSeparated = false;
            for (int r = 0; r < rows.Count; r++)
            {
                var row = (JObject)rows[r];
                var kinds = new[] { "fields", "headers", "note", "cells" }.Where(k => row[k] != null).ToArray();
                if (kinds.Length != 1 || row.Properties().Count(p => p.Name != "label") != 1 || (row["label"] != null && kinds[0] != "fields"))
                    throw new ArgumentException("Panel " + index + " row " + r + " must be one of {label?, fields}, {headers}, {note} or {cells}.");
                string kind = kinds[0];
                bool separated = kind == "fields" || kind == "note";
                if (separators && separated && previousSeparated) Line(s, contentLeft, y, contentWidth);
                previousSeparated = separated;
                if (kind == "headers")
                {
                    var headers = Strings(row, "headers", 1, columns);
                    for (int i = 0; i < headers.Length; i++)
                    {
                        var label = Add(s, "label", column(columns - headers.Length + i), y, fieldWidth, HeaderRowHeight);
                        RichText(label, s.Culture, headers[i]); Scalar(label, "HorizontalAlignment", "Right", "label");
                    }
                    y += HeaderRowHeight; continue;
                }
                if (kind == "note") RichText(Add(s, "label", contentLeft, y, contentWidth, rowHeight), s.Culture, StationText(row, "note", 256));
                if (kind == "fields")
                {
                    if (row["label"] != null) RichText(Add(s, "label", contentLeft, y, labelWidth, rowHeight), s.Culture, StationText(row, "label", 256));
                    if (!(row["fields"] is JArray fields) || fields.Count < 1 || fields.Count > 3 || fields.Any(f => !(f is JObject)))
                        throw new ArgumentException("Panel " + index + " row " + r + " needs 1 to 3 field objects.");
                    for (int i = 0; i < fields.Count; i++)
                    {
                        var field = (JObject)fields[i];
                        Fields(field, "member", "format", "unit");
                        int x = column(columns - fields.Count + i);
                        if (row["label"] != null && contentLeft + labelWidth > x) s.Findings.Add(new JObject { ["code"] = "LabelOverlapsField", ["panel"] = index, ["row"] = r });
                        OutputField(s, x, y, fieldWidth, rowHeight, field);
                    }
                }
                if (kind == "cells")
                {
                    if (!(row["cells"] is JArray cells) || cells.Count < 1 || cells.Count > cellColumns) throw new ArgumentException("Panel " + index + " row " + r + " needs 1 to " + cellColumns + " cells.");
                    int cellWidth = (contentWidth - (cellColumns - 1) * CellGap) / cellColumns;
                    for (int i = 0; i < cells.Count; i++)
                    {
                        if (cells[i].Type == JTokenType.Null) continue;
                        var cell = cells[i] as JObject ?? throw new ArgumentException("A cell is an object {led} or {indicator}, or null.");
                        int x = contentLeft + i * (cellWidth + CellGap);
                        if (cell.Count != 1 || !(cell["led"] is JObject || cell["indicator"] is JObject)) throw new ArgumentException("A cell is {led: {text, member}} or {indicator: {text, member, on?, off?}}.");
                        if (cell["led"] is JObject led) Led(s, x, y, cellWidth, led);
                        else Indicator(s, x, y, cellWidth, rowHeight, (JObject)cell["indicator"]);
                    }
                }
                y += rowHeight;
            }
            if (y > top + height) throw new ArgumentException("Panel " + index + " rows need a height of at least " + (y - top) + ".");
            return (left, top, width, height);
        }

        private static XElement Add(Station s, string kind, int left, int top, int width, int height)
        {
            var item = new XElement(StationPrototype(s, kind));
            string name = s.Prefix + "_" + kind + "_" + (++s.Count).ToString(CultureInfo.InvariantCulture);
            if (!s.Names.Add(name)) throw new ArgumentException("The screen already has an item named " + name + "; choose another namePrefix.");
            Scalar(item, "ObjectName", name, kind);
            Scalar(item, "Left", left.ToString(CultureInfo.InvariantCulture), kind);
            Scalar(item, "Top", top.ToString(CultureInfo.InvariantCulture), kind);
            if (width >= 0) Scalar(item, "Width", width.ToString(CultureInfo.InvariantCulture), kind);
            if (height >= 0) Scalar(item, "Height", height.ToString(CultureInfo.InvariantCulture), kind);
            var list = s.Layer.Element("ObjectList");
            if (list == null) { list = new XElement("ObjectList"); s.Layer.Add(list); }
            list.Add(item);
            return item;
        }

        // A horizontal line: the four end points are set together with the rectangle.
        private static void Line(Station s, int left, int top, int width)
        {
            var line = Add(s, "separator", left, top, width, 0);
            foreach (var pair in new[] { ("StartLeft", left), ("EndLeft", left + width), ("StartTop", top), ("EndTop", top) })
                Scalar(line, pair.Item1, pair.Item2.ToString(CultureInfo.InvariantCulture), "separator");
        }

        private static void OutputField(Station s, int left, int top, int width, int height, JObject spec)
        {
            string format = StationText(spec, "format", 25);
            if (!Format.IsMatch(format)) throw new ArgumentException("format must be a Classic FormatPattern such as 999.9 or s9.999: " + format);
            string unit = spec["unit"] == null ? "" : spec["unit"].Type == JTokenType.String && ((string)spec["unit"]).Length <= 16 && !((string)spec["unit"]).Any(char.IsControl)
                ? (string)spec["unit"] : throw new ArgumentException("unit must be a string of at most 16 characters.");
            var field = Add(s, "field", left, top, width, height);
            Scalar(field, "FormatPattern", format, "field");
            Scalar(field, "FieldLength", format.Length.ToString(CultureInfo.InvariantCulture), "field");
            Scalar(field, "Unit", unit, "field");
            Scalar(field, "HorizontalAlignment", "Right", "field");
            Bind(s, field, "field", StationText(spec, "member", 512));
            // Advisory: the value text (digits, sign and unit) at the prototype's font against the field width (render check of the generator).
            if ((format.Length + unit.Length) * FontSize(field) * 0.55 > width - 8)
                s.Findings.Add(new JObject { ["code"] = "PossibleValueOverflow", ["item"] = ClassicScreenPreflight.Attribute(field, "ObjectName"), ["format"] = format, ["unit"] = unit });
        }

        private static void Led(Station s, int left, int top, int cellWidth, JObject spec)
        {
            Fields(spec, "text", "member");
            var led = Add(s, "led", left, top, -1, -1);
            var texts = Unique(led.Elements("ObjectList").Elements("Hmi.Screen.InterfacePropertyText").Elements("ObjectList").Elements("MultilingualText"), "led text property");
            PlainText(texts, s.Culture, StationText(spec, "text", 256));
            Bind(s, led, "led", StationText(spec, "member", 512));
            if (int.TryParse(ClassicScreenPreflight.Attribute(led, "Width"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int width) && width > cellWidth)
                s.Findings.Add(new JObject { ["code"] = "LedWiderThanCell", ["item"] = ClassicScreenPreflight.Attribute(led, "ObjectName"), ["width"] = width, ["cellWidth"] = cellWidth });
        }

        private static void Indicator(Station s, int left, int top, int width, int rowHeight, JObject spec)
        {
            Fields(spec, "text", "member", "on", "off");
            var item = Add(s, "indicator", left, top + 3, width, rowHeight - 6);
            RichText(item, s.Culture, StationText(spec, "text", 256));
            var animation = Unique(item.Elements("ObjectList").Elements("Hmi.Dynamic.RangeAppearanceAnimation"), "indicator range animation");
            var ranges = animation.Elements("ObjectList").Elements("Hmi.Dynamic.Range").ToArray();
            if (ranges.Length < 2) throw new ArgumentException("The indicator prototype needs at least two native ranges.");
            foreach (var extra in ranges.Skip(2)) extra.Remove();
            foreach (var pair in new[] { (ranges[0], "0", spec["off"]), (ranges[1], "1", spec["on"]) })
            {
                Scalar(pair.Item1, "LowerLimit", pair.Item2, "indicator range");
                Scalar(pair.Item1, "UpperLimit", pair.Item2, "indicator range");
                if (pair.Item3 == null) continue;
                var colors = pair.Item3 as JObject ?? throw new ArgumentException("on and off are objects {backColor?, foreColor?}.");
                Fields(colors, "backColor", "foreColor");
                foreach (var color in new[] { ("backColor", "BackColor"), ("foreColor", "ForeColor") })
                    if (colors[color.Item1] != null) Scalar(pair.Item1, color.Item2, Rgb(colors, color.Item1), "indicator range");
            }
            Bind(s, item, "indicator", StationText(spec, "member", 512));
        }

        // The single native tag link of a cloned prototype takes the member reference; the member must be a captured leaf.
        private static void Bind(Station s, XElement item, string kind, string member)
        {
            if (member.Split('.').Any(segment => !MemberSegment.IsMatch(segment))) throw new ArgumentException("member must be a dotted member path such as Values.Voltage: " + member);
            if (!s.Members.TryGetValue(member, out bool leaf)) throw new ArgumentException("Member " + member + " does not exist below the captured tag " + s.RootReference + ".");
            if (!leaf) throw new ArgumentException("Member " + member + " is a structure; bind a leaf member.");
            string reference = s.RootReference + "." + member;
            SetScalar(Unique(item.Descendants("Tag").Elements("Name"), kind + " tag link"), reference);
            s.References.Add(reference);
        }

        // Rich text of the Text composition: <body><p>text</p></body> for the culture, an empty paragraph for every other culture.
        private static void RichText(XElement item, string culture, string text)
        {
            var owner = Unique(item.Elements("ObjectList").Elements("MultilingualText").Where(x => (string)x.Attribute("CompositionName") == "Text"), "Text composition");
            var entries = owner.Elements("ObjectList").Elements("MultilingualTextItem").ToArray();
            if (entries.Count(e => ClassicScreenPreflight.Attribute(e, "Culture") == culture) != 1) throw new ArgumentException("The prototype's text has no single " + culture + " entry.");
            foreach (var entry in entries)
            {
                var field = entry.Element("AttributeList")?.Element("Text") ?? throw new ArgumentException("A prototype text entry has no Text field.");
                if (field.HasAttributes) throw new ArgumentException("Annotated prototype text is retained, not replaced.");
                field.RemoveNodes();
                field.Add(new XElement("body", new XElement("p", ClassicScreenPreflight.Attribute(entry, "Culture") == culture ? text : null)));
            }
        }

        // Plain text (faceplate interface texts): the culture gets the text, every other culture an empty Text.
        private static void PlainText(XElement owner, string culture, string text)
        {
            var entries = owner.Elements("ObjectList").Elements("MultilingualTextItem").ToArray();
            if (entries.Count(e => ClassicScreenPreflight.Attribute(e, "Culture") == culture) != 1) throw new ArgumentException("The prototype's text has no single " + culture + " entry.");
            foreach (var entry in entries)
            {
                var field = entry.Element("AttributeList")?.Element("Text") ?? throw new ArgumentException("A prototype text entry has no Text field.");
                if (field.HasAttributes || field.HasElements) throw new ArgumentException("The faceplate text property must be plain native text.");
                field.RemoveNodes();
                if (ClassicScreenPreflight.Attribute(entry, "Culture") == culture) field.Add(new XText(text));
            }
        }

        private static XElement StationPrototype(Station s, string kind)
        {
            if (s.Cache.TryGetValue(kind, out var cached)) return cached;
            var reference = s.Prototypes[kind] as JObject ?? throw new ArgumentException("The layout needs station.prototypes." + kind + " (" + StationPrototypes[kind].Label + ").");
            Fields(reference, "sourceScreenPath", "sourceItem", "attributes");
            var item = new XElement(Prototype(s.Sources, reference));
            if (item.Name.LocalName != StationPrototypes[kind].Element) throw new ArgumentException("prototypes." + kind + " must be " + StationPrototypes[kind].Label + ", not " + item.Name.LocalName + ".");
            int links = item.Descendants("Tag").Elements("Name").Count();
            bool bound = kind == "field" || kind == "led" || kind == "indicator";
            if (bound ? links != 1 : links != 0)
                throw new ArgumentException("prototypes." + kind + (bound ? " must carry exactly one tag link, which takes the member" : " must carry no tag link; it would be copied to every new item") + ".");
            if (kind == "field" && ClassicScreenPreflight.Attribute(item, "Mode") != "Output") throw new ArgumentException("prototypes.field must be an output IO field (Mode Output); an input field would let operators write the member.");
            if (kind == "indicator" && item.Elements("ObjectList").Elements("Hmi.Dynamic.RangeAppearanceAnimation").Count() != 1) throw new ArgumentException("prototypes.indicator needs one range appearance animation.");
            if (reference["attributes"] != null)
            {
                var values = reference["attributes"] as JObject ?? throw new ArgumentException("attributes must be an object.");
                foreach (var value in values.Properties())
                {
                    if (new[] { "ObjectName", "Left", "Top", "Width", "Height", "StartLeft", "EndLeft", "StartTop", "EndTop", "FormatPattern", "FieldLength", "Mode" }.Contains(value.Name) || value.Value is JContainer)
                        throw new ArgumentException("The layout sets " + value.Name + "; prototype attributes may restyle other existing scalars only.");
                    // Native exports spell Booleans in lower case; JSON true would otherwise become "True".
                    Scalar(item, value.Name, value.Value.Type == JTokenType.Boolean ? ((bool)value.Value ? "true" : "false") : value.Value.ToString(), kind);
                }
            }
            s.Cache[kind] = item;
            return item;
        }

        // The one structured root tag and its member paths (true for leaves). Array members append their [index] name.
        private static Dictionary<string, bool> StationMembers(string root, IEnumerable<XDocument> tagTables)
        {
            var tags = (tagTables ?? Enumerable.Empty<XDocument>()).SelectMany(d => d.Descendants("Hmi.Tag.Tag")).ToArray();
            if (tags.Length == 0) throw new ArgumentException("The capture holds no tag export; capture with tags (omit includeTags=false, or tagReferences naming the root).");
            var matches = tags.Where(t => ClassicScreenPreflight.Attribute(t, "Name") == root).ToArray();
            if (matches.Length != 1) throw new ArgumentException(matches.Length == 0 ? "No captured HMI tag is named " + root + "; capture after the tag table exists." : "More than one captured HMI tag is named " + root + ".");
            var result = new Dictionary<string, bool>(StringComparer.Ordinal);
            void Walk(XElement node, string path)
            {
                var children = node.Elements("ObjectList").Elements().Where(c => c.Name.LocalName == "Hmi.Tag.TagStructureMember" || c.Name.LocalName == "Hmi.Tag.TagArrayMember").ToArray();
                if (path != null) result[path] = children.Length == 0;
                foreach (var child in children)
                {
                    string name = ClassicScreenPreflight.Attribute(child, "Name");
                    if (string.IsNullOrEmpty(name)) continue;
                    Walk(child, path == null ? name : path + (name.StartsWith("[", StringComparison.Ordinal) ? "" : ".") + name);
                }
            }
            Walk(matches[0], null);
            if (result.Count == 0) throw new ArgumentException("The captured tag " + root + " has no members; a station view binds members of one structured tag.");
            return result;
        }

        private static XElement StationLayer(XDocument result, JObject spec)
        {
            var layers = result.Descendants("Hmi.Screen.ScreenLayer").ToArray();
            int index = spec["layer"] == null ? 0 : spec["layer"].Type == JTokenType.Integer ? (int)spec["layer"] : throw new ArgumentException("layer must be an integer.");
            if (layers.Length > 0)
            {
                if (index < 0 || index >= layers.Length) throw new ArgumentException("Select an existing native screen layer index.");
                return layers[index];
            }
            if (index != 0) throw new ArgumentException("The screen has no layer; the station view creates layer 0.");
            var screen = Unique(result.Descendants("Hmi.Screen.Screen"), "Screen");
            if (screen.Element("ObjectList") == null) screen.Add(new XElement("ObjectList"));
            var layer = new XElement("Hmi.Screen.ScreenLayer", new XAttribute("ID", "0"), new XAttribute("CompositionName", "Layers"),
                new XElement("AttributeList", new XElement("Index", "0"), new XElement("Name"), new XElement("VisibleES", "true")), new XElement("ObjectList"));
            screen.Element("ObjectList").Add(layer);
            return layer;
        }

        private static void Scalar(XElement item, string name, string value, string kind)
        {
            var field = item.Element("AttributeList")?.Element(name) ?? throw new ArgumentException("The " + kind + " prototype has no native " + name + " attribute.");
            if (field.HasElements) throw new ArgumentException("The " + kind + " prototype's " + name + " is not a scalar.");
            SetScalar(field, value);
        }

        private static double FontSize(XElement item)
            => double.TryParse(item.Descendants("Hmi.Globalization.FontItem").Select(x => ClassicScreenPreflight.Attribute(x, "FontSize")).FirstOrDefault(),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double size) && size >= 1 && size <= 200 ? size : 12;

        private static string Rgb(JObject value, string key)
        {
            string text = StationText(value, key, 13);
            HmiPreservationRules.ClassicColor(text);
            return text;
        }

        private static string StationText(JObject value, string key, int max)
        {
            if (value?[key]?.Type != JTokenType.String) throw new ArgumentException(key + " must be a string.");
            string text = (string)value[key];
            if (text.Length == 0 || text.Length > max || text.Any(char.IsControl)) throw new ArgumentException(key + " must be 1 to " + max + " characters without control characters.");
            return text;
        }

        private static string[] Strings(JObject value, string key, int min, int max)
        {
            if (!(value[key] is JArray array) || array.Count < min || array.Count > max || array.Any(x => x.Type != JTokenType.String))
                throw new ArgumentException(key + " must hold " + min + " to " + max + " strings.");
            return array.Select((x, i) => StationText(new JObject { ["v"] = x }, "v", 256)).ToArray();
        }

        private static int Integer(JObject value, string key, int min, int max, int? fallback = null)
        {
            if (value[key] == null && fallback.HasValue) return fallback.Value;
            if (value[key]?.Type != JTokenType.Integer || (long)value[key] < min || (long)value[key] > max)
                throw new ArgumentException(key + " must be an integer from " + min + " to " + max + ".");
            return (int)(long)value[key];
        }
    }
}
