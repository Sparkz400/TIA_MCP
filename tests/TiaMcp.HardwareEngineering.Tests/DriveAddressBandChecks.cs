using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// IO address bands for drives (#370 part 3): band normalization and overlaps, the free-range search, the read-only plan, the
// drive_address_band_move payload, move matching and stale checks, conflict re-verification, the write order (move the
// conflicting range first, refuse cycles), the tag acknowledgement, per-move outcomes, the whole-band readback, and source
// guards (no IsIoDevice flip, no UI automation, StartAddress through the attribute allowlist).
internal static class DriveAddressBandChecks
{
    private const string Root = "/projects/Fixture/devices/";
    private const string Plc = Root + "Station/items/PLC_1/plc/PLC_1";
    private const string OtherPlc = Root + "Station2/items/PLC_2/plc/PLC_2";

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
        JObject Telegram(string drive, string io, int start, int bits = 32, string owner = Plc, string telegram = "MainTelegram", string address = null) => new()
        {
            ["source"] = DriveAddressBandRules.TelegramSource, ["devicePath"] = Root + drive, ["path"] = Root + drive + "/items/" + drive + "Item", ["hardwarePath"] = Root + drive + "/items/" + drive + "Item",
            ["driveObjectIndex"] = 0, ["driveId"] = "DO@0", ["telegram"] = telegram, ["telegramNumber"] = 1, ["address"] = address ?? io, ["range"] = "DO@0:" + telegram + "/" + (address ?? io), ["ioType"] = io,
            ["startAddress"] = start, ["lengthBits"] = bits, ["owners"] = owner == null ? new JArray() : new JArray(owner),
        };
        JObject Item(string path, string io, int start, int bits, string owner = Plc, string range = null) => new()
        {
            ["source"] = DriveAddressBandRules.ItemSource, ["devicePath"] = DeviceCopyRules.DevicePathOf(Root + path), ["path"] = Root + path, ["range"] = range ?? io, ["ioType"] = io,
            ["startAddress"] = start, ["lengthBits"] = bits, ["owners"] = owner == null ? new JArray() : new JArray(owner),
        };
        // Three drives with telegram 1 (4 bytes each way) at 256, 260 and 264; a DI module at 0 and one forced onto D2's input.
        JArray Fixture(bool overlap) => DriveAddressBandRules.Normalize(new[]
        {
            Telegram("D1", "Input", 256), Telegram("D1", "Output", 256), Telegram("D2", "Input", 260), Telegram("D2", "Output", 260),
            Telegram("D3", "Input", 264), Telegram("D3", "Output", 264), Item("Station/items/DI_1", "Input", 0, 16),
            Item("Station/items/DI_2", "Input", overlap ? 260 : 300, 16), Item("Station/items/PLC_1", "Diagnosis", 0, 8),
        });

        // Normalization: only Input and Output with a start and a length; duplicates of a telegram from the device's items drop.
        var raw = new[] { Telegram("D1", "Input", 256), Item("D1/items/D1Item", "Input", 256, 32), Item("D1/items/D1Item", "Output", -1, 32), Item("D1/items/D1Item", "Input", 270, 0, range: "Input#2") };
        var normalized = DriveAddressBandRules.Normalize(raw);
        Check(normalized.Count == 1 && normalized[0].Value<string>("source") == DriveAddressBandRules.TelegramSource && normalized[0].Value<int>("lengthBytes") == 4 && normalized[0].Value<int>("endAddress") == 259,
            "the band keeps Input/Output ranges with a start and length, once, as the telegram's");
        Check(normalized[0].Value<string>("key") == Root + "D1/items/D1Item#DO@0:MainTelegram/Input", "a telegram range is keyed by hardware path, drive object handle, telegram and address");
        Check(DriveAddressBandRules.Normalize(new[] { Item("Station/items/PLC_1", "Diagnosis", 0, 8) }).Count == 0, "diagnostic addresses are not part of the band");
        Check(!DriveAddressBandRules.Normalize(new[] { Telegram("D9", "Input", 10, owner: null) })[0].Value<bool>("ownerResolved"), "a range without a resolved PLC is marked ownerResolved false");

