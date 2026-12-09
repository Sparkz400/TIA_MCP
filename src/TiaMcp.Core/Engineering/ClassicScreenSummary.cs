using System.Text.Json.Nodes;

namespace TiaMcp.Core.Engineering;

/// <summary>The default (summary) view of an hmi_classic_screen_edit result and of a Classic screen capture. The worker's own
/// Classic receipt only drops XML and artifact maps: it still repeats the whole compiler listing twice, every preservation
/// manifest and the target identity on every nested object (77 KB for a three-screen apply on 8 December 2026). This keeps the
/// decision facts: state and stages, compile counts with errors and the finding delta, each screen's operation and readback state,
/// save flags, the HMI content hashes, failure and recovery, and artifact paths; the target identity appears once. The worker's
/// receipt stays available as detail=standard, the complete view as change_status(detail=full), and everything in journalPath.</summary>
public static class ClassicScreenSummary
{
    public const string Kind = "hmi_classic_screen_edit";
    public const string Profile = "classic-screen-decision-v1";
    public const string CaptureProfile = "classic-screen-capture-v1";
    public const int MaxScreens = 64;
    public const int MaxCapturePaths = 1000;

    private static readonly string[] Outcome =
    [
        "failure", "primaryFailure", "recoveryFailure", "recoveryDirectory", "recoveryArchive", "recoveryArchiveSha256", "previousStateArchive", "afterFingerprint",
    ];

    /// <summary>A Classic screen change view this summary can reduce: the worker's receipt (in session or the journal envelope of
    /// change_status) or its full view, but not a summary the Host already made.</summary>
    public static bool Applies(JsonObject view) =>
        view["summaryProfile"] is null && view["changeId"] is not null && KindOf(view) == Kind
        && (view["responseDetail"] is null || Text(view["responseDetail"]) == "summary");

    /// <summary>The worker's own Classic receipt, which it marks responseDetail=summary.</summary>
    public static bool IsWorkerReceipt(JsonObject view) => Applies(view) && Text(view["responseDetail"]) == "summary";

    public static JsonObject Build(JsonObject view)
    {
        var journal = view["journal"] as JsonObject;
        JsonNode? Field(string name) => view[name] ?? journal?[name];
        var preview = Field("preview") as JsonObject;
        var evidence = Field("hmiEvidence") as JsonObject ?? preview?["hmiEvidence"] as JsonObject;
        var stages = Field("stages") as JsonArray;
        var result = new JsonObject
        {
            ["changeId"] = Field("changeId")?.DeepClone(),
            ["kind"] = Kind,
            ["state"] = Field("state")?.DeepClone(),
            ["previewHash"] = Field("previewHash")?.DeepClone(),
            ["stages"] = ChangeResultCompaction.Bound(stages?.DeepClone()),
        };
        var target = Target(evidence, preview);
        if (target is not null) result["target"] = target;
        if (Screens(evidence) is { } screens) result["screens"] = screens;
        if (Field("compile") is JsonObject compile) result["compile"] = Compile(compile, Text(target?["hmiPath"]));
        if (Hmi(evidence) is { } hmi) result["hmi"] = hmi;
        if (preview?["warnings"] is JsonArray { Count: > 0 } warnings) result["warnings"] = ChangeResultCompaction.Bound(warnings.DeepClone());
        result["projectSave"] = ProjectSave(view["projectSave"] as JsonObject, preview, stages);
        foreach (string name in Outcome)
            if (Field(name) is JsonValue value) result[name] = ChangeResultCompaction.Bound(value.DeepClone());
        if (Field("recoveredProject") is JsonObject recovered) result["recoveredProject"] = ChangeResultCompaction.Bound(recovered.DeepClone());
        // journalPath and progressPath stay top-level, where every other change summary has them.
        foreach (string name in new[] { "journalPath", "progressPath" })
            if (view[name] is JsonValue path) result[name] = path.DeepClone();
        if (Readbacks(Field("readbacks") as JsonArray) is { } readbacks) result["readbacks"] = readbacks;
        result["automaticRetryAllowed"] = false;
        if (view["recoveredFromDisk"] is JsonValue fromDisk) result["recoveredFromDisk"] = fromDisk.DeepClone();
        if (view["note"] is JsonValue note) result["note"] = note.DeepClone();
        result["responseDetail"] = "summary";
        result["summaryProfile"] = Profile;
        result["fullEvidence"] = "detail=standard returns the worker's Classic receipt (preview, compiler listing, HMI evidence); change_status(detail=full) the complete view. journalPath keeps everything.";
        return result;
    }

