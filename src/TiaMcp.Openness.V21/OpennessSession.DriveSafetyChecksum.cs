#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.DFI;

namespace TiaMcp.Openness.V21
{
    // drive_safety_checksum_recalculate: Startdrive's offline Safety Integrated checksum recalculation
    // (DriveFunctionInterface.SafetyCommissioning.UpdateCheckSums()) per eligible drive object. The preview only probes
    // whether SafetyCommissioning exists and never calls UpdateCheckSums(). Apply runs after the checkpoint archive: it reads
    // every parameter of every drive object of the touched containers, calls the service once per eligible row (stopping at
    // the first false or exception), reads everything again and fails unless only the checksum state changed. It writes no
    // parameter, compiles nothing and is no commissioning, acceptance or validation of a safety function.
    // Startdrive types stay in NoInlining methods reached through Startdrive(...).
    internal sealed partial class OpennessSession
    {
        private void PrepareDriveSafetyChecksum(EngineeringChange change, Project project, JObject preview)
        {
#if DRIVE_SAFETY_CHECKSUM_QUALIFICATION
            // Qualification builds only: TIAMCP_SAFETY_CHECKSUM_FIXTURE ("<path part>|...|p9601=1") writes that Safety Integrated
            // parameter on every row's drive object whose hardwarePath contains a listed part, before the preview reads it, to find
            // out on the owned scratch whether the public API can configure Safety Integrated offline.
            string fixture = Environment.GetEnvironmentVariable("TIAMCP_SAFETY_CHECKSUM_FIXTURE");
            if (!string.IsNullOrEmpty(fixture)) preview["qualificationFixture"] = Startdrive(() => DriveSafetyChecksumFixture(change, project, fixture));
#endif
            var plan = Startdrive(() => DriveSafetyChecksumRun(change, project, false));
            preview["safetyChecksum"] = plan;
            var effects = (JArray)preview["effects"];
            foreach (var row in ((JArray)plan["rows"]).OfType<JObject>().Where(row => row.Value<bool>("eligible")))
                effects.Add(new JObject { ["hardwarePath"] = row["hardwarePath"].DeepClone(), ["driveId"] = row["identity"]["driveId"].DeepClone(), ["action"] = change.Kind,
                    ["call"] = "SafetyCommissioning.UpdateCheckSums()" });
            foreach (string warning in DriveSafetyChecksumRules.Warnings) ((JArray)preview["warnings"]).Add(warning);
            if (plan.Value<int>("eligibleCount") == 0)
                ((JArray)preview["warnings"]).Add("No selected drive object is eligible (" + DriveSafetyChecksumRules.EmptyAcknowledged + ": true): apply creates the checkpoint and makes no native call.");
        }

        private void ApplyDriveSafetyChecksum(EngineeringChange change, Project project) => Startdrive(() => DriveSafetyChecksumRun(change, project, true));

        private JObject DriveSafetyChecksumKindFingerprint(EngineeringChange change, Project project) => Startdrive(() => DriveSafetyChecksumFingerprint(change, project));

        private sealed class DriveSafetyChecksumTarget
        {
            internal DriveSafetyChecksumRules.Row Row; internal DriveObject Object; internal string Key, HostPath, TypeIdentifier, Reason;
            internal bool FunctionInterface, ThirdGeneration, Service; internal JObject Identity; internal List<DriveObject> Container; internal int?[] Numbers;
        }

        private DriveSafetyChecksumTarget DriveSafetyChecksumResolve(Project project, DriveSafetyChecksumRules.Row row)
        {
            var host = DriveHostAt(project, row.Handle);
            var objects = host.Container.DriveObjects.ToList();
            var numbers = DriveObjectNumbers(objects, new Exception[objects.Count]);
            int index = DriveObjectRules.Resolve(row.Handle, numbers);
            var nearest = DriveHostIdentity(host.Item, host.Path);
            var identity = DriveObjectRules.Identity(host.Path, numbers, index, nearest.Value<string>("orderNumber"), nearest.Value<string>("firmware"), DriveRead(() => objects[index].Parameters.Count));
            var target = new DriveSafetyChecksumTarget { Row = row, Object = objects[index], HostPath = host.Path, Identity = identity, Container = objects, Numbers = numbers,
                Key = DriveMotorDataRules.Key(host.Path, identity.Value<string>("driveId")), TypeIdentifier = DriveObjectAttribute(host.Item, "TypeIdentifier") };
            target.Service = DriveSafetyCommissioningOf(target.Object, out target.FunctionInterface, out target.ThirdGeneration, out string error) != null;
            target.Reason = DriveSafetyChecksumRules.Ineligible(target.FunctionInterface, target.ThirdGeneration, target.Service, error);
            return target;
        }

