using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// drive_replace_from_reference (#372): payload shape and acknowledgement, device checks (head-module type, software, safety),
// address-change and tag decisions, technology-object connections, per-target outcomes, the configured-hardware preservation
// policy, and source guards (master copy deleted in finally, every refusal before the first deletion).
internal static class DriveReplaceChecks
{
    private const string Root = "/projects/Fixture/devices/";
    private const string G120C = "OrderNumber:6SL3210-1KE21-3AF1/4.7.14";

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
        JObject Payload(params string[] targets) => new() { ["referenceHardwarePath"] = Root + "Ref", ["targetHardwarePaths"] = new JArray(targets.Select(name => Root + name)), ["acknowledgeReplace"] = true };
        JObject With(JObject payload, string field, JToken value) { var copy = (JObject)payload.DeepClone(); copy[field] = value; return copy; }

        // Shape and acknowledgement.
        var request = DriveReplaceRules.Parse(Payload("T1", "T2"));
        Check(request.Targets.Length == 2 && request.TelegramMode == "target" && !request.AcceptAddressChange && !request.AllowDifferentHeadModule && !request.SafetyAcknowledged && request.CompareParameters.Length == 0,
            "two targets parse with telegrams target and no acceptance by default");
        var bare = Payload("T1"); bare.Remove("acknowledgeReplace");
        Refuse(() => DriveReplaceRules.Parse(bare), "ReplaceNotAcknowledged", "a replacement without acknowledgeReplace is refused");
        Refuse(() => DriveReplaceRules.Parse(With(Payload("T1"), "acknowledgeReplace", false)), "ReplaceNotAcknowledged", "acknowledgeReplace false is refused");
        Refuse(() => DriveReplaceRules.Parse(With(Payload("T1"), "acknowledgeReplace", "true")), "ReplaceNotAcknowledged", "acknowledgeReplace must be the boolean true");
        Refuse(() => DriveReplaceRules.Parse(Payload()), "InvalidRequest", "no target is refused");
        Refuse(() => DriveReplaceRules.Parse(Payload(Enumerable.Range(1, 65).Select(n => "T" + n).ToArray())), "InvalidRequest", "65 targets are refused", "1..64");
        Refuse(() => DriveReplaceRules.Parse(Payload("T1", "T1")), "InvalidRequest", "a repeated target is refused", "more than once");
        Refuse(() => DriveReplaceRules.Parse(Payload("T1", "Ref")), "InvalidRequest", "the reference among the targets is refused", "reference itself");
        Refuse(() => DriveReplaceRules.Parse(With(Payload("T1"), "referenceHardwarePath", "Ref")), "InvalidRequest", "a reference that is no exact path is refused");
        Refuse(() => DriveReplaceRules.Parse(With(Payload("T1"), "copies", new JArray())), "InvalidRequest", "an unknown field is refused", "copies");
        Refuse(() => DriveReplaceRules.Parse(With(Payload("T1"), "telegrams", "both")), "InvalidRequest", "an unknown telegram mode is refused");
        Check(DriveReplaceRules.Parse(With(Payload("T1"), "telegrams", "reference")).TelegramMode == "reference", "telegrams reference parses");
        Refuse(() => DriveReplaceRules.Parse(With(Payload("T1"), "acknowledgedTags", new JArray("x"))), "InvalidRequest", "acknowledgedTags without acceptAddressChange is refused");
        Refuse(() => DriveReplaceRules.Parse(With(Payload("T1"), "safetyAcknowledged", false)), "InvalidRequest", "safetyAcknowledged false is refused");
        Refuse(() => DriveReplaceRules.Parse(With(Payload("T1"), "compareParameters", new JArray("speed"))), "InvalidRequest", "a parameter name that is no p/r number is refused");
        Check(DriveReplaceRules.Parse(With(Payload("T1"), "compareParameters", new JArray("p1082", "p1082", "p2000[0]"))).CompareParameters.SequenceEqual(new[] { "p1082", "p2000[0]" }), "compareParameters parse distinct");

