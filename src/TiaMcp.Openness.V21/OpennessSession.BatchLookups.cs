using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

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
    //
    // Further shared reads (30 November, second pass), each built on first use:
    // - the F-I/O address ranges of the PLC (FIoAddressRanges: a walk of all project hardware, every item's attribute infos
    //   and Startdrive's drive telegrams), which tag_create, source_upsert and the structured block edits read once or twice
    //   per item and phase. Kept through the writes for every kind: no batch kind writes hardware.
    // - the tag, user-constant and system-constant names of the change's scope (BatchSymbolIndex) for RejectTagNameCollision,
    //   which read every name of every tag table per item and phase (tag_create, constant_create, constant_set). Kept through
    //   the writes only for ChangeBatchRules.SymbolIndexDuringWrites, whose apply code takes each verified name into it.
    // - one export of every block, type and tag table (BatchDependencyScan) for CheckDeleteDependencies, which exported all of
    //   them once per item and phase (block_delete, tag_delete, constant_delete). Kept through the writes only for
    //   ChangeBatchRules.DependencyScanDuringWrites, whose apply code removes a deleted block's row or marks the changed table.
    // - an index of the PLC's types (BatchBlockIndex over TypeEntry) for type_rename, which walked every type about four times
    //   per item and phase. Switched off before the first write for every kind: no write reads it.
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
            // Per PLC path. Kept for the whole batch: hardware is never written by a batch kind.
            internal readonly Dictionary<string, List<(string IoType, int StartByte, int LengthBits, string Path)>> FIoRanges =
                new Dictionary<string, List<(string IoType, int StartByte, int LengthBits, string Path)>>(StringComparer.Ordinal);
            internal int FIoRangeReads;
            // Per software scope path.
            internal readonly Dictionary<string, BatchSymbolIndex> Symbols = new Dictionary<string, BatchSymbolIndex>(StringComparer.Ordinal);
            internal bool SymbolsEnabled = true;
            internal int SymbolIndexBuilds;
            // Per PLC path; a null value: the walk was truncated, so every item scans natively and refuses as before.
            internal readonly Dictionary<string, BatchDependencyScan<IEngineeringObject>> Dependencies = new Dictionary<string, BatchDependencyScan<IEngineeringObject>>(StringComparer.Ordinal);
            internal bool DependenciesEnabled = true;
            internal int DependencyScanBuilds, DependencyExports;
            // Per PLC path; a null value as for Blocks.
            internal readonly Dictionary<string, BatchBlockIndex<TypeEntry>> Types = new Dictionary<string, BatchBlockIndex<TypeEntry>>(StringComparer.Ordinal);
            internal bool TypesEnabled = true;
            internal int TypeIndexBuilds;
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
                entry["typeIndexBuilds"] = lookups.TypeIndexBuilds;
                entry["symbolIndexBuilds"] = lookups.SymbolIndexBuilds;
                entry["dependencyScanBuilds"] = lookups.DependencyScanBuilds;
                // Every export the shared dependency scan made: its builds and the tables it exported again after a write.
                entry["dependencyExports"] = lookups.DependencyExports;
                entry["fIoRangeReads"] = lookups.FIoRangeReads;
            }
            lookups.BlockIndexBuilds = 0;
            lookups.PlcSelections = 0;
            lookups.TypeIndexBuilds = 0;
            lookups.SymbolIndexBuilds = 0;
            lookups.DependencyScanBuilds = 0;
            lookups.DependencyExports = 0;
            lookups.FIoRangeReads = 0;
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

        /// <summary>Before the first write: switches off every shared structure the kind's apply does not keep exact, and
        /// returns which ones stay on, for the write phase's timing entry.</summary>
        private static JObject KeepSharedLookupsForWrites(BatchLookups lookups, string kind)
        {
            bool blocks = ChangeBatchRules.KeepsBlockIndexDuringWrites(kind), symbols = ChangeBatchRules.KeepsSymbolIndexDuringWrites(kind),
                dependencies = ChangeBatchRules.KeepsDependencyScanDuringWrites(kind);
            if (!blocks) SwitchOffBlockIndex(lookups);
            if (!symbols) { lookups.SymbolsEnabled = false; lookups.Symbols.Clear(); }
            if (!dependencies) { lookups.DependenciesEnabled = false; lookups.Dependencies.Clear(); }
            // No write reads the type index.
            lookups.TypesEnabled = false;
            lookups.Types.Clear();
            return new JObject { ["blockIndex"] = blocks, ["symbolIndex"] = symbols, ["dependencyScan"] = dependencies, ["typeIndex"] = false, ["fIoRanges"] = true };
        }

        /// <summary>The F-I/O address ranges of <paramref name="plc"/>, read once per batch (a walk of all project hardware); a
        /// copy, so no caller can change the shared list. Outside a batch the native read.</summary>
        private static List<(string IoType, int StartByte, int LengthBits, string Path)> FIoAddressRanges(PlcSelection plc)
        {
            var lookups = _batchLookups;
            if (lookups == null || plc == null || !ReferenceEquals(lookups.Project, plc.Project)) return NativeFIoAddressRanges(plc);
            if (!lookups.FIoRanges.TryGetValue(plc.Path, out var ranges))
            {
                // A refusal (TraversalLimit) is not kept: the next item reads again and refuses the same way.
                ranges = NativeFIoAddressRanges(plc);
                lookups.FIoRangeReads++;
                lookups.FIoRanges[plc.Path] = ranges;
            }
            return new List<(string IoType, int StartByte, int LengthBits, string Path)>(ranges);
        }

        /// <summary>The batch's tag and constant names of the software scope <paramref name="scopePath"/>, read once; null
        /// outside a batch or while switched off for the writes (the caller then reads natively).</summary>
        private static BatchSymbolIndex CachedSymbols(PlcSelection plc, string scopePath)
        {
            var lookups = _batchLookups;
            if (lookups == null || !lookups.SymbolsEnabled || plc == null || scopePath == null || !ReferenceEquals(lookups.Project, plc.Project)) return null;
            if (lookups.Symbols.TryGetValue(scopePath, out var symbols)) return symbols;
            var scope = ResolveSoftwareScope(plc, scopePath);
            if (scope.Tags == null) return null;
            // The same reads as the native check: every tag, user constant and system constant of every table of the scope.
            symbols = new BatchSymbolIndex(ScopeSymbolNames(scope.Tags));
            lookups.SymbolIndexBuilds++;
            lookups.Symbols[scopePath] = symbols;
            return symbols;
        }

        /// <summary>After a verified create, rename (<paramref name="oldName"/> to <paramref name="newName"/>) or delete
        /// (<paramref name="newName"/> null) of a tag or constant: the scope's shared names follow. An update the index cannot
        /// apply drops it. A no-op outside a batch or before the index was built.</summary>
        private static void NoteSymbolWritten(string scopePath, string oldName, string newName)
        {
            var lookups = _batchLookups;
            if (lookups == null || scopePath == null || !lookups.Symbols.TryGetValue(scopePath, out var symbols)) return;
            try
            {
                if (oldName == null) symbols.Add(newName);
                else if (newName == null) symbols.Remove(oldName);
                else symbols.Rename(oldName, newName);
            }
            catch (InvalidOperationException) { lookups.Symbols.Remove(scopePath); }
        }

        /// <summary>The batch's export of every block, type and tag table of <paramref name="plc"/>, in the native scan's walk
        /// order, built on first use; null outside a batch, while switched off for the writes, or when the walk was truncated
        /// (each item then scans natively and refuses as before). <paramref name="directory"/> takes the temporary exports.</summary>
        private BatchDependencyScan<IEngineeringObject> CachedDependencyScan(PlcSelection plc, string directory)
        {
            var lookups = _batchLookups;
            if (lookups == null || !lookups.DependenciesEnabled || plc == null || !ReferenceEquals(lookups.Project, plc.Project)) return null;
            if (lookups.Dependencies.TryGetValue(plc.Path, out var scan)) return scan;
            var budget = new ScanBudget(50000);
            scan = new BatchDependencyScan<IEngineeringObject>();
            string path = Path.Combine(directory, "dependency-scan.xml");
            bool Add(IEngineeringObject item, string identity)
            {
                if (scan.IsFull) { scan.MarkPartial(); return false; }
                ExportDependencyRow(scan, null, item, identity, path);
                return true;
            }
            // The native scan's walk: per scope its blocks, then its types, then its tag tables, under one budget.
            foreach (var scope in SoftwareScopes(plc, budget))
            {
                if (scan.Partial) break;
                foreach (var block in ScopeBlocks(scope, budget)) if (!Add(block.Item, block.Path)) break;
                if (scan.Partial) break;
                foreach (var type in ScopeTypes(scope, budget)) if (!Add(type.Item, type.Path)) break;
                if (scan.Partial) break;
                foreach (var table in TagTables(scope.Tags, scope.Path + "/tags", budget)) if (!Add(table.Item, table.Path)) break;
            }
            lookups.DependencyScanBuilds++;
            lookups.Dependencies[plc.Path] = budget.Truncated ? null : scan;
            return lookups.Dependencies[plc.Path];
        }

        /// <summary>Exports one object as the native scan does and keeps what its check needs, or the refusal the native scan
        /// raises for it. With <paramref name="row"/> set, refills that row (a table exported again after a write).</summary>
        private void ExportDependencyRow(BatchDependencyScan<IEngineeringObject> scan, BatchDependencyScan<IEngineeringObject>.Row row, IEngineeringObject item, string identity, string path)
        {
            string[] values = null;
            System.Xml.Linq.XDocument table = null;
            Exception failure = null;
            var lookups = _batchLookups;
            if (lookups != null) lookups.DependencyExports++;
            try
            {
                if (item is PlcBlock block)
                {
                    try { block.Export(new FileInfo(path), ExportOptions.WithDefaults, DocumentInfoOptions.None); }
                    catch (Exception refused) when (!(refused is BridgeException))
                    {
                        // As CheckDeleteDependencies: TIA refuses to export some blocks, among them generated safety blocks.
                        throw new BridgeException("DependencyCoverageIncomplete", "Cannot inspect " + identity + ": " + refused.Message + " " + BlockTraits(block));
                    }
                }
                else if (item is PlcType type) type.Export(new FileInfo(path), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                else ((PlcTagTable)item).Export(new FileInfo(path), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                var xml = EngineeringSources.ReadXml(File.ReadAllText(path));
                if (item is PlcTagTable) table = xml; else values = DependencyRules.Values(xml);
            }
            catch (BridgeException refusal) { failure = refusal; }
            catch (Exception ex) { failure = new BridgeException("DependencyCoverageIncomplete", "Cannot inspect " + identity + ": " + ex.Message); }
            finally { if (File.Exists(path)) File.Delete(path); }
            if (row != null) BatchDependencyScan<IEngineeringObject>.Fill(row, values, table, failure);
            else if (failure != null) scan.AddFailure(identity, item, failure);
            else if (table != null) scan.AddTable(identity, item, table);
            else scan.AddValues(identity, item, values);
        }

        /// <summary>After a block_delete whose readback found the block gone: its row leaves the shared scan. A block that turned
        /// inconsistent since its export (it referenced the deleted block in a way the token match missed) is exported again
        /// before its next use, so its refusal surfaces as it would natively. A path the scan does not hold drops the scan.</summary>
        private static void NoteDependencyObjectDeleted(PlcSelection plc, string objectPath)
        {
            var lookups = _batchLookups;
            if (lookups == null || plc == null || !lookups.Dependencies.TryGetValue(plc.Path, out var scan) || scan == null) return;
            if (!scan.Remove(objectPath)) { lookups.Dependencies.Remove(plc.Path); return; }
            foreach (var row in scan.Rows)
            {
                if (row.Failure != null || !(row.Item is PlcBlock block)) continue;
                // A block whose state cannot be read is exported again too; the export then fails or succeeds as natively.
                bool consistent;
                try { consistent = block.IsConsistent; } catch (Exception) { consistent = false; }
                if (!consistent) row.Stale = true;
            }
        }

        /// <summary>After a verified tag or constant delete: its table is exported again before its next use. A path the scan
        /// does not hold drops the scan.</summary>
        private static void NoteDependencyTableChanged(PlcSelection plc, string tablePath)
        {
            var lookups = _batchLookups;
            if (lookups == null || plc == null || !lookups.Dependencies.TryGetValue(plc.Path, out var scan) || scan == null) return;
            if (!scan.MarkStale(tablePath)) lookups.Dependencies.Remove(plc.Path);
        }

        /// <summary>The batch's index of the PLC's types (BatchBlockIndex without numbers), built on first use; null outside a
        /// batch, during the writes, or when the walk was truncated (the caller then walks natively).</summary>
        private static BatchBlockIndex<TypeEntry> CachedTypes(PlcSelection plc)
        {
            var lookups = _batchLookups;
            if (lookups == null || !lookups.TypesEnabled || plc == null || !ReferenceEquals(lookups.Project, plc.Project)) return null;
            if (lookups.Types.TryGetValue(plc.Path, out var index)) return index;
            var scopes = CachedSoftwareScopes(plc);
            if (scopes == null) return null;
            var budget = new ScanBudget(50000);
            index = new BatchBlockIndex<TypeEntry>(scopes.Select(scope => scope.Path));
            foreach (var scope in scopes)
            {
                if (budget.Truncated || (scope.Unit != null && !budget.Take())) break;
                foreach (var type in ScopeTypes(scope, budget))
                {
                    try { index.Add(scope.Path, type.Path, type.Item.Name, type.Item.Namespace, null, type, null); }
                    catch (InvalidOperationException) { budget.Truncated = true; break; }
                }
            }
            lookups.TypeIndexBuilds++;
            lookups.Types[plc.Path] = budget.Truncated ? null : index;
            return lookups.Types[plc.Path];
        }
    }
}
