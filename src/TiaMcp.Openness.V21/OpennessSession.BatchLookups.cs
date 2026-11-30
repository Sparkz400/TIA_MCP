using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW.Blocks;

namespace TiaMcp.Openness.V21
{
    // Lookups the items of one batch change share (ChangeBatchRules.Kinds): the selected PLC, its software scopes and one
    // index of its blocks (BatchBlockIndex). A batch of 95 block_number_set items on a PLC of about 650 blocks spent about
    // 14 s per item, because every item selected the PLC by walking all hardware (twice), listed the software scopes about
    // seven times and walked all blocks about six times, reading names, namespaces and numbers natively each time; the apply
    // preflight repeated all of it and the write three walks more. Every check still runs per item, against these shared reads.
    //
    // Lifetime: one set for the preparation loop and a fresh one for the apply (preflight and writes), each inside the
    // change's exclusive access and dropped when the loop ends, so nothing outlives the batch or reaches another change. The
    // fingerprints, checkpoint, compiles and recovery read natively as before. Nothing is written while items are prepared or
    // preflighted. During the writes the block index is kept only for the kinds ChangeBatchRules.BlockIndexDuringWrites names,
    // whose apply code updates it (a verified new number) or drops it right after its write; for every other kind it is
    // switched off before the first write. The PLC selection is kept throughout: no batch kind writes hardware or PLC software.
    internal sealed partial class OpennessSession
    {
        private sealed class BatchLookups
        {
            internal Project Project;
            internal readonly Dictionary<string, PlcSelection> Plcs = new Dictionary<string, PlcSelection>(StringComparer.Ordinal);
            internal readonly Dictionary<string, List<SoftwareScope>> Scopes = new Dictionary<string, List<SoftwareScope>>(StringComparer.Ordinal);
            // A null value: the walk was truncated, so callers walk natively and refuse with their own TraversalLimit.
            internal readonly Dictionary<string, BatchBlockIndex<BlockEntry>> Blocks = new Dictionary<string, BatchBlockIndex<BlockEntry>>(StringComparer.Ordinal);
            internal bool BlocksEnabled = true;
            internal int BlockIndexBuilds, PlcSelections;
        }

        // Per thread: the static traversal helpers (SoftwareScopes, ValidateNamespaceOwnership) consult it too, and a call on
        // another thread simply reads natively.
        [ThreadStatic] private static BatchLookups _batchLookups;

        private sealed class BatchLookupScope : IDisposable
        {
            private readonly BatchLookups _previous;
            internal readonly BatchLookups Lookups;
            internal BatchLookupScope(BatchLookups lookups, BatchLookups previous) { Lookups = lookups; _previous = previous; }
            public void Dispose() => _batchLookups = _previous;
        }

        private static BatchLookupScope BeginBatchLookups(Project project)
        {
            var lookups = new BatchLookups { Project = project };
            var scope = new BatchLookupScope(lookups, _batchLookups);
            _batchLookups = lookups;
            return scope;
        }

        /// <summary>Records in the phase timing <paramref name="phase"/> wrote last how many items it handled and how often the
        /// shared lookups walked the PLC's blocks and hardware since the previous record, then starts counting anew.</summary>
        private static void RecordBatchLookups(EngineeringChange change, string phase, BatchLookups lookups, int items)
        {
            var entry = change.PhaseTimings.OfType<JObject>().LastOrDefault(row => row.Value<string>("phase") == phase);
            if (entry != null)
            {
                entry["items"] = items;
                entry["blockIndexBuilds"] = lookups.BlockIndexBuilds;
                entry["plcSelections"] = lookups.PlcSelections;
            }
            lookups.BlockIndexBuilds = 0;
            lookups.PlcSelections = 0;
        }

        private PlcSelection CachedPlcSelection(Project project, JObject args)
        {
            var lookups = _batchLookups;
            if (lookups == null || !ReferenceEquals(lookups.Project, project)) return SelectPlc(project, args);
            string key = (args.Value<string>("plcPath") ?? "") + "\n" + project.Name;
            if (lookups.Plcs.TryGetValue(key, out var cached)) return cached;
            var selected = SelectPlc(project, args);
            lookups.PlcSelections++;
            lookups.Plcs[key] = selected;
            return selected;
        }

        private static List<SoftwareScope> CachedSoftwareScopes(PlcSelection plc)
        {
            var lookups = _batchLookups;
            if (lookups == null || !lookups.BlocksEnabled || plc == null || !ReferenceEquals(lookups.Project, plc.Project)) return null;
            if (lookups.Scopes.TryGetValue(plc.Path, out var scopes)) return scopes;
            var budget = new ScanBudget(50000);
            scopes = NativeSoftwareScopes(plc, budget, null);
            if (budget.Truncated) return null;
            lookups.Scopes[plc.Path] = scopes;
            return scopes;
        }

        /// <summary>The batch's block index of <paramref name="plc"/>, built on first use; null outside a batch, while it is
        /// switched off for writes, or when the walk was truncated (the caller then walks natively and refuses as before).</summary>
        private static BatchBlockIndex<BlockEntry> CachedBlocks(PlcSelection plc)
        {
            var lookups = _batchLookups;
            if (lookups == null || !lookups.BlocksEnabled || plc == null || !ReferenceEquals(lookups.Project, plc.Project)) return null;
            if (lookups.Blocks.TryGetValue(plc.Path, out var index)) return index;
            var scopes = CachedSoftwareScopes(plc);
            if (scopes == null) return null;
            // One budget for every scope, as AllBlocks walks them.
            var budget = new ScanBudget(50000);
            index = new BatchBlockIndex<BlockEntry>(scopes.Select(scope => scope.Path));
            foreach (var scope in scopes)
            {
                // Takes from the budget per unit as SoftwareScopes does.
                if (budget.Truncated || (scope.Unit != null && !budget.Take())) break;
                foreach (var block in ScopeBlocks(scope, budget))
                {
                    var item = block.Item;
                    try { index.Add(scope.Path, block.Path, item.Name, item.Namespace, BlockNumberKind(item), block, () => item.Number); }
                    // Two blocks on one canonical path: the native walks tolerate that, so the callers walk natively too.
                    catch (InvalidOperationException) { budget.Truncated = true; break; }
                }
            }
            lookups.BlockIndexBuilds++;
            lookups.Blocks[plc.Path] = budget.Truncated ? null : index;
            return lookups.Blocks[plc.Path];
        }

        /// <summary>After a block_number_set write whose number was read back: the index takes the new number. A no-op outside a batch.</summary>
        private static void NoteBlockNumberWritten(PlcSelection plc, string blockPath, long number)
        {
            var lookups = _batchLookups;
            if (lookups == null || plc == null || !lookups.Blocks.TryGetValue(plc.Path, out var index) || index == null) return;
            try { index.SetNumber(blockPath, number); }
            catch (InvalidOperationException) { lookups.Blocks.Remove(plc.Path); }
        }

        /// <summary>Right after a write that renames, deletes or moves blocks: the next lookup walks the PLC again.</summary>
        private static void DropBlockIndex(PlcSelection plc)
        {
            var lookups = _batchLookups;
            if (lookups != null && plc != null) lookups.Blocks.Remove(plc.Path);
        }

        /// <summary>Before the first write of a kind whose apply does not maintain the block index: every block and scope lookup reads natively.</summary>
        private static void SwitchOffBlockIndex(BatchLookups lookups)
        {
            lookups.BlocksEnabled = false;
            lookups.Blocks.Clear();
            lookups.Scopes.Clear();
        }
    }
}
