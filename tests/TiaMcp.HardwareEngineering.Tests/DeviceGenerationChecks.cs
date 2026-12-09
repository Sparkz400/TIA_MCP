using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// device_generation_change (#368): payload, identifier grammar and firmware order, the generation profile contract (shipped
// document, malformed documents, accepted/refused/unknown cells, unprofiledAcknowledged), predicted losses and acceptLoss, the
// readback comparison by loss class, the transfer plan of the recreate route, the configured-hardware preservation policy, and a
// source guard against non-public routes (AdvancedParameters, sleeps, dummy items, UI automation).
internal static class DeviceGenerationChecks
{
    private const string Device = "/projects/Fixture/devices/Drive";
    private const string G120c10 = "OrderNumber:6SL3210-1KE11-8UF2/4.7.10", G120c14 = "OrderNumber:6SL3210-1KE11-8UF2/4.7.14";
    private const string S120 = "OrderNumber:6SL3040-1MA01-0Axx/V5.2.3/S120", S220 = "OrderNumber:6SL5140-3MA00-0Axx/V6.6/S220";

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        void Refuse(Action action, string code, string label, string text = null)
        {
            try { action(); }
            catch (BridgeException error) when (error.Code == code && (text == null || error.Message.Contains(text, StringComparison.Ordinal))) { Check(true, label); return; }
            catch (BridgeException error) { throw new InvalidOperationException("Expected " + code + " (" + label + "), observed " + error.Code + ": " + error.Message); }
            throw new InvalidOperationException("Expected " + code + ": " + label);
        }
        void Malformed(string document, string label)
        {
            try { DeviceGenerationRules.ParseProfiles(document); }
            catch (FormatException) { Check(true, label); return; }
            throw new InvalidOperationException("Expected a contract refusal: " + label);
        }
        JObject Payload(string target = G120c14, string route = null, bool unprofiled = false, params string[] loss)
        {
            var payload = new JObject { ["hardwarePath"] = Device, ["targetTypeIdentifier"] = target };
            if (route != null) payload["route"] = route;
            if (unprofiled) payload["unprofiledAcknowledged"] = true;
            if (loss.Length != 0) payload["acceptLoss"] = new JArray(loss);
            return payload;
        }

        // Payload.
        var request = DeviceGenerationRules.Parse(Payload(G120c14, "inPlace", true, "parameters"));
        Check(request.DevicePath == Device && request.TargetTypeIdentifier == G120c14 && request.Route == "inPlace" && request.UnprofiledAcknowledged && request.AcceptLoss.SequenceEqual(new[] { "parameters" }),
            "a payload parses device path, target, route, acknowledgement and acceptLoss");
        Check(DeviceGenerationRules.Parse(Payload()).AcceptLoss.Length == 0 && DeviceGenerationRules.Parse(Payload()).Route == null, "acceptLoss and route are optional");
        var extra = Payload(); extra["preserve"] = new JObject();
        Refuse(() => DeviceGenerationRules.Parse(extra), "InvalidRequest", "an unknown field is refused", "preserve");
        Refuse(() => DeviceGenerationRules.Parse(Payload(route: "swap")), "InvalidRequest", "an unknown route is refused");
        Refuse(() => DeviceGenerationRules.Parse(new JObject { ["hardwarePath"] = Device + "/items/Head", ["targetTypeIdentifier"] = G120c14 }), "InvalidRequest", "a device item path is refused", "device path");
        Refuse(() => DeviceGenerationRules.Parse(Payload("OrderNumber:6SL3210-1KE11-8UF2")), "InvalidRequest", "a target without firmware is refused");
        Refuse(() => DeviceGenerationRules.Parse(Payload("System:Rack")), "InvalidRequest", "a System: identifier is refused");
        Refuse(() => DeviceGenerationRules.Parse(Payload(loss: "dccCharts")), "InvalidRequest", "an unknown loss class is refused", "dccCharts");
        Refuse(() => DeviceGenerationRules.Parse(Payload(loss: new[] { "ports", "ports" })), "InvalidRequest", "a loss class listed twice is refused");
        var flag = Payload(); flag["unprofiledAcknowledged"] = "yes";
        Refuse(() => DeviceGenerationRules.Parse(flag), "InvalidRequest", "unprofiledAcknowledged must be a boolean");

