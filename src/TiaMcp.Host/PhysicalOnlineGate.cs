using System.Text.Json;
using TiaMcp.Core;

namespace TiaMcp.Host;

/// <summary>
/// The Host-side gate of online access to real targets. A worker operation that reaches a physical PLC or drive is refused
/// before dispatch unless the Host was started with the option that admits it. The gate is the outermost layer of the
/// engineering bridge chain (<see cref="HostBridge.Engineering"/>), so the MCP tools, routine_run and the --routine verb pass
/// it alike; the tool wrappers check it as well, and the V21 worker refuses the same operations without the same option.
/// Off by default: the options only admit the operations. Every call still needs its own route, target identity and
/// acknowledgements, which the worker checks.
/// </summary>
public static class PhysicalOnlineGate
{
    /// <summary>Operation prefix, the Host option that admits it and the refusal code without it.</summary>
    public static readonly IReadOnlyList<(string Prefix, string Option, string Code)> Rules =
    [
        ("plc_physical_", "--physical-plc-online", "PhysicalOnlineDisabled"),
        ("drive_online_", "--physical-drive-online", "PhysicalDriveOnlineDisabled"),
    ];

    /// <summary>The rule an operation falls under, or null for an operation that reaches no physical target.</summary>
    public static (string Prefix, string Option, string Code)? RuleFor(string operation)
    {
        foreach (var rule in Rules)
            if (operation.StartsWith(rule.Prefix, StringComparison.Ordinal)) return rule;
        return null;
    }

    public static bool Admits(string option, HostOptions options) => option switch
    {
        "--physical-plc-online" => options.PhysicalPlcOnline,
        "--physical-drive-online" => options.PhysicalDriveOnline,
        _ => false,
    };

    /// <summary>The refusal for an operation the options do not admit; null when admitted or not gated.</summary>
    public static BridgeException? Refusal(string operation, HostOptions options)
    {
        if (RuleFor(operation) is not { } rule || Admits(rule.Option, options)) return null;
        return new BridgeException(rule.Code, operation + " reaches a real target and is off. The Host must be started with " + rule.Option +
            " (off by default); nothing was sent to the worker.");
    }

    public static void Require(string operation, HostOptions options)
    {
        if (Refusal(operation, options) is { } refusal) throw refusal;
    }
}

/// <summary>The gate as a bridge layer: refuses a gated operation before the inner bridge sees it.</summary>
internal sealed class PhysicalOnlineBridge(IBridgeClient inner, HostOptions options) : IBridgeClient
{
    public Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
    {
        if (PhysicalOnlineGate.Refusal(operation, options) is { } refusal) return Task.FromException<JsonElement>(refusal);
        return inner.CallAsync(operation, arguments, cancellationToken);
    }
}
