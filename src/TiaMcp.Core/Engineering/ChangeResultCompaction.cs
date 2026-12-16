using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace TiaMcp.Core.Engineering;

/// <summary>Summary views of change_prepare/change_apply results. The worker's full view echoes the payload (whole sources and XML),
/// every compiler message and all readback evidence; the journal keeps all of it. The summary keeps what a client needs to decide
/// and continue: identity, hash, state, stages, failures, compile counts with introduced/resolved findings (for HMI kinds a bounded
/// finding delta by owner, the baseline counts, a cut listing's real total and a cached-answer flag), warnings and artifact paths.
/// Full detail stays available through includeDetails=true or change_status(includeDetails=true).</summary>
public static class ChangeResultCompaction
{
    private static readonly string[] FullPreviewKey = new[] { "preview (full)" };
    public const int MaxString = 1024;
    public const int MaxArray = 50;
    public const int MaxCompileErrors = 20;

    private static readonly string[] TopLevel =
    [
        "origin", "observedAtUtc", "processId", "changeId", "state", "previewHash", "journalPath", "progressPath", "progress", "stages",
        "failure", "primaryFailure", "recoveryFailure", "recoveryDirectory", "recoveryArchive", "recoveryArchiveSha256", "previousStateArchive", "checkpointArchive",
        "afterFingerprint", "automaticRetryAllowed", "recoveredFromDisk", "note", "projectSave",
        // Every safety change shows its signatures after the change and, for an F-block change, its review record and acceptance statement.
        "safetyAfter", "safetyReview", "safetyAcceptance",
    ];

    private static readonly string[] PreviewFields =
    [
        "changeId", "kind", "project", "isModified", "warnings", "effects", "language", "insertedNetworkId", "uidRenumbering",
        "targetScopePath", "targetGroupPath", "targetNamespace", "baseFingerprint", "checkpoint", "compileAndSave", "hardwareCrossCheck",
        // The safety signatures before the change, the F-block change, an F-I/O address change or status block, and the login route.
        "safetyBefore", "safetyEdit", "safetyLogin", "safetyAcceptance", "safetyAddressChange", "safetyFioStatusBlock", "safetyTagRename",
    ];

    /// <summary>A change view (or a change_status journal envelope) as a bounded summary. Results that are already summaries,
    /// and anything that is not a change view, are returned unchanged.</summary>
    public static JsonNode? Compact(JsonNode? node)
    {
        if (node is not JsonObject view) return node;
        // The worker's Classic screen receipt arrives marked as its own summary; the Host's decision summary replaces it.
        if (ClassicScreenSummary.Applies(view)) return ClassicScreenSummary.Build(view);
        if (view["responseDetail"] is not null) return node;
        if (view["changeId"] is null || (view["preview"] is null && view["compile"] is null && view["journal"] is null)) return node;
        var result = new JsonObject();
        foreach (string name in TopLevel)
            if (view[name] is { } value) result[name] = Bound(value.DeepClone());
        var preview = view["preview"] as JsonObject ?? view["journal"]?["preview"] as JsonObject;
        if (preview is not null)
        {
            var summary = new JsonObject();
            foreach (string name in PreviewFields)
                if (preview[name] is { } value) summary[name] = Bound(value.DeepClone());
            // A tag_set batch lists every edit: the worker bounds the item count, so only strings are bounded here.
            if (preview["items"] is JsonArray items) summary["items"] = new JsonArray(items.Select(item => BoundWithPatch(item)).ToArray());
            // A source_upsert patch: its unified diff is what the client reviews, so it stays inline up to MaxDiff.
            if (preview["sourcePatch"] is JsonObject patch) summary["sourcePatch"] = SourcePatch(patch);
            if (preview["payload"] is JsonObject payload)
            {
                summary["payload"] = Payload(payload);
                // One copy of each request part: preview.items[].payload echoes every item, and the reviewed diff a patch's edits.
                if (preview["items"] is JsonArray rows && rows.All(row => row?["payload"] is not null) && payload["items"] is JsonArray requested)
                    summary["payload"]!["items"] = Reference(requested, "preview.items[].payload", requested.Count);
                if (DiffInline(preview["sourcePatch"]) && payload["patch"] is JsonNode edits) summary["payload"]!["patch"] = Reference(edits, "preview.sourcePatch.diff");
            }
            if (preview["intent"] is JsonObject intent)
                summary["intent"] = new JsonObject { ["conflicts"] = Bound(intent["conflicts"]?.DeepClone()), ["previouslyConfirmed"] = Bound(intent["previouslyConfirmed"]?.DeepClone()) };
            if (preview["backups"] is JsonArray backups) summary["backups"] = Artifacts(backups);
            result["preview"] = summary;
        }
        var compile = view["compile"] as JsonObject ?? view["journal"]?["compile"] as JsonObject;
        if (compile is not null) result["compile"] = Compile(compile);
        var journal = view["journal"] as JsonObject;
        if (journal is not null)
            foreach (string name in new[] { "kind", "state", "previewHash", "stages", "failure", "primaryFailure", "recoveryFailure", "recoveryArchive" })
                if (journal[name] is { } value && result[name] is null) result[name] = Bound(value.DeepClone());
        if (view["readbacks"] is JsonArray readbacks && readbacks.Count > 0) result["readbackCount"] = readbacks.Count;
        if ((view["phaseTimings"] ?? journal?["phaseTimings"]) is JsonArray phases && phases.Count > 0) result["stageTimings"] = StageTimings(phases);
        result["omitted"] = new JsonArray(view.Select(p => p.Key).Where(k => result[k] is null && k is not ("preview" or "compile" or "journal" or "readbacks" or "phaseTimings"))
            .Concat(preview is null ? Array.Empty<string>() : FullPreviewKey).Select(k => (JsonNode)k).ToArray());
        result["responseDetail"] = "summary";
        result["fullEvidence"] = "The full preview, compiler messages and readback evidence are retained in journalPath. Pass includeDetails=true, or call change_status(includeDetails=true).";
        return result;
    }

