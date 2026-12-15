#nullable disable
using System;
using System.Collections.Generic;

namespace TiaMcp.Openness.V21
{
    /// <summary>The recovery archive this worker session took of a project, and the changes applied on it since.</summary>
    internal sealed class SessionArchive
    {
        internal readonly string ArchivePath, ArchiveHash, CreatedByChangeId;
        // Every applied change of the chain, oldest first: retrieving the archive rolls all of them back.
        internal readonly List<string> ChangeIds = new List<string>();
        // The saved state the newest change of the chain left the project in.
        internal FingerprintSaveState Left;
        // Per HMI target (hmiPath): the first HMI change of the chain on it. Its "before" capture is the HMI content the archive holds.
        internal readonly Dictionary<string, HmiScope> HmiScopes = new Dictionary<string, HmiScope>(StringComparer.Ordinal);

        internal SessionArchive(string archivePath, string archiveHash, string createdByChangeId)
        { ArchivePath = archivePath; ArchiveHash = archiveHash; CreatedByChangeId = createdByChangeId; }
    }

    /// <summary>An HMI change's capture scope on one HMI target: kind, scope policy and the content hash of its "before" capture.</summary>
    internal sealed class HmiScope
    {
        internal readonly string ChangeId, HmiPath, Kind, Policy, BeforeContentHash;
        internal HmiScope(string changeId, string hmiPath, string kind, string policy, string beforeContentHash)
        { ChangeId = changeId; HmiPath = hmiPath; Kind = kind; Policy = policy ?? ""; BeforeContentHash = beforeContentHash; }
    }

    // --enable-session-archive: change_apply writes its full recovery archive (before.zap21, about 100 MB and 22 s on a large project)
    // only for the first change on a project in this worker session. A later change reuses that archive while the project is still
    // exactly as the previous change of the chain saved it: same TIA process and project path, IsModified false and the same
    // LastModified (FingerprintSaveState.SameSavedStateAs). Any edit or save outside the chain (the TIA editor, another client,
    // project_save of unsaved edits, a dirtying read, a change applied without save), a new worker, a failed or restored change
    // and a missing or altered archive file start a new archive. The checkpoint save and the per-block and per-screen
    // before-exports run as before. HMI kinds reuse it too: their in-place rollback uses the before-exports in their own change
    // directory, and a retrieval verifies the HMI content against the chain's first change on that HMI target (HmiScope).
    // Hardware kinds and the component coordinator's typed step always write their own.
    internal static class SessionArchiveRules
    {
        /// <summary>Null when the change may reuse the session archive; otherwise why it writes its own (the journal's basis).
        /// now: the project's save state read before the checkpoint save; archiveIntact runs last, it hashes the archive.
        /// hmi: the scope of an HMI change, else null. An HMI change restored from the archive is verified against the "before" capture
        /// of the chain's first change on its HMI target (HmiRecoveryReference), so it reuses the archive only when that change captured
        /// the same scope (kind and policy); a capture of another scope cannot be compared.</summary>
        internal static string OwnArchiveBasis(bool enabled, bool kindNeedsOwnArchive, SessionArchive archive, FingerprintSaveState now, Func<bool> archiveIntact, HmiScope hmi = null)
        {
            if (!enabled) return "sessionArchiveOff";
            if (kindNeedsOwnArchive) return "kindNeedsOwnArchive";
            if (archive == null) return "noSessionArchive";
            if (now == null) return "saveStateUnavailable";
            if (!now.SameSavedStateAs(archive.Left)) return "projectChangedOutsideChain";
            if (hmi != null && (string.IsNullOrEmpty(hmi.HmiPath) || string.IsNullOrEmpty(hmi.BeforeContentHash))) return "hmiScopeUnknown";
            if (hmi != null && archive.HmiScopes.TryGetValue(hmi.HmiPath, out var first) && (first.Kind != hmi.Kind || first.Policy != hmi.Policy))
                return "otherHmiScopeOnArchive";
            if (!archiveIntact()) return "archiveMissingOrChanged";
            return null;
        }

        /// <summary>The HMI content a retrieval of the archive must show for this HMI change: the "before" capture of the chain's first
        /// change on the same HMI target when the archive is reused, else the change's own. Between the archive and that first change
        /// only chained changes of other targets or of no HMI ran.</summary>
        internal static HmiScope HmiRecoveryReference(SessionArchive reusedArchive, HmiScope own)
            => own == null ? null : reusedArchive != null && reusedArchive.HmiScopes.TryGetValue(own.HmiPath, out var first) ? first : own;

        /// <summary>Records an applied HMI change of the chain: only the first change on each HMI target stands for the archive's content.</summary>
        internal static void RecordHmiScope(SessionArchive archive, HmiScope applied)
        {
            if (archive != null && applied != null && !string.IsNullOrEmpty(applied.HmiPath) && !archive.HmiScopes.ContainsKey(applied.HmiPath))
                archive.HmiScopes[applied.HmiPath] = applied;
        }
    }
}
