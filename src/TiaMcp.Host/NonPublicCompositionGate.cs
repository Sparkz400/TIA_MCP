using System.Text.Json;
using TiaMcp.Core;

namespace TiaMcp.Host;

/// <summary>
/// The Host-side gate of the explicitly non-public AdvancedParameters drive parameter fallback (#369). Off by default: without
/// --enable-non-public-composition the Host refuses drive_advanced_parameters_probe, and a drive_observe that asks for the
/// fallback (advancedParameters or allowNonPublicComposition: true), before the worker sees the call; the V21 worker refuses the
/// same requests without the same option (DriveAdvancedParameterRules). An ordinary drive_observe passes unchanged. The gate is a
/// layer of the engineering bridge chain (<see cref="HostBridge.Engineering"/>), so MCP tools, routine_run and --routine pass it.
/// The fallback uses a composition name the V21 SDK does not document: unsupported, experimental, reads only.
/// </summary>
public static class NonPublicCompositionGate
{
    public const string Option = "--enable-non-public-composition";
    public const string ProbeOperation = "drive_advanced_parameters_probe";

    /// <summary>Whether a call would touch the non-public composition.</summary>
    public static bool Requests(string operation, object? arguments)
    {
        if (operation == ProbeOperation) return true;
        if (operation != "drive_observe" || arguments is null) return false;
        var json = arguments is JsonElement element ? element : JsonSerializer.SerializeToElement(arguments, BridgeProtocol.Json);
        if (json.ValueKind != JsonValueKind.Object) return false;
        bool names = json.TryGetProperty("advancedParameters", out var list) && list.ValueKind != JsonValueKind.Null;
        bool allow = json.TryGetProperty("allowNonPublicComposition", out var flag) && flag.ValueKind != JsonValueKind.Null && flag.ValueKind != JsonValueKind.False;
        return names || allow;
    }

    /// <summary>The refusal for a call the options do not admit; null when admitted or not a fallback call.</summary>
    public static BridgeException? Refusal(string operation, object? arguments, HostOptions options)
    {
        if (options.NonPublicComposition || !Requests(operation, arguments)) return null;
        return new BridgeException("NonPublicCompositionDisabled", operation + " would read the non-public AdvancedParameters drive composition, which is off. The Host must be started with " +
            Option + " (off by default, unsupported and experimental); nothing was sent to the worker.");
    }

    public static void Require(string operation, object? arguments, HostOptions options)
    {
        if (Refusal(operation, arguments, options) is { } refusal) throw refusal;
    }
}

/// <summary>The gate as a bridge layer: refuses a fallback call before the inner bridge sees it.</summary>
internal sealed class NonPublicCompositionBridge(IBridgeClient inner, HostOptions options) : IBridgeClient
{
    public Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
    {
        if (NonPublicCompositionGate.Refusal(operation, arguments, options) is { } refusal) return Task.FromException<JsonElement>(refusal);
        return inner.CallAsync(operation, arguments, cancellationToken);
    }
}
