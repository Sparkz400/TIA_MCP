using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;

namespace TiaMcp.Host;

public sealed partial class TiaTools
{
    [McpServerTool(Name = "hmi_classic_screen_capture", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Capture all regular screens, screen templates and pop-up screens of one exact Classic RT Advanced HMI under exclusive access. Request: projectPath, target identity (or hmiPath alone), optional includeTags=false or tagReferences, includeTemplates=true (slide-ins for hmi_classic_tag_references). Optional area:{plcPath,blockFolderPath,...} also collects up to 64 PLC blocks, types and HMI members; inconsistent blocks return CompileRequired (the plc_compile route). Returns contentHash and hashed artifacts. No compilation or project mutation; runtime behavior unverified.")]
    public async Task<CallToolResult> HmiClassicScreenCapture(JsonElement request, CancellationToken cancellationToken,
        [Description("summary (default): contentHash, capture receipt, identity, counts and each screen's path below identity.hmiPath (screenPath = identity.hmiPath + path). full: the per-screen artifact maps inline.")] string? detail = null)
    {
        if (detail is not (null or "summary" or "full")) throw new McpException("detail must be summary or full.");
        var result = await Call("hmi_classic_screen_capture", HmiArguments(request), cancellationToken);
        if (detail == "full" || result.IsError == true || result.StructuredContent is not JsonElement { ValueKind: JsonValueKind.Object } content) return result;
        var summary = TiaMcp.Core.Engineering.ClassicScreenSummary.Capture(System.Text.Json.Nodes.JsonNode.Parse(content.GetRawText()))!;
        return Result(summary.ToJsonString(BridgeProtocol.Json), false);
    }

    [McpServerTool(Name = "hmi_classic_screen_compose", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Compose a Classic screen from hashed capture artifacts, without changing TIA. Request: capture {path,sha256}, screenPath, optional removeItems, layers, components copied from source screens (attributes, tagReplacements, texts, captions, interfaceValues, eventParameters, visibility) and station: a device view of panels and rows cloned from captured prototypes, bound to leaf members of one captured structured tag. Returns XML, inert HTML preview and layout findings for change_prepare. No script/runtime execution or inferred array indices; unsupported shapes refuse.")]
    public Task<CallToolResult> HmiClassicScreenCompose(JsonElement request, CancellationToken cancellationToken)
        => Call("hmi_classic_screen_compose", HmiArguments(request), cancellationToken);

    [McpServerTool(Name = "hmi_classic_tag_references", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Find and plan repairs of broken tag references in a Classic RT Advanced HMI from a capture receipt (capture with includeTemplates=true and all tag tables), without TIA access. mode=report: open-link tag names (Tag and function-list Value links) of screens, templates, pop-ups and slide-ins that do not resolve against the native tag export, with locations, counts and unapplied candidates. mode=rename with renames {oldName:newName}: rewrites only those link names in regular screens and returns hmi_classic_screen_edit batches bounded by count and request bytes.")]
    public Task<CallToolResult> HmiClassicTagReferences(JsonElement request, CancellationToken cancellationToken)
        => Call("hmi_classic_tag_references", HmiArguments(request), cancellationToken);

    [McpServerTool(Name = "hmi_classic_tag_tables", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read named tag tables of one exact Classic HMI from their native exports only; unlike hmi_classic_screen_capture it exports no screens and no other tables. Request: projectPath, target identity, one of tableNames (exact), tablePrefix or allTables:true (at most 64 tables; above that it refuses with all names), optional tagNames, maxBytes. Per table: hashed export artifact and each tag's name, connection, plcTag, dataType, acquisitionCycle and flattened member paths; detailArtifact holds all. Unknown names refuse before export. No project change.")]
    public Task<CallToolResult> HmiClassicTagTables(JsonElement request, CancellationToken cancellationToken)
        => Call("hmi_classic_tag_tables", HmiArguments(request), cancellationToken);

    [McpServerTool(Name = "hmi_content_fingerprint", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read the HMI native-content hash that change_prepare needs as expectedContentHash, without preparing a change. request: target (exact HMI identity from hmi_inspect), kind (the HMI change kind to prepare; the hash depends on it), operation (for hmi_classic_import). Runs the same preservation capture as change_prepare (can take minutes). Returns contentHash, usableAsExpectedContentHash, complete and missingCoverage. Nothing is changed or saved.")]
    public Task<CallToolResult> HmiContentFingerprint(JsonElement request, CancellationToken cancellationToken)
        => Call("hmi_content_fingerprint", HmiArguments(request), cancellationToken);

    [McpServerTool(Name = "hmi_inspect", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Inspect bounded native HMI sections (schema tia://contracts/hmi-inspection.v1.schema.json): devices, connections, tags, screens, items, alarms, scripts, resources, or model (typed Unified readback). Use exact hmiPath/family and objectPath from discovery; names are not identities. Never executes project code. Smaller output: excludeSystem:true, modelRoots, rowMode=compact. Page with limit (max 1000) and nextOffset, same expectedMetadataRevision, until null.")]
    public Task<CallToolResult> HmiInspect(JsonElement request, CancellationToken cancellationToken)
        => Call("hmi_inspect", HmiArguments(request), cancellationToken);

    [McpServerTool(Name = "hmi_references", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read bounded HMI relationships and native evidence for exact target identities. Dynamic references, ambiguous names and incomplete PLC mappings stay unresolved and cannot authorize rewiring. Does not execute scripts or connect online.")]
    public Task<CallToolResult> HmiReferences(JsonElement request, CancellationToken cancellationToken)
        => Call("hmi_references", HmiArguments(request), cancellationToken);

    [McpServerTool(Name = "hmi_capabilities", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Report optional Classic and Unified V21 installation/API evidence, bridge implementation, qualification gates and current target availability separately. Installation alone does not establish a license, access or native qualification.")]
    public Task<CallToolResult> HmiCapabilities(JsonElement request, CancellationToken cancellationToken)
        => Call("hmi_capabilities", ObjectArguments(request), cancellationToken);

    private System.Text.Json.Nodes.JsonObject HmiArguments(JsonElement request)
    {
        var result = System.Text.Json.Nodes.JsonNode.Parse(ObjectArguments(request).GetRawText())!.AsObject();
        result["artifactDirectory"] = Path.Combine(options.ArtifactsDirectory, "hmi");
        return result;
    }

    private System.Text.Json.Nodes.JsonObject ClassicScreenArtifactPayload(JsonElement payload)
    {
        var result = System.Text.Json.Nodes.JsonNode.Parse(payload.GetRawText())!.AsObject();
        var members = new List<System.Text.Json.Nodes.JsonObject> { result };
        if (result.ContainsKey("additionalScreens"))
        {
            if (result["additionalScreens"] is not System.Text.Json.Nodes.JsonArray extra || extra.Count is < 1 or > 7
                || extra.Any(x => x is not System.Text.Json.Nodes.JsonObject))
                throw new ArgumentException("additionalScreens must contain 1 to 7 screen objects.");
            members.AddRange(extra.Select(x => x!.AsObject()));
        }
        if (members.Count > 8) throw new ArgumentException("A screen batch is bounded to eight members.");
        var store = new ArtifactStore(options.ArtifactsDirectory);
        foreach (var member in members)
        {
            if (!member.ContainsKey("xmlArtifact")) continue;
            if (member.ContainsKey("xml") || member["xmlArtifact"] is not System.Text.Json.Nodes.JsonObject artifact
                || (artifact.Count != 2 && (artifact.Count != 3 || !artifact.ContainsKey("bytes")))
                || artifact["path"] is not System.Text.Json.Nodes.JsonValue pathValue || !pathValue.TryGetValue<string>(out var inputPath)
                || artifact["sha256"] is not System.Text.Json.Nodes.JsonValue hashValue || !hashValue.TryGetValue<string>(out var expectedHash)
                || expectedHash.Length != 64 || !expectedHash.All(Uri.IsHexDigit))
                throw new ArgumentException("Use xml or xmlArtifact {path,sha256,bytes?}, never both; artifact paths and SHA-256 values must be strings.");
            if (!Path.IsPathFullyQualified(inputPath)) throw new ArgumentException("Screen artifact paths must be absolute.");
            string path = store.TryResolve(inputPath) ?? throw new BridgeException("ArtifactPathDenied", store.DeniedMessage);
            if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new ArgumentException("Screen XML artifact exceeds its byte bound.");
            store.Read(path, 0, 1); // Reuse the junction/symlink guard.
            using var stream = File.OpenRead(path);
            if (stream.Length > 8 * 1024 * 1024) throw new ArgumentException("Screen XML artifact exceeds its byte bound.");
            if (artifact.ContainsKey("bytes") && (artifact["bytes"] is not System.Text.Json.Nodes.JsonValue byteValue
                || !byteValue.TryGetValue<long>(out var expectedBytes) || expectedBytes != stream.Length))
                throw new ArgumentException("Screen XML artifact byte count differs from its retained reference.");
            var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes);
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            if (!string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Screen XML artifact changed since review.");
            member["xml"] = new System.Text.UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
            member.Remove("xmlArtifact");
        }
        return result;
    }
}
