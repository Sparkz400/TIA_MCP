using System.Text.Json.Nodes;
using TiaMcp.Core.Engineering;

namespace TiaMcp.Tests;

internal static class ChangeArchiveRetentionTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    // Only the archive of an applied change older than the retention goes; every other change keeps its archive.
    internal static Task PrunesOnlyOldAppliedArchives()
    {
        var root = Directory.CreateTempSubdirectory("tiamcp-retention-").FullName;
        try
        {
            string oldApplied = Change(root, "applied", Now.AddDays(-40));
            string newApplied = Change(root, "applied", Now.AddDays(-5));
            string oldFailed = Change(root, "recovery_required", Now.AddDays(-40));
            string oldRestored = Change(root, "restored", Now.AddDays(-40));
            string foreignArchive = Change(root, "applied", Now.AddDays(-40), archive: Path.Combine(root, "elsewhere.zap21"));
            File.WriteAllText(Path.Combine(root, "elsewhere.zap21"), "x");
            Directory.CreateDirectory(Path.Combine(root, "change-not-a-guid"));
            // A journal whose state is not a string is reported as an error and keeps its archive; the pass goes on.
            string oddJournal = Change(root, "applied", Now.AddDays(-40));
            File.WriteAllText(Path.Combine(oddJournal, "journal.json"), "{\"state\": 7}");

            var result = ChangeArchiveRetention.Prune(root, 30, Now);

            Check.Equal(1, result.Pruned.Count);
            Check.Equal(Path.GetFileName(oldApplied)["change-".Length..], result.Pruned[0].ChangeId);
            Check.Equal(false, File.Exists(Path.Combine(oldApplied, "before.zap21")));
            Check.Equal(true, File.Exists(Path.Combine(oldApplied, "journal.json")));
            var receipt = JsonNode.Parse(File.ReadAllText(Path.Combine(oldApplied, ChangeArchiveRetention.ReceiptName)))!;
            Check.Equal(30, receipt["retentionDays"]!.GetValue<int>());
            Check.Equal(4L, receipt["bytes"]!.GetValue<long>());
            foreach (var kept in new[] { newApplied, oldFailed, oldRestored, foreignArchive, oddJournal })
            {
                Check.Equal(true, File.Exists(Path.Combine(kept, "before.zap21")));
                Check.Equal(false, File.Exists(Path.Combine(kept, ChangeArchiveRetention.ReceiptName)));
            }
            Check.Equal(true, File.Exists(Path.Combine(root, "elsewhere.zap21")));
            Check.Equal(4, result.Kept);
            Check.Equal(1, result.Errors.Count);
            // A second run finds nothing more to prune.
            Check.Equal(0, ChangeArchiveRetention.Prune(root, 30, Now).Pruned.Count);
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }

    internal static Task RefusesOutOfRangeRetentionAndMissingDirectory()
    {
        foreach (int days in new[] { 0, -1, ChangeArchiveRetention.MaximumDays + 1 })
        {
            bool refused = false;
            try { ChangeArchiveRetention.Prune(Path.GetTempPath(), days, Now); }
            catch (ArgumentOutOfRangeException) { refused = true; }
            Check.Equal(true, refused);
        }
        Check.Equal(0, ChangeArchiveRetention.Prune(Path.Combine(Path.GetTempPath(), "tiamcp-missing-" + Guid.NewGuid().ToString("N")), 30, Now).Pruned.Count);
        return Task.CompletedTask;
    }

    private static string Change(string root, string state, DateTime updatedUtc, string? archive = null)
    {
        string id = Guid.NewGuid().ToString("N");
        string directory = Path.Combine(root, "change-" + id);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "before.zap21"), "zap!");
        var journal = new JsonObject
        {
            ["changeId"] = id, ["state"] = state, ["updatedAtUtc"] = updatedUtc.ToString("O"),
            ["recoveryArchive"] = archive ?? Path.Combine(directory, "before.zap21"),
        };
        File.WriteAllText(Path.Combine(directory, "journal.json"), journal.ToJsonString());
        return directory;
    }
}
