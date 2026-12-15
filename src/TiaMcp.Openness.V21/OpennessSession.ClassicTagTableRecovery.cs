using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using TiaMcp.Model;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // hmi_classic_import of a whole Classic tag-table document (classic_xml_import or classic_tag_add of a table, classic_tag_table_create):
        // its captures cover tag tables (the before-manifest's policy), so the open project can be compared and restored in place.
        private static bool IsClassicTagTableImport(EngineeringChange change) =>
            change.Kind == ClassicImportReuseRules.Kind && HmiEngineeringRules.TagTableDocumentOperations.Contains(change.Payload?.Value<string>("operation"))
            && ClassicTagTableRecoveryRules.TagTablePolicy(change.HmiBeforeManifest?.Value<string>("scopePolicy"));

        // A change whose recovery_required state change_restore rechecks in place first (ChangeMilestoneRules.RefusedImportRestoreRoute).
        private static bool HasInPlaceRecheck(EngineeringChange change) => IsRefusedBlockImport(change) || IsClassicTagTableImport(change);

        // Called once from the failed apply, inside its exclusive lease, as RecoverFailedClassicScreen is for screens. An unchanged scope
        // ends not_applied; a scope in which only the target (or the created table) differs is restored from the before capture, read
        // back, captured again, saved and ends rolled_back. Anything else, or any failure, stays recovery_required. Never replays the candidate.
        private void RecoverFailedClassicTagTableImport(EngineeringChange change, Project project)
        {
            if (!IsClassicTagTableImport(change) || change.State != "recovery_required") return;
            try
            {
                InvalidateHmiObservations();
                var baseline = ClassicTagTableBaseline(change);
                var current = CaptureHmiEngineeringScope(change, project, "failure");
                RequireHmiScope(change, current);
                var before = ClassicTagTableRecoveryRules.Hashes(baseline);
                if (ClassicTagTableRecoveryRules.Unchanged(before, ClassicTagTableRecoveryRules.Hashes(current)))
                {
                    change.HmiEvidence["failureUnchanged"] = current;
                    change.Stages.Add("hmi_failure_before_import_verified");
                    change.State = "not_applied";
                    return;
                }
                string target = change.Payload["target"].Value<string>("objectPath"), created = ClassicCreatedPath(change);
                ClassicTagTableRecoveryRules.RequireOnlyTarget(before, ClassicTagTableRecoveryRules.Hashes(current), target, created);
                change.Stages.Add("hmi_rollback_started");
                WriteChangeJournal(change);
                RestoreClassicTagTable(change, project, baseline, target, created);
                change.Stages.Add("hmi_rollback_imported");
                WriteChangeJournal(change);
                var after = CaptureHmiEngineeringScope(change, project, "rollback");
                RequireHmiScope(change, after);
                if (!ClassicTagTableRecoveryRules.Unchanged(before, ClassicTagTableRecoveryRules.Hashes(after)))
                    throw new BridgeException("RecoveryRequired", "After the restore the captured tag tables still differ from the before capture.");
                change.HmiEvidence["rollback"] = after;
                InvalidateHmiObservations();
                // The apply may have saved the change already; the saved project then holds the edit until this save.
                project.Save();
                change.Stages.Add("hmi_rollback_saved");
                change.Stages.Add("hmi_rollback_verified");
                change.State = "rolled_back";
                try { change.AfterFingerprint = EngineeringFingerprint(change, project); }
                catch (Exception fingerprint) { change.Readbacks.Add(new JObject { ["role"] = "after-fingerprint-failure", ["chain"] = NativeFailureText.Chain(fingerprint) }); }
            }
            catch (Exception recovery)
            {
                change.RecoveryFailure = "In-place tag-table recovery could not be verified: " + recovery.Message;
                change.State = "recovery_required";
            }
        }

        // change_restore on a recovery_required tag-table import (also in an attached user-owned TIA): reads the scope only. Equal to
        // the before capture ends not_applied; only the target differing and equal to the prepared document (RequireClassicReadback)
        // ends applied, unsaved and without compile evidence. Anything else records why and leaves the change as it was.
        private void RecheckClassicTagTableImport(EngineeringChange change)
        {
            if (!IsClassicTagTableImport(change) || change.State != "recovery_required") return;
            try
            {
                var project = ProjectForChange(change);
                InvalidateHmiObservations();
                var baseline = ClassicTagTableBaseline(change);
                var current = CaptureHmiEngineeringScope(change, project, "recheck");
                RequireHmiScope(change, current);
                var before = ClassicTagTableRecoveryRules.Hashes(baseline);
                var now = ClassicTagTableRecoveryRules.Hashes(current);
                if (ClassicTagTableRecoveryRules.Unchanged(before, now))
                {
                    change.Readbacks.Add(new JObject { ["role"] = "hmi-recheck-unchanged", ["manifest"] = current.Value<string>("contentHash"),
                        ["note"] = "Every captured tag table equals the before capture: nothing of this change is in the open project. Unsaved results of the checkpoint save or baseline compile may remain." });
                    change.Stages.Add(ChangeMilestoneRules.HmiRecheckUnchangedStage);
                    change.State = "not_applied";
                    return;
                }
                string target = change.Payload["target"].Value<string>("objectPath"), created = ClassicCreatedPath(change);
                ClassicTagTableRecoveryRules.RequireOnlyTarget(before, now, target, created);
                string exported = current["artifacts"]?[created ?? target]?.Value<string>("path") ?? throw new BridgeException("RecoveryRequired", "The changed table is absent from the capture.");
                RequireClassicReadback(HmiPreservationRules.ReadXml(File.ReadAllText(change.InputPath)), HmiPreservationRules.ReadXml(File.ReadAllText(exported)));
                change.Readbacks.Add(new JObject { ["role"] = "hmi-recheck-intended", ["artifact"] = ChangeArtifact(exported), ["manifest"] = current.Value<string>("contentHash"),
                    ["note"] = "The target table equals the prepared document and every other captured tag table the before capture. The change is applied in the open project but not compiled or saved by this change." });
                change.Stages.Add("hmi_import_recheck_intended_verified");
                change.State = "applied";
                change.AfterFingerprint = EngineeringFingerprint(change, project);
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                change.Readbacks.Add(new JObject { ["role"] = "hmi-recheck-unverified", ["chain"] = NativeFailureText.Chain(error) });
            }
        }

        // The readback comparison of every Classic import (HmiPreservationRules.ClassicReadbackForms).
        private static void RequireClassicReadback(System.Xml.Linq.XDocument expected, System.Xml.Linq.XDocument actual)
        {
            var forms = HmiPreservationRules.ClassicReadbackForms(expected, actual);
            EngineeringSources.RequireNativePreservation(forms[0], forms[1]);
        }

        private static JObject ClassicTagTableBaseline(EngineeringChange change)
        {
            var baseline = change.HmiEvidence?["preImport"] as JObject ?? change.HmiBeforeManifest;
            RequireHmiScope(change, baseline);
            return baseline;
        }

        private static string ClassicCreatedPath(EngineeringChange change) =>
            change.Payload.Value<string>("operation") == "classic_tag_table_create" ? ClassicCreatedTablePath(change.Payload) : null;

        // The target table is imported again from its retained before capture (never from reconstructed XML) and read back; a created
        // table is deleted. Both through the same public routes the change used.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RestoreClassicTagTable(EngineeringChange change, Project project, JObject baseline, string target, string created)
        {
            var identity = (JObject)change.Payload["target"];
            InvalidateHmiObservations();
            var native = HmiEngineeringObject(project, identity).Native as IEngineeringObject
                ?? throw new BridgeException("RecoveryRequired", "The target tag table identity is no longer available.");
            if (created != null)
            {
                string name = ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml(File.ReadAllText(change.InputPath))).Table;
                var table = ClassicTagTableCreateComposition(native).Find(name) ?? throw new BridgeException("RecoveryRequired", "The created table is not in the target's folder.");
                table.Delete();
                return;
            }
            string before = RequireScreenRecoveryFile(change.Directory, baseline["artifacts"]?[target] as JObject);
            var restored = ClassicXmlImportRoute(ResolveHmiTarget(project, identity).Software, native)(new FileInfo(before))
                ?? throw new BridgeException("RecoveryRequired", "The restore did not keep the target tag table identity.");
            string readback = Path.Combine(change.Directory, "hmi-rollback-table.xml");
            ClassicObjectExport(restored)(new FileInfo(readback));
            RequireClassicReadback(HmiPreservationRules.ReadXml(File.ReadAllText(before)), HmiPreservationRules.ReadXml(File.ReadAllText(readback)));
            change.Readbacks.Add(new JObject { ["role"] = "hmi-rollback-table", ["artifact"] = ChangeArtifact(readback) });
        }
    }
}