        // Overlaps: same I/O type, shared or unresolved owner.
        var clean = Fixture(false);
        Check(DriveAddressBandRules.Overlaps(clean).Count == 0, "three adjacent drives and a free DI module do not overlap");
        var forced = Fixture(true);
        var overlaps = DriveAddressBandRules.Overlaps(forced);
        Check(overlaps.Count == 1 && overlaps[0].Value<string>("ioType") == "Input" && new[] { overlaps[0].Value<string>("devicePath"), DeviceCopyRules.DevicePathOf(overlaps[0].Value<string>("otherPath")) }.Contains(Root + "D2"),
            "a DI module on D2's input bytes is one overlap");
        var otherOwner = DriveAddressBandRules.Normalize(new[] { Telegram("D1", "Input", 256), Telegram("E1", "Input", 256, owner: OtherPlc) });
        Check(DriveAddressBandRules.Overlaps(otherOwner).Count == 0, "equal bytes of two PLCs do not overlap");
        var unresolved = DriveAddressBandRules.Normalize(new[] { Telegram("D1", "Input", 256), Telegram("E1", "Input", 258, owner: null) });
        Check(DriveAddressBandRules.Overlaps(unresolved).Count == 1, "an unresolved owner overlaps conservatively");
        Check(DriveAddressBandRules.Overlaps(DriveAddressBandRules.Normalize(new[] { Telegram("D1", "Input", 256), Telegram("D1", "Output", 256) })).Count == 0, "Input and Output at the same bytes do not overlap");

        // Bands and the free-range search.
        var bands = DriveAddressBandRules.Bands(clean, "Input");
        Check(bands.Count == 3 && bands[1].Value<int>("start") == 256 && bands[1].Value<int>("end") == 267 && bands[1].Value<int>("ranges") == 3, "adjacent drive inputs merge into one band 256..267");
        var occupied = new[] { (0, 2), (256, 12), (300, 2) };
        Check(DriveAddressBandRules.FirstFree(occupied, 12, 1, 0, 32767) == 2, "the first free 12 bytes start right after the DI module");
        Check(DriveAddressBandRules.FirstFree(occupied, 12, 16, 0, 32767) == 16, "alignment 16 starts at 16");
        Check(DriveAddressBandRules.FirstFree(occupied, 12, 16, 250, 32767) == 272, "from 250 at alignment 16 the free range starts after the drives at 272");
        Check(DriveAddressBandRules.FirstFree(occupied, 40, 16, 256, 32767) == 304, "a 40-byte range skips the module at 300 to 304");
        Check(DriveAddressBandRules.FirstFree(occupied, 12, 1, 250, 260) == null, "no free range inside a too small search window");
        Check(DriveAddressBandRules.FirstFree(new[] { (0, 32768) }, 1, 1, 0, 32767) == null, "a full area has no free range");
        Refuse(() => DriveAddressBandRules.FirstFree(occupied, 0, 1, 0, 10), "InvalidRequest", "a free range needs a positive size");

        // Plan parsing.
        JObject Args(params (string Name, JToken Value)[] values) { var args = new JObject(); foreach (var (name, value) in values) args[name] = value; return args; }
        var parsed = DriveAddressBandRules.ParsePlan(new JObject());
        Check(parsed.Drives.Length == 0 && parsed.Alignment == 1 && parsed.SearchStart == 0 && parsed.SearchEnd == 32767, "plan defaults: no drives, alignment 1, search 0..32767");
        Refuse(() => DriveAddressBandRules.ParsePlan(Args(("alignment", 3))), "InvalidRequest", "alignment must be a power of two");
        Refuse(() => DriveAddressBandRules.ParsePlan(Args(("alignment", 8192))), "InvalidRequest", "alignment above 4096 is refused");
        Refuse(() => DriveAddressBandRules.ParsePlan(Args(("searchStart", 100), ("searchEnd", 50))), "InvalidRequest", "searchEnd below searchStart is refused");
        Refuse(() => DriveAddressBandRules.ParsePlan(Args(("driveHardwarePaths", new JArray(Root + "D1", Root + "D1")))), "InvalidRequest", "a drive listed twice is refused");
        Refuse(() => DriveAddressBandRules.ParsePlan(Args(("driveHardwarePaths", new JArray("D1")))), "InvalidRequest", "a drive that is no exact path is refused");
        Refuse(() => DriveAddressBandRules.ParsePlan(Args(("requestedInputBytes", 0))), "InvalidRequest", "a zero requested size is refused");