        // Identifier grammar and firmware order.
        var parts = DeviceGenerationRules.Parts(S120);
        Check(parts.Value<string>("orderNumber") == "6SL3040-1MA01-0Axx" && parts.Value<string>("firmware") == "V5.2.3" && parts.Value<string>("version") == "5.2.3" && parts.Value<string>("driveType") == "S120",
            "OrderNumber:<MLFB>/V<firmware>/<type> splits into order number, firmware and drive type");
        Check(DeviceGenerationRules.Parts(G120c10).Value<string>("driveType") == null && DeviceGenerationRules.Parts("GSD:x") == null, "a G120C identifier has no drive type; a GSD identifier has no parts");
        Check(DeviceGenerationRules.Step(G120c10, G120c14) == "sameFamily", "4.7.10 -> 4.7.14 of one order number is a same-family firmware step");
        Check(DeviceGenerationRules.Step(S120, S220) == "crossGeneration", "S120 -> S220 is a cross-generation step");
        Check(DeviceGenerationRules.Step("OrderNumber:6SL3040-1MA01-0Axx/V5.2/S120", S120) == "sameFamily", "V5.2 -> V5.2.3 is a firmware step");
        Refuse(() => DeviceGenerationRules.Step(G120c14, G120c10), "FirmwareDowngrade", "a lower target firmware is refused");
        Refuse(() => DeviceGenerationRules.Step(S220, S120), "FirmwareDowngrade", "S220 V6.6 -> S120 V5.2.3 is a downgrade");
        Refuse(() => DeviceGenerationRules.Step(G120c14, G120c14), "InvalidRequest", "an unchanged identifier is refused", "nothing would change");
        Refuse(() => DeviceGenerationRules.Step("System:Rack", G120c14), "UnsupportedGeneration", "a source without the grammar cannot be compared");

        // Profile contract.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "contracts", "device-generation-profiles.v1.json"))) directory = directory.Parent;
        string root = directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        var shipped = DeviceGenerationRules.ParseProfiles(File.ReadAllText(Path.Combine(root, "contracts", "device-generation-profiles.v1.json")));
        Check(shipped["cells"] is JArray cells && cells.All(cell => cell.Value<string>("evidenceId").StartsWith("local.", StringComparison.Ordinal)),
            "the shipped contract parses strictly and every cell names native local evidence");
        var shippedG120c = DeviceGenerationRules.Admit(shipped, DeviceGenerationRules.Parse(Payload(G120c14)), G120c10);
        Check(shippedG120c.Value<bool>("admitted") && shippedG120c["profile"].Value<string>("route") == "inPlace" && shippedG120c["profile"]["expectedLosses"].Select(t => (string)t).SequenceEqual(new[] { "parameters" }),
            "the shipped G120C PN 4.7.10 -> 4.7.14 cell admits inPlace and predicts its parameter differences");
        var shippedS120 = DeviceGenerationRules.Admit(shipped, DeviceGenerationRules.Parse(Payload("OrderNumber:6SL3040-1MA01-0Axx/V5.2.3/S120", "inPlace")), "OrderNumber:6SL3040-1MA01-0Axx/V5.2/S120");
        Check(!shippedS120.Value<bool>("admitted") && shippedS120.Value<string>("code") == "GenerationRouteRefused", "the shipped S120 CU320-2 PN inPlace cell refuses before any write");
        string Cell(string id, string source, string target, string route, string outcome = "accepted", string losses = "\"parameters\"", string extraFields = "") =>
            "{\"profileId\":\"" + id + "\",\"family\":\"F\",\"sourceTypeIdentifier\":\"" + source + "\",\"targetTypeIdentifier\":\"" + target + "\",\"route\":\"" + route + "\",\"outcome\":\"" + outcome +
            "\",\"requiresDcc\":false,\"expectedLosses\":[" + losses + "],\"observedDifferences\":[\"p3117 removed\"],\"evidenceId\":\"local.drives.generation.20261209\"" + extraFields + "}";
        string Document(params string[] rows) => "{\"schemaVersion\":\"device-generation-profiles.v1\",\"tiaVersion\":21,\"rule\":\"r\",\"cells\":[" + string.Join(",", rows) + "]}";
        string refusal = ",\"nativeRefusal\":{\"code\":\"EngineeringError\",\"message\":\"ChangeType refused.\"}";
        var document = DeviceGenerationRules.ParseProfiles(Document(Cell("g120c-a", G120c10, G120c14, "inPlace"), Cell("s120-s220-a", S120, S220, "inPlace", "refused", "", refusal), Cell("s120-s220-b", S120, S220, "recreate", "accepted", "\"parameters\",\"telegrams\"")));
        Check(DeviceGenerationRules.CellSummary(document).Count == 3, "tia_capabilities lists every profiled cell");
        Malformed(Document(Cell("a", G120c10, G120c14, "inPlace"), Cell("a", S120, S220, "recreate")), "a duplicate profileId is refused");
        Malformed(Document(Cell("a", G120c10, G120c14, "inPlace"), Cell("b", G120c10, G120c14, "inPlace")), "a duplicate source/target/route cell is refused");
        Malformed(Document(Cell("a", G120c10, G120c14, "swap")), "an unknown route is refused");
        Malformed(Document(Cell("a", G120c10, G120c14, "inPlace", losses: "\"dccCharts\"")), "an unknown expected loss is refused");
        Malformed(Document(Cell("a", G120c10, G120c14, "inPlace", "refused")), "a refused cell without nativeRefusal is refused");
        Malformed(Document(Cell("a", G120c10, G120c14, "inPlace")).Replace("\"observedDifferences\":[\"p3117 removed\"],", ""), "a cell without observedDifferences is refused");
        Malformed(Document(Cell("a", "System:Rack", G120c14, "inPlace")), "a cell identifier without the grammar is refused");
        Malformed(Document(Cell("a", G120c10, G120c14, "inPlace")).Replace("\"tiaVersion\":21", "\"tiaVersion\":19"), "another TIA version is refused");

