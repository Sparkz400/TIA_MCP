using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;

namespace TiaMcp.Openness.V21
{
    // hardware_service_probe: a read-only discovery aid for hardware whose data no typed route reaches (openness-gaps G-017).
    // It asks one hardware object for every public IEngineeringService type by reflection and reads what comes back. Native
    // calls: GetService<T>(), GetServiceInfos(), GetCompositionInfos(), GetInvocationInfos() (metadata only), getters of
    // simple-valued properties and GetAttributeInfos()/GetAttribute() of returned services. Never a setter, Invoke, Create,
    // Delete, GetComposition, Export/Import, compile or save.
    internal sealed partial class OpennessSession
    {
        private JObject HardwareServiceProbe(JObject args)
        {
            var project = SelectProject(args);
            string wanted = args.Value<string>("hardwarePath");
            bool includeSubitems = args.Value<bool?>("includeSubitems") == true;
            int maxTargets = HardwareServiceProbeRules.TargetLimit(args.Value<int?>("maxItems"));
            var lookup = new ScanBudget(50000);
            var hardware = DeviceItems(project, lookup).ToArray();
            if (lookup.Truncated) throw new BridgeException("TraversalLimit", "Hardware lookup reached its 50000-item traversal bound; the selection cannot be established.");
            bool isItem = hardware.Any(entry => string.Equals(entry.Path, wanted, StringComparison.Ordinal));
            Device device = null;
            if (!isItem && !string.IsNullOrWhiteSpace(wanted))
                device = EngineeringDeviceEntries(project).SingleOrDefault(entry => entry.Path == wanted)?.Item;
            var selection = HardwareServiceProbeRules.Select(hardware.Select(entry => entry.Path).ToArray(), wanted, device != null, includeSubitems, maxTargets);

            var warnings = new JArray();
            var assemblies = ServiceProbeAssemblies(out var candidates, out int genericSkipped, warnings);
            bool modifiedBefore = project.IsModified;
            var targets = new JArray();
            if (device != null) targets.Add(ProbeServices(device, wanted, "device", device.Name, SafeTypeIdentifier(device), candidates, warnings));
            foreach (int index in selection.Items)
            {
                var entry = hardware[index];
                targets.Add(ProbeServices(entry.Item, entry.Path, "deviceItem", entry.Item.Name, SafeTypeIdentifier(entry.Item), candidates, warnings));
            }
            bool modifiedAfter = project.IsModified;
            RecordIfThisReadModified(project, modifiedBefore, "hardware_service_probe");

            var result = Envelope();
            result["project"] = ProjectInfo(project);
            result["selection"] = new JObject { ["hardwarePath"] = wanted, ["kind"] = selection.Kind, ["includeSubitems"] = includeSubitems,
                ["maxItems"] = maxTargets, ["targets"] = targets.Count, ["subitemsAvailable"] = selection.SubitemsAvailable, ["truncated"] = selection.Truncated };
            result["discoveryAid"] = "Asks the selected objects for every public Openness service type and reads only what a returned service exposes through simple property getters and attributes. A null service means this object does not provide that type; it is evidence for an Openness gap only together with the assemblies listed here.";
            result["assemblies"] = assemblies;
            result["candidateTypes"] = new JArray(candidates.Select(type => type.FullName));
            result["genericServiceDefinitionsSkipped"] = genericSkipped;
            result["targets"] = targets;
            result["projectModifiedBefore"] = modifiedBefore;
            result["projectModifiedAfter"] = modifiedAfter;
            result["warnings"] = warnings;
            result["completeness"] = new JObject { ["complete"] = false, ["targetsTruncated"] = selection.Truncated,
                ["scope"] = "GetService<T>() for every public IEngineeringService type of the loaded public Siemens.Engineering assemblies (Add-In API excluded), the native service, composition and action infos of each target, and simple property values, attributes and method signatures of each returned service.",
                ["gaps"] = new JArray("Getters returning objects, compositions or collections are listed, not read", "Methods are listed as signatures and never invoked",
                    "Compositions are named, not opened (no GetComposition)", "Values limited to 4096 characters; sensitive names are excluded") };
            return result;
        }

        private static string SafeTypeIdentifier(HardwareObject item)
        {
            try { return item.TypeIdentifier; }
            catch (Exception) { return null; }
        }

