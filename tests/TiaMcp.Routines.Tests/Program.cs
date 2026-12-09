using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core;
using TiaMcp.Core.Engineering;
using TiaMcp.Host;

// Routine runner (#360): document validation, executor ordering/failure policy/save-once/journal with a fake channel, the
// --routine command line, and the Host route (gates and exit codes) with a fake engineering bridge.
if (args.Length != 1 || Directory.Exists(args[0])) throw new ArgumentException("Fresh output directory required.");
string root = Path.GetFullPath(args[0]);
Directory.CreateDirectory(root);
string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures", "routines");
int counter = 0;
string Fresh() { string path = Path.Combine(root, "run" + ++counter); Directory.CreateDirectory(path); return path; }
void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); }
HostOptions Host(string artifacts, params string[] extra) => HostOptions.Parse(["--artifacts", artifacts, .. extra]);
byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());
JsonObject Routine(params JsonObject[] steps) => new() { ["schemaVersion"] = 1, ["name"] = "fixture", ["steps"] = new JsonArray(steps.Select(s => (JsonNode?)s).ToArray()) };
JsonObject Step(string id, string kind = "tag_table_create", bool? continueOnFailure = null)
{
    var step = new JsonObject { ["id"] = id, ["kind"] = kind, ["payload"] = new JsonObject { ["tagTableName"] = "T_" + id } };
    if (continueOnFailure is bool value) step["continueOnFailure"] = value;
    return step;
}
RoutineDocument Load(JsonObject routine, string artifacts) => RoutineCommand.Load(Bytes(routine), Host(artifacts));
IReadOnlyList<string> Refused(byte[] bytes, string artifacts)
{
    try { RoutineCommand.Load(bytes, Host(artifacts)); }
    catch (RoutineInvalidException error) { Check(error.Code == "InvalidRoutine", "InvalidRoutine code"); return error.Problems; }
    throw new InvalidOperationException("Expected InvalidRoutine");
}
JsonObject Run(FakeChannel channel, JsonObject routine, string artifacts, RoutineRunOptions? options = null) =>
    new RoutineExecutor(channel, artifacts).RunAsync(Load(routine, artifacts), Bytes(routine), options ?? new RoutineRunOptions(), CancellationToken.None).GetAwaiter().GetResult();
string[] Ids(JsonObject summary, string name) => summary[name]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
JsonObject StepOf(JsonObject summary, string id) => summary["steps"]!.AsArray().OfType<JsonObject>().Single(s => s["id"]!.GetValue<string>() == id);
List<JsonObject> Journal(JsonObject summary) => File.ReadAllLines(summary["journalPath"]!.GetValue<string>()).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();

