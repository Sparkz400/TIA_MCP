using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;

namespace TiaMcp.Openness.V21
{
    // object_schema, object_service_probe and valid_types (#364): the generic Openness metadata of any object object_resolve reaches,
    // optionally below it through named compositions (childPath). Native calls: GetAttributeInfos(), GetCompositionInfos(),
    // GetServiceInfos(), GetInvocationInfos() and GetCreationInfos(name) (metadata), GetComposition(name) only for childPath steps and
    // requested composition counts, GetAttribute(name) only for the Name of a childPath element and for values the caller lists in
    // valuesFor, and GetService<T>() only in object_service_probe for one allowlisted type the object itself reports. Never Invoke,
    // SetAttribute, Create, Delete, export, compile or save.
    internal sealed partial class OpennessSession
    {
        private sealed class SchemaOptions
        {
            internal bool Attributes, Compositions, Services, Invocations, Creation, CompositionCounts;
            internal List<string> Values;
            internal int MaxRows;
            internal string Cursor;
        }

        private JObject ObjectSchema(JObject args)
        {
            var options = SchemaRequest(args);
            var project = SelectProject(args);
            bool modifiedBefore = project.IsModified;
            var target = ResolveSchemaTarget(args, "childPath", out var steps, out var native);
            var result = SchemaResult(native, options, target, steps, null, null);
            Finish(result, project, modifiedBefore, "object_schema");
            result["guarantees"] = Guarantees(false);
            return result;
        }

        private JObject ObjectServiceProbe(JObject args)
        {
            var options = SchemaRequest(args);
            string serviceType = args.Value<string>("serviceType");
            var project = SelectProject(args);
            bool modifiedBefore = project.IsModified;
            var target = ResolveSchemaTarget(args, "childPath", out var steps, out var native);
            var provider = native as IEngineeringServiceProvider;
            if (provider == null) throw new BridgeException("ServiceUnavailable", "The selected object is not an IEngineeringServiceProvider and reports no services.");
            var infos = provider.GetServiceInfos().Where(info => info?.Type != null).ToList();
            string decision = ObjectSchemaRules.ServiceDecision(serviceType, infos.Select(info => info.Type.FullName));
            if (decision == "notReported")
                throw new BridgeException("ServiceNotReported", "The selected object's GetServiceInfos does not report " + serviceType + "; only reported services can be probed.",
                    new JObject { ["reported"] = new JArray(infos.Select(info => info.Type.FullName).Distinct().OrderBy(name => name, StringComparer.Ordinal)) });
            if (decision == "notAllowlisted")
                throw new BridgeException("ServiceNotAllowlisted", serviceType + " is not on the object_service_probe allowlist; object_schema lists it as metadata only.",
                    new JObject { ["allowlist"] = new JArray(ObjectSchemaRules.ProbeableServices) });
            var type = infos.First(info => info.Type.FullName == serviceType).Type;
            object service;
            try { service = GetServiceDefinition.MakeGenericMethod(type).Invoke(provider, null); }
            catch (TargetInvocationException error) when (error.InnerException != null)
            { throw new BridgeException("ServiceUnavailable", "GetService<" + serviceType + ">() failed: " + error.InnerException.GetType().Name + ": " + error.InnerException.Message); }
            if (service == null) throw new BridgeException("ServiceUnavailable", "GetService<" + serviceType + ">() returned null on the selected object.");
            var below = ObjectSchemaRules.ChildPath(args["serviceChildPath"]);
            var serviceSteps = new JArray();
            object current = service;
            if (below.Count > 0)
            {
                var engineering = service as IEngineeringObject ?? throw new BridgeException("UnsupportedObjectKind", "The service object is not an IEngineeringObject; serviceChildPath cannot be walked.");
                current = WalkChildPath(engineering, below, serviceSteps);
            }
            var result = SchemaResult(current, options, target, steps, serviceType, serviceSteps);
            result["service"] = new JObject { ["requestedType"] = serviceType, ["runtimeType"] = service.GetType().FullName, ["runtimeTypePublic"] = service.GetType().IsVisible,
                ["isEngineeringObject"] = service is IEngineeringObject, ["childPath"] = serviceSteps };
            Finish(result, project, modifiedBefore, "object_service_probe");
            result["guarantees"] = Guarantees(true);
            return result;
        }