        JObject Admit(JObject payload, string source) => DeviceGenerationRules.Admit(document, DeviceGenerationRules.Parse(payload), source);
        var admitted = Admit(Payload(G120c14), G120c10);
        Check(admitted.Value<bool>("admitted") && admitted["profile"].Value<string>("profileId") == "g120c-a" && admitted["profile"].Value<string>("route") == "inPlace", "a profiled cell is admitted with its route");
        var unknown = Admit(Payload("OrderNumber:6SL3210-1KE11-8UF2/4.7.13"), G120c10);
        Check(!unknown.Value<bool>("admitted") && unknown.Value<string>("code") == "UnsupportedGeneration", "an unknown cell refuses with UnsupportedGeneration");
        var noRoute = Admit(Payload("OrderNumber:6SL3210-1KE11-8UF2/4.7.13", unprofiled: true), G120c10);
        Check(!noRoute.Value<bool>("admitted") && noRoute.Value<string>("code") == "InvalidRequest", "an unprofiled cell needs an explicit route");
        var unprofiled = Admit(Payload("OrderNumber:6SL3210-1KE11-8UF2/4.7.13", "recreate", true), G120c10);
        Check(unprofiled.Value<bool>("admitted") && unprofiled["profile"].Value<string>("outcome") == "unprofiled" && unprofiled["profile"].Value<string>("route") == "recreate", "unprofiledAcknowledged with a route admits an unknown cell");
        var chosen = Admit(Payload(S220), S120);
        Check(chosen.Value<bool>("admitted") && chosen["profile"].Value<string>("profileId") == "s120-s220-b", "the accepted route of a cell with a refused route is chosen");
        var refused = Admit(Payload(S220, "inPlace"), S120);
        Check(!refused.Value<bool>("admitted") && refused.Value<string>("code") == "GenerationRouteRefused" && refused.Value<string>("message").Contains("ChangeType refused.", StringComparison.Ordinal),
            "a recorded native refusal refuses that route with its text");
        var wrongId = Admit(new JObject { ["hardwarePath"] = Device, ["targetTypeIdentifier"] = S220, ["profileId"] = "g120c-a" }, S120);
        Check(!wrongId.Value<bool>("admitted") && wrongId.Value<string>("code") == "UnsupportedGeneration", "a profileId of another cell is refused");

        // Predicted losses and acceptLoss before the write.
        var predicted = DeviceGenerationRules.PredictedLosses((JObject)chosen["profile"], true);
        Check(predicted.SequenceEqual(new[] { "parameters", "telegrams", "safetyDestination" }), "the profile's expected losses and PROFIsafe data are predicted, in class order");
        Refuse(() => DeviceGenerationRules.RequirePredictedAccepted(predicted, new[] { "parameters", "telegrams" }), "LossNotAcknowledged", "an unacknowledged predicted loss refuses before the write", "safetyDestination");
        DeviceGenerationRules.RequirePredictedAccepted(predicted, new[] { "telegrams", "safetyDestination", "parameters", "ports" });
        Check(true, "acceptLoss covering every predicted class admits");

