using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;

namespace TiaMcp.Host;

// Online access to real SINAMICS drives (SD-06). Registered only when the Host is started with --physical-drive-online (and
// then in the "physical" tool group); separate from --physical-plc-online. Each call also passes PhysicalOnlineGate here and in
// the bridge chain, and the worker refuses without the same option. Worker-owned instance only; the route, the drive's device
// name and its address are explicit; login and password challenges are never answered. The writes (parameters, activation,
// RAM-to-ROM, download, upload) each need acknowledgeLiveTarget or their own acknowledgements; nothing is retried or restored.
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

    private const string Live = " Changes a REAL drive and can move the machine: confirm a safe state first.";

    [McpServerTool(Name = "drive_online_parameter_set", Destructive = true, OpenWorld = true)]
    [Description("Write parameters of a real drive online, in RAM only." + Live + " parameters: 1..32 rows of driveObjectNumber, name (a p-parameter), expected (as drive_online_read returned it) and value. Expected values are checked first; each write is sent once and read back; the first failure stops the rest; nothing is retried or restored (restoreRows). Needs acknowledgeLiveTarget, expectedDeviceName and the read's route. Safety, reset and save parameters are refused." + Unqualified)]
    public Task<CallToolResult> ParameterSet(string hardwarePath, string expectedDeviceName, string pcInterface, string expectedAddress, JsonElement parameters, bool acknowledgeLiveTarget,
        CancellationToken cancellationToken, string? projectName = null, int pcInterfaceNumber = 1, string? targetInterface = null, string mode = "PN/IE", string? trustedCertificateSha256 = null)
    {
        if (parameters.ValueKind != JsonValueKind.Array || parameters.GetArrayLength() is < 1 or > 32) throw new McpException("parameters must list 1..32 rows.");
        return Call("drive_online_parameter_set", new { projectName, hardwarePath, expectedDeviceName, pcInterface, pcInterfaceNumber, targetInterface, mode, expectedAddress, trustedCertificateSha256, acknowledgeLiveTarget, parameters }, cancellationToken);
    }

    [McpServerTool(Name = "drive_online_activation_set", Destructive = true, OpenWorld = true)]
    [Description("Change the activation state of one drive object of a real drive online (state and expectedState: active, inactive or deactivatedAndNotPresent; the current state must equal expectedState)." + Live + " Needs acknowledgeLiveTarget:true, acknowledgeCommissioningEffect:true, expectedDeviceName and the route of drive_online_read. Read back once; never retried." + Unqualified)]
    public Task<CallToolResult> ActivationSet(string hardwarePath, string expectedDeviceName, string pcInterface, string expectedAddress, int driveObjectNumber, string state, string expectedState,
        bool acknowledgeLiveTarget, bool acknowledgeCommissioningEffect, CancellationToken cancellationToken, string? projectName = null, int pcInterfaceNumber = 1, string? targetInterface = null,
        string mode = "PN/IE", string? trustedCertificateSha256 = null)
        => Call("drive_online_activation_set", new
        {
            projectName,
            hardwarePath,
            expectedDeviceName,
            pcInterface,
            pcInterfaceNumber,
            targetInterface,
            mode,
            expectedAddress,
            trustedCertificateSha256,
            acknowledgeLiveTarget,
            acknowledgeCommissioningEffect,
            driveObjectNumber,
            state,
            expectedState
        }, cancellationToken);

    [McpServerTool(Name = "drive_online_ram_to_rom", Destructive = true, OpenWorld = true)]
    [Description("Copy RAM to ROM for every drive object of a real drive, so its current values survive power-off. Never part of another call. Needs acknowledgeRamToRom:true, acknowledgeLiveTarget:true, expectedDeviceName and the route of drive_online_read; refused when the drive's drive objects differ from the project's. A false result is a failure." + Unqualified)]
    public Task<CallToolResult> RamToRom(string hardwarePath, string expectedDeviceName, string pcInterface, string expectedAddress, bool acknowledgeRamToRom, bool acknowledgeLiveTarget,
        CancellationToken cancellationToken, string? projectName = null, int pcInterfaceNumber = 1, string? targetInterface = null, string mode = "PN/IE", string? trustedCertificateSha256 = null)
        => Call("drive_online_ram_to_rom", new
        {
            projectName,
            hardwarePath,
            expectedDeviceName,
            pcInterface,
            pcInterfaceNumber,
            targetInterface,
            mode,
            expectedAddress,
            trustedCertificateSha256,
            acknowledgeLiveTarget,
            acknowledgeRamToRom
        }, cancellationToken);

    [McpServerTool(Name = "drive_online_download", Destructive = true, OpenWorld = true)]
    [Description("Download the saved project's drive (scope hardwareAndSoftware or software) to a REAL drive." + Live + " Needs acknowledgeLiveTarget:true, expectedDeviceName and the route of drive_online_read. A stop needs acknowledgeStop, unencrypted sensitive data acknowledgeUnencryptedSensitiveData; any other question, password or login declines it. Requests no RAM-to-ROM." + Unqualified)]
    public Task<CallToolResult> Download(string hardwarePath, string expectedDeviceName, string pcInterface, string expectedAddress, bool acknowledgeLiveTarget, CancellationToken cancellationToken,
        string? projectName = null, int pcInterfaceNumber = 1, string? targetInterface = null, string mode = "PN/IE", string scope = "hardwareAndSoftware", bool acknowledgeStop = false,
        bool acknowledgeUnencryptedSensitiveData = false, bool startAfterDownload = false, string? trustedCertificateSha256 = null)
    {
        if (scope is not ("hardwareAndSoftware" or "software")) throw new McpException("scope must be hardwareAndSoftware or software.");
        return Call("drive_online_download", new
        {
            projectName,
            hardwarePath,
            expectedDeviceName,
            pcInterface,
            pcInterfaceNumber,
            targetInterface,
            mode,
            expectedAddress,
            trustedCertificateSha256,
            acknowledgeLiveTarget,
            scope,
            acknowledgeStop,
            acknowledgeUnencryptedSensitiveData,
            startAfterDownload
        }, cancellationToken);
    }

    [McpServerTool(Name = "drive_online_upload", Destructive = false, OpenWorld = true)]
    [Description("Upload a real drive's parameters into the open project's drive; writes nothing to the drive. The project must be saved first and is never saved here: save with project_save or close without saving to discard. Needs acknowledgeOverwriteOffline:true, expectedDeviceName and the route of drive_online_read; a telegram mismatch needs acknowledgeTelegramMismatch." + Unqualified)]
    public Task<CallToolResult> Upload(string hardwarePath, string expectedDeviceName, string pcInterface, string expectedAddress, bool acknowledgeOverwriteOffline, CancellationToken cancellationToken,
        string? projectName = null, int pcInterfaceNumber = 1, string? targetInterface = null, string mode = "PN/IE", bool acknowledgeTelegramMismatch = false, string? trustedCertificateSha256 = null)
        => Call("drive_online_upload", new
        {
            projectName,
            hardwarePath,
            expectedDeviceName,
            pcInterface,
            pcInterfaceNumber,
            targetInterface,
            mode,
            expectedAddress,
            trustedCertificateSha256,
            acknowledgeOverwriteOffline,
            acknowledgeTelegramMismatch
        }, cancellationToken);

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
