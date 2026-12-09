using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core.Drives.Import;

namespace TiaMcp.Host;

// #359: parse an uploaded drive parameter export into reviewable rows; the optional target pre-check reads through drive_observe.
public sealed partial class TiaTools
{
    [McpServerTool(Name = "drive_parameter_import_preview", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Parse an uploaded drive parameter export (uploadRef) into reviewable rows; writes nothing. format: auto, compareDrivesCsv, userDefinedListJson, starterCsv, userDefinedListCsv or parameterViewCsv (TIA Portal V21). Several value columns need sourceDriveName or referenceDriveName. hardwarePath plus driveObjectNumber/driveObjectIndex, or targets (1..32), pre-checks read-only via drive_observe; handoff=true adds drive_parameter_set change_prepare arguments. offset/maxItems page rows. Details: docs/reference/tool-notes.md.")]
    public Task<CallToolResult> DriveParameterImportPreviewRead(string uploadRef, CancellationToken cancellationToken, string format = "auto", string? sourceDriveName = null,
        string? referenceDriveName = null, string? hardwarePath = null, int? driveObjectNumber = null, int? driveObjectIndex = null, string? projectName = null,
        bool handoff = false, int offset = 0, int maxItems = 200, JsonElement? targets = null) =>
        ToolResult.GuardAsync(async () => await DriveParameterImportPreview.PreviewUpload(options.ArtifactsDirectory, bridge,
            new DriveImportRequest(uploadRef, format, sourceDriveName, referenceDriveName, hardwarePath, driveObjectNumber, driveObjectIndex, projectName, handoff, offset, maxItems,
                targets is JsonElement list && list.ValueKind != JsonValueKind.Null ? DriveParameterImportBatch.ParseTargets(list) : null),
            cancellationToken), "DriveParameterImportFailed");
}