        // The plan: overlaps listed, conflicting drives named, a free range found and a move payload laid out.
        var plan = DriveAddressBandRules.Plan(forced, DriveAddressBandRules.ParsePlan(new JObject()));
        Check(plan["overlaps"].Count() == 1 && plan["conflictingDrives"].Values<string>().SequenceEqual(new[] { Root + "D2" }) && plan["changePayload"].Type == JTokenType.Null,
            "without drives the plan lists the overlap and the conflicting drive, and proposes nothing");
        var request = DriveAddressBandRules.ParsePlan(Args(("driveHardwarePaths", new JArray(Root + "D1", Root + "D2", Root + "D3")), ("alignment", 16), ("searchStart", 512)));
        request.Owner = Plc;
        plan = DriveAddressBandRules.Plan(DriveAddressBandRules.Normalize(forced.OfType<JObject>().Concat(new[] { Item("Station/items/DI_3", "Input", 520, 16) })), request);
        var input = (JObject)plan["proposal"]["Input"]; var output = (JObject)plan["proposal"]["Output"];
        Check(input.Value<string>("status") == "found" && input.Value<int>("start") == 528 && input.Value<int>("size") == 36 && input.Value<int>("packedBytes") == 36,
            "three 4-byte inputs at alignment 16 need 36 bytes and skip a module at 520 to 528");
        Check(output.Value<string>("status") == "found" && output.Value<int>("start") == 512, "the outputs find 512");
        var starts = plan["layout"].OfType<JObject>().Where(row => row.Value<string>("ioType") == "Input").Select(row => row.Value<int>("plannedStartAddress")).ToArray();
        Check(starts.SequenceEqual(new[] { 528, 544, 560 }), "each telegram address starts aligned in drive order (528, 544, 560)");
        var payload = (JObject)plan["changePayload"];
        Check(payload != null && payload["moves"].Count() == 6 && payload["acceptAddressChange"] == null && payload["moves"][0].Value<int>("expectedStartAddress") == 256 && payload["moves"][0]["driveObjectIndex"] != null,
            "the change payload moves all six ranges with their current start and handle, without acceptAddressChange");
        var reuse = DriveAddressBandRules.Plan(clean, DriveAddressBandRules.ParsePlan(Args(("driveHardwarePaths", new JArray(Root + "D2")), ("searchStart", 256))));
        Check(reuse["proposal"]["Input"].Value<int>("start") == 260 && reuse["moves"].Count() == 0 && reuse["changePayload"].Type == JTokenType.Null,
            "a drive's own range counts as free: D2 stays where it is and nothing moves");
        var sized = DriveAddressBandRules.Plan(clean, DriveAddressBandRules.ParsePlan(Args(("requestedInputBytes", 64), ("alignment", 64))));
        Check(sized["proposal"]["Input"].Value<int>("start") == 64 && sized["proposal"]["Output"].Value<string>("status") == "notRequested", "a requested size without drives proposes a free range only");
        Refuse(() => DriveAddressBandRules.Plan(clean, DriveAddressBandRules.ParsePlan(Args(("driveHardwarePaths", new JArray(Root + "D1")), ("requestedInputBytes", 2)))), "InvalidRequest",
            "a requested size below the drives' need is refused", "smaller");
        Refuse(() => DriveAddressBandRules.Plan(clean, DriveAddressBandRules.ParsePlan(Args(("driveHardwarePaths", new JArray(Root + "Station"))))), "InvalidRequest", "a device without telegram addresses is refused", "no Startdrive telegram");
        var full = DriveAddressBandRules.Plan(clean, DriveAddressBandRules.ParsePlan(Args(("driveHardwarePaths", new JArray(Root + "D2")), ("searchStart", 256), ("searchEnd", 262))));
        Check(full["proposal"]["Input"].Value<string>("status") == "noFreeRange" && full["changePayload"].Type == JTokenType.Null, "no free range is reported, and no payload offered");
        var foreign = DriveAddressBandRules.Normalize(clean.OfType<JObject>().Concat(new[] { Telegram("E1", "Input", 512, owner: OtherPlc) }));
        var other = DriveAddressBandRules.Plan(foreign, DriveAddressBandRules.ParsePlan(Args(("driveHardwarePaths", new JArray(Root + "D1")), ("searchStart", 512))));
        Check(other["proposal"]["Input"].Value<int>("start") == 512, "a range owned only by another PLC does not block the proposal");

