using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// Offline checks of the hardware preservation manifest's row paths (field failure of 1 December 2026): a project with PROFINET
// GSD devices whose submodules share one name under one parent, devices in the ungrouped devices folder, and a
// hardware_address_set that prepared, wrote, compiled and then failed with "Hardware preservation paths must be nonempty,
// control-free and unique." because same-named siblings gave two manifest rows one path.
internal static class HardwarePreservationPathChecks
{
    private const string Gsd = "/projects/P/ungrouped/GSD-Geraet_15";
    private const string Head = Gsd + "/items/Head";
    private const string Melt = "/projects/P/devices/Melter";
    private const string Valves = "/projects/P/groups/items/devices/Valves";

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        string Code(Action action) { try { action(); return null; } catch (BridgeException error) { return error.Code; } }

        string result = Uri.EscapeDataString("Result Data 32Byte"), zone = Uri.EscapeDataString("temperature heating zone 1");
        // Traversal pre-order of OpennessTraversal.DeviceItems: every item before its children.
        string[] canonical =
        {
            Head, Head + "/items/" + result, Head + "/items/" + result, Head + "/items/Display", Head + "/items/" + result,
            Melt + "/items/Rack", Melt + "/items/Rack/items/" + zone, Melt + "/items/Rack/items/" + zone + "/items/Sensor",
            Melt + "/items/Rack/items/" + zone, Melt + "/items/Rack/items/" + zone + "/items/Sensor",
            Valves + "/items/Valve", Valves + "/items/Valve",
        };
        var paths = HardwarePathRules.UniqueManifestPaths(canonical);
        Check(paths.Distinct(StringComparer.Ordinal).Count() == paths.Length, "Every manifest row path is unique although sibling names repeat");
        Check(paths[1] == Head + "/items/" + result + "[1]" && paths[2] == Head + "/items/" + result + "[2]" && paths[4] == Head + "/items/" + result + "[3]",
            "Same-named GSD submodules of one head get [n] in native order, also across a differently named sibling");
        Check(paths[0] == Head && paths[3] == Head + "/items/Display" && paths[5] == Melt + "/items/Rack", "Unique names in the ungrouped folder keep their canonical paths");
        Check(paths[7] == Melt + "/items/Rack/items/" + zone + "[1]/items/Sensor" && paths[9] == Melt + "/items/Rack/items/" + zone + "[2]/items/Sensor",
            "Same-named children of same-named parents follow their own parent's [n] path");
        Check(paths[10] == Valves + "/items/Valve[1]" && paths[11] == Valves + "/items/Valve[2]", "A device group named items does not confuse the parent of a top-level item");
        Check(HardwarePathRules.UniqueManifestPaths(canonical).SequenceEqual(paths), "An unchanged native order gives the same row paths before and after a write");
        Check(HardwarePathRules.UniqueManifestPaths(new[] { Head, Head + "/items/A", "/projects/P/devices/Other/items/Head", "/projects/P/devices/Other/items/Head/items/A" })
            .SequenceEqual(new[] { Head, Head + "/items/A", "/projects/P/devices/Other/items/Head", "/projects/P/devices/Other/items/Head/items/A" }),
            "Same names in different devices are not siblings and keep their paths");
        Check(HardwarePathRules.UniqueManifestPaths(Array.Empty<string>()).Length == 0, "No hardware, no paths");
        Check(HardwarePathRules.UniqueManifestPaths(new[] { Head + "/items/", Head + "/items//items/Child", Head + "/items/B" })
            .SequenceEqual(new[] { Head + "/items/", Head + "/items//items/Child", Head + "/items/B" }), "An item with an empty name is an ordinary row with its children");
        Check(HardwarePathRules.UniqueManifestPaths(new[] { Head + "/items/", Head + "/items//items/Child", Head + "/items/", Head + "/items//items/Child" })
            .SequenceEqual(new[] { Head + "/items/[1]", Head + "/items/[1]/items/Child", Head + "/items/[2]", Head + "/items/[2]/items/Child" }),
            "Two items with empty names get [1] and [2], and their children follow them");
        try { HardwarePathRules.UniqueManifestPaths(new[] { "/projects/P/devices/D" }); Check(false, "A device path without /items/ is refused"); }
        catch (ArgumentException) { Check(true, "A device path without /items/ is refused"); }