        private static JObject Guarantees(bool serviceRequested) => new JObject
        {
            ["invoked"] = false, ["attributesWritten"] = false, ["created"] = false, ["deleted"] = false,
            ["serviceRequested"] = serviceRequested,
            ["note"] = serviceRequested
                ? "One GetService<T>() for the allowlisted type the object reported; otherwise metadata reads, the compositions named in the child paths and the values named in valuesFor."
                : "Metadata reads, the compositions named in childPath and the values named in valuesFor only; no service was requested."
        };

        private void Finish(JObject result, Siemens.Engineering.Project project, bool modifiedBefore, string operation)
        {
            bool modifiedAfter = project.IsModified;
            RecordIfThisReadModified(project, modifiedBefore, operation);
            result["projectModifiedBefore"] = modifiedBefore;
            result["projectModifiedAfter"] = modifiedAfter;
        }

        private static SchemaOptions SchemaRequest(JObject args)
        {
            bool includeValues = ObjectSchemaRules.Flag(args, "includeValues", false);
            var options = new SchemaOptions
            {
                Attributes = ObjectSchemaRules.Flag(args, "includeAttributes", true),
                Compositions = ObjectSchemaRules.Flag(args, "includeCompositions", true),
                Services = ObjectSchemaRules.Flag(args, "includeServices", true),
                Invocations = ObjectSchemaRules.Flag(args, "includeInvocations", true),
                Creation = ObjectSchemaRules.Flag(args, "includeCreation", false),
                CompositionCounts = ObjectSchemaRules.Flag(args, "includeCompositionCounts", false),
                Values = ObjectSchemaRules.ValueNames(args["valuesFor"], includeValues),
                MaxRows = ObjectSchemaRules.RowLimit(args["maxRows"]?.Type == JTokenType.Integer ? args.Value<int?>("maxRows")
                    : args["maxRows"] == null || args["maxRows"].Type == JTokenType.Null ? (int?)null : throw new BridgeException("InvalidRequest", "maxRows must be an integer.")),
                Cursor = args["pageCursor"]?.Type == JTokenType.String ? args.Value<string>("pageCursor")
                    : args["pageCursor"] == null || args["pageCursor"].Type == JTokenType.Null ? null : throw new BridgeException("InvalidRequest", "pageCursor must be a string."),
            };
            if (options.Values.Count > 0 && !options.Attributes) throw new BridgeException("InvalidRequest", "valuesFor requires includeAttributes.");
            if (options.CompositionCounts && !options.Compositions) throw new BridgeException("InvalidRequest", "includeCompositionCounts requires includeCompositions.");
            if (!options.Attributes && !options.Compositions && !options.Services && !options.Invocations && !options.Creation)
                throw new BridgeException("InvalidRequest", "Select at least one section.");
            return options;
        }

        /// <summary>The object object_resolve selects, then the childPath steps below it.</summary>
        private NativeObjectTarget ResolveSchemaTarget(JObject args, string childPathName, out JArray steps, out object native)
        {
            if ((args.Value<string>("kind") ?? "").StartsWith("hmi", StringComparison.Ordinal) || args["hmiPath"] != null)
                throw new BridgeException("UnsupportedObjectKind", "HMI objects are not resolved here; use hmi_inspect.");
            var path = ObjectSchemaRules.ChildPath(args[childPathName]);
            var target = ResolveObjectTarget(args);
            steps = new JArray();
            native = path.Count == 0 ? target.Target : WalkChildPath(target.Target, path, steps);
            return target;
        }

