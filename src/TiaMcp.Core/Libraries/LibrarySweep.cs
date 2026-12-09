using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcp.Core.Libraries;

/// <summary>#365 library_compare_sweep: pure rules of the sweep. Input resolution and classification by file extension, the
/// rows built from the worker's native comparison and library metadata (type pairs, outdated dependencies, master-copy content
/// descriptions), per-input and aggregate summaries, the retained JSON/CSV report with digest and size, and paging of it.
/// The comparison itself is TIA's (CompareToLibrary, as library_compare); nothing here compares content.</summary>
public static partial class LibrarySweep
{
    public const int DefaultMaxInputs = 100, MaxInputsLimit = 500, DefaultRowBudget = 10000, MaxRowBudget = 50000;
    public const int DefaultMaxSeconds = 3600, MaxSecondsLimit = 86400, MaxFolderEntries = 100000;
    public const int DefaultPageRows = 200, MaxPageRows = 1000;
    public const string ArtifactFolder = "library-sweeps";
    public static readonly string[] RowSections = ["compareRows", "typeRows", "dependencyFindings", "masterCopyRows"];

    public sealed record InputClass(string Kind, int? TiaVersion, string? ErrorCode, string? ErrorMessage);

    public sealed record Request(string ReferenceLibraryId, IReadOnlyList<string> Inputs, string? Folder, string Pattern, bool Recursive,
        bool IncludeOutdatedDependencies, bool IncludeMasterCopyDescriptions, string ReportFormat, int MaxInputs, int RowBudget, int MaxSeconds);

    public sealed record PageRequest(string ReportId, string Section, int? InputIndex, int RowOffset, int MaxRows);

    public sealed record Resolution(IReadOnlyList<string> Paths, JsonObject Report);

