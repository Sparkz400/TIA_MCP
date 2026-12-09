using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TiaMcp.Core;

/// <summary>One registry key below HKLM\SOFTWARE\Siemens\Automation\Openness, as read: its view, its path relative to that
/// root (for example <c>21.0\PublicAPI\21.0.0.0\net48</c>) and the string values the reader keeps.</summary>
public sealed record OpennessRegistryKey(string View, string Path, IReadOnlyDictionary<string, string> Values);

/// <summary>One assembly file of an API directory: metadata only, read without loading it.</summary>
public sealed record OpennessAssemblyFile(string FileName, string? AssemblyName, string? AssemblyVersion, string? FileVersion, string? PublicKeyToken, string? Error);

/// <summary>What a directory holds: whether it exists, whether it could be listed, and its Siemens.Engineering*.dll files.</summary>
public sealed record OpennessDirectoryFacts(string Path, bool Exists, string? ListError, IReadOnlyList<OpennessAssemblyFile> Files);

public sealed record OpennessRegisteredAssembly(string Name, string Path);

/// <summary>One Openness API registration found in the registry (one PublicAPI key that names a Siemens.Engineering assembly).</summary>
public sealed record OpennessApiRegistration(string TiaVersion, string? PortalVersion, string ApiVersion, string? Framework, string? EngineeringVersion,
    string? AssemblyVersion, string? PublicKeyToken, string KeyPath, string RegistryFamily, string SentinelPath, IReadOnlyList<OpennessRegisteredAssembly> Assemblies,
    IReadOnlyList<string> RegistryViews);

public sealed record OpennessDirectoryEvaluation(string Family, string? Sentinel, bool SentinelPresent, string? SentinelAssemblyVersion, string? SentinelFileVersion,
    bool CompileComplete, IReadOnlyList<string> CompileReferences, IReadOnlyList<string> MissingCompileReferences, IReadOnlyList<string> MissingRuntimeReferences);

public sealed record OpennessInstallationRow(string TiaVersion, string? PortalVersion, string ApiVersion, string? Framework, string? EngineeringVersion,
    string RegistryKey, IReadOnlyList<string> RegistryViews, string RegistryFamily, string ApiDirectory, bool DirectoryExists, string? DirectoryError,
    string Family, string? Sentinel, bool SentinelPresent, string? SentinelAssemblyVersion, string? SentinelFileVersion, bool CompileComplete,
    IReadOnlyList<string> CompileReferences, IReadOnlyList<string> MissingCompileReferences, IReadOnlyList<OpennessRegisteredAssembly> RegisteredAssemblies,
    IReadOnlyList<OpennessAssemblyFile> Assemblies)
{
    /// <summary>An older API version installed with a newer Portal (for example API 19.0.0.0 under TIA 20.0): it connects to that Portal.</summary>
    public bool CompatibilityApi => OpennessInstallations.Major(ApiVersion) != OpennessInstallations.Major(TiaVersion);
}

public sealed record OpennessApiCandidate(int Major, string ApiDirectory, string Family, string Source, string? TiaVersion, bool Exists, bool CompileComplete);

public sealed record OpennessProcessFacts(int ProcessId, string? ExecutablePath, string? FileVersion, string? ProductVersion, bool? HasMainWindow, string? Error);

public sealed record OpennessProcessRow(int ProcessId, string? ExecutablePath, string? FileVersion, string? ProductVersion, int? Major, string Mode,
    string? InstallationRoot, string? PublicApiDirectory, bool? PublicApiDirectoryExists, IReadOnlyList<string> MatchingInstallations, bool MatchesDiscoveredApi, string? Error);

public sealed record OpennessHostConfiguration(int TiaVersion, string ApiDirectory, string ApiDirectorySource, bool Exists, string Family, string ExpectedFamily,
    string? Sentinel, string? SentinelAssemblyVersion, IReadOnlyList<OpennessAssemblyFile> Assemblies, IReadOnlyList<string> MissingRuntimeReferences,
    bool CompileComplete, IReadOnlyList<string> MatchingInstallations, string? WorkerPath, bool? WorkerExists, bool Valid, string? ReasonCode, string Reason)
{
    /// <summary>Discovered directories that hold the family and major version this --tia-version needs (for --api-dir).</summary>
    public IReadOnlyList<string> SuggestedApiDirectories { get; init; } = [];
}

