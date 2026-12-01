using System.Text;
using TiaMcp.Core;
using TiaMcp.Core.AutomationMl;

/// <summary>cax_export itemName/attributeQuery: CaxItemAttributes over the hand-written fixtures/cax/servo-station.aml.</summary>
internal static class CaxItemAttributesChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException(name); count++; Console.WriteLine("PASS CaxItemAttributes " + name); }
        void Reject(string code, Action action, string name)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code) { Check(true, name); return; }
            throw new InvalidOperationException("Expected " + code + ": " + name);
        }
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "cax", "servo-station.aml");
        string text = File.ReadAllText(path).Replace("LONGVALUE", new string('x', 2000), StringComparison.Ordinal);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        const string module = "Project/Station/Rail/TM ServoDrive_1";

        var exact = CaxItemAttributes.Extract(bytes, "tm servodrive_1", null);
        Check(exact.MatchKind == "exact" && exact.CaexVersion == "3.0" && exact.MatchedItems.SequenceEqual([module]),
            "an exact case-insensitive name wins over names that only contain it, and the same-named submodule is not a second item");
        Check(exact.Elements.Select(e => e.Path).SequenceEqual([module, module + "/Port", module + "/TM ServoDrive_1"]),
            "the matched module's subtree is reported once in document order: its interface and its submodule");
        Check(exact.Elements.All(e => e.MatchedItem == module) && exact.Elements[1].Kind == "ExternalInterface", "every element names the item it belongs to");
        var moduleRow = exact.Elements[0];
        Check(moduleRow.Id == "m1" && moduleRow.RefBaseSystemUnitPath == "Lib/Module", "element identity and system unit class are kept");
        Check(moduleRow.Attributes.Select(a => a.Path).SequenceEqual(["OrderNumber", "MotorData", "MotorData/p0305", "MotorData/p0318", "Vendor"]),
            "nested attributes flatten to Parent/Child paths in document order");
        var rated = moduleRow.Attributes[2];
        Check(rated.Value == "1.5" && rated.Unit == "A" && rated.DataType == "xs:double" && rated.RefSemantic!.SequenceEqual(["Drive.Motor.RatedCurrent"]),
            "value, unit, data type and RefSemantic are reported");
        Check(moduleRow.Attributes[3].DefaultValue == "0" && moduleRow.Attributes[3].Value == "1.4", "default and value are kept apart");
        Check(moduleRow.Attributes[4].Value is null && moduleRow.Attributes[4].ValueOpaque == true, "vendor XML inside a Value is opaque, never flattened");
        Check(exact.Elements[1].Attributes.Single().Path == "p0323" && exact.Elements[1].Attributes.Single().Value == "4.5", "external interface attributes are included");
        var longText = exact.Elements[2].Attributes.Single(a => a.Name == "LongText");
        Check(longText.Value!.Length == CaxItemAttributes.MaxValueCharacters && longText.ValueTruncated == true, "a long value is clipped and marked");
        Check(exact.Elements.SelectMany(e => e.Attributes).All(a => a.Value != "9.9"), "the class library is never searched");
        Check(exact.AttributesMatched == 8 && exact.AttributesReturned == 8 && !exact.AttributesTruncated, "every attribute of the subtree is counted and returned");

        var contains = CaxItemAttributes.Extract(bytes, "ServoDrive", null);
        Check(contains.MatchKind == "contains" && contains.MatchedItems.SequenceEqual([module, "Project/Station/Rail/TM ServoDrive_10"]),
            "without an exact name every containing name matches, nested same names still once");

        var query = CaxItemAttributes.Extract(bytes, null, "p0305");
        Check(query.MatchKind == "all" && query.MatchedItems.Count == 0 && query.AttributesMatched == 2
            && query.Elements.Select(e => e.Path).SequenceEqual([module, "Project/Station/Rail/TM ServoDrive_10"]) && query.Elements.All(e => e.MatchedItem is null),
            "attributeQuery alone searches every instance element and lists only elements with a match");
        Check(query.InstanceElementsScanned == 6, "a query-only search counts the instance elements it scanned");

        var motor = CaxItemAttributes.Extract(bytes, "TM ServoDrive_1", "motor");
        Check(motor.Elements.Count == 1 && motor.Elements[0].Attributes.Select(a => a.Path).SequenceEqual(["MotorData", "MotorData/p0305", "MotorData/p0318"]),
            "attributeQuery narrows the matched item's attributes; a match outside the item is not reported");
        var description = CaxItemAttributes.Extract(bytes, null, "feedback");
        Check(description.Elements.Single().Path == "Project/Station/Rail/DI 8x24VDC%2FHF" && description.Elements.Single().Attributes.Single().Description == "Motor feedback",
            "descriptions are searched, and a '/' in a name is escaped in the path");
        var unit = CaxItemAttributes.Extract(bytes, "TM ServoDrive_1", "Drive.Motor");
        Check(unit.AttributesMatched == 1 && unit.Elements.Single().Attributes.Single().Path == "MotorData/p0305", "RefSemantic paths are searched");

        var bounded = CaxItemAttributes.Extract(bytes, "TM ServoDrive_1", null, 2);
        Check(bounded.AttributesReturned == 2 && bounded.AttributesMatched == 8 && bounded.AttributesTruncated && bounded.MaxAttributes == 2,
            "maxAttributes bounds the rows and the truncation is explicit");

        var none = CaxItemAttributes.Extract(bytes, "Nope", null);
        Check(none.MatchKind == "none" && none.Elements.Count == 0 && none.AvailableNames!.Contains("TM ServoDrive_10") && !none.AvailableNames.Contains("ClassOnly")
            && none.InstanceElementsScanned == 6, "no match lists the instance element names to choose from, never class-library names");

        string legacy = text.Replace(" xmlns=\"http://www.dke.de/CAEX\" SchemaVersion=\"3.0\"", " SchemaVersion=\"2.15\"", StringComparison.Ordinal);
        var old = CaxItemAttributes.Extract(Encoding.UTF8.GetBytes(legacy), "TM ServoDrive_1", "p0305");
        Check(old.CaexVersion == "2.15" && old.AttributesMatched == 1, "unnamespaced CAEX 2.15 is read the same way");

        string file = Path.Combine(Path.GetTempPath(), "cax-item-attributes-" + Guid.NewGuid().ToString("N") + ".aml");
        try { File.WriteAllBytes(file, bytes); Check(CaxItemAttributes.ExtractFile(file, "TM ServoDrive_1", null).AttributesMatched == 8, "the file route reads the same document"); }
        finally { File.Delete(file); }

        Reject("AutomationMlInvalidXml", () => CaxItemAttributes.Extract(Encoding.UTF8.GetBytes("<!DOCTYPE CAEXFile [<!ENTITY x 'y'>]><CAEXFile>&x;</CAEXFile>"), "x", null), "a DTD is refused");
        Reject("AutomationMlInvalidXml", () => CaxItemAttributes.Extract(Encoding.UTF8.GetBytes("<CAEXFile><InstanceHierarchy>"), null, "x"), "malformed XML is refused");
        Reject("AutomationMlUnsupportedProfile", () => CaxItemAttributes.Extract(Encoding.UTF8.GetBytes("<Other/>"), "x", null), "a root other than CAEXFile is refused");
        Reject("AutomationMlCapacity", () => CaxItemAttributes.Extract(Array.Empty<byte>(), "x", null), "an empty input is refused");
        Reject("InvalidRequest", () => CaxItemAttributes.RequireTerms(null, null), "a search needs itemName or attributeQuery");
        Reject("InvalidRequest", () => CaxItemAttributes.RequireTerms(" ", null), "a blank itemName is refused");
        Reject("InvalidRequest", () => CaxItemAttributes.RequireTerms(null, new string('a', 257)), "an over-long attributeQuery is refused");
        Reject("InvalidRequest", () => CaxItemAttributes.RequireTerms("a\nb", null), "control characters are refused");
        Reject("InvalidRequest", () => CaxItemAttributes.AttributeLimit(0), "maxAttributes below 1 is refused");
        Reject("InvalidRequest", () => CaxItemAttributes.AttributeLimit(CaxItemAttributes.MaxAttributes + 1), "maxAttributes above the bound is refused");

        var report = SeededMutations.Run("CaxItemAttributes", 20261201, 1000,
            random => SeededMutations.Xml(bytes, random),
            input => { CaxItemAttributes.Extract(input, "TM ServoDrive_1", null); CaxItemAttributes.Extract(input, null, "p03"); },
            error => (error as BridgeException)?.Code, TimeSpan.FromSeconds(10));
        Console.WriteLine("PASS " + report.Summary("CaxItemAttributes robustness")); count++;
        return count;
    }
}
