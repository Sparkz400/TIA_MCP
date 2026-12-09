using System.Text.Json.Nodes;

namespace TiaMcp.Core.Drives.Import;

/// <summary>The arguments of drive_parameter_import_preview.</summary>
public sealed record DriveImportRequest(string UploadRef, string Format = DriveParameterImport.Auto, string? SourceDriveName = null, string? ReferenceDriveName = null,
    string? HardwarePath = null, int? DriveObjectNumber = null, int? DriveObjectIndex = null, string? ProjectName = null, bool Handoff = false, int Offset = 0, int MaxItems = 200,
    IReadOnlyList<DriveImportTarget>? Targets = null);

/// <summary>drive_parameter_import_preview: reads one committed upload, parses it, pages its rows and skips, optionally pre-checks the page's rows
/// against one drive object through drive_observe (read-only) and optionally emits the drive_parameter_set hand-off; with targets it checks several
/// drive objects and hands off one batch (<see cref="DriveParameterImportBatch"/>). Writes nothing: the upload store already retains the original
/// bytes with their SHA-256.</summary>
public static class DriveParameterImportPreview
{
    public static async Task<JsonObject> PreviewUpload(string artifactsRoot, IBridgeClient? bridge, DriveImportRequest request, CancellationToken cancellationToken)
    {
        if (request.Targets is not null)
        {
            DriveParameterImportBatch.Validate(request, request.Targets);
            var (batchBytes, batchSource) = Read(artifactsRoot, request.UploadRef);
            return await DriveParameterImportBatch.PreviewTargets(batchBytes, batchSource, bridge, request, request.Targets, cancellationToken);
        }
        bool target = request.HardwarePath is not null;
        if (!target && (request.DriveObjectNumber is not null || request.DriveObjectIndex is not null || request.ProjectName is not null))
            throw new BridgeException("InvalidRequest", "driveObjectNumber, driveObjectIndex and projectName select a target and need hardwarePath.");
        if (target && (request.DriveObjectNumber is null) == (request.DriveObjectIndex is null))
            throw new BridgeException("InvalidRequest", "A target pre-check needs hardwarePath and exactly one of driveObjectNumber and driveObjectIndex.");
        if (request.Handoff && request.MaxItems > DriveParameterImportTarget.MaxHandoffRows)
            throw new BridgeException("InvalidRequest", "With handoff, maxItems is at most " + DriveParameterImportTarget.MaxHandoffRows + " (drive_parameter_set's row limit); page with offset.");
        var (bytes, source) = Read(artifactsRoot, request.UploadRef);
        var parse = DriveParameterImport.ParseExport(bytes, request.Format, new ImportSelection(request.SourceDriveName, request.ReferenceDriveName));
        var preview = DriveParameterImport.Preview(parse, source, request.Offset, request.MaxItems);
        var page = parse.Rows.Skip(request.Offset).Take(request.MaxItems).ToList();
        JsonObject? assessment = null;
        if (target && page.Count > 0)
        {
            if (bridge is null) throw new BridgeException("UnsupportedCapability", "A target pre-check needs the engineering worker.");
            var observed = await DriveParameterImportTarget.Observe(bridge, request.HardwarePath!, request.ProjectName, request.DriveObjectNumber, request.DriveObjectIndex,
                page.Select(r => r.Parameter.Number).Distinct().Order().ToArray(), cancellationToken);
            assessment = DriveParameterImportTarget.Assess(page, observed, parse);
        }
        else if (target) preview["warnings"]!.AsArray().Add((JsonNode)new JsonObject { ["code"] = "targetNotChecked", ["message"] = "This page has no imported row; the target was not read." });
        preview["targetChecked"] = assessment is not null;
        preview["target"] = assessment;
        preview["handoff"] = request.Handoff ? DriveParameterImportTarget.Handoff(page, assessment) : null;
        return preview;
    }

    /// <summary>The committed upload's bytes (at most 8 MiB, SHA-256 checked) and the preview's source object.</summary>
    private static (byte[] Bytes, JsonObject Source) Read(string artifactsRoot, string uploadRef)
    {
        var upload = new ArtifactUploadStore(artifactsRoot).ResolveCommitted(uploadRef);
        long length = new FileInfo(upload.Path).Length;
        if (length > DriveImportLimits.MaxBytes)
            throw new BridgeException("DriveImportTooLarge", "The upload has " + length + " bytes; at most " + DriveImportLimits.MaxBytes + " (8 MiB) are accepted.");
        byte[] bytes = ProjectReviewStore.ReadArtifact(artifactsRoot, new JsonObject { ["path"] = upload.Path, ["sha256"] = upload.Sha256 }, DriveImportLimits.MaxBytes);
        return (bytes, new JsonObject { ["artifactRef"] = uploadRef, ["fileName"] = upload.FileName, ["sha256"] = upload.Sha256, ["bytes"] = bytes.Length });
    }
}