        private static IEngineeringObject WalkChildPath(IEngineeringObject start, List<ObjectSchemaRules.ChildStep> path, JArray steps)
        {
            var current = start;
            foreach (var step in path)
            {
                var names = current.GetCompositionInfos().Select(info => info.Name).ToList();
                if (!names.Contains(step.Composition, StringComparer.Ordinal))
                    throw new BridgeException("CompositionNotFound", "The object (" + current.GetType().FullName + ") has no composition " + step.Composition + ".",
                        new JObject { ["available"] = new JArray(names.OrderBy(name => name, StringComparer.Ordinal)) });
                object composition = current.GetComposition(step.Composition);
                IEngineeringObject found = null;
                int position = -1, scanned = 0, matches = 0;
                if (composition is IEngineeringObject single && !(composition is IEnumerable))
                {
                    if (step.Index.HasValue && step.Index != 0 || step.Name != null && !string.Equals(SafeName(single), step.Name, StringComparison.Ordinal))
                        throw new BridgeException("ObjectNotFound", "Composition " + step.Composition + " holds one object; it does not match the step.");
                    found = single; position = 0;
                }
                else if (composition is IEnumerable items)
                {
                    foreach (object item in items)
                    {
                        if (scanned >= ObjectSchemaRules.MaxCompositionScan)
                            throw new BridgeException("TraversalLimit", "Composition " + step.Composition + " has more than " + ObjectSchemaRules.MaxCompositionScan + " elements; the step cannot be resolved.");
                        int index = scanned++;
                        var element = item as IEngineeringObject;
                        if (step.Index.HasValue)
                        {
                            if (index == step.Index.Value) { found = element; position = index; break; }
                            continue;
                        }
                        if (element != null && string.Equals(SafeName(element), step.Name, StringComparison.Ordinal))
                        {
                            matches++;
                            if (found == null) { found = element; position = index; }
                        }
                    }
                    if (matches > 1) throw new BridgeException("AmbiguousTarget", matches + " elements of " + step.Composition + " are named " + step.Name + "; use index.");
                }
                if (found == null)
                    throw new BridgeException("ObjectNotFound", "No element of " + step.Composition + " matches the step" + (step.Index.HasValue ? " index " + step.Index : " name " + step.Name) + ".",
                        new JObject { ["elements"] = scanned });
                steps.Add(new JObject { ["composition"] = step.Composition, ["index"] = position, ["name"] = SafeName(found), ["nativeType"] = found.GetType().FullName });
                current = found;
            }
            return current;
        }

        private static string SafeName(IEngineeringObject item)
        {
            try { return item.GetAttributeInfos().Any(info => info.Name == "Name") ? item.GetAttribute("Name") as string : null; }
            catch (Exception) { return null; }
        }

