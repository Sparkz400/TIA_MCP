using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.Core;
using TiaMcp.Host;

/// <summary>#363 openness_installations: the registry parser, family classifier, directory and Host-configuration verdicts and process
/// matching on fixtures (no real registry), and the Host tool with a bogus --api-dir. #364 object_schema/object_service_probe/valid_types:
/// the Host-side request checks that refuse before anything reaches the worker, and what the worker receives.</summary>
internal static class OpennessDiscoveryChecks
{
    private const string V20 = @"C:\Program Files\Siemens\Automation\Portal V20";
    private const string V21 = @"C:\Program Files\Siemens\Automation\Portal V21";
    private static Dictionary<string, string> Values(params (string Name, string Value)[] values) => values.ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);

    // The layout of the qualification workstation (8 December 2026): TIA V20 with the V17..V20 monoliths in both views, V21 modular in Registry64 only.
    internal static List<OpennessRegistryKey> MachineLayout()
    {
        var keys = new List<OpennessRegistryKey>();
        foreach (string view in new[] { "Registry64", "Registry32" })
        {
            keys.Add(new(view, "20.0", Values()));
            keys.Add(new(view, @"20.0\PublicAPI", Values()));
            foreach (int api in new[] { 17, 18, 19, 20 })
                keys.Add(new(view, $@"20.0\PublicAPI\{api}.0.0.0", Values(("PublicKeyToken", "d29ec89bac048f84"), ("Siemens.Engineering", $@"{V20}\PublicAPI\V{api}\Siemens.Engineering.dll"),
                    ("Siemens.Engineering.Hmi", $@"{V20}\PublicAPI\V{api}\Siemens.Engineering.Hmi.dll"), ("AssemblyVersion", $"{api}.0.0.0"), ("EngineeringVersion", $"V{api}"))));
        }
        keys.Add(new("Registry64", "21.0", Values(("PortalVersion", "V21"))));
        keys.Add(new("Registry64", @"21.0\PublicAPI", Values()));
        keys.Add(new("Registry64", @"21.0\PublicAPI\21.0.0.0", Values(("EngineeringVersion", "V21"))));
        keys.Add(new("Registry64", @"21.0\PublicAPI\21.0.0.0\net48", Values(("AssemblyVersion", "21.0.0.0"), ("PublicKeyToken", "29bfe5fdf4ba5d3b"),
            ("Siemens.Engineering.Base", $@"{V21}\PublicAPI\V21\net48\Siemens.Engineering.Base.dll"))));
        // Approval entries live beside the version keys; they are never a registration.
        keys.Add(new("Registry64", @"21.0\Whitelist\Tool.exe\Entry", Values(("Siemens.Engineering", @"C:\Users\someone\Tool.exe"))));
        keys.Add(new("Registry64", @"AllowList\Tool.exe\Entry", Values(("Siemens.Engineering.Base", @"C:\Users\someone\Tool.exe"))));
        return keys;
    }

    private static OpennessAssemblyFile File(string name, string? version = "21.0.0.0", string? error = null) =>
        new(name, error is null ? Path.GetFileNameWithoutExtension(name) : null, error is null ? version : null, version is null ? null : "2100.0.121.1", "29bfe5fdf4ba5d3b", error);

    internal static OpennessDirectoryFacts Modular(string path, params string[] without) => new(path, true, null,
        OpennessInstallations.ModularCompileReferences.Where(n => !without.Contains(n)).Select(n => File(n)).Append(File("Siemens.Engineering.TestSuite.dll")).ToList());

    internal static OpennessDirectoryFacts Monolith(string path, int major) => new(path, true, null,
        [File("Siemens.Engineering.dll", major + ".0.0.0"), File("Siemens.Engineering.Hmi.dll", major + ".0.0.0")]);

    internal static OpennessDirectoryFacts Probe(string path)
    {
        string full = path.TrimEnd('\\');
        if (full.Equals($@"{V21}\PublicAPI\V21\net48", StringComparison.OrdinalIgnoreCase)) return Modular(full);
        for (int api = 17; api <= 20; api++)
            if (full.Equals($@"{V20}\PublicAPI\V{api}", StringComparison.OrdinalIgnoreCase)) return Monolith(full, api);
        return new(full, false, null, []);
    }

    internal static async Task Run(Action<bool, string> check, string artifacts)
    {
        // --- Registry parser ---
        var warnings = new List<string>();
        var layout = MachineLayout();
        var rows = OpennessInstallations.ParseRegistry(layout, warnings);
        check(rows.Select(r => r.TiaVersion + "/" + r.ApiVersion).SequenceEqual(["20.0/17.0.0.0", "20.0/18.0.0.0", "20.0/19.0.0.0", "20.0/20.0.0.0", "21.0/21.0.0.0"]),
            "openness_installations parses the four V20 monolith registrations and the V21 modular one, in version order");
        check(rows.Take(4).All(r => r.RegistryFamily == "monolith" && r.Framework is null && r.RegistryViews.SequenceEqual(["Registry32", "Registry64"])),
            "a monolith registration in both registry views is one row listing both views");
        var v21 = rows[4];
        check(v21.RegistryFamily == "modular" && v21.Framework == "net48" && v21.PortalVersion == "V21" && v21.EngineeringVersion == "V21" && v21.AssemblyVersion == "21.0.0.0"
            && v21.RegistryViews.SequenceEqual(["Registry64"]) && v21.KeyPath.EndsWith(@"Openness\21.0\PublicAPI\21.0.0.0\net48", StringComparison.Ordinal),
            "the V21 net48 registration is modular with the version key's PortalVersion and the API key's EngineeringVersion");
        check(rows.All(r => !r.SentinelPath.Contains("someone", StringComparison.Ordinal)), "AllowList and Whitelist entries are never parsed as registrations");
        var shuffled = layout.AsEnumerable().Reverse().ToList();
        check(OpennessInstallations.ParseRegistry(shuffled).Select(r => r.KeyPath).SequenceEqual(rows.Select(r => r.KeyPath)),
            "the order is deterministic whatever the registry enumeration order, and a second parse of the same keys does not throw");
        var future = OpennessInstallations.ParseRegistry([new("Registry64", @"22.0\PublicAPI\22.0\net48", Values(("Siemens.Engineering.Base", @"D:\V22\Siemens.Engineering.Base.dll"))),
            new("Registry64", @"22.0\PublicAPI\22.0", Values(("Siemens.Engineering.Base", @"D:\V22b\Siemens.Engineering.Base.dll")))]);
        check(future.Count == 2 && future.All(r => r.RegistryFamily == "modular"), "the family follows the value present, not the number of parts of the key name");
        var empty = new List<string>();
        check(OpennessInstallations.ParseRegistry([new("Registry64", @"19.0\PublicAPI\19.0.0.0", Values(("Siemens.Engineering", " ")))], empty).Count == 0 && empty.Count == 1,
            "an empty sentinel value is skipped with a warning");
        check(OpennessInstallations.IsVersionName("21.0") && OpennessInstallations.IsVersionName("21.0.0.0") && !OpennessInstallations.IsVersionName("AllowList")
            && !OpennessInstallations.IsVersionName("21.0.0.0.0") && !OpennessInstallations.IsVersionName(null), "only version-named keys are opened");

        // --- Family classifier ---
        check(OpennessInstallations.ClassifyFamily(["siemens.engineering.base.dll", "Siemens.Engineering.Step7.dll"]) == "modular"
            && OpennessInstallations.ClassifyFamily([@"C:\x\Siemens.Engineering.dll", "Siemens.Engineering.Hmi.dll"]) == "monolith"
            && OpennessInstallations.ClassifyFamily(["Siemens.Engineering.Base.dll", "Siemens.Engineering.dll"]) == "modular"
            && OpennessInstallations.ClassifyFamily(["Siemens.Engineering.AddIn.Base.dll"]) == "unknown" && OpennessInstallations.ClassifyFamily([]) == "unknown",
            "Siemens.Engineering.Base.dll means modular, Siemens.Engineering.dll monolith, neither unknown (case-insensitive, paths allowed)");
        check(OpennessInstallations.RegistryFamily(Values(("Siemens.Engineering.Base", "x"))) == "modular" && OpennessInstallations.RegistryFamily(Values(("Siemens.Engineering", "x"))) == "monolith"
            && OpennessInstallations.RegistryFamily(Values(("EngineeringVersion", "V21"))) == "unknown", "the registry family comes from the value name");
        var noStartdrive = OpennessInstallations.EvaluateDirectory(Modular("D:\\api", "Siemens.Engineering.Startdrive.dll"));
        check(noStartdrive.Family == "modular" && !noStartdrive.CompileComplete && noStartdrive.MissingCompileReferences.SequenceEqual(["Siemens.Engineering.Startdrive.dll"])
            && noStartdrive.MissingRuntimeReferences.Count == 0, "a modular directory without Startdrive runs but is not complete enough to compile the worker");
        check(OpennessInstallations.EvaluateDirectory(Modular("D:\\api", "Siemens.Engineering.Step7.dll")).MissingRuntimeReferences.SequenceEqual(["Siemens.Engineering.Step7.dll"]),
            "Step7 is a run-time requirement of the V21 worker");

        // --- Host configuration verdicts ---
        OpennessHostConfiguration Verdict(int tia, OpennessDirectoryFacts facts, string source = "explicit") =>
            OpennessInstallations.EvaluateHostConfiguration(tia, facts.Path, source, facts, []);
        var cases = new (string Label, OpennessHostConfiguration Result, string? Code)[]
        {
            ("missing", Verdict(21, new(@"C:\bogus\api", false, null, [])), "ApiDirectoryMissing"),
            ("unreadable", Verdict(21, new(@"C:\locked", true, "UnauthorizedAccessException", [])), "ApiDirectoryUnreadable"),
            ("no sentinel", Verdict(21, new(@"C:\empty", true, null, [File("Siemens.Engineering.AddIn.Base.dll")])), "SentinelMissing"),
            ("monolith for 21", Verdict(21, Monolith(@"C:\v20", 20)), "FamilyMismatch"),
            ("modular for 19", Verdict(19, Modular(@"C:\v21")), "FamilyMismatch"),
            ("unreadable identity", Verdict(21, new(@"C:\bad", true, null, OpennessInstallations.ModularCompileReferences.Select(n => n == "Siemens.Engineering.Base.dll" ? File(n, null, "BadImageFormatException") : File(n)).ToList())), "AssemblyUnreadable"),
            ("wrong major", Verdict(19, Monolith(@"C:\v20", 20)), "AssemblyVersionMismatch"),
            ("no Step7", Verdict(21, Modular(@"C:\v21", "Siemens.Engineering.Step7.dll")), "ApiDirectoryIncomplete"),
            ("valid 21", Verdict(21, Modular(@"C:\v21")), null),
            ("valid 21 without Startdrive", Verdict(21, Modular(@"C:\v21", "Siemens.Engineering.Startdrive.dll")), null),
            ("valid 19", Verdict(19, Monolith(@"C:\v19", 19)), null),
        };
        foreach (var (label, verdict, code) in cases)
            check(verdict.Valid == (code is null) && verdict.ReasonCode == code && verdict.Reason.Length > 0, $"Host configuration {label}: valid={code is null}, reasonCode={code ?? "null"}");
        check(cases[0].Result.Reason.Contains(@"C:\bogus\api", StringComparison.Ordinal) && cases[0].Result.Reason.StartsWith("--api-dir", StringComparison.Ordinal),
            "the reason names the option and the exact directory");
        check(cases[3].Result.Reason.Contains("modular", StringComparison.Ordinal) && cases[3].Result.Reason.Contains("Siemens.Engineering.dll", StringComparison.Ordinal),
            "a family mismatch says which family is needed and which was found");
        check(cases[9].Result.Reason.Contains("Siemens.Engineering.Startdrive.dll", StringComparison.Ordinal) && !cases[9].Result.CompileComplete, "a valid directory still names absent product assemblies");

        // --- Worker default resolution ---
        check(OpennessInstallations.WorkerDefaultApiDirectory(21, layout) == ($@"{V21}\PublicAPI\V21\net48", "registry"), "without --api-dir the V21 worker's registered directory is used");
        check(OpennessInstallations.WorkerDefaultApiDirectory(19, layout) == ($@"{V19Default}", "default"), "without a 19.0 registration the V19 worker falls back to its setup default");
        check(OpennessInstallations.WorkerDefaultApiDirectory(21, layout.Where(k => k.View == "Registry32").ToList()).Source == "default",
            "the workers read Registry64 only, so a Registry32 registration does not count");

        // --- Processes ---
        var installations = OpennessInstallations.Installations(rows, Probe, []);
        // The Portal's file version encodes the TIA version times 100 (V21 Update 3 on this machine: 2100.0.121.1).
        var portal = OpennessInstallations.EvaluateProcess(new(4242, $@"{V21}\Bin\Siemens.Automation.Portal.exe", "2100.0.121.1", "2100.0.121.1", true, null), installations, _ => true);
        check(portal.InstallationRoot == V21 && portal.PublicApiDirectory == $@"{V21}\PublicAPI" && portal.MatchingInstallations.SequenceEqual(["21.0/21.0.0.0/net48"])
            && portal.MatchesDiscoveredApi && portal.Major == 21 && portal.Mode == "withUserInterface", "a running V21 Portal is matched to the API registered below its installation");
        var v20Portal = OpennessInstallations.EvaluateProcess(new(7, $@"{V20}\Bin\Siemens.Automation.Portal.exe", "20.0.1.2", null, false, null), installations, _ => true);
        check(v20Portal.MatchingInstallations.Count == 4 && v20Portal.Mode == "unknown" && v20Portal.Major == 20, "a V20 Portal matches its four APIs; without a main window the mode stays unknown");
        check(OpennessInstallations.PortalMajor("1900.0.400.1") == 19 && OpennessInstallations.PortalMajor("21.0") == 21 && OpennessInstallations.PortalMajor(null) is null,
            "the Portal major is read from both version forms (2100.x and 21.x)");
        var denied = OpennessInstallations.EvaluateProcess(new(9, null, null, null, null, "Main module unreadable: Win32Exception"), installations, _ => true);
        check(denied.InstallationRoot is null && !denied.MatchesDiscoveredApi && denied.Error is not null, "an unreadable process is listed with its error, not guessed");

        // --- Whole report on fixtures ---
        var report = OpennessInstallations.Compose(19, null, @"C:\w\TiaMcp.Openness.V19.exe", layout, ["Registry64", "Registry32"], [], Probe,
            [new(4242, $@"{V21}\Bin\Siemens.Automation.Portal.exe", "21.0.300.1", null, true, null)], _ => true, _ => false);
        check(report.SchemaVersion == "openness-installations.v1" && report.Installations.Count == 5 && report.Processes.Count == 1 && !report.Scope.SiemensAssembliesLoaded && !report.Scope.TiaStartedOrAttached,
            "the report has installations, processes, hostConfiguration, warnings and its read-only scope");
        check(report.Installations.Take(3).All(i => i.CompatibilityApi) && !report.Installations[3].CompatibilityApi && !report.Installations[4].CompatibilityApi,
            "APIs 17..19 under TIA 20.0 are marked as compatibility APIs");
        check(!report.HostConfiguration.Valid && report.HostConfiguration.ReasonCode == "ApiDirectoryMissing" && report.HostConfiguration.ApiDirectorySource == "default"
            && report.HostConfiguration.SuggestedApiDirectories.Count == 0 && report.HostConfiguration.WorkerExists == false,
            "--tia-version 19 on this layout is invalid, and V20's compatibility V19 API is not suggested because it connects to TIA V20");
        check(report.Warnings.Any(w => w.Contains("registered only in Registry64", StringComparison.Ordinal)), "a registration present in one view only is warned about");
        check(report.ApiDirectoryCandidates.Select(c => c.Major).SequenceEqual([17, 18, 19, 20, 21]) && report.ApiDirectoryCandidates.Last().Family == "modular",
            "candidates for --api-dir are listed per major version");
        var good = OpennessInstallations.Compose(21, $@"{V20}\PublicAPI\V20", null, layout, ["Registry64"], [], Probe, [], _ => true, _ => true);
        check(!good.HostConfiguration.Valid && good.HostConfiguration.ReasonCode == "FamilyMismatch" && good.HostConfiguration.SuggestedApiDirectories.SequenceEqual([$@"{V21}\PublicAPI\V21\net48"])
            && good.HostConfiguration.Reason.Contains("--api-dir", StringComparison.Ordinal), "a wrong --api-dir is refused with the discovered directory that fits");

        // --- Host tool: a bogus --api-dir, no worker call ---
        string bogus = Path.Combine(artifacts, "no-such-openness-api");
        var reject = new RejectBridge();
        var tools = new TiaTools(reject, HostOptions.Parse(["--api-dir", bogus, "--artifacts", artifacts]));
        var result = tools.OpennessInstallationsReport();
        var host = result.StructuredContent!.Value.GetProperty("hostConfiguration");
        check(result.IsError != true && !host.GetProperty("valid").GetBoolean() && host.GetProperty("reasonCode").GetString() == "ApiDirectoryMissing"
            && host.GetProperty("reason").GetString()!.Contains(Path.GetFullPath(bogus), StringComparison.Ordinal) && host.GetProperty("apiDirectorySource").GetString() == "explicit",
            "openness_installations reports a bogus --api-dir as valid:false with ApiDirectoryMissing and the exact path");
        foreach (string key in new[] { "installations", "apiDirectoryCandidates", "processes", "hostConfiguration", "warnings", "scope" })
            check(result.StructuredContent.Value.TryGetProperty(key, out _), "openness_installations returns " + key);
        var identity = tools.HostBuildIdentity().StructuredContent!.Value.GetProperty("opennessConfiguration");
        check(!identity.GetProperty("valid").GetBoolean() && identity.GetProperty("reasonCode").GetString() == "ApiDirectoryMissing", "host_build_identity reports the same configuration verdict");
        check(reject.Calls == 0 && !Directory.Exists(bogus), "neither tool calls the worker or creates the configured directory");
        check(AppDomain.CurrentDomain.GetAssemblies().All(a => a.GetName().Name?.StartsWith("Siemens.Engineering", StringComparison.Ordinal) != true),
            "no Siemens.Engineering assembly was loaded into the process");

        await SchemaToolChecks(check, artifacts);
    }

    private const string V19Default = @"C:\Program Files\Siemens\Automation\Portal V19\PublicAPI\V19";

    private static string? Code(CallToolResult result) =>
        result.StructuredContent is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null;

    private static async Task SchemaToolChecks(Action<bool, string> check, string artifacts)
    {
        var options = new HostOptions("", artifacts, null, 60, false, "", null);
        var calls = new List<(string Operation, JsonObject Arguments)>();
        var bridge = new FakeBridge((operation, arguments) =>
        {
            calls.Add((operation, JsonNode.Parse(JsonSerializer.Serialize(arguments))!.AsObject()));
            return JsonDocument.Parse("""{"schemaVersion":"object-schema.v1","paging":{"truncated":false,"pageCursor":null}}""").RootElement;
        });
        var tools = new TiaTools(bridge, options);
        JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;
        var block = Json("""{"kind":"block","objectPath":"/projects/P/plcs/PLC_1/blocks/Main"}""");

        var refusals = new (string Label, Func<Task<CallToolResult>> Call, string Code)[]
        {
            ("selectors must be an object", () => tools.ObjectSchema(Json("[]"), default), "InvalidRequest"),
            ("maxRows 0", () => tools.ObjectSchema(block, default, maxRows: 0), "InvalidRequest"),
            ("maxRows 2001", () => tools.ObjectSchema(block, default, maxRows: 2001), "InvalidRequest"),
            ("a foreign cursor", () => tools.ObjectSchema(block, default, pageCursor: "offset=500"), "InvalidCursor"),
            ("includeValues without valuesFor", () => tools.ObjectSchema(block, default, includeValues: true), "InvalidRequest"),
            ("valuesFor without includeValues", () => tools.ObjectSchema(block, default, valuesFor: ["Name"]), "InvalidRequest"),
            ("65 value names", () => tools.ObjectSchema(block, default, includeValues: true, valuesFor: Enumerable.Range(0, 65).Select(i => "A" + i).ToArray()), "InvalidRequest"),
            ("a repeated value name", () => tools.ObjectSchema(block, default, includeValues: true, valuesFor: ["Name", "Name"]), "InvalidRequest"),
            ("a childPath step with index and name", () => tools.ObjectSchema(block, default, Json("""[{"composition":"DeviceItems","index":0,"name":"x"}]""")), "InvalidRequest"),
            ("nine childPath steps", () => tools.ObjectSchema(block, default, Json("[" + string.Join(",", Enumerable.Repeat("""{"composition":"A","index":0}""", 9)) + "]")), "InvalidRequest"),
            ("a tool argument inside selectors", () => tools.ObjectSchema(Json("""{"kind":"block","valuesFor":["Name"]}"""), default), "InvalidRequest"),
            ("a blank serviceType", () => tools.ObjectServiceProbe(block, " ", default), "InvalidRequest"),
            ("a malformed serviceChildPath", () => tools.ObjectServiceProbe(block, "Siemens.Engineering.HW.Features.SoftwareContainer", default, serviceChildPath: Json("""{"composition":"x"}""")), "InvalidRequest"),
            ("an unknown valid_types context", () => tools.ValidTypes(block, "everything", default), "InvalidRequest"),
            ("creation without compositionName", () => tools.ValidTypes(block, "creation", default), "InvalidRequest"),
            ("generic without methodName", () => tools.ValidTypes(block, "generic", default), "InvalidRequest"),
            ("a negative offset", () => tools.ValidTypes(block, "service", default, offset: -1), "InvalidRequest"),
        };
        foreach (var (label, call, code) in refusals)
            check(Code(await call()) == code, "object_schema tools refuse " + label + " with " + code + " before the worker");
        check(calls.Count == 0, "no refused request reached the worker");

        await tools.ObjectSchema(block, default, Json("""[{"composition":"DeviceItems","index":1}]"""), includeValues: true, valuesFor: ["Name", "Number"], maxRows: 10,
            pageCursor: "os1.10.0123456789abcdef");
        var sent = calls.Single();
        check(sent.Operation == "object_schema" && sent.Arguments["kind"]!.GetValue<string>() == "block" && sent.Arguments["maxRows"]!.GetValue<int>() == 10
            && sent.Arguments["pageCursor"]!.GetValue<string>() == "os1.10.0123456789abcdef" && sent.Arguments["valuesFor"]!.AsArray().Count == 2
            && sent.Arguments["childPath"]!.AsArray().Count == 1 && sent.Arguments["includeCreation"]!.GetValue<bool>() == false,
            "object_schema passes selectors, childPath, values, paging and section flags to the worker unchanged");
        calls.Clear();
        await tools.ObjectServiceProbe(block, "Siemens.Engineering.MC.Drives.DriveObjectContainer", default, serviceChildPath: Json("""[{"composition":"DriveObjects","index":0}]"""));
        check(calls.Single().Operation == "object_service_probe" && calls[0].Arguments["serviceType"]!.GetValue<string>() == "Siemens.Engineering.MC.Drives.DriveObjectContainer"
            && calls[0].Arguments["serviceChildPath"]!.AsArray().Count == 1, "object_service_probe sends the exact service type and the steps below it");
        calls.Clear();
        await tools.ValidTypes(block, "generic", default, methodName: "GetService", genericParameter: 0, maxRows: 50, offset: 50);
        check(calls.Single().Operation == "valid_types" && calls[0].Arguments["context"]!.GetValue<string>() == "generic" && calls[0].Arguments["offset"]!.GetValue<int>() == 50,
            "valid_types sends the context, method and paging");
    }
}