var tests = new List<(string, Action)>
{
    ("valid fixture parses against the shipped change-kind catalog", () =>
    {
        string artifacts = Fresh();
        var bytes = File.ReadAllBytes(Path.Combine(fixtures, "valid.routine.json"));
        var routine = RoutineCommand.Load(bytes, Host(artifacts));
        Check(routine.Name == "nightly-drive-refresh" && routine.Steps.Count == 3 && routine.Save == "once" && !routine.ContinueOnFailure, "routine fields");
        Check(routine.ProjectName == "Plant" && routine.PlcPath == "PLC_1" && routine.Steps[2].ContinueOnFailure == true && routine.Steps[0].Compile, "project and step fields");
        Check(routine.Sha256 == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) && routine.Bytes == bytes.Length, "digest of the exact bytes");
    }),
    ("unknown kinds, read tools, command members and duplicate ids are refused", () =>
    {
        string artifacts = Fresh();
        var unknown = Refused(File.ReadAllBytes(Path.Combine(fixtures, "invalid-unknown-kind.routine.json")), artifacts);
        Check(unknown.Any(p => p.Contains("drive_observe is a read tool", StringComparison.Ordinal)), "drive_observe named as a read tool: " + string.Join(" | ", unknown));
        var command = Refused(File.ReadAllBytes(Path.Combine(fixtures, "invalid-command-step.routine.json")), artifacts);
        Check(command.Any(p => p.Contains("$.steps[0].command is not a routine member", StringComparison.Ordinal)), "command member refused");
        var duplicate = Refused(File.ReadAllBytes(Path.Combine(fixtures, "invalid-duplicate-ids.routine.json")), artifacts);
        Check(duplicate.Any(p => p.Contains("is not unique", StringComparison.Ordinal)), "case-insensitive duplicate id refused");
        Check(Refused(Bytes(Routine(Step("save", "project_save"))), artifacts).Any(p => p.Contains("save policy", StringComparison.Ordinal)), "project_save is not a step");
        Check(Refused(Bytes(Routine(Step("cmd", "call_command_prompt"))), artifacts).Any(p => p.Contains("never commands", StringComparison.Ordinal)), "a command kind is unknown");
        Check(Refused(Bytes(Routine(Step("online", "plc_physical_download"))), artifacts).Count == 1, "physical PLC tools are not change kinds");
    }),
    ("size, step cap, shape and strictness are bounded", () =>
    {
        string artifacts = Fresh();
        var big = Routine(Step("a"));
        big["description"] = "x";
        var huge = Encoding.UTF8.GetBytes(big.ToJsonString().Replace("\"x\"", "\"" + new string('x', RoutineDocument.MaxBytes) + "\""));
        Check(Refused(huge, artifacts).Single().Contains("4 MiB", StringComparison.Ordinal), "oversized document refused before parsing");
        Check(Refused(Bytes(Routine(Enumerable.Range(0, 201).Select(i => Step("s" + i)).ToArray())), artifacts).Single().Contains("201 steps", StringComparison.Ordinal), "step cap 200");
        Load(Routine(Enumerable.Range(0, 200).Select(i => Step("s" + i)).ToArray()), artifacts);
        Check(Refused(Bytes(Routine()), artifacts).Single().Contains("0 steps", StringComparison.Ordinal), "at least one step");
        var version = Routine(Step("a")); version["schemaVersion"] = 2;
        Check(Refused(Bytes(version), artifacts).Any(p => p.Contains("schemaVersion", StringComparison.Ordinal)), "schemaVersion 1 only");
        var save = Routine(Step("a")); save["save"] = "always";
        Check(Refused(Bytes(save), artifacts).Any(p => p.Contains("$.save", StringComparison.Ordinal)), "save once|never");
        var extra = Routine(Step("a")); extra["shell"] = "cmd.exe";
        Check(Refused(Bytes(extra), artifacts).Any(p => p.Contains("$.shell", StringComparison.Ordinal)), "unknown top-level member");
        var flag = Routine(Step("a")); flag["steps"]![0]!["continueOnFailure"] = "yes";
        Check(Refused(Bytes(flag), artifacts).Any(p => p.Contains("true or false", StringComparison.Ordinal)), "boolean policy");
        Check(Refused(Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"schemaVersion\":1,\"name\":\"a\",\"steps\":[]}"), artifacts).Single().Contains("not valid JSON", StringComparison.Ordinal), "duplicate members");
        Check(Refused([0xC3, 0x28], artifacts).Single().Contains("UTF-8", StringComparison.Ordinal), "invalid UTF-8");
        Check(Refused(Encoding.UTF8.GetBytes("[]"), artifacts).Single().Contains("JSON object", StringComparison.Ordinal), "array root");
        var bad = Routine(Step("bad id"));
        Check(Refused(Bytes(bad), artifacts).Any(p => p.Contains(".id must be", StringComparison.Ordinal)), "id pattern");
    }),
    ("credential material and files outside the artifacts are refused", () =>
    {
        string artifacts = Fresh();
        var secret = Routine(Step("a")); secret["steps"]![0]!["payload"]!["blockPassword"] = "hunter2";
        Check(Refused(Bytes(secret), artifacts).Single().Contains("credential material", StringComparison.Ordinal), "password value refused");
        var nested = Routine(Step("a")); nested["steps"]![0]!["payload"]!["items"] = new JsonArray(new JsonObject { ["apiToken"] = 5 });
        Check(Refused(Bytes(nested), artifacts).Single().Contains("$.steps[0].payload.items[0].apiToken", StringComparison.Ordinal), "nested secret located");
        var reference = Routine(Step("a")); reference["steps"]![0]!["payload"]!["safetyCredential"] = new JsonObject { ["schemaVersion"] = "protected-credential-reference.v1", ["credentialId"] = new string('a', 32) };
        Load(reference, artifacts);
        var outside = Routine(Step("a")); outside["steps"]![0]!["payload"]!["sourcePath"] = @"C:\Windows\win.ini";
        Check(Refused(Bytes(outside), artifacts).Single().Contains("outside the Host's artifact directory", StringComparison.Ordinal), "file outside artifacts refused");
        var unc = Routine(Step("a")); unc["steps"]![0]!["payload"]!["sourcePath"] = @"\\server\share\a.scl";
        Refused(Bytes(unc), artifacts);
        var escape = Routine(Step("a")); escape["steps"]![0]!["payload"]!["sourcePath"] = Path.Combine(artifacts, "..", "x.scl");
        Refused(Bytes(escape), artifacts);
        var inside = Routine(Step("a")); inside["steps"]![0]!["payload"]!["sourcePath"] = Path.Combine(artifacts, "uploads", "a.scl");
        inside["steps"]![0]!["payload"]!["hardwarePath"] = "/devices/Drive_1";
        Load(inside, artifacts);
    }),
    ("steps run in order with their own change ids and idempotency keys, then one save", () =>
    {
        string artifacts = Fresh();
        var channel = new FakeChannel();
        channel.SavedBefore.Add("b"); channel.SavedBefore.Add("c");
        var routine = Routine(Step("a"), Step("b"), Step("c"));
        routine["steps"]![1]!["compile"] = false;
        var summary = Run(channel, routine, artifacts);
        string runId = summary["runId"]!.GetValue<string>();
        Check(string.Join(",", channel.Calls) == "session,prepare:a,apply:a,prepare:b,apply:b,prepare:c,apply:c,save", "call order " + string.Join(",", channel.Calls));
        Check(channel.Applies.Select(a => a.Key).SequenceEqual(new[] { "a", "b", "c" }.Select(id => runId + "/" + id)), "keys runId/stepId");
        Check(channel.Applies.Select(a => a.Compile).SequenceEqual([true, false, true]), "compile per step");
        Check(summary["steps"]!.AsArray().OfType<JsonObject>().Select(s => s["changeId"]!.GetValue<string>()).Distinct().Count() == 3, "one change id per step");
        Check(summary["outcome"]!.GetValue<string>() == "completed" && summary["exitCode"]!.GetValue<int>() == 0, "completed exit 0");
        Check(summary["save"]!["performed"]!.GetValue<bool>() && summary["save"]!["saved"]!.GetValue<bool>() && channel.Calls.Count(c => c == "save") == 1, "saved once");
        Check(StepOf(summary, "a")["persistence"]!.GetValue<string>() == "checkpointSaveOf:b" && StepOf(summary, "b")["persistence"]!.GetValue<string>() == "checkpointSaveOf:c"
            && StepOf(summary, "c")["persistence"]!.GetValue<string>() == "finalSave", "persistence per step");
        Check(summary["checkpointSaves"]!.GetValue<int>() == 2 && !summary["automaticRetry"]!.GetValue<bool>() && !summary["automaticRecovery"]!.GetValue<bool>(), "no retry, no recovery");
        var records = Journal(summary).Select(r => r["record"]!.GetValue<string>()).ToArray();
        Check(string.Join(",", records) == "run_started,preflight,step_prepared,step_finished,step_prepared,step_finished,step_prepared,step_finished,save_finished,run_finished", "journal records " + string.Join(",", records));
        Check(File.ReadAllBytes(summary["routine"]!["retainedCopy"]!.GetValue<string>()).SequenceEqual(Bytes(routine)), "routine retained byte for byte");
        Check(File.Exists(summary["summaryPath"]!.GetValue<string>()), "summary written");
        Check(channel.Prepares.All(p => p.Project == "Plant"), "every step prepared in the selected project");
    }),
    ("a failed required step halts, skips the rest and the save", () =>
    {
        string artifacts = Fresh();
        var channel = new FakeChannel();
        channel.PrepareFailures["b"] = RoutineCall.Failed("ExpectedValueMismatch", "stale");
        var summary = Run(channel, Routine(Step("a"), Step("b"), Step("c")), artifacts);
        Check(string.Join(",", channel.Calls) == "session,prepare:a,apply:a,prepare:b", "stops at b: " + string.Join(",", channel.Calls));
        Check(Ids(summary, "applied").SequenceEqual(["a"]) && Ids(summary, "failed").SequenceEqual(["b"]) && Ids(summary, "skipped").SequenceEqual(["c"]), "applied/failed/skipped");
        Check(summary["haltedAt"]!["stepId"]!.GetValue<string>() == "b" && summary["outcome"]!.GetValue<string>() == "failed" && summary["exitCode"]!.GetValue<int>() == 1, "halted, exit 1");
        Check(!summary["save"]!["performed"]!.GetValue<bool>() && summary["save"]!["skippedReason"]!.GetValue<string>() == "requiredStepFailed", "no save, said so");
        Check(StepOf(summary, "a")["persistence"]!.GetValue<string>() == "unsaved", "a stays unsaved");
        Check(StepOf(summary, "b")["failure"]!["phase"]!.GetValue<string>() == "prepare" && StepOf(summary, "b")["failure"]!["code"]!.GetValue<string>() == "ExpectedValueMismatch", "failure recorded");
    }),
    ("continueOnFailure per step and as routine default, with the step's own value winning", () =>
    {
        string artifacts = Fresh();
        var channel = new FakeChannel();
        channel.PrepareFailures["b"] = RoutineCall.Failed("ParameterNotFound", "p99999");
        var summary = Run(channel, Routine(Step("a"), Step("b", continueOnFailure: true), Step("c")), artifacts);
        Check(channel.Calls.Contains("apply:c") && channel.Calls[^1] == "save", "continues and saves");
        Check(summary["outcome"]!.GetValue<string>() == "completedWithFailures" && summary["exitCode"]!.GetValue<int>() == 0 && Ids(summary, "failed").SequenceEqual(["b"]), "completed with failures, exit 0");
        var byDefault = Routine(Step("a"), Step("b"), Step("c", continueOnFailure: false));
        byDefault["continueOnFailure"] = true;
        var second = new FakeChannel();
        second.PrepareFailures["b"] = RoutineCall.Failed("ParameterNotFound", "p99999");
        second.PrepareFailures["c"] = RoutineCall.Failed("ParameterNotFound", "p99998");
        var defaulted = Run(second, byDefault, Fresh());
        Check(Ids(defaulted, "failed").SequenceEqual(["b", "c"]) && defaulted["haltedAt"]!["stepId"]!.GetValue<string>() == "c" && !second.Calls.Contains("save"), "default continues, step false halts");
        var third = new FakeChannel();
        third.PrepareFailures["b"] = RoutineCall.Failed("ParameterNotFound", "p99999");
        var overridden = Run(third, Routine(Step("a"), Step("b"), Step("c")), Fresh(), new RoutineRunOptions(ContinueOnFailure: true));
        Check(overridden["exitCode"]!.GetValue<int>() == 0 && third.Calls.Contains("apply:c") && overridden["options"]!["continueOnFailureDefault"]!.GetValue<bool>(), "run override changes the default");
        var fourth = new FakeChannel();
        fourth.PrepareFailures["b"] = RoutineCall.Failed("ParameterNotFound", "p99999");
        var explicitStop = Run(fourth, Routine(Step("a"), Step("b", continueOnFailure: false), Step("c")), Fresh(), new RoutineRunOptions(ContinueOnFailure: true));
        Check(explicitStop["exitCode"]!.GetValue<int>() == 1 && !fourth.Calls.Contains("prepare:c"), "an explicit step false still halts under the override");
    }),
    ("apply failures: not_applied continues under the policy, recovery_required and session refusals always halt", () =>
    {
        var channel = new FakeChannel();
        channel.ApplyFailures["b"] = RoutineCall.Failed("CompileFailed", "errors", new JsonObject { ["state"] = "not_applied", ["projectSave"] = new JsonObject { ["savedBeforeApply"] = true } });
        var summary = Run(channel, Routine(Step("a"), Step("b", continueOnFailure: true), Step("c")), Fresh());
        Check(channel.Calls.Contains("apply:c") && StepOf(summary, "b")["changeState"]!.GetValue<string>() == "not_applied" && summary["exitCode"]!.GetValue<int>() == 0, "not_applied continues");
        Check(StepOf(summary, "a")["persistence"]!.GetValue<string>() == "checkpointSaveOf:b", "a failed step's checkpoint still saved a");
        var broken = new FakeChannel();
        broken.ApplyFailures["b"] = RoutineCall.Failed("CompileFailed", "errors", new JsonObject { ["state"] = "recovery_required" });
        var halted = Run(broken, Routine(Step("a"), Step("b", continueOnFailure: true), Step("c")), Fresh());
        Check(!broken.Calls.Contains("prepare:c") && !broken.Calls.Contains("save") && halted["exitCode"]!.GetValue<int>() == 1, "recovery_required halts despite continueOnFailure");
        Check(halted["unresolvedChanges"]!.AsArray().Count == 1 && halted["unresolvedChanges"]![0]!["stepId"]!.GetValue<string>() == "b", "unresolved change reported");
        Check(!broken.Calls.Any(c => c.StartsWith("restore", StringComparison.Ordinal)) && broken.Calls.Count(c => c == "apply:b") == 1, "never retried or restored");
        var lost = new FakeChannel();
        lost.ApplyFailures["a"] = RoutineCall.Failed("TimeoutOutcomeUnknown", "lost");
        var unknown = Run(lost, Routine(Step("a", continueOnFailure: true), Step("b")), Fresh());
        Check(unknown["unresolvedChanges"]![0]!["changeState"]!.GetValue<string>() == "unknown" && !lost.Calls.Contains("prepare:b"), "an unknown outcome halts");
        var busy = new FakeChannel();
        busy.PrepareFailures["a"] = RoutineCall.Failed("RecoveryRequired", "another change is unresolved");
        var refused = Run(busy, Routine(Step("a", continueOnFailure: true), Step("b")), Fresh());
        Check(!busy.Calls.Contains("prepare:b") && refused["haltedAt"]!["reason"]!.GetValue<string>().Contains("session", StringComparison.Ordinal), "RecoveryRequired halts");
    }),
    ("noSave, save never and dry run skip the save and say so", () =>
    {
        var channel = new FakeChannel();
        var noSave = Run(channel, Routine(Step("a")), Fresh(), new RoutineRunOptions(NoSave: true));
        Check(!channel.Calls.Contains("save") && noSave["save"]!["skippedReason"]!.GetValue<string>() == "noSave" && noSave["exitCode"]!.GetValue<int>() == 0, "noSave");
        var never = Routine(Step("a")); never["save"] = "never";
        var neverChannel = new FakeChannel();
        Check(Run(neverChannel, never, Fresh())["save"]!["skippedReason"]!.GetValue<string>() == "savePolicyNever" && !neverChannel.Calls.Contains("save"), "save never");
        var dry = new FakeChannel();
        var dryRun = Run(dry, Routine(Step("a"), Step("b")), Fresh(), new RoutineRunOptions(DryRun: true));
        Check(string.Join(",", dry.Calls) == "session,prepare:a,prepare:b" && Ids(dryRun, "prepared").SequenceEqual(["a", "b"]), "dry run prepares only");
        Check(dryRun["save"]!["skippedReason"]!.GetValue<string>() == "dryRun" && dryRun["exitCode"]!.GetValue<int>() == 0, "dry run exit 0");
        var dryFail = new FakeChannel();
        dryFail.PrepareFailures["a"] = RoutineCall.Failed("BlockNotFound", "needs predecessor");
        Check(Run(dryFail, Routine(Step("a"), Step("b")), Fresh(), new RoutineRunOptions(DryRun: true))["exitCode"]!.GetValue<int>() == 1, "dry run reports a failing preparation");
        var failing = new FakeChannel { SaveResult = RoutineCall.Failed("UnsavedProject", "disk") };
        var saveFailed = Run(failing, Routine(Step("a")), Fresh());
        Check(saveFailed["outcome"]!.GetValue<string>() == "failed" && saveFailed["exitCode"]!.GetValue<int>() == 1 && saveFailed["save"]!["error"]!["code"]!.GetValue<string>() == "UnsavedProject", "a failed save fails the run");
    }),
    ("preflight refuses before any step: no session, other project, read-only, save in a user-owned TIA", () =>
    {
        var detached = new FakeChannel { Session = new JsonObject { ["attached"] = false, ["projects"] = new JsonArray() } };
        var none = Run(detached, Routine(Step("a")), Fresh());
        Check(none["refusal"]!["code"]!.GetValue<string>() == "RoutineSessionRequired" && none["exitCode"]!.GetValue<int>() == 1 && detached.Calls.SequenceEqual(["session"]), "no session");
        var other = Routine(Step("a")); other["project"] = new JsonObject { ["projectName"] = "Other" };
        var mismatch = new FakeChannel();
        var refused = Run(mismatch, other, Fresh());
        Check(refused["refusal"]!["code"]!.GetValue<string>() == "RoutineProjectMismatch" && refused["exitCode"]!.GetValue<int>() == 2 && mismatch.Calls.SequenceEqual(["session"]), "project not open");
        Check(Ids(refused, "skipped").SequenceEqual(["a"]) && refused["steps"]![0]!["state"]!.GetValue<string>() == "not_run", "steps not run");
        var contradiction = Routine(Step("a")); contradiction["project"] = new JsonObject { ["projectName"] = "Plant" };
        var contradicted = new FakeChannel();
        Check(Run(contradicted, contradiction, Fresh(), new RoutineRunOptions(ProjectName: "Other"))["exitCode"]!.GetValue<int>() == 2 && contradicted.Calls.Count == 0, "routine and options disagree");
        var readOnly = new FakeChannel { Session = FakeChannel.SessionOf(true, ("Plant", true)) };
        Check(Run(readOnly, Routine(Step("a")), Fresh())["refusal"]!["code"]!.GetValue<string>() == "ReadOnlyProject", "read-only project");
        var several = new FakeChannel { Session = FakeChannel.SessionOf(true, ("Plant", false), ("Other", false)) };
        Check(Run(several, Routine(Step("a")), Fresh())["exitCode"]!.GetValue<int>() == 2, "several projects need a name");
        var user = new FakeChannel { Session = FakeChannel.SessionOf(false, ("Plant", false)) };
        var unavailable = Run(user, Routine(Step("a")), Fresh());
        Check(unavailable["refusal"]!["code"]!.GetValue<string>() == "RoutineSaveUnavailable" && unavailable["exitCode"]!.GetValue<int>() == 2 && user.Calls.SequenceEqual(["session"]), "save once refused up front in a user-owned TIA");
        var userNoSave = new FakeChannel { Session = FakeChannel.SessionOf(false, ("Plant", false)) };
        Check(Run(userNoSave, Routine(Step("a")), Fresh(), new RoutineRunOptions(NoSave: true))["exitCode"]!.GetValue<int>() == 0, "attached with noSave runs");
    }),
    ("routine_status reads finished runs and reconstructs interrupted ones", () =>
    {
        string artifacts = Fresh();
        var summary = Run(new FakeChannel(), Routine(Step("a"), Step("b")), artifacts);
        string runId = summary["runId"]!.GetValue<string>();
        var status = RoutineExecutor.Status(artifacts, runId);
        Check(!status["interrupted"]!.GetValue<bool>() && status["outcome"]!.GetValue<string>() == "completed" && status["steps"]!.AsArray().Count == 2, "finished run");
        Check(RoutineExecutor.List(artifacts, 20)["runs"]![0]!["runId"]!.GetValue<string>() == runId, "listed");
        // A crash after step a finished and step b was dispatched, with a cut last line.
        string crashed = "20261208-101500-0123456789ab";
        string directory = Path.Combine(RoutineExecutor.RoutinesDirectory(artifacts), crashed);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "journal.jsonl"), string.Join("\n",
            """{"record":"run_started","sequence":1,"atUtc":"2026-12-08T10:15:00Z","routine":{"name":"fixture"}}""",
            """{"record":"step_finished","sequence":2,"atUtc":"2026-12-08T10:15:01Z","id":"a","index":0,"kind":"tag_table_create","state":"applied","changeId":"c1"}""",
            """{"record":"step_prepared","sequence":3,"atUtc":"2026-12-08T10:15:02Z","stepId":"b","index":1,"kind":"tag_create","changeId":"c2","previewHash":"h2","idempotencyKey":"x/b"}""",
            """{"record":"step_fin"""));
        var interrupted = RoutineExecutor.Status(artifacts, crashed);
        Check(interrupted["interrupted"]!.GetValue<bool>() && interrupted["journalTailCorrupt"]!.GetValue<bool>(), "interrupted with a cut tail");
        Check(interrupted["steps"]![0]!["state"]!.GetValue<string>() == "applied" && interrupted["steps"]![1]!["state"]!.GetValue<string>() == "outcomeUnknown"
            && interrupted["steps"]![1]!["changeId"]!.GetValue<string>() == "c2", "dispatched step is outcomeUnknown with its change id");
        try { RoutineExecutor.Status(artifacts, "..\\x"); throw new InvalidOperationException("traversal accepted"); } catch (BridgeException e) when (e.Code == "InvalidRequest") { }
        try { RoutineExecutor.Status(artifacts, "20261208-101500-ffffffffffff"); throw new InvalidOperationException("missing run accepted"); } catch (BridgeException e) when (e.Code == "RoutineNotFound") { }
    }),
    ("command line: options, session choice and refused combinations", () =>
    {
        string artifacts = Fresh();
        var parsed = RoutineCommand.Parse(["r.json", "--open", @"C:\p\P.ap21", "--routine-dry-run", "--no-save", "--continue-on-failure", "--routine-json", "--artifacts", artifacts, "--enable-safety-changes", "--physical-plc-online"]);
        Check(parsed.DryRun && parsed.NoSave && parsed.ContinueOnFailure && parsed.JsonOnly && parsed.Open == @"C:\p\P.ap21" && parsed.Attach is null, "routine options");
        Check(parsed.Host.EnableSafetyChanges && parsed.Host.PhysicalPlcOnline && parsed.Host.ArtifactsDirectory == artifacts, "Host options pass through");
        Check(HostBridge.WorkerArguments(parsed.Host).Contains("--physical-plc-online"), "the worker gets --physical-plc-online only when the Host has it");
        Check(!HostBridge.WorkerArguments(RoutineCommand.Parse(["r.json", "--attach", "1234"]).Host).Contains("--physical-plc-online"), "and not otherwise");
        Check(RoutineCommand.Parse(["r.json", "--attach", "Plant"]).Attach == "Plant", "attach by project name");
        foreach (var bad in new[] { Array.Empty<string>(), ["--attach", "1"], ["r.json"], ["r.json", "--attach", "1", "--open", @"C:\p\P.ap21"], ["r.json", "--open", "P.ap21"],
                     ["r.json", "--open", @"C:\p\P.ap20"], ["r.json", "--attach", "1", "--change-directory", "x"], ["r.json", "--attach", "1", "--bogus"],
                     ["r.json", "--attach", "1", "--no-native-workers"], ["r.json", "--attach", "1", "--diagnose"], ["r.json", "--attach", "1", "--tia-version", "19"],
                     ["r.json", "--attach", "1", "--attach", "2"], ["r.json", "--attach", "1", "--routine", "x"] })
        {
            bool refused = false;
            try { RoutineCommand.Parse(bad); } catch (ArgumentException) { refused = true; }
            Check(refused, "refused: " + string.Join(" ", bad));
        }
    }),
    ("--routine exits 2 on configuration errors without starting a worker", () =>
    {
        string artifacts = Fresh();
        int Exit(string[] arguments, out JsonObject output, out bool connected)
        {
            var writer = new StringWriter();
            bool started = false;
            int code = RoutineCommand.RunAsync(arguments, writer, TextWriter.Null, _ => { started = true; return (new FakeBridge(), new NoOwner()); }).GetAwaiter().GetResult();
            output = JsonNode.Parse(writer.ToString())!.AsObject();
            connected = started;
            return code;
        }
        Check(Exit([Path.Combine(fixtures, "invalid-unknown-kind.routine.json"), "--attach", "1", "--artifacts", artifacts], out var unknown, out var c1) == 2 && !c1
            && unknown["error"]!["code"]!.GetValue<string>() == "InvalidRoutine" && unknown["exitCode"]!.GetValue<int>() == 2, "unknown kind exit 2");
        Check(Exit([Path.Combine(fixtures, "valid.routine.json"), "--artifacts", artifacts], out var missing, out var c2) == 2 && !c2
            && missing["error"]!["code"]!.GetValue<string>() == "InvalidRoutineCommand", "no session option exit 2");
        Check(Exit([Path.Combine(artifacts, "absent.json"), "--attach", "1", "--artifacts", artifacts], out _, out var c3) == 2 && !c3, "missing file exit 2");
    }),
    ("--routine runs through the Host tools: gates hold, distinct exit codes, MCP returns the same summary", () =>
    {
        string artifacts = Fresh();
        string file = Path.Combine(artifacts, "r.routine.json");
        var routine = Routine(Step("table"), Step("safety", "safety_fparameter_set", continueOnFailure: true), Step("tag", "tag_create"));
        routine["steps"]![1]!["payload"] = new JsonObject { ["safetyAcknowledged"] = true };
        File.WriteAllText(file, routine.ToJsonString());
        (int Code, JsonObject Output, FakeBridge Bridge) Cli(params string[] extra)
        {
            var bridge = new FakeBridge();
            var writer = new StringWriter();
            int code = RoutineCommand.RunAsync([file, "--artifacts", artifacts, .. extra], writer, TextWriter.Null, _ => (bridge, new NoOwner())).GetAwaiter().GetResult();
            return (code, JsonNode.Parse(writer.ToString())!.AsObject(), bridge);
        }
        var run = Cli("--open", @"C:\scratch\Plant.ap21");
        Check(run.Code == 0 && run.Output["outcome"]!.GetValue<string>() == "completedWithFailures", "exit 0 with a continue-on-failure step failed: " + run.Output.ToJsonString());
        Check(StepOf(run.Output, "safety")["failure"]!["code"]!.GetValue<string>() == "SafetyChangesDisabled", "the safety gate holds inside a routine");
        Check(!run.Bridge.Prepared.Contains("safety_fparameter_set"), "the refused safety step never reached the worker");
        Check(run.Bridge.Operations.Take(2).SequenceEqual(["start", "project_open"]) && run.Bridge.Operations[^1] == "detach" && run.Bridge.Operations.Count(o => o == "project_save") == 1, "open, one save, detach");
        Check(run.Bridge.ApplyArguments.All(a => a["checkpointSave"]!.GetValue<bool>() && !a["save"]!.GetValue<bool>()), "every apply checkpoints and defers the save");
        Check(run.Output["connection"]!["mode"]!.GetValue<string>() == "open" && run.Output["connection"]!["detach"]!["detached"]!.GetValue<bool>(), "connection reported");
        var gated = Cli("--open", @"C:\scratch\Plant.ap21", "--enable-safety-changes");
        Check(gated.Code == 0 && gated.Bridge.Prepared.Contains("safety_fparameter_set") && gated.Output["outcome"]!.GetValue<string>() == "completed", "the launch option admits it, as for change_prepare");
        var attached = Cli("--attach", "4242");
        Check(attached.Code == 2 && attached.Output["refusal"]!["code"]!.GetValue<string>() == "RoutineSaveUnavailable" && attached.Bridge.Operations.Contains("attach") && !attached.Bridge.Operations.Contains("change_prepare"), "save once in an attached TIA exit 2");
        var byName = Cli("--attach", "Plant", "--no-save");
        Check(byName.Code == 0 && byName.Bridge.Operations.Contains("discover") && byName.Output["connection"]!["processId"]!.GetValue<int>() == 4242 && !byName.Bridge.Operations.Contains("project_save"), "attach by project name, no save");
        var wrongName = Cli("--attach", "Nowhere", "--no-save");
        Check(wrongName.Code == 2 && wrongName.Output["error"]!["code"]!.GetValue<string>() == "RoutineProjectMismatch", "unknown project name exit 2");
        var failing = new FakeBridge { FailPrepare = "tag_create" };
        var writer = new StringWriter();
        int failed = RoutineCommand.RunAsync([file, "--artifacts", artifacts, "--open", @"C:\scratch\Plant.ap21", "--routine-json"], writer, TextWriter.Null, _ => (failing, new NoOwner())).GetAwaiter().GetResult();
        Check(failed == 1 && JsonNode.Parse(writer.ToString())!["save"]!["skippedReason"]!.GetValue<string>() == "requiredStepFailed" && !failing.Operations.Contains("project_save"), "a failed required step exits 1 without saving");
        // The MCP tool runs the same executor over the same Host tools in an already attached session.
        var mcpBridge = new FakeBridge { Attached = true, Owned = true };
        var tool = new RoutineTools(mcpBridge, Host(artifacts)).Run(JsonSerializer.SerializeToElement(routine), CancellationToken.None).GetAwaiter().GetResult();
        var mcp = JsonNode.Parse(((JsonElement)tool.StructuredContent!).GetRawText())!.AsObject();
        Check(tool.IsError != true && mcp["entry"]!.GetValue<string>() == "mcp" && mcp["outcome"]!.GetValue<string>() == run.Output["outcome"]!.GetValue<string>()
            && mcp["steps"]!.AsArray().Count == 3 && mcp["routine"]!["sha256"] is not null, "routine_run returns the same summary");
        var status = new RoutineTools(mcpBridge, Host(artifacts)).Status(mcp["runId"]!.GetValue<string>());
        Check(tool.IsError != true && JsonNode.Parse(((JsonElement)status.StructuredContent!).GetRawText())!["runId"]!.GetValue<string>() == mcp["runId"]!.GetValue<string>(), "routine_status reads it back");
        var invalid = new RoutineTools(mcpBridge, Host(artifacts)).Run(JsonSerializer.SerializeToElement(new { schemaVersion = 1, name = "x", steps = new[] { new { id = "a", kind = "nope", payload = new { } } } }), CancellationToken.None).GetAwaiter().GetResult();
        Check(invalid.IsError == true && JsonNode.Parse(((JsonElement)invalid.StructuredContent!).GetRawText())!["error"]!["problems"]!.AsArray().Count == 1, "routine_run refuses an invalid routine");
    }),
};
int failures = RunTests(tests, failuresToStderr: true);
Console.WriteLine(failures == 0 ? $"PASS Routine runner: {tests.Count} groups" : $"FAIL Routine runner: {failures} of {tests.Count} groups");
return failures == 0 ? 0 : 1;

