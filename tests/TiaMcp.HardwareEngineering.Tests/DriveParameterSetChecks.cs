using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// drive_parameter_set with items: one drive object per item in one change (DriveParameterSetRules). The kind takes its own
// items, never the shared software-scope batch; the per-row checks (expected value, protected numbers, scalar, limits) run
// natively per item and are covered by DriveObjectChecks and SafetyDriveGuardChecks.
internal static class DriveParameterSetChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refuse(Action action, string code, string label, string text = null)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code && (text == null || error.Message.Contains(text, StringComparison.Ordinal))) { Check(true, label); return; }
            throw new InvalidOperationException("Expected " + code + (text == null ? "" : " with '" + text + "'") + ": " + label);
        }
        static JObject Row(string name = "p1520[0]") => new JObject { ["name"] = name, ["expected"] = new JObject { ["kind"] = "scalar", ["type"] = "System.Single", ["text"] = "10" }, ["value"] = 20 };
        static JObject Drive(string path, string handle = "driveObjectNumber", long value = 2) => new JObject { ["hardwarePath"] = path, [handle] = value, ["parameters"] = new JArray(Row(), Row("p1521[0]")) };
        static JObject Batch(params JToken[] items) => new JObject { ["items"] = new JArray(items.Cast<object>().ToArray()) };

        // Single payloads stay one item without a label, so their refusals, preview and readback keep their shape.
        var single = Drive("/projects/P/devices/S210_1/items/Drive");
        var one = DriveParameterSetRules.Items(single);
        Check(!DriveParameterSetRules.IsBatch(single) && one.Count == 1 && one[0].Label == null && ReferenceEquals(one[0].Payload, single), "a single payload is one unlabelled item");
        var nullItems = Drive("/d"); nullItems["items"] = JValue.CreateNull();
        Check(!DriveParameterSetRules.IsBatch(nullItems) && DriveParameterSetRules.Items(nullItems).Count == 1, "items: null is no batch");
        Check(DriveParameterSetRules.RowLabel(one[0], "p1520[0]") == "p1520[0]", "a single row is labelled by its name");
        Refuse(() => DriveParameterSetRules.Items(null), "InvalidRequest", "a missing payload refused");

        // The field case: p1520/p1521 on five S210 drives in one change.
        var five = Batch(Enumerable.Range(1, 5).Select(i => (JToken)Drive("/projects/P/devices/S210_" + i + "/items/Drive")).ToArray());
        var items = DriveParameterSetRules.Items(five);
        Check(DriveParameterSetRules.IsBatch(five) && items.Count == 5 && items.Select(item => item.Index).SequenceEqual(Enumerable.Range(0, 5))
              && items.All(item => item.Label == "items[" + item.Index + "]") && items[3].Payload.Value<string>("hardwarePath") == "/projects/P/devices/S210_4/items/Drive",
              "five drive objects batch as five labelled items in order");
        Check(DriveParameterSetRules.RowLabel(items[2], "p1521[0]") == "items[2] p1521[0]", "a batch row is labelled by item and name");
        Check(DriveParameterSetRules.Items(Batch(Drive("/a", "driveObjectIndex", 0), Drive("/a", "driveObjectIndex", 1), Drive("/a", "driveObjectNumber", 0))).Count == 3,
              "objects of one drive by index, and an index and a number of the same value, are different keys");
        Check(DriveParameterSetRules.Items(Batch(Drive("/a"))).Count == 1, "a batch of one item is accepted");
        Check(DriveParameterSetRules.Items(Batch(Enumerable.Range(0, DriveParameterSetRules.MaxItems).Select(i => (JToken)Drive("/d" + i)).ToArray())).Count == DriveParameterSetRules.MaxItems,
              "a batch of " + DriveParameterSetRules.MaxItems + " items is accepted");

        // Shape refusals: only items beside items, 1..100 nonempty objects, no nesting, a hardwarePath and exactly one handle.
        var beside = Batch(Drive("/a")); beside["hardwarePath"] = "/a";
        Refuse(() => DriveParameterSetRules.Items(beside), "InvalidRequest", "a field beside items refused", "carries only items");
        var scoped = Batch(Drive("/a")); scoped["scopePath"] = "/projects/P/plc/CPU";
        Refuse(() => DriveParameterSetRules.Items(scoped), "InvalidRequest", "scopePath beside items refused: drive objects have no software scope", "carries only items");
        Refuse(() => DriveParameterSetRules.Items(Batch()), "InvalidRequest", "an empty batch refused", "1..100");
        Refuse(() => DriveParameterSetRules.Items(new JObject { ["items"] = new JObject() }), "InvalidRequest", "items that is not an array refused", "1..100");
        Refuse(() => DriveParameterSetRules.Items(Batch(Enumerable.Range(0, DriveParameterSetRules.MaxItems + 1).Select(i => (JToken)Drive("/d" + i)).ToArray())),
               "InvalidRequest", "more than " + DriveParameterSetRules.MaxItems + " items refused", "1..100");
        Refuse(() => DriveParameterSetRules.Items(Batch(Drive("/a"), new JObject())), "InvalidRequest", "an empty item refused, naming it", "items[1] must be a nonempty object");
        Refuse(() => DriveParameterSetRules.Items(Batch(Drive("/a"), "x")), "InvalidRequest", "a non-object item refused", "items[1]");
        var nested = Drive("/b"); nested["items"] = new JArray(Drive("/c"));
        Refuse(() => DriveParameterSetRules.Items(Batch(Drive("/a"), nested)), "InvalidRequest", "a nested batch refused", "items[1] cannot itself carry items");
        var noPath = Drive("/a"); noPath.Remove("hardwarePath");
        Refuse(() => DriveParameterSetRules.Items(Batch(noPath)), "InvalidRequest", "an item without hardwarePath refused", "items[0].hardwarePath");
        Refuse(() => DriveParameterSetRules.Items(Batch(Drive(" "))), "InvalidRequest", "a blank hardwarePath refused", "items[0].hardwarePath");
        var both = Drive("/a"); both["driveObjectIndex"] = 0;
        Refuse(() => DriveParameterSetRules.Items(Batch(Drive("/z"), both)), "InvalidRequest", "an item with both handles refused, naming it", "items[1]: Name exactly one");
        var noHandle = Drive("/a"); noHandle.Remove("driveObjectNumber");
        Refuse(() => DriveParameterSetRules.Items(Batch(noHandle)), "InvalidRequest", "an item without a handle refused", "items[0]: Name exactly one");
        Refuse(() => DriveParameterSetRules.Items(Batch(Drive("/a", "driveObjectIndex", -1))), "InvalidRequest", "a negative index refused", "items[0]: driveObjectIndex");

        // One drive object per item: by payload, and again by resolved identity (another spelling of the same path).
        Refuse(() => DriveParameterSetRules.Items(Batch(Drive("/a"), Drive("/b"), Drive("/a"))), "InvalidRequest", "two items naming one drive object refused", "items[0] and items[2] name the same drive object");
        Check(DriveParameterSetRules.ObjectKey(DriveObjectRules.Identity("/a", new int?[] { 1, 2 }, 1, "6SL", "V6", 100)) == "/a#DO2", "the resolved key is hardware path and driveId");
        DriveParameterSetRules.RequireDistinctObjects(new[] { (0, "/a#DO2"), (1, "/a#DO3"), (2, "/b#DO2") });
        Check(true, "distinct resolved drive objects pass");
        Refuse(() => DriveParameterSetRules.RequireDistinctObjects(new[] { (0, "/a#DO2"), (1, "/b#DO2"), (2, "/A#DO2") }), "InvalidRequest",
               "two items resolving to one drive object refused", "items[0] and items[2] resolve to the same drive object");

        // The shared batch never takes this kind: it handles its own items, so ChangePrepare routes it past ChangeBatchRules.
        Check(!ChangeBatchRules.Kinds.Contains(DriveParameterSetRules.Kind), "drive_parameter_set is not a shared-batch kind");
        foreach (string kind in new[] { "drive_telegram_set", "drive_motor_configure", "drive_parameter_copy" })
            Refuse(() => ChangeBatchRules.IsBatch(kind, Batch(Drive("/a"))), "InvalidRequest", kind + " still refuses items");
        return count;
    }
}
