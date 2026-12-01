using System.Reflection;
using TiaMcp.Openness.V21;

// hardware_service_probe: candidate types, getter admission, method listing, target selection and bounds of
// HardwareServiceProbeRules over test types that stand in for the Siemens service interface; and a source guard that the
// worker operation calls no mutating or exporting member.
public interface IProbeService { }
public interface IProbeDerivedService : IProbeService { }
public enum ProbeState { Offline, Online }
public sealed class ProbeChild { }
public class ProbeService : IProbeService
{
    public string Name => "service";
    public int Count { get; } = 3;
    public ProbeState State { get; } = ProbeState.Offline;
    public DateTime? Changed { get; }
    public Version Version { get; } = new Version(1, 2);
    public ProbeChild Child { get; } = new ProbeChild();
    public List<int> Items { get; } = [];
    public string PasswordHint { get; } = "hidden";
    public string AccessToken { get; } = "hidden";
    public static int Shared { get; } = 1;
    public int this[int index] => index;
    public int WriteOnly { set { } }
    public IntPtr Handle { get; }
    public void Configure(int level, string name) { }
    public T Find<T>(ref int position) => default!;
    public ProbeChild[] Children() => [];
}
public abstract class ProbeAbstractService : IProbeService { }
public class ProbeGenericService<T> : IProbeService { }
public struct ProbeValueService : IProbeService { }
internal class ProbeHiddenService : IProbeService { }
public class ProbeUnrelated { }

