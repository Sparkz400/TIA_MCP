using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;
using TiaMcp.Host;

/// <summary>
/// drive_online_* wrappers against a recording bridge: no worker, no drive. --physical-drive-online registers them
/// (Program.cs) and admits them through PhysicalOnlineGate, separately from --physical-plc-online; the worker refuses without
/// the same option, and its selection and identity rules (DriveOnlineRules) are covered in TiaMcp.HardwareEngineering.Tests.
/// What is checked here is what the Host owns: the option, the gate, validation before any bridge call, the exact arguments
/// sent, and how a refusal returns.
/// </summary>
internal static class PhysicalDriveToolChecks
{
    private sealed class RecordingBridge : IBridgeClient
    {
        public List<(string Operation, object? Arguments, CancellationToken Token)> Calls { get; } = [];
        public BridgeException? Refusal;
        public Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
        {
            Calls.Add((operation, arguments, cancellationToken));
            return Refusal is null ? Task.FromResult(JsonSerializer.SerializeToElement(new { operation, done = true })) : Task.FromException<JsonElement>(Refusal);
        }
    }

    private static (string Name, object? Value)[] Sent(object? arguments) =>
        arguments!.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => (p.Name, p.GetValue(arguments))).ToArray();

    private static string Names(object? arguments) => string.Join(",", Sent(arguments).Select(p => p.Name));

    private static object? Value(object? arguments, string name) => Sent(arguments).Single(p => p.Name == name).Value;

    private static string? Code(CallToolResult result) =>
        result.StructuredContent is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null;

    internal static async Task Run(Action<bool, string> check, string artifacts)
    {
        var off = new HostOptions("", artifacts, null, 60, false, "", null);
        var on = off with { PhysicalDriveOnline = true };
        var bridge = new RecordingBridge();
        var tools = new PhysicalDriveTools(bridge, on);
        using var source = new CancellationTokenSource();
        var token = source.Token;

        // The launch option, separate from the real-PLC one.
        check(!HostOptions.Parse([]).PhysicalDriveOnline, "Online access to real drives is off unless the Host is started with --physical-drive-online");
        check(HostOptions.Parse(["--physical-drive-online"]) is { PhysicalDriveOnline: true, PhysicalPlcOnline: false }, "--physical-drive-online turns on drive access only");
        check(HostOptions.Parse(["--physical-plc-online"]) is { PhysicalPlcOnline: true, PhysicalDriveOnline: false }, "--physical-plc-online does not admit drive access");

        var declared = typeof(PhysicalDriveTools).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => (Method: method, Tool: method.GetCustomAttribute<McpServerToolAttribute>())).Where(m => m.Tool is not null)
            .ToDictionary(m => m.Tool!.Name!, m => (m.Tool!, m.Method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? ""), StringComparer.Ordinal);
        check(declared.Keys.Order(StringComparer.Ordinal).SequenceEqual(new[] { "drive_online_activation_set", "drive_online_download", "drive_online_parameter_set", "drive_online_ram_to_rom", "drive_online_read", "drive_online_targets", "drive_online_upload" }),
            "PhysicalDriveTools declares exactly the seven drive_online_* tools");
        check(declared.Keys.All(name => PhysicalOnlineGate.RuleFor(name) is ("drive_online_", "--physical-drive-online", "PhysicalDriveOnlineDisabled")), "Every PhysicalDriveTools tool is gated by --physical-drive-online");
        check(new[] { "drive_online_parameter_set", "drive_online_activation_set", "drive_online_ram_to_rom", "drive_online_download" }.All(name => declared[name].Item1 is { Destructive: true, ReadOnly: false, OpenWorld: true }
            && declared[name].Item2.Contains("acknowledge", StringComparison.Ordinal)), "The drive writes are annotated destructive and open-world and name their acknowledgements");
        check(declared["drive_online_upload"].Item1 is { ReadOnly: false, Destructive: false, OpenWorld: true } && declared["drive_online_upload"].Item2.Contains("never saved here", StringComparison.Ordinal),
            "drive_online_upload changes the open project, not the drive, and says it never saves");
        check(declared["drive_online_parameter_set"].Item2.Contains("restoreRows", StringComparison.Ordinal) && declared["drive_online_download"].Item2.Contains("Requests no RAM-to-ROM", StringComparison.Ordinal)
            && declared["drive_online_ram_to_rom"].Item2.Contains("Never part of another call", StringComparison.Ordinal), "The write descriptions state no restore, no implicit RAM-to-ROM and RAM-to-ROM as its own call");
        check(declared.Keys.All(name => ToolGroups.Of(name) == "physical"), "Every drive_online_* tool is in the physical tool group");
        check(ToolGroups.Of("drive_observe") == "core" && ToolGroups.Of("drive_parameter_set") == "reviews", "drive_observe and the offline drive tools keep their groups");
        check(declared["drive_online_targets"].Item1 is { ReadOnly: true, Destructive: false, OpenWorld: false } && declared["drive_online_read"].Item1 is { ReadOnly: true, Destructive: false, OpenWorld: true },
            "drive_online_targets and drive_online_read are annotated read-only; only the read is open-world");
        check(declared.Values.All(tool => tool.Item2.Contains("Not qualified on a physical drive yet", StringComparison.Ordinal)), "Every drive_online_* description says it is not qualified on a physical drive");
        check(declared.Keys.All(name => ToolTitles.All.TryGetValue(name, out var title) && title.Length > 0), "Every drive_online_* tool has a title");

        // drive_online_targets
        var result = await tools.Targets("/projects/P/devices/Drive_1/items/Drive_1", token);
        check(result.IsError != true && bridge.Calls.Count == 1 && bridge.Calls[0].Operation == "drive_online_targets" && bridge.Calls[0].Token == token &&
            Names(bridge.Calls[0].Arguments) == "projectName,hardwarePath" && Equals(Value(bridge.Calls[0].Arguments, "hardwarePath"), "/projects/P/devices/Drive_1/items/Drive_1"),
            "drive_online_targets sends projectName and hardwarePath only, with the request's cancellation token");

        // drive_online_read sends its route, identity and selection exactly; it never reads every parameter.
        bridge.Calls.Clear();
        result = await tools.Read("/d", "Drive_1", "PC", "10.0.0.9", token, parameterNames: ["p1121", "r0021"], driveObjectNumbers: [2], targetInterface: "PN/IE_1", trustedCertificateSha256: "ab");
        var sent = bridge.Calls.Single().Arguments;
        check(result.IsError != true && bridge.Calls[0].Operation == "drive_online_read" &&
            Names(sent) == "projectName,hardwarePath,expectedDeviceName,parameterNames,parameterNumbers,driveObjectNumbers,pcInterface,pcInterfaceNumber,targetInterface,mode,expectedAddress,trustedCertificateSha256,maxItems" &&
            Equals(Value(sent, "expectedDeviceName"), "Drive_1") && Equals(Value(sent, "expectedAddress"), "10.0.0.9") && Equals(Value(sent, "pcInterfaceNumber"), 1) &&
            Equals(Value(sent, "mode"), "PN/IE") && Equals(Value(sent, "maxItems"), 500) && Value(sent, "parameterNumbers") is null &&
            Value(sent, "parameterNames") is string[] { Length: 2 } && Value(sent, "driveObjectNumbers") is int[] { Length: 1 },
            "drive_online_read sends route, identity and selection as given, with defaults pcInterfaceNumber 1, mode PN/IE and maxItems 500");
        bridge.Calls.Clear();
        foreach (var (names, numbers) in new (string[]?, int[]?)[] { (null, null), ([], null), (null, []), ([], []) })
        {
            bool refused = false;
            try { _ = tools.Read("/d", "Drive_1", "PC", "10.0.0.9", token, parameterNames: names, parameterNumbers: numbers); }
            catch (McpException error) { refused = error.Message.Contains("never reads every parameter", StringComparison.Ordinal); }
            check(refused && bridge.Calls.Count == 0, "drive_online_read without parameterNames or parameterNumbers is refused before any bridge call");
        }
        foreach (int max in new[] { 0, -1, 2001 })
        {
            bool refused = false;
            try { _ = tools.Read("/d", "Drive_1", "PC", "10.0.0.9", token, parameterNumbers: [1121], maxItems: max); } catch (McpException) { refused = true; }
            check(refused && bridge.Calls.Count == 0, "drive_online_read refuses maxItems " + max + " before any bridge call");
        }

        // The writes send their route, identity and acknowledgements exactly; an acknowledgement is never inferred.
        const string route = "projectName,hardwarePath,expectedDeviceName,pcInterface,pcInterfaceNumber,targetInterface,mode,expectedAddress,trustedCertificateSha256";
        var rows = JsonSerializer.SerializeToElement(new[] { new { driveObjectNumber = 2, name = "p1121", expected = new { kind = "scalar", type = "System.Single", text = "1500" }, value = "1400" } });
        foreach (var (name, call, names) in new (string, Func<Task<CallToolResult>>, string)[]
        {
            ("drive_online_parameter_set", () => tools.ParameterSet("/d", "Drive_1", "PC", "10.0.0.9", rows, false, token), route + ",acknowledgeLiveTarget,parameters"),
            ("drive_online_activation_set", () => tools.ActivationSet("/d", "Drive_1", "PC", "10.0.0.9", 3, "inactive", "active", false, false, token), route + ",acknowledgeLiveTarget,acknowledgeCommissioningEffect,driveObjectNumber,state,expectedState"),
            ("drive_online_ram_to_rom", () => tools.RamToRom("/d", "Drive_1", "PC", "10.0.0.9", false, false, token), route + ",acknowledgeLiveTarget,acknowledgeRamToRom"),
            ("drive_online_download", () => tools.Download("/d", "Drive_1", "PC", "10.0.0.9", false, token), route + ",acknowledgeLiveTarget,scope,acknowledgeStop,acknowledgeUnencryptedSensitiveData,startAfterDownload"),
            ("drive_online_upload", () => tools.Upload("/d", "Drive_1", "PC", "10.0.0.9", false, token), route + ",acknowledgeOverwriteOffline,acknowledgeTelegramMismatch"),
        })
        {
            bridge.Calls.Clear();
            var sentResult = await call();
            var args = bridge.Calls.Single().Arguments;
            check(sentResult.IsError != true && bridge.Calls[0].Operation == name && bridge.Calls[0].Token == token && Names(args) == names, name + " sends exactly " + names);
            check(Sent(args).Where(p => p.Name.StartsWith("acknowledge", StringComparison.Ordinal) || p.Name == "startAfterDownload").All(p => Equals(p.Value, false)),
                name + " sends every acknowledgement false unless the caller set it");
        }
        bridge.Calls.Clear();
        await tools.Download("/d", "Drive_1", "PC", "10.0.0.9", true, token, acknowledgeStop: true, scope: "software");
        check(Equals(Value(bridge.Calls[0].Arguments, "acknowledgeStop"), true) && Equals(Value(bridge.Calls[0].Arguments, "acknowledgeUnencryptedSensitiveData"), false) && Equals(Value(bridge.Calls[0].Arguments, "scope"), "software"),
            "drive_online_download forwards each acknowledgement separately");
        bridge.Calls.Clear();
        foreach (var bad in new[] { JsonSerializer.SerializeToElement(Array.Empty<object>()), JsonSerializer.SerializeToElement(new { name = "p1121" }), JsonSerializer.SerializeToElement(Enumerable.Range(0, 33).ToArray()) })
        {
            bool refused = false;
            try { _ = tools.ParameterSet("/d", "Drive_1", "PC", "10.0.0.9", bad, true, token); } catch (McpException) { refused = true; }
            check(refused && bridge.Calls.Count == 0, "drive_online_parameter_set refuses parameters " + bad.ValueKind + " of the wrong shape or size before any bridge call");
        }
        foreach (string scope in new[] { "", "hardware", "all", "Software" })
        {
            bool refused = false;
            try { _ = tools.Download("/d", "Drive_1", "PC", "10.0.0.9", true, token, scope: scope); } catch (McpException) { refused = true; }
            check(refused && bridge.Calls.Count == 0, "drive_online_download refuses scope '" + scope + "' before any bridge call");
        }

        // A worker refusal is a coded tool error that keeps its details; the worker is asked once.
        foreach (var (name, call) in new (string, Func<Task<CallToolResult>>)[]
        {
            ("drive_online_targets", () => tools.Targets("/d", token)), ("drive_online_read", () => tools.Read("/d", "Drive_1", "PC", "10.0.0.9", token, parameterNumbers: [21])),
        })
        {
            bridge.Calls.Clear();
            bridge.Refusal = new BridgeOperationException("TargetMismatch", "expectedDeviceName is not the drive's device.", JsonSerializer.SerializeToElement(new { deviceName = "Drive_2" }));
            var refusal = await call();
            check(refusal.IsError == true && Code(refusal) == "TargetMismatch" && bridge.Calls.Count == 1 && bridge.Calls[0].Operation == name &&
                refusal.StructuredContent!.Value.GetProperty("error").GetProperty("details").GetProperty("deviceName").GetString() == "Drive_2", name + " returns a worker refusal as a coded error with its details after one call");
            bridge.Refusal = null;
        }

        // The gate: drive_online_* needs --physical-drive-online; --physical-plc-online does not admit it.
        check(PhysicalOnlineGate.Rules.Any(rule => rule is ("drive_online_", "--physical-drive-online", "PhysicalDriveOnlineDisabled")), "drive_online_* operations are gated by --physical-drive-online");
        check(PhysicalOnlineGate.RuleFor("drive_observe") is null && PhysicalOnlineGate.RuleFor("drive_parameter_set") is null, "Offline drive operations are not gated");
        check(PhysicalOnlineGate.Refusal("drive_online_read", on) is null && PhysicalOnlineGate.Refusal("drive_online_read", off with { PhysicalPlcOnline = true }) is { Code: "PhysicalDriveOnlineDisabled" } refusalWithPlc
            && refusalWithPlc.Message.Contains("--physical-drive-online", StringComparison.Ordinal), "The gate admits drive_online_* only with --physical-drive-online");
        check(PhysicalOnlineGate.Refusal("plc_physical_download", on) is { Code: "PhysicalOnlineDisabled" }, "--physical-drive-online does not admit plc_physical_*");
        bridge.Calls.Clear();
        var closed = new PhysicalDriveTools(bridge, off with { PhysicalPlcOnline = true });
        foreach (var (name, call) in new (string, Func<Task<CallToolResult>>)[]
        {
            ("drive_online_targets", () => closed.Targets("/d", token)), ("drive_online_read", () => closed.Read("/d", "Drive_1", "PC", "10.0.0.9", token, parameterNumbers: [21])),
            ("drive_online_parameter_set", () => closed.ParameterSet("/d", "Drive_1", "PC", "10.0.0.9", rows, true, token)),
            ("drive_online_activation_set", () => closed.ActivationSet("/d", "Drive_1", "PC", "10.0.0.9", 3, "inactive", "active", true, true, token)),
            ("drive_online_ram_to_rom", () => closed.RamToRom("/d", "Drive_1", "PC", "10.0.0.9", true, true, token)),
            ("drive_online_download", () => closed.Download("/d", "Drive_1", "PC", "10.0.0.9", true, token)),
            ("drive_online_upload", () => closed.Upload("/d", "Drive_1", "PC", "10.0.0.9", true, token)),
        })
        {
            var refused = await call();
            check(refused.IsError == true && Code(refused) == "PhysicalDriveOnlineDisabled" && bridge.Calls.Count == 0, name + " is refused by the Host without --physical-drive-online and never reaches the bridge");
        }
        var disabled = off with { NoNativeWorkers = true };
        await using var worker = HostBridge.Create(disabled);
        var fromChain = await Assert(() => HostBridge.Engineering(worker, disabled).CallAsync("drive_online_read", new { }, token));
        check(fromChain is BridgeException { Code: "PhysicalDriveOnlineDisabled" }, "The engineering chain refuses drive_online_read without --physical-drive-online");
        var admitted = await Assert(() => HostBridge.Engineering(worker, disabled with { PhysicalDriveOnline = true }).CallAsync("drive_online_read", new { }, token));
        check(admitted is BridgeException { Code: not "PhysicalDriveOnlineDisabled" }, "With --physical-drive-online the chain passes drive_online_read on (here to the disabled worker)");
        check(declared.Keys.Where(name => name != "drive_online_targets").All(BridgeClient.LongOperations.Contains) && !BridgeClient.LongOperations.Contains("drive_online_targets"),
            "Every drive_online_* operation that goes online has the long deadline; drive_online_targets does not");
    }

    private static async Task<Exception?> Assert(Func<Task> call)
    {
        try { await call(); return null; }
        catch (Exception error) { return error; }
    }
}
