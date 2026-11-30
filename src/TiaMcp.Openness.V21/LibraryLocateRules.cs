#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// library_locate: where a block or PLC data type that the compiler reports as undefined can be found. Pure rules over
    /// the library_query metadata rows (kind type, version and masterCopy) of each searched library and the PLC objects of
    /// the same name; nothing is opened, copied or instantiated. A recommendation is a next step for the caller to prepare.
    /// </summary>
    internal static class LibraryLocateRules
    {
        internal const int MaximumNames = 64;
        internal const int MaximumNameLength = 256;
        internal const int MaximumMatches = 20;

        // Compiler kinds of UnresolvedSymbolRules that a library type or master copy can supply.
        private static readonly string[] LibraryKinds = { "Block", "Data type" };

        /// <summary>
        /// The names to locate: explicit names, then compiler symbols (kind Block or Data type) merged into them
        /// case-insensitively. Tags and constants are returned in <paramref name="skipped"/>: a library does not define them.
        /// </summary>
        internal static JArray Requests(JArray names, JArray unresolvedSymbols, out JArray skipped)
        {
            var result = new List<JObject>();
            skipped = new JArray();
            JObject Find(string name) => result.FirstOrDefault(x => string.Equals(x.Value<string>("name"), name, StringComparison.OrdinalIgnoreCase));
            foreach (var token in names ?? new JArray())
            {
                if (token.Type != JTokenType.String) throw new BridgeException("InvalidRequest", "names must be an array of strings.");
                string name = Normalize(token.Value<string>());
                if (Find(name) == null) result.Add(new JObject { ["name"] = name, ["kinds"] = new JArray(), ["referencedBy"] = new JArray(), ["source"] = "names" });
            }
            foreach (var symbol in (unresolvedSymbols ?? new JArray()).OfType<JObject>())
            {
                string kind = symbol.Value<string>("kind");
                string name = Normalize(symbol.Value<string>("name"));
                var reference = new JObject { ["target"] = symbol["target"]?.DeepClone(), ["location"] = symbol["location"]?.DeepClone() ?? new JArray() };
                if (!LibraryKinds.Contains(kind))
                {
                    skipped.Add(new JObject { ["name"] = name, ["kind"] = kind, ["referencedBy"] = new JArray(reference),
                        ["reason"] = "A library type or master copy does not define a " + (kind ?? "symbol").ToLowerInvariant() + ". Define it in the PLC or correct the reference." });
                    continue;
                }
                var entry = Find(name);
                if (entry == null) { entry = new JObject { ["name"] = name, ["kinds"] = new JArray(), ["referencedBy"] = new JArray(), ["source"] = "compiler" }; result.Add(entry); }
                var kinds = (JArray)entry["kinds"];
                if (!kinds.Values<string>().Contains(kind)) kinds.Add(kind);
                var references = (JArray)entry["referencedBy"];
                if (!references.Any(x => JToken.DeepEquals(x, reference))) references.Add(reference);
            }
            if (result.Count > MaximumNames) throw new BridgeException("InvalidRequest", "At most " + MaximumNames + " distinct names can be located in one call.");
            return new JArray(result);
        }

        /// <summary>Trims the name and removes one pair of enclosing double quotes, as compiler messages and SCL write it.</summary>
        internal static string Normalize(string raw)
        {
            string name = (raw ?? "").Trim();
            if (name.Length >= 2 && name[0] == '"' && name[name.Length - 1] == '"') name = name.Substring(1, name.Length - 2).Trim();
            if (name.Length == 0 || name.Length > MaximumNameLength || name.Any(c => c == '"' || char.IsControl(c)))
                throw new BridgeException("InvalidRequest", "Each name must be 1.." + MaximumNameLength + " characters without double quotes or control characters.");
            return name;
        }

        /// <summary>exact, caseInsensitive, or null when the names differ.</summary>
        internal static string MatchKind(string candidate, string wanted)
        {
            if (candidate == null) return null;
            if (string.Equals(candidate, wanted, StringComparison.Ordinal)) return "exact";
            return string.Equals(candidate, wanted, StringComparison.OrdinalIgnoreCase) ? "caseInsensitive" : null;
        }

        /// <summary>block (CodeBlockLibraryType), plcDataType (PlcTypeLibraryType) or other (HMI, drive and document types).</summary>
        internal static string TypeFamily(string engineeringType)
        {
            string type = engineeringType ?? "";
            if (type.EndsWith(".CodeBlockLibraryType", StringComparison.Ordinal)) return "block";
            if (type.EndsWith(".PlcTypeLibraryType", StringComparison.Ordinal)) return "plcDataType";
            return "other";
        }

        /// <summary>
        /// Whether a type of this family can supply a symbol of these compiler kinds. "Block" needs a code block; "Data type"
        /// is a PLC data type or an FB used as a multi-instance. Without a kind, both PLC families qualify.
        /// </summary>
        internal static bool FamilyFits(string family, IEnumerable<string> kinds)
        {
            var wanted = (kinds ?? Enumerable.Empty<string>()).ToList();
            if (family == "other") return false;
            if (wanted.Count == 0) return true;
            return wanted.Any(kind => kind == "Block" ? family == "block" : kind == "Data type");
        }

        /// <summary>
        /// Locates one request. <paramref name="projectMatches"/> holds the PLC objects of the same name (null when no PLC
        /// was checked); <paramref name="projectComplete"/> whether that walk completed. Each library is
        /// {libraryId, name, kind: project|global, family, path, revision, complete, reason?, rows}.
        /// </summary>
        internal static JObject Locate(JObject request, JArray projectMatches, bool projectComplete, IList<JObject> libraries, JObject target)
        {
            string name = request.Value<string>("name");
            var kinds = (request["kinds"] as JArray ?? new JArray()).Values<string>().ToList();
            var result = new JObject { ["name"] = name, ["requestedKinds"] = new JArray(kinds), ["referencedBy"] = request["referencedBy"]?.DeepClone() ?? new JArray() };
            result["project"] = projectMatches == null ? new JObject { ["checked"] = false }
                : new JObject { ["checked"] = true, ["complete"] = projectComplete, ["matches"] = projectMatches.DeepClone() };

            var types = new List<JObject>(); var masters = new List<JObject>(); var others = new List<JObject>();
            foreach (var library in libraries)
            {
                var rows = library["rows"] as JArray ?? new JArray();
                foreach (var row in rows.OfType<JObject>())
                {
                    string kind = row.Value<string>("kind");
                    if (kind == "type")
                    {
                        string match = MatchKind(row.Value<string>("name"), name);
                        if (match == null) continue;
                        var candidate = TypeCandidate(library, row, rows, match);
                        if (row.Value<bool?>("unavailable") == true || !FamilyFits(candidate.Value<string>("family"), kinds)) others.Add(candidate); else types.Add(candidate);
                    }
                    else if (kind == "masterCopy")
                    {
                        var contents = (row["contents"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                        string match = MatchKind(row.Value<string>("name"), name);
                        var content = contents.Select(x => new { Item = x, Match = MatchKind(x.Value<string>("name"), name) }).Where(x => x.Match != null).ToList();
                        if (match == null && content.Count == 0) continue;
                        string best = match == "exact" || content.Any(x => x.Match == "exact") ? "exact" : "caseInsensitive";
                        var candidate = new JObject { ["library"] = LibraryReference(library), ["element"] = "masterCopy", ["matchKind"] = best,
                            ["masterCopyPath"] = row.Value<string>("masterCopyPath"), ["folder"] = Folder(row.Value<string>("masterCopyPath")), ["masterCopyName"] = row.Value<string>("name"),
                            ["matchedOn"] = match != null ? "masterCopyName" : "contentName", ["contents"] = new JArray(contents.Take(20).Select(x => x.DeepClone())) };
                        if (row.Value<bool?>("unavailable") == true) { candidate["unavailable"] = true; others.Add(candidate); } else masters.Add(candidate);
                    }
                }
            }
            // An exact spelling outranks a case-only match of the same element class; TIA compares names case-insensitively.
            types = PreferExact(types); masters = PreferExact(masters);
            var incomplete = libraries.Where(x => x.Value<bool?>("complete") != true).Select(x => x.Value<string>("name")).ToList();

            string status; JObject chosen = null; var decisive = new List<JObject>();
            if (kinds.Count > 0 && kinds.All(k => !LibraryKinds.Contains(k))) status = "notLibraryObject";
            else if (projectMatches != null && projectMatches.Count > 0) status = "presentInProject";
            else if (types.Any(x => IsProject(x)))
            {
                decisive = types.Where(IsProject).ToList();
                status = decisive.Count == 1 ? "projectLibrary" : "ambiguous";
            }
            else if (types.Count > 0)
            {
                decisive = types;
                status = types.Count == 1 ? "globalLibrary" : "ambiguous";
            }
            else if (masters.Count > 0)
            {
                // A project-library master copy is preferred over global ones, as for types.
                decisive = masters.Any(IsProject) ? masters.Where(IsProject).ToList() : masters;
                status = decisive.Count == 1 ? "masterCopy" : "ambiguous";
            }
            else status = incomplete.Count > 0 || projectMatches != null && !projectComplete ? "unknown" : "notFound";
            if (decisive.Count == 1) chosen = decisive[0];

            var matches = types.Concat(masters).ToList();
            result["status"] = status;
            result["matches"] = new JArray(matches.Take(MaximumMatches));
            result["matchesTruncated"] = matches.Count > MaximumMatches;
            if (others.Count > 0) result["otherMatches"] = new JArray(others.Take(MaximumMatches));
            if (status == "ambiguous")
            {
                result["candidateLibraries"] = new JArray(decisive.Select(x => x["library"].Value<string>("name")).Distinct(StringComparer.Ordinal));
                var guids = decisive.Select(x => x.Value<string>("typeGuid")).Where(x => x != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                result["sameTypeGuid"] = guids.Count == 1 && decisive.All(x => x.Value<string>("typeGuid") != null);
            }
            if (incomplete.Count > 0) result["incompleteLibraries"] = new JArray(incomplete);
            result["nextStep"] = NextStep(status, name, kinds, chosen, decisive, result, target);
            return result;
        }

        private static bool IsProject(JObject candidate) => candidate["library"]?.Value<string>("kind") == "project";

        private static List<JObject> PreferExact(List<JObject> candidates) =>
            candidates.Any(x => x.Value<string>("matchKind") == "exact") ? candidates.Where(x => x.Value<string>("matchKind") == "exact").ToList() : candidates;

        private static JObject LibraryReference(JObject library) => new JObject
        {
            ["libraryId"] = library["libraryId"]?.DeepClone(), ["name"] = library["name"]?.DeepClone(), ["kind"] = library["kind"]?.DeepClone(),
            ["family"] = library["family"]?.DeepClone(), ["path"] = library["path"]?.DeepClone(), ["revision"] = library["revision"]?.DeepClone()
        };

        internal static string Folder(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int slash = path.LastIndexOf('/');
            return slash > 0 ? path.Substring(0, slash) : "/";
        }

        private static JObject TypeCandidate(JObject library, JObject type, JArray rows, string match)
        {
            string guid = type.Value<string>("typeGuid");
            var versions = rows.OfType<JObject>().Where(x => x.Value<string>("kind") == "version" && guid != null && string.Equals(x.Value<string>("typeGuid"), guid, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => ParseVersion(x.Value<string>("version"))).ThenBy(x => x.Value<string>("versionGuid"), StringComparer.Ordinal).ToList();
            var candidate = new JObject { ["library"] = LibraryReference(library), ["element"] = "type", ["matchKind"] = match,
                ["typeName"] = type.Value<string>("name"), ["path"] = type.Value<string>("path"), ["folder"] = Folder(type.Value<string>("path")),
                ["typeGuid"] = guid, ["engineeringType"] = type.Value<string>("engineeringType"), ["family"] = TypeFamily(type.Value<string>("engineeringType")),
                ["doNotUse"] = type.Value<bool?>("doNotUse") == true,
                ["versions"] = new JArray(versions.Take(20).Select(x => new JObject { ["version"] = x.Value<string>("version"), ["versionGuid"] = x.Value<string>("versionGuid"),
                    ["state"] = x.Value<string>("state"), ["isDefault"] = x.Value<bool?>("isDefault") == true })),
                ["versionCount"] = versions.Count };
            if (type.Value<bool?>("unavailable") == true) { candidate["unavailable"] = true; candidate["reason"] = type.Value<string>("reason"); }
            var current = versions.FirstOrDefault(x => x.Value<bool?>("isDefault") == true);
            candidate["defaultVersion"] = current?.Value<string>("version");
            candidate["recommendedVersion"] = RecommendedVersion(candidate, versions, out string note);
            if (note != null) candidate["versionNote"] = note;
            return candidate;
        }

        /// <summary>
        /// The version library_instantiate accepts: committed, of a type not marked "do not use". The default when it is
        /// committed, otherwise the highest committed version; none when no version qualifies.
        /// </summary>
        internal static JToken RecommendedVersion(JObject type, List<JObject> versions, out string note)
        {
            note = null;
            if (type.Value<bool?>("doNotUse") == true) { note = "The type is marked \"do not use\"; library_instantiate refuses it."; return JValue.CreateNull(); }
            var current = versions.FirstOrDefault(x => x.Value<bool?>("isDefault") == true);
            if (current != null && current.Value<string>("state") == "Committed") return VersionReference(current);
            var released = versions.FirstOrDefault(x => x.Value<string>("state") == "Committed");
            if (released == null) { note = "No committed version; release one before instantiating."; return JValue.CreateNull(); }
            note = current == null ? "No default version; the highest committed version is recommended."
                : "The default version " + current.Value<string>("version") + " is " + current.Value<string>("state") + "; the highest committed version is recommended.";
            return VersionReference(released);
        }

        private static JObject VersionReference(JObject version) => new JObject { ["version"] = version.Value<string>("version"), ["versionGuid"] = version.Value<string>("versionGuid"), ["isDefault"] = version.Value<bool?>("isDefault") == true };

        internal static Version ParseVersion(string text)
        {
            Version parsed;
            return Version.TryParse((text ?? "").Trim().TrimStart('V', 'v'), out parsed) ? parsed : new Version(0, 0);
        }

        private static JObject NextStep(string status, string name, List<string> kinds, JObject chosen, List<JObject> decisive, JObject result, JObject target)
        {
            var step = new JObject { ["readOnly"] = true };
            switch (status)
            {
                case "notLibraryObject":
                    step["action"] = "defineInPlc";
                    step["summary"] = "\"" + name + "\" is reported as a " + string.Join("/", kinds).ToLowerInvariant() + "; libraries do not define tags or constants. Create it (change_prepare tag_create or constant_create) or correct the reference.";
                    break;
                case "presentInProject":
                    step["action"] = "inspectReference";
                    step["summary"] = "An object named \"" + name + "\" exists in the PLC (project.matches), so it is not missing. The compile error has another cause, such as a namespace or software-unit boundary, a different object kind or an interface mismatch. Read the calling block (block_read) and the object found.";
                    break;
                case "projectLibrary":
                case "globalLibrary":
                {
                    var version = chosen["recommendedVersion"] as JObject;
                    var library = (JObject)chosen["library"];
                    string where = status == "projectLibrary" ? "the project library" : "the global library \"" + library.Value<string>("name") + "\"";
                    if (version == null)
                    {
                        step["action"] = "resolveVersion";
                        step["summary"] = "Type \"" + chosen.Value<string>("typeName") + "\" is in " + where + " but has no instantiable version: " + chosen.Value<string>("versionNote");
                        break;
                    }
                    step["action"] = "instantiate";
                    step["summary"] = "Instantiate type \"" + chosen.Value<string>("typeName") + "\" version " + version.Value<string>("version") + " from " + where + " into the PLC"
                        + (status == "globalLibrary" ? "; TIA copies the version and its dependencies into the project library on instantiation" : "")
                        + ". Prepare it with change_prepare kind library_instantiate, review the preview, then change_apply.";
                    step["tool"] = "change_prepare";
                    step["kind"] = "library_instantiate";
                    step["payload"] = new JObject { ["schemaVersion"] = 1,
                        ["source"] = new JObject { ["libraryId"] = library["libraryId"]?.DeepClone(), ["revision"] = library["revision"]?.DeepClone() },
                        ["selection"] = new JArray(new JObject { ["typeGuid"] = chosen["typeGuid"]?.DeepClone(), ["versionGuid"] = version["versionGuid"]?.DeepClone() }),
                        ["target"] = target?.DeepClone() ?? new JObject() };
                    if (status == "globalLibrary") step["alternative"] = "To keep the project library in step first, copy the type with change_prepare kind library_copy_elements (destinationLibraryId = the project library), then instantiate from the project library.";
                    if (chosen["versionNote"] != null) step["note"] = chosen["versionNote"].DeepClone();
                    break;
                }
                case "masterCopy":
                {
                    var library = (JObject)chosen["library"];
                    step["action"] = "instantiateMasterCopy";
                    step["summary"] = "Master copy \"" + chosen.Value<string>("masterCopyName") + "\" in " + (IsProject(chosen) ? "the project library" : "the global library \"" + library.Value<string>("name") + "\"")
                        + " contains \"" + name + "\". A master copy is a plain copy without a version link. Prepare change_prepare kind library_instantiate with the masterCopyPath and destinationComposition blocks or types.";
                    step["tool"] = "change_prepare";
                    step["kind"] = "library_instantiate";
                    step["payload"] = new JObject { ["schemaVersion"] = 1,
                        ["source"] = new JObject { ["libraryId"] = library["libraryId"]?.DeepClone(), ["revision"] = library["revision"]?.DeepClone() },
                        ["selection"] = new JArray(new JObject { ["masterCopyPath"] = chosen["masterCopyPath"]?.DeepClone() }),
                        ["target"] = target?.DeepClone() ?? new JObject() };
                    // Only a Block report fixes the composition; a Data type may be a PLC data type (types) or an FB (blocks).
                    if (kinds.Count == 1 && kinds[0] == "Block") ((JObject)step["payload"])["destinationComposition"] = "blocks";
                    else step["note"] = "Set destinationComposition to blocks or types after checking the master copy's contents.";
                    break;
                }
                case "ambiguous":
                    step["action"] = "choose";
                    step["summary"] = "\"" + name + "\" matches " + decisive.Count + " candidates in " + string.Join(", ", ((JArray)result["candidateLibraries"]).Values<string>().Select(x => "\"" + x + "\""))
                        + ". Nothing is recommended. Choose one by libraryId and typeGuid; compare versions with library_compare first"
                        + (result.Value<bool?>("sameTypeGuid") == true ? " (all candidates carry the same type GUID)." : ".");
                    break;
                case "unknown":
                    step["action"] = "completeSearch";
                    step["summary"] = "\"" + name + "\" was not found, but the search was incomplete (incompleteLibraries or an incomplete PLC walk), so it may still exist there.";
                    break;
                default:
                    step["action"] = "openLibrary";
                    step["summary"] = "\"" + name + "\" is not in the PLC, its project library or any open global library. Open the library that provides it read-only (in TIA, or with library_package_stage and library_open) and call library_locate again."
                        + (result["otherMatches"] != null ? " otherMatches lists elements of that name that cannot supply it (another type family, or an element TIA could not load)." : "");
                    break;
            }
            return step;
        }

        /// <summary>
        /// Closed libraries from the installed catalog whose name starts the missing name (vendor libraries often prefix their
        /// blocks). A name hint only: these libraries were not searched.
        /// </summary>
        internal static JArray PrefixHints(string name, IEnumerable<JObject> notSearched)
        {
            return new JArray((notSearched ?? Enumerable.Empty<JObject>())
                .Where(x => { string library = x.Value<string>("name"); return !string.IsNullOrWhiteSpace(library) && library.Length >= 3 && name.StartsWith(library, StringComparison.OrdinalIgnoreCase); })
                .OrderByDescending(x => x.Value<string>("name").Length).ThenBy(x => x.Value<string>("name"), StringComparer.Ordinal)
                .Take(5).Select(x => new JObject { ["name"] = x["name"]?.DeepClone(), ["path"] = x["path"]?.DeepClone(), ["family"] = x["family"]?.DeepClone(),
                    ["basis"] = "The library name is a prefix of the missing name. It was not searched." }));
        }

        /// <summary>Counts per status, for the result summary.</summary>
        internal static JObject Summary(JArray results)
        {
            var summary = new JObject();
            foreach (var group in results.OfType<JObject>().GroupBy(x => x.Value<string>("status")).OrderBy(x => x.Key, StringComparer.Ordinal))
                summary[group.Key] = group.Count();
            return summary;
        }
    }
}
