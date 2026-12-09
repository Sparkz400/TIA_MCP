#nullable disable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>Pure rules of object_schema, object_service_probe and valid_types (#364): request bounds, child-path steps, the
    /// row paging and its cursor, which attribute values may be read and how they are rendered, the service allowlist, and the
    /// generic-constraint and subtype checks of valid_types. The worker reads only Openness metadata (GetAttributeInfos,
    /// GetCompositionInfos, GetServiceInfos, GetInvocationInfos, GetCreationInfos), compositions it is told to walk and attribute
    /// values the caller names; it never calls Invoke, SetAttribute, Create or Delete.</summary>
    internal static class ObjectSchemaRules
    {
        internal const int DefaultRows = 500, MaxRows = 2000, MaxValueNames = 64, MaxChildSteps = 8, MaxEnumNames = 128, MaxSupportedTypes = 32,
            MaxText = 4096, MaxCompositionScan = 10000, MaxNameLength = 256;
        internal const string CursorPrefix = "os1";
        internal static readonly string[] Sections = { "attributes", "compositions", "services", "invocations", "creation" };

        /// <summary>Service types object_service_probe may request with GetService&lt;T&gt;(): containers and feature services that hand out
        /// engineering objects. Online, export, security, protection and action services are not on it.</summary>
        internal static readonly IReadOnlyCollection<string> ProbeableServices = new SortedSet<string>(StringComparer.Ordinal)
        {
            "Siemens.Engineering.HW.Features.SoftwareContainer",
            "Siemens.Engineering.HW.Features.NetworkInterface",
            "Siemens.Engineering.MC.Drives.DriveObjectContainer",
            "Siemens.Engineering.SW.TechnologicalObjects.Motion.AxisHardwareConnectionProvider",
            "Siemens.Engineering.SW.TechnologicalObjects.Motion.OutputCamMeasuringInputContainer",
        };

        internal static int RowLimit(int? requested)
        {
            int value = requested ?? DefaultRows;
            if (value < 1 || value > MaxRows) throw new BridgeException("InvalidRequest", "maxRows must be between 1 and " + MaxRows + ".");
            return value;
        }

        internal static bool Flag(JObject args, string name, bool fallback)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", name + " must be a boolean.");
            return token.Value<bool>();
        }

        /// <summary>One step below the resolved object: the composition (as GetCompositionInfos names it) and either the element index
        /// or the element whose Name attribute equals name.</summary>
        internal sealed class ChildStep
        {
            internal string Composition;
            internal int? Index;
            internal string Name;
            internal JObject ToJson() => new JObject { ["composition"] = Composition, ["index"] = Index, ["name"] = Name };
        }

        internal static List<ChildStep> ChildPath(JToken token)
        {
            var steps = new List<ChildStep>();
            if (token == null || token.Type == JTokenType.Null) return steps;
            if (token.Type != JTokenType.Array) throw new BridgeException("InvalidRequest", "childPath must be an array of {composition, index | name} steps.");
            if (((JArray)token).Count > MaxChildSteps) throw new BridgeException("InvalidRequest", "childPath allows at most " + MaxChildSteps + " steps.");
            foreach (var item in (JArray)token)
            {
                if (item.Type != JTokenType.Object) throw new BridgeException("InvalidRequest", "Each childPath step must be an object.");
                var step = (JObject)item;
                foreach (var property in step.Properties())
                    if (property.Name != "composition" && property.Name != "index" && property.Name != "name")
                        throw new BridgeException("InvalidRequest", "Unknown childPath step property " + property.Name + ".");
                string composition = Text(step["composition"], "childPath composition", true);
                var index = step["index"];
                string name = Text(step["name"], "childPath name", false);
                if (index != null && index.Type != JTokenType.Null && index.Type != JTokenType.Integer) throw new BridgeException("InvalidRequest", "childPath index must be an integer.");
                int? position = index == null || index.Type == JTokenType.Null ? (int?)null : index.Value<int>();
                if (position < 0 || position >= MaxCompositionScan) throw new BridgeException("InvalidRequest", "childPath index must be between 0 and " + (MaxCompositionScan - 1) + ".");
                if (position.HasValue == (name != null)) throw new BridgeException("InvalidRequest", "Each childPath step takes exactly one of index or name.");
                steps.Add(new ChildStep { Composition = composition, Index = position, Name = name });
            }
            return steps;
        }

        private static string Text(JToken token, string label, bool required)
        {
            if (token == null || token.Type == JTokenType.Null)
            {
                if (required) throw new BridgeException("InvalidRequest", label + " is required.");
                return null;
            }
            if (token.Type != JTokenType.String) throw new BridgeException("InvalidRequest", label + " must be a string.");
            string text = token.Value<string>();
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxNameLength || text.Any(char.IsControl))
                throw new BridgeException("InvalidRequest", label + " must be 1.." + MaxNameLength + " characters without control characters.");
            return text;
        }

        /// <summary>valuesFor: the attribute names whose values the caller asks for, each once, only with includeValues.</summary>
        internal static List<string> ValueNames(JToken token, bool includeValues)
        {
            var names = new List<string>();
            if (token == null || token.Type == JTokenType.Null)
            {
                if (includeValues) throw new BridgeException("InvalidRequest", "includeValues requires valuesFor: the attribute names to read.");
                return names;
            }
            if (!includeValues) throw new BridgeException("InvalidRequest", "valuesFor requires includeValues: true.");
            if (token.Type != JTokenType.Array || ((JArray)token).Count == 0 || ((JArray)token).Count > MaxValueNames)
                throw new BridgeException("InvalidRequest", "valuesFor must list 1.." + MaxValueNames + " attribute names.");
            foreach (var item in (JArray)token)
            {
                string name = Text(item, "valuesFor entry", true);
                if (names.Contains(name, StringComparer.Ordinal)) throw new BridgeException("InvalidRequest", "valuesFor names " + name + " twice.");
                names.Add(name);
            }
            return names;
        }

        /// <summary>Same exclusion as the TO and drive value reads: values of names that may hold secrets are never read.</summary>
        internal static bool IsSensitiveName(string name) => HardwareServiceProbeRules.IsSensitiveName(name);

        /// <summary>A stable fingerprint of the request and the object's row keys; a cursor is valid only for the same fingerprint.</summary>
        internal static string Fingerprint(IEnumerable<string> parts)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", parts ?? Enumerable.Empty<string>())));
                return string.Concat(bytes.Take(8).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        internal static string Cursor(int offset, string fingerprint) => CursorPrefix + "." + offset.ToString(CultureInfo.InvariantCulture) + "." + fingerprint;

        /// <summary>The row offset of a pageCursor issued for this fingerprint; 0 without a cursor.</summary>
        internal static int CursorOffset(string cursor, string fingerprint, int totalRows)
        {
            if (cursor == null) return 0;
            var parts = cursor.Split('.');
            if (parts.Length != 3 || parts[0] != CursorPrefix || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int offset))
                throw new BridgeException("InvalidCursor", "pageCursor is not a cursor this tool issued.");
            if (!string.Equals(parts[2], fingerprint, StringComparison.Ordinal))
                throw new BridgeException("InvalidCursor", "pageCursor belongs to another request or the object's schema changed since; start again without pageCursor.");
            if (offset <= 0 || offset >= totalRows) throw new BridgeException("InvalidCursor", "pageCursor points outside the object's rows.");
            return offset;
        }

        internal sealed class PageWindow
        {
            internal int Offset, Count, Total;
            internal bool Truncated => Offset + Count < Total;
            internal string NextCursor(string fingerprint) => Truncated ? Cursor(Offset + Count, fingerprint) : null;
        }

        internal static PageWindow Page(int total, int offset, int maxRows) =>
            new PageWindow { Offset = offset, Total = total, Count = Math.Max(0, Math.Min(maxRows, total - offset)) };

        private static readonly HashSet<Type> TextTypes = new HashSet<Type> { typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(Guid), typeof(Version) };

        /// <summary>A value as JSON with its status: read (primitives, strings, enums, date/time, Guid, Version), or displayOnly with the
        /// reason (binary data, engineering objects, collections and other objects are not rendered; nothing on them is called).</summary>
        internal static JObject RenderValue(object value)
        {
            if (value == null) return new JObject { ["valueStatus"] = "read", ["value"] = null };
            var type = value.GetType();
            if (value is string text)
            {
                bool cut = text.Length > MaxText;
                var row = new JObject { ["valueStatus"] = "read", ["value"] = cut ? text.Substring(0, MaxText) : text };
                if (cut) { row["valueTruncated"] = true; row["valueLength"] = text.Length; }
                return row;
            }
            if (type.IsEnum) return new JObject { ["valueStatus"] = "read", ["value"] = value.ToString(), ["valueType"] = type.FullName };
            if (value is bool || type.IsPrimitive && type != typeof(IntPtr) && type != typeof(UIntPtr) || value is decimal)
            {
                if (value is double d && (double.IsNaN(d) || double.IsInfinity(d))) return new JObject { ["valueStatus"] = "read", ["value"] = d.ToString(CultureInfo.InvariantCulture) };
                if (value is float f && (float.IsNaN(f) || float.IsInfinity(f))) return new JObject { ["valueStatus"] = "read", ["value"] = f.ToString(CultureInfo.InvariantCulture) };
                return new JObject { ["valueStatus"] = "read", ["value"] = JToken.FromObject(value) };
            }
            if (TextTypes.Contains(type))
                return new JObject { ["valueStatus"] = "read", ["value"] = value is DateTime time ? time.ToString("O", CultureInfo.InvariantCulture)
                    : value is DateTimeOffset offset ? offset.ToString("O", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture), ["valueType"] = type.FullName };
            string reason = value is byte[] ? "binary" : value is IEnumerable ? "collection" : "object";
            return new JObject { ["valueStatus"] = "displayOnly", ["reason"] = reason, ["valueType"] = TypeName(type) };
        }

        /// <summary>Whether object_service_probe may request this service: the target's GetServiceInfos must report it and it must be on the allowlist.</summary>
        internal static string ServiceDecision(string requested, IEnumerable<string> reported)
        {
            if (string.IsNullOrWhiteSpace(requested)) throw new BridgeException("InvalidRequest", "serviceType is required: a full type name from object_schema services.");
            if (!(reported ?? Enumerable.Empty<string>()).Contains(requested, StringComparer.Ordinal))
                return "notReported";
            return ProbeableServices.Contains(requested) ? "allowed" : "notAllowlisted";
        }

        /// <summary>Whether a candidate type satisfies every constraint of a generic parameter, in the right direction
        /// (constraint.IsAssignableFrom(candidate)), with the class, struct and new() constraints.</summary>
        internal static bool SatisfiesGenericConstraints(Type parameter, Type candidate)
        {
            if (parameter == null || candidate == null || !parameter.IsGenericParameter) return false;
            if (!candidate.IsVisible || candidate.ContainsGenericParameters || candidate.IsByRef || candidate.IsPointer) return false;
            var attributes = parameter.GenericParameterAttributes;
            if ((attributes & GenericParameterAttributes.ReferenceTypeConstraint) != 0 && candidate.IsValueType) return false;
            if ((attributes & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0 && (!candidate.IsValueType || Nullable.GetUnderlyingType(candidate) != null)) return false;
            if ((attributes & GenericParameterAttributes.DefaultConstructorConstraint) != 0 && !candidate.IsValueType
                && (candidate.IsAbstract || candidate.GetConstructor(Type.EmptyTypes) == null)) return false;
            foreach (var constraint in parameter.GetGenericParameterConstraints())
            {
                if (constraint.ContainsGenericParameters) return false; // a constraint naming another parameter cannot be checked alone
                if (!constraint.IsAssignableFrom(candidate)) return false;
            }
            return true;
        }

        /// <summary>A public concrete type below baseType (not baseType itself): an exported subtype for valid_types context creation.</summary>
        internal static bool IsExportedSubtype(Type baseType, Type candidate) =>
            baseType != null && candidate != null && candidate != baseType && candidate.IsVisible && !candidate.IsAbstract && !candidate.IsInterface
            && !candidate.ContainsGenericParameters && baseType.IsAssignableFrom(candidate);

        /// <summary>The public generic method definitions called name on the given public types, each signature once.</summary>
        internal static List<MethodInfo> GenericMethods(IEnumerable<Type> publicTypes, string name)
        {
            var result = new List<MethodInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in publicTypes ?? Enumerable.Empty<Type>())
            {
                if (type == null || !type.IsVisible) continue;
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                    if (method.Name == name && method.IsGenericMethodDefinition && seen.Add(HardwareServiceProbeRules.Signature(method))) result.Add(method);
            }
            return result.OrderBy(HardwareServiceProbeRules.Signature, StringComparer.Ordinal).ToList();
        }

        internal static string TypeName(Type type) => HardwareServiceProbeRules.TypeName(type);
    }
}