        // Readback comparison.
        JObject Value(string text) => new() { ["kind"] = "scalar", ["type"] = "System.Single", ["text"] = text };
        JObject Reference(string driveId, string name) => new() { ["kind"] = "reference", ["driveId"] = driveId, ["parameterName"] = name, ["reason"] = null };
        JObject Capture(string headType, bool portLinked = true, string ip = "192.0.2.20", string ramp = "7.5", bool complete = true, bool extraItem = true, string bicoSource = "r2090.0")
        {
            var items = new JObject
            {
                ["/items/Head"] = new JObject { ["typeIdentifier"] = headType, ["addresses"] = new JArray() },
                ["/items/Head/items/PN"] = new JObject { ["typeIdentifier"] = "System:PN", ["addresses"] = new JArray(new JObject { ["ioType"] = "Input", ["startAddress"] = 256, ["lengthBits"] = 32 }) },
            };
            if (extraItem) items["/items/Head/items/Extra"] = new JObject { ["typeIdentifier"] = "System:Extra", ["addresses"] = new JArray() };
            var telegrams = new JArray(new JObject { ["id"] = "MainTelegram", ["type"] = "MainTelegram", ["number"] = 1, ["inputBytes"] = 4, ["outputBytes"] = 4,
                ["addresses"] = new JArray(new JObject { ["id"] = "Input", ["startAddress"] = 256, ["length"] = 32 }) });
            var parameters = new JObject { ["p1120[0]"] = Value(ramp), ["r18"] = Value("4.7"), ["p840[0]"] = Reference("DO1", bicoSource) };
            return new JObject
            {
                ["device"] = new JObject { ["name"] = "Drive" }, ["items"] = items,
                ["network"] = new JObject { ["/items/Head/items/PN"] = new JObject { ["nodes"] = new JArray(new JObject { ["subnet"] = "Net", ["Address"] = ip }), ["ioConnectors"] = new JArray() } },
                ["ports"] = new JObject { ["/items/Head/items/PN/items/Port_1"] = portLinked ? new JArray("/projects/Fixture/devices/Plc/items/PLC/items/PN/items/Port_1") : new JArray() },
                ["safety"] = new JObject(),
                ["driveObjects"] = new JObject { ["/items/Head#DO1"] = new JObject { ["telegrams"] = telegrams, ["parametersComplete"] = complete, ["parameters"] = parameters } }
            };
        }
        var before = Capture(G120c10);
        var same = DeviceGenerationRules.Compare(before, Capture(G120c14), "/items/Head", G120c14);
        Check(same["lossClasses"].Count() == 0 && same.Value<bool>("parametersCompared"), "only the head module's expected type change is no loss");
        var afterChanged = Capture(G120c14, portLinked: false, ip: "192.0.2.99", ramp: "10", extraItem: false, bicoSource: "r2090.1");
        var changedR = (JObject)afterChanged["driveObjects"]["/items/Head#DO1"]["parameters"]; changedR["r18"] = Value("4.8"); changedR["p2000[0]"] = Value("1500");
        var lost = DeviceGenerationRules.Compare(before, afterChanged, "/items/Head", G120c14);
        Check(lost["lossClasses"].Select(t => (string)t).SequenceEqual(new[] { "deviceItems", "parameters", "bico", "network", "ports" }),
            "a removed item, a changed p-value, a changed BICO source, a changed IP and a lost port partner are classified");
        Check(lost["counts"].Value<int>("parameters") == 1 && lost.Value<int>("addedParameters") == 1, "display parameters are never compared; added parameters are listed, not lost");
        var wrongHead = DeviceGenerationRules.Compare(before, Capture(G120c10), "/items/Head", G120c14);
        Check(wrongHead["lossClasses"].Select(t => (string)t).SequenceEqual(new[] { "deviceItems" }), "a head module without the target type is a deviceItems difference");
        var noObject = Capture(G120c14); ((JObject)noObject["driveObjects"]).RemoveAll();
        Check(DeviceGenerationRules.Compare(before, noObject, "/items/Head", G120c14)["lossClasses"].Select(t => (string)t).Contains("driveObjects"), "a missing drive object is a driveObjects loss");
        var incomplete = DeviceGenerationRules.Compare(before, Capture(G120c14, complete: false), "/items/Head", G120c14);
        Check(!incomplete.Value<bool>("parametersCompared"), "an incomplete parameter capture is not compared");
        Refuse(() => DeviceGenerationRules.RequireAccepted(incomplete, Array.Empty<string>()), "MutationVerificationFailed", "unproven parameter preservation fails without acceptLoss parameters", "unproven");
        Refuse(() => DeviceGenerationRules.RequireAccepted(lost, new[] { "deviceItems", "parameters", "bico", "network" }), "MutationVerificationFailed", "an unaccepted difference fails the change", "ports (1)");
        DeviceGenerationRules.RequireAccepted(lost, new[] { "deviceItems", "parameters", "bico", "network", "ports" });
        Check(true, "every differing class accepted passes");
        var listed = DeviceGenerationRules.Compare(before, afterChanged, "/items/Head", G120c14, 0);
        Check(listed["differences"]["parameters"].Count() == 0 && listed["counts"].Value<int>("parameters") == 1, "differences are listed up to the cap and always counted");

