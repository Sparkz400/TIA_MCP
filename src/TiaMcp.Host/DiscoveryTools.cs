using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;

namespace TiaMcp.Host;

public sealed partial class TiaTools
{
    private static readonly Lazy<FeatureCatalog> CatalogContracts = new(FeatureCatalog.LoadBundled);

    [McpServerTool(Name = "feature_catalog", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Query versioned feature contracts, implementation gaps, acceptance criteria and recorded fixture evidence without starting TIA. Evidence applies only to its recorded profiles; use target_capabilities for current-object availability. Supports bounded pagination and exact feature/domain/status filters.")]
    public CallToolResult FeatureCatalogQuery(string? featureId = null, string? domain = null, string? implementationStatus = null,
        int offset = 0, int count = 100)
    {
        try { return Result(JsonSerializer.Serialize(CatalogContracts.Value.Query(featureId, domain, implementationStatus, offset, count), BridgeProtocol.Json), false); }
        catch (BridgeException error) { return Result(JsonSerializer.Serialize(new { error = new { code = error.Code, message = error.Message } }, BridgeProtocol.Json), true); }
    }

    [McpServerTool(Name = "object_resolve", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Resolve a canonical native object identity using selectors such as kind, objectPath, name, scopePath, plcPath and projectName. Names are not globally unique; exact paths distinguish software units and groups. No mutation or export occurs.")]
    public Task<CallToolResult> ObjectResolve(JsonElement selectors, CancellationToken cancellationToken)
        => Call("object_resolve", ObjectArguments(selectors), cancellationToken);

    [McpServerTool(Name = "target_capabilities", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Probe the selected native target's services and typed metadata without mutation, export, compilation or login. selectors accepts kind/objectPath/name/scopePath/plcPath/projectName and maxItems. Separates API availability, bridge implementation, target blockers and unverified qualification. Read/write metadata never bypasses prepared-change validation.")]
    public Task<CallToolResult> TargetCapabilities(JsonElement selectors, CancellationToken cancellationToken)
        => Call("target_capabilities", ObjectArguments(selectors), cancellationToken);

    [McpServerTool(Name = "host_build_identity", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Report which build this Host is running and the Openness API its worker resolves (opennessConfiguration): process start time, product version, SHA-256 of the Host and worker executables at start and now and, from a package, the bundle manifest hash with sourceCommit and sourceTreeDirty. changedOnDisk marks a binary replaced after start (runningMatchesDisk false); never describe a newly built or packaged binary as loaded until the Host was restarted and reports it. Starts no worker and changes nothing.")]
    public CallToolResult HostBuildIdentity()
    {
        var report = BuildIdentity.Report(options.WorkerPath, options.SimulatorWorkerPath);
        // #363: the Openness API this Host's worker resolves; openness_installations has the full list.
        var configuration = OpennessInstallations.Configuration(options.TiaVersion, options.ApiDirectory, options.WorkerPath);
        report["opennessConfiguration"] = new System.Text.Json.Nodes.JsonObject
        {
            ["tiaVersion"] = configuration.TiaVersion,
            ["apiDirectory"] = configuration.ApiDirectory,
            ["apiDirectorySource"] = configuration.ApiDirectorySource,
            ["family"] = configuration.Family,
            ["sentinelAssemblyVersion"] = configuration.SentinelAssemblyVersion,
            ["valid"] = configuration.Valid,
            ["reasonCode"] = configuration.ReasonCode,
            ["reason"] = configuration.Reason,
        };
        return ToolResult.Of(report);
    }
}
