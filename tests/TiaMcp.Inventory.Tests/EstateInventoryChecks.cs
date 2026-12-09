using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.Core;
using TiaMcp.Core.Inventory;
using TiaMcp.Host;

/// <summary>#366 project_estate_inventory: input classification and resolution with the extension allowlist, firmware and order
/// number provenance (native or explicitly inferred), interface roles and the classification-based commissioning exclusion,
/// device/drive/interface rows and their ordering, CSV flattening, and the Host loop with a fake worker: per-project failures
/// are retained and the run continues, continueOnError=false, a lost Portal or worker and a project timeout stop it, the time
/// budget, truncation, the retained report with digest and size, paging, and the read-only source guard.</summary>
internal static class EstateInventoryChecks
{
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
        Identity(check);
        Rows(check);
        await Runner(check, Path.Combine(artifacts, "runner"));
        await HostTool(check, Path.Combine(artifacts, "host"));
        SourceGuard(check);
    }

    private static void Classification(Action<bool, string> check)
    {
        foreach (var (path, kind, version, code) in new (string, string, int?, string?)[]
        {
            (@"C:\p\A.ap21", "project", 21, null), (@"C:\p\A.AP21", "project", 21, null), (@"C:\p\A.zap21", "projectArchive", 21, null),
            (@"C:\p\Old.ap20", "project", 20, "UpgradeRequired"), (@"C:\p\Old.zap17", "projectArchive", 17, "UpgradeRequired"),
            (@"C:\p\New.ap22", "project", 22, "UnsupportedVersion"), (@"C:\p\S.als21", "localSession", 21, "UnsupportedInput"),
            (@"C:\l\L.al21", "unsupported", null, "UnsupportedInput"), (@"C:\p\readme.txt", "unsupported", null, "UnsupportedInput"),
        })
        {
            var result = EstateInventory.Classify(path);
            check(result.Kind == kind && result.FileVersion == version && result.ErrorCode == code, $"Classify {path}: {result}");
        }
    }

    private static void Resolution(Action<bool, string> check, string root)
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(Path.Combine(root, "sub", "deep"));
        foreach (string file in new[] { @"sub\A.ap21", @"sub\deep\B.ap21", "C.ap20", "readme.txt", "D.als21", "E.zap21" }) File.WriteAllText(Path.Combine(root, file), "x");
        string explicitProject = Path.Combine(root, "sub", "A.ap21");
        Refuses(check, "InvalidRequest", () => EstateInventory.ResolveInputs([], root, [".ap21"], false, 100), "a flat folder without an .ap21 refuses: nothing resolved");
        var recursive = EstateInventory.ResolveInputs([explicitProject, explicitProject], root, [".ap21"], true, 100);
        check(recursive.Paths.Count == 2 && recursive.Paths[0] == explicitProject && recursive.Paths[1].EndsWith("B.ap21", StringComparison.Ordinal),
            "Explicit projects come first, de-duplicated with the folder; only allowlisted extensions: " + string.Join(";", recursive.Paths));
        check(recursive.Report["duplicates"]!.AsArray().Count == 2 && recursive.Report["ignoredFiles"]!.GetValue<int>() == 4, "Duplicates and ignored files are reported: " + recursive.Report.ToJsonString());
        var wide = EstateInventory.ResolveInputs([], root, [".ap21", ".ap20", ".als21", ".zap21"], true, 100);
        check(wide.Paths.Count == 5 && wide.Paths.Any(p => p.EndsWith("C.ap20", StringComparison.Ordinal)) && wide.Paths.Any(p => p.EndsWith("D.als21", StringComparison.Ordinal)),
            "Allowlisted older and session files are resolved, to become failure rows: " + string.Join(";", wide.Paths));
        check(wide.Paths.SequenceEqual(wide.Paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)), "Folder matches are in a stable (ordinal, case-insensitive) order");
        Refuses(check, "SweepLimitExceeded", () => EstateInventory.ResolveInputs([], root, [".ap21", ".ap20", ".als21", ".zap21"], true, 3), "more projects than maxProjects");
        Refuses(check, "InvalidRequest", () => EstateInventory.ResolveInputs(["relative.ap21"], null, [".ap21"], false, 10), "a relative project");
        Refuses(check, "InvalidRequest", () => EstateInventory.ResolveInputs([], null, [".ap21"], false, 10), "no projects and no folder");
        Refuses(check, "InputNotFound", () => EstateInventory.ResolveInputs([], Path.Combine(root, "missing"), [".ap21"], false, 10), "a missing folder");

        Refuses(check, "InvalidRequest", () => EstateInventory.ParseRequest(new JsonObject { ["projects"] = new JsonArray("C:\\a.ap21"), ["rowLimit"] = 3 }), "an unknown field");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParseRequest(new JsonObject { ["format"] = "xlsx" }), "format=xlsx");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParseRequest(new JsonObject { ["maxProjects"] = 501 }), "maxProjects 501");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParseRequest(new JsonObject { ["extensions"] = new JsonArray(".txt") }), "a non-TIA extension");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParseRequest(new JsonObject { ["extensions"] = new JsonArray() }), "an empty allowlist");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParseRequest(new JsonObject { ["projectTimeoutSeconds"] = 5 }), "a project timeout below 30 s");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParseRequest(new JsonObject { ["openMode"] = "inPlace" }), "an unknown openMode");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParsePageRequest(new JsonObject { ["reportId"] = "../x" }), "a malformed reportId");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParsePageRequest(new JsonObject { ["reportId"] = "pe-" + new string('a', 32), ["section"] = "drives" }), "a row section without projectIndex");
        Refuses(check, "InvalidRequest", () => EstateInventory.ParsePageRequest(new JsonObject { ["reportId"] = "pe-" + new string('a', 32), ["folder"] = "C:\\x" }), "paging takes no run fields");
        var defaults = EstateInventory.ParseRequest(new JsonObject { ["projects"] = new JsonArray("C:\\a.ap21") });
        check(defaults is { MaxProjects: 50, IncludeDevices: true, IncludeDrives: true, IncludeNetwork: true, Format: "json", ContinueOnError: true, Recursive: false, MaxItemsPerProject: 5000, OpenMode: "originalReadOnly" }
              && defaults.Extensions.SequenceEqual([".ap21"]), "Defaults per the issue: maxProjects 50, everything included, json, continueOnError, explicit .ap21 allowlist");
        var normalized = EstateInventory.ParseRequest(new JsonObject { ["extensions"] = new JsonArray("AP21", ".zap21", ".ap21") });
        check(normalized.Extensions.SequenceEqual([".ap21", ".zap21"]), "Extensions are normalized and de-duplicated: " + string.Join(",", normalized.Extensions));
    }

    private static void Identity(Action<bool, string> check)
    {
        check(EstateInventory.ParseTypeIdentifier("OrderNumber:6SL3210-1KE32-4UF1/4.7.14") == ("6SL3210-1KE32-4UF1", "4.7.14"), "A G120C catalog identifier names MLFB and version");
        check(EstateInventory.ParseTypeIdentifier("OrderNumber:6SL41xx-2xxxx-xxBx/V6.6/G220") == ("6SL41xx-2xxxx-xxBx", "V6.6"), "A family suffix after the version is accepted");
        check(EstateInventory.ParseTypeIdentifier("OrderNumber:6SL4960-0AM00-0AAx") == ("6SL4960-0AM00-0AAx", null), "No version suffix infers no firmware");
        check(EstateInventory.ParseTypeIdentifier("System:Device.S71500") == (null, null) && EstateInventory.ParseTypeIdentifier(null) == (null, null)
              && EstateInventory.ParseTypeIdentifier("OrderNumber:a/b/c/d") == (null, null), "Other identifier forms infer nothing");
        check(EstateInventory.ParseTypeIdentifier("OrderNumber:XMxxxxx-xxxxx-xxxx//Motor data input-Induction motors") == ("XMxxxxx-xxxxx-xxxx", null)
              && EstateInventory.ParseTypeIdentifier("OrderNumber:6ES7/notaversion") == ("6ES7", null), "A segment that is no version infers no firmware (Startdrive motor identifiers, 9 December 2026)");
        check(EstateInventory.ParseTypeIdentifier("System:Rack.G220") == (null, null), "A G220 drive control rack identifier infers nothing");

        var native = EstateInventory.Identity("6SL3210-1KE32-4UF1", "/d/items/x", "V4.7.14", "/d/items/x", "OrderNumber:6SL3210-1KE32-4UF1/4.7.14");
        check(native["firmware"]!.GetValue<string>() == "V4.7.14" && native["firmwareInferred"] is null && native["firmwareProvenance"]!.GetValue<string>() == "native"
              && native["orderNumberInferred"] is null, "A native firmware is reported as native, never with an inferred value");
        var inferred = EstateInventory.Identity(null, null, null, "/ignored", "OrderNumber:6SL3210-1KE32-4UF1/4.7.14");
        check(inferred["firmware"] is null && inferred["firmwareInferred"]!.GetValue<string>() == "4.7.14" && inferred["firmwareProvenance"]!.GetValue<string>() == "inferredFromTypeIdentifier"
              && inferred["orderNumber"] is null && inferred["orderNumberInferred"]!.GetValue<string>() == "6SL3210-1KE32-4UF1" && inferred["firmwareSource"] is null,
              "Without a native attribute the parsed value is firmwareInferred, next to a null firmware: " + inferred.ToJsonString());
        var none = EstateInventory.Identity(null, null, null, null, "System:Device.S71500");
        check(none["firmwareProvenance"]!.GetValue<string>() == "unavailable" && none["firmwareInferred"] is null, "Nothing native and nothing parseable is unavailable");

        check(EstateInventory.InterfaceRole("Ethernet", "IoDevice", 1, 0) == "profinetIo", "An IO device interface is PROFINET IO");
        check(EstateInventory.InterfaceRole("Ethernet", "None", 0, 1) == "profinetIo", "An interface with an IO controller is PROFINET IO even without a mode");
        check(EstateInventory.InterfaceRole("Ethernet", "None", 0, 0) == "ethernetNoIo", "Ethernet without IO mode, connector or controller has no IO role");
        check(EstateInventory.InterfaceRole("Profibus", "None", 1, 0) == "profibus" && EstateInventory.InterfaceRole(null, null, null, null) == "unknown", "Other interfaces report their type");
        check(EstateInventory.DevicePath("/projects/P/devices/D/items/A/items/B") == "/projects/P/devices/D", "The device path is the part before the first /items/");
    }

    internal static JsonObject Item(string path, string kind, string? mlfb = null, string? firmware = null, string? type = null) => new()
    {
        ["path"] = path, ["parentPath"] = kind == "device" ? null : path[..path.LastIndexOf("/items/", StringComparison.Ordinal)], ["name"] = path.Split('/').Last(), ["kind"] = kind,
        ["configured"] = new JsonObject
        {
            ["mlfb"] = Field(mlfb, path + "@OrderNumber"), ["firmware"] = Field(firmware, path + "@FirmwareVersion"), ["typeIdentifier"] = Field(type, path + "@TypeIdentifier"),
        },
    };

    private static JsonObject Field(string? value, string source) => value is null
        ? new JsonObject { ["value"] = null, ["state"] = "notExposed", ["source"] = source }
        : new JsonObject { ["value"] = value, ["state"] = "available", ["source"] = source };

    internal static JsonObject Interface(string itemPath, string label, string type, string mode, int connectors, int controllers, string? address, string? pnName) => new()
    {
        ["itemPath"] = itemPath, ["label"] = label, ["interfaceType"] = type, ["operatingMode"] = mode, ["ioConnectors"] = connectors, ["ioControllers"] = controllers,
        ["nodes"] = new JsonArray(new JsonObject { ["name"] = label + " node", ["nodeType"] = "Ethernet", ["address"] = address, ["pnDeviceName"] = pnName, ["subnet"] = address is null ? null : "Net" }),
    };

    private const string P = "/projects/P/devices/";

    // A CPU station with one PROFINET interface; a G120C PN whose own item carries no firmware attribute and whose PN interface is
    // an IO device; a G220 whose control unit has an X127-like Ethernet interface without IO role and its PN interface.
    internal static JsonObject WorkerAnswer(string path) => new()
    {
        ["path"] = path, ["kind"] = "project", ["opened"] = true, ["openedFrom"] = "ownedWorkingCopy", ["openMode"] = "workingCopy", ["closed"] = true, ["readOnly"] = false,
        ["workingCopyDeleted"] = true, ["projectName"] = "P", ["projectVersion"] = "1.0", ["saved"] = false, ["compiled"] = false, ["upgraded"] = false,
        ["modifiedInMemoryBefore"] = false, ["modifiedInMemoryAfter"] = false,
        ["usedProducts"] = new JsonArray(new JsonObject { ["name"] = "STEP 7 Professional", ["version"] = "V21" }, new JsonObject { ["name"] = "Startdrive", ["version"] = "V21" }),
        ["items"] = new JsonArray(
            Item(P + "Station", "device", type: "System:Device.S71500"),
            Item(P + "Station/items/Rail", "module"),
            Item(P + "Station/items/Rail/items/PLC_1", "cpu", "6ES7 511-1AL03-0AB0", "V4.0", "OrderNumber:6ES7 511-1AL03-0AB0/V4.0"),
            Item(P + "=Drive", "device"),
            Item(P + "=Drive/items/CU", "headModule", null, null, "OrderNumber:6SL3210-1KE32-4UF1/4.7.14"),
            Item(P + "G220", "device"),
            Item(P + "G220/items/CU", "headModule", "6SL41xx-2xxxx-xxBx", "V6.6", "OrderNumber:6SL41xx-2xxxx-xxBx/V6.6/G220")),
        ["interfaces"] = new JsonArray(
            Interface(P + "Station/items/Rail/items/PLC_1/items/PROFINET interface_1", "PROFINET interface_1", "Ethernet", "IoController", 0, 1, "192.0.2.10", "plc_1"),
            Interface(P + "G220/items/CU/items/X127", "X127", "Ethernet", "None", 0, 0, "169.254.11.22", null),
            Interface(P + "G220/items/CU/items/PROFINET", "PROFINET", "Ethernet", "IoDevice", 1, 0, "192.0.2.30", "g220"),
            Interface(P + "=Drive/items/CU/items/PN", "PN", "Ethernet", "IoDevice", 1, 0, "192.0.2.21", "drive")),
        ["itemsVisited"] = 11, ["itemsTruncated"] = false, ["drivesTruncated"] = false,
        ["drives"] = new JsonArray(
            new JsonObject
            {
                ["hardwarePath"] = P + "G220/items/CU", ["devicePath"] = P + "G220", ["name"] = "CU", ["typeIdentifier"] = "OrderNumber:6SL41xx-2xxxx-xxBx/V6.6/G220", ["classification"] = "HM",
                ["identity"] = new JsonObject { ["orderNumber"] = "6SL41xx-2xxxx-xxBx", ["orderNumberSource"] = P + "G220/items/CU", ["firmware"] = "V6.6", ["firmwareSource"] = P + "G220/items/CU" },
                ["driveObjectCount"] = 1, ["driveObjects"] = new JsonArray(new JsonObject { ["driveId"] = "DO2", ["driveObjectNumber"] = 2 }),
            },
            new JsonObject
            {
                ["hardwarePath"] = P + "=Drive/items/CU", ["devicePath"] = P + "=Drive", ["name"] = "CU", ["typeIdentifier"] = "OrderNumber:6SL3210-1KE32-4UF1/4.7.14", ["classification"] = "HM",
                ["identity"] = new JsonObject { ["orderNumber"] = "6SL3210-1KE32-4UF1", ["orderNumberSource"] = P + "=Drive/items/CU", ["firmware"] = null, ["firmwareSource"] = null },
                ["driveObjectCount"] = 1, ["driveObjects"] = new JsonArray(new JsonObject { ["driveId"] = "DO@0", ["driveObjectNumber"] = null, ["driveObjectIndex"] = 0 }),
            }),
        ["warnings"] = new JsonArray(),
    };

    private static JsonObject Request(JsonObject? extra = null)
    {
        var args = new JsonObject { ["projects"] = new JsonArray("C:\\x.ap21") };
        foreach (var (k, v) in (extra ?? []).ToArray()) args[k] = v?.DeepClone();
        return args;
    }

    private static void Rows(Action<bool, string> check)
    {
        var entry = new JsonObject { ["index"] = 0, ["path"] = "C:\\x.ap21" };
        EstateInventory.Inventoried(entry, WorkerAnswer("C:\\x.ap21"), EstateInventory.ParseRequest(Request()));
        var devices = entry["devices"]!.AsArray(); var drives = entry["drives"]!.AsArray(); var interfaces = entry["interfaces"]!.AsArray();
        check(devices.Select(d => d!["devicePath"]!.GetValue<string>()).SequenceEqual([P + "Station", P + "=Drive", P + "G220"]), "Device rows follow the traversal order");
        var station = devices[0]!;
        check(station["headModuleName"]!.GetValue<string>() == "PLC_1" && station["orderNumber"]!.GetValue<string>() == "6ES7 511-1AL03-0AB0" && station["firmware"]!.GetValue<string>() == "V4.0"
              && station["firmwareProvenance"]!.GetValue<string>() == "native" && station["ip"]!.GetValue<string>() == "192.0.2.10" && station["pnDeviceName"]!.GetValue<string>() == "plc_1",
              "The CPU is the station's head item, with its native identity and network identity: " + station.ToJsonString());
        check(station["deviceTypeIdentifier"]!.GetValue<string>() == "System:Device.S71500" && station["items"]!.GetValue<int>() == 2 && station["drives"]!.GetValue<int>() == 0, "Device type and counts");
        check(interfaces.Select(i => i!["itemPath"]!.GetValue<string>()).SequenceEqual(interfaces.Select(i => i!["itemPath"]!.GetValue<string>()).Order(StringComparer.Ordinal)), "Interface rows are ordered by path");
        var x127 = interfaces.Single(i => i!["interfaceLabel"]!.GetValue<string>() == "X127")!;
        check(x127["role"]!.GetValue<string>() == "ethernetNoIo" && x127["commissioning"]!.GetValue<bool>(), "The drive's Ethernet interface without IO role is its commissioning interface");
        var renamed = new JsonArray(EstateInventoryChecks.Interface(P + "G220/items/CU/items/Service", "Service port", "Ethernet", "None", 0, 0, "169.254.1.1", null));
        check(EstateInventory.InterfaceRows(renamed, new HashSet<string> { P + "G220" })[0]!["commissioning"]!.GetValue<bool>(), "The exclusion follows the classification, not the name X127");
        var namedX127 = new JsonArray(EstateInventoryChecks.Interface(P + "G220/items/CU/items/X127", "X127", "Ethernet", "IoDevice", 1, 0, "192.0.2.99", "x"));
        check(!EstateInventory.InterfaceRows(namedX127, new HashSet<string> { P + "G220" })[0]!["commissioning"]!.GetValue<bool>(), "An IO interface named X127 is not excluded");
        check(!EstateInventory.InterfaceRows(renamed, new HashSet<string>())[0]!["commissioning"]!.GetValue<bool>(), "A non-IO Ethernet interface of a non-drive device is not a commissioning interface");

        check(drives.Select(d => d!["hardwarePath"]!.GetValue<string>()).SequenceEqual([P + "=Drive/items/CU", P + "G220/items/CU"]), "Drive rows are ordered by hardware path");
        var g120c = drives[0]!; var g220 = drives[1]!;
        check(g120c["firmware"] is null && g120c["firmwareInferred"]!.GetValue<string>() == "4.7.14" && g120c["firmwareProvenance"]!.GetValue<string>() == "inferredFromTypeIdentifier"
              && g120c["orderNumber"]!.GetValue<string>() == "6SL3210-1KE32-4UF1", "A drive without a native firmware attribute is marked inferred: " + g120c.ToJsonString());
        check(g120c["driveObjectNumbers"]!.AsArray().Single() is null && g120c["driveIds"]![0]!.GetValue<string>() == "DO@0", "Unreadable drive object numbers stay null with index handles");
        check(g120c["network"]!.AsArray().Single()!["ip"]!.GetValue<string>() == "192.0.2.21" && g120c["network"]![0]!["pnDeviceName"]!.GetValue<string>() == "drive"
              && g120c["excludedInterfaces"]!.AsArray().Count == 0, "The G120C network identity is its PROFINET interface");
        check(g220["firmware"]!.GetValue<string>() == "V6.6" && g220["firmwareInferred"] is null && g220["driveObjectNumbers"]![0]!.GetValue<int>() == 2, "The G220 identity is native");
        check(g220["network"]!.AsArray().Select(n => n!["interfaceLabel"]!.GetValue<string>()).SequenceEqual(["PROFINET"])
              && g220["excludedInterfaces"]!.AsArray().Single()!["interfaceLabel"]!.GetValue<string>() == "X127", "The G220's commissioning interface is excluded from its network identity, with the reason");
        check(g220["headModuleName"]!.GetValue<string>() == "CU" && g220["deviceName"]!.GetValue<string>() == "G220", "Drive rows name their device and head module");
        check(entry["warnings"]!.AsArray().Any(w => w!["code"]!.GetValue<string>() == "FirmwareInferred"), "Inferred firmware is a project warning");
        check(entry["counts"]!["devices"]!.GetValue<int>() == 3 && entry["counts"]!["drives"]!.GetValue<int>() == 2 && entry["counts"]!["interfaces"]!.GetValue<int>() == 4, "Per-project counts");

        var narrow = new JsonObject { ["index"] = 0, ["path"] = "C:\\x.ap21" };
        EstateInventory.Inventoried(narrow, WorkerAnswer("C:\\x.ap21"), EstateInventory.ParseRequest(Request(new JsonObject { ["includeDevices"] = false, ["includeNetwork"] = false })));
        check(narrow["devices"]!.AsArray().Count == 0 && narrow["interfaces"]!.AsArray().Count == 0 && narrow["drives"]!.AsArray().Count == 2
              && narrow["drives"]![1]!["network"]!.AsArray().Count == 0, "includeDevices/includeNetwork false leave those sections empty");

        // A G220/S210 as V21 lists it (9 December 2026): the drive objects sit at a drive control item (System:Rack.G220) whose
        // own and parent attributes carry no identity, and its motor is a further host whose objects are listed at that item.
        var g220Answer = WorkerAnswer("C:\\x.ap21");
        g220Answer["items"]!.AsArray().Add(Item(P + "G220/items/Antriebsregelung", "module", type: "System:Rack.G220"));
        g220Answer["drives"] = new JsonArray(
            new JsonObject
            {
                ["hardwarePath"] = P + "G220/items/Antriebsregelung", ["devicePath"] = P + "G220", ["name"] = "Antriebsregelung", ["typeIdentifier"] = "System:Rack.G220",
                ["identity"] = new JsonObject { ["orderNumber"] = null, ["orderNumberSource"] = null, ["firmware"] = null, ["firmwareSource"] = null },
                ["driveObjectCount"] = 1, ["driveObjects"] = new JsonArray(new JsonObject { ["driveId"] = "DO1", ["driveObjectNumber"] = 1 }),
            },
            new JsonObject
            {
                ["hardwarePath"] = P + "G220/items/Antriebsregelung/items/Motor_1", ["devicePath"] = P + "G220", ["name"] = "Motor_1",
                ["typeIdentifier"] = "OrderNumber:1FK2xxx-xxxxx-xxxx//Synchronous motors", ["driveObjectsListedAt"] = P + "G220/items/Antriebsregelung",
                ["identity"] = new JsonObject { ["orderNumber"] = "1FK2xxx-xxxxx-xxxx", ["orderNumberSource"] = P + "G220/items/Antriebsregelung/items/Motor_1", ["firmware"] = null, ["firmwareSource"] = null },
                ["driveObjectCount"] = 1, ["driveObjects"] = new JsonArray(),
            });
        foreach (bool withDevices in new[] { true, false })
        {
            var g220Entry = new JsonObject { ["index"] = 0, ["path"] = "C:\\x.ap21" };
            EstateInventory.Inventoried(g220Entry, g220Answer, EstateInventory.ParseRequest(Request(new JsonObject { ["includeDevices"] = withDevices })));
            var control = g220Entry["drives"]!.AsArray().Single()!;
            check(control["identityFrom"]!.GetValue<string>() == "headModule" && control["orderNumber"]!.GetValue<string>() == "6SL41xx-2xxxx-xxBx"
                  && control["orderNumberSource"]!.GetValue<string>() == P + "G220/items/CU@OrderNumber" && control["firmware"]!.GetValue<string>() == "V6.6"
                  && control["firmwareProvenance"]!.GetValue<string>() == "native" && control["typeIdentifier"]!.GetValue<string>() == "System:Rack.G220",
                  "A drive control item without identity takes its head module's native identity, named as such (includeDevices " + withDevices + "): " + control.ToJsonString());
            check(control["componentItems"]!.AsArray().Single()!["name"]!.GetValue<string>() == "Motor_1", "The motor whose objects are listed at the drive is a component, not a second drive");
            check(withDevices == (g220Entry["devices"]!.AsArray().Count == 3) && (!withDevices || g220Entry["devices"]![2]!["drives"]!.GetValue<int>() == 1), "Device rows follow includeDevices; a component is no drive");
        }
        check(EstateInventory.DriveRows(new JsonArray(new JsonObject { ["hardwarePath"] = P + "X/items/Y", ["typeIdentifier"] = "OrderNumber:6SL3210-1KE32-4UF1/4.7.14", ["identity"] = new JsonObject() }), [], [])[0]!["identityFrom"]!.GetValue<string>() == "typeIdentifier",
            "Without a native identity or head module the identity is inferred, and says so");
    }

    private sealed class EstateWorker
    {
        public readonly List<(string Operation, JsonObject Arguments)> Calls = [];
        public Func<string, JsonObject, JsonElement>? Override;
        public JsonElement Answer(string operation, object? arguments)
        {
            var args = JsonNode.Parse(JsonSerializer.Serialize(arguments, BridgeProtocol.Json))!.AsObject();
            Calls.Add((operation, args));
            if (Override?.Invoke(operation, args) is { ValueKind: not JsonValueKind.Undefined } overridden) return overridden;
            if (operation == "project_estate_inventory_context")
                return JsonSerializer.SerializeToElement(new JsonObject { ["portal"] = new JsonObject { ["processId"] = 42, ["installedSoftware"] = new JsonArray(new JsonObject { ["name"] = "TIA Portal", ["version"] = "V21" }) }, ["productsStatus"] = "read" });
            string path = args["path"]!.GetValue<string>();
            if (path.EndsWith("Broken.ap21", StringComparison.Ordinal)) throw new BridgeOperationException("InputOpenFailed", "TIA could not open an owned copy of the project: corrupt",
                JsonSerializer.SerializeToElement(new { opened = false, closed = false, nativeMessage = "corrupt" }));
            var answer = WorkerAnswer(path);
            if (path.EndsWith("Big.ap21", StringComparison.Ordinal)) answer["itemsTruncated"] = true;
            return JsonSerializer.SerializeToElement(answer);
        }
    }

    private static void Inputs(string root, params string[] names)
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        foreach (string name in names)
        {
            string folder = Path.Combine(root, Path.GetFileNameWithoutExtension(name));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name), "fixture");
        }
    }

    private static string In(string root, string name) => Path.Combine(root, Path.GetFileNameWithoutExtension(name), name);

    private static EstateInventory.Request Request(string root, string[] names, JsonObject? extra = null)
    {
        var args = new JsonObject { ["projects"] = new JsonArray([.. names.Select(n => (JsonNode)In(root, n))]) };
        foreach (var (k, v) in (extra ?? []).ToArray()) args[k] = v?.DeepClone();
        return EstateInventory.ParseRequest(args);
    }

    private sealed class SlowBridge(Func<string, object?, JsonElement> answer) : IBridgeClient
    {
        public async Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
        {
            if (operation == "project_estate_inventory_input" && JsonSerializer.Serialize(arguments, BridgeProtocol.Json).Contains("Slow.ap21", StringComparison.Ordinal))
            {
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                catch (OperationCanceledException) { throw new BridgeException("CancelledOutcomeUnknown", "The bridge call was interrupted."); }
            }
            return answer(operation, arguments);
        }
    }

    private static async Task Runner(Action<bool, string> check, string artifacts)
    {
        string inputs = Path.Combine(artifacts, "inputs");
        Inputs(inputs, "A.ap21", "Broken.ap21", "Old.ap20", "Z.zap21", "Big.ap21", "Slow.ap21");
        var worker = new EstateWorker();
        var runner = new EstateInventoryRunner(new FakeBridge(worker.Answer), artifacts);
        var request = EstateInventory.ParseRequest(new JsonObject
        {
            ["projects"] = new JsonArray([.. new[] { "A.ap21", "Broken.ap21", "Old.ap20", "Z.zap21" }.Select(n => (JsonNode)In(inputs, n)).Append(Path.Combine(inputs, "Missing.ap21"))]),
            ["format"] = "csv",
        });
        var result = await runner.RunAsync(request, default);
        var operations = worker.Calls.Select(c => c.Operation + ":" + Path.GetFileName(c.Arguments["path"]?.GetValue<string>() ?? "")).ToArray();
        check(operations.SequenceEqual(["project_estate_inventory_context:", "project_estate_inventory_input:A.ap21", "project_estate_inventory_input:Broken.ap21", "project_estate_inventory_input:Z.zap21"]),
            "Context once, then one call per openable project; older and missing projects never reach the worker: " + string.Join(", ", operations));
        check(worker.Calls.Skip(1).All(c => c.Arguments["artifactDirectory"]!.GetValue<string>().EndsWith(EstateInventory.WorkFolder, StringComparison.Ordinal)
              && c.Arguments["maxItems"]!.GetValue<int>() == 5000 && c.Arguments["openMode"]!.GetValue<string>() == "originalReadOnly"), "Each project call carries the short working directory, item budget and open mode");
        var aggregate = result["aggregate"]!;
        check(aggregate["inventoried"]!.GetValue<int>() == 2 && aggregate["failed"]!.GetValue<int>() == 3 && aggregate["notRun"]!.GetValue<int>() == 0, "A failure does not stop the run: " + aggregate.ToJsonString());
        var failed = aggregate["failedProjects"]!.AsArray().Select(f => f!["code"]!.GetValue<string>()).ToArray();
        check(failed.SequenceEqual(["InputOpenFailed", "UpgradeRequired", "InputNotFound"]), "The aggregate names each failed project and its code: " + string.Join(",", failed));
        check(aggregate["fileVersions"]!["V21"]!.GetValue<int>() == 4 && aggregate["fileVersions"]!["V20"]!.GetValue<int>() == 1, "File versions are counted from the suffix");
        check(aggregate["usedProducts"]!["Startdrive V21"]!.GetValue<int>() == 2 && result["portal"]!["installedSoftware"]![0]!["name"]!.GetValue<string>() == "TIA Portal", "Used products per project and the portal's installed software");
        var byType = aggregate["byTypeAndFirmware"]!.AsArray().OfType<JsonObject>().ToArray();
        var g120c = byType.Single(r => r["category"]!.GetValue<string>() == "drive" && r["orderNumber"]!.GetValue<string>() == "6SL3210-1KE32-4UF1");
        check(g120c["count"]!.GetValue<int>() == 2 && g120c["projects"]!.GetValue<int>() == 2 && g120c["firmware"]!.GetValue<string>() == "4.7.14"
              && g120c["firmwareProvenance"]!.GetValue<string>() == "inferredFromTypeIdentifier", "Aggregate counts by type and firmware keep the provenance: " + g120c.ToJsonString());
        check(aggregate["totals"]!["drives"]!.GetValue<int>() == 4 && aggregate["totals"]!["firmwareInferred"]!.GetValue<int>() == 4, "Totals: " + aggregate["totals"]!.ToJsonString());
        var entries = result["projects"]!.AsArray();
        check(entries[1]!["error"]!["nativeMessage"]!.GetValue<string>() == "corrupt" && entries[1]!["opened"]!.GetValue<bool>() == false, "The worker refusal is retained with its native message");
        check(entries[2]!["fileVersion"]!.GetValue<int>() == 20 && entries[2]!["error"]!["code"]!.GetValue<string>() == "UpgradeRequired", "An older project fails with its file version, never upgraded");
        check(entries.All(e => e!["devices"] is null && e["drives"] is null && e["interfaces"] is null), "The direct result carries no row arrays");
        check(entries[0]!["sourceState"]!["unchanged"]!.GetValue<bool>(), "The project folder is observed unchanged before and after");
        check(result["complete"]!.GetValue<bool>() && result["readOnly"]!["saved"]!.GetValue<bool>() == false && result["readOnly"]!["credentialsPrompted"]!.GetValue<bool>() == false
              && result["readOnly"]!["projectsLeftOpen"]!.AsArray().Count == 0, "Read-only statement; a run with only per-project failures is complete");

        var json = result["artifacts"]!["json"]!; var csv = result["artifacts"]!["csv"]!;
        byte[] bytes = File.ReadAllBytes(json["path"]!.GetValue<string>());
        check(Convert.ToHexStringLower(SHA256.HashData(bytes)) == json["sha256"]!.GetValue<string>() && bytes.Length == json["bytes"]!.GetValue<long>(), "The JSON report has its digest and size");
        var report = JsonNode.Parse(bytes)!.AsObject();
        check(report["projects"]![0]!["drives"]!.AsArray().Count == 2 && report["projects"]![0]!["interfaces"]!.AsArray().Count == 4, "The retained report holds every row");
        string text = Encoding.UTF8.GetString(File.ReadAllBytes(csv["path"]!.GetValue<string>()));
        check(text.StartsWith('\uFEFF'), "The CSV starts with a UTF-8 byte order mark");
        string[] lines = text.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        check(lines[0] == string.Join(",", EstateInventory.CsvColumns.Select(c => "\"" + c + "\"")), "CSV header: " + lines[0]);
        var body = lines.Skip(1).ToArray();
        int section = Array.IndexOf(EstateInventory.CsvColumns, "section");
        int Rows(string name) => body.Count(l => SplitCsv(l)[section] == name);
        check(Rows("device") == 6 && Rows("drive") == 4 && Rows("interface") == 8 && Rows("failure") == 3 && body.Length == 21, "CSV rows per section: " + body.Length);
        check(body.All(l => l.Count(ch => ch == '"') % 2 == 0 && SplitCsv(l).Length == EstateInventory.CsvColumns.Length), "Every CSV row has every column, quoted");
        check(lines.Any(l => l.Contains("\"'=Drive\"")) && !lines.Any(l => l.Contains(",\"=Drive\"")), "A value read as a formula gains a leading apostrophe");
        check(body.Any(l => SplitCsv(l)[section] == "drive" && l.Contains("\"4.7.14\",\"inferredFromTypeIdentifier\"") && l.Contains("\"192.0.2.21\"")), "The drive CSV row carries inferred firmware and its IP");
        check(lines.Any(l => l.Contains("\"ethernetNoIo (commissioning)\"")), "The interface CSV row marks the commissioning interface");

        // Paging the retained report.
        string id = result["reportId"]!.GetValue<string>();
        var page = runner.Page(new EstateInventory.PageRequest(id, "interfaces", 0, 1, 2));
        check(page["totalRows"]!.GetValue<int>() == 4 && page["rows"]!.AsArray().Count == 2 && page["nextRowOffset"]!.GetValue<int>() == 3, "Paging returns the window and the next offset");
        check(runner.Page(new EstateInventory.PageRequest(id, "interfaces", 0, 3, 200))["nextRowOffset"] is null, "The last page has no next offset");
        var summaries = runner.Page(new EstateInventory.PageRequest(id, "projects", null, 0, 200));
        check(summaries["totalRows"]!.GetValue<int>() == 5 && summaries["rows"]![0]!["drives"] is null, "Section projects pages the summaries without rows");
        var failurePage = runner.Page(new EstateInventory.PageRequest(id, "drives", 1, 0, 200));
        check(failurePage["projectStatus"]!.GetValue<string>() == "failed" && failurePage["totalRows"]!.GetValue<int>() == 0, "A failed project has no rows, and says so");
        Refuses(check, "ReportNotFound", () => runner.Page(new EstateInventory.PageRequest("pe-" + new string('0', 32), "projects", null, 0, 10)), "an unknown reportId");
        Refuses(check, "InvalidRequest", () => runner.Page(new EstateInventory.PageRequest(id, "drives", 9, 0, 10)), "an unknown projectIndex");
        File.AppendAllText(json["path"]!.GetValue<string>(), " ");
        Refuses(check, "ArtifactChanged", () => runner.Page(new EstateInventory.PageRequest(id, "projects", null, 0, 10)), "a changed report");

        // Truncation is explicit and makes the run incomplete.
        var big = await new EstateInventoryRunner(new FakeBridge(new EstateWorker().Answer), artifacts).RunAsync(Request(inputs, ["Big.ap21"]), default);
        check(big["projects"]![0]!["truncated"]!["items"]!.GetValue<bool>() && !big["complete"]!.GetValue<bool>()
              && big["incompleteReasons"]!.AsArray().Any(r => r!.GetValue<string>().Contains("truncated")), "A truncated project makes the run incomplete, explicitly");

        // continueOnError=false stops after the first failed project.
        var strict = new EstateWorker();
        var stoppedOnError = await new EstateInventoryRunner(new FakeBridge(strict.Answer), artifacts).RunAsync(Request(inputs, ["Broken.ap21", "A.ap21"], new JsonObject { ["continueOnError"] = false }), default);
        check(stoppedOnError["projects"]!.AsArray().Select(e => e!["status"]!.GetValue<string>()).SequenceEqual(["failed", "notRun"])
              && stoppedOnError["stoppedReason"]!.GetValue<string>() == "StoppedOnError" && strict.Calls.Count == 2, "continueOnError=false stops after the first failure");

        // A lost Portal (a completed infrastructure refusal) ends the run; nothing after it is opened.
        var portalLost = new EstateWorker { Override = (operation, args) => operation == "project_estate_inventory_input" && args["path"]!.GetValue<string>().EndsWith("Broken.ap21", StringComparison.Ordinal)
            ? throw new BridgeOperationException("PortalLost", "The owned TIA Portal is no longer available") : default };
        var lostPortal = await new EstateInventoryRunner(new FakeBridge(portalLost.Answer), artifacts).RunAsync(Request(inputs, ["A.ap21", "Broken.ap21", "Z.zap21"]), default);
        check(lostPortal["projects"]!.AsArray().Select(e => e!["status"]!.GetValue<string>()).SequenceEqual(["inventoried", "failed", "notRun"])
              && lostPortal["stoppedReason"]!.GetValue<string>() == "PortalLost" && portalLost.Calls.Count == 3 && !lostPortal["complete"]!.GetValue<bool>(), "A lost Portal stops the run");

        // A lost worker ends the run; the project in flight is unknown and the rest are not run.
        var lost = new EstateWorker { Override = (operation, args) => operation == "project_estate_inventory_input" && args["path"]!.GetValue<string>().EndsWith("Broken.ap21", StringComparison.Ordinal)
            ? throw new BridgeException("WorkerUnavailable", "pipe closed") : default };
        var stopped = await new EstateInventoryRunner(new FakeBridge(lost.Answer), artifacts).RunAsync(Request(inputs, ["A.ap21", "Broken.ap21", "Z.zap21"]), default);
        check(stopped["projects"]!.AsArray().Select(e => e!["status"]!.GetValue<string>()).SequenceEqual(["inventoried", "outcomeUnknown", "notRun"])
              && stopped["stoppedReason"]!.GetValue<string>() == "WorkerUnavailable" && lost.Calls.Count == 3 && File.Exists(stopped["artifacts"]!["json"]!["path"]!.GetValue<string>()),
              "A lost worker stops the run; the partial report is retained");

        // The per-project timeout: the call is abandoned (the worker finishes on its own) and the run stops.
        var slowWorker = new EstateWorker();
        var timed = await new EstateInventoryRunner(new SlowBridge(slowWorker.Answer), artifacts, timeoutUnit: s => TimeSpan.FromMilliseconds(s * 5))
            .RunAsync(Request(inputs, ["A.ap21", "Slow.ap21", "Z.zap21"], new JsonObject { ["projectTimeoutSeconds"] = 30 }), default);
        check(timed["projects"]!.AsArray().Select(e => e!["status"]!.GetValue<string>()).SequenceEqual(["inventoried", "outcomeUnknown", "notRun"])
              && timed["projects"]![1]!["error"]!["code"]!.GetValue<string>() == "ProjectTimeout" && timed["stoppedReason"]!.GetValue<string>() == "ProjectTimeout", "A project timeout stops the run");

        // The time budget is checked before each project.
        var now = DateTimeOffset.Parse("2026-12-08T10:00:00Z");
        var slow = await new EstateInventoryRunner(new FakeBridge(new EstateWorker().Answer), artifacts, () => now = now.AddSeconds(1))
            .RunAsync(Request(inputs, ["A.ap21", "Z.zap21", "Broken.ap21"], new JsonObject { ["maxSeconds"] = 2 }), default);
        var budget = slow["projects"]!.AsArray().Select(e => e!["status"]!.GetValue<string>()).ToArray();
        check(budget.SequenceEqual(["inventoried", "notRun", "notRun"]) && slow["stoppedReason"]!.GetValue<string>() == "TimeBudgetExhausted" && slow["aggregate"]!["notRunProjects"]!.AsArray().Count == 2,
            "maxSeconds stops before the next project: " + string.Join(",", budget));

        // An unusable session refuses the whole run before any project is opened.
        var refused = new EstateWorker { Override = (operation, _) => operation == "project_estate_inventory_context" ? throw new BridgeOperationException("ProjectIsolationRequired", "a project is open") : default };
        Refuses(check, "ProjectIsolationRequired", () => new EstateInventoryRunner(new FakeBridge(refused.Answer), artifacts).RunAsync(Request(inputs, ["A.ap21"]), default).GetAwaiter().GetResult(), "a Portal with a project open");
        check(refused.Calls.Count == 1, "No project call after the context refusal");
    }

    private static string[] SplitCsv(string line)
    {
        var cells = new List<string>(); var cell = new StringBuilder(); bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted) { if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; } else if (c == '"') quoted = false; else cell.Append(c); }
            else if (c == '"') quoted = true;
            else if (c == ',') { cells.Add(cell.ToString()); cell.Clear(); }
            else cell.Append(c);
        }
        cells.Add(cell.ToString());
        return [.. cells];
    }

    private static async Task HostTool(Action<bool, string> check, string artifacts)
    {
        string inputs = Path.Combine(artifacts, "inputs");
        Inputs(inputs, "A.ap21");
        var worker = new EstateWorker();
        var tools = new TiaTools(new FakeBridge(worker.Answer), new HostOptions("", artifacts, null, 60, false, "", null));
        JsonElement Json(JsonObject value) => JsonDocument.Parse(value.ToJsonString()).RootElement;
        var run = await tools.ProjectEstateInventory(Json(new JsonObject { ["folder"] = inputs, ["recursive"] = true }), default);
        check(run.IsError != true && run.StructuredContent!.Value.GetProperty("aggregate").GetProperty("inventoried").GetInt32() == 1, "The Host tool runs a folder inventory");
        string id = run.StructuredContent!.Value.GetProperty("reportId").GetString()!;
        check(run.StructuredContent!.Value.GetProperty("artifacts").GetProperty("json").GetProperty("path").GetString()!.StartsWith(Path.Combine(artifacts, EstateInventory.ArtifactFolder, id), StringComparison.Ordinal),
            "The report lies under artifacts/estate-inventories/<reportId>");
        var page = await tools.ProjectEstateInventory(Json(new JsonObject { ["reportId"] = id, ["section"] = "drives", ["projectIndex"] = 0 }), default);
        check(page.IsError != true && page.StructuredContent!.Value.GetProperty("rows").GetArrayLength() == 2, "The Host tool pages the retained report");
        check(Code(await tools.ProjectEstateInventory(Json(new JsonObject()), default)) == "InvalidRequest", "No projects and no folder refuses");
        check(Code(await tools.ProjectEstateInventory(Json(new JsonObject { ["folder"] = inputs }), default)) == "InvalidRequest", "A flat folder without an .ap21 resolves nothing and refuses");
        int calls = worker.Calls.Count;
        await tools.ProjectEstateInventory(Json(new JsonObject { ["reportId"] = id }), default);
        check(worker.Calls.Count == calls, "Paging never calls the worker");
    }

    // The worker half must not save, compile, upgrade or change anything: it uses only copy, open, read and close.
    private static void SourceGuard(Action<bool, string> check)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TiaMcp.slnx"))) directory = directory.Parent;
        check(directory is not null, "Repository root found");
        string source = File.ReadAllText(Path.Combine(directory!.FullName, "src", "TiaMcp.Openness.V21", "OpennessSession.EstateInventory.cs"));
        foreach (string forbidden in new[] { ".Save(", "SaveAs(", ".Compile(", "ICompilable", "WithUpgrade", "Upgrade(", ".Delete()", ".Archive(", "SetAttribute(", "GetCredential", "SetPassword", "Console." })
            check(!source.Contains(forbidden, StringComparison.Ordinal), "The estate worker source must not call " + forbidden);
        check(source.Contains("new UmacPrompt(null, null, null)", StringComparison.Ordinal), "No UMAC login is ever answered");
        check(source.Contains("ProjectOpenMode.Secondary", StringComparison.Ordinal) && source.Contains("?? \"originalReadOnly\"", StringComparison.Ordinal),
            "By default the original is opened only as a secondary (read-only) project");
        check(source.Contains("CopyProjectFolder(file.Directory", StringComparison.Ordinal) && source.Contains("TryDeleteSweepCopy(root, result)", StringComparison.Ordinal),
            "workingCopy reads an owned copy that is deleted after closing");
    }
}
