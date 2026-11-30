using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using TiaMcp.Model;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // Offline over a hashed hmi_classic_screen_capture receipt, like composition: no TIA access, mutation or save.
        // report lists unresolved open-link tag names; rename writes rewritten regular screens and hmi_classic_screen_edit batches.
        private JObject ClassicTagReferences(JObject args)
        {
            string root = ChangeText(args, "artifactDirectory", 4096);
            string mode = ChangeText(args, "mode", 16);
            if (mode != "report" && mode != "rename") throw new BridgeException("InvalidRequest", "mode must be report or rename.");
            string capturePath = RequireScreenRecoveryFile(root, args["capture"] as JObject);
            var manifest = JObject.Parse(File.ReadAllText(capturePath));
            try { ClassicScreenRecoveryRules.RequireManifest(manifest); }
            catch (ArgumentException error) { throw new BridgeException("HmiCaptureIncomplete", error.Message); }
            var tagArtifacts = manifest["tagArtifacts"] as JArray;
            if (manifest.Value<string>("tagCoverage") != "all tables" || tagArtifacts == null || tagArtifacts.Count == 0)
                throw new BridgeException("HmiTagEvidenceIncomplete", "Resolution needs every HMI tag table: capture again without includeTags=false or tagReferences.");
            string hmiPath = manifest["identity"]?.Value<string>("hmiPath") ?? throw new BridgeException("HmiCaptureIncomplete", "The capture has no HMI identity.");
            var screens = ReadClassicScreenDocuments(root, manifest);
            var others = manifest["templateArtifacts"] as JObject;
            var documents = new Dictionary<string, XDocument>(screens, StringComparer.Ordinal);
            if (others != null)
                foreach (var artifact in others.Properties())
                    documents.Add(artifact.Name, _classicDocuments.Read(artifact.Value.Value<string>("sha256"), File.ReadAllBytes(RequireScreenRecoveryFile(root, (JObject)artifact.Value))));
            var tags = ReadClassicTagEvidence(root, tagArtifacts);
            var coverage = new JObject { ["regularScreens"] = screens.Count, ["templatesPopupsSlideins"] = others != null,
                ["templateDocuments"] = others?.Count ?? 0, ["tagTables"] = tagArtifacts.Count, ["nativeTagNames"] = tags.Count };
            string output = Path.Combine(root, "tag-" + mode + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            JObject result;
            try
            {
                if (mode == "report")
                {
                    int limit = args["limit"] == null ? 50 : args["limit"].Type == JTokenType.Integer && args.Value<int>("limit") is int l && l >= 1 && l <= 500 ? l
                        : throw new BridgeException("InvalidRequest", "limit must be an integer from 1 to 500.");
                    result = ClassicTagReferenceRules.Report(documents, hmiPath, tags, limit, out var full);
                    full["capture"] = ChangeArtifact(capturePath); full["coverage"] = coverage.DeepClone();
                    string path = Path.Combine(output, "tag-reference-report.json");
                    File.WriteAllText(path, full.ToString());
                    result["reportArtifact"] = ChangeArtifact(path);
                    result["note"] = "Unresolved names do not resolve against the exported HMI tag tables (structure and array members included). Candidates are suggestions only; rename applies an explicit map you review.";
                }
                else
                {
                    int batchSize = args["maxScreensPerBatch"] == null ? ClassicScreenBatchRules.MaxScreens
                        : args["maxScreensPerBatch"].Type == JTokenType.Integer && args.Value<int>("maxScreensPerBatch") is int b && b >= 1 && b <= ClassicScreenBatchRules.MaxScreens ? b
                        : throw new BridgeException("InvalidRequest", "maxScreensPerBatch must be an integer from 1 to 8.");
                    var selected = args["screenPaths"] == null ? null : new HashSet<string>(ChangeStringArray(args, "screenPaths", 4096, 4096), StringComparer.Ordinal);
                    var sources = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var artifact in ((JObject)manifest["artifacts"]).Properties())
                        sources.Add(artifact.Name, new UTF8Encoding(false, true).GetString(File.ReadAllBytes(RequireScreenRecoveryFile(root, (JObject)artifact.Value))).TrimStart('﻿'));
                    int written = 0;
                    result = ClassicTagReferenceRules.RenamePlan(sources, documents, hmiPath, tags, args["renames"] as JObject, (JObject)manifest["identity"],
                        manifest.Value<string>("contentHash"), batchSize, ClassicTagReferenceRules.RequestByteBudget, (screen, xml) =>
                        {
                            string file = Path.Combine(output, "screen-" + ++written + ".xml");
                            File.WriteAllText(file, xml, new UTF8Encoding(false));
                            return ChangeArtifact(file);
                        }, selected);
                    string path = Path.Combine(output, "tag-rename-plan.json");
                    File.WriteAllText(path, result.ToString());
                    result["planArtifact"] = ChangeArtifact(path);
                    result["expectedContentHash"] = manifest["contentHash"].DeepClone();
                    result["nextStep"] = "Review the rewritten screens, then change_prepare kind hmi_classic_screen_edit with batch 1's payload and change_apply it (checkpointSave, compile and save true). "
                        + "Applying a batch changes the content hash, so run hmi_classic_screen_capture and this rename again with the same map before the next batch; renamed screens drop out. "
                        + "Templates, pop-ups and slide-ins (status noApplyRoute) stay to change by hand.";
                }
            }
            // Per-screen rewrite and preflight refusals are rows of the plan; what escapes is a request the plan cannot take.
            catch (ArgumentException error) { throw new BridgeException("InvalidRequest", error.Message); }
            result["mode"] = mode;
            result["capture"] = ChangeArtifact(capturePath);
            result["coverage"] = coverage;
            result["nativeMutationPerformed"] = false;
            result["runtimeVerified"] = false;
            return result;
        }

        // Screen templates, pop-ups and slide-ins, exported for reference evidence only. They stay outside the regular-screen
        // contentHash, which therefore keeps authorizing hmi_classic_screen_edit.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject CaptureClassicTemplateEvidence(Project project, JObject identity, string directory)
        {
            var target = ResolveHmiTarget(project, identity);
            var hmi = (Siemens.Engineering.Hmi.HmiTarget)target.Software;
            Directory.CreateDirectory(directory);
            var files = new JObject();
            var capture = new HmiPreservationCapture(directory, project.Path.FullName, "classic", target.Path, "template-evidence");
            capture.Capture(() =>
            {
                CaptureClassicEngineeringFolder(hmi.ScreenTemplateFolder, "ScreenTemplates", target.Path + "/screenTemplates", directory, files, capture, 0);
                CaptureClassicEngineeringFolder(hmi.ScreenPopupFolder, "ScreenPopups", target.Path + "/screenPopups", directory, files, capture, 0);
                if (hmi.ScreenSlideinFolder != null)
                    foreach (var slidein in hmi.ScreenSlideinFolder.ScreenSlideins)
                        CaptureHmiArtifact(directory, target.Path + "/screenSlideins/" + Segment(slidein.SlideinType.ToString()), files, capture, f => slidein.Export(f, ExportOptions.WithDefaults));
            }, () => files.Count);
            if (capture.Failure != null) throw new BridgeException("HmiCaptureIncomplete", "Screen templates, pop-ups or slide-ins could not be exported completely.", capture.Failure);
            return files;
        }
    }
}
