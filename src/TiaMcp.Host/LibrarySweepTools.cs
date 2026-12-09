using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;
using TiaMcp.Core.Libraries;

namespace TiaMcp.Host;

// #365: one reference library against many unopened projects and libraries in one bounded run, with a retained report.
public sealed partial class TiaTools
{
    [McpServerTool(Name = "library_compare_sweep", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Compare one reference library (referenceLibraryId from library_open) against many unopened .ap21/.al21/.zal21 files in an owned TIA (tia_start) with no project open: inputs [absolute paths] and/or folder+pattern. Each is compared as library_compare from an owned working copy, closed and deleted; originals are never opened, saved, compiled or upgraded. Failed inputs are rows; the sweep continues. Bounds: maxInputs 1..500, rowBudget 1..50000, maxSeconds. Retains a JSON (report=csv adds CSV) report with sha256 and bytes; page rows with reportId, section, inputIndex, rowOffset.")]
    public async Task<CallToolResult> LibraryCompareSweep(JsonElement request, CancellationToken cancellationToken)
    {
        try
        {
            var args = JsonNode.Parse(ObjectArguments(request).GetRawText())!.AsObject();
            var runner = new LibrarySweepRunner(bridge, options.ArtifactsDirectory);
            var result = LibrarySweep.IsPageRequest(args)
                ? runner.Page(LibrarySweep.ParsePageRequest(args))
                : await runner.RunAsync(LibrarySweep.ParseRequest(args), cancellationToken);
            return Result(result.ToJsonString(BridgeProtocol.Json), false);
        }
        catch (BridgeException error) { return Failure(error); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return Failure(new BridgeException("LibrarySweepFailed", error.Message)); }
    }
}