        // Move payload.
        JObject Move(string drive, string io, int expected, int start, string telegram = "MainTelegram") => new()
            { ["hardwarePath"] = Root + drive + "/items/" + drive + "Item", ["driveObjectIndex"] = 0, ["telegram"] = telegram, ["address"] = io, ["expectedStartAddress"] = expected, ["startAddress"] = start };
        JObject Payload(params JObject[] moves) => new() { ["moves"] = new JArray(moves), ["acceptAddressChange"] = true };
        var moveRequest = DriveAddressBandRules.ParseMove(Payload(Move("D2", "Input", 260, 600)));
        Check(moveRequest.Moves.Count == 1 && moveRequest.Moves[0].Key == Root + "D2/items/D2Item#DO@0:MainTelegram/Input", "a move parses with its key");
        var noAccept = Payload(Move("D2", "Input", 260, 600)); noAccept.Remove("acceptAddressChange");
        Refuse(() => DriveAddressBandRules.ParseMove(noAccept), "AddressChangeNotAccepted", "a move without acceptAddressChange is refused");
        Refuse(() => DriveAddressBandRules.ParseMove(new JObject { ["moves"] = new JArray(Move("D2", "Input", 260, 600)), ["acceptAddressChange"] = false }), "AddressChangeNotAccepted", "acceptAddressChange false is refused");
        Refuse(() => DriveAddressBandRules.ParseMove(Payload()), "InvalidRequest", "no move is refused");
        Refuse(() => DriveAddressBandRules.ParseMove(Payload(Enumerable.Range(0, 257).Select(i => Move("D" + i, "Input", 1, 2)).ToArray())), "InvalidRequest", "257 moves are refused");
        Refuse(() => DriveAddressBandRules.ParseMove(Payload(Move("D2", "Input", 260, 260))), "InvalidRequest", "a move to its own start is refused", "nothing would move");
        Refuse(() => DriveAddressBandRules.ParseMove(Payload(Move("D2", "Input", 260, 600), Move("D2", "Input", 260, 700))), "InvalidRequest", "the same address twice is refused", "already moves");
        Refuse(() => DriveAddressBandRules.ParseMove(Payload(Move("D2", "Input", 260, 600, "SafetyTelegram"))), "SafetyBoundary", "a PROFIsafe telegram is never moved");
        Refuse(() => DriveAddressBandRules.ParseMove(Payload(Move("D2", "Diagnosis", 260, 600))), "InvalidRequest", "only Input and Output addresses move");
        var both = Move("D2", "Input", 260, 600); both["driveObjectNumber"] = 1;
        Refuse(() => DriveAddressBandRules.ParseMove(Payload(both)), "InvalidRequest", "a move with both handles is refused");
        var negative = Move("D2", "Input", 260, 600); negative["startAddress"] = -4;
        Refuse(() => DriveAddressBandRules.ParseMove(Payload(negative)), "InvalidRequest", "a negative start is refused");
        var extra = Move("D2", "Input", 260, 600); extra["isIoDevice"] = false;
        Refuse(() => DriveAddressBandRules.ParseMove(Payload(extra)), "InvalidRequest", "an unknown move field is refused", "isIoDevice");
        var topExtra = Payload(Move("D2", "Input", 260, 600)); topExtra["reserve"] = true;
        Refuse(() => DriveAddressBandRules.ParseMove(topExtra), "InvalidRequest", "an unknown payload field is refused", "reserve");

        // Matching and stale checks.
        var planned = DriveAddressBandRules.Planned(forced, moveRequest, false, out var others);
        Check(planned.Count == 1 && planned[0].Value<int>("currentStartAddress") == 260 && planned[0].Value<int>("startAddress") == 600 && planned[0].Value<int>("endAddress") == 603 && others.Count == forced.Count - 1,
            "the planned row carries old and new start; every other range stays");
        Refuse(() => DriveAddressBandRules.Planned(forced, DriveAddressBandRules.ParseMove(Payload(Move("D2", "Input", 264, 600))), false, out _), "ExpectedValueMismatch", "a wrong expected start refuses at prepare");
        Refuse(() => DriveAddressBandRules.Planned(forced, DriveAddressBandRules.ParseMove(Payload(Move("D2", "Input", 264, 600))), true, out _), "PreviewStale", "a moved start refuses at apply as stale");
        Refuse(() => DriveAddressBandRules.Planned(forced, DriveAddressBandRules.ParseMove(Payload(Move("D2", "Input", 260, 600, "SupplementaryTelegram"))), false, out _), "ObjectNotFound", "an unknown telegram refuses");
        var numbered = Move("D2", "Input", 260, 600); numbered.Remove("driveObjectIndex"); numbered["driveObjectNumber"] = 1;
        Refuse(() => DriveAddressBandRules.Planned(forced, DriveAddressBandRules.ParseMove(Payload(numbered)), false, out _), "DriveObjectHandleMismatch", "the other handle kind refuses");