        // Transfer plan of the recreate route.
        var source = new Dictionary<string, JToken> { ["p1120[0]"] = Value("7.5"), ["p1121[0]"] = Value("10"), ["p922"] = Value("1"), ["p840[0]"] = Reference("DO1", "r2090.0"), ["p9999"] = Value("1"), ["r18"] = Value("1"), ["p5000"] = Value("2") };
        var target = new Dictionary<string, JToken> { ["p1120[0]"] = Value("10"), ["p1121[0]"] = Value("10"), ["p922"] = Value("20"), ["p840[0]"] = Reference("DO1", "r722.0"), ["p9999"] = Value("0"), ["r18"] = Value("2") };
        var plan = DeviceGenerationRules.TransferPlan(source, target);
        Check(plan["scalar"].Select(t => (string)t).SequenceEqual(new[] { "p1120[0]" }) && plan["bico"].Select(t => (string)t).SequenceEqual(new[] { "p840[0]" }) && plan.Value<int>("equal") == 1,
            "differing scalar and BICO p-parameters are transferred, equal ones skipped");
        Check(plan["notTransferred"]["protected"].Select(t => t.Value<string>("name")).SequenceEqual(new[] { "p922", "p9999" }) && plan["notTransferred"]["absentOnTarget"].Select(t => (string)t).SequenceEqual(new[] { "p5000" }),
            "telegram selection and Safety Integrated parameters are never written; parameters the target lacks are listed");

        // Configured-hardware preservation: the device's rows are its own readback's; every other row stays.
        JObject Row(string path, string type = "T") => new() { ["path"] = path, ["typeIdentifier"] = type };
        var manifestBefore = new JArray(Row(Device), Row(Device + "/items/Head", G120c10), Row("/projects/Fixture/devices/Plc/items/PLC"));
        var manifestAfter = new JArray(Row(Device), Row(Device + "/items/Head", G120c14), Row(Device + "/items/Head/items/New"), Row("/projects/Fixture/devices/Plc/items/PLC"));
        var payload = Payload();
        HardwareEngineeringRules.RequirePreserved(DeviceGenerationRules.Kind, payload, manifestBefore, manifestAfter);
        Check(true, "the selected device's rows may change; the others are compared exactly");
        var other = (JArray)manifestAfter.DeepClone(); other[3]["typeIdentifier"] = "Changed";
        Refuse(() => HardwareEngineeringRules.RequirePreserved(DeviceGenerationRules.Kind, payload, manifestBefore, other), "MutationVerificationFailed", "a changed row of another device fails preservation", "unrelated");
        Check(HardwareEngineeringRules.Applies(DeviceGenerationRules.Kind) && CompileOnlyRules.CompilesEveryDevice(DeviceGenerationRules.Kind), "the kind joins the hardware preservation (compile=true) and compiles every device");

        // Source guard: only public routes.
        string session = File.ReadAllText(Path.Combine(root, "src", "TiaMcp.Openness.V21", "OpennessSession.DeviceGeneration.cs"))
            + File.ReadAllText(Path.Combine(root, "src", "TiaMcp.Openness.V21", "DeviceGenerationRules.cs"));
        string code = string.Join("\n", session.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        foreach (string forbidden in new[] { "AdvancedParameters", "Thread.Sleep", "Task.Delay", "65535", "SendKeys", "AutomationElement", "PositionNumber ==", "PositionNumber >", "PositionNumber <" })
            Check(!code.Contains(forbidden, StringComparison.Ordinal), "the generation change does not use " + forbidden);
        return count;
    }
}
