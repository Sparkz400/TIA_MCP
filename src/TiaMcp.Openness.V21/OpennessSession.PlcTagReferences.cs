using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using TiaMcp.Model;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        private const string PlcReferenceCaptureSchema = "plc-tag-references-capture.v1";
        private const int MaxReferenceBlocks = 256, MaxReferenceInterfaces = 512, MaxReferenceTypes = 512;

        // plc_tag_references. Without capture: a read-only native capture (generated SCL/STL sources, LAD/FBD XML, the interfaces of
        // the data blocks and PLC data types the scanned code names, the PLC's name inventory, an optional plc_compile journal) into a
        // hashed manifest, then the report. With capture: offline over that manifest; rename always is. No project change or save.
        private JObject PlcTagReferences(JObject args)
        {
            string mode = ChangeText(args, "mode", 16);
            if (mode != "report" && mode != "rename") throw new BridgeException("InvalidRequest", "mode must be report or rename.");
            string root = ArtifactDirectory(args);
            string capturePath;
            if (args["capture"] != null)
            {
                foreach (string field in new[] { "blockPaths", "dataBlocks", "maxBlocks", "compileChangeId", "plcPath", "projectName" })
                    if (args[field] != null) throw new BridgeException("InvalidRequest", field + " selects a new capture; it cannot be combined with capture.");
                capturePath = RequirePlcReferenceFile(root, args["capture"] as JObject);
            }
            else if (mode == "rename") throw new BridgeException("InvalidRequest", "rename works offline over the capture a report returned: pass capture {path, sha256}.");
            else capturePath = CapturePlcReferences(args, root);
            var manifest = JObject.Parse(File.ReadAllText(capturePath));
            if (manifest.Value<string>("schemaVersion") != PlcReferenceCaptureSchema)
                throw new BridgeException("PlcReferenceCaptureInvalid", "The capture is not a plc_tag_references capture manifest.");
            var evidence = LoadPlcReferenceEvidence(root, manifest);
            string output = Path.Combine(root, "plc-references-" + mode + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            JObject result;
            try
            {
                if (mode == "report")
                {
                    int limit = args["limit"] == null ? 50 : args["limit"].Type == JTokenType.Integer && args.Value<int>("limit") is int l && l >= 1 && l <= 500 ? l
                        : throw new BridgeException("InvalidRequest", "limit must be an integer from 1 to 500.");
                    result = PlcTagReferenceRules.Report(evidence, limit, out var full);
                    full["capture"] = ChangeArtifact(capturePath);
                    full["selection"] = manifest["selection"]?.DeepClone();
                    string path = Path.Combine(output, "plc-reference-report.json");
                    File.WriteAllText(path, full.ToString());
                    result["reportArtifact"] = ChangeArtifact(path);
                    result["note"] = "Unresolved paths do not resolve against the current data block, PLC data type and tag declarations. Unverifiable paths reach a member whose type was not read "
                        + "(a system type, an unread data type, a technology object): nothing is judged below it. Candidates are suggestions only; rename applies an explicit map you review.";
                }
                else
                {
                    if (!(args["renames"] is JObject renames)) throw new BridgeException("InvalidRequest", "renames must be an object {\"old path\": \"new path\"}.");
                    int written = 0;
                    result = PlcTagReferenceRules.RenamePlan(evidence, renames, (block, text) =>
                    {
                        string file = Path.Combine(output, ++written + "-" + SafeFileName(block.Name) + (block.Language == "STL" ? ".awl" : ".scl"));
                        File.WriteAllText(file, text, new UTF8Encoding(block.SourceBom));
                        return ChangeArtifact(file);
                    });
                    string path = Path.Combine(output, "plc-reference-rename-plan.json");
                    File.WriteAllText(path, result.ToString());
                    result["planArtifact"] = ChangeArtifact(path);
                    result["capturedAtUtc"] = manifest["capturedAtUtc"]?.DeepClone();
                    result["nextStep"] = "Review each block's diff, then change_prepare its change (kind source_upsert, payload with sourceRef) and change_apply it with compile=true. "
                        + "A patched source replaces the whole block with the text captured at capturedAtUtc: capture right before planning and do not edit these blocks in the TIA editor in between "
                        + "(each planned block lists the capturedModifiedDate to compare). Each block is its own change. Then run plc_tag_references mode=report again: a new capture shows what still does not resolve. LAD/FBD occurrences (noApplyRoute) stay to change by hand.";
                }
            }
            catch (ArgumentException error) { throw new BridgeException("InvalidRequest", error.Message); }
            result["mode"] = mode;
            result["plcPath"] = evidence.PlcPath;
            result["capture"] = ChangeArtifact(capturePath);
            result["nativeMutationPerformed"] = false;
            result["runtimeVerified"] = false;
            return result;
        }

        private static string RequirePlcReferenceFile(string directory, JObject artifact)
        {
            string path = artifact?.Value<string>("path"), hash = artifact?.Value<string>("sha256");
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!ProjectPathIsAbsolute(path) || !Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(hash) || !File.Exists(path))
                throw new BridgeException("PlcReferenceCaptureInvalid", "A capture file is missing, outside the Host export directory, or not named with its sha256.");
            try { ClassicScreenRecoveryRules.RequireUnlinkedArtifact(path); }
            catch (ArgumentException error) { throw new BridgeException("PlcReferenceCaptureInvalid", error.Message); }
            if (ChangeFileHash(path) != hash) throw new BridgeException("PlcReferenceCaptureInvalid", "A capture file changed since it was written: " + Path.GetFileName(path));
            return path;
        }

        private PlcReferenceEvidence LoadPlcReferenceEvidence(string root, JObject manifest)
        {
            var evidence = new PlcReferenceEvidence { PlcPath = manifest.Value<string>("plcPath") };
            foreach (var row in (manifest["blocks"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var block = new PlcReferenceEvidence.Block { Name = row.Value<string>("name"), Path = row.Value<string>("path"), Kind = row.Value<string>("kind"),
                    Language = row.Value<string>("language"), Unscanned = row.Value<string>("unscanned"), ModifiedDate = row.Value<string>("modifiedDate") };
                if (row["source"] is JObject source)
                {
                    var bytes = File.ReadAllBytes(RequirePlcReferenceFile(root, source));
                    block.SourceBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                    block.Source = new UTF8Encoding(false, true).GetString(bytes, block.SourceBom ? 3 : 0, bytes.Length - (block.SourceBom ? 3 : 0));
                    block.SourceSha256 = source.Value<string>("sha256");
                }
                else if (row["xml"] is JObject xml) block.Xml = ExportedXml.Load(RequirePlcReferenceFile(root, xml));
                evidence.Blocks.Add(block);
            }
            var inventory = manifest["inventory"] as JObject ?? throw new BridgeException("PlcReferenceCaptureInvalid", "The capture has no name inventory.");
            Func<string, Dictionary<string, XDocument>> documents = field => (manifest[field] as JObject ?? new JObject()).Properties()
                .ToDictionary(p => p.Name, p => ExportedXml.Load(RequirePlcReferenceFile(root, (JObject)p.Value)), StringComparer.Ordinal);
            Func<string, Dictionary<string, string>> texts = field => (manifest[field] as JObject ?? new JObject()).Properties()
                .ToDictionary(p => p.Name, p => (string)p.Value, StringComparer.Ordinal);
            evidence.Model = new PlcSymbolModel(((JObject)inventory["blocks"]).Properties().ToDictionary(p => p.Name, p => (string)p.Value, StringComparer.Ordinal),
                documents("interfaces"), texts("interfaceFailures"), documents("types"), texts("typeFailures"),
                (inventory["types"] as JArray ?? new JArray()).Values<string>(),
                ((JObject)inventory["tags"]).Properties().ToDictionary(p => p.Name, p => (string)p.Value, StringComparer.Ordinal),
                (inventory["constants"] as JArray ?? new JArray()).Values<string>(), (inventory["technologyObjects"] as JArray ?? new JArray()).Values<string>());
            if (manifest["compile"] is JObject compile) evidence.Compilation = JObject.Parse(File.ReadAllText(RequirePlcReferenceFile(root, compile)));
            return evidence;
        }

        private sealed class ReferenceBlock { internal SoftwareScope Scope; internal BlockEntry Entry; internal readonly List<string> SelectedBy = new List<string>(); }

        private string CapturePlcReferences(JObject args, string root)
        {
            var plc = SelectPlc(args);
            var project = plc.Project;
            int maxBlocks = args["maxBlocks"] == null ? 64 : args["maxBlocks"].Type == JTokenType.Integer && args.Value<int>("maxBlocks") is int m && m >= 1 && m <= MaxReferenceBlocks ? m
                : throw new BridgeException("InvalidRequest", "maxBlocks must be an integer from 1 to " + MaxReferenceBlocks + ".");
            var explicitPaths = ChangeStringArray(args, "blockPaths", MaxReferenceBlocks, 4096, true);
            var extraDataBlocks = ChangeStringArray(args, "dataBlocks", 64, 4096, true);
            string directory = Path.Combine(root, "plc-references-capture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var manifest = new JObject { ["schemaVersion"] = PlcReferenceCaptureSchema, ["plcPath"] = plc.Path, ["project"] = ProjectInfo(project),
                ["capturedAtUtc"] = DateTime.UtcNow.ToString("O") };
            JObject compilation = null;
            if (args["compileChangeId"] != null)
            {
                compilation = ReadCompileJournal(args, project, out var journal);
                string file = Path.Combine(directory, "compile.json");
                File.WriteAllText(file, compilation.ToString());
                manifest["compile"] = ChangeArtifact(file);
                manifest["compileChangeId"] = args.Value<string>("compileChangeId");
                manifest["compileJournalSha256"] = ChangeFileHash(journal);
            }

            // Name inventory of the PLC and its software units.
            var budget = new ScanBudget(200000);
            var scopes = SoftwareScopes(plc, budget);
            var all = new List<ReferenceBlock>();
            var blockKinds = new JObject();
            var tags = new JObject();
            var constants = new SortedSet<string>(StringComparer.Ordinal);
            var types = new Dictionary<string, TypeEntry>(StringComparer.Ordinal);
            foreach (var scope in scopes)
            {
                foreach (var entry in ScopeBlocks(scope, budget))
                {
                    all.Add(new ReferenceBlock { Scope = scope, Entry = entry });
                    if (blockKinds[entry.Item.Name] == null) blockKinds[entry.Item.Name] = entry.Item.GetType().Name;
                }
                foreach (var table in TagTables(scope.Tags, scope.Path + "/tags", budget))
                {
                    foreach (var tag in table.Item.Tags)
                    {
                        if (!budget.Take()) break;
                        var values = BatchedAttributeReads.Tag(tag);
                        if (tags[values.Name] == null) tags[values.Name] = values.DataTypeName;
                    }
                    foreach (var constant in table.Item.UserConstants) constants.Add(constant.Name);
                    foreach (var constant in table.Item.SystemConstants) constants.Add(constant.Name);
                }
                foreach (var type in ScopeTypes(scope, budget)) if (!types.ContainsKey(type.Item.Name)) types.Add(type.Item.Name, type);
            }
            var technology = TechnologyObjects(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", budget).Select(t => t.Item.Name).Distinct(StringComparer.Ordinal).ToList();
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "The PLC's name inventory exceeds its bound; a reference report would not be complete.");
            manifest["inventory"] = new JObject { ["blocks"] = blockKinds, ["tags"] = tags, ["constants"] = new JArray(constants),
                ["types"] = new JArray(types.Keys.OrderBy(k => k, StringComparer.Ordinal)), ["technologyObjects"] = new JArray(technology.OrderBy(k => k, StringComparer.Ordinal)) };

            // Selection: explicit paths first, then blocks the compiler's error rows name, then every inconsistent program block.
            var selected = new List<ReferenceBlock>();
            Action<ReferenceBlock, string> select = (block, why) => { if (!selected.Contains(block)) selected.Add(block); block.SelectedBy.Add(why); };
            foreach (string path in explicitPaths)
            {
                var match = all.Where(b => string.Equals(b.Entry.Path, path, StringComparison.Ordinal)).ToList();
                if (match.Count != 1) throw new BridgeException("ObjectNotFound", "blockPaths names no single block of this PLC: " + path, new JObject { ["blockPath"] = path });
                select(match[0], "blockPaths");
            }
            var locations = PlcTagReferenceRules.CompileErrorLocations(compilation);
            foreach (var block in all.Where(b => !(b.Entry.Item is DataBlock) && !b.Entry.NativeSystemGroup && locations.Contains(b.Entry.Item.Name))) select(block, "compileMessages");
            foreach (var block in all.Where(b => !(b.Entry.Item is DataBlock) && !b.Entry.NativeSystemGroup && !b.Entry.Item.IsConsistent)) select(block, "inconsistent");
            var cut = selected.Skip(maxBlocks).Select(b => b.Entry.Path).ToList();
            selected = selected.Take(maxBlocks).ToList();
            manifest["selection"] = new JObject { ["maxBlocks"] = maxBlocks, ["selected"] = selected.Count, ["truncated"] = cut.Count > 0, ["notScanned"] = new JArray(cut),
                ["rule"] = "blockPaths, then program blocks named by compiler error rows (compileChangeId), then every inconsistent program block of the PLC and its software units." };

            // Sources and graphical exports, under one exclusive access; generation is guarded like a write and cleaned up.
            var rows = new JArray();
            var sourceDirectory = Directory.CreateDirectory(Path.Combine(directory, "sources")).FullName;
            var xmlDirectory = Directory.CreateDirectory(Path.Combine(directory, "xml")).FullName;
            bool textual = selected.Any(b => !b.Entry.Item.IsKnowHowProtected && (b.Entry.Item.ProgrammingLanguage.ToString() == "SCL" || b.Entry.Item.ProgrammingLanguage.ToString() == "STL"));
            if (textual) EnsureProjectOffline(project);
            var removedSources = new JArray();
            Action capture = () =>
            {
                int index = 0;
                foreach (var block in selected)
                {
                    var item = block.Entry.Item;
                    string language = item.ProgrammingLanguage.ToString();
                    var row = new JObject { ["name"] = item.Name, ["path"] = block.Entry.Path, ["kind"] = item.GetType().Name, ["language"] = language,
                        ["isConsistent"] = item.IsConsistent, ["modifiedDate"] = item.ModifiedDate.ToUniversalTime().ToString("O"), ["scopePath"] = block.Scope.Path, ["selectedBy"] = new JArray(block.SelectedBy) };
                    rows.Add(row);
                    string stem = ++index + "-" + SafeFileName(item.Name);
                    if (item.IsKnowHowProtected) { row["unscanned"] = "KnowHowProtected"; continue; }
                    try
                    {
                        if (language == "SCL" || language == "STL")
                        {
                            var sources = (block.Scope.Unit?.ExternalSourceGroup ?? plc.Software.ExternalSourceGroup) as PlcExternalSourceSystemGroup;
                            if (sources == null) { row["unscanned"] = "NoExternalSourceGroup"; continue; }
                            string file = Path.Combine(sourceDirectory, stem + (language == "STL" ? ".awl" : ".scl"));
                            foreach (var name in GenerateSourceFile(sources, item, file, "Source generation left an external source in the project that could not be removed.")) removedSources.Add(name);
                            if (!File.Exists(file) || new FileInfo(file).Length == 0) { row["unscanned"] = "NoGeneratedSource"; continue; }
                            row["source"] = ChangeArtifact(file);
                        }
                        else if (language == "LAD" || language == "FBD")
                        {
                            string file = Path.Combine(xmlDirectory, stem + ".xml");
                            item.Export(new FileInfo(file), ExportOptions.WithDefaults);
                            row["xml"] = ChangeArtifact(file);
                        }
                        else row["unscanned"] = "LanguageNotScanned";
                    }
                    catch (EngineeringException error)
                    {
                        row["unscanned"] = (language == "SCL" || language == "STL" ? "SourceGenerationRefused: " : "XmlExportRefused: ") + error.Message
                            + (language == "LAD" || language == "FBD" ? " Read it with block_read format=simaticSd; plc_compile messages still name its unresolved operands." : "");
                    }
                }
            };
            if (textual)
                using (_portal.ExclusiveAccess("TIA MCP: generate block sources for a reference report"))
                {
                    bool modifiedBefore = project.IsModified;
                    capture();
                    RecordIfThisReadModified(project, modifiedBefore, "plc_tag_references");
                }
            else capture();
            manifest["blocks"] = rows;
            manifest["removedExternalSources"] = removedSources;

            // The data blocks and PLC data types the scanned code and compiler messages name, read as native XML.
            var roots = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var row in rows.OfType<JObject>())
            {
                if (row["source"] is JObject source)
                    foreach (var reference in PlcSourceScanner.Scan(File.ReadAllText(source.Value<string>("path")))) roots.Add(reference.Segments[0].Name);
                else if (row["xml"] is JObject xml)
                    foreach (var reference in PlcTagReferenceRules.GraphicalReferences(ExportedXml.Load(xml.Value<string>("path")))) roots.Add(reference.Key[0]);
            }
            foreach (var finding in PlcTagReferenceRules.CompileFindings(compilation)) roots.Add(finding.Names[0]);
            // A root that names no block may be a renamed DB: read its case-only and renumbered candidates too, so a rename
            // to them can be checked. dataBlocks names further DBs a rename may target.
            var dataBlockNames = all.Where(b => b.Entry.Item is DataBlock).Select(b => b.Entry.Item.Name).Distinct(StringComparer.Ordinal).ToList();
            foreach (string unknown in roots.Where(r => blockKinds[r] == null && tags[r] == null).ToList())
                foreach (string candidate in dataBlockNames.Where(n => string.Equals(n, unknown, StringComparison.OrdinalIgnoreCase) || PlcTagReferenceRules.Renumbered(n, unknown)))
                    roots.Add(candidate);
            foreach (string name in extraDataBlocks)
            {
                if (!dataBlockNames.Contains(name)) throw new BridgeException("ObjectNotFound", "dataBlocks names no data block of this PLC: " + name, new JObject { ["dataBlock"] = name });
                roots.Add(name);
            }
            var interfaces = new JObject();
            var interfaceFailures = new JObject();
            var pendingTypes = new Queue<string>();
            var interfaceDirectory = Directory.CreateDirectory(Path.Combine(directory, "interfaces")).FullName;
            int read = 0;
            foreach (string name in roots)
            {
                var block = all.FirstOrDefault(b => b.Entry.Item is DataBlock && string.Equals(b.Entry.Item.Name, name, StringComparison.Ordinal));
                if (block == null || block.Entry.Item.GetType().Name == "ArrayDB") continue;
                if (block.Entry.Item.IsKnowHowProtected) { interfaceFailures[name] = "KnowHowProtected"; continue; }
                if (++read > MaxReferenceInterfaces) { interfaceFailures[name] = "InterfaceBound"; continue; }
                string file = Path.Combine(interfaceDirectory, read + "-" + SafeFileName(name) + ".xml");
                try
                {
                    block.Entry.Item.Export(new FileInfo(file), ExportOptions.WithDefaults);
                    interfaces[name] = ChangeArtifact(file);
                    foreach (string type in PlcSymbolModel.QuotedTypes(ExportedXml.Load(file))) pendingTypes.Enqueue(type);
                }
                catch (EngineeringException error) { interfaceFailures[name] = error.Message; }
            }
            foreach (var tag in tags.Properties())
            {
                string element = PlcSymbolModel.ElementType((string)tag.Value, out _);
                if (PlcSymbolModel.IsQuoted(element) && roots.Contains(tag.Name)) pendingTypes.Enqueue(PlcSymbolModel.Unquote(element));
            }
            var typeArtifacts = new JObject();
            var typeFailures = new JObject();
            var typeDirectory = Directory.CreateDirectory(Path.Combine(directory, "types")).FullName;
            int typesRead = 0;
            while (pendingTypes.Count > 0)
            {
                string name = pendingTypes.Dequeue();
                if (typeArtifacts[name] != null || typeFailures[name] != null || !types.TryGetValue(name, out var entry)) continue;
                if (entry.Item.IsKnowHowProtected) { typeFailures[name] = "KnowHowProtected"; continue; }
                if (++typesRead > MaxReferenceTypes) { typeFailures[name] = "TypeBound"; continue; }
                string file = Path.Combine(typeDirectory, typesRead + "-" + SafeFileName(name) + ".xml");
                try
                {
                    entry.Item.Export(new FileInfo(file), ExportOptions.WithDefaults);
                    typeArtifacts[name] = ChangeArtifact(file);
                    foreach (string type in PlcSymbolModel.QuotedTypes(ExportedXml.Load(file))) pendingTypes.Enqueue(type);
                }
                catch (EngineeringException error) { typeFailures[name] = error.Message; }
            }
            manifest["interfaces"] = interfaces;
            manifest["interfaceFailures"] = interfaceFailures;
            manifest["types"] = typeArtifacts;
            manifest["typeFailures"] = typeFailures;
            string manifestPath = Path.Combine(directory, "capture.json");
            File.WriteAllText(manifestPath, manifest.ToString());
            return manifestPath;
        }

        // The compiler result a plc_compile (or any change applied with compile=true) journaled, for the same open project.
        private static JObject ReadCompileJournal(JObject args, Project project, out string journal)
        {
            string id = ChangeText(args, "compileChangeId", 64);
            if (!Guid.TryParseExact(id, "N", out _)) throw new BridgeException("InvalidRequest", "compileChangeId must be the 32-character changeId of an applied plc_compile change.");
            string changes = ChangeText(args, "changesDirectory", 4096);
            if (!Path.IsPathRooted(changes)) throw new BridgeException("InvalidRequest", "changesDirectory must be absolute.");
            journal = Path.Combine(Path.GetFullPath(changes), "change-" + id, "journal.json");
            if (!File.Exists(journal)) throw new BridgeException("ChangeNotFound", "No saved journal exists for compileChangeId.");
            if (new FileInfo(journal).Length > 64 * 1024 * 1024) throw new BridgeException("ResponseTooLarge", "The compile journal exceeds 64 MiB.");
            var data = JObject.Parse(File.ReadAllText(journal));
            if (!string.Equals(data.Value<string>("projectPath"), project.Path?.FullName, StringComparison.OrdinalIgnoreCase))
                throw new BridgeException("CompileEvidenceMismatch", "The compile journal belongs to another project.", new JObject { ["journalProject"] = data.Value<string>("projectPath") });
            return data["compile"] as JObject ?? throw new BridgeException("CompileEvidenceUnavailable",
                "The change journal holds no compiler result. Apply plc_compile (change_prepare kind plc_compile, change_apply compile=true) first, or omit compileChangeId.");
        }
    }
}
