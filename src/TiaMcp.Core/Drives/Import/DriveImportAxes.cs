namespace TiaMcp.Core.Drives.Import;

/// <summary>Axis selection and the duplicate rule shared by every format.</summary>
internal static class DriveImportAxes
{
    /// <summary>The one axis to import. A file with several axes needs an explicit selection, as the reference tool asks for one.</summary>
    internal static ImportAxis SelectAxis(IReadOnlyList<ImportAxis> axes, ImportSelection selection, string format)
    {
        if (axes.Count == 0) throw new BridgeException("DriveImportMalformed", "The " + format + " file has no value column.");
        string list = string.Join(", ", axes.Select(a => a.Kind + " '" + a.Name + "'"));
        if (selection.SourceDriveName is not null && selection.ReferenceDriveName is not null)
            throw new BridgeException("InvalidRequest", "Select either sourceDriveName or referenceDriveName, not both.");
        if (selection.ReferenceDriveName is string reference)
        {
            var found = axes.Where(a => a.Kind == "reference" && a.Name == reference).ToArray();
            return found.Length == 1 ? found[0] : throw new BridgeException("DriveImportAxisNotFound",
                "No single reference column '" + reference + "' in the " + format + " file; its value columns are: " + list + ".");
        }
        if (selection.SourceDriveName is string source)
        {
            var found = axes.Where(a => a.Kind != "reference" && a.Name == source).ToArray();
            return found.Length == 1 ? found[0] : throw new BridgeException("DriveImportAxisNotFound",
                "No single value column '" + source + "' in the " + format + " file; its value columns are: " + list + ".");
        }
        return axes.Count == 1 ? axes[0] : throw new BridgeException("DriveImportAxisAmbiguous",
            "The " + format + " file has " + axes.Count + " value columns (" + list + "); select one with sourceDriveName or referenceDriveName.");
    }

    /// <summary>Repeated names: equal values keep the first row (later ones skip as duplicate); different values remove every row of that
    /// name (each skips as duplicateConflict), so neither value is chosen silently.</summary>
    internal static void Deduplicate(List<ImportedRow> rows, List<ImportSkip> skipped)
    {
        var groups = rows.GroupBy(r => r.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).ToArray();
        if (groups.Length == 0) return;
        var drop = new HashSet<ImportedRow>(ReferenceEqualityComparer.Instance);
        foreach (var group in groups)
        {
            var all = group.ToArray();
            string where = string.Join(", ", all.Select(r => "row " + r.SourceRow + " = '" + r.Value + "'"));
            if (all.Select(r => r.Value).Distinct(StringComparer.Ordinal).Count() == 1)
                foreach (var row in all.Skip(1)) { drop.Add(row); skipped.Add(new(row.SourceRow, "duplicate", "Repeats " + row.Name + " of row " + all[0].SourceRow + " with the same value; the first row is kept.", row.Name, row.SourceColumn, row.RawValue)); }
            else
                foreach (var row in all) { drop.Add(row); skipped.Add(new(row.SourceRow, "duplicateConflict", row.Name + " appears with different values (" + where + "); no value is imported for it.", row.Name, row.SourceColumn, row.RawValue)); }
        }
        rows.RemoveAll(drop.Contains);
        var ordered = skipped.OrderBy(s => s.Row).ToList(); // stable: rows keep their category order
        skipped.Clear(); skipped.AddRange(ordered);
    }
}
