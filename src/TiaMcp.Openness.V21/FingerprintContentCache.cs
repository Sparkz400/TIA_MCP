#nullable disable
using System;

namespace TiaMcp.Openness.V21
{
    /// <summary>The save state of an open project as TIA reports it: the marker the content cache relies on.</summary>
    internal sealed class FingerprintSaveState
    {
        internal readonly int? ProcessId;
        internal readonly string ProjectPath, LastModified;
        internal readonly bool IsModified;

        internal FingerprintSaveState(int? processId, string projectPath, string lastModified, bool isModified)
        { ProcessId = processId; ProjectPath = projectPath; LastModified = lastModified; IsModified = isModified; }

        /// <summary>Only a saved project in a known TIA process can be recognized again.</summary>
        internal bool Saved => ProcessId != null && !IsModified && !string.IsNullOrEmpty(ProjectPath) && !string.IsNullOrEmpty(LastModified);

        internal bool SameSavedStateAs(FingerprintSaveState other) => Saved && other != null && other.Saved && ProcessId == other.ProcessId
            && string.Equals(ProjectPath, other.ProjectPath, StringComparison.OrdinalIgnoreCase) && string.Equals(LastModified, other.LastModified, StringComparison.Ordinal);
    }

    // A change fingerprint reads the whole project (hardware, software scopes, every block's native fingerprints) on every run:
    // at prepare, twice during shared-mutation admission, before the checkpoint and after the save. Between an applied-and-saved
    // change and the next one the project is usually untouched, so the last read is kept and reused, but only while TIA reports
    // the project as saved (IsModified false) with the same LastModified, in the same TIA process, for the same sort of read
    // (ContentKind) and target blocks (the target set only while the kept read holds an inconsistent block, ServesTargets). The fingerprint
    // value is the one a full read would produce; anything else is read again, and the journal names why (MissReason).
    //
    // The cache holds one entry. It is dropped before every worker operation that is not part of the prepare/apply/status
    // sequence of a prepared (non-library) change, and by the worker itself before it saves, mutates or closes a project,
    // so the worker's own writes never rely on the marker. The marker alone covers edits made outside the worker
    // (the TIA user interface, another Openness client) between those operations.
    internal sealed class FingerprintContentCache<T> where T : class
    {
        private FingerprintSaveState _state;
        private string _variant;
        private T _content;

        internal T Find(FingerprintSaveState now, string variant) => MissReason(now, variant) == null ? _content : null;

        /// <summary>Why Find returns nothing, or null when it returns the kept content: fingerprintContent.fullReadReasons.</summary>
        internal string MissReason(FingerprintSaveState now, string variant)
        {
            if (_content == null) return "noneKept";
            if (now == null || !now.SameSavedStateAs(_state)) return "saveStateChanged";
            return string.Equals(variant, _variant, StringComparison.Ordinal) ? null : "otherKind";
        }

        /// <summary>Keeps the content only if the project was saved, and in the same saved state, both before and after it was read.</summary>
        internal bool Store(FingerprintSaveState before, FingerprintSaveState after, string variant, T content)
        {
            Clear();
            if (content == null || variant == null || before == null || !before.SameSavedStateAs(after)) return false;
            _state = after; _variant = variant; _content = content;
            return true;
        }

        internal void Clear() { _state = null; _variant = null; _content = null; }
    }

    internal static class FingerprintContentRules
    {
        /// <summary>True for the worker operations that leave the kept project content in place: the prepare, admission, apply
        /// and status steps of a non-library prepared change, and session status. Every other operation drops it first.</summary>
        /// <param name="kind">change_prepare's kind.</param>
        /// <param name="changeId">The changeId of a mutation_begin's change_apply/change_restore arguments.</param>
        /// <param name="admittedOperation">The operation of the shared mutation in progress, for mutation_dispatch and mutation_end.</param>
        /// <param name="admittedChangeId">Its changeId.</param>
        internal static bool Keeps(string operation, string kind, string mutationOperation, string changeId, string admittedOperation, string admittedChangeId)
        {
            switch (operation)
            {
                case "session_status": case "change_status": case "bridge_info": return true;
                case "change_prepare": return !string.IsNullOrEmpty(kind) && !kind.StartsWith("library_", StringComparison.Ordinal);
                case "mutation_begin": return EngineeringChange(mutationOperation, changeId);
                case "mutation_dispatch": case "mutation_end": return EngineeringChange(admittedOperation, admittedChangeId);
                default: return false;
            }
        }

        // Reads that export or list project content and write nothing (--enable-fingerprint-reuse). On 15 December block_read and
        // block_interface between consecutive block imports dropped the kept read, so every prepare read the whole PLC again (24-31 s).
        // They still count as operations outside the change sequence (BatchPreflightRunReason). An export that leaves the project
        // modified is caught by the save-state marker, as an edit outside the worker is.
        private static readonly System.Collections.Generic.HashSet<string> ContentReads = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
        {
            "discover", "project_inventory", "block_read", "block_interface", "xref_query", "software_inspect", "type_read", "tag_table_read",
            "call_graph", "symbol_trace", "instance_lookup", "plc_tag_references", "hmi_inspect", "hmi_references", "hmi_capabilities",
            "hmi_classic_tag_tables", "hmi_classic_tag_references", "hmi_classic_screen_compose", "hmi_classic_screen_capture", "hmi_content_fingerprint"
        };

        /// <summary>True for a read that keeps the kept project content when reuse is on (it is still dropped when reuse is off).</summary>
        internal static bool KeepsAcrossRead(string operation) => operation != null && ContentReads.Contains(operation);