        // Conflicts: the planned range against the rest, and planned ranges against each other.
        DriveAddressBandRules.RequireNoConflicts(planned, others, false);
        Check(true, "D2's input moved to 600 is free");
        Refuse(() => { var p = DriveAddressBandRules.Planned(clean, DriveAddressBandRules.ParseMove(Payload(Move("D2", "Input", 260, 299))), false, out var o); DriveAddressBandRules.RequireNoConflicts(p, o, false); },
            "AddressBandConflict", "a planned range on the DI module refuses", "Nothing was written");
        Refuse(() => { var p = DriveAddressBandRules.Planned(clean, DriveAddressBandRules.ParseMove(Payload(Move("D1", "Input", 256, 600), Move("D2", "Input", 260, 602))), false, out var o); DriveAddressBandRules.RequireNoConflicts(p, o, true); },
            "AddressBandConflict", "two planned ranges on each other refuse at apply", "re-verification");
        var outputOnly = DriveAddressBandRules.Planned(clean, DriveAddressBandRules.ParseMove(Payload(Move("D2", "Output", 260, 300))), false, out var outputOthers);
        DriveAddressBandRules.RequireNoConflicts(outputOnly, outputOthers, false);
        Check(true, "an output may take bytes an input module uses");

        // Write order: the range that leaves first; a cycle refuses.
        var chain = DriveAddressBandRules.Planned(clean, DriveAddressBandRules.ParseMove(Payload(Move("D1", "Input", 256, 260), Move("D2", "Input", 260, 600))), false, out var chainOthers);
        DriveAddressBandRules.RequireNoConflicts(chain, chainOthers, false);
        var order = DriveAddressBandRules.WriteOrder(chain);
        Check(order.SequenceEqual(new[] { 1, 0 }), "D2 leaves 260 before D1 takes it (move the conflicting drive first)");
        var shift = DriveAddressBandRules.Planned(clean, DriveAddressBandRules.ParseMove(Payload(Move("D3", "Input", 264, 266))), false, out _);
        Check(DriveAddressBandRules.WriteOrder(shift).SequenceEqual(new[] { 0 }), "a range may move onto part of its own bytes");
        var swap = DriveAddressBandRules.Planned(clean, DriveAddressBandRules.ParseMove(Payload(Move("D1", "Input", 256, 260), Move("D2", "Input", 260, 256))), false, out var swapOthers);
        DriveAddressBandRules.RequireNoConflicts(swap, swapOthers, false);
        Refuse(() => DriveAddressBandRules.WriteOrder(swap), "AddressBandConflict", "two drives trading places are a cycle and refuse", "cycle");

        // Tags must be acknowledged exactly.
        var tags = new JArray(new JObject { ["path"] = Plc + "/tags/Default/tags/D2Status", ["logicalAddress"] = "%IW260", ["on"] = "old" });
        Refuse(() => DriveAddressBandRules.RequireTagDecision(moveRequest, tags), "AddressReferenced", "a tag on a moved range needs acknowledgedTags");
        var acknowledged = Payload(Move("D2", "Input", 260, 600)); acknowledged["acknowledgedTags"] = new JArray(Plc + "/tags/Default/tags/D2Status");
        DriveAddressBandRules.RequireTagDecision(DriveAddressBandRules.ParseMove(acknowledged), tags);
        Check(true, "the exact acknowledged tag admits the move");
        Refuse(() => DriveAddressBandRules.RequireTagDecision(DriveAddressBandRules.ParseMove(acknowledged), new JArray()), "AddressReferenced", "acknowledging a tag nobody uses is refused");
        var wrongTags = Payload(Move("D2", "Input", 260, 600)); wrongTags["acknowledgedTags"] = "D2Status";
        Refuse(() => DriveAddressBandRules.ParseMove(wrongTags), "InvalidRequest", "acknowledgedTags must be an array");