    public static readonly string[] DetailLevels = ["summary", "standard", "full"];

    /// <summary>includeDetails=true is the full view; detail, when given, wins. Unknown levels are refused.</summary>
    public static string DetailLevel(string? detail, bool includeDetails) => detail switch
    {
        null => includeDetails ? "full" : "summary",
        "summary" or "standard" or "full" => detail,
        _ => throw new ArgumentException("detail must be summary, standard or full."),
    };

    /// <summary>A change view at the requested level: summary (Compact), standard (the full view whose HMI preservation
    /// artifact maps become a count and a hash, with the manifest file as the reference), or full (unchanged).</summary>
    public static JsonNode? AtLevel(JsonNode? node, string level) => level switch
    {
        "summary" => Compact(node),
        _ when node is JsonObject view && ClassicScreenSummary.IsWorkerReceipt(view) => ClassicScreenSummary.Receipt(view),
        "standard" => Standard(node),
        _ => node,
    };

    public static JsonNode? Standard(JsonNode? node)
    {
        if (node is not JsonObject view || view["responseDetail"] is not null) return node;
        var result = view.DeepClone().AsObject();
        int replaced = ReplaceArtifactMaps(result, insideHmiEvidence: false);
        result["responseDetail"] = "standard";
        if (replaced > 0)
            result["fullEvidence"] = "HMI preservation artifact maps are reduced to artifactCount and artifactsSha256; the manifests in the change directory and detail=full keep every artifact with its path and hash.";
        return result;
    }

