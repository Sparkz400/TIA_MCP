using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// drive_online_targets and drive_online_read: the rules that need no drive. The caller names the drive's device, an online
// read names its parameters (never the whole list), and the project's drive objects are compared with the online ones.
internal static class DriveOnlineChecks
{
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

        // Target identity: the expected device name is required and compared exactly.
        DriveOnlineRules.RequireDeviceName("Drive_1", "Drive_1");
        Check(true, "the drive's own device name is accepted");
        Refuse(() => DriveOnlineRules.RequireDeviceName(null, "Drive_1"), "InvalidRequest", "a missing expectedDeviceName is refused");
        Refuse(() => DriveOnlineRules.RequireDeviceName("  ", "Drive_1"), "InvalidRequest", "a blank expectedDeviceName is refused");
        Refuse(() => DriveOnlineRules.RequireDeviceName("drive_1", "Drive_1"), "TargetMismatch", "the device name is compared case-sensitively", "Nothing went online");
        Refuse(() => DriveOnlineRules.RequireDeviceName("Drive_2", "Drive_1"), "TargetMismatch", "another device's name is refused before going online", "Nothing went online");
        Refuse(() => DriveOnlineRules.RequireDeviceName("Drive_1", null), "TargetMismatch", "an unreadable device name never matches");

        // Selection: names and/or numbers; never every parameter.
        var both = DriveOnlineRules.ParameterSelection(Args("{\"parameterNames\":[\"p1121\",\"r0021\"],\"parameterNumbers\":[1082,21]}"));
        Check(both.Names.SequenceEqual(new[] { "p1121", "r0021" }) && both.Numbers.SequenceEqual(new[] { 21, 1082 }) && both.DriveObjects == null,
            "names keep their order, numbers are sorted, no drive object filter means every online drive object");
        Check(DriveOnlineRules.ParameterSelection(Args("{\"parameterNumbers\":[0,65535]}")).Numbers.Count == 2, "parameter numbers 0 and 65535 are accepted");
        Refuse(() => DriveOnlineRules.ParameterSelection(Args("{}")), "InvalidRequest", "a read without names or numbers is refused", "never reads every parameter");
        Refuse(() => DriveOnlineRules.ParameterSelection(Args("{\"parameterNames\":[],\"parameterNumbers\":[]}")), "InvalidRequest", "empty name and number lists are refused");
        Refuse(() => DriveOnlineRules.ParameterSelection(Args("{\"parameterNames\":null,\"parameterNumbers\":null}")), "InvalidRequest", "null name and number lists are refused");
        foreach (string bad in new[] { "[\"\"]", "[\" p1121\"]", "[\"p1121 \"]", "[1121]", "[null]", "\"p1121\"", "[\"" + new string('p', 257) + "\"]" })
            Refuse(() => DriveOnlineRules.ParameterSelection(Args("{\"parameterNames\":" + bad + "}")), "InvalidRequest", "parameterNames " + (bad.Length > 20 ? "with a 257-character name" : bad) + " is refused");
        Refuse(() => DriveOnlineRules.ParameterSelection(Args("{\"parameterNames\":[\"p1121\",\"p1121\"]}")), "InvalidRequest", "a duplicate parameter name is refused");
        Refuse(() => DriveOnlineRules.ParameterSelection(Args("{\"parameterNumbers\":[21,21]}")), "InvalidRequest", "a duplicate parameter number is refused");
        foreach (string bad in new[] { "[-1]", "[65536]", "[1.5]", "[\"21\"]", "21" })
            Refuse(() => DriveOnlineRules.ParameterSelection(Args("{\"parameterNumbers\":" + bad + "}")), "InvalidRequest", "parameterNumbers " + bad + " is refused");
        var many = new JArray(Enumerable.Range(1, 65)); var manyNames = new JArray(Enumerable.Range(1, 65).Select(i => "p" + i));
        Refuse(() => DriveOnlineRules.ParameterSelection(new JObject { ["parameterNumbers"] = many }), "InvalidRequest", "more than 64 parameter numbers are refused");
        Refuse(() => DriveOnlineRules.ParameterSelection(new JObject { ["parameterNames"] = manyNames }), "InvalidRequest", "more than 64 parameter names are refused");
        Check(DriveOnlineRules.ParameterSelection(new JObject { ["parameterNumbers"] = new JArray(Enumerable.Range(1, 64)) }).Numbers.Count == 64, "64 parameter numbers are accepted");

        var filtered = DriveOnlineRules.ParameterSelection(Args("{\"parameterNumbers\":[21],\"driveObjectNumbers\":[3,2]}"));
        Check(filtered.DriveObjects.SequenceEqual(new[] { 2, 3 }), "driveObjectNumbers limits the online drive objects read");
        Refuse(() => DriveOnlineRules.ParameterSelection(Args("{\"parameterNumbers\":[21],\"driveObjectNumbers\":[]}")), "InvalidRequest", "an empty driveObjectNumbers list is refused");
        Refuse(() => DriveOnlineRules.ParameterSelection(Args("{\"parameterNumbers\":[21],\"driveObjectNumbers\":[2,2]}")), "InvalidRequest", "a duplicate drive object number is refused");
        Check(DriveOnlineRules.ParameterSelection(Args("{\"parameterNumbers\":[21],\"driveObjectNumbers\":null}")).DriveObjects == null, "a null driveObjectNumbers reads every online drive object");

        // The project's drive objects against the drive's.
        var same = DriveOnlineRules.CompareObjects(new int?[] { 1, 2, 3 }, new[] { 3, 1, 2 });
        Check(same.Value<bool>("matches") && same.Value<bool>("offlineNumbersReadable") && !same["offlineOnly"].Any() && !same["onlineOnly"].Any(), "the same drive object numbers in another order match");
        var differs = DriveOnlineRules.CompareObjects(new int?[] { 1, 2, 4 }, new[] { 1, 2, 3 });
        Check(!differs.Value<bool>("matches") && differs["offlineOnly"].Values<int>().SequenceEqual(new[] { 4 }) && differs["onlineOnly"].Values<int>().SequenceEqual(new[] { 3 }),
            "a drive object only in the project or only on the drive is reported and does not match");
        var extra = DriveOnlineRules.CompareObjects(new int?[] { 1, 2 }, new[] { 1, 2, 3 });
        Check(!extra.Value<bool>("matches") && extra.Value<int>("offlineCount") == 2 && extra.Value<int>("onlineCount") == 3, "an extra online drive object does not match");
        var unreadable = DriveOnlineRules.CompareObjects(new int?[] { null, null }, new[] { 7, 8 });
        Check(unreadable.Value<bool>("matches") && !unreadable.Value<bool>("offlineNumbersReadable") && unreadable.Value<string>("basis").StartsWith("Count only", StringComparison.Ordinal),
            "unreadable project numbers compare by count only and say so");
        Check(!DriveOnlineRules.CompareObjects(new int?[] { null }, new[] { 7, 8 }).Value<bool>("matches"), "a count difference never matches, readable or not");
        Check(DriveOnlineRules.CompareObjects(Array.Empty<int?>(), Array.Empty<int>()).Value<bool>("matches"), "no drive objects on either side match");
        return count;
    }
}
