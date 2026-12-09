#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.DFI;
using Siemens.Engineering.MC.Drives.Enums;

namespace TiaMcp.Openness.V21
{
    // drive_activation_set and drive_function_in_use_set: offline commissioning changes of the project's drive objects through
    // Startdrive's DriveFunctionInterface (DriveObjectActivation.ChangeActivationState, FunctionInUse.Activate/Deactivate).
    // Every row of the single form or of items (1..32) is resolved and checked before the first write; apply rechecks, writes,
    // restores the earlier writes when one fails (recovery then required), and reads every state back. Activation reports the
    // other drive objects of the touched containers whose state changed (cascade); function changes record every parameter the
    // write changed and fail when a Safety Integrated parameter is among them. Startdrive types stay in NoInlining methods
    // reached through Startdrive(...).
    internal sealed partial class OpennessSession
    {
        // change_prepare of both kinds: the Startdrive preview, the effects per written row and the commissioning warnings.
        private void PrepareDriveActivationKind(EngineeringChange change, Project project, JObject preview)
        {
            bool activation = change.Kind == DriveActivationRules.ActivationKind;
            var plan = activation ? Startdrive(() => DriveActivationSet(change, project, false)) : Startdrive(() => DriveFunctionInUseSet(change, project, false));
            preview[activation ? "activationChange" : "functionChange"] = plan;
            var effects = (JArray)preview["effects"];
            foreach (var row in ((JArray)plan["rows"]).OfType<JObject>().Where(row => row.Value<string>("status") == "write"))
            {
                string handle = row["driveObjectNumber"] != null ? DriveObjectRules.Number : DriveObjectRules.Index;
                var effect = new JObject { ["hardwarePath"] = row["hardwarePath"].DeepClone(), [handle] = row[handle].DeepClone(), ["before"] = row["before"].DeepClone(), ["after"] = row["after"].DeepClone(), ["action"] = change.Kind };
                if (!activation) effect["function"] = row["function"].DeepClone();
                effects.Add(effect);
            }
            foreach (string warning in DriveActivationRules.Warnings(change.Kind)) ((JArray)preview["warnings"]).Add(warning);
        }

        private void ApplyDriveActivationKind(EngineeringChange change, Project project)
        {
            if (change.Kind == DriveActivationRules.ActivationKind)
                change.Readbacks.Add(new JObject { ["role"] = "drive-activation-readback", ["activation"] = Startdrive(() => DriveActivationSet(change, project, true)) });
            else
                change.Readbacks.Add(new JObject { ["role"] = "drive-function-readback", ["function"] = Startdrive(() => DriveFunctionInUseSet(change, project, true)) });
        }

        private JObject DriveActivationKindFingerprint(EngineeringChange change, Project project) => change.Kind == DriveActivationRules.ActivationKind
            ? Startdrive(() => DriveActivationFingerprint(change, project)) : Startdrive(() => DriveFunctionInUseFingerprint(change, project));

        private sealed class DriveActivationTarget
        {
            internal DriveActivationRules.Row Row; internal DriveObject Object; internal string Key, HostPath, Before, Status;
            internal JObject Identity; internal List<DriveObject> Container; internal int?[] Numbers;
        }

        // The resolved object of one row with its whole container, so the preview and the readback can list its siblings.
        private DriveActivationTarget DriveActivationResolve(Project project, DriveActivationRules.Row row, List<DriveActivationTarget> earlier)
        {
            var host = DriveHostAt(project, row.Handle);
            var objects = host.Container.DriveObjects.ToList();
            var numbers = DriveObjectNumbers(objects, new Exception[objects.Count]);
            int index = DriveObjectRules.Resolve(row.Handle, numbers);
            var nearest = DriveHostIdentity(host.Item, host.Path);
            var identity = DriveObjectRules.Identity(host.Path, numbers, index, nearest.Value<string>("orderNumber"), nearest.Value<string>("firmware"), DriveRead(() => objects[index].Parameters.Count));
            var target = new DriveActivationTarget { Row = row, Object = objects[index], HostPath = host.Path, Identity = identity, Container = objects, Numbers = numbers,
                Key = DriveMotorDataRules.Key(host.Path, identity.Value<string>("driveId")) };
            var same = earlier.FirstOrDefault(other => Equals(other.Object, target.Object) && other.Row.Function == row.Function);
            if (same != null) throw new BridgeException("InvalidRequest", "items[" + same.Row.Index + "] and items[" + row.Index + "] resolve to the same drive object" + (row.Function == null ? "" : " and function") + "; nothing was written.");
            return target;
        }

