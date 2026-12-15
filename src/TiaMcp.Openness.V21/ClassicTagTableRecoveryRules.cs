#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Model
{
    /// <summary>In-place recovery and recheck of a Classic tag-table import (OpennessSession.ClassicTagTableRecovery) without Siemens
    /// objects: which captures they compare and what each comparison allows.</summary>
    internal static class ClassicTagTableRecoveryRules
    {
        /// <summary>The capture policies of a tag-table import (ClassicImportReuseRules.Policy): only these cover the tables in place.</summary>
        internal static bool TagTablePolicy(string scopePolicy) =>
            scopePolicy == HmiPreservationRules.ClassicTagTablePolicy || scopePolicy == HmiPreservationRules.ClassicTagTablesOnlyPolicy;

        /// <summary>Each captured artifact's content hash by identity path.</summary>
        internal static Dictionary<string, string> Hashes(JObject manifest) =>
            ((manifest?["artifacts"] as JObject) ?? throw new ArgumentException("The capture has no artifacts.")).Properties()
                .ToDictionary(p => p.Name, p => p.Value.Value<string>("contentSha256") ?? p.Value.Value<string>("sha256"), StringComparer.Ordinal);

        /// <summary>Whether two captures hold the same artifacts with the same content.</summary>
        internal static bool Unchanged(IDictionary<string, string> before, IDictionary<string, string> after) =>
            before.Count == after.Count && before.All(p => after.TryGetValue(p.Key, out var hash) && string.Equals(hash, p.Value, StringComparison.Ordinal));

        /// <summary>Only the target table changed, or (createdPath set) only the created table appeared; throws otherwise.</summary>
        internal static void RequireOnlyTarget(IDictionary<string, string> before, IDictionary<string, string> after, string targetPath, string createdPath)
        {
            HmiPreservationRules.RequireUnrelatedPreserved(before, after, createdPath == null ? new[] { targetPath } : Array.Empty<string>(), createdPath == null ? Array.Empty<string>() : new[] { createdPath });
        }
    }
}
