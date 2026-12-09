using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;
using TiaMcp.Core.Inventory;

namespace TiaMcp.Host;

// #366: one device, drive and network identity inventory across many unopened project files, with a retained report.
public sealed partial class TiaTools
{
    [McpServerTool(Name = "project_estate_inventory", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Inventory many unopened .ap21/.zap21 project files in an owned, empty TIA (tia_start): projects [absolute paths] and/or folder + extensions (default [.ap21]) + recursive. Per project: devices with head module order number/type/firmware, SINAMICS drives (typed identity, drive object numbers), IP/PROFINET name per interface; commissioning interfaces excluded by classification. Firmware native or flagged firmwareInferred. Opened read-only, never saved or upgraded, no UMAC login. Failures are rows. Retained JSON (format=csv adds CSV) with sha256; page by reportId, section, projectIndex.")]
    public async Task<CallToolResult> ProjectEstateInventory(JsonElement request, CancellationToken cancellationToken)
    {
        try
        {
            var args = JsonNode.Parse(ObjectArguments(request).GetRawText())!.AsObject();
            var runner = new EstateInventoryRunner(bridge, options.ArtifactsDirectory);
            var result = EstateInventory.IsPageRequest(args)
                ? runner.Page(EstateInventory.ParsePageRequest(args))
                : await runner.RunAsync(EstateInventory.ParseRequest(args), cancellationToken);
            return Result(result.ToJsonString(BridgeProtocol.Json), false);
        }
        catch (BridgeException error) { return Failure(error); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return Failure(new BridgeException("EstateInventoryFailed", error.Message)); }
    }
}
