using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Core.Drives.Import;

/// <summary>#359: parses a drive parameter export (Compare Drives CSV, user-defined list JSON/ZIP, STARTER/SCOUT CSV, TIA Portal V21 user-defined
/// list CSV and parameter view CSV) into reviewable rows.
/// Parsing is not validation and never writes; values become native values only through drive_parameter_set's own conversion.</summary>
public static class DriveParameterImport
{
    public const string Auto = "auto";
    public const string SchemaVersion = "drive-parameter-import-preview.v1";
    public const int MaxPageItems = 500;
    public static readonly IReadOnlyList<string> Formats = [Auto, CompareDrivesCsvParser.Format, StarterCsvParser.Format, UserDefinedListJsonParser.Format,
        TiaParameterCsvParser.UserDefinedListFormat, TiaParameterCsvParser.ParameterViewFormat];

    /// <summary>Parses the bytes in the requested format (auto detects it) and applies the duplicate rule.</summary>
    public static ImportParse ParseExport(byte[] bytes, string format, ImportSelection selection)
    {
        if (!Formats.Contains(format, StringComparer.Ordinal)) throw new BridgeException("InvalidRequest", "format must be one of " + string.Join(", ", Formats) + ".");
        if (bytes.Length > DriveImportLimits.MaxBytes)
            throw new BridgeException("DriveImportTooLarge", "The file has " + bytes.Length + " bytes; at most " + DriveImportLimits.MaxBytes + " (8 MiB) are accepted.");
        if (bytes.Length == 0) throw new BridgeException("DriveImportMalformed", "The file is empty.");
        string? zipEntry = null;
        if (UserDefinedListJsonParser.IsZip(bytes))
        {
            if (format is not (Auto or UserDefinedListJsonParser.Format))
                throw new BridgeException("DriveImportMalformed", "The file is a ZIP archive; only the user-defined list export (format userDefinedListJson) is accepted as a ZIP.");
            bytes = UserDefinedListJsonParser.Unzip(bytes); zipEntry = UserDefinedListJsonParser.EntryName; format = UserDefinedListJsonParser.Format;
        }
        string text = DriveImportText.Decode(bytes, out string encoding);
        if (text.Trim('﻿', ' ', '\t', '\r', '\n').Length == 0) throw new BridgeException("DriveImportMalformed", "The file " + (zipEntry is null ? "" : "entry " + zipEntry + " ") + "is empty.");
        if (format == Auto) format = Detect(text);
        var parse = format switch
        {
            CompareDrivesCsvParser.Format => CompareDrivesCsvParser.ParseCompareDrives(text, encoding, selection),
            StarterCsvParser.Format => StarterCsvParser.ParseStarterCsv(text, encoding, selection),
            TiaParameterCsvParser.UserDefinedListFormat => TiaParameterCsvParser.ParseUserDefinedList(text, encoding, selection),
            TiaParameterCsvParser.ParameterViewFormat => TiaParameterCsvParser.ParseParameterView(text, encoding, selection),
            _ => UserDefinedListJsonParser.ParseUserDefinedList(text, encoding, selection, zipEntry)
        };
        DriveImportAxes.Deduplicate(parse.Rows, parse.Skipped);
        return parse;
    }

    /// <summary>JSON (an object) is a user-defined list; a leading ///*****CheckSum or General Information line is a V21 user-defined list CSV; the
    /// STARTER marker or header is STARTER; a Number/Parameter text header is Compare Drives; a Number,Label,Value header is a V21 parameter view.</summary>
    public static string Detect(string text)
    {
        if (text.TrimStart('﻿', ' ', '\t', '\r', '\n').StartsWith('{')) return UserDefinedListJsonParser.Format;
        if (TiaParameterCsvParser.IsUserDefinedList(text)) return TiaParameterCsvParser.UserDefinedListFormat;
        if (StarterCsvParser.HasMarker(text) || DriveImportText.DetectSeparator(text, StarterCsvParser.IsHeader) is not null) return StarterCsvParser.Format;
        if (DriveImportText.DetectSeparator(text, CompareDrivesCsvParser.IsHeader) is not null) return CompareDrivesCsvParser.Format;
        if (TiaParameterCsvParser.IsParameterView(text)) return TiaParameterCsvParser.ParameterViewFormat;
        throw new BridgeException("DriveImportFormatUnknown", "The file is neither a user-defined list JSON (object), a V21 user-defined list CSV (" + TiaParameterCsvParser.ChecksumMarker +
            " line), a STARTER/SCOUT CSV (" + StarterCsvParser.Marker + " or a Parameter/Parametertext/Offlinewert header), a Compare Drives CSV (Number and Parameter text header)" +
            " nor a V21 parameter view CSV (Number,Label,Value header). Name the format explicitly to see its header rule.");
    }

    public static JsonObject Row(ImportedRow row) => new()
    {
        ["name"] = row.Name,
        ["number"] = row.Parameter.Number,
        ["index"] = row.Parameter.Index,
        ["bit"] = row.Parameter.Bit,
        ["value"] = row.Value,
        ["valueKind"] = row.ValueKind,
        ["rawValue"] = row.RawValue,
        ["normalization"] = row.Normalization,
        ["sourceRow"] = row.SourceRow,
        ["sourceColumn"] = row.SourceColumn,
        ["unit"] = row.Unit,
        ["axis"] = row.Axis
    };

