#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of to_connect (issue #361) and of technology_connection_catalog: the role/target matrix of the V21 Connect
    /// overloads, the single-slot and the array (connections: [...]) payload forms, encoder activation (Sensor[n].Existent) and
    /// encoder channel (Sensor[n].Interface.Number), replace acknowledgement, duplicate-writer refusal, the AllowAllModules
    /// compatibility warning and the exact-address match of technology-object slots against drive telegrams. The native side is
    /// OpennessSession.TechnologyConnectionSet.cs and OpennessSession.TechnologyConnectionCatalog.cs. Nothing here is native evidence.
    /// </summary>
    internal static class TechnologyConnectionRules
    {
        internal const int MaxRows = 16;

        /// <summary>The highest sensorChannel: Sensor[n].Interface.Number counts the encoder channels of one PROFIdrive telegram
        /// (1 = G1, 2 = G2); the standard telegrams carry at most two (3/102/105: one, 4/103/106: two).</summary>
        internal const int MaxSensorChannel = 2;

        internal static readonly string[] ChannelFields = { "channelNumber", "channelType", "channelIoType" };
        internal static readonly string[] TelegramTypes = { "MainTelegram", "SupplementaryTelegram", "TorqueTelegram" };

        /// <summary>Payload fields that select a connection target (connectOption only qualifies one).</summary>
        internal static readonly string[] TargetFields = { "hardwarePath", "channelType", "channelIoType", "channelNumber", "channelIndex", "tagName",
            "inputHardwarePath", "outputHardwarePath", "dbMemberPath", "inputAddress", "outputAddress", "telegramType", "driveObjectNumber", "driveObjectIndex" };

        private static readonly string[] RowFields = TargetFields.Concat(new[] { "technologyPath", "name", "role", "sensorIndex", "connectOption",
            "sensorActivation", "sensorChannel", "replaceConnected" }).ToArray();

        // The V21 Connect overloads per slot type (PublicAPI V21, SW.TechnologicalObjects.Motion); actor, sensor and encoder share one interface type.
        private static readonly Dictionary<string, string[]> ConnectForms = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            // telegram: Startdrive's AxisEncoderHardwareConnectionSDRInterface/TorqueHardwareConnectionSDRInterface.Connect(Telegram).
            ["actor"] = new[] { "hardware", "channel", "tag", "modules", "dbMember", "addresses", "telegram" },
            ["torque"] = new[] { "hardware", "modules", "dbMember", "addresses", "telegram" },
            ["measuringInput"] = new[] { "channel", "channelIndex", "addresses" },
            ["outputCam"] = new[] { "channel", "tag", "addresses" },
        };

        /// <summary>Validates the payload's one target and returns its form; refuses a role without a matching V21 Connect overload.</summary>
        internal static string TargetForm(string role, JObject payload)
        {
            string family = role == "sensor" || role == "encoder" ? "actor" : role;
            if (role == null || !ConnectForms.TryGetValue(family, out var supported))
                throw new BridgeException("InvalidRequest", "role must be actor, sensor, torque, encoder, measuringInput or outputCam.");
            bool channel = ChannelFields.Any(field => payload[field] != null), index = payload["channelIndex"] != null;
            bool telegram = payload["telegramType"] != null;
            var forms = new[]
            {
                payload["hardwarePath"] != null ? telegram ? "telegram" : channel ? "channel" : index ? "channelIndex" : "hardware" : null,
                payload["tagName"] != null ? "tag" : null,
                payload["inputHardwarePath"] != null || payload["outputHardwarePath"] != null ? "modules" : null,
                payload["dbMemberPath"] != null ? "dbMember" : null,
                payload["inputAddress"] != null || payload["outputAddress"] != null ? "addresses" : null,
            }.Where(form => form != null).ToArray();
            // Any channel field selects the channel overload, so a partial selector never falls back to the whole module.
            if (forms.Length != 1 || channel && index || telegram && (channel || index || forms[0] != "telegram") || (channel || index) && forms[0] != "channel" && forms[0] != "channelIndex"
                || forms[0] == "modules" && (payload["inputHardwarePath"] == null || payload["outputHardwarePath"] == null))
                throw new BridgeException("InvalidRequest", "Select exactly one target: hardwarePath, hardwarePath with channelNumber/channelType/channelIoType, hardwarePath with channelIndex, a drive's hardwarePath with telegramType, tagName, "
                    + "inputHardwarePath with outputHardwarePath, dbMemberPath, or inputAddress/outputAddress.");
            string form = forms[0];
            // As drive_telegram_set: a PROFIsafe telegram belongs to the safety workflow, and only these telegrams carry axis setpoints and actual values.
            if (form == "telegram" && (string)payload["telegramType"] == "SafetyTelegram")
                throw new BridgeException("SafetyBoundary", "Safety telegrams require a dedicated safety workflow; a technology object never connects to one.");
            if (form == "telegram" && Array.IndexOf(TelegramTypes, (string)payload["telegramType"]) < 0)
                throw new BridgeException("InvalidRequest", "telegramType must be MainTelegram, SupplementaryTelegram or TorqueTelegram.");
            if (!supported.Contains(form)) throw new BridgeException("UnsupportedTarget", "The " + role + " role has no V21 Connect overload for a " + form + " target.");
            // Axis, encoder and torque address overloads take both addresses; a measuring input takes an input and an output cam an output address.
            if (form == "addresses" && ((payload["inputAddress"] != null) != (family != "outputCam") || (payload["outputAddress"] != null) != (family != "measuringInput")))
                throw new BridgeException("InvalidRequest", family == "measuringInput" ? "A measuring input connects to inputAddress only." : family == "outputCam" ? "An output cam connects to outputAddress only." : "The " + role + " role connects to inputAddress and outputAddress together.");
            if (payload["connectOption"] != null && (family != "actor" && family != "torque" || form != "modules" && form != "addresses" && form != "telegram"))
                throw new BridgeException("UnsupportedTarget", "connectOption exists only on the V21 two-module, address and drive-telegram overloads of actor, sensor, encoder and torque connections.");
            return form;
        }

        /// <summary>One validated to_connect row: the slot it names, its target form (null for an activation/channel-only row)
        /// and its encoder options.</summary>
        internal sealed class Row
        {
            internal int Index;
            internal JObject Payload;
            internal string Role, Form;
            internal int? SensorIndex, SensorChannel;
            internal bool? SensorActivation;
            internal bool ReplaceConnected, AllowAllModules;
            /// <summary>The slot as "actor", "sensor[1]", "torque", "encoder", "measuringInput" or "outputCam".</summary>
            internal string Slot => Role == "sensor" ? "sensor[" + SensorIndex + "]" : Role;
        }

        /// <summary>True when the payload uses the array form.</summary>
        internal static bool IsArray(JObject payload) => payload?["connections"] != null;

        /// <summary>
        /// The rows of a to_connect payload, validated without any native call. The single-slot form is one row; the array form
        /// lists 1..16 rows, each naming its technology object by technologyPath or name or inheriting the top-level one. The
        /// array rows are rewritten to carry their selector explicitly (the preview hashes them).
        /// </summary>
        internal static List<Row> Rows(JObject payload)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            if (!IsArray(payload)) return new List<Row> { ParseRow(payload, 0, false) };
            var connections = payload["connections"] as JArray;
            if (connections == null || connections.Count < 1 || connections.Count > MaxRows)
                throw new BridgeException("InvalidRequest", "connections must list 1 to " + MaxRows + " connection rows.");
            var extra = payload.Properties().Select(p => p.Name).Where(name => name != "connections" && name != "technologyPath" && name != "name").ToArray();
            if (extra.Length != 0)
                throw new BridgeException("InvalidRequest", "With connections the slot fields belong in each row; the top level takes only technologyPath or name as the default object (found " + string.Join(", ", extra) + ").");
            var rows = new List<Row>();
            for (int i = 0; i < connections.Count; i++)
            {
                if (!(connections[i] is JObject row)) throw new BridgeException("InvalidRequest", "connections[" + i + "] must be an object.");
                if (row["technologyPath"] == null && row["name"] == null)
                {
                    if (payload["technologyPath"] == null && payload["name"] == null)
                        throw new BridgeException("InvalidRequest", "connections[" + i + "] names no technology object: give technologyPath or name in the row or at the top level.");
                    if (payload["technologyPath"] != null) row["technologyPath"] = payload["technologyPath"].DeepClone();
                    if (payload["name"] != null) row["name"] = payload["name"].DeepClone();
                }
                rows.Add(ParseRow(row, i, true));
            }
            return rows;
        }

        private static Row ParseRow(JObject payload, int index, bool array)
        {
            string at = array ? "connections[" + index + "]: " : "";
            if (array)
            {
                var unknown = payload.Properties().Select(p => p.Name).Where(name => !RowFields.Contains(name, StringComparer.Ordinal)).ToArray();
                if (unknown.Length != 0) throw new BridgeException("InvalidRequest", at + "unknown field " + string.Join(", ", unknown) + ".");
            }
            var role = payload["role"];
            if (role?.Type != JTokenType.String) throw new BridgeException("InvalidRequest", at + "role must be actor, sensor, torque, encoder, measuringInput or outputCam.");
            var row = new Row { Index = index, Payload = payload, Role = (string)role };
            if (row.Role != "sensor" && payload["sensorIndex"] != null) throw new BridgeException("InvalidRequest", at + "sensorIndex applies only to role sensor.");
            if (row.Role == "sensor") row.SensorIndex = NonNegative(payload, "sensorIndex", at);
            row.SensorActivation = Flag(payload, "sensorActivation", at);
            row.ReplaceConnected = Flag(payload, "replaceConnected", at) == true;
            if (payload["sensorChannel"] != null)
            {
                var token = payload["sensorChannel"];
                if (token.Type != JTokenType.Integer || token.Value<long>() < 1 || token.Value<long>() > MaxSensorChannel)
                    throw new BridgeException("InvalidRequest", at + "sensorChannel must be an integer from 1 to " + MaxSensorChannel + " (the encoder channel of the telegram, Sensor[n].Interface.Number).");
                row.SensorChannel = token.Value<int>();
            }
            bool encoderOptions = row.SensorActivation != null || row.SensorChannel != null;
            if (encoderOptions && row.Role != "sensor" && row.Role != "encoder")
                throw new BridgeException("InvalidRequest", at + "sensorActivation and sensorChannel apply only to the sensor and encoder roles.");
            bool target = TargetFields.Any(field => payload[field] != null);
            if (row.SensorActivation == false)
            {
                if (target || payload["connectOption"] != null || row.SensorChannel != null)
                    throw new BridgeException("InvalidRequest", at + "sensorActivation false disconnects the encoder and switches it off; it takes no target, connectOption or sensorChannel.");
                if (row.ReplaceConnected) throw new BridgeException("InvalidRequest", at + "replaceConnected applies to a row that connects a target.");
                return row;
            }
            if (!target && encoderOptions)
            {
                if (payload["connectOption"] != null) throw new BridgeException("InvalidRequest", at + "connectOption needs a target.");
                if (row.ReplaceConnected) throw new BridgeException("InvalidRequest", at + "replaceConnected applies to a row that connects a target.");
                return row;
            }
            try { row.Form = TargetForm(row.Role, payload); }
            catch (BridgeException error) when (array) { throw new BridgeException(error.Code, at + error.Message, error.Details); }
            row.AllowAllModules = (string)payload["connectOption"] == "AllowAllModules";
            if (payload["connectOption"] != null && !((string)payload["connectOption"] is "Default" or "AllowAllModules"))
                throw new BridgeException("InvalidRequest", at + "connectOption must be Default or AllowAllModules.");
            return row;
        }

        private static int NonNegative(JObject payload, string name, string at)
        {
            var token = payload[name];
            if (token?.Type != JTokenType.Integer || token.Value<long>() < 0 || token.Value<long>() > int.MaxValue)
                throw new BridgeException("InvalidRequest", at + name + " must be a nonnegative Int32 integer.");
            return token.Value<int>();
        }

        private static bool? Flag(JObject payload, string name, string at)
        {
            var token = payload[name];
            if (token == null) return null;
            if (token.Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", at + name + " must be true or false.");
            return token.Value<bool>();
        }

        /// <summary>Refuses two rows that name the same slot of the same (resolved) technology object.</summary>
        internal static void RequireDistinctSlots(IReadOnlyList<(int Index, string TechnologyPath, string Slot)> slots)
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var slot in slots)
            {
                string key = slot.TechnologyPath + "\n" + slot.Slot;
                if (seen.TryGetValue(key, out int first))
                    throw new BridgeException("InvalidRequest", "connections[" + first + "] and connections[" + slot.Index + "] both change " + slot.Slot + " of " + slot.TechnologyPath + "; a slot appears once per change.");
                seen.Add(key, slot.Index);
            }
        }

        /// <summary>The TO parameter that switches an encoder on (TIA's "Use encoder"): Sensor[n+1].Existent for axis sensor n
        /// (the parameter array is 1-based), Sensor.Existent for an external encoder.</summary>
        internal static string ActivationParameter(string role, int? sensorIndex) => role == "sensor" ? "Sensor[" + (sensorIndex.Value + 1) + "].Existent" : "Sensor.Existent";

        /// <summary>The TO parameter holding the encoder channel within the telegram: Sensor[n+1].Interface.Number, or
        /// Sensor.Interface.Number for an external encoder.</summary>
        internal static string ChannelParameter(string role, int? sensorIndex) => role == "sensor" ? "Sensor[" + (sensorIndex.Value + 1) + "].Interface.Number" : "Sensor.Interface.Number";

        /// <summary>The planned action of a row given the slot's state: connect, replace (acknowledged), unchanged (already on
        /// the requested target), disconnect (sensorActivation false on a connected slot) or none (no connection change).</summary>
        internal static string Action(Row row, bool connected, bool reportsRequestedTarget, string previousTarget)
        {
            if (row.SensorActivation == false) return connected ? "disconnect" : "none";
            if (row.Form == null) return "none";
            if (!connected) return "connect";
            if (row.ReplaceConnected) return "replace";
            if (reportsRequestedTarget) return "unchanged";
            throw new BridgeException("ConnectedSlotNotAcknowledged", (row.Payload["technologyPath"] ?? row.Payload["name"]) + " " + row.Slot + " is already connected to "
                + (previousTarget ?? "another target") + "; set replaceConnected: true to replace it (the preview names the previous target). Nothing was written.",
                new JObject { ["index"] = row.Index, ["slot"] = row.Slot, ["previousTarget"] = previousTarget });
        }

        /// <summary>One actor slot that writes setpoints to a PLC output address (bits): connected already (Index null) or planned by a row.</summary>
        internal sealed class Writer
        {
            internal int? Index;
            internal string TechnologyPath, Slot;
            internal int OutputBits;
        }

        /// <summary>
        /// Refuses a change after which two actor slots of the PLC write to the same output address, which is one drive object's
        /// setpoint channel (the drive telegram's output start address in bits): two rows of the batch, or a row and an actor
        /// that is already connected and that the batch does not move away. Slots the batch replaces or disconnects are passed
        /// in released.
        /// </summary>
        internal static void RequireSingleWriter(IEnumerable<Writer> existing, IEnumerable<Writer> planned, ISet<string> released)
        {
            var current = existing.Where(w => !released.Contains(w.TechnologyPath + "\n" + w.Slot)).ToList();
            var byAddress = new Dictionary<int, Writer>();
            foreach (var writer in current.Concat(planned))
            {
                if (writer.OutputBits < 0) continue;
                if (byAddress.TryGetValue(writer.OutputBits, out var other) && (other.Index != null || writer.Index != null))
                {
                    string Name(Writer w) => (w.Index != null ? "connections[" + w.Index + "] " : "the connected ") + w.Slot + " of " + w.TechnologyPath;
                    throw new BridgeException("DuplicateWriter", Name(other) + " and " + Name(writer) + " would both write the output address " + writer.OutputBits
                        + " (bits), one drive object's setpoint channel; a drive object takes one actor. Nothing was written.",
                        new JObject { ["outputAddressBits"] = writer.OutputBits, ["first"] = other.TechnologyPath + " " + other.Slot, ["second"] = writer.TechnologyPath + " " + writer.Slot });
                }
                byAddress[writer.OutputBits] = writer;
            }
        }

        /// <summary>
        /// The compatibility record of a row: AllowAllModules (TIA's "Show all modules") lets Connect accept a target whose type
        /// TIA does not offer for the slot, so such a row is always compatibilityUnverified, with the evidence the worker has
        /// (target type, telegram, channel). No known-compatible profile list exists, so no AllowAllModules row is ever presented
        /// as verified. Rows without AllowAllModules return null.
        /// </summary>
        internal static JObject Compatibility(Row row, JObject evidence)
        {
            if (!row.AllowAllModules) return null;
            return new JObject
            {
                ["status"] = "compatibilityUnverified",
                ["connectOption"] = "AllowAllModules",
                ["slot"] = row.Slot,
                ["evidence"] = evidence ?? new JObject(),
                ["message"] = "connectOption AllowAllModules (\"Show all modules\") bypasses TIA's module-type filter: the connection is accepted by Connect, "
                    + "not proven compatible. The evidence lists what the worker observed; check the drive or module type, telegram and channel against the axis.",
            };
        }

        // ---- Connection catalog: exact-address match of TO slots against drive telegrams ----

        /// <summary>One TO slot as the catalog observes it; null addresses are unreadable or not applicable.</summary>
        internal sealed class CatalogSlot
        {
            internal string TechnologyPath, Slot;
            internal bool? Connected;
            internal int? InputBits, OutputBits;
        }

        /// <summary>One drive telegram: its drive object identity and its byte start addresses (Telegram.Addresses).</summary>
        internal sealed class CatalogTelegram
        {
            internal string HardwarePath, DriveId, TelegramId, Type;
            internal int? Number, InputByte, OutputByte;
            internal string Key => HardwarePath + "#" + DriveId + "/" + TelegramId;
        }

        /// <summary>
        /// A catalog slot from one technology_read hardwareConnections row (the same row technology_read returns, so the catalog
        /// cannot disagree with it): the connection state from isConnected or the IsConnected attribute, the addresses from
        /// inputAddress/outputAddress or the InputAddress/OutputAddress attributes (bits; -1 reads as no address), the slot name
        /// from the role and the sensor index in the observation path. A row that was not observed has Connected null.
        /// </summary>
        internal static CatalogSlot SlotFromRow(string technologyPath, JObject row)
        {
            string role = (string)row["role"], path = (string)row["observationPath"] ?? "";
            string slot = role;
            if (role == "sensor")
            {
                int cut = path.LastIndexOf('/');
                slot = "sensor[" + (cut >= 0 ? path.Substring(cut + 1) : "?") + "]";
            }
            var attributes = Attributes(row);
            // A field rendered as JSON null is absent: the attribute row decides.
            JToken Field(string field, string attribute) => row[field] is JToken direct && direct.Type != JTokenType.Null ? direct : (attributes.TryGetValue(attribute, out var value) ? value : null);
            bool observed = (string)row["status"] == "observed" || (string)row["status"] == "incomplete";
            var connected = Field("isConnected", "IsConnected");
            int? Bits(JToken token) => token?.Type == JTokenType.Integer ? token.Value<int>() : (int?)null;
            return new CatalogSlot
            {
                TechnologyPath = technologyPath, Slot = slot,
                Connected = observed && connected?.Type == JTokenType.Boolean ? connected.Value<bool>() : (bool?)null,
                InputBits = Bits(Field("inputAddress", "InputAddress")), OutputBits = Bits(Field("outputAddress", "OutputAddress")),
            };
        }

        // Attribute values by name; a name declared twice is left out (ambiguous identity, as technology_read marks it).
        private static Dictionary<string, JToken> Attributes(JObject row)
            => (row["attributes"] as JArray)?.OfType<JObject>().Where(a => a["name"]?.Type == JTokenType.String)
                .GroupBy(a => (string)a["name"], StringComparer.Ordinal).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single()["value"], StringComparer.Ordinal)
                ?? new Dictionary<string, JToken>(StringComparer.Ordinal);

        /// <summary>The target identity a technology_read row reports: module, channel, tag, DB member and option, as rendered there.</summary>
        internal static JObject TargetFromRow(JObject row)
        {
            var target = new JObject();
            var attributes = Attributes(row);
            foreach (var (name, field) in new[] { ("InputModule", "inputModule"), ("OutputModule", "outputModule"), ("InputOutputModule", "inputOutputModule"),
                ("Channel", "channel"), ("OutputTag", "outputTag"), ("PathToDBMember", "pathToDbMember"), ("ConnectOption", "connectOption") })
            {
                var value = row[field] ?? (attributes.TryGetValue(name, out var found) ? found : null);
                if (value != null && value.Type != JTokenType.Null) target[field] = value.DeepClone();
            }
            return target;
        }

        /// <summary>
        /// The telegrams a slot is connected to by exact address: a connected slot matches a telegram when every address the
        /// telegram has equals the slot's address of that direction (byte start x 8 = bits), the slot reports no address the
        /// telegram lacks, and at least one address is compared. No name matching and no inference from the telegram type.
        /// </summary>
        internal static List<CatalogTelegram> Matches(CatalogSlot slot, IEnumerable<CatalogTelegram> telegrams)
        {
            var result = new List<CatalogTelegram>();
            if (slot.Connected != true) return result;
            int? input = slot.InputBits >= 0 ? slot.InputBits : null, output = slot.OutputBits >= 0 ? slot.OutputBits : null;
            if (input == null && output == null) return result;
            foreach (var telegram in telegrams)
            {
                int? tin = telegram.InputByte >= 0 ? telegram.InputByte * 8 : null, tout = telegram.OutputByte >= 0 ? telegram.OutputByte * 8 : null;
                if (tin == null && tout == null) continue;
                if (tin != input || tout != output) continue;
                result.Add(telegram);
            }
            return result;
        }

        /// <summary>The catalog state of a slot: unconnected, unreadable (connected without readable addresses or connection
        /// state), connected (one or no telegram match) or ambiguous (several telegrams match exactly).</summary>
        internal static string State(CatalogSlot slot, int matches)
        {
            if (slot.Connected == null) return "unreadable";
            if (slot.Connected == false) return "unconnected";
            return matches > 1 ? "ambiguous" : "connected";
        }

        /// <summary>The drive match of a slot: matched (one telegram), ambiguous (several), unmatched (connected, addresses read,
        /// no drive telegram at them), noAddress (connected without a readable address) or notConnected.</summary>
        internal static string MatchStatus(CatalogSlot slot, int matches)
        {
            if (slot.Connected != true) return "notConnected";
            if (!(slot.InputBits >= 0) && !(slot.OutputBits >= 0)) return "noAddress";
            return matches == 0 ? "unmatched" : matches == 1 ? "matched" : "ambiguous";
        }

        /// <summary>The reverse index drive object -> TO slots: one row per drive telegram with every slot matched to it exactly
        /// (an ambiguous slot is listed under each candidate with ambiguous: true).</summary>
        internal static JArray ReverseIndex(IReadOnlyList<CatalogSlot> slots, IReadOnlyList<CatalogTelegram> telegrams)
        {
            var index = new JArray();
            var matches = slots.Select(slot => Matches(slot, telegrams)).ToList();
            foreach (var telegram in telegrams)
            {
                var connected = new JArray();
                for (int i = 0; i < slots.Count; i++)
                    if (matches[i].Contains(telegram))
                        connected.Add(new JObject { ["technologyPath"] = slots[i].TechnologyPath, ["slot"] = slots[i].Slot, ["ambiguous"] = matches[i].Count > 1 });
                index.Add(new JObject
                {
                    ["hardwarePath"] = telegram.HardwarePath, ["driveId"] = telegram.DriveId, ["telegramId"] = telegram.TelegramId, ["telegramType"] = telegram.Type,
                    ["telegramNumber"] = telegram.Number, ["inputAddressBits"] = telegram.InputByte >= 0 ? telegram.InputByte * 8 : null,
                    ["outputAddressBits"] = telegram.OutputByte >= 0 ? telegram.OutputByte * 8 : null, ["slots"] = connected,
                });
            }
            return index;
        }
    }
}
