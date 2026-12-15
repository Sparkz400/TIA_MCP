using System.Xml.Linq;
using TiaMcp.Openness.V21;
using EngineeringBridgeException = TiaMcp.Openness.V21.BridgeException;

namespace TiaMcp.Tests;

// The offline FlgNet structure check at prepare and the UId-insensitive content readback of block_import_xml (15 December 2026 field batch).
internal static class NetworkStructureTests
{
    private static readonly XNamespace Net = "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5";

    private static string Root()
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current != null; current = current.Parent)
            if (Directory.Exists(Path.Combine(current.FullName, "fixtures")) && Directory.Exists(Path.Combine(current.FullName, "tests"))) return current.FullName;
        throw new InvalidOperationException("Repository fixtures are missing.");
    }

    private static XDocument LadFixture() => EngineeringSources.ReadXml(File.ReadAllText(Path.Combine(Root(), "fixtures", "tag-usage", "native-owned-v21", "MwLadSet.xml")));

    private static EngineeringBridgeException Refusal(XDocument document)
    {
        try { EngineeringSources.RequireConnectedNetworks(document); }
        catch (EngineeringBridgeException error) { return error; }
        throw new InvalidOperationException("The structure check accepted a broken network.");
    }

    // No false refusal: every native export with a FlgNet in the repository (LAD, FBD, F-LAD, GRAPH) passes.
    internal static Task NativeExportsPassTheStructureCheck()
    {
        int documents = 0;
        foreach (string folder in new[] { "fixtures", "tests", "evidence" })
            foreach (string file in Directory.EnumerateFiles(Path.Combine(Root(), folder), "*.xml", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
                string text = File.ReadAllText(file);
                if (!text.Contains("FlgNet", StringComparison.Ordinal)) continue;
                XDocument document;
                try { document = EngineeringSources.ReadXml(text); }
                catch (System.Xml.XmlException) { continue; }
                try { EngineeringSources.RequireConnectedNetworks(document); }
                catch (EngineeringBridgeException error) { throw new InvalidOperationException(file + ": " + error.Code + " " + error.Message); }
                documents++;
            }
        if (documents < 100) throw new InvalidOperationException("Too few native FlgNet documents checked: " + documents);
        return Task.CompletedTask;
    }

    // The field shape: a new Access with its own UId nested inside another Access's array-index Component, wired by an IdentCon.
    internal static Task NestedAccessWireIsRefusedAtPrepare()
    {
        var document = LadFixture();
        var nested = document.Descendants(Net + "Component").First(c => (string?)c.Attribute("AccessModifier") == "Array").Element(Net + "Access")!;
        nested.SetAttributeValue("UId", "56");
        var identCon = document.Descendants(Net + "IdentCon").First();
        identCon.SetAttributeValue("UId", "56");
        var error = Refusal(document);
        Check.Equal("DanglingConnection", error.Code);
        Check.Equal("56", (string?)error.Details!["uid"]);
        Check.Equal("MwLadSet", (string?)error.Details["block"]);
        Check.Equal(true, error.Message.Contains("nested inside Access 22", StringComparison.Ordinal) && error.Message.Contains("network 3", StringComparison.Ordinal));
        // A connector to no element, and an IdentCon to an instruction, are refused the same way.
        document = LadFixture();
        document.Descendants(Net + "IdentCon").First().SetAttributeValue("UId", "99");
        Check.Equal("DanglingConnection", Refusal(document).Code);
        document = LadFixture();
        document.Descendants(Net + "IdentCon").First().SetAttributeValue("UId", "23");
        Check.Equal("DanglingConnection", Refusal(document).Code);
        // A UId defined twice in one network.
        document = LadFixture();
        document.Descendants(Net + "Part").First().SetAttributeValue("UId", "21");
        Check.Equal("DuplicateNetworkUid", Refusal(document).Code);
        return Task.CompletedTask;
    }

    // A correct import that adds a node reads back with TIA's own numbers; the readback compares the structure, not the numbers.
    internal static Task ContentReadbackIgnoresUidRenumbering()
    {
        static XElement Block(XDocument document) => document.Root!.Elements().First(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
        var exported = LadFixture();
        var supplied = new XDocument(exported);
        // The supplied document numbers its definitions differently (an added Access took 56; others kept gaps) and lists an Access after a Part.
        var network = supplied.Descendants(Net + "FlgNet").First();
        var map = new Dictionary<string, string> { ["21"] = "56", ["22"] = "40", ["23"] = "41", ["24"] = "77" };
        foreach (var attribute in network.Descendants().Attributes("UId").Where(a => map.ContainsKey(a.Value))) attribute.Value = map[attribute.Value];
        var parts = network.Element(Net + "Parts")!;
        var contact = parts.Elements(Net + "Part").First();
        contact.Remove();
        parts.AddFirst(contact);
        Check.Equal(null, EngineeringSources.ImportedBlockDifference(Block(supplied), Block(exported)));
        // A real wiring change still differs: the coil's operand now comes from the other Access.
        var rewired = new XDocument(supplied);
        foreach (var identCon in rewired.Descendants(Net + "IdentCon")) identCon.SetAttributeValue("UId", (string?)identCon.Attribute("UId") == "56" ? "40" : "56");
        Check.Equal(true, EngineeringSources.ImportedBlockDifference(Block(rewired), Block(exported)) != null);
        // So does an instruction order TIA would not export.
        var reordered = new XDocument(exported);
        var reorderedParts = reordered.Descendants(Net + "Parts").First();
        var coil = reorderedParts.Elements(Net + "Part").Last();
        coil.Remove();
        reorderedParts.Elements(Net + "Part").First().AddBeforeSelf(coil);
        Check.Equal(true, EngineeringSources.ImportedBlockDifference(Block(reordered), Block(exported)) != null);
        // The native preservation check of the structured edits stays exact.
        try { EngineeringSources.RequireNativePreservation(supplied, exported); throw new InvalidOperationException("The structured-edit readback ignored UIds."); }
        catch (EngineeringBridgeException error) { Check.Equal("NativePreservationMismatch", error.Code); }
        return Task.CompletedTask;
    }
}