    // Under hmiEvidence, every artifacts map ({objectPath: {path, bytes, sha256, ...}}) becomes its count and the SHA-256 of its JSON.
    private static int ReplaceArtifactMaps(JsonNode? node, bool insideHmiEvidence)
    {
        int replaced = 0;
        if (node is JsonObject item)
        {
            foreach (var (name, value) in item.ToArray())
            {
                if (insideHmiEvidence && name == "artifacts" && value is JsonObject map && map.Count > 0 && map.All(entry => entry.Value is JsonObject artifact && artifact["sha256"] is not null))
                {
                    item["artifacts"] = new JsonObject
                    {
                        ["artifactCount"] = map.Count,
                        ["artifactsSha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(map.ToJsonString()))),
                        ["omitted"] = true
                    };
                    replaced++;
                }
                else replaced += ReplaceArtifactMaps(value, insideHmiEvidence || name == "hmiEvidence");
            }
        }
        else if (node is JsonArray list) foreach (var value in list) replaced += ReplaceArtifactMaps(value, insideHmiEvidence);
        return replaced;
    }

    // Worker phase timings as {phase, state, elapsedMs}; start and finish timestamps stay in the full view and progress.json.
    internal static JsonArray StageTimings(JsonArray phases) => new(phases.OfType<JsonObject>().Take(MaxArray).Select(phase => (JsonNode)new JsonObject
    {
        ["phase"] = phase["phase"]?.DeepClone(),
        ["state"] = phase["state"]?.DeepClone(),
        ["elapsedMs"] = phase["elapsedMilliseconds"]?.DeepClone(),
    }).ToArray());

    // Requested source/XML and other long values become length and hash, so the client can match them to what it sent.
    private static JsonObject Payload(JsonObject payload)
    {
        var result = new JsonObject();
        foreach (var (name, value) in payload) result[name] = Bound(value?.DeepClone());
        return result;
    }

    private static JsonArray Artifacts(JsonArray backups) => new(backups.OfType<JsonObject>().Take(MaxArray).Select(b => (JsonNode)new JsonObject
    {
        ["role"] = b["role"]?.DeepClone(),
        ["blockName"] = b["blockName"]?.DeepClone(),
        ["blockPath"] = b["blockPath"]?.DeepClone(),
        ["path"] = b["artifact"]?["path"]?.DeepClone(),
        ["sha256"] = b["artifact"]?["sha256"]?.DeepClone(),
    }).ToArray());

    internal static JsonObject CompileSummary(JsonObject compile) => Compile(compile);

    private static JsonObject Compile(JsonObject compile)
    {
        var result = new JsonObject();
        foreach (var (name, value) in compile)
            if (value is JsonValue) result[name] = value.DeepClone();
        if (compile["targets"] is JsonArray targets)
            result["targets"] = new JsonArray(targets.OfType<JsonObject>().Take(MaxArray).Select(t =>
            {
                var row = new JsonObject();
                foreach (var (name, value) in t) if (value is JsonValue) row[name] = Bound(value.DeepClone());
                if (t["messages"] is JsonArray messages)
                {
                    var errors = messages.OfType<JsonObject>().Where(m => m["state"]?.GetValue<string>() == "Error" && !string.IsNullOrEmpty(m["description"]?.GetValue<string>())).ToArray();
                    row["errors"] = new JsonArray(errors.Take(MaxCompileErrors).Select(m => (JsonNode)new JsonObject { ["path"] = m["path"]?.DeepClone(), ["description"] = Bound(m["description"]?.DeepClone()) }).ToArray());
                    if (errors.Length > MaxCompileErrors) row["errorsTruncated"] = true;
                }
                // Findings per module (device compiles): location, hardware path, counts and parameter numbers, without the
                // message indexes, which point into the full listing of includeDetails.
                if (t["messageGroups"] is JsonArray groups && groups.Count > 0)
                {
                    row["messageGroups"] = new JsonArray(groups.OfType<JsonObject>().Take(MaxCompileErrors).Select(g => (JsonNode)new JsonObject
                    {
                        ["location"] = Bound(g["location"]?.DeepClone()),
                        ["hardwarePath"] = g["hardwarePath"]?.DeepClone(),
                        ["errorCount"] = g["errorCount"]?.DeepClone(),
                        ["warningCount"] = g["warningCount"]?.DeepClone(),
                        ["parameterNumbers"] = Bound(g["parameterNumbers"]?.DeepClone())
                    }).ToArray());
                    if (groups.Count > MaxCompileErrors) row["messageGroupsTruncated"] = true;
                }
                return (JsonNode)row;
            }).ToArray());
        if (compile["baselineComparison"] is JsonObject baseline)
        {
            var row = new JsonObject();
            foreach (var (name, value) in baseline)
                if (name != "existing") row[name] = Bound(value?.DeepClone());
            result["baselineComparison"] = row;
        }
        // Warnings a Classic screen edit revealed outside its screens by removing the last error; accepted, so always shown.
        if (compile["unmaskedWarnings"] is JsonArray unmasked) result["unmaskedWarnings"] = Bound(unmasked.DeepClone());
        // A Classic screen edit whose baseline listing the compiler cut was accepted on counts only; always shown so it is never read as row-verified.
        if (compile["cappedVerification"] is JsonArray capped) result["cappedVerification"] = Bound(capped.DeepClone());
        // The baseline compile of an HMI change: counts, a cut listing's total and a cached answer (whose rows may not match a real compile).
        if (compile["baseline"] is JsonObject hmiBaseline) result["baseline"] = Bound(hmiBaseline.DeepClone());
        if (compile["findingDelta"] is JsonObject delta) result["findingDelta"] = FindingDelta(delta);
        return result;
    }

    public const int MaxDeltaOwners = 15;
    public const int MaxDeltaExamples = 2;
    public const int MaxDeltaText = 160;

    // Findings an HMI change removed or added, by owner: exact counts, the largest owners first, a few rows each with short text.
    private static JsonObject FindingDelta(JsonObject delta)
    {
        var result = new JsonObject();
        foreach (var (name, value) in delta)
            if (value is JsonValue) result[name] = Bound(value.DeepClone());
        if (delta["owners"] is not JsonArray owners) return result;
        var listed = owners.OfType<JsonObject>().ToArray();
        result["owners"] = new JsonArray(listed.Take(MaxDeltaOwners).Select(owner =>
        {
            var row = new JsonObject { ["owner"] = Short(owner["owner"]), ["removed"] = owner["removed"]?.DeepClone(), ["added"] = owner["added"]?.DeepClone() };
            foreach (string side in new[] { "removedFindings", "addedFindings" })
                if (owner[side] is JsonArray findings)
                    row[side] = new JsonArray(findings.OfType<JsonObject>().Take(MaxDeltaExamples).Select(f => (JsonNode)new JsonObject
                    {
                        ["state"] = Short(f["state"]),
                        ["description"] = Short(f["description"]),
                        ["owners"] = f["owners"] is JsonArray chain ? new JsonArray(chain.Take(8).Select(Short).ToArray()) : null,
                    }).ToArray());
            return (JsonNode)row;
        }).ToArray());
        int prior = delta["ownersOmitted"] is JsonValue earlier && earlier.TryGetValue(out int count) ? count : 0;
        int omitted = Math.Max(0, listed.Length - MaxDeltaOwners) + prior;
        if (omitted > 0) result["ownersOmitted"] = omitted;
        return result;
    }

    // A short text stays as it is; a longer one is cut and ends with "..." (the full text is in the full view and the journal).
    private static JsonNode? Short(JsonNode? node)
    {
        if (node is not JsonValue value || !value.TryGetValue(out string? text) || text.Length <= MaxDeltaText) return node?.DeepClone();
        return JsonValue.Create(text[..MaxDeltaText] + "...");
    }

    /// <summary>Bounds every string and array in a node; replaced strings keep their length and SHA-256.</summary>
    /// <summary>The largest source patch diff a summary keeps inline; a longer one is bounded like any string (its artifact stays).</summary>
    public const int MaxDiff = 16 * 1024;

    private static JsonNode SourcePatch(JsonObject patch)
    {
        var bounded = Bound(patch.DeepClone())!.AsObject();
        if (patch["diff"] is JsonValue value && value.TryGetValue(out string? diff) && diff.Length <= MaxDiff) bounded["diff"] = diff;
        return bounded;
    }

    private static JsonNode? BoundWithPatch(JsonNode? item)
    {
        var bounded = Bound(item?.DeepClone());
        if (item is JsonObject row && row["sourcePatch"] is JsonObject patch && bounded is JsonObject result)
        {
            result["sourcePatch"] = SourcePatch(patch);
            if (DiffInline(patch) && row["payload"]?["patch"] is JsonNode edits && result["payload"] is JsonObject payload) payload["patch"] = Reference(edits, "sourcePatch.diff");
        }
        return bounded;
    }

    // Whether SourcePatch keeps the diff inline; only then do the edits not need their own copy.
    private static bool DiffInline(JsonNode? patch) => patch?["diff"] is JsonValue value && value.TryGetValue(out string? diff) && diff.Length <= MaxDiff;

    // A request part shown elsewhere in the same summary: its SHA-256 (of its JSON), its item count and where to read it.
    private static JsonObject Reference(JsonNode node, string see, int? count = null)
    {
        var result = new JsonObject { ["omitted"] = true, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(node.ToJsonString()))), ["see"] = see };
        if (count is int items) result["count"] = items;
        return result;
    }

    public static JsonNode? Bound(JsonNode? node)
    {
        switch (node)
        {
            case JsonValue value when value.TryGetValue(out string? text) && text.Length > MaxString:
                return new JsonObject { ["omitted"] = true, ["characters"] = text.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))) };
            case JsonArray array:
                {
                    var result = new JsonArray(array.Take(MaxArray).Select(item => Bound(item?.DeepClone())).ToArray());
                    if (array.Count > MaxArray) result.Add(new JsonObject { ["truncated"] = true, ["totalItems"] = array.Count });
                    return result;
                }
            case JsonObject obj:
                {
                    var result = new JsonObject();
                    foreach (var (name, value) in obj) result[name] = Bound(value?.DeepClone());
                    return result;
                }
            default: return node;
        }
    }
}
