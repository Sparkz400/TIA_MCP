#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.MC.Drives;

namespace TiaMcp.Openness.V21
{
    // drive_parameter_connect: BICO write and reconnect on offline drive objects. Each row connects a target p-parameter (a BICO
    // sink) to a source parameter by assigning the source DriveParameter to the target's DriveParameter.Value, sets a constant,
    // or removes the interconnection (the constant 0). Targets and sources resolve only in the public DriveObject.Parameters
    // composition (never the undocumented advanced composition); a source listed only by ReadParameters yields a
    // ReadDriveParameter, which is not a DriveParameter, and refuses. Every row is checked before the first write (names,
    // protected and safety numbers, the target's Value access from GetAttributeInfos, the current value, constant type and
    // limits). Readback compares the reference identity (hardware path, driveId, parameter name, number, array index, bit),
    // never a display text. Startdrive types stay in NoInlining methods reached through Startdrive(...).
    internal sealed partial class OpennessSession
    {
        private sealed class DriveBicoPlan
        {
            internal DriveBicoRules.Row Row;
            internal DriveObject TargetObject;
            internal string TargetObjectKey, Status;
            internal DriveParameter Target, Source;
            internal JObject TargetIdentity, SourceIdentity, Current;
            internal object Before, Value;
        }

        // The hardware path and driveId of every drive object a reference may point at: the payload's own objects first, then, on
        // the first reference to another object, every drive object discovery finds.
        private sealed class DriveBicoOwners
        {
            internal readonly Dictionary<DriveObject, (string Path, string DriveId)> Known = new Dictionary<DriveObject, (string, string)>();
            internal Project Project;
            internal bool Discovered;
        }

        private static readonly Regex DriveBicoBit = new Regex(@"\.(\d{1,2})$", RegexOptions.CultureInvariant);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private DriveObject DriveBicoObject(Project project, JObject handle, DriveBicoOwners owners, out JObject identity)
        {
            var driveObject = ChangeDriveObject(project, handle, out identity);
            if (!owners.Known.ContainsKey(driveObject)) owners.Known.Add(driveObject, (identity.Value<string>("hardwarePath"), identity.Value<string>("driveId")));
            return driveObject;
        }

        // The owner of a reference: its parent chain up to the DriveObject, located among the known objects or, once, by discovery.
        private static (string Path, string DriveId) DriveBicoOwner(DriveParameter parameter, DriveBicoOwners owners)
        {
            DriveObject owner = null;
            IEngineeringObject parent = parameter.Parent;
            for (int depth = 0; depth < 6 && parent != null; depth++)
            {
                if (parent is DriveObject found) { owner = found; break; }
                parent = parent.Parent;
            }
            if (owner == null) return (null, null);
            if (owners.Known.TryGetValue(owner, out var known)) return known;
            if (!owners.Discovered && owners.Project != null)
            {
                owners.Discovered = true;
                foreach (var host in DriveHosts(owners.Project, new ScanBudget(50000), new JArray(), null))
                {
                    try
                    {
                        var objects = host.Container.DriveObjects.ToList();
                        var numbers = DriveObjectNumbers(objects, new Exception[objects.Count]);
                        bool byIndex = DriveObjectRules.ByIndex(numbers);
                        for (int i = 0; i < objects.Count; i++)
                            if (!owners.Known.ContainsKey(objects[i])) owners.Known.Add(objects[i], (host.Path, DriveObjectRules.DriveId(byIndex, numbers[i], i)));
                    }
                    catch (Exception) { }
                }
                if (owners.Known.TryGetValue(owner, out known)) return known;
            }
            return (null, null);
        }