public sealed record OpennessInstallationsReport(string SchemaVersion, IReadOnlyList<OpennessInstallationRow> Installations, IReadOnlyList<OpennessApiCandidate> ApiDirectoryCandidates,
    IReadOnlyList<OpennessProcessRow> Processes, OpennessHostConfiguration HostConfiguration, IReadOnlyList<string> Warnings, OpennessInstallationsScope Scope);

public sealed record OpennessInstallationsScope(IReadOnlyList<string> RegistryViewsRead, bool SiemensAssembliesLoaded, bool TiaStartedOrAttached, string Note);

/// <summary>#363: read-only discovery of the Openness installations on this machine and validation of the Host's own
/// --tia-version/--api-dir. Reads registry values below HKLM\SOFTWARE\Siemens\Automation\Openness\&lt;version&gt;\PublicAPI
/// (both registry views), file metadata of Siemens.Engineering*.dll (AssemblyName.GetAssemblyName and FileVersionInfo, which
/// never load or execute the assembly) and the process list. Never loads a Siemens assembly, starts or attaches to TIA, or
/// writes anything. The parsing, classification and validation below are pure so fixtures can test them.</summary>
public static partial class OpennessInstallations
{
    public const string SchemaVersion = "openness-installations.v1";
    public const string RootPath = @"SOFTWARE\Siemens\Automation\Openness";
    public const string PortalProcessName = "Siemens.Automation.Portal";
    public const string Modular = "modular", Monolith = "monolith", Unknown = "unknown";
    public const string ModularSentinel = "Siemens.Engineering.Base.dll", MonolithSentinel = "Siemens.Engineering.dll";

    // The worker projects' compile references (src/TiaMcp.Openness.V21 and .V19 csproj): what "complete enough to compile against" means here.
    public static readonly IReadOnlyList<string> ModularCompileReferences =
    [
        "Siemens.Engineering.Base.dll", "Siemens.Engineering.Safety.dll", "Siemens.Engineering.SafetyValidation.dll", "Siemens.Engineering.Startdrive.dll",
        "Siemens.Engineering.Step7.dll", "Siemens.Engineering.WinCC.dll", "Siemens.Engineering.WinCC.Extension.dll", "Siemens.Engineering.WinCCUnified.dll",
    ];
    public static readonly IReadOnlyList<string> MonolithCompileReferences = ["Siemens.Engineering.dll"];
    // What a worker cannot run without; the product assemblies (Safety, Startdrive, WinCC*) are optional at run time.
    public static readonly IReadOnlyList<string> ModularRuntimeReferences = ["Siemens.Engineering.Base.dll", "Siemens.Engineering.Step7.dll"];
    public static readonly IReadOnlyList<string> MonolithRuntimeReferences = ["Siemens.Engineering.dll"];