        // The capability probe: never calls UpdateCheckSums(), and reads SafetyCommissioning only on a third-generation drive
        // object (FunctionInUse exposed; DriveSafetyChecksumRules.Ineligible says why).
        private static SafetyCommissioning DriveSafetyCommissioningOf(DriveObject driveObject, out bool functionInterface, out bool thirdGeneration, out string error)
        {
            functionInterface = thirdGeneration = false; error = null;
            try
            {
                var functions = driveObject.GetService<DriveFunctionInterface>();
                functionInterface = functions != null;
                thirdGeneration = functions?.FunctionInUse != null;
                return thirdGeneration ? functions.SafetyCommissioning : null;
            }
            catch (Exception failure) { error = DriveSafetyChecksumRules.FailureText(failure.GetType().Name, failure.Message); return null; }
        }

        // The listed checksum parameters of the drive object (reference and actual checksums, change control) as evidence of
        // its checksum state before the change; never a gate. Names Startdrive does not list are left out.
        private static JObject DriveSafetyChecksumState(DriveObject driveObject)
        {
            var result = new JObject();
            foreach (string name in DriveSafetyChecksumRules.ChecksumStateNames)
            {
                try
                {
                    var parameter = driveObject.Parameters.Find(name);
                    if (parameter != null) result[name] = DriveText(DriveLimit(() => parameter.Value));
                }
                catch (Exception error) { result[name] = new JObject { ["readError"] = error.GetType().Name }; }
            }
            return result;
        }

        // Every drive object of every touched container, keyed hardwarePath#driveId, with all its parameter values.
        private Dictionary<string, (Dictionary<string, JToken> Values, bool Complete)> DriveSafetyChecksumSnapshots(Project project, IEnumerable<DriveSafetyChecksumTarget> targets, bool fresh)
        {
            var result = new Dictionary<string, (Dictionary<string, JToken>, bool)>(StringComparer.Ordinal);
            foreach (var target in targets.GroupBy(t => t.HostPath, StringComparer.Ordinal).Select(group => group.First()))
            {
                // Natively a parameter list resolved before a Startdrive function does not show what the function added, so the
                // after-read resolves the container again.
                var objects = fresh ? DriveHostAt(project, target.Row.Handle).Container.DriveObjects.ToList() : target.Container;
                var numbers = fresh ? DriveObjectNumbers(objects, new Exception[objects.Count]) : target.Numbers;
                bool byIndex = DriveObjectRules.ByIndex(numbers);
                for (int i = 0; i < objects.Count; i++)
                {
                    var values = CaptureDriveSnapshot(objects[i], out bool complete);
                    result[DriveMotorDataRules.Key(target.HostPath, DriveObjectRules.DriveId(byIndex, numbers[i], i))] = (values, complete);
                }
            }
            return result;
        }

