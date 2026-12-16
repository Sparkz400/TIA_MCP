using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core;
using TiaMcp.Core.Engineering;

namespace TiaMcp.Tests;

internal static class ChangeInputAndCompactionTests
{
    private const string Scl = "FUNCTION \"Gate\" : Void\nBEGIN\nEND_FUNCTION\n";

    private static JsonElement Payload(object value) => JsonSerializer.SerializeToElement(value, BridgeProtocol.Json);

    internal static Task SourceRefInlinesArtifactFileWithHash()
    {
        var root = Directory.CreateTempSubdirectory("tiamcp-ref-").FullName;
        try
        {
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Scl)).ToArray();
            Directory.CreateDirectory(Path.Combine(root, "exports"));
            File.WriteAllBytes(Path.Combine(root, "exports", "gate.scl"), bytes);
            var resolved = JsonNode.Parse(ChangeInputReference.Resolve("source_upsert",
                Payload(new { language = "SCL", sourceRef = "exports/gate.scl", expectedBlockNames = new[] { "Gate" } }), root, NoUploads).GetRawText())!;
            Check.Equal(Scl, resolved["source"]!.GetValue<string>());
            Check.Equal(null, resolved["sourceRef"]);
            Check.Equal("artifactDirectory", resolved["inputReference"]!["origin"]!.GetValue<string>());
            Check.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), resolved["inputReference"]!["sha256"]!.GetValue<string>());
            Check.Equal(bytes.Length, resolved["inputReference"]!["bytes"]!.GetValue<int>());
            // Unrelated fields pass through unchanged.
            Check.Equal("Gate", resolved["expectedBlockNames"]![0]!.GetValue<string>());
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }

    // A source_upsert batch: each item's sourceRef is inlined into that item with its own inputReference.
    internal static Task SourceRefInlinesEveryBatchItem()
    {
        var root = Directory.CreateTempSubdirectory("tiamcp-ref-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "exports"));
            File.WriteAllText(Path.Combine(root, "exports", "gate.scl"), Scl);
            var payload = Payload(new
            {
                scopePath = "/p/plc/CPU",
                items = new object[]
                {
                    new { language = "SCL", sourceRef = "exports/gate.scl", expectedBlockNames = new[] { "Gate" } },
                    new { language = "SCL", source = "FUNCTION \"Other\" : Void\nBEGIN\nEND_FUNCTION\n", expectedBlockNames = new[] { "Other" } },
                },
            });
            var resolved = JsonNode.Parse(ChangeInputReference.Resolve("source_upsert", payload, root, NoUploads).GetRawText())!;
            Check.Equal(Scl, resolved["items"]![0]!["source"]!.GetValue<string>());
            Check.Equal(null, resolved["items"]![0]!["sourceRef"]);
            Check.Equal("exports/gate.scl", resolved["items"]![0]!["inputReference"]!["reference"]!.GetValue<string>());
            Check.Equal(null, resolved["items"]![1]!["inputReference"]);
            Check.Equal(null, resolved["inputReference"]);
            Check.Equal("/p/plc/CPU", resolved["scopePath"]!.GetValue<string>());
            // A refused item names its index; items of other kinds are not resolved.
            var bad = Payload(new { items = new object[] { new { source = Scl }, new { sourceRef = "../outside.scl" } } });
            var error = Assert(() => ChangeInputReference.Resolve("source_upsert", bad, root, NoUploads));
            Check.Equal("ArtifactPathDenied", error.Code);
            Check.Equal(true, error.Message.StartsWith("items[1]: ", StringComparison.Ordinal));
            var other = Payload(new { items = new object[] { new { blockName = "A", newName = "B", sourceRef = "exports/gate.scl" } } });
            Check.Equal(other.GetRawText(), ChangeInputReference.Resolve("block_rename", other, root, NoUploads).GetRawText());
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }

    private static BridgeException Assert(Action action)
    {
        try { action(); }
        catch (BridgeException error) { return error; }
        throw new InvalidOperationException("Expected a BridgeException.");
    }

    // A source_upsert patch keeps its reviewed unified diff in the summary up to MaxDiff, in a single change and in batch items.
    internal static Task SourcePatchDiffStaysInSummaries()
    {
        string diff = "--- a/Scale.scl\n+++ b/Scale.scl\n@@ -9 +9 @@\n" + string.Concat(Enumerable.Range(0, 60).Select(i => "-old line " + i + "\n+new line " + i + "\n"));
        var patch = new JsonObject { ["blockPath"] = "/p/plc/CPU/blocks/Scale", ["baseSha256"] = new string('a', 64), ["diff"] = diff, ["editCount"] = 60 };
        var view = new JsonObject
        {
            ["changeId"] = "c5", ["state"] = "prepared", ["previewHash"] = "h5",
            ["preview"] = new JsonObject
            {
                ["kind"] = "source_upsert", ["sourcePatch"] = patch.DeepClone(),
                ["items"] = new JsonArray(new JsonObject { ["index"] = 0, ["sourcePatch"] = patch.DeepClone() }),
            },
        };
        Check.Equal(true, diff.Length > ChangeResultCompaction.MaxString && diff.Length <= ChangeResultCompaction.MaxDiff);
        var summary = ChangeResultCompaction.Compact(view)!["preview"]!;
        Check.Equal(diff, summary["sourcePatch"]!["diff"]!.GetValue<string>());
        Check.Equal(60, summary["sourcePatch"]!["editCount"]!.GetValue<int>());
        Check.Equal(diff, summary["items"]![0]!["sourcePatch"]!["diff"]!.GetValue<string>());
        // The patch edits appear once, as the diff: the echoed request and each item's payload reference it (15 December 2026 field batch).
        var edits = new JsonObject { ["baseSha256"] = new string('a', 64), ["edits"] = new JsonArray(Enumerable.Range(0, 60).Select(i => (JsonNode)new JsonObject { ["line"] = 9 + i, ["text"] = "new line " + i }).ToArray()) };
        var batch = (JsonObject)view.DeepClone();
        batch["preview"]!["items"]![0]!["payload"] = new JsonObject { ["blockPath"] = "/p/plc/CPU/blocks/Scale", ["patch"] = edits.DeepClone() };
        batch["preview"]!["payload"] = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["blockPath"] = "/p/plc/CPU/blocks/Scale", ["patch"] = edits.DeepClone() }) };
        var compact = ChangeResultCompaction.Compact(batch)!["preview"]!;
        Check.Equal("sourcePatch.diff", compact["items"]![0]!["payload"]!["patch"]!["see"]!.GetValue<string>());
        Check.Equal("/p/plc/CPU/blocks/Scale", compact["items"]![0]!["payload"]!["blockPath"]!.GetValue<string>());
        Check.Equal(1, compact["payload"]!["items"]!["count"]!.GetValue<int>());
        Check.Equal(false, compact["payload"]!.ToJsonString().Contains("\"edits\"", StringComparison.Ordinal) || compact["items"]![0]!["payload"]!.ToJsonString().Contains("\"edits\"", StringComparison.Ordinal));
        // A single patch: preview.payload.patch references the preview's diff.
        var single = (JsonObject)view.DeepClone();
        single["preview"]!.AsObject().Remove("items");
        single["preview"]!["payload"] = new JsonObject { ["blockPath"] = "/p/plc/CPU/blocks/Scale", ["patch"] = edits.DeepClone() };
        Check.Equal("preview.sourcePatch.diff", ChangeResultCompaction.Compact(single)!["preview"]!["payload"]!["patch"]!["see"]!.GetValue<string>());
        // A diff too long to stay inline keeps the edits (bounded) instead, so the summary still shows one of them.
        single["preview"]!["sourcePatch"]!["diff"] = new string('x', ChangeResultCompaction.MaxDiff + 1);
        Check.Equal(true, ChangeResultCompaction.Compact(single)!["preview"]!["payload"]!["patch"]!["edits"] is not null);
        var huge = (JsonObject)view.DeepClone();
        huge["preview"]!["sourcePatch"]!["diff"] = new string('x', ChangeResultCompaction.MaxDiff + 1);
        Check.Equal(true, ChangeResultCompaction.Compact(huge)!["preview"]!["sourcePatch"]!["diff"]!["omitted"]!.GetValue<bool>());
        return Task.CompletedTask;
    }

    internal static Task XmlRefInlinesCommittedUpload()
    {
        var root = Directory.CreateTempSubdirectory("tiamcp-ref-").FullName;
        try
        {
            var store = new ArtifactUploadStore(root);
            const string xml = "<Document><SW.Blocks.FC ID=\"0\" /></Document>";
            string reference = store.Upload(Encoding.UTF8.GetBytes(xml), "block.xml");
            var resolved = JsonNode.Parse(ChangeInputReference.Resolve("block_import_xml",
                Payload(new { xmlRef = reference, expectedBlockNames = new[] { "B" } }), root, store.ResolveCommitted).GetRawText())!;
            Check.Equal(xml, resolved["xml"]!.GetValue<string>());
            Check.Equal("upload", resolved["inputReference"]!["origin"]!.GetValue<string>());
            Check.Equal(reference, resolved["inputReference"]!["reference"]!.GetValue<string>());
            // A block_import_xml batch inlines each item's xmlRef in that item.
            var batch = JsonNode.Parse(ChangeInputReference.Resolve("block_import_xml", Payload(new
            {
                items = new object[] { new { xmlRef = reference, expectedBlockNames = new[] { "B" } }, new { xml, expectedBlockNames = new[] { "C" } } },
            }), root, store.ResolveCommitted).GetRawText())!;
            Check.Equal(xml, batch["items"]![0]!["xml"]!.GetValue<string>());
            Check.Equal(reference, batch["items"]![0]!["inputReference"]!["reference"]!.GetValue<string>());
            Check.Equal(null, batch["items"]![1]!["inputReference"]);
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }

    internal static async Task ClassicHmiXmlRefInlinesTheExportDocument()
    {
        var root = Directory.CreateTempSubdirectory("tiamcp-ref-").FullName;
        try
        {
            var store = new ArtifactUploadStore(root);
            const string xml = "<Document><Hmi.Tag.TagTable ID=\"0\"><AttributeList><Name>3000_TPortalBoxRetraction</Name></AttributeList></Hmi.Tag.TagTable></Document>";
            string reference = store.Upload(Encoding.UTF8.GetBytes(xml), "tags.xml");
            foreach (string kind in new[] { "hmi_classic_import", "hmi_classic_screen_edit" })
            {
                var resolved = JsonNode.Parse(ChangeInputReference.Resolve(kind,
                    Payload(new { schemaVersion = 1, operation = "classic_xml_import", xmlRef = reference, expectedContentHash = new string('a', 64) }), root, store.ResolveCommitted).GetRawText())!;
                Check.Equal(xml, resolved["xml"]!.GetValue<string>());
                Check.Equal(null, resolved["xmlRef"]);
                Check.Equal("xml", resolved["inputReference"]!["field"]!.GetValue<string>());
                Check.Equal(1, resolved["schemaVersion"]!.GetValue<int>());
            }
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("hmi_classic_import",
                Payload(new { xmlRef = reference, xmlArtifact = new { path = "a", sha256 = new string('a', 64) } }), root, store.ResolveCommitted)));
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("hmi_engineering", Payload(new { xmlRef = reference }), root, store.ResolveCommitted)));
        }
        finally { Directory.Delete(root, true); }
    }

    // xmlRef takes the {path, sha256, bytes?} shape artifact results report, also in each additionalScreens member.
    internal static async Task XmlRefObjectFormIsHashCheckedEverywhere()
    {
        var root = Directory.CreateTempSubdirectory("tiamcp-ref-").FullName;
        try
        {
            const string xml = "<Document><Hmi.Screen.Screen ID=\"0\" /></Document>";
            File.WriteAllText(Path.Combine(root, "screen.xml"), xml);
            string sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
            var shape = new { path = Path.Combine(root, "screen.xml"), sha256 = sha.ToUpperInvariant(), bytes = (long)Encoding.UTF8.GetByteCount(xml) };
            var resolved = JsonNode.Parse(ChangeInputReference.Resolve("hmi_classic_screen_edit", Payload(new
            {
                xmlRef = shape,
                additionalScreens = new object[] { new { target = new { objectPath = "x" }, xmlRef = "screen.xml" }, new { target = new { objectPath = "y" }, xml } },
            }), root, NoUploads).GetRawText())!;
            Check.Equal(xml, resolved["xml"]!.GetValue<string>());
            Check.Equal(sha, resolved["inputReference"]!["sha256"]!.GetValue<string>());
            Check.Equal(xml, resolved["additionalScreens"]![0]!["xml"]!.GetValue<string>());
            Check.Equal(2, resolved["additionalScreens"]![0]!.AsObject().Count);
            await Check.BridgeError("ArtifactChanged", () => Run(() => ChangeInputReference.Resolve("block_import_xml",
                Payload(new { xmlRef = new { path = "screen.xml", sha256 = new string('a', 64) } }), root, NoUploads)));
            await Check.BridgeError("ArtifactChanged", () => Run(() => ChangeInputReference.Resolve("block_import_xml",
                Payload(new { xmlRef = new { path = "screen.xml", sha256 = sha, bytes = 1 } }), root, NoUploads)));
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("block_import_xml",
                Payload(new { xmlRef = new { path = "screen.xml", sha256 = "abc" } }), root, NoUploads)));
            var denied = await Check.ThrowsAsync<BridgeException>(() => Run(() => ChangeInputReference.Resolve("hmi_classic_screen_edit",
                Payload(new { xml, additionalScreens = new object[] { new { target = new { }, xmlRef = Path.Combine(Path.GetTempPath(), "elsewhere.xml") } } }), root, NoUploads)));
            Check.Equal("ArtifactPathDenied", denied.Code);
            Check.Equal(true, denied.Message.StartsWith("additionalScreens[0]: ", StringComparison.Ordinal) && denied.Message.Contains(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)) && denied.Message.Contains("upload:"));
        }
        finally { Directory.Delete(root, true); }
    }

    internal static async Task InputReferencesAreBoundedAndExclusive()
    {
        var root = Directory.CreateTempSubdirectory("tiamcp-ref-").FullName;
        var outside = Path.Combine(Path.GetTempPath(), "tiamcp-outside-" + Guid.NewGuid().ToString("N") + ".scl");
        try
        {
            File.WriteAllText(Path.Combine(root, "a.scl"), Scl);
            File.WriteAllText(outside, Scl);
            // Inline payloads are not touched.
            var inline = Payload(new { language = "SCL", source = Scl });
            Check.Equal(inline.GetRawText(), ChangeInputReference.Resolve("source_upsert", inline, root, NoUploads).GetRawText());
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("source_upsert", Payload(new { source = Scl, sourceRef = "a.scl" }), root, NoUploads)));
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("block_import_xml", Payload(new { sourceRef = "a.scl" }), root, NoUploads)));
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("plc_compile", Payload(new { xmlRef = "a.scl" }), root, NoUploads)));
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("source_upsert", Payload(new { sourceRef = "a.scl", inputReference = new { } }), root, NoUploads)));
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("source_upsert", Payload(new { sourceRef = 5 }), root, NoUploads)));
            await Check.BridgeError("ArtifactPathDenied", () => Run(() => ChangeInputReference.Resolve("source_upsert", Payload(new { sourceRef = outside }), root, NoUploads)));
            await Check.BridgeError("ArtifactPathDenied", () => Run(() => ChangeInputReference.Resolve("source_upsert", Payload(new { sourceRef = "../" + Path.GetFileName(outside) }), root, NoUploads)));
            File.WriteAllBytes(Path.Combine(root, "big.scl"), new byte[ChangeInputReference.MaxBytes + 1]);
            await Check.BridgeError("InputTooLarge", () => Run(() => ChangeInputReference.Resolve("source_upsert", Payload(new { sourceRef = "big.scl" }), root, NoUploads)));
            File.WriteAllBytes(Path.Combine(root, "latin1.scl"), [0x46, 0xFC, 0x72]);
            await Check.BridgeError("InvalidRequest", () => Run(() => ChangeInputReference.Resolve("source_upsert", Payload(new { sourceRef = "latin1.scl" }), root, NoUploads)));
        }
        finally { Directory.Delete(root, true); File.Delete(outside); }
    }

    internal static Task ChangeViewsAreSummarized()
    {
        string source = new('x', 30_000);
        var messages = new JsonArray(Enumerable.Range(0, 400).Select(i => (JsonNode)new JsonObject
        {
            ["path"] = "FC" + i, ["state"] = i % 2 == 0 ? "Error" : "Warning", ["description"] = "Finding " + i, ["depth"] = 1,
        }).ToArray());
        var view = new JsonObject
        {
            ["origin"] = "TIA Portal V21 Openness/offline", ["changeId"] = "c1", ["state"] = "applied", ["previewHash"] = "h1",
            ["journalPath"] = "C:/a/journal.json", ["stages"] = new JsonArray("checkpoint_created", "imported", "compiled"),
            ["readbacks"] = new JsonArray(new JsonObject { ["xml"] = source }),
            ["compileBaseline"] = new JsonObject { ["messages"] = messages.DeepClone() },
            ["preview"] = new JsonObject
            {
                ["kind"] = "source_upsert", ["warnings"] = new JsonArray("w1"), ["effects"] = new JsonArray(new JsonObject { ["action"] = "create", ["blockName"] = "Gate" }),
                ["payload"] = new JsonObject { ["language"] = "SCL", ["source"] = source, ["inputReference"] = new JsonObject { ["sha256"] = "abc" } },
                ["backups"] = new JsonArray(new JsonObject { ["role"] = "block", ["blockName"] = "Gate", ["artifact"] = new JsonObject { ["path"] = "C:/a/b.xml", ["sha256"] = "s", ["xml"] = source } }),
                ["intent"] = new JsonObject { ["decisions"] = new JsonArray("d"), ["conflicts"] = new JsonArray() },
            },
            ["compile"] = new JsonObject
            {
                ["errorCount"] = 200, ["warningCount"] = 200,
                ["targets"] = new JsonArray(new JsonObject { ["target"] = "PLC_1", ["errorCount"] = 200, ["warningCount"] = 200, ["messages"] = messages }),
                ["baselineComparison"] = new JsonObject { ["verified"] = false, ["introducedCount"] = 1, ["existing"] = new JsonArray("old"), ["introduced"] = new JsonArray("new") },
            },
        };
        var full = view.ToJsonString();
        var summary = ChangeResultCompaction.Compact(view)!.AsObject();
        Check.Equal(full, view.ToJsonString()); // The input is not modified.
        Check.Equal("summary", summary["responseDetail"]!.GetValue<string>());
        Check.Equal("c1", summary["changeId"]!.GetValue<string>());
        Check.Equal("h1", summary["previewHash"]!.GetValue<string>());
        Check.Equal(3, summary["stages"]!.AsArray().Count);
        Check.Equal(true, summary["preview"]!["payload"]!["source"]!["omitted"]!.GetValue<bool>());
        Check.Equal(30_000, summary["preview"]!["payload"]!["source"]!["characters"]!.GetValue<int>());
        Check.Equal("abc", summary["preview"]!["payload"]!["inputReference"]!["sha256"]!.GetValue<string>());
        Check.Equal("C:/a/b.xml", summary["preview"]!["backups"]![0]!["path"]!.GetValue<string>());
        Check.Equal(null, summary["preview"]!["intent"]!["decisions"]);
        Check.Equal(200, summary["compile"]!["errorCount"]!.GetValue<int>());
        var target = summary["compile"]!["targets"]![0]!;
        Check.Equal(null, target["messages"]);
        Check.Equal(ChangeResultCompaction.MaxCompileErrors, target["errors"]!.AsArray().Count);
        Check.Equal(true, target["errorsTruncated"]!.GetValue<bool>());
        Check.Equal(null, summary["compile"]!["baselineComparison"]!["existing"]);
        Check.Equal("new", summary["compile"]!["baselineComparison"]!["introduced"]![0]!.GetValue<string>());
        Check.Equal(1, summary["readbackCount"]!.GetValue<int>());
        Check.Equal(true, summary["omitted"]!.AsArray().Any(n => n!.GetValue<string>() == "compileBaseline"));
        if (summary.ToJsonString().Length > 8 * 1024) throw new InvalidOperationException("Summary is not bounded: " + summary.ToJsonString().Length);
        // Device compile findings per module reach the summary bounded, without the indexes into the full listing.
        var grouped = view.DeepClone().AsObject();
        grouped["compile"]!["targets"]![0]!["messageGroups"] = new JsonArray(Enumerable.Range(0, 25).Select(i => (JsonNode)new JsonObject
        {
            ["location"] = new JsonArray("Station", "Axis_" + i), ["hardwarePath"] = "/projects/P/devices/Station/items/Rack_0/items/Axis_" + i,
            ["errorCount"] = 0, ["warningCount"] = 4, ["parameterNumbers"] = new JsonArray(305, 318, 323, 611), ["messageIndexes"] = new JsonArray(1, 2, 3, 4),
        }).ToArray());
        var groupedTarget = ChangeResultCompaction.Compact(grouped)!["compile"]!["targets"]![0]!;
        Check.Equal(ChangeResultCompaction.MaxCompileErrors, groupedTarget["messageGroups"]!.AsArray().Count);
        Check.Equal(true, groupedTarget["messageGroupsTruncated"]!.GetValue<bool>());
        Check.Equal("/projects/P/devices/Station/items/Rack_0/items/Axis_0", groupedTarget["messageGroups"]![0]!["hardwarePath"]!.GetValue<string>());
        Check.Equal(611, groupedTarget["messageGroups"]![0]!["parameterNumbers"]![3]!.GetValue<int>());
        Check.Equal(null, groupedTarget["messageGroups"]![0]!["messageIndexes"]);
        // Summaries and non-change results are returned unchanged.
        Check.Equal(summary.ToJsonString(), ChangeResultCompaction.Compact(summary)!.ToJsonString());
        var other = new JsonObject { ["items"] = new JsonArray(1, 2) };
        Check.Equal(other.ToJsonString(), ChangeResultCompaction.Compact(other)!.ToJsonString());
        return Task.CompletedTask;
    }

    // detail=standard: the full view, with every HMI preservation artifact map reduced to its count and hash; stageTimings in summaries.
    internal static Task DetailLevelsReduceHmiArtifactMaps()
    {
        JsonObject Map(int count) => new(Enumerable.Range(0, count).Select(i => KeyValuePair.Create<string, JsonNode?>("/HMI/screens/S" + i,
            new JsonObject { ["path"] = "C:/artifacts/hmi/s" + i + ".xml", ["bytes"] = 10, ["sha256"] = new string('a', 64) })));
        var view = new JsonObject
        {
            ["changeId"] = "c4", ["state"] = "prepared", ["previewHash"] = "h4",
            ["preview"] = new JsonObject { ["kind"] = "hmi_screen_create", ["hmiEvidence"] = new JsonObject { ["baseline"] = new JsonObject { ["artifacts"] = Map(40), ["complete"] = true } } },
            ["hmiEvidence"] = new JsonObject { ["baseline"] = new JsonObject { ["artifacts"] = Map(40) }, ["after"] = new JsonObject { ["artifacts"] = Map(41) } },
            ["readbacks"] = new JsonArray(new JsonObject { ["artifacts"] = Map(2) }),
            ["phaseTimings"] = new JsonArray(new JsonObject { ["phase"] = "capture", ["state"] = "completed", ["elapsedMilliseconds"] = 1234, ["startedAtUtc"] = "t" }),
        };
        var full = view.ToJsonString();
        var standard = ChangeResultCompaction.AtLevel(view, "standard")!.AsObject();
        Check.Equal(full, view.ToJsonString());
        Check.Equal("standard", standard["responseDetail"]!.GetValue<string>());
        Check.Equal(40, standard["hmiEvidence"]!["baseline"]!["artifacts"]!["artifactCount"]!.GetValue<int>());
        Check.Equal(41, standard["hmiEvidence"]!["after"]!["artifacts"]!["artifactCount"]!.GetValue<int>());
        Check.Equal(40, standard["preview"]!["hmiEvidence"]!["baseline"]!["artifacts"]!["artifactCount"]!.GetValue<int>());
        Check.Equal(true, standard["preview"]!["hmiEvidence"]!["baseline"]!["complete"]!.GetValue<bool>());
        Check.Equal(64, standard["hmiEvidence"]!["baseline"]!["artifacts"]!["artifactsSha256"]!.GetValue<string>().Length);
        // Artifact lists outside hmiEvidence keep their paths.
        Check.Equal(2, standard["readbacks"]![0]!["artifacts"]!.AsObject().Count);
        Check.Equal(false, standard["hmiEvidence"]!.ToJsonString().Contains("C:/artifacts/hmi/s39.xml", StringComparison.Ordinal));
        Check.Equal(full, ChangeResultCompaction.AtLevel(view, "full")!.ToJsonString());
        var summary = ChangeResultCompaction.AtLevel(view, "summary")!;
        Check.Equal(1234, summary["stageTimings"]![0]!["elapsedMs"]!.GetValue<int>());
        Check.Equal(null, summary["stageTimings"]![0]!["startedAtUtc"]);
        Check.Equal("summary", ChangeResultCompaction.DetailLevel(null, false));
        Check.Equal("full", ChangeResultCompaction.DetailLevel(null, true));
        Check.Equal("standard", ChangeResultCompaction.DetailLevel("standard", true));
        try { ChangeResultCompaction.DetailLevel("everything", false); throw new InvalidOperationException("An unknown detail level was accepted."); }
        catch (ArgumentException) { }
        return Task.CompletedTask;
    }

    // tag_set with payload.items: the summary lists every edit although other arrays stop at MaxArray.
    internal static Task TagBatchSummariesListEveryItem()
    {
        int count = ChangeResultCompaction.MaxArray * 3;
        JsonArray Rows(Func<int, JsonNode> row) => new(Enumerable.Range(0, count).Select(row).ToArray());
        var view = new JsonObject
        {
            ["changeId"] = "c3", ["state"] = "prepared", ["previewHash"] = "h3",
            ["preview"] = new JsonObject
            {
                ["kind"] = "tag_set", ["effects"] = new JsonArray(new JsonObject { ["action"] = "tag_set", ["itemCount"] = count }),
                ["items"] = Rows(i => new JsonObject { ["index"] = i, ["tagTableName"] = "Tags", ["memberName"] = "Old" + i,
                    ["attributes"] = new JsonArray(new JsonObject { ["name"] = "Name", ["before"] = "Old" + i, ["after"] = "New" + i }) }),
                ["payload"] = new JsonObject { ["items"] = Rows(i => new JsonObject { ["memberName"] = "Old" + i }) },
            },
        };
        var summary = ChangeResultCompaction.Compact(view)!["preview"]!;
        var items = summary["items"]!.AsArray();
        Check.Equal(count, items.Count);
        Check.Equal("New" + (count - 1), items[count - 1]!["attributes"]![0]!["after"]!.GetValue<string>());
        // The echoed request stays bounded; preview.items is the complete list. Its rows carry no payload here, so the echo stays.
        Check.Equal(ChangeResultCompaction.MaxArray + 1, summary["payload"]!["items"]!.AsArray().Count);
        return Task.CompletedTask;
    }

    internal static Task ChangeStatusJournalsAreSummarized()
    {
        var status = new JsonObject
        {
            ["changeId"] = "c2", ["journalPath"] = "j", ["recoveredFromDisk"] = true,
            ["journal"] = new JsonObject
            {
                ["kind"] = "block_import_xml", ["state"] = "recovery_required", ["previewHash"] = "h2", ["failure"] = "NativePreservationMismatch",
                ["preview"] = new JsonObject { ["kind"] = "block_import_xml", ["payload"] = new JsonObject { ["xml"] = new string('y', 5000) } },
                ["compile"] = new JsonObject { ["errorCount"] = 0, ["warningCount"] = 1 },
            },
        };
        var summary = ChangeResultCompaction.Compact(status)!;
        Check.Equal("recovery_required", summary["state"]!.GetValue<string>());
        Check.Equal("h2", summary["previewHash"]!.GetValue<string>());
        Check.Equal("NativePreservationMismatch", summary["failure"]!.GetValue<string>());
        Check.Equal(5000, summary["preview"]!["payload"]!["xml"]!["characters"]!.GetValue<int>());
        Check.Equal(1, summary["compile"]!["warningCount"]!.GetValue<int>());
        return Task.CompletedTask;
    }

    internal static Task CompileSummariesSayWarningsAreIncomplete()
    {
        // The worker marks every change compile (G-012: TIA compiles changes only); the summary, the standard view and change_status keep the mark.
        var worker = new Newtonsoft.Json.Linq.JObject
        {
            ["errorCount"] = 0, ["warningCount"] = 0, ["compilerSucceeded"] = true,
            ["targets"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["target"] = "/plc/PLC_1", ["state"] = "Success", ["errorCount"] = 0, ["warningCount"] = 0, ["messagesTruncated"] = false, ["messages"] = new Newtonsoft.Json.Linq.JArray() }),
        };
        TiaMcp.Openness.V21.CompilationEvidenceRules.MarkWarningCoverage(worker);
        var view = new JsonObject { ["changeId"] = "c5", ["state"] = "applied", ["journalPath"] = "j", ["preview"] = new JsonObject { ["kind"] = "plc_compile" }, ["compile"] = JsonNode.Parse(worker.ToString()) };
        foreach (var level in ChangeResultCompaction.DetailLevels)
        {
            var compile = ChangeResultCompaction.AtLevel(view.DeepClone(), level)!["compile"]!;
            Check.Equal(false, compile["warningsComplete"]!.GetValue<bool>());
            Check.Equal(TiaMcp.Openness.V21.CompilationEvidenceRules.WarningsNote, compile["warningsNote"]!.GetValue<string>());
            Check.Equal(0, compile["warningCount"]!.GetValue<int>());
        }
        var status = new JsonObject { ["changeId"] = "c5", ["journal"] = new JsonObject { ["state"] = "applied", ["compile"] = JsonNode.Parse(worker.ToString()) } };
        Check.Equal(false, ChangeResultCompaction.Compact(status)!["compile"]!["warningsComplete"]!.GetValue<bool>());
        return Task.CompletedTask;
    }

    internal static Task HmiCompileSummariesCarryTotalsCacheFlagsAndFindingDelta()
    {
        // Worst case the worker can return: 50 owners with 10 long rows per side (ClassicScreenCompileRules.MaxDeltaOwners/MaxDeltaExamples).
        JsonArray Rows(string owner, string side) => new(Enumerable.Range(0, 10).Select(i => (JsonNode)new JsonObject
        {
            ["state"] = "Error", ["description"] = side + " " + i + " " + new string('d', 2000), ["owners"] = new JsonArray(owner, "Item_" + i),
        }).ToArray());
        var owners = new JsonArray(Enumerable.Range(0, 50).Select(i => (JsonNode)new JsonObject
        {
            ["owner"] = i == 49 ? null : "Screen_" + i + new string('n', 500), ["removed"] = 40, ["added"] = 12,
            ["removedFindings"] = Rows("Screen_" + i, "removed"), ["addedFindings"] = Rows("Screen_" + i, "added"),
        }).ToArray());
        var view = new JsonObject
        {
            ["changeId"] = "c3", ["state"] = "failed", ["journalPath"] = "j",
            ["preview"] = new JsonObject { ["kind"] = "hmi_classic_screen_edit" },
            ["compile"] = new JsonObject
            {
                ["errorCount"] = 1000, ["warningCount"] = 0, ["listingCut"] = true, ["messageTotal"] = 3345, ["listingCutNote"] = "window",
                ["retriedAfterPathFailure"] = true, ["retryNote"] = "retried once",
                ["targets"] = new JsonArray(new JsonObject { ["target"] = "/hmi/Runtime", ["errorCount"] = 1000, ["warningCount"] = 0, ["listingCut"] = true, ["messageTotal"] = 3345, ["messages"] = new JsonArray() }),
                ["baseline"] = new JsonObject { ["errorCount"] = 1000, ["warningCount"] = 0, ["cachedAnswer"] = true, ["cachedAnswerNote"] = "may not match a real compile", ["listingCut"] = true, ["messageTotal"] = 3300 },
                ["findingDelta"] = new JsonObject { ["removed"] = 2000, ["added"] = 600, ["ownerCount"] = 75, ["ownersOmitted"] = 25, ["rowsComparable"] = false, ["note"] = "windows", ["owners"] = owners },
            },
        };
        var full = view.ToJsonString();
        var compile = ChangeResultCompaction.Compact(view)!["compile"]!;
        Check.Equal(full, view.ToJsonString());
        Check.Equal(true, compile["listingCut"]!.GetValue<bool>());
        Check.Equal(3345, compile["messageTotal"]!.GetValue<int>());
        Check.Equal(true, compile["retriedAfterPathFailure"]!.GetValue<bool>());
        Check.Equal(3345, compile["targets"]![0]!["messageTotal"]!.GetValue<int>());
        Check.Equal(true, compile["baseline"]!["cachedAnswer"]!.GetValue<bool>());
        Check.Equal(3300, compile["baseline"]!["messageTotal"]!.GetValue<int>());
        var delta = compile["findingDelta"]!;
        Check.Equal(2000, delta["removed"]!.GetValue<int>());
        Check.Equal(false, delta["rowsComparable"]!.GetValue<bool>());
        Check.Equal(ChangeResultCompaction.MaxDeltaOwners, delta["owners"]!.AsArray().Count);
        Check.Equal(75 - ChangeResultCompaction.MaxDeltaOwners, delta["ownersOmitted"]!.GetValue<int>());
        var first = delta["owners"]![0]!;
        Check.Equal(40, first["removed"]!.GetValue<int>());
        Check.Equal(ChangeResultCompaction.MaxDeltaExamples, first["addedFindings"]!.AsArray().Count);
        Check.Equal(ChangeResultCompaction.MaxDeltaText + 3, first["owner"]!.GetValue<string>().Length);
        var row = first["removedFindings"]![0]!;
        Check.Equal(true, row["description"]!.GetValue<string>().StartsWith("removed 0 ddd", StringComparison.Ordinal) && row["description"]!.GetValue<string>().EndsWith("...", StringComparison.Ordinal));
        Check.Equal("Item_0", row["owners"]![1]!.GetValue<string>());
        if (delta.ToJsonString().Length > 20 * 1024) throw new InvalidOperationException("Finding delta is not bounded: " + delta.ToJsonString().Length);
        // A short owner stays a string; an owner-less row stays null.
        var small = ChangeResultCompaction.Compact(new JsonObject { ["changeId"] = "c4", ["compile"] = new JsonObject { ["findingDelta"] = new JsonObject {
            ["removed"] = 1, ["added"] = 0, ["owners"] = new JsonArray(new JsonObject { ["owner"] = "3024_A", ["removed"] = 1, ["added"] = 0 }, new JsonObject { ["owner"] = null }) } } })!;
        Check.Equal("3024_A", small["compile"]!["findingDelta"]!["owners"]![0]!["owner"]!.GetValue<string>());
        Check.Equal(null, small["compile"]!["findingDelta"]!["owners"]![1]!["owner"]);
        Check.Equal(null, small["compile"]!["findingDelta"]!["ownersOmitted"]);
        return Task.CompletedTask;
    }

    internal static Task ScreenBatchesAreSizedAgainstTheBridgeRequest()
    {
        static string Ids(IReadOnlyList<IReadOnlyList<int>> groups) => string.Join("|", groups.Select(g => string.Join(",", g)));
        // Ordered, consecutive groups within the budget; at most eight members; an oversized member stands alone.
        Check.Equal("0,1|2,3|4", Ids(ClassicScreenBatchBudget.Split([4, 5, 6, 3, 9], 10)));
        Check.Equal("0,1,2,3,4,5,6,7|8", Ids(ClassicScreenBatchBudget.Split(Enumerable.Repeat(1L, 9).ToArray(), 100)));
        Check.Equal("0|1|2", Ids(ClassicScreenBatchBudget.Split([3, 20, 3], 10)));
        Check.Equal("", Ids(ClassicScreenBatchBudget.Split([], 10)));
        Check.Equal(true, Throws(() => ClassicScreenBatchBudget.Split([1], 0)));
        Check.Equal(true, Throws(() => ClassicScreenBatchBudget.Split([-1], 10)));

        JsonObject Member(int index, int characters) => new()
        {
            ["target"] = new JsonObject { ["family"] = "classic", ["objectPath"] = "/hmi/screens/S" + index },
            ["xml"] = "<Document>" + new string('x', characters) + "</Document>",
        };
        JsonObject Payload(int count, int characters)
        {
            var first = Member(1, characters);
            first["operation"] = "classic_xml_import";
            first["expectedContentHash"] = new string('a', 64);
            if (count > 1) first["additionalScreens"] = new JsonArray(Enumerable.Range(2, count - 1).Select(i => (JsonNode)Member(i, characters)).ToArray());
            return first;
        }
        // Eight 600 KB screens (about 4.6 MiB) are refused with sizes and an ordered split; nothing reaches the worker.
        var refused = Check.ThrowsAsync<BridgeOperationException>(() => { ClassicScreenBatchBudget.Require(Payload(8, 600_000)); return Task.CompletedTask; }).GetAwaiter().GetResult();
        Check.Equal("ScreenBatchTooLarge", refused.Code);
        var details = JsonNode.Parse(refused.Details!.Value.GetRawText())!;
        Check.Equal(8, details["memberRequestBytes"]!.AsArray().Count);
        var batches = details["suggestedBatches"]!.AsArray().Select(b => b!.AsArray().Select(n => n!.GetValue<int>()).ToArray()).ToArray();
        Check.Equal("1,2,3,4,5,6,7,8", string.Join(",", batches.SelectMany(b => b)));
        Check.Equal(true, batches.Length >= 2);
        foreach (var batch in batches)
        {
            // Every suggested batch fits the bridge request as a payload of its own.
            var members = batch.Select(i => Member(i, 600_000)).ToArray();
            var payload = members[0];
            payload["operation"] = "classic_xml_import";
            payload["expectedContentHash"] = new string('a', 64);
            if (members.Length > 1) payload["additionalScreens"] = new JsonArray(members.Skip(1).Select(m => (JsonNode)m).ToArray());
            ClassicScreenBatchBudget.Require(payload);
            BridgeProtocol.EncodeRequest("fits", "change_prepare", new { kind = "hmi_classic_screen_edit", payload });
        }
        Check.Equal(true, refused.Message.Contains("screens 1-", StringComparison.Ordinal) && refused.Message.Contains("Nothing was prepared", StringComparison.Ordinal));
        // A batch within the budget passes unchanged.
        ClassicScreenBatchBudget.Require(Payload(3, 600_000));
        // One screen above the request on its own is named as such, with no split to follow.
        var lone = Check.ThrowsAsync<BridgeOperationException>(() => { ClassicScreenBatchBudget.Require(Payload(1, 4_200_000)); return Task.CompletedTask; }).GetAwaiter().GetResult();
        Check.Equal(true, lone.Message.Contains("does not fit the request on its own", StringComparison.Ordinal) && !lone.Message.Contains("changes, in this order", StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static (string, string, string) NoUploads(string reference) => throw new BridgeException("InvalidRequest", "No uploads in this test.");

    private static Task Run(Action action) { action(); return Task.CompletedTask; }
    private static Task Run<T>(Func<T> action) { action(); return Task.CompletedTask; }
}
