using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.Units;
using TiaMcp.Model;
using TiaMcp.Analysis;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        private static readonly string[] SoftwareSectionNames = { "blocks", "tags", "constants", "types", "technology" };

        /// <summary>The sections named by include (comma-separated), or null for all of them.</summary>
        internal static HashSet<string> SoftwareSections(string include)
        {
            if (include == null) return null;
            var names = include.Split(',').Select(name => name.Trim()).ToArray();
            if (names.Any(name => !SoftwareSectionNames.Contains(name, StringComparer.Ordinal)))
                throw new BridgeException("InvalidRequest", "include accepts a comma-separated list of: " + string.Join(", ", SoftwareSectionNames) + ".");
            return new HashSet<string>(names, StringComparer.Ordinal);
        }

        private JObject SoftwareInspect(JObject args)
        {
            var plc = SelectInspectionPlc(args, "scopePath");
            var budget = new ScanBudget(Limit(args, 500));
            var warnings = new JArray();
            var filter = new SoftwareObjectFilter(args.Value<string>("groupPath"), args.Value<string>("namePrefix"));
            // With a filter only matching rows take maxItems; the walk has its own bound so later stations are reached.
            var walk = filter.Active ? new ScanBudget(MemberWalkLimit) : budget;
            Func<bool> take = () => walk == budget || budget.Take();
            var sections = SoftwareSections(args.Value<string>("include"));
            Func<string, bool> wants = section => sections == null || sections.Contains(section);
            bool compact = args.Value<bool?>("compact") == true;
            // The first place the item bound cut the result, so a caller sees what is missing instead of inferring it.
            JObject truncation = null;
            Action<string, string> cut = (section, detail) => { if (truncation == null) truncation = new JObject { ["section"] = section, ["detail"] = detail,
                ["hint"] = "Raise maxItems, or narrow the read with include, groupPath or namePrefix." }; };
            var technologyEntries = TechnologyObjects(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", walk).ToList();
            var technologyMembership = new TechnologyBlockMembership();
            foreach (var technologyEntry in technologyEntries) technologyMembership.AddTechnology(technologyEntry.Item, technologyEntry.Path);
            var scopes = SoftwareScopes(plc, walk, warnings).Where(scope => string.IsNullOrWhiteSpace(args.Value<string>("scopePath")) || scope.Path == args.Value<string>("scopePath")).ToList();
            if (!string.IsNullOrWhiteSpace(args.Value<string>("scopePath"))) RequireOne(scopes.Count, budget, "PLC or software-unit scope");
            var result = Envelope();
            var groupListing = new SoftwareGroupListing(filter, sections != null, Limit(args, 500));
            var units = new JArray();
            var blocks = new JArray();
            var tables = new JArray();
            var types = new JArray();
            foreach (var scope in scopes)
            {
                var scopeInfo = new JObject { ["path"] = scope.Path, ["name"] = scope.Name, ["kind"] = scope.Kind,
                    ["identity"] = IdentityInfo(plc.Project, plc.Path, scope.Path, scope.Path, scope.Kind, scope.Name) };
                units.Add(scopeInfo);
                scopeInfo["namespacePreset"] = scope.Unit?.NamespacePreset;
                if (groupListing.Listed)
                {
                    // Group paths never take maxItems: with many groups they used it up before any requested section was read.
                    scopeInfo["groups"] = new JArray(groupListing.Take(EngineeringGroupPaths(scope.Blocks, scope.Path + "/blocks", 0)
                        .Concat(EngineeringGroupPaths(scope.Types, scope.Path + "/types", 0))
                        .Concat(EngineeringGroupPaths(scope.Tags, scope.Path + "/tags", 0))
                        .Concat(scope.Path == plc.Path ? EngineeringGroupPaths(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", 0) : Enumerable.Empty<string>()), out bool groupsCut));
                    if (groupsCut) scopeInfo["groupsTruncated"] = true;
                }
                if (scope.Unit != null)
                {
                    var relations = new JArray();
                    scopeInfo["relations"] = relations;
                    foreach (var relation in scope.Unit.Relations)
                    {
                        if (!budget.Take()) break;
                        relations.Add(new JObject { ["relationType"] = relation.RelationType.ToString(), ["relatedObject"] = InspectionValue(relation.RelatedObject) });
                    }
                }
                foreach (var block in ScopeBlocks(scope, walk))
                {
                    if (!wants("blocks")) break;
                    if (!filter.Matches(block.Path, block.Item.Name)) continue;
                    if (!take()) { cut("blocks", "Blocks after " + blocks.Count + " are not listed."); break; }
                    var values = BatchedAttributeReads.Block(block.Item);
                    var row = BlockInfo(block, plc.Path, values);
                    row["scopePath"] = scope.Path;
                    row["technologyPath"] = technologyMembership.AddBlock(block.Item, block.Path);
                    row["identity"] = IdentityInfo(plc.Project, plc.Path, scope.Path, block.Path, "block", values.Name);
                    blocks.Add(row);
                }
                foreach (var table in TagTables(scope.Tags, scope.Path + "/tags", walk))
                {
                    if (!wants("tags") && !wants("constants")) break;
                    string tableSelection = filter.TagTableSelection(table.Path, table.Item.Name);
                    if (tableSelection == "excluded") continue;
                    IEnumerable<PlcTag> tableTags = table.Item.Tags;
                    IEnumerable<PlcUserConstant> userConstants = table.Item.UserConstants;
                    IEnumerable<PlcSystemConstant> systemConstants = table.Item.SystemConstants;
                    if (tableSelection == "members")
                    {
                        // Name reads only; each counts against the filter's own walk bound, not maxItems.
                        tableTags = wants("tags") ? table.Item.Tags.TakeWhile(_ => walk.Take()).Where(t => filter.MatchesName(t.Name)).ToList() : new List<PlcTag>();
                        userConstants = wants("constants") ? table.Item.UserConstants.TakeWhile(_ => walk.Take()).Where(c => filter.MatchesName(c.Name)).ToList() : new List<PlcUserConstant>();
                        systemConstants = wants("constants") ? table.Item.SystemConstants.TakeWhile(_ => walk.Take()).Where(c => filter.MatchesName(c.Name)).ToList() : new List<PlcSystemConstant>();
                        if (!tableTags.Any() && !userConstants.Any() && !systemConstants.Any()) continue;
                    }
                    if (!take()) { cut("tagTables", "Tag tables after " + tables.Count + " are not listed."); break; }
                    var row = new JObject { ["path"] = table.Path, ["name"] = table.Item.Name, ["scopePath"] = scope.Path,
                        ["tagCount"] = table.Item.Tags.Count, ["constantCount"] = table.Item.UserConstants.Count + table.Item.SystemConstants.Count,
                        ["tagsTruncated"] = false, ["constantsTruncated"] = false };
                    if (tableSelection == "members") row["namePrefixMatches"] = "members";
                    var tags = new JArray();
                    var constants = new JArray();
                    row["tags"] = tags;
                    row["constants"] = constants;
                    tables.Add(row);
                    foreach (var tag in tableTags)
                    {
                        if (!wants("tags")) break;
                        if (!budget.Take())
                        {
                            row["tagsTruncated"] = true;
                            cut("tagTables", "Tag table " + table.Item.Name + " lists " + tags.Count + " of " + table.Item.Tags.Count + " tags; later tables are not listed.");
                            break;
                        }
                        var values = BatchedAttributeReads.Tag(tag);
                        if (compact)
                        {
                            // The path is the table path + "/tags/" + the escaped name; external-access flags come with the full form.
                            var brief = new JObject { ["name"] = values.Name, ["dataType"] = values.DataTypeName, ["logicalAddress"] = values.LogicalAddress };
                            if (values.IsSafety) brief["isSafety"] = true;
                            tags.Add(brief);
                            continue;
                        }
                        tags.Add(new JObject { ["path"] = table.Path + "/tags/" + Segment(values.Name), ["name"] = values.Name,
                            ["dataType"] = values.DataTypeName, ["logicalAddress"] = values.LogicalAddress, ["isSafety"] = values.IsSafety,
                            ["externalAccessible"] = values.ExternalAccessible, ["externalVisible"] = values.ExternalVisible,
                            ["externalWritable"] = values.ExternalWritable });
                    }
                    foreach (var constant in userConstants)
                    {
                        if (!wants("constants")) break;
                        if (!budget.Take()) { row["constantsTruncated"] = true; cut("tagTables", "Constants of tag table " + table.Item.Name + " are incomplete; later tables are not listed."); break; }
                        constants.Add(new JObject { ["path"] = table.Path + "/constants/" + Segment(constant.Name),
                            ["name"] = constant.Name, ["dataType"] = constant.DataTypeName, ["value"] = InspectionValue(constant.Value), ["kind"] = "user" });
                    }
                    foreach (var constant in systemConstants)
                    {
                        if (!wants("constants")) break;
                        if (!budget.Take()) { row["constantsTruncated"] = true; cut("tagTables", "Constants of tag table " + table.Item.Name + " are incomplete; later tables are not listed."); break; }
                        constants.Add(new JObject { ["path"] = table.Path + "/systemConstants/" + Segment(constant.Name),
                            ["name"] = constant.Name, ["dataType"] = constant.DataTypeName, ["value"] = InspectionValue(constant.Value), ["kind"] = "system" });
                    }
                }
                foreach (var type in ScopeTypes(scope, walk).Where(t => wants("types") && filter.Matches(t.Path, t.Item.Name)))
                    if (!take()) cut("types", "PLC data types after " + types.Count + " are not listed.");
                    else types.Add(new JObject { ["path"] = type.Path, ["name"] = type.Item.Name, ["scopePath"] = scope.Path,
                        ["isConsistent"] = type.Item.IsConsistent, ["isKnowHowProtected"] = type.Item.IsKnowHowProtected });
            }
            var technology = new JArray();
            foreach (var entry in technologyEntries.Where(e => wants("technology") && filter.Matches(e.Path, e.Item.Name)))
                if (!take()) cut("technologyObjects", "Technology objects after " + technology.Count + " are not listed.");
                else technology.Add(TechnologyInfo(entry));
            result["project"] = ProjectInfo(plc.Project);
            result["plcPath"] = plc.Path;
            result["softwareScopes"] = units;
            result["blocks"] = blocks;
            result["tagTables"] = tables;
            result["types"] = types;
            result["technologyObjects"] = technology;
            result["technologyBlockMembership"] = technologyMembership.Coverage(budget.Truncated);
            result["groupCoverage"] = groupListing.Coverage;
            if (groupListing.Truncated)
            {
                result["groupTruncation"] = new JObject { ["listed"] = groupListing.Count, ["limit"] = Limit(args, 500),
                    ["detail"] = "Group paths after " + groupListing.Count + " are not listed; scopes with groupsTruncated are incomplete and later scopes list none.",
                    ["hint"] = "Raise maxItems or narrow the read with groupPath or scopePath. Blocks, tag tables, types and technology objects are not affected." };
                budget.Truncated = true;
            }
            result["warnings"] = warnings;
            if (sections != null) result["include"] = new JArray(sections.OrderBy(section => section, StringComparer.Ordinal));
            if (truncation != null) result["truncation"] = truncation;
            if (filter.Active)
            {
                result["filter"] = new JObject { ["groupPath"] = filter.GroupPath, ["namePrefix"] = filter.NamePrefix, ["walkLimit"] = MemberWalkLimit, ["walkTruncated"] = walk.Truncated,
                    ["note"] = "Blocks, tag tables, types, technology objects and group paths outside the filter are omitted; software scopes and unit relations are listed in full. " +
                        "namePrefix lists a tag table whole when its name matches; otherwise the table lists only its tags and constants whose names match (namePrefixMatches: members), with tagCount and constantCount still the table totals." };
                if (walk.Truncated) budget.Truncated = true;
            }
            result["completeness"] = InspectionCoverage(budget, warnings, "Program and generated system blocks, software/safety-unit contents, tag tables, constants, PLC types and technology-object identities.",
                "Block bodies and type members require native XML reads", "Technology parameters require technology_read", "No online values", "No transactional project snapshot");
            return result;
        }

        private JObject BlockInterface(JObject args)
        {
            var block = SelectBlock(args);
            if (block.Block.Item.IsKnowHowProtected) throw new BridgeException("ProtectedObject", "The selected block is know-how protected.");
            var file = NewInspectionArtifact(args, "interface");
            block.Block.Item.Export(file, ExportOptions.WithDefaults);
            var result = ExportedInspection(file, args);
            result["project"] = ProjectInfo(block.Project);
            result["block"] = BlockInfo(block.Block, block.PlcPath);
            return result;
        }

        private JObject TypeRead(JObject args)
        {
            if (args.Value<string>("format") != null) return FormatRead(args, "type", "typePath", "typeName");
            var plc = SelectInspectionPlc(args, "typePath");
            string path = args.Value<string>("typePath");
            string name = args.Value<string>("typeName");
            RequireInspectionSelector(path, name, "typePath", "typeName");
            var lookup = new ScanBudget(50000);
            var matches = SoftwareScopes(plc, lookup).SelectMany(scope => ScopeTypes(scope, lookup))
                .Where(entry => ObjectIdentity.Matches(entry.Path, entry.Item.Name, ObjectIdentity.ScopePath(plc.Path, entry.Path), path, name, args.Value<string>("scopePath"))).ToList();
            RequireOne(matches.Count, lookup, "PLC type");
            var selected = matches[0];
            if (selected.Item.IsKnowHowProtected) throw new BridgeException("ProtectedObject", "The selected PLC type is know-how protected.");
            var file = NewInspectionArtifact(args, "type");
            selected.Item.Export(file, ExportOptions.WithDefaults);
            var result = ExportedInspection(file, args);
            result["project"] = ProjectInfo(plc.Project);
            result["plcPath"] = plc.Path;
            result["type"] = new JObject { ["path"] = selected.Path, ["name"] = selected.Item.Name, ["isConsistent"] = selected.Item.IsConsistent };
            result["identity"] = IdentityInfo(plc.Project, plc.Path, ObjectIdentity.ScopePath(plc.Path, selected.Path), selected.Path, "type", selected.Item.Name);
            return result;
        }

        private JObject TagTableRead(JObject args)
        {
            var plc = SelectInspectionPlc(args, "tagTablePath");
            string path = args.Value<string>("tagTablePath");
            string name = args.Value<string>("tagTableName");
            RequireInspectionSelector(path, name, "tagTablePath", "tagTableName");
            var budget = new ScanBudget(50000);
            var matches = SoftwareScopes(plc, budget).SelectMany(scope => TagTables(scope.Tags, scope.Path + "/tags", budget))
                .Where(entry => ObjectIdentity.Matches(entry.Path, entry.Item.Name, ObjectIdentity.ScopePath(plc.Path, entry.Path), path, name, args.Value<string>("scopePath"))).ToList();
            RequireOne(matches.Count, budget, "tag table");
            var selected = matches[0];
            var file = NewInspectionArtifact(args, "tag-table");
            selected.Item.Export(file, ExportOptions.WithDefaults);
            var result = Envelope();
            result["project"] = ProjectInfo(plc.Project);
            result["plcPath"] = plc.Path;
            result["tagTable"] = new JObject { ["path"] = selected.Path, ["name"] = selected.Item.Name };
            result["identity"] = IdentityInfo(plc.Project, plc.Path, ObjectIdentity.ScopePath(plc.Path, selected.Path), selected.Path, "tagTable", selected.Item.Name);
            result["artifact"] = FileArtifact(file);
            if (file.Length <= 512 * 1024) result["xml"] = File.ReadAllText(file.FullName);
            result["completeness"] = new JObject { ["complete"] = true, ["scope"] = "Unchanged native tag-table XML export, including constants and language-specific comments.", ["xmlIncluded"] = file.Length <= 512 * 1024 };
            return result;
        }

        private JObject HardwareInspect(JObject args)
        {
            if (args.Value<bool?>("topology") == true) return HardwareTopologyReview(args);
            var project = SelectProject(args);
            string wanted = args.Value<string>("hardwarePath");
            var lookup = new ScanBudget(50000);
            var budget = new ScanBudget(Limit(args, 500));
            var warnings = new JArray();
            var items = new JArray();
            var hardware = DeviceItems(project, lookup).ToArray();
            bool compact = args.Value<bool?>("compact") == true;
            int omitted = 0;
            // A device path selects all items below that device; an item path selects that item (and same-named siblings).
            string selection = HardwarePathRules.SelectionMode(wanted, hardware.Select(entry => entry.Path));
            foreach (var entry in hardware)
            {
                if (!HardwarePathRules.Selected(selection, wanted, entry.Path)) continue;
                if (compact)
                {
                    // Identity, address ranges and channels only: the attribute, network and GSD reads are what exhaust maxItems on a large station.
                    try
                    {
                        var ranges = new JArray(entry.Item.Addresses.Where(a => a.StartAddress >= 0).Select(a => new JObject { ["io"] = a.IoType.ToString(), ["start"] = a.StartAddress,
                            ["bits"] = a.Length, ["bytes"] = TiaMcp.Analysis.OfflineEvidence.IoBitLengthToByteLength(a.Length) }));
                        var signals = new JArray(entry.Item.Channels.Select(c => new JObject { ["number"] = c.Number, ["io"] = c.IoType.ToString(), ["type"] = c.Type.ToString() }));
                        if (ranges.Count == 0 && signals.Count == 0 && string.IsNullOrEmpty(entry.Item.TypeIdentifier)) { omitted++; continue; }
                        if (!budget.Take()) break;
                        var brief = new JObject { ["path"] = entry.Path, ["name"] = entry.Item.Name, ["positionNumber"] = entry.Item.PositionNumber };
                        if (!string.IsNullOrEmpty(entry.Item.TypeIdentifier)) brief["typeIdentifier"] = entry.Item.TypeIdentifier;
                        if (ranges.Count > 0) brief["addresses"] = ranges;
                        if (signals.Count > 0) brief["channels"] = signals;
                        items.Add(brief);
                    }
                    catch (Exception exception) { warnings.Add(InspectionWarning(entry.Path, exception)); }
                    continue;
                }
                if (!budget.Take()) break;
                var row = new JObject { ["path"] = entry.Path, ["name"] = entry.Item.Name,
                    ["positionNumber"] = entry.Item.PositionNumber, ["classification"] = entry.Item.Classification.ToString(),
                    ["typeIdentifier"] = entry.Item.TypeIdentifier,
                    ["isBuiltIn"] = entry.Item.IsBuiltIn, ["isPlugged"] = entry.Item.IsPlugged,
                    ["networkObservation"] = "notRead" };
                items.Add(row);
                var addresses = new JArray();
                var channels = new JArray();
                row["addresses"] = addresses;
                row["channels"] = channels;
                try
                {
                    foreach (var address in entry.Item.Addresses)
                    {
                        if (!budget.Take()) break;
                        addresses.Add(new JObject { ["ioType"] = address.IoType.ToString(), ["startAddress"] = address.StartAddress,
                            ["length"] = address.Length, ["lengthUnit"] = "bits", ["byteSpan"] = TiaMcp.Analysis.OfflineEvidence.IoBitLengthToByteLength(address.Length),
                            ["attributes"] = InspectionAttributes(address, budget, warnings, entry.Path + "/address") });
                    }
                    foreach (var channel in entry.Item.Channels)
                    {
                        if (!budget.Take()) break;
                        channels.Add(new JObject { ["number"] = channel.Number, ["ioType"] = channel.IoType.ToString(), ["type"] = channel.Type.ToString(),
                            ["attributes"] = InspectChannelEngineeringAttributes(channel, budget, warnings, entry.Path + "/channel/" + channel.Number) });
                    }
                    var network = entry.Item.GetService<NetworkInterface>();
                    row["networkObservation"] = network == null ? "notExposed" : "observed";
                    if (network != null)
                        row["network"] = InspectConfiguredNetwork(project, entry, network, hardware, budget, warnings);
                    row["gsd"] = GsdInfo(entry.Item.GetService<GsdDeviceItem>());
                    if (entry.Item.Parent is Device device && device.IsGsd) row["gsdDevice"] = GsdInfo(device.GetService<GsdDevice>());
                    row["gsdExportAvailable"] = entry.Item.GetService<GsdExportProvider>() != null && IsIDeviceInterface(entry.Item);
                    row["attributes"] = InspectionAttributes(entry.Item, budget, warnings, entry.Path);
                }
                catch (Exception exception) { warnings.Add(InspectionWarning(entry.Path, exception)); }
                if (budget.Truncated) break;
            }
            if (lookup.Truncated) warnings.Add("Hardware lookup reached its 50000-item traversal bound.");
            if (items.Count == 0 && selection == "none" && !lookup.Truncated)
                throw new BridgeException("HardwareNotFound", HardwarePathRules.NotFoundMessage);
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            if (selection == "item" || selection == "device")
                result["selection"] = new JObject { ["hardwarePath"] = wanted, ["kind"] = selection,
                    ["matchedItems"] = hardware.Count(entry => HardwarePathRules.Selected(selection, wanted, entry.Path)) };
            result["items"] = items;
            if (compact) result["compact"] = new JObject { ["omittedRows"] = omitted,
                ["note"] = "Identity, I/O address ranges and channels only; attributes, network and GSD details need a read without compact. Items without a type identifier, I/O addresses and channels are counted, not listed." };
            result["warnings"] = warnings;
            result["completeness"] = InspectionCoverage(budget, warnings, "Configured hardware attributes, address ranges, channels, subnet memberships, I/O-controller/connector associations, port interconnections and GSD identities exposed by V21 Openness.",
                "Channel terminal/signal mappings only when exposed as native attributes; no guessed byte-per-channel allocation", "No electrical wiring or runtime diagnostics", "Attribute values limited to 4096 characters");
            return result;
        }

        private JObject TechnologyRead(JObject args)
        {
            var plc = SelectInspectionPlc(args, "technologyPath");
            string path = args.Value<string>("technologyPath");
            string name = args.Value<string>("technologyName");
            if (string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(name))
            {
                var listBudget = new ScanBudget(Limit(args, 500));
                var list = new JArray(TechnologyObjects(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", listBudget).Select(TechnologyInfo));
                var inventory = Envelope();
                inventory["project"] = ProjectInfo(plc.Project);
                inventory["plcPath"] = plc.Path;
                inventory["technologyObjects"] = list;
                inventory["parametersCoverage"] = "Select technologyPath or technologyName to read parameters and native hardware connections. Inventory includes PLC groups and OutputCamMeasuringInputContainer.OutputCams/MeasuringInputs; other service compositions and associations are not expanded.";
                inventory["completeness"] = InspectionCoverage(listBudget, new JArray(), "Native technology-object identities and type/version metadata.",
                    "Parameters and connections require an explicit technology-object selector", "Other service compositions and associations are not expanded", "No live axis state or motion commands");
                return inventory;
            }
            var lookup = new ScanBudget(50000);
            var matches = TechnologyObjects(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", lookup)
                .Where(entry => InspectionMatches(entry.Path, entry.Item.Name, path, name)).Take(2).ToList();
            RequireOne(matches.Count, lookup, "technology object");
            var selected = matches[0];
            var budget = new ScanBudget(Limit(args, 500));
            var warnings = new JArray();
            string prefix = args.Value<string>("parameterPrefix");
            JArray connections, parameters;
            JObject connectionCoverage;
            bool scanTruncated;
            int parameterScanVisited;
            // A prefix asks for parameters, so they take the item budget first; otherwise the connection rows of an axis could
            // use up a small maxItems and the requested parameters would come back empty (truncated, but easy to misread).
            if (!string.IsNullOrEmpty(prefix))
            {
                parameters = CaptureTechnologyParameters(selected.Item.Parameters, prefix, budget.Take, InspectionValue, out scanTruncated, out parameterScanVisited);
                connections = TechnologyConnections(selected.Item, budget, warnings, selected.Path, out connectionCoverage, new TechnologyReferenceReader(plc.Project, plc.Path));
            }
            else
            {
                connections = TechnologyConnections(selected.Item, budget, warnings, selected.Path, out connectionCoverage, new TechnologyReferenceReader(plc.Project, plc.Path));
                parameters = CaptureTechnologyParameters(selected.Item.Parameters, prefix, budget.Take, InspectionValue, out scanTruncated, out parameterScanVisited);
            }
            if (scanTruncated) budget.Truncated = true;
            foreach (var warning in TechnologyParameterWarnings(parameters)) warnings.Add(warning.DeepClone());
            var result = Envelope();
            result["project"] = ProjectInfo(plc.Project);
            result["plcPath"] = plc.Path;
            result["technologyObject"] = TechnologyInfo(selected);
            result["hardwareConnections"] = connections;
            result["hardwareConnectionCoverage"] = connectionCoverage;
            result["parameters"] = parameters;
            result["parameterPrefix"] = prefix;
            result["parameterScanVisited"] = parameterScanVisited;
            result["parametersComplete"] = !budget.Truncated && TechnologyParametersComplete(parameters);
            result["sensitiveAttributesExcluded"] = true;
            result["warnings"] = warnings;
            if (args.Value<bool?>("exportXml") == true)
            {
                var file = NewInspectionArtifact(args, "technology");
                selected.Item.Export(file, ExportOptions.WithDefaults);
                result["artifact"] = FileArtifact(file);
            }
            result["completeness"] = InspectionCoverage(budget, warnings, "Native configured technology-object parameter names and values, optionally filtered by exact prefix.",
                "No live axis state or motion commands", "Connection values are native parameter/attribute evidence, not inferred topology", "Other service compositions and associations are not expanded", "Values limited to 4096 characters; excluded, failed and display-only parameter values are incomplete", "Parameter traversal is limited to 50000 entries including prefix exclusions");
            return result;
        }

        private JObject SafetyInspect(JObject args, bool validation = false)
        {
            var plc = SelectPlc(args);
            var administration = SafetyAdministrationFor(plc.Software, out var cpu);
            if (administration == null) throw new BridgeException("UnsupportedCapability", "SafetyAdministration is not available for this PLC/software configuration.");
            var budget = new ScanBudget(Limit(args, 500));
            var warnings = new JArray();
            var result = Envelope();
            result["project"] = ProjectInfo(plc.Project);
            result["plcPath"] = plc.Path;
            result["isLoggedOn"] = administration.IsLoggedOnToSafetyOfflineProgram;
            result["isPasswordSet"] = administration.IsSafetyOfflineProgramPasswordSet;
            var groups = new JArray();
            var signatures = new JArray();
            result["runtimeGroups"] = groups;
            result["programSignatures"] = signatures;
            foreach (var group in administration.RuntimeGroups)
            {
                if (!budget.Take()) break;
                groups.Add(new JObject { ["name"] = group.Name, ["mainSafetyBlockName"] = group.MainSafetyBlockName,
                    ["mainSafetyBlockInstanceDbName"] = group.MainSafetyBlockIDbName, ["fObName"] = group.FOBName,
                    ["fObEventClass"] = group.FOBEventClass.ToString(), ["infoDbName"] = group.InfoDbName,
                    ["preProcessingName"] = group.PreProcessingName, ["postProcessingName"] = group.PostProcessingName,
                    ["maximumCycleTime"] = InspectionValue(group.MaximumCycleTime), ["warnCycleTime"] = InspectionValue(group.WarnCycleTime) });
            }
            foreach (var signature in administration.ProgramSignatures.Signatures)
            {
                if (!budget.Take()) break;
                signatures.Add(new JObject { ["type"] = signature.Type.ToString(), ["value"] = InspectionValue(signature.Value) });
            }
            result["settings"] = InspectionAttributes(administration.Settings, budget, warnings, plc.Path + "/safety/settings");
            // Reserved F-block number ranges always; standard blocks inside them and the F-blocks with includeBlocks/fBlockUsage.
            InspectSafetyBlocks(plc, administration, args, warnings, result);
            // The F-I/O check of the safety program's operands against the hardware (SafetyIoRules), from the exported user F-blocks.
            if (args.Value<bool?>("fioTagCheck") == true) InspectSafetyIo(plc, administration, args, warnings, result);
            if (!string.IsNullOrWhiteSpace(args.Value<string>("blockName")) || !string.IsNullOrWhiteSpace(args.Value<string>("blockPath")))
            {
                var block = SelectBlock(args);
                var provider = block.Block.Item.GetService<SafetySignatureProvider>();
                var blockSignatures = new JArray();
                if (provider != null)
                    foreach (var signature in provider.Signatures)
                    {
                        if (!budget.Take()) break;
                        blockSignatures.Add(new JObject { ["type"] = signature.Type.ToString(), ["value"] = InspectionValue(signature.Value) });
                    }
                result["block"] = BlockInfo(block.Block, block.PlcPath);
                result["blockSignatures"] = blockSignatures;
                result["blockSignatureServiceAvailable"] = provider != null;
            }
            if (validation) InspectSafetyValidation(plc, cpu, args, budget, warnings, result);
            result["warnings"] = warnings;
            result["completeness"] = validation
                ? InspectionCoverage(budget, warnings, "Offline native safety runtime-group configuration, settings, program/block signatures, Failsafe_* parameters of the PLC and its F-I/O, and Safety Validation Assistant activation tests.",
                    "Reading signatures, F-parameters or test validity does not validate or approve a safety program", "Activation tests are project-level; evaluation-device correlation is by name only",
                    "No safety login, compile, download, activation-test execution, result reset, acceptance or runtime operation performed")
                : InspectionCoverage(budget, warnings, "Offline native safety runtime-group configuration, settings, reserved F-block number ranges and program/block signatures; with includeBlocks the standard blocks in those ranges and the F-blocks with runtime-group roles; with fBlockUsage whether each F-block is reached from a runtime group's main safety block through native cross-references.",
                    "Reading signatures does not validate or approve a safety program", "F-block usage rests on cross-references of the last compile; the generated F-runtime-group OB names none (G-009)",
                    "No safety login, compile, download, acceptance or runtime operation performed");
            return result;
        }

        private static SafetyAdministration SafetyAdministrationFor(PlcSoftware software) => SafetyAdministrationFor(software, out _);

        private static SafetyAdministration SafetyAdministrationFor(PlcSoftware software, out DeviceItem cpu)
        {
            // V21 exposes this service on the PLC DeviceItem, not PlcSoftware.
            // Follow native ownership rather than selecting another CPU by name.
            IEngineeringInstance owner = software;
            for (int depth = 0; owner != null && depth < 64; depth++, owner = owner.Parent)
            {
                if (!(owner is DeviceItem device)) continue;
                var administration = device.GetService<SafetyAdministration>();
                if (administration != null) { cpu = device; return administration; }
            }
            cpu = null;
            return null;
        }

        private static List<SoftwareScope> SoftwareScopes(PlcSelection plc, ScanBudget budget, JArray warnings = null)
        {
            // Inside a batch change the scopes are listed once (OpennessSession.BatchLookups.cs); the budget is charged as below.
            if (warnings == null && CachedSoftwareScopes(plc) is List<SoftwareScope> cached)
            {
                var listed = new List<SoftwareScope>();
                foreach (var scope in cached)
                {
                    if (scope.Unit != null && !budget.Take()) break;
                    listed.Add(scope);
                }
                return listed;
            }
            return NativeSoftwareScopes(plc, budget, warnings);
        }

        private static List<SoftwareScope> NativeSoftwareScopes(PlcSelection plc, ScanBudget budget, JArray warnings)
        {
            var scopes = new List<SoftwareScope> { new SoftwareScope { Name = plc.Software.Name, Kind = "plc", Path = plc.Path,
                Blocks = plc.Software.BlockGroup, Tags = plc.Software.TagTableGroup, Types = plc.Software.TypeGroup } };
            try
            {
                var provider = plc.Software.GetService<PlcUnitProvider>();
                if (provider == null) return scopes;
                foreach (var unit in provider.UnitGroup.Units)
                {
                    if (!budget.Take()) break;
                    scopes.Add(CreateUnitScope(unit, plc.Path + "/units/" + Segment(unit.Name), "softwareUnit"));
                }
                foreach (var unit in provider.UnitGroup.SafetyUnits)
                {
                    if (!budget.Take()) break;
                    scopes.Add(CreateUnitScope(unit, plc.Path + "/safetyUnits/" + Segment(unit.Name), "safetyUnit"));
                }
            }
            catch (Exception exception)
            {
                if (warnings == null) throw new BridgeException("TraversalIncomplete", "Software-unit traversal failed: " + exception.Message);
                warnings.Add(InspectionWarning(plc.Path + "/units", exception));
            }
            return scopes;
        }

        private static SoftwareScope CreateUnitScope(PlcUnitBase unit, string path, string kind) => new SoftwareScope
        { Name = unit.Name, Kind = kind, Path = path, Unit = unit, Blocks = unit.BlockGroup, Tags = unit.TagTableGroup, Types = unit.TypeGroup };

        private static IEnumerable<BlockEntry> AllBlocks(PlcSelection plc, ScanBudget budget)
        {
            foreach (var scope in SoftwareScopes(plc, budget))
                foreach (var block in ScopeBlocks(scope, budget)) yield return block;
        }

        private static JObject TechnologyInfo(TechnologyEntry entry) => new JObject { ["path"] = entry.Path,
            ["ownerPath"] = entry.OwnerPath, ["composition"] = entry.Composition,
            ["name"] = entry.Item.Name, ["systemLibraryType"] = entry.Item.OfSystemLibElement,
            ["systemLibraryVersion"] = InspectionValue(entry.Item.OfSystemLibVersion) };

        private static JObject InspectionWarning(string path, Exception exception) => new JObject { ["path"] = path, ["exceptionType"] = exception.GetType().Name, ["message"] = exception.Message };
        private static JObject InspectionCoverage(ScanBudget budget, JArray warnings, string scope, params string[] gaps) => new JObject
        { ["complete"] = false, ["scopeComplete"] = !budget.Truncated && warnings.Count == 0, ["truncated"] = budget.Truncated,
            ["visitedItems"] = budget.Used, ["scope"] = scope, ["gaps"] = new JArray(gaps) };

        private PlcSelection SelectInspectionPlc(JObject args, string pathKey)
        {
            var effective = (JObject)args.DeepClone();
            string path = args.Value<string>(pathKey) ?? args.Value<string>("scopePath");
            if (string.IsNullOrWhiteSpace(args.Value<string>("plcPath")) && !string.IsNullOrWhiteSpace(path))
            {
                effective["plcPath"] = ObjectIdentity.PlcPath(path);
            }
            return SelectPlc(effective);
        }

        private static bool InspectionMatches(string path, string name, string wantedPath, string wantedName) =>
            (string.IsNullOrWhiteSpace(wantedPath) || string.Equals(path, wantedPath, StringComparison.Ordinal)) &&
            (string.IsNullOrWhiteSpace(wantedName) || string.Equals(name, wantedName, StringComparison.Ordinal));
        private static void RequireInspectionSelector(string path, string name, string pathKey, string nameKey)
        { if (string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(name)) throw new BridgeException("InvalidRequest", "Specify " + pathKey + " or " + nameKey + "."); }
        private static void RequireOne(int count, ScanBudget budget, string kind)
        {
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Lookup reached its traversal bound; target uniqueness is not established.");
            if (count == 0) throw new BridgeException("ObjectNotFound", "No matching " + kind + " was found.");
            if (count != 1) throw new BridgeException("AmbiguousTarget", "More than one " + kind + " matches; specify its exact path.");
        }

        private static FileInfo NewInspectionArtifact(JObject args, string prefix) => new FileInfo(Path.Combine(ArtifactDirectory(args), prefix + "-" + Guid.NewGuid().ToString("N") + ".xml"));

        private JObject ExportedInspection(FileInfo file, JObject args)
        {
            var result = Envelope();
            result["artifact"] = FileArtifact(file);
            // memberPath (block_interface): the whole export is parsed, and maxItems bounds the rows on that path instead.
            string[] memberPath = args.Value<string>("memberPath") == null ? null : InterfaceMemberPath.Parse(args.Value<string>("memberPath"));
            int limit = Limit(args, 500);
            var budget = new ScanBudget(memberPath == null ? limit : 200000);
            var warnings = new JArray();
            try
            {
                using (var reader = XmlReader.Create(file.FullName, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 }))
                {
                    var xml = XDocument.Load(reader, LoadOptions.SetLineInfo);
                    result["schema"] = new JObject { ["root"] = xml.Root?.Name.ToString(),
                        ["engineeringVersion"] = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "Engineering")?.Attribute("version")?.Value,
                        ["namespaces"] = new JArray(xml.Descendants().Select(e => e.Name.NamespaceName).Where(v => v.Length != 0).Distinct()) };
                    var normalized = OfflineEvidence.NormalizeInterface(xml, budget.Take, () => budget.Truncated = true);
                    result["sections"] = new JArray(normalized.Sections.Select(section => new JObject { ["name"] = section.Name,
                        ["ownerName"] = section.OwnerName, ["ownerKind"] = section.OwnerKind,
                        ["members"] = InspectionMembers(section.Members), ["xmlLine"] = section.XmlLine }));
                    result["declarations"] = new JArray(normalized.Declarations.Select(declaration => new JObject {
                        ["name"] = declaration.Name, ["kind"] = declaration.Kind, ["namespace"] = declaration.Namespace,
                        ["instanceOfName"] = declaration.InstanceOfName, ["instanceOfNumber"] = declaration.InstanceOfNumber,
                        ["instanceTargetResolved"] = false, ["xmlLine"] = declaration.XmlLine }));
                    result["objectKinds"] = new JArray(xml.Root.Elements().Where(e => e.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal)).Select(e => e.Name.LocalName));
                }
            }
            catch (Exception exception) { warnings.Add(InspectionWarning(file.FullName, exception)); }
            if (memberPath != null && result["sections"] is JArray parsed)
            {
                if (budget.Truncated) throw new BridgeException("TraversalLimit", "The interface has more than 200000 members; memberPath cannot be applied to a truncated parse.");
                var sections = new JArray();
                foreach (var section in parsed.OfType<JObject>())
                {
                    var members = InterfaceMemberPath.Filter((JArray)section["members"], memberPath);
                    if (members.Count == 0) continue;
                    section["members"] = members;
                    sections.Add(section);
                }
                int rows = sections.Sum(section => InterfaceMemberPath.Count((JArray)section["members"]));
                if (rows > limit) throw new BridgeException("ResponseTooLarge", "memberPath selects " + rows + " members, more than maxItems (" + limit + "). Name a deeper member or raise maxItems (at most 2000).");
                result["sections"] = sections;
                result["declarations"] = new JArray(((JArray)result["declarations"]).Where(d => string.Equals(d.Value<string>("name"), memberPath[0], StringComparison.OrdinalIgnoreCase)));
                result["memberFilter"] = new JObject { ["memberPath"] = args.Value<string>("memberPath"), ["matched"] = sections.Count > 0, ["members"] = rows };
            }
            result["warnings"] = warnings;
            result["completeness"] = InspectionCoverage(budget, warnings, "Interface/DB/type members parsed from native XML; original export retained unchanged with SHA-256.",
                "Sparse array element values are declared overrides, not a complete initialized array; expressions are never evaluated",
                "Named types and instance declarations retain their native spelling; exact type identity requires native relations",
                "No absolute offset inference, transactional snapshot or byte-layout guarantee; unknown XML remains in original artifact");
            return result;
        }

        private static JArray InspectionMembers(IEnumerable<OfflineEvidence.InterfaceMember> members)
        {
            var rows = new JArray();
            foreach (var member in members)
            {
                var row = new JObject { ["name"] = member.Name, ["dataType"] = member.DataType, ["section"] = member.Section,
                    ["pathComponents"] = new JArray(member.Path), ["declarationKind"] = member.DeclarationKind,
                    ["declaredType"] = member.DeclaredType, ["startValue"] = InspectionValue(member.StartValue), ["defaultValue"] = InspectionValue(member.DefaultValue),
                    ["xmlAttributes"] = JObject.FromObject(member.XmlAttributes), ["xmlLine"] = member.XmlLine,
                    ["sections"] = new JArray(member.Sections), ["members"] = InspectionMembers(member.Members) };
                foreach (var field in member.FieldXml)
                    row[field.Key.Substring(0, 1).ToLowerInvariant() + field.Key.Substring(1) + "Xml"] = InspectionValue(field.Value);
                if (member.Array != null) row["array"] = InspectionArray(member.Array);
                row["elementValues"] = new JArray(member.ElementValues.Select(value => new JObject {
                    ["nativePath"] = value.NativePath, ["indices"] = value.Indices == null ? null : new JArray(value.Indices),
                    ["pathResolved"] = value.UnresolvedReason == null, ["unresolvedReason"] = value.UnresolvedReason,
                    ["startValue"] = InspectionValue(value.StartValue), ["defaultValue"] = InspectionValue(value.DefaultValue),
                    ["xml"] = InspectionValue(value.Xml), ["xmlLine"] = value.XmlLine }));
                rows.Add(row);
            }
            return rows;
        }

        private static JObject InspectionArray(OfflineEvidence.ArrayDeclaration array) => new JObject {
            ["elementType"] = array.ElementType, ["boundsResolved"] = array.BoundsResolved,
            ["elementArray"] = array.ElementArray == null ? null : InspectionArray(array.ElementArray),
            ["valuesAreSparse"] = true, ["dimensions"] = new JArray(array.Dimensions.Select(dimension => new JObject {
                ["declaration"] = dimension.Declaration, ["lower"] = dimension.Lower, ["upper"] = dimension.Upper })) };

    }
}
