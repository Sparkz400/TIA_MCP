#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcp.Openness.V21
{
    /// <summary>Pure rules of hardware_service_probe, a read-only discovery aid: which public types are asked for with
    /// GetService&lt;T&gt;(), which property getters of a returned service may run, how targets are selected and how results
    /// are bounded. The only native calls these rules admit are GetService&lt;T&gt;(), getters of simple-valued properties and
    /// attribute reads; setters, Invoke, Create, Delete, Export/Import and every other method are never called.</summary>
    internal static class HardwareServiceProbeRules
    {
        internal const int DefaultTargets = 8, MaxTargets = 64, MaxProperties = 64, MaxMethods = 64, MaxAttributes = 256, MaxInfos = 128, MaxText = 512;

        /// <summary>Public Openness assemblies: Siemens.Engineering and Siemens.Engineering.*, without the Add-In API
        /// (Siemens.Engineering.AddIn*), which only an Add-In host loads.</summary>
        internal static bool IncludeAssembly(string simpleName) =>
            !string.IsNullOrEmpty(simpleName)
            && (simpleName == "Siemens.Engineering" || simpleName.StartsWith("Siemens.Engineering.", StringComparison.Ordinal))
            && !simpleName.StartsWith("Siemens.Engineering.AddIn", StringComparison.Ordinal);

        /// <summary>A type GetService&lt;T&gt; accepts: T : class, IEngineeringService. Interfaces and abstract types count
        /// (GetService&lt;ICompilable&gt;() is valid); open generic definitions cannot be asked for, and V21 declares none.</summary>
        internal static bool IsCandidate(Type type, Type serviceInterface) =>
            type != null && serviceInterface != null && type.IsVisible && !type.IsValueType && !type.ContainsGenericParameters
            && serviceInterface.IsAssignableFrom(type);

        /// <summary>Candidates in a stable order (full name), each once.</summary>
        internal static List<Type> Candidates(IEnumerable<Type> types, Type serviceInterface, out int genericDefinitionsSkipped)
        {
            int skipped = 0;
            var result = new List<Type>();
            var seen = new HashSet<Type>();
            foreach (var type in types ?? Enumerable.Empty<Type>())
            {
                if (type == null || !seen.Add(type)) continue;
                if (type.ContainsGenericParameters && type.IsVisible && serviceInterface != null && Implements(type, serviceInterface)) { skipped++; continue; }
                if (IsCandidate(type, serviceInterface)) result.Add(type);
            }
            genericDefinitionsSkipped = skipped;
            return result.OrderBy(type => type.FullName, StringComparer.Ordinal).ToList();
        }

        private static bool Implements(Type type, Type serviceInterface)
        {
            try { return type.GetInterfaces().Any(i => i == serviceInterface); }
            catch (Exception) { return false; }
        }

        private static readonly HashSet<Type> SimpleTypes = new HashSet<Type>
        {
            typeof(string), typeof(decimal), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(Guid), typeof(Version)
        };

        /// <summary>Values a getter may return for the probe to read it: primitives, enums, strings and a few value records.
        /// Anything else (engineering objects, compositions, collections) is listed by name and type, never read.</summary>
        internal static bool IsSimpleValueType(Type type)
        {
            if (type == null) return false;
            var inner = Nullable.GetUnderlyingType(type) ?? type;
            if (inner == typeof(IntPtr) || inner == typeof(UIntPtr)) return false;
            return inner.IsPrimitive || inner.IsEnum || SimpleTypes.Contains(inner);
        }

        /// <summary>Same exclusion as the attribute reads of hardware_inspect: names that may hold secrets are not read.</summary>
        internal static bool IsSensitiveName(string name) =>
            name != null && Regex.IsMatch(name, @"password|credential|privatekey|secret|token", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>"read" when the probe may call the public instance getter, else why it does not.</summary>
        internal static string PropertyDecision(PropertyInfo property)
        {
            if (property == null) return "missing";
            if (property.GetIndexParameters().Length != 0) return "indexer";
            var getter = property.GetGetMethod(false);
            if (getter == null) return "noPublicGetter";
            if (getter.IsStatic) return "static";
            if (IsSensitiveName(property.Name)) return "sensitive";
            if (!IsSimpleValueType(property.PropertyType)) return "notSimple";
            return "read";
        }

        /// <summary>Public instance properties in name order, bounded.</summary>
        internal static List<PropertyInfo> Properties(Type type, out bool truncated)
        {
            var all = type == null ? Array.Empty<PropertyInfo>() : type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var ordered = all.GroupBy(p => p.Name, StringComparer.Ordinal).Select(g => g.First()).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
            truncated = ordered.Count > MaxProperties;
            return ordered.Take(MaxProperties).ToList();
        }

        private static readonly HashSet<string> ObjectMethods = new HashSet<string>(StringComparer.Ordinal) { "Equals", "GetHashCode", "ToString", "GetType" };

        /// <summary>Public instance method signatures of a service type, as metadata only (never invoked), in ordinal order, bounded.
        /// Property and event accessors and System.Object's methods are left out.</summary>
        internal static List<string> MethodSignatures(Type type, out bool truncated)
        {
            var signatures = new SortedSet<string>(StringComparer.Ordinal);
            if (type != null)
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (method.IsSpecialName || method.DeclaringType == typeof(object) || ObjectMethods.Contains(method.Name)) continue;
                    signatures.Add(Signature(method));
                }
            truncated = signatures.Count > MaxMethods;
            return signatures.Take(MaxMethods).ToList();
        }

        internal static string Signature(MethodInfo method)
        {
            var text = new StringBuilder();
            text.Append(TypeName(method.ReturnType)).Append(' ').Append(method.Name);
            if (method.IsGenericMethodDefinition) text.Append('<').Append(string.Join(", ", method.GetGenericArguments().Select(a => a.Name))).Append('>');
            text.Append('(').Append(string.Join(", ", method.GetParameters().Select(p => TypeName(p.ParameterType) + " " + p.Name))).Append(')');
            return text.ToString();
        }

        /// <summary>Readable type name: full name for ordinary types, Name&lt;Args&gt; for constructed generics.</summary>
        internal static string TypeName(Type type)
        {
            if (type == null) return null;
            if (type.IsGenericParameter) return type.Name;
            if (type.IsByRef) return TypeName(type.GetElementType()) + "&";
            if (type.IsArray) return TypeName(type.GetElementType()) + "[]";
            if (!type.IsGenericType) return type.FullName ?? type.Name;
            string name = type.GetGenericTypeDefinition().FullName ?? type.Name;
            int tick = name.IndexOf('`');
            if (tick >= 0) name = name.Substring(0, tick);
            return name + "<" + string.Join(", ", type.GetGenericArguments().Select(TypeName)) + ">";
        }

        internal static string Truncate(string text, int max = MaxText)
        {
            if (text == null || text.Length <= max) return text;
            int length = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
            return text.Substring(0, length) + "...";
        }

        internal static int TargetLimit(int? requested)
        {
            int value = requested ?? DefaultTargets;
            if (value < 1 || value > MaxTargets) throw new BridgeException("InvalidRequest", "maxItems must be between 1 and " + MaxTargets + ".");
            return value;
        }

        internal sealed class Selection
        {
            internal string Kind;
            /// <summary>Indexes into the item list: the selected item first (kind item), then its probed subitems in order.</summary>
            internal List<int> Items = new List<int>();
            internal int SubitemsAvailable;
            internal bool Truncated;
        }

        /// <summary>One exact target. kind item: hardwarePath equals exactly one item path (a repeated path is ambiguous); kind
        /// device: hardwarePath is a device path (isDevicePath), and the device object itself is the first target. includeSubitems
        /// adds the items below it in traversal order, up to maxTargets targets in all (the device or item counts as one).</summary>
        internal static Selection Select(IReadOnlyList<string> itemPaths, string wanted, bool isDevicePath, bool includeSubitems, int maxTargets)
        {
            if (string.IsNullOrWhiteSpace(wanted)) throw new BridgeException("InvalidRequest", "hardwarePath is required: one device-item path or one device path.");
            var paths = itemPaths ?? Array.Empty<string>();
            var selection = new Selection();
            var exact = Enumerable.Range(0, paths.Count).Where(i => string.Equals(paths[i], wanted, StringComparison.Ordinal)).ToList();
            string prefix;
            if (exact.Count > 1) throw new BridgeException("AmbiguousTarget", "Several device items share hardwarePath; probe their parent or the device with includeSubitems.");
            if (exact.Count == 1)
            {
                selection.Kind = "item";
                selection.Items.Add(exact[0]);
                prefix = wanted + "/items/";
            }
            else if (isDevicePath)
            {
                selection.Kind = "device";
                prefix = null;
            }
            else throw new BridgeException("HardwareNotFound", HardwarePathRules.NotFoundMessage);
            if (!includeSubitems) return selection;
            int room = maxTargets - 1;
            for (int i = 0; i < paths.Count; i++)
            {
                bool below = prefix == null ? HardwarePathRules.IsBelowDevice(paths[i], wanted) : paths[i] != null && paths[i].StartsWith(prefix, StringComparison.Ordinal);
                if (!below) continue;
                selection.SubitemsAvailable++;
                if (room > 0) { selection.Items.Add(i); room--; }
                else selection.Truncated = true;
            }
            return selection;
        }

        /// <summary>Counts of one target's probe outcomes, so a reader sees at once whether anything beyond null came back.</summary>
        internal static Newtonsoft.Json.Linq.JObject Summary(int candidates, int returned, int nulls, int errors, int distinctObjects) => new Newtonsoft.Json.Linq.JObject
        {
            ["candidateTypes"] = candidates, ["returned"] = returned, ["distinctServiceObjects"] = distinctObjects, ["null"] = nulls, ["errors"] = errors,
            ["complete"] = returned + nulls + errors == candidates
        };
    }
}