        private JObject SchemaResult(object native, SchemaOptions options, NativeObjectTarget target, JArray steps, string serviceType, JArray serviceSteps)
        {
            var warnings = new JArray();
            int errors = 0;
            var rows = new Dictionary<string, List<JObject>>(StringComparer.Ordinal);
            foreach (string section in ObjectSchemaRules.Sections) rows[section] = new List<JObject>();
            var engineering = native as IEngineeringObject;
            var attributeInfos = new Dictionary<string, EngineeringAttributeInfo>(StringComparer.Ordinal);
            if (engineering == null)
            {
                // A service object that is not an IEngineeringObject: its public members by reflection, no getter is called.
                if (options.Attributes)
                    foreach (var property in HardwareServiceProbeRules.Properties(native.GetType(), out bool cut))
                    {
                        rows["attributes"].Add(new JObject { ["name"] = property.Name, ["source"] = "reflection", ["type"] = ObjectSchemaRules.TypeName(property.PropertyType),
                            ["readable"] = property.GetGetMethod(false) != null, ["writable"] = property.GetSetMethod(false) != null });
                        if (cut) warnings.Add(new JObject { ["call"] = "reflection", ["message"] = "Only the first " + HardwareServiceProbeRules.MaxProperties + " properties are listed." });
                    }
                if (options.Invocations)
                    foreach (string signature in HardwareServiceProbeRules.MethodSignatures(native.GetType(), out _))
                        rows["invocations"].Add(new JObject { ["name"] = signature, ["source"] = "reflection", ["executed"] = false });
            }
            else
            {
                if (options.Attributes || options.Values.Count > 0)
                    try
                    {
                        foreach (var info in engineering.GetAttributeInfos())
                        {
                            if (info == null || attributeInfos.ContainsKey(info.Name)) continue;
                            attributeInfos[info.Name] = info;
                            rows["attributes"].Add(AttributeRow(info));
                        }
                    }
                    catch (Exception error) { errors++; warnings.Add(CapabilityWarning("GetAttributeInfos", error)); }
                var compositionNames = new List<string>();
                if (options.Compositions || options.Creation)
                    try
                    {
                        foreach (var info in engineering.GetCompositionInfos())
                        {
                            if (info == null) continue;
                            compositionNames.Add(info.Name);
                            rows["compositions"].Add(new JObject { ["name"] = info.Name, ["type"] = info.Type?.FullName, ["expanded"] = false });
                        }
                    }
                    catch (Exception error) { errors++; warnings.Add(CapabilityWarning("GetCompositionInfos", error)); }
                if (options.Services)
                    try
                    {
                        if (native is IEngineeringServiceProvider provider)
                            foreach (var info in provider.GetServiceInfos())
                                if (info?.Type != null) rows["services"].Add(new JObject { ["type"] = info.Type.FullName, ["public"] = info.Type.IsVisible, ["requested"] = false });
                    }
                    catch (Exception error) { errors++; warnings.Add(CapabilityWarning("GetServiceInfos", error)); }
                if (options.Invocations)
                    try
                    {
                        foreach (var info in engineering.GetInvocationInfos())
                            if (info != null) rows["invocations"].Add(new JObject { ["name"] = info.Name, ["returnType"] = info.Type?.FullName, ["parameters"] = Parameters(info.ParameterInfos), ["executed"] = false });
                    }
                    catch (Exception error) { errors++; warnings.Add(CapabilityWarning("GetInvocationInfos", error)); }
                if (options.Creation)
                    foreach (string name in compositionNames)
                        try
                        {
                            foreach (var info in engineering.GetCreationInfos(name))
                                if (info != null) rows["creation"].Add(new JObject { ["composition"] = name, ["type"] = info.Type?.FullName, ["parameters"] = Parameters(info.ParameterInfos), ["created"] = false });
                        }
                        catch (Exception error) { errors++; warnings.Add(CapabilityWarning("GetCreationInfos(" + name + ")", error)); }
            }

            var selected = new List<KeyValuePair<string, JObject>>();
            var included = new Dictionary<string, bool>
            {
                ["attributes"] = options.Attributes, ["compositions"] = options.Compositions, ["services"] = options.Services,
                ["invocations"] = options.Invocations, ["creation"] = options.Creation
            };
            foreach (string section in ObjectSchemaRules.Sections)
                if (included[section]) selected.AddRange(rows[section].Select(row => new KeyValuePair<string, JObject>(section, row)));
            var fingerprint = ObjectSchemaRules.Fingerprint(new[] { target.Identity.Value<string>("objectPath"), steps.ToString(Newtonsoft.Json.Formatting.None), serviceType ?? "",
                (serviceSteps ?? new JArray()).ToString(Newtonsoft.Json.Formatting.None), string.Join(",", included.Where(entry => entry.Value).Select(entry => entry.Key)),
                options.CompositionCounts.ToString(), string.Join(",", options.Values.OrderBy(name => name, StringComparer.Ordinal)) }
                .Concat(selected.Select(entry => entry.Key + ":" + (entry.Value.Value<string>("name") ?? entry.Value.Value<string>("type")) + "|" + (entry.Value.Value<string>("type") ?? entry.Value.Value<string>("composition")))));
            int offset = ObjectSchemaRules.CursorOffset(options.Cursor, fingerprint, selected.Count);
            var window = ObjectSchemaRules.Page(selected.Count, offset, options.MaxRows);
            var page = selected.Skip(window.Offset).Take(window.Count).ToList();

            var valueSummary = new JObject { ["requested"] = new JArray(options.Values), ["read"] = 0, ["excluded"] = new JArray(), ["notReadable"] = new JArray(),
                ["notFound"] = new JArray(options.Values.Where(name => !attributeInfos.ContainsKey(name))), ["onOtherPages"] = new JArray() };
            foreach (var entry in page)
            {
                if (entry.Key == "attributes" && engineering != null && options.Values.Contains(entry.Value.Value<string>("name"), StringComparer.Ordinal))
                    ReadValue(engineering, attributeInfos[entry.Value.Value<string>("name")], entry.Value, valueSummary);
                if (entry.Key == "compositions" && options.CompositionCounts && engineering != null) CountComposition(engineering, entry.Value, warnings);
            }
            var pageNames = new HashSet<string>(page.Where(entry => entry.Key == "attributes").Select(entry => entry.Value.Value<string>("name")), StringComparer.Ordinal);
            foreach (string name in options.Values.Where(name => attributeInfos.ContainsKey(name) && !pageNames.Contains(name))) ((JArray)valueSummary["onOtherPages"]).Add(name);

            var result = Envelope();
            result["schemaVersion"] = "object-schema.v1";
            result["identity"] = target.Identity.DeepClone();
            result["childPath"] = steps;
            result["nativeType"] = native.GetType().FullName;
            result["nativeTypePublic"] = native.GetType().IsVisible;
            result["isEngineeringObject"] = engineering != null;
            var sections = new JObject();
            foreach (string section in ObjectSchemaRules.Sections)
            {
                var inPage = page.Where(entry => entry.Key == section).Select(entry => entry.Value).ToList();
                sections[section] = new JObject { ["included"] = included[section], ["total"] = included[section] ? rows[section].Count : (int?)null, ["returned"] = inPage.Count };
                if (included[section]) result[section] = new JArray(inPage);
            }
            result["sections"] = sections;
            if (options.Values.Count > 0) result["values"] = valueSummary;
            result["paging"] = new JObject { ["maxRows"] = options.MaxRows, ["offset"] = window.Offset, ["returnedRows"] = window.Count, ["totalRows"] = window.Total,
                ["truncated"] = window.Truncated, ["pageCursor"] = window.NextCursor(fingerprint), ["fingerprint"] = fingerprint };
            result["completeness"] = new JObject { ["complete"] = !window.Truncated && errors == 0 && window.Offset == 0, ["truncated"] = window.Truncated, ["metadataErrors"] = errors,
                ["scope"] = "The selected sections of the object's Openness metadata. Attribute values only for valuesFor names in this page; compositions are named, not opened, unless counted.",
                ["gaps"] = new JArray("Ranges, units and parameter optionality are not exposed by the generic metadata", "Composition elements are not listed; walk them with childPath") };
            result["warnings"] = warnings;
            return result;
        }

