using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.Host;

/// <summary>plc_tag_usage scope=memory: which exported blocks write each global DB element and %M tag. Pure: reads native block
/// XML (LAD/FBD FlgNet and SCL StructuredText) and the tag tables, never a worker. A written target is a path of members,
/// indices and slices below a global symbol (a DB or an M tag), or an absolute %M address; two writes meet where their paths
/// overlap. Static evidence only: pointers, PEEK/POKE, absolute DB addresses, AT overlays, HMI and callee-internal writes are not seen.</summary>
internal static partial class MemoryWriterScan
{
    /// <summary>One array dimension: a constant index (Value), a range of them (Value..End, End long.MaxValue when the count is
    /// unknown) or a variable index (Value null). Text is how the export names it.</summary>
    internal sealed record Index(long? Value, long? End, string Text);
    /// <summary>A member, or a slice such as %X4, with its indices; Indices null when the member is named without one.
    /// SliceBits is a slice's bit range counted from the least significant bit.</summary>
    internal sealed record Segment(string Name, IReadOnlyList<Index>? Indices)
    {
        public (long Start, long End)? SliceBits { get; } = Slice(Name);
    }
    /// <summary>One write. Root is the global symbol as written (a DB or tag name), or null for an absolute %M address, which then
    /// sets Bits. Kind: assign, set, reset, setReset, out, inOut or call. Line is the SCL line within the network; null in LAD/FBD.</summary>
    internal sealed record Write(string Block, int Network, int? Line, string? Root, IReadOnlyList<Segment> Path, string Kind, (long Start, long End)? Bits = null, string? Parameter = null);
    /// <summary>An SCL actual passed with ':=' to a block call: a write only when the callee declares that parameter IN_OUT.</summary>
    internal sealed record Actual(Write Write, string Callee, string Name);
    /// <summary>One exported block: its name, its own IN_OUT parameters (for callers), its writes and its unresolved SCL actuals.</summary>
    internal sealed record Block(string Name, HashSet<string> InOut, List<Write> Writes, List<Actual> Actuals);
    /// <summary>An M tag and the bits it covers, [Start, End), counted as byte * 8 + bit.</summary>
    internal sealed record MemoryTag(string Name, string Address, long Start, long End);

    private static readonly HashSet<string> AssignmentTokens = new(StringComparer.Ordinal) { ":=", "+=", "-=", "*=", "/=", "?=" };
    private static readonly Dictionary<string, string> CoilKinds = new(StringComparer.Ordinal) { ["Coil"] = "assign", ["SCoil"] = "set", ["RCoil"] = "reset", ["Sr"] = "setReset", ["Rs"] = "setReset" };
    /// <summary>Instructions whose OUT writes COUNT consecutive elements from the given one.</summary>
    private static readonly HashSet<string> RangeInstructions = new(StringComparer.OrdinalIgnoreCase) { "MOVE_BLK", "UMOVE_BLK", "FILL_BLK", "UFILL_BLK" };
    internal const int MaxElements = 500, MaxWriters = 20;

