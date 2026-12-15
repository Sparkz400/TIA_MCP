using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;
using EngineeringBridgeException = TiaMcp.Openness.V21.BridgeException;

namespace TiaMcp.Tests;

internal static class CrossReferenceMemberFilterTests
{
    private static string? Match(string pattern, params string[] candidates) => new CrossReferenceMemberFilter(pattern).Match(candidates);

    internal static Task ArrayElementsMatchByConstantIndexAndRange()
    {
        Check.Equal("exact", Match("Real[210]", "\"FormatManagement\".Real[210]"));
        Check.Equal("exact", Match("Real[210]", "Real[210]"));
        Check.Equal("exact", Match("real[210]", "\"FormatManagement\".Real[210].x")); // deeper access to the element, case-insensitive
        Check.Equal(null, Match("Real[210]", "\"FormatManagement\".Real[209]"));
        Check.Equal(null, Match("Real[210]", "\"FormatManagement\".RealValues[210]"));
        Check.Equal("exact", Match("Real[200..220]", "\"FormatManagement\".Real[205]"));
        Check.Equal(null, Match("Real[200..220]", "\"FormatManagement\".Real[221]"));
        Check.Equal("exact", Match("Matrix[1..2, 5]", "\"DB\".Matrix[2, 5]"));
        Check.Equal(null, Match("Matrix[1..2, 5]", "\"DB\".Matrix[2, 6]"));
        return Task.CompletedTask;
    }

    internal static Task ReferenceFilterFallsBackWhenTheMemberIsNotSeen()
    {
        // --enable-xref-reference-filter narrows only memberPath queries; a plain query lists every source, used or not.
        Check.Equal(true, CrossReferenceMemberFilter.ReferencedSourcesOnly(true, true)); // A memberPath query with the flag asks for referenced sources only
        Check.Equal(false, CrossReferenceMemberFilter.ReferencedSourcesOnly(true, false)); // A query without memberPath keeps AllObjects
        Check.Equal(false, CrossReferenceMemberFilter.ReferencedSourcesOnly(false, true)); // Without the flag every query keeps AllObjects
        // An unused member and a misspelled one both leave a filtered walk without a member source: only the full walk tells them apart.
        Check.Equal(true, CrossReferenceMemberFilter.RepeatWithAllObjects(true, 0, false)); // A filtered walk that saw no member source is repeated over every object
        Check.Equal(false, CrossReferenceMemberFilter.RepeatWithAllObjects(true, 3, false)); // A filtered walk that saw the member keeps its result
        Check.Equal(false, CrossReferenceMemberFilter.RepeatWithAllObjects(true, 0, true)); // A truncated walk is incomplete either way and is not repeated
        Check.Equal(false, CrossReferenceMemberFilter.RepeatWithAllObjects(false, 0, false)); // An unfiltered walk is never repeated
        return Task.CompletedTask;
    }

    internal static Task PossibleUsesAreReportedSeparately()
    {
        Check.Equal("indirect", Match("Real[210]", "\"FormatManagement\".Real[#i]"));
        Check.Equal("indirect", Match("Real[210]", "\"FormatManagement\".Real[\"Idx\".k + 1]"));
        Check.Equal("wholeArray", Match("Real[210]", "\"FormatManagement\".Real"));
        Check.Equal("container", Match("Station.Downholder.Enable", "\"DB3000\".Station"));
        Check.Equal("exact", Match("Station.Downholder", "#Station.Downholder.Enable"));
        Check.Equal("exact", Match("\"Station 3000\".Enable", "\"DB\".\"Station 3000\".Enable"));
        // The most specific kind wins across candidates; a slice ends the member path.
        Check.Equal("exact", Match("Real[210]", "\"FormatManagement\".Real[#i]", "\"FormatManagement\".Real[210]"));
        Check.Equal("exact", Match("Status", "\"DB\".Status.%X3"));
        Check.Equal(null, Match("Real[210]", "", "   "));
        return Task.CompletedTask;
    }

    // Walks a chain of native source names as AddMemberSources does and matches a location of the last source.
    private static string? MatchSource(string pattern, string referencedAsName, params string[] sourceNames)
    {
        string? text = null;
        foreach (var name in sourceNames) text = CrossReferenceMemberFilter.SourceText(text, name, out _);
        return new CrossReferenceMemberFilter(pattern).MatchLocation(text!, referencedAsName);
    }

