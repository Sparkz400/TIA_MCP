using System.Text;
using System.Xml;

namespace TiaMcp.Core.AutomationMl;

/// <summary>
/// Searches a CAx (AutomationML/CAEX 2.15 or 3.0) export for the attributes of named instance elements, for cax_export
/// itemName/attributeQuery. Streams the file (no DOM, so far larger files than AutomationMlDocument's 8 MiB inspection bound),
/// prohibits DTDs and resolves nothing external. Only the instance hierarchy is searched; class libraries are not.
/// itemName selects InternalElements by Name, case-insensitively: exact matches when any exist, else every name containing it.
/// A matching element nested in another matching element is reported once, inside the outer one's subtree. attributeQuery
/// keeps attributes whose path, value, default, unit, RefSemantic or description contains it; alone it searches every instance
/// element. Nested Attribute elements are flattened to "Parent/Child" paths; ExternalInterface attributes are included.
/// </summary>
public static class CaxItemAttributes
{
    public const long MaxInputBytes = 512L << 20;
    public const int MaxElements = 2000, MaxAttributes = 5000, DefaultAttributes = 500, MaxValueCharacters = 1024, MaxDepth = 256,
        MaxTermCharacters = 256, MaxAvailableNames = 100;

    public sealed class AttributeRow
    {
        public string Path { get; init; } = "";
        public string? Name { get; init; }
        public string? Value { get; set; }
        public bool? ValueOpaque { get; set; }
        public bool? ValueTruncated { get; set; }
        public string? DefaultValue { get; set; }
        public string? Unit { get; init; }
        public string? DataType { get; init; }
        public List<string>? RefSemantic { get; set; }
        public string? Description { get; set; }
        internal long Sequence;
    }

    public sealed class ElementRow
    {
        public string Path { get; init; } = "";
        public string Kind { get; init; } = "";
        public string? Name { get; init; }
        public string? Id { get; init; }
        public string? RefBaseSystemUnitPath { get; init; }
        /// <summary>The matched item this element belongs to (itself or an ancestor); null for an attributeQuery-only search.</summary>
        public string? MatchedItem { get; init; }
        public List<AttributeRow> Attributes { get; } = [];
        internal long Sequence;
    }

    public sealed class Report
    {
        public int SchemaVersion => 1;
        public string? CaexVersion { get; init; }
        public string? ItemName { get; init; }
        public string? AttributeQuery { get; init; }
        /// <summary>exact, contains or none for itemName; all for an attributeQuery-only search.</summary>
        public string MatchKind { get; init; } = "";
        public List<string> MatchedItems { get; init; } = [];
        public List<ElementRow> Elements { get; init; } = [];
        public int InstanceElementsScanned { get; init; }
        public int ElementsReported { get; init; }
        public bool ElementsTruncated { get; init; }
        public int AttributesMatched { get; init; }
        public int AttributesReturned { get; init; }
        public bool AttributesTruncated { get; init; }
        public int MaxAttributes { get; init; }
        /// <summary>When no item matched: distinct InternalElement names of the instance hierarchy, to pick the right itemName.</summary>
        public List<string>? AvailableNames { get; init; }
        public bool AvailableNamesTruncated { get; init; }
        public string[] Limitations => ["Declared CAEX content only: SystemUnitClass inheritance, mirrors and companion files are not expanded.",
            "The AML holds what the Siemens CAx export writes; data it does not export (for example drive parameters it excludes) cannot appear here.",
            "Names are compared case-insensitively; values are text as exported, without unit conversion."];
    }

    /// <summary>Validates the search terms before any native export: at least one, each 1..256 characters without control characters.</summary>
    public static void RequireTerms(string? itemName, string? attributeQuery)
    {
        if (itemName is null && attributeQuery is null) throw new BridgeException("InvalidRequest", "Give itemName, attributeQuery or both.");
        foreach (var (name, value) in new[] { ("itemName", itemName), ("attributeQuery", attributeQuery) })
            if (value is not null && (value.Trim().Length == 0 || value.Length > MaxTermCharacters || value.Any(char.IsControl)))
                throw new BridgeException("InvalidRequest", name + " must be 1.." + MaxTermCharacters + " characters without control characters.");
    }

