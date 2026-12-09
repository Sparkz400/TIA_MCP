using System.Globalization;
using System.Text.RegularExpressions;

namespace TiaMcp.Core.Drives.Import;

/// <summary>The two CSV files the TIA Portal V21 Startdrive editor saves for one drive, observed in English and German UI exports:
/// <list type="bullet">
/// <item><c>userDefinedListCsv</c>: the user-defined parameter list saved "with values": a checksum block, a General Information block between
/// <c>///*****General Information starts*****</c> and <c>///*****General Information ends*****</c> with localized keys (device name, device type,
/// order number, firmware version) and the unit-system parameters p100, p505 and p595, a blank line and the table.</item>
/// <item><c>parameterViewCsv</c>: the parameter view saved as CSV: an optional device preamble (Project, Device, Type, Order number, Firmware version
/// or Projekt, Gerät, Typ, Artikelnummer, Firmware-Version), a blank line and the table, optionally compared with the factory setting.</item>
/// </list>
/// The table header is <c>Number,Label,Value,Unit,</c> or, compared, <c>Number,Label,Value,ValueCompare,DefaultValue,DefaultValueUnit,</c> in both
/// languages. Only Value is imported, never DefaultValue. Every data field is quoted without doubling inner quotes, so records are read one per
/// line with <see cref="DriveImportText.TolerantRecords"/>. The UI language fixes the decimal separator: a German file writes 123,500 and an
/// English one 123.500; a number with the other language's separator is skipped as ambiguous rather than guessed.</summary>
public static partial class TiaParameterCsvParser
{
    public const string UserDefinedListFormat = "userDefinedListCsv";
    public const string ParameterViewFormat = "parameterViewCsv";
    public const string ChecksumMarker = "///*****CheckSum";
    public const string InformationStart = "///*****General Information starts*****";
    public const string InformationEnd = "///*****General Information ends*****";

    private static readonly string[] EnglishKeys = ["Author", "File creation date", "Project", "Device name", "Device type", "Order number", "Firmware version", "Device", "Type"];
    private static readonly string[] GermanKeys = ["Autor", "Erstellungsdatum der Datei", "Projekt", "Gerätename", "Gerätetyp", "Artikelnummer", "Firmware-Version", "Gerät", "Typ"];

