#nullable disable
using System;
using System.Collections.Generic;
using System.Xml.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// One export of every block, type and tag table of a PLC, shared by the items of one batch change that run the deletion
    /// dependency scan (block_delete, tag_delete, constant_delete; OpennessSession.BatchLookups.cs). Before, each item exported
    /// every other object of the PLC once while it was prepared, again in the apply preflight and again before its delete.
    /// <para>The rows keep the walk order of the native scan. A block or type keeps the distinct attribute and text values of its
    /// export (all DependencyRules.Mentions searches); a tag table keeps its document, because a tag or constant target removes
    /// its own declaration from its table's export first. An export the native scan would have refused is kept as the refusal
    /// and thrown for every item that reaches it. <see cref="Check"/> answers one item as the native scan would: the same
    /// refusals in the same order, the same exported count and the same references in walk order, or null when only the
    /// native scan can answer (the walk stopped early).</para>
    /// <para>It stays exact across writes only by its owner's updates after each verified write: a deleted block's row goes,
    /// a table that lost a tag or constant is exported again before its next use. Siemens-free so its rules are tested
    /// offline (tests/TiaMcp.HardwareEngineering.Tests/BatchSharedScanChecks.cs).</para>
    /// </summary>
    /// <typeparam name="T">The native object a row stands for.</typeparam>
    internal sealed class BatchDependencyScan<T>
    {
        /// <summary>The native scan refuses once it would export more objects than this.</summary>
        internal const int MaxExported = 2000;

        internal sealed class Row
        {
            internal string Path;
            internal T Item;
            // A block or type: the distinct values of its export. A tag table: its export.
            internal string[] Values;
            internal XDocument Table;
            // The refusal the native scan raises when it reaches this object.
            internal Exception Failure;
            // A written table: exported again before its next use.
            internal bool Stale;
        }

        internal sealed class Outcome
        {
            internal int Exported;
            internal List<string> References = new List<string>();
        }

        private readonly List<Row> _rows = new List<Row>();

        /// <summary>Rows enough for any item: the limit plus the item's own row it skips, plus one to reach the refusal.</summary>
        internal const int Capacity = MaxExported + 2;

        internal int Count => _rows.Count;

        internal bool IsFull => _rows.Count >= Capacity;

        /// <summary>True when the walk stopped at <see cref="Capacity"/> with objects left: an item that does not reach the limit
        /// within the rows is answered natively.</summary>
        internal bool Partial { get; private set; }

        internal IEnumerable<Row> Rows => _rows;

        internal void MarkPartial() => Partial = true;

        internal Row AddValues(string path, T item, string[] values) => Append(new Row { Path = path, Item = item, Values = values ?? throw new ArgumentNullException(nameof(values)) });

        internal Row AddTable(string path, T item, XDocument table) => Append(new Row { Path = path, Item = item, Table = table ?? throw new ArgumentNullException(nameof(table)) });

        internal Row AddFailure(string path, T item, Exception failure) => Append(new Row { Path = path, Item = item, Failure = failure ?? throw new ArgumentNullException(nameof(failure)) });

        private Row Append(Row row)
        {
            if (IsFull) throw new InvalidOperationException("The dependency scan holds " + Capacity + " rows already.");
            _rows.Add(row);
            return row;
        }

        /// <summary>Replaces what a row holds after it was exported again.</summary>
        internal static void Fill(Row row, string[] values, XDocument table, Exception failure)
        {
            if ((values == null ? 0 : 1) + (table == null ? 0 : 1) + (failure == null ? 0 : 1) != 1)
                throw new ArgumentException("A row holds exactly one of values, table or failure.");
            row.Values = values; row.Table = table; row.Failure = failure; row.Stale = false;
        }

        /// <summary>After a verified delete of the object at <paramref name="path"/>. False when no row has the path; the owner
        /// then drops the scan.</summary>
        internal bool Remove(string path) => _rows.RemoveAll(row => row.Path == path) > 0;

        /// <summary>After a verified write that changed the object at <paramref name="path"/> (a table that lost a tag or constant):
        /// its row is exported again before its next use. False when no row has the path; the owner then drops the scan.</summary>
        internal bool MarkStale(string path)
        {
            bool found = false;
            foreach (var row in _rows) if (row.Path == path) { row.Stale = true; found = true; }
            return found;
        }

        /// <summary>The dependency scan of one deletion, as the native walk would compute it.</summary>
        /// <param name="ownerPath">The path of the deleted object's native owner: the block or type itself, or a tag's table.</param>
        /// <param name="skipOwner">True for a block or type: its own row is not inspected and not counted.</param>
        /// <param name="name">The deleted symbol's name.</param>
        /// <param name="declarationKind">For a tag or constant (SW.Tags.PlcTag or SW.Tags.PlcUserConstant): its own declaration is
        /// removed from its table's export before the search. Null otherwise.</param>
        /// <param name="refresh">Exports a stale row again (natively) and fills it with <see cref="Fill"/>.</param>
        /// <returns>The exported count and the referencing paths in walk order, or null when only the native scan can answer.</returns>
        internal Outcome Check(string ownerPath, bool skipOwner, string name, string declarationKind, Action<Row> refresh)
        {
            var outcome = new Outcome();
            foreach (var row in _rows.ToArray())
            {
                if (skipOwner && string.Equals(row.Path, ownerPath, StringComparison.Ordinal)) continue;
                if (++outcome.Exported > MaxExported) throw new BridgeException("DependencyCoverageIncomplete", "Deletion dependency scan exceeds " + MaxExported + " exported objects.");
                if (row.Stale) refresh(row);
                if (row.Failure != null) throw row.Failure;
                bool mentions;
                try
                {
                    mentions = row.Table == null ? DependencyRules.MentionsAny(row.Values, name)
                        : DependencyRules.Mentions(declarationKind == null ? row.Table : DependencyRules.WithoutSelectedDeclaration(row.Table, row.Path, ownerPath, declarationKind, name), name);
                }
                catch (Exception ex) when (!(ex is BridgeException)) { throw new BridgeException("DependencyCoverageIncomplete", "Cannot inspect " + row.Path + ": " + ex.Message); }
                if (mentions) outcome.References.Add(row.Path);
            }
            return Partial ? null : outcome;
        }
    }
}