        // Device checks: different head module, software, safety.
        DriveReplaceRules.Device Device(string name, string type = G120C, bool software = false, bool safety = false)
            => new() { Path = Root + name, Name = name, HeadModuleName = name + "_HM", HeadModuleType = type, HasSoftware = software, HasSafety = safety };
        var rows = DriveReplaceRules.CheckDevices(request, Device("Ref"), new[] { Device("T1"), Device("T2") });
        Check(rows.Count == 2 && !rows[0].Value<bool>("differentHeadModule") && rows[1].Value<string>("devicePath") == Root + "T2", "targets of the reference's head-module type pass");
        Refuse(() => DriveReplaceRules.CheckDevices(request, Device("Ref"), new[] { Device("T1"), Device("T2", "OrderNumber:6SL3210-1KE22-6AF1/4.7.14") }), "ReplaceTargetMismatch",
            "a target of another head-module type is refused before deletion", "Nothing was deleted");
        var allow = DriveReplaceRules.Parse(With(Payload("T1", "T2"), "allowDifferentHeadModule", true));
        Check(DriveReplaceRules.CheckDevices(allow, Device("Ref"), new[] { Device("T1"), Device("T2", "OrderNumber:6SL3210-1KE22-6AF1/4.7.14") })[1].Value<bool>("differentHeadModule"),
            "allowDifferentHeadModule admits it and marks the target");
        Refuse(() => DriveReplaceRules.CheckDevices(request, Device("Ref", null), new[] { Device("T1") }), "UnsupportedCapability", "a reference without head module is refused");
        Refuse(() => DriveReplaceRules.CheckDevices(request, Device("Ref", software: true), new[] { Device("T1") }), "SoftwareBearingHardware", "a reference with software is refused");
        Refuse(() => DriveReplaceRules.CheckDevices(request, Device("Ref"), new[] { Device("PLC_1", software: true) }), "SoftwareBearingHardware", "a PLC target is never deleted");
        Refuse(() => DriveReplaceRules.CheckDevices(request, Device("Ref"), new[] { Device("T1", safety: true) }), "SafetyBoundary", "a safety target without safetyAcknowledged is refused");
        var acknowledged = DriveReplaceRules.Parse(With(Payload("T1"), "safetyAcknowledged", true));
        Check(DriveReplaceRules.CheckDevices(acknowledged, Device("Ref"), new[] { Device("T1", safety: true) })[0].Value<bool>("safetyHardware"), "safetyAcknowledged admits a safety target and marks it");

        // Address decisions.
        var changedRanges = new JArray(new JObject { ["devicePath"] = Root + "T1", ["range"] = "0/0:MainTelegram/Input", ["ioType"] = "Input", ["change"] = "resized",
            ["before"] = new JObject { ["startAddress"] = 256, ["lengthBits"] = 32 }, ["after"] = new JObject { ["startAddress"] = 256, ["lengthBits"] = 96 } });
        DriveReplaceRules.RequireAddressDecision(request, new JArray(), new JArray());
        Check(true, "no changed range needs no acceptance");
        Refuse(() => DriveReplaceRules.RequireAddressDecision(request, changedRanges, new JArray()), "AddressChangeNotAccepted", "a changed range without acceptAddressChange is refused", "Nothing was deleted");
        var tags = new JArray(
            new JObject { ["path"] = "/tags/Speed", ["hardwarePath"] = Root + "T1/items/Drive", ["ioType"] = "Input", ["startAddress"] = 258, ["lengthBits"] = 16 },
            new JObject { ["path"] = "/tags/Other", ["hardwarePath"] = Root + "T2/items/Drive", ["ioType"] = "Input", ["startAddress"] = 258, ["lengthBits"] = 16 },
            new JObject { ["path"] = "/tags/Out", ["hardwarePath"] = Root + "T1/items/Drive", ["ioType"] = "Output", ["startAddress"] = 256, ["lengthBits"] = 16 });
        var hit = DriveReplaceRules.TagsOnChangedRanges(tags, changedRanges);
        Check(hit.Count == 1 && hit[0].Value<string>("path") == "/tags/Speed", "only tags on a changed range of the same device and I/O type are reported");
        var accept = DriveReplaceRules.Parse(With(Payload("T1"), "acceptAddressChange", true));
        Refuse(() => DriveReplaceRules.RequireAddressDecision(accept, changedRanges, hit), "AddressReferenced", "an unacknowledged tag on a changed range is refused");
        var acceptTags = DriveReplaceRules.Parse(With(With(Payload("T1"), "acceptAddressChange", true), "acknowledgedTags", new JArray("/tags/Speed")));
        DriveReplaceRules.RequireAddressDecision(acceptTags, changedRanges, hit);
        Check(true, "acceptAddressChange with the exact tag list admits the change (tags are reported, never changed)");

