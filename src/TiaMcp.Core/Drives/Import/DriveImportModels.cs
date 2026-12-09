namespace TiaMcp.Core.Drives.Import;

/// <summary>One value column of an export: a compared drive (value or reference), a STARTER offline-value column or a user-defined list drive object.</summary>
public sealed record ImportAxis(string Name, string Kind, string Column, string? UnitColumn)
{
    internal int ColumnIndex { get; init; } = -1;
    internal int UnitIndex { get; init; } = -1;
}

/// <summary>One imported parameter row: the reconstructed name, the normalized value text and where it came from.</summary>
public sealed record ImportedRow(DriveImportText.ParameterName Parameter, string Value, string ValueKind, string RawValue, string? Normalization,
    int SourceRow, string SourceColumn, string? Unit, string Axis)
{
    public string Name => Parameter.Text;
}

/// <summary>One row that is not imported, with its category and reason. Nothing is dropped without one.</summary>
public sealed record ImportSkip(int Row, string Category, string Detail, string? Name = null, string? Column = null, string? Value = null);

/// <summary>Which value column to import from a multi-axis export: a compared drive's Value column (or a STARTER/user-defined list drive object) by
/// <paramref name="SourceDriveName"/>, or a Compare Drives Reference value column by <paramref name="ReferenceDriveName"/>.</summary>
public sealed record ImportSelection(string? SourceDriveName = null, string? ReferenceDriveName = null);

/// <summary>The parse of one export file.</summary>
public sealed class ImportParse
{
    public required string Format { get; init; }
    public required string Encoding { get; init; }
    public string? Separator { get; init; }
    public string? ZipEntry { get; init; }
    public bool StarterMarker { get; init; }
    public string? DeviceType { get; init; }
    public string? FirmwareVersion { get; init; }
    public string? DoClass { get; init; }
    /// <summary>The order number a V21 CSV names (General Information or device preamble); compared with the target's instead of the device type.</summary>
    public string? OrderNumber { get; init; }
    /// <summary>en or de: the UI language a V21 CSV was saved in, which fixes its decimal separator; null when the file does not show it.</summary>
    public string? Locale { get; init; }
    /// <summary>The unit-system parameters (p100, p505, p595) a V21 user-defined list states in its General Information block.</summary>
    public IReadOnlyList<ImportContextParameter>? ContextParameters { get; init; }
    public required IReadOnlyList<ImportAxis> Axes { get; init; }
    public required ImportAxis SelectedAxis { get; init; }
    public required List<ImportedRow> Rows { get; init; }
    public required List<ImportSkip> Skipped { get; init; }
    public int DataRows { get; init; }
    public int BlankLines { get; init; }
    public bool Truncated { get; init; }
    public int? TruncatedAtRow { get; init; }
}

/// <summary>A parameter a file states as context (the unit system its values are written in), never a row to write.</summary>
public sealed record ImportContextParameter(string Name, string? Label, string Value);

/// <summary>The limits every parser enforces.</summary>
public static class DriveImportLimits
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public const int MaxRows = 100_000;
}
