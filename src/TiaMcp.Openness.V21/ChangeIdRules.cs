#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcp.Openness.V21
{
    // change_status accepts a unique leading part of a changeId (at least 8 hex characters), as summaries and people quote
    // them short. Only the read-only change_status resolves prefixes; apply, restore and every write still need the full id.
    internal static class ChangeIdRules
    {
        internal const int MinimumPrefix = 8;

        internal static bool IsFull(string id) => id != null && id.Length == 32 && Guid.TryParseExact(id, "N", out _);

        /// <summary>True for 8..31 hexadecimal characters: a candidate prefix, never a full id.</summary>
        internal static bool IsPrefix(string id) => id != null && id.Length >= MinimumPrefix && id.Length < 32 && id.All(Uri.IsHexDigit);

        /// <summary>The one candidate that starts with the prefix (case ignored). Refuses ChangeNotFound for none and
        /// AmbiguousChangeId, naming up to five matches, for more than one.</summary>
        internal static string Resolve(string prefix, IEnumerable<string> candidates)
        {
            if (!IsPrefix(prefix)) throw new BridgeException("InvalidRequest", "A changeId prefix must be " + MinimumPrefix + "..31 hexadecimal characters.");
            var matches = candidates.Where(candidate => IsFull(candidate) && candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(candidate => candidate.ToLowerInvariant()).Distinct(StringComparer.Ordinal).OrderBy(candidate => candidate, StringComparer.Ordinal).ToList();
            if (matches.Count == 0) throw new BridgeException("ChangeNotFound", "No change of this session or saved journal has an id starting with " + prefix + ".");
            if (matches.Count > 1)
                throw new BridgeException("AmbiguousChangeId", matches.Count + " changes have an id starting with " + prefix + " (" + string.Join(", ", matches.Take(5))
                    + (matches.Count > 5 ? ", ..." : "") + "); give more characters or the full 32-character id.");
            return matches[0];
        }
    }
}
