#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcp.Model;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// One walk of a PLC's blocks, shared by the items of one batch change (OpennessSession.BatchLookups.cs). Without it every
    /// item walked every block of its scope (or of the whole PLC) about six times during preparation, again during the apply
    /// preflight and three more times during its write, reading each block's name, namespace and number natively each time.
    /// The index holds each block's scope, path, name, namespace and number kind as read once; a block's number is read on
    /// first need and then kept. It is valid only while nothing is written: the owner drops it before any write that could
    /// change a block's name, namespace, group or existence, and updates a number only after that number's verified readback.
    /// Siemens-free so its rules are tested offline (tests/TiaMcp.HardwareEngineering.Tests/BatchBlockIndexChecks.cs).
    /// The same index holds a PLC's types for type_rename (CachedTypes), with no number kind and no number reader: types are
    /// named per scope and namespace like blocks, and nothing asks a type for a number.
    /// </summary>
    /// <typeparam name="T">The native block entry a row stands for.</typeparam>
    internal sealed class BatchBlockIndex<T>
    {
        internal sealed class Row
        {
            internal string ScopePath, Path, Name, Namespace, NumberKind;
            internal T Item;
            internal long? Number;
            internal Func<long> ReadNumber;
        }

        private readonly List<string> _scopes;
        private readonly Dictionary<string, List<Row>> _byScope = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
        private readonly Dictionary<string, Row> _byPath = new Dictionary<string, Row>(StringComparer.Ordinal);

        /// <param name="scopePaths">The software scopes of the PLC in traversal order (PLC first, then units).</param>
        internal BatchBlockIndex(IEnumerable<string> scopePaths)
        {
            _scopes = scopePaths.ToList();
            foreach (string scope in _scopes) _byScope[scope] = new List<Row>();
        }

        /// <summary>Native number reads made so far; each row reads its number at most once.</summary>
        internal int NumberReads { get; private set; }

        internal int Count => _byPath.Count;

        /// <summary>Adds one block as the walk found it. A namespace of null is stored as "" (the native filters compare it so).</summary>
        internal void Add(string scopePath, string path, string name, string nameSpace, string numberKind, T item, Func<long> readNumber)
        {
            if (!_byScope.TryGetValue(scopePath, out var rows)) throw new InvalidOperationException("Unknown software scope " + scopePath + ".");
            var row = new Row { ScopePath = scopePath, Path = path, Name = name, Namespace = nameSpace ?? "", NumberKind = numberKind, Item = item, ReadNumber = readNumber };
            // Two blocks never share a canonical path; if a walk returned one twice the index would hide one of them.
            if (_byPath.ContainsKey(path)) throw new InvalidOperationException("Two blocks share the path " + path + ".");
            _byPath.Add(path, row);
            rows.Add(row);
        }

        /// <summary>The blocks of one scope in walk order; none for a scope the PLC does not have.</summary>
        internal IReadOnlyList<Row> InScope(string scopePath) => scopePath != null && _byScope.TryGetValue(scopePath, out var rows) ? rows : (IReadOnlyList<Row>)Array.Empty<Row>();

        /// <summary>Every block of every scope, scopes in traversal order.</summary>
        internal IEnumerable<Row> All => _scopes.SelectMany(scope => _byScope[scope]);

        /// <summary>The blocks of one scope and namespace named <paramref name="name"/> (ignoring case), optionally only those
        /// directly in <paramref name="groupPath"/>; the caller refuses none or several as its native walk did.</summary>
        internal Row[] Find(string scopePath, string nameSpace, string groupPath, string name) =>
            InScope(scopePath).Where(row => row.Namespace == (nameSpace ?? "") && (groupPath == null || ObjectIdentity.ParentPath(row.Path) == groupPath)
                && string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();

        internal long Number(Row row)
        {
            if (row.Number == null) { row.Number = row.ReadNumber(); NumberReads++; }
            return row.Number.Value;
        }

        /// <summary>A block of the PLC other than <paramref name="exceptPath"/> whose number kind (FB, FC, OB or DB) and number
        /// equal the request, or null. Numbers are read only for blocks of that kind.</summary>
        internal Row NumberHolder(string numberKind, long number, string exceptPath) =>
            All.FirstOrDefault(row => row.Path != exceptPath && row.NumberKind == numberKind && Number(row) == number);

        /// <summary>Records a block's new number after its write was read back natively. An unknown path throws: the owner then
        /// drops the index instead of keeping one it cannot keep exact.</summary>
        internal void SetNumber(string path, long number)
        {
            if (!_byPath.TryGetValue(path, out var row)) throw new InvalidOperationException("No indexed block has the path " + path + ".");
            row.Number = number;
        }
    }
}