    /// <summary>The worker's Classic receipt at detail=standard (and full, for change_prepare/change_apply): unchanged but labeled.</summary>
    public static JsonObject Receipt(JsonObject view)
    {
        var result = view.DeepClone().AsObject();
        result["responseDetail"] = "standard";
        result["fullEvidence"] = "The worker's Classic receipt: native XML and preservation artifact maps are left out. change_status(detail=full) returns the complete view; journalPath keeps everything.";
        return result;
    }

    // One HMI identity for the whole change: every screen target repeats the same project, device and HMI.
    private static JsonObject? Target(JsonObject? evidence, JsonObject? preview)
    {
        var identity = evidence?["target"] as JsonObject ?? preview?["payload"]?["target"] as JsonObject
            ?? (evidence?["screens"] as JsonArray)?.OfType<JsonObject>().Select(s => s["target"] as JsonObject).FirstOrDefault(t => t is not null);
        if (identity is null) return null;
        var target = new JsonObject();
        foreach (string name in new[] { "projectPath", "devicePath", "hmiPath", "family" })
            if (identity[name] is JsonValue value) target[name] = value.DeepClone();
        return target;
    }

    // Each screen once: its path below the HMI, operation and native type from the proposed effect, readback state and preflight counts.
    private static JsonArray? Screens(JsonObject? evidence)
    {
        if (evidence is null) return null;
        var rows = (evidence["screens"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        var effects = ((evidence["proposedEffect"] as JsonObject)?["screens"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        if (rows.Length == 0 && effects.Length == 0) return null;
        string? hmiPath = Text((evidence["target"] as JsonObject)?["hmiPath"]) ?? rows.Select(r => Text(r["target"]?["hmiPath"])).FirstOrDefault(p => p is not null);
        var paths = rows.Select(r => Text(r["target"]?["objectPath"])).Concat(effects.Select(e => Text(e["objectPath"])))
            .Where(p => p is not null).Distinct(StringComparer.Ordinal).ToArray();
        var screens = new JsonArray();
        foreach (string path in paths.Take(MaxScreens).Cast<string>())
        {
            var row = rows.FirstOrDefault(r => Text(r["target"]?["objectPath"]) == path);
            var effect = effects.FirstOrDefault(e => Text(e["objectPath"]) == path);
            var screen = new JsonObject
            {
                ["name"] = row?["target"]?["name"]?.DeepClone() ?? JsonValue.Create(path[(path.LastIndexOf('/') + 1)..]),
                ["path"] = hmiPath is not null && path.StartsWith(hmiPath + "/", StringComparison.Ordinal) ? path[hmiPath.Length..] : path,
            };
            if (effect is not null)
                foreach (string name in new[] { "operation", "nativeType", "declaredDelta" })
                    if (effect[name] is JsonValue value) screen[name] = ChangeResultCompaction.Bound(value.DeepClone());
            if (row?["state"] is JsonValue state) screen["state"] = state.DeepClone();
            if (row?["preflight"] is JsonObject preflight)
            {
                if (preflight["itemCount"] is JsonValue items) screen["itemCount"] = items.DeepClone();
                if (preflight["tagReferenceCount"] is JsonValue tags) screen["tagReferenceCount"] = tags.DeepClone();
                if (preflight["warnings"] is JsonArray { Count: > 0 } warnings) screen["warnings"] = ChangeResultCompaction.Bound(warnings.DeepClone());
            }
            screens.Add(screen);
        }
        if (paths.Length > MaxScreens) screens.Add(new JsonObject { ["truncated"] = true, ["totalItems"] = paths.Length });
        return screens;
    }

    // The shared compile summary: counts, the warnings-coverage mark (G-012), per target its counts, cut-listing total and up to
    // 20 errors, the baseline and the finding delta; the message listings are left out. A target row that names the HMI of
    // summary.target drops that path rather than repeat it.
    private static JsonObject Compile(JsonObject compile, string? hmiPath)
    {
        var result = ChangeResultCompaction.CompileSummary(compile);
        foreach (var row in (result["targets"] as JsonArray)?.OfType<JsonObject>() ?? [])
            if (hmiPath is not null && Text(row["target"]) == hmiPath) row.Remove("target");
        return result;
    }

    // Content hashes before and after the change, and what the preservation proved; manifests stay in the journal.
    private static JsonObject? Hmi(JsonObject? evidence)
    {
        if (evidence is null) return null;
        var hmi = new JsonObject();
        if (evidence["baseline"] is JsonObject baseline)
        {
            hmi["contentHashBefore"] = baseline["contentHash"]?.DeepClone();
            if (baseline["complete"] is JsonValue complete) hmi["baselineComplete"] = complete.DeepClone();
        }
        if ((evidence["after-save"] ?? evidence["after"]) is JsonObject after)
        {
            hmi["contentHash"] = after["contentHash"]?.DeepClone();
            if (after["complete"] is JsonValue complete) hmi["afterComplete"] = complete.DeepClone();
        }
        foreach (string name in new[] { "preservationVerified", "wholeHmiPreservationVerified", "preservationScope", "admissionContentProof", "afterSaveCapture", "runtimeVerified" })
            if (evidence[name] is JsonValue value) hmi[name] = value.DeepClone();
        if (evidence["gate"] is JsonObject gate && gate["available"] is JsonValue available)
        {
            hmi["gateAvailable"] = available.DeepClone();
            if (Text(gate["reasonCode"]) is string code) hmi["gateReasonCode"] = code;
        }
        return hmi.Count == 0 ? null : hmi;
    }

    // The view's own save flags; a journal read from disk has none, so they come from its stages as the worker derives them.
    private static JsonObject ProjectSave(JsonObject? save, JsonObject? preview, JsonArray? stages)
    {
        bool Has(string stage) => stages?.Any(s => Text(s) == stage) == true;
        return new JsonObject
        {
            ["isModifiedAtPrepare"] = (save?["isModifiedAtPrepare"] ?? preview?["isModified"])?.DeepClone(),
            ["savedBeforeApply"] = save?["savedBeforeApply"]?.DeepClone() ?? JsonValue.Create(Has("prechange_project_saved")),
            ["savedAfterApply"] = save?["savedAfterApply"]?.DeepClone() ?? JsonValue.Create(Has("changed_project_saved") || Has("scoped_restore_saved")),
            ["unsavedEditsNotByThisTool"] = save?["unsavedEditsNotByThisTool"]?.DeepClone(),
        };
    }

    private static JsonArray? Readbacks(JsonArray? readbacks) =>
        readbacks is { Count: > 0 }
            ? new JsonArray(readbacks.OfType<JsonObject>().Take(ChangeResultCompaction.MaxArray).Select(r => (JsonNode)new JsonObject
            {
                ["role"] = r["role"]?.DeepClone(),
                ["path"] = (r["artifact"]?["path"] ?? r["path"])?.DeepClone(),
            }).ToArray())
            : null;

    /// <summary>A Classic screen capture without its per-screen artifact map: hash, receipt artifact, identity once, counts and each
    /// regular screen's path below the HMI (what hmi_classic_screen_compose takes as screenPath, after hmiPath). The capture receipt
    /// (capture.path) keeps every artifact with path and hash; detail=full returns them inline.</summary>
    public static JsonNode? Capture(JsonNode? node)
    {
        if (node is not JsonObject view || view["responseDetail"] is not null || view["capture"] is not JsonObject || view["contentHash"] is null) return node;
        var result = new JsonObject();
        foreach (var (name, value) in view)
            if (value is JsonValue) result[name] = value.DeepClone();
        result["capture"] = view["capture"]!.DeepClone();
        if (view["identity"] is JsonObject identity) result["identity"] = identity.DeepClone();
        string? hmiPath = Text(view["identity"]?["hmiPath"]);
        if (Paths(view["screens"] as JsonObject, hmiPath) is { } screens) result["screens"] = screens;
        if (Paths(view["templates"] as JsonObject, hmiPath) is { } templates) result["templates"] = templates;
        if (view["areaPreparation"] is JsonObject area) result["areaPreparation"] = ChangeResultCompaction.Bound(area.DeepClone());
        result["responseDetail"] = "summary";
        result["summaryProfile"] = CaptureProfile;
        result["fullEvidence"] = "capture.path holds every artifact with its path and SHA-256; detail=full returns the artifact maps inline. screenPath for hmi_classic_screen_compose is identity.hmiPath + screens.paths[i].";
        return result;
    }

    private static JsonObject? Paths(JsonObject? map, string? hmiPath)
    {
        if (map is null) return null;
        var keys = map.Select(entry => entry.Key).ToArray();
        return new JsonObject
        {
            ["count"] = keys.Length,
            ["paths"] = new JsonArray(keys.Take(MaxCapturePaths).Select(k => (JsonNode)(hmiPath is not null && k.StartsWith(hmiPath + "/", StringComparison.Ordinal) ? k[hmiPath.Length..] : k)).ToArray()),
            ["truncated"] = keys.Length > MaxCapturePaths,
        };
    }

    private static string? KindOf(JsonObject view) => Text(view["preview"]?["kind"]) ?? Text(view["journal"]?["kind"]) ?? Text(view["kind"]);

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
