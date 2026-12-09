using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using TiaMcp.Model;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // Read-only and scoped: one native export per named Classic tag table, nothing else. No screen export, exclusive access,
        // compile, save or project change. Same artifact shape and directory root as the screen capture's tag evidence, so the
        // existing tag-reference checks read these exports too; tagCoverage is never "all tables", so hmi_classic_tag_references
        // keeps refusing them as complete evidence.
        private JObject ClassicTagTablesRead(JObject args)
        {
            var clock = Stopwatch.StartNew();
            var request = ClassicTagTableRules.ReadRequest(args);
            string root = ChangeText(args, "artifactDirectory", 4096);
            var identity = args["target"] as JObject ?? throw new BridgeException("InvalidRequest", "An exact HMI identity (target) from hmi_inspect section=devices is required.");
            var project = SelectProject(args);
            var discovered = HmiResolveNativeTarget(project, identity);
            if (discovered.Family != "classic")
                throw new BridgeException("TargetIncompatible", "hmi_classic_tag_tables reads Classic HMIs only; for Unified use hmi_inspect section=tags.");
            RequireHmiModule("classic");
            long resolved = clock.ElapsedMilliseconds;
            string directory = Path.Combine(root, "tag-tables-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var exported = ExportClassicTagTables(project, discovered, request, directory);
            long exportedAt = clock.ElapsedMilliseconds;

            int budget = ClassicTagTableRules.MaxMembersPerCall;
            var tables = new JArray();
            foreach (var table in exported)
            {
                var document = HmiPreservationRules.ReadXml(File.ReadAllText(table.Item3.Value<string>("path")));
                tables.Add(new JObject { ["name"] = table.Item1, ["objectPath"] = table.Item2, ["artifact"] = table.Item3,
                    ["tags"] = ClassicTagTableRules.Tags(document, ref budget) });
            }
            var hmiIdentity = HmiIdentity(project, discovered, "hmiDevice", discovered.Path, discovered.Name);
            var coverage = new JArray(tables.Select(t => t["name"]).Distinct());
            string detail = Path.Combine(directory, "tag-tables.json");
            File.WriteAllText(detail, new JObject { ["schemaVersion"] = 1, ["kind"] = "hmiClassicTagTables", ["identity"] = hmiIdentity.DeepClone(),
                ["tagCoverage"] = coverage.DeepClone(), ["tagArtifacts"] = new JArray(tables.Select(t => t["artifact"].DeepClone())),
                ["tables"] = tables }.ToString(Formatting.Indented));
            var inline = ClassicTagTableRules.Inline(tables, request, out bool truncated, out int bytes, out JArray tagsNotFound);
            var result = new JObject { ["identity"] = hmiIdentity, ["tagCoverage"] = coverage, ["tables"] = inline,
                ["truncated"] = truncated, ["inlineBytes"] = bytes, ["maxBytes"] = request.MaxBytes, ["detailArtifact"] = ChangeArtifact(detail) };
            if (tagsNotFound != null) result["tagsNotFound"] = tagsNotFound;
            if (truncated) result["nextStep"] = "Every tag and member is in detailArtifact (artifact_read). Or narrow with tagNames and raise maxBytes (up to "
                + ClassicTagTableRules.MaxInlineBytes + ").";
            result["timing"] = new JObject { ["exports"] = tables.Count, ["resolveMilliseconds"] = resolved,
                ["exportMilliseconds"] = exportedAt - resolved, ["totalMilliseconds"] = clock.ElapsedMilliseconds };
            result["note"] = "Read from the native tag-table exports (the public Classic Tag exposes only Name, Openness gap G-011). Members carry no data type in the export; dataType names the root's type. Artifacts have the shape of the screen capture's tagArtifacts; tagCoverage lists only these tables.";
            result["nativeMutationPerformed"] = false;
            result["runtimeVerified"] = false;
            return result;
        }

        // Names are read and the selection is refused before the first export; then one TagTable.Export per selected table into
        // directory, hashed like the capture's tag evidence (sha256 and the timestamp-normalized contentSha256).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<Tuple<string, string, JObject>> ExportClassicTagTables(Project project, HmiDiscoveredTarget discovered, ClassicTagTableRules.Request request, string directory)
        {
            var hmi = (Siemens.Engineering.Hmi.HmiTarget)discovered.Software;
            var inventory = ClassicTagTables(hmi.TagFolder.TagTables, hmi.TagFolder.Folders, "/tagTables", 0)
                .Select(t => Tuple.Create(t.Item1, t.Item2.Name, t.Item2)).ToList();
            var selected = ClassicTagTableRules.Select(inventory.Select(t => t.Item2).ToList(), request);
            var files = new JObject();
            var capture = new HmiPreservationCapture(directory, project.Path.FullName, "classic", discovered.Path, "tag-tables");
            capture.Capture(() => {
                foreach (int index in selected)
                    CaptureHmiArtifact(directory, discovered.Path + inventory[index].Item1, files, capture, f => inventory[index].Item3.Export(f, ExportOptions.WithDefaults));
            }, () => files.Count);
            if (capture.Failure != null) throw new BridgeException("HmiCaptureIncomplete", "A selected Classic tag table could not be exported.", capture.Failure);
            return selected.Select(i => Tuple.Create(inventory[i].Item2, discovered.Path + inventory[i].Item1, (JObject)files[discovered.Path + inventory[i].Item1])).ToList();
        }
    }
}