        private static DriveFunctionInterface DriveFunctions(DriveObject driveObject)
        {
            try { return driveObject.GetService<DriveFunctionInterface>() ?? throw new BridgeException("UnsupportedCapability", "The drive object exposes no Startdrive DriveFunctionInterface service."); }
            catch (EngineeringException error) { throw new BridgeException("UnsupportedCapability", "The drive object's DriveFunctionInterface cannot be read: " + error.Message); }
        }

        private static DriveObjectActivation DriveActivationOf(DriveObject driveObject)
        {
            try
            {
                return DriveFunctions(driveObject).DriveObjectFunctions?.DriveObjectActivation
                    ?? throw new BridgeException("UnsupportedCapability", "The drive object exposes no DriveObjectFunctions.DriveObjectActivation.");
            }
            catch (EngineeringException error) { throw new BridgeException("UnsupportedCapability", "Startdrive refuses DriveObjectActivation on this drive object: " + error.Message); }
        }

        // The payload state of one drive object; null (with the reason) when Startdrive does not report one.
        private static string DriveActivationState(DriveObject driveObject, out string error)
        {
            error = null;
            try
            {
                var activation = DriveFunctions(driveObject).DriveObjectFunctions?.DriveObjectActivation;
                if (activation == null) { error = "no DriveObjectActivation"; return null; }
                string state = DriveActivationRules.StateOf(activation.ActivationState.ToString());
                if (state == null) error = "undeclared ActivationState " + activation.ActivationState;
                return state;
            }
            catch (BridgeException failure) { error = failure.Message; return null; }
            catch (Exception failure) { error = failure.GetType().Name + ": " + failure.Message; return null; }
        }

        // Every drive object of every touched container, keyed hardwarePath#driveId, with its activation state (null when unreadable).
        private static Dictionary<string, string> DriveContainerStates(IEnumerable<DriveActivationTarget> targets, JObject errors)
        {
            var states = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var target in targets.GroupBy(t => t.HostPath, StringComparer.Ordinal).Select(group => group.First()))
            {
                bool byIndex = DriveObjectRules.ByIndex(target.Numbers);
                for (int i = 0; i < target.Container.Count; i++)
                {
                    string key = DriveMotorDataRules.Key(target.HostPath, DriveObjectRules.DriveId(byIndex, target.Numbers[i], i));
                    states[key] = DriveActivationState(target.Container[i], out string error);
                    if (error != null && errors != null) errors[key] = error;
                }
            }
            return states;
        }

        private static bool DriveHasSafetyTelegram(DriveObject driveObject)
        {
            try { return driveObject.Telegrams.Any(telegram => telegram.Type == TelegramType.SafetyTelegram); }
            catch (Exception) { return true; } // An unreadable telegram list cannot prove that no PROFIsafe telegram is affected.
        }