        // Prepare (write=false) returns the preview; apply (write=true) recalculates, compares and records the readback.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveSafetyChecksumRun(EngineeringChange change, Project project, bool write)
        {
            var rows = DriveSafetyChecksumRules.Parse(change.Payload, out bool emptyAcknowledged);
            var targets = new List<DriveSafetyChecksumTarget>();
            foreach (var row in rows)
            {
                var target = DriveSafetyChecksumResolve(project, row);
                var same = targets.FirstOrDefault(other => Equals(other.Object, target.Object));
                if (same != null) throw new BridgeException("InvalidRequest", "items[" + same.Row.Index + "] and items[" + row.Index + "] resolve to the same drive object; nothing was recalculated.");
                targets.Add(target);
            }
            DriveSafetyChecksumRules.RequireEligible(targets.Select(t => (t.Row.Label, t.Reason)).ToList(), emptyAcknowledged);
            var resultRows = new JArray(targets.Select(t => new JObject
            {
                ["target"] = t.Row.Label, ["hardwarePath"] = t.Row.Handle["hardwarePath"].DeepClone(), [DriveObjectRules.Handle(t.Row.Handle)] = t.Row.Handle[DriveObjectRules.Handle(t.Row.Handle)].DeepClone(),
                ["identity"] = t.Identity, ["typeIdentifier"] = t.TypeIdentifier, ["functionInterfaceAvailable"] = t.FunctionInterface, ["thirdGeneration"] = t.ThirdGeneration, ["serviceAvailable"] = t.Service,
                ["eligible"] = t.Reason == null, ["reason"] = t.Reason, ["checksumState"] = DriveSafetyChecksumState(t.Object),
            }));
            var result = new JObject { ["rows"] = resultRows, ["eligibleCount"] = targets.Count(t => t.Reason == null), [DriveSafetyChecksumRules.EmptyAcknowledged] = emptyAcknowledged,
                ["checksumParameterNumbers"] = new JArray(DriveSafetyChecksumRules.ChecksumParameterNumbers),
                ["nativeCall"] = write ? "SafetyCommissioning.UpdateCheckSums() once per eligible row" : "none: the preview only reads DriveFunctionInterface.SafetyCommissioning" };
            if (!write) return result;

            var eligible = targets.Where(t => t.Reason == null).ToList();
            var before = DriveSafetyChecksumSnapshots(project, eligible, false);
#if DRIVE_SAFETY_CHECKSUM_QUALIFICATION
            // Qualification builds only: an interruption after the checkpoint and before the first native call, for a change whose
            // eligible rows include a hardwarePath containing TIAMCP_SAFETY_CHECKSUM_FAIL_BEFORE_CALL.
            string failPart = Environment.GetEnvironmentVariable("TIAMCP_SAFETY_CHECKSUM_FAIL_BEFORE_CALL");
            if (!string.IsNullOrEmpty(failPart) && eligible.Any(t => t.HostPath.IndexOf(failPart, StringComparison.Ordinal) >= 0))
                throw new BridgeException("QualificationFaultInjected", "Injected failure after the checkpoint, before the first UpdateCheckSums() call (qualification build).");
#endif
            bool stopped = false;
            for (int i = 0; i < targets.Count; i++)
            {
                var row = (JObject)resultRows[i]; var target = targets[i];
                if (target.Reason != null) { row["outcome"] = "ineligible"; continue; }
                if (stopped) { row["outcome"] = "notAttempted"; continue; }
                bool? native = null; string error = null;
                try
                {
                    var service = DriveSafetyCommissioningOf(target.Object, out _, out _, out error);
                    if (service != null) native = service.UpdateCheckSums();
                }
                catch (Exception failure) { error = DriveSafetyChecksumRules.FailureText(failure.GetType().Name, failure.Message); }
                row["nativeResult"] = native.HasValue ? (JToken)native.Value : JValue.CreateNull();
                row["error"] = error;
                row["outcome"] = DriveSafetyChecksumRules.Outcome(native, error);
                if (row.Value<string>("outcome") != "recalculated") stopped = true;
            }
            var after = eligible.Count == 0 ? before : DriveSafetyChecksumSnapshots(project, eligible, true);
            var comparisons = before.Keys.Union(after.Keys).OrderBy(key => key, StringComparer.Ordinal).Select(key =>
            {
                before.TryGetValue(key, out var x); after.TryGetValue(key, out var y);
                return DriveSafetyChecksumRules.Compare(key, x.Values ?? new Dictionary<string, JToken>(), y.Values ?? new Dictionary<string, JToken>(), x.Values != null && y.Values != null && x.Complete && y.Complete);
            }).ToList();
            DriveSafetyChecksumParameterTexts(project, eligible, comparisons);
            result["readback"] = new JObject { ["parameterComparison"] = new JArray(comparisons),
                ["basis"] = "Every parameter value of every drive object of every touched DriveObjectContainer, read before the first UpdateCheckSums() call and again after the last; only the parameters in checksumParameterNumbers may change. No parameter is written by this kind." };
            change.Readbacks.Add(new JObject { ["role"] = "drive-safety-checksum-readback", ["safetyChecksum"] = result });
            DriveSafetyChecksumRules.RequireRecalculated(resultRows);
            DriveSafetyChecksumRules.RequireOnlyChecksumChanges(comparisons);
            change.Stages.Add("safety_checksum_parameters_verified");
            return result;
        }

