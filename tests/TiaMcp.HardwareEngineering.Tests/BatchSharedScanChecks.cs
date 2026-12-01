using System.Xml.Linq;
using TiaMcp.Openness.V21;

// The scope names and the dependency scan one batch change shares between its items (BatchSymbolIndex, BatchDependencyScan,
// used by OpennessSession.BatchLookups.cs): each answers an item as the native per-item walk did, and follows verified writes.
internal static class BatchSharedScanChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }

        // Scope names.
        var names = new BatchSymbolIndex(new[] { "Level", "Pump_On", "pump_on", "MAX_SPEED" });
        Check(names.Count == 4 && names.Contains("level") && names.Contains("PUMP_ON") && names.Contains("Max_Speed") && !names.Contains("Pump") && !names.Contains(null),
              "scope names are found ignoring case, as the native check compares");
        names.Remove("PUMP_ON");
        Check(names.Contains("Pump_On") && names.Count == 3, "a name TIA holds twice is still taken after one of them goes");
        names.Remove("pump_on");
        Check(!names.Contains("Pump_On"), "the last one frees the name");
        names.Add("Valve");
        names.Rename("Level", "Level_Old");
        Check(names.Contains("valve") && names.Contains("LEVEL_OLD") && !names.Contains("Level") && names.Count == 3, "a create adds its name, a rename replaces the old name");
        Check(Throws<InvalidOperationException>(() => names.Remove("Unknown")) && Throws<InvalidOperationException>(() => names.Add(null))
              && Throws<InvalidOperationException>(() => names.Rename("Unknown", "X")) && names.Count == 3,
              "an update the index cannot apply throws (the owner drops the index) and changes nothing");
        Check(BatchSymbolIndex.Answers("New", null) && BatchSymbolIndex.Answers("New", "Old") && !BatchSymbolIndex.Answers("old", "Old") && !BatchSymbolIndex.Answers("Old", "Old"),
              "a create or a rename to another name is answered from the index; a case-only rename keeps the native check");

        // The values a scan keeps search exactly as the document search did.
        var samples = new[]
        {
            "<Document><Text>Pump</Text></Document>",
            "<Document><Call Name=\"Pump\"/></Document>",
            "<Document><Text>PumpStation _Pump Pump2 ÄPump Pumpé</Text></Document>",
            "<Document><Text><![CDATA[CALL \"pump\"(x := 1);]]></Text></Document>",
            "<Document><A>Motor</A><B Name=\"Other\">Line</B></Document>",
            "<Document><Text>\"A.B[2]\"</Text></Document>",
            "<Document><Text>A-B2</Text></Document>",
        };
        foreach (string symbol in new[] { "Pump", "Motor", "A.B[2]", "Line" })
            foreach (string sample in samples)
            {
                var document = XDocument.Parse(sample);
                if (DependencyRules.Mentions(document, symbol) != DependencyRules.MentionsAny(DependencyRules.Values(document), symbol))
                    throw new InvalidOperationException("Values differ from the document search for " + symbol + " in " + sample);
            }
        Check(true, "the kept values of an export answer every sample as the document search does");
        Check(DependencyRules.Values(XDocument.Parse("<D><A x=\"1\">1</A><B y=\"1\"/></D>")).SequenceEqual(new[] { "1" }), "each distinct value is kept once");
        Check(Throws<ArgumentException>(() => DependencyRules.MentionsAny(new[] { "x" }, " ")), "a blank symbol is refused as before");

        // The dependency scan against a reference of the native per-item walk.
        const string Plc = "/projects/P/devices/CPU/items/Rack/items/CPU/plc/PLC_1";
        var objects = new List<(string Path, string Xml, Exception Failure)>
        {
            (Plc + "/blocks/Main", "<Document><SW.Blocks.OB><Call Name=\"Motor\"/><Text>Level</Text></SW.Blocks.OB></Document>", null),
            (Plc + "/blocks/Motor", "<Document><SW.Blocks.FB><Text>Motor internal</Text></SW.Blocks.FB></Document>", null),
            (Plc + "/blocks/Unused", "<Document><SW.Blocks.FC><Text>nothing</Text></SW.Blocks.FC></Document>", null),
            (Plc + "/blocks/FOB_RTG1", null, new BridgeException("DependencyCoverageIncomplete", "Cannot inspect " + Plc + "/blocks/FOB_RTG1: refused")),
            (Plc + "/types/UDT_Motor", "<Document><SW.Types.PlcStruct><Member Name=\"Speed\"/></SW.Types.PlcStruct></Document>", null),
            (Plc + "/tags/Default", Table(("SW.Tags.PlcTag", "Level"), ("SW.Tags.PlcTag", "Spare"), ("SW.Tags.PlcUserConstant", "Limit")), null),
            (Plc + "/tags/Other", Table(("SW.Tags.PlcTag", "Unrelated")) .Replace("</SW.Tags.PlcTagTable>", "<Comment>uses Limit</Comment></SW.Tags.PlcTagTable>"), null),
        };
        BatchDependencyScan<string> Scan(IEnumerable<(string Path, string Xml, Exception Failure)> rows)
        {
            var scan = new BatchDependencyScan<string>();
            foreach (var (path, xml, failure) in rows)
            {
                if (failure != null) scan.AddFailure(path, path, failure);
                else if (path.Contains("/tags/")) scan.AddTable(path, path, XDocument.Parse(xml));
                else scan.AddValues(path, path, DependencyRules.Values(XDocument.Parse(xml)));
            }
            return scan;
        }
        var targets = new (string Owner, bool Skip, string Name, string Declaration)[]
        {
            (Plc + "/blocks/Unused", true, "Unused", null),
            (Plc + "/blocks/Motor", true, "Motor", null),
            (Plc + "/blocks/FOB_RTG1", true, "FOB_RTG1", null),
            (Plc + "/types/UDT_Motor", true, "UDT_Motor", null),
            (Plc + "/tags/Default", false, "Spare", "SW.Tags.PlcTag"),
            (Plc + "/tags/Default", false, "Level", "SW.Tags.PlcTag"),
            (Plc + "/tags/Default", false, "Limit", "SW.Tags.PlcUserConstant"),
            (Plc + "/tags/Default", false, "Absent", "SW.Tags.PlcTag"),
        };
        var withoutFailure = objects.Where(row => row.Failure == null).ToList();
        foreach (var list in new[] { objects, withoutFailure })
        {
            var scan = Scan(list);
            foreach (var target in targets)
            {
                string expected = Outcome(() => Describe(NativeScan(list, target.Owner, target.Skip, target.Name, target.Declaration)));
                string actual = Outcome(() => Describe(scan.Check(target.Owner, target.Skip, target.Name, target.Declaration, _ => throw new InvalidOperationException("No row is stale."))));
                if (expected != actual) throw new InvalidOperationException("Shared scan differs for " + target.Name + ": native " + expected + ", shared " + actual);
            }
        }
        Check(true, "every target gets the native scan's refusal, exported count and references in walk order, with and without an unexportable block");
        var shared = Scan(withoutFailure);
        Check(Describe(shared.Check(Plc + "/blocks/Motor", true, "Motor", null, null)) == "5:" + Plc + "/blocks/Main", "a referenced block names its referencing block; its own row is not counted");
        Check(Describe(shared.Check(Plc + "/tags/Default", false, "Level", "SW.Tags.PlcTag", null)) == "6:" + Plc + "/blocks/Main", "a tag's own declaration is no reference, a use elsewhere is");
        Check(Describe(shared.Check(Plc + "/tags/Default", false, "Limit", "SW.Tags.PlcUserConstant", null)) == "6:" + Plc + "/tags/Other", "a constant used in another table is referenced");
        Check(Outcome(() => Describe(Scan(objects).Check(Plc + "/blocks/Unused", true, "Unused", null, null))).StartsWith("DependencyCoverageIncomplete", StringComparison.Ordinal)
              && Outcome(() => Describe(Scan(objects).Check(Plc + "/blocks/FOB_RTG1", true, "FOB_RTG1", null, null))).StartsWith("6:", StringComparison.Ordinal),
              "an unexportable block refuses every item but its own deletion");
        Check(Outcome(() => Describe(shared.Check(Plc + "/tags/Default", false, "Absent", "SW.Tags.PlcTag", null))).StartsWith("DependencyCoverageIncomplete:Cannot inspect " + Plc + "/tags/Default", StringComparison.Ordinal),
              "a tag missing from its own table's export refuses as the native scan does");

        // The 2000-object limit, and a walk that stopped at the scan's capacity.
        var many = Enumerable.Range(0, BatchDependencyScan<string>.MaxExported + 1).Select(i => (Plc + "/blocks/B" + i, "<D><T>x" + i + "</T></D>", (Exception)null)).ToList();
        var full = Scan(many);
        Check(Describe(full.Check(Plc + "/blocks/B7", true, "B7", null, null)) == "2000:" && Outcome(() => Describe(full.Check(Plc + "/tags/T", false, "Q", "SW.Tags.PlcTag", null))).StartsWith("DependencyCoverageIncomplete:Deletion dependency scan exceeds 2000", StringComparison.Ordinal),
              "2000 other objects pass; one more refuses as the native scan does");
        many.Add((Plc + "/blocks/Last", "<D/>", null));
        var capped = Scan(many);
        Check(capped.IsFull && Throws<InvalidOperationException>(() => capped.AddValues("x", "x", Array.Empty<string>())), "the scan holds at most its capacity");
        capped.MarkPartial();
        Check(Outcome(() => Describe(capped.Check(Plc + "/blocks/B7", true, "B7", null, null))).StartsWith("DependencyCoverageIncomplete:Deletion dependency scan exceeds", StringComparison.Ordinal),
              "a walk cut at capacity still refuses an item that reaches the limit within it");
        capped.Remove(Plc + "/blocks/B0");
        Check(capped.Check(Plc + "/blocks/B7", true, "B7", null, null) == null, "an item that does not reach the limit within a cut walk is left to the native scan");

        // Verified writes: a deleted block's row goes, a changed table is exported again before its next use.
        var written = Scan(withoutFailure);
        Check(written.Remove(Plc + "/blocks/Unused") && !written.Remove(Plc + "/blocks/Unused") && written.Count == withoutFailure.Count - 1, "a deleted block leaves the scan once; an unknown path is reported");
        Check(Describe(written.Check(Plc + "/blocks/Motor", true, "Motor", null, null)) == "4:" + Plc + "/blocks/Main", "the next item counts and searches without the deleted block");
        Check(written.MarkStale(Plc + "/tags/Other") && !written.MarkStale(Plc + "/tags/Missing"), "a changed table is marked; an unknown table is reported");
        int refreshes = 0;
        var afterDelete = written.Check(Plc + "/tags/Default", false, "Limit", "SW.Tags.PlcUserConstant", row =>
        {
            refreshes++;
            BatchDependencyScan<string>.Fill(row, null, XDocument.Parse(Table(("SW.Tags.PlcTag", "Unrelated"))), null);
        });
        Check(refreshes == 1 && Describe(afterDelete) == "5:", "a stale table is exported again once and searched as it is now");
        Check(written.Check(Plc + "/tags/Default", false, "Limit", "SW.Tags.PlcUserConstant", _ => refreshes++) != null && refreshes == 1, "a refreshed row is not exported again");
        written.MarkStale(Plc + "/types/UDT_Motor");
        Check(Outcome(() => Describe(written.Check(Plc + "/blocks/Motor", true, "Motor", null, row => BatchDependencyScan<string>.Fill(row, null, null, new BridgeException("DependencyCoverageIncomplete", "Cannot inspect it: now refused")))))
              == "DependencyCoverageIncomplete:Cannot inspect it: now refused", "a row whose new export fails refuses from then on");
        Check(Throws<ArgumentException>(() => BatchDependencyScan<string>.Fill(written.Rows.First(), new[] { "x" }, XDocument.Parse("<D/>"), null))
              && Throws<ArgumentException>(() => BatchDependencyScan<string>.Fill(written.Rows.First(), null, null, null)), "a row holds exactly one of values, table or failure");

        // The kinds that keep these structures across their writes; every other batch kind switches them off first.
        Check(ChangeBatchRules.SymbolIndexDuringWrites.All(kind => ChangeBatchRules.Kinds.Contains(kind)) && ChangeBatchRules.DependencyScanDuringWrites.All(kind => ChangeBatchRules.Kinds.Contains(kind)),
              "only batch kinds keep the scope names or the dependency scan during writes");
        foreach (string kind in ChangeBatchRules.Kinds)
        {
            bool symbols = kind == "tag_create" || kind == "constant_create" || kind == "constant_set", dependencies = kind == "block_delete" || kind == "tag_delete" || kind == "constant_delete";
            if (ChangeBatchRules.KeepsSymbolIndexDuringWrites(kind) != symbols || ChangeBatchRules.KeepsDependencyScanDuringWrites(kind) != dependencies)
                throw new InvalidOperationException("Write-phase rule differs for " + kind);
        }
        Check(!ChangeBatchRules.KeepsSymbolIndexDuringWrites("Tag_Create") && !ChangeBatchRules.KeepsDependencyScanDuringWrites(null),
              "the scope names stay for the creating kinds and constant_set, the dependency scan for the deleting kinds, matched exactly");
        return count;
    }

    private static string Table(params (string Kind, string Name)[] members) =>
        "<Document><SW.Tags.PlcTagTable><AttributeList><Name>T</Name></AttributeList>" +
        string.Concat(members.Select(member => "<" + member.Kind + "><AttributeList><Name>" + member.Name + "</Name></AttributeList></" + member.Kind + ">")) +
        "</SW.Tags.PlcTagTable></Document>";

    // The per-item walk of CheckDeleteDependencies over exports that are read anew for this one item.
    private static BatchDependencyScan<string>.Outcome NativeScan(List<(string Path, string Xml, Exception Failure)> objects, string owner, bool skip, string name, string declaration)
    {
        var outcome = new BatchDependencyScan<string>.Outcome();
        foreach (var (path, xml, failure) in objects)
        {
            if (skip && path == owner) continue;
            if (++outcome.Exported > 2000) throw new BridgeException("DependencyCoverageIncomplete", "Deletion dependency scan exceeds 2000 exported objects.");
            try
            {
                if (failure != null) throw failure;
                var document = XDocument.Parse(xml);
                if (path.Contains("/tags/") && declaration != null) document = DependencyRules.WithoutSelectedDeclaration(document, path, owner, declaration, name);
                if (DependencyRules.Mentions(document, name)) outcome.References.Add(path);
            }
            catch (BridgeException) { throw; }
            catch (Exception ex) { throw new BridgeException("DependencyCoverageIncomplete", "Cannot inspect " + path + ": " + ex.Message); }
        }
        return outcome;
    }

    private static string Describe(BatchDependencyScan<string>.Outcome outcome) => outcome == null ? "native" : outcome.Exported + ":" + string.Join(",", outcome.References);

    private static string Outcome(Func<string> run)
    {
        try { return run(); }
        catch (BridgeException refusal) { return refusal.Code + ":" + refusal.Message; }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }
}