    [GeneratedRegex(@"^\[(?<value>[+-]?\d{1,10})\](?:\s.*)?$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex EnumText();
    [GeneratedRegex(@"^\s*(?<value>[01])\s*=\s*\S", RegexOptions.CultureInvariant)]
    private static partial Regex BitText();
    [GeneratedRegex(@"^[pPrR]\d{1,6}(?:\[\d{1,6}\])?(?:\.\d{1,2})?(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex SignalSource();
    [GeneratedRegex(@"^\s*(?:BI|CI)\s*:", RegexOptions.CultureInvariant)]
    private static partial Regex BicoInputLabel();
    [GeneratedRegex(@"^[+-]?\d+,\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex CommaNumber();
    [GeneratedRegex(@"^[+-]?\d+\.\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex PointNumber();

    /// <summary>A V21 user-defined list: the checksum line or the General Information start line before the table.</summary>
    public static bool IsUserDefinedList(string text)
    {
        string start = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        return start.StartsWith(ChecksumMarker, StringComparison.Ordinal) || start.StartsWith(InformationStart, StringComparison.Ordinal);
    }

    /// <summary>A V21 table header: Number, Label and Value as its first three columns.</summary>
    public static bool IsTableHeader(DriveImportText.CsvRecord record) =>
        record.Error is null && record.Fields.Count >= 3 && record.Field(0).Trim() == "Number" && record.Field(1).Trim() == "Label" && record.Field(2).Trim() == "Value";

    /// <summary>A parameter view: a table header within the first lines (after at most the device preamble).</summary>
    public static bool IsParameterView(string text) => FindHeader(text) is not null;

    private static (int Index, char Separator)? FindHeader(string text)
    {
        var lines = DriveImportText.Lines(text).Take(64).ToArray();
        for (int i = 0; i < lines.Length; i++)
            foreach (char separator in new[] { ',', ';', '\t' })
                if (IsTableHeader(DriveImportText.TolerantRecord(lines[i].Line, lines[i].Text.TrimStart('﻿'), separator))) return (i, separator);
        return null;
    }

    public static ImportParse ParseUserDefinedList(string text, string encoding, ImportSelection selection)
    {
        if (!IsUserDefinedList(text))
            throw new BridgeException("DriveImportMalformed", "A V21 user-defined list CSV starts with the line " + ChecksumMarker + " (Not to be modified)*****, followed by the General Information block.");
        var lines = DriveImportText.Lines(text).ToArray();
        int start = Array.FindIndex(lines, l => l.Text.Trim() == InformationStart), end = Array.FindIndex(lines, l => l.Text.Trim() == InformationEnd);
        if (start < 0 || end < start)
            throw new BridgeException("DriveImportMalformed", "The user-defined list CSV has no General Information block between " + InformationStart + " and " + InformationEnd + ".");
        var info = new Dictionary<string, string>(StringComparer.Ordinal); var context = new List<ImportContextParameter>();
        foreach (var (line, content) in lines[(start + 1)..end])
        {
            var record = DriveImportText.TolerantRecord(line, content, ',');
            if (record.Error is not null || record.Fields.Count < 2) continue;
            string key = record.Field(0).Trim();
            if (DriveImportText.Name(key, false) is { Kind: 'p' } parameter && record.Fields.Count >= 3)
                context.Add(new ImportContextParameter(parameter.Text, record.Field(1).Trim(), record.Field(2).Trim()));
            else if (key.Length > 0) info.TryAdd(key, record.Field(1).Trim());
        }
        string? attributes = Info(info, "File attributes");
        var header = FindHeader(string.Join('\n', lines[(end + 1)..].Select(l => l.Text)))
            ?? throw new BridgeException("DriveImportMalformed", "The user-defined list CSV has no table header Number,Label,Value after its General Information block" +
                (attributes is not null && !attributes.Contains("with values", StringComparison.OrdinalIgnoreCase) ? "; its File attributes say '" + attributes + "': save the list with values." : "."));
        string? locale = Locale(info.Keys);
        string? device = Info(info, "Device name", "Gerätename");
        return ParseTable(lines, end + 1 + header.Index, header.Separator, UserDefinedListFormat, "V21 user-defined list CSV", encoding, selection, locale, device,
            Info(info, "Device type", "Gerätetyp"), Info(info, "Order number", "Artikelnummer"), Info(info, "Firmware version", "Firmware-Version"), context);
    }

    public static ImportParse ParseParameterView(string text, string encoding, ImportSelection selection)
    {
        var header = FindHeader(text)
            ?? throw new BridgeException("DriveImportMalformed", "The parameter view CSV header must start with the columns Number, Label and Value (V21 writes them in English in every UI language).");
        var lines = DriveImportText.Lines(text).ToArray();
        // Optional device preamble: a key line, a value line (the drive unit) and further value lines (the power module), then a blank line.
        string? locale = null, device = null, type = null, order = null, firmware = null;
        var preamble = lines[..header.Index].Where(l => l.Text.Trim().Length != 0).Select(l => DriveImportText.TolerantRecord(l.Line, l.Text.TrimStart('﻿'), header.Separator)).ToArray();
        if (preamble.Length >= 2 && preamble[0].Error is null && preamble[1].Error is null)
        {
            var keys = preamble[0].Fields.Select(f => f.Trim()).ToArray();
            locale = Locale(keys);
            string? Column(params string[] names)
            {
                int index = Array.FindIndex(keys, k => names.Contains(k, StringComparer.Ordinal));
                return index < 0 || preamble[1].Field(index).Trim().Length == 0 ? null : preamble[1].Field(index).Trim();
            }
            device = Column("Device", "Gerät"); type = Column("Type", "Typ"); order = Column("Order number", "Artikelnummer"); firmware = Column("Firmware version", "Firmware-Version");
        }
        var parse = ParseTable(lines, header.Index, header.Separator, ParameterViewFormat, "V21 parameter view CSV", encoding, selection, locale, device, type, order, firmware, null);
        return parse;
    }

    private static string? Info(Dictionary<string, string> info, params string[] keys) =>
        keys.Select(k => info.TryGetValue(k, out var value) && value.Length != 0 ? value : null).FirstOrDefault(v => v is not null);

    private static string? Locale(IEnumerable<string> keys)
    {
        var set = keys.Select(k => k.Trim()).ToHashSet(StringComparer.Ordinal);
        int english = EnglishKeys.Count(set.Contains), german = GermanKeys.Count(set.Contains);
        return english > german ? "en" : german > english ? "de" : null;
    }

    private static ImportParse ParseTable((int Line, string Text)[] lines, int headerIndex, char separator, string format, string label, string encoding, ImportSelection selection,
        string? locale, string? device, string? deviceType, string? orderNumber, string? firmware, IReadOnlyList<ImportContextParameter>? context)
    {
        var header = DriveImportText.TolerantRecord(lines[headerIndex].Line, lines[headerIndex].Text.TrimStart('﻿'), separator);
        var columns = header.Fields.Select(f => f.Trim()).ToArray();
        int width = columns.Length; while (width > 0 && columns[width - 1].Length == 0) width--; // the trailing separator
        columns = columns[..width];
        int unit = Array.IndexOf(columns, "Unit"); if (unit < 0) unit = Array.IndexOf(columns, "DefaultValueUnit");
        var axis = new ImportAxis(device ?? "Value", "value", "Value", unit < 0 ? null : columns[unit]) { ColumnIndex = 2, UnitIndex = unit };
        var selected = DriveImportAxes.SelectAxis([axis], selection, label);
        var rows = new List<ImportedRow>(); var skipped = new List<ImportSkip>();
        int blank = 0, data = 0; int? truncated = null;
        for (int i = 0; i < headerIndex; i++) if (lines[i].Text.Trim().Length == 0) blank++;
        foreach (var (line, content) in lines[(headerIndex + 1)..])
        {
            if (content.Trim().Length == 0) { blank++; continue; }
            if (data == DriveImportLimits.MaxRows) { truncated = line; break; }
            data++;
            var record = DriveImportText.TolerantRecord(line, content, separator);
            if (record.Error is not null) { skipped.Add(new(line, "malformedRow", record.Error)); continue; }
            string number = record.Field(0).Trim();
            if (record.Fields.Count > width && record.Fields.Skip(width).Any(f => f.Trim().Length != 0))
            { skipped.Add(new(line, "malformedRow", "The row has " + record.Fields.Count + " fields with content beyond the " + width + " header columns.", number.Length == 0 ? null : number)); continue; }
            if (IsTableHeader(record)) { skipped.Add(new(line, "headerRow", "A repeated header row.", Column: "Number")); continue; }
            if (number.Length == 0) { skipped.Add(new(line, "headerRow", "No parameter in column Number; a heading or group row.", Column: "Number")); continue; }
            var name = DriveImportText.Name(number, bareNumberIsP: false);
            if (name is null) { skipped.Add(new(line, "unrecognizedName", "'" + number + "' in column Number is not a parameter name (p/r, number, optional [index] and .bit).", number, "Number")); continue; }
            if (name.Kind == 'r') { skipped.Add(new(line, "readOnlyParameter", name.Text + " is a display (r) parameter and cannot be written.", name.Text, "Number")); continue; }
            string raw = record.Field(2), text = raw.Trim(), parameterLabel = record.Field(1).Trim();
            if (BicoInputLabel().IsMatch(parameterLabel))
            { skipped.Add(new(line, "bicoReference", name.Text + " is a BICO input ('" + parameterLabel + "'); drive_parameter_set writes scalar values only.", name.Text, "Value", raw.Length == 0 ? null : raw)); continue; }
            if (text.Length == 0) { skipped.Add(new(line, "emptyValue", "No value for " + name.Text + " in column Value.", name.Text, "Value")); continue; }
            if (SignalSource().IsMatch(text))
            { skipped.Add(new(line, "bicoReference", name.Text + " holds the signal source '" + text + "'; drive_parameter_set writes scalar values only.", name.Text, "Value", raw)); continue; }
            string? rowUnit = unit < 0 ? null : record.Field(unit).Trim();
            string value, kind; string? normalization;
            if (EnumText().Match(text) is { Success: true } enumText) { value = enumText.Groups["value"].Value.TrimStart('+'); kind = "integer"; normalization = "enumText"; }
            else if (name.Bit is not null && BitText().Match(text) is { Success: true } bitText) { value = bitText.Groups["value"].Value; kind = "integer"; normalization = "bitText"; }
            else if (locale != "de" && CommaNumber().IsMatch(text) || locale != "en" && PointNumber().IsMatch(text))
            {
                string why = locale switch
                {
                    "en" => "the English file writes decimals with a point, so the comma may group thousands",
                    "de" => "the German file writes decimals with a comma, so the point may group thousands",
                    _ => "the file does not show its UI language, which fixes the decimal separator"
                };
                skipped.Add(new(line, "ambiguousNumber", name.Text + " = '" + text + "' is not imported: " + why + ".", name.Text, "Value", raw));
                continue;
            }
            else (value, kind, normalization) = DriveImportText.Value(text, hexSuffix: true);
            rows.Add(new ImportedRow(name, value, kind, raw, normalization, line, "Value", string.IsNullOrEmpty(rowUnit) ? null : rowUnit, selected.Name));
        }
        // A bit row repeats one bit of a word the file also lists whole; the whole word is imported, its bits are not.
        var words = rows.Where(r => r.Parameter.Bit is null).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var bit in rows.Where(r => r.Parameter.Bit is not null && words.Contains((r.Parameter with { Bit = null }).Text)).ToArray())
        {
            string word = (bit.Parameter with { Bit = null }).Text;
            rows.Remove(bit);
            skipped.Add(new(bit.SourceRow, "bitOfImportedWord", bit.Name + " is a bit of " + word + ", whose whole value is imported from its own row.", bit.Name, "Value", bit.RawValue));
        }
        var ordered = skipped.OrderBy(s => s.Row).ToList(); skipped.Clear(); skipped.AddRange(ordered);
        return new ImportParse
        {
            Format = format,
            Encoding = encoding,
            Separator = separator.ToString(),
            DeviceType = deviceType,
            FirmwareVersion = firmware,
            OrderNumber = orderNumber,
            Locale = locale,
            ContextParameters = context,
            Axes = [axis],
            SelectedAxis = selected,
            Rows = rows,
            Skipped = skipped,
            DataRows = data,
            BlankLines = blank,
            Truncated = truncated is not null,
            TruncatedAtRow = truncated
        };
    }
}
