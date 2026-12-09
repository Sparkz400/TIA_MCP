using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;

namespace TiaMcp.Host;

// The probe of the explicitly non-public AdvancedParameters drive composition (#369). Registered only when the Host is started
// with --enable-non-public-composition (off by default); each call also passes NonPublicCompositionGate here and in the bridge
// chain, and the worker refuses without the same option. drive_observe reads named parameters through the same fallback
// (advancedParameters with allowNonPublicComposition: true).
[McpServerToolType]
public sealed class NonPublicCompositionTools(IBridgeClient bridge, HostOptions options)
{
    internal const string Experimental = " NON-PUBLIC and experimental: the composition name AdvancedParameters is not in the V21 Openness SDK metadata and may break with any TIA Portal or Startdrive update.";

    [McpServerTool(Name = "drive_advanced_parameters_probe", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Per offline drive object (one hardwarePath or every drive): is GetComposition(\"AdvancedParameters\") available, absent or an error, with the exact reason; when available, its Count and which parameterNames Find finds. Reads no value, writes nothing; drive_observe advancedParameters reads values. Rows carry provenance nonPublicComposition." + Experimental)]
    public Task<CallToolResult> Probe(CancellationToken cancellationToken, string? hardwarePath = null, string? projectName = null,
        [Description("Exact names to look up, e.g. p307[0], p972 (1..64; no Safety Integrated p9300..p10999).")] string[]? parameterNames = null, int maxItems = 500)
        => Call(NonPublicCompositionGate.ProbeOperation, new { hardwarePath, projectName, parameterNames, maxItems = Limit(maxItems) }, cancellationToken);

    private async Task<CallToolResult> Call(string operation, object? arguments, CancellationToken cancellationToken)
    {
        try
        {
            NonPublicCompositionGate.Require(operation, arguments, options);
            return ToolResult.Of(await bridge.CallAsync(operation, arguments, cancellationToken));
        }
        catch (BridgeException error) { return ToolResult.Failure(error, "BridgeError"); }
    }

    private static int Limit(int value) => value is >= 1 and <= 2000 ? value : throw new McpException("maxItems must be between 1 and 2000.");
}