        // The parameter text of every changed parameter (bounded), so the evidence names what each checksum parameter is.
        private void DriveSafetyChecksumParameterTexts(Project project, List<DriveSafetyChecksumTarget> eligible, List<JObject> comparisons)
        {
            var objects = new Dictionary<string, DriveObject>(StringComparer.Ordinal);
            try
            {
                foreach (var target in eligible.GroupBy(t => t.HostPath, StringComparer.Ordinal).Select(group => group.First()))
                {
                    var container = DriveHostAt(project, target.Row.Handle).Container.DriveObjects.ToList();
                    var numbers = DriveObjectNumbers(container, new Exception[container.Count]);
                    bool byIndex = DriveObjectRules.ByIndex(numbers);
                    for (int i = 0; i < container.Count; i++) objects[DriveMotorDataRules.Key(target.HostPath, DriveObjectRules.DriveId(byIndex, numbers[i], i))] = container[i];
                }
            }
            catch (Exception) { return; }
            int budget = 64;
            foreach (var comparison in comparisons)
            {
                if (!objects.TryGetValue(comparison.Value<string>("target"), out var driveObject)) continue;
                foreach (var row in ((JArray)comparison["checksumChanged"]).Concat((JArray)comparison["unexpectedChanged"]).OfType<JObject>())
                {
                    if (budget-- <= 0) return;
                    try { row["parameterText"] = driveObject.Parameters.Find(row.Value<string>("name"))?.ParameterText; }
                    catch (Exception error) { row["parameterText"] = new JObject { ["readError"] = error.GetType().Name }; }
                }
            }
        }

        // The change fingerprint: each row's identity, type identifier, service availability and a hash of all its parameter values.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveSafetyChecksumFingerprint(EngineeringChange change, Project project)
        {
            var result = new JObject();
            foreach (var row in DriveSafetyChecksumRules.Parse(change.Payload, out _))
            {
                var target = DriveSafetyChecksumResolve(project, row);
                var values = CaptureDriveSnapshot(target.Object, out bool complete);
                result[row.Label] = new JObject { ["identity"] = target.Identity, ["typeIdentifier"] = target.TypeIdentifier, ["thirdGeneration"] = target.ThirdGeneration, ["serviceAvailable"] = target.Service,
                    ["reason"] = target.Reason, ["parameterSha256"] = DriveSafetyChecksumRules.ParameterHash(values, complete) };
            }
            return result;
        }

#if DRIVE_SAFETY_CHECKSUM_QUALIFICATION
        // Qualification builds only: "pNNNN=value" written on every row's drive object, before the preview reads it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveSafetyChecksumFixture(EngineeringChange change, Project project, string fixture)
        {
            var parts = fixture.Split('|');
            string assignment = parts[parts.Length - 1];
            int cut = assignment.IndexOf('=');
            string name = cut > 0 ? assignment.Substring(0, cut).Trim() : assignment, text = cut > 0 ? assignment.Substring(cut + 1).Trim() : "";
            var rows = new JArray();
            foreach (var row in DriveSafetyChecksumRules.Parse(change.Payload, out _))
            {
                if (!parts.Take(parts.Length - 1).Any(part => row.Label.IndexOf(part, StringComparison.Ordinal) >= 0)) continue;
                var entry = new JObject { ["target"] = row.Label, ["parameter"] = name, ["requested"] = text };
                rows.Add(entry);
                try
                {
                    var target = DriveSafetyChecksumResolve(project, row);
                    var parameter = target.Object.Parameters.Find(name);
                    if (parameter == null) { entry["listed"] = false; continue; }
                    object current = DriveLimit(() => parameter.Value);
                    entry["before"] = DriveText(current);
                    if (DriveText(current) == text) { entry["written"] = false; continue; }
                    object value = current == null ? (object)text : Convert.ChangeType(text, current.GetType(), System.Globalization.CultureInfo.InvariantCulture);
                    parameter.Value = value;
                    entry["after"] = DriveText(DriveLimit(() => target.Object.Parameters.Find(name)?.Value));
                }
                catch (Exception error) { entry["error"] = DriveSafetyChecksumRules.FailureText(error.GetType().Name, error.Message); entry["chain"] = NativeFailureText.Chain(error); }
            }
            return new JObject { ["route"] = "DriveParameter.Value in a DRIVE_SAFETY_CHECKSUM_QUALIFICATION build", ["rows"] = rows };
        }
#endif
    }
}
