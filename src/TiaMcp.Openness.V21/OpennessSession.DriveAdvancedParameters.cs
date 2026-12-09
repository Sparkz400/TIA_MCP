#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.MC.Drives;

namespace TiaMcp.Openness.V21
{
    // The explicitly non-public advanced-parameter fallback (#369; rules and policy in DriveAdvancedParameterRules). Reached only
    // through Startdrive(...) like all drive code, and only after DriveAdvancedParameterRules refused nothing: the Host option
    // --enable-non-public-composition (Program.NonPublicComposition) and, for drive_observe, allowNonPublicComposition: true.
    // GetComposition("AdvancedParameters") is called on IEngineeringObject (documented); only documented members of the returned
    // DriveParameterComposition (Find(string), Count) and of DriveParameter are used. Reads only.
    internal sealed partial class OpennessSession
    {
        private readonly AdvancedCompositionCache<object, object> _advancedCompositions = new AdvancedCompositionCache<object, object>();

        // Session and project changes and every operation that may change the project drop the memo (ObserveIndexOperation).
        private void ClearAdvancedCompositions() => _advancedCompositions.Clear();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private DriveAdvancedParameterRules.Probe<object> AdvancedComposition(DriveObject driveObject) =>
            _advancedCompositions.Get(driveObject, name => AdvancedCompositionNative(driveObject, name), typeof(DriveParameterComposition).Name);

        // The one native call of the fallback; the rules pass DriveAdvancedParameterRules.CompositionName and no other name. A
        // non-DriveParameterComposition result is classified as an error by the rules.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object AdvancedCompositionNative(DriveObject driveObject, string name) => ((IEngineeringObject)driveObject).GetComposition(name);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string StartdriveAssemblyVersion()
        {
            try { return typeof(DriveObject).Assembly.GetName().Version.ToString(); }
            catch (Exception) { return null; }
        }

        // drive_observe: the requested names on one drive object; null when the composition is not available there.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject ObserveAdvancedParameters(DriveObject driveObject, IReadOnlyList<string> names, out string status, out string reason)
        {
            var probe = AdvancedComposition(driveObject);
            status = probe.Status; reason = probe.Reason;
            JObject read = null;
            if (probe.Status == DriveAdvancedParameterRules.Available)
            {
                var composition = (DriveParameterComposition)probe.Composition;
                read = DriveAdvancedParameterRules.ReadRows(names, name =>
                {
                    var parameter = composition.Find(name);
                    return parameter == null ? null : DriveParameterRow(parameter);
                });
            }
            return DriveAdvancedParameterRules.ObservedBlock(probe.ToJson(), read);
        }

