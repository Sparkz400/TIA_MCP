using System.Text.RegularExpressions;

namespace TiaMcp.Core.Drives.Import;

/// <summary>TIA Portal "Compare drives" CSV export: a header with Number and Parameter text, one "Value (&lt;drive&gt;)" or
/// "Reference value (&lt;drive&gt;)" column per compared drive and optional "Unit (&lt;drive&gt;)" / "Reference unit (&lt;drive&gt;)" columns.
/// A numeric Number is a p parameter; r rows, empty values and BICO text are skipped with a reason.</summary>
public static partial class CompareDrivesCsvParser
{
    public const string Format = "compareDrivesCsv";

    [GeneratedRegex(@"^(?<kind>Reference value|Value) \((?<name>.+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex AxisHeader();

    public static bool IsHeader(DriveImportText.CsvRecord record)
    {
        var names = record.Fields.Select(f => f.Trim()).ToArray();
        return names.Contains("Number", StringComparer.Ordinal) && names.Contains("Parameter text", StringComparer.Ordinal);
    }

    public static ImportParse ParseCompareDrives(string text, string encoding, ImportSelection selection)
    {
        char separator = DriveImportText.DetectSeparator(text, IsHeader)
            ?? throw new BridgeException("DriveImportMalformed", "The Compare Drives CSV header must contain the columns Number and Parameter text (English column names, separated by ';', ',' or tab).");
        var records = DriveImportText.Records(text, separator);
        using var enumerator = records.GetEnumerator();
        int blank = 0;
        DriveImportText.CsvRecord? header = null;
        while (enumerator.MoveNext()) { if (enumerator.Current.Blank) { blank++; continue; } header = enumerator.Current; break; }
        var columns = header!.Fields.Select(f => f.Trim()).ToArray();
        var axes = new List<ImportAxis>();
        for (int i = 0; i < columns.Length; i++)
        {
            var match = AxisHeader().Match(columns[i]);
            if (!match.Success) continue;
            string name = match.Groups["name"].Value, kind = match.Groups["kind"].Value == "Value" ? "value" : "reference";
            string unitName = (kind == "value" ? "Unit (" : "Reference unit (") + name + ")";
            int unit = Array.IndexOf(columns, unitName);
            if (unit < 0) unit = Array.IndexOf(columns, "Unit");
            axes.Add(new ImportAxis(name, kind, columns[i], unit < 0 ? null : columns[unit]) { ColumnIndex = i, UnitIndex = unit });
        }
        var selected = DriveImportAxes.SelectAxis(axes, selection, "Compare Drives CSV");
        var result = CsvRows.ReadCsvRows(enumerator, columns, Array.IndexOf(columns, "Number"), axes, selected, bareNumberIsP: true, hexSuffix: false, blank);
        return new ImportParse
        {
            Format = Format,
            Encoding = encoding,
            Separator = separator.ToString(),
            Axes = axes,
            SelectedAxis = selected,
            Rows = result.Rows,
            Skipped = result.Skipped,
            DataRows = result.DataRows,
            BlankLines = result.BlankLines,
            Truncated = result.TruncatedAt is not null,
            TruncatedAtRow = result.TruncatedAt
        };
    }
}

/// <summary>The data rows of a CSV export after its header, shared by Compare Drives and STARTER.</summary>
internal static class CsvRows
{
    internal sealed record Result(List<ImportedRow> Rows, List<ImportSkip> Skipped, int DataRows, int BlankLines, int? TruncatedAt);

    internal static Result ReadCsvRows(IEnumerator<DriveImportText.CsvRecord> records, string[] columns, int nameIndex, IReadOnlyList<ImportAxis> axes, ImportAxis selected,
        bool bareNumberIsP, bool hexSuffix, int blank)
    {
        var rows = new List<ImportedRow>(); var skipped = new List<ImportSkip>(); int data = 0; int? truncated = null;
        string nameColumn = columns[nameIndex];
        while (records.MoveNext())
        {
            var record = records.Current;
            if (record.Blank) { blank++; continue; }
            if (data == DriveImportLimits.MaxRows) { truncated = record.Line; break; }
            data++;
            string label = record.Field(nameIndex).Trim();
            if (record.Fields.Count > columns.Length && record.Fields.Skip(columns.Length).Any(f => f.Trim().Length != 0))
            { skipped.Add(new(record.Line, "malformedRow", "The row has " + record.Fields.Count + " fields with content beyond the " + columns.Length + " header columns.", label.Length == 0 ? null : label)); continue; }
            if (label == nameColumn) { skipped.Add(new(record.Line, "headerRow", "A repeated header row.", Column: nameColumn)); continue; }
            if (label.Length == 0) { skipped.Add(new(record.Line, "headerRow", "No parameter in column " + nameColumn + "; a heading, group or unit row.", Column: nameColumn)); continue; }
            var name = DriveImportText.Name(label, bareNumberIsP);
            if (name is null) { skipped.Add(new(record.Line, "unrecognizedName", "'" + label + "' in column " + nameColumn + " is not a parameter name (p/r, number, optional [index] and .bit).", label, nameColumn)); continue; }
            if (name.Kind == 'r') { skipped.Add(new(record.Line, "readOnlyParameter", name.Text + " is a display (r) parameter and cannot be written.", name.Text, nameColumn)); continue; }
            string raw = record.Field(selected.ColumnIndex);
            if (raw.Trim().Length == 0)
            {
                var other = axes.FirstOrDefault(a => !ReferenceEquals(a, selected) && record.Field(a.ColumnIndex).Trim().Length != 0);
                skipped.Add(other is null
                    ? new(record.Line, "emptyValue", "No value for " + name.Text + " in column " + selected.Column + ".", name.Text, selected.Column)
                    : new(record.Line, "outsideSelectedAxis", name.Text + " has a value only in column " + other.Column + ", not in the selected column " + selected.Column + ".", name.Text, other.Column, record.Field(other.ColumnIndex)));
                continue;
            }
            if (DriveImportText.Bico(raw) is string source)
            { skipped.Add(new(record.Line, "bicoReference", name.Text + " holds the BICO source '" + source + "'; drive_parameter_set writes scalar values only.", name.Text, selected.Column, raw)); continue; }
            var (value, kind, normalization) = DriveImportText.Value(raw, hexSuffix);
            string? unit = selected.UnitIndex < 0 ? null : record.Field(selected.UnitIndex).Trim();
            rows.Add(new ImportedRow(name, value, kind, raw, normalization, record.Line, selected.Column, string.IsNullOrEmpty(unit) ? null : unit, selected.Name));
        }
        return new Result(rows, skipped, data, blank, truncated);
    }
}
