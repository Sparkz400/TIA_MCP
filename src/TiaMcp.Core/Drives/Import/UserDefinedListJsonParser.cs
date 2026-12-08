using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace TiaMcp.Core.Drives.Import;

/// <summary>TIA Portal "User-defined list" JSON export ({ DeviceType, FirmwareVersion, DOClass, UserDefinedLists: [ { Body: [ { DoNumber, DoClass,
/// DoName, ParameterNumber, ParameterIndex, ParameterBit, RootRow, UserDefinedValue } ] } ] }), or a ZIP whose only entry is UserDefinedList.json.
/// The name is rebuilt as p&lt;Number&gt;[&lt;Index&gt;].&lt;Bit&gt; (index and bit omitted when empty); each drive object (DoName) is one axis.</summary>
public static class UserDefinedListJsonParser
{
    public const string Format = "userDefinedListJson";
    public const string EntryName = "UserDefinedList.json";

    public static bool IsZip(byte[] bytes) => bytes.Length >= 4 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K' && (bytes[2], bytes[3]) is (3, 4) or (5, 6);

    /// <summary>The bytes of the ZIP's only entry, which must be named UserDefinedList.json; any other shape is refused.</summary>
    public static byte[] Unzip(byte[] bytes)
    {
        ZipArchive archive;
        try { archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read); }
        catch (InvalidDataException error) { throw new BridgeException("DriveImportMalformed", "The ZIP archive cannot be read: " + error.Message); }
        using (archive)
        {
            var entries = archive.Entries;
            string names = string.Join(", ", entries.Take(10).Select(e => "'" + e.FullName + "'")) + (entries.Count > 10 ? ", ..." : "");
            int named = entries.Count(e => string.Equals(e.FullName, EntryName, StringComparison.OrdinalIgnoreCase));
            if (named > 1) throw new BridgeException("DriveImportZipShape", "The ZIP contains " + named + " entries named " + EntryName + "; exactly one is accepted.");
            if (entries.Count != 1 || named != 1)
                throw new BridgeException("DriveImportZipShape", "The ZIP must contain exactly one entry, named " + EntryName + " at its root; it contains " + entries.Count + " (" + names + ").");
            var entry = entries[0];
            if (entry.Length > DriveImportLimits.MaxBytes) throw new BridgeException("DriveImportTooLarge", EntryName + " expands to " + entry.Length + " bytes; at most " + DriveImportLimits.MaxBytes + " are accepted.");
            try
            {
                using var stream = entry.Open(); using var copy = new MemoryStream();
                var buffer = new byte[81920]; int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    copy.Write(buffer, 0, read);
                    if (copy.Length > DriveImportLimits.MaxBytes) throw new BridgeException("DriveImportTooLarge", EntryName + " expands beyond " + DriveImportLimits.MaxBytes + " bytes.");
                }
                return copy.ToArray();
            }
            catch (InvalidDataException error) { throw new BridgeException("DriveImportMalformed", "The ZIP entry " + EntryName + " cannot be decompressed: " + error.Message); }
        }
    }

    public static ImportParse ParseUserDefinedList(string text, string encoding, ImportSelection selection, string? zipEntry = null)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException error) { throw new BridgeException("DriveImportMalformed", "The user-defined list is not valid JSON: " + error.Message); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("UserDefinedLists", out var lists) || lists.ValueKind != JsonValueKind.Array)
                throw new BridgeException("DriveImportMalformed", "A user-defined list export is an object with a UserDefinedLists array.");
            var bodies = new List<(int List, int Index, JsonElement Row)>();
            int l = 0;
            foreach (var list in lists.EnumerateArray())
            {
                if (list.ValueKind != JsonValueKind.Object || !list.TryGetProperty("Body", out var body) || body.ValueKind != JsonValueKind.Array)
                    throw new BridgeException("DriveImportMalformed", "UserDefinedLists[" + l + "] has no Body array.");
                int r = 0;
                foreach (var row in body.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object) throw new BridgeException("DriveImportMalformed", "UserDefinedLists[" + l + "].Body[" + r + "] is not an object.");
                    bodies.Add((l, r++, row));
                }
                l++;
            }
            bool truncated = bodies.Count > DriveImportLimits.MaxRows;
            int? truncatedAt = truncated ? DriveImportLimits.MaxRows + 1 : null;
            if (truncated) bodies = bodies.Take(DriveImportLimits.MaxRows).ToList();
            // Axes: drive objects in order of first appearance.
            var axes = new List<ImportAxis>();
            foreach (var (_, _, row) in bodies)
            {
                string axis = Axis(row);
                if (!axes.Any(a => a.Name == axis)) axes.Add(new ImportAxis(axis, "driveObject", "DoName", null));
            }
            if (axes.Count == 0) axes.Add(new ImportAxis(Text(root, "DOClass") ?? "drive object", "driveObject", "DoName", null));
            var selected = DriveImportAxes.SelectAxis(axes, selection, "user-defined list");
            var rows = new List<ImportedRow>(); var skipped = new List<ImportSkip>();
            var indexed = new HashSet<string>(bodies.Where(b => Axis(b.Row) == selected.Name && !string.IsNullOrEmpty(Text(b.Row, "ParameterIndex")))
                .Select(b => Text(b.Row, "ParameterNumber") ?? ""), StringComparer.Ordinal);
            int ordinal = 0;
            foreach (var (list, index, row) in bodies)
            {
                int line = ++ordinal;
                string column = "UserDefinedLists[" + list + "].Body[" + index + "]";
                string? number = Text(row, "ParameterNumber"), parameterIndex = Text(row, "ParameterIndex"), bit = Text(row, "ParameterBit");
                string label = "p" + number + (string.IsNullOrEmpty(parameterIndex) ? "" : "[" + parameterIndex + "]") + (string.IsNullOrEmpty(bit) ? "" : "." + bit);
                var name = number is null ? null : DriveImportText.Name(label, false);
                if (name is null) { skipped.Add(new(line, "unrecognizedName", column + " has no numeric ParameterNumber, ParameterIndex and ParameterBit ('" + label + "').", label, column)); continue; }
                if (Axis(row) != selected.Name) { skipped.Add(new(line, "outsideSelectedAxis", name.Text + " belongs to drive object '" + Axis(row) + "', not the selected '" + selected.Name + "'.", name.Text, column, Text(row, "UserDefinedValue"))); continue; }
                string raw = Text(row, "UserDefinedValue") ?? "";
                bool rootRow = row.TryGetProperty("RootRow", out var rootValue) && rootValue.ValueKind == JsonValueKind.True;
                if (rootRow && string.IsNullOrEmpty(parameterIndex) && indexed.Contains(number!))
                { skipped.Add(new(line, "rootRow", name.Text + " is the root row of an indexed parameter; its indexed rows carry the values.", name.Text, column + ".UserDefinedValue", raw.Length == 0 ? null : raw)); continue; }
                if (raw.Trim().Length == 0) { skipped.Add(new(line, "emptyValue", "No UserDefinedValue for " + name.Text + ".", name.Text, column + ".UserDefinedValue")); continue; }
                if (DriveImportText.Bico(raw) is string source)
                { skipped.Add(new(line, "bicoReference", name.Text + " holds the BICO source '" + source + "'; drive_parameter_set writes scalar values only.", name.Text, column + ".UserDefinedValue", raw)); continue; }
                var (value, kind, normalization) = DriveImportText.Value(raw, false);
                rows.Add(new ImportedRow(name, value, kind, raw, normalization, line, column + ".UserDefinedValue", null, selected.Name));
            }
            return new ImportParse
            {
                Format = Format,
                Encoding = encoding,
                ZipEntry = zipEntry,
                Axes = axes,
                SelectedAxis = selected,
                Rows = rows,
                Skipped = skipped,
                DeviceType = Text(root, "DeviceType"),
                FirmwareVersion = Text(root, "FirmwareVersion"),
                DoClass = Text(root, "DOClass"),
                DataRows = bodies.Count,
                Truncated = truncated,
                TruncatedAtRow = truncatedAt
            };
        }
    }

    // A drive object is named by DoName, else by DoNumber.
    private static string Axis(JsonElement row) => Text(row, "DoName") is { Length: > 0 } name ? name : Text(row, "DoNumber") is { Length: > 0 } number ? "DO" + number : "";

    /// <summary>A string, number or boolean property as text; null when absent or null.</summary>
    private static string? Text(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => throw new BridgeException("DriveImportMalformed", property + " must be a string, number or boolean.")
        };
    }
}
