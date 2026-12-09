#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of the drive_parameter_connect change kind (BICO write and reconnect). No Startdrive types: the worker
    /// resolves the drive objects and parameters and passes names, numbers and value objects in the drive_observe shape.
    /// </summary>
    internal static class DriveBicoRules
    {
        internal const int MaxItems = 64;
        internal const string Connect = "connect", Constant = "constant", Disconnect = "disconnect";

        private static readonly Regex NamePattern = new Regex(@"^([prc])(\d{1,5})(?:\[(\d{1,5})\])?(?:\.(\d{1,2}))?$", RegexOptions.CultureInvariant);

        /// <summary>One parameter name of the BICO grammar pXXXX[i][.b]: the parameter name without the bit (as
        /// DriveObject.Parameters names it), its kind, number, array index and bit. A third-generation drive (G220) names
        /// its command data set parameters cXXXX (c1055[0]) where a G120 names them pXXXX; both are adjustable.</summary>
        internal sealed class ParameterName
        {
            internal string Text, Parameter, Kind;
            internal int Number;
            internal int? Index, Bit;
        }

        /// <summary>A drive object handle and parameter name, as the payload names a target or an interconnection source.</summary>
        internal sealed class Endpoint
        {
            internal JObject Handle;
            internal ParameterName Name;
            internal string Key => DriveMotorDataRules.HandleKey(Handle) + "/" + Name.Text;
        }

        /// <summary>One payload row: the target, and either a source parameter, a constant or a disconnect.</summary>
        internal sealed class Row
        {
            internal int Index;
            internal string Label, Kind;
            internal Endpoint Target, Source;
            internal double Constant;
        }

        /// <summary>Parses the grammar pXXXX[i][.b]. A target must be an adjustable p-parameter; a source may be a p or an r parameter.</summary>
        internal static ParameterName Name(JToken token, string label, bool target)
        {
            string text = token?.Type == JTokenType.String ? (string)token : null;
            var match = NamePattern.Match(text ?? "");
            if (!match.Success)
                throw new BridgeException("InvalidRequest", label + ".name must be a drive parameter name of the form pXXXX, pXXXX[i] or pXXXX[i].b (cXXXX for a command data set parameter of a G220, rXXXX for a source), exactly as drive_observe reports it.");
            int bit = match.Groups[4].Success ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) : -1;
            if (bit > 31) throw new BridgeException("InvalidRequest", label + ".name selects bit " + bit + "; bits are 0..31.");
            var name = new ParameterName
            {
                Text = text, Kind = match.Groups[1].Value, Number = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                Index = match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : (int?)null,
                Bit = bit < 0 ? (int?)null : bit,
            };
            name.Parameter = match.Groups[4].Success ? text.Substring(0, text.LastIndexOf('.')) : text;
            if (target && name.Kind == "r")
                throw new BridgeException("ReadOnlyParameter", label + ".name " + text + " is a display (r) parameter; only an adjustable p- or c-parameter (a BICO sink) can be connected.");
            return name;
        }

        private static Endpoint Point(JToken token, string label, bool target)
        {
            var point = token as JObject ?? throw new BridgeException("InvalidRequest", label + " must be an object with hardwarePath, driveObjectNumber or driveObjectIndex, and name.");
            if (point["hardwarePath"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace(point.Value<string>("hardwarePath")) || point.Value<string>("hardwarePath").Length > 4096)
                throw new BridgeException("InvalidRequest", label + ".hardwarePath must be the exact hardware path drive_observe reports.");
            string handle = DriveObjectRules.Handle(point);
            if (point.Count != 3 || point["name"] == null)
                throw new BridgeException("InvalidRequest", label + " names exactly hardwarePath, one drive object handle and name.");
            return new Endpoint { Handle = new JObject { ["hardwarePath"] = point["hardwarePath"].DeepClone(), [handle] = point[handle].DeepClone() }, Name = Name(point["name"], label, target) };
        }

        /// <summary>The rows of a drive_parameter_connect payload: { target, source } or { items: [{ target, source }, ...] }
        /// (1..64 rows). No target may appear twice, and no row may connect a parameter to itself.</summary>
        internal static List<Row> Rows(JObject payload)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "drive_parameter_connect needs a payload.");
            JToken[] tokens; bool batch = payload["items"] != null;
            if (batch)
            {
                if (payload.Count != 1) throw new BridgeException("InvalidRequest", "A drive_parameter_connect payload with items carries only items; move every other field into the items.");
                var items = payload["items"] as JArray;
                if (items == null || items.Count == 0 || items.Count > MaxItems) throw new BridgeException("InvalidRequest", "items must list 1.." + MaxItems + " rows, each with target and source.");
                tokens = items.ToArray();
            }
            else tokens = new JToken[] { payload };
            var rows = new List<Row>(); var targets = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < tokens.Length; i++)
            {
                string label = batch ? "items[" + i + "]" : "payload";
                var item = tokens[i] as JObject;
                if (item == null || item.Count != 2 || item["target"] == null || item["source"] == null)
                    throw new BridgeException("InvalidRequest", label + " needs exactly target and source.");
                var row = new Row { Index = i, Label = label, Target = Point(item["target"], label + ".target", true) };
                var source = item["source"] as JObject ?? throw new BridgeException("InvalidRequest", label + ".source must be an object: a source parameter, { constant } or { disconnect: true }.");
                if (source["constant"] != null)
                {
                    var constant = source["constant"];
                    if (source.Count != 1 || (constant.Type != JTokenType.Integer && constant.Type != JTokenType.Float))
                        throw new BridgeException("InvalidRequest", label + ".source { constant } takes exactly one JSON number (0 or 1 for a binector input).");
                    double value = constant.Value<double>();
                    if (double.IsNaN(value) || double.IsInfinity(value)) throw new BridgeException("InvalidRequest", label + ".source.constant must be a finite number.");
                    row.Kind = Constant; row.Constant = value;
                }
                else if (source["disconnect"] != null)
                {
                    if (source.Count != 1 || source["disconnect"].Type != JTokenType.Boolean || !source.Value<bool>("disconnect"))
                        throw new BridgeException("InvalidRequest", label + ".source { disconnect } takes exactly disconnect: true.");
                    row.Kind = Disconnect;
                }
                else
                {
                    row.Kind = Connect; row.Source = Point(source, label + ".source", false);
                    if (row.Source.Key == row.Target.Key) throw new BridgeException("InvalidRequest", label + " connects " + row.Target.Name.Text + " to itself.");
                }
                // Protected and safety numbers refuse by number before anything is resolved, wherever Startdrive lists them.
                RequireNotProtected(row, row.Target.Name.Number, row.Source?.Name.Number, null);
                if (targets.TryGetValue(row.Target.Key, out int first))
                    throw new BridgeException("InvalidRequest", "items[" + first + "] and " + label + " both write " + row.Target.Name.Text + " on one drive object; one row per target.");
                targets.Add(row.Target.Key, i);
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>Safety Integrated and the other protected numbers of drive_parameter_set: neither a target nor a source nor the
        /// source a target is connected to now (a safety interconnection) may be touched by this kind.</summary>
        internal static void RequireNotProtected(Row row, int targetNumber, int? sourceNumber, int? currentSourceNumber)
        {
            if (DriveWriteRules.Protected(targetNumber))
                throw new BridgeException("SafetyBoundary", row.Label + ": " + row.Target.Name.Text + " is a Safety Integrated, commissioning, reset, save, identification or telegram selection parameter; it needs a dedicated workflow. Nothing was written." + DriveWriteRules.DedicatedRoute(targetNumber));
            if (sourceNumber != null && DriveWriteRules.Protected(sourceNumber.Value))
                throw new BridgeException("SafetyBoundary", row.Label + ": the source " + row.Source.Name.Text + " is a protected (Safety Integrated or commissioning) parameter; safety interconnections stay in the safety workflow. Nothing was written.");
            if (currentSourceNumber != null && DriveWriteRules.Protected(currentSourceNumber.Value))
                throw new BridgeException("SafetyBoundary", row.Label + ": " + row.Target.Name.Text + " is connected to the protected parameter r/p" + currentSourceNumber.Value.ToString(CultureInfo.InvariantCulture)
                    + " now; safety interconnections stay in the safety workflow. Nothing was written.");
        }

        /// <summary>The identity of one parameter: hardware path and driveId of its drive object and the parameter's name, number,
        /// array index and bit. Readback compares these fields, never a display text.</summary>
        internal static JObject Identity(string hardwarePath, string driveId, string name, int number, int arrayIndex, int? bit)
            => new JObject { ["hardwarePath"] = DriveObjectRules.Text(hardwarePath), ["driveId"] = DriveObjectRules.Text(driveId), ["name"] = DriveObjectRules.Text(name), ["number"] = number, ["arrayIndex"] = arrayIndex, ["bit"] = bit };

        /// <summary>True when two identities name the same parameter of the same drive object (all six fields equal, none unresolved).</summary>
        internal static bool SameIdentity(JObject expected, JObject actual)
        {
            if (expected == null || actual == null) return false;
            foreach (string field in new[] { "hardwarePath", "driveId", "name", "number", "arrayIndex" })
                if (expected[field] == null || expected[field].Type == JTokenType.Null || (expected[field] as JValue)?.Value == null || !JToken.DeepEquals(expected[field], actual[field])) return false;
            return JToken.DeepEquals(expected["bit"] ?? JValue.CreateNull(), actual["bit"] ?? JValue.CreateNull());
        }

        /// <summary>A value object of this kind: kind reference with the source identity, scalar (type and text) or unavailable.</summary>
        internal static JObject ReferenceValue(JObject identity, string reason = null)
            => new JObject { ["kind"] = "reference", ["source"] = identity, ["reason"] = DriveObjectRules.Text(reason) };

        /// <summary>True when a scalar value object holds the number (CLR type ignored; booleans read as 0 and 1).</summary>
        internal static bool ScalarEquals(JObject value, double number)
        {
            if (value?.Value<string>("kind") != "scalar") return false;
            string text = value.Value<string>("text");
            if (text == "True" || text == "False") return (text == "True" ? 1.0 : 0.0) == number;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && parsed == number;
        }

        /// <summary>
        /// What one row does to the current value: "write", or "unchanged" when the target already holds the planned source or
        /// constant. A disconnect of a target that holds no interconnection refuses (there is nothing to remove), and an
        /// unavailable current value refuses for every form, because the checkpoint could not restore it.
        /// </summary>
        internal static string Status(Row row, JObject current, JObject plannedSource)
        {
            string kind = current?.Value<string>("kind");
            if (kind != "scalar" && kind != "reference")
                throw new BridgeException("UnsupportedParameterValue", row.Label + ": the current value of " + row.Target.Name.Text + " is unavailable (" + current?.Value<string>("reason")
                    + "); it cannot be read back or restored, so it is not changed. Nothing was written.");
            switch (row.Kind)
            {
                case Connect: return kind == "reference" && SameIdentity(plannedSource, current["source"] as JObject) ? "unchanged" : "write";
                case Constant: return ScalarEquals(current, row.Constant) ? "unchanged" : "write";
                default:
                    if (kind != "reference")
                        throw new BridgeException("InvalidRequest", row.Label + ": " + row.Target.Name.Text + " holds no interconnection to remove (current value " + current.Value<string>("text")
                            + "); use { constant } to set a fixed value. Nothing was written.");
                    return "write";
            }
        }

        /// <summary>The value object a row must read back: the source identity for connect, the constant for constant, 0 for disconnect.</summary>
        internal static bool ReadbackMatches(Row row, JObject plannedSource, JObject actual) => row.Kind == Connect
            ? actual?.Value<string>("kind") == "reference" && SameIdentity(plannedSource, actual["source"] as JObject)
            : ScalarEquals(actual, row.Kind == Constant ? row.Constant : 0);

        /// <summary>
        /// The write access of the target's Value attribute from GetAttributeInfos(): exactly one declaration named Value is
        /// required, and it must allow reading and writing; otherwise the row refuses before any write.
        /// </summary>
        internal static void RequireWritable(Row row, IReadOnlyList<(bool Read, bool Write)> valueDeclarations)
        {
            if (valueDeclarations == null || valueDeclarations.Count != 1)
                throw new BridgeException("ParameterAccessUnknown", row.Label + ": " + row.Target.Name.Text + " declares " + (valueDeclarations?.Count ?? 0)
                    + " Value attributes in GetAttributeInfos(); exactly one is required to establish write access. Nothing was written.");
            if (!valueDeclarations[0].Write) throw new BridgeException("ReadOnlyParameter", row.Label + ": " + row.Target.Name.Text + " declares its Value read-only. Nothing was written.");
            if (!valueDeclarations[0].Read) throw new BridgeException("ParameterNotReadable", row.Label + ": " + row.Target.Name.Text + " declares its Value unreadable, so it cannot be read back. Nothing was written.");
        }
    }
}