        // Outcomes and readback.
        var outcomes = DriveAddressBandRules.Outcomes(chain, order, 1, 1);
        Check(outcomes.Select(row => row.Value<string>("outcome")).SequenceEqual(new[] { "moved", "failed" }) && outcomes[0].Value<int>("index") == 1 && outcomes[0].Value<int>("to") == 600,
            "a failure at the second step reports the first move moved and the second failed, in write order");
        Check(DriveAddressBandRules.Outcomes(chain, order, 0, 0).Select(row => row.Value<string>("outcome")).SequenceEqual(new[] { "failed", "skipped" }), "a failure at the first step skips the rest");
        JArray After(Func<JObject, JObject> change) => new(clean.OfType<JObject>().Select(row => change((JObject)row.DeepClone())));
        var good = After(row => { if (row.Value<string>("key") == chain[0].Value<string>("key")) row["startAddress"] = 260; if (row.Value<string>("key") == chain[1].Value<string>("key")) row["startAddress"] = 600; return row; });
        Check(DriveAddressBandRules.ReadbackMismatches(clean, good, chain).Count == 0, "a band read back with both moves and nothing else is clean");
        var collateral = After(row => { if (row.Value<string>("key") == chain[0].Value<string>("key")) row["startAddress"] = 260; if (row.Value<string>("key") == chain[1].Value<string>("key")) row["startAddress"] = 600;
            if (row.Value<string>("devicePath") == Root + "D3" && row.Value<string>("ioType") == "Output") row["startAddress"] = 700; return row; });
        var mismatches = DriveAddressBandRules.ReadbackMismatches(clean, collateral, chain);
        Check(mismatches.Count == 1 && mismatches[0].Value<string>("change") == "unexpectedChange", "a collateral move of another range is a mismatch");
        var resized = After(row => { if (row.Value<string>("key") == chain[0].Value<string>("key")) { row["startAddress"] = 260; row["lengthBits"] = 64; } if (row.Value<string>("key") == chain[1].Value<string>("key")) row["startAddress"] = 600; return row; });
        Check(DriveAddressBandRules.ReadbackMismatches(clean, resized, chain).Single().Value<string>("change") == "movedElsewhere", "a moved range with another length is a mismatch");
        var lost = new JArray(good.OfType<JObject>().Where(row => row.Value<string>("devicePath") != Root + "D3").Select(row => row.DeepClone()));
        Check(DriveAddressBandRules.ReadbackMismatches(clean, lost, chain).All(row => row.Value<string>("change") == "disappeared"), "a range that disappeared is a mismatch");

        // Source guards: the worker never flips IsIoDevice, automates the UI or writes StartAddress outside the attribute allowlist.
        string root = FindRoot();
        string worker = File.ReadAllText(Path.Combine(root, "src", "TiaMcp.Openness.V21", "OpennessSession.DriveAddressBand.cs"));
        string rules = File.ReadAllText(Path.Combine(root, "src", "TiaMcp.Openness.V21", "DriveAddressBandRules.cs"));
        Check(!worker.Contains("IsIoDevice", StringComparison.Ordinal) && !rules.Contains("\"IsIoDevice\"", StringComparison.Ordinal), "no IsIoDevice state flip reserves addresses");
        Check(!worker.Contains("SendKeys", StringComparison.Ordinal) && !worker.Contains("Process.", StringComparison.Ordinal) && !worker.Contains("Automation", StringComparison.Ordinal), "no UI automation or process control");
        Check(worker.Contains("ApplyAttributes(address, new JObject { [DeviceIdentityRules.StartAddressAttribute]", StringComparison.Ordinal) && worker.Contains("IdentityStartAddressAttributes", StringComparison.Ordinal),
            "start addresses are written through the StartAddress attribute allowlist the identity restore uses");
        int apply = worker.IndexOf("private JObject ApplyDriveAddressBandMove", StringComparison.Ordinal);
        Check(apply > 0 && worker.IndexOf("PlanAddressBandMove(change, project, true)", apply, StringComparison.Ordinal) < worker.IndexOf("WriteTelegramStart(project, row)", apply, StringComparison.Ordinal),
            "apply re-verifies the plan before the first write");
        return count;
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "TiaMcp.slnx"))) return directory.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }
}
