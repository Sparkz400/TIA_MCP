using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Core.Engineering;

/// <summary>
/// Opt-in pruning of change_apply recovery archives (--change-archive-retention-days). Each applied change keeps a compressed
/// copy of the whole project taken before its write (often around 100 MB), so the change directory grows without bound. Only
/// the archive of a change whose journal says <c>applied</c> and was last updated more than the retention period ago is
/// deleted; prepared, failed, recovery_required, restored or unreadable changes keep theirs. The journal stays as it is (the
/// worker owns it) and an <c>archive-pruned.json</c> receipt beside it records what was removed; change_restore then refuses,
/// as it does for any missing archive.
/// </summary>
public static class ChangeArchiveRetention
{
    public const int MinimumDays = 1;
    public const int MaximumDays = 3650;
    public const string ReceiptName = "archive-pruned.json";

    public sealed record PrunedArchive(string ChangeId, string Archive, long Bytes);

    public sealed record Result(IReadOnlyList<PrunedArchive> Pruned, int Kept, IReadOnlyList<string> Errors)
    {
        public long PrunedBytes => Pruned.Sum(item => item.Bytes);
    }

    public static Result Prune(string changesDirectory, int retentionDays, DateTime nowUtc)
    {
        if (retentionDays is < MinimumDays or > MaximumDays)
            throw new ArgumentOutOfRangeException(nameof(retentionDays), "Retention must be " + MinimumDays + ".." + MaximumDays + " days.");
        var pruned = new List<PrunedArchive>();
        var errors = new List<string>();
        int kept = 0;
        if (!Directory.Exists(changesDirectory)) return new Result(pruned, kept, errors);
        var cutoff = nowUtc.ToUniversalTime().AddDays(-retentionDays);
        foreach (var directory in Directory.EnumerateDirectories(changesDirectory, "change-*"))
        {
            string id = Path.GetFileName(directory)["change-".Length..];
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try
            {
                if (Candidate(directory, id, cutoff) is not string archive) { kept++; continue; }
                long bytes = new FileInfo(archive).Length;
                // The receipt first: if the delete then fails, the receipt says so and the archive is still there.
                var receipt = new JsonObject
                {
                    ["changeId"] = id,
                    ["archive"] = archive,
                    ["bytes"] = bytes,
                    ["retentionDays"] = retentionDays,
                    ["prunedAtUtc"] = nowUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    ["note"] = "The recovery archive of this applied change was deleted by --change-archive-retention-days; change_restore can no longer recover from it.",
                };
                File.WriteAllText(Path.Combine(directory, ReceiptName), receipt.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Delete(archive);
                pruned.Add(new PrunedArchive(id, archive, bytes));
            }
            // InvalidOperationException/FormatException: a journal field of another JSON type (GetValue<string>); that change keeps its archive.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                errors.Add(id + ": " + error.Message);
            }
        }
        return new Result(pruned, kept, errors);
    }

    // The archive to delete, or null to keep it: an applied change older than the cutoff whose journal names a .zap21
    // archive inside its own directory.
    private static string? Candidate(string directory, string id, DateTime cutoff)
    {
        string journalPath = Path.Combine(directory, "journal.json");
        if (!File.Exists(journalPath)) return null;
        JsonNode? journal;
        using (var stream = File.OpenRead(journalPath)) journal = JsonNode.Parse(stream);
        if (journal is not JsonObject data) return null;
        if (data["changeId"]?.GetValue<string>() is string journalId && !string.Equals(journalId, id, StringComparison.OrdinalIgnoreCase)) return null;
        if (data["state"]?.GetValue<string>() != "applied") return null;
        if (data["updatedAtUtc"]?.GetValue<string>() is not string updated
            || !DateTime.TryParse(updated, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var updatedUtc)
            || updatedUtc >= cutoff) return null;
        if (data["recoveryArchive"]?.GetValue<string>() is not string archive || !Path.IsPathFullyQualified(archive)) return null;
        string full = Path.GetFullPath(archive);
        string own = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(own, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(".zap21", StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(full) ? full : null;
    }
}