    // Values kept from a version key or below it; nothing else under the Openness root (AllowList, Whitelist entries) is read.
    private static readonly string[] KeptValues = ["PortalVersion", "EngineeringVersion", "AssemblyVersion", "PublicKeyToken"];
    internal static bool KeepValue(string name) =>
        KeptValues.Contains(name, StringComparer.OrdinalIgnoreCase) || name.Equals("Siemens.Engineering", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Siemens.Engineering.", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\d+(\.\d+){0,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionName();

    /// <summary>A key name that is a version (21.0, 21.0.0.0), as TIA versions and API versions are; AllowList and Whitelist are not.</summary>
    public static bool IsVersionName(string? name) => name is not null && VersionName().IsMatch(name);

    private static Version SortVersion(string? text) => text is not null && Version.TryParse(text.Count(c => c == '.') == 0 ? text + ".0" : text, out var v) ? v : new Version(0, 0);

    /// <summary>The family a registry value names: Siemens.Engineering.Base is the modular API (V21 and later), Siemens.Engineering the
    /// monolithic one (V20 and earlier). Decided by the value present, never by the number of parts in the key name.</summary>
    public static string RegistryFamily(IReadOnlyDictionary<string, string> values) =>
        values.Keys.Any(k => k.Equals("Siemens.Engineering.Base", StringComparison.OrdinalIgnoreCase)) ? Modular
        : values.Keys.Any(k => k.Equals("Siemens.Engineering", StringComparison.OrdinalIgnoreCase)) ? Monolith : Unknown;

    /// <summary>The family of a directory from its file names: Siemens.Engineering.Base.dll means modular, else Siemens.Engineering.dll
    /// monolith, else unknown.</summary>
    public static string ClassifyFamily(IEnumerable<string> fileNames)
    {
        var names = fileNames.Select(System.IO.Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names.Contains(ModularSentinel) ? Modular : names.Contains(MonolithSentinel) ? Monolith : Unknown;
    }

    /// <summary>Openness API registrations in a registry snapshot. A registration is a key <c>&lt;tia&gt;\PublicAPI\&lt;api&gt;</c> (the
    /// monolithic layout, V15..V20) or <c>&lt;tia&gt;\PublicAPI\&lt;api&gt;\&lt;framework&gt;</c> (the modular layout, V21: net48) whose
    /// values name Siemens.Engineering or Siemens.Engineering.Base. The same registration in both registry views is one row.</summary>
    public static IReadOnlyList<OpennessApiRegistration> ParseRegistry(IEnumerable<OpennessRegistryKey> keys, List<string>? warnings = null)
    {
        var all = keys.ToList();
        var byPath = all.GroupBy(k => (k.View, k.Path.Trim('\\')), x => x, new ViewPathComparer()).ToDictionary(g => g.Key, g => g.First(), new ViewPathComparer());
        var rows = new Dictionary<string, (OpennessApiRegistration Row, SortedSet<string> Views)>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in all)
        {
            var parts = key.Path.Trim('\\').Split('\\');
            if (parts.Length is not (3 or 4) || !IsVersionName(parts[0]) || !parts[1].Equals("PublicAPI", StringComparison.OrdinalIgnoreCase) || !IsVersionName(parts[2])) continue;
            string family = RegistryFamily(key.Values);
            if (family == Unknown) continue;
            string valueName = family == Modular ? "Siemens.Engineering.Base" : "Siemens.Engineering";
            string sentinel = key.Values.First(v => v.Key.Equals(valueName, StringComparison.OrdinalIgnoreCase)).Value;
            if (string.IsNullOrWhiteSpace(sentinel))
            {
                warnings?.Add($"Registry key {key.View}:{RootPath}\\{key.Path} has an empty {valueName} value and was skipped.");
                continue;
            }
            string? Value(IReadOnlyDictionary<string, string>? values, string name) =>
                values?.FirstOrDefault(v => v.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } text ? text : null;
            byPath.TryGetValue((key.View, parts[0]), out var versionKey);
            byPath.TryGetValue((key.View, string.Join('\\', parts.Take(3))), out var apiKey);
            var assemblies = key.Values.Where(v => v.Key.Equals("Siemens.Engineering", StringComparison.OrdinalIgnoreCase) || v.Key.StartsWith("Siemens.Engineering.", StringComparison.OrdinalIgnoreCase))
                .Where(v => !string.IsNullOrWhiteSpace(v.Value)).OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => new OpennessRegisteredAssembly(v.Key, v.Value)).ToList();
            var row = new OpennessApiRegistration(parts[0], Value(versionKey?.Values, "PortalVersion"), parts[2], parts.Length == 4 ? parts[3] : null,
                Value(key.Values, "EngineeringVersion") ?? Value(apiKey?.Values, "EngineeringVersion"), Value(key.Values, "AssemblyVersion"), Value(key.Values, "PublicKeyToken"),
                @"HKEY_LOCAL_MACHINE\" + RootPath + @"\" + key.Path.Trim('\\'), family, sentinel, assemblies, []);
            string identity = string.Join("|", row.TiaVersion, row.ApiVersion, row.Framework, row.SentinelPath);
            if (rows.TryGetValue(identity, out var existing)) { existing.Views.Add(key.View); continue; }
            rows[identity] = (row, new SortedSet<string>([key.View], StringComparer.Ordinal));
        }
        return rows.Values.Select(r => r.Row with { RegistryViews = r.Views.ToList() })
            .OrderBy(r => SortVersion(r.TiaVersion)).ThenBy(r => SortVersion(r.ApiVersion)).ThenBy(r => r.SentinelPath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private sealed class ViewPathComparer : IEqualityComparer<(string View, string Path)>
    {
        public bool Equals((string View, string Path) x, (string View, string Path) y) =>
            string.Equals(x.View, y.View, StringComparison.Ordinal) && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string View, string Path) obj) => HashCode.Combine(obj.View, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path));
    }