    [GeneratedRegex(@"^\.(ap|al|als|zap|zal)(\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TiaExtension();

    [GeneratedRegex("^ls-[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReportIdPattern();

    private static readonly HashSet<string> SweepKeys = new(StringComparer.Ordinal)
    { "referenceLibraryId", "inputs", "folder", "pattern", "recursive", "includeOutdatedDependencies", "includeMasterCopyDescriptions", "report", "maxInputs", "rowBudget", "maxSeconds" };
    private static readonly HashSet<string> PageKeys = new(StringComparer.Ordinal) { "reportId", "section", "inputIndex", "rowOffset", "maxRows" };

    // ---- Requests ----------------------------------------------------------------------------------------------------------

    public static bool IsPageRequest(JsonObject args) => args.ContainsKey("reportId");

    public static Request ParseRequest(JsonObject args)
    {
        Unknown(args, SweepKeys);
        string reference = Text(args, "referenceLibraryId") ?? throw new BridgeException("InvalidRequest", "referenceLibraryId is required: the libraryId of the reference library from library_open or library_list.");
        var inputs = new List<string>();
        if (args["inputs"] is JsonNode node)
        {
            if (node is not JsonArray array) throw new BridgeException("InvalidRequest", "inputs must be an array of absolute file paths.");
            foreach (var item in array)
                inputs.Add(item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text
                    : throw new BridgeException("InvalidRequest", "inputs must be an array of absolute file paths."));
        }
        string format = Text(args, "report") ?? "json";
        if (format is not ("json" or "csv")) throw new BridgeException("InvalidRequest", "report must be json or csv.");
        return new Request(reference, inputs, Text(args, "folder"), Text(args, "pattern") ?? "*", Bool(args, "recursive") ?? true,
            Bool(args, "includeOutdatedDependencies") ?? true, Bool(args, "includeMasterCopyDescriptions") ?? true, format,
            Int(args, "maxInputs", DefaultMaxInputs, 1, MaxInputsLimit), Int(args, "rowBudget", DefaultRowBudget, 1, MaxRowBudget),
            Int(args, "maxSeconds", DefaultMaxSeconds, 1, MaxSecondsLimit));
    }

    public static PageRequest ParsePageRequest(JsonObject args)
    {
        Unknown(args, PageKeys);
        string id = Text(args, "reportId") ?? "";
        if (!ReportIdPattern().IsMatch(id)) throw new BridgeException("InvalidRequest", "reportId must be the reportId a library_compare_sweep run returned.");
        string section = Text(args, "section") ?? "inputs";
        if (section != "inputs" && !RowSections.Contains(section)) throw new BridgeException("InvalidRequest", "section must be inputs, " + string.Join(", ", RowSections) + ".");
        int? index = args["inputIndex"] is null ? null : Int(args, "inputIndex", 0, 0, MaxInputsLimit - 1);
        if (section != "inputs" && index is null) throw new BridgeException("InvalidRequest", "inputIndex is required for section " + section + ".");
        return new PageRequest(id, section, index, Int(args, "rowOffset", 0, 0, int.MaxValue), Int(args, "maxRows", DefaultPageRows, 1, MaxPageRows));
    }

    private static void Unknown(JsonObject args, HashSet<string> known)
    {
        var unknown = args.Select(p => p.Key).Where(k => !known.Contains(k)).ToArray();
        if (unknown.Length > 0) throw new BridgeException("InvalidRequest", "Unknown request field(s): " + string.Join(", ", unknown) + ". Paging takes only " + string.Join(", ", PageKeys) + ".");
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

    /// <summary>What the extension says: the input kind and TIA version, and a refusal for anything the sweep does not open.
    /// Older versions are never upgraded and newer ones cannot be opened, so both are per-input failures, never silent skips.</summary>
    public static InputClass Classify(string path)
    {
        var match = TiaExtension().Match(Path.GetExtension(path));
        if (!match.Success) return new("unsupported", null, "UnsupportedInput", "Only TIA projects (.ap21) and global libraries (.al21, .zal21) are swept.");
        string family = match.Groups[1].Value.ToLowerInvariant();
        int version = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        string kind = family switch { "ap" => "project", "al" => "globalLibrary", "zal" => "globalLibraryArchive", "zap" => "projectArchive", _ => "localSession" };
        if (kind == "localSession") return new(kind, version, "UnsupportedInput", "A multiuser local session (.als) is not opened by the sweep; sweep a saved .ap21 copy of the project.");
        if (kind == "projectArchive") return new(kind, version, "UnsupportedInput", "A project archive is not retrieved by the sweep; retrieve it with project_retrieve and sweep the retrieved .ap21.");
        if (version < 21) return new(kind, version, "UpgradeRequired", $"V{version} input: the sweep never upgrades. Upgrade an owned copy (project_upgrade, or a prepared library_upgrade) and sweep the copy.");
        if (version > 21) return new(kind, version, "UnsupportedVersion", $"V{version} input is newer than this V21 Host; it cannot be opened or down-converted.");
        return new(kind, version, null, null);
    }

    /// <summary>The explicit inputs, then every TIA project, library, archive or session file of the folder (pattern, optionally
    /// recursive), absolute, de-duplicated and in a stable order. More than maxInputs refuses the run before anything is opened.</summary>
    public static Resolution ResolveInputs(IReadOnlyList<string> inputs, string? folder, string pattern, bool recursive, int maxInputs)
    {
        if (inputs.Count == 0 && folder is null) throw new BridgeException("InvalidRequest", "Give inputs (absolute .ap21/.al21/.zal21 paths), a folder, or both.");
        var paths = new List<string>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new JsonArray(); int ignored = 0, matched = 0;
        foreach (string input in inputs)
        {
            if (!Path.IsPathFullyQualified(input)) throw new BridgeException("InvalidRequest", "Every input must be an absolute path on the TIA host: " + input);
            string full = Path.GetFullPath(input);
            if (seen.Add(full)) paths.Add(full); else duplicates.Add(full);
        }
        if (folder is not null)
        {
            if (!Path.IsPathFullyQualified(folder)) throw new BridgeException("InvalidRequest", "folder must be an absolute path on the TIA host.");
            if (pattern.Contains(Path.DirectorySeparatorChar) || pattern.Contains(Path.AltDirectorySeparatorChar) || pattern.Contains(".."))
                throw new BridgeException("InvalidRequest", "pattern is a file-name pattern such as *.ap21; it cannot name folders.");
            var root = new DirectoryInfo(Path.GetFullPath(folder));
            if (!root.Exists) throw new BridgeException("InputNotFound", "The folder does not exist on the TIA host.");
            var found = new List<string>(); int scanned = 0;
            foreach (var file in root.EnumerateFiles(pattern, new EnumerationOptions { RecurseSubdirectories = recursive, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive }))
            {
                if (++scanned > MaxFolderEntries) throw new BridgeException("SweepLimitExceeded", $"The folder holds more than {MaxFolderEntries} matching files; narrow pattern or folder.");
                if (TiaExtension().IsMatch(file.Extension)) found.Add(file.FullName); else ignored++;
            }
            foreach (string file in found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                matched++;
                if (seen.Add(file)) paths.Add(file); else duplicates.Add(file);
            }
        }
        if (paths.Count == 0) throw new BridgeException("InvalidRequest", "No input resolved: the folder holds no TIA project or library file.");
        if (paths.Count > maxInputs)
            throw new BridgeException("SweepLimitExceeded", $"{paths.Count} inputs resolved, more than maxInputs {maxInputs} (at most {MaxInputsLimit}). Nothing was opened; raise maxInputs or split the sweep.");
        var report = new JsonObject
        {
            ["explicitInputs"] = inputs.Count,
            ["folder"] = folder is null ? null : Path.GetFullPath(folder),
            ["pattern"] = folder is null ? null : pattern,
            ["recursive"] = folder is null ? null : recursive,
            ["folderMatches"] = matched,
            ["ignoredFiles"] = ignored,
            ["duplicates"] = duplicates,
            ["resolved"] = new JsonArray([.. paths.Select(p => (JsonNode)p)]),
        };
        return new Resolution(paths, report);
    }

    /// <summary>Saved-file state of an input before and after: the folder's relative paths, sizes and last write times for a
    /// project or library (its folder), the bytes of an archive. Unsaved state in TIA is not visible here.</summary>
    public static JsonObject SourceState(string path)
    {
        try
        {
            if (Path.GetExtension(path).StartsWith(".z", StringComparison.OrdinalIgnoreCase))
            {
                var file = new FileInfo(path);
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return new JsonObject { ["status"] = "observed", ["scope"] = "file", ["bytes"] = file.Length, ["lastWriteUtc"] = file.LastWriteTimeUtc.ToString("O"), ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(stream)) };
            }
            var manifest = ProjectReviewStore.ProjectFolderManifest(path, false);
            manifest["scope"] = "folder";
            return manifest;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BridgeException)
        { return new JsonObject { ["status"] = "unavailable", ["reason"] = error.Message }; }
    }

    public static JsonObject SourceComparison(JsonObject before, JsonObject after)
    {
        string? Key(JsonObject state) => state["sha256"]?.GetValue<string>() ?? state["metadataSha256"]?.GetValue<string>();
        bool observed = before["status"]?.GetValue<string>() == "observed" && after["status"]?.GetValue<string>() == "observed";
        return new JsonObject
        {
            ["before"] = before.DeepClone(),
            ["after"] = after.DeepClone(),
            ["unchanged"] = observed ? Key(before) == Key(after) : null,
        };
    }

    // ---- Rows ----------------------------------------------------------------------------------------------------------------

    /// <summary>The native comparison rows of library_compare (pre-order, with depth) plus the path of names down to each row.</summary>
    public static JsonArray CompareRows(JsonArray items)
    {
        var rows = new JsonArray(); var names = new List<string>();
        foreach (var item in items.OfType<JsonObject>())
        {
            int depth = item["depth"]?.GetValue<int>() ?? 0;
            string name = (Str(item, "right") is { Length: > 0 } right ? right : Str(item, "left")) ?? "";
            if (names.Count > depth) names.RemoveRange(depth, names.Count - depth);
            while (names.Count < depth) names.Add("");
            names.Add(name);
            var row = (JsonObject)item.DeepClone();
            row["path"] = string.Join("/", names);
            rows.Add(row);
        }
        return rows;
    }

    private static int CompareVersion(string? a, string? b)
    {
        if (Version.TryParse(a, out var x) && Version.TryParse(b, out var y)) return x.CompareTo(y);
        return string.CompareOrdinal(a, b);
    }

    private static string? Str(JsonNode? node, string name) => node?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static IEnumerable<JsonObject> Objects(JsonNode? node, string name) => (node?[name] as JsonArray)?.OfType<JsonObject>() ?? [];
    private static IEnumerable<JsonObject> Versions(JsonObject type) => Objects(type, "versions");
    private static JsonObject? DefaultVersion(JsonObject? type) => type is null ? null : Versions(type).FirstOrDefault(v => v["isDefault"]?.GetValue<bool>() == true);
    private static JsonObject? LatestVersion(JsonObject? type) => type is null ? null : Versions(type).OrderByDescending(v => Str(v, "version"), Comparer<string?>.Create(CompareVersion)).FirstOrDefault();

    private static Dictionary<string, JsonObject> TypesByGuid(JsonObject facts)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in Objects(facts, "types"))
            if (Str(type, "typeGuid") is string guid) result.TryAdd(guid, type);
        return result;
    }

    /// <summary>The version status of one type pair by default version: equal (same default version and GUID),
    /// sameVersionDifferentGuid, referenceNewer, inputNewer, noDefault, missingInInput or missingInReference.</summary>
    public static string VersionStatus(JsonObject? reference, JsonObject? input)
    {
        if (reference is null) return "missingInReference";
        if (input is null) return "missingInInput";
        var r = DefaultVersion(reference); var i = DefaultVersion(input);
        if (r is null || i is null) return "noDefault";
        int order = CompareVersion(Str(r, "version"), Str(i, "version"));
        if (order == 0) return string.Equals(Str(r, "versionGuid"), Str(i, "versionGuid"), StringComparison.OrdinalIgnoreCase) ? "equal" : "sameVersionDifferentGuid";
        return order > 0 ? "referenceNewer" : "inputNewer";
    }

    /// <summary>One row per type in either library, paired by type GUID (a renamed type keeps its GUID; a re-created one does not).</summary>
    public static JsonArray TypeRows(JsonObject referenceFacts, JsonObject inputFacts)
    {
        var reference = TypesByGuid(referenceFacts); var input = TypesByGuid(inputFacts);
        var rows = new JsonArray();
        foreach (var unavailable in Objects(inputFacts, "types").Where(t => t["unavailable"]?.GetValue<bool>() == true))
            rows.Add(new JsonObject { ["typePath"] = Str(unavailable, "path"), ["typeName"] = Str(unavailable, "name"), ["versionStatus"] = "unavailable", ["reason"] = Str(unavailable, "reason"), ["side"] = "input" });
        foreach (string guid in reference.Keys.Union(input.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(g => Str(input.GetValueOrDefault(g) ?? reference[g], "path"), StringComparer.Ordinal).ThenBy(g => g, StringComparer.OrdinalIgnoreCase))
        {
            var r = reference.GetValueOrDefault(guid); var i = input.GetValueOrDefault(guid);
            var rd = DefaultVersion(r); var id = DefaultVersion(i);
            string status = VersionStatus(r, i);
            var rGuids = r is null ? [] : Versions(r).Select(v => Str(v, "versionGuid")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var iGuids = i is null ? [] : Versions(i).Select(v => Str(v, "versionGuid")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            rows.Add(new JsonObject
            {
                ["typePath"] = Str(i ?? r, "path"),
                ["typeName"] = Str(i ?? r, "name"),
                ["typeGuid"] = guid,
                ["referenceTypeName"] = Str(r, "name"),
                ["inputTypeName"] = Str(i, "name"),
                ["referenceDefaultVersion"] = Str(rd, "version"),
                ["referenceDefaultVersionGuid"] = Str(rd, "versionGuid"),
                ["referenceLatestVersion"] = Str(LatestVersion(r), "version"),
                ["inputDefaultVersion"] = Str(id, "version"),
                ["inputDefaultVersionGuid"] = Str(id, "versionGuid"),
                ["inputLatestVersion"] = Str(LatestVersion(i), "version"),
                ["referenceVersions"] = r is null ? null : Versions(r).Count(),
                ["inputVersions"] = i is null ? null : Versions(i).Count(),
                ["inputInWork"] = i is null ? null : Versions(i).Any(v => Str(v, "state") == "InWork"),
                ["referenceConsistency"] = Str(r, "status"),
                ["inputConsistency"] = Str(i, "status"),
                ["versionStatus"] = status,
                ["versionsDiffer"] = status != "equal",
                ["versionSetsDiffer"] = r is not null && i is not null ? !rGuids.SetEquals(iGuids) : null,
            });
        }
        return rows;
    }

    /// <summary>The status of one required dependency version against a default: current, outdated (an older version is
    /// required than the default), aheadOfDefault, noDefault, missing, or differentVersionGuid (same number, other GUID).</summary>
    public static string SideStatus(string? requiredVersion, string? requiredGuid, JsonObject? type)
    {
        if (type is null) return "missing";
        var current = DefaultVersion(type);
        if (current is null) return "noDefault";
        int order = CompareVersion(requiredVersion, Str(current, "version"));
        if (order < 0) return "outdated";
        if (order > 0) return "aheadOfDefault";
        return requiredGuid is null || string.Equals(requiredGuid, Str(current, "versionGuid"), StringComparison.OrdinalIgnoreCase) ? "current" : "differentVersionGuid";
    }

    /// <summary>The overall status of a finding from both sides: outdated wins (behind the default of either library), then
    /// missingInReference, aheadOfDefault, differentVersionGuid, noDefault, missingInInput, else current.</summary>
    public static string DependencyStatus(string inputStatus, string referenceStatus)
    {
        if (inputStatus == "outdated" || referenceStatus == "outdated") return "outdated";
        if (referenceStatus == "missing") return "missingInReference";
        if (inputStatus == "aheadOfDefault" || referenceStatus == "aheadOfDefault") return "aheadOfDefault";
        if (inputStatus == "differentVersionGuid" || referenceStatus == "differentVersionGuid") return "differentVersionGuid";
        if (inputStatus == "noDefault" || referenceStatus == "noDefault") return "noDefault";
        if (inputStatus == "missing") return "missingInInput";
        return "current";
    }

    /// <summary>For every version of every input type: each version it requires, against the default version of that
    /// dependency type in the input and in the reference library (pure metadata: Dependencies and IsDefault).</summary>
    public static JsonArray DependencyFindings(JsonObject referenceFacts, JsonObject inputFacts)
    {
        var reference = TypesByGuid(referenceFacts); var input = TypesByGuid(inputFacts);
        var rows = new JsonArray();
        foreach (var type in Objects(inputFacts, "types").Where(t => t["unavailable"]?.GetValue<bool>() != true).OrderBy(t => Str(t, "path"), StringComparer.Ordinal))
            foreach (var version in Versions(type))
                foreach (var dependency in Objects(version, "dependencies"))
                {
                    string? guid = Str(dependency, "typeGuid");
                    var inputType = guid is null ? null : input.GetValueOrDefault(guid);
                    var referenceType = guid is null ? null : reference.GetValueOrDefault(guid);
                    string inputStatus = SideStatus(Str(dependency, "version"), Str(dependency, "versionGuid"), inputType);
                    string referenceStatus = SideStatus(Str(dependency, "version"), Str(dependency, "versionGuid"), referenceType);
                    rows.Add(new JsonObject
                    {
                        ["typePath"] = Str(type, "path"),
                        ["typeName"] = Str(type, "name"),
                        ["typeGuid"] = Str(type, "typeGuid"),
                        ["version"] = Str(version, "version"),
                        ["versionGuid"] = Str(version, "versionGuid"),
                        ["versionState"] = Str(version, "state"),
                        ["isDefault"] = version["isDefault"]?.GetValue<bool>() == true,
                        ["dependency"] = Str(dependency, "typeName"),
                        ["dependencyTypeGuid"] = guid,
                        ["requiredVersion"] = Str(dependency, "version"),
                        ["requiredVersionGuid"] = Str(dependency, "versionGuid"),
                        ["inputDefault"] = Str(DefaultVersion(inputType), "version"),
                        ["referenceDefault"] = Str(DefaultVersion(referenceType), "version"),
                        ["inputStatus"] = inputStatus,
                        ["referenceStatus"] = referenceStatus,
                        ["status"] = DependencyStatus(inputStatus, referenceStatus),
                    });
                }
        return rows;
    }

    private static string Contents(JsonObject? copy) => copy is null ? "" :
        string.Join("; ", Objects(copy, "contents").Select(c => Str(c, "type") + ":" + Str(c, "name")).OrderBy(x => x, StringComparer.Ordinal));

    /// <summary>Master copies paired by path (folders and name, case-insensitive, as they have no identity GUID), with their
    /// content descriptions (ContentName and ContentType). Content itself is not compared; the native rows cover that.</summary>
    public static JsonArray MasterCopyRows(JsonObject referenceFacts, JsonObject inputFacts)
    {
        static Dictionary<string, JsonObject> ByPath(JsonObject facts)
        {
            var result = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var copy in Objects(facts, "masterCopies")) if (Str(copy, "path") is string path) result.TryAdd(path, copy);
            return result;
        }
        var reference = ByPath(referenceFacts); var input = ByPath(inputFacts);
        var rows = new JsonArray();
        foreach (string path in reference.Keys.Union(input.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var r = reference.GetValueOrDefault(path); var i = input.GetValueOrDefault(path);
            string rc = Contents(r), ic = Contents(i);
            string status = r is null ? "missingInReference" : i is null ? "missingInInput"
                : r["unavailable"] is not null || i["unavailable"] is not null ? "unavailable"
                : rc == ic ? "descriptionsEqual" : "contentDescriptionsDiffer";
            rows.Add(new JsonObject
            {
                ["path"] = Str(i ?? r, "path"),
                ["name"] = Str(i ?? r, "name"),
                ["status"] = status,
                ["referenceContents"] = r is null ? null : rc,
                ["inputContents"] = i is null ? null : ic,
                ["referenceCreationDate"] = Str(r, "creationDate"),
                ["inputCreationDate"] = Str(i, "creationDate"),
                ["creationDateDiffers"] = r is not null && i is not null ? Str(r, "creationDate") != Str(i, "creationDate") : null,
                ["referenceContentsDetail"] = r?["contents"]?.DeepClone(),
                ["inputContentsDetail"] = i?["contents"]?.DeepClone(),
            });
        }
        return rows;
    }

    private static JsonObject Counts(JsonArray rows, string field)
    {
        var result = new JsonObject();
        foreach (var group in rows.OfType<JsonObject>().GroupBy(r => Str(r, field) ?? "unknown").OrderBy(g => g.Key, StringComparer.Ordinal)) result[group.Key] = group.Count();
        return result;
    }

    /// <summary>Per input: the native statuses (left = reference, right = input), type, dependency and master-copy counts.</summary>
    public static JsonObject Summary(JsonArray compareRows, JsonArray typeRows, JsonArray findings, JsonArray masterRows)
    {
        int Native(string status) => compareRows.OfType<JsonObject>().Count(r => Str(r, "status") == status);
        var outdated = findings.OfType<JsonObject>().Where(r => Str(r, "status") == "outdated").ToArray();
        return new JsonObject
        {
            ["equal"] = Native("ObjectsIdentical"),
            ["differing"] = Native("ObjectsDifferent"),
            ["leftMissing"] = Native("LeftMissing"),
            ["rightMissing"] = Native("RightMissing"),
            ["containersIdentical"] = Native("ContainerContentsIdentical"),
            ["containersDifferent"] = Native("ContainerContentsDifferent"),
            ["outdated"] = outdated.Length,
            ["outdatedTypeVersions"] = outdated.Select(r => Str(r, "versionGuid")).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            ["types"] = Counts(typeRows, "versionStatus"),
            ["dependencies"] = Counts(findings, "status"),
            ["masterCopies"] = Counts(masterRows, "status"),
        };
    }

    // ---- Per-input entries ---------------------------------------------------------------------------------------------------

    private static readonly string[] CopiedFields = ["alreadyOpen", "opened", "openedFrom", "copiedFiles", "closed", "closeFailure", "readOnly", "projectName", "projectVersion", "libraryName",
        "libraryVersion", "modifiedInMemoryBefore", "modifiedInMemoryAfter", "sourceSha256", "workingCopyDeleted", "workingCopy", "saved", "compiled", "upgraded"];

    public static void Compared(JsonObject entry, JsonObject worker, JsonObject referenceFacts, Request request)
    {
        entry["status"] = "compared";
        foreach (string field in CopiedFields) if (worker[field] is JsonNode value) entry[field] = value.DeepClone();
        var compare = worker["compare"] as JsonObject ?? throw new BridgeException("InvalidResponse", "The worker answered a sweep input without its comparison.");
        var facts = worker["facts"] as JsonObject ?? throw new BridgeException("InvalidResponse", "The worker answered a sweep input without library metadata.");
        var compareRows = CompareRows(compare["items"] as JsonArray ?? []);
        var typeRows = TypeRows(referenceFacts, facts);
        var findings = request.IncludeOutdatedDependencies ? DependencyFindings(referenceFacts, facts) : [];
        var masterRows = request.IncludeMasterCopyDescriptions ? MasterCopyRows(referenceFacts, facts) : [];
        entry["truncated"] = new JsonObject
        {
            ["compareRows"] = compare["truncated"]?.GetValue<bool>() == true,
            ["inputMetadata"] = facts["truncated"]?.GetValue<bool>() == true,
            ["referenceMetadata"] = referenceFacts["truncated"]?.GetValue<bool>() == true,
        };
        entry["summary"] = Summary(compareRows, typeRows, findings, masterRows);
        entry["counts"] = new JsonObject { ["compareRows"] = compareRows.Count, ["typeRows"] = typeRows.Count, ["dependencyFindings"] = findings.Count, ["masterCopyRows"] = masterRows.Count };
        entry["compareRows"] = compareRows; entry["typeRows"] = typeRows; entry["dependencyFindings"] = findings; entry["masterCopyRows"] = masterRows;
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
        entry["error"] = new JsonObject { ["code"] = reason, ["message"] = reason == "TimeBudgetExhausted" ? "maxSeconds elapsed before this input was started; it was not opened." : "The sweep stopped before this input (" + reason + "); it was not opened." };
        entry["opened"] = false;
    }

    // ---- Report --------------------------------------------------------------------------------------------------------------

    public static JsonObject Report(string reportId, DateTimeOffset started, DateTimeOffset finished, JsonObject reference, Request request, JsonObject resolution, JsonArray entries, string? stopped)
    {
        var all = entries.OfType<JsonObject>().ToArray();
        int Status(string status) => all.Count(e => Str(e, "status") == status);
        var reasons = new JsonArray();
        if (stopped is not null) reasons.Add("stopped: " + stopped);
        if (Status("notRun") > 0) reasons.Add(Status("notRun") + " input(s) not run");
        if (Status("outcomeUnknown") > 0) reasons.Add(Status("outcomeUnknown") + " input(s) with unknown outcome");
        if (all.Any(e => e["truncated"] is JsonObject t && t.Any(p => p.Value?.GetValue<bool>() == true))) reasons.Add("rows truncated by rowBudget in at least one input");
        var leftOpen = all.Where(e => e["opened"]?.GetValue<bool>() == true && e["closed"]?.GetValue<bool>() != true).Select(e => (JsonNode)Str(e, "path")!).ToArray();
        if (leftOpen.Length > 0) reasons.Add(leftOpen.Length + " input(s) opened but not confirmed closed");
        var referenceFacts = reference["facts"] as JsonObject ?? [];
        var totals = new JsonObject();
        foreach (string key in new[] { "equal", "differing", "leftMissing", "rightMissing", "outdated" })
            totals[key] = all.Sum(e => e["summary"]?[key]?.GetValue<int>() ?? 0);
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["kind"] = "libraryCompareSweep",
            ["reportId"] = reportId,
            ["startedUtc"] = started.UtcDateTime.ToString("O"),
            ["finishedUtc"] = finished.UtcDateTime.ToString("O"),
            ["elapsedSeconds"] = Math.Round((finished - started).TotalSeconds, 1),
            ["reference"] = (reference["reference"] as JsonObject)?.DeepClone() is JsonObject identity ? With(identity, new JsonObject
            {
                ["types"] = Objects(referenceFacts, "types").Count(),
                ["masterCopies"] = Objects(referenceFacts, "masterCopies").Count(),
                ["metadataTruncated"] = referenceFacts["truncated"]?.GetValue<bool>() == true,
            }) : null,
            ["direction"] = new JsonObject
            {
                ["left"] = "reference",
                ["right"] = "input",
                ["leftMissing"] = "only in the input",
                ["rightMissing"] = "only in the reference",
                ["typeStatus"] = "referenceNewer/inputNewer compare the default versions; equal means the same default version GUID.",
            },
            ["options"] = new JsonObject
            {
                ["includeOutdatedDependencies"] = request.IncludeOutdatedDependencies,
                ["includeMasterCopyDescriptions"] = request.IncludeMasterCopyDescriptions,
                ["report"] = request.ReportFormat,
                ["maxInputs"] = request.MaxInputs,
                ["rowBudget"] = request.RowBudget,
                ["maxSeconds"] = request.MaxSeconds,
            },
            ["resolution"] = resolution.DeepClone(),
            ["complete"] = reasons.Count == 0,
            ["incompleteReasons"] = reasons,
            ["stoppedReason"] = stopped,
            ["aggregate"] = new JsonObject
            {
                ["inputs"] = all.Length,
                ["compared"] = Status("compared"),
                ["failed"] = Status("failed"),
                ["notRun"] = Status("notRun"),
                ["outcomeUnknown"] = Status("outcomeUnknown"),
                ["failedInputs"] = new JsonArray([.. all.Where(e => Str(e, "status") is "failed" or "outcomeUnknown").Select(e => (JsonNode)new JsonObject
                    { ["index"] = e["index"]?.GetValue<int>(), ["path"] = Str(e, "path"), ["code"] = Str(e["error"], "code") })]),
                ["notRunInputs"] = new JsonArray([.. all.Where(e => Str(e, "status") == "notRun").Select(e => (JsonNode)e["index"]!.GetValue<int>())]),
                ["totals"] = totals,
            },
            ["readOnly"] = new JsonObject
            {
                ["saved"] = false,
                ["compiled"] = false,
                ["upgraded"] = false,
                ["inputsLeftOpen"] = new JsonArray(leftOpen),
                ["sourcesChanged"] = new JsonArray([.. all.Where(e => e["sourceState"]?["unchanged"] is JsonValue v && v.GetValue<bool>() == false).Select(e => (JsonNode)Str(e, "path")!)]),
            },
            ["scope"] = "Native TIA library comparison (CompareToLibrary, as library_compare) of the reference against each input's library, plus metadata rows: type pairs by GUID with default versions, the required versions of every input type version against both defaults, and master-copy content descriptions. No content or code is diffed; no runtime compatibility is inferred. The original inputs are never opened: projects are compared from an owned working copy of their saved folder (opened as the primary project, since V21 refuses the comparison in a secondary project), libraries from an owned read-only working copy or retrieval; each copy is closed without saving and deleted. A project already open in the Portal is read in place. Nothing is saved, compiled or upgraded.",
            ["inputs"] = new JsonArray([.. all.Select(e => (JsonNode)e.DeepClone())]),
        };
    }

    private static JsonObject With(JsonObject target, JsonObject extra) { foreach (var (key, value) in extra.ToArray()) target[key] = value?.DeepClone(); return target; }

    /// <summary>The direct tool result: the report without its row arrays, the retained artifacts and how to page the rows.</summary>
    public static JsonObject Bounded(JsonObject report, JsonObject artifacts)
    {
        var result = (JsonObject)report.DeepClone();
        foreach (var entry in (result["inputs"] as JsonArray ?? []).OfType<JsonObject>())
            foreach (string section in RowSections) entry.Remove(section);
        result["artifacts"] = artifacts.DeepClone();
        result["paging"] = new JsonObject
        {
            ["tool"] = "library_compare_sweep",
            ["request"] = new JsonObject { ["reportId"] = report["reportId"]?.DeepClone(), ["section"] = "typeRows", ["inputIndex"] = 0, ["rowOffset"] = 0, ["maxRows"] = DefaultPageRows },
            ["sections"] = new JsonArray([.. RowSections.Prepend("inputs").Select(s => (JsonNode)s)]),
            ["note"] = "Rows are not in this result. Page them from the retained report (exact, never re-opened), or read the artifacts with artifact_read.",
        };
        return result;
    }

    // ---- Retained artifacts --------------------------------------------------------------------------------------------------

    private static readonly string[] CsvColumns = ["inputIndex", "inputPath", "inputKind", "inputStatus", "section", "path", "name", "typeGuid", "referenceVersion", "inputVersion",
        "status", "versionsDiffer", "dependency", "requiredVersion", "referenceDefault", "inputDefault", "referenceContents", "inputContents", "errorCode", "errorMessage"];

    /// <summary>One CSV row per native comparison row, type pair, dependency finding, master copy and failed input; RFC 4180
    /// quoting, and a leading apostrophe for a value a spreadsheet would read as a formula.</summary>
    public static string Csv(JsonObject report)
    {
        var text = new StringBuilder();
        void Line(IEnumerable<string?> values) { text.Append(string.Join(",", values.Select(Field))); text.Append("\r\n"); }
        Line(CsvColumns);
        foreach (var entry in Objects(report, "inputs"))
        {
            string?[] head = [entry["index"]?.ToString(), Str(entry, "path"), Str(entry, "kind"), Str(entry, "status")];
            if (Str(entry, "status") != "compared")
            {
                Line([.. head, "failure", null, null, null, null, null, Str(entry, "status"), null, null, null, null, null, null, null, Str(entry["error"], "code"), Str(entry["error"], "message")]);
                continue;
            }
            foreach (var row in Objects(entry, "compareRows"))
                Line([.. head, "compare", Str(row, "path"), Str(row, "right") ?? Str(row, "left"), null, Str(row, "left"), Str(row, "right"), Str(row, "status"),
                    Str(row, "status") is "ObjectsIdentical" or "ContainerContentsIdentical" ? "false" : "true", null, null, null, null, null, null, null, null]);
            foreach (var row in Objects(entry, "typeRows"))
                Line([.. head, "type", Str(row, "typePath"), Str(row, "typeName"), Str(row, "typeGuid"), Str(row, "referenceDefaultVersion"), Str(row, "inputDefaultVersion"),
                    Str(row, "versionStatus"), row["versionsDiffer"]?.ToString().ToLowerInvariant(), null, null, null, null, null, null, null, null]);
            foreach (var row in Objects(entry, "dependencyFindings"))
                Line([.. head, "dependency", Str(row, "typePath"), Str(row, "typeName"), Str(row, "typeGuid"), null, Str(row, "version"), Str(row, "status"), null,
                    Str(row, "dependency"), Str(row, "requiredVersion"), Str(row, "referenceDefault"), Str(row, "inputDefault"), null, null, null, null]);
            foreach (var row in Objects(entry, "masterCopyRows"))
                Line([.. head, "masterCopy", Str(row, "path"), Str(row, "name"), null, null, null, Str(row, "status"), null, null, null, null, null,
                    Str(row, "referenceContents"), Str(row, "inputContents"), null, null]);
        }
        return text.ToString();
    }

    private static string Field(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    private static JsonObject WriteFile(string directory, string name, byte[] bytes, string mediaType)
    {
        string path = Path.Combine(directory, name), temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, true);
        return new JsonObject { ["path"] = path, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)), ["bytes"] = bytes.LongLength, ["mediaType"] = mediaType };
    }

    /// <summary>Writes report.json (always), report.csv (report=csv) and manifest.json under artifacts/library-sweeps/&lt;reportId&gt;.</summary>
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
        if (!ReportIdPattern().IsMatch(reportId)) throw new BridgeException("InvalidRequest", "reportId must be the reportId a library_compare_sweep run returned.");
        var store = new ArtifactStore(artifactsRoot);
        string directory = Path.Combine(Path.GetFullPath(artifactsRoot), ArtifactFolder, reportId);
        if (!File.Exists(Path.Combine(directory, "manifest.json"))) throw new BridgeException("ReportNotFound", "No retained library_compare_sweep report has this reportId on this Host.");
        string manifestPath = store.ResolveChecked(Path.Combine(directory, "manifest.json"));
        var manifest = JsonNode.Parse(File.ReadAllBytes(manifestPath))?["artifacts"]?["json"] as JsonObject ?? throw new BridgeException("ArtifactChanged", "The report manifest is unreadable.");
        string path = store.ResolveChecked(Path.Combine(directory, "report.json"));
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.LongLength != manifest["bytes"]?.GetValue<long>() || Convert.ToHexStringLower(SHA256.HashData(bytes)) != Str(manifest, "sha256"))
            throw new BridgeException("ArtifactChanged", "The retained report no longer matches the digest and size recorded when it was written.");
        return JsonNode.Parse(bytes)!.AsObject();
    }

