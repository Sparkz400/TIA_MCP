#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // The explicitly NON-PUBLIC advanced-parameter fallback (#369): IEngineeringObject.GetComposition("AdvancedParameters") on a
    // Startdrive DriveObject. GetComposition is documented public API; the composition NAME is not in the V21 SDK metadata
    // (Siemens.Engineering.Startdrive.xml and .Base.xml), so the route is unsupported and may break with any TIA or Startdrive
    // update (docs/reference/openness-gaps.md G-018). On the returned DriveParameterComposition only the documented members
    // (Find(string), Count) and DriveParameter members are used.
    //
    // Policy, decided here and unit-tested offline (no Startdrive types):
    // - off by default: the Host option --enable-non-public-composition (passed to the worker) AND, on drive_observe, the per-call
    //   allowNonPublicComposition: true; without either nothing calls GetComposition("AdvancedParameters");
    // - reads only, for caller-named parameters (1..64 exact names); no bulk enumeration of the composition; no writes;
    // - Safety Integrated numbers (p9300..p10999, r alike) are refused before any native access; protected numbers (DriveWriteRules)
    //   are read but flagged and never offline write candidates;
    // - one composition name only: an absent or renamed composition is reported (probe absent) and refused with
    //   UnsupportedCapability, never retried under another name;
    // - every row carries provenance nonPublicComposition and source AdvancedParameters.
    internal static class DriveAdvancedParameterRules
    {
        internal const string CompositionName = "AdvancedParameters";
        internal const string Provenance = "nonPublicComposition";
        internal const string HostOption = "--enable-non-public-composition";
        internal const string CapabilityName = "nonPublicComposition.advancedParameters";
        internal const int MaxNames = 64;
        internal const string Available = "available", Absent = "absent", Error = "error", NotProbed = "notProbed", Disabled = "disabled";

        internal const string Warning = "Non-public surface: GetComposition(\"AdvancedParameters\") uses a composition name that the V21 Openness SDK " +
            "metadata does not document. Unsupported and experimental; it may change or disappear with any TIA Portal or Startdrive update.";

        /// <summary>Refuses when the Host was not started with --enable-non-public-composition (the worker receives the same flag).</summary>
        internal static void RequireGate(bool enabled, string operation)
        {
            if (!enabled)
                throw new BridgeException("NonPublicCompositionDisabled", operation + " would read the non-public AdvancedParameters composition, which is off. " +
                    "The Host must be started with " + HostOption + " (off by default, unsupported and experimental); nothing was read.");
        }

        /// <summary>The advanced parameter names drive_observe reads, or null for an ordinary observation. Present only with
        /// advancedParameters (1..64 exact names) AND allowNonPublicComposition: true AND the Host gate; anything else that
        /// mentions the fallback is refused before any native access. hardwarePath selects the one drive.</summary>
        internal static List<string> ObserveRequest(JObject args, bool enabled)
        {
            var namesToken = args?["advancedParameters"];
            var allowToken = args?["allowNonPublicComposition"];
            bool namesGiven = namesToken != null && namesToken.Type != JTokenType.Null;
            if (allowToken != null && allowToken.Type != JTokenType.Null && allowToken.Type != JTokenType.Boolean)
                throw new BridgeException("InvalidRequest", "allowNonPublicComposition must be true or false.");
            bool allow = allowToken?.Type == JTokenType.Boolean && allowToken.Value<bool>();
            if (!namesGiven && !allow) return null;
            RequireGate(enabled, "drive_observe");
            if (!namesGiven) throw new BridgeException("InvalidRequest", "allowNonPublicComposition needs advancedParameters: the exact parameter names to read through the non-public composition.");
            if (!allow) throw new BridgeException("InvalidRequest", "advancedParameters reads through the non-public AdvancedParameters composition and needs allowNonPublicComposition: true in the same call.");
            if (args["hardwarePath"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace(args.Value<string>("hardwarePath")))
                throw new BridgeException("InvalidRequest", "advancedParameters needs hardwarePath: the one drive whose drive objects are read, as drive_observe reports it.");
            return Names(namesToken, "advancedParameters", required: true);
        }

        /// <summary>The optional names drive_advanced_parameters_probe looks up (Find, no values); the probe always needs the gate.</summary>
        internal static List<string> ProbeRequest(JObject args, bool enabled)
        {
            RequireGate(enabled, "drive_advanced_parameters_probe");
            var token = args?["parameterNames"];
            return token == null || token.Type == JTokenType.Null ? new List<string>() : Names(token, "parameterNames", required: true);
        }

        /// <summary>Exact SINAMICS names pNNNN, pNNNN[i], rNNNN or rNNNN[i]; unique; never Safety Integrated numbers.</summary>
        internal static List<string> Names(JToken token, string field, bool required)
        {
            if (!(token is JArray array) || array.Count > MaxNames || required && array.Count == 0)
                throw new BridgeException("InvalidRequest", field + " must list 1.." + MaxNames + " exact parameter names such as p307[0] or p972.");
            var names = new List<string>();
            foreach (var entry in array)
            {
                string name = entry.Type == JTokenType.String ? entry.Value<string>() : null;
                int? number = DriveMotorDataRules.Number(name);
                if (number == null)
                    throw new BridgeException("InvalidRequest", field + " holds exact names of the form pNNNN, pNNNN[i], rNNNN or rNNNN[i] (for example p307[0]); '" + (name ?? entry.ToString()) + "' is not one. Bits are not read.");
                if (names.Contains(name, StringComparer.Ordinal)) throw new BridgeException("InvalidRequest", "Duplicate parameter name in " + field + ": " + name);
                if (Safety(number.Value))
                    throw new BridgeException("SafetyBoundary", name + " is a Safety Integrated parameter (p9300..p10999); the non-public AdvancedParameters fallback never reads safety parameters. Nothing was read.");
                names.Add(name);
            }
            return names;
        }

        internal static bool Safety(int number) => number >= 9300 && number <= 10999;

        /// <summary>One native GetComposition("AdvancedParameters") result, classified.</summary>
        internal sealed class Probe<T> where T : class
        {
            internal string Status;
            internal T Composition;
            internal string Reason;
            internal string ReturnedType;
            internal string ExceptionType;

            internal JObject ToJson() => new JObject { ["probe"] = Status, ["composition"] = CompositionName, ["provenance"] = Provenance,
                ["returnedType"] = ReturnedType, ["exceptionType"] = ExceptionType, ["reason"] = Reason };
        }

        /// <summary>Classifies one call of getComposition(CompositionName), the only name ever passed: a T is available, null is
        /// absent (renamed or not offered on this drive object; no other name is tried), another type or an exception is an error.</summary>
        internal static Probe<T> Classify<T>(Func<string, object> getComposition, string expectedType) where T : class
        {
            object returned;
            try { returned = getComposition(CompositionName); }
            catch (Exception error)
            {
                return new Probe<T> { Status = Error, ExceptionType = error.GetType().Name,
                    Reason = "GetComposition(\"" + CompositionName + "\") threw " + error.GetType().Name + ": " + error.Message };
            }
            if (returned == null)
                return new Probe<T> { Status = Absent, Reason = "GetComposition(\"" + CompositionName + "\") returned null: this drive object offers no composition of that name in this TIA Portal/Startdrive version. No other name was tried." };
            if (returned is T composition)
                return new Probe<T> { Status = Available, Composition = composition, ReturnedType = returned.GetType().FullName,
                    Reason = "GetComposition(\"" + CompositionName + "\") returned a " + expectedType + "." };
            return new Probe<T> { Status = Error, ReturnedType = returned.GetType().FullName,
                Reason = "GetComposition(\"" + CompositionName + "\") returned " + returned.GetType().FullName + ", not a " + expectedType + "; it is not used." };
        }

        /// <summary>The refusal when no observed drive object offers the composition: precise, per object, no retry.</summary>
        internal static BridgeException Unavailable(string hardwarePath, IReadOnlyList<(string DriveId, string Status, string Reason)> probes)
        {
            var details = new JObject { ["hardwarePath"] = hardwarePath, ["composition"] = CompositionName, ["provenance"] = Provenance,
                ["probes"] = new JArray(probes.Select(p => new JObject { ["driveId"] = p.DriveId, ["probe"] = p.Status, ["reason"] = p.Reason })) };
            string summary = probes.Count == 0 ? "the drive lists no drive object" : string.Join("; ", probes.Select(p => p.DriveId + ": " + p.Status + " (" + p.Reason + ")"));
            return new BridgeException("UnsupportedCapability", "No drive object at " + hardwarePath + " offers the non-public " + CompositionName +
                " composition: " + summary + ". No other composition name is tried; nothing was read.", details);
        }

        /// <summary>The rows of the requested names on one drive object whose composition is available. find returns the row in
        /// drive_observe's parameter shape or null (Find found nothing); an exception is reported per name, never retried.</summary>
        internal static JObject ReadRows(IReadOnlyList<string> names, Func<string, JObject> find)
        {
            var rows = new JArray(); var missing = new JArray(); var errors = new JArray();
            foreach (string name in names)
            {
                JObject row;
                try { row = find(name); }
                catch (Exception error) { errors.Add(new JObject { ["parameter"] = name, ["exceptionType"] = error.GetType().Name, ["message"] = error.Message }); continue; }
                if (row == null) { missing.Add(name); continue; }
                rows.Add(Label(row, name));
            }
            return new JObject { ["parameters"] = rows, ["missing"] = missing, ["errors"] = errors };
        }

        /// <summary>Labels one row read through the composition: provenance, source, the requested name, the protected-number flag
        /// and that it is never an offline write candidate.</summary>
        internal static JObject Label(JObject row, string requested)
        {
            int? number = row["number"]?.Type == JTokenType.Integer ? row.Value<int>("number") : DriveMotorDataRules.Number(requested);
            row["requestedName"] = requested;
            row["provenance"] = Provenance;
            row["source"] = CompositionName;
            row["protectedNumber"] = number != null && DriveWriteRules.Protected(number.Value);
            row["offlineWriteCandidate"] = false;
            row["reason"] = "Read through the non-public AdvancedParameters composition; this fallback never writes.";
            return row;
        }

        /// <summary>The drive_observe block of one drive object.</summary>
        internal static JObject ObservedBlock(JObject probe, JObject read)
        {
            var block = new JObject { ["composition"] = CompositionName, ["provenance"] = Provenance, ["probe"] = probe.Value<string>("probe"),
                ["reason"] = probe["reason"], ["returnedType"] = probe["returnedType"], ["exceptionType"] = probe["exceptionType"],
                ["parameters"] = read?["parameters"] ?? new JArray(), ["missing"] = read?["missing"] ?? new JArray(), ["errors"] = read?["errors"] ?? new JArray(),
                ["warning"] = Warning };
            return block;
        }

        /// <summary>The tia_capabilities row: the gate and the last probe of this worker session (never assumed from a version).</summary>
        internal static JObject CapabilityRow(bool enabled, JObject lastProbe, int tiaVersion)
        {
            string probe = !enabled ? Disabled : lastProbe?.Value<string>("probe") ?? NotProbed;
            return new JObject
            {
                ["name"] = CapabilityName,
                ["status"] = "conditional",
                ["reason"] = (enabled ? "Enabled by " + HostOption + ". " : "Off: the Host was not started with " + HostOption + ". ") + Warning +
                    " Reads caller-named drive parameters only (drive_observe advancedParameters with allowNonPublicComposition, drive_advanced_parameters_probe); never writes, never Safety Integrated parameters.",
                ["enabled"] = enabled,
                ["hostOption"] = HostOption,
                ["provenance"] = Provenance,
                ["probe"] = probe,
                ["tiaVersion"] = tiaVersion,
                ["startdriveAssemblyVersion"] = lastProbe?["startdriveAssemblyVersion"],
                ["lastProbe"] = enabled ? lastProbe : null,
            };
        }

        /// <summary>A summary of one probe pass over drive objects: available when any object offers the composition.</summary>
        internal static string Overall(IEnumerable<string> statuses)
        {
            var list = statuses.ToList();
            if (list.Count == 0) return NotProbed;
            if (list.Contains(Available)) return list.All(s => s == Available) ? Available : "mixed";
            return list.Contains(Error) ? Error : Absent;
        }
    }

    /// <summary>The per-session memo of GetComposition("AdvancedParameters") per drive object (by reference) and the last probe
    /// summary for tia_capabilities. Cleared on every operation that can change the session or project (OpennessSession
    /// .ObserveAdvancedCompositionOperation), so a cached composition never outlives its project.</summary>
    internal sealed class AdvancedCompositionCache<TKey, T> where TKey : class where T : class
    {
        private sealed class ByReference : IEqualityComparer<TKey>
        {
            public bool Equals(TKey x, TKey y) => ReferenceEquals(x, y);
            public int GetHashCode(TKey obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private readonly Dictionary<TKey, DriveAdvancedParameterRules.Probe<T>> _probes = new Dictionary<TKey, DriveAdvancedParameterRules.Probe<T>>(new ByReference());

        /// <summary>Native GetComposition calls made since the session began (cache misses).</summary>
        internal int NativeCalls { get; private set; }

        internal int Count => _probes.Count;

        internal JObject LastProbe { get; set; }

        internal DriveAdvancedParameterRules.Probe<T> Get(TKey key, Func<string, object> getComposition, string expectedType)
        {
            if (_probes.TryGetValue(key, out var probe)) return probe;
            NativeCalls++;
            probe = DriveAdvancedParameterRules.Classify<T>(getComposition, expectedType);
            _probes[key] = probe;
            return probe;
        }

        internal void Clear() { _probes.Clear(); LastProbe = null; }
    }
}
