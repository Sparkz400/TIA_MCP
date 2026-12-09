#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // Pure rules of drive_safety_checksum_recalculate, kept apart from the Startdrive calls so they run offline.
    //
    // The public V21 Startdrive surface this kind uses, pinned from the installed Siemens.Engineering.Startdrive.xml
    // (docs/verification/drive-safety-checksum-20261208.md):
    //   DriveFunctionInterface.SafetyCommissioning : SafetyCommissioning   ("Execute CRC Calculation for 3rd Gen Drives")
    //   bool SafetyCommissioning.UpdateCheckSums()                         ("Perform CRC Calculation for all 3rd Gen Drives")
    // The kind recalculates the offline Safety Integrated checksums Startdrive keeps for already configured safety
    // parameters. It never writes a parameter, configures, commissions, accepts or validates a safety function, never
    // compiles a PLC or its safety program and never downloads. A calculated checksum is not a validated safety function.
    internal static class DriveSafetyChecksumRules
    {
        internal const string Kind = "drive_safety_checksum_recalculate";
        internal const string EmptyAcknowledged = "emptyAcknowledged";
        internal const int MaxItems = 32;

        // The parameters whose change is the expected checksum state, each pinned by its Startdrive parameter text on a G220 V6.6,
        // an S210 V6.4 and an S200 V6.5 (native read of 9 December 2026, docs/verification/drive-safety-checksum-20261208.md):
        // r9728/p9729 actual/reference checksum of the safety function configuration, r9794/p9795 of the safety enable, r9796/p9797
        // of the PROFIsafe addresses, r9798/p9799 of the drive configuration, r9828/p9829, r9894/p9895, r9896/p9897 and r9898/p9899
        // the same for channel B, r10098/p10099 and r10198/p10199 of the device-specific parameters (channels A and B), and the
        // change control r9780 (checksum), r9781 (time stamp days) and r9782 (time stamp milliseconds).
        // Every other parameter of every drive object of a touched container must read the same before and after.
        private static readonly int[] ChecksumNumbers = { 9728, 9729, 9780, 9781, 9782, 9794, 9795, 9796, 9797, 9798, 9799, 9828, 9829, 9894, 9895, 9896, 9897, 9898, 9899, 10098, 10099, 10198, 10199 };

        /// <summary>One drive object of the payload.</summary>
        internal sealed class Row
        {
            internal int Index; internal JObject Handle; internal string Label;
        }

        internal static string FingerprintScope =>
            " drive_safety_checksum_recalculate additionally covers every target drive object's identity (hardware path, driveId, drive object count of its container, order number, firmware and parameter count), the type identifier of its hardware item, whether it exposes DriveFunctionInterface.FunctionInUse and SafetyCommissioning and a SHA-256 of all its parameter values.";

        /// <summary>The preview warnings: a recalculation, never commissioning, acceptance or validation.</summary>
        internal static string[] Warnings => new[]
        {
            "Recalculation only: Startdrive's SafetyCommissioning.UpdateCheckSums() recalculates the offline Safety Integrated checksums of the drive objects' already configured safety parameters. It does not configure, commission, accept or validate any safety function, writes no parameter, compiles no PLC or safety program and downloads nothing. A recalculated checksum is not a validated safety function: the safety acceptance test of the machine stays with the person responsible for it.",
            "Apply creates the recovery checkpoint first, calls UpdateCheckSums() once per eligible drive object (in row order, stopping at the first failure), reads every parameter of every drive object of the touched containers before and after, and fails when anything other than the checksum state changed, when Startdrive returns false or throws, or when the service is gone. A failed apply needs change_restore from the checkpoint. Offline project only; apply takes compile=false (Startdrive drives have no compiler and a project compile would compile the safety program).",
        };

        /// <summary>The single form or items (1..32), every row checked before anything is resolved. emptyAcknowledged admits a selection without eligible drive object.</summary>
        internal static List<Row> Parse(JObject payload, out bool emptyAcknowledged)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            var flag = payload[EmptyAcknowledged];
            if (flag != null && flag.Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", EmptyAcknowledged + " must be true or false.");
            emptyAcknowledged = flag != null && flag.Value<bool>();
            var rows = new List<Row>();
            if (payload["items"] != null)
            {
                if (payload.Properties().Any(property => property.Name != "items" && property.Name != EmptyAcknowledged))
                    throw new BridgeException("InvalidRequest", "Beside items the payload carries only " + EmptyAcknowledged + "; each item names its own drive object.");
                var items = payload["items"] as JArray;
                if (items == null || items.Count == 0 || items.Count > MaxItems) throw new BridgeException("InvalidRequest", "items must list 1.." + MaxItems + " drive objects.");
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i] as JObject ?? throw new BridgeException("InvalidRequest", "items[" + i + "] must be an object.");
                    rows.Add(ParseRow(item, i, "items[" + i + "]", false));
                }
            }
            else rows.Add(ParseRow(payload, 0, "payload", true));
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (seen.TryGetValue(row.Label, out int first))
                    throw new BridgeException("InvalidRequest", "items[" + first + "] and items[" + row.Index + "] name the same drive object; nothing was recalculated.");
                seen.Add(row.Label, row.Index);
            }
            return rows;
        }

        private static Row ParseRow(JObject item, int index, string label, bool single)
        {
            var allowed = new List<string> { "hardwarePath", DriveObjectRules.Number, DriveObjectRules.Index };
            if (single) allowed.Add(EmptyAcknowledged);
            var extra = item.Properties().Select(property => property.Name).Where(name => !allowed.Contains(name)).ToList();
            if (extra.Count > 0)
                throw new BridgeException("InvalidRequest", label + " has unknown fields: " + string.Join(", ", extra) + ". Allowed: " + string.Join(", ", allowed) + (single ? "" : "; " + EmptyAcknowledged + " stays beside items") + ".");
            string handle;
            try { handle = DriveObjectRules.Handle(item); }
            catch (BridgeException error) { throw new BridgeException(error.Code, label + ": " + error.Message); }
            var path = item["hardwarePath"];
            if (path?.Type != JTokenType.String || string.IsNullOrWhiteSpace(path.Value<string>()) || path.Value<string>().Length > 4096)
                throw new BridgeException("InvalidRequest", label + ".hardwarePath must be the nonblank hardwarePath drive_observe reports.");
            var row = new Row { Index = index, Handle = new JObject { ["hardwarePath"] = path.Value<string>(), [handle] = item[handle].DeepClone() } };
            row.Label = DriveMotorDataRules.HandleKey(row.Handle);
            return row;
        }

        /// <summary>Why a resolved drive object is not eligible (null when it is): no DriveFunctionInterface, not a third-generation
        /// drive object (no FunctionInUse), no SafetyCommissioning, or the native refusal reading them.</summary>
        /// <remarks>SafetyCommissioning is read only on drive objects whose DriveFunctionInterface exposes FunctionInUse, the other
        /// member the Startdrive XML documents "for 3rd Gen Drives" (G220, S200, S210 and the S220 control unit, natively 8 December
        /// 2026). A SINAMICS G120C PN 4.7.14 answers SafetyCommissioning with an object, and twice the owned TIA process ended
        /// during or seconds after a preview that read it (cause not established, other runs also lost TIA; docs/verification/drive-safety-checksum-20261208.md);
        /// so it is never asked.</remarks>
        internal static string Ineligible(bool functionInterface, bool thirdGeneration, bool safetyCommissioning, string nativeError)
        {
            if (nativeError != null) return "Startdrive refuses reading the drive object's safety commissioning service: " + nativeError;
            if (!functionInterface) return "The drive object exposes no Startdrive DriveFunctionInterface service.";
            if (!thirdGeneration) return "The drive object is not a third-generation SINAMICS drive object (its DriveFunctionInterface exposes no FunctionInUse), so SafetyCommissioning is not read; Startdrive documents the checksum calculation for third-generation drives only.";
            if (!safetyCommissioning) return "The drive object's DriveFunctionInterface exposes no SafetyCommissioning (Startdrive offers it for third-generation drives only).";
            return null;
        }

        /// <summary>A selection without eligible drive object refuses (UnsupportedCapability with every row's reason) unless emptyAcknowledged admits it.</summary>
        internal static void RequireEligible(IReadOnlyList<(string Label, string Reason)> rows, bool emptyAcknowledged)
        {
            if (rows.Any(row => row.Reason == null) || emptyAcknowledged) return;
            throw new BridgeException("UnsupportedCapability", "No selected drive object can recalculate Safety Integrated checksums: "
                + string.Join("; ", rows.Take(8).Select(row => row.Label + ": " + row.Reason)) + ". Set " + EmptyAcknowledged + ": true to accept a selection without eligible drive object. Nothing was recalculated.",
                new JObject { ["rows"] = new JArray(rows.Select(row => new JObject { ["target"] = row.Label, ["reason"] = row.Reason })) });
        }

        /// <summary>The row status after the native call: recalculated only for a native true.</summary>
        internal static string Outcome(bool? native, string error) => error != null ? "exception" : native == true ? "recalculated" : native == false ? "returnedFalse" : "serviceMissing";

        /// <summary>The exception of a native call for the journal: its type and message, bounded, with absolute paths replaced.</summary>
        internal static string FailureText(string type, string message)
        {
            string text = Regex.Replace(message ?? "", @"(?i)\b[a-z]:\\[^\s""'<>|]*|\\\\[^\s""'<>|]+", "<path>");
            text = (type ?? "Exception") + ": " + text.Trim();
            return text.Length <= 512 ? text : text.Substring(0, 512);
        }

        /// <summary>True for a parameter whose change is the expected checksum state (by number, any index).</summary>
        internal static bool ChecksumState(string name) => Number(name) is int number && Array.IndexOf(ChecksumNumbers, number) >= 0;

        internal static IReadOnlyList<int> ChecksumParameterNumbers => ChecksumNumbers;

        /// <summary>The scalar names the preview reads as checksum-state evidence: each checksum number as p and r parameter.</summary>
        internal static IEnumerable<string> ChecksumStateNames => ChecksumNumbers.SelectMany(number => new[] { "r" + number, "p" + number });

        private static int? Number(string name)
        {
            var match = Regex.Match(name ?? "", @"^[pr](\d+)");
            return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : (int?)null;
        }

        /// <summary>The before/after comparison of one drive object's parameters: checksum-state changes, any other change
        /// (unexpected), and whether both reads were complete. Bounded lists; the counts are exact.</summary>
        internal static JObject Compare(string target, IReadOnlyDictionary<string, JToken> before, IReadOnlyDictionary<string, JToken> after, bool complete, int cap = 200)
        {
            var checksum = new JArray(); var unexpected = new JArray(); int checksumCount = 0, unexpectedCount = 0;
            foreach (string name in before.Keys.Union(after.Keys).OrderBy(key => key, StringComparer.Ordinal))
            {
                before.TryGetValue(name, out var x); after.TryGetValue(name, out var y);
                if (JToken.DeepEquals(x, y)) continue;
                var row = new JObject { ["name"] = name, ["before"] = x?.DeepClone(), ["after"] = y?.DeepClone(), ["change"] = x == null ? "added" : y == null ? "removed" : "changed" };
                if (ChecksumState(name) && x != null && y != null) { if (++checksumCount <= cap) checksum.Add(row); }
                else if (++unexpectedCount <= cap) unexpected.Add(row);
            }
            return new JObject { ["target"] = target, ["complete"] = complete, ["parameterCountBefore"] = before.Count, ["parameterCountAfter"] = after.Count,
                ["checksumChangedCount"] = checksumCount, ["checksumChanged"] = checksum, ["unexpectedChangedCount"] = unexpectedCount, ["unexpectedChanged"] = unexpected };
        }

        /// <summary>Fails the change when a comparison is incomplete or shows a change outside the checksum state.</summary>
        internal static void RequireOnlyChecksumChanges(IReadOnlyList<JObject> comparisons)
        {
            var incomplete = comparisons.Where(c => c.Value<bool>("complete") != true).Select(c => c.Value<string>("target")).ToList();
            if (incomplete.Count > 0)
                throw new BridgeException("MutationVerificationFailed", "The parameters of " + string.Join(", ", incomplete.Take(8)) + " could not be read completely before and after the recalculation, so it cannot be shown that nothing but the checksum state changed. Restore the checkpoint (change_restore) before further changes.");
            var changed = comparisons.Where(c => c.Value<int>("unexpectedChangedCount") > 0).ToList();
            if (changed.Count > 0)
                throw new BridgeException("MutationVerificationFailed", "The checksum recalculation changed parameters outside the checksum state: "
                    + string.Join("; ", changed.Take(4).Select(c => c.Value<string>("target") + " " + string.Join(", ", ((JArray)c["unexpectedChanged"]).Take(8).Select(r => r.Value<string>("name")))))
                    + ". Restore the checkpoint (change_restore) before further changes.");
        }

        /// <summary>Fails the change unless every eligible row reported a native true.</summary>
        internal static void RequireRecalculated(JArray rows)
        {
            var failed = rows.OfType<JObject>().Where(row => row.Value<bool>("eligible") && row.Value<string>("outcome") != "recalculated").ToList();
            if (failed.Count == 0) return;
            var first = failed[0];
            throw new BridgeException("SafetyChecksumNotRecalculated", first.Value<string>("target") + ": " + Describe(first.Value<string>("outcome"), first.Value<string>("error"))
                + (failed.Count > 1 ? " (" + (failed.Count - 1) + " more row(s) not recalculated)" : "") + ". Rows before it may already be recalculated. Restore the checkpoint (change_restore) before further changes.",
                new JObject { ["rows"] = rows.DeepClone(), ["recovery"] = "change_restore with this changeId and previewHash restores the project from the checkpoint archive created before the first native call." });
        }

        private static string Describe(string outcome, string error)
        {
            switch (outcome)
            {
                case "returnedFalse": return "Startdrive's SafetyCommissioning.UpdateCheckSums() returned false";
                case "exception": return "SafetyCommissioning.UpdateCheckSums() failed (" + error + ")";
                case "serviceMissing": return "the drive object no longer exposes SafetyCommissioning although the preview did";
                case "notAttempted": return "not attempted after an earlier row failed";
                default: return "not recalculated (" + outcome + ")";
            }
        }

        /// <summary>SHA-256 over the parameter values sorted by name, for the change fingerprint.</summary>
        internal static string ParameterHash(IReadOnlyDictionary<string, JToken> values, bool complete)
        {
            var builder = new StringBuilder(complete ? "complete\n" : "incomplete\n");
            foreach (var pair in values.OrderBy(p => p.Key, StringComparer.Ordinal))
                builder.Append(pair.Key).Append('=').Append(pair.Value == null ? "null" : pair.Value.ToString(Formatting.None)).Append('\n');
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(builder.ToString())).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }
    }
}