        private static JObject AttributeRow(EngineeringAttributeInfo info)
        {
            bool sensitive = ObjectSchemaRules.IsSensitiveName(info.Name);
            var row = new JObject { ["name"] = info.Name, ["access"] = info.AccessMode.ToString(),
                ["readable"] = (info.AccessMode & EngineeringAttributeAccessMode.Read) != 0, ["writable"] = (info.AccessMode & EngineeringAttributeAccessMode.Write) != 0 };
            try { row["createRelevance"] = info.CreateRelevance.ToString(); } catch (Exception) { row["createRelevance"] = null; }
            var types = (info.SupportedTypes ?? Enumerable.Empty<Type>()).Take(ObjectSchemaRules.MaxSupportedTypes + 1).ToArray();
            row["supportedTypes"] = new JArray(types.Take(ObjectSchemaRules.MaxSupportedTypes).Select(type => type?.FullName));
            row["typesTruncated"] = types.Length > ObjectSchemaRules.MaxSupportedTypes;
            var enums = new JArray();
            foreach (var type in types.Take(ObjectSchemaRules.MaxSupportedTypes).Where(type => type != null && type.IsEnum))
            {
                var names = Enum.GetNames(type);
                enums.Add(new JObject { ["type"] = type.FullName, ["names"] = new JArray(names.Take(ObjectSchemaRules.MaxEnumNames)), ["truncated"] = names.Length > ObjectSchemaRules.MaxEnumNames });
            }
            row["enumValues"] = enums;
            if (sensitive) row["sensitive"] = true;
            return row;
        }

        private static JArray Parameters(IEnumerable<EngineeringInvocationParameterInfo> parameters)
        {
            var rows = new JArray();
            foreach (var parameter in parameters ?? Enumerable.Empty<EngineeringInvocationParameterInfo>())
                if (parameter != null) rows.Add(new JObject { ["name"] = parameter.Name, ["type"] = parameter.Type?.FullName });
            return rows;
        }

        private static JArray Parameters(IEnumerable<EngineeringCreationParameterInfo> parameters)
        {
            var rows = new JArray();
            foreach (var parameter in parameters ?? Enumerable.Empty<EngineeringCreationParameterInfo>())
                if (parameter != null)
                    rows.Add(new JObject { ["name"] = parameter.Name, ["mandatory"] = parameter.IsMandatory,
                        ["supportedTypes"] = new JArray((parameter.SupportedTypes ?? Enumerable.Empty<Type>()).Take(ObjectSchemaRules.MaxSupportedTypes).Select(type => type?.FullName)) });
            return rows;
        }

        private static void ReadValue(IEngineeringObject target, EngineeringAttributeInfo info, JObject row, JObject summary)
        {
            if (ObjectSchemaRules.IsSensitiveName(info.Name)) { row["valueStatus"] = "excluded"; ((JArray)summary["excluded"]).Add(info.Name); return; }
            if ((info.AccessMode & EngineeringAttributeAccessMode.Read) == 0) { row["valueStatus"] = "notReadable"; ((JArray)summary["notReadable"]).Add(info.Name); return; }
            try
            {
                foreach (var property in ObjectSchemaRules.RenderValue(target.GetAttribute(info.Name)).Properties()) row[property.Name] = property.Value;
                summary["read"] = summary.Value<int>("read") + 1;
            }
            catch (Exception error)
            {
                row["valueStatus"] = "readError"; row["exceptionType"] = error.GetType().FullName; row["message"] = HardwareServiceProbeRules.Truncate(error.Message);
            }
        }

