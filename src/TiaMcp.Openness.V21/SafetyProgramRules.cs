#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>The safety program review of safety_review (safety-program-review.v1): the structure of each exported user F-block
    /// (F-LAD/F-FBD FlgNet networks) as operands with their access, instructions with their wired pins and assignments, and from that
    /// the F-I/O operands (SafetyIoRules), where acknowledgments come from, which diagnostic outputs of F-instructions are not passed
    /// on, and the operands on a drive's PROFIsafe telegram. Pure: it reads exported XML and the data the worker collects
    /// (OpennessSession.SafetyReview.cs) and never calls native APIs. A reading aid for the person who reviews and accepts the safety
    /// program in TIA, not a validation. Tested offline in tests/TiaMcp.Tests/SafetyProgramReviewTests.cs.</summary>
    internal static class SafetyProgramRules
    {
        internal const string Schema = "safety-program-review.v1";

        /// <summary>One operand in a network: a global or local symbol, an absolute address or a constant, read or written.</summary>
        internal sealed class Usage
        {
            internal int Network;
            internal string Scope, Text, Root, Address, Access; // Access: read, write, readWrite
            internal string[] Components = Array.Empty<string>();
        }

        /// <summary>What drives an input pin: an operand, TRUE (power rail), an open connection or the output of another instruction.
        /// Via is "logic" when the operand reaches the pin through contacts, gates or comparators.</summary>
        internal sealed class Source
        {
            internal string Kind, Text, Via, Instruction, Instance, Pin; // Kind: operand, powerrail, open, instructionOutput
            internal Usage Operand;
        }

        /// <summary>Where an output pin goes: an operand, further logic or an open connection.</summary>
        internal sealed class Sink
        {
            internal string Kind, Text; // Kind: operand, logic, open
            internal Usage Operand;
        }

        /// <summary>A box: a Safety or system instruction with an instance, or a call of a user block.</summary>
        internal sealed class Instruction
        {
            internal int Network;
            internal string Kind, Name, Instance; // Kind: instruction, call
            internal string[] InstanceComponents = Array.Empty<string>();
            internal readonly Dictionary<string, List<Source>> Inputs = new Dictionary<string, List<Source>>(StringComparer.Ordinal);
            internal readonly Dictionary<string, List<Sink>> Outputs = new Dictionary<string, List<Sink>>(StringComparer.Ordinal);
        }

        /// <summary>A coil (or set/reset) writing an operand from its power flow.</summary>
        internal sealed class Assignment
        {
            internal int Network;
            internal string Coil;
            internal Usage Target;
            internal List<Source> Sources = new List<Source>();
        }

        internal sealed class Block
        {
            internal string Name, Language;
            internal int Networks;
            internal readonly List<Usage> Usages = new List<Usage>();
            internal readonly List<Instruction> Instructions = new List<Instruction>();
            internal readonly List<Assignment> Assignments = new List<Assignment>();
            /// <summary>Interface member name to its section (Input, Output, InOut, Static, Temp, Constant, Return).</summary>
            internal readonly Dictionary<string, string> Interface = new Dictionary<string, string>(StringComparer.Ordinal);
            /// <summary>Network numbers whose language is not FlgNet (not analyzed; still rendered where GraphicalNetworkText can).</summary>
            internal readonly List<int> Unanalyzed = new List<int>();
        }

        private static readonly Dictionary<string, string> Comparators = new Dictionary<string, string>(StringComparer.Ordinal) { ["Eq"] = "=", ["Ne"] = "<>", ["Gt"] = ">", ["Ge"] = ">=", ["Lt"] = "<", ["Le"] = "<=" };
        private static readonly HashSet<string> Gates = new HashSet<string>(new[] { "A", "O", "X" }, StringComparer.Ordinal);
        private static bool IsCoil(string name) => name != null && (name.EndsWith("Coil", StringComparison.Ordinal) || name == "Sr" || name == "Rs");
        private static bool IsInline(string name) => name != null && (name.EndsWith("Contact", StringComparison.Ordinal) || Gates.Contains(name) || Comparators.ContainsKey(name));

        /// <summary>Parses an exported F-block (SimaticML).</summary>
        internal static Block Analyze(XDocument document)
        {
            var root = document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal)) ?? document.Root;
            var attributes = root?.Element("AttributeList");
            var block = new Block { Name = attributes?.Element("Name")?.Value, Language = attributes?.Element("ProgrammingLanguage")?.Value };
            foreach (var section in document.Descendants().Where(e => e.Name.LocalName == "Section"))
                foreach (var member in section.Elements().Where(e => e.Name.LocalName == "Member"))
                    if ((string)member.Attribute("Name") is string name && !block.Interface.ContainsKey(name)) block.Interface[name] = (string)section.Attribute("Name");
            int number = 0;
            foreach (var unit in document.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit"))
            {
                number++;
                var flg = unit.Descendants().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
                if (flg == null) { block.Unanalyzed.Add(number); continue; }
                new NetworkReader(flg, number, block).Read();
            }
            block.Networks = number;
            return block;
        }

        private sealed class NetworkReader
        {
            private readonly XNamespace ns;
            private readonly int number;
            private readonly Block block;
            private readonly XElement flg;
            private readonly Dictionary<string, XElement> nodes = new Dictionary<string, XElement>(StringComparer.Ordinal);
            private readonly Dictionary<string, Usage> usages = new Dictionary<string, Usage>(StringComparer.Ordinal);
            private readonly Dictionary<string, XElement> sourceOf = new Dictionary<string, XElement>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<XElement>> sinksOf = new Dictionary<string, List<XElement>>(StringComparer.Ordinal);

            internal NetworkReader(XElement flg, int number, Block block) { this.flg = flg; ns = flg.Name.Namespace; this.number = number; this.block = block; }

            private static string Key(XElement end) => (string)end.Attribute("UId") + "|" + ((string)end.Attribute("Name") ?? "");
            private string Name(XElement node) => node.Name.LocalName == "Call" ? (string)node.Element(ns + "CallInfo")?.Attribute("Name") : (string)node.Attribute("Name") ?? node.Name.LocalName;

            internal void Read()
            {
                foreach (var element in flg.Element(ns + "Parts")?.Elements() ?? Enumerable.Empty<XElement>())
                    if ((string)element.Attribute("UId") is string uid) nodes[uid] = element;
                foreach (var wire in flg.Element(ns + "Wires")?.Elements(ns + "Wire") ?? Enumerable.Empty<XElement>())
                {
                    var ends = wire.Elements().ToArray();
                    if (ends.Length < 2) continue;
                    string source = Key(ends[0]);
                    if (!sinksOf.TryGetValue(source, out var sinks)) sinksOf[source] = sinks = new List<XElement>();
                    foreach (var sink in ends.Skip(1)) { sourceOf[Key(sink)] = ends[0]; sinks.Add(sink); }
                }
                foreach (var pair in nodes.Where(pair => pair.Value.Name.LocalName == "Access"))
                {
                    var usage = Operand(pair.Value);
                    usage.Network = number;
                    string key = pair.Key + "|";
                    bool written = sourceOf.ContainsKey(key), read = false, inOut = false;
                    foreach (var sink in sinksOf.TryGetValue(key, out var list) ? list : new List<XElement>())
                    {
                        var target = sink.Name.LocalName == "NameCon" && (string)sink.Attribute("UId") is string id && nodes.TryGetValue(id, out var node) ? node : null;
                        string pin = (string)sink.Attribute("Name");
                        if (target != null && target.Name.LocalName == "Part" && IsCoil(Name(target)) && pin == "operand") written = true;
                        else if (target != null && target.Name.LocalName == "Call" && target.Element(ns + "CallInfo")?.Elements(ns + "Parameter")
                            .Any(p => (string)p.Attribute("Name") == pin && (string)p.Attribute("Section") == "InOut") == true) inOut = true;
                        else read = true;
                    }
                    if (!written && !read && !inOut) continue;
                    usage.Access = inOut || written && read ? "readWrite" : written ? "write" : "read";
                    usages[pair.Key] = usage;
                    block.Usages.Add(usage);
                }
                foreach (var pair in nodes.Where(pair => pair.Value.Name.LocalName != "Access"))
                {
                    string name = Name(pair.Value);
                    if (IsInline(name)) continue;
                    if (IsCoil(name))
                    {
                        var target = Input(pair.Key, "operand", new HashSet<string>(StringComparer.Ordinal)).FirstOrDefault(source => source.Kind == "operand")?.Operand;
                        if (target != null) block.Assignments.Add(new Assignment { Network = number, Coil = name, Target = target, Sources = Input(pair.Key, "in", new HashSet<string>(StringComparer.Ordinal)) });
                        continue;
                    }
                    var instance = (pair.Value.Element(ns + "CallInfo") ?? pair.Value).Element(ns + "Instance");
                    var instruction = new Instruction { Network = number, Kind = pair.Value.Name.LocalName == "Call" ? "call" : "instruction", Name = name };
                    if (instance != null)
                    {
                        instruction.InstanceComponents = instance.Elements(ns + "Component").Select(c => (string)c.Attribute("Name")).ToArray();
                        instruction.Instance = SymbolText(instruction.InstanceComponents, (string)instance.Attribute("Scope"));
                    }
                    foreach (var key in sourceOf.Keys.Where(k => k.StartsWith(pair.Key + "|", StringComparison.Ordinal)))
                    {
                        string pin = key.Substring(pair.Key.Length + 1);
                        if (pin == "en") continue;
                        instruction.Inputs[pin] = Input(pair.Key, pin, new HashSet<string>(StringComparer.Ordinal));
                    }
                    foreach (var key in sinksOf.Keys.Where(k => k.StartsWith(pair.Key + "|", StringComparison.Ordinal)))
                    {
                        string pin = key.Substring(pair.Key.Length + 1);
                        if (pin == "eno") continue;
                        instruction.Outputs[pin] = sinksOf[key].Select(OutputSink).ToList();
                    }
                    block.Instructions.Add(instruction);
                }
            }

            private Sink OutputSink(XElement end)
            {
                if (end.Name.LocalName == "IdentCon" && (string)end.Attribute("UId") is string id && usages.TryGetValue(id, out var usage)) return new Sink { Kind = "operand", Operand = usage, Text = usage.Text };
                if (end.Name.LocalName == "NameCon" && (string)end.Attribute("UId") is string part && nodes.TryGetValue(part, out var node)) return new Sink { Kind = "logic", Text = Name(node) + "." + (string)end.Attribute("Name") };
                return new Sink { Kind = "open", Text = "(open)" };
            }

            // The sources of one input pin; through contacts, gates and comparators to the operands and instruction outputs behind them.
            private List<Source> Input(string uid, string pin, HashSet<string> visiting)
            {
                var result = new List<Source>();
                if (!sourceOf.TryGetValue(uid + "|" + pin, out var end)) return result;
                switch (end.Name.LocalName)
                {
                    case "Powerrail": result.Add(new Source { Kind = "powerrail", Text = "TRUE" }); break;
                    case "OpenCon": result.Add(new Source { Kind = "open", Text = "(open)" }); break;
                    case "IdentCon":
                        if ((string)end.Attribute("UId") is string id && usages.TryGetValue(id, out var usage)) result.Add(new Source { Kind = "operand", Operand = usage, Text = usage.Text });
                        break;
                    case "NameCon":
                        string part = (string)end.Attribute("UId"), output = (string)end.Attribute("Name");
                        if (part == null || !nodes.TryGetValue(part, out var node)) break;
                        string name = Name(node);
                        if (IsInline(name) || IsCoil(name))
                        {
                            if (!visiting.Add(part)) break;
                            foreach (var key in sourceOf.Keys.Where(k => k.StartsWith(part + "|", StringComparison.Ordinal)).ToArray())
                                // The power rail at the start of a contact chain carries no data.
                                foreach (var source in Input(part, key.Substring(part.Length + 1), visiting).Where(source => source.Kind != "powerrail"))
                                {
                                    source.Via = "logic";
                                    result.Add(source);
                                }
                        }
                        else
                        {
                            var instance = (node.Element(ns + "CallInfo") ?? node).Element(ns + "Instance");
                            string instanceText = instance == null ? null : SymbolText(instance.Elements(ns + "Component").Select(c => (string)c.Attribute("Name")).ToArray(), (string)instance.Attribute("Scope"));
                            result.Add(new Source { Kind = "instructionOutput", Instruction = name, Instance = instanceText, Pin = output, Text = (instanceText ?? name) + "." + output });
                        }
                        break;
                }
                return result;
            }

            private Usage Operand(XElement access)
            {
                string scope = (string)access.Attribute("Scope");
                var usage = new Usage { Scope = scope };
                var constant = access.Element(ns + "Constant");
                if (constant != null)
                {
                    usage.Text = constant.Element(ns + "ConstantValue")?.Value ?? (string)constant.Attribute("Name");
                    return usage;
                }
                var address = access.Element(ns + "Address") ?? (access.Element(ns + "Symbol")?.Elements(ns + "Component").Any() == false ? access.Element(ns + "Symbol")?.Element(ns + "Address") : null);
                if (address != null)
                {
                    usage.Address = Absolute(address);
                    usage.Text = usage.Address;
                    return usage;
                }
                var symbol = access.Element(ns + "Symbol");
                if (symbol == null) { usage.Text = "?" + scope; return usage; }
                usage.Components = symbol.Elements(ns + "Component").Select(c => (string)c.Attribute("Name")).ToArray();
                usage.Root = usage.Components.FirstOrDefault();
                usage.Text = SymbolText(usage.Components, scope);
                string slice = (string)symbol.Elements(ns + "Component").LastOrDefault()?.Attribute("SliceAccessModifier");
                if (!string.IsNullOrEmpty(slice)) usage.Text += ".%" + slice.ToUpperInvariant();
                return usage;
            }
        }

        private static string SymbolText(string[] components, string scope)
        {
            if (components.Length == 0) return "?";
            string first = scope == "GlobalVariable" ? "\"" + components[0] + "\"" : "#" + components[0];
            return first + string.Concat(components.Skip(1).Select(c => "." + (c.All(ch => char.IsLetterOrDigit(ch) || ch == '_') ? c : "\"" + c + "\"")));
        }

        /// <summary>An absolute address element (Area, BitOffset, Type) as %I/%Q/%M text that TagAddressRules.Io reads.</summary>
        internal static string Absolute(XElement address)
        {
            string area = (string)address.Attribute("Area");
            string prefix = area == "Input" || area == "PeripheryInput" ? "I" : area == "Output" || area == "PeripheryOutput" ? "Q" : area == "Memory" ? "M" : area ?? "?";
            if (!int.TryParse((string)address.Attribute("BitOffset"), NumberStyles.None, CultureInfo.InvariantCulture, out int bits)) return "%" + prefix + "?";
            switch ((string)address.Attribute("Type"))
            {
                case null: case "Bool": return "%" + prefix + bits / 8 + "." + bits % 8;
                case "Byte": case "Char": case "SInt": case "USInt": return "%" + prefix + "B" + bits / 8;
                case "Word": case "Int": case "UInt": return "%" + prefix + "W" + bits / 8;
                case "LWord": case "LInt": case "ULInt": case "LReal": return "%" + prefix + "L" + bits / 8;
                default: return "%" + prefix + "D" + bits / 8;
            }
        }

        /// <summary>What the review knows besides the F-blocks: PLC tags by name (address, safety flag), blocks by name (programming
        /// language or type), the F-I/O DB names and the hardware ranges of SafetyIoRules.</summary>
        internal sealed class Context
        {
            internal readonly Dictionary<string, (string Address, bool IsSafety)> Tags = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, string> Blocks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal readonly HashSet<string> FIoDbNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal List<SafetyIoRules.Range> Ranges = new List<SafetyIoRules.Range>();
        }

        /// <summary>The data class of an operand: constant, fIo (F user data), standardIo, io:&lt;verdict&gt;, bitMemory, standardTag, fIoDb,
        /// fData (F-DB or F-instance DB), standardData (a standard DB such as a DataFromStandard DB), blockInput, blockOutput, local or unresolvedGlobal.</summary>
        internal static JObject DataClass(Usage usage, Block block, Context context)
        {
            var row = new JObject { ["text"] = usage.Text };
            string scope = usage.Scope ?? "";
            if (scope.EndsWith("Constant", StringComparison.Ordinal) || (usage.Root == null && usage.Address == null)) { row["class"] = "constant"; return row; }
            string address = usage.Address;
            if (address == null && scope == "GlobalVariable" && usage.Root != null && context.Tags.TryGetValue(usage.Root, out var tag))
            {
                address = tag.Address;
                row["tagName"] = usage.Root;
                if (usage.Components.Length > 1) row["member"] = string.Join(".", usage.Components.Skip(1));
                row["logicalAddress"] = tag.Address;
                row["isSafetyTag"] = tag.IsSafety;
                if (TagAddressRules.Io(address) == null)
                {
                    row["class"] = address != null && address.TrimStart('%').StartsWith("M", StringComparison.OrdinalIgnoreCase) ? "bitMemory" : "standardTag";
                    return row;
                }
            }
            if (address != null)
            {
                var verdict = SafetyIoRules.Classify(address, context.Ranges);
                if (verdict == null) { row["class"] = address.TrimStart('%').StartsWith("M", StringComparison.OrdinalIgnoreCase) ? "bitMemory" : "standardTag"; return row; }
                string v = verdict.Value<string>("verdict");
                row["class"] = v == SafetyIoRules.VerdictFUserData ? "fIo" : v == SafetyIoRules.VerdictStandard ? "standardIo" : "io:" + v;
                row["ioVerdict"] = verdict;
                return row;
            }
            if (scope == "GlobalVariable")
            {
                if (context.FIoDbNames.Contains(usage.Root)) row["class"] = "fIoDb";
                else if (context.Blocks.TryGetValue(usage.Root, out var language)) { row["class"] = language == "F_DB" ? "fData" : "standardData"; row["blockLanguage"] = language; }
                else row["class"] = "unresolvedGlobal";
                return row;
            }
            block.Interface.TryGetValue(usage.Root, out var section);
            row["section"] = section;
            row["class"] = section == "Input" || section == "InOut" ? "blockInput" : section == "Output" || section == "Return" ? "blockOutput" : "local";
            return row;
        }

        private static readonly HashSet<string> NotAcknowledgments = new HashSet<string>(new[] { "ACK_NEC", "ACK_REQ" }, StringComparer.OrdinalIgnoreCase);

        /// <summary>An acknowledgment input: ACK, ACK_GLOB, ACK_REI or any pin starting with "ack" (a user F-FB's ackSafetyFaults), but not ACK_NEC or ACK_REQ.</summary>
        internal static bool IsAcknowledgmentPin(string pin) => pin != null && pin.StartsWith("ACK", StringComparison.OrdinalIgnoreCase) && !NotAcknowledgments.Contains(pin);

        /// <summary>The diagnostic outputs of Safety instructions this review follows: an output that reaches nothing outside the block
        /// is reported as unreported. Any other instruction's wired output of the same name is followed too.</summary>
        internal static readonly Dictionary<string, string[]> DiagnosticOutputs = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["FDBACK"] = new[] { "ERROR", "ACK_REQ" }, ["ESTOP1"] = new[] { "ACK_REQ" }, ["SFDOOR"] = new[] { "ACK_REQ" },
            ["EV1oo2DI"] = new[] { "DISCF", "ACK_REQ" }, ["TWO_H_EN"] = new[] { "DISCF" },
        };
        private static readonly HashSet<string> DiagnosticNames = new HashSet<string>(DiagnosticOutputs.Values.SelectMany(v => v), StringComparer.Ordinal);

        /// <summary>Acknowledgment rows of one block: each acknowledgment input of an instruction or call, and each coil that writes an ACK_REI or ACK_GLOB member.</summary>
        internal static JArray Acknowledgments(Block block, Context context)
        {
            var rows = new JArray();
            foreach (var instruction in block.Instructions)
                foreach (var input in instruction.Inputs.Where(pair => IsAcknowledgmentPin(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    rows.Add(AckRow(block, context, instruction.Network, instruction.Name, instruction.Instance, input.Key, input.Value));
            foreach (var assignment in block.Assignments.Where(a => a.Target.Components.Length > 1 && (a.Target.Components.Last() == "ACK_REI" || a.Target.Components.Last() == "ACK_GLOB")))
                rows.Add(AckRow(block, context, assignment.Network, assignment.Coil, assignment.Target.Text, assignment.Target.Components.Last(), assignment.Sources));
            return rows;
        }

        private static JObject AckRow(Block block, Context context, int network, string instruction, string instance, string pin, List<Source> sources)
        {
            var classes = new JArray();
            foreach (var source in sources)
            {
                JObject row;
                if (source.Kind == "operand") row = DataClass(source.Operand, block, context);
                else row = new JObject { ["text"] = source.Text, ["class"] = source.Kind == "instructionOutput" ? "instructionOutput" : source.Kind };
                if (source.Via != null) row["via"] = source.Via;
                classes.Add(row);
            }
            var kinds = classes.Select(c => c.Value<string>("class")).Distinct(StringComparer.Ordinal).ToArray();
            // Only a standard module is standardIo; an input in a PROFIsafe frame, an undetermined split or no module is ioUnverified.
            string origin = kinds.Length == 0 ? "unconnected" : kinds.Contains("standardIo") ? "standardIo" : kinds.Any(k => k.StartsWith("io:", StringComparison.Ordinal)) ? "ioUnverified"
                : kinds.Contains("standardData") || kinds.Contains("bitMemory") || kinds.Contains("standardTag") ? "standardData"
                : kinds.All(k => k == "fIo") ? "fIo" : kinds.All(k => k == "fIo" || k == "fData" || k == "fIoDb" || k == "constant" || k == "powerrail") ? "safetyData"
                : kinds.Contains("blockInput") ? "blockInput" : "other";
            return new JObject { ["block"] = block.Name, ["network"] = network, ["instruction"] = instruction, ["instance"] = instance, ["pin"] = pin,
                ["sources"] = classes, ["origin"] = origin };
        }

        /// <summary>Diagnostic outputs (DiagnosticOutputs) of the block's instructions and where they go. status: reported (a global
        /// operand or the block's own output), usedInBlock (logic, a local read again, or the instance member read elsewhere), or
        /// unreported (unconnected, or only locals nothing reads).</summary>
        internal static JArray DiagnosticRows(Block block, Context context)
        {
            var rows = new JArray();
            foreach (var instruction in block.Instructions.Where(i => i.Kind == "instruction"))
            {
                var pins = new HashSet<string>(DiagnosticOutputs.TryGetValue(instruction.Name, out var listed) ? listed : Array.Empty<string>(), StringComparer.Ordinal);
                foreach (var wired in instruction.Outputs.Keys.Where(DiagnosticNames.Contains)) pins.Add(wired);
                foreach (var pin in pins.OrderBy(p => p, StringComparer.Ordinal))
                {
                    var destinations = new JArray();
                    string status;
                    if (!instruction.Outputs.TryGetValue(pin, out var sinks) || sinks.Count == 0 || sinks.All(s => s.Kind == "open"))
                    {
                        // Wired nowhere: the instance member may still be read elsewhere, as #Inst.ERROR.
                        var member = instruction.InstanceComponents.Concat(new[] { pin }).ToArray();
                        var reads = instruction.InstanceComponents.Length == 0 ? new List<Usage>() : block.Usages.Where(u => u.Access != "write" && u.Components.SequenceEqual(member, StringComparer.Ordinal)).ToList();
                        foreach (var read in reads) destinations.Add(new JObject { ["text"] = read.Text, ["class"] = "instanceMemberRead", ["network"] = read.Network });
                        status = reads.Count > 0 ? "usedInBlock" : "unreported";
                    }
                    else
                    {
                        bool reported = false, used = false;
                        foreach (var sink in sinks)
                        {
                            if (sink.Kind != "operand") { used |= sink.Kind == "logic"; destinations.Add(new JObject { ["text"] = sink.Text, ["class"] = sink.Kind }); continue; }
                            var row = DataClass(sink.Operand, block, context);
                            string kind = row.Value<string>("class");
                            if (kind == "local")
                            {
                                var readElsewhere = block.Usages.Where(u => !ReferenceEquals(u, sink.Operand) && u.Access != "write" && u.Components.Length >= sink.Operand.Components.Length
                                    && u.Components.Take(sink.Operand.Components.Length).SequenceEqual(sink.Operand.Components, StringComparer.Ordinal) && u.Scope == sink.Operand.Scope).Select(u => u.Network).Distinct().ToArray();
                                row["readInNetworks"] = new JArray(readElsewhere);
                                used |= readElsewhere.Length > 0;
                            }
                            // A global operand or the block's own output passes the value on; an input parameter written inside the block does not.
                            else if (kind != "blockInput") reported = true;
                            else used = true;
                            destinations.Add(row);
                        }
                        status = reported ? "reported" : used ? "usedInBlock" : "unreported";
                    }
                    rows.Add(new JObject
                    {
                        ["block"] = block.Name, ["network"] = instruction.Network, ["instruction"] = instruction.Name, ["instance"] = instruction.Instance, ["pin"] = pin,
                        ["status"] = status, ["destinations"] = destinations,
                        ["message"] = status == "unreported" ? instruction.Name + " " + (instruction.Instance ?? "") + " output " + pin + " in " + block.Name + " network " + instruction.Network +
                            (destinations.Count == 0 ? " is connected to nothing." : " is written only to " + string.Join(", ", destinations.Select(d => d.Value<string>("text"))) + ", which nothing in the block reads.")
                            + " It is not passed on to standard data (for example a DataFromSafety DB) or the block's outputs." : null,
                    });
                }
            }
            return rows;
        }

        /// <summary>The F-I/O operands one block uses, directly or through a PLC tag, for SafetyIoRules.Check.</summary>
        internal static IEnumerable<SafetyIoRules.Operand> IoOperands(Block block, Context context)
        {
            foreach (var usage in block.Usages)
            {
                if (usage.Address != null && TagAddressRules.Io(usage.Address) != null)
                    yield return new SafetyIoRules.Operand { Block = block.Name, LogicalAddress = usage.Address, Access = usage.Access, Network = usage.Network };
                // A member of a structured tag ("Tag".member, common on PROFIsafe telegrams) is classified at the tag's start address; Member says the offset is unresolved.
                else if (usage.Scope == "GlobalVariable" && usage.Root != null && context.Tags.TryGetValue(usage.Root, out var tag) && TagAddressRules.Io(tag.Address) != null)
                    yield return new SafetyIoRules.Operand { Block = block.Name, TagName = usage.Root, LogicalAddress = tag.Address, Access = usage.Access, Network = usage.Network,
                        Member = usage.Components.Length > 1 ? string.Join(".", usage.Components.Skip(1)) : null };
            }
        }

        /// <summary>Global operands of the block that resolve to no PLC tag, block or F-I/O DB: they may address I/O the review cannot see,
        /// so unused F-I/O is not reported while any exists.</summary>
        internal static IEnumerable<string> UnresolvedGlobals(Block block, Context context) => block.Usages
            .Where(usage => usage.Scope == "GlobalVariable" && usage.Root != null && usage.Address == null && !context.Tags.ContainsKey(usage.Root)
                && !context.Blocks.ContainsKey(usage.Root) && !context.FIoDbNames.Contains(usage.Root))
            .Select(usage => block.Name + ": " + usage.Text).Distinct(StringComparer.Ordinal);

        /// <summary>One reviewed F-block for Review: identity, its exported document (null when unread) and its rendered networks.</summary>
        internal sealed class ReviewedBlock
        {
            internal string Name, Path, Language, Usage, Unread;
            internal XDocument Document;
            internal JArray Networks;
        }

        /// <summary>The review record of one safety program.</summary>
        internal static JObject Review(string plcPath, JArray runtimeGroups, JArray signatures, IReadOnlyList<ReviewedBlock> blocks, Context context,
            JObject fBlockUsage, JArray channelParameters, string observedAtUtc, JArray profisafeAddresses = null)
        {
            var analyses = new List<(ReviewedBlock Reviewed, Block Analysis)>();
            foreach (var reviewed in blocks.Where(b => b.Unread == null && b.Document != null)) analyses.Add((reviewed, Analyze(reviewed.Document)));
            var unread = blocks.Where(b => b.Unread != null || b.Document == null).Select(b => new JObject { ["name"] = b.Name, ["path"] = b.Path, ["language"] = b.Language, ["reason"] = b.Unread ?? "not exported" }).ToArray();
            var unresolved = analyses.SelectMany(a => UnresolvedGlobals(a.Analysis, context)).ToArray();
            var check = SafetyIoRules.Check(analyses.SelectMany(a => IoOperands(a.Analysis, context)), context.Ranges, unread.Select(u => u.Value<string>("name")).ToArray(), unresolved);
            var byAddress = ((JArray)check["operands"]).OfType<JObject>().ToArray();
            var blockRows = new JArray();
            var acknowledgments = new JArray();
            var diagnostics = new JArray();
            foreach (var (reviewed, analysis) in analyses)
            {
                var io = byAddress.Where(row => (row["blocks"] as JArray)?.Any(b => (string)b == analysis.Name) == true).Select(row => new JObject
                {
                    ["tagName"] = row["tagName"], ["logicalAddress"] = row["logicalAddress"],
                    ["access"] = AccessIn(row, analysis.Name), ["verdict"] = row["verdict"], ["severity"] = row["severity"], ["message"] = row["message"],
                });
                foreach (var ack in Acknowledgments(analysis, context)) acknowledgments.Add(ack);
                foreach (var diagnostic in DiagnosticRows(analysis, context)) diagnostics.Add(diagnostic);
                blockRows.Add(new JObject
                {
                    ["name"] = reviewed.Name, ["path"] = reviewed.Path, ["language"] = reviewed.Language ?? analysis.Language, ["usage"] = reviewed.Usage,
                    ["networkCount"] = analysis.Networks, ["unanalyzedNetworks"] = new JArray(analysis.Unanalyzed),
                    ["fIoOperands"] = new JArray(io),
                    ["calls"] = new JArray(analysis.Instructions.Select(i => new JObject { ["network"] = i.Network, ["kind"] = i.Kind, ["name"] = i.Name, ["instance"] = i.Instance })),
                    ["networks"] = reviewed.Networks ?? new JArray(),
                });
            }
            var drives = DriveTelegrams(context.Ranges, byAddress);
            var unusedBlocks = fBlockUsage?["unusedUserFBlocks"] as JArray ?? new JArray();
            var channels = ChannelReview(channelParameters ?? new JArray(), context.Ranges, byAddress, unread.Length == 0 && unresolved.Length == 0);
            var addresses = DestinationCheck(profisafeAddresses ?? new JArray());
            var findings = new JArray();
            foreach (var duplicate in (addresses["duplicates"] as JArray ?? new JArray()).OfType<JObject>())
                findings.Add(new JObject { ["severity"] = SafetyIoRules.SeverityCritical, ["code"] = "ProfisafeAddressDuplicate", ["address"] = duplicate["address"],
                    ["message"] = "The PROFIsafe destination address " + duplicate["address"] + " is used by " + string.Join(", ", duplicate["paths"].Values<string>()) + "; every F-module and PROFIsafe drive needs its own." });
            foreach (var path in (addresses["unreadable"] as JArray ?? new JArray()).Values<string>())
                findings.Add(new JObject { ["severity"] = SafetyIoRules.SeverityWarning, ["code"] = "ProfisafeAddressUnread", ["path"] = path,
                    ["message"] = "The PROFIsafe destination address of " + path + " could not be read; its uniqueness is not checked." });
            foreach (var module in channels.OfType<JObject>())
                foreach (var channel in (module["unusedActiveChannels"] as JArray ?? new JArray()).OfType<JObject>())
                    findings.Add(new JObject { ["severity"] = SafetyIoRules.SeverityWarning, ["code"] = "UnusedActiveFChannel", ["modulePath"] = module["modulePath"], ["channel"] = channel["number"],
                        ["message"] = "Channel " + channel["number"] + " of the F-module " + (module.Value<string>("moduleName") ?? module.Value<string>("modulePath")) + " is activated, and no safety-program operand uses its derived address " + channel["derivedAddress"] + "." });
            foreach (var row in byAddress.Where(r => r.Value<string>("severity") != SafetyIoRules.SeverityOk))
                findings.Add(new JObject { ["severity"] = row["severity"], ["code"] = "FIoOperand." + row.Value<string>("verdict"), ["tagName"] = row["tagName"],
                    ["logicalAddress"] = row["logicalAddress"], ["blocks"] = row["blocks"]?.DeepClone(), ["message"] = row["message"] });
            foreach (var row in unread)
                findings.Add(new JObject { ["severity"] = SafetyIoRules.SeverityWarning, ["code"] = "FBlockNotRead", ["block"] = row["name"],
                    ["message"] = "The user F-block " + row.Value<string>("name") + " could not be read (" + row.Value<string>("reason") + "); its operands, acknowledgments and outputs are not in this review." });
            foreach (var row in diagnostics.OfType<JObject>().Where(r => r.Value<string>("status") == "unreported"))
                findings.Add(new JObject { ["severity"] = SafetyIoRules.SeverityWarning, ["code"] = "UnreportedOutput", ["block"] = row["block"], ["network"] = row["network"], ["message"] = row["message"] });
            foreach (var row in acknowledgments.OfType<JObject>().Where(r => r.Value<string>("origin") == "standardIo" || r.Value<string>("origin") == "ioUnverified" || r.Value<string>("origin") == "standardData" || r.Value<string>("origin") == "unconnected"))
                findings.Add(new JObject { ["severity"] = row.Value<string>("origin") == "standardIo" ? SafetyIoRules.SeverityCritical : row.Value<string>("origin") == "ioUnverified" ? SafetyIoRules.SeverityWarning : "info", ["code"] = "Acknowledgment." + row.Value<string>("origin"),
                    ["block"] = row["block"], ["network"] = row["network"],
                    ["message"] = row.Value<string>("instruction") + " " + (row.Value<string>("instance") ?? "") + " " + row.Value<string>("pin") + " in " + row.Value<string>("block") + " network " + row.Value<string>("network") +
                        (row.Value<string>("origin") == "unconnected" ? " is not connected." : " comes from " + string.Join(", ", row["sources"].Select(s => s.Value<string>("text") + " (" + s.Value<string>("class") + ")")) + ".") });
            foreach (var name in unusedBlocks)
                findings.Add(new JObject { ["severity"] = "info", ["code"] = "UnusedFBlock", ["block"] = name, ["message"] = "The user F-block " + (string)name + " is not reached from a runtime group's main safety block (native cross-references of the last compile)." });
            foreach (var module in (check["unusedFIo"] as JArray ?? new JArray()).OfType<JObject>())
                findings.Add(new JObject { ["severity"] = "info", ["code"] = "UnusedFIo", ["modulePath"] = module["modulePath"], ["message"] = (module.Value<string>("moduleName") ?? module.Value<string>("modulePath")) + ": " + module.Value<string>("note") });
            int Rank(string severity) => severity == SafetyIoRules.SeverityCritical ? 0 : severity == SafetyIoRules.SeverityWarning ? 1 : 2;
            var ordered = new JArray(findings.OfType<JObject>().OrderBy(f => Rank(f.Value<string>("severity"))));
            return new JObject
            {
                ["schema"] = Schema, ["plcPath"] = plcPath, ["observedAtUtc"] = observedAtUtc,
                ["runtimeGroups"] = runtimeGroups ?? new JArray(), ["signatures"] = signatures ?? new JArray(),
                ["counts"] = new JObject
                {
                    ["userFBlocks"] = blocks.Count, ["readBlocks"] = analyses.Count, ["unreadBlocks"] = unread.Length,
                    ["critical"] = ordered.Count(f => f.Value<string>("severity") == SafetyIoRules.SeverityCritical),
                    ["warnings"] = ordered.Count(f => f.Value<string>("severity") == SafetyIoRules.SeverityWarning),
                    ["info"] = ordered.Count(f => f.Value<string>("severity") == "info"),
                },
                ["findings"] = ordered,
                ["fBlocks"] = blockRows, ["unreadBlocks"] = new JArray(unread),
                ["fIoCheck"] = check,
                ["acknowledgments"] = acknowledgments,
                ["diagnosticOutputs"] = diagnostics,
                ["driveTelegrams"] = drives,
                ["unusedFBlocks"] = unusedBlocks.DeepClone(), ["fBlockUsage"] = fBlockUsage?.DeepClone(),
                ["fChannelParameters"] = channelParameters ?? new JArray(), ["fChannels"] = channels, ["profisafeAddresses"] = addresses,
                ["acceptanceRequired"] = true, ["acceptance"] = SafetyEditRules.AcceptanceStatement,
                ["scope"] = "Offline review of the user F-blocks (F-LAD/F-FBD FlgNet networks of their exports), the PLC tags and the configured hardware address ranges. " +
                    "Acknowledgment sources and diagnostic outputs are followed inside one block only: a block input or output is named, not traced to the caller. " +
                    "Usage of F-blocks rests on the native cross-references of the last compile. A reading aid; it does not validate, accept or approve the safety program.",
            };
        }

        private static string AccessIn(JObject row, string block)
        {
            var accesses = (row["uses"] as JArray ?? new JArray()).Where(u => (string)u["block"] == block).Select(u => (string)u["access"]).Distinct(StringComparer.Ordinal).ToArray();
            return accesses.Length == 1 ? accesses[0] : accesses.Contains("unknown") ? "unknown" : "readWrite";
        }

        /// <summary>Each drive's PROFIsafe telegram with the safety-program operands on it.</summary>
        internal static JArray DriveTelegrams(IEnumerable<SafetyIoRules.Range> ranges, IEnumerable<JObject> operandRows)
        {
            var rows = operandRows.ToArray();
            var result = new JArray();
            foreach (var drive in ranges.Where(r => r.Kind == SafetyIoRules.KindFDriveTelegram).GroupBy(r => r.ModulePath ?? r.Path, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var first = drive.First();
                var operands = rows.Where(row => (row["hardware"] as JArray ?? new JArray()).Any(hit => (hit.Value<string>("modulePath") ?? hit.Value<string>("path")) == drive.Key))
                    .Select(row => new JObject { ["tagName"] = row["tagName"], ["logicalAddress"] = row["logicalAddress"], ["access"] = row["access"], ["verdict"] = row["verdict"], ["blocks"] = row["blocks"]?.DeepClone() });
                result.Add(new JObject
                {
                    ["drivePath"] = drive.Key, ["driveName"] = first.ModuleName, ["driveObject"] = first.DriveObject, ["telegramNumber"] = first.TelegramNumber,
                    ["ranges"] = new JArray(drive.Select(r => new JObject { ["ioType"] = r.IoType, ["range"] = SafetyIoRules.RangeText(r), ["userDataBytes"] = r.UserDataBytes })),
                    ["operands"] = new JArray(operands),
                });
            }
            return result;
        }

        private static bool? Activated(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type == JTokenType.Boolean) return value.Value<bool>();
            if (value.Type == JTokenType.Integer) return value.Value<long>() != 0;
            string text = value.Type == JTokenType.String ? value.Value<string>() : null;
            return text == "Active" || text == "Activated" || text == "True" ? true : text == "Deactivated" || text == "Inactive" || text == "False" ? false : (bool?)null;
        }

        /// <summary>The sensor evaluation of a channel: 1oo1, 1oo2 or the value as TIA gives it. The enum names (Value1oo1Evaluation,
        /// Value1oo2Evaluation...) map by name; a numeric value maps 0 to 1oo1 and 1 to 1oo2, as read natively on an ET 200SP F-DI 8x24VDC HF
        /// on 1 December 2026 (paired channels 1, single channels 0).</summary>
        internal static string Evaluation(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type == JTokenType.Integer) return value.Value<long>() == 0 ? "1oo1" : value.Value<long>() == 1 ? "1oo2" : value.ToString();
            string text = value.ToString();
            return text.IndexOf("1oo2", StringComparison.Ordinal) >= 0 ? "1oo2" : text.IndexOf("1oo1", StringComparison.Ordinal) >= 0 ? "1oo1" : text;
        }

        /// <summary>The channel view of each F-module from its failsafe channel parameters (ChannelParameters rows): activated and
        /// deactivated channels, 1oo1 channels, 1oo2 pairs, discrepancy and sensor supply per channel, the bit each digital channel has in
        /// the module's user data (derived: channel n is bit n of the user data in its direction) and whether a safety-program operand
        /// uses it. 1oo2 channels pair n with n + half the channel count of that direction (the ET 200SP F-DI layout); the pairing is
        /// derived, not read. Unused activated channels are listed only when the operand list is complete.</summary>
        internal static JArray ChannelReview(JArray channelParameters, IEnumerable<SafetyIoRules.Range> ranges, IEnumerable<JObject> operandRows, bool operandsComplete)
        {
            var rangeList = ranges.ToList();
            var rows = operandRows.ToList();
            var result = new JArray();
            foreach (var module in channelParameters.OfType<JObject>())
            {
                string modulePath = module.Value<string>("modulePath");
                var channels = (module["channels"] as JArray ?? new JArray()).OfType<JObject>().Where(c => c["ioType"]?.Type == JTokenType.String).ToList();
                if (channels.Count == 0) continue;
                var view = new JArray();
                var pairs = new JArray();
                var unused = new JArray();
                var unusedFixed = new JArray();
                foreach (var direction in channels.GroupBy(c => c.Value<string>("ioType"), StringComparer.Ordinal))
                {
                    var list = direction.OrderBy(c => c.Value<int>("number")).ToList();
                    int half = (list.Max(c => c.Value<int>("number")) + 1) / 2;
                    var range = rangeList.FirstOrDefault(r => r.ModulePath == modulePath && r.IoType == direction.Key && r.Kind == SafetyIoRules.KindFModule);
                    var evaluations = list.ToDictionary(c => c.Value<int>("number"), c => Evaluation(Attribute(c, "Failsafe_SensorEvaluation")));
                    foreach (var channel in list)
                    {
                        int number = channel.Value<int>("number");
                        bool? active = Activated(Attribute(channel, "Failsafe_Activated"));
                        bool activationFixed = Attribute(channel, "Failsafe_Activated@access")?.ToString() == "Read";
                        string evaluation = evaluations[number];
                        int? partner = evaluation == "1oo2" ? (number < half ? number + half : number - half) : (int?)null;
                        if (partner != null && (!evaluations.TryGetValue(partner.Value, out var other) || other != "1oo2")) partner = null;
                        string address = null; bool? used = null;
                        bool digital = string.Equals(channel.Value<string>("type"), "Digital", StringComparison.OrdinalIgnoreCase);
                        if (digital && range?.UserDataBytes != null && number < range.UserDataBytes.Value * 8)
                        {
                            int bit = range.StartByte * 8 + number;
                            address = "%" + (direction.Key == "Input" ? "I" : "Q") + bit / 8 + "." + bit % 8;
                            // In a 1oo2 pair the process value is the lower channel's bit; the upper channel is used when its partner is.
                            int valueBit = partner != null && partner.Value < number ? range.StartByte * 8 + partner.Value : bit;
                            used = rows.Any(row => row.Value<string>("ioType") == direction.Key && row.Value<int>("startBit") <= valueBit && valueBit < row.Value<int>("startBit") + row.Value<int>("lengthBits"));
                        }
                        var item = new JObject
                        {
                            ["number"] = number, ["ioType"] = direction.Key, ["type"] = channel["type"], ["activated"] = active, ["activationFixed"] = activationFixed,
                            ["evaluation"] = evaluation, ["pairedWith"] = partner,
                            ["discrepancyTime"] = Attribute(channel, "Failsafe_DiscrepancyTime")?.DeepClone(), ["discrepancyBehavior"] = Attribute(channel, "Failsafe_DiscrepancyBehavior")?.DeepClone(),
                            ["sensorSupply"] = Attribute(channel, "Failsafe_SensorSupply")?.DeepClone(), ["derivedAddress"] = address, ["usedBySafetyProgram"] = used,
                        };
                        view.Add(item);
                        if (partner != null && number < partner.Value) pairs.Add(new JArray(number, partner.Value));
                        // A channel the module always activates cannot be switched off, so it is listed for information, not as a finding.
                        if (operandsComplete && active == true && used == false)
                            (activationFixed ? unusedFixed : unused).Add(new JObject { ["number"] = number, ["ioType"] = direction.Key, ["derivedAddress"] = address });
                    }
                }
                result.Add(new JObject
                {
                    ["modulePath"] = modulePath, ["moduleName"] = module["moduleName"], ["channels"] = view, ["pairs1oo2"] = pairs,
                    ["channels1oo1"] = new JArray(view.OfType<JObject>().Where(c => c.Value<string>("evaluation") == "1oo1").Select(c => c["number"])),
                    ["deactivated"] = new JArray(view.OfType<JObject>().Where(c => c.Value<bool?>("activated") == false).Select(c => c["number"])),
                    ["unusedActiveChannels"] = unused,
                    ["unusedAlwaysActiveChannels"] = unusedFixed,
                    ["basis"] = "Channel bits and 1oo2 pairs are derived (channel n is bit n of the user data; pairs n and n + half the channels), not read from TIA.",
                });
            }
            return result;
        }

        private static JToken Attribute(JObject channel, string name) => channel["channelAttributes"]?[name] ?? channel["moduleAttributes"]?[name + "_" + channel.Value<int>("number")];

        /// <summary>Uniqueness of the PROFIsafe destination addresses (Failsafe_FDestinationAddress of each F-module, p9610 of each drive
        /// with a PROFIsafe telegram). rows: { path, kind, address }; an address that is not an integer is unreadable.</summary>
        internal static JObject DestinationCheck(JArray rows)
        {
            var list = rows.OfType<JObject>().ToList();
            var readable = list.Where(r => r["address"]?.Type == JTokenType.Integer).ToList();
            var duplicates = readable.GroupBy(r => r.Value<long>("address")).Where(g => g.Count() > 1).OrderBy(g => g.Key)
                .Select(g => new JObject { ["address"] = g.Key, ["paths"] = new JArray(g.Select(r => r.Value<string>("path"))) });
            return new JObject
            {
                ["rows"] = new JArray(list.Select(r => r.DeepClone())), ["duplicates"] = new JArray(duplicates),
                ["unreadable"] = new JArray(list.Where(r => r["address"]?.Type != JTokenType.Integer).Select(r => r["path"])),
                ["scope"] = "F-modules on the PLC's address ranges and drives with a PROFIsafe telegram; Failsafe_FDestinationAddress and p9610 must each be unique.",
            };
        }

        private static readonly Regex ChannelSuffix = new Regex(@"^(?<name>Failsafe_.+?)_(?<channel>\d{1,3})$", RegexOptions.CultureInvariant);

        /// <summary>The failsafe channel parameters of one F-module, per channel number: the Failsafe_* attributes each Channel object
        /// declares, and module attributes with a channel suffix (Failsafe_ShortCircuitTest_3). Channel pairs of a 1oo2 evaluation are not
        /// inferred; the attributes stay as TIA names them. moduleAttributes and each channel's attributes hold only Failsafe_* names.</summary>
        internal static JObject ChannelParameters(string modulePath, string moduleName, JObject moduleAttributes, IEnumerable<(int Number, string IoType, string Type, string Path, JObject Attributes)> channels)
        {
            var perChannel = new SortedDictionary<int, JObject>();
            JObject Row(int number)
            {
                if (!perChannel.TryGetValue(number, out var row)) perChannel[number] = row = new JObject { ["number"] = number, ["channelAttributes"] = new JObject(), ["moduleAttributes"] = new JObject() };
                return row;
            }
            foreach (var channel in channels ?? Enumerable.Empty<(int, string, string, string, JObject)>())
            {
                var row = Row(channel.Number);
                row["ioType"] = channel.IoType; row["type"] = channel.Type; row["path"] = channel.Path;
                foreach (var property in (channel.Attributes ?? new JObject()).Properties()) ((JObject)row["channelAttributes"])[property.Name] = property.Value.DeepClone();
            }
            var module = new JObject();
            foreach (var property in (moduleAttributes ?? new JObject()).Properties())
            {
                var match = ChannelSuffix.Match(property.Name);
                if (match.Success) ((JObject)Row(int.Parse(match.Groups["channel"].Value, CultureInfo.InvariantCulture))["moduleAttributes"])[property.Name] = property.Value.DeepClone();
                else module[property.Name] = property.Value.DeepClone();
            }
            return new JObject
            {
                ["modulePath"] = modulePath, ["moduleName"] = moduleName, ["moduleAttributes"] = module, ["channels"] = new JArray(perChannel.Values),
                ["evaluationAttributesFound"] = new JArray(perChannel.Values.SelectMany(r => ((JObject)r["channelAttributes"]).Properties().Concat(((JObject)r["moduleAttributes"]).Properties()))
                    .Concat(module.Properties()).Select(p => ChannelSuffix.Match(p.Name) is var m && m.Success ? m.Groups["name"].Value : p.Name)
                    .Where(name => name.IndexOf("SensorEvaluation", StringComparison.Ordinal) >= 0 || name.IndexOf("Discrepancy", StringComparison.Ordinal) >= 0
                        || name.IndexOf("ShortCircuitTest", StringComparison.Ordinal) >= 0 || name == "Failsafe_Activated")
                    .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)),
            };
        }

        /// <summary>The review as plain text for a person, next to the JSON record.</summary>
        internal static string Text(JObject review)
        {
            var text = new StringBuilder();
            text.AppendLine("Safety program review of " + review.Value<string>("plcPath") + " (" + review.Value<string>("observedAtUtc") + ")");
            text.AppendLine();
            text.AppendLine("Safety signatures (offline):");
            foreach (var row in (review["signatures"] as JArray ?? new JArray()).OfType<JObject>()) text.AppendLine("  " + row.Value<string>("type") + ": " + row["value"]?.ToString(Newtonsoft.Json.Formatting.None).Trim('"'));
            text.AppendLine("Runtime groups:");
            foreach (var row in (review["runtimeGroups"] as JArray ?? new JArray()).OfType<JObject>())
                text.AppendLine("  " + row.Value<string>("name") + ": main safety block " + row.Value<string>("mainSafetyBlockName") + " (" + row.Value<string>("mainSafetyBlockInstanceDbName") + "), F-OB " + row.Value<string>("fObName"));
            text.AppendLine();
            text.AppendLine("Findings:");
            var findings = (review["findings"] as JArray ?? new JArray()).OfType<JObject>().ToArray();
            if (findings.Length == 0) text.AppendLine("  none");
            foreach (var finding in findings) text.AppendLine("  [" + finding.Value<string>("severity").ToUpperInvariant() + "] " + finding.Value<string>("code") + ": " + finding.Value<string>("message"));
            text.AppendLine();
            text.AppendLine("F-I/O operands:");
            foreach (var row in (review["fIoCheck"]?["operands"] as JArray ?? new JArray()).OfType<JObject>())
                text.AppendLine("  " + (row.Value<string>("tagName") ?? "(absolute)") + " " + row.Value<string>("logicalAddress") + " " + row.Value<string>("access") + ": " + row.Value<string>("verdict") + " - " + row.Value<string>("message"));
            text.AppendLine();
            text.AppendLine("Acknowledgments:");
            foreach (var row in (review["acknowledgments"] as JArray ?? new JArray()).OfType<JObject>())
                text.AppendLine("  " + row.Value<string>("block") + " network " + row.Value<string>("network") + " " + row.Value<string>("instruction") + " " + row.Value<string>("pin") + " <- " +
                    string.Join(", ", row["sources"].Select(s => s.Value<string>("text") + " (" + s.Value<string>("class") + ")")) + " [" + row.Value<string>("origin") + "]");
            text.AppendLine();
            foreach (var block in (review["fBlocks"] as JArray ?? new JArray()).OfType<JObject>())
            {
                text.AppendLine("F-block " + block.Value<string>("name") + " (" + block.Value<string>("language") + ", " + (block.Value<string>("usage") ?? "usage not read") + ")");
                foreach (var network in (block["networks"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    text.AppendLine("  Network " + network.Value<string>("number") + (string.IsNullOrWhiteSpace(network.Value<string>("title")) ? "" : ": " + network.Value<string>("title")));
                    foreach (var line in (network.Value<string>("text") ?? "").Split('\n')) text.AppendLine("    " + line.TrimEnd('\r'));
                }
                text.AppendLine();
            }
            text.AppendLine("ACCEPTANCE: " + review.Value<string>("acceptance"));
            return text.ToString();
        }

        /// <summary>The inline part of a safety_review result: counts, the first findings and the drive telegrams; the full record is the artifact.</summary>
        internal static JObject Summary(JObject review, int maxFindings)
        {
            var findings = (review["findings"] as JArray ?? new JArray()).OfType<JObject>().ToArray();
            return new JObject
            {
                ["schema"] = review["schema"], ["counts"] = review["counts"]?.DeepClone(),
                ["findings"] = new JArray(findings.Take(maxFindings).Select(f => f.DeepClone())), ["findingsTruncated"] = findings.Length > maxFindings,
                ["fIoCounts"] = review["fIoCheck"]?["counts"]?.DeepClone(),
                ["fBlocks"] = new JArray((review["fBlocks"] as JArray ?? new JArray()).OfType<JObject>().Select(b => new JObject { ["name"] = b["name"], ["usage"] = b["usage"], ["networkCount"] = b["networkCount"],
                    ["fIoOperands"] = (b["fIoOperands"] as JArray)?.Count ?? 0 })),
                ["driveTelegrams"] = new JArray((review["driveTelegrams"] as JArray ?? new JArray()).OfType<JObject>().Select(d => new JObject { ["drivePath"] = d["drivePath"], ["telegramNumber"] = d["telegramNumber"], ["operands"] = (d["operands"] as JArray)?.Count ?? 0 })),
                ["signatures"] = review["signatures"]?.DeepClone(), ["runtimeGroups"] = review["runtimeGroups"]?.DeepClone(),
                ["acceptanceRequired"] = true, ["acceptance"] = review["acceptance"],
            };
        }
    }
}
