using System;

namespace TiaMcp.Model
{
    /// <summary>When the admission of a prepared hmi_classic_screen_edit may skip its full screen export.</summary>
    /// <remarks>
    /// Preparation captured the screen scope of a project without unsaved edits (isModified false) at one save time. At apply,
    /// a project that still has no unsaved edits and the same path and save time holds that saved content, so the admission
    /// fingerprint (mutation begin, dispatch and the stale-revision check) takes the prepared content hash instead of exporting
    /// every screen again. The proof is deferred, not dropped: the full pre-import capture after the checkpoint and baseline
    /// compile must reproduce the prepared hash before any screen is imported (<see cref="PreImportStaleReason"/>). Any other
    /// state (unsaved edits, another save, a moved project, a recovery comparison) still exports the whole scope at admission.
    /// </remarks>
    internal static class ClassicScreenAdmissionRules
    {
        internal const string Deferred = "deferred-to-pre-import";
        internal const string Captured = "captured-at-admission";

        /// <summary>The prepared content hash when the admission may defer its content proof, otherwise null (export as before).</summary>
        internal static string DeferredContentHash(string state, string baseFingerprint, string preparedContentHash,
            string projectPath, string lastModified, bool isModified, bool locationIndependent)
        {
            if (state != "prepared" || locationIndependent || isModified || string.IsNullOrEmpty(baseFingerprint) || string.IsNullOrEmpty(preparedContentHash))
                return null;
            string unchanged;
            try { unchanged = HmiEngineeringRules.ClassicScreenFingerprint(projectPath, lastModified, false, preparedContentHash, false); }
            catch (ArgumentException) { return null; }
            // Equal only when path and save time are the prepared ones and preparation itself saw no unsaved edits.
            return string.Equals(unchanged, baseFingerprint, StringComparison.Ordinal) ? preparedContentHash : null;
        }

        /// <summary>Why a deferred admission must refuse at the pre-import capture, or null. A capture taken at admission keeps
        /// the earlier rule: it proved the prepared content before the checkpoint, so a later difference is the compiler's.</summary>
        internal static string PreImportStaleReason(string admission, string preparedContentHash, string preImportContentHash)
        {
            if (admission != Deferred || string.Equals(preparedContentHash, preImportContentHash, StringComparison.Ordinal)) return null;
            return "The screen scope after the checkpoint and baseline compile differs from the prepared capture. The admission " +
                "skipped its own export because the project had no unsaved edits and its prepared save time, so the difference is " +
                "either an edit made since preparation or a change by the baseline compile; they cannot be told apart. No screen " +
                "was imported. Prepare the change again from a fresh capture.";
        }
    }
}