    public static int AttributeLimit(int requested) => requested is >= 1 and <= MaxAttributes
        ? requested : throw new BridgeException("InvalidRequest", "maxAttributes must be between 1 and " + MaxAttributes + ".");

    public static Report ExtractFile(string path, string? itemName, string? attributeQuery, int maxAttributes = DefaultAttributes)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 || info.Length > MaxInputBytes)
            throw new BridgeException("AutomationMlCapacity", "The AML file must exist and hold 1 byte..512 MiB.");
        return Extract(() => File.OpenRead(path), itemName, attributeQuery, maxAttributes);
    }

    public static Report Extract(byte[] bytes, string? itemName, string? attributeQuery, int maxAttributes = DefaultAttributes)
    {
        if (bytes.Length is 0 || bytes.Length > MaxInputBytes) throw new BridgeException("AutomationMlCapacity", "The AML input must hold 1 byte..512 MiB.");
        return Extract(() => new MemoryStream(bytes, false), itemName, attributeQuery, maxAttributes);
    }

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        MaxCharactersInDocument = MaxInputBytes
    };

    private static Report Extract(Func<Stream> open, string? itemName, string? attributeQuery, int maxAttributes)
    {
        RequireTerms(itemName, attributeQuery);
        AttributeLimit(maxAttributes);
        try
        {
            // Pass 1: instance element names decide exact versus contains matching.
            var names = new List<string>(); var seenNames = new HashSet<string>(StringComparer.Ordinal);
            bool exact = false, contains = false; int scanned = 0; string? version = null;
            if (itemName is not null)
            {
                using var stream = open();
                Walk(stream, (reader, stack) =>
                {
                    var parent = stack.Count > 0 ? stack.Peek() : null;
                    if (reader.LocalName == "InstanceHierarchy") return new Frame { Kind = "InstanceHierarchy", Instance = true };
                    if (reader.LocalName != "InternalElement" || parent is not { Instance: true, Kind: "InstanceHierarchy" or "InternalElement" }) return null;
                    scanned++;
                    string? name = reader.GetAttribute("Name");
                    if (name is not null)
                    {
                        if (string.Equals(name, itemName, StringComparison.OrdinalIgnoreCase)) exact = true;
                        else if (name.Contains(itemName, StringComparison.OrdinalIgnoreCase)) contains = true;
                        if (seenNames.Add(name)) names.Add(name);
                    }
                    return new Frame { Kind = "InternalElement", Instance = true };
                }, null, v => version = v);
            }
            string matchKind = itemName is null ? "all" : exact ? "exact" : contains ? "contains" : "none";
            bool Matches(string? name) => name is not null && (matchKind == "exact"
                ? string.Equals(name, itemName, StringComparison.OrdinalIgnoreCase)
                : matchKind == "contains" && name.Contains(itemName!, StringComparison.OrdinalIgnoreCase));
            if (matchKind == "none")
                return new Report
                {
                    CaexVersion = version,
                    ItemName = itemName,
                    AttributeQuery = attributeQuery,
                    MatchKind = matchKind,
                    InstanceElementsScanned = scanned,
                    MaxAttributes = maxAttributes,
                    AvailableNames = names.Take(MaxAvailableNames).ToList(),
                    AvailableNamesTruncated = names.Count > MaxAvailableNames
                };

            // Pass 2: capture the matched subtrees (or every instance element for a query-only search).
            var matched = new List<string>(); var elements = new List<ElementRow>();
            int matchedAttributes = 0, returned = 0, instanceElements = 0; bool elementsTruncated = false;
            long sequence = 0;
            using (var stream = open())
            {
                Walk(stream, (reader, stack) =>
                {
                    string local = reader.LocalName;
                    var parent = stack.Count > 0 ? stack.Peek() : null;
                    if (local == "InstanceHierarchy")
                        return new Frame { Kind = local, Path = Segment(reader.GetAttribute("Name")), Instance = true };
                    if (parent is null || !parent.Instance) return null;
                    // Any child of a Value, DefaultValue or Description (vendor XML) makes it non-scalar.
                    if (parent.Text is not null) { parent.TextOpaque = true; return new Frame { Kind = local, Instance = true, Opaque = true }; }
                    if (parent.Opaque) return new Frame { Kind = local, Instance = true, Opaque = true };
                    if (local is "InternalElement" or "ExternalInterface" && parent.Kind is "InstanceHierarchy" or "InternalElement" or "ExternalInterface")
                    {
                        if (local == "InternalElement") instanceElements++;
                        string? name = reader.GetAttribute("Name");
                        string path = parent.Path + "/" + Segment(name);
                        string? item = parent.MatchedItem;
                        if (item is null && itemName is not null && local == "InternalElement" && Matches(name)) { item = path; matched.Add(path); }
                        var frame = new Frame
                        {
                            Kind = local,
                            Path = path,
                            Instance = true,
                            MatchedItem = item,
                            Sequence = sequence++,
                            Name = name,
                            Id = reader.GetAttribute("ID"),
                            RefBase = reader.GetAttribute("RefBaseSystemUnitPath")
                        };
                        if (item is not null && attributeQuery is null) frame.Element = NewElement(frame);
                        return frame;
                    }
                    if (local == "Attribute" && parent.Kind is "InternalElement" or "ExternalInterface" or "Attribute")
                    {
                        string? name = reader.GetAttribute("Name");
                        return new Frame
                        {
                            Kind = local,
                            Instance = true,
                            Path = parent.Kind == "Attribute" ? parent.Path + "/" + Segment(name) : Segment(name),
                            Attribute = new AttributeRow
                            {
                                Path = parent.Kind == "Attribute" ? parent.Path + "/" + Segment(name) : Segment(name),
                                Name = name,
                                Unit = reader.GetAttribute("Unit"),
                                DataType = reader.GetAttribute("AttributeDataType"),
                                Sequence = sequence++
                            }
                        };
                    }
                    if (parent.Kind == "Attribute" && parent.Attribute is not null)
                    {
                        if (local == "RefSemantic")
                        {
                            string? reference = reader.GetAttribute("CorrespondingAttributePath");
                            if (reference is not null) (parent.Attribute.RefSemantic ??= []).Add(Clip(reference, out _));
                            return new Frame { Kind = local, Instance = true, Opaque = true };
                        }
                        if (local is "Value" or "DefaultValue" or "Description") return new Frame { Kind = local, Instance = true, Text = new StringBuilder(), Attribute = parent.Attribute };
                    }
                    // RoleRequirements, SupportedRoleClass, InternalLink and the like carry no attributes searched here.
                    return new Frame { Kind = local, Instance = true, Opaque = true };
                }, frame =>
                {
                    if (frame.Text is not null && frame.Attribute is not null)
                    {
                        string? text = frame.TextOpaque ? null : Clip(frame.Text.ToString(), out _);
                        if (frame.Kind == "Value")
                        {
                            frame.Attribute.Value = text;
                            if (frame.TextOpaque) frame.Attribute.ValueOpaque = true;
                            else if (frame.Text.Length > MaxValueCharacters) frame.Attribute.ValueTruncated = true;
                        }
                        else if (frame.Kind == "DefaultValue") frame.Attribute.DefaultValue = text;
                        else frame.Attribute.Description = text;
                        return;
                    }
                    if (frame.Kind != "Attribute" || frame.Attribute is null) return;
                    var owner = frame.OwnerAtStart;
                    if (owner is null || (itemName is not null && owner.MatchedItem is null)) return;
                    if (attributeQuery is not null && !QueryMatches(frame.Attribute, attributeQuery)) return;
                    matchedAttributes++;
                    if (owner.Element is null)
                    {
                        if (elements.Count >= MaxElements) { elementsTruncated = true; return; }
                        owner.Element = NewElement(owner);
                        elements.Add(owner.Element);
                    }
                    if (returned >= maxAttributes) return;
                    owner.Element.Attributes.Add(frame.Attribute); returned++;
                }, v => version = v, elements, () => elementsTruncated = true);
            }
            foreach (var element in elements) element.Attributes.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
            var ordered = elements.OrderBy(e => e.Sequence).ToList();
            return new Report
            {
                CaexVersion = version,
                ItemName = itemName,
                AttributeQuery = attributeQuery,
                MatchKind = matchKind,
                MatchedItems = matched,
                Elements = ordered,
                InstanceElementsScanned = itemName is null ? instanceElements : scanned,
                ElementsReported = ordered.Count,
                ElementsTruncated = elementsTruncated,
                AttributesMatched = matchedAttributes,
                AttributesReturned = returned,
                AttributesTruncated = matchedAttributes > returned,
                MaxAttributes = maxAttributes
            };
        }
        catch (XmlException) { throw new BridgeException("AutomationMlInvalidXml", "Malformed XML or prohibited DTD. No external content was loaded."); }
    }

    private sealed class Frame
    {
        internal string Kind = "";
        internal string Path = "";
        internal bool Instance, Opaque, TextOpaque;
        internal string? MatchedItem, Name, Id, RefBase;
        internal long Sequence;
        internal ElementRow? Element;
        internal AttributeRow? Attribute;
        internal StringBuilder? Text;
        internal Frame? OwnerAtStart;
    }

    private static ElementRow NewElement(Frame frame) => new()
    {
        Path = frame.Path,
        Kind = frame.Kind,
        Name = frame.Name,
        Id = frame.Id,
        RefBaseSystemUnitPath = frame.RefBase,
        MatchedItem = frame.MatchedItem,
        Sequence = frame.Sequence
    };

    private static Frame? Owner(Stack<Frame> stack)
    {
        foreach (var frame in stack)
        {
            if (frame.Kind is "InternalElement" or "ExternalInterface") return frame;
            if (frame.Kind != "Attribute") return null;
        }
        return null;
    }

    private static bool QueryMatches(AttributeRow row, string query)
    {
        bool Has(string? text) => text is not null && text.Contains(query, StringComparison.OrdinalIgnoreCase);
        return Has(row.Path) || Has(row.Value) || Has(row.DefaultValue) || Has(row.Unit) || Has(row.Description) || (row.RefSemantic?.Any(Has) ?? false);
    }

    /// <summary>Hierarchy segment: the CAEX Name with '%' and '/' escaped, so a name cannot forge a deeper path.</summary>
    private static string Segment(string? name) => (name ?? "").Replace("%", "%25", StringComparison.Ordinal).Replace("/", "%2F", StringComparison.Ordinal);

    private static string Clip(string text, out bool clipped)
    {
        clipped = text.Length > MaxValueCharacters;
        if (!clipped) return text;
        int length = char.IsHighSurrogate(text[MaxValueCharacters - 1]) ? MaxValueCharacters - 1 : MaxValueCharacters;
        return text[..length];
    }

    /// <summary>Streams the document: start returns the frame to push (null pushes a transparent frame that inherits nothing),
    /// end receives each popped frame. The root must be CAEXFile; its SchemaVersion is reported.</summary>
    private static void Walk(Stream stream, Func<XmlReader, Stack<Frame>, Frame?> start, Action<Frame>? end, Action<string?> version,
        List<ElementRow>? elements = null, Action? elementsFull = null)
    {
        using var reader = XmlReader.Create(stream, Settings);
        var stack = new Stack<Frame>();
        bool root = true;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (root)
                    {
                        if (reader.LocalName != "CAEXFile") throw new BridgeException("AutomationMlUnsupportedProfile", "The document root is not a CAEXFile.");
                        version(reader.GetAttribute("SchemaVersion"));
                        root = false;
                    }
                    if (stack.Count >= MaxDepth) throw new BridgeException("AutomationMlCapacity", "XML exceeds depth " + MaxDepth + ".");
                    var owner = Owner(stack);
                    var frame = start(reader, stack) ?? new Frame { Kind = reader.LocalName, Opaque = true };
                    frame.OwnerAtStart ??= frame.Kind == "Attribute" ? owner : null;
                    if (frame.Element is not null && elements is not null)
                    {
                        if (elements.Count >= MaxElements) { frame.Element = null; elementsFull?.Invoke(); }
                        else elements.Add(frame.Element);
                    }
                    if (reader.IsEmptyElement) end?.Invoke(frame);
                    else stack.Push(frame);
                    break;
                case XmlNodeType.EndElement:
                    // Pop before the null check: end?.Invoke(stack.Pop()) would skip the pop when there is no end handler.
                    var popped = stack.Pop();
                    end?.Invoke(popped);
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace:
                    if (stack.Count > 0 && stack.Peek().Text is { } text)
                    {
                        // Keep a little more than the clip length so a truncated value is recognized.
                        if (text.Length <= MaxValueCharacters) text.Append(reader.Value.AsSpan(0, Math.Min(reader.Value.Length, MaxValueCharacters + 1 - text.Length)));
                    }
                    break;
            }
        }
    }
}