    /// <summary>One page of the retained report: the input summaries, or one row section of one input.</summary>
    public static JsonObject Page(JsonObject report, PageRequest page)
    {
        var inputs = report["inputs"] as JsonArray ?? [];
        JsonArray source; JsonObject? entry = null;
        if (page.Section == "inputs")
        {
            source = new JsonArray([.. inputs.OfType<JsonObject>().Select(e =>
            {
                var copy = (JsonObject)e.DeepClone(); foreach (string section in RowSections) copy.Remove(section); return (JsonNode)copy;
            })]);
        }
        else
        {
            entry = inputs.OfType<JsonObject>().FirstOrDefault(e => e["index"]?.GetValue<int>() == page.InputIndex)
                ?? throw new BridgeException("InvalidRequest", $"The report has no input with inputIndex {page.InputIndex}.");
            source = entry[page.Section] as JsonArray ?? [];
        }
        var rows = new JsonArray([.. source.Skip(page.RowOffset).Take(page.MaxRows).Select(r => r?.DeepClone())]);
        int next = page.RowOffset + rows.Count;
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["reportId"] = page.ReportId,
            ["section"] = page.Section,
            ["inputIndex"] = page.InputIndex,
            ["inputPath"] = Str(entry, "path"),
            ["inputStatus"] = Str(entry, "status"),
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
