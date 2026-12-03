using System.Xml.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Tests;

internal static class DependencyRulesTests
{
    internal static async Task DeletionPolicyAndEmptyGroupsFailClosed()
    {
        DependencyRules.RequirePolicy("rejectReferenced");
        foreach (string? policy in new[] { null, "", "cascade", "RejectReferenced", "ignore" })
            await Check.ThrowsAsync<ArgumentException>(() => { DependencyRules.RequirePolicy(policy!); return Task.CompletedTask; });
        DependencyRules.RequireEmpty(0, 0);
        foreach (var size in new[] { (1, 0), (0, 1), (2, 3), (-1, 0) })
            await Check.ThrowsAsync<InvalidOperationException>(() => { DependencyRules.RequireEmpty(size.Item1, size.Item2); return Task.CompletedTask; });
    }

    internal static Task NativeDependencyTokensAreConservative()
    {
        foreach (string xml in new[] {
            "<Document><Member Datatype='&quot;Pump&quot;' /></Document>",
            "<Document><Text><![CDATA[Pump.State := TRUE;]]></Text></Document>",
            "<Document><Comment>check pump before commissioning</Comment></Document>",
            "<Document><Unknown Reference='N.Pump' /></Document>" })
            Check.Equal(true, DependencyRules.Mentions(XDocument.Parse(xml), "Pump"));
        Check.Equal(false, DependencyRules.Mentions(XDocument.Parse("<Document><Text>PumpStation _Pump Pump2 ÄPump Pumpé</Text></Document>"), "Pump"));
        Check.Equal(true, DependencyRules.Mentions(XDocument.Parse("<Document><Text>\"A.B[2]\"</Text></Document>"), "A.B[2]"));
        Check.Equal(false, DependencyRules.Mentions(XDocument.Parse("<Document><Text>A-B2</Text></Document>"), "A.B[2]"));
        return Task.CompletedTask;
    }

    // A language-init FC with thousands of `strName := '...'` assignments exports to more than 4 Mi characters. The dependency
    // scan reads every export as ExportDependencyRow does (File.ReadAllText, EngineeringSources.ReadXml, DependencyRules.Values),
    // so such a block made every delete in its PLC fail with DependencyCoverageIncomplete. The reader keeps a 64 Mi bound.
    internal static async Task LargeExportsReachTheDependencyScan()
    {
        var builder = new System.Text.StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Document><Engineering version=\"V21\" />")
            .Append("<SW.Blocks.FC ID=\"0\"><AttributeList><Name>LanguageInit</Name><ProgrammingLanguage>SCL</ProgrammingLanguage></AttributeList>")
            .Append("<ObjectList><SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><StructuredText xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4\">\r\n");
        for (int line = 0; builder.Length <= 5 * 1024 * 1024; line++)
            builder.Append("<Access Scope=\"GlobalVariable\" UId=\"").Append(line * 4 + 21).Append("\"><Symbol><Component Name=\"HMI_Texts\" /><Token Text=\".\" />")
                .Append("<Component Name=\"strName_").Append(line).Append("\" /></Symbol></Access><Blank /><Token Text=\":=\" /><Blank />")
                .Append("<Access Scope=\"LiteralConstant\" UId=\"").Append(line * 4 + 22).Append("\"><Constant><ConstantValue>'Text ").Append(line)
                .Append("'</ConstantValue></Constant></Access><Token Text=\";\" /><NewLine />\r\n");
        builder.Append("<Access Scope=\"Call\" UId=\"20\"><CallInfo Name=\"Referenced_Block\" BlockType=\"FC\" /></Access>\r\n")
            .Append("</StructuredText></NetworkSource></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>");
        string path = Path.Combine(Path.GetTempPath(), "TiaMcp-dependency-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(path, builder.ToString(), new System.Text.UTF8Encoding(true));
            string text = File.ReadAllText(path);
            Check.Equal(true, text.Length > 4 * 1024 * 1024);
            var values = DependencyRules.Values(EngineeringSources.ReadXml(text));
            Check.Equal(true, DependencyRules.MentionsAny(values, "Referenced_Block"));
            Check.Equal(true, DependencyRules.MentionsAny(values, "strName_0"));
            Check.Equal(false, DependencyRules.MentionsAny(values, "Unreferenced_Block"));
        }
        finally { File.Delete(path); }
        // The bound stays: one character past it is refused, which the scan reports as DependencyCoverageIncomplete.
        string over = "<Document>" + new string(' ', (int)EngineeringSources.MaxXmlCharacters) + "</Document>";
        await Check.ThrowsAsync<System.Xml.XmlException>(() => Task.FromResult(EngineeringSources.ReadXml(over)));
    }

    internal static async Task SelectedDeclarationExclusionPreservesOtherOwners()
    {
        const string first = "/projects/P/devices/S/items/C/plc/C/units/A/tags/Table";
        const string second = "/projects/P/devices/S/items/C/plc/C/units/B/tags/Table";
        var xml = XDocument.Parse("""
            <Document><SW.Tags.PlcTagTable><ObjectList>
              <SW.Tags.PlcUserConstant><AttributeList><Name>Limit</Name><Value>12</Value></AttributeList></SW.Tags.PlcUserConstant>
              <SW.Tags.PlcTag><AttributeList><Name>Other</Name><DataTypeName>Int</DataTypeName></AttributeList></SW.Tags.PlcTag>
            </ObjectList></SW.Tags.PlcTagTable></Document>
            """, LoadOptions.PreserveWhitespace);
        string original = xml.ToString(SaveOptions.DisableFormatting);
        var own = DependencyRules.WithoutSelectedDeclaration(xml, first, first, "SW.Tags.PlcUserConstant", "Limit");
        Check.Equal(false, DependencyRules.Mentions(own, "Limit"));
        Check.Equal(true, DependencyRules.Mentions(own, "Other"));
        var other = DependencyRules.WithoutSelectedDeclaration(xml, second, first, "SW.Tags.PlcUserConstant", "Limit");
        Check.Equal(true, DependencyRules.Mentions(other, "Limit"));
        Check.Equal(original, xml.ToString(SaveOptions.DisableFormatting));
        Check.Equal(original, other.ToString(SaveOptions.DisableFormatting));
        await Check.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(DependencyRules.WithoutSelectedDeclaration(xml, first, first, "SW.Tags.PlcTag", "Limit")));
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(DependencyRules.WithoutSelectedDeclaration(xml, first, first, "SW.Blocks.FC", "Limit")));
        var referring = new XDocument(xml);
        referring.Descendants("DataTypeName").Single().Value = "Array[0..Limit] of Int";
        Check.Equal(true, DependencyRules.Mentions(DependencyRules.WithoutSelectedDeclaration(referring, first, first, "SW.Tags.PlcUserConstant", "Limit"), "Limit"));
    }
}
