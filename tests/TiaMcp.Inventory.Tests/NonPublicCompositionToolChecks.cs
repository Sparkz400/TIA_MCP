using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;
using TiaMcp.Host;

/// <summary>
/// The Host side of the non-public AdvancedParameters fallback (#369), against a recording bridge: no worker, no TIA. The option
/// --enable-non-public-composition is off by default, registers drive_advanced_parameters_probe and admits drive_observe's
/// advancedParameters; without it the tools and the engineering bridge chain refuse before the worker and an ordinary
/// drive_observe is sent unchanged. The worker's own refusal and rules are covered in TiaMcp.HardwareEngineering.Tests.
/// </summary>
internal static class NonPublicCompositionToolChecks
{
    private sealed class RecordingBridge : IBridgeClient
    {
        public List<(string Operation, object? Arguments)> Calls { get; } = [];
        public Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
        {
            Calls.Add((operation, arguments));
            return Task.FromResult(JsonSerializer.SerializeToElement(new { operation, done = true }));
        }
    }

    private static string? Code(CallToolResult result) =>
        result.StructuredContent is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null;

    private static JsonElement Sent(object? arguments) => JsonSerializer.SerializeToElement(arguments, BridgeProtocol.Json);

    internal static async Task Run(Action<bool, string> check, string artifacts)
    {
        var off = new HostOptions("", artifacts, null, 60, false, "", null);
        var on = off with { NonPublicComposition = true };
        using var source = new CancellationTokenSource();
        var token = source.Token;
        const string drive = "/projects/P/devices/D/items/D";

        // The option: off by default, V21 only, passed to the worker only when given.
        check(!HostOptions.Parse([]).NonPublicComposition, "The non-public composition fallback is off unless the Host is started with --enable-non-public-composition");
        check(HostOptions.Parse(["--enable-non-public-composition"]) is { NonPublicComposition: true, PhysicalDriveOnline: false, EnableSafetyChanges: false },
            "--enable-non-public-composition turns on the fallback only");
        check(HostOptions.Parse(["--enable-safety-changes", "--physical-drive-online"]).NonPublicComposition == false, "Other gates do not admit the fallback");
        bool v19Refused = false;
        try { HostOptions.Parse(["--tia-version", "19", "--enable-non-public-composition"]); } catch (ArgumentException error) { v19Refused = error.Message.Contains("non-public composition", StringComparison.Ordinal); }
        check(v19Refused, "--tia-version 19 refuses --enable-non-public-composition");
        check(HostBridge.WorkerArguments(on).Contains("--enable-non-public-composition") && !HostBridge.WorkerArguments(off).Contains("--enable-non-public-composition"),
            "The worker receives --enable-non-public-composition exactly when the Host has it");

        // The gate: the probe always, drive_observe only when it asks for the fallback.
        check(NonPublicCompositionGate.Requests("drive_advanced_parameters_probe", null), "drive_advanced_parameters_probe always touches the composition");
        check(!NonPublicCompositionGate.Requests("drive_observe", new { hardwarePath = drive, advancedParameters = (string[]?)null, allowNonPublicComposition = (bool?)null }),
            "An ordinary drive_observe (null fallback fields) is not gated");
        check(!NonPublicCompositionGate.Requests("drive_observe", new { allowNonPublicComposition = false }) && !NonPublicCompositionGate.Requests("drive_observe", null),
            "allowNonPublicComposition false or no arguments is not a fallback request");
        check(NonPublicCompositionGate.Requests("drive_observe", new { advancedParameters = new[] { "p307[0]" } }) && NonPublicCompositionGate.Requests("drive_observe", new { allowNonPublicComposition = true })
            && NonPublicCompositionGate.Requests("drive_observe", JsonSerializer.SerializeToElement(new { advancedParameters = new[] { "p972" } }))
            && NonPublicCompositionGate.Requests("drive_observe", new Dictionary<string, object?> { ["allowNonPublicComposition"] = "yes" }),
            "advancedParameters or a non-false allowNonPublicComposition is a fallback request, from objects, JSON and dictionaries");
        check(!NonPublicCompositionGate.Requests("drive_parameter_set", new { advancedParameters = new[] { "p972" } }) && !NonPublicCompositionGate.Requests("drive_online_read", new { allowNonPublicComposition = true }),
            "Only drive_observe and the probe can reach the fallback");
        check(NonPublicCompositionGate.Refusal("drive_advanced_parameters_probe", null, off) is { Code: "NonPublicCompositionDisabled" } refusal && refusal.Message.Contains("--enable-non-public-composition", StringComparison.Ordinal)
            && NonPublicCompositionGate.Refusal("drive_advanced_parameters_probe", null, on) is null, "The gate refuses without the option and admits with it");

        // drive_advanced_parameters_probe: one read-only tool, titled, in core, saying it is non-public.
        var declared = typeof(NonPublicCompositionTools).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => (Tool: method.GetCustomAttribute<McpServerToolAttribute>(), Text: method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "")).Where(m => m.Tool is not null).ToList();
        check(declared.Count == 1 && declared[0].Tool!.Name == "drive_advanced_parameters_probe" && declared[0].Tool is { ReadOnly: true, Destructive: false, OpenWorld: false },
            "NonPublicCompositionTools declares only the read-only drive_advanced_parameters_probe");
        check(declared[0].Text.Contains("NON-PUBLIC", StringComparison.Ordinal) && declared[0].Text.Contains("may break", StringComparison.Ordinal) && declared[0].Text.Length <= 600,
            "The probe description says it is non-public and may break, within 600 characters");
        check(ToolTitles.All.TryGetValue("drive_advanced_parameters_probe", out var title) && title.Length > 0 && ToolGroups.Of("drive_advanced_parameters_probe") == "core",
            "The probe has a title and is in the core group");
        var bridge = new RecordingBridge();
        var closedProbe = await new NonPublicCompositionTools(bridge, off).Probe(token, drive);
        check(closedProbe.IsError == true && Code(closedProbe) == "NonPublicCompositionDisabled" && bridge.Calls.Count == 0, "Without the option the probe is refused before the bridge");
        var openProbe = await new NonPublicCompositionTools(bridge, on).Probe(token, drive, parameterNames: ["p307[0]", "p972"]);
        var probeArgs = Sent(bridge.Calls.Single().Arguments);
        check(openProbe.IsError != true && bridge.Calls[0].Operation == "drive_advanced_parameters_probe" && probeArgs.GetProperty("hardwarePath").GetString() == drive
            && probeArgs.GetProperty("parameterNames").GetArrayLength() == 2 && probeArgs.GetProperty("maxItems").GetInt32() == 500, "With the option the probe sends hardwarePath, names and maxItems");