    // Owned fixture shape: global DB "Alarms" with Bit : Array[0..63] of Bool, written element-wise from an SCL FC
    // ("Alarms".Bit[45] := ...). V21 names a member source with its full symbolic text ("Alarms".Bit, "Alarms".Bit[45]),
    // nests it below the DB source (the element below the array) and leaves the location's referenced-as text empty.
    internal static Task QualifiedNativeSourceNamesFindArrayElements()
    {
        foreach (var chain in new[]
        {
            new[] { "Alarms", "\"Alarms\".Bit", "\"Alarms\".Bit[45]" }, // element below the array source
            new[] { "Alarms", "\"Alarms\".Bit[45]" },                   // element directly below the DB source
            new[] { "\"Alarms\".Bit[45]" },                             // element as a top-level source
            new[] { "Alarms", "Bit", "Bit[45]" },                       // bare member names
        })
        {
            Check.Equal("exact", MatchSource("Bit[45]", "", chain));
            Check.Equal("exact", MatchSource("Bit[44..49]", "", chain));
            Check.Equal("exact", MatchSource("Bit", "", chain));
            Check.Equal(null, MatchSource("Bit[50..53]", "", chain));
            Check.Equal(null, MatchSource("Word", "", chain));
        }
        // A use of the array source itself (the array passed as a parameter) is a possible use of every element.
        Check.Equal("wholeArray", MatchSource("Bit[44..49]", "", "Alarms", "\"Alarms\".Bit"));
        Check.Equal("exact", MatchSource("Bit", "", "Alarms", "\"Alarms\".Bit"));
        // Nested structure members two levels deep, qualified or bare.
        Check.Equal("exact", MatchSource("IN.Sensors", "", "Line", "\"Line\".IN", "\"Line\".IN.Sensors", "\"Line\".IN.Sensors.Light"));
        Check.Equal("exact", MatchSource("IN.Sensors", "", "Line", "IN", "Sensors"));
        Check.Equal("container", MatchSource("IN.Sensors", "", "Line", "\"Line\".IN"));
        // A non-empty referenced-as text still decides over the source text.
        Check.Equal(null, MatchSource("Bit[45]", "\"Alarms\".Bit[46]", "Alarms", "\"Alarms\".Bit"));
        Check.Equal("exact", MatchSource("Bit[45]", "\"Alarms\".Bit[45]", "Alarms", "\"Alarms\".Bit"));
        return Task.CompletedTask;
    }

    // An empty result is complete only when the walk met a source of the member and read every text that may concern it.
    internal static Task EmptyResultsNeedTheMemberSeen()
    {
        var range = new CrossReferenceMemberFilter("Bit[44..49]");
        Check.Equal(true, range.Addresses("\"Alarms\".Bit"));          // the array source names the member, indices ignored
        Check.Equal(true, range.Addresses("\"Alarms\".Bit[3]"));
        Check.Equal(false, range.Addresses("\"Alarms\".Bits"));
        Check.Equal(false, range.Addresses("Alarms"));
        Check.Equal(false, range.Addresses(""));
        // The text the old walk built from a qualified source name never names the member: the field false negative.
        Check.Equal(false, range.Addresses("\"Alarms\".\"\"Alarms\".Bit[45]\""));
        var nested = new CrossReferenceMemberFilter("IN.Sensors");
        Check.Equal(true, nested.Addresses("\"Line\".IN.Sensors.Light"));
        Check.Equal(false, nested.Addresses("\"Line\".IN"));
        // An unparseable native name is kept as one quoted name and flagged; it may concern the member only if it carries a requested name.
        Check.Equal("\"Alarms\".\"Bit[45\"", CrossReferenceMemberFilter.SourceText("\"Alarms\"", "Bit[45", out bool parsed));
        Check.Equal(false, parsed);
        Check.Equal(true, range.MayConcern("Bit[45"));
        Check.Equal(false, range.MayConcern("Word]"));
        Check.Equal("\"Alarms\".Bit[45]", CrossReferenceMemberFilter.SourceText("Alarms", "\"Alarms\".Bit[45]", out parsed));
        Check.Equal(true, parsed);
        Check.Equal("Alarms.Bit[45]", CrossReferenceMemberFilter.SourceText("Alarms", "Bit[45]", out _));
        Check.Equal("\"Line\".IN.Sensors", CrossReferenceMemberFilter.SourceText("\"Line\".IN", "Sensors", out _));
        Check.Equal("\"Line\".IN.Sensors.Light", CrossReferenceMemberFilter.SourceText("\"Line\".IN", "Sensors.Light", out _)); // relative path
        return Task.CompletedTask;
    }