        private static void CountComposition(IEngineeringObject target, JObject row, JArray warnings)
        {
            try
            {
                object composition = target.GetComposition(row.Value<string>("name"));
                if (composition is IEnumerable items)
                {
                    int count = 0; bool cut = false;
                    foreach (object _ in items) { if (count >= ObjectSchemaRules.MaxCompositionScan) { cut = true; break; } count++; }
                    row["count"] = count; row["countTruncated"] = cut;
                }
                else { row["count"] = composition == null ? 0 : 1; row["countTruncated"] = false; }
            }
            catch (Exception error) { row["count"] = null; warnings.Add(CapabilityWarning("GetComposition(" + row.Value<string>("name") + ")", error)); }
        }

        private JObject ValidTypes(JObject args)
        {
            string context = args.Value<string>("context");
            if (context != "service" && context != "creation" && context != "generic") throw new BridgeException("InvalidRequest", "context must be service, creation or generic.");
            int maxRows = ObjectSchemaRules.RowLimit(args.Value<int?>("maxRows"));
            int offset = args.Value<int?>("offset") ?? 0;
            if (offset < 0) throw new BridgeException("InvalidRequest", "offset must not be negative.");
            var project = SelectProject(args);
            bool modifiedBefore = project.IsModified;
            var target = ResolveSchemaTarget(args, "childPath", out var steps, out var nativeObject);
            var native = (IEngineeringObject)nativeObject;
            var rows = new List<JObject>();
            var warnings = new JArray();
            var result = Envelope();
            JArray assemblies = null;
            if (context == "service")
            {
                var provider = native as IEngineeringServiceProvider ?? throw new BridgeException("ServiceUnavailable", "The selected object reports no services.");
                foreach (var info in provider.GetServiceInfos())
                    if (info?.Type != null) rows.Add(TypeRow(info.Type, "GetServiceInfos"));
            }
            else if (context == "creation")
            {
                string composition = args.Value<string>("compositionName");
                if (string.IsNullOrWhiteSpace(composition)) throw new BridgeException("InvalidRequest", "context creation requires compositionName.");
                var names = native.GetCompositionInfos().Select(info => info.Name).ToList();
                if (!names.Contains(composition, StringComparer.Ordinal))
                    throw new BridgeException("CompositionNotFound", "The object has no composition " + composition + ".", new JObject { ["available"] = new JArray(names.OrderBy(name => name, StringComparer.Ordinal)) });
                var creatable = native.GetCreationInfos(composition).Where(info => info?.Type != null).ToList();
                foreach (var info in creatable)
                {
                    var row = TypeRow(info.Type, "GetCreationInfos");
                    row["parameters"] = Parameters(info.ParameterInfos);
                    rows.Add(row);
                }
                if (ObjectSchemaRules.Flag(args, "includeSubtypes", true) && creatable.Count > 0)
                {
                    var types = PublicEngineeringTypes(out assemblies, warnings);
                    foreach (var info in creatable)
                        foreach (var type in types.Where(candidate => ObjectSchemaRules.IsExportedSubtype(info.Type, candidate)))
                        {
                            var row = TypeRow(type, "exportedSubtype");
                            row["baseType"] = info.Type.FullName;
                            rows.Add(row);
                        }
                }
                result["compositionName"] = composition;
                result["note"] = "GetCreationInfos types are what the composition reports as creatable; an exported subtype is listed for orientation and is creatable only where the API accepts it.";
            }
            else
            {
                string method = args.Value<string>("methodName");
                if (string.IsNullOrWhiteSpace(method)) throw new BridgeException("InvalidRequest", "context generic requires methodName.");
                int position = args.Value<int?>("genericParameter") ?? 0;
                var publicTypes = PublicSurface(native.GetType());
                var methods = ObjectSchemaRules.GenericMethods(publicTypes, method);
                string signature = args.Value<string>("methodSignature");
                if (signature != null) methods = methods.Where(candidate => HardwareServiceProbeRules.Signature(candidate) == signature).ToList();
                if (methods.Count == 0) throw new BridgeException("MethodNotFound", "No public generic method " + method + (signature == null ? "" : " with that signature") + " on the object's public types.");
                if (methods.Count > 1) throw new BridgeException("AmbiguousTarget", "Several generic methods are named " + method + "; pass methodSignature.",
                    new JObject { ["signatures"] = new JArray(methods.Select(HardwareServiceProbeRules.Signature)) });
                var arguments = methods[0].GetGenericArguments();
                if (position < 0 || position >= arguments.Length) throw new BridgeException("InvalidRequest", "genericParameter must be between 0 and " + (arguments.Length - 1) + ".");
                var parameter = arguments[position];
                var types = PublicEngineeringTypes(out assemblies, warnings);
                foreach (var type in types.Where(candidate => ObjectSchemaRules.SatisfiesGenericConstraints(parameter, candidate))) rows.Add(TypeRow(type, "genericConstraint"));
                result["method"] = new JObject { ["signature"] = HardwareServiceProbeRules.Signature(methods[0]), ["declaringType"] = methods[0].DeclaringType?.FullName,
                    ["genericParameter"] = position, ["parameterName"] = parameter.Name, ["attributes"] = parameter.GenericParameterAttributes.ToString(),
                    ["constraints"] = new JArray(parameter.GetGenericParameterConstraints().Select(ObjectSchemaRules.TypeName)) };
            }
            var ordered = rows.GroupBy(row => row.Value<string>("source") + "|" + row.Value<string>("fullName") + "|" + row.Value<string>("baseType")).Select(group => group.First())
                .OrderBy(row => row.Value<string>("source") == "exportedSubtype" || row.Value<string>("source") == "genericConstraint" ? 1 : 0)
                .ThenBy(row => row.Value<string>("fullName"), StringComparer.Ordinal).ToList();
            if (offset > 0 && offset >= ordered.Count) throw new BridgeException("InvalidCursor", "offset is past the last type.");
            var window = ObjectSchemaRules.Page(ordered.Count, offset, maxRows);
            result["schemaVersion"] = "valid-types.v1";
            result["context"] = context;
            result["identity"] = target.Identity.DeepClone();
            result["childPath"] = steps;
            result["nativeType"] = native.GetType().FullName;
            result["types"] = new JArray(ordered.Skip(window.Offset).Take(window.Count));
            result["paging"] = new JObject { ["maxRows"] = maxRows, ["offset"] = window.Offset, ["returnedRows"] = window.Count, ["totalRows"] = window.Total,
                ["truncated"] = window.Truncated, ["nextOffset"] = window.Truncated ? window.Offset + window.Count : (int?)null };
            if (assemblies != null) result["assemblies"] = assemblies;
            result["warnings"] = warnings;
            Finish(result, project, modifiedBefore, "valid_types");
            result["guarantees"] = Guarantees(false);
            return result;
        }

