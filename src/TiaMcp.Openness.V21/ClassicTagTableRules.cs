using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Model
{
    /// <summary>hmi_classic_tag_tables without Siemens objects: the request, the table selection made before any export, the
    /// tag rows read from one native Classic tag-table export, and the size-bounded inline answer. The public Classic Tag exposes
    /// only Name (Openness gap G-011), so connection, PLC tag, data type and members come from TagTable.Export. A member path is
    /// spelled as ClassicScreenPreflight.NativeTags spells it ("[i]" appended directly, other members after a dot), so the rows
    /// and the hashed exports name the same tags for the existing tag-reference checks.</summary>
    internal static class ClassicTagTableRules
    {
        internal const int MaxTables = 64, MaxTableNameLength = 256, MaxTagNames = 256, MaxTagNameLength = 4096;
        internal const int DefaultInlineBytes = 48 * 1024, MinInlineBytes = 4096, MaxInlineBytes = 1024 * 1024;
        internal const int MaxMemberDepth = 32, MaxMembersPerCall = 1000000, MaxListedTableNames = 256;

        internal sealed class Request
        {
            internal IReadOnlyList<string> TableNames;
            internal string TablePrefix;
            internal bool AllTables;
            internal ISet<string> TagNames;
            internal int MaxBytes = DefaultInlineBytes;
        }

        /// <summary>Validated before TIA is touched. Exactly one of tableNames (exact native names, request order, duplicates
        /// dropped), tablePrefix or allTables:true; optional tagNames (exact root tag names) and maxBytes for the inline answer.</summary>
        internal static Request ReadRequest(JObject args)
        {
            if (args == null) throw Invalid("A request object is required.");
            var request = new Request();
            bool names = args["tableNames"] != null, prefix = args["tablePrefix"] != null, all = args["allTables"] != null;
            if ((names ? 1 : 0) + (prefix ? 1 : 0) + (all ? 1 : 0) != 1)
                throw Invalid("Select tag tables with exactly one of tableNames (exact native names), tablePrefix or allTables:true.");
            if (all)
            {
                if (args["allTables"].Type != JTokenType.Boolean || !(bool)args["allTables"]) throw Invalid("allTables must be true when given.");
                request.AllTables = true;
            }
            else if (names) request.TableNames = Strings(args["tableNames"], "tableNames", MaxTables, MaxTableNameLength).Distinct(StringComparer.Ordinal).ToList();
            else
            {
                var value = args["tablePrefix"];
                if (value.Type != JTokenType.String || ((string)value).Length == 0 || ((string)value).Length > MaxTableNameLength)
                    throw Invalid("tablePrefix must be a nonempty string of at most " + MaxTableNameLength + " characters.");
                request.TablePrefix = (string)value;
            }
            if (args["tagNames"] != null)
                request.TagNames = new HashSet<string>(Strings(args["tagNames"], "tagNames", MaxTagNames, MaxTagNameLength), StringComparer.Ordinal);
            if (args["maxBytes"] != null)
            {
                var value = args["maxBytes"];
                if (value.Type != JTokenType.Integer || value.Value<long>() < MinInlineBytes || value.Value<long>() > MaxInlineBytes)
                    throw Invalid("maxBytes must be an integer from " + MinInlineBytes + " through " + MaxInlineBytes + ".");
                request.MaxBytes = value.Value<int>();
            }
            return request;
        }

        private static string[] Strings(JToken token, string name, int count, int length)
        {
            if (!(token is JArray array) || array.Count < 1 || array.Count > count
                || array.Any(v => v.Type != JTokenType.String || ((string)v).Length == 0 || ((string)v).Length > length))
                throw Invalid(name + " must be an array of 1 to " + count + " nonempty strings of at most " + length + " characters.");
            return array.Values<string>().ToArray();
        }

        private static BridgeException Invalid(string message) => new BridgeException("InvalidRequest", message);

        /// <summary>Indexes into the HMI's tag-table inventory (native names, inventory order), chosen before the first export.
        /// tableNames keeps request order; a name held by tables in several folders selects each of them (each answer row carries
        /// its exact objectPath). Unknown names and an empty prefix match refuse with ObjectNotFound and the available names.</summary>
        internal static List<int> Select(IReadOnlyList<string> inventory, Request request)
        {
            var selected = new List<int>();
            if (request.TableNames != null)
            {
                var unknown = new List<string>();
                foreach (string name in request.TableNames)
                {
                    var matches = Enumerable.Range(0, inventory.Count).Where(i => string.Equals(inventory[i], name, StringComparison.Ordinal)).ToList();
                    if (matches.Count == 0) unknown.Add(name);
                    selected.AddRange(matches.Where(i => !selected.Contains(i)));
                }
                if (unknown.Count > 0)
                    throw new BridgeException("ObjectNotFound", "Unknown Classic HMI tag table name(s): " + string.Join(", ", unknown)
                        + ". Names are exact and case-sensitive; nothing was exported.", Available(inventory, unknown, null));
            }
            else if (request.AllTables)
            {
                selected.AddRange(Enumerable.Range(0, inventory.Count));
                if (selected.Count == 0) throw new BridgeException("ObjectNotFound", "This Classic HMI has no tag tables; nothing was exported.", Available(inventory, null, null));
            }
            else
            {
                selected.AddRange(Enumerable.Range(0, inventory.Count).Where(i => inventory[i].StartsWith(request.TablePrefix, StringComparison.Ordinal)));
                if (selected.Count == 0)
                    throw new BridgeException("ObjectNotFound", "No Classic HMI tag table name starts with \"" + request.TablePrefix
                        + "\" (case-sensitive); nothing was exported.", Available(inventory, null, request.TablePrefix));
            }
            if (selected.Count > MaxTables)
            {
                // The names are already read, so the refusal lists them: allTables on a large HMI still tells the caller what exists.
                var details = Available(inventory, null, null);
                details["selectedTableCount"] = selected.Count; details["maximum"] = MaxTables;
                throw new BridgeException("TraversalLimit", "The selection names " + selected.Count + " tag tables; read at most " + MaxTables
                    + " per call (availableTableNames lists them; select with tableNames or tablePrefix). Nothing was exported.", details);
            }
            return selected;
        }

        private static JObject Available(IReadOnlyList<string> inventory, IList<string> unknown, string prefix)
        {
            var names = inventory.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
            var details = new JObject { ["availableTableCount"] = names.Count, ["availableTableNames"] = new JArray(names.Take(MaxListedTableNames)) };
            if (names.Count > MaxListedTableNames) details["availableTableNamesTruncated"] = true;
            if (unknown != null)
            {
                details["unknownTableNames"] = new JArray(unknown);
                // Only a hint: selection itself stays exact.
                var caseOnly = unknown.SelectMany(u => names.Where(n => string.Equals(n, u, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.Ordinal).ToList();
                if (caseOnly.Count > 0) details["differOnlyInCase"] = new JArray(caseOnly);
            }
            if (prefix != null) details["tablePrefix"] = prefix;
            return details;
        }

        /// <summary>One row per exported Hmi.Tag.Tag with a name, in export order: the exported links Connection, ControllerTag
        /// (plcTag), DataType, HmiDataType and AcquisitionCycle and the attributes AcquisitionTriggerMode (acquisitionMode),
        /// AddressAccessMode (accessMode) and a nonempty LogicalAddress, each only when the export has it, plus every
        /// TagStructureMember / TagArrayMember path below the tag, flattened in document order. Natively exported members carry a
        /// name only (no data type, observed 8 December 2026 on Classic RT Advanced), so members are paths. memberBudget is shared by
        /// every table of one call.</summary>
        internal static JArray Tags(XDocument table, ref int memberBudget)
        {
            var rows = new JArray();
            foreach (var tag in table.Descendants().Where(e => e.Name.LocalName == "Hmi.Tag.Tag"))
            {
                string name = Child(Child(tag, "AttributeList"), "Name")?.Value;
                if (string.IsNullOrEmpty(name)) continue;
                var row = new JObject { ["name"] = name };
                var links = Child(tag, "LinkList");
                foreach (var pair in new[] { ("Connection", "connection"), ("ControllerTag", "plcTag"), ("DataType", "dataType"), ("HmiDataType", "hmiDataType"), ("AcquisitionCycle", "acquisitionCycle") })
                    if (Child(Child(links, pair.Item1), "Name")?.Value is string value) row[pair.Item2] = value;
                var attributes = Child(tag, "AttributeList");
                foreach (var pair in new[] { ("AcquisitionTriggerMode", "acquisitionMode"), ("AddressAccessMode", "accessMode"), ("LogicalAddress", "logicalAddress") })
                    if (Child(attributes, pair.Item1)?.Value is string value && value.Length > 0) row[pair.Item2] = value;
                var members = new List<string>();
                Walk(tag, name, 0, members, ref memberBudget);
                row["memberCount"] = members.Count;
                if (members.Count > 0) row["members"] = new JArray(members);
                rows.Add(row);
            }
            return rows;
        }

        private static XElement Child(XElement owner, string localName) => owner?.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

        private static void Walk(XElement owner, string path, int depth, List<string> output, ref int budget)
        {
            foreach (var child in Child(owner, "ObjectList")?.Elements() ?? Enumerable.Empty<XElement>())
            {
                if (child.Name.LocalName != "Hmi.Tag.TagStructureMember" && child.Name.LocalName != "Hmi.Tag.TagArrayMember") continue;
                string name = Child(Child(child, "AttributeList"), "Name")?.Value;
                if (string.IsNullOrEmpty(name)) continue;
                if (depth >= MaxMemberDepth) throw new BridgeException("TraversalLimit", "A Classic HMI tag nests members deeper than " + MaxMemberDepth + " levels: " + path);
                if (--budget < 0) throw new BridgeException("TraversalLimit", "The selected tag tables hold more than " + MaxMembersPerCall + " tag members; select fewer tables.");
                string memberPath = path + (name.StartsWith("[", StringComparison.Ordinal) ? "" : ".") + name;
                output.Add(memberPath);
                Walk(child, memberPath, depth + 1, output, ref budget);
            }
        }

        /// <summary>The answer's tables within maxBytes of UTF-8 JSON: every table header (name, objectPath, artifact, tagCount)
        /// always; then, in table and export order, each tag row whole, or without its members (membersOmitted) when only that
        /// fits, until one does not fit. tagNames keeps only those root tags. truncated reports any cut; the detail artifact
        /// always holds every row.</summary>
        internal static JArray Inline(JArray tables, Request request, out bool truncated, out int bytes, out JArray tagsNotFound)
        {
            truncated = false;
            var headers = new JArray();
            bytes = 2;
            foreach (JObject table in tables)
            {
                var header = new JObject { ["name"] = table["name"].DeepClone(), ["objectPath"] = table["objectPath"].DeepClone(),
                    ["artifact"] = table["artifact"].DeepClone(), ["tagCount"] = ((JArray)table["tags"]).Count, ["tagsShown"] = 0, ["tags"] = new JArray() };
                bytes += Size(header) + 1;
                headers.Add(header);
            }
            var found = new HashSet<string>(StringComparer.Ordinal);
            bool stopped = false;
            for (int t = 0; t < tables.Count; t++)
            {
                var header = (JObject)headers[t];
                var shown = (JArray)header["tags"];
                int matched = 0;
                foreach (JObject row in (JArray)tables[t]["tags"])
                {
                    string name = row.Value<string>("name");
                    if (request.TagNames != null && !request.TagNames.Contains(name)) continue;
                    found.Add(name); matched++;
                    if (stopped) continue;
                    int whole = Size(row) + 1;
                    if (bytes + whole <= request.MaxBytes) { shown.Add(row.DeepClone()); bytes += whole; continue; }
                    truncated = true;
                    if (row["members"] != null)
                    {
                        var compact = (JObject)row.DeepClone();
                        compact.Remove("members"); compact["membersOmitted"] = true;
                        int size = Size(compact) + 1;
                        if (bytes + size <= request.MaxBytes) { shown.Add(compact); bytes += size; continue; }
                    }
                    stopped = true;
                }
                header["tagsShown"] = shown.Count;
                if (request.TagNames != null) header["matchedTags"] = matched;
            }
            tagsNotFound = request.TagNames == null ? null
                : new JArray(request.TagNames.Where(n => !found.Contains(n)).OrderBy(n => n, StringComparer.Ordinal));
            return headers;
        }

        internal static int Size(JToken token) => Encoding.UTF8.GetByteCount(token.ToString(Formatting.None));
    }
}