    [GeneratedRegex(@"^%M([BWD]?)(\d+)(?:\.([0-7]))?$", RegexOptions.CultureInvariant)]
    private static partial Regex MemoryAddress();
    [GeneratedRegex(@"^%([XBWD])(\d+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SliceName();
    [GeneratedRegex(@"^(?:[A-Za-z_]+#)?([+-]?\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Integer();

    private static long? Width(string? type) => type?.Trim('"').ToUpperInvariant() switch
    {
        "BOOL" => 1,
        "BYTE" or "CHAR" or "SINT" or "USINT" => 8,
        "WORD" or "INT" or "UINT" or "WCHAR" or "S5TIME" or "DATE" => 16,
        "DWORD" or "DINT" or "UDINT" or "REAL" or "TIME" or "TIME_OF_DAY" or "TOD" => 32,
        "LWORD" or "LINT" or "ULINT" or "LREAL" or "LTIME" or "LTIME_OF_DAY" or "LTOD" or "LDT" or "DATE_AND_TIME" or "DT" => 64,
        _ => null
    };

    internal static MemoryTag? ParseMemoryTag(string name, string? dataType, string? address)
    {
        if (address is null || MemoryAddress().Match(address) is not { Success: true } match) return null;
        long start = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 8;
        if (match.Groups[3].Success) start += int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        long bits = Width(dataType) ?? match.Groups[1].Value switch { "B" => 8, "W" => 16, "D" => 32, _ => match.Groups[3].Success ? 1 : 8 };
        return new MemoryTag(name, address, start, start + bits);
    }

    /// <summary>The M tags of a software_inspect result, and the names of its I/Q tags (left to the io scope).</summary>
    internal static (List<MemoryTag> Memory, HashSet<string> Io) Tags(JsonElement software)
    {
        var memory = new List<MemoryTag>();
        var io = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in software.GetProperty("tagTables").EnumerateArray())
            foreach (var tag in table.GetProperty("tags").EnumerateArray())
            {
                string name = tag.GetProperty("name").GetString()!;
                string? address = tag.TryGetProperty("logicalAddress", out var value) ? value.GetString() : null;
                if (ParseMemoryTag(name, tag.TryGetProperty("dataType", out var type) ? type.GetString() : null, address) is { } parsed) memory.Add(parsed);
                else if (address is not null && (address.StartsWith("%I", StringComparison.OrdinalIgnoreCase) || address.StartsWith("%Q", StringComparison.OrdinalIgnoreCase))) io.Add(name);
            }
        return (memory, io);
    }

    private static bool Trivia(XElement element) => element.Name.LocalName is "Blank" or "NewLine" or "LineComment" or "Comment";
    private static XElement? Child(XElement? element, string name) => element?.Elements().FirstOrDefault(child => child.Name.LocalName == name);
    private static XElement? Next(XElement element) => element.ElementsAfterSelf().FirstOrDefault(child => !Trivia(child));
    private static XElement? Previous(XElement element) => element.ElementsBeforeSelf().LastOrDefault(child => !Trivia(child));
    private static string? Text(XElement? element) => (string?)element?.Attribute("Text");

    private static long? Constant(XElement access)
    {
        if ((string?)access.Attribute("Scope") is not ("LiteralConstant" or "TypedConstant")) return null;
        string? text = access.Descendants().FirstOrDefault(element => element.Name.LocalName == "ConstantValue")?.Value.Replace("_", "", StringComparison.Ordinal);
        return text is not null && Integer().Match(text) is { Success: true } match && long.TryParse(match.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value) ? value : null;
    }

    private static Index IndexOf(IReadOnlyList<XElement> group)
    {
        if (group.Count == 1 && group[0].Name.LocalName == "Access")
        {
            var access = group[0];
            if (Constant(access) is { } value) return new Index(value, value, value.ToString(CultureInfo.InvariantCulture));
            string? name = (string?)Child(Child(access, "Symbol"), "Component")?.Attribute("Name");
            if (name is not null && (string?)access.Attribute("Scope") is { } scope)
                return new Index(null, null, scope is "LocalVariable" or "LocalConstant" ? "#" + name : name);
        }
        return new Index(null, null, "?");
    }

    /// <summary>The indices of a component: FlgNet nests one Access per dimension under AccessModifier="Array"; SCL writes
    /// '[' index {',' index} ']' as tokens inside the component.</summary>
    private static List<Index>? Indices(XElement component)
    {
        if ((string?)component.Attribute("AccessModifier") == "Array")
            return [.. component.Elements().Where(child => child.Name.LocalName == "Access").Select(access => IndexOf([access]))];
        if (!component.Elements().Any(child => Text(child) == "[")) return null;
        var indices = new List<Index>();
        var group = new List<XElement>();
        foreach (var child in component.Elements())
        {
            string? text = Text(child);
            if (text == "[") { group.Clear(); continue; }
            if (text is "," or "]") { indices.Add(IndexOf(group)); group.Clear(); continue; }
            if (child.Name.LocalName != "BooleanAttribute" && !Trivia(child)) group.Add(child);
        }
        return indices;
    }

    /// <summary>The root symbol and the path below it, from a Symbol (operand) or an Instance (FB call) element.</summary>
    private static List<Segment> PathOf(XElement symbol, out string? root)
    {
        root = null;
        var path = new List<Segment>();
        foreach (var child in symbol.Elements())
            if (child.Name.LocalName == "Component")
            {
                string member = (string?)child.Attribute("Name") ?? "";
                if (root is null) root = member;
                else path.Add(new Segment(member, Indices(child)));
                if ((string?)child.Attribute("SliceAccessModifier") is { Length: > 1 } slice) path.Add(new Segment("%" + slice.ToUpperInvariant(), null));
            }
            else if (Text(child) is { } text && text.StartsWith('%')) path.Add(new Segment(text.ToUpperInvariant(), null));
        return path;
    }

    private static (long Start, long End)? MemoryBits(XElement address)
    {
        if ((string?)address.Attribute("Area") != "Memory" || !long.TryParse((string?)address.Attribute("BitOffset"), NumberStyles.None, CultureInfo.InvariantCulture, out long start)) return null;
        return (start, start + (Width((string?)address.Attribute("Type")) ?? 8));
    }

    /// <summary>The written target of an operand: a global symbol with its path, or an absolute %M address. Locals, constants
    /// and absolute I/Q or DB addresses have none.</summary>
    private static (string? Root, List<Segment> Path, (long Start, long End)? Bits)? Target(XElement access)
    {
        var symbol = Child(access, "Symbol");
        var address = Child(access, "Address") ?? Child(symbol, "Address");
        if (address is not null) return MemoryBits(address) is { } bits ? (null, [], bits) : null;
        if ((string?)access.Attribute("Scope") != "GlobalVariable" || symbol is null) return null;
        var path = PathOf(symbol, out string? root);
        return root is null ? null : (root, path, null);
    }

    private static Write Make(string block, int network, int? line, (string? Root, List<Segment> Path, (long Start, long End)? Bits) target, string kind, string? parameter = null) =>
        new(block, network, line, target.Root, target.Path, kind, target.Bits, parameter);

    /// <summary>A range write: the last index of the start element widened by COUNT (open when COUNT is not a constant).</summary>
    private static (string? Root, List<Segment> Path, (long Start, long End)? Bits) Widen((string? Root, List<Segment> Path, (long Start, long End)? Bits) target, long? count)
    {
        if (target.Path.Count == 0 || target.Path[^1].Indices is not { Count: > 0 } indices || indices[^1].Value is not { } start) return target;
        long end = count is > 0 ? start + count.Value - 1 : long.MaxValue;
        var widened = indices.Take(indices.Count - 1).Append(new Index(start, end, start + ".." + (end == long.MaxValue ? "?" : end.ToString(CultureInfo.InvariantCulture)))).ToList();
        return (target.Root, [.. target.Path.Take(target.Path.Count - 1), target.Path[^1] with { Indices = widened }], target.Bits);
    }

    /// <summary>An FB call or an instruction with a global instance writes that instance; an FC call's Instance names the FC itself.</summary>
    private static void InstanceWrite(XElement instance, string block, int network, int? line, List<Write> writes)
    {
        if ((string?)instance.Attribute("Scope") != "GlobalVariable") return;
        var parent = instance.Parent;
        if (parent?.Name.LocalName == "CallInfo" && (string?)parent.Attribute("BlockType") != "FB") return;
        var path = PathOf(instance, out string? root);
        if (root is not null) writes.Add(new Write(block, network, line, root, path, "call"));
    }

    /// <summary>The writes of one exported block, and its own IN_OUT parameter names.</summary>
    internal static Block Scan(XDocument document)
    {
        var element = document.Root?.Elements().FirstOrDefault(child => child.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
        var attributes = Child(element, "AttributeList");
        string name = Child(attributes, "Name")?.Value ?? "?";
        var inOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in Child(Child(attributes, "Interface"), "Sections")?.Elements() ?? [])
            if (section.Name.LocalName == "Section" && (string?)section.Attribute("Name") == "InOut")
                foreach (var member in section.Elements())
                    if (member.Name.LocalName == "Member" && (string?)member.Attribute("Name") is { } parameter) inOut.Add(parameter);
        var result = new Block(name, inOut, [], []);
        int number = 0;
        foreach (var unit in document.Descendants("SW.Blocks.CompileUnit"))
        {
            number++;
            foreach (var network in Child(Child(unit, "AttributeList"), "NetworkSource")?.Elements() ?? [])
                if (network.Name.LocalName == "FlgNet") Graphical(network, name, number, result);
                else if (network.Name.LocalName == "StructuredText") Structured(network, name, number, result);
        }
        return result;
    }

    // A wire lists its source first: an operand that follows a pin is driven by it; one that leads feeds the pins after it,
    // which writes it only for a coil's operand or a call's IN_OUT parameter.
    private static void Graphical(XElement network, string block, int number, Block result)
    {
        var targets = new Dictionary<string, (string? Root, List<Segment> Path, (long Start, long End)? Bits)>(StringComparer.Ordinal);
        var constants = new Dictionary<string, long>(StringComparer.Ordinal);
        var parts = new Dictionary<string, string>(StringComparer.Ordinal);
        var calls = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in Child(network, "Parts")?.Elements() ?? [])
        {
            if ((string?)element.Attribute("UId") is not { } uid) continue;
            if (element.Name.LocalName == "Access")
            {
                if (Target(element) is { } target) targets[uid] = target;
                else if (Constant(element) is { } value) constants[uid] = value;
            }
            else if (element.Name.LocalName == "Part") parts[uid] = (string?)element.Attribute("Name") ?? "";
            else if (element.Name.LocalName == "Call" && Child(element, "CallInfo") is { } info) calls[uid] = info;
        }
        foreach (var instance in network.Descendants().Where(element => element.Name.LocalName == "Instance")) InstanceWrite(instance, block, number, null, result.Writes);
        var wires = network.Descendants().Where(element => element.Name.LocalName == "Wire").Select(wire => wire.Elements().ToArray()).ToArray();
        long? Count(string part)
        {
            foreach (var ends in wires)
                if (ends.Length > 1 && ends[0].Name.LocalName == "IdentCon" && constants.TryGetValue((string?)ends[0].Attribute("UId") ?? "", out long value)
                    && ends.Any(end => end.Name.LocalName == "NameCon" && (string?)end.Attribute("UId") == part && string.Equals((string?)end.Attribute("Name"), "COUNT", StringComparison.OrdinalIgnoreCase)))
                    return value;
            return null;
        }
        static string? Section(XElement info, string pin) =>
            (string?)info.Elements().FirstOrDefault(parameter => parameter.Name.LocalName == "Parameter" && (string?)parameter.Attribute("Name") == pin)?.Attribute("Section");
        foreach (var ends in wires)
            for (int index = 0; index < ends.Length; index++)
            {
                if (ends[index].Name.LocalName != "IdentCon" || !targets.TryGetValue((string?)ends[index].Attribute("UId") ?? "", out var target)) continue;
                if (index > 0)
                {
                    string kind = "assign"; string? parameter = null;
                    if (ends[0].Name.LocalName == "NameCon" && (string?)ends[0].Attribute("UId") is { } source)
                    {
                        string pin = (string?)ends[0].Attribute("Name") ?? "";
                        if (calls.TryGetValue(source, out var info))
                        {
                            kind = Section(info, pin) == "InOut" ? "inOut" : "out";
                            if (kind == "inOut") parameter = (string?)info.Attribute("Name") + "." + pin;
                        }
                        else if (parts.TryGetValue(source, out var part) && RangeInstructions.Contains(part) && pin.Equals("out", StringComparison.OrdinalIgnoreCase))
                        { kind = "out"; target = Widen(target, Count(source)); }
                    }
                    result.Writes.Add(Make(block, number, null, target, kind, parameter));
                    continue;
                }
                foreach (var pin in ends.Skip(1).Where(end => end.Name.LocalName == "NameCon"))
                {
                    string uid = (string?)pin.Attribute("UId") ?? "", name = (string?)pin.Attribute("Name") ?? "";
                    if (parts.TryGetValue(uid, out var part) && name == "operand" && CoilKinds.TryGetValue(part, out var kind)) result.Writes.Add(Make(block, number, null, target, kind));
                    else if (calls.TryGetValue(uid, out var info) && Section(info, name) == "InOut") result.Writes.Add(Make(block, number, null, target, "inOut", (string?)info.Attribute("Name") + "." + name));
                }
            }
    }

    private static void Structured(XElement network, string block, int number, Block result)
    {
        int line = 1;
        foreach (var element in network.Descendants())
        {
            switch (element.Name.LocalName)
            {
                case "NewLine": line += int.TryParse((string?)element.Attribute("Num"), NumberStyles.None, CultureInfo.InvariantCulture, out int lines) ? lines : 1; continue;
                case "Instance": InstanceWrite(element, block, number, line, result.Writes); continue;
                case "Access" when element.Parent?.Name.LocalName != "Component": break;
                default: continue;
            }
            if (Target(element) is not { } target) continue;
            var parameter = element.Parent?.Name.LocalName == "Parameter" ? element.Parent : null;
            string? after = Text(Next(element)), before = Text(Previous(element));
            if (parameter is null && after is not null && AssignmentTokens.Contains(after))
            {
                // ':= TRUE;' and ':= FALSE;' set and reset; anything else assigns.
                var value = Next(Next(element)!);
                string? literal = value?.Name.LocalName == "Access" && (string?)value.Attribute("Scope") == "LiteralConstant" && Text(Next(value)) == ";"
                    ? value.Descendants().FirstOrDefault(child => child.Name.LocalName == "ConstantValue")?.Value.Trim().ToUpperInvariant() : null;
                result.Writes.Add(Make(block, number, line, target, after == ":=" && literal == "TRUE" ? "set" : after == ":=" && literal == "FALSE" ? "reset" : "assign"));
            }
            else if (parameter is not null && before == "=>")
            {
                var call = parameter.Parent;
                if (call?.Name.LocalName == "Instruction" && RangeInstructions.Contains((string?)call.Attribute("Name") ?? "") && string.Equals((string?)parameter.Attribute("Name"), "OUT", StringComparison.OrdinalIgnoreCase))
                {
                    var count = call.Elements().FirstOrDefault(child => child.Name.LocalName == "Parameter" && string.Equals((string?)child.Attribute("Name"), "COUNT", StringComparison.OrdinalIgnoreCase));
                    target = Widen(target, count?.Elements().Where(child => child.Name.LocalName == "Access").Select(Constant).FirstOrDefault());
                }
                result.Writes.Add(Make(block, number, line, target, "out"));
            }
            else if (parameter is not null && before == ":=" && parameter.Parent is { Name.LocalName: "CallInfo" } info)
            {
                string? callee = (string?)info.Attribute("Name") ?? (string?)Child(Child(info, "Instance"), "Component")?.Attribute("Name");
                if (callee is not null && (string?)parameter.Attribute("Name") is { } name)
                    result.Actuals.Add(new Actual(Make(block, number, line, target, "inOut", callee + "." + name), callee, name));
            }
        }
    }

    // --- Overlap -------------------------------------------------------------------------------------------------------

    private enum Relation { None, Possible, Certain }

    private static (long Start, long End)? Slice(string name)
    {
        if (SliceName().Match(name) is not { Success: true } match) return null;
        long n = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), width = char.ToUpperInvariant(match.Groups[1].Value[0]) switch { 'X' => 1, 'B' => 8, 'W' => 16, _ => 32 };
        return (n * width, n * width + width);
    }

    private static long EndOf(Index index) => index.End ?? index.Value!.Value;

    private static Relation Overlap(IReadOnlyList<Segment> a, IReadOnlyList<Segment> b)
    {
        bool possible = false;
        for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            if (a[i].SliceBits is { } x && b[i].SliceBits is { } y)
            {
                if (x.End <= y.Start || y.End <= x.Start) return Relation.None;
                continue;
            }
            if (!a[i].Name.Equals(b[i].Name, StringComparison.OrdinalIgnoreCase)) return Relation.None;
            if (a[i].Indices is not { } p || b[i].Indices is not { } q) continue;
            if (p.Count != q.Count) { possible = true; continue; }
            for (int d = 0; d < p.Count; d++)
            {
                if (p[d].Value is null || q[d].Value is null) { possible = true; continue; }
                if (EndOf(p[d]) < q[d].Value || EndOf(q[d]) < p[d].Value) return Relation.None;
                if (EndOf(p[d]) == long.MaxValue || EndOf(q[d]) == long.MaxValue) possible = true;
            }
        }
        return possible ? Relation.Possible : Relation.Certain;
    }