        private static JObject TypeRow(Type type, string source) => new JObject
        {
            ["fullName"] = type.FullName, ["source"] = source, ["assembly"] = SafeAssemblyName(type.Assembly), ["public"] = type.IsVisible,
            ["abstract"] = type.IsAbstract && !type.IsInterface, ["interface"] = type.IsInterface
        };

        /// <summary>The object's public API surface: its visible base types and visible interfaces (runtime types are internal).</summary>
        private static List<Type> PublicSurface(Type runtime)
        {
            var result = new List<Type>();
            for (var type = runtime; type != null && type != typeof(object); type = type.BaseType)
                if (type.IsVisible) result.Add(type);
            result.AddRange(runtime.GetInterfaces().Where(type => type.IsVisible));
            return result.Distinct().ToList();
        }

        /// <summary>Every exported type of the public Siemens.Engineering assemblies, after loading those of the API directory.</summary>
        private List<Type> PublicEngineeringTypes(out JArray assemblies, JArray warnings)
        {
            assemblies = ServiceProbeAssemblies(out _, out _, warnings);
            var types = new List<Type>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = SafeAssemblyName(assembly);
                if (!HardwareServiceProbeRules.IncludeAssembly(name) || !seen.Add(name)) continue;
                try { types.AddRange(assembly.GetExportedTypes()); }
                catch (ReflectionTypeLoadException error) { types.AddRange(error.Types.Where(type => type != null && type.IsVisible)); }
                catch (Exception error) { warnings.Add(InspectionWarning(name, error)); }
            }
            return types;
        }
    }
}
