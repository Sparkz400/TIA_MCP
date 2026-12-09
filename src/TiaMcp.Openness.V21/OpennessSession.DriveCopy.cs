#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.MC.Drives;

namespace TiaMcp.Openness.V21
{
    // drive_parameter_copy: copies selected p-parameters (motor data, controller settings) from one reference drive object to
    // 1..32 target drive objects in one checkpointed change. Every row of every target is checked before the first write
    // (existence by exact name, protected numbers, scalar values, equal CLR type, declared limits); a native failure restores
    // the earlier writes and leaves the change in recovery. Rows whose target already equals the reference are not written.
    // Startdrive types stay in NoInlining methods reached through Startdrive(...).
    internal sealed partial class OpennessSession
    {
        private sealed class DriveCopyWrite
        {
            internal DriveParameter Parameter; internal object Value, Before; internal string Label;
        }

        // Prepare (write=false) returns the preview; apply (write=true) rechecks every row, writes, reads back and records side effects.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveParameterCopy(EngineeringChange change, Project project, bool write)
        {
            var (source, names, targets) = DriveMotorDataRules.CopyPayload(change.Payload);
            var sourceObject = ChangeDriveObject(project, source, out var sourceIdentity);
            var sourceValues = new Dictionary<string, (JObject Value, object Native)>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                var parameter = DriveParameterByName(sourceObject, name, "source");
                var value = DriveValue(parameter, out object native);
                if (value.Value<string>("kind") != "scalar")
                    throw new BridgeException("UnsupportedParameterValue", "The source value of " + name + " is not a scalar; BICO interconnections and unavailable values are not copied.");
                sourceValues.Add(name, (value, native));
            }
            var writes = new List<DriveCopyWrite>(); var drives = new List<(DriveObject Object, HashSet<string> Written, string Label)>();
            var preview = new JArray();
            for (int t = 0; t < targets.Length; t++)
            {
                string label = DriveMotorDataRules.HandleKey(targets[t]);
                var target = ChangeDriveObject(project, targets[t], out var targetIdentity);
                if (Equals(target, sourceObject)) throw new BridgeException("InvalidRequest", "targets[" + t + "] resolves to the source drive object.");
                var rows = new JArray(); var written = new HashSet<string>(StringComparer.Ordinal);
                foreach (string name in names)
                {
                    var parameter = DriveParameterByName(target, name, "targets[" + t + "]");
                    if (DriveParameterProtected(parameter.Number))
                        throw new BridgeException("SafetyBoundary", "Safety Integrated, commissioning, reset, save, motor identification and telegram selection parameters require dedicated workflows: " + name + "." + DriveWriteRules.DedicatedRoute(parameter.Number));
                    var current = DriveValue(parameter, out object before);
                    string status = DriveMotorDataRules.CopyStatus(name, sourceValues[name].Value, current);
                    if (status == "write")
                    {
                        object value = sourceValues[name].Native;
                        if (before == null || value.GetType() != before.GetType())
                            throw new BridgeException("UnsupportedParameterValue", "The source and target values of " + name + " have different native types (" + value.GetType().FullName + ", " + before?.GetType().FullName + "); nothing was written.");
                        // Every row of every target is checked before the first write, so an out-of-range value cannot leave earlier rows written.
                        DriveWriteRules.RequireWithinLimits(label + " " + name, value, DriveLimit(() => parameter.MinValue), DriveLimit(() => parameter.MaxValue));
                        writes.Add(new DriveCopyWrite { Parameter = parameter, Value = value, Before = before, Label = label + " " + name });
                        written.Add(name);
                    }
                    rows.Add(new JObject { ["name"] = name, ["number"] = parameter.Number, ["arrayIndex"] = parameter.ArrayIndex, ["status"] = status,
                        ["before"] = current, ["after"] = status == "write" ? sourceValues[name].Value.DeepClone() : current.DeepClone() });
                }
                drives.Add((target, written, label));
                preview.Add(new JObject { ["hardwarePath"] = targets[t]["hardwarePath"].DeepClone(), [DriveObjectRules.Handle(targets[t])] = targets[t][DriveObjectRules.Handle(targets[t])].DeepClone(),
                    ["identity"] = targetIdentity, ["writeCount"] = written.Count, ["parameters"] = rows });
            }
            if (writes.Count == 0) throw new BridgeException("InvalidRequest", "Every target already has the source values; nothing would change.");
            var result = new JObject
            {
                ["source"] = new JObject { ["hardwarePath"] = source["hardwarePath"].DeepClone(), [DriveObjectRules.Handle(source)] = source[DriveObjectRules.Handle(source)].DeepClone(),
                    ["identity"] = sourceIdentity, ["values"] = new JObject(names.Select(name => new JProperty(name, sourceValues[name].Value.DeepClone()))) },
                ["targets"] = preview, ["writeCount"] = writes.Count
            };
            if (!write) return result;
            var snapshots = new List<(Dictionary<string, JToken> Values, bool Complete)>();
            foreach (var drive in drives) { var values = CaptureDriveSnapshot(drive.Object, out bool complete); snapshots.Add((values, complete)); }
            CompensatingWrites.Apply(writes, item => item.Parameter.Value = item.Value, item => item.Parameter.Value = item.Before, item => item.Label);
            var readback = new JArray();
            foreach (var item in writes)
            {
                var expected = new JObject { ["kind"] = "scalar", ["type"] = item.Value.GetType().FullName, ["text"] = DriveText(item.Value) };
                var actual = DriveValue(item.Parameter, out _);
                if (!JToken.DeepEquals(expected, actual)) throw new BridgeException("MutationVerificationFailed", "Drive parameter readback differs from the reference: " + item.Label + ". Restore the checkpoint before further changes.");
                readback.Add(new JObject { ["target"] = item.Label, ["value"] = actual });
            }
            result["readback"] = readback;
            var sideEffects = new JArray();
            for (int i = 0; i < drives.Count; i++)
            {
                var after = CaptureDriveSnapshot(drives[i].Object, out bool afterComplete);
                sideEffects.Add(new JObject { ["target"] = drives[i].Label, ["sideEffects"] = DriveWriteRules.SideEffects(snapshots[i].Values, after, drives[i].Written, snapshots[i].Complete && afterComplete) });
            }
            change.Readbacks.Add(new JObject { ["role"] = "drive-parameter-copy-side-effects", ["targets"] = sideEffects });
            return result;
        }

        private static DriveParameter DriveParameterByName(DriveObject driveObject, string name, string owner)
        {
            var parameter = driveObject.Parameters.Find(name);
            if (parameter == null || !string.Equals(parameter.Name, name, StringComparison.Ordinal))
                throw new BridgeException("ParameterNotFound", "The " + owner + " drive object lists no adjustable parameter with the exact name " + name + " in DriveObject.Parameters.");
            return parameter;
        }

        // The change fingerprint: identity and listed values of the source and of every target, so apply refuses StaleRevision after any change.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveParameterCopyFingerprint(EngineeringChange change, Project project)
        {
            var (source, names, targets) = DriveMotorDataRules.CopyPayload(change.Payload);
            var result = new JObject();
            foreach (var handle in new[] { source }.Concat(targets))
            {
                var driveObject = ChangeDriveObject(project, handle, out var identity);
                var values = new JObject();
                foreach (string name in names)
                {
                    var parameter = driveObject.Parameters.Find(name);
                    values[name] = parameter == null ? null : DriveValue(parameter, out _);
                }
                result[DriveMotorDataRules.HandleKey(handle)] = new JObject { ["identity"] = identity, ["values"] = values };
            }
            return result;
        }
    }
}
