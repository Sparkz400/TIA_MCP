using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcp.Core.Inventory;

/// <summary>#366 project_estate_inventory: pure rules of the estate sweep. Input resolution (explicit files and/or a folder with
/// an extension allowlist) and classification by file suffix, the device, drive and interface rows built from the worker's native
/// reads (device_inventory's traversal, drive_observe's discovery, NetworkInterface/Node attributes), interface roles, firmware
/// provenance (native or explicitly inferred), the aggregate, the retained JSON/CSV report with digest and size, and paging.</summary>
public static partial class EstateInventory
{
    public const int DefaultMaxProjects = 50, MaxProjectsLimit = 500, DefaultMaxItems = 5000, MinItems = 100, MaxItems = 50000;
    public const int DefaultMaxSeconds = 3600, MaxSecondsLimit = 86400, DefaultProjectTimeoutSeconds = 900, MinProjectTimeoutSeconds = 30, MaxProjectTimeoutSeconds = 3600;
    public const int MaxFolderEntries = 100000, DefaultPageRows = 200, MaxPageRows = 1000;
    public const string ArtifactFolder = "estate-inventories";
    // Short, because TIA limits the path of an opened project: artifacts/estate-work/w_<12 hex>/<project folder>/<file>.
    public const string WorkFolder = "estate-work";
    public static readonly string[] RowSections = ["devices", "drives", "interfaces"];
    public static readonly string[] DefaultExtensions = [".ap21"];

    public sealed record InputClass(string Kind, int? FileVersion, string? ErrorCode, string? ErrorMessage);

    public sealed record Request(IReadOnlyList<string> Projects, string? Folder, bool Recursive, IReadOnlyList<string> Extensions, int MaxProjects,
        bool IncludeDevices, bool IncludeDrives, bool IncludeNetwork, string Format, bool ContinueOnError, int MaxSeconds, int ProjectTimeoutSeconds, int MaxItemsPerProject,
        string OpenMode = "originalReadOnly");

    public sealed record PageRequest(string ReportId, string Section, int? ProjectIndex, int RowOffset, int MaxRows);

    public sealed record Resolution(IReadOnlyList<string> Paths, JsonObject Report);

