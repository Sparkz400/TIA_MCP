using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcp.Core.Drives.Import;

/// <summary>The optional read-only target pre-check of an import preview (through drive_observe) and the drive_parameter_set hand-off.
/// The pre-check reports what the drive object lists; it never writes and never certifies that a write will succeed.</summary>
public static partial class DriveParameterImportTarget
{
    public const int MaxHandoffRows = 200;

    /// <summary>The selected drive object as one drive_observe read of the given parameter numbers, all parameter pages joined.</summary>
    public static async Task<JsonObject> Observe(IBridgeClient bridge, string hardwarePath, string? projectName, int? driveObjectNumber, int? driveObjectIndex,
        IReadOnlyCollection<int> numbers, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(hardwarePath)) throw new BridgeException("InvalidRequest", "hardwarePath is required for a target pre-check.");
        if ((driveObjectNumber is null) == (driveObjectIndex is null)) throw new BridgeException("InvalidRequest", "A target pre-check needs exactly one of driveObjectNumber and driveObjectIndex.");
        var parameters = new JsonArray(); var sources = new JsonObject(); JsonObject? identity = null; var missing = new JsonArray(); var warnings = new JsonArray();
        int offset = 0;
        for (int page = 0; ; page++)
        {
            if (page == 64) throw new BridgeException("TraversalLimit", "The target's parameters did not fit in 64 drive_observe pages.");
            var arguments = new JsonObject
            {
                ["hardwarePath"] = hardwarePath,
                ["projectName"] = projectName,
                ["maxItems"] = 2000,
                ["parameterOffset"] = offset,
                ["parameterNumbers"] = new JsonArray(numbers.Count == 0 ? [JsonValue.Create(1)] : numbers.Select(n => (JsonNode)JsonValue.Create(n)).ToArray()),
                ["includeComponents"] = false,
                ["includeReadParameters"] = false
            };
            var observed = JsonNode.Parse((await bridge.CallAsync("drive_observe", arguments, cancellationToken)).GetRawText())!.AsObject();
            var drives = observed["drives"]?.AsArray().OfType<JsonObject>().Where(d => (string?)d["hardwarePath"] == hardwarePath).ToArray() ?? [];
            if (drives.Length != 1) throw new BridgeException("DriveObjectNotFound", "drive_observe lists no drive at exactly " + hardwarePath + ".");
            var objects = drives[0]["driveObjects"]?.AsArray().OfType<JsonObject>().ToArray() ?? [];
            var match = objects.Where(o => driveObjectNumber is int n ? Int(o["driveObjectNumber"]) == n : Int(o["driveObjectIndex"]) == driveObjectIndex).ToArray();
            if (match.Length != 1)
                throw new BridgeException("DriveObjectNotFound", "The drive at " + hardwarePath + " has no drive object " + (driveObjectNumber is int k ? "number " + k : "index " + driveObjectIndex) +
                    "; drive_observe reports: " + string.Join(", ", objects.Select(o => o["driveObjectIndex"] is null ? "driveObjectNumber " + o["driveObjectNumber"] : "driveObjectIndex " + o["driveObjectIndex"])) + ".");
            var item = match[0]; var snapshot = item["snapshot"]!.AsObject();
            identity ??= snapshot["identity"]?.DeepClone().AsObject();
            foreach (var row in snapshot["parameters"]?.AsArray().OfType<JsonObject>() ?? []) parameters.Add(row.DeepClone());
            foreach (var (name, source) in item["parameterSources"]?.AsObject() ?? new JsonObject()) sources[name] = source?.DeepClone();
            foreach (var warning in observed["warnings"]?.AsArray() ?? new JsonArray()) warnings.Add(warning?.DeepClone());
            if (page == 0) foreach (var number in item["parameterNumbersMissing"]?.AsArray() ?? new JsonArray()) missing.Add(number?.DeepClone());
            if (Int(item["nextParameterOffset"]) is not int next) break;
            offset = next;
        }
        var target = new JsonObject { ["hardwarePath"] = hardwarePath };
        if (driveObjectNumber is int number2) target["driveObjectNumber"] = number2; else target["driveObjectIndex"] = driveObjectIndex;
        target["identity"] = identity; target["parameters"] = parameters; target["parameterSources"] = sources; target["parameterNumbersMissing"] = missing; target["observeWarnings"] = warnings;
        return target;
    }

    /// <summary>Per imported row: whether the target lists that exact name, whether drive_observe calls it an offline write candidate, its type
    /// and current value, the value converted to that type, whether it lies within the declared limits and whether it already equals the value.</summary>
    public static JsonObject Assess(IReadOnlyList<ImportedRow> rows, JsonObject target, ImportParse parse)
    {
        var byName = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var row in target["parameters"]!.AsArray().OfType<JsonObject>()) byName.TryAdd((string)row["name"]!, row);
        var sources = target["parameterSources"]?.AsObject() ?? new JsonObject();
        var checks = new JsonArray();
        foreach (var row in rows)
        {
            var check = new JsonObject { ["name"] = row.Name, ["sourceRow"] = row.SourceRow };
            if (!byName.TryGetValue(row.Name, out var observed))
            {
                check["exists"] = false; check["writable"] = false; check["status"] = "notFound";
                string parent = (row.Parameter with { Bit = null }).Text;
                bool indexed = byName.Keys.Any(k => k.StartsWith(row.Name + "[", StringComparison.Ordinal));
                check["reason"] = row.Parameter.Bit is not null && byName.ContainsKey(parent)
                    ? "The drive object lists " + parent + " but no separate bit parameter " + row.Name + "; set the whole value of " + parent + " instead."
                    : indexed ? "The drive object lists only indexed names of p" + row.Parameter.Number + " (" + row.Name + "[n]); the export names it without an index."
                    : "The drive object lists no parameter named exactly " + row.Name + ".";
                checks.Add(check); continue;
            }
            var source = sources[row.Name] as JsonObject;
            var value = observed["value"] as JsonObject ?? new JsonObject();
            string? type = (string?)value["type"];
            check["exists"] = true;
            bool writable = (bool?)source?["offlineWriteCandidate"] == true;
            check["writable"] = writable;
            check["type"] = type;
            check["current"] = value.DeepClone();
            check["unit"] = observed["unit"]?.DeepClone();
            if (!writable) { check["status"] = "notWritable"; check["reason"] = (string?)source?["reason"] ?? "drive_observe does not call it an offline write candidate."; checks.Add(check); continue; }
            var (converted, error) = Convert(row, type);
            if (converted is null) { check["status"] = "typeMismatch"; check["reason"] = error; checks.Add(check); continue; }
            check["converted"] = converted;
            var metadata = observed["metadata"] as JsonObject;
            if (OutsideLimits(converted, metadata?["minValue"], metadata?["maxValue"]) is string limit) { check["status"] = "outsideLimits"; check["reason"] = limit; checks.Add(check); continue; }
            if ((string?)value["kind"] == "scalar" && Readback(converted, type) == (string?)value["text"]) { check["status"] = "unchanged"; check["reason"] = "The current value already equals the imported value."; checks.Add(check); continue; }
            check["status"] = "ready";
            checks.Add(check);
        }
        var warnings = new JsonArray();
        var identity = target["identity"] as JsonObject;
        string? firmware = (string?)identity?["firmware"], order = (string?)identity?["orderNumber"];
        if (parse.FirmwareVersion is string fileFirmware && firmware is not null && Digits(fileFirmware) != Digits(firmware))
            warnings.Add((JsonNode)new JsonObject { ["code"] = "firmwareDiffers", ["message"] = "The file names firmware '" + fileFirmware + "'; the target reports '" + firmware + "'. Metadata is not identity; review the rows." });
        // A V21 CSV names the order number as well; compare that rather than the device type text (G120C PN against 6SL3210-...).
        if ((parse.OrderNumber ?? parse.DeviceType) is string device && order is not null && !device.Contains(order, StringComparison.OrdinalIgnoreCase) && !order.Contains(device, StringComparison.OrdinalIgnoreCase))
            warnings.Add((JsonNode)new JsonObject { ["code"] = "deviceTypeDiffers", ["message"] = "The file names " + (parse.OrderNumber is null ? "device type" : "order number") + " '" + device + "'; the target's order number is '" + order + "'. Metadata is not identity; review the rows." });
        foreach (var w in target["observeWarnings"]?.AsArray() ?? new JsonArray())
            if (w is JsonObject o && !((string?)o["path"] ?? "").EndsWith("/driveObjectNumber", StringComparison.Ordinal))
                warnings.Add((JsonNode)new JsonObject { ["code"] = "observeWarning", ["message"] = (string?)o["message"] ?? o.ToJsonString() });
        var counts = new JsonObject();
        foreach (var group in checks.OfType<JsonObject>().GroupBy(c => (string)c["status"]!).OrderBy(g => g.Key, StringComparer.Ordinal)) counts[group.Key] = group.Count();
        var result = new JsonObject { ["hardwarePath"] = target["hardwarePath"]!.DeepClone() };
        if (target["driveObjectNumber"] is not null) result["driveObjectNumber"] = target["driveObjectNumber"]!.DeepClone(); else result["driveObjectIndex"] = target["driveObjectIndex"]!.DeepClone();
        result["identity"] = identity?.DeepClone();
        result["statusCounts"] = counts;
        result["rows"] = checks;
        result["warnings"] = warnings;
        result["note"] = "Read-only pre-check through drive_observe: exists, writable (drive_observe's offline write candidate), type, conversion and declared limits. It is not a guarantee: change_prepare rechecks every row natively.";
        return result;
    }

    /// <summary>The change_prepare arguments of drive_parameter_set for the given rows. With an assessment, only ready rows enter the payload with
    /// their observed value as expected; every other row is listed under excluded. Without one, the payload is a skeleton (no target, no expected).</summary>
    public static JsonObject Handoff(IReadOnlyList<ImportedRow> rows, JsonObject? assessment)
    {
        if (rows.Count > MaxHandoffRows) throw new BridgeException("InvalidRequest", "drive_parameter_set takes at most " + MaxHandoffRows + " rows; page the preview with maxItems <= " + MaxHandoffRows + ".");
        var parameters = new JsonArray(); var excluded = new JsonArray();
        var payload = new JsonObject();
        if (assessment is null)
        {
            payload["hardwarePath"] = null; payload["driveObjectNumber"] = null;
            foreach (var row in rows) parameters.Add((JsonNode)new JsonObject { ["name"] = row.Name, ["expected"] = null, ["value"] = Infer(row) });
            payload["parameters"] = parameters;
            return new JsonObject
            {
                ["kind"] = "drive_parameter_set",
                ["complete"] = false,
                ["changePrepare"] = new JsonObject { ["kind"] = "drive_parameter_set", ["payload"] = payload },
                ["excluded"] = excluded,
                ["missing"] = new JsonArray("hardwarePath", "driveObjectNumber or driveObjectIndex", "parameters[].expected (the current value from drive_observe)"),
                ["note"] = "Skeleton only: values are typed by their text (integer, number or string), not by the target. Run the preview again with a target to receive a complete payload."
            };
        }
        payload["hardwarePath"] = assessment["hardwarePath"]!.DeepClone();
        if (assessment["driveObjectNumber"] is not null) payload["driveObjectNumber"] = assessment["driveObjectNumber"]!.DeepClone(); else payload["driveObjectIndex"] = assessment["driveObjectIndex"]!.DeepClone();
        foreach (var check in assessment["rows"]!.AsArray().OfType<JsonObject>())
        {
            if ((string?)check["status"] == "ready")
                parameters.Add((JsonNode)new JsonObject { ["name"] = check["name"]!.DeepClone(), ["expected"] = check["current"]!.DeepClone(), ["value"] = check["converted"]!.DeepClone() });
            else excluded.Add((JsonNode)new JsonObject { ["name"] = check["name"]!.DeepClone(), ["sourceRow"] = check["sourceRow"]!.DeepClone(), ["status"] = check["status"]!.DeepClone(), ["reason"] = check["reason"]?.DeepClone() });
        }
        payload["parameters"] = parameters;
        return new JsonObject
        {
            ["kind"] = "drive_parameter_set",
            ["complete"] = parameters.Count > 0,
            ["changePrepare"] = parameters.Count > 0 ? new JsonObject { ["kind"] = "drive_parameter_set", ["payload"] = payload } : null,
            ["excluded"] = excluded,
            ["missing"] = new JsonArray(),
            ["note"] = parameters.Count > 0
                ? "Review, then call change_prepare with changePrepare; drive_parameter_set rechecks every expected value, protected number, type and limit natively. Nothing was written."
                : "No row is ready to write; see excluded."
        };
    }

    /// <summary>The value typed by its text alone: an integer, a number, or the trimmed original text.</summary>
    public static JsonNode Infer(ImportedRow row) => row.ValueKind switch
    {
        "integer" when long.TryParse(row.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l) => JsonValue.Create(l),
        "integer" when ulong.TryParse(row.Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong u) => JsonValue.Create(u),
        "decimal" when decimal.TryParse(row.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal d) => JsonValue.Create(d),
        _ => JsonValue.Create(row.RawValue.Trim())
    };

    /// <summary>The imported text converted to the JSON form drive_parameter_set's conversion accepts for the observed CLR type, or the reason it cannot be.</summary>
    public static (JsonNode? Value, string? Error) Convert(ImportedRow row, string? type)
    {
        string text = row.Value;
        switch (type)
        {
            case "System.Single" or "System.Double" or "System.Decimal":
                if (row.ValueKind is not ("integer" or "decimal")) return (null, "'" + row.RawValue + "' is not a number for " + type + ".");
                if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number))
                    return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double big) && type != "System.Decimal" && (type == "System.Double" || Math.Abs(big) <= float.MaxValue)
                        ? (JsonValue.Create(big), null) : (null, "'" + row.RawValue + "' is outside the range of " + type + ".");
                if (row.ValueKind == "integer" && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole)) return (JsonValue.Create(whole), null);
                return (JsonValue.Create(number), null);
            case "System.Byte" or "System.SByte" or "System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32" or "System.Int64" or "System.UInt64":
                if (!BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger integer))
                {
                    // An integral parameter takes "3.0" as 3, never a rounded fraction.
                    if (row.ValueKind == "decimal" && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal d) && d == decimal.Truncate(d)) integer = new BigInteger(d);
                    else return (null, "'" + row.RawValue + "' is not an integer for " + type + ".");
                }
                var (min, max) = Range(type);
                if (integer < min || integer > max) return (null, "'" + row.RawValue + "' is outside the range of " + type + " (" + min + ".." + max + ").");
                return (integer >= 0 ? JsonValue.Create((ulong)integer) : JsonValue.Create((long)integer), null);
            case "System.Boolean":
                return text.ToLowerInvariant() switch
                {
                    "1" or "true" => (JsonValue.Create(true), null),
                    "0" or "false" => (JsonValue.Create(false), null),
                    _ => (null, "'" + row.RawValue + "' is not 0, 1, true or false for System.Boolean.")
                };
            case "System.String":
                return (JsonValue.Create(row.RawValue.Trim()), null);
            case null:
                return (null, "The current value is not a scalar (BICO reference or unavailable); drive_parameter_set writes scalar values only.");
            default:
                return (null, "The parameter type " + type + " is not converted from file text; set it through change_prepare with an explicit value.");
        }
    }

    private static (BigInteger Min, BigInteger Max) Range(string type) => type switch
    {
        "System.Byte" => (byte.MinValue, byte.MaxValue),
        "System.SByte" => (sbyte.MinValue, sbyte.MaxValue),
        "System.Int16" => (short.MinValue, short.MaxValue),
        "System.UInt16" => (ushort.MinValue, ushort.MaxValue),
        "System.Int32" => (int.MinValue, int.MaxValue),
        "System.UInt32" => (uint.MinValue, uint.MaxValue),
        "System.Int64" => (long.MinValue, long.MaxValue),
        _ => (ulong.MinValue, ulong.MaxValue)
    };

    /// <summary>The text Startdrive reads back after the write (the worker's DriveText: round-trip format for floating point).</summary>
    public static string? Readback(JsonNode value, string? type)
    {
        if (value is not JsonValue json) return null;
        if (type == "System.Boolean") return json.TryGetValue<bool>(out bool flag) ? (flag ? "True" : "False") : null;
        if (type == "System.String") return json.TryGetValue<string>(out string? text) ? text : null;
        if (Number(json) is not decimal number) return null;
        return type switch
        {
            "System.Single" => ((float)number).ToString("R", CultureInfo.InvariantCulture),
            "System.Double" => ((double)number).ToString("R", CultureInfo.InvariantCulture),
            _ => number.ToString(CultureInfo.InvariantCulture)
        };
    }

    /// <summary>Why a numeric value lies outside the declared limits; null when it does not or when a limit is unknown or not numeric.</summary>
    public static string? OutsideLimits(JsonNode value, JsonNode? min, JsonNode? max)
    {
        if (value is not JsonValue json || Number(json) is not decimal number) return null;
        if (DeclaredLimit(min) is decimal low && number < low) return "The value " + json.ToJsonString() + " is below the declared minimum " + (string?)min + ".";
        if (DeclaredLimit(max) is decimal high && number > high) return "The value " + json.ToJsonString() + " is above the declared maximum " + (string?)max + ".";
        return null;
    }

    // A JSON number as decimal, read through its text whatever CLR type the node holds; null for other values and beyond decimal's range.
    private static decimal? Number(JsonValue json) =>
        json.GetValueKind() == System.Text.Json.JsonValueKind.Number && decimal.TryParse(json.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number) ? number : null;

    private static decimal? DeclaredLimit(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out string? text) && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal limit) ? limit : null;

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitRuns();

    private static string Digits(string text) => string.Join(".", DigitRuns().Matches(text).Select(m => m.Value.TrimStart('0').PadLeft(1, '0')));

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out int i) ? i : node is JsonValue w && w.TryGetValue<long>(out long l) && l is >= int.MinValue and <= int.MaxValue ? (int)l : null;
}