        // Technology objects connected to a target.
        var current = new[] { new JObject { ["devicePath"] = Root + "T1", ["ioType"] = "Output", ["startAddress"] = 256, ["lengthBits"] = 32 } };
        Check(DriveReplaceRules.RangeOwner(256 * 8 + 8, "Output", current) == Root + "T1" && DriveReplaceRules.RangeOwner(260 * 8, "Output", current) == null && DriveReplaceRules.RangeOwner(256 * 8, "Input", current) == null
            && DriveReplaceRules.RangeOwner(null, "Output", current) == null, "a technology object's bit address resolves to the target whose range holds it");
        DriveReplaceRules.RequireNoTechnology(new JArray());
        Refuse(() => DriveReplaceRules.RequireNoTechnology(new JArray(new JObject { ["technologyPath"] = "/plc/technology/Axis_1", ["slot"] = "actor", ["devicePath"] = Root + "T1" })),
            "TechnologyObjectConnected", "a target connected to a technology object is refused before deletion", "Axis_1");

        // Outcomes.
        var outcomes = DriveReplaceRules.Outcomes(new[] { "a", "b", "c" }, 1, 1, "restore");
        Check(outcomes[0].Value<string>("outcome") == "replaced" && outcomes[1].Value<string>("outcome") == "failed" && outcomes[1].Value<string>("stage") == "restore" && outcomes[2].Value<string>("outcome") == "skipped",
            "outcomes: replaced before the failure, failed with its stage, skipped after");
        Check(DriveReplaceRules.Outcomes(new[] { "a", "b" }, 2, -1, null).All(row => row.Value<string>("outcome") == "replaced"), "outcomes: every target replaced");

        // Configured-hardware preservation policy.
        JObject Row(string path, JToken port = null) { var row = new JObject { ["path"] = path, ["typeIdentifier"] = "x", ["objectIdentity"] = path }; if (port != null) row["port"] = port; return row; }
        var link = new JObject { ["connectedPorts"] = new JArray(Root + "PLC_1/items/PN/P1") };
        var before = new JArray(Row(Root + "PLC_1"), Row(Root + "Ref"), Row(Root + "T1"), Row(Root + "T1/items/HM"), Row(Root + "T1/items/HM/P1", link));
        var after = new JArray(Row(Root + "PLC_1"), Row(Root + "Ref"), Row(Root + "T1"), Row(Root + "T1/items/HM"), Row(Root + "T1/items/HM/P1", link), Row(Root + "T1/items/HM/Extra"));
        var expected = (JArray)before.DeepClone();
        DriveReplaceRules.ExpectReplaced(Payload("T1"), before, after, expected);
        Check(expected.Count == 6 && expected.OfType<JObject>().Any(row => row.Value<string>("path") == Root + "T1/items/HM/Extra"), "the target's rows are its rows after the replacement; every other row stays");
        var lost = (JArray)after.DeepClone(); ((JObject)lost[4])["port"] = new JObject { ["connectedPorts"] = new JArray() };
        Refuse(() => DriveReplaceRules.ExpectReplaced(Payload("T1"), before, lost, (JArray)before.DeepClone()), "MutationVerificationFailed", "a target port that lost its partner fails preservation", "interconnections");
        Refuse(() => DriveReplaceRules.ExpectReplaced(Payload("T1"), before, new JArray(Row(Root + "PLC_1"), Row(Root + "Ref")), (JArray)before.DeepClone()), "MutationVerificationFailed", "a target without rows after fails preservation");
        Refuse(() => DriveReplaceRules.ExpectReplaced(Payload("T9"), before, after, (JArray)before.DeepClone()), "MutationVerificationFailed", "a target without rows before fails preservation");
        Check(HardwareEngineeringRules.Applies(DriveReplaceRules.Kind) && HardwareEngineeringRules.CapturesPorts(DriveReplaceRules.Kind) && CompileOnlyRules.CompilesEveryDevice(DriveReplaceRules.Kind),
            "the replacement joins the configured-hardware preservation with port links (so it requires compile=true) and compiles every device");

