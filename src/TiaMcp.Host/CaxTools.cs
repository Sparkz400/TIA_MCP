using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;
using TiaMcp.Core.AutomationMl;

namespace TiaMcp.Host;

public sealed partial class TiaTools
{
    [McpServerTool(Name = "cax_export", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Export the open project, or one exact device by hardwarePath (a device_inventory device path, e.g. /projects/P/ungrouped/Station), through Siemens CaxProvider into a new AML file with SHA-256, the native transfer messages (maxItems; all in the retained log) and an AutomationML record for review_page/cax_import. itemName and/or attributeQuery search the AML: attributes (value, unit, RefSemantic) of matching elements and their children, maxAttributes 1..5000. Does not save or change the project; unsaved in-memory edits are exported.")]
    public async Task<CallToolResult> CaxExport(CancellationToken cancellationToken, string? hardwarePath = null, string? projectName = null, int maxItems = 500,
        string? itemName = null, string? attributeQuery = null, int maxAttributes = CaxItemAttributes.DefaultAttributes)
    {
        bool search = itemName is not null || attributeQuery is not null;
        if (search)
        {
            // Refuse a malformed search before the native export runs.
            try { CaxItemAttributes.RequireTerms(itemName, attributeQuery); CaxItemAttributes.AttributeLimit(maxAttributes); }
            catch (BridgeException error) { return ToolResult.Error(error.Code, error.Message, nativeAccessAttempted: false); }
        }
        var result = await Call("cax_export", new { projectName, hardwarePath, maxItems = Limit(maxItems), artifactDirectory = ExportDirectory }, cancellationToken);
        if (result.StructuredContent is not JsonElement content) return result;
        if (result.IsError == true)
        {
            // Siemens can report errors (for example for a module it does not exchange) and still write the AML: search it anyway,
            // beside the unchanged refusal, since finding what the export holds is the point of a search.
            if (!search) return result;
            var failure = JsonNode.Parse(content.GetRawText())!.AsObject();
            if (failure["error"]?["details"] is JsonObject details && details["artifact"]?["path"] is JsonValue written)
                details["itemAttributes"] = SearchExport(() => new ArtifactStore(options.ArtifactsDirectory).ResolveChecked(written.GetValue<string>()), itemName, attributeQuery, maxAttributes);
            return Result(failure.ToJsonString(BridgeProtocol.Json), true);
        }
        var json = JsonNode.Parse(content.GetRawText())!.AsObject();
        string? amlPath = null;
        try
        {
            string path = json["artifact"]!["path"]!.GetValue<string>(), sha256 = json["artifact"]!["sha256"]!.GetValue<string>();
            amlPath = new ArtifactStore(options.ArtifactsDirectory).ResolveChecked(path); // Artifact-root and link boundary before the Host opens a native file.
            json["automationml"] = JsonSerializer.SerializeToNode(new AutomationMlWorkflowStore(options.ArtifactsDirectory, options.LibraryLimits).InspectFile(path, sha256), BridgeProtocol.Json);
        }
        catch (Exception error) when (error is BridgeException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // The native export and its hashes stay valid; only the store publication failed.
            json["automationml"] = new JsonObject
            {
                ["error"] = new JsonObject
                {
                    ["code"] = (error as BridgeException)?.Code ?? "AutomationMlWorkflowFailed",
                    ["message"] = error is BridgeException ? error.Message : "AutomationML publication failed. The native export is retained."
                }
            };
        }
        if (search)
            json["itemAttributes"] = SearchExport(() => amlPath ?? throw new BridgeException("ArtifactUnavailable", "The exported AML file could not be resolved inside the artifact root."),
                itemName, attributeQuery, maxAttributes);
        return Result(json.ToJsonString(BridgeProtocol.Json), false);
    }

    // Streamed separately from the 8 MiB-bounded publication, so a large station export can still be searched; a failure is
    // reported in place and leaves the export valid.
    private static JsonNode SearchExport(Func<string> resolve, string? itemName, string? attributeQuery, int maxAttributes)
    {
        try { return JsonSerializer.SerializeToNode(CaxItemAttributes.ExtractFile(resolve(), itemName, attributeQuery, maxAttributes), BridgeProtocol.Json)!; }
        catch (Exception error) when (error is BridgeException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new JsonObject
            {
                ["error"] = new JsonObject
                {
                    ["code"] = (error as BridgeException)?.Code ?? "AutomationMlWorkflowFailed",
                    ["message"] = error is BridgeException ? error.Message : "The exported AML file could not be read. The native export is retained."
                }
            };
        }
    }

    // The worker reads the AML file by path; resolve it at the Host trust boundary to a retained record or a file inside the artifact root.
    private JsonElement CaxImportPayload(JsonElement payload)
    {
        var args = JsonNode.Parse(ObjectArguments(payload).GetRawText())!.AsObject();
        try
        {
            if (args["amlRef"] is not null)
            {
                if (args["path"] is not null || args["expectedSha256"] is not null) throw new BridgeException("InvalidRequest", "Use amlRef, or path plus expectedSha256, not both.");
                var (path, sha256) = new AutomationMlWorkflowStore(options.ArtifactsDirectory, options.LibraryLimits).ResolveDocument(args["amlRef"]!.GetValue<string>());
                args["path"] = path; args["expectedSha256"] = sha256;
            }
            else
            {
                string path = args["path"]?.GetValue<string>() ?? throw new BridgeException("InvalidRequest", "cax_import requires amlRef, or path plus expectedSha256.");
                args["path"] = new ArtifactStore(options.ArtifactsDirectory).ResolveChecked(path);
            }
        }
        catch (InvalidOperationException) { throw new BridgeException("InvalidRequest", "amlRef and path must be strings."); }
        return JsonSerializer.SerializeToElement(args, BridgeProtocol.Json);
    }
}