        // The identity of one parameter object: its drive object's hardware path and driveId, and its own name, number, array index and bit.
        private static JObject DriveBicoIdentity(DriveParameter parameter, DriveBicoOwners owners)
        {
            var owner = DriveBicoOwner(parameter, owners);
            string name = parameter.Name;
            var bit = DriveBicoBit.Match(name ?? "");
            return DriveBicoRules.Identity(owner.Path, owner.DriveId, name, parameter.Number, parameter.ArrayIndex, bit.Success ? int.Parse(bit.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : (int?)null);
        }

        // The current value as this kind reports it: a reference with the source identity, or drive_observe's scalar/unavailable object.
        private static JObject DriveBicoValue(DriveParameter parameter, DriveBicoOwners owners, out object native, out int? sourceNumber)
        {
            sourceNumber = null;
            try { native = parameter.Value; }
            catch (Exception) { native = null; return new JObject { ["kind"] = "unavailable", ["reason"] = "Native value could not be read." }; }
            if (native is DriveParameter source)
            {
                try
                {
                    sourceNumber = source.Number;
                    var identity = DriveBicoIdentity(source, owners);
                    return DriveBicoRules.ReferenceValue(identity, identity["hardwarePath"].Type == JTokenType.Null ? "The drive object of the BICO source is not among the discovered drive objects." : null);
                }
                catch (Exception) { return new JObject { ["kind"] = "unavailable", ["reason"] = "The BICO source could not be identified." }; }
            }
            object value = native;
            return DriveValueOf(() => value, out _);
        }

        // A parameter of the public DriveObject.Parameters composition by exact name, and for name.b its bit from Bits.
        private static DriveParameter DriveBicoParameter(DriveObject driveObject, DriveBicoRules.ParameterName name, string label, bool source)
        {
            var parameter = driveObject.Parameters.Find(name.Parameter);
            if (parameter == null || !string.Equals(parameter.Name, name.Parameter, StringComparison.Ordinal))
            {
                ReadDriveParameter read = null;
                try { read = driveObject.ReadParameters.Find(name.Parameter); } catch (Exception) { }
                if (read != null && string.Equals(read.Name, name.Parameter, StringComparison.Ordinal))
                    throw source
                        ? new BridgeException("UnsupportedParameterValue", label + ": " + name.Parameter + " is listed only by DriveObject.ReadParameters, which yields a ReadDriveParameter, not a DriveParameter; it cannot be assigned as a BICO source through the public API. Nothing was written.")
                        : new BridgeException("ReadOnlyParameter", label + ": " + name.Parameter + " is listed only by DriveObject.ReadParameters, not among the accessible parameters. Nothing was written.");
                throw new BridgeException("ParameterNotFound", label + ": the drive object lists no parameter with the exact name " + name.Parameter + " in DriveObject.Parameters or ReadParameters.");
            }
            if (name.Bit == null) return parameter;
            DriveParameter bit = null; var names = new JArray();
            try { bit = parameter.Bits.Find(name.Text); } catch (Exception) { }
            if (bit != null && string.Equals(bit.Name, name.Text, StringComparison.Ordinal)) return bit;
            bit = null;
            try
            {
                foreach (var candidate in parameter.Bits)
                {
                    if (names.Count == 64) break;
                    names.Add(candidate.Name);
                    if (string.Equals(candidate.Name, name.Text, StringComparison.Ordinal)) { bit = candidate; break; }
                }
            }
            catch (Exception) { }
            return bit ?? throw new BridgeException("ParameterNotFound", label + ": " + name.Parameter + " has no bit named " + name.Text + " in its Bits composition.", new JObject { ["bits"] = names });
        }

        // GetAttributeInfos() of the target: every declaration named Value with its read and write access.
        private static List<(bool Read, bool Write)> DriveBicoAccess(DriveParameter target, out JArray supportedTypes)
        {
            var result = new List<(bool, bool)>(); supportedTypes = new JArray();
            foreach (var info in ((IEngineeringObject)target).GetAttributeInfos().Where(info => info.Name == "Value"))
            {
                result.Add(((info.AccessMode & EngineeringAttributeAccessMode.Read) != 0, (info.AccessMode & EngineeringAttributeAccessMode.Write) != 0));
                try { foreach (var type in info.SupportedTypes ?? Enumerable.Empty<Type>()) supportedTypes.Add(type?.FullName); } catch (Exception) { }
            }
            return result;
        }

        // The native value of a constant: the target's current scalar type, else the type of its declared limits; never guessed.
        private static object DriveBicoConstant(DriveBicoRules.Row row, double value, object before, DriveParameter target)
        {
            object min = DriveLimit(() => target.MinValue), max = DriveLimit(() => target.MaxValue);
            Type type = before != null && !(before is DriveParameter) ? before.GetType() : min?.GetType() ?? max?.GetType();
            if (type == null) throw new BridgeException("UnsupportedParameterValue", row.Label + ": the native type of " + row.Target.Name.Text + " cannot be established (no scalar value and no declared limits). Nothing was written.");
            object converted;
            if (type == typeof(bool))
            {
                if (value != 0 && value != 1) throw new BridgeException("InvalidRequest", row.Label + ": " + row.Target.Name.Text + " is Boolean; the constant must be 0 or 1. Nothing was written.");
                converted = value == 1;
            }
            else if (type.IsEnum || type.IsPrimitive || type == typeof(decimal))
            {
                var underlying = type.IsEnum ? Enum.GetUnderlyingType(type) : type;
                bool integral = underlying != typeof(float) && underlying != typeof(double) && underlying != typeof(decimal);
                if (integral && Math.Floor(value) != value) throw new BridgeException("InvalidRequest", row.Label + ": " + row.Target.Name.Text + " is integral (" + type.Name + "); the constant must be a whole number. Nothing was written.");
                try
                {
                    converted = integral ? Convert.ChangeType(Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture), underlying, System.Globalization.CultureInfo.InvariantCulture)
                        : Convert.ChangeType(value, underlying, System.Globalization.CultureInfo.InvariantCulture);
                }
                catch (OverflowException) { throw new BridgeException("InvalidRequest", row.Label + ": the constant is outside the range of " + type.Name + ". Nothing was written."); }
                if (type.IsEnum) converted = Enum.ToObject(type, converted);
            }
            else throw new BridgeException("UnsupportedParameterValue", row.Label + ": " + row.Target.Name.Text + " holds " + type.FullName + ", which takes no numeric constant. Nothing was written.");
            DriveWriteRules.RequireWithinLimits(row.Label + " " + row.Target.Name.Text, converted, min, max);
            return converted;
        }