    /// <summary>Whether path a reaches every element path b reaches; a variable index is taken to reach every element.</summary>
    private static bool Covers(IReadOnlyList<Segment> a, IReadOnlyList<Segment> b)
    {
        if (a.Count > b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].SliceBits is { } x && b[i].SliceBits is { } y)
            {
                if (y.Start < x.Start || x.End < y.End) return false;
                continue;
            }
            if (!a[i].Name.Equals(b[i].Name, StringComparison.OrdinalIgnoreCase)) return false;
            if (a[i].Indices is not { } p) continue;
            if (b[i].Indices is not { } q || p.Count != q.Count) return false;
            for (int d = 0; d < p.Count; d++)
            {
                if (p[d].Value is null) continue;
                if (q[d].Value is null || q[d].Value < p[d].Value || EndOf(p[d]) < EndOf(q[d])) return false;
            }
        }
        return true;
    }

    private static bool Indirect(IReadOnlyList<Segment> path) => path.Any(segment => segment.Indices?.Any(index => index.Value is null) == true);
    private static bool Ranged(IReadOnlyList<Segment> path) => path.Any(segment => segment.Indices?.Any(index => index.End is { } end && end != index.Value) == true);

    private static string PathText(string root, IReadOnlyList<Segment> path, bool canonical) =>
        root + string.Concat(path.Select(segment => "." + segment.Name + (segment.Indices is null ? "" :
            "[" + string.Join(",", segment.Indices.Select(index => index.Value is null ? (canonical ? "*" : index.Text) : index.Text)) + "]")));

    internal static string AddressText(long start, long end)
    {
        long bits = end - start;
        if (bits == 1) return $"%M{start / 8}.{start % 8}";
        if (start % 8 == 0 && bits is 8 or 16 or 32 or 64) return "%M" + (bits switch { 8 => "B", 16 => "W", 32 => "D", _ => "L" }) + start / 8;
        return $"%M{start / 8}.{start % 8}..%M{(end - 1) / 8}.{(end - 1) % 8}";
    }

    // --- Report --------------------------------------------------------------------------------------------------------

    /// <summary>A write placed in the M area (Bits) or below a DB (Root, Path); I/Q tags and unknown absolute areas are dropped.</summary>
    private sealed record Placed(Write Write, bool Memory, string Root, IReadOnlyList<Segment> Path, long Start, long End, string Text, string Key);

    private sealed record Entry(string Block, string Text, bool Certain, string Access, string? Parameter)
    {
        public SortedSet<string> Kinds { get; } = new(StringComparer.Ordinal);
        public List<(int Network, int? Line)> At { get; } = [];
    }

    private static readonly string[] KindOrder = ["assign", "out", "call", "inOut", "set", "reset", "setReset"];

    private static string Classify(IEnumerable<Entry> entries)
    {
        var classes = entries.GroupBy(entry => entry.Block, StringComparer.Ordinal).Select(group =>
        {
            var kinds = group.SelectMany(entry => entry.Kinds).ToHashSet(StringComparer.Ordinal);
            if (kinds.Overlaps(["assign", "out", "call"])) return 'A';
            if (kinds.Contains("inOut")) return 'I';
            if (kinds.Contains("setReset") || kinds.Contains("set") && kinds.Contains("reset")) return 'B';
            return kinds.Contains("set") ? 'S' : 'R';
        }).ToArray();
        if (classes.Length < 2) return "single";
        if (classes.Contains('A') || classes.Count(value => value == 'B') >= 2) return "conflict";
        if (classes.All(value => value is 'S' or 'R') && classes.Contains('S') && classes.Contains('R')) return "latch";
        return "review";
    }

    private static JsonArray Entries(IEnumerable<Entry> entries, string rowText, int max, out int omitted)
    {
        var ordered = entries.OrderBy(entry => entry.Block, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Text, StringComparer.OrdinalIgnoreCase).ToArray();
        omitted = Math.Max(0, ordered.Length - max);
        return new JsonArray([.. ordered.Take(max).Select(entry =>
        {
            var node = new JsonObject
            {
                ["block"] = entry.Block,
                ["kinds"] = new JsonArray([.. KindOrder.Where(entry.Kinds.Contains).Select(kind => (JsonNode)kind)]),
                ["at"] = new JsonArray([.. entry.At.Distinct().OrderBy(at => at.Network).ThenBy(at => at.Line ?? 0)
                    .Select(at => (JsonNode)("N" + at.Network + (at.Line is { } line ? " L" + line : "")))])
            };
            if (entry.Access != "exact") node["access"] = entry.Access;
            if (!entry.Text.Equals(rowText, StringComparison.OrdinalIgnoreCase)) node["via"] = entry.Text;
            if (entry.Parameter is not null) node["parameter"] = entry.Parameter;
            return (JsonNode)node;
        })]);
    }

    /// <summary>One row per written element (DB path or M address) with every block that writes it, directly or through an
    /// enclosing, overlapping, ranged or indirect target, and the set/reset pattern of those writes.</summary>
    internal static JsonObject Report(IReadOnlyList<Block> blocks, IReadOnlyList<MemoryTag> memoryTags, IReadOnlySet<string> ioTags, string? namePrefix, bool multipleWritersOnly,
        int maxElements = MaxElements, int maxWriters = MaxWriters)
    {
        var tagsByName = memoryTags.GroupBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var callees = blocks.GroupBy(block => block.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First().InOut, StringComparer.OrdinalIgnoreCase);
        var writes = blocks.SelectMany(block => block.Writes).ToList();
        int unresolved = 0;
        foreach (var actual in blocks.SelectMany(block => block.Actuals))
            if (!callees.TryGetValue(actual.Callee, out var inOut)) unresolved++;
            else if (inOut.Contains(actual.Name)) writes.Add(actual.Write);

        string MemoryName(long start, long end) =>
            memoryTags.FirstOrDefault(tag => tag.Start == start && tag.End == end)?.Name ?? AddressText(start, end);
        var placed = new List<Placed>();
        foreach (var write in writes)
        {
            if (write.Bits is { } bits) { placed.Add(new(write, true, "", [], bits.Start, bits.End, MemoryName(bits.Start, bits.End), "M:" + bits.Start + ":" + bits.End)); continue; }
            string root = write.Root!;
            if (ioTags.Contains(root)) continue;
            if (tagsByName.TryGetValue(root, out var tag))
            {
                long start = tag.Start, end = tag.End;
                string text = tag.Name;
                // A slice narrows a multi-byte tag. Its bytes are stored most significant first; a slice counts from the least
                // significant end, so %X0 and %B0 of the word %MW12 lie in %MB13.
                if (write.Path.Count > 0 && write.Path[0].SliceBits is { } slice && tag.Start % 8 == 0 && tag.End - tag.Start >= 8 && slice.End <= tag.End - tag.Start)
                {
                    long bytes = (tag.End - tag.Start) / 8;
                    start = slice.End - slice.Start == 1 ? tag.Start + (bytes - 1 - slice.Start / 8) * 8 + slice.Start % 8 : tag.Start + (bytes - slice.End / 8) * 8;
                    end = start + (slice.End - slice.Start);
                    text = tag.Name + "." + write.Path[0].Name;
                }
                placed.Add(new(write, true, "", [], start, end, text, "M:" + start + ":" + end));
                continue;
            }
            placed.Add(new(write, false, root, write.Path, 0, 0, PathText(root, write.Path, false), "DB:" + PathText(root, write.Path, true).ToUpperInvariant()));
        }

        bool Matches(Placed row) => namePrefix is null || (row.Memory
            ? row.Text.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase) || AddressText(row.Start, row.End).StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)
            : row.Root.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase));
        var rows = placed.Where(Matches).GroupBy(row => row.Key, StringComparer.Ordinal).Select(group => group.First()).ToList();
        var memory = placed.Where(item => item.Memory).ToArray();
        // A DB row meets only writes under the same first member, or writes of the whole DB.
        var byMember = placed.Where(item => !item.Memory).ToLookup(item => (item.Root.ToUpperInvariant(), item.Path.Count > 0 ? item.Path[0].Name.ToUpperInvariant() : ""));
        var byRoot = placed.Where(item => !item.Memory).ToLookup(item => item.Root, StringComparer.OrdinalIgnoreCase);
        IEnumerable<Placed> Candidates(Placed row) => row.Path.Count == 0 ? byRoot[row.Root]
            : byMember[(row.Root.ToUpperInvariant(), row.Path[0].Name.ToUpperInvariant())].Concat(byMember[(row.Root.ToUpperInvariant(), "")]);

        var results = new List<(JsonObject Row, string Pattern, bool Possible, int Blocks, Placed Item)>();
        foreach (var row in rows)
        {
            var entries = new Dictionary<(string, string, bool), Entry>();
            foreach (var item in row.Memory ? memory : Candidates(row))
            {
                Relation relation; bool inside, covers;
                if (row.Memory)
                {
                    relation = item.End <= row.Start || row.End <= item.Start ? Relation.None : Relation.Certain;
                    inside = row.Start <= item.Start && item.End <= row.End;
                    covers = item.Start <= row.Start && row.End <= item.End;
                }
                else
                {
                    relation = Overlap(item.Path, row.Path);
                    inside = Covers(row.Path, item.Path);
                    covers = Covers(item.Path, row.Path);
                }
                // A write strictly inside this element has its own row.
                if (relation == Relation.None || inside && !covers) continue;
                string access = !row.Memory && Indirect(item.Path) ? "indirect" : !row.Memory && Ranged(item.Path) ? "range"
                    : item.Key == row.Key ? "exact" : covers ? "whole" : "overlap";
                // Certain: the element is surely written (an open range at least writes its own start), not only possibly through a
                // variable index or by a callee through an IN_OUT parameter.
                bool certain = (relation == Relation.Certain || item.Key == row.Key) && access != "indirect" && item.Write.Kind != "inOut";
                var key = (item.Write.Block, item.Text, certain);
                if (!entries.TryGetValue(key, out var entry)) entries[key] = entry = new Entry(item.Write.Block, item.Text, certain, access, item.Write.Parameter);
                entry.Kinds.Add(item.Write.Kind);
                entry.At.Add((item.Write.Network, item.Write.Line));
            }
            var certainEntries = entries.Values.Where(entry => entry.Certain).ToArray();
            int certainBlocks = certainEntries.Select(entry => entry.Block).Distinct(StringComparer.Ordinal).Count();
            int allBlocks = entries.Values.Select(entry => entry.Block).Distinct(StringComparer.Ordinal).Count();
            string pattern = certainBlocks >= 2 ? Classify(certainEntries) : allBlocks >= 2 ? Classify(entries.Values) : "single";
            bool possible = certainBlocks < 2 && allBlocks >= 2;
            // A variable index names a different variable in each block, so the row shows it as [*] and each writer its own.
            string rowText = row.Memory ? row.Text : PathText(row.Root, row.Path, true);
            var node = new JsonObject { ["target"] = rowText, ["area"] = row.Memory ? "M" : "DB" };
            if (row.Memory) node["address"] = AddressText(row.Start, row.End);
            node["pattern"] = pattern;
            if (possible) node["possible"] = true;
            node["blocks"] = allBlocks;
            node["writers"] = Entries(certainEntries, rowText, maxWriters, out int omittedWriters);
            if (omittedWriters > 0) node["writersOmitted"] = omittedWriters;
            var others = entries.Values.Where(entry => !entry.Certain).ToArray();
            if (others.Length > 0)
            {
                node["possibleWriters"] = Entries(others, rowText, maxWriters, out int omittedPossible);
                if (omittedPossible > 0) node["possibleWritersOmitted"] = omittedPossible;
            }
            results.Add((node, pattern, possible, allBlocks, row));
        }

        int Rank(string pattern) => pattern switch { "conflict" => 0, "review" => 1, "latch" => 2, _ => 3 };
        var multiple = results.Where(result => result.Blocks >= 2).ToArray();
        var kept = (multipleWritersOnly ? multiple : [.. results])
            .OrderBy(result => Rank(result.Pattern)).ThenBy(result => result.Possible).ThenBy(result => result.Item.Memory)
            .ThenBy(result => result.Item.Root, StringComparer.OrdinalIgnoreCase).ThenBy(result => result.Item.Start)
            .ThenBy(result => result.Item, Comparer<Placed>.Create((a, b) => ComparePaths(a.Path, b.Path)))
            .ToArray();
        return new JsonObject
        {
            ["summary"] = new JsonObject
            {
                ["elements"] = results.Count,
                ["multipleWriters"] = multiple.Count(result => !result.Possible),
                ["possiblyMultipleWriters"] = multiple.Count(result => result.Possible),
                ["conflict"] = multiple.Count(result => result.Pattern == "conflict"),
                ["review"] = multiple.Count(result => result.Pattern == "review"),
                ["latch"] = multiple.Count(result => result.Pattern == "latch"),
                ["returned"] = Math.Min(kept.Length, maxElements),
                ["omitted"] = Math.Max(0, kept.Length - maxElements),
            },
            ["elements"] = new JsonArray([.. kept.Take(maxElements).Select(result => (JsonNode)result.Row)]),
            ["unresolvedCallActuals"] = unresolved,
        };
    }

    /// <summary>Paths in member order with numeric indices compared as numbers.</summary>
    private static int ComparePaths(IReadOnlyList<Segment> a, IReadOnlyList<Segment> b)
    {
        for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            int names = string.Compare(a[i].Name, b[i].Name, StringComparison.OrdinalIgnoreCase);
            if (names != 0) return names;
            var (p, q) = (a[i].Indices ?? [], b[i].Indices ?? []);
            for (int d = 0; d < Math.Min(p.Count, q.Count); d++)
            {
                int values = Comparer<long>.Default.Compare(p[d].Value ?? long.MaxValue, q[d].Value ?? long.MaxValue);
                if (values != 0) return values;
            }
            if (p.Count != q.Count) return p.Count.CompareTo(q.Count);
        }
        return a.Count.CompareTo(b.Count);
    }
}
