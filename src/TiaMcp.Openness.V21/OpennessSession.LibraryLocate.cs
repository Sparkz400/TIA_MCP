using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // library_locate: where an undefined block or PLC data type can be found. Read-only: it compiles, opens, copies and
        // instantiates nothing. It searches the selected project's library and the global libraries that are already open
        // (in TIA or through library_open); closed catalog libraries are only listed. The decisions are LibraryLocateRules.
        private JObject LibraryLocate(JObject args)
        {
            EnsureAttached();
            var names = args["names"];
            if (names != null && names.Type != JTokenType.Array) throw new BridgeException("InvalidRequest", "names must be an array of strings.");
            var symbols = args["unresolvedSymbols"];
            if (symbols != null && symbols.Type != JTokenType.Array) throw new BridgeException("InvalidRequest", "unresolvedSymbols must be the array a compile result returns.");
            string plcPath = args.Value<string>("plcPath");
            var nameSource = new JObject();
            JObject selector = null;
            if (names == null && symbols == null)
            {
                // No names: take them from a compile this worker already ran. Nothing is compiled here.
                var compile = LocateCompileResult(args, plcPath, out selector, out string changeId);
                symbols = compile["unresolvedSymbols"] as JArray ?? UnresolvedSymbolRules.From(compile);
                nameSource["kind"] = "compileResult"; nameSource["changeId"] = changeId;
                nameSource["compilerSucceeded"] = compile["compilerSucceeded"]?.DeepClone();
                nameSource["note"] = "Names parsed from TIA's English compiler text (Block/Data type \"name\" not defined); other UI languages list nothing.";
            }
            else nameSource["kind"] = symbols != null ? (names != null ? "namesAndUnresolvedSymbols" : "unresolvedSymbols") : "names";
            var requests = LibraryLocateRules.Requests(names as JArray, symbols as JArray, out var skipped);

            var projectArgs = new JObject { ["projectName"] = args["projectName"] ?? selector?["projectName"] };
            var project = SelectProject(projectArgs);
            plcPath = plcPath ?? selector?.Value<string>("plcPath");
            var target = new JObject { ["projectName"] = project.Name };
            if (plcPath != null) target["plcPath"] = plcPath;

            // PLC objects of the same names, in every software scope (software units and system groups included).
            Dictionary<string, JArray> present = null; bool projectComplete = true;
            if (plcPath != null)
            {
                var plc = SelectPlc(project, new JObject { ["projectName"] = project.Name, ["plcPath"] = plcPath });
                present = requests.OfType<JObject>().ToDictionary(x => x.Value<string>("name"), x => new JArray(), StringComparer.Ordinal);
                var budget = new ScanBudget(50000); var warnings = new JArray();
                foreach (var scope in SoftwareScopes(plc, budget, warnings))
                {
                    foreach (var block in ScopeBlocks(scope, budget)) AddPresent(present, block.Item.Name, block.Path, "block", block.Item.GetType().Name);
                    foreach (var type in ScopeTypes(scope, budget)) AddPresent(present, type.Item.Name, type.Path, "plcDataType", type.Item.GetType().Name);
                }
                projectComplete = !budget.Truncated && warnings.Count == 0;
            }

            var libraries = new List<JObject>(); var refused = new JArray();
            foreach (var entry in LocateLibraries(project, refused)) libraries.Add(LocateLibraryRows(entry));
            var notSearched = LocateClosedCatalog();

            var results = new JArray();
            foreach (var request in requests.OfType<JObject>())
            {
                JArray matches = null;
                if (present != null) present.TryGetValue(request.Value<string>("name"), out matches);
                var row = LibraryLocateRules.Locate(request, present == null ? null : matches ?? new JArray(), projectComplete, libraries, target);
                if (row.Value<string>("status") == "notFound" || row.Value<string>("status") == "unknown")
                {
                    var hints = LibraryLocateRules.PrefixHints(request.Value<string>("name"), notSearched.OfType<JObject>());
                    if (hints.Count > 0) row["closedLibraryHints"] = hints;
                }
                results.Add(row);
            }

            var result = Envelope();
            result["readOnly"] = true;
            result["project"] = ProjectInfo(project);
            result["plcPath"] = plcPath;
            result["nameSource"] = nameSource;
            result["results"] = results;
            result["summary"] = LibraryLocateRules.Summary(results);
            result["skipped"] = skipped;
            result["searchedLibraries"] = new JArray(libraries.Select(x => new JObject { ["libraryId"] = x["libraryId"], ["name"] = x["name"], ["kind"] = x["kind"], ["family"] = x["family"],
                ["path"] = x["path"], ["revision"] = x["revision"], ["complete"] = x["complete"], ["reason"] = x["reason"], ["elements"] = (x["rows"] as JArray)?.Count ?? 0 }));
            if (refused.Count > 0) result["unregisteredLibraries"] = refused;
            result["notSearchedLibraries"] = notSearched;
            result["completeness"] = new JObject {
                ["projectChecked"] = plcPath != null, ["projectComplete"] = plcPath == null ? JValue.CreateNull() : (JToken)projectComplete,
                ["librariesComplete"] = libraries.All(x => x.Value<bool>("complete")) && refused.Count == 0,
                ["scope"] = "The selected project's library and the global libraries already open in TIA or through library_open; closed catalog libraries are listed under notSearchedLibraries and never opened. Names are compared exactly, then case-insensitively; namespaces are not compared.",
                ["references"] = "referencedBy is the compiler message location of each report; library_locate does not search the program for callers." };
            return result;
        }

        private static void AddPresent(Dictionary<string, JArray> present, string name, string path, string kind, string engineeringType)
        {
            foreach (var key in present.Keys)
            {
                string match = LibraryLocateRules.MatchKind(name, key);
                if (match != null) present[key].Add(new JObject { ["path"] = path, ["name"] = name, ["kind"] = kind, ["engineeringType"] = engineeringType, ["matchKind"] = match });
            }
        }

        // The compile result of an in-session change (by changeId, or the newest for plcPath), or a saved change journal.
        private JObject LocateCompileResult(JObject args, string plcPath, out JObject selector, out string changeId)
        {
            changeId = args.Value<string>("changeId");
            selector = null;
            if (changeId != null)
            {
                if (_changes.TryGetValue(changeId, out var change))
                {
                    selector = change.Selector;
                    return change.Compilation ?? throw new BridgeException("ChangeNotFound", "Change " + changeId + " has no compile result. Pass names, or the changeId of an applied compiling change.");
                }
                if (!Guid.TryParseExact(changeId, "N", out _)) throw new BridgeException("InvalidRequest", "changeId must be a 32-character change GUID.");
                string directory = args.Value<string>("changeArtifactDirectory");
                string journal = directory == null ? null : Path.Combine(Path.GetFullPath(directory), "change-" + changeId, "journal.json");
                if (journal == null || !File.Exists(journal)) throw new BridgeException("ChangeNotFound", "No change " + changeId + " in this session and no saved journal for it.");
                if (new FileInfo(journal).Length > 64 * 1024 * 1024) throw new BridgeException("ResponseTooLarge", "Journal exceeds 64 MiB.");
                var data = JObject.Parse(File.ReadAllText(journal));
                // A journal records no selector: projectName and plcPath come from the request.
                return data["compile"] as JObject ?? throw new BridgeException("ChangeNotFound", "The saved change " + changeId + " has no compile result.");
            }
            if (plcPath == null) throw new BridgeException("InvalidRequest", "Supply names, unresolvedSymbols, changeId or plcPath.");
            var latest = _changes.Values.Where(x => x.Compilation != null && x.Selector?.Value<string>("plcPath") == plcPath)
                .OrderByDescending(x => x.PreparedUtc).FirstOrDefault();
            if (latest == null)
                throw new BridgeException("ChangeNotFound", "This worker session has no compile result for " + plcPath + ". library_locate never compiles. Pass the names, or compile first (change_prepare kind plc_compile, then change_apply; that saves the project) and call again.",
                    new JObject { ["nextStep"] = new JObject { ["tool"] = "change_prepare", ["kind"] = "plc_compile", ["payload"] = new JObject(), ["plcPath"] = plcPath } });
            selector = latest.Selector; changeId = latest.Id;
            return latest.Compilation;
        }

        // The selected project's library first, then every global library open in TIA or through library_open.
        // Registering a library handle is session bookkeeping, as in library_list; nothing native is opened.
        private List<ManagedLibrary> LocateLibraries(Project project, JArray refused)
        {
            var result = new List<ManagedLibrary>();
            void Add(Func<ManagedLibrary> register, string name)
            {
                try { var entry = register(); if (!result.Contains(entry)) result.Add(entry); }
                catch (BridgeException error) when (error.Code == "LibraryLimitExceeded") { refused.Add(new JObject { ["name"] = name, ["reason"] = error.Message }); }
            }
            Add(() => RegisterLibrary(project.ProjectLibrary, project, null, false, true), project.Name);
            foreach (var library in _portal.GlobalLibraries) Add(() => RegisterLibrary(library, null, library, false, false), library.Name);
            foreach (var entry in _libraries.Values.Where(x => x.Global != null).ToList()) if (!result.Contains(entry)) result.Add(entry);
            return result;
        }

        private static JObject LocateLibraryRows(ManagedLibrary library)
        {
            var row = new JObject { ["libraryId"] = library.Id, ["kind"] = library.Project != null ? "project" : "global",
                ["family"] = library.Project != null ? "project" : library.Global.GetType().Name, ["name"] = library.Project?.Name ?? library.Global.Name,
                ["path"] = library.Project?.Path?.FullName ?? library.Global.Path?.FullName };
            try
            {
                // The rows and revision of library_query: a complete walk's revision is the one change_prepare checks.
                var budget = new ScanBudget(50000);
                var rows = LibraryMetadata(library, budget);
                bool complete = !budget.Truncated;
                // An element TIA cannot load without its name is a gap in the search.
                if (rows.OfType<JObject>().Any(x => x.Value<bool?>("unavailable") == true && string.IsNullOrEmpty(x.Value<string>("name")))) { complete = false; row["reason"] = "An element could not be loaded and has no readable name."; }
                if (budget.Truncated) row["reason"] = "The library exceeds the 50000-entry metadata budget.";
                row["rows"] = rows; row["complete"] = complete;
                row["revision"] = budget.Truncated ? JValue.CreateNull() : (JToken)ChangeHash(rows.ToString(Formatting.None));
            }
            catch (Exception error)
            {
                // One unreadable library marks itself incomplete; it does not fail the search of the others.
                row["rows"] = new JArray(); row["complete"] = false; row["revision"] = JValue.CreateNull();
                row["reason"] = "The library could not be read: " + error.Message;
            }
            return row;
        }

        private JArray LocateClosedCatalog()
        {
            try
            {
                return new JArray(_portal.GlobalLibraries.GetGlobalLibraryInfos().Where(x => !x.IsOpen).Take(200)
                    .Select(x => new JObject { ["name"] = x.Name, ["path"] = x.Path?.FullName, ["family"] = x.LibraryType.ToString(),
                        ["route"] = "Open it read-only in TIA, or stage it (library_package_stage hostPath) and open it with library_open, then call library_locate again." }));
            }
            catch (Exception error) when (!(error is BridgeException))
            {
                return new JArray(new JObject { ["error"] = "The installed library catalog could not be read: " + error.Message });
            }
        }
    }
}