        // Every row resolved and checked against the unchanged project; nothing is written here.
        private static Device DriveBicoDevice(IEngineeringObject item)
        {
            for (int depth = 0; item != null && depth < 64; depth++, item = item.Parent)
                if (item is Device device) return device;
            throw new BridgeException("DriveObjectNotFound", "The device that owns a drive object could not be resolved within the native hierarchy.");
        }

        private List<DriveBicoPlan> DriveBicoPlans(Project project, List<DriveBicoRules.Row> rows, DriveBicoOwners owners, Dictionary<string, JObject> objectIdentities)
        {
            var plans = new List<DriveBicoPlan>();
            foreach (var row in rows)
            {
                var plan = new DriveBicoPlan { Row = row, TargetObjectKey = DriveMotorDataRules.HandleKey(row.Target.Handle) };
                plan.TargetObject = DriveBicoObject(project, row.Target.Handle, owners, out var targetObjectIdentity);
                objectIdentities[plan.TargetObjectKey] = targetObjectIdentity;
                plan.Target = DriveBicoParameter(plan.TargetObject, row.Target.Name, row.Label + ".target", false);
                plan.TargetIdentity = DriveBicoIdentity(plan.Target, owners);
                if (row.Kind == DriveBicoRules.Connect)
                {
                    string sourceKey = DriveMotorDataRules.HandleKey(row.Source.Handle);
                    var sourceObject = DriveBicoObject(project, row.Source.Handle, owners, out var sourceObjectIdentity);
                    objectIdentities[sourceKey] = sourceObjectIdentity;
                    plan.Source = DriveBicoParameter(sourceObject, row.Source.Name, row.Label + ".source", true);
                    plan.SourceIdentity = DriveBicoIdentity(plan.Source, owners);
                    // Startdrive refuses a source on another device at the setter ("The BiCo parameter to be connected should
                    // be under the same device!", 9 December 2026); refuse it here, before any write.
                    if (!Equals(DriveBicoDevice(plan.TargetObject), DriveBicoDevice(sourceObject)))
                        throw new BridgeException("InvalidRequest", row.Label + ": the source " + row.Source.Name.Text + " is on another device than the target " + row.Target.Name.Text
                            + "; Startdrive connects a BICO sink only to a source of the same device. Transfer the signal through the telegram or the controller instead. Nothing was written.");
                }
                plan.Current = DriveBicoValue(plan.Target, owners, out plan.Before, out int? currentSource);
                DriveBicoRules.RequireNotProtected(row, plan.Target.Number, plan.Source?.Number, currentSource);
                DriveBicoRules.RequireWritable(row, DriveBicoAccess(plan.Target, out var supportedTypes));
                if (row.Kind == DriveBicoRules.Connect && supportedTypes.Count > 0 && plan.Current.Value<string>("kind") != "reference"
                    && !supportedTypes.Any(type => (string)type == typeof(DriveParameter).FullName || (string)type == typeof(object).FullName))
                    throw new BridgeException("UnsupportedParameterValue", row.Label + ": " + row.Target.Name.Text + " declares Value types " + string.Join(", ", supportedTypes)
                        + ", none of which is a DriveParameter; it is not a BICO sink. Nothing was written.");
                plan.Status = DriveBicoRules.Status(row, plan.Current, plan.SourceIdentity);
                if (plan.Status == "write")
                    plan.Value = row.Kind == DriveBicoRules.Connect ? plan.Source : DriveBicoConstant(row, row.Kind == DriveBicoRules.Constant ? row.Constant : 0, plan.Before, plan.Target);
                plans.Add(plan);
            }
            return plans;
        }

