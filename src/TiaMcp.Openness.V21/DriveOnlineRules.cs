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
                ["matches"] = matches, ["offlineCount"] = offline.Count, ["onlineCount"] = online.Count, ["offlineNumbersReadable"] = readable,
                ["offlineOnly"] = new JArray(offlineOnly), ["onlineOnly"] = new JArray(onlineOnly),
                ["basis"] = readable ? "Drive object numbers of the project and of the drive."
                    : "Count only: Startdrive cannot read a drive object number of this drive in the project, so the numbers are not compared.",
            };
        }
    }
}