        // drive_observe: unchanged without the fallback, refused with it unless the option is on.
        bridge.Calls.Clear();
        var plain = await new TiaTools(bridge, off).DriveObserve(token, hardwarePath: drive);
        var plainArgs = Sent(bridge.Calls.Single().Arguments);
        check(plain.IsError != true && plainArgs.GetProperty("advancedParameters").ValueKind == JsonValueKind.Null && plainArgs.GetProperty("allowNonPublicComposition").ValueKind == JsonValueKind.Null,
            "An ordinary drive_observe passes without the option and sends no fallback request");
        bridge.Calls.Clear();
        foreach (var (label, names, allow) in new (string, string[]?, bool)[] { ("names and flag", ["p307[0]"], true), ("names only", ["p972"], false), ("flag only", null, true) })
        {
            var refused = await new TiaTools(bridge, off).DriveObserve(token, hardwarePath: drive, advancedParameters: names, allowNonPublicComposition: allow);
            check(refused.IsError == true && Code(refused) == "NonPublicCompositionDisabled" && bridge.Calls.Count == 0, "drive_observe with " + label + " is refused without the option before the bridge");
        }
        var admitted = await new TiaTools(bridge, on).DriveObserve(token, hardwarePath: drive, advancedParameters: ["p307[0]", "p972"], allowNonPublicComposition: true);
        var admittedArgs = Sent(bridge.Calls.Single().Arguments);
        check(admitted.IsError != true && admittedArgs.GetProperty("advancedParameters").GetArrayLength() == 2 && admittedArgs.GetProperty("allowNonPublicComposition").GetBoolean(),
            "With the option drive_observe sends advancedParameters and allowNonPublicComposition true");

        // The engineering chain (MCP tools, routine_run, --routine) refuses too; an ordinary drive_observe passes it.
        var disabled = off with { NoNativeWorkers = true };
        await using var worker = HostBridge.Create(disabled);
        var chainRefusal = await Error(() => HostBridge.Engineering(worker, disabled).CallAsync("drive_observe", new { hardwarePath = drive, advancedParameters = new[] { "p307[0]" }, allowNonPublicComposition = true }, token));
        check(chainRefusal is BridgeException { Code: "NonPublicCompositionDisabled" }, "The engineering chain refuses a drive_observe fallback request without the option");
        var chainProbe = await Error(() => HostBridge.Engineering(worker, disabled).CallAsync("drive_advanced_parameters_probe", new { }, token));
        check(chainProbe is BridgeException { Code: "NonPublicCompositionDisabled" }, "The engineering chain refuses the probe without the option");
        var chainPlain = await Error(() => HostBridge.Engineering(worker, disabled).CallAsync("drive_observe", new { hardwarePath = drive }, token));
        check(chainPlain is BridgeException { Code: not "NonPublicCompositionDisabled" }, "An ordinary drive_observe passes the chain without the option (here to the disabled worker)");
        var chainOn = await Error(() => HostBridge.Engineering(worker, disabled with { NonPublicComposition = true }).CallAsync("drive_advanced_parameters_probe", new { }, token));
        check(chainOn is BridgeException { Code: not "NonPublicCompositionDisabled" }, "With the option the chain passes the probe on (here to the disabled worker)");
    }

    private static async Task<Exception?> Error(Func<Task> call)
    {
        try { await call(); return null; }
        catch (Exception error) { return error; }
    }
}
