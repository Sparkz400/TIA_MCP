#nullable disable
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>Pure row rules of device_inventory's capture (no Siemens types, so they are tested offline).</summary>
    internal static class DeviceInventoryRules
    {
        /// <summary>The inventory kind of one device item from its classification text and built-in flag.</summary>
        internal static string Kind(string classification, bool builtIn) =>
            classification == "CPU" ? "cpu" : classification == "HM" ? "headModule" : builtIn ? "builtIn" : "module";

        /// <summary>
        /// The identity of a row above the 96 KiB row bound with every configured field marked readError. The capture used to
        /// stop at such a row, which hid every later item; now only that row's fields are missing, with a reason.
        /// </summary>
        internal static JObject OversizedRow(JObject row)
        {
            var fields = new JObject();
            foreach (var property in (row["configured"] as JObject ?? new JObject()).Properties())
                fields[property.Name] = new JObject { ["value"] = null, ["state"] = "readError",
                    ["source"] = property.Value?["source"]?.Type == JTokenType.String ? property.Value.Value<string>("source") : row.Value<string>("path"),
                    ["reason"] = "The row exceeded the 96 KiB row bound; read this item with hardware_inspect." };
            var result = new JObject();
            foreach (string key in new[] { "rowId", "name", "deviceName", "kind", "path", "parentPath", "projectPath", "canonicalPath" })
                if (row[key] != null) result[key] = row[key].DeepClone();
            result["configured"] = fields;
            return result;
        }
    }
}
