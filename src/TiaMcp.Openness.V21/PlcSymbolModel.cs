#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.Model
{
    /// <summary>The global names of one PLC and the member trees of the data blocks, PLC data types and tags a reference report needs,
    /// built from native Openness XML exports and a name inventory. A member is a leaf (elementary type), has known children, or is
    /// opaque (a system type, an unread PLC data type): below an opaque member nothing is judged. A quoted member type expands from
    /// the current PLC data type export when one was read, else from the members the DB export inlines.</summary>
    internal sealed class PlcSymbolModel
    {
        internal const string Resolved = "resolved", Unresolved = "unresolved", Unverifiable = "unverifiable";

        internal sealed class Node
        {
            internal string Name, DataType, Opaque;
            internal bool IsArray;
            /// <summary>Known members; empty for a leaf, null when opaque.</summary>
            internal List<Node> Children;
            internal bool Leaf => Children != null && Children.Count == 0 && Opaque == null;
        }

        internal sealed class Root
        {
            internal string Name, Kind, DataType;
            internal Node Node;
        }

        internal sealed class Resolution
        {
            internal string Status, Reason, RootKind;
            /// <summary>The number of names that resolved, root included.</summary>
            internal int Depth;
        }

        private static readonly HashSet<string> Elementary = new HashSet<string>(new[] { "Bool", "Byte", "Word", "DWord", "LWord", "SInt", "Int", "DInt", "LInt",
            "USInt", "UInt", "UDInt", "ULInt", "Real", "LReal", "Time", "LTime", "S5Time", "Date", "Time_Of_Day", "TOD", "LTime_Of_Day", "LTOD", "Date_And_Time", "DT",
            "LDT", "Char", "WChar", "String", "WString", "Variant", "Pointer", "Any", "DB_ANY", "DB_DYN", "Void", "Remote", "AOM_IDENT", "Port", "DB_WWW",
            "Block_FB", "Block_FC", "Block_DB", "Block_SDB", "Timer", "Counter" }, StringComparer.OrdinalIgnoreCase);
        private static readonly Regex ArrayType = new Regex(@"\A\s*Array\s*\[[^\]]*\]\s+of\s+(?<element>.+?)\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SizedString = new Regex(@"\A\s*W?String\s*\[[^\]]*\]\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly HashSet<string> SkippedSections = new HashSet<string>(new[] { "Temp", "Constant", "Return" }, StringComparer.Ordinal);
        private const int MaxDepth = 24, MaxNodes = 200000;

        private readonly Dictionary<string, Root> _roots = new Dictionary<string, Root>(StringComparer.Ordinal);
        private readonly Dictionary<string, XDocument> _types;
        private readonly Dictionary<string, string> _typeFailures;
        private int _nodes;

        internal IReadOnlyDictionary<string, Root> Roots => _roots;
        /// <summary>True when the bound on expanded members was reached; deeper members are then opaque.</summary>
        internal bool Truncated { get; private set; }

        /// <param name="blocks">Block name to its native kind (FC, FB, OB, GlobalDB, InstanceDB, ArrayDB).</param>
        /// <param name="interfaces">Data block name to its native XML export, or null when the export was refused (with the reason in failures).</param>
        /// <param name="types">PLC data type name to its native XML export, or null when not read.</param>
        /// <param name="typeNames">Every PLC data type name, exported or not (a type name used as a value, e.g. in TypeOf, is no broken reference).</param>
        /// <param name="tags">PLC tag name to its data type name.</param>
        internal PlcSymbolModel(IDictionary<string, string> blocks, IDictionary<string, XDocument> interfaces, IDictionary<string, string> interfaceFailures,
            IDictionary<string, XDocument> types, IDictionary<string, string> typeFailures, IEnumerable<string> typeNames, IDictionary<string, string> tags,
            IEnumerable<string> constants, IEnumerable<string> technologyObjects)
        {
            _types = new Dictionary<string, XDocument>(types ?? new Dictionary<string, XDocument>(), StringComparer.Ordinal);
            _typeFailures = new Dictionary<string, string>(typeFailures ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            // Precedence when a name is listed twice: data block, tag, constant, other block, type, technology object.
            foreach (var name in technologyObjects ?? Enumerable.Empty<string>())
                _roots[name] = new Root { Name = name, Kind = "technologyObject", Node = new Node { Name = name, Opaque = "TechnologyObject" } };
            foreach (var name in _types.Keys.Concat(_typeFailures.Keys).Concat(typeNames ?? Enumerable.Empty<string>()))
                _roots[name] = new Root { Name = name, Kind = "type", Node = new Node { Name = name, Children = new List<Node>() } };
            foreach (var block in blocks ?? new Dictionary<string, string>())
            {
                if (IsDataBlock(block.Value)) continue;
                _roots[block.Key] = new Root { Name = block.Key, Kind = "block", DataType = block.Value, Node = new Node { Name = block.Key, Children = new List<Node>() } };
            }
            foreach (var name in constants ?? Enumerable.Empty<string>())
                _roots[name] = new Root { Name = name, Kind = "constant", Node = new Node { Name = name, Children = new List<Node>() } };
            foreach (var tag in tags ?? new Dictionary<string, string>())
                _roots[tag.Key] = new Root { Name = tag.Key, Kind = "tag", DataType = tag.Value, Node = TypedNode(tag.Key, tag.Value, null, 0, new HashSet<string>(StringComparer.Ordinal)) };
            foreach (var block in (blocks ?? new Dictionary<string, string>()).Where(b => IsDataBlock(b.Value)))
            {
                Node node;
                if (block.Value == "ArrayDB") node = new Node { Name = block.Key, Opaque = "ArrayDb" };
                else if (interfaces != null && interfaces.TryGetValue(block.Key, out var document) && document != null)
                {
                    var members = SectionMembers(InterfaceSections(document), 0, new HashSet<string>(StringComparer.Ordinal));
                    // An export without members (a DB derived from a type or a system FB instance that inlines nothing) proves nothing.
                    node = members.Count > 0 ? new Node { Name = block.Key, Children = members } : new Node { Name = block.Key, Opaque = "NoExportedMembers" };
                }
                else node = new Node { Name = block.Key, Opaque = interfaceFailures != null && interfaceFailures.TryGetValue(block.Key, out var why) ? "InterfaceNotRead: " + why : "InterfaceNotRead" };
                _roots[block.Key] = new Root { Name = block.Key, Kind = block.Value == "InstanceDB" ? "instanceDb" : block.Value == "ArrayDB" ? "arrayDb" : "db", DataType = block.Value, Node = node };
            }
        }

        internal static bool IsDataBlock(string kind) => kind == "GlobalDB" || kind == "InstanceDB" || kind == "ArrayDB";

        /// <summary>The quoted type names (without quotes) a native interface or type export uses, so a capture can read them.</summary>
        internal static IEnumerable<string> QuotedTypes(XDocument document)
            => document.Descendants().Where(e => e.Name.LocalName == "Member").Select(e => ElementType((string)e.Attribute("Datatype"), out _))
                .Where(IsQuoted).Select(Unquote).Distinct(StringComparer.Ordinal);

        internal static bool IsQuoted(string type) => type != null && type.Length > 2 && type[0] == '"' && type[type.Length - 1] == '"';
        internal static string Unquote(string type) => type.Substring(1, type.Length - 2);

        private static IEnumerable<XElement> InterfaceSections(XDocument document)
            => document.Descendants().Where(e => e.Name.LocalName == "Sections").Take(1).SelectMany(s => s.Elements().Where(e => e.Name.LocalName == "Section"));

        private List<Node> SectionMembers(IEnumerable<XElement> sections, int depth, HashSet<string> expanding)
        {
            var result = new List<Node>();
            foreach (var section in sections.Where(s => !SkippedSections.Contains((string)s.Attribute("Name") ?? "")))
                foreach (var member in section.Elements().Where(e => e.Name.LocalName == "Member"))
                    result.Add(MemberNode(member, depth + 1, expanding));
            return result;
        }

        private Node MemberNode(XElement member, int depth, HashSet<string> expanding)
        {
            string name = (string)member.Attribute("Name"), type = (string)member.Attribute("Datatype") ?? "";
            if (depth > MaxDepth || ++_nodes > MaxNodes) { Truncated = true; return new Node { Name = name, DataType = type, Opaque = "ExpansionBound" }; }
            var inlineMembers = member.Elements().Where(e => e.Name.LocalName == "Member").ToList();
            var inlineSections = member.Elements().Where(e => e.Name.LocalName == "Sections").SelectMany(e => e.Elements().Where(x => x.Name.LocalName == "Section")).ToList();
            string element = ElementType(type, out bool isArray);
            Node node;
            if (inlineMembers.Count > 0)
                node = new Node { Name = name, DataType = type, Children = inlineMembers.Select(m => MemberNode(m, depth + 1, expanding)).ToList() };
            else
            {
                node = TypedNode(name, element, inlineSections, depth, expanding);
                node.DataType = type;
            }
            node.IsArray = isArray;
            return node;
        }

        /// <summary>The node of a value of <paramref name="type"/> (element type for arrays): from the current type export, the inline
        /// sections, an elementary leaf, or opaque.</summary>
        private Node TypedNode(string name, string type, List<XElement> inlineSections, int depth, HashSet<string> expanding)
        {
            string element = ElementType(type ?? "", out bool isArray);
            var node = new Node { Name = name, DataType = type, IsArray = isArray };
            if (IsQuoted(element))
            {
                string typeName = Unquote(element);
                if (_types.TryGetValue(typeName, out var document) && document != null)
                {
                    if (!expanding.Add(typeName)) { node.Opaque = "RecursiveType"; return node; }
                    node.Children = SectionMembers(InterfaceSections(document), depth, expanding);
                    expanding.Remove(typeName);
                }
                else if (inlineSections != null && inlineSections.Count > 0) node.Children = SectionMembers(inlineSections, depth, expanding);
                else node.Opaque = _typeFailures.TryGetValue(typeName, out var why) ? "TypeNotRead: " + why : "TypeNotRead";
                return node;
            }
            if (inlineSections != null && inlineSections.Count > 0) { node.Children = SectionMembers(inlineSections, depth, expanding); return node; }
            if (IsElementary(element)) { node.Children = new List<Node>(); return node; }
            if (element.Equals("Struct", StringComparison.OrdinalIgnoreCase)) { node.Children = new List<Node>(); return node; }
            node.Opaque = "SystemType";
            return node;
        }

        internal static string ElementType(string type, out bool isArray)
        {
            isArray = false;
            string current = type ?? "";
            for (int i = 0; i < 8; i++)
            {
                var match = ArrayType.Match(current);
                if (!match.Success) break;
                isArray = true;
                current = match.Groups["element"].Value;
            }
            return current.Trim();
        }

        internal static bool IsElementary(string type)
            => Elementary.Contains(type) || SizedString.IsMatch(type)
            || new[] { "HW_", "OB_", "EVENT_", "CONN_" }.Any(p => type.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        /// <summary>Resolves a path of names (root first). Unresolved: the root or a member is missing (UnknownRoot, UnknownMember) or
        /// differs only in case (CaseMismatch). Unverifiable: the walk reached an opaque node before the path ended.</summary>
        internal Resolution Resolve(IReadOnlyList<string> names)
        {
            if (!_roots.TryGetValue(names[0], out var root))
            {
                bool caseOnly = _roots.Keys.Any(k => string.Equals(k, names[0], StringComparison.OrdinalIgnoreCase));
                return new Resolution { Status = Unresolved, Reason = caseOnly ? "CaseMismatch" : "UnknownRoot", Depth = 0 };
            }
            var node = root.Node;
            for (int i = 1; i < names.Count; i++)
            {
                if (node.Children == null) return new Resolution { Status = Unverifiable, Reason = node.Opaque ?? "Opaque", Depth = i, RootKind = root.Kind };
                var child = node.Children.FirstOrDefault(c => string.Equals(c.Name, names[i], StringComparison.Ordinal));
                if (child == null)
                {
                    bool caseOnly = node.Children.Any(c => string.Equals(c.Name, names[i], StringComparison.OrdinalIgnoreCase));
                    return new Resolution { Status = Unresolved, Reason = caseOnly ? "CaseMismatch" : "UnknownMember", Depth = i, RootKind = root.Kind };
                }
                node = child;
            }
            return new Resolution { Status = Resolved, Depth = names.Count, RootKind = root.Kind };
        }

        /// <summary>Every member path below a root, indices left out, opaque members included as leaves; at most <paramref name="limit"/>.</summary>
        internal IEnumerable<string[]> MemberPaths(string rootName, int limit = 20000)
        {
            if (!_roots.TryGetValue(rootName, out var root) || root.Node.Children == null) yield break;
            var stack = new Stack<KeyValuePair<string[], Node>>();
            foreach (var child in Enumerable.Reverse(root.Node.Children)) stack.Push(new KeyValuePair<string[], Node>(new[] { rootName, child.Name }, child));
            int count = 0;
            while (stack.Count > 0 && count < limit)
            {
                var item = stack.Pop();
                count++;
                yield return item.Key;
                if (item.Value.Children == null) continue;
                foreach (var child in Enumerable.Reverse(item.Value.Children)) stack.Push(new KeyValuePair<string[], Node>(item.Key.Concat(new[] { child.Name }).ToArray(), child));
            }
        }

        /// <summary>Roots that can hold members (data blocks and tags), for candidates under another root.</summary>
        internal IEnumerable<string> StructuredRoots => _roots.Values.Where(r => (r.Kind == "db" || r.Kind == "instanceDb" || r.Kind == "tag") && r.Node.Children != null && r.Node.Children.Count > 0)
            .Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal);
    }
}
