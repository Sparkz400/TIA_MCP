using System.Collections;
using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// object_schema, object_service_probe and valid_types (#364): request bounds, child paths, paging and cursors, value redaction and
// rendering, the service allowlist, generic-constraint and subtype checks of ObjectSchemaRules, and a source guard that the worker
// operations never invoke, write, create, delete, export, compile or save.
public interface ISchemaService { }
public class SchemaBase : ISchemaService { }
public sealed class SchemaDerived : SchemaBase { }
public abstract class SchemaAbstract : SchemaBase { }
public class SchemaNoDefaultConstructor : ISchemaService { public SchemaNoDefaultConstructor(int value) { } }
public struct SchemaValue : ISchemaService { }
internal sealed class SchemaHidden : ISchemaService { }
public static class SchemaMethods
{
    public static T Get<T>() where T : class, ISchemaService => null;
    public static T Make<T>() where T : ISchemaService, new() => default;
    public static T Value<T>() where T : struct => default;
    public static T Any<T>() => default;
}
public enum SchemaMode { Off, On }

internal static class ObjectSchemaChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refuse(Action action, string code, string label)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code) { Check(true, label); return; }
            throw new InvalidOperationException("Expected " + code + ": " + label);
        }

        // Bounds and flags.
        Check(ObjectSchemaRules.RowLimit(null) == 500 && ObjectSchemaRules.RowLimit(1) == 1 && ObjectSchemaRules.RowLimit(2000) == 2000, "maxRows defaults to 500 and allows 1..2000");
        Refuse(() => ObjectSchemaRules.RowLimit(0), "InvalidRequest", "maxRows 0 is refused");
        Refuse(() => ObjectSchemaRules.RowLimit(2001), "InvalidRequest", "maxRows above 2000 is refused");
        Check(ObjectSchemaRules.Flag(new JObject(), "includeAttributes", true) && !ObjectSchemaRules.Flag(new JObject { ["x"] = false }, "x", true), "flags default when absent and are read when given");
        Refuse(() => ObjectSchemaRules.Flag(new JObject { ["x"] = "yes" }, "x", false), "InvalidRequest", "a non-boolean flag is refused");

        // Child paths.
        var steps = ObjectSchemaRules.ChildPath(JArray.Parse("""[{"composition":"DeviceItems","index":1},{"composition":"Parameters","name":"p0010"}]"""));
        Check(steps.Count == 2 && steps[0].Index == 1 && steps[0].Name == null && steps[1].Name == "p0010" && steps[1].Index == null, "childPath steps take a composition and an index or a name");
        Check(ObjectSchemaRules.ChildPath(null).Count == 0 && ObjectSchemaRules.ChildPath(JValue.CreateNull()).Count == 0, "no childPath selects the resolved object itself");
        Refuse(() => ObjectSchemaRules.ChildPath(JObject.Parse("""{"composition":"A","index":0}""")), "InvalidRequest", "childPath must be an array");
        Refuse(() => ObjectSchemaRules.ChildPath(JArray.Parse("""[{"composition":"A","index":0,"name":"x"}]""")), "InvalidRequest", "a step with index and name is refused");
        Refuse(() => ObjectSchemaRules.ChildPath(JArray.Parse("""[{"composition":"A"}]""")), "InvalidRequest", "a step without index or name is refused");
        Refuse(() => ObjectSchemaRules.ChildPath(JArray.Parse("""[{"index":0}]""")), "InvalidRequest", "a step without composition is refused");
        Refuse(() => ObjectSchemaRules.ChildPath(JArray.Parse("""[{"composition":"A","index":-1}]""")), "InvalidRequest", "a negative index is refused");
        Refuse(() => ObjectSchemaRules.ChildPath(JArray.Parse("""[{"composition":"A","index":0,"filter":"x"}]""")), "InvalidRequest", "unknown step properties are refused");
        Refuse(() => ObjectSchemaRules.ChildPath(new JArray(Enumerable.Range(0, 9).Select(_ => new JObject { ["composition"] = "A", ["index"] = 0 }))), "InvalidRequest", "more than eight steps are refused");

        // Values are opt-in per name.
        Check(ObjectSchemaRules.ValueNames(null, false).Count == 0, "no values without valuesFor");
        Check(ObjectSchemaRules.ValueNames(JArray.Parse("""["Name","Number"]"""), true).SequenceEqual(new[] { "Name", "Number" }), "valuesFor names are kept in order");
        Refuse(() => ObjectSchemaRules.ValueNames(null, true), "InvalidRequest", "includeValues without valuesFor is refused");
        Refuse(() => ObjectSchemaRules.ValueNames(JArray.Parse("""["Name"]"""), false), "InvalidRequest", "valuesFor without includeValues is refused");
        Refuse(() => ObjectSchemaRules.ValueNames(JArray.Parse("""["Name","Name"]"""), true), "InvalidRequest", "a repeated value name is refused");
        Refuse(() => ObjectSchemaRules.ValueNames(new JArray(Enumerable.Range(0, 65).Select(i => "A" + i)), true), "InvalidRequest", "more than 64 value names are refused");
        Refuse(() => ObjectSchemaRules.ValueNames(new JArray(), true), "InvalidRequest", "an empty valuesFor is refused");
        Check(new[] { "Password", "ProtectionPassword", "Credential", "PrivateKey", "SecretValue", "AccessToken" }.All(ObjectSchemaRules.IsSensitiveName)
            && !new[] { "Name", "Number", "Comment", "TypeIdentifier" }.Any(ObjectSchemaRules.IsSensitiveName), "the redaction rule of the TO and drive reads excludes secrets only");

        // Paging and cursors.
        string fingerprint = ObjectSchemaRules.Fingerprint(new[] { "/projects/P/plcs/PLC_1/blocks/Main", "attributes:Name|System.String" });
        Check(fingerprint.Length == 16 && fingerprint == ObjectSchemaRules.Fingerprint(new[] { "/projects/P/plcs/PLC_1/blocks/Main", "attributes:Name|System.String" })
            && fingerprint != ObjectSchemaRules.Fingerprint(new[] { "/projects/P/plcs/PLC_1/blocks/Other", "attributes:Name|System.String" }), "the fingerprint is stable and request-specific");
        var first = ObjectSchemaRules.Page(1234, 0, 500);
        Check(first.Count == 500 && first.Truncated && first.NextCursor(fingerprint) == "os1.500." + fingerprint, "a first page of 1234 rows is truncated with a cursor to row 500");
        int offset = ObjectSchemaRules.CursorOffset(first.NextCursor(fingerprint), fingerprint, 1234);
        var last = ObjectSchemaRules.Page(1234, ObjectSchemaRules.CursorOffset(ObjectSchemaRules.Page(1234, offset, 500).NextCursor(fingerprint), fingerprint, 1234), 500);
        Check(offset == 500 && last.Offset == 1000 && last.Count == 234 && !last.Truncated && last.NextCursor(fingerprint) == null, "cursors walk every row once and the last page has no cursor");
        var exact = ObjectSchemaRules.Page(500, 0, 500);
        Check(!exact.Truncated && exact.NextCursor(fingerprint) == null && ObjectSchemaRules.Page(0, 0, 500).Count == 0, "a page that holds every row is not truncated; an empty object has zero rows");
        Check(ObjectSchemaRules.CursorOffset(null, fingerprint, 10) == 0, "no cursor starts at row 0");
        Refuse(() => ObjectSchemaRules.CursorOffset("os1.5.ffffffffffffffff", fingerprint, 10), "InvalidCursor", "a cursor of another request or a changed schema is refused");
        Refuse(() => ObjectSchemaRules.CursorOffset("os1.50." + fingerprint, fingerprint, 10), "InvalidCursor", "a cursor past the rows is refused");
        Refuse(() => ObjectSchemaRules.CursorOffset("page2", fingerprint, 10), "InvalidCursor", "a foreign cursor is refused");

        // Value rendering: scalars are read, everything else is display-only and never touched.
        JObject Render(object value) => ObjectSchemaRules.RenderValue(value);
        Check((string)Render("FB1")["value"] == "FB1" && (int)Render(42)["value"] == 42 && (bool)Render(true)["value"] && (string)Render(SchemaMode.On)["value"] == "On"
            && Render(null)["value"].Type == JTokenType.Null && (string)Render(new Version(1, 2))["value"] == "1.2" && (string)Render(2.5)["valueStatus"] == "read",
            "strings, numbers, booleans, enums, null and versions are read");
        var longText = Render(new string('x', ObjectSchemaRules.MaxText + 10));
        Check(((string)longText["value"]).Length == ObjectSchemaRules.MaxText && (bool)longText["valueTruncated"] && (int)longText["valueLength"] == ObjectSchemaRules.MaxText + 10,
            "long strings are cut with explicit truncation");
        Check((string)Render(double.NaN)["value"] == "NaN", "non-finite numbers are text");
        Check((string)Render(new byte[] { 1, 2 })["valueStatus"] == "displayOnly" && (string)Render(new byte[] { 1 })["reason"] == "binary"
            && (string)Render(new List<int>())["reason"] == "collection" && (string)Render(new SchemaBase())["reason"] == "object" && Render(new SchemaBase())["value"] == null,
            "binary data, collections and objects are display-only without a value");

        // Service allowlist.
        var reported = new[] { "Siemens.Engineering.HW.Features.SoftwareContainer", "Siemens.Engineering.Online.OnlineProvider" };
        Check(ObjectSchemaRules.ServiceDecision("Siemens.Engineering.HW.Features.SoftwareContainer", reported) == "allowed", "a reported container service on the allowlist may be probed");
        Check(ObjectSchemaRules.ServiceDecision("Siemens.Engineering.Online.OnlineProvider", reported) == "notAllowlisted", "a reported online service is not on the allowlist");
        Check(ObjectSchemaRules.ServiceDecision("Siemens.Engineering.MC.Drives.DriveObjectContainer", reported) == "notReported", "a service the object does not report is never requested");
        Refuse(() => ObjectSchemaRules.ServiceDecision(" ", reported), "InvalidRequest", "a blank service type is refused");
        Check(!ObjectSchemaRules.ProbeableServices.Any(name => name.Contains("Online") || name.Contains("Export") || name.Contains("Access") || name.Contains("Protection")),
            "online, export, access and protection services are not allowlisted");

        // valid_types: constraints in the right direction (constraint.IsAssignableFrom(candidate)).
        var candidates = new[] { typeof(SchemaBase), typeof(SchemaDerived), typeof(SchemaAbstract), typeof(SchemaNoDefaultConstructor), typeof(SchemaValue), typeof(SchemaHidden),
            typeof(ISchemaService), typeof(string), typeof(int), typeof(int?), typeof(List<>) };
        string[] Satisfying(string method) => candidates.Where(c => ObjectSchemaRules.SatisfiesGenericConstraints(typeof(SchemaMethods).GetMethod(method).GetGenericArguments()[0], c))
            .Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Check(Satisfying("Get").SequenceEqual(new[] { "ISchemaService", "SchemaAbstract", "SchemaBase", "SchemaDerived", "SchemaNoDefaultConstructor" }),
            "class + interface constraint: public reference types implementing it, the interface itself included; not the struct, not unrelated types, not non-public ones");
        Check(Satisfying("Make").SequenceEqual(new[] { "SchemaBase", "SchemaDerived", "SchemaValue" }), "new(): only concrete types with a public parameterless constructor and structs");
        Check(Satisfying("Value").SequenceEqual(new[] { "Int32", "SchemaValue" }), "struct: non-nullable value types only");
        Check(Satisfying("Any").Length == candidates.Count(c => c.IsVisible && !c.ContainsGenericParameters), "an unconstrained parameter takes every public closed type");
        Check(!ObjectSchemaRules.SatisfiesGenericConstraints(typeof(SchemaBase), typeof(SchemaDerived)), "the reversed check of the Explorer is not made: a non-parameter is never a constraint");
        Check(ObjectSchemaRules.IsExportedSubtype(typeof(SchemaBase), typeof(SchemaDerived)) && !ObjectSchemaRules.IsExportedSubtype(typeof(SchemaBase), typeof(SchemaBase))
            && !ObjectSchemaRules.IsExportedSubtype(typeof(SchemaBase), typeof(SchemaAbstract)) && !ObjectSchemaRules.IsExportedSubtype(typeof(SchemaDerived), typeof(SchemaBase))
            && !ObjectSchemaRules.IsExportedSubtype(typeof(ISchemaService), typeof(SchemaHidden)), "exported subtypes are public, concrete and strictly below the creation type");
        var methods = ObjectSchemaRules.GenericMethods(new[] { typeof(SchemaMethods), typeof(SchemaMethods), typeof(SchemaHidden) }, "Get");
        Check(methods.Count == 1 && methods[0].Name == "Get", "generic methods are found once on public types");

        // Source guard: no invocation, write, creation, deletion, export, compile or save in the three operations.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "src", "TiaMcp.Openness.V21", "OpennessSession.ObjectSchema.cs"))) directory = directory.Parent;
        string source = File.ReadAllText(Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository root not found."), "src", "TiaMcp.Openness.V21", "OpennessSession.ObjectSchema.cs"));
        string code = string.Join("\n", source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        var forbidden = new[] { "SetAttribute", "SetValue(", "GetSetMethod().Invoke", ".Invoke(\"", "Export(", "Import(", ".Delete(", ".Create(", ".Save(", "Compile(", "Activator.", "GetGetMethod(false).Invoke", ".GetValue(" };
        Check(forbidden.All(token => !code.Contains(token, StringComparison.Ordinal)), "the schema source calls no setter, Invoke, Create, Delete, Export, Import, compile, save or property getter");
        Check(System.Text.RegularExpressions.Regex.Matches(code, @"\.Invoke\(").Count == 1 && code.Contains("GetServiceDefinition.MakeGenericMethod(type).Invoke(provider, null)", StringComparison.Ordinal),
            "the only reflective invocation is the one GetService<T>() of object_service_probe");
        Check(System.Text.RegularExpressions.Regex.Matches(code, @"\.GetComposition\(").Count == 2, "GetComposition is called only to walk a childPath step and to count a requested composition");
        Check(System.Text.RegularExpressions.Regex.Matches(code, @"\.GetAttribute\(").Count == 2, "GetAttribute is called only for a childPath element's Name and for valuesFor names");
        return count;
    }
}