/// <summary>A scripted session: prepares and applies succeed unless a failure is set for the step.</summary>
internal sealed class FakeChannel : IRoutineChannel
{
    public JsonObject Session { get; set; } = SessionOf(true, ("Plant", false));
    public List<string> Calls { get; } = [];
    public Dictionary<string, RoutineCall> PrepareFailures { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RoutineCall> ApplyFailures { get; } = new(StringComparer.Ordinal);
    public HashSet<string> SavedBefore { get; } = new(StringComparer.Ordinal);
    public List<(string Key, bool Compile)> Applies { get; } = [];
    public List<(string Step, string? Project)> Prepares { get; } = [];
    public RoutineCall? SaveResult { get; set; }
    private readonly Dictionary<string, string> steps = new(StringComparer.Ordinal);

    public static JsonObject SessionOf(bool owned, params (string Name, bool ReadOnly)[] projects) => new()
    {
        ["attached"] = true,
        ["processId"] = 4242,
        ["ownsPortalProcess"] = owned,
        ["projects"] = new JsonArray(projects.Select(p => (JsonNode?)new JsonObject { ["name"] = p.Name, ["path"] = @"C:\p\" + p.Name + ".ap21", ["readOnly"] = p.ReadOnly, ["isModified"] = false }).ToArray()),
    };

    public Task<RoutineCall> SessionAsync(CancellationToken cancellationToken) { Calls.Add("session"); return Task.FromResult(new RoutineCall(Session.DeepClone().AsObject())); }

    public Task<RoutineCall> PrepareAsync(RoutineStep step, string? projectName, string? plcPath, CancellationToken cancellationToken)
    {
        Calls.Add("prepare:" + step.Id);
        Prepares.Add((step.Id, projectName));
        if (PrepareFailures.TryGetValue(step.Id, out var failure)) return Task.FromResult(failure);
        string changeId = Guid.NewGuid().ToString("N");
        steps[changeId] = step.Id;
        return Task.FromResult(new RoutineCall(new JsonObject { ["changeId"] = changeId, ["previewHash"] = new string('a', 64), ["state"] = "prepared" }));
    }

    public Task<RoutineCall> ApplyAsync(string changeId, string previewHash, string idempotencyKey, bool compile, CancellationToken cancellationToken)
    {
        string id = steps[changeId];
        Calls.Add("apply:" + id);
        Applies.Add((idempotencyKey, compile));
        if (ApplyFailures.TryGetValue(id, out var failure)) return Task.FromResult(failure);
        return Task.FromResult(new RoutineCall(new JsonObject
        {
            ["changeId"] = changeId,
            ["state"] = "applied",
            ["projectSave"] = new JsonObject { ["savedBeforeApply"] = SavedBefore.Contains(id), ["savedAfterApply"] = false },
            ["compile"] = new JsonObject { ["errorCount"] = 0, ["warningCount"] = 0 }
        }));
    }

    public Task<RoutineCall> SaveAsync(string? projectName, CancellationToken cancellationToken)
    {
        Calls.Add("save");
        return Task.FromResult(SaveResult ?? new RoutineCall(new JsonObject { ["saved"] = true, ["modifiedBefore"] = true, ["isModifiedAfter"] = false }));
    }
}

/// <summary>The worker side of the Host tools a routine uses, enough for the --routine and routine_run routes.</summary>
internal sealed class FakeBridge : IBridgeClient
{
    public bool Attached { get; set; }
    public bool Owned { get; set; }
    public string? FailPrepare { get; init; }
    public List<string> Operations { get; } = [];
    public List<string> Prepared { get; } = [];
    public List<JsonObject> ApplyArguments { get; } = [];

    public Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
    {
        Operations.Add(operation);
        var args = JsonSerializer.SerializeToNode(arguments ?? new { }, BridgeProtocol.Json)!.AsObject();
        object result = operation switch
        {
            "start" => Start(),
            "project_open" => new { project = new { name = "Plant", path = args["path"]!.GetValue<string>() } },
            "discover" => new { processes = new[] { new { processId = 4242, projectPath = @"C:\p\Plant.ap21" }, new { processId = 7, projectPath = @"C:\p\Other.ap21" } } },
            "attach" => Attach(),
            "session_status" => new { attached = Attached, processId = 4242, ownsPortalProcess = Owned, projects = new[] { new { name = "Plant", path = @"C:\p\Plant.ap21", readOnly = false, isModified = false } } },
            "change_prepare" => Prepare(args),
            "change_apply" => Apply(args),
            "project_save" => new { saved = true, modifiedBefore = true, isModifiedAfter = false },
            "detach" => new { projectsClosed = Array.Empty<object>(), processExited = (bool?)null },
            _ => throw new BridgeException("UnsupportedOperation", operation),
        };
        return Task.FromResult(JsonSerializer.SerializeToElement(result));
    }

    private object Start() { Attached = true; Owned = true; return new { processId = 4242 }; }
    private object Attach() { Attached = true; Owned = false; return new { attached = true }; }

    private object Prepare(JsonObject args)
    {
        string kind = args["kind"]!.GetValue<string>();
        Prepared.Add(kind);
        if (kind == FailPrepare) throw new BridgeOperationException("TagTableNotFound", "The tag table does not exist.");
        return new { changeId = Guid.NewGuid().ToString("N"), previewHash = new string('b', 64), state = "prepared", preview = new { warnings = Array.Empty<string>() } };
    }

    private object Apply(JsonObject args)
    {
        ApplyArguments.Add(args);
        return new { changeId = args["changeId"]!.GetValue<string>(), state = "applied", projectSave = new { savedBeforeApply = true, savedAfterApply = false } };
    }
}

internal sealed class NoOwner : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
