using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.Core;
using TiaMcp.Core.Libraries;
using TiaMcp.Host;

/// <summary>#365 library_compare_sweep: input classification and resolution, type/dependency/master-copy rows and their status
/// mapping, CSV flattening, and the Host loop with a fake worker: failures are retained and the sweep continues, a lost worker
/// stops it, the time budget, truncation, the retained report with digest and size, paging, and the read-only source guard.</summary>
internal static class LibrarySweepChecks
{
    private const string I = "11111111-1111-1111-1111-111111111111", O = "22222222-2222-2222-2222-222222222222", E = "33333333-3333-3333-3333-333333333333", L = "44444444-4444-4444-4444-444444444444";
    private const string I1 = "aaaaaaaa-0000-0000-0000-000000000001", I2 = "aaaaaaaa-0000-0000-0000-000000000002", O1 = "bbbbbbbb-0000-0000-0000-000000000001",
        E1 = "cccccccc-0000-0000-0000-000000000001", L1 = "dddddddd-0000-0000-0000-000000000001";

    private static JsonObject Version(string guid, string number, bool isDefault, params (string Type, string Name, string Guid, string Number)[] dependencies) => new()
    {
        ["versionGuid"] = guid, ["version"] = number, ["state"] = "Committed", ["isDefault"] = isDefault,
        ["dependencies"] = new JsonArray([.. dependencies.Select(d => (JsonNode)new JsonObject { ["typeGuid"] = d.Type, ["typeName"] = d.Name, ["versionGuid"] = d.Guid, ["version"] = d.Number })]),
    };

    private static JsonObject Type(string guid, string name, params JsonObject[] versions) => new()
    { ["path"] = "/types/" + name, ["name"] = name, ["typeGuid"] = guid, ["status"] = "Consistent", ["versions"] = new JsonArray([.. versions]) };

    private static JsonObject Master(string path, params (string Type, string Name)[] contents) => new()
    {
        ["path"] = path, ["name"] = path.Split('/').Last(), ["creationDate"] = "2026-12-08T10:00:00.0000000Z",
        ["contents"] = new JsonArray([.. contents.Select(c => (JsonNode)new JsonObject { ["type"] = c.Type, ["name"] = c.Name })]),
    };

    // Reference: Inner 1.0.0 and 1.1.0 (default), Outer 1.0.0 requiring Inner 1.0.0, Extra 1.0.0; one block master copy.
    internal static JsonObject ReferenceFacts() => new()
    {
        ["types"] = new JsonArray(Type(I, "Inner", Version(I1, "1.0.0", false), Version(I2, "1.1.0", true)),
            Type(O, "Outer", Version(O1, "1.0.0", true, (I, "Inner", I1, "1.0.0"))), Type(E, "Extra", Version(E1, "1.0.0", true))),
        ["masterCopies"] = new JsonArray(Master("/masterCopies/Block_1", ("Siemens.Engineering.SW.Blocks.FC", "Block_1")), Master("/masterCopies/OnlyRef", ("Siemens.Engineering.SW.Tags.PlcTagTable", "T"))),
        ["truncated"] = false,
    };

    // Input: Inner 1.0.0 (default), Outer 1.0.0 requiring Inner 1.0.0, a local type the reference lacks; Extra missing.
    internal static JsonObject InputFacts(bool truncated = false) => new()
    {
        ["types"] = new JsonArray(Type(I, "Inner", Version(I1, "1.0.0", true)), Type(O, "Outer", Version(O1, "1.0.0", true, (I, "Inner", I1, "1.0.0"))),
            Type(L, "=Local", Version(L1, "1.0.0", true))),
        ["masterCopies"] = new JsonArray(Master("/masterCopies/block_1", ("Siemens.Engineering.SW.Blocks.FB", "Block_1"))),
        ["truncated"] = truncated,
    };

    private static JsonArray NativeRows() => JsonNode.Parse("""
        [{"left":"Ref","right":"P","status":"ContainerContentsDifferent","depth":0},
         {"left":"Types","right":"Types","status":"ContainerContentsDifferent","depth":1},
         {"left":"Inner","right":"Inner","status":"ObjectsDifferent","depth":2},
         {"left":"Extra","right":"","status":"RightMissing","depth":2},
         {"left":null,"right":"=Local","status":"LeftMissing","depth":2},
         {"left":"Outer","right":"Outer","status":"ObjectsIdentical","depth":2},
         {"left":"Master copies","right":"Master copies","status":"ContainerContentsIdentical","depth":1}]
        """)!.AsArray();

