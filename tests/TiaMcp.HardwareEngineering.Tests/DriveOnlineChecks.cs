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

        // Writes: a live drive is changed only when its drive objects match the project's.
        DriveOnlineRules.RequireMatchingObjects(same);
        Check(true, "matching drive objects admit a write");
        Refuse(() => DriveOnlineRules.RequireMatchingObjects(differs), "TargetMismatch", "differing drive objects refuse every write", "Nothing was written");
        Refuse(() => DriveOnlineRules.RequireMatchingObjects(null), "TargetMismatch", "no comparison refuses every write");
        Refuse(() => DriveOnlineRules.RequireMatchingObjects(new JObject()), "TargetMismatch", "a comparison without matches refuses every write");

        // Acknowledgements are exactly true.
        DriveOnlineRules.RequireAcknowledged(Args("{\"acknowledgeLiveTarget\":true}"), "acknowledgeLiveTarget", "x");
        Check(true, "acknowledgeLiveTarget:true is accepted");
        foreach (string bad in new[] { "{}", "{\"acknowledgeLiveTarget\":false}", "{\"acknowledgeLiveTarget\":\"true\"}", "{\"acknowledgeLiveTarget\":1}", "{\"acknowledgeLiveTarget\":null}" })
            Refuse(() => DriveOnlineRules.RequireAcknowledged(Args(bad), "acknowledgeLiveTarget", "A live drive."), "AcknowledgementRequired", "acknowledgement " + bad + " is refused", "acknowledgeLiveTarget:true");

        // Write rows.
        JObject Row(object driveObject, string name, JToken expected = null, JToken value = null) => new JObject
        {
            ["driveObjectNumber"] = JToken.FromObject(driveObject),
            ["name"] = name,
            ["expected"] = expected ?? new JObject { ["kind"] = "scalar", ["type"] = "System.Single", ["text"] = "1500" },
            ["value"] = value ?? "1400"
        };
        JObject Rows(params JObject[] rows) => new JObject { ["parameters"] = new JArray(rows) };
        var written = DriveOnlineRules.WriteRows(Rows(Row(2, "p1121"), Row(2, "p1001[2]", value: 12.5), Row(3, "p1121", value: true)));
        Check(written.Count == 3 && written[1].Number == 1001 && written[1].Name == "p1001[2]" && written[2].DriveObject == 3 && written[0].Expected.Value<string>("text") == "1500",
            "write rows keep drive object, exact name, parameter number and the expected value object");
        Refuse(() => DriveOnlineRules.WriteRows(new JObject()), "InvalidRequest", "a write without rows is refused");
        Refuse(() => DriveOnlineRules.WriteRows(Rows()), "InvalidRequest", "an empty row list is refused");
        Refuse(() => DriveOnlineRules.WriteRows(Rows(Enumerable.Range(1, 33).Select(i => Row(2, "p" + (1000 + i))).ToArray())), "InvalidRequest", "more than 32 rows are refused");
        Check(DriveOnlineRules.WriteRows(Rows(Enumerable.Range(1, 32).Select(i => Row(2, "p" + (1000 + i))).ToArray())).Count == 32, "32 rows are accepted");
        Refuse(() => DriveOnlineRules.WriteRows(Rows(Row(2, "p1121"), Row(2, "p1121"))), "InvalidRequest", "a duplicate row is refused");
        foreach (string name in new[] { "r0021", "P1121", "p", "p1121 ", "p1121[]", "p1121[0", "1121", "p123456", "p1121.0", "" })
            Refuse(() => DriveOnlineRules.WriteRows(Rows(Row(2, name))), "InvalidRequest", "write name '" + name + "' is refused", "r-parameters cannot be written");
        Refuse(() => DriveOnlineRules.WriteRows(Rows(Row(-1, "p1121"))), "InvalidRequest", "a negative drive object number is refused");
        Refuse(() => DriveOnlineRules.WriteRows(Rows(Row("2", "p1121"))), "InvalidRequest", "a drive object number given as text is refused");
        var extraField = Row(2, "p1121"); extraField["note"] = "x";
        Refuse(() => DriveOnlineRules.WriteRows(Rows(extraField)), "InvalidRequest", "a row with an extra field is refused");
        foreach (var expected in new JToken[] { "1500", new JObject { ["kind"] = "reference", ["type"] = "x", ["text"] = "y" }, new JObject { ["kind"] = "scalar", ["text"] = "1500" },
            new JObject { ["kind"] = "scalar", ["type"] = "System.Single", ["text"] = 1500 }, new JObject { ["kind"] = "scalar", ["type"] = "System.Single", ["text"] = "1500", ["unit"] = "rpm" } })
            Refuse(() => DriveOnlineRules.WriteRows(Rows(Row(2, "p1121", expected))), "InvalidRequest", "expected " + expected.ToString(Newtonsoft.Json.Formatting.None) + " is refused");
        foreach (var value in new JToken[] { new JObject(), new JArray(), JValue.CreateNull() })
            Refuse(() => DriveOnlineRules.WriteRows(Rows(Row(2, "p1121", value: value))), "InvalidRequest", "value " + value.ToString(Newtonsoft.Json.Formatting.None) + " is refused");
        // Safety Integrated, commissioning, reset, save (RAM-to-ROM by the back door) and identification numbers are refused by the name's number.
        foreach (int blocked in new[] { 9, 10, 15, 105, 340, 922, 970, 971, 972, 976, 977, 1900, 1910, 1960, 3900, 8920, 9300, 9501, 10000, 10999 })
            Refuse(() => DriveOnlineRules.WriteRows(Rows(Row(2, "p" + blocked.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)))), "SafetyBoundary", "protected p" + blocked + " is refused before going online", "never written online");
        Refuse(() => DriveOnlineRules.WriteRows(Rows(Row(2, "p0971[0]"))), "SafetyBoundary", "an indexed save parameter is refused too");
        Refuse(() => DriveOnlineRules.WriteRows(Rows(Row(2, "p0105"))), "SafetyBoundary", "p0105 is refused and routed to drive_online_activation_set", "drive_online_activation_set");
        Check(!DriveOnlineRules.ProtectedRefusal("p0971", 971).Message.Contains("drive_online_activation_set"), "other protected parameters name no route");

        // Outcomes come from the readback alone.
        JObject Scalar(string text) => new JObject { ["kind"] = "scalar", ["type"] = "System.Single", ["text"] = text };
        Check(DriveOnlineRules.WriteOutcome("1400", "1500", Scalar("1400")) == "written", "a readback equal to the request is written");
        Check(DriveOnlineRules.WriteOutcome("1400", "1500", Scalar("1500")) == "notWritten", "a readback equal to the value before is not written");
        Check(DriveOnlineRules.WriteOutcome("1400", "1500", Scalar("1450")) == "outcomeUnknown", "any other readback is unknown");
        Check(DriveOnlineRules.WriteOutcome("1400", "1500", new JObject { ["kind"] = "unavailable" }) == "outcomeUnknown" && DriveOnlineRules.WriteOutcome("1400", "1500", null) == "outcomeUnknown",
            "an unreadable readback is unknown");

        // Online activation.
        var activation = DriveOnlineRules.ActivationRequest(Args("{\"driveObjectNumber\":3,\"state\":\"inactive\",\"expectedState\":\"active\"}"));
        Check(activation == (3, "inactive", "active"), "an activation names one drive object, its target state and its current state");
        foreach (string bad in new[] { "{\"state\":\"inactive\",\"expectedState\":\"active\"}", "{\"driveObjectNumber\":3,\"state\":\"Deactivate\",\"expectedState\":\"active\"}",
            "{\"driveObjectNumber\":3,\"state\":\"inactive\"}", "{\"driveObjectNumber\":3,\"state\":\"active\",\"expectedState\":\"active\"}", "{\"driveObjectNumber\":70000,\"state\":\"inactive\",\"expectedState\":\"active\"}" })
            Refuse(() => DriveOnlineRules.ActivationRequest(Args(bad)), "InvalidRequest", "activation " + bad + " is refused");

        // Download answers: only from acknowledgements; unknown questions and passwords are refused.
        Check(DriveOnlineRules.DownloadAnswer("AcceptDownloadOfUnencryptedSensitiveData", true, false, false, out _) == "check", "unencrypted sensitive data is confirmed only with its acknowledgement");
        Check(DriveOnlineRules.DownloadAnswer("AcceptDownloadOfUnencryptedSensitiveData", false, true, true, out string sensitiveRefusal) == null && sensitiveRefusal == "UnencryptedSensitiveDataNotAcknowledged",
            "unencrypted sensitive data without its acknowledgement is refused");
        Check(DriveOnlineRules.DownloadAnswer("StopModules", false, true, false, out _) == "StopAll" && DriveOnlineRules.DownloadAnswer("StopModules", true, false, true, out string stopRefusal) == null && stopRefusal == "StopNotAcknowledged",
            "a stop is answered only with acknowledgeStop");
        Check(DriveOnlineRules.DownloadAnswer("StartModules", false, false, true, out _) == "StartModule" && DriveOnlineRules.DownloadAnswer("StartModules", true, true, false, out _) == "NoAction",
            "start after download only with startAfterDownload");
        foreach (string type in new[] { "StartDriveDownloadCheckConfiguration", "ReplaceDownloadedData", "DataBlockReinitialization", "unknown", null })
            Check(DriveOnlineRules.DownloadAnswer(type, true, true, true, out string refusal) == null && refusal == "UnsupportedDownloadConfiguration", "download question " + (type ?? "null") + " has no reviewed answer, whatever is acknowledged");
        Check(DriveOnlineRules.DownloadAnswer("ModuleWriteAccessPassword", true, true, true, out string password) == null && password == "PasswordRequired", "a password question is refused");
        Check(DriveOnlineRules.DownloadRemedy("StopNotAcknowledged").Contains("acknowledgeStop:true") && DriveOnlineRules.DownloadRemedy("PasswordRequired").Contains("never supplied"), "refusals name their remedy");

        // Upload answers.
        Check(DriveOnlineRules.UploadAnswer("OverwriteOfflineConfiguration", true, false, out string none) == true && none == null, "overwriting the offline drive is confirmed with acknowledgeOverwriteOffline");
        Check(DriveOnlineRules.UploadAnswer("OverwriteOfflineConfiguration", false, true, out string overwrite) == false && overwrite == "OverwriteNotAcknowledged", "without it the overwrite is answered false and refused");
        Check(DriveOnlineRules.UploadAnswer("OverrideTelegramMismatch", true, false, out string telegram) == false && telegram == "TelegramMismatchNotAcknowledged", "a telegram mismatch needs its own acknowledgement");
        Check(DriveOnlineRules.UploadAnswer("OverrideTelegramMismatch", false, true, out _) == true, "a telegram mismatch is overridden only with acknowledgeTelegramMismatch");
        Check(DriveOnlineRules.UploadAnswer("Other", true, true, out string other) == null && other == "UnsupportedUploadConfiguration", "an unknown upload question has no answer");
        return count;
    }
}
