#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of drive_observe's parameter sources and reference comparison and of the drive_parameter_copy change kind.
    /// No Startdrive types: the worker reads the drive objects and passes rows in the drive_observe shape.
    /// </summary>
    internal static class DriveMotorDataRules
    {
        /// <summary>
        /// Parameters compared when drive_observe gets a reference drive but no parameterNumbers: the SINAMICS motor data
        /// (p0300 motor type, p0301 motor code, p0304 rated voltage, p0305 rated current, p0307 rated power, p0310 rated
        /// frequency, p0311 rated speed, p0312 rated torque, p0314 pole pairs, p0316 torque constant, p0318 standstill current,
        /// p0322 maximum speed, p0323 maximum current, p0341 motor moment of inertia, p0342 inertia ratio, p0611 thermal time
        /// constant) and the controller settings (p1460/p1462 speed controller gain and integral time, p1715/p1717 current
        /// controller gain and integral time). A number a drive does not have is reported missing for that drive, never guessed.
        /// </summary>
        internal static readonly int[] DefaultNumbers = { 300, 301, 304, 305, 307, 310, 311, 312, 314, 316, 318, 322, 323, 341, 342, 611, 1460, 1462, 1715, 1717 };

        internal const string FromParameters = "Parameters", FromReadParameters = "ReadParameters";
        internal const int MaxCopyTargets = 32, MaxCopyParameters = 64;

        /// <summary>
        /// p0300 (motor type) and p0301 (motor code): writing either makes Startdrive recalculate the motor data set, so a copy
        /// that also writes motor data would read back recalculated values and fail into recovery. They are compared, never
        /// copy candidates, and drive_parameter_copy refuses them; set them alone with drive_parameter_set first.
        /// </summary>
        internal static readonly int[] RecalculatingNumbers = { 300, 301 };

        /// <summary>The parameter number of a SINAMICS name (p0305[0] gives 305), or null.</summary>
        internal static int? Number(string name)
        {
            var match = System.Text.RegularExpressions.Regex.Match(name ?? "", @"^[pr](\d{1,5})(?:\[\d+\])?$");
            return match.Success ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : (int?)null;
        }

        /// <summary>"p" for an adjustable parameter, "r" for a display parameter, from the SINAMICS name (p0305[0], r0305); null otherwise.</summary>
        internal static string Kind(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 2 || !char.IsDigit(name[1])) return null;
            return name[0] == 'p' ? "p" : name[0] == 'r' ? "r" : null;
        }

        /// <summary>
        /// Whether a parameter row is a candidate for an offline write: listed by DriveObject.Parameters, a p-parameter, a
        /// scalar value and not protected (DriveWriteRules). Openness exposes no per-parameter write access, so a candidate can
        /// still be refused by the native setter (for example while another parameter locks it); the change kinds then restore.
        /// </summary>
        internal static bool WriteCandidate(string name, string source, string valueKind, bool protectedNumber, out string reason)
        {
            string kind = Kind(name);
            reason = source != FromParameters ? "Read through DriveObject.ReadParameters only; Startdrive does not list it among the accessible parameters."
                : kind == "r" ? "A display (r) parameter is read-only."
                : kind == null ? "The parameter name is neither a p nor an r parameter."
                : valueKind != "scalar" ? "Only scalar values are written; BICO references and unavailable values are not."
                : protectedNumber ? "Safety Integrated, commissioning, reset, save, identification and telegram selection parameters need dedicated workflows."
                : null;
            return reason == null;
        }

        /// <summary>The nearest order number and firmware along self, parent, grandparent ... (paths and values in that order), each with the path it came from.</summary>
        internal static JObject NearestIdentity(IReadOnlyList<(string Path, string OrderNumber, string Firmware)> chain)
        {
            var result = new JObject { ["orderNumber"] = null, ["orderNumberSource"] = null, ["firmware"] = null, ["firmwareSource"] = null };
            foreach (var link in chain)
            {
                if (result["orderNumber"].Type == JTokenType.Null && !string.IsNullOrWhiteSpace(link.OrderNumber)) { result["orderNumber"] = link.OrderNumber; result["orderNumberSource"] = link.Path; }
                if (result["firmware"].Type == JTokenType.Null && !string.IsNullOrWhiteSpace(link.Firmware)) { result["firmware"] = link.Firmware; result["firmwareSource"] = link.Path; }
            }
            return result;
        }

        /// <summary>The key of one observed drive object: its hardware path and driveId (DO2, DO@0).</summary>
        internal static string Key(string hardwarePath, string driveId) => hardwarePath + "#" + driveId;

        /// <summary>The driveId a reference names, by the handle drive_observe reports.</summary>
        internal static string ReferenceKey(JObject reference)
        {
            if (reference == null) return null;
            if (!(reference["hardwarePath"]?.Type == JTokenType.String) || string.IsNullOrWhiteSpace(reference.Value<string>("hardwarePath")))
                throw new BridgeException("InvalidRequest", "reference needs the exact hardwarePath drive_observe reports.");
            string handle = DriveObjectRules.Handle(reference);
            if (reference.Count != 2) throw new BridgeException("InvalidRequest", "reference names exactly hardwarePath and one drive object handle.");
            return Key(reference.Value<string>("hardwarePath"), handle == DriveObjectRules.Number ? "DO" + reference.Value<long>(handle) : "DO@" + reference.Value<long>(handle));
        }

        /// <summary>
        /// Compares every observed drive object with the reference, parameter by parameter (exact name, so the array index,
        /// for example the motor data set, is part of the name). drives: [{ key, hardwarePath, driveId, parameters: [drive_observe
        /// parameter rows], sources: { name: { source, offlineWriteCandidate } }, complete }].
        /// </summary>
        internal static JObject Compare(IReadOnlyList<JObject> drives, string referenceKey, IReadOnlyCollection<int> numbers)
        {
            var reference = drives.FirstOrDefault(drive => drive.Value<string>("key") == referenceKey);
            var result = new JObject { ["reference"] = referenceKey, ["parameterNumbers"] = new JArray(numbers.OrderBy(n => n)) };
            if (reference == null)
            {
                result["status"] = "referenceNotObserved";
                result["reason"] = "The reference drive object is not among the observed rows: check its hardwarePath and handle, or observe it on this page (driveOffset).";
                result["drives"] = new JArray();
                return result;
            }
            var wanted = Rows(reference);
            var rows = new JArray(); int matching = 0, differing = 0, incomplete = 0;
            foreach (var drive in drives)
            {
                if (ReferenceEquals(drive, reference)) continue;
                var actual = Rows(drive);
                var differences = new JArray(); var missing = new JArray(); var extra = new JArray(); var unavailable = new JArray(); var copyable = new JArray();
                foreach (var pair in wanted.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!actual.TryGetValue(pair.Key, out var row)) { missing.Add(pair.Key); continue; }
                    var expected = pair.Value["value"]; var value = row["value"];
                    if (expected?.Value<string>("kind") != "scalar" || value?.Value<string>("kind") != "scalar") { unavailable.Add(pair.Key); continue; }
                    if (JToken.DeepEquals(expected, value)) continue;
                    bool candidate = drive["sources"]?[pair.Key]?.Value<bool?>("offlineWriteCandidate") == true
                        && Array.IndexOf(RecalculatingNumbers, Number(pair.Key) ?? -1) < 0;
                    differences.Add(new JObject { ["name"] = pair.Key, ["number"] = row["number"]?.DeepClone(), ["reference"] = expected.DeepClone(), ["value"] = value.DeepClone(),
                        ["offlineWriteCandidate"] = candidate });
                    if (candidate) copyable.Add(pair.Key);
                }
                foreach (var name in actual.Keys.Where(name => !wanted.ContainsKey(name)).OrderBy(name => name, StringComparer.Ordinal)) extra.Add(name);
                bool complete = drive.Value<bool?>("complete") != false && reference.Value<bool?>("complete") != false;
                string status = differences.Count == 0 && missing.Count == 0 && unavailable.Count == 0 ? (complete ? "matches" : "matchesObservedRows") : "differs";
                if (status == "matches") matching++; else if (status == "differs") differing++; else incomplete++;
                rows.Add(new JObject { ["key"] = drive["key"]?.DeepClone(), ["hardwarePath"] = drive["hardwarePath"]?.DeepClone(), ["driveId"] = drive["driveId"]?.DeepClone(),
                    ["status"] = status, ["differences"] = differences, ["missing"] = missing, ["onlyOnThisDrive"] = extra, ["notComparable"] = unavailable,
                    ["copyCandidates"] = copyable });
            }
            result["status"] = "compared";
            result["referenceComplete"] = reference.Value<bool?>("complete") != false;
            result["summary"] = new JObject { ["compared"] = rows.Count, ["matching"] = matching, ["differing"] = differing, ["matchingObservedRowsOnly"] = incomplete };
            result["drives"] = rows;
            result["basis"] = "Exact parameter name (with array index, such as the motor data set) and the drive_observe value object (CLR type and invariant text). copyCandidates are differing p-parameters of DriveObject.Parameters with scalar values outside the protected set; drive_parameter_copy writes them from the reference.";
            return result;
        }

        private static Dictionary<string, JObject> Rows(JObject drive)
        {
            var rows = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var row in (drive["parameters"] as JArray ?? new JArray()).OfType<JObject>())
            {
                string name = row.Value<string>("name");
                if (name != null && !rows.ContainsKey(name)) rows.Add(name, row);
            }
            return rows;
        }

        /// <summary>A drive object handle of the copy payload: hardwarePath and exactly one of driveObjectNumber or driveObjectIndex.</summary>
        internal static JObject CopyHandle(JToken token, string label)
        {
            var handle = token as JObject ?? throw new BridgeException("InvalidRequest", label + " must be an object with hardwarePath and driveObjectNumber or driveObjectIndex.");
            if (handle["hardwarePath"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace(handle.Value<string>("hardwarePath")) || handle.Value<string>("hardwarePath").Length > 4096)
                throw new BridgeException("InvalidRequest", label + ".hardwarePath must be the exact hardware path drive_observe reports.");
            DriveObjectRules.Handle(handle);
            if (handle.Count != 2) throw new BridgeException("InvalidRequest", label + " names exactly hardwarePath and one drive object handle.");
            return handle;
        }

        /// <summary>Checks the drive_parameter_copy payload shape: source, 1..64 distinct parameter names, 1..32 distinct targets other than the source.</summary>
        internal static (JObject Source, string[] Names, JObject[] Targets) CopyPayload(JObject payload)
        {
            if (payload == null || payload.Count != 3 || payload["source"] == null || payload["parameters"] == null || payload["targets"] == null)
                throw new BridgeException("InvalidRequest", "drive_parameter_copy needs exactly source, parameters and targets.");
            var source = CopyHandle(payload["source"], "source");
            var names = payload["parameters"] as JArray;
            if (names == null || names.Count == 0 || names.Count > MaxCopyParameters || names.Any(name => name.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)name) || ((string)name).Length > 256))
                throw new BridgeException("InvalidRequest", "parameters must list 1.." + MaxCopyParameters + " exact drive parameter names, such as p0305[0].");
            var list = names.Select(name => (string)name).ToArray();
            var duplicate = list.GroupBy(name => name, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null) throw new BridgeException("InvalidRequest", "Duplicate drive parameter: " + duplicate.Key);
            var notP = list.FirstOrDefault(name => Kind(name) != "p");
            if (notP != null) throw new BridgeException("ReadOnlyParameter", "Only adjustable p-parameters can be copied; " + notP + " is not one.");
            var recalculating = list.FirstOrDefault(name => Array.IndexOf(RecalculatingNumbers, Number(name) ?? -1) >= 0);
            if (recalculating != null)
                throw new BridgeException("InvalidRequest", recalculating + " (motor type or code) makes Startdrive recalculate the motor data; set it alone with drive_parameter_set first, then copy the remaining parameters.");
            var targets = payload["targets"] as JArray;
            if (targets == null || targets.Count == 0 || targets.Count > MaxCopyTargets) throw new BridgeException("InvalidRequest", "targets must list 1.." + MaxCopyTargets + " drive objects.");
            var handles = targets.Select((token, i) => CopyHandle(token, "targets[" + i + "]")).ToArray();
            var keys = new HashSet<string>(StringComparer.Ordinal) { HandleKey(source) };
            for (int i = 0; i < handles.Length; i++)
                if (!keys.Add(HandleKey(handles[i])))
                    throw new BridgeException("InvalidRequest", "targets[" + i + "] repeats the source or another target.");
            return (source, list, handles);
        }

        internal static string HandleKey(JObject handle)
        {
            string name = DriveObjectRules.Handle(handle);
            return handle.Value<string>("hardwarePath") + "#" + (name == DriveObjectRules.Number ? "DO" : "DO@") + handle.Value<long>(name);
        }

        /// <summary>
        /// One planned copy row: "write" when the target differs, "unchanged" when it already equals the source value object.
        /// Refuses a source or target value that is not scalar (BICO or unavailable), so nothing is half planned.
        /// </summary>
        internal static string CopyStatus(string name, JObject sourceValue, JObject targetValue)
        {
            if (sourceValue?.Value<string>("kind") != "scalar")
                throw new BridgeException("UnsupportedParameterValue", "The source value of " + name + " is not a scalar; BICO interconnections and unavailable values are not copied.");
            if (targetValue?.Value<string>("kind") != "scalar")
                throw new BridgeException("UnsupportedParameterValue", "The target value of " + name + " is not a scalar; BICO interconnections and unavailable values are not copied.");
            return JToken.DeepEquals(sourceValue, targetValue) ? "unchanged" : "write";
        }
    }
}
