using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Core.Drives.Import;

/// <summary>One drive object of a batch preview: the value column it takes (<paramref name="SourceDriveName"/> or
/// <paramref name="ReferenceDriveName"/>, none for a single-column file) and the drive object it is checked against.</summary>
public sealed record DriveImportTarget(string? SourceDriveName, string? ReferenceDriveName, string HardwarePath, int? DriveObjectNumber, int? DriveObjectIndex, string? ProjectName);

/// <summary>drive_parameter_import_preview with <c>targets</c>: each target selects one value column of the export (several targets may take the same
/// column) and one drive object. Every target is pre-checked read-only through drive_observe, and the hand-off is one batched drive_parameter_set
/// payload (<c>items</c>, one per drive object with ready rows) under one fingerprint check, checkpoint, compile and save. Writes nothing.</summary>
public static class DriveParameterImportBatch
{
    public const int MaxTargets = 32;
    public const int MaxTargetRows = DriveParameterImport.MaxPageItems;
    private static readonly string[] Keys = ["sourceDriveName", "referenceDriveName", "hardwarePath", "driveObjectNumber", "driveObjectIndex", "projectName"];

    /// <summary>The targets argument: an array of 1..32 objects with exactly the keys of <see cref="DriveImportTarget"/>.</summary>
    public static IReadOnlyList<DriveImportTarget> ParseTargets(JsonElement targets)
    {
        if (targets.ValueKind != JsonValueKind.Array || targets.GetArrayLength() is < 1 or > MaxTargets)
            throw new BridgeException("InvalidRequest", "targets must be an array of 1.." + MaxTargets + " objects.");
        var result = new List<DriveImportTarget>();
        int n = 0;
        foreach (var item in targets.EnumerateArray())
        {
            string at = "targets[" + n++ + "]";
            if (item.ValueKind != JsonValueKind.Object) throw new BridgeException("InvalidRequest", at + " must be an object.");
            foreach (var property in item.EnumerateObject())
                if (!Keys.Contains(property.Name, StringComparer.Ordinal))
                    throw new BridgeException("InvalidRequest", at + " has the unknown key '" + property.Name + "'; allowed: " + string.Join(", ", Keys) + ".");
            string? Text(string key)
            {
                if (!item.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
                if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString())) throw new BridgeException("InvalidRequest", at + "." + key + " must be a nonblank string.");
                return value.GetString();
            }
            int? Integer(string key)
            {
                if (!item.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number)) throw new BridgeException("InvalidRequest", at + "." + key + " must be an integer.");
                return number;
            }
            var target = new DriveImportTarget(Text("sourceDriveName"), Text("referenceDriveName"), Text("hardwarePath") ?? throw new BridgeException("InvalidRequest", at + ".hardwarePath is required."),
                Integer("driveObjectNumber"), Integer("driveObjectIndex"), Text("projectName"));
            result.Add(target);
        }
        return result;
    }

    /// <summary>Checks the request shape of a batch: no single-target arguments beside targets, exactly one handle per target, distinct drive objects.</summary>
    public static void Validate(DriveImportRequest request, IReadOnlyList<DriveImportTarget> targets)
    {
        if (request.SourceDriveName is not null || request.ReferenceDriveName is not null || request.HardwarePath is not null || request.DriveObjectNumber is not null
            || request.DriveObjectIndex is not null || request.ProjectName is not null)
            throw new BridgeException("InvalidRequest", "With targets, name the column and drive object inside each target; sourceDriveName, referenceDriveName, hardwarePath, the handles and projectName are not accepted beside them.");
        if (request.Offset != 0) throw new BridgeException("InvalidRequest", "With targets, offset must be 0; page one column with sourceDriveName and offset instead.");
        if (targets.Count is < 1 or > MaxTargets) throw new BridgeException("InvalidRequest", "targets takes 1.." + MaxTargets + " drive objects.");
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (t.SourceDriveName is not null && t.ReferenceDriveName is not null) throw new BridgeException("InvalidRequest", "targets[" + i + "]: select either sourceDriveName or referenceDriveName, not both.");
            if ((t.DriveObjectNumber is null) == (t.DriveObjectIndex is null)) throw new BridgeException("InvalidRequest", "targets[" + i + "] needs exactly one of driveObjectNumber and driveObjectIndex.");
            if (t.DriveObjectIndex is < 0) throw new BridgeException("InvalidRequest", "targets[" + i + "].driveObjectIndex must be nonnegative.");
            string key = (t.ProjectName ?? "") + "\n" + t.HardwarePath + "\n" + (t.DriveObjectNumber is int k ? "number " + k : "index " + t.DriveObjectIndex);
            if (seen.TryGetValue(key, out int first))
                throw new BridgeException("InvalidRequest", "targets[" + i + "] names the same drive object as targets[" + first + "]; drive_parameter_set takes each drive object once per batch.");
            seen[key] = i;
        }
    }

    /// <summary>The batch preview: file-level fields once, then per target its column, rows (all, at most 500), up to 500 skipped rows, the read-only
    /// pre-check and, with handoff, the batched drive_parameter_set payload.</summary>
    public static async Task<JsonObject> PreviewTargets(byte[] bytes, JsonObject source, IBridgeClient? bridge, DriveImportRequest request, IReadOnlyList<DriveImportTarget> targets,
        CancellationToken cancellationToken)
    {
        Validate(request, targets);
        var parses = new Dictionary<(string?, string?), ImportParse>();
        var selected = new List<ImportParse>();
        for (int i = 0; i < targets.Count; i++)
        {
            var key = (targets[i].SourceDriveName, targets[i].ReferenceDriveName);
            if (!parses.TryGetValue(key, out var parse))
            {
                try { parse = DriveParameterImport.ParseExport(bytes, request.Format, new ImportSelection(key.SourceDriveName, key.ReferenceDriveName)); }
                catch (BridgeException error) when (error.Code is "DriveImportAxisAmbiguous" or "DriveImportAxisNotFound" or "InvalidRequest")
                { throw new BridgeException(error.Code, "targets[" + i + "]: " + error.Message); }
                parses[key] = parse;
            }
            if (parse.Rows.Count > MaxTargetRows)
                throw new BridgeException("InvalidRequest", "targets[" + i + "] selects " + parse.Rows.Count + " imported rows from column " + parse.SelectedAxis.Column + "; a batch target takes at most " +
                    MaxTargetRows + ". Preview that column alone with sourceDriveName or referenceDriveName and offset paging.");
            selected.Add(parse);
        }
        var file = selected[0];
        var entries = new JsonArray(); var digests = new JsonArray(); var warnings = new JsonArray(); var assessments = new List<JsonObject?>();
        for (int i = 0; i < targets.Count; i++)
        {
            var target = targets[i]; var parse = selected[i];
            var single = DriveParameterImport.Preview(parse, source.DeepClone().AsObject(), 0, DriveParameterImport.MaxPageItems);
            JsonObject? assessment = null;
            if (parse.Rows.Count > 0)
            {
                if (bridge is null) throw new BridgeException("UnsupportedCapability", "A target pre-check needs the engineering worker.");
                var observed = await DriveParameterImportTarget.Observe(bridge, target.HardwarePath, target.ProjectName, target.DriveObjectNumber, target.DriveObjectIndex,
                    parse.Rows.Select(r => r.Parameter.Number).Distinct().Order().ToArray(), cancellationToken);
                assessment = DriveParameterImportTarget.Assess(parse.Rows, observed, parse);
            }
            else warnings.Add((JsonNode)new JsonObject { ["code"] = "targetNotChecked", ["message"] = "targets[" + i + "]: column " + parse.SelectedAxis.Column + " has no imported row; the drive object was not read." });
            assessments.Add(assessment);
            var selection = new JsonObject { ["sourceDriveName"] = target.SourceDriveName, ["referenceDriveName"] = target.ReferenceDriveName };
            var handle = new JsonObject { ["hardwarePath"] = target.HardwarePath, ["projectName"] = target.ProjectName };
            if (target.DriveObjectNumber is int number) handle["driveObjectNumber"] = number; else handle["driveObjectIndex"] = target.DriveObjectIndex;
            digests.Add((JsonNode)new JsonObject { ["selection"] = selection.DeepClone(), ["driveObject"] = handle.DeepClone(), ["digest"] = single["digest"]!.DeepClone() });
            entries.Add((JsonNode)new JsonObject
            {
                ["index"] = i,
                ["selection"] = selection,
                ["driveObject"] = handle,
                ["selectedAxis"] = single["selectedAxis"]!.DeepClone(),
                ["summary"] = single["summary"]!.DeepClone(),
                ["digest"] = single["digest"]!.DeepClone(),
                ["totalRows"] = single["totalRows"]!.DeepClone(),
                ["totalSkipped"] = single["totalSkipped"]!.DeepClone(),
                ["nextSkippedOffset"] = parse.Skipped.Count > DriveParameterImport.MaxPageItems ? DriveParameterImport.MaxPageItems : null,
                ["rows"] = single["rows"]!.DeepClone(),
                ["skipped"] = single["skipped"]!.DeepClone(),
                ["warnings"] = single["warnings"]!.DeepClone(),
                ["targetChecked"] = assessment is not null,
                ["target"] = assessment
            });
        }
        var canonical = new JsonObject { ["schemaVersion"] = DriveParameterImport.SchemaVersion, ["mode"] = "batch", ["sourceSha256"] = source["sha256"]!.DeepClone(), ["targets"] = digests };
        var file0 = DriveParameterImport.Preview(file, source.DeepClone().AsObject(), 0, 1);
        return new JsonObject
        {
            ["schemaVersion"] = DriveParameterImport.SchemaVersion,
            ["mode"] = "batch",
            ["source"] = source,
            ["format"] = file.Format,
            ["encoding"] = file.Encoding,
            ["separator"] = file.Separator,
            ["zipEntry"] = file.ZipEntry,
            ["starterMarker"] = file0["starterMarker"]?.DeepClone(),
            ["metadata"] = file0["metadata"]!.DeepClone(),
            ["axes"] = file0["axes"]!.DeepClone(),
            ["truncated"] = file.Truncated,
            ["truncatedAtRow"] = file.TruncatedAtRow,
            ["digest"] = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical, BridgeProtocol.Json))),
            ["targets"] = entries,
            ["warnings"] = warnings,
            ["targetChecked"] = assessments.Any(a => a is not null),
            ["handoff"] = request.Handoff ? Handoff(assessments) : null,
            ["nativeWrite"] = false,
            ["valuesValidated"] = false,
            ["note"] = "Parsing is not validation and not a native write. Each target was read through drive_observe only; only change_prepare/change_apply of drive_parameter_set writes."
        };
    }

    /// <summary>One batched drive_parameter_set payload: an item per target with ready rows (observed values as expected), in target order.
    /// Rows that are not ready are excluded with their target index; targets without a ready row are listed and left out of the batch.</summary>
    public static JsonObject Handoff(IReadOnlyList<JsonObject?> assessments)
    {
        var items = new JsonArray(); var excluded = new JsonArray(); var without = new JsonArray(); var itemTargets = new JsonArray();
        for (int i = 0; i < assessments.Count; i++)
        {
            if (assessments[i] is not JsonObject assessment) { without.Add((JsonNode)JsonValue.Create(i)); continue; }
            int ready = assessment["rows"]!.AsArray().Count(r => (string?)r?["status"] == "ready");
            if (ready > DriveParameterImportTarget.MaxHandoffRows)
                throw new BridgeException("InvalidRequest", "targets[" + i + "] has " + ready + " ready rows; drive_parameter_set takes at most " + DriveParameterImportTarget.MaxHandoffRows +
                    " per drive object. Run the preview without handoff to review them, then hand that column off page by page with sourceDriveName or referenceDriveName, offset and maxItems <= 200.");
            var single = DriveParameterImportTarget.Handoff([], assessment);
            foreach (var row in single["excluded"]!.AsArray().OfType<JsonObject>())
            {
                var copy = new JsonObject { ["target"] = i };
                foreach (var (key, value) in row) copy[key] = value?.DeepClone();
                excluded.Add((JsonNode)copy);
            }
            if (single["changePrepare"] is JsonObject prepare) { items.Add(prepare["payload"]!.DeepClone()); itemTargets.Add((JsonNode)JsonValue.Create(i)); }
            else without.Add((JsonNode)JsonValue.Create(i));
        }
        return new JsonObject
        {
            ["kind"] = "drive_parameter_set",
            ["complete"] = items.Count > 0,
            ["changePrepare"] = items.Count > 0 ? new JsonObject { ["kind"] = "drive_parameter_set", ["payload"] = new JsonObject { ["items"] = items } } : null,
            ["itemTargets"] = itemTargets,
            ["excluded"] = excluded,
            ["targetsWithoutRows"] = without,
            ["missing"] = new JsonArray(),
            ["note"] = items.Count > 0
                ? "Review, then call change_prepare with changePrepare: one drive_parameter_set batch (items, one per drive object) under one fingerprint check, checkpoint, compile and save; every item is rechecked natively and one refused item refuses the whole change. Nothing was written."
                : "No target has a row that is ready to write; see excluded and targetsWithoutRows."
        };
    }
}
