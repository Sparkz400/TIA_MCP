using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// drive_safety_checksum_recalculate: payload contract, batching, duplicate drive objects, eligibility and emptyAcknowledged,
// the native-result verdicts, the parameter comparison guard and the fingerprint hash. Synthetic drive paths only.
internal static class DriveSafetyChecksumChecks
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
        const string path = "/projects/P/devices/S210/items/Drive_1";
        JObject Single(JObject extra = null)
        {
            var payload = new JObject { ["hardwarePath"] = path, ["driveObjectNumber"] = 2 };
            if (extra != null) foreach (var property in extra.Properties()) payload[property.Name] = property.Value;
            return payload;
        }

        // Single form and its fields.
        var rows = DriveSafetyChecksumRules.Parse(Single(), out bool empty);
        Check(rows.Count == 1 && !empty && rows[0].Label == path + "#DO2" && rows[0].Handle.Count == 2, "a single payload is one row with its handle");
        Check(DriveSafetyChecksumRules.Parse(Single(new JObject { ["emptyAcknowledged"] = true }), out empty).Count == 1 && empty, "emptyAcknowledged is optional and kept");
        Refuse(() => DriveSafetyChecksumRules.Parse(Single(new JObject { ["emptyAcknowledged"] = "yes" }), out _), "InvalidRequest", "a text emptyAcknowledged is refused");
        Refuse(() => DriveSafetyChecksumRules.Parse(Single(new JObject { ["driveObjectIndex"] = 0 }), out _), "InvalidRequest", "two handles are refused", "exactly one");
        Refuse(() => DriveSafetyChecksumRules.Parse(new JObject { ["hardwarePath"] = path }, out _), "InvalidRequest", "a missing handle is refused", "exactly one");
        Refuse(() => DriveSafetyChecksumRules.Parse(Single(new JObject { ["hardwarePath"] = " " }), out _), "InvalidRequest", "a blank hardwarePath is refused");
        Refuse(() => DriveSafetyChecksumRules.Parse(Single(new JObject { ["safetyAcknowledged"] = true }), out _), "InvalidRequest", "an unknown field is refused", "unknown fields");
        Refuse(() => DriveSafetyChecksumRules.Parse(Single(new JObject { ["parameters"] = new JArray("p9601") }), out _), "InvalidRequest", "no parameter list is accepted", "unknown fields");
        Refuse(() => DriveSafetyChecksumRules.Parse(null, out _), "InvalidRequest", "a missing payload is refused");

        // Batch form.
        JObject Item(string p, string handle, long value) => new JObject { ["hardwarePath"] = p, [handle] = value };
        var batch = DriveSafetyChecksumRules.Parse(new JObject { ["items"] = new JArray(Item(path, "driveObjectNumber", 2), Item("/projects/P/devices/G120C/items/Drive_1", "driveObjectIndex", 0)), ["emptyAcknowledged"] = false }, out empty);
        Check(batch.Count == 2 && batch[1].Index == 1 && batch[1].Label.EndsWith("#DO@0", StringComparison.Ordinal) && !empty, "items are rows in order with their own handles");
        Refuse(() => DriveSafetyChecksumRules.Parse(new JObject { ["items"] = new JArray(Item(path, "driveObjectNumber", 2), Item(path, "driveObjectNumber", 2)) }, out _), "InvalidRequest",
            "the same drive object twice is refused", "the same drive object");
        Refuse(() => DriveSafetyChecksumRules.Parse(new JObject { ["items"] = new JArray() }, out _), "InvalidRequest", "an empty items list is refused", "1..32");
        Refuse(() => DriveSafetyChecksumRules.Parse(new JObject { ["items"] = new JArray(Enumerable.Range(0, 33).Select(i => (JToken)Item(path, "driveObjectIndex", i))) }, out _), "InvalidRequest", "more than 32 items are refused", "1..32");
        Refuse(() => DriveSafetyChecksumRules.Parse(new JObject { ["items"] = new JArray(Item(path, "driveObjectNumber", 2)), ["hardwarePath"] = path }, out _), "InvalidRequest", "a handle beside items is refused", "Beside items");
        var nested = Item(path, "driveObjectNumber", 2); nested["emptyAcknowledged"] = true;
        Refuse(() => DriveSafetyChecksumRules.Parse(new JObject { ["items"] = new JArray(nested) }, out _), "InvalidRequest", "emptyAcknowledged inside an item is refused", "stays beside items");
        Refuse(() => DriveSafetyChecksumRules.Parse(new JObject { ["items"] = new JArray("x") }, out _), "InvalidRequest", "a non-object item is refused");

        // Eligibility: the service is probed, never assumed; a selection without eligible row needs emptyAcknowledged.
        Check(DriveSafetyChecksumRules.Ineligible(true, true, true, null) == null, "a third-generation drive object with SafetyCommissioning is eligible");
        Check(DriveSafetyChecksumRules.Ineligible(true, true, false, null).Contains("exposes no SafetyCommissioning"), "no SafetyCommissioning is the reason");
        Check(DriveSafetyChecksumRules.Ineligible(true, false, false, null).Contains("not a third-generation"), "a drive object without FunctionInUse (G120C, S120) is not third-generation");
        Check(DriveSafetyChecksumRules.Ineligible(false, false, false, null).Contains("DriveFunctionInterface"), "no DriveFunctionInterface is the reason");
        Check(DriveSafetyChecksumRules.Ineligible(true, true, false, "EngineeringException: refused").Contains("refused"), "a native refusal is the reason");
        Refuse(() => DriveSafetyChecksumRules.RequireEligible(new[] { ("G120C#DO@0", "no service") }, false), "UnsupportedCapability", "a selection without eligible drive object is unsupported", "no service");
        DriveSafetyChecksumRules.RequireEligible(new[] { ("G120C#DO@0", "no service") }, true);
        Check(true, "emptyAcknowledged admits a selection without eligible drive object");
        DriveSafetyChecksumRules.RequireEligible(new[] { ("G120C#DO@0", "no service"), ("S210#DO2", (string)null) }, false);
        Check(true, "a mixed selection prepares; the ineligible row is reported, not called");

        // Native results: success only for a native true.
        Check(DriveSafetyChecksumRules.Outcome(true, null) == "recalculated" && DriveSafetyChecksumRules.Outcome(false, null) == "returnedFalse"
            && DriveSafetyChecksumRules.Outcome(null, null) == "serviceMissing" && DriveSafetyChecksumRules.Outcome(null, "x") == "exception", "outcomes map native true, false, null service and exception");
        JObject Row(string target, bool eligible, string outcome, string error = null) => new JObject { ["target"] = target, ["eligible"] = eligible, ["outcome"] = outcome, ["error"] = error };
        DriveSafetyChecksumRules.RequireRecalculated(new JArray(Row("a", true, "recalculated"), Row("b", false, "ineligible")));
        Check(true, "recalculated and ineligible rows pass");
        Refuse(() => DriveSafetyChecksumRules.RequireRecalculated(new JArray(Row("a", true, "returnedFalse"))), "SafetyChecksumNotRecalculated", "a native false fails the change", "returned false");
        Refuse(() => DriveSafetyChecksumRules.RequireRecalculated(new JArray(Row("a", true, "serviceMissing"))), "SafetyChecksumNotRecalculated", "a missing service fails the change", "no longer exposes");
        Refuse(() => DriveSafetyChecksumRules.RequireRecalculated(new JArray(Row("a", true, "recalculated"), Row("b", true, "exception", "X: boom"), Row("c", true, "notAttempted"))), "SafetyChecksumNotRecalculated",
            "an exception fails the change and counts the rows after it", "1 more row");
        try { DriveSafetyChecksumRules.RequireRecalculated(new JArray(Row("a", true, "returnedFalse"))); }
        catch (BridgeException error) { Check(error.Message.Contains("change_restore") && error.Details?["recovery"] != null && error.Details["rows"] is JArray, "the failure carries the rows and the recovery guidance"); }
        string redacted = DriveSafetyChecksumRules.FailureText("EngineeringTargetInvocationException", @"Failed at C:\Users\someone\Documents\Project\x.ap21 and \\server\share\p");
        Check(!redacted.Contains("someone") && !redacted.Contains("server") && redacted.StartsWith("EngineeringTargetInvocationException: ", StringComparison.Ordinal) && redacted.Contains("<path>"), "exception text is redacted of paths");
        Check(DriveSafetyChecksumRules.FailureText("X", new string('a', 2000)).Length == 512, "exception text is bounded");

        // Parameter guard: only the checksum state may change.
        Check(DriveSafetyChecksumRules.ChecksumState("p9799") && DriveSafetyChecksumRules.ChecksumState("r9798[1]") && !DriveSafetyChecksumRules.ChecksumState("p9601")
            && !DriveSafetyChecksumRules.ChecksumState("p0922") && !DriveSafetyChecksumRules.ChecksumState("bogus"), "checksum parameters are recognised by number, any index");
        Check(DriveSafetyChecksumRules.ChecksumStateNames.Contains("p9799") && DriveSafetyChecksumRules.ChecksumStateNames.Contains("r9798")
            && DriveSafetyChecksumRules.ChecksumStateNames.All(DriveSafetyChecksumRules.ChecksumState), "the preview's checksum-state names are checksum parameters");
        var before = new Dictionary<string, JToken> { ["p9601"] = new JObject { ["text"] = "1" }, ["p9799"] = new JObject { ["text"] = "0" }, ["p1082"] = new JObject { ["text"] = "1500" } };
        var after = new Dictionary<string, JToken>(before) { ["p9799"] = new JObject { ["text"] = "123456" } };
        var only = DriveSafetyChecksumRules.Compare("S210#DO2", before, after, true);
        Check(only.Value<int>("checksumChangedCount") == 1 && only.Value<int>("unexpectedChangedCount") == 0, "a checksum change alone is the expected state");
        DriveSafetyChecksumRules.RequireOnlyChecksumChanges(new List<JObject> { only });
        Check(true, "the guard passes a checksum-only change");
        var other = new Dictionary<string, JToken>(after) { ["p1082"] = new JObject { ["text"] = "3000" } };
        var bad = DriveSafetyChecksumRules.Compare("S210#DO2", before, other, true);
        Check(bad.Value<int>("unexpectedChangedCount") == 1 && bad["unexpectedChanged"][0].Value<string>("name") == "p1082", "another changed parameter is unexpected");
        Refuse(() => DriveSafetyChecksumRules.RequireOnlyChecksumChanges(new List<JObject> { bad }), "MutationVerificationFailed", "an unexpected change fails the change", "p1082");
        var safety = new Dictionary<string, JToken>(after) { ["p9601"] = new JObject { ["text"] = "0" } };
        Refuse(() => DriveSafetyChecksumRules.RequireOnlyChecksumChanges(new List<JObject> { DriveSafetyChecksumRules.Compare("S210#DO2", before, safety, true) }), "MutationVerificationFailed",
            "a changed safety function parameter fails the change", "p9601");
        var added = new Dictionary<string, JToken>(before) { ["p9799"] = new JObject { ["text"] = "0" } }; added.Remove("p9799");
        Check(DriveSafetyChecksumRules.Compare("x", before, added, true).Value<int>("unexpectedChangedCount") == 1, "a checksum parameter that disappears is unexpected");
        Refuse(() => DriveSafetyChecksumRules.RequireOnlyChecksumChanges(new List<JObject> { DriveSafetyChecksumRules.Compare("S210#DO2", before, after, false) }), "MutationVerificationFailed",
            "an incomplete read fails the change", "could not be read completely");
        Check(DriveSafetyChecksumRules.Compare("x", before, before, true).Value<int>("checksumChangedCount") == 0, "no change is no change");

        // Fingerprint hash: order independent, value and completeness sensitive.
        var reversed = before.Reverse().ToDictionary(p => p.Key, p => p.Value);
        Check(DriveSafetyChecksumRules.ParameterHash(before, true) == DriveSafetyChecksumRules.ParameterHash(reversed, true), "the parameter hash ignores read order");
        Check(DriveSafetyChecksumRules.ParameterHash(before, true) != DriveSafetyChecksumRules.ParameterHash(after, true), "a changed value changes the hash (stale preview)");
        Check(DriveSafetyChecksumRules.ParameterHash(before, true) != DriveSafetyChecksumRules.ParameterHash(before, false), "an incomplete read changes the hash");

        // Framing: recalculation, never commissioning or acceptance.
        Check(DriveSafetyChecksumRules.Warnings[0].Contains("Recalculation only") && DriveSafetyChecksumRules.Warnings[0].Contains("does not configure, commission, accept or validate")
            && DriveSafetyChecksumRules.Warnings[1].Contains("compile=false"), "the preview warnings say recalculation only and compile=false");
        Check(DriveSafetyChecksumRules.FingerprintScope.Contains("SafetyCommissioning") && DriveSafetyChecksumRules.FingerprintScope.Contains("SHA-256"), "the fingerprint scope names the service and the parameter hash");
        return count;
    }
}
