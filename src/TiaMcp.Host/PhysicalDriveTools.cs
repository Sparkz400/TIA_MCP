using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;

namespace TiaMcp.Host;

// Online access to real SINAMICS drives (SD-06). Registered only when the Host is started with --physical-drive-online (and
// then in the "physical" tool group); separate from --physical-plc-online. Each call also passes PhysicalOnlineGate here and in
// the bridge chain, and the worker refuses without the same option. Worker-owned instance only; the route, the drive's device
// name and its address are explicit; login and password challenges are never answered. Reads only: nothing is written.
[McpServerToolType]
public sealed class PhysicalDriveTools(IBridgeClient bridge, HostOptions options)
{
    private const string Unqualified = " Not qualified on a physical drive yet; check every result in the TIA Portal.";

    [McpServerTool(Name = "drive_online_targets", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("For the drive at hardwarePath (from drive_observe), list what drive_online_read needs: the device name, the IPv4 addresses the project configures on that device, the modes, PG/PC interfaces and target interfaces TIA offers, and the project's drive objects. Goes online to nothing. Worker-owned instance only." + Unqualified)]
    public Task<CallToolResult> Targets(string hardwarePath, CancellationToken cancellationToken, string? projectName = null)
        => Call("drive_online_targets", new { projectName, hardwarePath }, cancellationToken);

    [McpServerTool(Name = "drive_online_read", ReadOnly = true, Destructive = false, OpenWorld = true)]
    [Description("Go online to a real drive, compare its online drive objects with the project's, read the named parameters and go offline; writes nothing. Name parameterNames (exact, e.g. p1121, r0021) and/or parameterNumbers (all indices), never the whole list. Needs expectedDeviceName and the route from drive_online_targets: pcInterface, targetInterface and expectedAddress, an address the project configures on the drive's device. Logins are never answered; TLS is trusted only for trustedCertificateSha256." + Unqualified)]
    public Task<CallToolResult> Read(string hardwarePath, string expectedDeviceName, string pcInterface, string expectedAddress, CancellationToken cancellationToken,
        string? projectName = null, string[]? parameterNames = null, int[]? parameterNumbers = null, int[]? driveObjectNumbers = null, int pcInterfaceNumber = 1,
        string? targetInterface = null, string mode = "PN/IE", string? trustedCertificateSha256 = null, int maxItems = 500)
    {
        if ((parameterNames is null || parameterNames.Length == 0) && (parameterNumbers is null || parameterNumbers.Length == 0))
            throw new McpException("Name parameterNames or parameterNumbers; an online read never reads every parameter of a drive.");
        return Call("drive_online_read", new
        {
            projectName,
            hardwarePath,
            expectedDeviceName,
            parameterNames,
            parameterNumbers,
            driveObjectNumbers,
            pcInterface,
            pcInterfaceNumber,
            targetInterface,
            mode,
            expectedAddress,
            trustedCertificateSha256,
            maxItems = Limit(maxItems)
        }, cancellationToken);
    }

    private async Task<CallToolResult> Call(string operation, object? arguments, CancellationToken cancellationToken)
    {
        try
        {
            PhysicalOnlineGate.Require(operation, options);
            return ToolResult.Of(await bridge.CallAsync(operation, arguments, cancellationToken));
        }
        catch (BridgeException error) { return ToolResult.Failure(error, "BridgeError"); }
    }

    private static int Limit(int value) => value is >= 1 and <= 2000 ? value : throw new McpException("maxItems must be between 1 and 2000.");
}
