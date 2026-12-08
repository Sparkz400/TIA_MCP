using System.Text.RegularExpressions;

namespace TiaMcp.Core.Drives.Import;

/// <summary>SIMOTION SCOUT / SINAMICS STARTER parameter CSV export: an optional first line CF_EXP_DRVGRID_SYMBOL, then a header with
/// Parameter and Parametertext (or Parameter text), one "Offlinewert &lt;drive&gt;" / "Offline value &lt;drive&gt;" column per drive object and
/// Einheit / Unit columns. Trailing-H hex values become decimal; "drive: p1234" values are BICO sources and are skipped.</summary>
public static partial class StarterCsvParser
{
    public const string Format = "starterCsv";
    public const string Marker = "CF_EXP_DRVGRID_SYMBOL";

    [GeneratedRegex(@"^(?:Offlinewert|Offline value)\s+(?<name>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex AxisHeader();

    public static bool IsMarker(DriveImportText.CsvRecord record) =>
        record.Field(0).Trim() == Marker && record.Fields.Skip(1).All(f => f.Trim().Length == 0);

    public static bool IsHeader(DriveImportText.CsvRecord record)
    {
        var names = record.Fields.Select(f => f.Trim()).ToArray();
        return names.Contains("Parameter", StringComparer.Ordinal) && (names.Contains("Parametertext", StringComparer.Ordinal) || names.Contains("Parameter text", StringComparer.Ordinal))
            && names.Any(n => AxisHeader().IsMatch(n));
    }

    /// <summary>Whether the text starts with the marker line (any separator).</summary>
    public static bool HasMarker(string text) => text.TrimStart('﻿', ' ', '\t').StartsWith(Marker, StringComparison.Ordinal);

    public static ImportParse ParseStarterCsv(string text, string encoding, ImportSelection selection)
    {
        bool marker = HasMarker(text);
        char separator = DriveImportText.DetectSeparator(text, IsHeader, marker ? 1 : 0)
            ?? throw new BridgeException("DriveImportMalformed", "The STARTER/SCOUT CSV header must contain Parameter, Parametertext (or Parameter text) and at least one 'Offlinewert <drive>' or 'Offline value <drive>' column" +
                (marker ? " after the " + Marker + " line." : "."));
        using var enumerator = DriveImportText.Records(text, separator).GetEnumerator();
        int blank = 0; DriveImportText.CsvRecord? header = null; bool markerSeen = false;
        while (enumerator.MoveNext())
        {
            var record = enumerator.Current;
            if (record.Blank) { blank++; continue; }
            if (!markerSeen && marker && IsMarker(record)) { markerSeen = true; continue; }
            header = record; break;
        }
        if (marker && !markerSeen) throw new BridgeException("DriveImportMalformed", "The " + Marker + " marker must stand alone on the first line.");
        var columns = header!.Fields.Select(f => f.Trim()).ToArray();
        var units = Enumerable.Range(0, columns.Length).Where(i => columns[i] is "Einheit" or "Unit").ToArray();
        var axisColumns = Enumerable.Range(0, columns.Length).Where(i => AxisHeader().IsMatch(columns[i])).ToArray();
        var axes = new List<ImportAxis>();
        for (int a = 0; a < axisColumns.Length; a++)
        {
            int column = axisColumns[a], next = a + 1 < axisColumns.Length ? axisColumns[a + 1] : columns.Length;
            // The unit column that follows this value column (before the next one), else the file's only unit column.
            int unit = units.Where(u => u > column && u < next).DefaultIfEmpty(units.Length == 1 ? units[0] : -1).First();
            axes.Add(new ImportAxis(AxisHeader().Match(columns[column]).Groups["name"].Value.Trim(), "offline", columns[column], unit < 0 ? null : columns[unit]) { ColumnIndex = column, UnitIndex = unit });
        }
        var selected = DriveImportAxes.SelectAxis(axes, selection, "STARTER/SCOUT CSV");
        var result = CsvRows.ReadCsvRows(enumerator, columns, Array.IndexOf(columns, "Parameter"), axes, selected, bareNumberIsP: false, hexSuffix: true, blank);
        return new ImportParse
        {
            Format = Format,
            Encoding = encoding,
            Separator = separator.ToString(),
            StarterMarker = marker,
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