        // Manifest rows as CaptureHardwareEngineering writes them: the row path, and canonicalPath where it differs.
        JArray Manifest(string[] rowPaths, string[] canonicalPaths)
        {
            var rows = new JArray();
            for (int i = 0; i < rowPaths.Length; i++)
            {
                int parent = rowPaths[i].LastIndexOf("/items/", StringComparison.Ordinal);
                string container = rowPaths.Contains(rowPaths[i].Substring(0, parent)) ? rowPaths[i].Substring(0, parent) : null;
                var row = new JObject { ["path"] = rowPaths[i], ["name"] = Uri.UnescapeDataString(canonicalPaths[i].Substring(canonicalPaths[i].LastIndexOf('/') + 1)),
                    ["typeIdentifier"] = "GSD:X", ["positionNumber"] = i, ["containerPath"] = container, ["attributes"] = new JObject(), ["channels"] = new JArray(),
                    ["addresses"] = new JArray(new JObject { ["ioType"] = "Output", ["startAddress"] = 2000 + 64 * i, ["lengthBits"] = 256, ["owners"] = new JArray() }) };
                if (rowPaths[i] != canonicalPaths[i]) row["canonicalPath"] = canonicalPaths[i];
                rows.Add(row);
            }
            return rows;
        }
        var before = Manifest(paths, canonical);
        string display = Head + "/items/Display";
        var move = new JObject { ["hardwarePath"] = display, ["ioType"] = "Output", ["oldStartAddress"] = 2000 + 64 * 3, ["startAddress"] = 2060 };
        JArray Moved(JArray rows) { var copy = (JArray)rows.DeepClone(); copy[3]["addresses"][0]["startAddress"] = 2060; return copy; }

        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_address_set", move, before)) == null,
            "The field change prepares: a uniquely named display beside same-named GSD submodules");
        Check(Code(() => HardwareEngineeringRules.RequirePreserved("hardware_address_set", move, before, Moved(before))) == null,
            "Its after capture matches every same-named row by its [n] path and accepts the one address move");
        var rewritten = Moved(before); rewritten[2]["addresses"][0]["startAddress"] = 7;
        Check(Code(() => HardwareEngineeringRules.RequirePreserved("hardware_address_set", move, before, rewritten)) == "MutationVerificationFailed",
            "A collateral address change on one of the same-named submodules is still detected");
        var added = Moved(before); var extra = (JObject)added[1].DeepClone(); extra["path"] = Head + "/items/" + result + "[4]"; added.Add(extra);
        Check(Code(() => HardwareEngineeringRules.RequirePreserved("hardware_address_set", move, before, added)) == "MutationVerificationFailed",
            "A genuinely added same-named submodule is detected");
        var removed = Moved(before); removed.RemoveAt(4);
        Check(Code(() => HardwareEngineeringRules.RequirePreserved("hardware_address_set", move, before, removed)) == "MutationVerificationFailed",
            "A genuinely removed same-named submodule is detected");
        // An inserted same-named sibling renumbers the group natively: the after capture is computed from the new order.
        var shifted = canonical.Take(1).Concat(new[] { Head + "/items/" + result }).Concat(canonical.Skip(1)).ToArray();
        var shiftedRows = Manifest(HardwarePathRules.UniqueManifestPaths(shifted), shifted);
        Check(Code(() => HardwareEngineeringRules.RequirePreserved("hardware_address_set", move, before, shiftedRows)) == "MutationVerificationFailed",
            "A same-named sibling inserted before the others renumbers the group and fails closed");
        var plain = Moved(before); plain.Add(new JObject { ["path"] = Head + "/items/New", ["name"] = "New" });
        Check(Code(() => HardwareEngineeringRules.RequirePreserved("hardware_address_set", move, before, plain)) == "MutationVerificationFailed",
            "A genuinely added uniquely named item is detected");

        // Prepare-time refusals, before anything is written.
        var legacy = Manifest(canonical, canonical);
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_address_set", move, legacy)) == "HardwarePreservationUnavailable",
            "A manifest with duplicate row paths (the field failure) is refused at prepare, no longer after the write");
        try { HardwareEngineeringRules.RequirePreparable("hardware_address_set", move, legacy); }
        catch (BridgeException error) { Check(error.Message.Contains(Head + "/items/" + result + " occurs twice"), "The prepare refusal names the duplicated path"); }
        var control = (JArray)before.DeepClone(); control[0]["path"] = Head + "\n";
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_address_set", move, control)) == "HardwarePreservationUnavailable", "A control character in a row path is refused at prepare");
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_address_set", move, null)) == "HardwarePreservationUnavailable", "An absent manifest is refused at prepare");
        var ambiguous = new JObject { ["hardwarePath"] = Head + "/items/" + result, ["ioType"] = "Output", ["oldStartAddress"] = 2064, ["startAddress"] = 3000 };
        try { HardwareEngineeringRules.RequirePreparable("hardware_address_set", ambiguous, before); Check(false, "A canonical path of same-named siblings is refused"); }
        catch (BridgeException error)
        {
            Check(error.Code == "AmbiguousTarget" && error.Message.Contains(" names hardware") && error.Message.Contains("its 3 manifest rows") && new[] { 1, 2, 4 }.All(i => error.Message.Contains(paths[i])),
                "A canonical path of same-named siblings is refused at prepare with AmbiguousTarget naming the [n] candidates");
        }
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_address_set", new JObject { ["hardwarePath"] = Melt + "/items/Rack/items/" + zone + "/items/Sensor" }, before)) == "AmbiguousTarget",
            "A path below same-named siblings is refused at prepare");
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_port_connect", new JObject { ["hardwarePath"] = display, ["partnerHardwarePath"] = Valves + "/items/Valve" }, before)) == "AmbiguousTarget",
            "Every payload path is checked, not only hardwarePath");
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("safety_fparameter_set", new JObject { ["parameters"] = new JArray(new JObject { ["hardwarePath"] = Valves + "/items/Valve" }) }, before)) == "AmbiguousTarget",
            "Paths inside payload arrays are checked");
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_address_set", new JObject { ["hardwarePath"] = paths[1] }, before)) == null,
            "A [n] row path itself is no canonical path; the change route reports it as not found");
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_plug", new JObject { ["hardwarePath"] = Head, ["name"] = "Result Data 32Byte" }, before)) == "ObjectExists",
            "Plugging a module under a name its container already holds is refused at prepare");
        var logical = (JArray)before.DeepClone(); logical[3]["containerPath"] = null;
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_plug", new JObject { ["hardwarePath"] = Head, ["name"] = "Display" }, logical)) == "ObjectExists",
            "The plug guard also matches a child whose native container is not its tree parent");
        Check(Code(() => HardwareEngineeringRules.RequirePreparable("hardware_plug", new JObject { ["hardwarePath"] = Head, ["name"] = "Display 2" }, before)) == null,
            "Plugging a module under a new name prepares");
        return count;
    }
}