    public static JsonObject Skip(ImportSkip skip) => new()
    {
        ["row"] = skip.Row,
        ["category"] = skip.Category,
        ["detail"] = skip.Detail,
        ["name"] = skip.Name,
        ["column"] = skip.Column,
        ["value"] = skip.Value
    };

    private static JsonObject Axis(ImportAxis axis) => new() { ["name"] = axis.Name, ["kind"] = axis.Kind, ["column"] = axis.Column, ["unitColumn"] = axis.UnitColumn };

    /// <summary>SHA-256 over the canonical parse (format, source digest, selected axis, every row and skip), so a review binds the exact rows.</summary>
    public static string Digest(ImportParse parse, string sourceSha256)
    {
        var canonical = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["format"] = parse.Format,
            ["sourceSha256"] = sourceSha256,
            ["selectedAxis"] = Axis(parse.SelectedAxis),
            ["rows"] = new JsonArray(parse.Rows.Select(r => (JsonNode)Row(r)).ToArray()),
            ["skipped"] = new JsonArray(parse.Skipped.Select(s => (JsonNode)Skip(s)).ToArray()),
            ["truncated"] = parse.Truncated
        };
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical, BridgeProtocol.Json)));
    }

    /// <summary>The preview of one page of rows and skips (both from <paramref name="offset"/>, at most <paramref name="maxItems"/> each).</summary>
    public static JsonObject Preview(ImportParse parse, JsonObject source, int offset, int maxItems)
    {
        if (offset < 0 || maxItems is < 1 or > MaxPageItems) throw new BridgeException("InvalidRequest", "offset must be nonnegative and maxItems 1.." + MaxPageItems + ".");
        int total = Math.Max(parse.Rows.Count, parse.Skipped.Count);
        if (offset > 0 && offset >= total) throw new BridgeException("InvalidRequest", "offset exceeds the " + parse.Rows.Count + " rows and " + parse.Skipped.Count + " skipped rows.");
        var categories = new JsonObject();
        foreach (var group in parse.Skipped.GroupBy(s => s.Category).OrderBy(g => g.Key, StringComparer.Ordinal)) categories[group.Key] = group.Count();
        var warnings = new JsonArray();
        if (parse.Truncated) warnings.Add((JsonNode)new JsonObject { ["code"] = "truncated", ["message"] = "Only the first " + DriveImportLimits.MaxRows + " data rows were read; parsing stopped at row " + parse.TruncatedAtRow + "." });
        if (parse.Rows.Count == 0) warnings.Add((JsonNode)new JsonObject { ["code"] = "noRows", ["message"] = "No row of the selected column can be imported; see skipped." });
        int next = offset + maxItems;
        return new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["source"] = source,
            ["format"] = parse.Format,
            ["encoding"] = parse.Encoding,
            ["separator"] = parse.Separator,
            ["zipEntry"] = parse.ZipEntry,
            ["starterMarker"] = parse.Format == StarterCsvParser.Format ? parse.StarterMarker : null,
            ["metadata"] = new JsonObject
            {
                ["deviceType"] = parse.DeviceType,
                ["firmwareVersion"] = parse.FirmwareVersion,
                ["doClass"] = parse.DoClass,
                ["orderNumber"] = parse.OrderNumber,
                ["locale"] = parse.Locale,
                ["contextParameters"] = parse.ContextParameters is null ? null
                    : new JsonArray(parse.ContextParameters.Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["label"] = c.Label, ["value"] = c.Value }).ToArray()),
                ["note"] = "File metadata is supplied text, never drive identity; a target pre-check compares it as a warning only."
            },
            ["axes"] = new JsonArray(parse.Axes.Select(a => (JsonNode)Axis(a)).ToArray()),
            ["selectedAxis"] = Axis(parse.SelectedAxis),
            ["summary"] = new JsonObject
            {
                ["dataRows"] = parse.DataRows,
                ["importedRows"] = parse.Rows.Count,
                ["skippedRows"] = parse.Skipped.Count,
                ["blankLines"] = parse.BlankLines,
                ["skipCategories"] = categories,
                ["maxBytes"] = DriveImportLimits.MaxBytes,
                ["maxRows"] = DriveImportLimits.MaxRows
            },
            ["truncated"] = parse.Truncated,
            ["truncatedAtRow"] = parse.TruncatedAtRow,
            ["digest"] = Digest(parse, (string)source["sha256"]!),
            ["offset"] = offset,
            ["maxItems"] = maxItems,
            ["totalRows"] = parse.Rows.Count,
            ["totalSkipped"] = parse.Skipped.Count,
            ["nextOffset"] = next < total ? next : null,
            ["rows"] = new JsonArray(parse.Rows.Skip(offset).Take(maxItems).Select(r => (JsonNode)Row(r)).ToArray()),
            ["skipped"] = new JsonArray(parse.Skipped.Skip(offset).Take(maxItems).Select(s => (JsonNode)Skip(s)).ToArray()),
            ["warnings"] = warnings,
            ["nativeWrite"] = false,
            ["valuesValidated"] = false,
            ["note"] = "Parsing is not validation and not a native write. Values are file text; only a target pre-check reads the drive, and only change_prepare/change_apply of drive_parameter_set writes."
        };
    }
}
