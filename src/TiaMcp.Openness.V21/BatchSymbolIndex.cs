#nullable disable
using System;
using System.Collections.Generic;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// The tag, user-constant and system-constant names of one software scope, read once for the items of one batch change
    /// (OpennessSession.BatchLookups.cs). RejectTagNameCollision read every name of every tag table of the scope for each item,
    /// in preparation, again in the apply preflight and again before each write. The names are kept as a multiset compared
    /// ignoring case (OrdinalIgnoreCase, as the native check compares), so a name TIA holds twice is still taken after one of
    /// them is removed. It stays exact across writes only by the owner's updates after each verified write; an update it
    /// cannot apply throws, and the owner then drops the index. Siemens-free so its rules are tested offline
    /// (tests/TiaMcp.HardwareEngineering.Tests/BatchSharedScanChecks.cs).
    /// </summary>
    internal sealed class BatchSymbolIndex
    {
        private readonly Dictionary<string, int> _names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <param name="names">Every tag, user-constant and system-constant name of the scope, as the native walk read them.</param>
        internal BatchSymbolIndex(IEnumerable<string> names)
        {
            foreach (string name in names) Add(name);
        }

        internal int Count { get; private set; }

        /// <summary>True when a tag or constant of the scope uses <paramref name="name"/>, ignoring case.</summary>
        internal bool Contains(string name) => name != null && _names.ContainsKey(name);

        /// <summary>After a verified create: the scope holds one name more. A null name throws.</summary>
        internal void Add(string name)
        {
            if (name == null) throw new InvalidOperationException("A tag or constant without a name cannot be indexed.");
            _names[name] = _names.TryGetValue(name, out int count) ? count + 1 : 1;
            Count++;
        }

        /// <summary>After a verified delete, or the old name of a verified rename. A name the index does not hold throws.</summary>
        internal void Remove(string name)
        {
            if (name == null || !_names.TryGetValue(name, out int count)) throw new InvalidOperationException("No indexed tag or constant has the name " + name + ".");
            if (count == 1) _names.Remove(name); else _names[name] = count - 1;
            Count--;
        }

        /// <summary>After a verified rename from <paramref name="oldName"/> to <paramref name="newName"/>.</summary>
        internal void Rename(string oldName, string newName)
        {
            if (newName == null) throw new InvalidOperationException("A tag or constant without a name cannot be indexed.");
            Remove(oldName);
            Add(newName);
        }

        /// <summary>Whether the shared index may answer a collision check for <paramref name="name"/>. The native check skips the
        /// edited member itself by reference; that only matters when the requested name equals the member's own name ignoring
        /// case (a case-only rename), and that case keeps the native check.</summary>
        /// <param name="name">The requested name.</param>
        /// <param name="exceptName">The current name of the edited member, or null when nothing is excluded (a create).</param>
        internal static bool Answers(string name, string exceptName) => exceptName == null || !string.Equals(name, exceptName, StringComparison.OrdinalIgnoreCase);
    }
}
