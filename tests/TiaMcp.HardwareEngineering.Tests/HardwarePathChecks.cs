using TiaMcp.Openness.V21;

// Offline checks of HardwarePathRules: same-named sibling device items (a PC station's IE CP and its WinCC RT Advanced
// application both named after the station) and the device paths hardware_inspect accepts.
internal static class HardwarePathChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }

        string station = Uri.EscapeDataString("C150.2_Runtime-HMI");
        var segments = HardwarePathRules.UniqueSiblingSegments(new[] { station, Uri.EscapeDataString("Rail_0"), station });
        Check(segments.SequenceEqual(new[] { station + "[1]", "Rail_0", station + "[2]" }), "Every same-named sibling gets a [n] suffix in native order; a unique name keeps its segment");
        Check(HardwarePathRules.UniqueSiblingSegments(new[] { "A", "B" }).SequenceEqual(new[] { "A", "B" }), "Unique siblings keep their canonical segments");
        Check(HardwarePathRules.UniqueSiblingSegments(Array.Empty<string>()).Length == 0, "No siblings, no segments");
        Check(Uri.EscapeDataString("Name[1]") == "Name%5B1%5D", "A literal [ in a name is escaped, so a [n] suffix cannot collide with a real name");
        var three = HardwarePathRules.UniqueSiblingSegments(new[] { "X", "X", "Y", "X", "Y" });
        Check(three.SequenceEqual(new[] { "X[1]", "X[2]", "Y[1]", "X[3]", "Y[2]" }) && three.Distinct().Count() == 5, "Two same-named groups are numbered independently and every segment is distinct");

        const string device = "/projects/P/devices/C150.2_Runtime-HMI";
        string[] items = { device + "/items/C150.2_Runtime-HMI", device + "/items/C150.2_Runtime-HMI", device + "/items/C150.2_Runtime-HMI/items/PROFINET%20interface_1",
            "/projects/P/devices/C150.2_Runtime-HMI_2/items/Rail" };
        Check(HardwarePathRules.SelectionMode(null, items) == "all" && HardwarePathRules.SelectionMode(" ", items) == "all", "No hardwarePath reads every item");
        Check(HardwarePathRules.SelectionMode(items[0], items) == "item", "An exact item path selects that item");
        Check(items.Count(path => HardwarePathRules.Selected("item", items[0], path)) == 2, "An exact item path selects both same-named siblings on it");
        Check(HardwarePathRules.SelectionMode(device, items) == "device", "A device path is accepted");
        Check(items.Count(path => HardwarePathRules.Selected("device", device, path)) == 3, "A device path selects every item below that device, nested ones included");
        Check(!HardwarePathRules.Selected("device", device, items[3]), "A device path does not select a device whose name only starts with it");
        Check(HardwarePathRules.SelectionMode("/projects/P/devices/Missing", items) == "none", "An unknown path selects nothing");
        Check(HardwarePathRules.SelectionMode(device + "/items/Missing", items) == "none", "An unknown item path is not read as a device path");
        Check(HardwarePathRules.SelectionMode(device + "/items/C150.2_Runtime-HMI[1]", items) == "none", "A device_inventory [n] row path is not a hardware_inspect path");
        Check(HardwarePathRules.NotFoundMessage.Contains("/devices/<device>/items/<item>") && HardwarePathRules.NotFoundMessage.Contains("canonicalPath"),
            "The refusal names both accepted path forms and the inventory's canonicalPath");
        return count;
    }
}