internal static class HardwareServiceProbeChecks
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
        var service = typeof(IProbeService);

        Check(HardwareServiceProbeRules.IncludeAssembly("Siemens.Engineering") && HardwareServiceProbeRules.IncludeAssembly("Siemens.Engineering.Base")
            && HardwareServiceProbeRules.IncludeAssembly("Siemens.Engineering.Startdrive"), "the public Siemens.Engineering assemblies are scanned");
        Check(!HardwareServiceProbeRules.IncludeAssembly("Siemens.Engineering.AddIn.Base") && !HardwareServiceProbeRules.IncludeAssembly("Siemens.EngineeringX")
            && !HardwareServiceProbeRules.IncludeAssembly("System.Core") && !HardwareServiceProbeRules.IncludeAssembly(null), "the Add-In API and other assemblies are not");

        Check(HardwareServiceProbeRules.IsCandidate(typeof(ProbeService), service) && HardwareServiceProbeRules.IsCandidate(typeof(ProbeAbstractService), service)
            && HardwareServiceProbeRules.IsCandidate(typeof(IProbeDerivedService), service) && HardwareServiceProbeRules.IsCandidate(service, service)
            && HardwareServiceProbeRules.IsCandidate(typeof(ProbeGenericService<int>), service),
            "classes, abstract classes, derived interfaces, the service interface itself and closed generics are asked for");
        Check(!HardwareServiceProbeRules.IsCandidate(typeof(ProbeGenericService<>), service) && !HardwareServiceProbeRules.IsCandidate(typeof(ProbeValueService), service)
            && !HardwareServiceProbeRules.IsCandidate(typeof(ProbeHiddenService), service) && !HardwareServiceProbeRules.IsCandidate(typeof(ProbeUnrelated), service)
            && !HardwareServiceProbeRules.IsCandidate(null, service), "open generic definitions, value types, non-public types and unrelated types are not");
        var candidates = HardwareServiceProbeRules.Candidates(new[] { typeof(ProbeUnrelated), typeof(ProbeService), typeof(ProbeGenericService<>), typeof(ProbeAbstractService),
            typeof(ProbeService), null, typeof(IProbeService), typeof(ProbeHiddenService) }, service, out int skipped);
        Check(candidates.Select(t => t.FullName).SequenceEqual(new[] { "IProbeService", "ProbeAbstractService", "ProbeService" }) && skipped == 1,
            "candidates are distinct, ordered by full name, and skipped generic definitions are counted");

        Check(new[] { typeof(int), typeof(string), typeof(bool), typeof(double), typeof(ProbeState), typeof(DateTime?), typeof(Version), typeof(Guid), typeof(decimal) }
            .All(HardwareServiceProbeRules.IsSimpleValueType), "primitives, strings, enums and value records are simple values");
        Check(!new[] { typeof(object), typeof(ProbeChild), typeof(List<int>), typeof(int[]), typeof(IntPtr), null }.Any(HardwareServiceProbeRules.IsSimpleValueType),
            "objects, collections, arrays and handles are not");

        string Decision(string name) => HardwareServiceProbeRules.PropertyDecision(typeof(ProbeService).GetProperty(name)
            ?? typeof(ProbeService).GetProperties().Single(p => p.GetIndexParameters().Length > 0 && name == "Item"));
        Check(new[] { "Name", "Count", "State", "Changed", "Version" }.All(name => Decision(name) == "read"), "getters of simple values are read");
        Check(Decision("Child") == "notSimple" && Decision("Items") == "notSimple" && Decision("Handle") == "notSimple", "getters returning objects or collections are never invoked");
        Check(Decision("PasswordHint") == "sensitive" && Decision("AccessToken") == "sensitive", "sensitive names are never read");
        Check(HardwareServiceProbeRules.PropertyDecision(typeof(ProbeService).GetProperty("Shared", BindingFlags.Public | BindingFlags.Static)) == "static"
            && Decision("Item") == "indexer" && Decision("WriteOnly") == "noPublicGetter" && HardwareServiceProbeRules.PropertyDecision(null) == "missing",
            "statics, indexers and write-only properties are skipped");
        var properties = HardwareServiceProbeRules.Properties(typeof(ProbeService), out bool propertiesTruncated);
        Check(!propertiesTruncated && properties.Select(p => p.Name).SequenceEqual(properties.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal))
            && properties.All(p => p.GetGetMethod()?.IsStatic != true), "instance properties are listed in name order");

        var methods = HardwareServiceProbeRules.MethodSignatures(typeof(ProbeService), out bool methodsTruncated);
        Check(!methodsTruncated && methods.SequenceEqual(new[] { "ProbeChild[] Children()", "System.Void Configure(System.Int32 level, System.String name)", "T Find<T>(System.Int32& position)" }),
            "method signatures are listed as metadata, without accessors or System.Object members");
        Check(HardwareServiceProbeRules.TypeName(typeof(List<Dictionary<string, int>>)) == "System.Collections.Generic.List<System.Collections.Generic.Dictionary<System.String, System.Int32>>"
            && HardwareServiceProbeRules.TypeName(null) == null, "constructed generic type names are readable");

        Check(HardwareServiceProbeRules.Truncate(new string('a', 600)).Length == HardwareServiceProbeRules.MaxText + 3 && HardwareServiceProbeRules.Truncate("short") == "short"
            && HardwareServiceProbeRules.Truncate(null) == null, "long texts are cut and marked");
        Check(HardwareServiceProbeRules.TargetLimit(null) == HardwareServiceProbeRules.DefaultTargets && HardwareServiceProbeRules.TargetLimit(64) == 64, "maxItems defaults to 8 and allows 64");
        Refuse(() => HardwareServiceProbeRules.TargetLimit(0), "InvalidRequest", "maxItems below 1 is refused");
        Refuse(() => HardwareServiceProbeRules.TargetLimit(65), "InvalidRequest", "maxItems above 64 is refused");

        const string device = "/projects/P/ungrouped/Station";
        const string rack = device + "/items/Rack", module = rack + "/items/TM ServoDrive_1", sub = module + "/items/TM ServoDrive_1", other = rack + "/items/TM ServoDrive_10";
        var items = new[] { rack, module, sub, other, other + "/items/Sub", "/projects/P/ungrouped/Other/items/Rack" };
        var plain = HardwareServiceProbeRules.Select(items, module, false, false, 8);
        Check(plain.Kind == "item" && plain.Items.SequenceEqual(new[] { 1 }) && plain.SubitemsAvailable == 0 && !plain.Truncated, "an exact item path probes that item alone");
        var withSubitems = HardwareServiceProbeRules.Select(items, module, false, true, 8);
        Check(withSubitems.Items.SequenceEqual(new[] { 1, 2 }) && withSubitems.SubitemsAvailable == 1, "includeSubitems adds the items below it, not a sibling whose name extends it");
        var station = HardwareServiceProbeRules.Select(items, device, true, true, 3);
        Check(station.Kind == "device" && station.Items.SequenceEqual(new[] { 0, 1 }) && station.SubitemsAvailable == 5 && station.Truncated,
            "a device path probes the device object, then its items up to maxItems targets, with explicit truncation");
        Check(HardwareServiceProbeRules.Select(items, device, true, false, 8).Items.Count == 0, "a device path without includeSubitems probes the device object only");
        Refuse(() => HardwareServiceProbeRules.Select(items.Append(module).ToArray(), module, false, false, 8), "AmbiguousTarget", "a repeated item path is ambiguous");
        Refuse(() => HardwareServiceProbeRules.Select(items, rack + "/items/Missing", false, false, 8), "HardwareNotFound", "an unknown path is refused");
        Refuse(() => HardwareServiceProbeRules.Select(items, " ", false, false, 8), "InvalidRequest", "a blank hardwarePath is refused");

        var summary = HardwareServiceProbeRules.Summary(10, 2, 7, 1, 2);
        Check((int)summary["returned"] == 2 && (int)summary["null"] == 7 && (bool)summary["complete"], "the summary counts every asked type");
        Check(!(bool)HardwareServiceProbeRules.Summary(10, 2, 6, 1, 2)["complete"], "a missing outcome marks the summary incomplete");

        // Source guard: the worker operation reaches no mutating, opening or exporting member.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "src", "TiaMcp.Openness.V21", "OpennessSession.HardwareServiceProbe.cs"))) directory = directory.Parent;
        string source = File.ReadAllText(Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository root not found."), "src", "TiaMcp.Openness.V21", "OpennessSession.HardwareServiceProbe.cs"));
        string code = string.Join("\n", source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        var forbidden = new[] { "SetAttribute", "SetValue(", "GetSetMethod", ".GetComposition(", ".Invoke(\"", "Export(", "Import(", ".Delete(", ".Create(", ".Save(", "Compile(", "GetMethod(\"Set", "Activator." };
        Check(forbidden.All(token => !code.Contains(token, StringComparison.Ordinal)), "the probe source calls no setter, Invoke, Create, Delete, GetComposition, Export, Import, compile or save");
        Check(System.Text.RegularExpressions.Regex.Matches(code, @"\.Invoke\(").Count == 2, "the only reflective invocations are GetService<T> and the admitted getters");
        Check(!System.Text.RegularExpressions.Regex.IsMatch(code, @"(?<!string)\.Equals\("), "returned services are told apart by reference, never through Siemens Equals()");
        return count;
    }
}
