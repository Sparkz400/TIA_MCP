using TiaMcp.Openness.V21;

// The block index one batch change shares between its items (BatchBlockIndex, used by OpennessSession.BatchLookups.cs):
// lookups as the native walks filtered, number collisions read once per block, and the kinds that keep it across writes.
internal static class BatchBlockIndexChecks
{
    private const string Plc = "/projects/P/devices/CPU/items/Rack/items/CPU/plc/PLC_1";
    private const string Unit = Plc + "/units/U";

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }

        var reads = new Dictionary<string, int>(StringComparer.Ordinal);
        var numbers = new Dictionary<string, long>(StringComparer.Ordinal);
        BatchBlockIndex<string> Index()
        {
            reads.Clear(); numbers.Clear();
            var index = new BatchBlockIndex<string>(new[] { Plc, Unit });
            void Add(string scope, string group, string name, string nameSpace, string kind, long number)
            {
                string path = TiaMcp.Model.ObjectIdentity.ObjectPath(group, name, nameSpace);
                numbers[path] = number;
                index.Add(scope, path, name, nameSpace, kind, path, () => { reads[path] = reads.TryGetValue(path, out int n) ? n + 1 : 1; return numbers[path]; });
            }
            Add(Plc, Plc + "/blocks", "Main", null, "OB", 1);
            Add(Plc, Plc + "/blocks", "Motor", null, "FB", 10);
            Add(Plc, Plc + "/blocks/groups/Lines", "Line1", null, "FC", 10);
            Add(Plc, Plc + "/blocks/groups/Lines", "Line1_DB", null, "DB", 10);
            Add(Plc, Plc + "/blocks/groups/Lines", "Line2", null, "FC", 11);
            Add(Unit, Unit + "/blocks", "Line1", "Ns", "FC", 12);
            Add(Unit, Unit + "/blocks", "Helper", null, "FC", 13);
            return index;
        }

        // Lookups.
        var blocks = Index();
        Check(blocks.Count == 7 && blocks.InScope(Plc).Count == 5 && blocks.InScope(Unit).Count == 2 && blocks.InScope(Plc + "/units/Other").Count == 0 && blocks.InScope(null).Count == 0,
              "rows are kept per software scope; an unknown scope has none");
        Check(blocks.All.Select(row => row.Name).SequenceEqual(new[] { "Main", "Motor", "Line1", "Line1_DB", "Line2", "Line1", "Helper" }), "every block, scopes in traversal order and blocks in walk order");
        Check(blocks.InScope(Plc).All(row => row.Namespace == "") && blocks.InScope(Unit)[0].Namespace == "Ns", "a missing namespace is stored as the empty namespace the native filters compare");
        Check(blocks.Find(Plc, "", Plc + "/blocks/groups/Lines", "line1").Single().Item.EndsWith("/groups/Lines/Line1", StringComparison.Ordinal), "a name is found ignoring case in its scope, namespace and group");
        Check(blocks.Find(Plc, "", Plc + "/blocks", "Line1").Length == 0 && blocks.Find(Plc, "", null, "Line1").Length == 1, "an exact group excludes other groups; without one the whole scope counts");
        Check(blocks.Find(Unit, "", null, "Line1").Length == 0 && blocks.Find(Unit, "Ns", null, "Line1").Length == 1 && blocks.Find(Unit, null, null, "Helper").Length == 1,
              "the namespace must match; null asks for the empty namespace");
        Check(blocks.Find(Plc, "", null, "Line1").Single().ScopePath == Plc && blocks.Find(Unit, "Ns", null, "LINE1").Single().ScopePath == Unit, "a name in another scope is another block");
        Check(Throws(() => new BatchBlockIndex<string>(new[] { Plc }).Add(Unit, Unit + "/blocks/X", "X", null, "FC", "x", () => 1)), "a block of an unknown scope is refused");
        var twice = new BatchBlockIndex<string>(new[] { Plc });
        twice.Add(Plc, Plc + "/blocks/X", "X", null, "FC", "x", () => 1);
        Check(Throws(() => twice.Add(Plc, Plc + "/blocks/X", "X", null, "FC", "x", () => 1)), "one path twice is refused, so no block is hidden");

        // Number collisions.
        blocks = Index();
        string motor = Plc + "/blocks/Motor", line1 = Plc + "/blocks/groups/Lines/Line1", line2 = Plc + "/blocks/groups/Lines/Line2";
        Check(blocks.NumberHolder("FC", 11, line1)?.Path == line2 && blocks.NumberHolder("FC", 12, line1)?.Path == Unit + "/blocks/namespaces/Ns/Line1",
              "a number another block of the same kind uses is taken, in any scope of the PLC");
        Check(blocks.NumberHolder("FC", 10, line1) == null && blocks.NumberHolder("FB", 10, motor) == null && blocks.NumberHolder("FC", 20, line1) == null,
              "the block's own number, the same number of another kind (FB, DB) and an unused number are free");
        Check(blocks.NumberHolder("DB", 10, line1)?.Path == Plc + "/blocks/groups/Lines/Line1_DB", "a DB number is taken by a DB");
        Check(reads.Count > 0 && !reads.ContainsKey(motor) && !reads.ContainsKey(Plc + "/blocks/Main"), "numbers are read only for blocks of the requested kind");
        for (int item = 0; item < 95; item++) blocks.NumberHolder("FC", 1000 + item, line1);
        Check(reads.Values.All(n => n == 1) && blocks.NumberReads == reads.Count, "95 checks read each block's number once");

        // A verified renumber updates the index; the next check sees the project as it is after the write.
        numbers[line2] = 30;
        blocks.SetNumber(line2, 30);
        Check(blocks.NumberHolder("FC", 11, line1) == null && blocks.NumberHolder("FC", 30, line1)?.Path == line2 && reads[line2] == 1,
              "after a renumber the old number is free and the new one taken, without another native read");
        Check(Throws(() => blocks.SetNumber(Plc + "/blocks/Missing", 5)), "a number for an unindexed block throws, so the owner drops the index");
        var fresh = Index();
        fresh.SetNumber(line2, 40);
        Check(fresh.NumberHolder("FC", 40, line1)?.Path == line2 && !reads.ContainsKey(line2), "a number set before its first read is not read natively");

        // The kinds that keep the index across their writes; every other batch kind writes with native lookups.
        Check(ChangeBatchRules.BlockIndexDuringWrites.All(kind => ChangeBatchRules.Kinds.Contains(kind)), "only batch kinds keep the index during writes");
        foreach (string kind in new[] { "block_number_set", "block_attributes_set", "block_rename", "block_delete" })
            Check(ChangeBatchRules.KeepsBlockIndexDuringWrites(kind), kind + " keeps the index during its writes");
        foreach (string kind in ChangeBatchRules.Kinds.Except(ChangeBatchRules.BlockIndexDuringWrites))
            Check(!ChangeBatchRules.KeepsBlockIndexDuringWrites(kind), kind + " switches the index off before its first write");
        Check(!ChangeBatchRules.KeepsBlockIndexDuringWrites("Block_Number_Set") && !ChangeBatchRules.KeepsBlockIndexDuringWrites(null), "the kind is matched exactly");

        // Per-item progress in progress.json.
        var at = new DateTime(2026, 11, 30, 19, 29, 0, DateTimeKind.Utc);
        var start = ChangeBatchRules.ItemProgress("write", 0, 95, 0, null, at);
        Check(start.Value<string>("stage") == "write" && start.Value<int>("completedItems") == 0 && start.Value<int>("totalItems") == 95 && start.Value<int>("currentIndex") == 0
              && start["averageItemMilliseconds"].Type == Newtonsoft.Json.Linq.JTokenType.Null && start["estimatedRemainingMilliseconds"].Type == Newtonsoft.Json.Linq.JTokenType.Null
              && start["lastItemMilliseconds"].Type == Newtonsoft.Json.Linq.JTokenType.Null && start.Value<string>("updatedAtUtc") == "2026-11-30T19:29:00.0000000Z",
              "before the first item: item 0 runs, nothing finished, no estimate");
        var middle = ChangeBatchRules.ItemProgress("prepare", 10, 95, 140_000, 13_500, at);
        Check(middle.Value<int>("currentIndex") == 10 && middle.Value<long>("averageItemMilliseconds") == 14_000 && middle.Value<long>("lastItemMilliseconds") == 13_500
              && middle.Value<long>("estimatedRemainingMilliseconds") == 85 * 14_000 && middle.Value<long>("elapsedMilliseconds") == 140_000,
              "after ten items: the next index runs, with the average and a plain extrapolation of the rest");
        var done = ChangeBatchRules.ItemProgress("preflight", 95, 95, 95_000, 900, at);
        Check(done["currentIndex"].Type == Newtonsoft.Json.Linq.JTokenType.Null && done.Value<long>("estimatedRemainingMilliseconds") == 0 && done.Value<int>("completedItems") == 95,
              "after the last item no item runs and nothing remains");
        Check(ThrowsRange(() => ChangeBatchRules.ItemProgress("write", 96, 95, 0, null, at)) && ThrowsRange(() => ChangeBatchRules.ItemProgress("write", -1, 95, 0, null, at))
              && ThrowsRange(() => ChangeBatchRules.ItemProgress("write", 0, 0, 0, null, at)), "a count outside the batch is refused");
        return count;
    }

    private static bool ThrowsRange(Action action)
    {
        try { action(); return false; }
        catch (ArgumentOutOfRangeException) { return true; }
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (InvalidOperationException) { return true; }
    }
}
