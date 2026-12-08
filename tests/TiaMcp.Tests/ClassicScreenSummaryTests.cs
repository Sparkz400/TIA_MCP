using System.Text.Json.Nodes;
using TiaMcp.Core.Engineering;

namespace TiaMcp.Tests;

/// <summary>The default view of hmi_classic_screen_edit results and Classic captures. The fixture follows the shape of the worker's
/// Classic receipt (ClassicScreenReceipts.Compact over ChangeView) for a three-screen apply; all names are synthetic.</summary>
internal static class ClassicScreenSummaryTests
{
    private const string Project = "C:/Projects/Fixture/Fixture.ap21";
    private const string Device = "/projects/Fixture/devices/HMI_1/items/HMI_1";
    private const string Hmi = Device + "/hmi/HMI_1";
    private const string ChangeDirectory = "C:/artifacts/changes/change-00000000000000000000000000000001";

    private static string Hash(string seed) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed)));

    private static JsonObject Identity(string screen) => new()
    {
        ["schemaVersion"] = 2, ["projectPath"] = Project, ["projectCopyId"] = Hash("copy"), ["sessionGeneration"] = new string('5', 32),
        ["family"] = "classic", ["devicePath"] = Device, ["hmiPath"] = Hmi, ["scopePath"] = Hmi,
        ["objectPath"] = Hmi + "/screens/folders/Area/" + screen, ["kind"] = "hmiScreen", ["name"] = screen,
    };

    private static JsonObject Manifest(string stage) => new()
    {
        ["schemaVersion"] = 1, ["policyVersion"] = 2, ["family"] = "classic", ["hmiPath"] = Hmi, ["projectPath"] = Project,
        ["targets"] = new JsonArray(Hmi + "/screens", Hmi + "/templates", Hmi + "/popups"), ["scope"] = "classic-screens-templates-popups-selected-hmi-v2",
        ["complete"] = true, ["missingCoverage"] = new JsonArray(), ["contentHash"] = Hash(stage), ["nativeFailure"] = null, ["status"] = "complete",
        ["progressPath"] = ChangeDirectory + "/hmi-" + stage + "/capture-progress.jsonl", ["capturedAtUtc"] = "2026-12-08T09:59:00Z",
        ["scopePolicy"] = "classic-screens-templates-popups-selected-hmi-v2", ["observedArtifactsHash"] = Hash(stage + "-artifacts"),
        ["scopeAcceptance"] = "classic-screens-templates-popups-selected-hmi-v2", ["artifactCount"] = 139,
    };

    private static JsonObject Compile()
    {
        var messages = new JsonArray(Enumerable.Range(0, 43).Select(i => (JsonNode)new JsonObject
        {
            ["path"] = "Area/S" + (i % 3 + 1) + "/Item_" + i, ["state"] = i < 2 ? "Error" : "Warning", ["depth"] = 2,
            ["description"] = (i < 2 ? "Tag 'Missing_" + i + "' is not defined. " : "Object 'Item_" + i + "' overlaps another object on the screen. ") + new string('.', 120),
        }).ToArray());
        return new JsonObject
        {
            ["errorCount"] = 2, ["warningCount"] = 41, ["compileScope"] = "hmi", ["runtimeVerified"] = false, ["warningsComplete"] = false,
            ["warningsNote"] = "TIA compiles changes only (G-012).", ["compilerSucceeded"] = true, ["unresolvedSymbols"] = 0,
            ["targets"] = new JsonArray(new JsonObject
            {
                ["target"] = Hmi, ["state"] = "Error", ["errorCount"] = 2, ["warningCount"] = 41, ["messages"] = messages, ["messagesTruncated"] = false, ["omittedSuccessRows"] = 3,
                ["messageGroups"] = new JsonArray(Enumerable.Range(0, 19).Select(i => (JsonNode)new JsonObject { ["location"] = new JsonArray("Area", "S" + i), ["errorCount"] = 0, ["warningCount"] = 2, ["messageIndexes"] = new JsonArray(i, i + 1) }).ToArray()),
            }),
            ["baseline"] = new JsonObject { ["errorCount"] = 0, ["warningCount"] = 40, ["cachedAnswer"] = false, ["note"] = "Baseline compile before the import." },
            ["findingDelta"] = new JsonObject
            {
                ["removed"] = 1, ["added"] = 2, ["ownerCount"] = 1, ["rowsComparable"] = true, ["note"] = "Findings by owner.",
                ["owners"] = new JsonArray(new JsonObject { ["owner"] = "S2", ["removed"] = 1, ["added"] = 2,
                    ["addedFindings"] = new JsonArray(new JsonObject { ["state"] = "Error", ["description"] = "Tag 'Missing_0' is not defined.", ["owners"] = new JsonArray("S2", "Item_0") }) }),
            },
        };
    }

    /// <summary>The worker's Classic receipt of a change in the given state; prepared changes have no compile or after-captures.</summary>
    internal static JsonObject Receipt(string state = "applied", int screenCount = 3)
    {
        string[] screens = Enumerable.Range(1, screenCount).Select(i => "S" + i).ToArray();
        var effect = new JsonObject
        {
            ["operation"] = "classic_xml_import", ["inputSha256"] = Hash("input"), ["screenCount"] = screens.Length,
            ["screens"] = new JsonArray(screens.Select(s => (JsonNode)new JsonObject
            {
                ["operation"] = "replace", ["objectPath"] = Hmi + "/screens/folders/Area/" + s, ["nativeType"] = "Screen", ["exportRoot"] = "Hmi.Screen.Screen",
                ["beforeSha256"] = Hash(s + "-before"), ["inputSha256"] = Hash(s + "-input"), ["declaredDelta"] = "3 objects added, 1 removed, 2 tag links changed",
            }).ToArray()),
            ["checkpointCount"] = 1, ["baselineCompileCount"] = 1, ["finalCompileCount"] = 1, ["recoveryPolicy"] = "verified-in-place-restore",
        };
        var gate = new JsonObject
        {
            ["family"] = "classic", ["targetProfile"] = "classic-rt-advanced", ["operation"] = "classic_xml_import", ["apiAvailability"] = "public", ["bridgeImplementation"] = "v21",
            ["nativeQualification"] = "qualified", ["available"] = true, ["reasonCode"] = null, ["reason"] = "Classic screen import is qualified.",
            ["requiredGates"] = new JsonArray("engineering", "preservation", "persistence", "recovery"), ["engineeringVerified"] = true, ["preservationVerified"] = true,
            ["persistenceVerified"] = true, ["recoveryVerified"] = true, ["runtimeVerified"] = false, ["admission"] = "exact-hmi", ["preservationScope"] = "classic-screens-templates-popups-selected-hmi-v2",
            ["catalogIdentifier"] = "6AV0 000-0AA00-0AA0", ["runtimeVersion"] = "17.0.0.0", ["nativeAssembly"] = "Siemens.Engineering.Hmi",
        };
        JsonObject Rows(string screenState) => new()
        {
            ["schemaVersion"] = 1, ["target"] = Identity(screens[0]), ["operation"] = "classic_xml_import", ["gate"] = gate.DeepClone(), ["runtimeVerified"] = false,
            ["automaticRetryAllowed"] = false, ["baseline"] = Manifest("before"),
            ["screens"] = new JsonArray(screens.Select(s => (JsonNode)new JsonObject
            {
                ["target"] = Identity(s), ["input"] = new JsonObject { ["path"] = ChangeDirectory + "/hmi-classic-expected-" + s + ".xml", ["bytes"] = 350_000, ["sha256"] = Hash(s + "-input") },
                ["state"] = screenState,
                ["preflight"] = new JsonObject { ["itemCount"] = 89, ["tagReferenceCount"] = 41, ["warnings"] = new JsonArray(), ["nativeCompileRequired"] = true, ["visualRuntimeVerified"] = false },
            }).ToArray()),
            ["proposedEffect"] = effect.DeepClone(),
        };
        bool applied = state != "prepared";
        var evidence = Rows(applied ? "readback_verified" : "prepared");
        evidence["tagArtifacts"] = new JsonArray(Enumerable.Range(0, 3).Select(i => (JsonNode)new JsonObject { ["path"] = ChangeDirectory + "/tag-preflight/t" + i + ".xml", ["bytes"] = 1000, ["sha256"] = Hash("t" + i) }).ToArray());
        evidence["admissionContentProof"] = "deferred-to-pre-import";
        if (applied)
        {
            evidence["baselineCompile"] = Compile();
            evidence["preImport"] = Manifest("before");
            evidence["baselineCompileChangedCapture"] = false;
            evidence["baselineCompileSkippedGeneration"] = true;
            evidence["after"] = Manifest("after");
            evidence["preservationVerified"] = true;
            evidence["preservationScope"] = "classic-screens-templates-popups-selected-hmi-v2";
            evidence["wholeHmiPreservationVerified"] = false;
            evidence["after-save"] = Manifest("after");
            evidence["afterSaveCapture"] = "reused-after-capture";
        }
        var preview = new JsonObject
        {
            ["effects"] = new JsonArray(effect.DeepClone()), ["warnings"] = new JsonArray("Screen S2 uses a faceplate whose runtime behavior is not verified."),
            ["hmiEvidence"] = Rows("prepared"), ["compileRequired"] = true, ["saveRequired"] = true, ["preservationPolicy"] = "classic-screens-templates-popups-selected-hmi-v2",
            ["changeId"] = "00000000000000000000000000000001", ["kind"] = "hmi_classic_screen_edit", ["project"] = "Fixture", ["isModified"] = false,
            ["payload"] = new JsonObject
            {
                ["schemaVersion"] = 1, ["operation"] = "classic_xml_import", ["target"] = Identity(screens[0]), ["expectedContentHash"] = Hash("before"),
                ["additionalScreens"] = new JsonArray(screens.Skip(1).Select(s => (JsonNode)new JsonObject { ["target"] = Identity(s), ["xmlCharacters"] = 350_000 }).ToArray()),
                ["xmlCharacters"] = 350_000,
            },
            ["baseFingerprint"] = Hash("fingerprint"), ["fingerprintScope"] = "project",
            ["fingerprintCoverage"] = new JsonObject { ["plc"] = "blocks", ["hmi"] = "preservation-capture", ["hardware"] = "devices", ["libraries"] = "none", ["note"] = "Fingerprint coverage." },
            ["targetScopePath"] = Hmi, ["targetGroupPath"] = null, ["targetNamespace"] = null,
            ["checkpoint"] = "The project is saved and archived before the import.", ["compileAndSave"] = "The HMI is compiled and the project saved after the import.",
            ["backups"] = new JsonArray(screens.Select(s => (JsonNode)new JsonObject { ["role"] = "hmi-classic-before", ["artifact"] = new JsonObject { ["path"] = ChangeDirectory + "/before-" + s + ".xml", ["sha256"] = Hash(s) } }).ToArray()),
        };
        string[] stages = applied
            ? ["prechange_project_saved", "recovery_archive_created", "hmi_baseline_compiled", "hmi_native_write_started", .. screens.SelectMany((s, i) => new[] { $"hmi_screen_{i}_import_started", $"hmi_screen_{i}_readback_verified" }),
               "hmi_precise_readback_verified", "mutation_applied", "compile_finished", "hmi_unrelated_content_preserved", "changed_project_saved", "hmi_saved_screen_content_reused"]
            : [];
        return new JsonObject
        {
            ["origin"] = "TIA Portal V21 Openness/offline", ["observedAtUtc"] = "2026-12-08T10:20:00Z", ["processId"] = 4242,
            ["changeId"] = "00000000000000000000000000000001", ["state"] = state, ["previewHash"] = Hash("preview"), ["preview"] = preview,
            ["journalPath"] = ChangeDirectory + "/journal.json", ["stages"] = new JsonArray(stages.Select(s => (JsonNode)s).ToArray()),
            ["compile"] = applied ? Compile() : null, ["failure"] = null, ["afterFingerprint"] = applied ? Hash("after-fingerprint") : null,
            ["fingerprintCoverage"] = preview["fingerprintCoverage"]!.DeepClone(), ["primaryFailure"] = null, ["recoveryFailure"] = null, ["recoveryDirectory"] = null,
            ["recoveryArchive"] = applied ? ChangeDirectory + "/before.zap21" : null, ["recoveryArchiveSha256"] = applied ? Hash("archive") : null, ["previousStateArchive"] = null,
            ["recoveredProject"] = null, ["safetyAfter"] = null, ["technologyAfter"] = null,
            ["readbacks"] = new JsonArray(new[] { "hmi-before-preservation-manifest", "hmi-pre-import-preservation-manifest", "hmi-native-readback", "hmi-native-readback", "hmi-after-preservation-manifest" }
                .Select((role, i) => (JsonNode)new JsonObject { ["role"] = role, ["artifact"] = new JsonObject { ["path"] = ChangeDirectory + "/readback-" + i + ".json", ["bytes"] = 5000, ["sha256"] = Hash(role + i) } }).ToArray()),
            ["hmiEvidence"] = evidence, ["scratchSecurity"] = null, ["automaticRetryAllowed"] = false,
            ["phaseTimings"] = new JsonArray(Enumerable.Range(0, 13).Select(i => (JsonNode)new JsonObject { ["phase"] = "phase-" + i, ["state"] = "completed", ["startedAtUtc"] = "2026-12-08T10:00:00Z", ["finishedAtUtc"] = "2026-12-08T10:01:00Z", ["elapsedMilliseconds"] = 60_000 }).ToArray()),
            ["fingerprintContent"] = new JsonObject { ["fullReads"] = 2, ["reusedForSavedState"] = 1 },
            ["progressPath"] = ChangeDirectory + "/progress.json",
            ["progress"] = new JsonObject { ["projectEditComplete"] = applied, ["state"] = state, ["milestones"] = new JsonArray(), ["summary"] = "Applied and saved.", ["notCovered"] = "Runtime behavior." },
            ["projectSave"] = new JsonObject
            {
                ["isModifiedAtPrepare"] = false, ["savedBeforeApply"] = applied, ["savedAfterApply"] = applied, ["unsavedEditsNotByThisTool"] = false,
                ["unsavedEdits"] = new JsonObject { ["signal"] = "Project.IsModified", ["atPrepare"] = new JsonObject { ["isModified"] = false }, ["atCheckpoint"] = new JsonObject { ["isModified"] = false } },
                ["note"] = "preview.isModified is the state at change_prepare. " + new string('.', 600),
            },
            ["responseDetail"] = "summary",
            ["fullEvidence"] = "The immutable preview and native exports are retained in journalPath and readback artifacts. change_status(includeDetails=true) returns full details.",
        };
    }

    private static int Occurrences(string text, string value) => (text.Length - text.Replace(value, "", StringComparison.Ordinal).Length) / value.Length;

    internal static Task ClassicScreenReceiptsBecomeDecisionSummaries()
    {
        var receipt = Receipt();
        string before = receipt.ToJsonString();
        var summary = ChangeResultCompaction.AtLevel(receipt, "summary")!.AsObject();
        string text = summary.ToJsonString();
        Check.Equal(before, receipt.ToJsonString()); // The input is not modified.
        // The receipt repeats the compiler listing, every manifest and the identity; the summary keeps one of each fact.
        if (before.Length < 40_000) throw new InvalidOperationException("The fixture no longer resembles a real receipt: " + before.Length);
        if (text.Length > 7 * 1024) throw new InvalidOperationException($"The Classic summary is {text.Length} bytes for three screens (receipt {before.Length}).");
        Check.Equal("summary", summary["responseDetail"]!.GetValue<string>());
        Check.Equal(ClassicScreenSummary.Profile, summary["summaryProfile"]!.GetValue<string>());
        Check.Equal("applied", summary["state"]!.GetValue<string>());
        Check.Equal(Hash("preview"), summary["previewHash"]!.GetValue<string>());
        Check.Equal(receipt["stages"]!.AsArray().Count, summary["stages"]!.AsArray().Count);
        // The target identity appears once; screens are named by their path below the HMI.
        Check.Equal(1, Occurrences(text, Hmi));
        Check.Equal(1, Occurrences(text, Project));
        Check.Equal(0, Occurrences(text, "projectCopyId") + Occurrences(text, "sessionGeneration"));
        Check.Equal(Hmi, summary["target"]!["hmiPath"]!.GetValue<string>());
        var screens = summary["screens"]!.AsArray();
        Check.Equal(3, screens.Count);
        Check.Equal("/screens/folders/Area/S2", screens[1]!["path"]!.GetValue<string>());
        Check.Equal("S2", screens[1]!["name"]!.GetValue<string>());
        Check.Equal("readback_verified", screens[1]!["state"]!.GetValue<string>());
        Check.Equal("replace", screens[1]!["operation"]!.GetValue<string>());
        Check.Equal(89, screens[1]!["itemCount"]!.GetValue<int>());
        // Compile counts, the G-012 mark, every error and the finding delta; no message listing.
        var compile = summary["compile"]!;
        Check.Equal(2, compile["errorCount"]!.GetValue<int>());
        Check.Equal(41, compile["warningCount"]!.GetValue<int>());
        Check.Equal(false, compile["warningsComplete"]!.GetValue<bool>());
        var row = compile["targets"]![0]!;
        Check.Equal(null, row["target"]); // The HMI of summary.target, not repeated.
        Check.Equal(null, row["messages"]);
        Check.Equal(2, row["errors"]!.AsArray().Count);
        Check.Equal("Area/S1/Item_0", row["errors"]![0]!["path"]!.GetValue<string>());
        Check.Equal(2, compile["findingDelta"]!["added"]!.GetValue<int>());
        Check.Equal(40, compile["baseline"]!["warningCount"]!.GetValue<int>());
        Check.Equal(0, Occurrences(text, "overlaps another object"));
        // Content hashes, preservation, save flags, outcome and artifact paths.
        Check.Equal(Hash("before"), summary["hmi"]!["contentHashBefore"]!.GetValue<string>());
        Check.Equal(Hash("after"), summary["hmi"]!["contentHash"]!.GetValue<string>());
        Check.Equal(true, summary["hmi"]!["preservationVerified"]!.GetValue<bool>());
        Check.Equal(true, summary["projectSave"]!["savedBeforeApply"]!.GetValue<bool>());
        Check.Equal(true, summary["projectSave"]!["savedAfterApply"]!.GetValue<bool>());
        Check.Equal(ChangeDirectory + "/before.zap21", summary["recoveryArchive"]!.GetValue<string>());
        Check.Equal(ChangeDirectory + "/journal.json", summary["journalPath"]!.GetValue<string>());
        Check.Equal(5, summary["readbacks"]!.AsArray().Count);
        Check.Equal(ChangeDirectory + "/readback-4.json", summary["readbacks"]![4]!["path"]!.GetValue<string>());
        Check.Equal(false, summary.ContainsKey("artifacts"));
        Check.Equal(false, summary["automaticRetryAllowed"]!.GetValue<bool>());
        Check.Equal("Screen S2 uses a faceplate whose runtime behavior is not verified.", summary["warnings"]![0]!.GetValue<string>());
        // A summary is final; the worker's receipt stays behind standard (and full, which change_apply cannot widen).
        Check.Equal(text, ChangeResultCompaction.AtLevel(summary.DeepClone(), "summary")!.ToJsonString());
        foreach (string level in new[] { "standard", "full" })
        {
            var receiptView = ChangeResultCompaction.AtLevel(receipt.DeepClone(), level)!;
            Check.Equal("standard", receiptView["responseDetail"]!.GetValue<string>());
            Check.Equal(43, receiptView["compile"]!["targets"]![0]!["messages"]!.AsArray().Count);
        }
        // The worker's full view (change_status includeDetails) is summarized the same way, and standard still reduces artifact maps.
        var full = Receipt(); full.Remove("responseDetail"); full.Remove("fullEvidence");
        Check.Equal(ClassicScreenSummary.Profile, ChangeResultCompaction.AtLevel(full.DeepClone(), "summary")!["summaryProfile"]!.GetValue<string>());
        Check.Equal("standard", ChangeResultCompaction.AtLevel(full, "standard")!["responseDetail"]!.GetValue<string>());
        return Task.CompletedTask;
    }

    internal static Task ClassicScreenSummariesCoverPrepareFailureAndJournal()
    {
        // At prepare: warnings, the content hash the change starts from and the screens it will import; no compile yet.
        var prepared = ChangeResultCompaction.Compact(Receipt("prepared"))!.AsObject();
        Check.Equal("prepared", prepared["state"]!.GetValue<string>());
        Check.Equal(Hash("before"), prepared["hmi"]!["contentHashBefore"]!.GetValue<string>());
        Check.Equal(null, prepared["hmi"]!["contentHash"]);
        Check.Equal(true, prepared["hmi"]!["gateAvailable"]!.GetValue<bool>());
        Check.Equal("prepared", prepared["screens"]![0]!["state"]!.GetValue<string>());
        Check.Equal(null, prepared["compile"]);
        Check.Equal(false, prepared["projectSave"]!["savedBeforeApply"]!.GetValue<bool>());
        if (prepared.ToJsonString().Length > 4 * 1024) throw new InvalidOperationException("Prepare summary is " + prepared.ToJsonString().Length + " bytes.");
        // A failed apply (the error details of change_apply) keeps its failure and recovery facts.
        var failed = Receipt("rolled_back");
        failed["failure"] = "Screen S2 import failed: the native import refused the document.";
        failed["primaryFailure"] = "ImportFailed";
        failed["recoveryDirectory"] = ChangeDirectory + "/recovery";
        var failure = ChangeResultCompaction.Compact(failed)!;
        Check.Equal("rolled_back", failure["state"]!.GetValue<string>());
        Check.Equal("ImportFailed", failure["primaryFailure"]!.GetValue<string>());
        Check.Equal(ChangeDirectory + "/recovery", failure["recoveryDirectory"]!.GetValue<string>());
        Check.Equal("Screen S2 import failed: the native import refused the document.", failure["failure"]!.GetValue<string>());
        // change_status from disk: the journal envelope; save flags come from its stages, its recovery note stays.
        var receipt = Receipt();
        var journal = new JsonObject { ["changeId"] = receipt["changeId"]!.DeepClone(), ["kind"] = "hmi_classic_screen_edit", ["projectPath"] = Project };
        foreach (string name in new[] { "state", "previewHash", "preview", "stages", "readbacks", "hmiEvidence", "compile", "failure", "primaryFailure", "recoveryFailure", "recoveryArchive", "recoveryArchiveSha256", "phaseTimings" })
            journal[name] = receipt[name]?.DeepClone();
        var envelope = new JsonObject
        {
            ["changeId"] = receipt["changeId"]!.DeepClone(), ["journal"] = journal, ["journalPath"] = ChangeDirectory + "/journal.json", ["recoveredFromDisk"] = true,
            ["automaticRetryAllowed"] = false, ["note"] = "Journal records the last durable observation. A crashed applying/checkpointing state has an uncertain outcome and must not be replayed.",
            ["responseDetail"] = "summary", ["fullEvidence"] = "The immutable preview and native exports are retained in journalPath and readback artifacts.",
        };
        var status = ChangeResultCompaction.AtLevel(envelope, "summary")!;
        Check.Equal("applied", status["state"]!.GetValue<string>());
        Check.Equal(true, status["recoveredFromDisk"]!.GetValue<bool>());
        Check.Equal(true, status["projectSave"]!["savedBeforeApply"]!.GetValue<bool>());
        Check.Equal(true, status["projectSave"]!["savedAfterApply"]!.GetValue<bool>());
        Check.Equal(3, status["screens"]!.AsArray().Count);
        Check.Equal(Hash("after"), status["hmi"]!["contentHash"]!.GetValue<string>());
        Check.Equal(true, status["note"]!.GetValue<string>().Contains("must not be replayed", StringComparison.Ordinal));
        if (status.ToJsonString().Length > 7 * 1024) throw new InvalidOperationException("Status summary is " + status.ToJsonString().Length + " bytes.");
        // Eight screens, the batch limit, stay well inside a client's tool-result budget.
        var eight = ChangeResultCompaction.Compact(Receipt(screenCount: 8))!.ToJsonString();
        if (eight.Length > 10 * 1024) throw new InvalidOperationException("Eight-screen summary is " + eight.Length + " bytes.");
        // Other kinds keep the generic summary.
        var other = new JsonObject { ["changeId"] = "c9", ["state"] = "applied", ["preview"] = new JsonObject { ["kind"] = "source_upsert" } };
        Check.Equal(null, ChangeResultCompaction.Compact(other)!["summaryProfile"]);
        return Task.CompletedTask;
    }

    internal static Task ClassicScreenCapturesAreSummarized()
    {
        var screens = new JsonObject();
        for (int i = 0; i < 139; i++)
            screens[Hmi + "/screens/folders/Area_" + (i % 7) + "/Screen_" + i] = new JsonObject
            {
                ["path"] = "C:/artifacts/hmi/screen-capture-1/native-" + i + ".xml", ["bytes"] = 120_000, ["sha256"] = Hash("s" + i), ["contentSha256"] = Hash("c" + i), ["normalization"] = "classic-screen-v1",
            };
        var identity = Identity("unused"); identity["kind"] = "hmiDevice"; identity["objectPath"] = Hmi; identity["name"] = "HMI_1";
        var capture = new JsonObject
        {
            ["contentHash"] = Hash("capture"), ["capture"] = new JsonObject { ["path"] = "C:/artifacts/hmi/screen-capture-1/capture.json", ["sha256"] = Hash("receipt") },
            ["identity"] = identity, ["screens"] = screens, ["areaPreparation"] = null, ["templates"] = null,
            ["scopePolicy"] = "classic-screens-templates-popups-selected-hmi-v2", ["nativeMutationPerformed"] = false, ["runtimeVerified"] = false,
        };
        string before = capture.ToJsonString();
        var summary = ClassicScreenSummary.Capture(capture)!;
        string text = summary.ToJsonString();
        Check.Equal(before, capture.ToJsonString());
        if (text.Length > before.Length / 4) throw new InvalidOperationException($"The capture summary is {text.Length} bytes (full {before.Length}).");
        Check.Equal(Hash("capture"), summary["contentHash"]!.GetValue<string>());
        Check.Equal(Hash("receipt"), summary["capture"]!["sha256"]!.GetValue<string>());
        Check.Equal(139, summary["screens"]!["count"]!.GetValue<int>());
        Check.Equal("/screens/folders/Area_0/Screen_0", summary["screens"]!["paths"]![0]!.GetValue<string>());
        Check.Equal(false, summary["screens"]!["truncated"]!.GetValue<bool>());
        Check.Equal(0, Occurrences(text, "native-0.xml"));
        Check.Equal(false, summary["nativeMutationPerformed"]!.GetValue<bool>());
        Check.Equal(ClassicScreenSummary.CaptureProfile, summary["summaryProfile"]!.GetValue<string>());
        Check.Equal(text, ClassicScreenSummary.Capture(summary)!.ToJsonString());
        var other = new JsonObject { ["items"] = new JsonArray(1) };
        Check.Equal(other.ToJsonString(), ClassicScreenSummary.Capture(other)!.ToJsonString());
        return Task.CompletedTask;
    }
}
