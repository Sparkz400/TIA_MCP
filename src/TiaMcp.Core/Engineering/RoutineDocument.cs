using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcp.Core.Engineering;

/// <summary>One step of a routine: one existing change kind, prepared and applied through change_prepare/change_apply.</summary>
public sealed record RoutineStep(int Index, string Id, string Kind, JsonObject Payload, string? PlcPath, string? ScopePath, bool Compile,
    bool? ContinueOnFailure, string? Note);

/// <summary>A refused routine document; every problem is named with its JSON location.</summary>
public sealed class RoutineInvalidException(IReadOnlyList<string> problems)
    : BridgeException("InvalidRoutine", "The routine is invalid: " + string.Join("; ", problems.Take(20)) + (problems.Count > 20 ? "; ..." : ""))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>
/// A validated routine (contracts/routine.v1.schema.json): an ordered list of existing change kinds run in one session, with a
/// per-step failure policy and one final save. Validation is strict like the schema (no unknown members) and adds what a schema
/// cannot express: each kind must exist in the change-kind catalog, step ids are unique, no credential material, and absolute file
/// paths only below the Host's artifact directory. Payload content stays the worker's responsibility at change_prepare.
/// </summary>
public sealed record RoutineDocument(string Name, string? Description, string? ProjectName, string? PlcPath, string Save, bool ContinueOnFailure,
    IReadOnlyList<RoutineStep> Steps, string Sha256, long Bytes)
{
    public const int SchemaVersion = 1;
    public const int MaxBytes = 4 * 1024 * 1024;
    public const int MaxSteps = 200;
    public const int MaxNoteLength = 1024;
    public const string SaveOnce = "once", SaveNever = "never";

    private static readonly Regex IdPattern = new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex NamePattern = new("\\A[A-Za-z0-9][A-Za-z0-9 _.()-]{0,127}\\z", RegexOptions.CultureInvariant);
    // Member names that carry secrets. A routine refers to stored credentials only through their reference objects.
    private static readonly Regex SecretName = new("password|passwd|passphrase|secret|token|privatekey|apikey", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    // Absolute Windows file paths (drive or UNC). Project object paths such as hardwarePath "/PLC_1/..." are not file paths.
    private static readonly Regex FilePath = new("\\A(?:[A-Za-z]:[\\\\/]|\\\\\\\\|//)", RegexOptions.CultureInvariant);
    // Names that look like steps but are not change kinds: read tools and the final save.
    private static readonly Dictionary<string, string> NotChangeKinds = new(StringComparer.Ordinal)
    {
        ["project_save"] = "the final save is the routine's save policy (save: \"once\"), not a step",
        ["drive_observe"] = "drive_observe is a read tool; each change step's preview already records the values it replaces",
    };
    private static readonly string[] RoutineMembers = ["schemaVersion", "name", "description", "project", "save", "continueOnFailure", "steps"];
    private static readonly string[] ProjectMembers = ["projectName", "plcPath"];
    private static readonly string[] StepMembers = ["id", "kind", "payload", "plcPath", "scopePath", "compile", "continueOnFailure", "note"];

    /// <summary>Parses and validates routine bytes (UTF-8 JSON). changeKinds is the key set of contracts/change-kinds.v1.json;
    /// artifactsDirectory is the only root absolute file paths in payloads may point below (null refuses every absolute path).</summary>
    public static RoutineDocument Parse(byte[] utf8, IReadOnlySet<string> changeKinds, string? artifactsDirectory)
    {
        if (utf8.Length > MaxBytes) throw new RoutineInvalidException([$"the routine is {utf8.Length} bytes; at most {MaxBytes} bytes (4 MiB) are accepted"]);
        if (utf8.Length == 0) throw new RoutineInvalidException(["the routine is empty"]);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(utf8); }
        catch (DecoderFallbackException) { throw new RoutineInvalidException(["the routine is not valid UTF-8"]); }
        JsonNode? root;
        try
        {
            // Duplicate members are refused, like every other strict contract read of this Host.
            using (JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64, AllowDuplicateProperties = false })) { }
            root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        { throw new RoutineInvalidException(["the routine is not valid JSON: " + error.Message]); }
        if (root is not JsonObject document) throw new RoutineInvalidException(["the routine must be a JSON object"]);
        var problems = new List<string>();
        Unknown(document, RoutineMembers, "$", problems);
        if (document["schemaVersion"] is not JsonValue version || version.GetValueKind() != JsonValueKind.Number || !version.TryGetValue(out int number) || number != SchemaVersion)
            problems.Add("$.schemaVersion must be 1");
        string? name = Text(document, "name", "$", problems, required: true);
        if (name is not null && !NamePattern.IsMatch(name)) problems.Add("$.name must be 1..128 letters, digits, spaces or _.()- and start with a letter or digit");
        string? description = Text(document, "description", "$", problems, required: false);
        if (description is { Length: > MaxNoteLength }) problems.Add($"$.description is longer than {MaxNoteLength} characters");
        string? projectName = null, plcPath = null;
        if (document["project"] is { } projectNode)
        {
            if (projectNode is not JsonObject project) problems.Add("$.project must be an object");
            else
            {
                Unknown(project, ProjectMembers, "$.project", problems);
                projectName = Text(project, "projectName", "$.project", problems, required: false);
                plcPath = Text(project, "plcPath", "$.project", problems, required: false);
            }
        }
        string save = SaveOnce;
        if (document["save"] is { } saveNode)
        {
            save = saveNode is JsonValue saveValue && saveValue.TryGetValue(out string? saveText) ? saveText : "";
            if (save is not (SaveOnce or SaveNever)) problems.Add("$.save must be \"once\" or \"never\"");
        }
        bool continueDefault = Flag(document, "continueOnFailure", "$", problems) ?? false;
        var steps = new List<RoutineStep>();
        if (document["steps"] is not JsonArray list) problems.Add("$.steps must be an array of 1.." + MaxSteps + " steps");
        else if (list.Count is 0 or > MaxSteps) problems.Add($"$.steps has {list.Count} steps; 1..{MaxSteps} are accepted");
        else
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < list.Count; index++)
            {
                string at = "$.steps[" + index + "]";
                if (list[index] is not JsonObject step) { problems.Add(at + " must be an object"); continue; }
                Unknown(step, StepMembers, at, problems);
                string? id = Text(step, "id", at, problems, required: true);
                if (id is not null && !IdPattern.IsMatch(id)) problems.Add(at + ".id must be 1..64 letters, digits or _.- and start with a letter or digit");
                else if (id is not null && !ids.Add(id)) problems.Add(at + ".id \"" + id + "\" is not unique (ids compare without case)");
                string? kind = Text(step, "kind", at, problems, required: true);
                if (kind is not null && !changeKinds.Contains(kind))
                    problems.Add(at + ".kind \"" + kind + "\" is not a change kind of contracts/change-kinds.v1.json" +
                        (NotChangeKinds.TryGetValue(kind, out var why) ? " (" + why + ")" : "; routines run change kinds only, never commands or read tools"));
                JsonObject? payload = step["payload"] as JsonObject;
                if (payload is null) problems.Add(at + ".payload must be an object");
                else Inspect(payload, at + ".payload", artifactsDirectory, problems);
                string? stepPlc = Text(step, "plcPath", at, problems, required: false);
                string? scope = Text(step, "scopePath", at, problems, required: false);
                bool compile = Flag(step, "compile", at, problems) ?? true;
                bool? continueOnFailure = Flag(step, "continueOnFailure", at, problems);
                string? note = Text(step, "note", at, problems, required: false);
                if (note is { Length: > MaxNoteLength }) problems.Add($"{at}.note is longer than {MaxNoteLength} characters");
                if (id is not null && kind is not null && payload is not null)
                    steps.Add(new RoutineStep(index, id, kind, (JsonObject)payload.DeepClone(), stepPlc, scope, compile, continueOnFailure, note));
            }
        }
        if (problems.Count > 0) throw new RoutineInvalidException(problems);
        return new RoutineDocument(name!, description, projectName, plcPath, save, continueDefault, steps, Convert.ToHexStringLower(SHA256.HashData(utf8)), utf8.Length);
    }

    /// <summary>The change kinds of contracts/change-kinds.v1.json.</summary>
    public static IReadOnlySet<string> KindsOf(string changeKindsJson) =>
        JsonNode.Parse(changeKindsJson)?["kinds"] is JsonObject kinds ? kinds.Select(k => k.Key).ToHashSet(StringComparer.Ordinal)
        : throw new InvalidOperationException("change-kinds.v1.json has no kinds object.");

    /// <summary>Whether a step continues the run after its own failure: its own value, else the run default.</summary>
    public bool Continues(RoutineStep step, bool? defaultOverride) => step.ContinueOnFailure ?? defaultOverride ?? ContinueOnFailure;

    private static void Unknown(JsonObject node, string[] allowed, string at, List<string> problems)
    {
        foreach (var (key, _) in node)
            if (!allowed.Contains(key, StringComparer.Ordinal)) problems.Add(at + "." + key + " is not a routine member" + (at == "$" || at.EndsWith(']') ? " (no command, shell or credential members exist)" : ""));
    }

    private static string? Text(JsonObject node, string name, string at, List<string> problems, bool required)
    {
        var value = node[name];
        if (value is null) { if (required || node.ContainsKey(name)) problems.Add(at + "." + name + " must be a non-empty string"); return null; }
        if (value is not JsonValue text || !text.TryGetValue(out string? result) || string.IsNullOrWhiteSpace(result) || result.Length > 4096)
        { problems.Add(at + "." + name + " must be a non-empty string of at most 4096 characters"); return null; }
        return result;
    }

    private static bool? Flag(JsonObject node, string name, string at, List<string> problems)
    {
        if (!node.ContainsKey(name)) return null;
        if (node[name] is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return value.GetValue<bool>();
        problems.Add(at + "." + name + " must be true or false");
        return null;
    }

    // No secrets and no file outside the artifact directory anywhere in a payload.
    private static void Inspect(JsonNode? node, string at, string? artifactsDirectory, List<string> problems)
    {
        switch (node)
        {
            case JsonObject item:
                foreach (var (key, value) in item)
                {
                    if (SecretName.IsMatch(key) && value is JsonValue)
                        problems.Add(at + "." + key + " looks like credential material; routines refer to stored credentials only through their reference objects");
                    Inspect(value, at + "." + key, artifactsDirectory, problems);
                }
                break;
            case JsonArray list:
                for (int index = 0; index < list.Count; index++) Inspect(list[index], at + "[" + index + "]", artifactsDirectory, problems);
                break;
            case JsonValue value when value.TryGetValue(out string? text) && FilePath.IsMatch(text):
                if (!UnderArtifacts(text, artifactsDirectory))
                    problems.Add(at + " names a file outside the Host's artifact directory; routines read files only from there (sourceRef/xmlRef uploads or artifacts)");
                break;
        }
    }

    private static bool UnderArtifacts(string path, string? artifactsDirectory)
    {
        if (artifactsDirectory is null) return false;
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(artifactsDirectory)) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