        // Source guards: one master copy before the loop, deleted only in finally; every refusal is planned before the first deletion.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "src", "TiaMcp.Openness.V21", "OpennessSession.DriveReplace.cs"))) directory = directory.Parent;
        string source = File.ReadAllText(Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository root not found."), "src", "TiaMcp.Openness.V21", "OpennessSession.DriveReplace.cs"));
        int apply = source.IndexOf("private JObject ApplyDriveReplace(", StringComparison.Ordinal);
        int planned = source.IndexOf("PlanDriveReplace(change, project)", apply, StringComparison.Ordinal), stale = source.IndexOf("\"PreviewStale\"", apply, StringComparison.Ordinal);
        int create = source.IndexOf("masterCopies.Create(", apply, StringComparison.Ordinal), loop = source.IndexOf("for (int i = 0; i < plan.Targets.Count; i++)", create, StringComparison.Ordinal);
        int delete = source.IndexOf("target.Item.Delete()", loop, StringComparison.Ordinal), final = source.IndexOf("finally", loop, StringComparison.Ordinal);
        Check(apply > 0 && planned > apply && stale > planned && create > stale && loop > create && delete > loop && final > delete && source.IndexOf("master.Delete()", final, StringComparison.Ordinal) > final
            && System.Text.RegularExpressions.Regex.Matches(source, @"master\.Delete\(\)").Count == 1 && System.Text.RegularExpressions.Regex.Matches(source, @"\.Delete\(\)").Count == 2,
            "apply plans again and refuses a stale plan before the master copy; the master copy is deleted only in finally; targets are the only other deletion");
        int planStart = source.IndexOf("private DriveReplacePlan PlanDriveReplace(", StringComparison.Ordinal), planEnd = source.IndexOf("private JObject ApplyDriveReplace(", StringComparison.Ordinal);
        string planBody = source.Substring(planStart, planEnd - planStart);
        Check(!planBody.Contains(".Delete()", StringComparison.Ordinal) && !planBody.Contains(".CreateFrom(", StringComparison.Ordinal) && !planBody.Contains("SetAttribute", StringComparison.Ordinal)
            && planBody.Contains("CheckDevices", StringComparison.Ordinal) && planBody.Contains("Overlaps", StringComparison.Ordinal) && planBody.Contains("RequireAddressDecision", StringComparison.Ordinal) && planBody.Contains("RequireNoTechnology", StringComparison.Ordinal),
            "the plan writes nothing and holds every refusal (head module, overlap, address decision, technology objects)");
        Check(source.Contains("\"DriveReplaceIncomplete\"", StringComparison.Ordinal) && source.Contains("DriveReplaceRules.Outcomes(", StringComparison.Ordinal) && source.Contains("[\"masterCopy\"] = masterRow", StringComparison.Ordinal),
            "a failure after the first deletion reports per-target outcomes and the master copy state");
        return count;
    }
}
