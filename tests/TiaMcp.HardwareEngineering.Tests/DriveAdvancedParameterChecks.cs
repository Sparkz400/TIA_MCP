using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// The non-public AdvancedParameters fallback (#369): every decision that needs no Startdrive type, against fake compositions.
// The gate refuses before anything else, drive_observe needs the per-call flag too, a fake composition that is present, absent
// (null), of another type or throwing is classified exactly with one native call per drive object and one composition name, the
// memo is dropped on Clear, rows carry provenance, and Safety Integrated names are refused before any native access.
internal static class DriveAdvancedParameterChecks
{
    private sealed class FakeComposition
    {
        internal readonly Dictionary<string, JObject> Rows = new(StringComparer.Ordinal);
        internal readonly List<string> Finds = [];
        internal JObject Find(string name) { Finds.Add(name); return Rows.TryGetValue(name, out var row) ? (JObject)row.DeepClone() : null; }
    }

    private sealed class FakeDriveObject
    {
        internal readonly List<string> Requested = [];
        internal object Returned;
        internal Exception Throws;
        internal object GetComposition(string name)
        {
            Requested.Add(name);
            if (Throws != null) throw Throws;
            return Returned;
        }
    }

    private static JObject Row(string name, int number, string text) => new()
    {
        ["name"] = name, ["number"] = number, ["arrayIndex"] = name.Contains('[') ? 0 : -1, ["unit"] = "kW", ["access"] = "unknown",
        ["value"] = new JObject { ["kind"] = "scalar", ["type"] = "System.Single", ["text"] = text },
    };

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refuse(Action action, string code, string label, string text = null)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code && (text == null || error.Message.Contains(text))) { Check(true, label); return; }
            catch (BridgeException error) { throw new InvalidOperationException("Expected " + code + " but got " + error.Code + " (" + error.Message + "): " + label); }
            throw new InvalidOperationException("Expected " + code + ": " + label);
        }
        JObject Args(string json) => JObject.Parse(json);
        const string drive = "/projects/P/devices/D/items/D";

        // Default observation is unchanged: no field, a null field or allowNonPublicComposition false asks for nothing.
        Check(DriveAdvancedParameterRules.ObserveRequest(Args("{}"), false) == null && DriveAdvancedParameterRules.ObserveRequest(Args("{}"), true) == null,
            "an ordinary drive_observe asks for no advanced parameter, gate on or off");
        Check(DriveAdvancedParameterRules.ObserveRequest(Args("{\"advancedParameters\":null,\"allowNonPublicComposition\":null}"), false) == null
            && DriveAdvancedParameterRules.ObserveRequest(Args("{\"allowNonPublicComposition\":false}"), false) == null, "null fields and allowNonPublicComposition false ask for nothing");

        // Gate off: every request that mentions the fallback is refused first, whatever else it carries.
        foreach (string request in new[] { "{\"advancedParameters\":[\"p307[0]\"],\"allowNonPublicComposition\":true,\"hardwarePath\":\"" + drive + "\"}",
                     "{\"advancedParameters\":[\"p307[0]\"]}", "{\"allowNonPublicComposition\":true}", "{\"advancedParameters\":[\"p9601\"],\"allowNonPublicComposition\":true}", "{\"advancedParameters\":\"bad\"}" })
            Refuse(() => DriveAdvancedParameterRules.ObserveRequest(Args(request), false), "NonPublicCompositionDisabled", "gate off refuses " + request + " before any other check", "--enable-non-public-composition");
        Refuse(() => DriveAdvancedParameterRules.ProbeRequest(Args("{}"), false), "NonPublicCompositionDisabled", "gate off refuses the probe");
        Refuse(() => DriveAdvancedParameterRules.ProbeRequest(Args("{\"parameterNames\":[\"p972\"]}"), false), "NonPublicCompositionDisabled", "gate off refuses the probe with names");
        Refuse(() => DriveAdvancedParameterRules.RequireGate(false, "x"), "NonPublicCompositionDisabled", "RequireGate refuses without the Host option", "nothing was read");
        DriveAdvancedParameterRules.RequireGate(true, "x"); Check(true, "RequireGate admits with the Host option");

        // Gate on: both the names and the per-call flag, and one drive.
        Refuse(() => DriveAdvancedParameterRules.ObserveRequest(Args("{\"advancedParameters\":[\"p307[0]\"],\"hardwarePath\":\"" + drive + "\"}"), true), "InvalidRequest",
            "names without allowNonPublicComposition true are refused", "allowNonPublicComposition");
        Refuse(() => DriveAdvancedParameterRules.ObserveRequest(Args("{\"advancedParameters\":[\"p307[0]\"],\"allowNonPublicComposition\":false,\"hardwarePath\":\"" + drive + "\"}"), true), "InvalidRequest",
            "names with allowNonPublicComposition false are refused");
        Refuse(() => DriveAdvancedParameterRules.ObserveRequest(Args("{\"allowNonPublicComposition\":true,\"hardwarePath\":\"" + drive + "\"}"), true), "InvalidRequest", "the flag without names is refused");
        Refuse(() => DriveAdvancedParameterRules.ObserveRequest(Args("{\"allowNonPublicComposition\":\"true\"}"), true), "InvalidRequest", "a non-boolean flag is refused");
        Refuse(() => DriveAdvancedParameterRules.ObserveRequest(Args("{\"advancedParameters\":[\"p307[0]\"],\"allowNonPublicComposition\":true}"), true), "InvalidRequest",
            "the fallback needs one hardwarePath", "hardwarePath");
        var names = DriveAdvancedParameterRules.ObserveRequest(Args("{\"advancedParameters\":[\"p307[0]\",\"p972\",\"r2\"],\"allowNonPublicComposition\":true,\"hardwarePath\":\"" + drive + "\"}"), true);
        Check(names.SequenceEqual(new[] { "p307[0]", "p972", "r2" }), "gate, flag, drive and exact names admit the request in the caller's order");
        Check(DriveAdvancedParameterRules.ProbeRequest(Args("{}"), true).Count == 0 && DriveAdvancedParameterRules.ProbeRequest(Args("{\"parameterNames\":[\"p972\"]}"), true).Single() == "p972",
            "the probe takes optional names");

        // Names: exact, unique, bounded, never Safety Integrated.
        foreach (string bad in new[] { "[]", "[\"\"]", "[\"P307\"]", "[\"p307[0].1\"]", "[\"p307 \"]", "[\"x\"]", "[1]", "[null]", "\"p307\"", "[\"p307\",\"p307\"]" })
            Refuse(() => DriveAdvancedParameterRules.ObserveRequest(Args("{\"advancedParameters\":" + bad + ",\"allowNonPublicComposition\":true,\"hardwarePath\":\"" + drive + "\"}"), true), "InvalidRequest", "advancedParameters " + bad + " is refused");
        Refuse(() => DriveAdvancedParameterRules.Names(new JArray(Enumerable.Range(1, 65).Select(n => "p" + n)), "advancedParameters", true), "InvalidRequest", "65 names are refused");
        Check(DriveAdvancedParameterRules.Names(new JArray(Enumerable.Range(1, 64).Select(n => "p" + n)), "advancedParameters", true).Count == 64, "64 names are accepted");
        foreach (string safety in new[] { "p9300", "p9601", "r9776[2]", "p10999", "p10010[0]" })
            Refuse(() => DriveAdvancedParameterRules.ObserveRequest(Args("{\"advancedParameters\":[\"p307[0]\",\"" + safety + "\"],\"allowNonPublicComposition\":true,\"hardwarePath\":\"" + drive + "\"}"), true), "SafetyBoundary",
                "Safety Integrated " + safety + " is refused before any native access", "never reads safety parameters");
        Refuse(() => DriveAdvancedParameterRules.ProbeRequest(Args("{\"parameterNames\":[\"p9601\"]}"), true), "SafetyBoundary", "the probe never looks up a Safety Integrated name");
        Check(DriveAdvancedParameterRules.Names(new JArray("p9299", "p11000", "p972"), "n", true).Count == 3, "p9299, p11000 and p972 are outside the Safety Integrated range");

        // Classification against fakes: present, absent (null), another type, an exception; one composition name only.
        var fake = new FakeComposition();
        var present = new FakeDriveObject { Returned = fake };
        var available = DriveAdvancedParameterRules.Classify<FakeComposition>(present.GetComposition, "DriveParameterComposition");
        Check(available.Status == "available" && ReferenceEquals(available.Composition, fake) && present.Requested.SequenceEqual(new[] { "AdvancedParameters" }),
            "a present composition is available after exactly one GetComposition(\"AdvancedParameters\")");
        var nullObject = new FakeDriveObject();
        var absent = DriveAdvancedParameterRules.Classify<FakeComposition>(nullObject.GetComposition, "DriveParameterComposition");
        Check(absent.Status == "absent" && absent.Composition == null && absent.Reason.Contains("returned null") && absent.Reason.Contains("No other name was tried")
            && nullObject.Requested.SequenceEqual(new[] { "AdvancedParameters" }), "a null (absent or renamed) composition is absent with its reason and no retry under another name");
        var other = DriveAdvancedParameterRules.Classify<FakeComposition>(new FakeDriveObject { Returned = new JArray() }.GetComposition, "DriveParameterComposition");
        Check(other.Status == "error" && other.Composition == null && other.ReturnedType == typeof(JArray).FullName, "a composition of another type is an error and is not used");
        var throwing = new FakeDriveObject { Throws = new InvalidOperationException("boom") };
        var failed = DriveAdvancedParameterRules.Classify<FakeComposition>(throwing.GetComposition, "DriveParameterComposition");
        Check(failed.Status == "error" && failed.ExceptionType == "InvalidOperationException" && failed.Reason.Contains("boom") && throwing.Requested.Count == 1,
            "an exception is an error with its type and message, called once");
        var json = absent.ToJson();
        Check(json.Value<string>("provenance") == "nonPublicComposition" && json.Value<string>("composition") == "AdvancedParameters" && json.Value<string>("probe") == "absent",
            "every probe row carries provenance and the composition name");

        // The memo: one native call per drive object until Clear (session or project change, any mutation).
        var cache = new AdvancedCompositionCache<object, FakeComposition>();
        var first = new FakeDriveObject { Returned = fake }; var second = new FakeDriveObject();
        cache.Get(first, first.GetComposition, "T"); cache.Get(first, first.GetComposition, "T"); cache.Get(second, second.GetComposition, "T");
        Check(cache.NativeCalls == 2 && cache.Count == 2 && first.Requested.Count == 1 && cache.Get(second, second.GetComposition, "T").Status == "absent" && second.Requested.Count == 1,
            "the probe is memoized per drive object, absent results too");
        cache.LastProbe = new JObject { ["probe"] = "available" };
        cache.Clear();
        Check(cache.Count == 0 && cache.LastProbe == null, "Clear drops every memoized composition and the last probe");
        cache.Get(first, first.GetComposition, "T");
        Check(cache.NativeCalls == 3 && first.Requested.Count == 2, "after Clear the composition is fetched again");
        var twin = new FakeDriveObject { Returned = fake };
        cache.Get(twin, twin.GetComposition, "T");
        Check(twin.Requested.Count == 1, "the memo is keyed by object reference, not by equality");

        // Reads: exact names through Find, provenance on every row, missing and errors per name, protected numbers flagged.
        fake.Rows["p307[0]"] = Row("p307[0]", 307, "0.75");
        fake.Rows["p972"] = Row("p972", 972, "0");
        var read = DriveAdvancedParameterRules.ReadRows(new[] { "p307[0]", "p972", "p1234", "p5" }, name => name == "p5" ? throw new ArgumentException("bad index") : fake.Find(name));
        var rows = (JArray)read["parameters"];
        Check(rows.Count == 2 && rows.All(r => r.Value<string>("provenance") == "nonPublicComposition" && r.Value<string>("source") == "AdvancedParameters" && r.Value<bool>("offlineWriteCandidate") == false),
            "every advanced row carries provenance nonPublicComposition, source AdvancedParameters and is never a write candidate");
        Check(rows[0].Value<string>("name") == "p307[0]" && rows[0]["value"].Value<string>("text") == "0.75" && rows[0].Value<string>("requestedName") == "p307[0]" && rows[0].Value<bool>("protectedNumber") == false,
            "p307[0] is read with its exact name and value");
        Check(rows[1].Value<string>("name") == "p972" && rows[1].Value<bool>("protectedNumber"), "p972 is read and flagged as a protected number");
        Check(((JArray)read["missing"]).Single().Value<string>() == "p1234" && ((JArray)read["errors"]).Single().Value<string>("parameter") == "p5"
            && read["errors"][0].Value<string>("exceptionType") == "ArgumentException", "a name Find does not find is missing; a throwing Find is an error for that name only");
        Check(fake.Finds.SequenceEqual(new[] { "p307[0]", "p972", "p1234" }), "Find is called once per requested name, never for anything else");
        var block = DriveAdvancedParameterRules.ObservedBlock(available.ToJson(), read);
        Check(block.Value<string>("provenance") == "nonPublicComposition" && block.Value<string>("probe") == "available" && ((JArray)block["parameters"]).Count == 2
            && block.Value<string>("warning").Contains("may change or disappear"), "the drive_observe block names provenance, probe and the version warning");
        var absentBlock = DriveAdvancedParameterRules.ObservedBlock(absent.ToJson(), null);
        Check(absentBlock.Value<string>("probe") == "absent" && ((JArray)absentBlock["parameters"]).Count == 0, "an absent composition reports no rows");

        // The refusal when no drive object offers the composition: precise, per object.
        var unavailable = DriveAdvancedParameterRules.Unavailable(drive, new[] { ("DO@0", "absent", absent.Reason) });
        Check(unavailable.Code == "UnsupportedCapability" && unavailable.Message.Contains("DO@0: absent") && unavailable.Message.Contains("No other composition name is tried")
            && unavailable.Details["probes"][0].Value<string>("probe") == "absent", "no available composition is UnsupportedCapability naming each drive object's probe");

        // The tia_capabilities row: disabled, not probed, then the last probe.
        var off = DriveAdvancedParameterRules.CapabilityRow(false, new JObject { ["probe"] = "available" }, 21);
        Check(off.Value<string>("name") == "nonPublicComposition.advancedParameters" && off.Value<string>("probe") == "disabled" && off.Value<bool>("enabled") == false
            && off["lastProbe"].Type == JTokenType.Null && off.Value<string>("reason").Contains("--enable-non-public-composition"), "the capability row reports disabled without the Host option");
        Check(DriveAdvancedParameterRules.CapabilityRow(true, null, 21).Value<string>("probe") == "notProbed", "with the option and no probe yet it reports notProbed, never assumed from a version");
        var probed = DriveAdvancedParameterRules.CapabilityRow(true, new JObject { ["probe"] = "absent", ["startdriveAssemblyVersion"] = "21.0.0.0" }, 21);
        Check(probed.Value<string>("probe") == "absent" && probed.Value<string>("startdriveAssemblyVersion") == "21.0.0.0" && probed.Value<int>("tiaVersion") == 21, "after a probe the row reports its result and versions");
        Check(DriveAdvancedParameterRules.Overall(new[] { "available", "available" }) == "available" && DriveAdvancedParameterRules.Overall(new[] { "available", "absent" }) == "mixed"
            && DriveAdvancedParameterRules.Overall(new[] { "absent", "error" }) == "error" && DriveAdvancedParameterRules.Overall(new[] { "absent" }) == "absent"
            && DriveAdvancedParameterRules.Overall(Array.Empty<string>()) == "notProbed", "the overall probe summarizes per drive object results");

        // Writes stay where they were: the protected numbers of drive_parameter_set are unchanged, p972 among them.
        Check(DriveWriteRules.Protected(972) && DriveWriteRules.Protected(9601) && !DriveWriteRules.Protected(307), "drive_parameter_set's protected numbers still include p972 and Safety Integrated");

        // Source guard: the composition name lives in the rules only, GetComposition is called in one place, the fallback writes
        // nothing, and every worker entry point checks the gate before any native access.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "TiaMcp.slnx"))) directory = directory.Parent;
        string root = directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        string worker = Path.Combine(root, "src", "TiaMcp.Openness.V21");
        static string Code(string text) => string.Join("\n", text.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        var sources = Directory.GetFiles(worker, "*.cs").ToDictionary(Path.GetFileName, path => Code(File.ReadAllText(path)));
        Check(sources.Where(source => source.Value.Contains("\"AdvancedParameters\"", StringComparison.Ordinal)).Select(source => source.Key).SequenceEqual(new[] { "DriveAdvancedParameterRules.cs" }),
            "the composition name AdvancedParameters is spelled in DriveAdvancedParameterRules.cs only");
        string fallback = sources["OpennessSession.DriveAdvancedParameters.cs"];
        string calls = System.Text.RegularExpressions.Regex.Replace(fallback, "\"(?:[^\"\\\\]|\\\\.)*\"", "\"\"");
        Check(System.Text.RegularExpressions.Regex.Matches(calls, @"\.GetComposition\(").Count == 1, "the fallback calls GetComposition in one place");
        foreach (string forbidden in new[] { ".Value =", "SetAttribute", "SetValue(", ".Invoke(", "GetCompositionInfos", "foreach (var parameter in composition", "Reflection", "BindingFlags" })
            Check(!fallback.Contains(forbidden, StringComparison.Ordinal), "the fallback does not use " + forbidden + " (no write, no enumeration, no reflection)");
        string observe = sources["OpennessSession.Drives.cs"];
        int gate = observe.IndexOf("DriveAdvancedParameterRules.ObserveRequest(args, Program.NonPublicComposition)", StringComparison.Ordinal);
        Check(gate > 0 && gate < observe.IndexOf("DriveHosts(project", StringComparison.Ordinal), "drive_observe checks the gate and the request before it discovers any drive");
        int probeGate = fallback.IndexOf("DriveAdvancedParameterRules.ProbeRequest(args, Program.NonPublicComposition)", StringComparison.Ordinal);
        Check(probeGate > 0 && probeGate < fallback.IndexOf("SelectProject(args)", StringComparison.Ordinal), "the probe checks the gate before it selects the project");
        return count;
    }
}
