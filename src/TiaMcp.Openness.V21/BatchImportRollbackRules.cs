#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>Whether a block_import_xml batch that TIA refused inside Blocks.Import can be rolled back in place, and which items.
    /// On 15 December 2026 a batch refused at item 2 left items 0..1 imported and the change recovery_required; change_restore
    /// refused with FingerprintUnavailable because the written FBs were inconsistent, and on the attached user-owned TIA only a
    /// worker restart released the project (about 8 minutes). The rollback imports each written item's before-export again,
    /// compiles the PLC and reads every target back (OpennessSession.RollBackRefusedBatchImport). It covers only what it can
    /// restore exactly: the refused item is the last one dispatched, every earlier item returned, and every target of a written
    /// item existed and has its XML before-export. A written item that created a block is not covered.</summary>
    internal static class BatchImportRollbackRules
    {
        internal sealed class Member
        {
            internal bool Dispatched, Returned;
            internal string[] BlockNames;
            internal string[] BackedUpBlocks;
        }

        internal sealed class Plan
        {
            internal int RefusedIndex;
            internal int[] Written;
            internal string Refusal;
        }

        internal static Plan Decide(IReadOnlyList<Member> members)
        {
            var refused = Enumerable.Range(0, members.Count).Where(i => members[i].Dispatched && !members[i].Returned).ToArray();
            if (refused.Length != 1) return new Plan { RefusedIndex = -1, Written = Array.Empty<int>(), Refusal = "No single item was refused inside the native import." };
            int index = refused[0];
            var written = Enumerable.Range(0, index).ToArray();
            if (written.Any(i => !members[i].Dispatched || !members[i].Returned) || Enumerable.Range(index + 1, members.Count - index - 1).Any(i => members[i].Dispatched))
                return new Plan { RefusedIndex = index, Written = written, Refusal = "The items were not written in order up to the refused one." };
            foreach (int i in written)
            {
                var created = members[i].BlockNames.Except(members[i].BackedUpBlocks, StringComparer.OrdinalIgnoreCase).ToArray();
                if (created.Length > 0)
                    return new Plan { RefusedIndex = index, Written = written, Refusal = "items[" + i + "] created " + string.Join(", ", created) + ", which has no before-export to import again." };
            }
            return new Plan { RefusedIndex = index, Written = written };
        }
    }
}
