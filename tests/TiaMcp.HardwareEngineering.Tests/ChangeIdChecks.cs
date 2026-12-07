using TiaMcp.Openness.V21;

// change_status resolves a unique leading part of a changeId; everything else keeps the full id.
internal static class ChangeIdChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        string Refused(Action action) { try { action(); } catch (BridgeException error) { return error.Code; } return null; }
        const string A = "13b3b619be95479a8354d9c5b67d2828", B = "13b3b619ffff479a8354d9c5b67d2828", C = "e9a98161b6e142d6a9d3022d12a76225";

        Check(ChangeIdRules.IsFull(A) && !ChangeIdRules.IsPrefix(A), "a full id is not a prefix");
        Check(ChangeIdRules.IsPrefix("13b3b619") && ChangeIdRules.IsPrefix("13B3B619BE") && !ChangeIdRules.IsPrefix("13b3b61") && !ChangeIdRules.IsPrefix("13b3b61g") && !ChangeIdRules.IsPrefix("../../x1234"),
              "a prefix is 8..31 hex characters, nothing else");
        Check(ChangeIdRules.Resolve("e9a98161", new[] { A, B, C }) == C && ChangeIdRules.Resolve("E9A98161B6", new[] { A, C, C.ToUpperInvariant() }) == C,
              "a unique prefix resolves, case ignored, duplicates counted once");
        Check(Refused(() => ChangeIdRules.Resolve("13b3b619", new[] { A, B, C })) == "AmbiguousChangeId" && ChangeIdRules.Resolve("13b3b619b", new[] { A, B }) == A,
              "an ambiguous prefix refuses until it is long enough");
        Check(Refused(() => ChangeIdRules.Resolve("00000000", new[] { A, C })) == "ChangeNotFound", "an unmatched prefix is not found");
        Check(Refused(() => ChangeIdRules.Resolve("13b3b619", new[] { "13b3b619-not-a-guid", "13b3b619" })) == "ChangeNotFound", "only well-formed ids are candidates");
        return count;
    }
}
