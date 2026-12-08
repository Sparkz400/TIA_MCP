using System;
using System.Collections.Generic;

namespace TiaMcp.Model
{
    // An instance belongs to one continuously held native ExclusiveAccess lease.
    // Never serialized, never retained across leases, never populated by a caller.
    internal sealed class HmiLeaseObservations
    {
        private readonly Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.Ordinal);
        // Where an HMI target is (its device walk), kept across imports, compiles and saves of the same lease: none of them adds,
        // removes or renames a device. Each reuse first proves the kept native objects still answer (alive), else walks again.
        private readonly Dictionary<string, object> topology = new Dictionary<string, object>(StringComparer.Ordinal);
        internal int TopologyReads { get; private set; }
        internal int TopologyReuses { get; private set; }
        internal T Get<T>(string key, Func<T> observe)
        {
            if (values.TryGetValue(key, out var value)) return (T)value;
            T result = observe(); // Failed/partial observations are never cached.
            values.Add(key, result);
            return result;
        }

        /// <summary>A target's location, read once per lease. A kept value is returned only while <paramref name="alive"/> holds for it
        /// (a throwing check counts as false); otherwise it is read again and replaces the kept one.</summary>
        internal T Topology<T>(string key, Func<T> observe, Func<T, bool> alive) where T : class
        {
            if (topology.TryGetValue(key, out var kept))
            {
                bool usable;
                try { usable = alive((T)kept); }
                catch (Exception error) when (!(error is OutOfMemoryException)) { usable = false; }
                if (usable) { TopologyReuses++; return (T)kept; }
                topology.Remove(key);
            }
            T result = observe(); // Failed/partial observations are never cached.
            TopologyReads++;
            if (result != null) topology.Add(key, result);
            return result;
        }

        /// <summary>Drops the content observations (screens, captured hashes). Target locations stay; see <see cref="Topology{T}"/>.</summary>
        internal void Invalidate() => values.Clear();
    }
}
