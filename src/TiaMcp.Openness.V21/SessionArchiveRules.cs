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

        internal SessionArchive(string archivePath, string archiveHash, string createdByChangeId)
        { ArchivePath = archivePath; ArchiveHash = archiveHash; CreatedByChangeId = createdByChangeId; }
    }

    // --enable-session-archive: change_apply writes its full recovery archive (before.zap21, about 100 MB and 22 s on a large project)
    // only for the first change on a project in this worker session. A later change reuses that archive while the project is still
    // exactly as the previous change of the chain saved it: same TIA process and project path, IsModified false and the same
    // LastModified (FingerprintSaveState.SameSavedStateAs). Any edit or save outside the chain (the TIA editor, another client,
    // project_save of unsaved edits, a dirtying read, a change applied without save), a new worker, a failed or restored change
    // and a missing or altered archive file start a new archive. The checkpoint save and the per-block and per-screen
    // before-exports run as before.
    internal static class SessionArchiveRules
    {
        /// <summary>Null when the change may reuse the session archive; otherwise why it writes its own (the journal's basis).
        /// now: the project's save state read before the checkpoint save; archiveIntact runs last, it hashes the archive.</summary>
        internal static string OwnArchiveBasis(bool enabled, bool kindNeedsOwnArchive, SessionArchive archive, FingerprintSaveState now, Func<bool> archiveIntact)
        {
            if (!enabled) return "sessionArchiveOff";
            if (kindNeedsOwnArchive) return "kindNeedsOwnArchive";
            if (archive == null) return "noSessionArchive";
            if (now == null) return "saveStateUnavailable";
            if (!now.SameSavedStateAs(archive.Left)) return "projectChangedOutsideChain";
            if (!archiveIntact()) return "archiveMissingOrChanged";
            return null;
        }
    }
}