        private void RecordAdvancedProbe(string operation, IReadOnlyCollection<string> statuses)
        {
            _advancedCompositions.LastProbe = new JObject
            {
                ["probe"] = DriveAdvancedParameterRules.Overall(statuses), ["operation"] = operation,
                ["observedAtUtc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                ["driveObjects"] = statuses.Count, ["available"] = statuses.Count(s => s == DriveAdvancedParameterRules.Available),
                ["absent"] = statuses.Count(s => s == DriveAdvancedParameterRules.Absent), ["error"] = statuses.Count(s => s == DriveAdvancedParameterRules.Error),
                ["startdriveAssemblyVersion"] = StartdriveAssemblyVersion(), ["nativeCompositionCalls"] = _advancedCompositions.NativeCalls,
            };
        }

        private JObject AdvancedParametersCapability() =>
            DriveAdvancedParameterRules.CapabilityRow(Program.NonPublicComposition, _advancedCompositions.LastProbe, 21);

        // drive_advanced_parameters_probe: per drive object, whether GetComposition("AdvancedParameters") is available and,
        // for caller-named parameters, whether Find finds them. Reads no value and writes nothing.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveAdvancedParametersProbe(JObject args)
        {
            var names = DriveAdvancedParameterRules.ProbeRequest(args, Program.NonPublicComposition);
            var project = SelectProject(args);
            string wanted = args.Value<string>("hardwarePath");
            var lookup = new ScanBudget(50000);
            var budget = new ScanBudget(Limit(args, 500));
            var warnings = new JArray();
            var hosts = DriveHosts(project, lookup, warnings, null);
            if (string.IsNullOrWhiteSpace(wanted)) hosts.RemoveAll(host => host.Folded);
            else
            {
                hosts = hosts.Where(host => string.Equals(host.Path, wanted, StringComparison.Ordinal)).ToList();
                if (hosts.Count == 0)
                {
                    if (lookup.Truncated) throw new BridgeException("TraversalLimit", "Drive lookup reached its traversal bound; hardwarePath could not be resolved.");
                    throw new BridgeException("HardwareNotFound", "No drive item (DriveObjectContainer) matches hardwarePath.");
                }
            }
            var drives = new JArray(); var statuses = new List<string>(); bool truncated = false;
            foreach (var host in hosts)
            {
                var objects = new JArray();
                drives.Add(new JObject { ["hardwarePath"] = host.Path, ["devicePath"] = host.DevicePath, ["driveObjects"] = objects });
                if (host.ObjectsError != null) { warnings.Add(InspectionWarning(host.Path, host.ObjectsError)); continue; }
                var all = host.Container.DriveObjects.ToList();
                var errors = new Exception[all.Count];
                var handles = DriveObjectNumbers(all, errors);
                bool byIndex = DriveObjectRules.ByIndex(handles);
                for (int i = 0; i < all.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(wanted) && !host.Objects.Contains(all[i])) continue;
                    if (!budget.Take()) { truncated = true; break; }
                    var probe = AdvancedComposition(all[i]);
                    statuses.Add(probe.Status);
                    var row = probe.ToJson();
                    row["driveId"] = DriveObjectRules.DriveId(byIndex, handles[i], i);
                    row["driveObjectNumber"] = byIndex ? null : handles[i];
                    if (byIndex) row["driveObjectIndex"] = i;
                    if (probe.Status == DriveAdvancedParameterRules.Available)
                    {
                        var composition = (DriveParameterComposition)probe.Composition;
                        row["compositionCount"] = DriveRead(() => composition.Count);
                        var found = new JArray(); var notFound = new JArray(); var lookupErrors = new JArray();
                        foreach (string name in names)
                        {
                            try { if (composition.Find(name) != null) found.Add(name); else notFound.Add(name); }
                            catch (Exception error) { lookupErrors.Add(new JObject { ["parameter"] = name, ["exceptionType"] = error.GetType().Name, ["message"] = error.Message }); }
                        }
                        row["found"] = found; row["notFound"] = notFound; row["lookupErrors"] = lookupErrors;
                    }
                    objects.Add(row);
                }
                if (truncated) break;
            }
            RecordAdvancedProbe("drive_advanced_parameters_probe", statuses);
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            result["composition"] = DriveAdvancedParameterRules.CompositionName;
            result["provenance"] = DriveAdvancedParameterRules.Provenance;
            result["warning"] = DriveAdvancedParameterRules.Warning;
            result["probe"] = DriveAdvancedParameterRules.Overall(statuses);
            result["parameterNames"] = new JArray(names);
            result["drives"] = drives;
            result["capability"] = AdvancedParametersCapability();
            result["warnings"] = warnings;
            var completeness = InspectionCoverage(budget, warnings,
                "Per drive object: IEngineeringObject.GetComposition(\"AdvancedParameters\") (non-public name) classified available, absent or error; when available its Count and, for parameterNames, whether DriveParameterComposition.Find finds each name.",
                "No parameter value is read and nothing is written", "The composition is never enumerated",
                "A drive object that is not probed (maxItems) is not reported");
            if (lookup.Truncated || truncated) { completeness["scopeComplete"] = false; completeness["truncated"] = true; }
            result["completeness"] = completeness;
            return result;
        }
    }
}