        /// <summary>Loads every public Siemens.Engineering*.dll of the worker's API directory through the worker's resolver (so a
        /// product the session has not touched yet, such as Startdrive, still contributes its service types) and collects the
        /// candidate service types of all loaded public assemblies.</summary>
        private JArray ServiceProbeAssemblies(out List<Type> candidates, out int genericSkipped, JArray warnings)
        {
            var report = new JArray();
            var types = new List<Type>();
            var byName = new Dictionary<string, Assembly>(StringComparer.Ordinal);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = SafeAssemblyName(assembly);
                if (HardwareServiceProbeRules.IncludeAssembly(name) && !byName.ContainsKey(name)) byName[name] = assembly;
            }
            var names = new SortedSet<string>(byName.Keys, StringComparer.Ordinal);
            string[] files = Array.Empty<string>();
            try { files = Directory.GetFiles(_apiDirectory, "Siemens.Engineering*.dll"); }
            catch (Exception error) { warnings.Add(InspectionWarning(_apiDirectory, error)); }
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!HardwareServiceProbeRules.IncludeAssembly(name)) continue;
                names.Add(name); paths[name] = file;
            }
            var serviceInterface = typeof(IEngineeringService);
            foreach (string name in names)
            {
                var row = new JObject { ["name"] = name };
                report.Add(row);
                if (!byName.TryGetValue(name, out var assembly))
                {
                    try
                    {
                        // Assembly.Load by the installed identity goes through the worker's AssemblyResolve handler (LoadFrom the API directory).
                        assembly = Assembly.Load(AssemblyName.GetAssemblyName(paths[name]));
                        row["state"] = "loadedForProbe";
                    }
                    catch (Exception error)
                    {
                        row["state"] = "loadFailed"; row["error"] = HardwareServiceProbeRules.Truncate(error.GetType().Name + ": " + error.Message);
                        continue;
                    }
                }
                else row["state"] = "alreadyLoaded";
                row["version"] = SafeAssemblyVersion(assembly);
                Type[] exported;
                try { exported = assembly.GetExportedTypes(); }
                catch (ReflectionTypeLoadException error)
                {
                    exported = error.Types.Where(type => type != null).ToArray();
                    row["typesPartial"] = true;
                }
                catch (Exception error)
                {
                    row["state"] = "typesUnavailable"; row["error"] = HardwareServiceProbeRules.Truncate(error.GetType().Name + ": " + error.Message);
                    continue;
                }
                int count = 0;
                foreach (var type in exported)
                {
                    bool candidate, generic;
                    try { candidate = HardwareServiceProbeRules.IsCandidate(type, serviceInterface); generic = type.ContainsGenericParameters; }
                    catch (Exception) { candidate = generic = false; }
                    // Generic definitions go along only to be counted as skipped.
                    if (candidate || generic) { types.Add(type); if (candidate) count++; }
                }
                row["exportedTypes"] = exported.Length;
                row["serviceTypes"] = count;
            }
            candidates = HardwareServiceProbeRules.Candidates(types, serviceInterface, out genericSkipped);
            return report;
        }

        private static string SafeAssemblyName(Assembly assembly)
        {
            try { return assembly.GetName().Name; }
            catch (Exception) { return null; }
        }

        private static string SafeAssemblyVersion(Assembly assembly)
        {
            try { return assembly.GetName().Version?.ToString(); }
            catch (Exception) { return null; }
        }

        private static readonly MethodInfo GetServiceDefinition = typeof(IEngineeringServiceProvider).GetMethod("GetService", Type.EmptyTypes);

        private static JObject ProbeServices(object target, string path, string kind, string name, string typeIdentifier, List<Type> candidates, JArray warnings)
        {
            var row = new JObject { ["path"] = path, ["kind"] = kind, ["name"] = name, ["typeIdentifier"] = typeIdentifier, ["runtimeType"] = target.GetType().FullName };
            var provider = target as IEngineeringServiceProvider;
            var engineering = target as IEngineeringObject;
            // Native self-description: the declared service, composition and action infos (metadata only; nothing is opened or invoked).
            var declared = new List<Type>();
            var serviceInfos = new JArray();
            try
            {
                foreach (var info in provider?.GetServiceInfos() ?? Enumerable.Empty<EngineeringServiceInfo>())
                {
                    if (serviceInfos.Count >= HardwareServiceProbeRules.MaxInfos) { row["serviceInfosTruncated"] = true; break; }
                    var type = info?.Type;
                    serviceInfos.Add(new JObject { ["type"] = HardwareServiceProbeRules.TypeName(type), ["public"] = type?.IsVisible });
                    if (type != null) declared.Add(type);
                }
                row["serviceInfos"] = serviceInfos;
            }
            catch (Exception error) { row["serviceInfosError"] = HardwareServiceProbeRules.Truncate(error.GetType().Name + ": " + error.Message); }
            try
            {
                var compositions = new JArray();
                foreach (var info in engineering?.GetCompositionInfos() ?? Enumerable.Empty<EngineeringCompositionInfo>())
                {
                    if (compositions.Count >= HardwareServiceProbeRules.MaxInfos) { row["compositionInfosTruncated"] = true; break; }
                    compositions.Add(new JObject { ["name"] = info?.Name, ["type"] = HardwareServiceProbeRules.TypeName(info?.Type) });
                }
                row["compositionInfos"] = compositions;
            }
            catch (Exception error) { row["compositionInfosError"] = HardwareServiceProbeRules.Truncate(error.GetType().Name + ": " + error.Message); }
            try
            {
                var invocations = new JArray();
                foreach (var info in engineering?.GetInvocationInfos() ?? Enumerable.Empty<EngineeringInvocationInfo>())
                {
                    if (invocations.Count >= HardwareServiceProbeRules.MaxInfos) { row["invocationInfosTruncated"] = true; break; }
                    invocations.Add(new JObject { ["name"] = info?.Name, ["type"] = HardwareServiceProbeRules.TypeName(info?.Type),
                        ["parameters"] = new JArray((info?.ParameterInfos ?? (IList<EngineeringInvocationParameterInfo>)Array.Empty<EngineeringInvocationParameterInfo>()).Take(32)
                            .Select(parameter => new JObject { ["name"] = parameter?.Name, ["type"] = HardwareServiceProbeRules.TypeName(parameter?.Type) })) });
                }
                row["invocationInfos"] = invocations;
            }
            catch (Exception error) { row["invocationInfosError"] = HardwareServiceProbeRules.Truncate(error.GetType().Name + ": " + error.Message); }

            // Every public candidate, plus a public type the object declares that the assembly scan missed.
            var asked = new List<(Type Type, string Source)>(candidates.Select(type => (type, "reflection")));
            var known = new HashSet<Type>(candidates);
            foreach (var type in declared)
                if (known.Add(type) && HardwareServiceProbeRules.IsCandidate(type, typeof(IEngineeringService))) asked.Add((type, "serviceInfos"));

            var returned = new JArray();
            var nulls = new JArray();
            var errors = new JArray();
            var objects = new List<(object Service, string Type)>();
            foreach (var (type, source) in asked)
            {
                object service;
                try
                {
                    if (provider == null) throw new InvalidOperationException("The object is not an IEngineeringServiceProvider.");
                    service = GetServiceDefinition.MakeGenericMethod(type).Invoke(provider, null);
                }
                catch (Exception error)
                {
                    var inner = error is TargetInvocationException && error.InnerException != null ? error.InnerException : error;
                    errors.Add(new JObject { ["type"] = type.FullName, ["exceptionType"] = inner.GetType().FullName, ["message"] = HardwareServiceProbeRules.Truncate(inner.Message) });
                    continue;
                }
                if (service == null) { nulls.Add(type.FullName); continue; }
                var described = new JObject { ["requestedType"] = type.FullName, ["source"] = source, ["runtimeType"] = service.GetType().FullName, ["runtimeTypePublic"] = service.GetType().IsVisible };
                var same = objects.FirstOrDefault(existing => ReferenceEquals(existing.Service, service) || SafeEquals(existing.Service, service));
                if (same.Service != null) described["sameObjectAs"] = same.Type;
                else
                {
                    objects.Add((service, type.FullName));
                    DescribeService(service, type, path + "#" + type.FullName, described, warnings);
                }
                returned.Add(described);
            }
            row["summary"] = HardwareServiceProbeRules.Summary(asked.Count, returned.Count, nulls.Count, errors.Count, objects.Count);
            row["returnedServices"] = returned;
            row["nullServices"] = nulls;
            row["serviceErrors"] = errors;
            return row;
        }

        private static bool SafeEquals(object left, object right)
        {
            try { return left.Equals(right); }
            catch (Exception) { return false; }
        }

        private static void DescribeService(object service, Type requested, string path, JObject described, JArray warnings)
        {
            // The public contract: the runtime type when it is public, else the requested type.
            var contract = service.GetType().IsVisible ? service.GetType() : requested;
            var properties = new JArray();
            var contractProperties = HardwareServiceProbeRules.Properties(contract, out bool propertiesTruncated);
            foreach (var property in contractProperties)
            {
                string decision = HardwareServiceProbeRules.PropertyDecision(property);
                var row = new JObject { ["name"] = property.Name, ["type"] = HardwareServiceProbeRules.TypeName(property.PropertyType) };
                if (decision != "read") { row["read"] = false; row["reason"] = decision; properties.Add(row); continue; }
                try
                {
                    object value = property.GetGetMethod(false).Invoke(service, null);
                    row["read"] = true; row["value"] = InspectionValue(value);
                }
                catch (Exception error)
                {
                    var inner = error is TargetInvocationException && error.InnerException != null ? error.InnerException : error;
                    row["read"] = false; row["reason"] = "getterError"; row["exceptionType"] = inner.GetType().FullName;
                }
                properties.Add(row);
            }
            described["properties"] = properties;
            if (propertiesTruncated) described["propertiesTruncated"] = true;
            if (service is IEngineeringObject engineering)
            {
                var budget = new ScanBudget(HardwareServiceProbeRules.MaxAttributes);
                described["attributes"] = InspectionAttributes(engineering, budget, warnings, path);
                if (budget.Truncated) described["attributesTruncated"] = true;
            }
            described["methods"] = new JArray(HardwareServiceProbeRules.MethodSignatures(contract, out bool methodsTruncated));
            if (methodsTruncated) described["methodsTruncated"] = true;
        }
    }
}