    /// <summary>Family, sentinel assembly identity and completeness of one directory.</summary>
    public static OpennessDirectoryEvaluation EvaluateDirectory(OpennessDirectoryFacts facts)
    {
        string family = facts.Exists ? ClassifyFamily(facts.Files.Select(f => f.FileName)) : Unknown;
        var names = facts.Files.Select(f => f.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? sentinel = family == Modular ? ModularSentinel : family == Monolith ? MonolithSentinel : null;
        var sentinelFile = sentinel is null ? null : facts.Files.FirstOrDefault(f => f.FileName.Equals(sentinel, StringComparison.OrdinalIgnoreCase));
        var compile = family == Monolith ? MonolithCompileReferences : ModularCompileReferences;
        var runtime = family == Monolith ? MonolithRuntimeReferences : ModularRuntimeReferences;
        var missingCompile = compile.Where(name => !names.Contains(name)).ToList();
        var missingRuntime = runtime.Where(name => !names.Contains(name)).ToList();
        return new(family, sentinel, sentinelFile is not null, sentinelFile?.AssemblyVersion, sentinelFile?.FileVersion,
            family != Unknown && missingCompile.Count == 0, family == Unknown ? [] : compile, family == Unknown ? [] : missingCompile, family == Unknown ? [] : missingRuntime);
    }

    /// <summary>The API directory a worker uses when the Host passes no --api-dir, exactly as the workers resolve it: the Registry64
    /// value of their one version key, else the setup default.</summary>
    public static (string Directory, string Source) WorkerDefaultApiDirectory(int tiaVersion, IEnumerable<OpennessRegistryKey> keys)
    {
        var (path, value, fallback) = tiaVersion == 19
            ? (@"19.0\PublicAPI\19.0.0.0", "Siemens.Engineering", @"C:\Program Files\Siemens\Automation\Portal V19\PublicAPI\V19")
            : (@"21.0\PublicAPI\21.0.0.0\net48", "Siemens.Engineering.Base", @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48");
        var key = keys.FirstOrDefault(k => k.View == "Registry64" && k.Path.Trim('\\').Equals(path, StringComparison.OrdinalIgnoreCase));
        string? registered = key?.Values.FirstOrDefault(v => v.Key.Equals(value, StringComparison.OrdinalIgnoreCase)).Value;
        return string.IsNullOrWhiteSpace(registered) ? (fallback, "default") : (System.IO.Path.GetDirectoryName(registered)!, "registry");
    }

    /// <summary>Whether the Host's configured --tia-version/--api-dir can work, with one precise reason. The V21 worker needs the
    /// modular API whose Siemens.Engineering.Base assembly has major version 21 next to Siemens.Engineering.Step7.dll; the V19
    /// worker needs the monolithic Siemens.Engineering.dll of major version 19.</summary>
    public static OpennessHostConfiguration EvaluateHostConfiguration(int tiaVersion, string apiDirectory, string source, OpennessDirectoryFacts facts,
        IReadOnlyList<OpennessInstallationRow> installations, string? workerPath = null, bool? workerExists = null)
    {
        var evaluation = EvaluateDirectory(facts);
        string expected = tiaVersion >= 21 ? Modular : Monolith;
        string expectedSentinel = expected == Modular ? ModularSentinel : MonolithSentinel;
        string option = source == "explicit" ? "--api-dir " : source == "registry" ? "the registered API directory " : "the default API directory ";
        var matching = installations.Where(i => SamePath(i.ApiDirectory, facts.Path)).Select(i => i.TiaVersion + "/" + i.ApiVersion + (i.Framework is null ? "" : "/" + i.Framework)).Distinct().ToList();
        (string? Code, string Reason) verdict;
        if (!facts.Exists)
            verdict = ("ApiDirectoryMissing", $"{option}{facts.Path} does not exist.");
        else if (facts.ListError is not null)
            verdict = ("ApiDirectoryUnreadable", $"{option}{facts.Path} could not be listed: {facts.ListError}");
        else if (evaluation.Family == Unknown)
            verdict = ("SentinelMissing", $"{option}{facts.Path} holds neither {ModularSentinel} nor {MonolithSentinel}; --tia-version {tiaVersion} needs {expectedSentinel}.");
        else if (evaluation.Family != expected)
            verdict = ("FamilyMismatch", $"--tia-version {tiaVersion} needs the {expected} Openness API ({expectedSentinel}); {option}{facts.Path} holds the {evaluation.Family} API ({evaluation.Sentinel}).");
        else if (evaluation.SentinelAssemblyVersion is null)
            verdict = ("AssemblyUnreadable", $"The assembly identity of {evaluation.Sentinel} in {facts.Path} could not be read" +
                (facts.Files.FirstOrDefault(f => f.FileName.Equals(evaluation.Sentinel, StringComparison.OrdinalIgnoreCase))?.Error is { } error ? ": " + error : "."));
        else if (!Version.TryParse(evaluation.SentinelAssemblyVersion, out var version) || version.Major != tiaVersion)
            verdict = ("AssemblyVersionMismatch", $"--tia-version {tiaVersion} needs {evaluation.Sentinel} version {tiaVersion}.x; {facts.Path} holds version {evaluation.SentinelAssemblyVersion}.");
        else if (evaluation.MissingRuntimeReferences.Count > 0)
            verdict = ("ApiDirectoryIncomplete", $"{facts.Path} lacks {string.Join(", ", evaluation.MissingRuntimeReferences)}, which the V{tiaVersion} worker cannot run without.");
        else
            verdict = (null, $"{facts.Path} holds the {expected} Openness API version {evaluation.SentinelAssemblyVersion} that --tia-version {tiaVersion} needs" +
                (evaluation.CompileComplete ? "." : $"; optional product assemblies are absent ({string.Join(", ", evaluation.MissingCompileReferences)}), so their features are unavailable and the worker cannot be compiled against this directory."));
        return new(tiaVersion, facts.Path, source, facts.Exists, evaluation.Family, expected, evaluation.Sentinel, evaluation.SentinelAssemblyVersion, facts.Files,
            evaluation.Family == Unknown ? [] : evaluation.MissingRuntimeReferences, evaluation.CompileComplete, matching, workerPath, workerExists, verdict.Code is null, verdict.Code, verdict.Reason);
    }

    /// <summary>Installation rows: each registration with the facts of the directory its sentinel value names.</summary>
    public static IReadOnlyList<OpennessInstallationRow> Installations(IReadOnlyList<OpennessApiRegistration> registrations, Func<string, OpennessDirectoryFacts> probe, List<string> warnings)
    {
        var rows = new List<OpennessInstallationRow>();
        foreach (var registration in registrations)
        {
            string directory = System.IO.Path.GetDirectoryName(registration.SentinelPath) ?? registration.SentinelPath;
            var facts = probe(directory);
            var evaluation = EvaluateDirectory(facts);
            if (!facts.Exists) warnings.Add($"Openness {registration.TiaVersion} API {registration.ApiVersion} is registered at {directory}, which does not exist.");
            else if (evaluation.Family != Unknown && evaluation.Family != registration.RegistryFamily)
                warnings.Add($"Openness {registration.TiaVersion} API {registration.ApiVersion} is registered as {registration.RegistryFamily} but {directory} holds the {evaluation.Family} API.");
            else if (!evaluation.SentinelPresent)
                warnings.Add($"Openness {registration.TiaVersion} API {registration.ApiVersion}: {registration.SentinelPath} is registered but missing.");
            rows.Add(new(registration.TiaVersion, registration.PortalVersion, registration.ApiVersion, registration.Framework, registration.EngineeringVersion,
                registration.KeyPath, registration.RegistryViews, registration.RegistryFamily, directory, facts.Exists, facts.ListError, evaluation.Family, evaluation.Sentinel,
                evaluation.SentinelPresent, evaluation.SentinelAssemblyVersion, evaluation.SentinelFileVersion, evaluation.CompileComplete, evaluation.CompileReferences,
                evaluation.MissingCompileReferences, registration.Assemblies, facts.Files));
        }
        return rows;
    }

    /// <summary>API directories a caller can pass to --api-dir, per major version of their sentinel assembly; the workers' setup
    /// defaults are listed too when they exist and no registration names them.</summary>
    public static IReadOnlyList<OpennessApiCandidate> Candidates(IReadOnlyList<OpennessInstallationRow> installations, IEnumerable<OpennessDirectoryFacts> defaults)
    {
        var result = new List<OpennessApiCandidate>();
        foreach (var row in installations)
            result.Add(new(Major(row.SentinelAssemblyVersion) ?? Major(row.ApiVersion) ?? 0, row.ApiDirectory, row.Family, "registry", row.TiaVersion, row.DirectoryExists, row.CompileComplete));
        foreach (var facts in defaults)
        {
            if (!facts.Exists || result.Any(c => SamePath(c.ApiDirectory, facts.Path))) continue;
            var evaluation = EvaluateDirectory(facts);
            result.Add(new(Major(evaluation.SentinelAssemblyVersion) ?? 0, facts.Path, evaluation.Family, "default", null, true, evaluation.CompileComplete));
        }
        return result.GroupBy(c => (c.Major, Path: c.ApiDirectory.ToUpperInvariant())).Select(g => g.First())
            .OrderBy(c => c.Major).ThenBy(c => c.ApiDirectory, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A running Portal: its installation root (the folder above Bin), its PublicAPI folder and the registered installations
    /// whose API directory lies below that root.</summary>
    public static OpennessProcessRow EvaluateProcess(OpennessProcessFacts facts, IReadOnlyList<OpennessInstallationRow> installations, Func<string, bool> directoryExists)
    {
        string? root = null, publicApi = null;
        bool? publicApiExists = null;
        if (facts.ExecutablePath is { } exe && System.IO.Path.GetDirectoryName(exe) is { } bin && System.IO.Path.GetFileName(bin).Equals("Bin", StringComparison.OrdinalIgnoreCase))
        {
            root = System.IO.Path.GetDirectoryName(bin);
            if (root is not null) { publicApi = System.IO.Path.Combine(root, "PublicAPI"); publicApiExists = directoryExists(publicApi); }
        }
        var matching = root is null ? [] : installations.Where(i => IsBelow(i.ApiDirectory, root))
            .Select(i => i.TiaVersion + "/" + i.ApiVersion + (i.Framework is null ? "" : "/" + i.Framework)).Distinct().ToList();
        int? major = PortalMajor(facts.FileVersion) ?? PortalMajor(facts.ProductVersion);
        string mode = facts.HasMainWindow == true ? "withUserInterface" : "unknown";
        return new(facts.ProcessId, facts.ExecutablePath, facts.FileVersion, facts.ProductVersion, major, mode, root, publicApi, publicApiExists, matching, matching.Count > 0, facts.Error);
    }

    /// <summary>The TIA major of a Portal executable version: its file version encodes the version times 100 (2100.0.121.1 is V21).</summary>
    public static int? PortalMajor(string? version) => Major(version) is { } major && major >= 100 ? major / 100 : Major(version);

    public static int? Major(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var text = version.Trim().TrimStart('V', 'v');
        int end = 0;
        while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
        return end > 0 && int.TryParse(text[..end], NumberStyles.None, CultureInfo.InvariantCulture, out int major) ? major : null;
    }

    public static bool SamePath(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsBelow(string path, string root)
    {
        string p = Normalize(path), r = Normalize(root);
        return p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path)
    {
        try { return System.IO.Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or SecurityException) { return path.TrimEnd('\\', '/'); }
    }

    /// <summary>The whole report from a registry snapshot and injected probes; <see cref="Report(int, string?, string?)"/> supplies the real ones.</summary>
    public static OpennessInstallationsReport Compose(int tiaVersion, string? explicitApiDirectory, string? workerPath, IReadOnlyList<OpennessRegistryKey> keys,
        IReadOnlyList<string> viewsRead, IEnumerable<string> readWarnings, Func<string, OpennessDirectoryFacts> probe, IReadOnlyList<OpennessProcessFacts> processes,
        Func<string, bool> directoryExists, Func<string, bool> fileExists)
    {
        var warnings = new List<string>(readWarnings);
        var registrations = ParseRegistry(keys, warnings);
        var installations = Installations(registrations, probe, warnings);
        if (registrations.Count == 0) warnings.Add("No Openness API registration was found below HKLM\\" + RootPath + ".");
        foreach (var row in installations.Where(i => i.RegistryViews.Count == 1 && viewsRead.Count > 1))
            warnings.Add($"Openness {row.TiaVersion} API {row.ApiVersion} is registered only in {row.RegistryViews[0]}.");
        var (defaultDirectory, defaultSource) = WorkerDefaultApiDirectory(tiaVersion, keys);
        string directory = explicitApiDirectory ?? defaultDirectory;
        string source = explicitApiDirectory is null ? defaultSource : "explicit";
        var host = EvaluateHostConfiguration(tiaVersion, directory, source, probe(directory), installations, workerPath, workerPath is null ? null : fileExists(workerPath));
        if (host.Valid && host.MatchingInstallations.Count == 0)
            warnings.Add($"The configured API directory {directory} is valid but no Openness registration names it.");
        var defaults = new[] { WorkerDefaultApiDirectory(21, keys).Directory, WorkerDefaultApiDirectory(19, keys).Directory }.Select(probe);
        var candidates = Candidates(installations, defaults);
        host = host with
        {
            // An older API installed with a newer Portal (V17..V19 under TIA 20.0) connects to that newer Portal; it is not suggested.
            SuggestedApiDirectories = candidates.Where(c => c.Exists && c.Major == tiaVersion && c.Family == host.ExpectedFamily && (c.TiaVersion is null || Major(c.TiaVersion) == tiaVersion))
                .Select(c => c.ApiDirectory).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
        if (!host.Valid && host.SuggestedApiDirectories.Count > 0)
            host = host with { Reason = host.Reason + " A discovered directory that fits: " + string.Join("; ", host.SuggestedApiDirectories) + " (pass it with --api-dir)." };
        var processRows = processes.Select(p => EvaluateProcess(p, installations, directoryExists)).OrderBy(p => p.ProcessId).ToList();
        foreach (var process in processRows.Where(p => p.ExecutablePath is not null && !p.MatchesDiscoveredApi))
            warnings.Add($"TIA Portal process {process.ProcessId} ({process.ExecutablePath}) has no registered Openness API below its installation folder.");
        return new(SchemaVersion, installations, candidates, processRows, host, warnings,
            new(viewsRead, false, false, "Registry values below HKLM\\" + RootPath + "\\<version>\\PublicAPI, file metadata of Siemens.Engineering*.dll and the process list; " +
                "no Siemens assembly loaded, no TIA process started or attached, nothing written. Licences, products and project versions are not checked."));
    }

    /// <summary>The report for this machine. Windows only; elsewhere every source is empty and the configuration invalid.</summary>
    public static OpennessInstallationsReport Report(int tiaVersion, string? explicitApiDirectory, string? workerPath)
    {
        var readWarnings = new List<string>();
        var keys = new List<OpennessRegistryKey>();
        var views = new List<string>();
        var processes = new List<OpennessProcessFacts>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try { keys.AddRange(ReadRegistry(view)); views.Add(ViewName(view)); }
                catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
                { readWarnings.Add($"Registry view {ViewName(view)} could not be read: {e.GetType().Name}."); }
            }
            processes.AddRange(ReadProcesses());
        }
        else readWarnings.Add("Openness installations are discovered on Windows only.");
        return Compose(tiaVersion, explicitApiDirectory, workerPath, keys, views, readWarnings, ProbeDirectory, processes, SafeDirectoryExists, SafeFileExists);
    }

    /// <summary>Only the Host configuration verdict (no process list): what host_build_identity reports.</summary>
    public static OpennessHostConfiguration Configuration(int tiaVersion, string? explicitApiDirectory, string? workerPath)
    {
        var keys = new List<OpennessRegistryKey>();
        if (OperatingSystem.IsWindows())
        {
            try { keys.AddRange(ReadRegistry(RegistryView.Registry64)); }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
        }
        var installations = Installations(ParseRegistry(keys), ProbeDirectory, []);
        var (defaultDirectory, defaultSource) = WorkerDefaultApiDirectory(tiaVersion, keys);
        string directory = explicitApiDirectory ?? defaultDirectory;
        return EvaluateHostConfiguration(tiaVersion, directory, explicitApiDirectory is null ? defaultSource : "explicit", ProbeDirectory(directory), installations,
            workerPath, workerPath is null ? null : SafeFileExists(workerPath));
    }

    private static string ViewName(RegistryView view) => view == RegistryView.Registry64 ? "Registry64" : "Registry32";

    private static bool SafeDirectoryExists(string path) { try { return Directory.Exists(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; } }
    private static bool SafeFileExists(string path) { try { return File.Exists(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; } }

    /// <summary>The version keys and their PublicAPI subtree (two levels) of one view; only the kept value names are read.</summary>
    [SupportedOSPlatform("windows")]
    internal static List<OpennessRegistryKey> ReadRegistry(RegistryView view)
    {
        var result = new List<OpennessRegistryKey>();
        string name = ViewName(view);
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using var root = machine.OpenSubKey(RootPath, writable: false);
        if (root is null) return result;
        foreach (string version in root.GetSubKeyNames().Where(IsVersionName).Order(StringComparer.Ordinal))
        {
            using var versionKey = root.OpenSubKey(version, writable: false);
            if (versionKey is null) continue;
            result.Add(new(name, version, Values(versionKey)));
            using var publicApi = versionKey.OpenSubKey("PublicAPI", writable: false);
            if (publicApi is null) continue;
            foreach (string api in publicApi.GetSubKeyNames().Where(IsVersionName).Order(StringComparer.Ordinal))
            {
                using var apiKey = publicApi.OpenSubKey(api, writable: false);
                if (apiKey is null) continue;
                string apiPath = version + @"\PublicAPI\" + api;
                result.Add(new(name, apiPath, Values(apiKey)));
                foreach (string framework in apiKey.GetSubKeyNames().Order(StringComparer.Ordinal))
                {
                    using var frameworkKey = apiKey.OpenSubKey(framework, writable: false);
                    if (frameworkKey is not null) result.Add(new(name, apiPath + @"\" + framework, Values(frameworkKey)));
                }
            }
        }
        return result;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyDictionary<string, string> Values(RegistryKey key)
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string value in key.GetValueNames().Where(KeepValue))
            if (key.GetValueKind(value) == RegistryValueKind.String && key.GetValue(value, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string text)
                values[value] = text;
        return values;
    }

    /// <summary>The Siemens.Engineering*.dll files of a directory with their assembly identity (manifest metadata) and file version.</summary>
    public static OpennessDirectoryFacts ProbeDirectory(string path)
    {
        string full;
        try { full = System.IO.Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or SecurityException) { return new(path, false, e.Message, []); }
        if (!SafeDirectoryExists(full)) return new(full, false, null, []);
        string[] files;
        try { files = Directory.GetFiles(full, "Siemens.Engineering*.dll", SearchOption.TopDirectoryOnly); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(full, true, e.GetType().Name, []); }
        var rows = new List<OpennessAssemblyFile>();
        foreach (string file in files.Order(StringComparer.OrdinalIgnoreCase))
        {
            string? fileVersion = null, assemblyName = null, assemblyVersion = null, token = null, error = null;
            try { fileVersion = FileVersionInfo.GetVersionInfo(file).FileVersion; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FileNotFoundException) { error = e.GetType().Name; }
            try
            {
                // Reads the manifest only; the assembly is neither loaded into the Host nor executed.
                var name = System.Reflection.AssemblyName.GetAssemblyName(file);
                assemblyName = name.Name; assemblyVersion = name.Version?.ToString();
                token = name.GetPublicKeyToken() is { Length: > 0 } bytes ? Convert.ToHexString(bytes).ToLowerInvariant() : null;
            }
            catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or FileLoadException or SecurityException or ArgumentException)
            { error = e.GetType().Name; }
            rows.Add(new(System.IO.Path.GetFileName(file), assemblyName, assemblyVersion, fileVersion, token, error));
        }
        return new(full, true, null, rows);
    }

    /// <summary>Running Portal processes: PID, executable, file version and whether a main window exists. Reading the main module of
    /// another user's or an elevated process can fail; the row then carries the error.</summary>
    public static IReadOnlyList<OpennessProcessFacts> ReadProcesses()
    {
        var rows = new List<OpennessProcessFacts>();
        Process[] processes;
        try { processes = Process.GetProcessesByName(PortalProcessName); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return rows; }
        foreach (var process in processes)
        {
            using (process)
            {
                string? path = null, fileVersion = null, productVersion = null, error = null;
                bool? window = null;
                try
                {
                    var module = process.MainModule;
                    path = module?.FileName;
                    fileVersion = module?.FileVersionInfo.FileVersion;
                    productVersion = module?.FileVersionInfo.ProductVersion;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { error = "Main module unreadable: " + e.GetType().Name; }
                try { window = process.MainWindowHandle != IntPtr.Zero; }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { window = null; }
                rows.Add(new(process.Id, path, fileVersion, productVersion, window, error));
            }
        }
        return rows;
    }
}