    private static T Refuses<T>(Action<bool, string> check, string code, Func<T> action, string label)
    {
        try { action(); check(false, label + " must refuse with " + code); }
        catch (BridgeException error) { check(error.Code == code, label + ": expected " + code + ", got " + error.Code + " " + error.Message); }
        return default!;
    }

    private static string Code(CallToolResult result) =>
        result.StructuredContent is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString()! : "";

    internal static async Task Run(Action<bool, string> check, string artifacts)
    {
        Directory.CreateDirectory(artifacts);
        Classification(check);
        Resolution(check, Path.Combine(artifacts, "resolve"));
        Rows(check);
        await Runner(check, Path.Combine(artifacts, "runner"));
        await HostTool(check, Path.Combine(artifacts, "host"));
        SourceGuard(check);
    }

    private static void Classification(Action<bool, string> check)
    {
        foreach (var (path, kind, version, code) in new (string, string, int?, string?)[]
        {
            (@"C:\p\A.ap21", "project", 21, null), (@"C:\p\A.AP21", "project", 21, null), (@"C:\l\L.al21", "globalLibrary", 21, null),
            (@"C:\l\L.zal21", "globalLibraryArchive", 21, null), (@"C:\p\Old.ap20", "project", 20, "UpgradeRequired"), (@"C:\l\Old.al17", "globalLibrary", 17, "UpgradeRequired"),
            (@"C:\p\New.ap22", "project", 22, "UnsupportedVersion"), (@"C:\p\S.als21", "localSession", 21, "UnsupportedInput"),
            (@"C:\p\A.zap21", "projectArchive", 21, "UnsupportedInput"), (@"C:\p\readme.txt", "unsupported", null, "UnsupportedInput"),
        })
        {
            var result = LibrarySweep.Classify(path);
            check(result.Kind == kind && result.TiaVersion == version && result.ErrorCode == code, $"Classify {path}: {result}");
        }
    }