    [GeneratedRegex(@"^\.(ap|zap|als)(\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TiaExtension();

    [GeneratedRegex("^pe-[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReportIdPattern();

    // A TypeIdentifier "OrderNumber:<MLFB>/<version>[/<family>]" (the catalog form hardware_catalog_search reports); Startdrive
    // motors leave the version empty ("OrderNumber:1FK2xxx-xxxxx-xxxx//Synchronous motors-...", 9 December 2026).
    [GeneratedRegex(@"^OrderNumber:(?<mlfb>[^/\s]+)(/(?<version>V?\d+(\.\d+){1,3})?)?(/[^/]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex OrderNumberIdentifier();

    private static readonly HashSet<string> RunKeys = new(StringComparer.Ordinal)
    { "projects", "folder", "recursive", "extensions", "maxProjects", "includeDevices", "includeDrives", "includeNetwork", "format", "continueOnError", "maxSeconds", "projectTimeoutSeconds", "maxItemsPerProject", "openMode" };
    private static readonly HashSet<string> PageKeys = new(StringComparer.Ordinal) { "reportId", "section", "projectIndex", "rowOffset", "maxRows" };

    // ---- Requests ----------------------------------------------------------------------------------------------------------

    public static bool IsPageRequest(JsonObject args) => args.ContainsKey("reportId");

    public static Request ParseRequest(JsonObject args)
    {
        Unknown(args, RunKeys, "An inventory run takes only ");
        var projects = Strings(args, "projects", "projects must be an array of absolute project file paths.");
        var extensions = args["extensions"] is null ? DefaultExtensions.ToList() : Strings(args, "extensions", "extensions must be an array such as [\".ap21\", \".zap21\"].");
        if (extensions.Count == 0 || extensions.Count > 32) throw new BridgeException("InvalidRequest", "extensions must list 1..32 TIA project extensions such as .ap21 or .zap21.");
        var normalized = new List<string>();
        foreach (string extension in extensions)
        {
            string value = extension.StartsWith('.') ? extension : "." + extension;
            if (!TiaExtension().IsMatch(value)) throw new BridgeException("InvalidRequest", "extensions may name TIA project files only (.apNN, .zapNN, .alsNN): " + extension);
            value = value.ToLowerInvariant();
            if (!normalized.Contains(value)) normalized.Add(value);
        }
        string format = Text(args, "format") ?? "json";
        if (format is not ("json" or "csv")) throw new BridgeException("InvalidRequest", "format must be json or csv.");
        string openMode = Text(args, "openMode") ?? "originalReadOnly";
        if (openMode is not ("workingCopy" or "originalReadOnly")) throw new BridgeException("InvalidRequest", "openMode must be workingCopy or originalReadOnly.");
        return new Request(projects, Text(args, "folder"), Bool(args, "recursive") ?? false, normalized,
            Int(args, "maxProjects", DefaultMaxProjects, 1, MaxProjectsLimit), Bool(args, "includeDevices") ?? true, Bool(args, "includeDrives") ?? true,
            Bool(args, "includeNetwork") ?? true, format, Bool(args, "continueOnError") ?? true, Int(args, "maxSeconds", DefaultMaxSeconds, 1, MaxSecondsLimit),
            Int(args, "projectTimeoutSeconds", DefaultProjectTimeoutSeconds, MinProjectTimeoutSeconds, MaxProjectTimeoutSeconds),
            Int(args, "maxItemsPerProject", DefaultMaxItems, MinItems, MaxItems), openMode);
    }

    public static PageRequest ParsePageRequest(JsonObject args)
    {
        Unknown(args, PageKeys, "Paging takes only ");
        string id = Text(args, "reportId") ?? "";
        if (!ReportIdPattern().IsMatch(id)) throw new BridgeException("InvalidRequest", "reportId must be the reportId a project_estate_inventory run returned.");
        string section = Text(args, "section") ?? "projects";
        if (section != "projects" && !RowSections.Contains(section)) throw new BridgeException("InvalidRequest", "section must be projects, " + string.Join(", ", RowSections) + ".");
        int? index = args["projectIndex"] is null ? null : Int(args, "projectIndex", 0, 0, MaxProjectsLimit - 1);
        if (section != "projects" && index is null) throw new BridgeException("InvalidRequest", "projectIndex is required for section " + section + ".");
        return new PageRequest(id, section, index, Int(args, "rowOffset", 0, 0, int.MaxValue), Int(args, "maxRows", DefaultPageRows, 1, MaxPageRows));
    }

    private static void Unknown(JsonObject args, HashSet<string> known, string prefix)
    {
        var unknown = args.Select(p => p.Key).Where(k => !known.Contains(k)).ToArray();
        if (unknown.Length > 0) throw new BridgeException("InvalidRequest", "Unknown request field(s): " + string.Join(", ", unknown) + ". " + prefix + string.Join(", ", known) + ".");
    }

    private static List<string> Strings(JsonObject args, string name, string message)
    {
        var values = new List<string>();
        if (args[name] is not JsonNode node) return values;
        if (node is not JsonArray array) throw new BridgeException("InvalidRequest", message);
        foreach (var item in array)
            values.Add(item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : throw new BridgeException("InvalidRequest", message));
        return values;
    }

    private static string? Text(JsonObject args, string name) => args[name] switch
    {
        null => null,
        JsonValue value when value.TryGetValue<string>(out var text) => string.IsNullOrWhiteSpace(text) ? null : text,
        _ => throw new BridgeException("InvalidRequest", name + " must be a string."),
    };

    private static bool? Bool(JsonObject args, string name) => args[name] switch
    {
        null => null,
        JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
        _ => throw new BridgeException("InvalidRequest", name + " must be true or false."),
    };

    private static int Int(JsonObject args, string name, int fallback, int min, int max)
    {
        if (args[name] is null) return fallback;
        if (args[name] is not JsonValue value || !value.TryGetValue<int>(out var number) || number < min || number > max)
            throw new BridgeException("InvalidRequest", $"{name} must be an integer {min}..{max}.");
        return number;
    }

    // ---- Inputs --------------------------------------------------------------------------------------------------------------

    /// <summary>What the file suffix says: kind and TIA file version, and a refusal for anything the inventory does not open.
    /// Older projects are never upgraded and newer ones cannot be opened, so both are per-project failures that keep the version.</summary>
    public static InputClass Classify(string path)
    {
        var match = TiaExtension().Match(Path.GetExtension(path));
        if (!match.Success) return new("unsupported", null, "UnsupportedInput", "Only TIA project files (.ap21) and project archives (.zap21) are inventoried.");
        string family = match.Groups[1].Value.ToLowerInvariant();
        int version = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        string kind = family switch { "ap" => "project", "zap" => "projectArchive", _ => "localSession" };
        if (kind == "localSession") return new(kind, version, "UnsupportedInput", "A multiuser local session (.als) is not opened; inventory a saved .ap21 copy of the project.");
        if (version < 21) return new(kind, version, "UpgradeRequired", $"V{version} project: the inventory never upgrades. Upgrade an owned copy (project_upgrade) and inventory the copy.");
        if (version > 21) return new(kind, version, "UnsupportedVersion", $"V{version} project is newer than this V21 Host; it cannot be opened or down-converted.");
        return new(kind, version, null, null);
    }

    /// <summary>The explicit project files, then every file of the folder whose extension is in the allowlist (optionally
    /// recursive), absolute, de-duplicated and in a stable order. More than maxProjects refuses the run before anything is opened.</summary>
    public static Resolution ResolveInputs(IReadOnlyList<string> projects, string? folder, IReadOnlyList<string> extensions, bool recursive, int maxProjects)
    {
        if (projects.Count == 0 && folder is null) throw new BridgeException("InvalidRequest", "Give projects (absolute .ap21/.zap21 paths), a folder, or both.");
        var paths = new List<string>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new JsonArray(); int ignored = 0, matched = 0;
        foreach (string input in projects)
        {
            if (!Path.IsPathFullyQualified(input)) throw new BridgeException("InvalidRequest", "Every project must be an absolute path on the TIA host: " + input);
            string full = Path.GetFullPath(input);
            if (seen.Add(full)) paths.Add(full); else duplicates.Add(full);
        }
        if (folder is not null)
        {
            if (!Path.IsPathFullyQualified(folder)) throw new BridgeException("InvalidRequest", "folder must be an absolute path on the TIA host.");
            var root = new DirectoryInfo(Path.GetFullPath(folder));
            if (!root.Exists) throw new BridgeException("InputNotFound", "The folder does not exist on the TIA host.");
            var allowed = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
            var found = new List<string>(); int scanned = 0;
            foreach (var file in root.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = recursive, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
            {
                if (++scanned > MaxFolderEntries) throw new BridgeException("SweepLimitExceeded", $"The folder holds more than {MaxFolderEntries} files; narrow the folder or set recursive false.");
                if (allowed.Contains(file.Extension)) found.Add(file.FullName); else ignored++;
            }
            foreach (string file in found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                matched++;
                if (seen.Add(file)) paths.Add(file); else duplicates.Add(file);
            }
        }
        if (paths.Count == 0) throw new BridgeException("InvalidRequest", "No project resolved: the folder holds no file with an allowed extension (" + string.Join(", ", extensions) + ").");
        if (paths.Count > maxProjects)
            throw new BridgeException("SweepLimitExceeded", $"{paths.Count} projects resolved, more than maxProjects {maxProjects} (at most {MaxProjectsLimit}). Nothing was opened; raise maxProjects or split the run.");
        var report = new JsonObject
        {
            ["explicitProjects"] = projects.Count,
            ["folder"] = folder is null ? null : Path.GetFullPath(folder),
            ["extensions"] = folder is null ? null : new JsonArray([.. extensions.Select(e => (JsonNode)e)]),
            ["recursive"] = folder is null ? null : recursive,
            ["folderMatches"] = matched,
            ["ignoredFiles"] = ignored,
            ["duplicates"] = duplicates,
            ["resolved"] = new JsonArray([.. paths.Select(p => (JsonNode)p)]),
        };
        return new Resolution(paths, report);
    }

    // ---- Identity rules ------------------------------------------------------------------------------------------------------

    /// <summary>The order number and firmware a catalog TypeIdentifier ("OrderNumber:&lt;MLFB&gt;/&lt;version&gt;[/&lt;family&gt;]")
    /// names. Only ever reported as inferred, next to a null native value; any other identifier form infers nothing.</summary>
    public static (string? OrderNumber, string? Firmware) ParseTypeIdentifier(string? typeIdentifier)
    {
        var match = OrderNumberIdentifier().Match(typeIdentifier ?? "");
        if (!match.Success) return (null, null);
        return (match.Groups["mlfb"].Value, match.Groups["version"].Success ? match.Groups["version"].Value : null);
    }

    /// <summary>A native value if the worker read one; otherwise a value inferred from the TypeIdentifier, flagged as such.</summary>
    public static JsonObject Identity(string? nativeOrderNumber, string? orderNumberSource, string? nativeFirmware, string? firmwareSource, string? typeIdentifier)
    {
        var (mlfb, version) = ParseTypeIdentifier(typeIdentifier);
        bool orderInferred = nativeOrderNumber is null && mlfb is not null, firmwareInferred = nativeFirmware is null && version is not null;
        return new JsonObject
        {
            ["orderNumber"] = nativeOrderNumber,
            ["orderNumberSource"] = nativeOrderNumber is null ? null : orderNumberSource,
            ["orderNumberInferred"] = orderInferred ? mlfb : null,
            ["firmware"] = nativeFirmware,
            ["firmwareSource"] = nativeFirmware is null ? null : firmwareSource,
            ["firmwareInferred"] = firmwareInferred ? version : null,
            ["firmwareProvenance"] = nativeFirmware is not null ? "native" : firmwareInferred ? "inferredFromTypeIdentifier" : "unavailable",
        };
    }

    /// <summary>The role of one network interface from its native classification only (never its name): an Ethernet interface is
    /// profinetIo when it has an IO operating mode, IO connectors or IO controllers, else ethernetNoIo (on a drive, the
    /// commissioning/service interface); any other interface reports its type (profibus, mpi, ...).</summary>
    public static string InterfaceRole(string? interfaceType, string? operatingMode, int? ioConnectors, int? ioControllers)
    {
        bool io = operatingMode is { Length: > 0 } mode && mode != "None" || ioConnectors > 0 || ioControllers > 0;
        if (interfaceType == "Ethernet") return io ? "profinetIo" : "ethernetNoIo";
        if (string.IsNullOrEmpty(interfaceType)) return "unknown";
        return char.ToLowerInvariant(interfaceType[0]) + interfaceType[1..];
    }

    /// <summary>The device path of a hardware path: everything before its first /items/ segment.</summary>
    public static string DevicePath(string path)
    {
        int cut = path.IndexOf("/items/", StringComparison.Ordinal);
        return cut < 0 ? path : path[..cut];
    }

    private static bool Under(string path, string device) => path.StartsWith(device + "/items/", StringComparison.Ordinal);

    private static string? Str(JsonNode? node, string name) => node?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static int? Num(JsonNode? node, string name) => node?[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
    private static IEnumerable<JsonObject> Objects(JsonNode? node, string name) => (node?[name] as JsonArray)?.OfType<JsonObject>() ?? [];
    private static string? Field(JsonObject item, string key) => item["configured"]?[key] is JsonObject field && Str(field, "state") == "available" ? Str(field, "value") : null;
    private static string? FieldSource(JsonObject item, string key) => item["configured"]?[key] is JsonObject field ? Str(field, "source") : null;

    private static string? Ip(string? address) =>
        address is { Length: > 0 } && (address.Contains('.') || address.Contains(':')) && address != "0.0.0.0" && IPAddress.TryParse(address, out _) ? address : null;

    /// <summary>One row per node of every interface (one row for an interface without nodes), with its role. A drive's
    /// ethernetNoIo interface is its commissioning interface: flagged, and left out of the drive's network identity.</summary>
    public static JsonArray InterfaceRows(JsonArray interfaces, ISet<string> driveDevices)
    {
        var rows = new JsonArray();
        foreach (var item in interfaces.OfType<JsonObject>().OrderBy(i => Str(i, "itemPath"), StringComparer.Ordinal))
        {
            string itemPath = Str(item, "itemPath") ?? "";
            string device = DevicePath(itemPath);
            string role = InterfaceRole(Str(item, "interfaceType"), Str(item, "operatingMode"), Num(item, "ioConnectors"), Num(item, "ioControllers"));
            bool commissioning = role == "ethernetNoIo" && driveDevices.Contains(device);
            var nodes = Objects(item, "nodes").ToArray();
            foreach (var node in nodes.Length == 0 ? [null] : nodes)
                rows.Add(new JsonObject
                {
                    ["devicePath"] = device,
                    ["itemPath"] = itemPath,
                    ["interfaceLabel"] = Str(item, "label"),
                    ["interfaceType"] = Str(item, "interfaceType"),
                    ["operatingMode"] = Str(item, "operatingMode"),
                    ["ioConnectors"] = Num(item, "ioConnectors"),
                    ["ioControllers"] = Num(item, "ioControllers"),
                    ["role"] = role,
                    ["commissioning"] = commissioning,
                    ["nodeName"] = Str(node, "name"),
                    ["nodeType"] = Str(node, "nodeType"),
                    ["address"] = Str(node, "address"),
                    ["ip"] = Ip(Str(node, "address")),
                    ["pnDeviceName"] = Str(node, "pnDeviceName"),
                    ["subnet"] = Str(node, "subnet"),
                });
        }
        return rows;
    }

    private static JsonObject? Head(JsonObject device, JsonObject[] items)
    {
        string path = Str(device, "path") ?? "";
        var below = items.Where(i => Under(Str(i, "path") ?? "", path)).ToArray();
        return below.FirstOrDefault(i => Str(i, "kind") == "cpu") ?? below.FirstOrDefault(i => Str(i, "kind") == "headModule") ?? below.FirstOrDefault(i => Field(i, "mlfb") is not null);
    }

    /// <summary>One row per device in traversal order: its head item (CPU, else head module, else the first item with an order
    /// number), that item's order number, type and firmware (native, or explicitly inferred), and the device's network identity.</summary>
    public static JsonArray DeviceRows(JsonArray items, JsonArray interfaceRows, JsonArray drives)
    {
        var all = items.OfType<JsonObject>().ToArray();
        var rows = new JsonArray();
        foreach (var device in all.Where(i => Str(i, "kind") == "device"))
        {
            string path = Str(device, "path") ?? "";
            var head = Head(device, all);
            var identity = head is null ? Identity(null, null, null, null, null)
                : Identity(Field(head, "mlfb"), FieldSource(head, "mlfb"), Field(head, "firmware"), FieldSource(head, "firmware"), Field(head, "typeIdentifier"));
            var network = interfaceRows.OfType<JsonObject>().Where(r => Str(r, "devicePath") == path && r["commissioning"]?.GetValue<bool>() != true).ToArray();
            var row = new JsonObject
            {
                ["devicePath"] = path,
                ["name"] = Str(device, "name"),
                ["deviceTypeIdentifier"] = Field(device, "typeIdentifier"),
                ["headModulePath"] = Str(head, "path"),
                ["headModuleName"] = Str(head, "name"),
                ["headModuleKind"] = Str(head, "kind"),
                ["typeIdentifier"] = head is null ? null : Field(head, "typeIdentifier"),
                ["items"] = all.Count(i => Under(Str(i, "path") ?? "", path)),
                ["drives"] = drives.OfType<JsonObject>().Count(d => Str(d, "devicePath") == path && Str(d, "driveObjectsListedAt") is null),
                ["ip"] = Join(network.Select(r => Str(r, "ip"))),
                ["pnDeviceName"] = Join(network.Select(r => Str(r, "pnDeviceName"))),
            };
            foreach (var (key, value) in identity.ToArray()) row[key] = value?.DeepClone();
            rows.Add(row);
        }
        return rows;
    }

    private static string? Join(IEnumerable<string?> values)
    {
        var distinct = values.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        return distinct.Length == 0 ? null : string.Join("; ", distinct);
    }

    /// <summary>One row per drive: a drive_observe drive host that lists its own drive objects (an item whose objects are listed at
    /// another item, such as a G220's motor, is a component of that drive, named under componentItems). Its typed identity is
    /// the order number and firmware of the nearest item exposing them, else (a G220 or S210 drive control item has neither, nor
    /// do its parents) the native identity of its device's head module, named by identityFrom and the source paths, else inferred
    /// from the type identifier; then drive object handles, the head module of its device and the network identity of every
    /// interface of its device except the commissioning ones (excluded by role, listed with the reason).</summary>
    public static JsonArray DriveRows(JsonArray drives, JsonArray deviceRows, JsonArray interfaceRows)
    {
        var rows = new JsonArray();
        var all = drives.OfType<JsonObject>().ToArray();
        foreach (var drive in all.Where(d => Str(d, "driveObjectsListedAt") is null).OrderBy(d => Str(d, "hardwarePath"), StringComparer.Ordinal))
        {
            string device = Str(drive, "devicePath") ?? DevicePath(Str(drive, "hardwarePath") ?? "");
            var deviceRow = deviceRows.OfType<JsonObject>().FirstOrDefault(d => Str(d, "devicePath") == device);
            var native = drive["identity"] as JsonObject;
            string? order = Str(native, "orderNumber"), orderSource = Str(native, "orderNumberSource"), firmware = Str(native, "firmware"), firmwareSource = Str(native, "firmwareSource");
            string identityFrom = order is null && firmware is null ? "none" : "driveItem";
            if (order is null && firmware is null && Str(deviceRow, "orderNumber") is { } headOrder)
            {
                (order, orderSource, firmware, firmwareSource) = (headOrder, Str(deviceRow, "orderNumberSource"), Str(deviceRow, "firmware"), Str(deviceRow, "firmwareSource"));
                identityFrom = "headModule";
            }
            string? typeIdentifier = identityFrom == "headModule" ? Str(deviceRow, "typeIdentifier") : Str(drive, "typeIdentifier");
            var identity = Identity(order, orderSource, firmware, firmwareSource, typeIdentifier ?? Str(drive, "typeIdentifier"));
            if (identityFrom == "none" && (Str(identity, "orderNumberInferred") ?? Str(identity, "firmwareInferred")) is not null) identityFrom = "typeIdentifier";
            var objects = Objects(drive, "driveObjects").ToArray();
            var interfaces = interfaceRows.OfType<JsonObject>().Where(r => Str(r, "devicePath") == device).ToArray();
            var row = new JsonObject
            {
                ["hardwarePath"] = Str(drive, "hardwarePath"),
                ["devicePath"] = device,
                ["deviceName"] = Str(deviceRow, "name"),
                ["name"] = Str(drive, "name"),
                ["headModuleName"] = Str(deviceRow, "headModuleName") ?? Str(drive, "name"),
                ["headModulePath"] = Str(deviceRow, "headModulePath") ?? Str(drive, "hardwarePath"),
                ["typeIdentifier"] = Str(drive, "typeIdentifier"),
                ["classification"] = Str(drive, "classification"),
            };
            foreach (var (key, value) in identity.ToArray()) row[key] = value?.DeepClone();
            row["identityFrom"] = identityFrom;
            row["driveObjectCount"] = Num(drive, "driveObjectCount");
            row["driveObjectNumbers"] = new JsonArray([.. objects.Select(o => o["driveObjectNumber"]?.DeepClone())]);
            row["driveIds"] = new JsonArray([.. objects.Select(o => (JsonNode?)Str(o, "driveId"))]);
            row["componentItems"] = new JsonArray([.. all.Where(c => Str(c, "driveObjectsListedAt") == Str(drive, "hardwarePath"))
                .Select(c => (JsonNode)new JsonObject { ["hardwarePath"] = Str(c, "hardwarePath"), ["name"] = Str(c, "name"), ["typeIdentifier"] = Str(c, "typeIdentifier") })]);
            row["driveObjectsError"] = Str(drive, "driveObjectsError");
            row["network"] = new JsonArray([.. interfaces.Where(r => r["commissioning"]?.GetValue<bool>() != true).Select(r => (JsonNode)new JsonObject
            {
                ["interfaceLabel"] = Str(r, "interfaceLabel"), ["itemPath"] = Str(r, "itemPath"), ["role"] = Str(r, "role"),
                ["ip"] = Str(r, "ip"), ["address"] = Str(r, "address"), ["pnDeviceName"] = Str(r, "pnDeviceName"), ["subnet"] = Str(r, "subnet"),
            })]);
            row["excludedInterfaces"] = new JsonArray([.. interfaces.Where(r => r["commissioning"]?.GetValue<bool>() == true).Select(r => (JsonNode)new JsonObject
            {
                ["interfaceLabel"] = Str(r, "interfaceLabel"), ["itemPath"] = Str(r, "itemPath"), ["role"] = Str(r, "role"),
                ["reason"] = "commissioning interface: Ethernet with InterfaceOperatingMode None and no IO connector or controller (classification, not name)",
            })]);
            rows.Add(row);
        }
        return rows;
    }

    // ---- Per-project entries -------------------------------------------------------------------------------------------------

    private static readonly string[] CopiedFields = ["opened", "openedFrom", "openMode", "copiedFiles", "closed", "closeFailure", "readOnly", "projectName", "projectVersion",
        "usedProducts", "modifiedInMemoryBefore", "modifiedInMemoryAfter", "workingCopyDeleted", "workingCopy", "saved", "compiled", "upgraded"];

    public static void Inventoried(JsonObject entry, JsonObject worker, Request request)
    {
        entry["status"] = "inventoried";
        foreach (string field in CopiedFields) if (worker[field] is JsonNode value) entry[field] = value.DeepClone();
        var drivesNative = worker["drives"] as JsonArray ?? [];
        var driveDevices = new HashSet<string>(drivesNative.OfType<JsonObject>().Select(d => Str(d, "devicePath") ?? DevicePath(Str(d, "hardwarePath") ?? "")), StringComparer.Ordinal);
        var interfaces = request.IncludeNetwork ? InterfaceRows(worker["interfaces"] as JsonArray ?? [], driveDevices) : [];
        // Device rows are also built when only drives are requested: a drive's head module identity comes from them.
        var deviceRows = DeviceRows(worker["items"] as JsonArray ?? [], interfaces, drivesNative);
        var devices = request.IncludeDevices ? deviceRows : [];
        var drives = request.IncludeDrives ? DriveRows(drivesNative, deviceRows, interfaces) : [];
        var warnings = new JsonArray([.. (worker["warnings"] as JsonArray ?? []).Select(w => w?.DeepClone())]);
        if (Str(worker, "drivesStatus") == "unavailable") warnings.Add(new JsonObject { ["code"] = "DrivesUnavailable", ["message"] = "Startdrive Openness is not available; drives were not read and the project may still contain drives." });
        int inferred = drives.OfType<JsonObject>().Count(d => Str(d, "firmwareProvenance") == "inferredFromTypeIdentifier") + devices.OfType<JsonObject>().Count(d => Str(d, "firmwareProvenance") == "inferredFromTypeIdentifier");
        if (inferred > 0) warnings.Add(new JsonObject { ["code"] = "FirmwareInferred", ["message"] = inferred + " row(s) have no native firmware attribute; firmwareInferred is parsed from the TypeIdentifier and is not a native value." });
        entry["warnings"] = warnings;
        entry["truncated"] = new JsonObject
        {
            ["items"] = worker["itemsTruncated"]?.GetValue<bool>() == true,
            ["drives"] = worker["drivesTruncated"]?.GetValue<bool>() == true,
        };
        entry["counts"] = new JsonObject { ["devices"] = devices.Count, ["drives"] = drives.Count, ["interfaces"] = interfaces.Count, ["itemsVisited"] = Num(worker, "itemsVisited") };
        entry["devices"] = devices; entry["drives"] = drives; entry["interfaces"] = interfaces;
    }

    public static void Failed(JsonObject entry, string code, string message, JsonElement? details = null)
    {
        entry["status"] = "failed";
        entry["error"] = new JsonObject { ["code"] = code, ["message"] = message };
        if (details is { ValueKind: JsonValueKind.Object } value)
        {
            var node = JsonNode.Parse(value.GetRawText())!.AsObject();
            foreach (string field in CopiedFields) if (node[field] is JsonNode copied) entry[field] = copied.DeepClone();
            foreach (string field in new[] { "nativeMessage", "nativeType", "lockHolders" }) if (node[field] is JsonNode copied) entry["error"]![field] = copied.DeepClone();
        }
        entry["opened"] ??= false;
    }

    public static void NotRun(JsonObject entry, string reason)
    {
        entry["status"] = "notRun";
        entry["error"] = new JsonObject
        {
            ["code"] = reason,
            ["message"] = reason switch
            {
                "TimeBudgetExhausted" => "maxSeconds elapsed before this project was started; it was not opened.",
                "StoppedOnError" => "continueOnError is false and an earlier project failed; this project was not opened.",
                _ => "The run stopped before this project (" + reason + "); it was not opened.",
            },
        };
        entry["opened"] = false;
    }

    /// <summary>Worker refusals that mean the session itself is unusable: the run stops instead of failing every later project.</summary>
    public static bool IsInfrastructure(string code) => code is "PortalLost" or "NotAttached" or "OwnedSessionRequired" or "ProjectIsolationRequired";

    // ---- Report --------------------------------------------------------------------------------------------------------------

    private static JsonArray ByTypeAndFirmware(JsonObject[] entries)
    {
        var groups = new SortedDictionary<string, (JsonObject Row, HashSet<int> Projects)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            int index = Num(entry, "index") ?? -1;
            foreach (var (category, section) in new[] { ("device", "devices"), ("drive", "drives") })
                foreach (var row in Objects(entry, section))
                {
                    string? order = Str(row, "orderNumber") ?? Str(row, "orderNumberInferred");
                    string? firmware = Str(row, "firmware") ?? Str(row, "firmwareInferred");
                    string key = string.Join("\u0001", category, order, Str(row, "typeIdentifier"), firmware, Str(row, "firmwareProvenance"));
                    if (!groups.TryGetValue(key, out var group))
                        groups[key] = group = (new JsonObject
                        {
                            ["category"] = category,
                            ["orderNumber"] = order,
                            ["orderNumberInferred"] = Str(row, "orderNumber") is null && order is not null,
                            ["typeIdentifier"] = Str(row, "typeIdentifier"),
                            ["firmware"] = firmware,
                            ["firmwareProvenance"] = Str(row, "firmwareProvenance"),
                            ["count"] = 0,
                        }, []);
                    group.Row["count"] = group.Row["count"]!.GetValue<int>() + 1;
                    group.Projects.Add(index);
                }
        }
        return new JsonArray([.. groups.Values.Select(g => { g.Row["projects"] = g.Projects.Count; return (JsonNode)g.Row; })]);
    }

    private static JsonObject CountBy(IEnumerable<string?> keys)
    {
        var result = new JsonObject();
        foreach (var group in keys.Select(k => k ?? "unknown").GroupBy(k => k).OrderBy(g => g.Key, StringComparer.Ordinal)) result[group.Key] = group.Count();
        return result;
    }

    public static JsonObject Report(string reportId, DateTimeOffset started, DateTimeOffset finished, JsonObject portal, Request request, JsonObject resolution, JsonArray entries, string? stopped)
    {
        var all = entries.OfType<JsonObject>().ToArray();
        int Status(string status) => all.Count(e => Str(e, "status") == status);
        var reasons = new JsonArray();
        if (stopped is not null) reasons.Add("stopped: " + stopped);
        if (Status("notRun") > 0) reasons.Add(Status("notRun") + " project(s) not run");
        if (Status("outcomeUnknown") > 0) reasons.Add(Status("outcomeUnknown") + " project(s) with unknown outcome");
        if (all.Any(e => e["truncated"] is JsonObject t && t.Any(p => p.Value?.GetValue<bool>() == true))) reasons.Add("rows truncated by maxItemsPerProject in at least one project");
        var leftOpen = all.Where(e => e["opened"]?.GetValue<bool>() == true && e["closed"]?.GetValue<bool>() != true).Select(e => (JsonNode)Str(e, "path")!).ToArray();
        if (leftOpen.Length > 0) reasons.Add(leftOpen.Length + " project(s) opened but not confirmed closed");
        var inventoried = all.Where(e => Str(e, "status") == "inventoried").ToArray();
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["kind"] = "projectEstateInventory",
            ["reportId"] = reportId,
            ["startedUtc"] = started.UtcDateTime.ToString("O"),
            ["finishedUtc"] = finished.UtcDateTime.ToString("O"),
            ["elapsedSeconds"] = Math.Round((finished - started).TotalSeconds, 1),
            ["portal"] = portal.DeepClone(),
            ["options"] = new JsonObject
            {
                ["includeDevices"] = request.IncludeDevices,
                ["includeDrives"] = request.IncludeDrives,
                ["includeNetwork"] = request.IncludeNetwork,
                ["format"] = request.Format,
                ["continueOnError"] = request.ContinueOnError,
                ["maxProjects"] = request.MaxProjects,
                ["maxItemsPerProject"] = request.MaxItemsPerProject,
                ["openMode"] = request.OpenMode,
                ["maxSeconds"] = request.MaxSeconds,
                ["projectTimeoutSeconds"] = request.ProjectTimeoutSeconds,
            },
            ["resolution"] = resolution.DeepClone(),
            ["complete"] = reasons.Count == 0,
            ["incompleteReasons"] = reasons,
            ["stoppedReason"] = stopped,
            ["aggregate"] = new JsonObject
            {
                ["projects"] = all.Length,
                ["inventoried"] = Status("inventoried"),
                ["failed"] = Status("failed"),
                ["notRun"] = Status("notRun"),
                ["outcomeUnknown"] = Status("outcomeUnknown"),
                ["failedProjects"] = new JsonArray([.. all.Where(e => Str(e, "status") is "failed" or "outcomeUnknown").Select(e => (JsonNode)new JsonObject
                    { ["index"] = Num(e, "index"), ["path"] = Str(e, "path"), ["code"] = Str(e["error"], "code") })]),
                ["notRunProjects"] = new JsonArray([.. all.Where(e => Str(e, "status") == "notRun").Select(e => (JsonNode)Num(e, "index")!.Value)]),
                ["fileVersions"] = CountBy(all.Select(e => Num(e, "fileVersion") is int v ? "V" + v : null)),
                ["usedProducts"] = CountBy(inventoried.SelectMany(e => Objects(e, "usedProducts").Select(p => Str(p, "name") + " " + Str(p, "version")).Distinct())),
                ["totals"] = new JsonObject
                {
                    ["devices"] = inventoried.Sum(e => Num(e["counts"], "devices") ?? 0),
                    ["drives"] = inventoried.Sum(e => Num(e["counts"], "drives") ?? 0),
                    ["interfaces"] = inventoried.Sum(e => Num(e["counts"], "interfaces") ?? 0),
                    ["firmwareInferred"] = inventoried.Sum(e => Objects(e, "devices").Concat(Objects(e, "drives")).Count(r => Str(r, "firmwareProvenance") == "inferredFromTypeIdentifier")),
                },
                ["byTypeAndFirmware"] = ByTypeAndFirmware(inventoried),
            },
            ["readOnly"] = new JsonObject
            {
                ["saved"] = false,
                ["compiled"] = false,
                ["upgraded"] = false,
                ["credentialsPrompted"] = false,
                ["projectsLeftOpen"] = new JsonArray(leftOpen),
                ["sourcesChanged"] = new JsonArray([.. all.Where(e => e["sourceState"]?["unchanged"] is JsonValue v && v.GetValue<bool>() == false).Select(e => (JsonNode)Str(e, "path")!)]),
            },
            ["scope"] = "Identity and network metadata only: devices with their head item's order number, type and firmware (device_inventory's traversal and attribute reads), SINAMICS drives through Startdrive's DriveObjectContainer (drive_observe's discovery: nearest OrderNumber/FirmwareVersion attribute, DriveObjectNumber), and per interface the NetworkInterface classification with every node's Address and PnDeviceName. Firmware is native or explicitly firmwareInferred from the TypeIdentifier. The original files are never opened: each project's saved folder is copied into an owned working copy (an archive is retrieved into one), read, closed without saving and deleted. No UMAC login is answered. Nothing is saved, compiled or upgraded; no block, tag or parameter content is read.",
            ["projects"] = new JsonArray([.. all.Select(e => (JsonNode)e.DeepClone())]),
        };
    }

    /// <summary>The direct tool result: the report without its row arrays, the retained artifacts and how to page the rows.</summary>
    public static JsonObject Bounded(JsonObject report, JsonObject artifacts)
    {
        var result = (JsonObject)report.DeepClone();
        foreach (var entry in (result["projects"] as JsonArray ?? []).OfType<JsonObject>())
            foreach (string section in RowSections) entry.Remove(section);
        result["artifacts"] = artifacts.DeepClone();
        result["paging"] = new JsonObject
        {
            ["tool"] = "project_estate_inventory",
            ["request"] = new JsonObject { ["reportId"] = report["reportId"]?.DeepClone(), ["section"] = "drives", ["projectIndex"] = 0, ["rowOffset"] = 0, ["maxRows"] = DefaultPageRows },
            ["sections"] = new JsonArray([.. RowSections.Prepend("projects").Select(s => (JsonNode)s)]),
            ["note"] = "Rows are not in this result. Page them from the retained report (exact, never re-opened), or read the artifacts with artifact_read.",
        };
        return result;
    }

    // ---- Retained artifacts --------------------------------------------------------------------------------------------------

    public static readonly string[] CsvColumns = ["projectIndex", "projectPath", "projectName", "fileVersion", "projectStatus", "section", "path", "devicePath", "name",
        "headModule", "orderNumber", "orderNumberInferred", "typeIdentifier", "firmware", "firmwareInferred", "firmwareProvenance", "driveObjectNumbers",
        "interfaceLabel", "role", "ip", "pnDeviceName", "errorCode", "errorMessage"];

    /// <summary>One CSV row per device, drive (network identity joined), interface node and failed project; a header, RFC 4180
    /// quoting and a leading apostrophe for a value a spreadsheet would read as a formula (InventoryExport.CsvCell).</summary>
    public static string Csv(JsonObject report)
    {
        var text = new StringBuilder();
        void Line(IEnumerable<string?> values) { text.Append(string.Join(",", values.Select(v => InventoryExport.CsvCell(v ?? "")))); text.Append("\r\n"); }
        Line(CsvColumns);
        foreach (var entry in Objects(report, "projects"))
        {
            string?[] head = [Num(entry, "index")?.ToString(CultureInfo.InvariantCulture), Str(entry, "path"), Str(entry, "projectName"),
                Num(entry, "fileVersion") is int v ? "V" + v : null, Str(entry, "status")];
            if (Str(entry, "status") != "inventoried")
            {
                Line([.. head, "failure", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, Str(entry["error"], "code"), Str(entry["error"], "message")]);
                continue;
            }
            foreach (var row in Objects(entry, "devices"))
                Line([.. head, "device", Str(row, "devicePath"), Str(row, "devicePath"), Str(row, "name"), Str(row, "headModuleName"), Str(row, "orderNumber"), Str(row, "orderNumberInferred"),
                    Str(row, "typeIdentifier"), Str(row, "firmware"), Str(row, "firmwareInferred"), Str(row, "firmwareProvenance"), null, null, null, Str(row, "ip"), Str(row, "pnDeviceName"), null, null]);
            foreach (var row in Objects(entry, "drives"))
            {
                var network = Objects(row, "network").ToArray();
                Line([.. head, "drive", Str(row, "hardwarePath"), Str(row, "devicePath"), Str(row, "name"), Str(row, "headModuleName"), Str(row, "orderNumber"), Str(row, "orderNumberInferred"),
                    Str(row, "typeIdentifier"), Str(row, "firmware"), Str(row, "firmwareInferred"), Str(row, "firmwareProvenance"),
                    string.Join(";", (row["driveObjectNumbers"] as JsonArray ?? []).Select(n => n?.ToString() ?? "")),
                    Join(network.Select(n => Str(n, "interfaceLabel"))), Join(network.Select(n => Str(n, "role"))), Join(network.Select(n => Str(n, "ip"))), Join(network.Select(n => Str(n, "pnDeviceName"))), null, null]);
            }
            foreach (var row in Objects(entry, "interfaces"))
                Line([.. head, "interface", Str(row, "itemPath"), Str(row, "devicePath"), Str(row, "nodeName"), null, null, null, null, null, null, null, null,
                    Str(row, "interfaceLabel"), Str(row, "role") + (row["commissioning"]?.GetValue<bool>() == true ? " (commissioning)" : ""), Str(row, "ip") ?? Str(row, "address"), Str(row, "pnDeviceName"), null, null]);
        }
        return text.ToString();
    }

    private static JsonObject WriteFile(string directory, string name, byte[] bytes, string mediaType)
    {
        string path = Path.Combine(directory, name), temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, true);
        return new JsonObject { ["path"] = path, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)), ["bytes"] = bytes.LongLength, ["mediaType"] = mediaType };
    }

    /// <summary>Writes report.json (always), report.csv (format=csv) and manifest.json under artifacts/estate-inventories/&lt;reportId&gt;.</summary>
    public static JsonObject WriteReport(string artifactsRoot, JsonObject report, bool csv)
    {
        string id = Str(report, "reportId")!;
        string directory = Path.Combine(Path.GetFullPath(artifactsRoot), ArtifactFolder, id);
        Directory.CreateDirectory(directory);
        var artifacts = new JsonObject { ["json"] = WriteFile(directory, "report.json", JsonSerializer.SerializeToUtf8Bytes(report, BridgeProtocol.Json), "application/json") };
        if (csv) artifacts["csv"] = WriteFile(directory, "report.csv", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Csv(report))], "text/csv");
        WriteFile(directory, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["schemaVersion"] = 1, ["reportId"] = id, ["artifacts"] = artifacts.DeepClone() }, BridgeProtocol.Json), "application/json");
        return artifacts;
    }

    /// <summary>The retained report, checked against the digest and size its manifest recorded at write time.</summary>
    public static JsonObject ReadReport(string artifactsRoot, string reportId)
    {
        if (!ReportIdPattern().IsMatch(reportId)) throw new BridgeException("InvalidRequest", "reportId must be the reportId a project_estate_inventory run returned.");
        var store = new ArtifactStore(artifactsRoot);
        string directory = Path.Combine(Path.GetFullPath(artifactsRoot), ArtifactFolder, reportId);
        if (!File.Exists(Path.Combine(directory, "manifest.json"))) throw new BridgeException("ReportNotFound", "No retained project_estate_inventory report has this reportId on this Host.");
        string manifestPath = store.ResolveChecked(Path.Combine(directory, "manifest.json"));
        var manifest = JsonNode.Parse(File.ReadAllBytes(manifestPath))?["artifacts"]?["json"] as JsonObject ?? throw new BridgeException("ArtifactChanged", "The report manifest is unreadable.");
        string path = store.ResolveChecked(Path.Combine(directory, "report.json"));
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.LongLength != manifest["bytes"]?.GetValue<long>() || Convert.ToHexStringLower(SHA256.HashData(bytes)) != Str(manifest, "sha256"))
            throw new BridgeException("ArtifactChanged", "The retained report no longer matches the digest and size recorded when it was written.");
        return JsonNode.Parse(bytes)!.AsObject();
    }

    /// <summary>One page of the retained report: the project summaries, or one row section of one project.</summary>
    public static JsonObject Page(JsonObject report, PageRequest page)
    {
        var projects = report["projects"] as JsonArray ?? [];
        JsonArray source; JsonObject? entry = null;
        if (page.Section == "projects")
            source = new JsonArray([.. projects.OfType<JsonObject>().Select(e =>
            {
                var copy = (JsonObject)e.DeepClone(); foreach (string section in RowSections) copy.Remove(section); return (JsonNode)copy;
            })]);
        else
        {
            entry = projects.OfType<JsonObject>().FirstOrDefault(e => Num(e, "index") == page.ProjectIndex)
                ?? throw new BridgeException("InvalidRequest", $"The report has no project with projectIndex {page.ProjectIndex}.");
            source = entry[page.Section] as JsonArray ?? [];
        }
        var rows = new JsonArray([.. source.Skip(page.RowOffset).Take(page.MaxRows).Select(r => r?.DeepClone())]);
        int next = page.RowOffset + rows.Count;
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["reportId"] = page.ReportId,
            ["section"] = page.Section,
            ["projectIndex"] = page.ProjectIndex,
            ["projectPath"] = Str(entry, "path"),
            ["projectStatus"] = Str(entry, "status"),
            ["rowOffset"] = page.RowOffset,
            ["maxRows"] = page.MaxRows,
            ["totalRows"] = source.Count,
            ["rows"] = rows,
            ["nextRowOffset"] = next < source.Count ? next : null,
            ["truncatedAtCapture"] = entry?["truncated"]?.DeepClone(),
            ["reportComplete"] = report["complete"]?.DeepClone(),
        };
    }
}
