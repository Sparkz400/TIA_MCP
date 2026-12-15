using System;
using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.Library.Types;
using Siemens.Engineering.Library.MasterCopies;
using TiaMcp.Model;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // --hmi-change-qualification <profile>: admits that profile for hmi_classic_import/hmi_external_tag_create only in a project this worker created or retrieved.
        internal string HmiChangeQualificationProfile { get; set; }

        private static bool IsHmiChangeKind(string kind) => kind == "hmi_engineering" || kind == "hmi_text_list_import" || HmiEngineeringRules.IsAdmittedKind(kind);

        // hmi_engineering is closed for every operation; an admitted kind opens only its own operations and Classic import types.
        private JObject HmiEngineeringGate(EngineeringChange change, Project project, string family, string profile, HmiNativeEntry entry)
        {
            string operation = change.Payload.Value<string>("operation");
            return HmiEngineeringRules.IsAdmittedKind(change.Kind)
                ? HmiEngineeringRules.KindGate(change.Kind, family, profile, operation, entry.Native?.GetType().FullName, OwnedQualificationProfile(HmiChangeQualificationProfile, project))
                : HmiEngineeringRules.Gate(family, profile, operation);
        }

        // All entry points are called by the existing change lifecycle. Optional
        // Siemens HMI types occur only inside family methods, never session fields.
        private JObject PrepareHmiEngineeringMutation(EngineeringChange change, Project project)
        {
            if (change.Kind == "hmi_classic_screen_edit" || change.Kind == ClassicImportReuseRules.Kind) _hmiLeaseObservations = new HmiLeaseObservations();
            try { HmiEngineeringRules.RequireRequest(change.Payload); HmiEngineeringRules.RequireKind(change.Kind, change.Payload); }
            catch (ArgumentException ex) { throw new BridgeException("InvalidRequest", ex.Message); }
            var identity = (JObject)change.Payload["target"];
            HmiValidateIdentity(project, identity);
            var discovered = HmiResolveNativeTarget(project, identity);
            var entry = HmiEngineeringObject(project, identity);
            var target = ResolveHmiTarget(project, identity);
            string operation = change.Payload.Value<string>("operation");
            var gate = HmiEngineeringGate(change, project, target.Family, discovered.Profile, entry);
            gate["catalogIdentifier"] = discovered.CatalogIdentifier;
            gate["runtimeVersion"] = discovered.RuntimeVersion;
            gate["nativeAssembly"] = target.Software.GetType().Assembly.FullName;
            change.HmiEvidence = new JObject { ["schemaVersion"] = 1, ["target"] = identity.DeepClone(), ["operation"] = operation,
                ["gate"] = gate, ["runtimeVerified"] = false, ["automaticRetryAllowed"] = false };
            if (change.Kind == "hmi_classic_screen_edit") RequireHmiEngineeringGate(gate, change.HmiEvidence);
            // Capture real native artifacts before rejecting a missing qualification.
            // An incomplete export is useful evidence, never a usable mutation hash.
            change.HmiBeforeManifest = change.Kind == "hmi_classic_screen_edit" || change.Kind == ClassicImportReuseRules.Kind ? ClassicBeforeCapture(change, project, target)
                : CaptureHmiEngineeringScope(change, project, "before");
            change.HmiEvidence["baseline"] = change.HmiBeforeManifest.DeepClone();
            // Refuse a failed capture before any further native reads or target exports.
            RequireHmiScope(change, change.HmiBeforeManifest);
            if (change.Kind == "hmi_classic_screen_edit")
                HmiLeaseRead("screen-content:" + change.Id, () => change.HmiBeforeManifest.Value<string>("contentHash"));
            // The preparation fingerprint takes this capture: same exclusive access, no write in between.
            if (change.Kind == ClassicImportReuseRules.Kind)
                HmiLeaseRead("import-content:" + change.Id, () => change.HmiBeforeManifest.Value<string>("contentHash"));
            RequireHmiEngineeringGate(gate, change.HmiEvidence);
            var native = entry.Native as IEngineeringObject;
            if (native == null) throw new BridgeException("HmiMutationTargetUnsupported", "This HMI object is parsed export content without a qualified native mutation adapter.", change.HmiEvidence);
            var effect = change.Kind == "hmi_classic_screen_edit" ? PrepareClassicScreenBatch(change, project)
                : target.Family == "classic" ? PrepareClassicEngineeringBody(change, target.Software, native) : PrepareUnifiedEngineeringBody(change, project, native);
            change.HmiEvidence["proposedEffect"] = effect;
            // hmi_classic_import also accepts the target object's own hash. The refusal carries the hashes, not the whole baseline (journaled).
            string expected = change.Payload.Value<string>("expectedContentHash"), targetPath = identity.Value<string>("objectPath");
            if (!ClassicImportReuseRules.Matches(change.Kind, change.HmiBeforeManifest, targetPath, expected))
                throw new BridgeException("StaleRevision", "HMI native content changed since inspection; prepare from a fresh complete content capture.",
                    ClassicImportReuseRules.StaleDetails(change.Kind, change.HmiBeforeManifest, targetPath, expected,
                        change.Readbacks.OfType<JObject>().LastOrDefault(r => r.Value<string>("role") == "hmi-before-preservation-manifest")?["artifact"] as JObject, change.Journal));
            return new JObject { ["effects"] = new JArray(effect), ["warnings"] = new JArray("Native compile does not qualify HMI runtime behavior."),
                ["hmiEvidence"] = change.HmiEvidence.DeepClone(), ["compileRequired"] = true, ["saveRequired"] = true,
                ["preservationPolicy"] = change.Kind == "hmi_classic_screen_edit" ? HmiPreservationRules.ClassicScreenPolicy + "; " + HmiPreservationRules.ClassicScreenExportNote : HmiEngineeringRules.TagTableDocumentOperations.Contains(operation)
                    ? "hmi-family-specific-exact-v1; the target's readback ignores DocumentInfo, export-local IDs, formatting, in a tag-table document all-empty multilingual texts and a TIA-derived Length the document omitted (HmiPreservationRules.RequireClassicReadback); every other export Classic export-time DocumentInfo.Created only"
                    : "hmi-family-specific-exact-v1; no PLC normalization; Classic export-time DocumentInfo.Created only" };
        }

        // The "before" capture of a screen edit or Classic import: with --enable-fingerprint-reuse, the copies of a capture this worker
        // kept of the expected content (ClassicScreenReuseRules.CaptureRefusal, CopyRefusal); otherwise, or when that is refused, a fresh
        // capture. With reuse on the result is kept for a later preparation, and the saved state it was taken in is recorded for the
        // admission (ClassicImportReuseRules.DeferredContentHash).
        private JObject ClassicBeforeCapture(EngineeringChange change, Project project, HmiTargetSelection target)
        {
            var savedBefore = ReadSaveState(project);
            string policy = change.Kind == ClassicImportReuseRules.Kind ? ClassicImportPolicy(change, project) : HmiPreservationRules.ClassicScreenPolicy;
            JObject reused = null;
            if (FingerprintReuse)
            {
                var receipt = _classicScreenCapture;
                string refusal = ClassicScreenReuseRules.CaptureRefusal(true, receipt, change.Payload.Value<string>("expectedContentHash"),
                    target.Path, target.Family, _hmiSessionGeneration, savedBefore, change.Kind, change.Payload["target"]?.Value<string>("objectPath"), policy);
                if (refusal == null) reused = MeasureChange(change, "capture-before-reused", () => CopyClassicScreenCapture(change, receipt, out refusal));
                RecordReuse(change, "beforeCapture", refusal, refusal == null ? new JObject { ["source"] = receipt.Operation, ["capturedAtUtc"] = receipt.CapturedAtUtc,
                    ["value"] = ClassicScreenReuseRules.ReusedCaptureReceipt } : null);
            }
            var manifest = reused ?? CaptureHmiEngineeringScope(change, project, "before");
            var savedAfter = ReadSaveState(project);
            if (savedBefore != null && savedBefore.SameSavedStateAs(savedAfter)) change.HmiPreparedSaveState = savedBefore;
            change.HmiPreparedSessionGeneration = _hmiSessionGeneration;
            // A preparation refused for a stale hash, or prepared again, then copies this capture instead of exporting again.
            KeepClassicScreenCapture("change_prepare", manifest, change.Directory, savedBefore, savedAfter, change.Kind, policy);
            return manifest;
        }

        // The scope policy hmi_classic_import captures under (ClassicImportReuseRules.Policy); the native type decides whether the target is a tag table.
        private string ClassicImportPolicy(EngineeringChange change, Project project)
            => ClassicImportReuseRules.Policy(change.HmiBeforeManifest, FingerprintReuse, change.HmiBeforeManifest == null
                && HmiEngineeringRules.TagTableDocumentOperations.Contains(change.Payload.Value<string>("operation"))
                && IsClassicTagTable(HmiEngineeringObject(project, (JObject)change.Payload["target"]).Native));

        // Copies every export of the kept capture into this change (recovery reads only files below the change directory) and
        // checks each copy's SHA-256 and the content hash they reproduce. A failed check removes the copies and refuses the reuse.
        private JObject CopyClassicScreenCapture(EngineeringChange change, ClassicScreenReuseRules.CaptureReceipt receipt, out string refusal)
        {
            string directory = Path.Combine(change.Directory, "hmi-before-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var manifest = (JObject)receipt.Manifest.DeepClone();
            var copied = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                int index = 0;
                foreach (var artifact in ((JObject)manifest["artifacts"]).Properties())
                {
                    string copy = Path.Combine(directory, "native-" + index++ + ".xml");
                    File.Copy(artifact.Value.Value<string>("path"), copy);
                    copied[artifact.Name] = ChangeFileHash(copy);
                    artifact.Value["path"] = copy;
                }
                refusal = ClassicScreenReuseRules.CopyRefusal(manifest, copied);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { refusal = "The kept capture's exports could not be copied: " + error.Message; }
            if (refusal != null)
            {
                try { Directory.Delete(directory, true); } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { /* Unused copies only. */ }
                return null;
            }
            manifest["reusedCapture"] = new JObject { ["operation"] = receipt.Operation, ["capturedAtUtc"] = receipt.CapturedAtUtc, ["sourceDirectory"] = receipt.Directory,
                ["note"] = "Copied from this worker's own capture of the same content hash; the project kept that capture's saved state (same TIA process, path, save time and session generation, no unsaved edits). Every copy was hashed again." };
            string path = Path.Combine(directory, "manifest.json");
            File.WriteAllText(path, manifest.ToString(Formatting.Indented));
            change.Readbacks.Add(new JObject { ["role"] = "hmi-before-preservation-manifest", ["artifact"] = ChangeArtifact(path) });
            return manifest;
        }

        // hmiEvidence.reuse.<evidence>: whether this change used kept evidence and, if not, why. Recorded only with reuse on.
        private void RecordReuse(EngineeringChange change, string evidence, string refusal, JObject detail = null)
        {
            if (!FingerprintReuse || change.HmiEvidence == null) return;
            var reuse = change.HmiEvidence["reuse"] as JObject;
            if (reuse == null) change.HmiEvidence["reuse"] = reuse = new JObject();
            var row = new JObject { ["used"] = refusal == null };
            if (refusal != null) row["reason"] = refusal;
            if (detail != null) foreach (var property in detail.Properties()) row[property.Name] = property.Value.DeepClone();
            reuse[evidence] = row;
        }

        // The last complete screen capture this worker took (ClassicScreenReuseRules.CaptureReceipt); dropped by Execute before
        // every operation outside the capture workflow's reads (ClassicScreenReuseRules.KeepsCapture).
        private ClassicScreenReuseRules.CaptureReceipt _classicScreenCapture;
        // Holds a screen-scope or tag-tables-only capture; a preparation reuses it only under its own scope policy.
        private void KeepClassicScreenCapture(string operation, JObject manifest, string directory, FingerprintSaveState before, FingerprintSaveState after,
            string kind = "hmi_classic_screen_edit", string policy = HmiPreservationRules.ClassicScreenPolicy)
        {
            _classicScreenCapture = null;
            if (!FingerprintReuse || !ClassicScreenReuseRules.Keeps(before, after, manifest, kind, policy)) return;
            _classicScreenCapture = new ClassicScreenReuseRules.CaptureReceipt { ContentHash = manifest.Value<string>("contentHash"),
                HmiPath = manifest.Value<string>("hmiPath"), Family = manifest.Value<string>("family"), SessionGeneration = _hmiSessionGeneration,
                Directory = directory, Operation = operation, CapturedAtUtc = manifest.Value<string>("capturedAtUtc"), SavedState = after, Manifest = (JObject)manifest.DeepClone() };
        }

        private static void RequireHmiEngineeringGate(JObject gate, JObject evidence)
        {
            if (!gate.Value<bool>("available")) throw new BridgeException(gate.Value<string>("reasonCode"), gate.Value<string>("reason"), HmiPreservationRemediation.With(evidence, HmiPreservationRemediation.Gate));
        }

        private JObject CaptureHmiEngineeringScope(EngineeringChange change, Project project, string stage)
            => MeasureChange(change, "capture-" + stage, () => CaptureHmiEngineeringScopeCore(change, project, stage));

        private JObject CaptureHmiEngineeringScopeCore(EngineeringChange change, Project project, string stage)
        {
            if (change.Kind == "hmi_classic_screen_edit") return CaptureClassicScreenEditScope(change, project, stage);
            // Snapshot while the connection is healthy; reporting below never reads Project.
            string projectPath = project.Path.FullName;
            var target = ResolveHmiTarget(project, (JObject)change.Payload["target"]);
            // A Classic tag-table import leaves graphic lists out of its capture (HmiPreservationRules.ClassicTagTablePolicy), or with reuse
            // on captures only the HMI's tag tables (ClassicTagTablesOnlyPolicy); decided from the resolved native object, never from the
            // payload's declared kind, and once the change has a "before" capture from its recorded policy (ClassicImportReuseRules.Policy).
            // classic_tag_table_create names the existing table it creates the new one beside, so it takes the same policy.
            string importPolicy = change.Kind == ClassicImportReuseRules.Kind ? ClassicImportPolicy(change, project) : null;
            if (importPolicy == HmiPreservationRules.ClassicTagTablesOnlyPolicy) return CaptureClassicTagTableScope(change, project, stage);
            bool withoutGraphicLists = importPolicy == HmiPreservationRules.ClassicTagTablePolicy;
            string directory = Path.Combine(change.Directory, "hmi-" + stage + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var artifacts = new JObject();
            var missing = new JArray();
            var capturedTargets = new JArray();
            var typed = new JObject();
            var capture = new HmiPreservationCapture(directory, projectPath, target.Family, target.Path, stage);
            capture.Capture(() =>
            {
                HmiTargetSelection[] targets = null;
                capture.Run("discover-targets", target.Path, null, () => targets = HmiTargets(project).ToArray());
                if (targets.Length > 32) throw new BridgeException("TraversalLimit", "Project-wide HMI preservation capture exceeds 32 native HMI targets.");
                // Check every target before exporting anything, including when a Unified
                // edit shares its project with a Classic HMI containing graphic lists.
                foreach (var current in targets)
                {
                    capturedTargets.Add(HmiTargetView(current));
                    if (current.Family == "classic" && !withoutGraphicLists)
                        capture.Run("classic-graphic-list-admission", current.Path + "/graphicLists", null,
                            () => RequireClassicGraphicListCapture(current));
                }
                int targetIndex = 0;
                foreach (var current in targets)
                {
                    string targetDirectory = Path.Combine(directory, "target-" + ++targetIndex);
                    Directory.CreateDirectory(targetDirectory);
                    capture.Run("capture-target", current.Path, null, () =>
                    {
                        if (current.Family == "classic") CaptureClassicEngineeringScope(current, targetDirectory, artifacts, missing, capture, withoutGraphicLists);
                        else CaptureUnifiedEngineeringScope(current, targetDirectory, artifacts, missing, typed, capture);
                    });
                }
                // Typed node hashes join after all exports so they never count against the native-file export bound.
                foreach (var node in typed.Properties()) artifacts.Add(node.Name, node.Value);
            }, () => artifacts.Count);
            var manifest = capture.Manifest(change.Kind, artifacts, missing, capturedTargets, withoutGraphicLists ? HmiPreservationRules.ClassicTagTablePolicy : null);
            string path = capture.SaveManifest(manifest);
            change.Readbacks.Add(new JObject { ["role"] = "hmi-" + stage + "-preservation-manifest", ["artifact"] = ChangeArtifact(path) });
            return manifest;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsClassicTagTable(object native) => native is Siemens.Engineering.Hmi.Tag.TagTable;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject CaptureClassicScreenEditScope(EngineeringChange change, Project project, string stage)
        {
            string projectPath = project.Path.FullName;
            var target = MeasureChange(change, "capture-" + stage + "-resolve-target", () => ResolveHmiTarget(project, (JObject)change.Payload["target"]));
            if (target.Family != "classic") throw new BridgeException("HmiMutationTargetUnsupported", "The bounded screen workflow requires Classic.");
            string directory = Path.Combine(change.Directory, "hmi-" + stage + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var artifacts = new JObject();
            var capture = new HmiPreservationCapture(directory, projectPath, target.Family, target.Path, stage);
            // With reuse on, the pre-import and "after" captures export only the objects of hmiEvidence.captureScope (ClassicScreenCaptureScope).
            string referenceStage = stage == "after" && change.HmiEvidence?["preImport"] is JObject ? "pre-import" : "before";
            var reference = change.HmiCaptureScope == null || !ClassicScreenCaptureScope.Applies(FingerprintReuse, change.Kind, stage) ? null
                : referenceStage == "pre-import" ? (JObject)change.HmiEvidence["preImport"] : change.HmiBeforeManifest;
            Func<string, JObject> carry = reference == null ? null : (Func<string, JObject>)(identity => ClassicScreenCaptureScope.Carried(change.HmiCaptureScope, reference, identity));
            capture.Capture(() =>
            {
                var hmi = (Siemens.Engineering.Hmi.HmiTarget)target.Software;
                foreach (var screen in ClassicScreens(hmi.ScreenFolder.Screens, hmi.ScreenFolder.Folders, "/screens", 0))
                    CaptureHmiArtifact(directory, target.Path + screen.Item1, artifacts, capture, f => screen.Item2.Export(f, ExportOptions.WithDefaults), carry);
                // Policy v2: templates and pop-ups can be edited too, so they are captured and compared like regular screens.
                CaptureClassicEngineeringFolder(hmi.ScreenTemplateFolder, "ScreenTemplates", target.Path + "/screenTemplates", directory, artifacts, capture, 0, carry);
                CaptureClassicEngineeringFolder(hmi.ScreenPopupFolder, "ScreenPopups", target.Path + "/screenPopups", directory, artifacts, capture, 0, carry);
            }, () => artifacts.Count);
            var manifest = capture.Manifest(change.Kind, artifacts, new JArray(HmiPreservationRules.ClassicScreenExportNote), new JArray(HmiTargetView(target)));
            if (reference != null)
            {
                int exported = artifacts.Properties().Count(p => change.HmiCaptureScope.Contains(p.Name) || reference["artifacts"]?[p.Name] == null);
                manifest["assembled"] = new JObject { ["reference"] = referenceStage, ["exported"] = exported, ["carriedOver"] = artifacts.Count - exported, ["note"] = ClassicScreenCaptureScope.Note };
            }
            string path = capture.SaveManifest(manifest);
            change.Readbacks.Add(new JObject { ["role"] = "hmi-" + stage + "-preservation-manifest", ["artifact"] = ChangeArtifact(path) });
            return manifest;
        }

        // The tag-tables-only scope of a Classic tag-table import (HmiPreservationRules.ClassicTagTablesOnlyPolicy): every tag table of the selected HMI.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject CaptureClassicTagTableScope(EngineeringChange change, Project project, string stage)
        {
            string projectPath = project.Path.FullName;
            var target = MeasureChange(change, "capture-" + stage + "-resolve-target", () => ResolveHmiTarget(project, (JObject)change.Payload["target"]));
            if (target.Family != "classic") throw new BridgeException("HmiMutationTargetUnsupported", "The tag-tables-only scope requires Classic.");
            string directory = Path.Combine(change.Directory, "hmi-" + stage + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var artifacts = new JObject();
            var capture = new HmiPreservationCapture(directory, projectPath, target.Family, target.Path, stage);
            capture.Capture(() =>
            {
                var hmi = (Siemens.Engineering.Hmi.HmiTarget)target.Software;
                foreach (var table in ClassicTagTables(hmi.TagFolder.TagTables, hmi.TagFolder.Folders, "/tagTables", 0))
                    CaptureHmiArtifact(directory, target.Path + table.Item1, artifacts, capture, f => table.Item2.Export(f, ExportOptions.WithDefaults));
            }, () => artifacts.Count);
            var manifest = capture.Manifest(change.Kind, artifacts, new JArray(HmiPreservationRules.ClassicTagTablesOnlyNote), new JArray(HmiTargetView(target)),
                HmiPreservationRules.ClassicTagTablesOnlyPolicy);
            string path = capture.SaveManifest(manifest);
            change.Readbacks.Add(new JObject { ["role"] = "hmi-" + stage + "-preservation-manifest", ["artifact"] = ChangeArtifact(path) });
            return manifest;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RequireClassicGraphicListCapture(HmiTargetSelection target)
        {
            foreach (var list in ((Siemens.Engineering.Hmi.HmiTarget)target.Software).GraphicLists)
                HmiNativeExportSafety.RequireAllowed(HmiNativeExportSafety.ClassicGraphicList, target.Path + "/graphicLists/" + Segment(list.Name));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CaptureClassicEngineeringScope(HmiTargetSelection target, string directory, JObject artifacts, JArray missing, HmiPreservationCapture capture, bool withoutGraphicLists = false)
        {
            var hmi = (Siemens.Engineering.Hmi.HmiTarget)target.Software;
            foreach (var screen in ClassicScreens(hmi.ScreenFolder.Screens, hmi.ScreenFolder.Folders, "/screens", 0))
                CaptureHmiArtifact(directory, target.Path + screen.Item1, artifacts, capture, f => screen.Item2.Export(f, ExportOptions.WithDefaults));
            foreach (var table in ClassicTagTables(hmi.TagFolder.TagTables, hmi.TagFolder.Folders, "/tagTables", 0))
                CaptureHmiArtifact(directory, target.Path + table.Item1, artifacts, capture, f => table.Item2.Export(f, ExportOptions.WithDefaults));
            foreach (var connection in hmi.Connections)
                CaptureHmiArtifact(directory, target.Path + "/connections/" + Segment(connection.Name), artifacts, capture, f => connection.Export(f, ExportOptions.WithDefaults));
            CaptureClassicEngineeringFolder(hmi.ScreenTemplateFolder, "ScreenTemplates", target.Path + "/screenTemplates", directory, artifacts, capture, 0);
            CaptureClassicEngineeringFolder(hmi.ScreenPopupFolder, "ScreenPopups", target.Path + "/screenPopups", directory, artifacts, capture, 0);
            // Slide-ins have no Name or Folders; their SlideinType is the inventory path segment.
            if (hmi.ScreenSlideinFolder != null)
                foreach (var slidein in hmi.ScreenSlideinFolder.ScreenSlideins)
                    CaptureHmiArtifact(directory, target.Path + "/screenSlideins/" + Segment(slidein.SlideinType.ToString()), artifacts, capture, f => slidein.Export(f, ExportOptions.WithDefaults));
            CaptureClassicEngineeringFolder(hmi.VBScriptFolder, "VBScripts", target.Path + "/scripts", directory, artifacts, capture, 0);
            foreach (var cycle in hmi.Cycles)
                CaptureHmiArtifact(directory, target.Path + "/cycles/" + Segment(cycle.Name), artifacts, capture, f => cycle.Export(f, ExportOptions.WithDefaults));
            // Defence in depth: only the tag-table import scope may leave graphic lists out, and it says so in its coverage.
            if (withoutGraphicLists) missing.Add(HmiPreservationRules.ClassicGraphicListExcludedNote);
            else RequireClassicGraphicListCapture(target);
            foreach (var list in hmi.TextLists)
                CaptureHmiArtifact(directory, target.Path + "/textLists/" + Segment(list.Name), artifacts, capture, f => list.Export(f, ExportOptions.WithDefaults));
            if (hmi.ScreenGlobalElements != null)
                CaptureHmiArtifact(directory, target.Path + "/screenGlobalElements", artifacts, capture, f => hmi.ScreenGlobalElements.Export(f, ExportOptions.WithDefaults));
            if (hmi.ScreenOverview != null)
                CaptureHmiArtifact(directory, target.Path + "/screenOverview", artifacts, capture, f => hmi.ScreenOverview.Export(f, ExportOptions.WithDefaults));
            missing.Add(HmiPreservationRules.ClassicExportNote);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CaptureClassicEngineeringFolder(IEngineeringObject folder, string composition, string prefix, string directory, JObject artifacts, HmiPreservationCapture capture, int depth,
            Func<string, JObject> carry = null)
        {
            if (folder == null) return;
            if (depth > 32) throw new BridgeException("TraversalLimit", "Classic preservation folder nesting exceeds 32.");
            foreach (IEngineeringObject native in (IEnumerable)folder.GetComposition(composition))
            {
                string name = native.GetAttribute("Name") as string;
                if (string.IsNullOrWhiteSpace(name)) throw new BridgeException("HmiIdentityUnavailable", "A native preservation object has no exact name.");
                CaptureHmiArtifact(directory, prefix + "/" + Segment(name), artifacts, capture, file =>
                {
                    if (native is Siemens.Engineering.Hmi.Screen.ScreenTemplate template) template.Export(file, ExportOptions.WithDefaults);
                    else if (native is Siemens.Engineering.Hmi.Screen.ScreenPopup popup) popup.Export(file, ExportOptions.WithDefaults);
                    else if (native is Siemens.Engineering.Hmi.RuntimeScripting.VBScript script) script.Export(file, ExportOptions.WithDefaults);
                    else throw new BridgeException("HmiExportUnsupported", "The exact Classic folder member lacks an allowlisted public export route: " + native.GetType().FullName);
                }, carry);
            }
            foreach (IEngineeringObject child in (IEnumerable)folder.GetComposition("Folders"))
            {
                string name = child.GetAttribute("Name") as string;
                if (string.IsNullOrWhiteSpace(name)) throw new BridgeException("HmiIdentityUnavailable", "A native preservation folder has no exact name.");
                CaptureClassicEngineeringFolder(child, composition, prefix + "/folders/" + Segment(name), directory, artifacts, capture, depth + 1, carry);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CaptureUnifiedEngineeringScope(HmiTargetSelection target, string directory, JObject artifacts, JArray missing, JObject typed, HmiPreservationCapture capture)
        {
            var hmi = (Siemens.Engineering.HmiUnified.HmiSoftware)target.Software;
            int count = 0;
            foreach (var table in hmi.TagTables)
            {
                if (++count > 200) throw new BridgeException("TraversalLimit", "HMI preservation export exceeds 200 native tag tables; narrow the profile before mutation.");
                string exported = Path.Combine(directory, "table-" + count);
                Directory.CreateDirectory(exported);
                capture.Run("unified-tag-table-export", target.Path + "/tagTables/" + Segment(table.Name), exported,
                    () => table.Tags.Export(new DirectoryInfo(exported)));
                foreach (string path in Directory.GetFiles(exported, "*", SearchOption.AllDirectories))
                {
                    string relative = path.Substring(exported.Length + 1).Replace('\\', '/');
                    if (HmiPreservationRules.IsExportHelperFile(relative)) continue;
                    AddHmiArtifact(target.Path + "/tagTables/" + Segment(table.Name) + "/export/" + relative, path, artifacts);
                }
            }
            missing.Add(HmiPreservationRules.UnifiedTagTableExportNote);
            // The complete paired text-list export; it re-exports byte-identically (local.hmi.text-list-import.20261029).
            string lists = Path.Combine(directory, "text-lists");
            Directory.CreateDirectory(lists);
            string[] listFiles = null;
            capture.Run("unified-text-list-export", target.Path + "/textListExport", lists,
                () => listFiles = ExportUnifiedTextLists(target.Software, lists));
            foreach (string path in listFiles)
                AddHmiArtifact(target.Path + "/textListExport/" + Path.GetFileName(path), path, artifacts);
            // No Screen.Export exists in V21: compare typed readback of every exposed node instead, keyed by its hmi_inspect path.
            var walk = new HmiModelWalk(new ScanBudget(Math.Max(0, 45000 - typed.Count)));
            capture.Run("unified-model-readback", target.Path, null, () => walk.Capture(hmi, target.Path, HmiModelRoots));
            if (walk.Budget.Truncated) throw new BridgeException("TraversalLimit", "Unified typed preservation readback exceeds 45000 model nodes or 32 composition levels; no truncated scope authorizes mutation.");
            string model = Path.Combine(directory, "typed-model.json");
            File.WriteAllText(model, new JArray(walk.Nodes.Select(n => n.Row)).ToString(Formatting.None));
            if (new FileInfo(model).Length > 64L * 1024 * 1024) throw new BridgeException("TraversalLimit", "Unified typed preservation readback exceeds 64 MiB; no truncated scope authorizes mutation.");
            foreach (var node in walk.Nodes)
            {
                string path = node.Row.Value<string>("path");
                if (typed[path] != null || artifacts[path] != null) throw new BridgeException("AmbiguousTarget", "Duplicate exact HMI typed-readback identity: " + path);
                typed[path] = new JObject { ["sha256"] = HmiPreservationRules.Hash(node.Row.ToString(Formatting.None)), ["source"] = "typedReadback" };
            }
            if (walk.ErrorCount > 0) missing.Add(walk.ErrorCount + " Unified typed attribute read(s) failed; their readError markers are compared, their values are not. See typed-model.json.");
            missing.Add(HmiPreservationRules.UnifiedTypedReadbackNote);
        }

        // carry: an assembled capture's entry kept from its reference capture instead of an export (ClassicScreenCaptureScope.Carried).
        private static void CaptureHmiArtifact(string directory, string identity, JObject artifacts, HmiPreservationCapture capture, Action<FileInfo> exporter, Func<string, JObject> carry = null)
        {
            if (artifacts.Count >= HmiPreservationBudget.MaxArtifacts) throw new BridgeException("TraversalLimit", HmiPreservationBudget.LimitMessage);
            if (carry?.Invoke(identity) is JObject carried)
            {
                if (artifacts.Property(identity, StringComparison.Ordinal) != null) throw new BridgeException("AmbiguousTarget", "Duplicate exact HMI export identity: " + identity);
                artifacts.Add(identity, carried);
                return;
            }
            string path = Path.Combine(directory, "native-" + artifacts.Count + ".xml");
            capture.Run("classic-export", identity, path, () =>
            {
                exporter(new FileInfo(path));
                AddHmiArtifact(identity, path, artifacts);
            });
        }

        private static void AddHmiArtifact(string identity, string path, JObject artifacts)
        {
            if (artifacts.Property(identity, StringComparison.Ordinal) != null) throw new BridgeException("AmbiguousTarget", "Duplicate exact HMI export identity: " + identity);
            if (!File.Exists(path)) throw new BridgeException("HmiExportUnavailable", "The native export did not create its expected artifact.");
            long bytes = new FileInfo(path).Length;
            if (!HmiPreservationBudget.AllowsAddition(artifacts.Count, artifacts.Properties().Sum(p => p.Value.Value<long>("bytes")), bytes))
                throw new BridgeException("TraversalLimit", HmiPreservationBudget.LimitMessage);
            var artifact = new JObject { ["path"] = path, ["bytes"] = bytes, ["sha256"] = ChangeFileHash(path) };
            if (path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                var xml = HmiPreservationRules.ReadXml(File.ReadAllText(path));
                if (xml.Root?.Name == System.Xml.Linq.XName.Get("Document") && xml.Descendants().Any(e => e.Name.LocalName.StartsWith("Hmi.", StringComparison.Ordinal)))
                {
                    // The document parsed above, not a second read and parse of the same file (a capture holds up to 2048 of them).
                    artifact["contentSha256"] = HmiPreservationRules.ClassicContentHash(xml);
                    artifact["normalization"] = "Classic-only /Document/DocumentInfo/Created export timestamp; no content fields removed";
                }
            }
            artifacts.Add(identity, artifact);
        }

        // The capture requirement of the change's kind: complete for hmi_engineering, only its standing notes (HmiEngineeringRules.StandingNotes) otherwise.
        private static void RequireHmiScope(EngineeringChange change, JObject manifest)
        {
            if (manifest?["nativeFailure"] is JObject failure)
                throw new BridgeException("HmiPreservationUnavailable", "HMI preservation capture failed: " + failure.Value<string>("message"), HmiPreservationRemediation.With(manifest, HmiPreservationRemediation.CaptureFailed));
            if (HmiEngineeringRules.StandingNotes(change.Kind) == null) { RequireHmiCompleteScope(manifest); return; }
            if (!HmiEngineeringRules.ScopeAccepted(change.Kind, manifest) || manifest.Value<string>("contentHash") != manifest.Value<string>("observedArtifactsHash"))
                throw new BridgeException("HmiPreservationUnavailable", "The capture has coverage gaps beyond the standing notes of " + change.Kind + " (typed read errors, a capture failure or an HMI of the other family); no " + change.Kind + " change is authorized.", HmiPreservationRemediation.With(manifest, HmiPreservationRemediation.CoverageGaps));
        }

        private static void RequireHmiCompleteScope(JObject manifest)
        {
            if (manifest == null || !manifest.Value<bool>("complete") || string.IsNullOrWhiteSpace(manifest.Value<string>("contentHash")))
                throw new BridgeException("HmiPreservationUnavailable", "Complete family-specific native preservation coverage is required; partial exports and metadata cannot authorize an HMI change.", HmiPreservationRemediation.With(manifest, HmiPreservationRemediation.CompleteCoverage));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject PrepareClassicEngineeringBody(EngineeringChange change, Siemens.Engineering.HW.Software software, IEngineeringObject native)
        {
            if (change.Payload.Value<string>("operation") == "classic_xml_import") return PrepareClassicXmlImport(change, software, native);
            if (change.Payload.Value<string>("operation") == "classic_tag_table_create") return PrepareClassicTagTableCreate(change, software, native);
            if (change.Payload.Value<string>("operation") == ClassicTagAddRules.Operation) return PrepareClassicTagAdd(change, software, native);
            if (change.Payload.Value<string>("operation") != "scalar_property_set" || !(native is Siemens.Engineering.Hmi.Screen.Screen screen))
                throw new BridgeException("HmiOperationUnsupported", "Classic only has the export-preserving screen BackColor scalar candidate and whole-object classic_xml_import; typed item/tag creation/placement/binding adapters are unavailable.", change.HmiEvidence);
            HmiLibraryLink.RequireNoLink(screen);
            string before = Path.Combine(change.Directory, "hmi-classic-before.xml");
            screen.Export(new FileInfo(before), ExportOptions.WithDefaults);
            var document = HmiPreservationRules.ReadXml(File.ReadAllText(before));
            var owners = document.Descendants("Hmi.Screen.Screen").Where(e => e.Element("AttributeList")?.Element("Name")?.Value == screen.Name).ToArray();
            if (owners.Length != 1) throw new BridgeException("HmiExportUnsupported", "Native screen export cannot establish a unique exported root; no guessed XML mutation is allowed.");
            string value = ((JObject)change.Payload["properties"]).Value<string>("BackColor");
            string observed = owners[0].Element("AttributeList")?.Element("BackColor")?.Value;
            var expected = HmiPreservationRules.PatchClassicScalar(document, "Hmi.Screen.Screen", (string)owners[0].Attribute("ID"), "BackColor", observed, value);
            change.InputPath = Path.Combine(change.Directory, "hmi-classic-expected.xml");
            HmiPreservationRules.WriteXml(expected, change.InputPath);
            change.InputHash = ChangeFileHash(change.InputPath);
            change.Backups.Add(new JObject { ["role"] = "hmi-classic-before", ["artifact"] = ChangeArtifact(before) });
            return new JObject { ["objectPath"] = change.Payload["target"]["objectPath"].DeepClone(), ["property"] = "BackColor", ["before"] = observed, ["after"] = value };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject PrepareUnifiedEngineeringBody(EngineeringChange change, Project project, IEngineeringObject native)
        {
            var payload = change.Payload;
            string operation = payload.Value<string>("operation");
            var result = new JObject { ["operation"] = operation, ["objectPath"] = payload["target"]["objectPath"].DeepClone() };
            if (operation == "tag_create")
            {
                var table = native as Siemens.Engineering.HmiUnified.HmiTags.HmiTagTable ?? throw new BridgeException("HmiTargetMismatch", "tag_create requires an exact native Unified tag-table identity.");
                var target = ResolveHmiTarget(project, (JObject)payload["target"]);
                var hmi = (Siemens.Engineering.HmiUnified.HmiSoftware)target.Software;
                if (hmi.Tags.Find(payload.Value<string>("name")) != null) throw new BridgeException("HmiNameConflict", "The requested tag already exists in the HMI namespace.");
                result["name"] = payload["name"].DeepClone(); result["dataType"] = payload["dataType"].DeepClone(); result["scope"] = "internal";
                return result;
            }
            if (operation == "external_tag_create")
            {
                if (!(native is Siemens.Engineering.HmiUnified.HmiTags.HmiTagTable)) throw new BridgeException("HmiTargetMismatch", "external_tag_create requires an exact native Unified tag-table identity.");
                var hmi = (Siemens.Engineering.HmiUnified.HmiSoftware)ResolveHmiTarget(project, (JObject)payload["target"]).Software;
                if (hmi.Tags.Find(payload.Value<string>("name")) != null) throw new BridgeException("HmiNameConflict", "The requested tag already exists in the HMI namespace.");
                var connection = HmiResolveNativeObject(project, (JObject)payload["connection"]).Native as Siemens.Engineering.HmiUnified.HmiConnections.HmiConnection
                    ?? throw new BridgeException("DependencyUnresolved", "The connection identity is not an exact native Unified HMI connection.");
                var ownership = new JObject { ["connection"] = connection.Name };
                var plc = HmiProveIntegratedOwner(project, HmiResolveNativeTarget(project, (JObject)payload["target"]), connection.Name, ownership);
                var identity = (JObject)payload["plcTag"];
                // A global DB member uses the natively observed dotted spelling (DB.Member) and its exported declaration type.
                var declaration = identity.Value<string>("kind") == "block" ? HmiDbMemberByIdentity(project, plc, identity, change.Directory) : null;
                var rootTag = declaration == null ? HmiRootPlcTag(project, plc, identity) : null;
                string spelling = declaration?.Value<string>("plcTag") ?? rootTag.Name, plcDataType = declaration?.Value<string>("dataType") ?? rootTag.DataTypeName;
                if (!HmiScalarTypesAgree(payload.Value<string>("dataType"), plcDataType))
                    throw new BridgeException("TargetIncompatible", "The requested HMI data type does not exactly match the PLC declaration type; implicit conversions are not inferred.",
                        new JObject { ["requested"] = payload["dataType"].DeepClone(), ["plcDataType"] = plcDataType });
                result["name"] = payload["name"].DeepClone(); result["dataType"] = payload["dataType"].DeepClone(); result["scope"] = "external";
                result["connection"] = connection.Name; result["plcTag"] = spelling; result["plcName"] = plc.Software.Name; result["plcPath"] = plc.Path;
                result["plcDataType"] = plcDataType; result["plcDeclaration"] = declaration; result["accessMode"] = "SymbolicAccess"; result["connectionOwnership"] = ownership;
                return result;
            }
            if (operation == "connection_create")
            {
                var hmi = native as Siemens.Engineering.HmiUnified.HmiSoftware ?? throw new BridgeException("HmiTargetMismatch", "connection_create requires the exact native Unified HMI software identity (kind hmiDevice).");
                if (hmi.Connections.Find(payload.Value<string>("name")) != null) throw new BridgeException("HmiNameConflict", "The requested connection already exists in this HMI.");
                // Partner/Station/Node are read-only in V21; the partner comes only from the native endpoint pair of this name.
                var ownership = new JObject();
                var plc = HmiProveIntegratedOwner(project, HmiResolveNativeTarget(project, (JObject)payload["target"]), payload.Value<string>("name"), ownership);
                result["name"] = payload["name"].DeepClone(); result["createdPath"] = HmiCreatedPath(payload);
                result["plcName"] = plc.Software.Name; result["plcPath"] = plc.Path; result["connectionOwnership"] = ownership;
                return result;
            }
            if (operation == "object_create")
            {
                var hmi = native as Siemens.Engineering.HmiUnified.HmiSoftware ?? throw new BridgeException("HmiTargetMismatch", "object_create requires the exact native Unified HMI software identity (kind hmiDevice).");
                string composition = payload.Value<string>("composition");
                if (UnifiedCompositionObject(hmi, composition, payload.Value<string>("name"), false) != null) throw new BridgeException("HmiNameConflict", "The requested object already exists in " + composition + ".");
                var type = composition == "DiscreteAlarms" ? typeof(Siemens.Engineering.HmiUnified.HmiAlarm.HmiDiscreteAlarm) : composition == "AnalogAlarms" ? typeof(Siemens.Engineering.HmiUnified.HmiAlarm.HmiAnalogAlarm)
                    : composition == "DataLogs" ? typeof(Siemens.Engineering.HmiUnified.HmiLogging.HmiDataLog) : typeof(Siemens.Engineering.HmiUnified.HmiLogging.HmiAlarmLog);
                HmiTypedValues(type, null, payload["properties"] as JObject);
                HmiRequireReferences(hmi, payload["properties"] as JObject);
                result["composition"] = composition; result["name"] = payload["name"].DeepClone(); result["createdPath"] = HmiCreatedPath(payload);
                result["properties"] = payload["properties"]?.DeepClone();
                return result;
            }
            if (operation == "object_properties_set")
            {
                string family = UnifiedObjectFamily(native) ?? throw new BridgeException("HmiTargetMismatch", "object_properties_set requires an exact native discrete/analog alarm, data/alarm log or the runtime settings.");
                var properties = (JObject)payload["properties"];
                var outside = properties.Properties().FirstOrDefault(p => !HmiEngineeringRules.FamilyProperties[family].Contains(p.Name, StringComparer.Ordinal));
                if (outside != null) throw new BridgeException("InvalidRequest", "Property is outside the " + family + " allowlist: " + outside.Name);
                result["family"] = family; result["before"] = HmiTypedValues(native.GetType(), native, properties); result["after"] = properties.DeepClone();
                HmiRequireReferences((Siemens.Engineering.HmiUnified.HmiSoftware)ResolveHmiTarget(project, (JObject)payload["target"]).Software, properties);
                return result;
            }
            if (operation == "screen_create")
            {
                var hmi = native as Siemens.Engineering.HmiUnified.HmiSoftware ?? throw new BridgeException("HmiTargetMismatch", "screen_create requires the exact native Unified HMI software identity (kind hmiDevice).");
                if (hmi.Screens.Find(payload.Value<string>("name")) != null) throw new BridgeException("HmiNameConflict", "The requested screen already exists in this HMI.");
                var size = (JObject)payload["properties"];
                HmiTypedValues(typeof(Siemens.Engineering.HmiUnified.UI.Screens.HmiScreen), null, size);
                // No device-resolution table is guessed: the size is copied from an existing top-level screen.
                if (!hmi.Screens.Any(s => s.Width == size.Value<long>("Width") && s.Height == size.Value<long>("Height")))
                    throw new BridgeException("DependencyUnresolved", "Width and Height must equal the size of an existing top-level screen of this HMI.", size);
                result["name"] = payload["name"].DeepClone(); result["createdPath"] = HmiCreatedPath(payload); result["properties"] = size.DeepClone();
                return result;
            }
            if (operation == "item_create")
            {
                var screen = native as Siemens.Engineering.HmiUnified.UI.Screens.HmiScreen ?? throw new BridgeException("HmiTargetMismatch", "item_create requires an exact native Unified screen identity (kind hmiScreen).");
                if (screen.ScreenItems.Find(payload.Value<string>("name")) != null) throw new BridgeException("HmiNameConflict", "The requested item already exists on this screen.");
                var rectangle = (JObject)payload["placement"];
                try { HmiRecipeRules.RequirePlacement(rectangle.Value<long>("left"), rectangle.Value<long>("top"), rectangle.Value<long>("width"), rectangle.Value<long>("height"), screen.Width, screen.Height); }
                catch (ArgumentException error) { throw new BridgeException("InvalidRequest", error.Message, new JObject { ["placement"] = rectangle.DeepClone(), ["screenWidth"] = screen.Width, ["screenHeight"] = screen.Height }); }
                result["itemType"] = payload["itemType"].DeepClone(); result["name"] = payload["name"].DeepClone(); result["placement"] = rectangle.DeepClone();
                result["screenSize"] = new JObject { ["width"] = screen.Width, ["height"] = screen.Height }; result["createdPath"] = HmiCreatedPath(payload);
                return result;
            }
            if (operation == "event_handler_set")
            {
                if (HmiEventHandler(native, payload.Value<string>("eventType"), false) != null)
                    throw new BridgeException("HmiNameConflict", "The object already handles this event; existing handlers and their scripts are never replaced.");
                string script = HmiEngineeringRules.NativeScriptText(payload.Value<string>("script"));
                result["eventType"] = payload["eventType"].DeepClone(); result["createdPath"] = HmiCreatedPath(payload);
                result["script"] = new JObject { ["sha256"] = HmiPreservationRules.Hash(script), ["length"] = script.Length, ["lineEnds"] = "CRLF", ["executed"] = false };
                return result;
            }
            var item = native as Siemens.Engineering.HmiUnified.UI.Base.HmiScreenItemBase ?? throw new BridgeException("HmiTargetMismatch", "The operation requires an exact native Unified screen-item identity.");
            if (operation == "scalar_property_set" || operation == "item_properties_set")
            {
                var before = new JObject();
                foreach (var property in ((JObject)payload["properties"]).Properties())
                {
                    object value = native.GetAttribute(property.Name);
                    ConvertChangeValue(property.Value, value?.GetType() ?? throw new BridgeException("HmiAttributeUnavailable", "Native scalar attribute has no readable type."));
                    before[property.Name] = ChangeScalar(value);
                }
                result["before"] = before; result["after"] = payload["properties"].DeepClone();
            }
            else if (operation == "dynamization_set")
            {
                var binding = (JObject)payload["bindings"][0];
                string property = binding.Value<string>("property");
                HmiTypedSetter(item.GetType(), property);
                if (item.Dynamizations.Find(property) != null) throw new BridgeException("HmiNameConflict", "The item already has a dynamization of this property; existing dynamizations are never replaced.");
                var tag = HmiResolveNativeObject(project, (JObject)binding["tagIdentity"]).Native as Siemens.Engineering.HmiUnified.HmiTags.HmiTag
                    ?? throw new BridgeException("DependencyUnresolved", "Dynamization target is not an exact native HMI tag.");
                HmiRecipeRules.RequireTypeCompatibility(binding.Value<string>("dataType"), tag.DataType);
                if (HmiInternalTag(project, (JObject)payload["target"], tag)) result["tagScope"] = new JObject { ["scope"] = "internal", ["nativeConnectionLabel"] = tag.Connection };
                else result["plcBackedTag"] = HmiProvePlcBackedTag(project, (JObject)payload["target"], tag.DataType, tag.Connection, tag.PlcTag, tag.AccessMode.ToString(), tag.PlcName, change.Directory);
                result["property"] = property; result["tag"] = tag.Name; result["dataType"] = tag.DataType; result["createdPath"] = HmiCreatedPath(payload);
            }
            else
            {
                var container = item as Siemens.Engineering.HmiUnified.UI.Controls.HmiFaceplateContainer ?? throw new BridgeException("HmiTargetMismatch", "Placement and interface bindings currently require an existing native Unified faceplate container.");
                if (operation == "item_place")
                {
                    var screen = container.Parent as Siemens.Engineering.HmiUnified.UI.Screens.HmiScreen;
                    if (screen == null) throw new BridgeException("HmiDestinationUnsupported", "Nested placement requires its own native container coordinate qualification.");
                    var rectangle = (JObject)payload["placement"];
                    HmiRecipeRules.RequirePlacement(rectangle.Value<long>("left"), rectangle.Value<long>("top"), rectangle.Value<long>("width"), rectangle.Value<long>("height"), screen.Width, screen.Height);
                    result["before"] = new JObject { ["left"] = container.Left, ["top"] = container.Top, ["width"] = container.Width, ["height"] = container.Height };
                    result["after"] = rectangle.DeepClone();
                }
                else
                {
                    var plcBacked = new JObject();
                    foreach (JObject binding in (JArray)payload["bindings"])
                    {
                        var property = container.Interface.Find(binding.Value<string>("property")) ?? throw new BridgeException("DependencyUnresolved", "The exact native faceplate interface property does not exist.");
                        if (operation == "existing_binding_set" && !JToken.DeepEquals(ChangeScalar(property.Value), binding["expectedValue"]))
                            throw new BridgeException("StaleRevision", "The existing native interface binding changed.");
                        var tag = HmiResolveNativeObject(project, (JObject)binding["tagIdentity"]).Native as Siemens.Engineering.HmiUnified.HmiTags.HmiTag
                            ?? throw new BridgeException("DependencyUnresolved", "Binding target is not an exact native HMI tag.");
                        HmiRecipeRules.RequireTypeCompatibility(binding.Value<string>("dataType"), tag.DataType);
                        if (!HmiInternalTag(project, (JObject)payload["target"], tag))
                            plcBacked[binding.Value<string>("property")] = HmiProvePlcBackedTag(project, (JObject)payload["target"], tag.DataType, tag.Connection, tag.PlcTag, tag.AccessMode.ToString(), tag.PlcName, change.Directory);
                    }
                    result["bindings"] = payload["bindings"].DeepClone();
                    if (plcBacked.Count > 0) result["plcBackedTags"] = plcBacked;
                    result["interfaceTypeCoverage"] = "Native interface type compatibility still requires independent exact-profile qualification; requested dataType only verifies the resolved HMI tag.";
                }
            }
            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool HmiInternalTag(Project project, JObject target, Siemens.Engineering.HmiUnified.HmiTags.HmiTag tag)
        {
            var hmi = (Siemens.Engineering.HmiUnified.HmiSoftware)ResolveHmiTarget(project, target).Software;
            return HmiRecipeRules.IsInternalTag(tag.PlcTag, tag.Address, !string.IsNullOrEmpty(tag.Connection) && hmi.Connections.Find(tag.Connection) != null);
        }

        private void ApplyHmiEngineeringMutation(EngineeringChange change, Project project)
        {
            // Recompute the gate on the server at apply; never trust the serialized
            // preview, a client qualification flag, or a persisted availability bit.
            HmiDiscoveredTarget target = null; HmiNativeEntry entry = null;
            MeasureChange(change, "resolve-hmi-target", () => {
                target = HmiResolveNativeTarget(project, (JObject)change.Payload["target"]);
                entry = HmiEngineeringObject(project, (JObject)change.Payload["target"]);
                return true;
            });
            RequireHmiEngineeringGate(HmiEngineeringGate(change, project, target.Family, target.Profile, entry), change.HmiEvidence);
            RequireHmiScope(change, change.HmiBeforeManifest);
            if (HmiEngineeringRules.IsAdmittedKind(change.Kind))
            {
                bool screenEdit = change.Kind == "hmi_classic_screen_edit";
                // With reuse on, a screen edit's baseline may be the final compile of the change that last saved this project.
                var reusedBaseline = screenEdit ? ReusableBaselineCompile(change, project) : null;
                // As the text list: the compile before the write is the reference for unchanged compiler problems,
                // and preservation compares with the compiled state, so compiler effects are never attributed to the write.
                change.HmiEvidence["baselineCompile"] = reusedBaseline ?? CompileHmiEngineeringChange(change, project);
                if (reusedBaseline != null) { change.Stages.Add(ClassicScreenReuseRules.BaselineReusedStage); WriteChangeJournal(change); }
                else if (screenEdit && ClassicScreenCompileRules.IsTransientPathFailure(change.HmiEvidence["baselineCompile"] as JObject))
                {
                    // Retry compilation once only, before dispatching any screen import,
                    // after proving that the failed compiler left the screen scope intact.
                    var unchanged = CaptureHmiEngineeringScope(change, project, "compile-retry");
                    ClassicScreenRecoveryRules.RequireRestoredScope(change.HmiBeforeManifest, unchanged);
                    change.HmiEvidence["baselineCompileFirstAttempt"] = change.HmiEvidence["baselineCompile"].DeepClone();
                    change.Stages.Add("hmi_baseline_compile_retry"); WriteChangeJournal(change);
                    change.HmiEvidence["baselineCompile"] = CompileHmiEngineeringChange(change, project);
                }
                if (screenEdit && !ClassicScreenCompileRules.Completed(change.HmiEvidence["baselineCompile"] as JObject))
                    throw new BridgeException("BaselineCompileUnavailable", "The compiler did not return complete recognized diagnostics. No candidate was imported; inspect baselineCompile.");
                bool skippedGeneration = reusedBaseline == null && ClassicScreenCompileRules.SkippedGeneration(change.HmiEvidence["baselineCompile"] as JObject);
                // With reuse on, the pre-import and "after" captures export only the edited objects and the objects naming them.
                if (screenEdit && FingerprintReuse)
                {
                    var scope = ClassicScreenCaptureScope.Objects(change.HmiScreenMembers.Select(m => m.Payload["target"].Value<string>("objectPath")),
                        ClassicScreenCompileRules.EditedScreenNames(change.Payload), change.HmiBeforeManifest, File.ReadAllText);
                    change.HmiCaptureScope = new HashSet<string>(scope.Select(row => row.Value<string>("path")), StringComparer.Ordinal);
                    change.HmiEvidence["captureScope"] = new JObject { ["objects"] = scope, ["note"] = ClassicScreenCaptureScope.Note };
                }
                // With reuse on, an unchanged project whose baseline generated nothing keeps the prepare capture as its reference.
                string captureNeeded = screenEdit ? ClassicScreenReuseRules.PreImportRefusal(FingerprintReuse, change.HmiEvidence.Value<string>("admissionContentProof"),
                    reusedBaseline != null, skippedGeneration, change.HmiEvidence["baselineCompileFirstAttempt"] != null, change.SaveStateBeforeCheckpoint, ReadSaveState(project)) : "";
                if (screenEdit) RecordReuse(change, "preImportCapture", captureNeeded, captureNeeded == null ? new JObject { ["value"] = ClassicScreenReuseRules.SkippedPreImport,
                    ["reference"] = "before", ["note"] = ClassicScreenReuseRules.PreImportSkipNote } : null);
                if (captureNeeded == null)
                {
                    // Settled by the save state, not by a capture: say so instead of leaving "deferred-to-pre-import".
                    change.HmiEvidence["admissionContentProof"] = ClassicScreenReuseRules.SaveStateProof;
                    change.Stages.Add(ClassicScreenReuseRules.PreImportSkippedStage);
                }
                else
                {
                    var compiled = CaptureHmiEngineeringScope(change, project, "pre-import");
                    RequireHmiScope(change, compiled);
                    change.HmiEvidence["preImport"] = compiled;
                    change.HmiEvidence["baselineCompileChangedCapture"] = compiled.Value<string>("contentHash") != change.HmiBeforeManifest.Value<string>("contentHash");
                    // A deferred admission proves the prepared content here, before any import. preImport is already set,
                    // so the failure path proves the scope untouched against this capture and reports not_applied.
                    string stale = screenEdit ? ClassicScreenAdmissionRules.PreImportStaleReason(change.HmiEvidence.Value<string>("admissionContentProof"),
                        change.HmiBeforeManifest.Value<string>("contentHash"), compiled.Value<string>("contentHash"))
                        : change.Kind == ClassicImportReuseRules.Kind ? ClassicImportReuseRules.PreImportStaleReason(change.HmiEvidence.Value<string>("admissionContentProof"),
                            change.HmiBeforeManifest.Value<string>("contentHash"), compiled.Value<string>("contentHash")) : null;
                    if (stale != null) throw new BridgeException("StaleRevision", stale);
                }
                // Recorded, not refused: such a baseline is a valid diagnostics reference but did not exercise the generator.
                // A reused baseline ran no compile at all; hmiEvidence.reuse.baselineCompile says so instead.
                if (screenEdit && reusedBaseline == null) change.HmiEvidence["baselineCompileSkippedGeneration"] = skippedGeneration;
                if (reusedBaseline == null) change.Stages.Add("hmi_baseline_compiled");
                WriteChangeJournal(change);
                change.Stages.Add("hmi_native_write_started");
                WriteChangeJournal(change);
            }
            InvalidateHmiObservations();
            if (change.Kind == "hmi_classic_screen_edit") ApplyClassicScreenBatch(change, project);
            else if (target.Family == "classic") ApplyClassicEngineeringBody(change, target.Software, (IEngineeringObject)entry.Native);
            else ApplyUnifiedEngineeringBody(change, project, (IEngineeringObject)entry.Native);
            change.Stages.Add("hmi_precise_readback_verified");
        }

        // With reuse on: the final compile of the applied screen edit this worker last left the project with, when the project is
        // unchanged since (ClassicScreenReuseRules.BaselineRefusal); otherwise null and the baseline compiles as before.
        private JObject ReusableBaselineCompile(EngineeringChange change, Project project)
        {
            if (!FingerprintReuse) return null;
            _toolLeftSaveStates.TryGetValue(project.Path?.FullName ?? "", out var left);
            var previous = left?.Source == "change_apply" && left.ChangeId != null && _changes.TryGetValue(left.ChangeId, out var found) ? found : null;
            var applied = previous == null ? null : new ClassicScreenReuseRules.AppliedChange { ChangeId = previous.Id, Kind = previous.Kind, State = previous.State,
                HmiPath = previous.Payload?["target"]?.Value<string>("hmiPath"), Family = previous.Payload?["target"]?.Value<string>("family"),
                SessionGeneration = previous.AppliedHmiSessionGeneration, Compilation = previous.Compilation, LeftState = left.State };
            var target = (JObject)change.Payload["target"];
            string refusal = ClassicScreenReuseRules.BaselineRefusal(true, applied, left?.ChangeId, target.Value<string>("hmiPath"), target.Value<string>("family"),
                _hmiSessionGeneration, change.SaveStateBeforeCheckpoint, ReadSaveState(project));
            RecordReuse(change, "baselineCompile", refusal, refusal == null ? new JObject { ["value"] = ClassicScreenReuseRules.ReusedFinalCompile, ["fromChangeId"] = previous.Id } : null);
            return refusal == null ? ClassicScreenReuseRules.ReusedBaseline(applied) : null;
        }

        // The compile after a screen import ended with the exact path failure: the compiler could not run, which says nothing about the
        // screens (11 November 2026; on 30 November 2026 it forced the rollback of a successful 4-screen import). Retry it once, as the
        // baseline compile is retried, only after a fresh capture proves the imported state intact: every edited screen equal to its
        // candidate, every other screen, template and pop-up equal to the pre-import capture. A failed check throws PreservationMismatch
        // with the first compile reported; a second path failure takes the existing compilerUnavailable route. Nothing else is retried.
        private JObject RetryClassicScreenFinalCompile(EngineeringChange change, Project project)
        {
            change.HmiEvidence["finalCompileFirstAttempt"] = change.Compilation.DeepClone();
            change.Compilation["compilerUnavailable"] = true;
            WriteChangeJournal(change);
            change.HmiEvidence["finalCompileRetryScope"] = RequireHmiEngineeringPreservation(change, project, "final-compile-retry");
            change.Stages.Add("hmi_final_compile_retry");
            WriteChangeJournal(change);
            var retried = CompileEngineeringChange(change, project);
            retried["retriedAfterPathFailure"] = true;
            retried["retryNote"] = ClassicScreenCompileRules.RetryNote;
            return retried;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyClassicEngineeringBody(EngineeringChange change, Siemens.Engineering.HW.Software software, IEngineeringObject native)
        {
            // classic_tag_add prepared an export-shaped document of its table: the same import and readback.
            if (change.Payload.Value<string>("operation") == "classic_xml_import" || change.Payload.Value<string>("operation") == ClassicTagAddRules.Operation) { ApplyClassicXmlImport(change, software, native); return; }
            if (change.Payload.Value<string>("operation") == "classic_tag_table_create") { ApplyClassicTagTableCreate(change, software, native); return; }
            var screen = native as Siemens.Engineering.Hmi.Screen.Screen ?? throw new BridgeException("HmiTargetMismatch", "Classic screen identity changed.");
            string requested = ((JObject)change.Payload["properties"]).Value<string>("BackColor");
            HmiPreservationRules.ClassicColor(requested);
            string name = screen.Name;
            // Classic BackColor is native XML data, not a documented typed Screen
            // property. Use only its public exact parent composition import route.
            // Preparation has rejected library type instances before this point.
            HmiLibraryLink.RequireNoLink(screen);
            if (screen.Parent is Siemens.Engineering.Hmi.Screen.ScreenFolder root)
            {
                root.Screens.Import(new FileInfo(change.InputPath), ImportOptions.Override);
                screen = root.Screens.Find(name);
            }
            else if (screen.Parent is Siemens.Engineering.Hmi.Screen.ScreenUserFolder folder)
            {
                folder.Screens.Import(new FileInfo(change.InputPath), ImportOptions.Override);
                screen = folder.Screens.Find(name);
            }
            else throw new BridgeException("HmiDestinationUnsupported", "The exact native screen parent has no allowlisted preserving import composition.");
            if (screen == null) throw new BridgeException("PreservationMismatch", "Native screen import did not preserve the exact screen identity.");
            string after = Path.Combine(change.Directory, "hmi-classic-after.xml");
            screen.Export(new FileInfo(after), ExportOptions.WithDefaults);
            HmiPreservationRules.RequireClassicDocumentPreservation(HmiPreservationRules.ReadXml(File.ReadAllText(change.InputPath)), HmiPreservationRules.ReadXml(File.ReadAllText(after)));
            change.Readbacks.Add(new JObject { ["role"] = "hmi-native-readback", ["artifact"] = ChangeArtifact(after) });
        }

        // Classic cycles, Unified logs and runtime settings have no inspection kind; hmiCycle and
        // hmiModelNode address them by their preservation-capture (hmi_inspect section=model) path.
        private HmiNativeEntry HmiEngineeringObject(Project project, JObject identity)
        {
            string kind = identity.Value<string>("kind");
            if (kind != "hmiCycle" && kind != "hmiModelNode") return HmiResolveNativeObject(project, identity);
            var target = HmiResolveNativeTarget(project, identity);
            if (target.Family != (kind == "hmiCycle" ? "classic" : "unified"))
                throw new BridgeException("UnsupportedObjectKind", kind == "hmiCycle" ? "hmiCycle identifies a Classic HMI cycle." : "hmiModelNode writes address Unified data/alarm logs and runtime settings.");
            RequireHmiModule(target.Family);
            string path = identity.Value<string>("objectPath");
            return new HmiNativeEntry { Native = kind == "hmiCycle" ? ClassicCycle(target.Software, target.Path, path) : UnifiedModelObject(target.Software, target.Path, path) };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IEngineeringObject UnifiedModelObject(Siemens.Engineering.HW.Software software, string hmiPath, string path)
        {
            var hmi = (Siemens.Engineering.HmiUnified.HmiSoftware)software;
            if (path == hmiPath + "/runtimeSettings") return hmi.RuntimeSettings;
            var matches = hmi.DataLogs.Where(l => hmiPath + "/dataLogs/" + Segment(l.Name) == path).Cast<IEngineeringObject>()
                .Concat(hmi.AlarmLogs.Where(l => hmiPath + "/alarmLogs/" + Segment(l.Name) == path)).Take(2).ToArray();
            if (matches.Length != 1) throw new BridgeException(matches.Length == 0 ? "ObjectNotFound" : "AmbiguousTarget", "An exact, unique Unified data/alarm log or runtime settings node matching objectPath was not found.");
            return matches[0];
        }

        // The created object's typed-readback (hmi_inspect section=model) path. Dynamizations and
        // event handlers are keyed by their PropertyName and EventType, as in the model walk.
        private static string HmiCreatedPath(JObject payload)
        {
            string operation = payload.Value<string>("operation");
            switch (operation)
            {
                case "item_create": return payload["target"].Value<string>("objectPath") + "/" + HmiModelWalk.CompositionSegment("ScreenItems") + "/" + Segment(payload.Value<string>("name"));
                case "dynamization_set": return payload["target"].Value<string>("objectPath") + "/" + HmiModelWalk.CompositionSegment("Dynamizations") + "/" + Segment(payload["bindings"][0].Value<string>("property"));
                case "event_handler_set": return payload["target"].Value<string>("objectPath") + "/" + HmiModelWalk.CompositionSegment("EventHandlers") + "/" + Segment(payload.Value<string>("eventType"));
            }
            string composition = operation == "connection_create" ? "Connections" : operation == "screen_create" ? "Screens" : payload.Value<string>("composition");
            return payload["target"].Value<string>("hmiPath") + "/" + HmiModelWalk.CompositionSegment(composition) + "/" + Segment(payload.Value<string>("name"));
        }

        // The allowlisted item types (HmiEngineeringRules.ItemTypes) through the documented generic Create<T>(name).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Siemens.Engineering.HmiUnified.UI.Base.HmiScreenItemBase UnifiedCreateItem(Siemens.Engineering.HmiUnified.UI.Base.HmiScreenItemBaseComposition items, string itemType, string name)
        {
            switch (itemType)
            {
                case "HmiRectangle": return items.Create<Siemens.Engineering.HmiUnified.UI.Shapes.HmiRectangle>(name);
                case "HmiText": return items.Create<Siemens.Engineering.HmiUnified.UI.Shapes.HmiText>(name);
                case "HmiButton": return items.Create<Siemens.Engineering.HmiUnified.UI.Widgets.HmiButton>(name);
                case "HmiIOField": return items.Create<Siemens.Engineering.HmiUnified.UI.Widgets.HmiIOField>(name);
                case "HmiBar": return items.Create<Siemens.Engineering.HmiUnified.UI.Widgets.HmiBar>(name);
                case "HmiGauge": return items.Create<Siemens.Engineering.HmiUnified.UI.Widgets.HmiGauge>(name);
                case "HmiSlider": return items.Create<Siemens.Engineering.HmiUnified.UI.Widgets.HmiSlider>(name);
                case "HmiToggleSwitch": return items.Create<Siemens.Engineering.HmiUnified.UI.Widgets.HmiToggleSwitch>(name);
                default: throw new BridgeException("InvalidRequest", "itemType is outside the allowlist.");
            }
        }

        // Item subclasses redeclare EventHandlers, so the most-derived declaration is used; its documented
        // Create/Find take the object's event-type enum. Custom control containers (string-keyed) are not mapped.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object HmiEventHandler(IEngineeringObject native, string eventType, bool create)
        {
            if (!(native is Siemens.Engineering.HmiUnified.UI.Screens.HmiScreen) && !(native is Siemens.Engineering.HmiUnified.UI.Base.HmiScreenItemBase))
                throw new BridgeException("HmiTargetMismatch", "event_handler_set requires an exact native Unified screen or screen-item identity.");
            System.Reflection.PropertyInfo property = null;
            for (var type = native.GetType(); property == null && type != null; type = type.BaseType)
                property = type.GetProperty("EventHandlers", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
            object handlers = property?.GetValue(native, null) ?? throw new BridgeException("HmiTargetMismatch", "The exact native object documents no EventHandlers composition.");
            var method = property.PropertyType.GetMethod(create ? "Create" : "Find");
            var parameters = method?.GetParameters();
            if (parameters?.Length != 1 || !parameters[0].ParameterType.IsEnum)
                throw new BridgeException("HmiTargetMismatch", "Only event-type-keyed handler compositions are mapped; custom control containers are not.");
            var names = Enum.GetNames(parameters[0].ParameterType).Where(n => n != "None").ToArray();
            if (!names.Contains(eventType, StringComparer.Ordinal))
                throw new BridgeException("InvalidRequest", "eventType is not a documented event of this object.", new JObject { ["eventType"] = eventType, ["allowed"] = new JArray(names) });
            return method.Invoke(handlers, new[] { Enum.Parse(parameters[0].ParameterType, eventType, false) });
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IEngineeringObject UnifiedCompositionObject(Siemens.Engineering.HmiUnified.HmiSoftware hmi, string composition, string name, bool create)
        {
            switch (composition)
            {
                case "DiscreteAlarms": return create ? hmi.DiscreteAlarms.Create(name) : hmi.DiscreteAlarms.Find(name);
                case "AnalogAlarms": return create ? hmi.AnalogAlarms.Create(name) : hmi.AnalogAlarms.Find(name);
                case "DataLogs": return create ? hmi.DataLogs.Create(name) : hmi.DataLogs.Find(name);
                case "AlarmLogs": return create ? hmi.AlarmLogs.Create(name) : hmi.AlarmLogs.Find(name);
                default: throw new BridgeException("InvalidRequest", "The composition has no documented Create(name).");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string UnifiedObjectFamily(IEngineeringObject native)
        {
            switch (native)
            {
                case Siemens.Engineering.HmiUnified.HmiAlarm.HmiDiscreteAlarm _: return "DiscreteAlarms";
                case Siemens.Engineering.HmiUnified.HmiAlarm.HmiAnalogAlarm _: return "AnalogAlarms";
                case Siemens.Engineering.HmiUnified.HmiLogging.HmiDataLog _: return "DataLogs";
                case Siemens.Engineering.HmiUnified.HmiLogging.HmiAlarmLog _: return "AlarmLogs";
                case Siemens.Engineering.HmiUnified.RuntimeSettings.HmiRuntimeSetting _: return "RuntimeSettings";
                default: return null;
            }
        }

        // Name-keyed references must resolve to an existing object of this HMI before any write.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HmiRequireReferences(Siemens.Engineering.HmiUnified.HmiSoftware hmi, JObject properties)
        {
            foreach (var p in properties?.Properties() ?? Enumerable.Empty<JProperty>())
            {
                string value = p.Value.Value<string>();
                if (p.Name == "RaisedStateTag" ? hmi.Tags.Find(value) == null : p.Name == "AlarmClass" ? hmi.AlarmClasses.Find(value) == null : p.Name == "StartScreen" && hmi.Screens.Find(value) == null)
                    throw new BridgeException("DependencyUnresolved", p.Name + " must name an existing object of this HMI; screens inside screen groups are not resolved.", new JObject { ["property"] = p.Name, ["value"] = value });
            }
        }

        // Documented typed setter for Property or Part.Property, resolved on the declared types.
        private static System.Reflection.PropertyInfo HmiTypedSetter(Type type, string name)
        {
            System.Reflection.PropertyInfo property = null;
            foreach (string part in name.Split('.'))
            {
                property = type.GetProperty(part, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                    ?? throw new BridgeException("HmiAttributeUnavailable", "No public typed property " + name + " on " + type.FullName);
                type = property.PropertyType;
            }
            if (!property.CanWrite) throw new BridgeException("HmiAttributeUnavailable", "The typed property is read-only: " + name);
            return property;
        }

        private static object HmiTypedOwner(object native, string name)
        {
            string[] parts = name.Split('.');
            for (int i = 0; i < parts.Length - 1; i++)
                native = native.GetType().GetProperty(parts[i]).GetValue(native, null) ?? throw new BridgeException("HmiAttributeUnavailable", "The native part is unavailable: " + parts[i]);
            return native;
        }

        // Validates every requested value against its typed setter; returns the observed values when native is given.
        private static JObject HmiTypedValues(Type type, object native, JObject properties)
        {
            var observed = new JObject();
            foreach (var p in properties?.Properties() ?? Enumerable.Empty<JProperty>())
            {
                var setter = HmiTypedSetter(type, p.Name);
                ConvertChangeValue(p.Value, setter.PropertyType);
                if (native != null) observed[p.Name] = ChangeScalar(setter.GetValue(HmiTypedOwner(native, p.Name), null));
            }
            return observed;
        }

        private static JObject HmiSetTypedValues(object native, JObject properties)
        {
            var readback = new JObject();
            foreach (var p in properties?.Properties() ?? Enumerable.Empty<JProperty>())
            {
                var setter = HmiTypedSetter(native.GetType(), p.Name);
                object owner = HmiTypedOwner(native, p.Name);
                setter.SetValue(owner, ConvertChangeValue(p.Value, setter.PropertyType), null);
                readback[p.Name] = ChangeScalar(setter.GetValue(owner, null));
                if (!JToken.DeepEquals(readback[p.Name], p.Value)) throw new BridgeException("PreservationMismatch", "Unified typed readback differs: " + p.Name, readback);
            }
            return readback;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IEngineeringObject ClassicCycle(Siemens.Engineering.HW.Software software, string hmiPath, string path)
        {
            var matches = ((Siemens.Engineering.Hmi.HmiTarget)software).Cycles.Where(c => hmiPath + "/cycles/" + Segment(c.Name) == path).Take(2).ToArray();
            if (matches.Length != 1) throw new BridgeException(matches.Length == 0 ? "ObjectNotFound" : "AmbiguousTarget", "An exact, unique Classic cycle matching objectPath was not found.");
            return matches[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Action<FileInfo> ClassicObjectExport(IEngineeringObject native)
        {
            HmiNativeExportSafety.RequireAllowed(native.GetType().FullName, null);
            switch (native)
            {
                case Siemens.Engineering.Hmi.Tag.TagTable x: return f => x.Export(f, ExportOptions.WithDefaults);
                case Siemens.Engineering.Hmi.RuntimeScripting.VBScript x: return f => x.Export(f, ExportOptions.WithDefaults);
                case Siemens.Engineering.Hmi.TextGraphicList.TextList x: return f => x.Export(f, ExportOptions.WithDefaults);
                case Siemens.Engineering.Hmi.Cycle.Cycle x: return f => x.Export(f, ExportOptions.WithDefaults);
                case Siemens.Engineering.Hmi.Communication.Connection x: return f => x.Export(f, ExportOptions.WithDefaults);
                default: return HmiClassicScreenExport(native) ?? throw new BridgeException("HmiExportUnsupported", "The exact Classic object has no allowlisted public export: " + native.GetType().FullName);
            }
        }

        // The exact object's owning composition: Import(Override), then re-find the same identity.
        // Owners outside this allowlist fail closed during preparation, before any write.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Func<FileInfo, IEngineeringObject> ClassicXmlImportRoute(Siemens.Engineering.HW.Software software, IEngineeringObject native)
        {
            var hmi = (Siemens.Engineering.Hmi.HmiTarget)software;
            var parent = native.Parent;
            switch (native)
            {
                case Siemens.Engineering.Hmi.Screen.Screen x when parent is Siemens.Engineering.Hmi.Screen.ScreenFolder p:
                { string name = x.Name; return f => { p.Screens.Import(f, ImportOptions.Override); return p.Screens.Find(name); }; }
                case Siemens.Engineering.Hmi.Screen.ScreenTemplate x when parent is Siemens.Engineering.Hmi.Screen.ScreenTemplateFolder p:
                { string name = x.Name; return f => { p.ScreenTemplates.Import(f, ImportOptions.Override); return p.ScreenTemplates.Find(name); }; }
                case Siemens.Engineering.Hmi.Screen.ScreenPopup x when parent is Siemens.Engineering.Hmi.Screen.ScreenPopupFolder p:
                { string name = x.Name; return f => { p.ScreenPopups.Import(f, ImportOptions.Override); return p.ScreenPopups.Find(name); }; }
                case Siemens.Engineering.Hmi.Screen.ScreenSlidein x when parent is Siemens.Engineering.Hmi.Screen.ScreenSlideinSystemFolder p:
                { var type = x.SlideinType; return f => { p.ScreenSlideins.Import(f, ImportOptions.Override); return p.ScreenSlideins.Find(type); }; }
                case Siemens.Engineering.Hmi.Screen.ScreenGlobalElements _:
                    return f => { hmi.ImportScreenGlobalElements(f, ImportOptions.Override); return hmi.ScreenGlobalElements; };
                case Siemens.Engineering.Hmi.Screen.ScreenOverview _:
                    return f => { hmi.ImportScreenOverview(f, ImportOptions.Override); return hmi.ScreenOverview; };
                case Siemens.Engineering.Hmi.Tag.TagTable x when parent is Siemens.Engineering.Hmi.Tag.TagFolder p:
                { string name = x.Name; return f => { p.TagTables.Import(f, ImportOptions.Override); return p.TagTables.Find(name); }; }
                case Siemens.Engineering.Hmi.RuntimeScripting.VBScript x when parent is Siemens.Engineering.Hmi.RuntimeScripting.VBScriptFolder p:
                { string name = x.Name; return f => { p.VBScripts.Import(f, ImportOptions.Override); return p.VBScripts.Find(name); }; }
                case Siemens.Engineering.Hmi.TextGraphicList.TextList x:
                { string name = x.Name; return f => { hmi.TextLists.Import(f, ImportOptions.Override); return hmi.TextLists.Find(name); }; }
                case Siemens.Engineering.Hmi.TextGraphicList.GraphicList x:
                { string name = x.Name; return f => { hmi.GraphicLists.Import(f, ImportOptions.Override); return hmi.GraphicLists.Find(name); }; }
                case Siemens.Engineering.Hmi.Cycle.Cycle x:
                { string name = x.Name; return f => { hmi.Cycles.Import(f, ImportOptions.Override); return hmi.Cycles.Find(name); }; }
                case Siemens.Engineering.Hmi.Communication.Connection x:
                { string name = x.Name; return f => { hmi.Connections.Import(f, ImportOptions.Override); return hmi.Connections.Find(name); }; }
                default: throw new BridgeException("HmiDestinationUnsupported", "The exact Classic object has no allowlisted owning-composition import route: " + native.GetType().FullName);
            }
        }

        // Screens and VB scripts can be library type instances; their XML alone cannot preserve the link.
        private static void RequireClassicImportUnlinked(IEngineeringObject native)
        {
            // ScreenTemplate and ScreenPopup implement no IEngineeringServiceProvider in the V21 public metadata (checked 30 November
            // 2026), so the public API exposes no library type instance for them and the link check does not apply.
            if (native is Siemens.Engineering.Hmi.Screen.Screen || native is Siemens.Engineering.Hmi.RuntimeScripting.VBScript) HmiLibraryLink.RequireNoLink(native);
        }

        // compose (classic_tag_add) builds the document from the target's before-export instead of taking the payload's xml.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject PrepareClassicXmlImport(EngineeringChange change, Siemens.Engineering.HW.Software software, IEngineeringObject native, Func<System.Xml.Linq.XDocument, string> compose = null)
        {
            ClassicXmlImportRoute(software, native);
            RequireClassicImportUnlinked(native);
            string before = Path.Combine(change.Directory, "hmi-classic-before.xml");
            ClassicObjectExport(native)(new FileInfo(before));
            change.Backups.Add(new JObject { ["role"] = "hmi-classic-before", ["artifact"] = ChangeArtifact(before) });
            string xml = compose == null ? change.Payload.Value<string>("xml") : compose(HmiPreservationRules.ReadXml(File.ReadAllText(before)));
            System.Xml.Linq.XElement current, supplied;
            try { current = HmiPreservationRules.ClassicImportRoot(HmiPreservationRules.ReadXml(File.ReadAllText(before))); supplied = HmiPreservationRules.ClassicImportRoot(HmiPreservationRules.ReadXml(xml), current); }
            catch (ArgumentException error) { throw new BridgeException("XmlScopeMismatch", error.Message, change.HmiEvidence); }
            if (supplied.Name.LocalName == "Hmi.Tag.TagTable") RequireProvenTagLengths(change, supplied, current);
            change.InputPath = Path.Combine(change.Directory, "hmi-classic-expected.xml");
            File.WriteAllText(change.InputPath, xml);
            change.InputHash = ChangeFileHash(change.InputPath);
            return new JObject { ["operation"] = change.Payload.Value<string>("operation"), ["objectPath"] = change.Payload["target"]["objectPath"].DeepClone(),
                ["nativeType"] = native.GetType().FullName, ["exportRoot"] = current.Name.LocalName, ["beforeSha256"] = ChangeFileHash(before), ["inputSha256"] = change.InputHash,
                ["declaredDelta"] = "The exact object's native re-export must equal the supplied document apart from DocumentInfo, export-local IDs and formatting; every other export in the declared preservation scope must stay identical." };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyClassicXmlImport(EngineeringChange change, Siemens.Engineering.HW.Software software, IEngineeringObject native)
        {
            RequireClassicImportUnlinked(native);
            var imported = ClassicXmlImportRoute(software, native)(new FileInfo(change.InputPath))
                ?? throw new BridgeException("PreservationMismatch", "Native import did not preserve the exact Classic object identity.");
            string after = Path.Combine(change.Directory, "hmi-classic-after.xml");
            ClassicObjectExport(imported)(new FileInfo(after));
            change.Readbacks.Add(new JObject { ["role"] = "hmi-native-readback", ["artifact"] = ChangeArtifact(after) });
            RequireClassicReadback(HmiPreservationRules.ReadXml(File.ReadAllText(change.InputPath)), HmiPreservationRules.ReadXml(File.ReadAllText(after)));
        }

        // The new table's owning composition: the folder of the existing table named as target. Import(None) never overwrites.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Siemens.Engineering.Hmi.Tag.TagTableComposition ClassicTagTableCreateComposition(IEngineeringObject native)
        {
            var anchor = native as Siemens.Engineering.Hmi.Tag.TagTable ?? throw new BridgeException("HmiTargetMismatch", "classic_tag_table_create requires an existing Classic tag table as target; the new table is created beside it.");
            if (anchor.Parent is Siemens.Engineering.Hmi.Tag.TagFolder root) return root.TagTables;
            if (anchor.Parent is Siemens.Engineering.Hmi.Tag.TagUserFolder folder) return folder.TagTables;
            throw new BridgeException("HmiDestinationUnsupported", "The target tag table's parent has no allowlisted tag-table composition.");
        }

        // The created table's capture path, derived from the payload only (the anchor's identity path and the document's table name).
        private static string ClassicCreatedTablePath(JObject payload)
        {
            string anchor = payload["target"].Value<string>("objectPath");
            string table = ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml(payload.Value<string>("xml"))).Table;
            return ClassicTagTableCreateRules.SiblingPath(anchor, anchor.Substring(anchor.LastIndexOf('/') + 1), Segment(table));
        }

        // Every table and tag name of the HMI, through the same folder walk as the preservation capture.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ClassicTagTableCreateConflict(Siemens.Engineering.HW.Software software, ClassicTagTableCreateRules.TableDocument document)
        {
            var hmi = (Siemens.Engineering.Hmi.HmiTarget)software;
            var tables = ClassicTagTables(hmi.TagFolder.TagTables, hmi.TagFolder.Folders, "/tagTables", 0).Select(t => t.Item2).ToArray();
            return ClassicTagTableCreateRules.Conflict(document, tables.Select(t => t.Name), tables.SelectMany(t => t.Tags.Select(tag => tag.Name)));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject PrepareClassicTagTableCreate(EngineeringChange change, Siemens.Engineering.HW.Software software, IEngineeringObject native)
        {
            ClassicTagTableCreateComposition(native);
            var anchor = (Siemens.Engineering.Hmi.Tag.TagTable)native;
            string xml = change.Payload.Value<string>("xml");
            ClassicTagTableCreateRules.TableDocument document;
            string createdPath;
            try
            {
                document = ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml(xml));
                if (!change.Payload["target"].Value<string>("objectPath").EndsWith("/" + Segment(anchor.Name), StringComparison.Ordinal))
                    throw new ArgumentException("The target identity does not name the resolved tag table.");
                createdPath = ClassicCreatedTablePath(change.Payload);
            }
            catch (ArgumentException error) { throw new BridgeException("XmlScopeMismatch", error.Message, change.HmiEvidence); }
            string conflict = ClassicTagTableCreateConflict(software, document);
            if (conflict != null) throw new BridgeException("HmiNameConflict", conflict, change.HmiEvidence);
            RequireProvenTagLengths(change, HmiPreservationRules.ClassicImportRoot(HmiPreservationRules.ReadXml(xml)), null);
            change.InputPath = Path.Combine(change.Directory, "hmi-classic-expected.xml");
            File.WriteAllText(change.InputPath, xml);
            change.InputHash = ChangeFileHash(change.InputPath);
            return new JObject { ["operation"] = "classic_tag_table_create", ["anchorPath"] = change.Payload["target"]["objectPath"].DeepClone(),
                ["createdPath"] = createdPath, ["name"] = document.Table, ["tagCount"] = document.Tags.Length,
                ["tags"] = new JArray(document.Tags.Take(64)), ["tagsTruncated"] = document.Tags.Length > 64, ["inputSha256"] = change.InputHash,
                ["importOptions"] = "None",
                ["declaredDelta"] = "One new tag table beside the target table. Its native re-export must equal the supplied document apart from DocumentInfo, export-local IDs and formatting; every other export in the declared preservation scope must stay identical." };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyClassicTagTableCreate(EngineeringChange change, Siemens.Engineering.HW.Software software, IEngineeringObject native)
        {
            var tables = ClassicTagTableCreateComposition(native);
            var document = ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml(File.ReadAllText(change.InputPath)));
            // The prepare-time check again, in the apply's own exclusive section: nothing may have taken a name since.
            string conflict = ClassicTagTableCreateConflict(software, document);
            if (conflict != null) throw new BridgeException("HmiNameConflict", conflict);
            tables.Import(new FileInfo(change.InputPath), ImportOptions.None);
            var created = tables.Find(document.Table) ?? throw new BridgeException("PreservationMismatch", "The native import did not create the named tag table in the target's folder.");
            string after = Path.Combine(change.Directory, "hmi-classic-after.xml");
            created.Export(new FileInfo(after), ExportOptions.WithDefaults);
            change.Readbacks.Add(new JObject { ["role"] = "hmi-native-readback", ["artifact"] = ChangeArtifact(after) });
            RequireClassicReadback(HmiPreservationRules.ReadXml(File.ReadAllText(change.InputPath)), HmiPreservationRules.ReadXml(File.ReadAllText(after)));
        }

        // Every root tag of every tag-table export of the change's before capture, the target table first (ClassicTagAddRules).
        private static IEnumerable<System.Xml.Linq.XElement> CapturedClassicTags(JObject manifest, string firstTablePath)
        {
            var tables = ((manifest?["artifacts"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                .Where(p => p.Name.Contains("/tagTables/") && p.Value?["path"] != null)
                .OrderBy(p => p.Name == firstTablePath ? 0 : 1).ToArray();
            foreach (var table in tables)
            {
                var document = HmiPreservationRules.ReadXml(File.ReadAllText(table.Value.Value<string>("path")));
                foreach (var tag in document.Descendants("Hmi.Tag.Tag")) yield return tag;
            }
        }

        // A Length that no captured tag of the same data type proves never reaches the importer: a wrong one made V21 refuse the
        // import and then end TIA Portal (field, 15 December 2026). before is null for a created table.
        private static void RequireProvenTagLengths(EngineeringChange change, System.Xml.Linq.XElement supplied, System.Xml.Linq.XElement before)
        {
            string refusal = ClassicTagAddRules.LengthRefusal(supplied, before, CapturedClassicTags(change.HmiBeforeManifest, change.Payload["target"]?.Value<string>("objectPath")));
            if (refusal != null) throw new BridgeException("HmiTagLengthUnproven", refusal + " Nothing was imported.", change.HmiEvidence);
        }

        // classic_tag_add: every refusal (taken name, missing connection or cycle, PLC member not found or not HMI-accessible, no
        // reference tag) comes before the import; the document is then the target table's export plus one clone (ClassicTagAddRules).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject PrepareClassicTagAdd(EngineeringChange change, Siemens.Engineering.HW.Software software, IEngineeringObject native)
        {
            if (!(native is Siemens.Engineering.Hmi.Tag.TagTable)) throw new BridgeException("HmiTargetMismatch", "classic_tag_add requires an existing Classic tag table as target.", change.HmiEvidence);
            var payload = change.Payload;
            string name = payload.Value<string>("name"), plcTag = payload.Value<string>("plcTag"), connection = payload.Value<string>("connection"), cycle = payload.Value<string>("acquisitionCycle");
            var hmi = (Siemens.Engineering.Hmi.HmiTarget)software;
            var taken = ClassicTagTables(hmi.TagFolder.TagTables, hmi.TagFolder.Folders, "/tagTables", 0)
                .SelectMany(t => t.Item2.Tags.Select(tag => tag.Name)).FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            if (taken != null) throw new BridgeException("HmiNameConflict", "The HMI already has a tag named " + taken + ". Nothing was imported.", change.HmiEvidence);
            if (hmi.Connections.Find(connection) == null) throw new BridgeException("ObjectNotFound", "The HMI has no connection named " + connection + ". Nothing was imported.", change.HmiEvidence);
            if (hmi.Cycles.Find(cycle) == null) throw new BridgeException("ObjectNotFound", "The HMI has no acquisition cycle named " + cycle + ". Nothing was imported.", change.HmiEvidence);
            ClassicTagAddRules.PlcMember member;
            var path = ClassicTagAddRules.ParsePlcTag(plcTag);
            // The PLC named by change_prepare's plcPath, or the project's only PLC; the block anywhere in its root software.
            var plc = SelectPlc(change.Selector);
            var block = FindBlockByName(plc, path.Block, true, new EngineeringChange { Namespace = "", ScopePath = plc.Path }, false);
            if (!(block.Item is Siemens.Engineering.SW.Blocks.DataBlock)) throw new BridgeException("HmiTargetMismatch", path.Block + " is no data block; classic_tag_add takes a data block member.", change.HmiEvidence);
            string blockExport = Path.Combine(change.Directory, "plc-tag-block.xml");
            block.Item.Export(new FileInfo(blockExport), ExportOptions.WithDefaults, DocumentInfoOptions.None);
            try { member = ClassicTagAddRules.ResolveMember(EngineeringSources.ReadXml(File.ReadAllText(blockExport)), path); }
            catch (ArgumentException error) { throw new BridgeException("PlcMemberUnsupported", error.Message + " Nothing was imported.", change.HmiEvidence); }
            if (member.NotAccessible.Count > 0)
                throw new BridgeException("PlcMemberNotHmiAccessible", "HMI cannot access " + plcTag + ": ExternalAccessible (Accessible from HMI/OPC UA) is false for "
                    + string.Join(", ", member.NotAccessible.Take(16)) + (member.NotAccessible.Count > 16 ? " and " + (member.NotAccessible.Count - 16) + " more" : "")
                    + ". Allow HMI access in the data block or PLC data type (a PLC change), then prepare again. Nothing was imported.",
                    new JObject { ["plcTag"] = plcTag, ["dataType"] = member.DataType, ["notAccessible"] = new JArray(member.NotAccessible.Take(64)) });
            var reference = ClassicTagAddRules.FindReference(CapturedClassicTags(change.HmiBeforeManifest, payload["target"].Value<string>("objectPath")), member, out int skipped);
            if (reference == null)
                throw new BridgeException("HmiReferenceTagMissing", "No captured PLC-linked symbolic tag of data type " + member.HmiDataType + " with the PLC member's " + member.Members.Count
                    + " member names exists in this HMI" + (skipped > 0 ? " (" + skipped + " of that type differ in members or use absolute addressing)" : "")
                    + ". classic_tag_add copies Length and members from such a tag and never guesses them; add the first tag of this type with classic_xml_import, without Length (TIA derives it). Nothing was imported.", change.HmiEvidence);
            var added = new JObject { ["name"] = name, ["plcTag"] = plcTag, ["connection"] = connection, ["acquisitionCycle"] = cycle, ["plcDataType"] = member.DataType,
                ["hmiDataType"] = member.HmiDataType, ["memberCount"] = member.Members.Count, ["length"] = ClassicTagAddRules.TextOf(reference, "Length"),
                ["referenceTag"] = ClassicTagAddRules.TextOf(reference, "Name"), ["plcBlockExport"] = ChangeArtifact(blockExport),
                ["copiedAttributes"] = new JObject(reference.Elements("AttributeList").Elements().Where(e => !e.HasElements && e.Name.LocalName != "Name").Select(e => new JProperty(e.Name.LocalName, e.Value))) };
            var effect = PrepareClassicXmlImport(change, software, native, before =>
            {
                List<string> notCopied;
                var document = ClassicTagAddRules.Compose(before, reference, name, plcTag, connection, cycle, out notCopied);
                added["notCopied"] = new JArray(notCopied.Distinct().Take(32));
                return document.Declaration + document.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
            });
            effect["addedTag"] = added;
            effect["declaredDelta"] = "The target table's native re-export must equal its before-export plus the added tag (a clone of addedTag.referenceTag with the requested name and links) apart from DocumentInfo, export-local IDs, formatting and all-empty texts; every other export in the declared preservation scope must stay identical.";
            return effect;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ApplyUnifiedEngineeringBody(EngineeringChange change, Project project, IEngineeringObject native)
        {
            var effect = PrepareUnifiedEngineeringBody(change, project, native);
            var payload = change.Payload;
            string operation = payload.Value<string>("operation");
            if (operation == "external_tag_create")
            {
                var tag = ((Siemens.Engineering.HmiUnified.HmiTags.HmiTagTable)native).Tags.Create(payload.Value<string>("name"));
                // Order observed natively by HmiSeeder: Connection, then PlcTag; the symbolic
                // setter derives DataType/PlcName and later DataType writes are refused.
                tag.Connection = effect.Value<string>("connection");
                tag.PlcTag = effect.Value<string>("plcTag");
                try
                {
                    HmiRecipeRules.RequireExternalTagReadback(payload.Value<string>("name"), payload.Value<string>("dataType"), effect.Value<string>("connection"),
                        effect.Value<string>("plcTag"), effect.Value<string>("plcName"), tag.Name, tag.DataType, tag.Connection, tag.PlcTag, tag.AccessMode.ToString(), tag.PlcName);
                }
                catch (ArgumentException error) { throw new BridgeException("PreservationMismatch", error.Message); }
                change.HmiEvidence["createdTagReadback"] = new JObject { ["name"] = tag.Name, ["dataType"] = tag.DataType, ["connection"] = tag.Connection,
                    ["plcTag"] = tag.PlcTag, ["plcName"] = tag.PlcName, ["accessMode"] = tag.AccessMode.ToString(), ["address"] = tag.Address, ["runtimeVerified"] = false };
            }
            else if (operation == "tag_create")
            {
                var tag = ((Siemens.Engineering.HmiUnified.HmiTags.HmiTagTable)native).Tags.Create(payload.Value<string>("name"));
                // Native internal defaults are localized (e.g. a nonempty German
                // pseudo-connection). Observe the freshly created defaults and
                // verify no binding is introduced; never compare an English label.
                string defaultConnection = tag.Connection, defaultPlcTag = tag.PlcTag, defaultAddress = tag.Address;
                if (!string.IsNullOrEmpty(defaultPlcTag) || !string.IsNullOrEmpty(defaultAddress))
                    throw new BridgeException("PreservationMismatch", "New native tag unexpectedly has a PLC reference/address before type assignment.");
                tag.DataType = payload.Value<string>("dataType");
                if (tag.Name != payload.Value<string>("name") || tag.DataType != payload.Value<string>("dataType") || tag.Connection != defaultConnection || tag.PlcTag != defaultPlcTag || tag.Address != defaultAddress)
                    throw new BridgeException("PreservationMismatch", "Native internal-tag readback differs from its prepared name/type/connection scope.");
                change.HmiEvidence["createdTagReadback"] = new JObject { ["name"] = tag.Name, ["dataType"] = tag.DataType,
                    ["nativeDefaultConnection"] = defaultConnection, ["connection"] = tag.Connection, ["plcTag"] = tag.PlcTag, ["address"] = tag.Address };
            }
            else if (operation == "connection_create")
            {
                var connection = ((Siemens.Engineering.HmiUnified.HmiSoftware)native).Connections.Create(payload.Value<string>("name"));
                var readback = new JObject { ["name"] = connection.Name, ["partner"] = connection.Partner, ["station"] = connection.Station, ["node"] = connection.Node,
                    ["communicationDriver"] = connection.CommunicationDriver, ["runtimeVerified"] = false };
                change.HmiEvidence["createdConnectionReadback"] = readback;
                if (connection.Name != effect.Value<string>("name") || connection.Partner != effect.Value<string>("plcName") || string.IsNullOrEmpty(connection.CommunicationDriver))
                    throw new BridgeException("PreservationMismatch", "The created connection does not read back the proven partner PLC and a communication driver.", readback);
            }
            else if (operation == "object_create")
            {
                var created = UnifiedCompositionObject((Siemens.Engineering.HmiUnified.HmiSoftware)native, payload.Value<string>("composition"), payload.Value<string>("name"), true);
                if (HmiSafeAttribute(created, "Name") != payload.Value<string>("name")) throw new BridgeException("PreservationMismatch", "The created object's native name differs from the request.");
                change.HmiEvidence["createdObjectReadback"] = HmiSetTypedValues(created, payload["properties"] as JObject);
            }
            else if (operation == "object_properties_set") change.HmiEvidence["objectReadback"] = HmiSetTypedValues(native, (JObject)payload["properties"]);
            else if (operation == "screen_create")
            {
                var screen = ((Siemens.Engineering.HmiUnified.HmiSoftware)native).Screens.Create(payload.Value<string>("name"));
                if (screen.Name != payload.Value<string>("name")) throw new BridgeException("PreservationMismatch", "The created screen's native name differs from the request.");
                change.HmiEvidence["createdScreenReadback"] = HmiSetTypedValues(screen, (JObject)payload["properties"]);
            }
            else if (operation == "item_create")
            {
                var p = (JObject)payload["placement"];
                var created = UnifiedCreateItem(((Siemens.Engineering.HmiUnified.UI.Screens.HmiScreen)native).ScreenItems, payload.Value<string>("itemType"), payload.Value<string>("name"));
                if (created.Name != payload.Value<string>("name")) throw new BridgeException("PreservationMismatch", "The created item's native name differs from the request.");
                var readback = HmiSetTypedValues(created, new JObject { ["Left"] = p["left"].DeepClone(), ["Top"] = p["top"].DeepClone(), ["Width"] = p["width"].DeepClone(), ["Height"] = p["height"].DeepClone() });
                readback["nativeType"] = created.GetType().FullName;
                change.HmiEvidence["createdItemReadback"] = readback;
            }
            else if (operation == "dynamization_set")
            {
                var binding = (JObject)payload["bindings"][0];
                string property = binding.Value<string>("property");
                var tag = (Siemens.Engineering.HmiUnified.HmiTags.HmiTag)HmiResolveNativeObject(project, (JObject)binding["tagIdentity"]).Native;
                var dynamization = ((Siemens.Engineering.HmiUnified.UI.Base.HmiScreenItemBase)native).Dynamizations.Create<Siemens.Engineering.HmiUnified.UI.Dynamization.TagDynamization>(property);
                dynamization.Tag = tag.Name;
                var readback = new JObject { ["propertyName"] = dynamization.PropertyName, ["dynamizationType"] = dynamization.DynamizationType.ToString(), ["tag"] = dynamization.Tag,
                    ["dataType"] = dynamization.DataType, ["useIndirectAddressing"] = dynamization.UseIndirectAddressing, ["readOnly"] = dynamization.ReadOnly };
                change.HmiEvidence["dynamizationReadback"] = readback;
                if (dynamization.PropertyName != property || dynamization.DynamizationType != Siemens.Engineering.HmiUnified.UI.Dynamization.DynamizationType.Tag || dynamization.Tag != tag.Name || dynamization.UseIndirectAddressing)
                    throw new BridgeException("PreservationMismatch", "The created tag dynamization does not read back the exact property and resolved HMI tag.", readback);
            }
            else if (operation == "event_handler_set")
            {
                string code = HmiEngineeringRules.NativeScriptText(payload.Value<string>("script"));
                object handler = HmiEventHandler(native, payload.Value<string>("eventType"), true);
                var script = handler?.GetType().GetProperty("Script")?.GetValue(handler, null) as Siemens.Engineering.HmiUnified.UI.Dynamization.Script.IHmiScript
                    ?? throw new BridgeException("HmiAttributeUnavailable", "The created event handler exposes no script.");
                // Untrusted text is stored verbatim with CRLF line ends, as V21 keeps it; the bridge never executes, evaluates or syntax-checks it.
                script.ScriptCode = code;
                var readback = new JObject { ["eventType"] = Convert.ToString(handler.GetType().GetProperty("EventType")?.GetValue(handler, null)),
                    ["scriptSha256"] = HmiPreservationRules.Hash(script.ScriptCode ?? ""), ["scriptLength"] = script.ScriptCode?.Length ?? 0, ["async"] = script.Async, ["executed"] = false };
                change.HmiEvidence["eventHandlerReadback"] = readback;
                if (script.ScriptCode != code || readback.Value<string>("eventType") != payload.Value<string>("eventType"))
                    throw new BridgeException("PreservationMismatch", "The created event handler does not read back the exact event type and script text.", readback);
            }
            else if (operation == "scalar_property_set" || operation == "item_properties_set")
            {
                foreach (var property in ((JObject)payload["properties"]).Properties())
                {
                    native.SetAttribute(property.Name, ConvertChangeValue(property.Value, native.GetAttribute(property.Name).GetType()));
                    if (!JToken.DeepEquals(ChangeScalar(native.GetAttribute(property.Name)), property.Value)) throw new BridgeException("PreservationMismatch", "Unified scalar readback differs: " + property.Name);
                }
            }
            else
            {
                var container = (Siemens.Engineering.HmiUnified.UI.Controls.HmiFaceplateContainer)native;
                if (operation == "item_place")
                {
                    var p = (JObject)payload["placement"];
                    container.Left = p.Value<int>("left"); container.Top = p.Value<int>("top"); container.Width = p.Value<uint>("width"); container.Height = p.Value<uint>("height");
                    if (container.Left != p.Value<int>("left") || container.Top != p.Value<int>("top") || container.Width != p.Value<uint>("width") || container.Height != p.Value<uint>("height"))
                        throw new BridgeException("PreservationMismatch", "Native placement normalized the requested rectangle.");
                }
                else foreach (JObject binding in (JArray)payload["bindings"])
                {
                    var tag = (Siemens.Engineering.HmiUnified.HmiTags.HmiTag)HmiResolveNativeObject(project, (JObject)binding["tagIdentity"]).Native;
                    var property = container.Interface.Find(binding.Value<string>("property"));
                    property.Value = tag.Name;
                    if (!Equals(property.Value, tag.Name)) throw new BridgeException("PreservationMismatch", "Native interface binding does not match the exact resolved HMI tag.");
                }
            }
        }

        private JObject CompileHmiEngineeringChange(EngineeringChange change, Project project)
            => MeasureChange(change, "compile-hmi", () => CompileHmiEngineeringChangeCore(change, project));

        private JObject CompileHmiEngineeringChangeCore(EngineeringChange change, Project project)
        {
            InvalidateHmiObservations();
            // Timed apart from the compile: on a large field project the device walk took longer than a cached compile.
            var selected = MeasureChange(change, "compile-hmi-resolve-target", () => ResolveHmiTarget(project, (JObject)change.Payload["target"]));
            // Unified HmiSoftware is no IEngineeringServiceProvider; LibraryHmiCompiler compiles its owning device, Classic the HmiTarget.
            var scope = HmiTargetView(selected);
            var result = LibraryHmiCompiler(selected).Compile();
            InvalidateHmiObservations();
            // Every HMI change kind compares the complete before/after diagnostic sets, so an HMI that already carries
            // hundreds of findings must not be cut at the summary budget (observed: 313 errors, 59 warnings on a screen edit;
            // a full Classic tag-table import baseline of 144 errors, 169 warnings exceeded 500 rows on 9 November 2026).
            int budget = DeviceCompilation.ComparisonMessageBudget;
            // Annotated (cut listing total, cached answer) so the baseline and rollback evidence say so too; rows and counters are unchanged.
            return ClassicScreenCompileRules.Annotate(new JObject { ["errorCount"] = result.ErrorCount, ["warningCount"] = result.WarningCount, ["targets"] = new JArray(ChangeCompilation(result, scope.Value<string>("compileScope"), budget)),
                ["compileScope"] = scope["compileScopeKind"].DeepClone(), ["runtimeVerified"] = false });
        }

        private string HmiEngineeringFingerprint(EngineeringChange change, Project project, bool locationIndependent = false)
        {
            // Within one exclusive access (preparation, or admission through the stale-revision check) one value serves every fingerprint.
            if (change.Kind == ClassicImportReuseRules.Kind)
                return HmiLeaseRead("import-content:" + change.Id, () => ClassicImportContentHash(change, project, locationIndependent));
            if (change.Kind == "hmi_classic_screen_edit")
                return HmiLeaseRead("screen-content:" + change.Id, () => {
                    var captured = CaptureHmiEngineeringScope(change, project, "fingerprint");
                    RequireHmiScope(change, captured);
                    return captured.Value<string>("contentHash");
                });
            var manifest = CaptureHmiEngineeringScope(change, project, "fingerprint");
            RequireHmiScope(change, manifest);
            return manifest.Value<string>("contentHash");
        }

        // hmi_classic_import with reuse on: a deferred admission (the prepared hash while the saved state is unchanged), or after the save
        // the verified "after" capture (ReuseImportAfterCaptureAsSaved), stands for a capture. Otherwise a capture under the change's policy.
        private string ClassicImportContentHash(EngineeringChange change, Project project, bool locationIndependent)
        {
            string reused = null;
            if (FingerprintReuse && change.State == "prepared" && change.HmiBeforeManifest != null)
            {
                reused = ClassicImportReuseRules.DeferredContentHash(true, change.State, locationIndependent, change.HmiPreparedSaveState, change.HmiPreparedSessionGeneration,
                    ReadSaveState(project), _hmiSessionGeneration, change.HmiBeforeManifest.Value<string>("contentHash"));
                if (change.HmiEvidence != null) change.HmiEvidence["admissionContentProof"] = reused != null ? ClassicScreenAdmissionRules.Deferred : ClassicScreenAdmissionRules.Captured;
            }
            else if (change.State == "applying" && change.HmiEvidence?.Value<string>("afterSaveCapture") == ClassicScreenRecoveryRules.ReusedAfterCapture)
                reused = change.HmiEvidence["after"]?.Value<string>("contentHash");
            if (reused != null) return reused;
            var manifest = CaptureHmiEngineeringScope(change, project, "fingerprint");
            RequireHmiScope(change, manifest);
            return manifest.Value<string>("contentHash");
        }

        // With reuse on, an import's saved content is the verified "after" capture, as for a screen edit (ReuseAfterCaptureAsSaved):
        // only the save ran in between, under the same exclusive access.
        private void ReuseImportAfterCaptureAsSaved(EngineeringChange change)
        {
            if (!FingerprintReuse || change.Kind != ClassicImportReuseRules.Kind || !(change.HmiEvidence?["after"] is JObject)) return;
            change.HmiEvidence["afterSaveCapture"] = ClassicScreenRecoveryRules.ReusedAfterCapture;
            change.Stages.Add(ClassicImportReuseRules.SavedContentReusedStage);
        }

        // With reuse on, an applied and saved screen edit or Classic import keeps the verified capture its save wrote, so the next
        // preparation of that content copies it instead of exporting again (same receipt rules as a capture tool's).
        private void KeepAppliedClassicCapture(EngineeringChange change, Project project)
        {
            if (change.HmiEvidence?.Value<string>("afterSaveCapture") != ClassicScreenRecoveryRules.ReusedAfterCapture || !(change.HmiEvidence["after"] is JObject after)) return;
            var left = ReadSaveState(project);
            KeepClassicScreenCapture("change_apply", after, change.Directory, left, left, change.Kind, after.Value<string>("scopePolicy"));
        }

        private void VerifyHmiEngineeringPreservation(EngineeringChange change, Project project, string stage = "after")
        {
            var after = RequireHmiEngineeringPreservation(change, project, stage);
            change.HmiEvidence[stage] = after;
            change.HmiEvidence["preservationVerified"] = true;
            if (change.Kind == "hmi_classic_screen_edit")
            {
                change.HmiEvidence["preservationScope"] = HmiPreservationRules.ClassicScreenPolicy;
                change.HmiEvidence["wholeHmiPreservationVerified"] = false;
            }
            change.Stages.Add(stage == "after-save" ? "hmi_saved_screen_content_verified" : "hmi_unrelated_content_preserved");
        }

        // The after-save evidence of a screen edit taken from the verified "after" capture instead of a fresh read (one full capture
        // less). Marked as such in the journal; terminal reconciliation accepts it only with this marker (ClassicScreenRecoveryRules).
        private static void ReuseAfterCaptureAsSaved(EngineeringChange change, JObject verifiedAfter)
        {
            change.HmiEvidence["after-save"] = verifiedAfter.DeepClone();
            change.HmiEvidence["afterSaveCapture"] = ClassicScreenRecoveryRules.ReusedAfterCapture;
            change.Stages.Add(ClassicScreenRecoveryRules.SavedContentReusedStage);
        }

        // The written-state check alone: a fresh capture in which the edited objects equal their candidates and everything else the
        // compiled pre-import capture. Records no stage or verdict; throws PreservationMismatch with the capture.
        private JObject RequireHmiEngineeringPreservation(EngineeringChange change, Project project, string stage)
        {
            var after = CaptureHmiEngineeringScope(change, project, stage);
            // A text-list import or an admitted kind is compared with its compiled pre-import capture; recovery still compares with the checkpoint's.
            var reference = change.HmiEvidence["preImport"] as JObject ?? change.HmiBeforeManifest;
            RequireHmiScope(change, after); RequireHmiScope(change, reference);
            var beforeHashes = ((JObject)reference["artifacts"]).Properties().ToDictionary(p => p.Name, p => p.Value.Value<string>("contentSha256") ?? p.Value.Value<string>("sha256"), StringComparer.Ordinal);
            var afterHashes = ((JObject)after["artifacts"]).Properties().ToDictionary(p => p.Name, p => p.Value.Value<string>("contentSha256") ?? p.Value.Value<string>("sha256"), StringComparer.Ordinal);
            // Until an operation-specific artifact delta has native qualification,
            // every other artifact is required to be identical, including unknowns.
            string changed = change.Payload["target"].Value<string>("objectPath");
            string operation = change.Payload.Value<string>("operation");
            try
            {
                if (change.Kind == "hmi_classic_screen_edit")
                {
                    foreach (var member in change.HmiScreenMembers)
                    {
                        string exported = after["artifacts"]?[member.Payload["target"].Value<string>("objectPath")]?.Value<string>("path");
                        if (exported == null) throw new ArgumentException("An edited screen is absent from native readback.");
                        RequireClassicReadback(HmiPreservationRules.ReadXml(File.ReadAllText(member.InputPath)), HmiPreservationRules.ReadXml(File.ReadAllText(exported)));
                    }
                }
                // A text-list import may change only the candidate lists' typed nodes and the export, which the import readback compared by meaning.
                if (change.Kind == "hmi_text_list_import")
                    HmiPreservationRules.RequireUnrelatedPreservedOutsideSubtrees(beforeHashes, afterHashes, ((JArray)change.Payload["candidate"]["lists"]).Values<string>()
                        .Select(name => changed + "/textLists/" + Segment(name)).Concat(new[] { changed + "/textListExport" }).ToArray());
                // Tag creation changes the table's export files and adds the created tag's typed nodes, both keyed below its objectPath.
                else if (operation == "tag_create" || operation == "external_tag_create")
                    HmiPreservationRules.RequireUnrelatedPreservedOutside(beforeHashes, afterHashes, changed + "/export/", changed + "/tags/" + Segment(change.Payload.Value<string>("name")));
                // A created Classic tag table adds exactly its own export beside the target table; nothing else may change.
                else if (operation == "classic_tag_table_create")
                    HmiPreservationRules.RequireUnrelatedPreserved(beforeHashes, afterHashes, Array.Empty<string>(), new[] { ClassicCreatedTablePath(change.Payload) });
                else if (operation == "connection_create" || operation == "object_create" || operation == "screen_create" || operation == "item_create" || operation == "dynamization_set" || operation == "event_handler_set")
                    HmiPreservationRules.RequireOnlyCreatedSubtree(beforeHashes, afterHashes, HmiCreatedPath(change.Payload));
                else
                {
                    // Bindings write the container's typed faceplate interface entries.
                    var paths = new List<string> { changed };
                    if (change.Kind == "hmi_classic_screen_edit") paths = change.HmiScreenMembers.Select(m => m.Payload["target"].Value<string>("objectPath")).ToList();
                    if (change.Payload["bindings"] is JArray bindings) paths.AddRange(bindings.Select(b => changed + "/interface/" + Segment(b.Value<string>("property"))).Where(beforeHashes.ContainsKey));
                    HmiPreservationRules.RequireUnrelatedPreserved(beforeHashes, afterHashes, paths, Array.Empty<string>());
                }
            }
            catch (ArgumentException error) { throw new BridgeException("PreservationMismatch", error.Message, after); }
            return after;
        }

        private void VerifyHmiEngineeringRecovery(EngineeringChange change, Project recovered)
        {
            var actual = CaptureHmiEngineeringScope(change, recovered, "recovery");
            RequireHmiScope(change, actual); RequireHmiScope(change, change.HmiBeforeManifest);
            // A reused session archive predates earlier chained changes: it holds the content the chain's first change on this HMI captured.
            if (actual.Value<string>("contentHash") != (change.HmiRecoveryContentHash ?? change.HmiBeforeManifest.Value<string>("contentHash")))
                throw new BridgeException("PreservationMismatch", "Retrieved HMI content does not match the pre-change complete native content hash; the recovered copy is retained for inspection.", actual);
            change.HmiEvidence["recovery"] = actual;
            change.HmiEvidence["recoveryVerified"] = true;
            change.Stages.Add("hmi_recovered_content_equality_verified");
        }

        // Called by the library subsystem before any HMI native write. Its exact
        // type/version lifecycle remains there; these primitives never publish,
        // release, transfer, update or select a library version.
        private void RequireHmiLibraryHandoff(Project project, JObject payload, LibraryTypeVersion version = null, MasterCopy master = null)
        {
            var target = ResolveHmiTarget(project, payload["target"] as JObject);
            string action = HmiAction(payload);
            string operation = action == "tag_create" ? "tag_create" : action == "faceplate_bind" ? "explicit_binding_set" : "item_place";
            var contract = new JObject { ["schemaVersion"] = 1, ["owner"] = "library-subsystem", ["destinationOwner"] = "hmi-adapter",
                ["contract"] = "contracts/hmi-library-handoff.v1.schema.json",
                ["requiredSource"] = new JArray("source.family", "source.typeGuid", "source.versionGuid", "source.libraryRevision", "dependencyClosure.complete", "dependencyClosure.revision"),
                ["requiredDestination"] = new JArray("destination", "preservation.contentFingerprint", "placement", "bindings"),
                ["lifecycle"] = "existing resource-aware library change prepare/apply/status/restore", ["newLifecycleCreated"] = false };
            var handoff = payload["libraryHandoff"] as JObject;
            if (handoff != null)
            {
                if (handoff.Value<int?>("schemaVersion") != 1) throw new BridgeException("InvalidRequest", "libraryHandoff.schemaVersion must be 1.");
                var source = handoff["source"] as JObject ?? throw new BridgeException("LibraryHandoffRequired", "A resolved native library source is required.");
                var destination = handoff["destination"] as JObject ?? throw new BridgeException("LibraryHandoffRequired", "An exact HMI destination identity is required.");
                HmiValidateIdentity(project, destination);
                if (destination.Value<string>("hmiPath") != target.Path || source.Value<string>("family") != target.Family)
                    throw new BridgeException("TargetIncompatible", "Library handoff and resolved HMI destination belong to different native families or HMI software.");
                if (version != null && (source.Value<string>("typeGuid") != version.TypeObject.Guid.ToString("D") || source.Value<string>("versionGuid") != version.Guid.ToString("D")))
                    throw new BridgeException("LibraryIdentityMismatch", "Handoff type/version GUIDs do not match the library subsystem's resolved native source.");
                if ((handoff["dependencyClosure"] as JObject)?.Value<bool?>("complete") != true)
                    throw new BridgeException("DependencyUnresolved", "The library subsystem must resolve a complete exact dependency closure before HMI placement.");
                contract["sourceMatchesResolvedVersion"] = version != null;
                contract["sourceIsMasterCopy"] = master != null;
                contract["handoffProvided"] = true;
            }
            else contract["handoffProvided"] = false;
            var observedTarget = HmiResolveNativeTarget(project, (JObject)payload["target"]);
            var gate = HmiEngineeringRules.Gate(target.Family, observedTarget.Profile, operation);
            gate["catalogIdentifier"] = observedTarget.CatalogIdentifier;
            gate["runtimeVersion"] = observedTarget.RuntimeVersion;
            RequireHmiEngineeringGate(gate, new JObject { ["target"] = HmiTargetView(target), ["hmiAction"] = action, ["handoffContract"] = contract, ["gate"] = gate });
        }
    }
}
