#nullable disable
using System;
using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Model
{
    /// <summary>How hmi_classic_import avoids exporting the whole Classic HMI at every step. Each rule is pure; the worker reads the
    /// native state and records what each decision rested on in hmiEvidence.</summary>
    /// <remarks>
    /// With --enable-fingerprint-reuse a tag-table import captures only the tag tables of its own HMI
    /// (<see cref="HmiPreservationRules.ClassicTagTablesOnlyPolicy"/>). Once a change has a "before" capture its recorded policy
    /// decides every later capture of that change, also after a worker restart, so before, pre-import, after and recovery
    /// manifests always cover the same objects. The admission fingerprints take the prepared content hash while the project is
    /// in the saved state preparation saw (as <see cref="ClassicScreenAdmissionRules"/> does for screen edits); the pre-import
    /// capture must then reproduce it before anything is imported.
    /// </remarks>
    internal static class ClassicImportReuseRules
    {
        internal const string Kind = "hmi_classic_import";
        /// <summary>The journal stage of an import whose after-save content was taken from the verified "after" capture.</summary>
        internal const string SavedContentReusedStage = "hmi_saved_content_reused";

        /// <summary>The capture scope policy of a hmi_classic_import: the before-manifest's once it exists; otherwise, for a tag-table
        /// target of an XML operation, tag tables only with reuse on and the whole HMI without graphic lists with reuse off; for any
        /// other target null (the whole Classic HMI).</summary>
        internal static string Policy(JObject beforeManifest, bool reuseEnabled, bool tagTableXmlOperation)
        {
            if (beforeManifest != null) return beforeManifest.Value<string>("scopePolicy");
            if (!tagTableXmlOperation) return null;
            return reuseEnabled ? HmiPreservationRules.ClassicTagTablesOnlyPolicy : HmiPreservationRules.ClassicTagTablePolicy;
        }

        /// <summary>Whether expectedContentHash names this capture: its content hash, or for hmi_classic_import the target object's own
        /// content hash (contentSha256, as hmi_classic_tag_tables and every capture compute it). The target's hash binds exactly the
        /// object the change overwrites; the rest of the scope is compared before and after the write either way.</summary>
        internal static bool Matches(string kind, JObject manifest, string targetObjectPath, string expectedContentHash)
        {
            if (manifest == null || string.IsNullOrEmpty(expectedContentHash)) return false;
            if (string.Equals(manifest.Value<string>("contentHash"), expectedContentHash, StringComparison.Ordinal)) return true;
            return kind == Kind && !string.IsNullOrEmpty(targetObjectPath) && TargetHash(manifest, targetObjectPath) is string target
                && string.Equals(target, expectedContentHash, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The target object's content hash in a capture, or null when the capture does not hold it.</summary>
        internal static string TargetHash(JObject manifest, string targetObjectPath)
            => !string.IsNullOrEmpty(targetObjectPath) && manifest?["artifacts"] is JObject artifacts && artifacts[targetObjectPath] is JObject target
                ? target.Value<string>("contentSha256") ?? target.Value<string>("sha256") : null;

        /// <summary>The prepared content hash when an admission fingerprint (mutation admission, dispatch, stale-revision check) may
        /// take it instead of capturing, otherwise null. Requires reuse on, a still prepared change, a preparation that saw a saved
        /// project (no unsaved edits) and the same saved state and HMI session now. The proof is deferred to the pre-import capture.</summary>
        internal static string DeferredContentHash(bool enabled, string state, bool locationIndependent, FingerprintSaveState prepared,
            string preparedSession, FingerprintSaveState now, string session, string preparedContentHash)
        {
            if (!enabled || state != "prepared" || locationIndependent || string.IsNullOrEmpty(preparedContentHash)) return null;
            if (prepared == null || !prepared.Saved || now == null || !prepared.SameSavedStateAs(now)) return null;
            if (string.IsNullOrEmpty(session) || !string.Equals(preparedSession, session, StringComparison.Ordinal)) return null;
            return preparedContentHash;
        }

        /// <summary>Why a deferred admission must refuse at the pre-import capture, or null.</summary>
        internal static string PreImportStaleReason(string admission, string preparedContentHash, string preImportContentHash)
        {
            if (admission != ClassicScreenAdmissionRules.Deferred || string.Equals(preparedContentHash, preImportContentHash, StringComparison.Ordinal)) return null;
            return "The captured HMI scope after the checkpoint and baseline compile differs from the prepared capture. The admission " +
                "skipped its own export because the project had no unsaved edits and its prepared save time, so the difference is " +
                "either an edit made since preparation or a change by the baseline compile; they cannot be told apart. Nothing was " +
                "imported. Prepare the change again.";
        }

        /// <summary>The details of a prepare refused for a stale expectedContentHash: the hashes a caller needs to prepare again, not
        /// the whole baseline (which stays in the change journal). baseline.contentHash keeps its place for the two-pass pattern.</summary>
        internal static JObject StaleDetails(string kind, JObject baseline, string targetObjectPath, string expectedContentHash, JObject manifestArtifact, string journal)
        {
            var details = new JObject { ["kind"] = kind, ["expectedContentHash"] = expectedContentHash, ["contentHash"] = baseline?["contentHash"]?.DeepClone(),
                ["targetObjectPath"] = targetObjectPath, ["scopePolicy"] = baseline?["scopePolicy"]?.DeepClone(),
                ["artifactCount"] = (baseline?["artifacts"] as JObject)?.Count ?? 0,
                ["baseline"] = new JObject { ["contentHash"] = baseline?["contentHash"]?.DeepClone(), ["scopePolicy"] = baseline?["scopePolicy"]?.DeepClone(),
                    ["complete"] = baseline?["complete"]?.DeepClone(), ["manifest"] = manifestArtifact?.DeepClone() },
                ["journal"] = journal,
                ["remediation"] = "Prepare again with contentHash as expectedContentHash" + (kind == Kind ? ", or with targetContentSha256 (the target's own hash)." : ".") +
                    " The complete baseline is in the change journal (hmiEvidence.baseline) and its manifest." };
            if (kind == Kind) details["targetContentSha256"] = TargetHash(baseline, targetObjectPath);
            return details;
        }
    }
}
