using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// The to_connect and technology_connection_catalog rules (TechnologyConnectionRules, issue #361): the single-slot and array
// payload forms, sensor index and encoder options, replace acknowledgement, duplicate writers, the AllowAllModules warning and
// the exact-address catalog match. Synthetic paths and addresses; nothing here is native evidence.
internal static class TechnologyConnectionChecks
{
    private const string Root = "/projects/P/devices/S/items/PLC_1/plc/PLC_1/technology";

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
        JObject P(string json) => JObject.Parse(json);
        const string Telegram = "hardwarePath:'/d',driveObjectIndex:0,telegramType:'MainTelegram'";

        // Single-slot form: unchanged, one row, no field allowlist (backward compatible).
        var single = TechnologyConnectionRules.Rows(P("{technologyPath:'" + Root + "/Axis_1',role:'actor'," + Telegram + ",legacyNote:1}"));
        Check(single.Count == 1 && single[0].Form == "telegram" && single[0].Slot == "actor" && !single[0].ReplaceConnected && !TechnologyConnectionRules.IsArray(single[0].Payload),
            "the single-slot payload is one row and keeps unknown fields as before");
        var sensor = TechnologyConnectionRules.Rows(P("{name:'Axis_1',role:'sensor',sensorIndex:1,hardwarePath:'/tm',channelType:'Technology',channelIoType:'Complex',channelNumber:1,sensorActivation:true,sensorChannel:1}"))[0];
        Check(sensor.Form == "channel" && sensor.Slot == "sensor[1]" && sensor.SensorActivation == true && sensor.SensorChannel == 1, "a sensor row with activation and channel parses");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'sensor',hardwarePath:'/tm'}")), "InvalidRequest", "a sensor row without sensorIndex is refused", "sensorIndex");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'actor',sensorIndex:0,hardwarePath:'/tm'}")), "InvalidRequest", "sensorIndex on the actor is refused");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'sensor',sensorIndex:-1,hardwarePath:'/tm'}")), "InvalidRequest", "a negative sensorIndex is refused");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'actor',sensorActivation:true," + Telegram + "}")), "InvalidRequest", "sensorActivation on the actor is refused", "sensor and encoder");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'torque',sensorChannel:1}")), "InvalidRequest", "sensorChannel on the torque slot is refused");
        foreach (var channel in new[] { "0", "3", "1.5", "'1'" })
            Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'encoder',hardwarePath:'/tm',sensorChannel:" + channel + "}")), "InvalidRequest", "sensorChannel " + channel + " is out of range", "1 to 2");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'encoder',hardwarePath:'/tm',sensorActivation:'yes'}")), "InvalidRequest", "a non-boolean sensorActivation is refused");
        var off = TechnologyConnectionRules.Rows(P("{name:'A',role:'sensor',sensorIndex:1,sensorActivation:false}"))[0];
        Check(off.Form == null && off.SensorActivation == false, "sensorActivation false without a target is a switch-off row");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'sensor',sensorIndex:1,sensorActivation:false,hardwarePath:'/tm'}")), "InvalidRequest", "sensorActivation false with a target is refused", "no target");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'sensor',sensorIndex:1,sensorActivation:false,sensorChannel:1}")), "InvalidRequest", "sensorActivation false with a channel is refused");
        var channelOnly = TechnologyConnectionRules.Rows(P("{name:'A',role:'sensor',sensorIndex:0,sensorChannel:2}"))[0];
        Check(channelOnly.Form == null && channelOnly.SensorChannel == 2, "a channel-only row needs no target");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'sensor',sensorIndex:0,sensorChannel:2,replaceConnected:true}")), "InvalidRequest", "replaceConnected without a target is refused");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'actor'}")), "InvalidRequest", "a row without target or encoder option is refused", "exactly one target");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'actor',hardwarePath:'/d',telegramType:'SafetyTelegram'}")), "SafetyBoundary", "a safety telegram is refused");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'actor',replaceConnected:'yes'," + Telegram + "}")), "InvalidRequest", "a non-boolean replaceConnected is refused");
        Check(TechnologyConnectionRules.Rows(P("{name:'A',role:'actor',replaceConnected:true," + Telegram + "}"))[0].ReplaceConnected, "replaceConnected true is read");

        // Array form.
        var array = P("{technologyPath:'" + Root + "/Axis_1',connections:[{role:'actor'," + Telegram + "},{role:'sensor',sensorIndex:0,hardwarePath:'/tm',sensorActivation:true,sensorChannel:1},"
            + "{technologyPath:'" + Root + "/Axis_2',role:'torque',inputAddress:2048,outputAddress:2048,connectOption:'AllowAllModules'}]}");
        var rows = TechnologyConnectionRules.Rows(array);
        Check(TechnologyConnectionRules.IsArray(array) && rows.Count == 3 && rows.Select(r => r.Index).SequenceEqual(new[] { 0, 1, 2 }), "the array form lists its rows in order");
        Check((string)rows[0].Payload["technologyPath"] == Root + "/Axis_1" && (string)rows[2].Payload["technologyPath"] == Root + "/Axis_2",
            "rows inherit the top-level object unless they name their own");
        Check(rows[2].AllowAllModules && rows[2].Form == "addresses" && !rows[0].AllowAllModules, "AllowAllModules is read per row");
        Refuse(() => TechnologyConnectionRules.Rows(P("{connections:[]}")), "InvalidRequest", "an empty connections list is refused", "1 to 16");
        Refuse(() => TechnologyConnectionRules.Rows(new JObject { ["name"] = "A", ["connections"] = new JArray(Enumerable.Range(0, 17).Select(i => (object)P("{role:'actor',tagName:'T'}")).ToArray()) }),
            "InvalidRequest", "17 rows are refused");
        Refuse(() => TechnologyConnectionRules.Rows(P("{connections:[{role:'actor',tagName:'T'}]}")), "InvalidRequest", "a row without an object and no default is refused", "names no technology object");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',role:'actor',connections:[{role:'actor',tagName:'T'}]}")), "InvalidRequest", "slot fields beside connections are refused", "role");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',connections:[{role:'actor',tagName:'T',compile:true}]}")), "InvalidRequest", "an unknown row field is refused", "connections[0]");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',connections:[{role:'actor',tagName:'T'},{role:'torque',tagName:'T'}]}")), "UnsupportedTarget", "a row error names its index", "connections[1]");
        Refuse(() => TechnologyConnectionRules.Rows(P("{name:'A',connections:['actor']}")), "InvalidRequest", "a non-object row is refused");
        Refuse(() => TechnologyConnectionRules.RequireDistinctSlots(new[] { (0, "/a", "actor"), (1, "/b", "actor"), (2, "/a", "actor") }), "InvalidRequest", "one slot twice is refused", "connections[0] and connections[2]");
        TechnologyConnectionRules.RequireDistinctSlots(new[] { (0, "/a", "sensor[0]"), (1, "/a", "sensor[1]"), (2, "/a", "actor") });
        Check(true, "different slots of one object are accepted");

        // Encoder parameters: 1-based TO arrays.
        Check(TechnologyConnectionRules.ActivationParameter("sensor", 0) == "Sensor[1].Existent" && TechnologyConnectionRules.ChannelParameter("sensor", 1) == "Sensor[2].Interface.Number"
            && TechnologyConnectionRules.ActivationParameter("encoder", null) == "Sensor.Existent" && TechnologyConnectionRules.ChannelParameter("encoder", null) == "Sensor.Interface.Number",
            "sensor n maps to Sensor[n+1]; an external encoder to Sensor");

        // Actions and the replace acknowledgement.
        var actor = TechnologyConnectionRules.Rows(P("{technologyPath:'/a',role:'actor'," + Telegram + "}"))[0];
        Check(TechnologyConnectionRules.Action(actor, false, false, null) == "connect", "an unconnected slot connects");
        Check(TechnologyConnectionRules.Action(actor, true, true, "x") == "unchanged", "a slot on the requested target is unchanged");
        Refuse(() => TechnologyConnectionRules.Action(actor, true, false, "hardware G120C"), "ConnectedSlotNotAcknowledged", "a connected slot is not replaced without acknowledgement", "hardware G120C");
        var replace = TechnologyConnectionRules.Rows(P("{technologyPath:'/a',role:'actor',replaceConnected:true," + Telegram + "}"))[0];
        Check(TechnologyConnectionRules.Action(replace, true, false, "x") == "replace" && TechnologyConnectionRules.Action(replace, true, true, "x") == "replace"
            && TechnologyConnectionRules.Action(replace, false, false, null) == "connect", "replaceConnected replaces a connected slot and connects a free one");
        Check(TechnologyConnectionRules.Action(off, true, false, "x") == "disconnect" && TechnologyConnectionRules.Action(off, false, false, null) == "none",
            "sensorActivation false disconnects a connected encoder and is a parameter-only row otherwise");
        Check(TechnologyConnectionRules.Action(channelOnly, true, false, "x") == "none", "a channel-only row never touches the connection");

        // Duplicate writers.
        TechnologyConnectionRules.Writer W(int? index, string path, int bits) => new() { Index = index, TechnologyPath = path, Slot = "actor", OutputBits = bits };
        var none = new HashSet<string>();
        Refuse(() => TechnologyConnectionRules.RequireSingleWriter(Array.Empty<TechnologyConnectionRules.Writer>(), new[] { W(0, "/a", 2048), W(1, "/b", 2048) }, none),
            "DuplicateWriter", "two rows on one drive telegram are refused", "connections[0] actor of /a and connections[1] actor of /b");
        Refuse(() => TechnologyConnectionRules.RequireSingleWriter(new[] { W(null, "/c", 2048) }, new[] { W(0, "/a", 2048) }, none),
            "DuplicateWriter", "a row on a telegram another connected actor writes is refused", "the connected actor of /c");
        TechnologyConnectionRules.RequireSingleWriter(new[] { W(null, "/c", 2048) }, new[] { W(0, "/a", 2048) }, new HashSet<string> { "/c\nactor" });
        Check(true, "an actor the batch moves away releases its address");
        TechnologyConnectionRules.RequireSingleWriter(new[] { W(null, "/c", 2048), W(null, "/d", 2048) }, new[] { W(0, "/a", 2176) }, none);
        Check(true, "an existing duplicate the change does not touch is not this change's refusal");
        TechnologyConnectionRules.RequireSingleWriter(Array.Empty<TechnologyConnectionRules.Writer>(), new[] { W(0, "/a", -1), W(1, "/b", -1) }, none);
        Check(true, "slots without an output address are no writers");

        // AllowAllModules.
        var evidence = new JObject { ["targetTypeIdentifier"] = "OrderNumber:6ES7 551-1AB01-0AB0/V2.0" };
        var compatibility = TechnologyConnectionRules.Compatibility(rows[2], evidence);
        Check(compatibility.Value<string>("status") == "compatibilityUnverified" && compatibility["evidence"]["targetTypeIdentifier"] != null && compatibility.Value<string>("slot") == "torque",
            "AllowAllModules is always compatibilityUnverified and carries the evidence");
        Check(TechnologyConnectionRules.Compatibility(rows[0], evidence) == null, "a row without AllowAllModules carries no compatibility warning");

        // Catalog: slots from technology_read rows and the exact-address match.
        JObject Attr(string name, JToken value) => new() { ["name"] = name, ["value"] = value };
        JObject Row(string role, string path, bool connected, int input, int output) => new()
        {
            ["role"] = role, ["observationPath"] = Root + "/Axis_1/hardwareConnections/axis/" + path, ["status"] = "observed", ["isConnected"] = connected,
            ["attributes"] = new JArray(Attr("InputAddress", input), Attr("OutputAddress", output), Attr("IsConnected", connected), Attr("InputModule", JValue.CreateNull())),
        };
        var actorSlot = TechnologyConnectionRules.SlotFromRow(Root + "/Axis_1", Row("actor", "actor", true, 2048, 2048));
        Check(actorSlot.Slot == "actor" && actorSlot.Connected == true && actorSlot.InputBits == 2048 && actorSlot.OutputBits == 2048, "a technology_read row gives the slot state and bit addresses");
        var sensorSlot = TechnologyConnectionRules.SlotFromRow(Root + "/Axis_1", Row("sensor", "sensors/1", true, 0, 0));
        Check(sensorSlot.Slot == "sensor[1]", "the sensor index comes from the observation path");
        var torqueRow = new JObject { ["role"] = "torque", ["observationPath"] = "x/torque", ["status"] = "observed", ["isConnected"] = JValue.CreateNull(), ["attributes"] = new JArray(Attr("IsConnected", false), Attr("InputAddress", -1), Attr("OutputAddress", -1)) };
        var torque = TechnologyConnectionRules.SlotFromRow("/a", torqueRow);
        Check(torque.Connected == false && TechnologyConnectionRules.State(torque, 0) == "unconnected" && TechnologyConnectionRules.MatchStatus(torque, 0) == "notConnected",
            "a torque row whose isConnected field is null reads its IsConnected attribute");
        var unread = TechnologyConnectionRules.SlotFromRow("/a", new JObject { ["role"] = "actor", ["observationPath"] = "x/actor", ["status"] = "readError" });
        Check(unread.Connected == null && TechnologyConnectionRules.State(unread, 0) == "unreadable", "a row that was not observed is unreadable");
        var duplicate = (JObject)torqueRow.DeepClone(); ((JArray)duplicate["attributes"]).Add(Attr("IsConnected", true));
        Check(TechnologyConnectionRules.SlotFromRow("/a", duplicate).Connected == null, "a twice-declared attribute is not trusted");
        Check(TechnologyConnectionRules.TargetFromRow(Row("actor", "actor", true, 0, 0)).Count == 0
            && TechnologyConnectionRules.TargetFromRow(new JObject { ["attributes"] = new JArray(Attr("OutputTag", new JObject { ["kind"] = "tag" })) })["outputTag"] != null,
            "target identity keeps only reported references");

        TechnologyConnectionRules.CatalogTelegram T(string drive, int? input, int? output, string type = "MainTelegram") => new()
            { HardwarePath = drive, DriveId = "DO@0", TelegramId = type, Type = type, Number = 1, InputByte = input, OutputByte = output };
        var main = T("/g1", 256, 256); var other = T("/g2", 260, 260); var torqueTelegram = T("/g1", 300, 300, "TorqueTelegram");
        var telegrams = new[] { main, other, torqueTelegram };
        Check(TechnologyConnectionRules.Matches(actorSlot, telegrams).SequenceEqual(new[] { main }), "byte 256 matches bits 2048 exactly (x8)");
        var bytes = new TechnologyConnectionRules.CatalogSlot { TechnologyPath = "/b", Slot = "actor", Connected = true, InputBits = 256, OutputBits = 256 };
        Check(TechnologyConnectionRules.Matches(bytes, telegrams).Count == 0 && TechnologyConnectionRules.MatchStatus(bytes, 0) == "unmatched",
            "a slot reporting the byte number does not match (no unit guessing)");
        var half = new TechnologyConnectionRules.CatalogSlot { TechnologyPath = "/c", Slot = "sensor[0]", Connected = true, InputBits = 2048, OutputBits = -1 };
        Check(TechnologyConnectionRules.Matches(half, telegrams).Count == 0, "a slot lacking an address the telegram has does not match");
        var inputOnly = T("/g3", 400, null, "SupplementaryTelegram");
        var encoder = new TechnologyConnectionRules.CatalogSlot { TechnologyPath = "/e", Slot = "encoder", Connected = true, InputBits = 3200, OutputBits = -1 };
        Check(TechnologyConnectionRules.Matches(encoder, new[] { inputOnly }).Count == 1, "an input-only telegram matches an input-only slot");
        var twin = T("/g9", 256, 256);
        var ambiguous = TechnologyConnectionRules.Matches(actorSlot, new[] { main, twin });
        Check(ambiguous.Count == 2 && TechnologyConnectionRules.State(actorSlot, 2) == "ambiguous" && TechnologyConnectionRules.MatchStatus(actorSlot, 2) == "ambiguous",
            "the same address on two drives is ambiguous, never resolved by name");
        var noAddress = new TechnologyConnectionRules.CatalogSlot { TechnologyPath = "/f", Slot = "actor", Connected = true };
        Check(TechnologyConnectionRules.MatchStatus(noAddress, 0) == "noAddress" && TechnologyConnectionRules.State(noAddress, 0) == "connected", "a connected slot without addresses is reported as such");
        var index = TechnologyConnectionRules.ReverseIndex(new[] { actorSlot, bytes, sensorSlot }, new[] { main, twin });
        Check(index.Count == 2 && index[0]["slots"].Count() == 1 && (string)index[0]["slots"][0]["technologyPath"] == Root + "/Axis_1" && index[0]["slots"][0].Value<bool>("ambiguous")
            && index[0].Value<int>("inputAddressBits") == 2048, "the reverse index lists each drive telegram with its exactly matched slots");
        var shared = TechnologyConnectionRules.ReverseIndex(new[] { actorSlot, new TechnologyConnectionRules.CatalogSlot { TechnologyPath = "/z", Slot = "sensor[0]", Connected = true, InputBits = 2048, OutputBits = 2048 } }, new[] { main });
        Check(shared[0]["slots"].Count() == 2 && !shared[0]["slots"][0].Value<bool>("ambiguous"), "one telegram may carry an actor and a sensor of the same axis");
        return count;
    }
}