        // Prepare (write=false) returns the preview; apply (write=true) rechecks every row, writes, reads back and reports the cascade.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveActivationSet(EngineeringChange change, Project project, bool write)
        {
            var rows = DriveActivationRules.Parse(DriveActivationRules.ActivationKind, change.Payload);
            var targets = new List<DriveActivationTarget>();
            foreach (var row in rows)
            {
                var target = DriveActivationResolve(project, row, targets);
                DriveActivationOf(target.Object);
                target.Before = DriveActivationState(target.Object, out _);
                target.Status = DriveActivationRules.Status(row, target.Before, write);
                // A PROFIsafe telegram belongs to the safety program; switching its drive object on or off changes F-I/O.
                if (target.Status == "write" && DriveHasSafetyTelegram(target.Object))
                    throw new BridgeException("SafetyBoundary", row.Label + " carries a PROFIsafe (safety) telegram or its telegrams cannot be read; its activation changes F-I/O and belongs to the safety workflows. Nothing was written.");
                targets.Add(target);
            }
            DriveActivationRules.RequireSomeWrite(targets.Select(t => t.Status));
            var errors = new JObject();
            var before = DriveContainerStates(targets, errors);
            var targetKeys = new HashSet<string>(targets.Select(t => t.Key), StringComparer.Ordinal);
            var result = new JObject
            {
                ["rows"] = new JArray(targets.Select(t => new JObject { ["hardwarePath"] = t.Row.Handle["hardwarePath"].DeepClone(), [DriveObjectRules.Handle(t.Row.Handle)] = t.Row.Handle[DriveObjectRules.Handle(t.Row.Handle)].DeepClone(),
                    ["identity"] = t.Identity, ["before"] = DriveObjectRules.Text(t.Before), ["after"] = t.Row.State, ["status"] = t.Status })),
                ["affectedDriveObjects"] = DriveActivationRules.Affected(before.Select(pair => (pair.Key, pair.Value, targetKeys.Contains(pair.Key)))),
                ["unreadableStates"] = errors.Count == 0 ? null : errors,
                ["writeCount"] = targets.Count(t => t.Status == "write"),
            };
            if (!write) return result;
            var telegramsBefore = targets.ToDictionary(t => t.Key, t => DriveTelegramSummary(t.Object), StringComparer.Ordinal);
            var writes = targets.Where(t => t.Status == "write").ToList();
            var cascaded = new JArray();
            CompensatingWrites.Apply(writes, t =>
            {
                // An earlier write of this change can already have brought this object to the requested state.
                if (DriveActivationState(t.Object, out _) == t.Row.State) { cascaded.Add(t.Row.Label); return; }
                var state = (DriveObjectActivationState)Enum.Parse(typeof(DriveObjectActivationState), DriveActivationRules.ActivationStates[t.Row.State]);
                if (!DriveActivationOf(t.Object).ChangeActivationState(state))
                    throw new InvalidOperationException("Startdrive's ChangeActivationState(" + state + ") returned false");
            }, t =>
            {
                if (DriveActivationState(t.Object, out _) == t.Before) return;
                DriveActivationOf(t.Object).ChangeActivationState((DriveObjectActivationState)Enum.Parse(typeof(DriveObjectActivationState), DriveActivationRules.ActivationStates[t.Before]));
            }, t => t.Row.Label);
            var afterErrors = new JObject();
            var after = DriveContainerStates(targets, afterErrors);
            var readback = DriveActivationRules.Verify(targets.Select(t => t.Row).ToList(), targets.Select(t => t.Before).ToList(), targets.Select(t => DriveActivationState(t.Object, out _)).ToList());
            var telegrams = new JArray(targets.Select(t => new JObject { ["target"] = t.Row.Label, ["before"] = telegramsBefore[t.Key], ["after"] = DriveTelegramSummary(t.Object) }));
            result["readback"] = new JObject { ["targets"] = readback, ["reachedThroughEarlierWrite"] = cascaded,
                ["cascade"] = DriveActivationRules.Cascade(before, after, targetKeys), ["statesAfter"] = new JObject(after.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new JProperty(p.Key, DriveObjectRules.Text(p.Value)))),
                ["unreadableStatesAfter"] = afterErrors.Count == 0 ? null : afterErrors, ["telegrams"] = telegrams,
                ["basis"] = "ActivationState of every drive object of every touched DriveObjectContainer, read before and after the writes; cascade lists the drive objects no row targets whose state changed. telegrams lists each target's telegram types and numbers before and after." };
            return result;
        }

        // Telegram types and numbers of one drive object; a deactivated object may drop its telegrams. Never throws.
        private static JToken DriveTelegramSummary(DriveObject driveObject)
        {
            try { return new JArray(driveObject.Telegrams.Select(telegram => telegram.Type + ":" + telegram.TelegramNumber)); }
            catch (Exception error) { return new JObject { ["readError"] = error.GetType().Name }; }
        }

        // The change fingerprint: identity and activation state of every drive object of every touched container.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveActivationFingerprint(EngineeringChange change, Project project)
        {
            var targets = new List<DriveActivationTarget>();
            foreach (var row in DriveActivationRules.Parse(DriveActivationRules.ActivationKind, change.Payload)) targets.Add(DriveActivationResolve(project, row, targets));
            var states = DriveContainerStates(targets, new JObject());
            return new JObject { ["targets"] = new JArray(targets.Select(t => t.Identity)), ["states"] = new JObject(states.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new JProperty(p.Key, DriveObjectRules.Text(p.Value)))) };
        }

        private static FunctionInUse DriveFunctionInUse(DriveObject driveObject)
        {
            try
            {
                return DriveFunctions(driveObject).FunctionInUse
                    ?? throw new BridgeException("UnsupportedCapability", "The drive object exposes no DriveFunctionInterface.FunctionInUse; Startdrive offers it for third-generation drives (G220, S200 family) only.");
            }
            catch (EngineeringException error) { throw new BridgeException("UnsupportedCapability", "Startdrive refuses FunctionInUse on this drive object: " + error.Message); }
        }

        // The function's state from the parameter Startdrive adds with it (DriveActivationRules.FunctionIndicator), looked up with
        // DriveParameterComposition.Find so a parameter added by the write is seen.
        private static string DriveFunctionState(DriveObject driveObject, string function, out JObject evidence)
        {
            evidence = null;
            string name = DriveActivationRules.FunctionIndicator(function);
            if (name == null) return null;
            DriveParameter parameter; object value = null;
            try
            {
                parameter = driveObject.Parameters.Find(name);
                if (parameter != null) value = DriveLimit(() => parameter.Value);
            }
            catch (Exception error) { evidence = new JObject { ["parameter"] = name, ["readError"] = error.GetType().Name }; return null; }
            evidence = new JObject { ["parameter"] = name, ["listed"] = parameter != null, ["value"] = DriveText(value) };
            return DriveActivationRules.FunctionStateOf(parameter != null, value);
        }

        // Prepare (write=false) returns the preview; apply (write=true) rechecks every row, calls Activate/Deactivate, reads back and records side effects.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveFunctionInUseSet(EngineeringChange change, Project project, bool write)
        {
            var rows = DriveActivationRules.Parse(DriveActivationRules.FunctionKind, change.Payload);
            var targets = new List<DriveActivationTarget>(); var preview = new JArray();
            foreach (var row in rows)
            {
                var target = DriveActivationResolve(project, row, targets);
                DriveFunctionInUse(target.Object);
                target.Before = DriveFunctionState(target.Object, row.Function, out var evidence);
                target.Status = DriveActivationRules.Status(row, target.Before, write);
                targets.Add(target);
                preview.Add(new JObject { ["hardwarePath"] = row.Handle["hardwarePath"].DeepClone(), [DriveObjectRules.Handle(row.Handle)] = row.Handle[DriveObjectRules.Handle(row.Handle)].DeepClone(),
                    ["identity"] = target.Identity, ["function"] = row.Function, ["before"] = DriveObjectRules.Text(target.Before), ["after"] = row.State, ["status"] = target.Status, ["indicator"] = evidence });
            }
            DriveActivationRules.RequireSomeWrite(targets.Select(t => t.Status));
            var result = new JObject { ["rows"] = preview, ["writeCount"] = targets.Count(t => t.Status == "write"),
                ["dependentParameters"] = null,
                ["dependentParametersReason"] = "FunctionInUse exposes no list of the parameters a function switch resets; apply records every parameter of each written drive object whose value changed (readbacks role drive-function-side-effects)." };
            if (!write) return result;
            var objects = targets.Where(t => t.Status == "write").GroupBy(t => t.Key, StringComparer.Ordinal).Select(group => group.First()).ToList();
            var snapshots = objects.ToDictionary(t => t.Key, t => { var values = CaptureDriveSnapshot(t.Object, out bool complete); return (Values: values, Complete: complete); }, StringComparer.Ordinal);
            CompensatingWrites.Apply(targets.Where(t => t.Status == "write").ToList(), t =>
            {
                var key = (FunctionKeys)Enum.Parse(typeof(FunctionKeys), t.Row.Function);
                var functions = DriveFunctionInUse(t.Object);
                if (!(t.Row.State == "active" ? functions.Activate(key) : functions.Deactivate(key)))
                    throw new InvalidOperationException("Startdrive's FunctionInUse." + (t.Row.State == "active" ? "Activate" : "Deactivate") + "(" + key + ") returned false");
            }, t =>
            {
                var key = (FunctionKeys)Enum.Parse(typeof(FunctionKeys), t.Row.Function);
                var functions = DriveFunctionInUse(t.Object);
                if (t.Before == "active") functions.Activate(key); else functions.Deactivate(key);
            }, t => t.Row.Label);
            // Natively the parameter list of a drive object resolved before the switch does not show the parameters the switch adds,
            // so the readback and the side-effect snapshot resolve every drive object again.
            var fresh = new Dictionary<string, DriveObject>(StringComparer.Ordinal);
            foreach (var target in targets)
                if (!fresh.ContainsKey(target.Key)) fresh[target.Key] = DriveActivationResolve(project, target.Row, new List<DriveActivationTarget>()).Object;
            var afterStates = new List<string>(); var indicators = new JArray();
            foreach (var target in targets) { afterStates.Add(DriveFunctionState(fresh[target.Key], target.Row.Function, out var evidence)); indicators.Add(evidence); }
            var sideEffects = new JArray(); var safety = new JArray();
            foreach (var target in objects)
            {
                var after = CaptureDriveSnapshot(fresh[target.Key], out bool afterComplete);
                var snapshot = snapshots[target.Key];
                sideEffects.Add(new JObject { ["target"] = target.Key, ["sideEffects"] = DriveWriteRules.SideEffects(snapshot.Values, after, new HashSet<string>(), snapshot.Complete && afterComplete) });
                foreach (string name in DriveActivationRules.SafetyChanges(snapshot.Values, after)) safety.Add(target.Key + " " + name);
            }
            change.Readbacks.Add(new JObject { ["role"] = "drive-function-side-effects", ["targets"] = sideEffects });
            if (safety.Count > 0)
                throw new BridgeException("MutationVerificationFailed", "The function change also changed Safety Integrated parameters (" + string.Join(", ", safety.Take(8)) + "); safety settings belong to the safety workflows. Restore the checkpoint before further changes.",
                    new JObject { ["safetyParameters"] = safety });
            result["readback"] = new JObject { ["targets"] = DriveActivationRules.Verify(targets.Select(t => t.Row).ToList(), targets.Select(t => t.Before).ToList(), afterStates), ["indicators"] = indicators };
            return result;
        }

        // The change fingerprint: identity and the function states of every row.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveFunctionInUseFingerprint(EngineeringChange change, Project project)
        {
            var targets = new List<DriveActivationTarget>(); var result = new JObject();
            foreach (var row in DriveActivationRules.Parse(DriveActivationRules.FunctionKind, change.Payload))
            {
                var target = DriveActivationResolve(project, row, targets);
                targets.Add(target);
                result[DriveActivationRules.Key(row)] = new JObject { ["identity"] = target.Identity, ["state"] = DriveObjectRules.Text(DriveFunctionState(target.Object, row.Function, out var evidence)), ["indicator"] = evidence };
            }
            return result;
        }
    }
}
