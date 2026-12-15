using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Tests;

internal static class SessionArchiveTests
{
    private const string Path = @"C:\p\P.ap21";
    private const string Saved1 = "2026-12-15T07:22:26.4662538Z|Utc", Saved2 = "2026-12-15T07:26:30.2235250Z|Utc";

    private static FingerprintSaveState State(bool modified = false, string lastModified = Saved1, int? process = 100, string path = Path) => new(process, path, lastModified, modified);

    // The session archive as the previous applied and saved change of the chain left it.
    private static SessionArchive Chain() =>
        new(@"C:\a\change-1\before.zap21", "hash", "1") { Left = State() };

    private static string? Basis(SessionArchive? archive, FingerprintSaveState? now, bool enabled = true, bool ownKind = false, bool intact = true) =>
        SessionArchiveRules.OwnArchiveBasis(enabled, ownKind, archive, now, () => intact);

    internal static Task LaterChangesReuseTheSessionArchiveOnlyFromTheStateTheChainSaved()
    {
        // Skipped: the project is exactly as the previous change of the chain saved it.
        Check.Equal<string?>(null, Basis(Chain(), State()));
        Check.Equal<string?>(null, Basis(Chain(), State(path: @"c:\P\p.AP21")));
        // Off by default: every change writes its own archive.
        Check.Equal("sessionArchiveOff", Basis(Chain(), State(), enabled: false));
        // First change on the project in this worker (a new worker starts empty), or after a failed or restored change dropped the chain.
        Check.Equal("noSessionArchive", Basis(null, State()));
        // A Classic screen edit or the component coordinator's typed step always takes its own archive.
        Check.Equal("kindNeedsOwnArchive", Basis(Chain(), State(), ownKind: true));
        // Edits outside the worker: unsaved (IsModified) or saved (LastModified changed).
        Check.Equal("projectChangedOutsideChain", Basis(Chain(), State(modified: true)));
        Check.Equal("projectChangedOutsideChain", Basis(Chain(), State(lastModified: Saved2)));
        // Another TIA process or another project.
        Check.Equal("projectChangedOutsideChain", Basis(Chain(), State(process: 101)));
        Check.Equal("projectChangedOutsideChain", Basis(Chain(), State(process: null)));
        Check.Equal("projectChangedOutsideChain", Basis(Chain(), State(path: @"C:\p\Other.ap21")));
        // An unreadable save state, or a chain that never recorded a saved state, cannot be continued.
        Check.Equal("saveStateUnavailable", Basis(Chain(), null));
        Check.Equal("projectChangedOutsideChain", Basis(new SessionArchive(@"C:\a\before.zap21", "hash", "1"), State()));
        Check.Equal("projectChangedOutsideChain", Basis(new SessionArchive(@"C:\a\before.zap21", "hash", "1") { Left = State(modified: true) }, State(modified: true)));
        // A deleted or altered archive file is replaced by a new one.
        Check.Equal("archiveMissingOrChanged", Basis(Chain(), State(), intact: false));
        return Task.CompletedTask;
    }

    internal static Task TheSessionArchiveIsHashedOnlyWhenTheChainHolds()
    {
        bool hashed = false;
        Func<bool> intact = () => { hashed = true; return true; };
        SessionArchiveRules.OwnArchiveBasis(true, false, Chain(), State(modified: true), intact);
        SessionArchiveRules.OwnArchiveBasis(false, false, Chain(), State(), intact);
        Check.Equal(false, hashed);
        Check.Equal<string?>(null, SessionArchiveRules.OwnArchiveBasis(true, false, Chain(), State(), intact));
        Check.Equal(true, hashed);
        return Task.CompletedTask;
    }

    internal static Task AReusedSessionArchiveCountsAsTheRecoveryArchiveMilestone()
    {
        var progress = ChangeMilestoneRules.From("applied", new JArray("prechange_project_saved", "recovery_archive_reused", "mutation_applied", "compile_finished", "changed_project_saved"), null);
        Check.Equal("done", (string)progress["milestones"]!.Single(m => (string)m["milestone"]! == "recoveryArchiveCreated")["status"]!);
        return Task.CompletedTask;
    }
}
