#nullable disable
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // drive_parameter_set on several drive objects in one change: { "items": [ <one drive_parameter_set payload>, ... ] }, one
    // drive object per item. The kind takes its items itself, as drive_parameter_connect does, not through the shared
    // software-scope batch (ChangeBatchRules): a drive object has no software scope, every item is checked again before the
    // first write, the writes of all items share one compensating restore, and each drive object's side-effect snapshot spans
    // every write of the batch, so a recalculation that a later item causes on an earlier item's object is recorded too.
    // The change still has one fingerprint check, checkpoint archive, compile pair and save. Pure rules: no Startdrive types.
    internal static class DriveParameterSetRules
    {
        internal const string Kind = "drive_parameter_set";
        internal const int MaxItems = 100, MaxParameters = 200;

        /// <summary>One drive object's payload: the whole payload of a single change, or one entry of items.</summary>
        internal sealed class Item
        {
            internal int Index;
            /// <summary>items[n] in a batch, null for a single payload: refusals name it.</summary>
            internal string Label;
            internal JObject Payload;
        }

        /// <summary>True when the payload carries items. A JSON null items is no batch, as for the shared batch kinds.</summary>
        internal static bool IsBatch(JObject payload) => payload?["items"] != null && payload["items"].Type != JTokenType.Null;

        /// <summary>The items of a payload in order. A single payload is one item without a label. A batch carries only items
        /// (1..<see cref="MaxItems"/> nonempty objects, none nested), each with a nonempty hardwarePath and exactly one drive
        /// object handle; no two items may name one drive object. Rows are checked natively per item.</summary>
        internal static List<Item> Items(JObject payload)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "drive_parameter_set needs a payload.");
            if (!IsBatch(payload)) return new List<Item> { new Item { Index = 0, Payload = payload } };
            if (payload.Count != 1)
                throw new BridgeException("InvalidRequest", "A drive_parameter_set payload with items carries only items; move hardwarePath, the drive object handle and parameters into each item.");
            if (!(payload["items"] is JArray array) || array.Count < 1 || array.Count > MaxItems)
                throw new BridgeException("InvalidRequest", "items must list 1.." + MaxItems + " drive objects, each a drive_parameter_set payload of its own.");
            var result = new List<Item>();
            var keys = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int index = 0; index < array.Count; index++)
            {
                string label = "items[" + index + "]";
                if (!(array[index] is JObject item) || item.Count == 0) throw new BridgeException("InvalidRequest", label + " must be a nonempty object.");
                if (item["items"] != null) throw new BridgeException("InvalidRequest", label + " cannot itself carry items.");
                if (item["hardwarePath"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace(item.Value<string>("hardwarePath")))
                    throw new BridgeException("InvalidRequest", label + ".hardwarePath must be the nonempty hardwarePath drive_observe reports.");
                try { DriveObjectRules.Handle(item); }
                catch (BridgeException error) { throw new BridgeException(error.Code, label + ": " + error.Message); }
                string key = DriveMotorDataRules.HandleKey(item);
                if (keys.TryGetValue(key, out int first))
                    throw new BridgeException("InvalidRequest", "items[" + first + "] and " + label + " name the same drive object; merge their parameters into one item. Nothing was written.");
                keys.Add(key, index);
                result.Add(new Item { Index = index, Label = label, Payload = item });
            }
            return result;
        }

        /// <summary>Refuses a batch in which two items resolve to one drive object although their payloads differ (another
        /// spelling of the hardware path, for example): their writes and side-effect snapshots would overlap.</summary>
        /// <param name="resolved">Per item in order: its index and the resolved identity key (hardware path and driveId).</param>
        internal static void RequireDistinctObjects(IReadOnlyList<(int Index, string Key)> resolved)
        {
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (index, key) in resolved)
            {
                if (seen.TryGetValue(key, out int first))
                    throw new BridgeException("InvalidRequest", "items[" + first + "] and items[" + index + "] resolve to the same drive object; merge their parameters into one item. Nothing was written.");
                seen.Add(key, index);
            }
        }

        /// <summary>The resolved identity key of a drive object: the hardware path and driveId of its identity.</summary>
        internal static string ObjectKey(JObject identity) => identity?.Value<string>("hardwarePath") + "#" + identity?.Value<string>("driveId");

        /// <summary>The label a write or readback refusal uses for one row: the parameter name, after items[n] in a batch.</summary>
        internal static string RowLabel(Item item, string name) => item.Label == null ? name : item.Label + " " + name;
    }
}
