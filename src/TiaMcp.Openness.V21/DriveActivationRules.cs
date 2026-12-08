#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // Pure rules of drive_activation_set and drive_function_in_use_set, kept apart from the Startdrive calls so they run offline.
    //
    // The public V21 Startdrive surface these kinds use, pinned from the installed Siemens.Engineering.Startdrive.xml and the
    // assembly metadata (Siemens.Engineering.Startdrive 21.0.0.0, docs/verification/drive-activation-20261208.md):
    //   DriveFunctionInterface.DriveObjectFunctions.DriveObjectActivation
    //     ActivationState : DriveObjectActivationState (get only), IsActive : bool (get only),
    //     bool ChangeActivationState(DriveObjectActivationState)
    //   DriveObjectActivationState { Deactivate = 0, Activate = 1, DeactivateAndNotPresent = 2 }
    //   DriveFunctionInterface.FunctionInUse ("configure FIU for 3rd Gen Drives")
    //     bool Activate(FunctionKeys), bool Deactivate(FunctionKeys), bool SetSIAxisType(RotaryLinearFlag)
    //   FunctionKeys { BasicPositioner = 0, TechnologyController = 1 }
    // FunctionInUse has no state member; the function state is read from the parameter Startdrive adds with the function
    // (FunctionIndicator). SetSIAxisType sets a Safety Integrated axis type and is never called.
    internal static class DriveActivationRules
    {
        internal const string ActivationKind = "drive_activation_set", FunctionKind = "drive_function_in_use_set";
        internal const string Acknowledgement = "acknowledgeCommissioningEffect";
        internal const int MaxItems = 32;

        /// <summary>Payload state to the native DriveObjectActivationState name.</summary>
        internal static readonly IReadOnlyDictionary<string, string> ActivationStates = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["active"] = "Activate", ["inactive"] = "Deactivate", ["deactivatedAndNotPresent"] = "DeactivateAndNotPresent",
        };

        /// <summary>The FunctionKeys members of V21, in enum order. Nothing else is guessed.</summary>
        internal static readonly string[] Functions = { "BasicPositioner", "TechnologyController" };

        private static readonly string[] FunctionStates = { "active", "inactive" };

        // Names that denote Safety Integrated functions or settings; they belong to the safety workflows, never to this kind.
        private static readonly string[] SafetyWords = { "safety", "safe", "si", "sto", "ss1", "ss2", "sos", "sls", "ssm", "sdi", "sbc", "sbt", "sam", "sp", "slp", "sca", "siaxistype" };

        /// <summary>One drive object (activation) or one function of one drive object (function in use) of the payload.</summary>
        internal sealed class Row
        {
            internal int Index; internal JObject Handle; internal string State, ExpectedState, Function, Label;
        }

        /// <summary>The payload state for a native DriveObjectActivationState name; null for a name V21 does not declare.</summary>
        internal static string StateOf(string nativeName) => ActivationStates.FirstOrDefault(pair => pair.Value == nativeName).Key;

        internal static string FingerprintScope(string kind) => kind == ActivationKind
            ? " drive_activation_set additionally covers every target drive object's identity (hardware path, driveId, drive object count of its container, order number, firmware and parameter count) and the activation state of every drive object of every touched container."
            : " drive_function_in_use_set additionally covers every target drive object's identity (hardware path, driveId, drive object count of its container, order number, firmware and parameter count) and each row's function state with its indicator parameter value.";

        /// <summary>The preview warnings: a commissioning effect, never a safety verification, and what deactivation can remove.</summary>
        internal static string[] Warnings(string kind) => kind == ActivationKind
            ? new[]
            {
                "Commissioning effect: changes whether Startdrive treats the drive objects as active. It does not verify machine safety and produces no motion; acknowledgeCommissioningEffect records that the person requested it.",
                "Deactivation is not without effect: a deactivated drive object can drop out of the device compile and its telegrams out of the PLC's I/O view. affectedDriveObjects lists every drive object of the touched containers; apply reads every activation state back, lists the drive objects whose state changed although no row targets them (cascade) and each target's telegrams before and after. The mandatory device compile validates the result. Offline project only: no online activation, download or RAM-to-ROM.",
            }
            : new[]
            {
                "Commissioning effect: activates or deactivates a Startdrive function in use (FunctionKeys) on the drive objects. It does not verify machine safety and produces no motion; a routine that moves an axis with the function needs its own motion admission.",
                "Startdrive recalculates and can reset dependent parameters; FunctionInUse does not list them in advance. Apply reads each function's state back from its indicator parameter, records every other parameter whose value changed (readbacks role drive-function-side-effects) and fails, requiring checkpoint recovery, when a Safety Integrated parameter changed. Offline project only: no online write, download or RAM-to-ROM.",
            };

        /// <summary>The single form or items (1..32), every row checked before anything is resolved.</summary>
        internal static List<Row> Parse(string kind, JObject payload)
        {
            bool function = kind == FunctionKind;
            if (!function && kind != ActivationKind) throw new BridgeException("InvalidRequest", "Unknown drive activation kind: " + kind);
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            var ack = payload[Acknowledgement];
            if (ack?.Type != JTokenType.Boolean || !ack.Value<bool>())
                throw new BridgeException("InvalidRequest", Acknowledgement + " must be true: " + (function ? "activating or deactivating a drive function" : "changing a drive object's activation state")
                    + " is a commissioning change. It does not verify machine safety and produces no motion; nothing was written.");
            var rows = new List<Row>();
            if (payload["items"] != null)
            {
                if (payload.Properties().Any(property => property.Name != "items" && property.Name != Acknowledgement))
                    throw new BridgeException("InvalidRequest", "Beside items the payload carries only " + Acknowledgement + "; each item names its own drive object.");
                var items = payload["items"] as JArray;
                if (items == null || items.Count == 0 || items.Count > MaxItems) throw new BridgeException("InvalidRequest", "items must list 1.." + MaxItems + " drive objects.");
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i] as JObject ?? throw new BridgeException("InvalidRequest", "items[" + i + "] must be an object.");
                    rows.Add(ParseRow(item, function, i, "items[" + i + "]", false));
                }
            }
            else rows.Add(ParseRow(payload, function, 0, "payload", true));
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                string key = Key(row);
                if (seen.TryGetValue(key, out int first))
                    throw new BridgeException("InvalidRequest", "items[" + first + "] and items[" + row.Index + "] name the same " + (function ? "function of the same drive object" : "drive object") + "; nothing was written.");
                seen.Add(key, row.Index);
            }
            return rows;
        }

        private static Row ParseRow(JObject item, bool function, int index, string label, bool single)
        {
            string handle = DriveObjectRules.Handle(item);
            var allowed = new List<string> { "hardwarePath", handle, "state", "expectedState" };
            if (function) allowed.Add("function");
            if (single) allowed.Add(Acknowledgement);
            var extra = item.Properties().Select(property => property.Name).Where(name => !allowed.Contains(name)).ToList();
            if (extra.Count > 0)
                throw new BridgeException("InvalidRequest", label + " has unknown fields: " + string.Join(", ", extra) + ". Allowed: " + string.Join(", ", allowed) + (single ? "" : "; " + Acknowledgement + " stays beside items") + ".");
            var path = item["hardwarePath"];
            if (path?.Type != JTokenType.String || string.IsNullOrWhiteSpace(path.Value<string>()) || path.Value<string>().Length > 4096)
                throw new BridgeException("InvalidRequest", label + ".hardwarePath must be the nonblank hardwarePath drive_observe reports.");
            var states = function ? FunctionStates : ActivationStates.Keys.ToArray();
            string state = State(item, "state", states, label), expected = item["expectedState"] == null ? null : State(item, "expectedState", states, label);
            var row = new Row { Index = index, State = state, ExpectedState = expected,
                Handle = new JObject { ["hardwarePath"] = path.Value<string>(), [handle] = item[handle].DeepClone() } };
            if (function) row.Function = Function(item["function"], label);
            row.Label = DriveMotorDataRules.HandleKey(row.Handle) + (function ? " " + row.Function : "");
            return row;
        }

        private static string State(JObject item, string name, string[] states, string label)
        {
            var token = item[name];
            if (token?.Type != JTokenType.String || Array.IndexOf(states, token.Value<string>()) < 0)
                throw new BridgeException("InvalidRequest", label + "." + name + " must be one of " + string.Join(", ", states) + ".");
            return token.Value<string>();
        }

        /// <summary>A FunctionKeys name of V21. A Safety Integrated name refuses as a safety boundary, any other unknown name as unsupported.</summary>
        internal static string Function(JToken token, string label = "payload")
        {
            if (token?.Type != JTokenType.String || string.IsNullOrWhiteSpace(token.Value<string>()))
                throw new BridgeException("InvalidRequest", label + ".function must name a Startdrive FunctionKeys member: " + string.Join(", ", Functions) + ".");
            string name = token.Value<string>();
            if (Array.IndexOf(Functions, name) >= 0) return name;
            if (IsSafetyName(name))
                throw new BridgeException("SafetyBoundary", "Safety Integrated functions are configured through the safety workflows, never through " + FunctionKind + ": " + name + ". Nothing was written.");
            throw new BridgeException("UnsupportedCapability", "The installed V21 Startdrive FunctionKeys enum exposes only " + string.Join(" and ", Functions) + "; " + name + " is not a function Openness can activate. Nothing was written.");
        }

        /// <summary>True for a name made of Safety Integrated words (Safety*, SI*, STO, SS1, SLS, ...), split at case changes, digits' ends, '_' and '-'.</summary>
        internal static bool IsSafetyName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string lower = name.ToLowerInvariant();
            if (lower.Contains("safe") || lower.Contains("siaxis")) return true;
            var words = new List<string>(); var current = new System.Text.StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool split = c == '_' || c == '-' || c == ' ' || (i > 0 && char.IsUpper(c) && char.IsLower(name[i - 1]));
                if (split && current.Length > 0) { words.Add(current.ToString().ToLowerInvariant()); current.Clear(); }
                if (c != '_' && c != '-' && c != ' ') current.Append(c);
            }
            if (current.Length > 0) words.Add(current.ToString().ToLowerInvariant());
            return words.Any(word => Array.IndexOf(SafetyWords, word) >= 0);
        }

        internal static string Key(Row row) => DriveMotorDataRules.HandleKey(row.Handle) + (row.Function == null ? "" : "#" + row.Function);

        /// <summary>write, or unchanged when the object already has the requested state. A stale expectedState refuses
        /// (ExpectedValueMismatch at prepare, PreviewStale at apply); an unreadable state refuses as unsupported.</summary>
        internal static string Status(Row row, string current, bool apply)
        {
            if (current == null)
                throw new BridgeException("UnsupportedCapability", row.Label + ": Startdrive does not report a readable " + (row.Function == null ? "activation state" : "function state") + " for this drive object, so the change could not be verified. Nothing was written.");
            if (row.ExpectedState != null && row.ExpectedState != current)
                throw new BridgeException(apply ? "PreviewStale" : "ExpectedValueMismatch", row.Label + " is " + current + ", not the expected " + row.ExpectedState + "; nothing was written.");
            return current == row.State ? "unchanged" : "write";
        }

        /// <summary>A change that writes nothing is refused rather than checkpointed.</summary>
        internal static void RequireSomeWrite(IEnumerable<string> statuses)
        {
            if (!statuses.Contains("write")) throw new BridgeException("InvalidRequest", "Every drive object already has the requested state; nothing would change.");
        }

        /// <summary>Drive objects (by key) whose state differs between the two reads although no row targets them: the cascade
        /// Startdrive applied. A key present on one side only is listed as added or removed.</summary>
        internal static JArray Cascade(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after, ISet<string> targets)
        {
            var result = new JArray();
            foreach (string key in before.Keys.Union(after.Keys).OrderBy(key => key, StringComparer.Ordinal))
            {
                if (targets.Contains(key)) continue;
                before.TryGetValue(key, out string x); after.TryGetValue(key, out string y);
                if (x == y) continue;
                result.Add(new JObject { ["driveObject"] = key, ["before"] = DriveObjectRules.Text(x), ["after"] = DriveObjectRules.Text(y), ["change"] = x == null ? "added" : y == null ? "removed" : "changed" });
            }
            return result;
        }

        /// <summary>The readback of every row: its state after the writes must equal the requested state, else the change fails
        /// and needs checkpoint recovery.</summary>
        internal static JArray Verify(IReadOnlyList<Row> rows, IReadOnlyList<string> before, IReadOnlyList<string> after)
        {
            var result = new JArray();
            for (int i = 0; i < rows.Count; i++)
            {
                if (after[i] != rows[i].State)
                    throw new BridgeException("MutationVerificationFailed", rows[i].Label + " reads back " + (after[i] ?? "unreadable") + " after the write, not " + rows[i].State + " (before: " + (before[i] ?? "unreadable") + "). Restore the checkpoint before further changes.");
                result.Add(new JObject { ["target"] = rows[i].Label, ["before"] = DriveObjectRules.Text(before[i]), ["after"] = DriveObjectRules.Text(after[i]) });
            }
            return result;
        }

        // FunctionInUse has no state member. Natively (8 December 2026, G220 V6.6, S210 V6.4, S200 V6.5) Startdrive adds a
        // function's parameters to DriveObject.Parameters when it activates the function and keeps them listed without a
        // value (null) after Deactivate: the basic positioner's p2571 (maximum velocity) and the technology controller's
        // p2201 (fixed value 1). A function is in use exactly when its indicator parameter is listed with a readable value.
        private static readonly Dictionary<string, string> FunctionIndicators = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BasicPositioner"] = "p2571", ["TechnologyController"] = "p2201",
        };

        /// <summary>The DriveObject.Parameters name whose readable value marks the function as in use; null for an unknown function.</summary>
        internal static string FunctionIndicator(string function) => FunctionIndicators.TryGetValue(function ?? "", out string name) ? name : null;

        /// <summary>active when the indicator parameter is listed with a value, inactive when it is missing or has none.</summary>
        internal static string FunctionStateOf(bool listed, object value) => listed && value != null ? "active" : "inactive";

        /// <summary>Safety Integrated parameters (p/r9300..10999) whose value differs between the two snapshots.</summary>
        internal static List<string> SafetyChanges(IReadOnlyDictionary<string, JToken> before, IReadOnlyDictionary<string, JToken> after)
        {
            var result = new List<string>();
            foreach (string name in before.Keys.Union(after.Keys).OrderBy(key => key, StringComparer.Ordinal))
            {
                var match = System.Text.RegularExpressions.Regex.Match(name, @"^[pr](\d+)");
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out int number) || number < 9300 || number > 10999) continue;
                before.TryGetValue(name, out var x); after.TryGetValue(name, out var y);
                if (!JToken.DeepEquals(x, y)) result.Add(name);
            }
            return result;
        }

        /// <summary>Drive objects of the same container as a target that the preview names as possibly affected.</summary>
        internal static JArray Affected(IEnumerable<(string Key, string State, bool Target)> objects) =>
            new JArray(objects.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => new JObject { ["driveObject"] = o.Key, ["state"] = DriveObjectRules.Text(o.State), ["target"] = o.Target }));
    }
}