    private static void Resolution(Action<bool, string> check, string root)
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(Path.Combine(root, "sub", "deep"));
        foreach (string file in new[] { @"sub\A.ap21", @"sub\deep\B.al21", "C.ap20", "readme.txt", "D.als21" }) File.WriteAllText(Path.Combine(root, file), "x");
        string explicitInput = Path.Combine(root, "sub", "A.ap21");
        var resolved = LibrarySweep.ResolveInputs([explicitInput, explicitInput], root, "*", true, 100);
        check(resolved.Paths.Count == 4 && resolved.Paths[0] == explicitInput, "Explicit inputs come first, de-duplicated with the folder: " + string.Join(";", resolved.Paths));
        check(resolved.Report["ignoredFiles"]!.GetValue<int>() == 1 && resolved.Report["duplicates"]!.AsArray().Count == 2, "readme.txt is ignored, the repeated input reported as duplicate");
        check(resolved.Paths.Any(p => p.EndsWith("C.ap20", StringComparison.Ordinal)) && resolved.Paths.Any(p => p.EndsWith("D.als21", StringComparison.Ordinal)), "Older and session files are resolved, to become failure rows, never silently dropped");
        var flat = LibrarySweep.ResolveInputs([], root, "*.a*21", false, 100);
        check(flat.Paths.Count == 1 && flat.Paths[0].EndsWith("D.als21", StringComparison.Ordinal), "recursive=false and pattern limit the folder: " + string.Join(";", flat.Paths));
        Refuses(check, "SweepLimitExceeded", () => LibrarySweep.ResolveInputs([], root, "*", true, 3), "more inputs than maxInputs");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ResolveInputs(["relative.ap21"], null, "*", true, 10), "a relative input");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ResolveInputs([], null, "*", true, 10), "no inputs and no folder");
        Refuses(check, "InputNotFound", () => LibrarySweep.ResolveInputs([], Path.Combine(root, "missing"), "*", true, 10), "a missing folder");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ResolveInputs([], root, @"..\*", true, 10), "a pattern naming folders");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ParseRequest(new JsonObject { ["referenceLibraryId"] = "x", ["inputs"] = new JsonArray("C:\\a.ap21"), ["rowLimit"] = 3 }), "an unknown field");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ParseRequest(new JsonObject { ["referenceLibraryId"] = "x", ["report"] = "xml" }), "report=xml");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ParseRequest(new JsonObject { ["referenceLibraryId"] = "x", ["maxInputs"] = 501 }), "maxInputs 501");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ParseRequest(new JsonObject { ["inputs"] = new JsonArray("C:\\a.ap21") }), "no referenceLibraryId");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ParsePageRequest(new JsonObject { ["reportId"] = "../x" }), "a malformed reportId");
        Refuses(check, "InvalidRequest", () => LibrarySweep.ParsePageRequest(new JsonObject { ["reportId"] = "ls-" + new string('a', 32), ["section"] = "typeRows" }), "a row section without inputIndex");
        var defaults = LibrarySweep.ParseRequest(new JsonObject { ["referenceLibraryId"] = "x", ["inputs"] = new JsonArray("C:\\a.ap21") });
        check(defaults is { IncludeOutdatedDependencies: true, IncludeMasterCopyDescriptions: true, ReportFormat: "json", MaxInputs: 100, RowBudget: 10000, Recursive: true }, "Defaults per the issue");
    }

    private static JsonObject Row(JsonArray rows, string field, string value) => rows.OfType<JsonObject>().Single(r => r[field]?.GetValue<string>() == value);

    private static void Rows(Action<bool, string> check)
    {
        // Status mapping of one dependency side and the overall finding.
        var inner = Type(I, "Inner", Version(I1, "1.0.0", false), Version(I2, "1.1.0", true));
        check(LibrarySweep.SideStatus("1.0.0", I1, inner) == "outdated", "An older required version than the default is outdated");
        check(LibrarySweep.SideStatus("1.1.0", I2, inner) == "current", "The default itself is current");
        check(LibrarySweep.SideStatus("1.2.0", null, inner) == "aheadOfDefault", "A newer required version is ahead of the default");
        check(LibrarySweep.SideStatus("1.1.0", I1, inner) == "differentVersionGuid", "The default number with another GUID is flagged");
        check(LibrarySweep.SideStatus("1.0.0", I1, null) == "missing", "A missing dependency type");
        check(LibrarySweep.SideStatus("1.0.0", I1, Type(I, "Inner", Version(I1, "1.0.0", false))) == "noDefault", "A type without default");
        check(LibrarySweep.DependencyStatus("current", "outdated") == "outdated" && LibrarySweep.DependencyStatus("outdated", "current") == "outdated", "Outdated on either side wins");
        check(LibrarySweep.DependencyStatus("current", "missing") == "missingInReference" && LibrarySweep.DependencyStatus("current", "current") == "current", "Missing in the reference; all current");
        check(LibrarySweep.DependencyStatus("missing", "current") == "missingInInput" && LibrarySweep.DependencyStatus("aheadOfDefault", "current") == "aheadOfDefault", "Missing in input; ahead");
        check(LibrarySweep.VersionStatus(inner, Type(I, "Inner", Version(I2, "1.1.0", true))) == "equal", "Same default version and GUID is equal");
        check(LibrarySweep.VersionStatus(inner, Type(I, "Inner", Version("ffffffff-0000-0000-0000-000000000000", "1.1.0", true))) == "sameVersionDifferentGuid", "Same number, other GUID");
        check(LibrarySweep.VersionStatus(inner, Type(I, "Inner", Version("ffffffff-0000-0000-0000-000000000000", "1.10.0", true))) == "inputNewer", "Versions compare numerically (1.10 > 1.1)");

        var types = LibrarySweep.TypeRows(ReferenceFacts(), InputFacts());
        check(types.Count == 4, "One row per type in either library");
        check(Row(types, "typeName", "Inner")["versionStatus"]!.GetValue<string>() == "referenceNewer", "Inner: the reference default 1.1.0 is newer");
        check(Row(types, "typeName", "Outer")["versionStatus"]!.GetValue<string>() == "equal" && Row(types, "typeName", "Outer")["versionsDiffer"]!.GetValue<bool>() == false, "Outer: equal");
        check(Row(types, "typeName", "Extra")["versionStatus"]!.GetValue<string>() == "missingInInput", "Extra exists only in the reference");
        check(Row(types, "typeName", "=Local")["versionStatus"]!.GetValue<string>() == "missingInReference", "Local exists only in the input");
        check(Row(types, "typeName", "Inner")["versionSetsDiffer"]!.GetValue<bool>(), "Inner: the version sets differ");

        var findings = LibrarySweep.DependencyFindings(ReferenceFacts(), InputFacts());
        var outer = Row(findings, "typeName", "Outer");
        check(findings.Count == 1 && outer["status"]!.GetValue<string>() == "outdated" && outer["inputStatus"]!.GetValue<string>() == "current"
              && outer["referenceStatus"]!.GetValue<string>() == "outdated" && outer["referenceDefault"]!.GetValue<string>() == "1.1.0" && outer["requiredVersion"]!.GetValue<string>() == "1.0.0",
              "Outer 1.0.0 requires Inner 1.0.0: current in the input, outdated against the reference default 1.1.0: " + outer.ToJsonString());

        var masters = LibrarySweep.MasterCopyRows(ReferenceFacts(), InputFacts());
        check(masters.Count == 2, "Master copies pair by path case-insensitively");
        check(Row(masters, "status", "contentDescriptionsDiffer")["inputContents"]!.GetValue<string>() == "Siemens.Engineering.SW.Blocks.FB:Block_1", "Different content descriptions are reported with both sides");
        check(Row(masters, "status", "missingInInput")["path"]!.GetValue<string>() == "/masterCopies/OnlyRef", "A master copy only in the reference");

        var compare = LibrarySweep.CompareRows(NativeRows());
        check(compare[3]!["path"]!.GetValue<string>() == "P/Types/Extra" && compare[4]!["path"]!.GetValue<string>() == "P/Types/=Local" && compare[6]!["path"]!.GetValue<string>() == "P/Master copies",
            "Native rows keep library_compare's fields and gain the name path: " + string.Join(";", compare.Select(r => r!["path"])));
        var summary = LibrarySweep.Summary(compare, types, findings, masters);
        check(summary["equal"]!.GetValue<int>() == 1 && summary["differing"]!.GetValue<int>() == 1 && summary["leftMissing"]!.GetValue<int>() == 1
              && summary["rightMissing"]!.GetValue<int>() == 1 && summary["outdated"]!.GetValue<int>() == 1, "Summary counts: " + summary.ToJsonString());
    }

    private sealed class SweepWorker
    {
        public readonly List<(string Operation, JsonObject Arguments)> Calls = [];
        public Func<string, JsonObject, JsonElement>? Override;
        public JsonElement Answer(string operation, object? arguments)
        {
            var args = JsonNode.Parse(JsonSerializer.Serialize(arguments, BridgeProtocol.Json))!.AsObject();
            Calls.Add((operation, args));
            if (Override?.Invoke(operation, args) is { ValueKind: not JsonValueKind.Undefined } overridden) return overridden;
            if (operation == "library_compare_sweep_reference")
                return JsonSerializer.SerializeToElement(new JsonObject { ["reference"] = new JsonObject { ["libraryId"] = "library-r", ["name"] = "Ref", ["kind"] = "UserGlobalLibrary" }, ["facts"] = ReferenceFacts() });
            string path = args["path"]!.GetValue<string>();
            if (path.EndsWith("Locked.ap21", StringComparison.Ordinal)) throw new BridgeOperationException("InputOpenFailed", "TIA could not open the project read-only: corrupt",
                JsonSerializer.SerializeToElement(new { opened = false, closed = false, nativeMessage = "corrupt" }));
            bool library = path.EndsWith(".al21", StringComparison.Ordinal);
            return JsonSerializer.SerializeToElement(new JsonObject
            {
                ["path"] = path, ["kind"] = library ? "globalLibrary" : "project", ["alreadyOpen"] = false, ["opened"] = true, ["closed"] = true, ["readOnly"] = true,
                ["projectName"] = library ? null : "P", ["libraryName"] = library ? "L" : "P project library", ["saved"] = false, ["compiled"] = false,
                ["compare"] = new JsonObject { ["items"] = NativeRows(), ["truncated"] = library },
                ["facts"] = InputFacts(),
            });
        }
    }

    private static void Inputs(string root, params string[] names)
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        foreach (string name in names) File.WriteAllText(Path.Combine(root, name), "fixture");
    }

    private static LibrarySweep.Request Request(string root, string[] names, string report = "json", int maxSeconds = 3600) =>
        LibrarySweep.ParseRequest(new JsonObject
        {
            ["referenceLibraryId"] = "library-r", ["inputs"] = new JsonArray([.. names.Select(n => (JsonNode)Path.Combine(root, n))]), ["report"] = report, ["maxSeconds"] = maxSeconds,
        });

    private static async Task Runner(Action<bool, string> check, string artifacts)
    {
        string inputs = Path.Combine(artifacts, "inputs");
        Inputs(inputs, "A.ap21", "Locked.ap21", "Old.ap20", "L.al21");
        var worker = new SweepWorker();
        var runner = new LibrarySweepRunner(new FakeBridge(worker.Answer), artifacts);
        var result = await runner.RunAsync(Request(inputs, ["A.ap21", "Locked.ap21", "Old.ap20", "Missing.ap21", "L.al21"], "csv"), default);
        var operations = worker.Calls.Select(c => c.Operation + ":" + Path.GetFileName(c.Arguments["path"]?.GetValue<string>() ?? "")).ToArray();
        check(operations.SequenceEqual(["library_compare_sweep_reference:", "library_compare_sweep_input:A.ap21", "library_compare_sweep_input:Locked.ap21", "library_compare_sweep_input:L.al21"]),
            "Reference once, then one call per openable input; older and missing inputs never reach the worker: " + string.Join(", ", operations));
        check(worker.Calls.Skip(1).All(c => c.Arguments["artifactDirectory"]!.GetValue<string>().EndsWith("library-sweeps", StringComparison.Ordinal) && c.Arguments["maxRows"]!.GetValue<int>() == 10000), "Each input call carries the working directory and row budget");
        var aggregate = result["aggregate"]!;
        check(aggregate["compared"]!.GetValue<int>() == 2 && aggregate["failed"]!.GetValue<int>() == 3 && aggregate["notRun"]!.GetValue<int>() == 0, "A failure does not stop the sweep: " + aggregate.ToJsonString());
        var failed = aggregate["failedInputs"]!.AsArray().Select(f => f!["code"]!.GetValue<string>()).ToArray();
        check(failed.SequenceEqual(["InputOpenFailed", "UpgradeRequired", "InputNotFound"]), "The aggregate names each failed input and its code: " + string.Join(",", failed));
        var entries = result["inputs"]!.AsArray();
        check(entries[1]!["error"]!["nativeMessage"]!.GetValue<string>() == "corrupt" && entries[1]!["opened"]!.GetValue<bool>() == false, "The worker refusal is retained with its native message");
        check(entries.All(e => e!["compareRows"] is null && e["typeRows"] is null), "The direct result carries no row arrays");
        check(entries[0]!["counts"]!["typeRows"]!.GetValue<int>() == 4 && entries[0]!["summary"]!["outdated"]!.GetValue<int>() == 1, "Per-input counts and summary");
        check(entries[4]!["truncated"]!["compareRows"]!.GetValue<bool>() && result["complete"]!.GetValue<bool>() == false
              && result["incompleteReasons"]!.AsArray().Any(r => r!.GetValue<string>().Contains("truncated")), "A truncated input makes the run incomplete, explicitly");
        check(entries[0]!["sourceState"]!["unchanged"]!.GetValue<bool>(), "The input folder is observed unchanged before and after");
        check(result["readOnly"]!["saved"]!.GetValue<bool>() == false && result["readOnly"]!["inputsLeftOpen"]!.AsArray().Count == 0, "Read-only statement and no input left open");

        var json = result["artifacts"]!["json"]!; var csv = result["artifacts"]!["csv"]!;
        byte[] bytes = File.ReadAllBytes(json["path"]!.GetValue<string>());
        check(Convert.ToHexStringLower(SHA256.HashData(bytes)) == json["sha256"]!.GetValue<string>() && bytes.Length == json["bytes"]!.GetValue<long>(), "The JSON report has its digest and size");
        var report = JsonNode.Parse(bytes)!.AsObject();
        check(report["inputs"]![0]!["typeRows"]!.AsArray().Count == 4 && report["inputs"]![0]!["dependencyFindings"]!.AsArray().Count == 1, "The retained report holds every row");
        string text = Encoding.UTF8.GetString(File.ReadAllBytes(csv["path"]!.GetValue<string>()));
        string[] lines = text.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        check(lines[0].StartsWith("inputIndex,inputPath,inputKind,inputStatus,section,path,name,typeGuid,referenceVersion,inputVersion,status", StringComparison.Ordinal), "CSV header");
        var body = lines.Skip(1).ToArray();
        check(body.Count(l => l.Contains(",type,")) == 8 && body.Count(l => l.Contains(",dependency,")) == 2 && body.Count(l => l.Contains(",failure,")) == 3 && body.Length == 31, "CSV rows per section: " + body.Length);
        check(lines.Any(l => l.Contains(",'=Local,")) && !lines.Any(l => l.Contains(",=Local,")), "A value read as a formula gains a leading apostrophe");
        check(lines.Any(l => l.Contains("\"TIA could not open the project read-only: corrupt\"") || l.Contains("TIA could not open the project read-only: corrupt")), "The failure row carries the message");
        check(lines.Any(l => l.Contains(",outdated,,Inner,1.0.0,1.1.0,1.0.0,")), "The outdated dependency is a CSV row: dependency, required, reference default, input default");

        // Paging the retained report.
        string id = result["reportId"]!.GetValue<string>();
        var page = runner.Page(new LibrarySweep.PageRequest(id, "typeRows", 0, 1, 2));
        check(page["totalRows"]!.GetValue<int>() == 4 && page["rows"]!.AsArray().Count == 2 && page["nextRowOffset"]!.GetValue<int>() == 3, "Paging returns the window and the next offset");
        var last = runner.Page(new LibrarySweep.PageRequest(id, "typeRows", 0, 3, 200));
        check(last["rows"]!.AsArray().Count == 1 && last["nextRowOffset"] is null, "The last page has no next offset");
        var summaries = runner.Page(new LibrarySweep.PageRequest(id, "inputs", null, 0, 200));
        check(summaries["totalRows"]!.GetValue<int>() == 5 && summaries["rows"]![0]!["typeRows"] is null, "Section inputs pages the summaries without rows");
        var failurePage = runner.Page(new LibrarySweep.PageRequest(id, "compareRows", 1, 0, 200));
        check(failurePage["inputStatus"]!.GetValue<string>() == "failed" && failurePage["totalRows"]!.GetValue<int>() == 0, "A failed input has no rows, and says so");
        Refuses(check, "ReportNotFound", () => runner.Page(new LibrarySweep.PageRequest("ls-" + new string('0', 32), "inputs", null, 0, 10)), "an unknown reportId");
        File.AppendAllText(json["path"]!.GetValue<string>(), " ");
        Refuses(check, "ArtifactChanged", () => runner.Page(new LibrarySweep.PageRequest(id, "inputs", null, 0, 10)), "a changed report");

        // A lost worker ends the sweep; the input in flight is unknown and the rest are not run.
        var lost = new SweepWorker { Override = (operation, args) => operation == "library_compare_sweep_input" && args["path"]!.GetValue<string>().EndsWith("Locked.ap21", StringComparison.Ordinal)
            ? throw new BridgeException("WorkerUnavailable", "pipe closed") : default };
        var stopped = await new LibrarySweepRunner(new FakeBridge(lost.Answer), artifacts).RunAsync(Request(inputs, ["A.ap21", "Locked.ap21", "L.al21"]), default);
        var states = stopped["inputs"]!.AsArray().Select(e => e!["status"]!.GetValue<string>()).ToArray();
        check(states.SequenceEqual(["compared", "outcomeUnknown", "notRun"]) && stopped["stoppedReason"]!.GetValue<string>() == "WorkerUnavailable" && !stopped["complete"]!.GetValue<bool>(),
            "A lost worker stops the sweep: " + string.Join(",", states));
        check(lost.Calls.Count == 3 && File.Exists(stopped["artifacts"]!["json"]!["path"]!.GetValue<string>()), "No input after the lost one is started; the partial report is retained");

        // The time budget is checked before each input.
        var now = DateTimeOffset.Parse("2026-12-08T10:00:00Z");
        var timed = new SweepWorker();
        var slow = await new LibrarySweepRunner(new FakeBridge(timed.Answer), artifacts, () => now = now.AddSeconds(1)).RunAsync(Request(inputs, ["A.ap21", "L.al21", "Locked.ap21"], maxSeconds: 2), default);
        var budget = slow["inputs"]!.AsArray().Select(e => e!["status"]!.GetValue<string>()).ToArray();
        check(budget.SequenceEqual(["compared", "notRun", "notRun"]) && slow["stoppedReason"]!.GetValue<string>() == "TimeBudgetExhausted" && slow["aggregate"]!["notRunInputs"]!.AsArray().Count == 2,
            "maxSeconds stops before the next input: " + string.Join(",", budget));

        // An unusable session or reference refuses the whole sweep before any input is opened.
        var refused = new SweepWorker { Override = (operation, _) => operation == "library_compare_sweep_reference" ? throw new BridgeOperationException("OwnedSessionRequired", "owned only") : default };
        Refuses(check, "OwnedSessionRequired", () => new LibrarySweepRunner(new FakeBridge(refused.Answer), artifacts).RunAsync(Request(inputs, ["A.ap21"]), default).GetAwaiter().GetResult(), "a user-owned session");
        check(refused.Calls.Count == 1, "No input call after the reference refusal");
    }

    private static async Task HostTool(Action<bool, string> check, string artifacts)
    {
        string inputs = Path.Combine(artifacts, "inputs");
        Inputs(inputs, "A.ap21");
        var worker = new SweepWorker();
        var tools = new TiaTools(new FakeBridge(worker.Answer), new HostOptions("", artifacts, null, 60, false, "", null));
        JsonElement Json(JsonObject value) => JsonDocument.Parse(value.ToJsonString()).RootElement;
        var run = await tools.LibraryCompareSweep(Json(new JsonObject { ["referenceLibraryId"] = "library-r", ["folder"] = inputs }), default);
        check(run.IsError != true && run.StructuredContent!.Value.GetProperty("aggregate").GetProperty("compared").GetInt32() == 1, "The Host tool runs a folder sweep");
        string id = run.StructuredContent!.Value.GetProperty("reportId").GetString()!;
        check(run.StructuredContent!.Value.GetProperty("artifacts").GetProperty("json").GetProperty("path").GetString()!.StartsWith(Path.Combine(artifacts, "library-sweeps", id), StringComparison.Ordinal), "The report lies under artifacts/library-sweeps/<reportId>");
        var page = await tools.LibraryCompareSweep(Json(new JsonObject { ["reportId"] = id, ["section"] = "dependencyFindings", ["inputIndex"] = 0 }), default);
        check(page.IsError != true && page.StructuredContent!.Value.GetProperty("rows")[0].GetProperty("status").GetString() == "outdated", "The Host tool pages the retained report");
        check(Code(await tools.LibraryCompareSweep(Json(new JsonObject { ["referenceLibraryId"] = "library-r" }), default)) == "InvalidRequest", "No inputs refuses");
        check(Code(await tools.LibraryCompareSweep(Json(new JsonObject { ["reportId"] = id, ["referenceLibraryId"] = "x" }), default)) == "InvalidRequest", "Paging takes no sweep fields");
        int calls = worker.Calls.Count;
        await tools.LibraryCompareSweep(Json(new JsonObject { ["reportId"] = id }), default);
        check(worker.Calls.Count == calls, "Paging never calls the worker");
    }

    // The worker half must not save, compile, upgrade or change anything: it uses only open, compare, read and close.
    private static void SourceGuard(Action<bool, string> check)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TiaMcp.slnx"))) directory = directory.Parent;
        check(directory is not null, "Repository root found");
        string source = File.ReadAllText(Path.Combine(directory!.FullName, "src", "TiaMcp.Openness.V21", "OpennessSession.LibrarySweep.cs"));
        foreach (string forbidden in new[] { ".Save(", "SaveAs(", "Compile", "WithUpgrade", "SetAsDefault", "UpdateLibrary", "UpdateProject", "HarmonizeProject", "CleanUpLibrary", ".Delete()", ".Release(", ".Edit(", "OpenMode.ReadWrite", ".Archive(" })
            check(!source.Contains(forbidden, StringComparison.Ordinal), "The sweep worker source must not call " + forbidden);
        // V21 refuses CompareToLibrary in a secondary project, so a project is opened primary, but only as its owned working copy.
        int primary = source.Split("ProjectOpenMode.Primary").Length - 1;
        check(primary == 1 && source.Contains("Projects.Open(new FileInfo(copyPath), prompt.Answer, ProjectOpenMode.Primary)", StringComparison.Ordinal)
            && source.Contains("CopyProjectFolder(file.Directory", StringComparison.Ordinal), "A project input opens primary only as its owned working copy");
        check(source.Contains("OpenMode.ReadOnly", StringComparison.Ordinal), "Library inputs open read-only");
    }
}
