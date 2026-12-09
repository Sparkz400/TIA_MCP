using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// drive_activation_set and drive_function_in_use_set: payload contract, batch preflight refusals, the pinned V21 state and
// function names, stale expected states, the cascade list and the readback verdicts. Synthetic drive paths only.
internal static class DriveActivationChecks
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
        const string activation = DriveActivationRules.ActivationKind, function = DriveActivationRules.FunctionKind;
        JObject Single(string state = "inactive", JObject extra = null)
        {
            var payload = new JObject { ["hardwarePath"] = "/projects/P/devices/Drive/items/Drive_1", ["driveObjectNumber"] = 2, ["state"] = state, ["acknowledgeCommissioningEffect"] = true };
            if (extra != null) foreach (var property in extra.Properties()) payload[property.Name] = property.Value;
            return payload;
        }
        JObject Item(string path, string handle, long value, string state, JObject extra = null)
        {
            var item = new JObject { ["hardwarePath"] = path, [handle] = value, ["state"] = state };
            if (extra != null) foreach (var property in extra.Properties()) item[property.Name] = property.Value;
            return item;
        }

        // The pinned V21 members: DriveObjectActivationState and FunctionKeys, nothing guessed.
        Check(DriveActivationRules.ActivationStates.Count == 3 && DriveActivationRules.ActivationStates["active"] == "Activate"
            && DriveActivationRules.ActivationStates["inactive"] == "Deactivate" && DriveActivationRules.ActivationStates["deactivatedAndNotPresent"] == "DeactivateAndNotPresent",
            "payload states map onto the three V21 DriveObjectActivationState members");
        Check(DriveActivationRules.StateOf("Activate") == "active" && DriveActivationRules.StateOf("DeactivateAndNotPresent") == "deactivatedAndNotPresent" && DriveActivationRules.StateOf("Unknown") == null,
            "a native state name reads back as its payload state; an undeclared one as null");
        Check(DriveActivationRules.Functions.SequenceEqual(new[] { "BasicPositioner", "TechnologyController" }), "functions are exactly the V21 FunctionKeys members");

        // Single form.
        var rows = DriveActivationRules.Parse(activation, Single());
        Check(rows.Count == 1 && rows[0].State == "inactive" && rows[0].ExpectedState == null && rows[0].Label == "/projects/P/devices/Drive/items/Drive_1#DO2"
            && !rows[0].Handle.ContainsKey("state"), "a single payload is one row with its handle");
        Check(DriveActivationRules.Parse(activation, Single("deactivatedAndNotPresent", new JObject { ["expectedState"] = "active" }))[0].ExpectedState == "active", "expectedState is optional and kept");
        Refuse(() => DriveActivationRules.Parse(activation, Single("off")), "InvalidRequest", "an unknown state is refused", "state must be one of");
        Refuse(() => DriveActivationRules.Parse(activation, Single("inactive", new JObject { ["expectedState"] = "stopped" })), "InvalidRequest", "an unknown expectedState is refused");
        Refuse(() => DriveActivationRules.Parse(function, Single("deactivatedAndNotPresent", new JObject { ["function"] = "BasicPositioner" })), "InvalidRequest",
            "a function cannot be deactivatedAndNotPresent", "active, inactive");
        var unacknowledged = Single(); unacknowledged.Remove("acknowledgeCommissioningEffect");
        Refuse(() => DriveActivationRules.Parse(activation, unacknowledged), "InvalidRequest", "a payload without acknowledgeCommissioningEffect is refused", "commissioning");
        Refuse(() => DriveActivationRules.Parse(activation, Single("inactive", new JObject { ["acknowledgeCommissioningEffect"] = false })), "InvalidRequest", "acknowledgeCommissioningEffect false is refused");
        Refuse(() => DriveActivationRules.Parse(activation, Single("inactive", new JObject { ["acknowledgeCommissioningEffect"] = "true" })), "InvalidRequest", "a text acknowledgement is refused");
        Refuse(() => DriveActivationRules.Parse(activation, Single("inactive", new JObject { ["function"] = "BasicPositioner" })), "InvalidRequest", "function is not a drive_activation_set field", "unknown fields");
        Refuse(() => DriveActivationRules.Parse(activation, Single("inactive", new JObject { ["driveObjectIndex"] = 0 })), "InvalidRequest", "two handles are refused", "exactly one");
        Refuse(() => DriveActivationRules.Parse(activation, Single("inactive", new JObject { ["hardwarePath"] = " " })), "InvalidRequest", "a blank hardwarePath is refused");
        Refuse(() => DriveActivationRules.Parse("drive_parameter_set", Single()), "InvalidRequest", "another kind is refused");

        // Function names: only FunctionKeys; Safety Integrated names are a safety boundary, anything else unsupported.
        Check(DriveActivationRules.Parse(function, Single("active", new JObject { ["function"] = "TechnologyController" }))[0].Function == "TechnologyController", "a FunctionKeys name is accepted");
        Check(DriveActivationRules.Parse(function, Single("active", new JObject { ["function"] = "BasicPositioner" }))[0].Label.EndsWith("#DO2 BasicPositioner", StringComparison.Ordinal),
            "a function row's label names the function");
        foreach (string name in new[] { "SafetyIntegrated", "SafeTorqueOff", "STO", "SI_Basic", "SetSIAxisType", "SLS", "ExtendedSafety", "SS1" })
            Refuse(() => DriveActivationRules.Parse(function, Single("active", new JObject { ["function"] = name })), "SafetyBoundary", "safety function " + name + " is refused as a safety boundary");
        foreach (string name in new[] { "Positioner", "basicPositioner", "ExtendedSetpointChannel", "DCC", "FreeFunctionBlocks" })
            Refuse(() => DriveActivationRules.Parse(function, Single("active", new JObject { ["function"] = name })), "UnsupportedCapability", "unsupported function " + name + " is refused", "BasicPositioner and TechnologyController");
        Refuse(() => DriveActivationRules.Parse(function, Single("active")), "InvalidRequest", "a function row without function is refused", "FunctionKeys");
        Check(!DriveActivationRules.IsSafetyName("BasicPositioner") && !DriveActivationRules.IsSafetyName("TechnologyController") && DriveActivationRules.IsSafetyName("SafetyIntegratedBasic"),
            "the supported functions are not mistaken for safety functions");

        // Batch form: all rows parsed and checked before anything is resolved.
        var batch = new JObject { ["acknowledgeCommissioningEffect"] = true, ["items"] = new JArray(
            Item("/d/A", "driveObjectNumber", 2, "inactive"), Item("/d/A", "driveObjectNumber", 3, "deactivatedAndNotPresent", new JObject { ["expectedState"] = "active" }),
            Item("/d/B", "driveObjectIndex", 0, "active")) };
        rows = DriveActivationRules.Parse(activation, batch);
        Check(rows.Count == 3 && rows.Select(r => r.Index).SequenceEqual(new[] { 0, 1, 2 }) && rows[2].Label == "/d/B#DO@0", "items become one row each, in order");
        var duplicate = (JObject)batch.DeepClone(); ((JArray)duplicate["items"]).Add(Item("/d/A", "driveObjectNumber", 2, "active"));
        Refuse(() => DriveActivationRules.Parse(activation, duplicate), "InvalidRequest", "two items naming one drive object are refused", "items[0] and items[3]");
        var badRow = (JObject)batch.DeepClone(); badRow["items"][2]["state"] = "maybe";
        Refuse(() => DriveActivationRules.Parse(activation, badRow), "InvalidRequest", "a bad last item refuses the whole batch before any write", "items[2].state");
        var ackInItem = (JObject)batch.DeepClone(); ackInItem["items"][0]["acknowledgeCommissioningEffect"] = true;
        Refuse(() => DriveActivationRules.Parse(activation, ackInItem), "InvalidRequest", "the acknowledgement stays beside items", "stays beside items");
        var mixed = (JObject)batch.DeepClone(); mixed["hardwarePath"] = "/d/A";
        Refuse(() => DriveActivationRules.Parse(activation, mixed), "InvalidRequest", "a single edit beside items is refused", "Beside items");
        Refuse(() => DriveActivationRules.Parse(activation, new JObject { ["acknowledgeCommissioningEffect"] = true, ["items"] = new JArray() }), "InvalidRequest", "empty items are refused", "1..32");
        Refuse(() => DriveActivationRules.Parse(activation, new JObject { ["acknowledgeCommissioningEffect"] = true,
            ["items"] = new JArray(Enumerable.Range(0, 33).Select(i => Item("/d/" + i, "driveObjectNumber", 1, "active"))) }), "InvalidRequest", "more than 32 items are refused", "1..32");
        Refuse(() => DriveActivationRules.Parse(activation, new JObject { ["acknowledgeCommissioningEffect"] = true, ["items"] = new JArray(1) }), "InvalidRequest", "a non-object item is refused", "items[0]");
        var functions = new JObject { ["acknowledgeCommissioningEffect"] = true, ["items"] = new JArray(
            Item("/d/A", "driveObjectNumber", 2, "active", new JObject { ["function"] = "BasicPositioner" }), Item("/d/A", "driveObjectNumber", 2, "inactive", new JObject { ["function"] = "TechnologyController" })) };
        Check(DriveActivationRules.Parse(function, functions).Count == 2, "two functions of one drive object are two rows");
        functions["items"][1]["function"] = "BasicPositioner";
        Refuse(() => DriveActivationRules.Parse(function, functions), "InvalidRequest", "one function of one drive object twice is refused", "same function");
        functions["items"][1]["function"] = "STO";
        Refuse(() => DriveActivationRules.Parse(function, functions), "SafetyBoundary", "a safety function in any item refuses the batch");

        // Per row: unchanged, write, stale expectation (ExpectedValueMismatch at prepare, PreviewStale at apply), unreadable state.
        var row = DriveActivationRules.Parse(activation, Single("inactive", new JObject { ["expectedState"] = "active" }))[0];
        Check(DriveActivationRules.Status(row, "active", false) == "write", "a differing current state is written");
        Refuse(() => DriveActivationRules.Status(row, "deactivatedAndNotPresent", false), "ExpectedValueMismatch", "a stale expectedState refuses at prepare", "not the expected active");
        Refuse(() => DriveActivationRules.Status(row, "deactivatedAndNotPresent", true), "PreviewStale", "a stale expectedState refuses at apply");
        Refuse(() => DriveActivationRules.Status(row, null, false), "UnsupportedCapability", "an unreadable state refuses", "could not be verified");
        var free = DriveActivationRules.Parse(activation, Single("inactive"))[0];
        Check(DriveActivationRules.Status(free, "inactive", false) == "unchanged", "a drive object already in the requested state is not written");
        Refuse(() => DriveActivationRules.RequireSomeWrite(new[] { "unchanged", "unchanged" }), "InvalidRequest", "a change that writes nothing is refused", "nothing would change");
        DriveActivationRules.RequireSomeWrite(new[] { "unchanged", "write" }); Check(true, "one written row is enough");

        // Cascade: the container's other drive objects whose state changed, never the targets.
        var before = new Dictionary<string, string> { ["/d/A#DO1"] = "active", ["/d/A#DO2"] = "active", ["/d/A#DO3"] = "active", ["/d/A#DO4"] = "inactive" };
        var after = new Dictionary<string, string> { ["/d/A#DO1"] = "active", ["/d/A#DO2"] = "inactive", ["/d/A#DO3"] = "inactive", ["/d/A#DO5"] = "active" };
        var cascade = DriveActivationRules.Cascade(before, after, new HashSet<string> { "/d/A#DO2" });
        Check(cascade.Count == 3 && (string)cascade[0]["driveObject"] == "/d/A#DO3" && (string)cascade[0]["change"] == "changed" && (string)cascade[0]["after"] == "inactive"
            && (string)cascade[1]["driveObject"] == "/d/A#DO4" && (string)cascade[1]["change"] == "removed" && (string)cascade[2]["change"] == "added",
            "the cascade lists every other drive object whose state changed, appeared or disappeared");
        Check(DriveActivationRules.Cascade(before, before, new HashSet<string>()).Count == 0, "an unchanged container has no cascade");
        var affected = DriveActivationRules.Affected(new[] { ("/d/A#DO2", "active", true), ("/d/A#DO1", "active", false), ("/d/A#DO3", (string)null, false) });
        Check(affected.Count == 3 && (string)affected[0]["driveObject"] == "/d/A#DO1" && (bool)affected[1]["target"] && affected[2]["state"].Type == JTokenType.Null,
            "the preview lists every drive object of the container, the targets marked and unreadable states null");

        // Readback: every row must read back its requested state.
        var two = DriveActivationRules.Parse(activation, batch).Take(2).ToList();
        var verified = DriveActivationRules.Verify(two, new[] { "active", "active" }, new[] { "inactive", "deactivatedAndNotPresent" });
        Check(verified.Count == 2 && (string)verified[1]["after"] == "deactivatedAndNotPresent", "matching readbacks pass");
        Refuse(() => DriveActivationRules.Verify(two, new[] { "active", "active" }, new[] { "inactive", "inactive" }), "MutationVerificationFailed", "a readback mismatch fails the change", "Restore the checkpoint");
        Refuse(() => DriveActivationRules.Verify(two, new[] { "active", "active" }, new string[] { "inactive", null }), "MutationVerificationFailed", "an unreadable readback fails the change", "unreadable");

        // Function state from its indicator parameter, and the Safety Integrated parameter guard on the side effects.
        Check(DriveActivationRules.FunctionIndicator("BasicPositioner") == "p2571" && DriveActivationRules.FunctionIndicator("TechnologyController") == "p2201"
            && DriveActivationRules.FunctionIndicator("SafeStop1") == null && DriveActivationRules.FunctionIndicator(null) == null,
            "the pinned indicator parameters are the basic positioner's p2571 and the technology controller's p2201");
        Check(DriveActivationRules.FunctionStateOf(true, 500f) == "active" && DriveActivationRules.FunctionStateOf(true, null) == "inactive" && DriveActivationRules.FunctionStateOf(false, null) == "inactive",
            "a function is active only when its indicator is listed with a value");
        var x = new Dictionary<string, JToken> { ["p9501"] = 0, ["p1120"] = 10, ["r9300[0]"] = 1, ["p93"] = 1 };
        var y = new Dictionary<string, JToken> { ["p9501"] = 1, ["p1120"] = 12, ["r9300[0]"] = 1, ["p93"] = 2, ["p10002"] = 5 };
        Check(DriveActivationRules.SafetyChanges(x, y).SequenceEqual(new[] { "p10002", "p9501" }), "changed Safety Integrated parameters (p9300..p10999) are found; others are not");
        Check(DriveActivationRules.Warnings(activation).Any(w => w.Contains("does not verify machine safety")) && DriveActivationRules.Warnings(function).Any(w => w.Contains("motion admission")),
            "the previews state the commissioning effect and the safety and motion boundaries");
        return count;
    }
}