        private static JObject DriveBicoPlanned(DriveBicoPlan plan) => plan.Row.Kind == DriveBicoRules.Connect
            ? DriveBicoRules.ReferenceValue(plan.SourceIdentity)
            : new JObject { ["kind"] = "scalar", ["constant"] = plan.Row.Kind == DriveBicoRules.Constant ? plan.Row.Constant : 0, ["type"] = plan.Value?.GetType().FullName ?? plan.Before?.GetType().FullName };

        // Prepare (write=false) returns the preview; apply (write=true) checks every row again, writes, reads back by identity and records side effects.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveParameterConnect(EngineeringChange change, Project project, bool write)
        {
            var rows = DriveBicoRules.Rows(change.Payload);
            var owners = new DriveBicoOwners { Project = project };
            var objectIdentities = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var plans = DriveBicoPlans(project, rows, owners, objectIdentities);
            var writes = plans.Where(plan => plan.Status == "write").ToList();
            if (writes.Count == 0) throw new BridgeException("InvalidRequest", "Every row already holds its planned source or constant; nothing would change.");
            var preview = new JArray(plans.Select(plan => new JObject
            {
                ["index"] = plan.Row.Index, ["kind"] = plan.Row.Kind, ["status"] = plan.Status,
                ["target"] = new JObject { ["hardwarePath"] = plan.Row.Target.Handle["hardwarePath"].DeepClone(), [DriveObjectRules.Handle(plan.Row.Target.Handle)] = plan.Row.Target.Handle[DriveObjectRules.Handle(plan.Row.Target.Handle)].DeepClone(),
                    ["name"] = plan.Row.Target.Name.Text, ["identity"] = plan.TargetIdentity },
                ["source"] = plan.SourceIdentity, ["constant"] = plan.Row.Kind == DriveBicoRules.Connect ? null : (JToken)(plan.Row.Kind == DriveBicoRules.Constant ? plan.Row.Constant : 0),
                ["before"] = plan.Current, ["after"] = plan.Status == "write" ? DriveBicoPlanned(plan) : plan.Current.DeepClone(),
            }));
            var result = new JObject { ["rows"] = preview, ["writeCount"] = writes.Count, ["driveObjects"] = new JObject(objectIdentities.Select(pair => new JProperty(pair.Key, pair.Value))),
                ["basis"] = "Targets and sources resolve by exact name in DriveObject.Parameters (bits through DriveParameter.Bits). A reference is identified by the hardware path and driveId of its drive object and the parameter's name, number, array index and bit; readback compares that identity, never a display text." };
            if (!write) return result;
            var objects = writes.GroupBy(plan => plan.TargetObjectKey).Select(group => (Key: group.Key, Object: group.First().TargetObject, Written: new HashSet<string>(group.Select(plan => plan.Target.Name), StringComparer.Ordinal))).ToList();
            var snapshots = objects.Select(item => { var values = CaptureDriveSnapshot(item.Object, out bool complete); return (Values: values, Complete: complete); }).ToList();
            CompensatingWrites.Apply(writes, plan => plan.Target.Value = plan.Value, plan => plan.Target.Value = plan.Before, plan => plan.Row.Label + " " + plan.Row.Target.Name.Text);
            var readback = new JArray();
            foreach (var plan in writes)
            {
                var actual = DriveBicoValue(plan.Target, owners, out _, out _);
                if (!DriveBicoRules.ReadbackMatches(plan.Row, plan.SourceIdentity, actual))
                    throw new BridgeException("MutationVerificationFailed", plan.Row.Label + ": the readback of " + plan.Row.Target.Name.Text + " differs from the planned " + plan.Row.Kind
                        + " (identity compared, not display text). Restore the checkpoint with change_restore before further changes.", new JObject { ["expected"] = DriveBicoPlanned(plan), ["actual"] = actual });
                readback.Add(new JObject { ["index"] = plan.Row.Index, ["target"] = plan.TargetIdentity, ["kind"] = plan.Row.Kind, ["value"] = actual });
            }
            result["readback"] = readback;
            var sideEffects = new JArray();
            for (int i = 0; i < objects.Count; i++)
            {
                var after = CaptureDriveSnapshot(objects[i].Object, out bool afterComplete);
                sideEffects.Add(new JObject { ["driveObject"] = objects[i].Key, ["sideEffects"] = DriveWriteRules.SideEffects(snapshots[i].Values, after, objects[i].Written, snapshots[i].Complete && afterComplete) });
            }
            change.Readbacks.Add(new JObject { ["role"] = "drive-parameter-connect-side-effects", ["driveObjects"] = sideEffects });
            return result;
        }

        // The change fingerprint: identity of every named drive object, every target's current value (a reference with its source
        // identity) and every source's identity, so apply refuses StaleRevision after any change to them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveParameterConnectFingerprint(EngineeringChange change, Project project)
        {
            var rows = DriveBicoRules.Rows(change.Payload);
            var owners = new DriveBicoOwners { Project = project };
            var result = new JObject();
            foreach (var row in rows)
            {
                var target = DriveBicoObject(project, row.Target.Handle, owners, out var targetIdentity);
                var parameter = target.Parameters.Find(row.Target.Name.Parameter);
                JObject source = null, sourceIdentity = null;
                if (row.Kind == DriveBicoRules.Connect)
                {
                    var sourceObject = DriveBicoObject(project, row.Source.Handle, owners, out sourceIdentity);
                    var sourceParameter = sourceObject.Parameters.Find(row.Source.Name.Parameter);
                    source = sourceParameter == null ? null : DriveBicoIdentity(sourceParameter, owners);
                }
                result[row.Label] = new JObject { ["targetObject"] = targetIdentity, ["target"] = parameter == null ? null : DriveBicoValue(parameter, owners, out _, out _),
                    ["sourceObject"] = sourceIdentity, ["source"] = source };
            }
            return result;
        }
    }
}
