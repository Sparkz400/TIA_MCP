#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // Online access to SINAMICS drives (drive_online_*): every decision that needs no Siemens type, so each is unit-tested
    // offline. The worker (OpennessSession.DriveOnline.cs) only resolves objects, goes online and offline and reads.
    internal static class DriveOnlineRules
    {
        internal const int MaxNames = 64, MaxNumbers = 64, MaxDriveObjects = 64, MaxNameLength = 256;

        /// <summary>The device name the caller expects must equal the project's name of the drive's device.</summary>
        internal static void RequireDeviceName(string expected, string actual)
        {
            if (string.IsNullOrWhiteSpace(expected))
                throw new BridgeException("InvalidRequest", "expectedDeviceName (the drive device's name in the project, as drive_online_targets reports it) is required.");
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
                throw new BridgeException("TargetMismatch", "expectedDeviceName " + expected + " is not the name of the selected drive's device (" + (actual ?? "unreadable") + "). Nothing went online.");
        }

        internal sealed class Selection
        {
            internal readonly List<string> Names = new List<string>();
            internal readonly SortedSet<int> Numbers = new SortedSet<int>();
            /// <summary>Online drive object numbers to read; null reads every online drive object.</summary>
            internal SortedSet<int> DriveObjects;
        }

        /// <summary>What drive_online_read reads: exact parameter names and/or parameter numbers (every index of each), never
        /// every parameter of a drive, optionally limited to some online drive object numbers.</summary>
        internal static Selection ParameterSelection(JObject args)
        {
            var selection = new Selection();
            foreach (var token in Array(args, "parameterNames", MaxNames))
            {
                string name = token.Type == JTokenType.String ? token.Value<string>() : null;
                if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || name.Trim() != name)
                    throw new BridgeException("InvalidRequest", "parameterNames holds exact parameter names such as p1121 or r0021[0] (1.." + MaxNameLength + " characters, no surrounding blanks).");
                if (selection.Names.Contains(name, StringComparer.Ordinal)) throw new BridgeException("InvalidRequest", "Duplicate parameter name: " + name);
                selection.Names.Add(name);
            }
            foreach (int number in Integers(args, "parameterNumbers", MaxNumbers))
                if (!selection.Numbers.Add(number)) throw new BridgeException("InvalidRequest", "Duplicate parameter number: " + number);
            if (selection.Names.Count == 0 && selection.Numbers.Count == 0)
                throw new BridgeException("InvalidRequest", "Name parameterNames or parameterNumbers (1.." + MaxNames + " each); an online read never reads every parameter of a drive.");
            if (args["driveObjectNumbers"] != null && args["driveObjectNumbers"].Type != JTokenType.Null)
            {
                selection.DriveObjects = new SortedSet<int>();
                foreach (int number in Integers(args, "driveObjectNumbers", MaxDriveObjects))
                    if (!selection.DriveObjects.Add(number)) throw new BridgeException("InvalidRequest", "Duplicate drive object number: " + number);
                if (selection.DriveObjects.Count == 0) throw new BridgeException("InvalidRequest", "driveObjectNumbers, when given, names 1.." + MaxDriveObjects + " online drive object numbers.");
            }
            return selection;
        }

        private static IEnumerable<JToken> Array(JObject args, string name, int max)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null) return Enumerable.Empty<JToken>();
            if (!(token is JArray array) || array.Count > max) throw new BridgeException("InvalidRequest", name + " must be an array of at most " + max + " entries.");
            return array;
        }

        private static IEnumerable<int> Integers(JObject args, string name, int max)
        {
            foreach (var token in Array(args, name, max))
            {
                if (token.Type != JTokenType.Integer || token.Value<long>() < 0 || token.Value<long>() > ushort.MaxValue)
                    throw new BridgeException("InvalidRequest", name + " holds integers 0..65535.");
                yield return token.Value<int>();
            }
        }

        internal const int MaxWriteRows = 32;
        private static readonly System.Text.RegularExpressions.Regex WritableName = new System.Text.RegularExpressions.Regex(@"^p(\d{1,5})(\[\d{1,5}\])?$");

        /// <summary>A live-target acknowledgement must be exactly true; nothing is inferred from an earlier call.</summary>
        internal static void RequireAcknowledged(JObject args, string name, string why)
        {
            if (args[name]?.Type != JTokenType.Boolean || args.Value<bool>(name) != true)
                throw new BridgeException("AcknowledgementRequired", why + " Set " + name + ":true only after confirming it is safe.");
        }

        /// <summary>A write to a live drive is refused when its drive objects differ from the project's.</summary>
        internal static void RequireMatchingObjects(JObject compared)
        {
            if (compared?.Value<bool?>("matches") != true)
                throw new BridgeException("TargetMismatch", "The drive's online drive objects differ from the project's (driveObjects); the project may not describe this drive. Nothing was written.");
        }

        internal sealed class WriteRow
        {
            internal int Index, DriveObject, Number; internal string Name; internal JObject Expected; internal JToken Value;
        }

        /// <summary>The refusal for a protected drive parameter written online, naming the online route that writes it instead.</summary>
        internal static BridgeException ProtectedRefusal(string name, int number) =>
            new BridgeException("SafetyBoundary", "Safety Integrated, commissioning, reset, save, activation and motor identification parameters are never written online: " + name + "."
                + (number == 105 ? " Drive object activation (p105) goes through drive_online_activation_set." : ""));

        /// <summary>The rows of drive_online_parameter_set: 1..32 rows of exactly driveObjectNumber, name (a p-parameter, with
        /// its index for an array element), expected (the scalar value object drive_online_read returned) and value. Protected
        /// numbers (Safety Integrated, commissioning, reset, save, identification) are refused here by the number in the name;
        /// the worker checks the resolved parameter's number again.</summary>
        internal static List<WriteRow> WriteRows(JObject args)
        {
            if (!(args["parameters"] is JArray rows) || rows.Count == 0 || rows.Count > MaxWriteRows)
                throw new BridgeException("InvalidRequest", "parameters must list 1.." + MaxWriteRows + " rows of driveObjectNumber, name, expected and value.");
            var result = new List<WriteRow>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++)
            {
                if (!(rows[i] is JObject row) || row.Count != 4 || row["driveObjectNumber"] == null || row["name"] == null || row["expected"] == null || row["value"] == null)
                    throw new BridgeException("InvalidRequest", "parameters[" + i + "] needs exactly driveObjectNumber, name, expected and value.");
                var numberToken = row["driveObjectNumber"];
                if (numberToken.Type != JTokenType.Integer || numberToken.Value<long>() < 0 || numberToken.Value<long>() > ushort.MaxValue)
                    throw new BridgeException("InvalidRequest", "parameters[" + i + "].driveObjectNumber must be an integer 0..65535.");
                string name = row["name"].Type == JTokenType.String ? row.Value<string>("name") : null;
                var match = name == null ? null : WritableName.Match(name);
                if (match == null || !match.Success)
                    throw new BridgeException("InvalidRequest", "parameters[" + i + "].name must be the exact name of a p-parameter, such as p1121 or p1001[2]; r-parameters cannot be written.");
                int number = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (DriveWriteRules.Protected(number)) throw ProtectedRefusal(name, number);
                if (!(row["expected"] is JObject expected) || expected.Value<string>("kind") != "scalar" || expected["type"]?.Type != JTokenType.String || expected["text"]?.Type != JTokenType.String || expected.Count != 3)
                    throw new BridgeException("InvalidRequest", "parameters[" + i + "].expected must be the scalar value object drive_online_read returned: kind scalar, type and text.");
                var value = row["value"];
                if (value.Type != JTokenType.String && value.Type != JTokenType.Integer && value.Type != JTokenType.Float && value.Type != JTokenType.Boolean)
                    throw new BridgeException("InvalidRequest", "parameters[" + i + "].value must be a scalar: a string, number or boolean.");
                if (!seen.Add(numberToken.Value<int>() + "/" + name)) throw new BridgeException("InvalidRequest", "Duplicate row for drive object " + numberToken + ", " + name + ".");
                result.Add(new WriteRow { Index = i, DriveObject = numberToken.Value<int>(), Name = name, Number = number, Expected = expected, Value = value });
            }
            return result;
        }

        /// <summary>One write's outcome from its readback alone: the requested text means written, the value before means not
        /// written, anything else (or no readback) is unknown. A setter exception does not decide it.</summary>
        internal static string WriteOutcome(string requested, string before, JObject readback)
        {
            if (readback?.Value<string>("kind") != "scalar") return "outcomeUnknown";
            string text = readback.Value<string>("text");
            if (text == requested) return "written";
            if (text == before) return "notWritten";
            return "outcomeUnknown";
        }

        /// <summary>drive_online_activation_set: one drive object, its target state and the state it must be in now.</summary>
        internal static (int DriveObject, string State, string ExpectedState) ActivationRequest(JObject args)
        {
            var numberToken = args["driveObjectNumber"];
            if (numberToken == null || numberToken.Type != JTokenType.Integer || numberToken.Value<long>() < 0 || numberToken.Value<long>() > ushort.MaxValue)
                throw new BridgeException("InvalidRequest", "driveObjectNumber must be an integer 0..65535.");
            string state = args.Value<string>("state"), expected = args.Value<string>("expectedState");
            if (state == null || !DriveActivationRules.ActivationStates.ContainsKey(state) || expected == null || !DriveActivationRules.ActivationStates.ContainsKey(expected))
                throw new BridgeException("InvalidRequest", "state and expectedState must each be one of " + string.Join(", ", DriveActivationRules.ActivationStates.Keys) + ".");
            if (state == expected) throw new BridgeException("InvalidRequest", "state equals expectedState; nothing would change.");
            return (numberToken.Value<int>(), state, expected);
        }

        /// <summary>The answer to a question TIA asks during a drive download: "check" (confirm a check configuration),
        /// "StopAll", "StartModule" or "NoAction"; null refuses, with the refusal code.</summary>
        internal static string DownloadAnswer(string type, bool unencryptedSensitiveData, bool stop, bool start, out string refusal)
        {
            refusal = null;
            switch (type)
            {
                case "AcceptDownloadOfUnencryptedSensitiveData":
                    if (unencryptedSensitiveData) return "check";
                    refusal = "UnencryptedSensitiveDataNotAcknowledged"; return null;
                case "StopModules":
                    if (stop) return "StopAll";
                    refusal = "StopNotAcknowledged"; return null;
                case "StartModules": return start ? "StartModule" : "NoAction";
            }
            refusal = (type ?? "").IndexOf("Password", StringComparison.OrdinalIgnoreCase) >= 0 ? "PasswordRequired" : "UnsupportedDownloadConfiguration";
            return null;
        }

        internal static string DownloadRemedy(string refusal)
        {
            switch (refusal)
            {
                case "UnencryptedSensitiveDataNotAcknowledged": return "the drive would receive sensitive data unencrypted. Repeat with acknowledgeUnencryptedSensitiveData:true only if that is acceptable on this network.";
                case "StopNotAcknowledged": return "the drive must stop for this download. Repeat with acknowledgeStop:true only if stopping it is safe.";
                case "PasswordRequired": return "passwords are never supplied; download in the TIA Portal.";
                default: return "this question has no reviewed answer, so the download was declined; download in the TIA Portal.";
            }
        }

        /// <summary>The answer to a question TIA asks during a parameter upload: true or false for its Checked box, null for a
        /// question with no reviewed answer. Without its acknowledgement a question is answered false and the upload fails.</summary>
        internal static bool? UploadAnswer(string type, bool overwriteOffline, bool telegramMismatch, out string refusal)
        {
            refusal = null;
            switch (type)
            {
                case "OverwriteOfflineConfiguration":
                    if (!overwriteOffline) refusal = "OverwriteNotAcknowledged";
                    return overwriteOffline;
                case "OverrideTelegramMismatch":
                    if (!telegramMismatch) refusal = "TelegramMismatchNotAcknowledged";
                    return telegramMismatch;
            }
            refusal = "UnsupportedUploadConfiguration";
            return null;
        }

        /// <summary>The project's drive objects (numbers, null where Startdrive cannot read one) against those the drive reports
        /// online. matches is false when they differ, which means the project may not describe this drive.</summary>
        internal static JObject CompareObjects(IReadOnlyList<int?> offline, IReadOnlyList<int> online)
        {
            bool readable = offline.All(number => number != null);
            var known = offline.Where(number => number != null).Select(number => number.Value).ToList();
            var offlineOnly = known.Where(number => !online.Contains(number)).Distinct().OrderBy(number => number).ToList();
            var onlineOnly = online.Where(number => !known.Contains(number)).Distinct().OrderBy(number => number).ToList();
            bool matches = offline.Count == online.Count && (!readable || offlineOnly.Count == 0 && onlineOnly.Count == 0);
            return new JObject
            {
                ["matches"] = matches,
                ["offlineCount"] = offline.Count,
                ["onlineCount"] = online.Count,
                ["offlineNumbersReadable"] = readable,
                ["offlineOnly"] = new JArray(offlineOnly),
                ["onlineOnly"] = new JArray(onlineOnly),
                ["basis"] = readable ? "Drive object numbers of the project and of the drive."
                    : "Count only: Startdrive cannot read a drive object number of this drive in the project, so the numbers are not compared.",
            };
        }
    }
}