        private static bool EngineeringChange(string operation, string changeId) =>
            (operation == "change_apply" || operation == "change_restore") && !string.IsNullOrEmpty(changeId) && !changeId.StartsWith("lib-", StringComparison.Ordinal);

        /// <summary>The cache key besides the project: the kind (inconsistent data types refuse per kind, tag imports read block
        /// metadata only), with the target blocks (an inconsistent target refuses, a bystander does not) and the inconsistent
        /// targets that source_upsert replaces from generated source, each upper-cased and sorted.</summary>
        internal static string Variant(string kind, System.Collections.Generic.IEnumerable<string> targetBlockNames, System.Collections.Generic.IEnumerable<string> generatedSourceTargets = null)
            => kind + "\n" + Names(targetBlockNames) + (generatedSourceTargets == null ? "" : "\ngenerated\n" + Names(generatedSourceTargets));

        private static string Names(System.Collections.Generic.IEnumerable<string> blockNames)
        {
            var names = new System.Collections.Generic.SortedSet<string>(StringComparer.Ordinal);
            foreach (string name in blockNames ?? Array.Empty<string>()) names.Add((name ?? "").ToUpperInvariant());
            return string.Join("\n", names);
        }

        /// <summary>The cache key of a read: what of the change kind the project-wide read depends on. A tag-table import reads
        /// block metadata only, and a library change refuses an inconsistent data type (EngineeringFingerprintRules.RequireConsistentType);
        /// every other kind reads the same content, so a change of another kind can reuse it (an SCL batch, then block imports).</summary>
        internal static string ContentKind(string kind, bool tagImport) => tagImport ? "tagImportBlockMetadataOnly" : kind == "library" ? "library" : "project";

        /// <summary>Whether a read made for keptTargets (a Variant) also serves targets. The target set changes a block's entry only
        /// for an inconsistent block (EngineeringFingerprintRules.ReadBlockContent): a read without one holds the same content for
        /// every target set, as on 15 December, when each field change targeted another block and every prepare read in full.</summary>
        /// <summary>Why a source_upsert batch must run its apply-time preflight (every item prepared again), or null when it may
        /// skip it: reuse is on, the project was saved when the items were checked at preparation, no worker operation outside
        /// the prepare/apply sequence ran since (operationDrops counts them), and the project is in that same saved state now,
        /// right before the first write, after the checkpoint save and the baseline compile. Everything the source_upsert
        /// checks read (PLC selection, scope, group and namespace, the target blocks with their language, consistency and
        /// protection, F-I/O address ranges, block numbers, a patch's generated source) is project content, so the saved state
        /// stands for all of it. The baseline compile compiles unchanged sources: it can make an inconsistent block
        /// consistent, which no source_upsert check refuses. On 15 December the preflight took 142 s after a 148 s preparation.</summary>
        internal static string BatchPreflightRunReason(bool reuseEnabled, string kind, FingerprintSaveState prepared, long preparedDrops, FingerprintSaveState now, long nowDrops)
        {
            if (!reuseEnabled) return "reuseOff";
            if (kind != "source_upsert") return "kindNotCovered";
            if (prepared == null || !prepared.Saved) return "unsavedAtPrepare";
            if (nowDrops != preparedDrops) return "otherWorkerOperation";
            return prepared.SameSavedStateAs(now) ? null : "saveStateChanged";
        }

        internal static bool ServesTargets(string keptTargets, string targets, int keptInconsistentBlocks)
            => keptInconsistentBlocks == 0 || string.Equals(keptTargets, targets, StringComparison.Ordinal);
    }

    /// <summary>The after-fingerprint of a standard PLC block change with --enable-fingerprint-reuse: every block's metadata is
    /// read again, but a block's native fingerprints are taken from the read the change was admitted with when the block is no
    /// target and its metadata (name, path, number, language, modification time, protection, consistency, system-group provenance)
    /// is unchanged. Between that read and the after-fingerprint only this worker's checkpoint save, compiles, write and save ran
    /// under the exclusive lease; a compile rewrites no source, and a block it regenerates (an instance DB) gets a new modification
    /// time. A block whose native fingerprints changed without its modification time would keep its admitted fingerprints: a later
    /// full read (change_restore after the kept read was dropped) then differs and refuses as StaleRevision.</summary>
    internal static class IncrementalFingerprintRules
    {
        private static readonly string[] Metadata = { "name", "path", "number", "language", "modified", "protected", "consistent", "nativeSystemGroup" };

        /// <summary>The admitted read's block entries by path.</summary>
        internal static System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject> Index(Newtonsoft.Json.Linq.JArray software)
        {
            var index = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(StringComparer.Ordinal);
            foreach (var scope in software ?? new Newtonsoft.Json.Linq.JArray())
                foreach (var block in (scope["blocks"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray())
                    if (block is Newtonsoft.Json.Linq.JObject entry && entry.Value<string>("path") is string path) index[path] = entry;
            return index;
        }

        /// <summary>Whether the admitted entry's native result stands for this block now: no target, a native result was taken
        /// (fingerprints, or no provider), and every metadata field is equal.</summary>
        internal static bool Reuses(Newtonsoft.Json.Linq.JObject admitted, Newtonsoft.Json.Linq.JObject now, bool target)
        {
            if (target || admitted == null || now == null) return false;
            string mode = admitted.Value<string>("fingerprintMode");
            if (mode != "nativeFingerprints" && mode != "metadataNoNativeProvider") return false;
            foreach (string field in Metadata)
                if (!Newtonsoft.Json.Linq.JToken.DeepEquals(admitted[field], now[field])) return false;
            return true;
        }
    }
}