    // Native texts of the owned fixture (docs/verification/xref-whole-db-20261208.md, runs r1, r3 and r5): only the DB source and
    // the block and type references had an engineering object; every member source had none. The worker asks TIA for an object
    // only where the name is no member text, and for a source only at the top of the walk (bare member names, see above, are nested).
    internal static Task MemberTextNamesNoObject()
    {
        foreach (var name in new[] { "XrHw", "XrBits", "XrHwUse", "XrFb064", "XrUnit", "Motor 1" })
            Check.Equal(false, CrossReferenceMemberFilter.IsMemberText(name));
        // A bare dotted name is not member text by itself (an HMI tag member has an object); nested PLC sources are never asked.
        Check.Equal(false, CrossReferenceMemberFilter.IsMemberText("Head.A"));
        foreach (var name in new[] { "\"XrHw\".Head", "\"XrHw\".Head.A", "\"XrBits\".Bit[45]", "\"XrBits\".Bit[*]", " \"XrBig\".Inputs.Sensors[1].History[*]",
            "#Station.Downholder.Enable", "%DB1.DBX0.0", "%M10.0", "Bit[45]", "", "   ", null! })
            Check.Equal(true, CrossReferenceMemberFilter.IsMemberText(name));
        return Task.CompletedTask;
    }

    internal static Task InvalidMemberPathsAreRefused()
    {
        foreach (var pattern in new[] { "", "Real[", "Real[a]", "Real[5..1]", "Real[1..2..3]", "Real]", new string('a', 513) })
        {
            try { _ = new CrossReferenceMemberFilter(pattern); }
            catch (EngineeringBridgeException error) { Check.Equal("InvalidRequest", error.Code); continue; }
            throw new InvalidOperationException("Accepted invalid memberPath: " + pattern);
        }
        Check.Equal(null, CrossReferenceMemberFilter.Parse("\"open"));
        Check.Equal(3, CrossReferenceMemberFilter.Parse("\"A.B\".C[1].D")!.Length);
        Check.Equal("A.B", CrossReferenceMemberFilter.Parse("\"A.B\".C[1].D")![0].Name);
        return Task.CompletedTask;
    }

    internal static Task InterfaceMemberPathKeepsOnlyThePath()
    {
        static JObject Row(string name, params JObject[] members) => new() { ["name"] = name, ["members"] = new JArray(members) };
        var rows = new JArray(Row("Station", Row("Downholder", Row("Enable"), Row("Done")), Row("Clamp")), Row("Other"));
        var kept = InterfaceMemberPath.Filter(rows, InterfaceMemberPath.Parse("\"station\".downholder"));
        Check.Equal(1, kept.Count);
        Check.Equal(1, ((JArray)kept[0]!["members"]!).Count);
        Check.Equal("Downholder", (string?)kept[0]!["members"]![0]!["name"]);
        Check.Equal(2, ((JArray)kept[0]!["members"]![0]!["members"]!).Count);
        Check.Equal(4, InterfaceMemberPath.Count(kept));
        Check.Equal(2, ((JArray)rows[0]!["members"]!).Count);
        Check.Equal(0, InterfaceMemberPath.Filter(rows, InterfaceMemberPath.Parse("Station.Missing")).Count);
        Check.Equal("Axis/Position", string.Join("/", InterfaceMemberPath.Parse("Axis[3].Position")));
        foreach (string bad in new[] { "", "\"a", "a[1" })
            Check.Equal(true, Throws(() => InterfaceMemberPath.Parse(bad)));
        return Task.CompletedTask;

        static bool Throws(Action action) { try { action(); return false; } catch (EngineeringBridgeException) { return true; } }
    }
}
