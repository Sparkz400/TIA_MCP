using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW.Blocks;
using TiaMcp.Model;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    // Editing the safety program for a person who reviews and accepts it in TIA (docs/guides/engineering-workflows.md#editing-the-safety-program):
    // F-block edits through the ordinary block kinds with safetyAcknowledged=true (SafetyEditRules), the safety program login through a
    // credential reference, the delete of an unused F-block, the review record, and the F-block listing of safety_inspect. Nothing here
    // accepts, validates or signs a safety program, writes a safety setting, or sets, changes or revokes a safety password.
    internal sealed partial class OpennessSession
    {
        // safety_import_xml, or an ordinary block kind whose target is an F-block (preview.safetyEdit, bound by the preview hash).
        private static bool IsSafetyBlockChange(EngineeringChange change) => change.Kind == "safety_import_xml" || change.Preview?["safetyEdit"] != null;

        // Every change whose preview shows safety signatures (safetyBefore: the F-block changes, safety_fparameter_set, safety_drive_tags and
        // a safety tag rename) carries the acceptance statement in its preview, warnings and result.
        private static void MarkSafetyAcceptance(JObject preview)
        {
            if (preview?["safetyBefore"] == null) return;
            preview["safetyAcceptance"] = new JObject { ["acceptanceRequired"] = true, ["statement"] = SafetyEditRules.AcceptanceStatement };
            if (preview["warnings"] is JArray warnings && !warnings.Any(warning => warning.Type == JTokenType.String && (string)warning == SafetyEditRules.AcceptanceStatement))
                warnings.Add(SafetyEditRules.AcceptanceStatement);
        }

        // Prepare of every F-block change: the login route, the signatures before and the review statement in the preview.
        private void PrepareSafetyEdit(EngineeringChange change, PlcSelection plc, JObject preview, string action)
        {
            RequireChangeBool(change.Payload, "safetyAcknowledged");
            PrepareSafetyLogin(change, plc, preview);
            preview["safetyBefore"] = ReadSafety(plc.Software);
            preview["safetyEdit"] = new JObject { ["blocks"] = new JArray(change.BlockNames), ["action"] = action, ["compileRequired"] = true,
                ["compileScope"] = "every device of the project, which compiles the safety program with the PLC software",
                ["acceptanceRequired"] = true, ["acceptance"] = SafetyEditRules.AcceptanceStatement };
            ((JArray)preview["warnings"]).Add(SafetyEditRules.AcceptanceStatement);
        }

        // A password-protected safety program needs a login for the write. A person already logged on in TIA needs nothing; otherwise the
        // payload names a safetyCredential reference, which the Host routes to this one apply (no password is ever accepted or shown).
        private void PrepareSafetyLogin(EngineeringChange change, PlcSelection plc, JObject preview)
        {
            var payload = change.Payload;
            var administration = SafetyAdministrationFor(plc.Software) ?? throw new BridgeException("UnsupportedCapability", "No SafetyAdministration service is available on the selected PLC CPU.");
            var binding = RoutedCredentials.SafetyProgramBinding(plc.Path);
            bool passwordSet = administration.IsSafetyOfflineProgramPasswordSet, loggedOn = administration.IsLoggedOnToSafetyOfflineProgram;
            if (payload[SafetyEditRules.CredentialSlot] != null)
            {
                RoutedCredentials.RequireVaultName(payload);
                RoutedCredentials.RequireReference(payload, SafetyEditRules.CredentialSlot);
                preview["credentials"] = RoutedCredentials.Slots(payload, binding, SafetyEditRules.CredentialSlot);
                ((JArray)preview["warnings"]).Add("Only the safety program credential reference and its public binding are recorded. At apply the Host seals the password to that one apply; the worker logs on to the safety offline program for the write and compile and logs off again. No password is previewed, journaled or returned.");
            }
            else if (payload["vaultName"] != null) throw new BridgeException("CredentialInputInvalid", "vaultName applies only together with safetyCredential.");
            else if (passwordSet && !loggedOn)
                throw new BridgeException("SafetyLoginRequired", "The safety program of " + plc.Path + " is password protected and TIA is not logged on to it. Either log on in TIA yourself " +
                    "(Safety Administration) and prepare again, or store the safety program password with the local credential CLI under expectedBinding and pass the printed reference as " +
                    "safetyCredential. Never type the password into the chat. Nothing was prepared.",
                    new JObject { ["expectedBinding"] = binding, ["safetyLoginRoute"] = new JObject { ["tool"] = "change_prepare", ["payloadField"] = SafetyEditRules.CredentialSlot, ["plcPath"] = plc.Path } });
            preview["safetyLogin"] = new JObject { ["passwordSet"] = passwordSet, ["loggedOnAtPrepare"] = loggedOn,
                ["route"] = !passwordSet ? "noPassword" : loggedOn && payload[SafetyEditRules.CredentialSlot] == null ? "loggedOnInTia" : "credentialReference" };
        }

        // At apply, before the checkpoint: a protected safety program that is not logged on is logged on once with the routed reference.
        // Returns true only when this apply logged on, so only then does it log off (SafetyLogoff).
        private bool SafetyLogin(EngineeringChange change)
        {
            // The F-block changes and every other safety change whose prepare recorded a login route (PrepareSafetyLogin).
            if (!IsSafetyBlockChange(change) && change.Preview?["safetyLogin"] == null) return false;
            var plc = SelectPlc(change.Selector);
            var administration = SafetyAdministrationFor(plc.Software) ?? throw new BridgeException("UnsupportedCapability", "No SafetyAdministration service is available on the selected PLC CPU.");
            if (!administration.IsSafetyOfflineProgramPasswordSet || administration.IsLoggedOnToSafetyOfflineProgram) return false;
            if (!((change.Preview["credentials"] as JArray)?.Any(row => row.Value<string>("slot") == SafetyEditRules.CredentialSlot) ?? false))
                throw new BridgeException("SafetyLoginRequired", "TIA is no longer logged on to the password-protected safety program, and this change names no safetyCredential. Log on in TIA, or prepare again with safetyCredential. Nothing was saved or changed.",
                    new JObject { ["expectedBinding"] = RoutedCredentials.SafetyProgramBinding(plc.Path) });
            using (var password = OpenRoutedCredential(change, SafetyEditRules.CredentialSlot))
            {
                try { administration.LoginToSafetyOfflineProgram(password); }
                catch (EngineeringException error)
                {
                    // One attempt only: a wrong stored password is not retried.
                    throw new BridgeException("SafetyLoginFailed", "TIA refused the safety program login: " + error.Message + " Check the stored password (it is never retried). Nothing was saved or changed.");
                }
            }
            if (!administration.IsLoggedOnToSafetyOfflineProgram)
                throw new BridgeException("SafetyLoginFailed", "TIA did not report a safety program login after LoginToSafetyOfflineProgram. Nothing was saved or changed.");
            change.Stages.Add("safety_program_logged_on");
            return true;
        }

        // Logs off a login this apply made, before the safety state and the outcome fingerprint are read (both include the login state).
        private void SafetyLogoff(EngineeringChange change, ref bool loggedOn)
        {
            if (!loggedOn) return;
            loggedOn = false;
            try
            {
                SafetyAdministrationFor(SelectPlc(change.Selector).Software)?.LogoffFromSafetyOfflineProgram();
                change.Stages.Add("safety_program_logged_off");
            }
            catch (Exception error) when (error is EngineeringException || error is BridgeException)
            {
                change.Readbacks.Add(new JObject { ["role"] = "safety-logoff-failure", ["chain"] = NativeFailureText.Chain(error),
                    ["note"] = "TIA may still be logged on to the safety program; log off in TIA (Safety Administration)." });
            }
        }

        // The review record of an applied F-block change (safety-change-review.v1): never fails the change, which TIA already compiled and saved.
        private void WriteSafetyReview(EngineeringChange change)
        {
            try { WriteSafetyReviewRecord(change); }
            catch (Exception error) when (error is EngineeringException || error is IOException || error is UnauthorizedAccessException || error is BridgeException || error is InvalidOperationException)
            {
                change.Readbacks.Add(new JObject { ["role"] = "safety-review-failure", ["chain"] = NativeFailureText.Chain(error),
                    ["acceptanceRequired"] = true, ["acceptance"] = SafetyEditRules.AcceptanceStatement,
                    ["note"] = "The review record could not be written; compare preview.safetyBefore with safetyAfter and review the changed F-blocks in TIA yourself." });
            }
        }

        private void WriteSafetyReviewRecord(EngineeringChange change)
        {
            var plc = SelectPlc(change.Selector);
            var blocks = new JArray();
            for (int index = 0; index < change.BlockNames.Length; index++)
            {
                string name = change.BlockNames[index];
                var backup = change.Backups.OfType<JObject>().FirstOrDefault(row => string.Equals(row.Value<string>("blockName"), name, StringComparison.OrdinalIgnoreCase) && row["role"] == null);
                var row = new JObject { ["name"] = name };
                try
                {
                    System.Xml.Linq.XDocument before = null, after = null;
                    if (backup?["artifact"]?["path"] is JToken beforePath && File.Exists(beforePath.Value<string>())) { before = EngineeringSources.ReadXml(File.ReadAllText(beforePath.Value<string>())); row["beforeArtifact"] = backup["artifact"].DeepClone(); }
                    var entry = FindBlockByName(plc, name, false, change);
                    if (entry != null)
                    {
                        string readback = Path.Combine(change.Directory, "safety-review-after-" + index.ToString("000", CultureInfo.InvariantCulture) + ".xml");
                        entry.Item.Export(new FileInfo(readback), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                        after = EngineeringSources.ReadXml(File.ReadAllText(readback));
                        row["afterArtifact"] = ChangeArtifact(readback);
                        row["path"] = entry.Path;
                        row["programmingLanguage"] = entry.Item.ProgrammingLanguage.ToString();
                    }
                    row["action"] = entry == null ? "deleted" : before == null ? "created" : "changed";
                    foreach (var field in SafetyReviewRules.BlockChanges(before, after).Properties()) row[field.Name] = field.Value;
                }
                catch (Exception error) when (error is EngineeringException || error is IOException || error is System.Xml.XmlException || error is BridgeException || error is InvalidOperationException)
                { row["reviewUnavailable"] = error.Message; }
                blocks.Add(row);
            }
            // A regenerated global F-I/O status block is a block of the review; its previous version stays in the checkpoint archive.
            foreach (var generated in change.Readbacks.OfType<JObject>().Where(row => row.Value<string>("role") == "fio-status-block"))
                blocks.Add(new JObject { ["name"] = generated["name"], ["action"] = generated.Value<bool?>("existedBefore") == true ? "regenerated" : "created",
                    ["programmingLanguage"] = generated["programmingLanguage"], ["afterArtifact"] = generated["afterArtifact"]?.DeepClone(),
                    ["beforeInCheckpointArchive"] = generated.Value<bool?>("existedBefore") == true });
            var review = SafetyReviewRules.Review(change.Id, change.Kind, plc.Path, blocks, change.Preview["safetyBefore"] as JObject, change.SafetyAfter,
                DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            var details = SafetyChangeDetails(change);
            if (details.Count > 0) review["details"] = details;
            string json = Path.Combine(change.Directory, "safety-review.json"), text = Path.Combine(change.Directory, "safety-review.txt");
            File.WriteAllText(json, review.ToString(Newtonsoft.Json.Formatting.Indented), new UTF8Encoding(false));
            File.WriteAllText(text, SafetyReviewRules.Text(review), new UTF8Encoding(false));
            change.Readbacks.Add(new JObject { ["role"] = "safety-review", ["artifact"] = ChangeArtifact(json), ["textArtifact"] = ChangeArtifact(text),
                ["signatures"] = review["signatures"].DeepClone(), ["signaturesChanged"] = review["signaturesChanged"].DeepClone(),
                ["blocks"] = new JArray(blocks.OfType<JObject>().Select(block => new JObject { ["name"] = block["name"], ["action"] = block["action"],
                    ["networkChanges"] = (block["networkChanges"] as JArray)?.Count, ["interfaceChanged"] = block["interfaceChanged"], ["reviewUnavailable"] = block["reviewUnavailable"] })),
                ["details"] = details.Count > 0 ? details.DeepClone() : null,
                ["acceptanceRequired"] = true, ["acceptance"] = SafetyEditRules.AcceptanceStatement });
            change.Stages.Add("safety_review_written");
        }

        // The safetyReview field of a change view: the review readback without its block texts.
        private static JObject SafetyReviewView(EngineeringChange change) =>
            change.Readbacks.OfType<JObject>().LastOrDefault(row => row.Value<string>("role") == "safety-review" || row.Value<string>("role") == "safety-review-failure")?.DeepClone() as JObject;

        // Delete of one user F-block: no runtime group names it, it is not generated or protected, its own cross-references name no other
        // block, and the export scan of every other exportable block finds no mention of it. Prepare and apply both run it.
        private JObject CheckSafetyBlockDelete(EngineeringChange change, PlcSelection plc, BlockEntry target)
        {
            var administration = SafetyAdministrationFor(plc.Software) ?? throw new BridgeException("UnsupportedCapability", "No SafetyAdministration service is available on the selected PLC CPU.");
            var groups = administration.RuntimeGroups.Select(group => new JObject { ["name"] = group.Name, ["mainSafetyBlockName"] = group.MainSafetyBlockName,
                ["mainSafetyBlockInstanceDbName"] = group.MainSafetyBlockIDbName, ["fObName"] = group.FOBName, ["infoDbName"] = group.InfoDbName,
                ["preProcessingName"] = group.PreProcessingName, ["postProcessingName"] = group.PostProcessingName }).ToArray();
            var roles = groups.SelectMany(group => SafetyEditRules.RuntimeGroupBlocks(group).Where(block => string.Equals(block.Name, target.Item.Name, StringComparison.OrdinalIgnoreCase))
                .Select(block => group.Value<string>("name") + "." + block.Role)).ToArray();
            var usage = SafetyBlockReferences(plc, target);
            string refusal = SafetyEditRules.DeleteRefusal(target.Item.Name, target.Item.ProgrammingLanguage.ToString(), target.Item.IsKnowHowProtected,
                target.NativeSystemGroup || ObjectIdentity.IsGeneratedPath(target.Path), roles, usage.Value<string>("usage"));
            if (refusal != null)
                throw new BridgeException(usage.Value<string>("usage") == SafetyEditRules.UsageReferencedOnly || usage.Value<string>("usage") == SafetyEditRules.UsageCalled ? "DependencyExists" : "SafetyBoundary",
                    refusal + " Nothing was deleted.", new JObject { ["usage"] = usage, ["runtimeGroupRoles"] = new JArray(roles) });
            // The generated F-runtime-group OB and the system block groups refuse export (G-009); they are named, not silently passed.
            var generated = new HashSet<string>(StringComparer.Ordinal);
            var budget = new ScanBudget(50000);
            var fObNames = new HashSet<string>(groups.Select(group => group.Value<string>("fObName")).Where(name => !string.IsNullOrEmpty(name)), StringComparer.OrdinalIgnoreCase);
            foreach (var block in AllBlocks(plc, budget))
                if (block.NativeSystemGroup || ObjectIdentity.IsGeneratedPath(block.Path) || fObNames.Contains(block.Item.Name)) generated.Add(block.Path);
            if (budget.Truncated) throw new BridgeException("DependencyCoverageIncomplete", "The block walk for the F-block delete is truncated. Nothing was deleted.");
            var dependencies = CheckDeleteDependencies(change, plc, target.Item, target.Item.Name, generated);
            dependencies["crossReferences"] = usage;
            dependencies["runtimeGroups"] = new JArray(groups);
            return dependencies;
        }

        // The native references between one F-block and other blocks, from the block's own cross-references (both directions).
        private JObject SafetyBlockReferences(PlcSelection plc, BlockEntry target)
        {
            var analysis = NewBlockAnalysis(plc);
            var result = new JObject { ["blockPath"] = target.Path };
            try
            {
                var service = target.Item.GetService<CrossReferenceService>();
                if (service == null) { result["usage"] = SafetyEditRules.UsageUnknown; result["reason"] = "The block has no CrossReferenceService."; return result; }
                AddAnalysisSources(service.GetCrossReferences(CrossReferenceFilter.AllObjects).Sources, analysis, 0);
            }
            catch (Exception error) when (error is EngineeringException || error is InvalidOperationException)
            { result["usage"] = SafetyEditRules.UsageUnknown; result["reason"] = error.Message; return result; }
            if (analysis.Budget.Truncated || analysis.IndexTruncated) { result["usage"] = SafetyEditRules.UsageUnknown; result["reason"] = "The cross-reference read reached its bound."; return result; }
            var users = new JArray();
            foreach (var reference in analysis.References)
                // Any user counts: another block, a tag, an HMI object or a technology object (SafetyEditRules.UserOf).
                if (UserOf(reference, target.Path) is string user)
                    users.Add(new JObject { ["user"] = user, ["evidence"] = ReferenceJson(reference) });
            result["usedBy"] = users;
            result["usage"] = users.Count == 0 ? SafetyEditRules.UsageUnreferenced : SafetyEditRules.UsageReferencedOnly;
            result["scope"] = "Native cross-references of the block itself; they depend on the last compile. Any other object that uses the block counts (block, tag, HMI or technology object), and a reference whose direction TIA does not state counts as a use.";
            return result;
        }

        private static (string Block, string Key) End(AnalysisIdentity identity) => (identity?.BlockPath, identity?.Key);

        private static string UserOf(NativeReference reference, string blockPath) => SafetyEditRules.UserOf(blockPath,
            reference.Actor == null || reference.Subject == null ? ((string, string)?)null : End(reference.Actor),
            reference.Actor == null || reference.Subject == null ? ((string, string)?)null : End(reference.Subject),
            End(reference.Source), End(reference.Target));

        private NativeAnalysis NewBlockAnalysis(PlcSelection plc)
        {
            var analysis = new NativeAnalysis { Plc = plc, MaxItems = 200000, Budget = new ScanBudget(200000) };
            var indexing = new ScanBudget(50000);
            foreach (var block in AllBlocks(plc, indexing)) { analysis.Blocks[block.Path] = block; analysis.BlockIdentities[block.Item] = block; }
            analysis.IndexTruncated = indexing.Truncated;
            return analysis;
        }

        // safety_inspect: the reserved block number ranges of SafetySettings.AssignmentOfBlockNumbers (always), and with includeBlocks the
        // standard blocks inside them and the F-blocks with runtime-group roles; with fBlockUsage also whether each is called from the safety program.
        private void InspectSafetyBlocks(PlcSelection plc, SafetyAdministration administration, JObject args, JArray warnings, JObject result)
        {
            var ranges = new List<SafetyEditRules.NumberRange>();
            var assignment = new JObject();
            try
            {
                var numbers = administration.Settings.AssignmentOfBlockNumbers;
                assignment["managementMode"] = Read(() => numbers.ManagementMode.ToString(), "managementMode");
                foreach (var (kind, from, to) in new[] { ("FB", (Func<int>)(() => numbers.FromFB), (Func<int>)(() => numbers.ToFB)),
                    ("FC", () => numbers.FromFC, () => numbers.ToFC), ("DB", () => numbers.FromDB, () => numbers.ToDB) })
                    ranges.Add(new SafetyEditRules.NumberRange { Kind = kind, From = ReadNumber(from, "from" + kind), To = ReadNumber(to, "to" + kind) });
                assignment["ranges"] = SafetyEditRules.RangeRows(ranges);
                assignment["note"] = "FixedRange: the ranges you defined for the F-system blocks. FSystemManaged: the F-system manages the numbers; what these values mean in that mode is not natively verified.";
            }
            catch (Exception error) when (error is EngineeringException || error is NullReferenceException || error is InvalidOperationException)
            { warnings.Add(InspectionWarning(plc.Path + "/safety/settings/assignmentOfBlockNumbers", error)); }
            result["blockNumberAssignment"] = assignment;
            bool usage = args.Value<bool?>("fBlockUsage") == true;
            if (args.Value<bool?>("includeBlocks") != true && !usage) return;
            int max = Limit(args, 500);
            var walk = new ScanBudget(50000);
            var rows = new List<(BlockEntry Entry, string Type, BatchedAttributeReads.BlockAttributes Values)>();
            foreach (var block in AllBlocks(plc, walk)) rows.Add((block, BlockType(block.Item), BatchedAttributeReads.Block(block.Item)));
            if (walk.Truncated) warnings.Add(new JObject { ["path"] = plc.Path, ["code"] = "TraversalLimit", ["message"] = "The block walk reached its bound; the block lists below are incomplete." });
            var inRange = SafetyEditRules.StandardBlocksInRanges(ranges, rows.Select(row => (row.Entry.Path, row.Values.Name, row.Type, row.Values.Number, row.Values.ProgrammingLanguage)));
            result["standardBlocksInSafetyRanges"] = new JObject { ["count"] = inRange.Count, ["complete"] = !walk.Truncated && ranges.Count == 3 && ranges.All(range => range.Valid), ["truncated"] = inRange.Count > max,
                ["blocks"] = new JArray(inRange.Take(max)),
                ["note"] = "Standard blocks whose number lies in a reserved range of SafetySettings.AssignmentOfBlockNumbers (the compiler's \"number range reserved for the safety program\" warning). Renumber them with block_number_set; the ranges themselves are a safety setting this tool does not write." };
            var groups = administration.RuntimeGroups.Select(group => new JObject { ["name"] = group.Name, ["mainSafetyBlockName"] = group.MainSafetyBlockName,
                ["mainSafetyBlockInstanceDbName"] = group.MainSafetyBlockIDbName, ["fObName"] = group.FOBName, ["infoDbName"] = group.InfoDbName,
                ["preProcessingName"] = group.PreProcessingName, ["postProcessingName"] = group.PostProcessingName }).ToArray();
            var fBlocks = rows.Where(row => SafetyEditRules.IsSafetyLanguage(row.Values.ProgrammingLanguage)).ToArray();
            Dictionary<string, string> classes = null;
            var usageEvidence = new JObject();
            if (usage) classes = SafetyProgramUsage(plc, fBlocks.Select(row => row.Entry).ToArray(), groups, usageEvidence);
            var list = new JArray();
            foreach (var row in fBlocks.Take(max))
            {
                var roles = groups.SelectMany(group => SafetyEditRules.RuntimeGroupBlocks(group).Where(block => string.Equals(block.Name, row.Values.Name, StringComparison.OrdinalIgnoreCase))
                    .Select(block => group.Value<string>("name") + "." + block.Role)).ToArray();
                var item = new JObject { ["path"] = row.Entry.Path, ["name"] = row.Values.Name, ["type"] = row.Type, ["number"] = row.Values.Number,
                    ["programmingLanguage"] = row.Values.ProgrammingLanguage, ["isConsistent"] = row.Values.IsConsistent, ["isKnowHowProtected"] = row.Values.IsKnowHowProtected,
                    ["generated"] = row.Entry.NativeSystemGroup || ObjectIdentity.IsGeneratedPath(row.Entry.Path), ["userBlock"] = SafetyEditRules.IsUserLanguage(row.Values.ProgrammingLanguage),
                    ["runtimeGroupRoles"] = new JArray(roles) };
                if (classes != null) item["usage"] = classes.TryGetValue(row.Entry.Path, out var value) ? value : SafetyEditRules.UsageUnknown;
                list.Add(item);
            }
            result["fBlocks"] = new JObject { ["count"] = fBlocks.Length, ["truncated"] = fBlocks.Length > max, ["blocks"] = list };
            if (classes != null)
            {
                usageEvidence["unusedUserFBlocks"] = new JArray(list.OfType<JObject>().Where(item => item.Value<bool>("userBlock") && !item.Value<bool>("generated") &&
                    (item.Value<string>("usage") == SafetyEditRules.UsageUnreferenced || item.Value<string>("usage") == SafetyEditRules.UsageReferencedOnly)).Select(item => item["name"]));
                usageEvidence["scope"] = "Each F-block's own native cross-references (both directions); an instance DB uses its FB. Roots are each runtime group's main safety block and its instance DB. " +
                    "Cross-references reflect the last compile, and the generated F-runtime-group OB names none (G-009). notReferenced and referencedOutsideSafetyProgram are candidates for the compiler's \"not used in the safety program\" warning, not proof.";
                result["fBlockUsage"] = usageEvidence;
            }
        }

        // Usage class of each F-block (SafetyEditRules.Usage) from the cross-references of the F-blocks themselves.
        private Dictionary<string, string> SafetyProgramUsage(PlcSelection plc, BlockEntry[] fBlocks, JObject[] groups, JObject evidence)
        {
            var analysis = NewBlockAnalysis(plc);
            var unread = new HashSet<string>(StringComparer.Ordinal);
            int queried = 0;
            foreach (var block in fBlocks)
            {
                try
                {
                    var service = block.Item.GetService<CrossReferenceService>();
                    if (service == null) { unread.Add(block.Path); continue; }
                    AddAnalysisSources(service.GetCrossReferences(CrossReferenceFilter.AllObjects).Sources, analysis, 0);
                    queried++;
                }
                catch (Exception error) when (error is EngineeringException || error is InvalidOperationException) { unread.Add(block.Path); analysis.Warnings.Add(InspectionWarning(block.Path, error)); }
            }
            if (analysis.Budget.Truncated || analysis.IndexTruncated) foreach (var block in fBlocks) unread.Add(block.Path);
            // Every use of an F-block by another object (SafetyEditRules.UserOf): a block, or a tag, HMI or technology object by its key.
            var edges = new List<(string User, string Used)>();
            var fBlockPaths = new HashSet<string>(fBlocks.Select(block => block.Path), StringComparer.Ordinal);
            foreach (var reference in analysis.References)
                foreach (var used in new[] { reference.Actor?.BlockPath, reference.Subject?.BlockPath, reference.Source?.BlockPath, reference.Target?.BlockPath }
                    .Where(path => path != null && fBlockPaths.Contains(path)).Distinct(StringComparer.Ordinal))
                    if (UserOf(reference, used) is string user) edges.Add((user, used));
            // An instance DB uses its FB.
            var byName = analysis.Blocks.Values.Where(block => block.Item is FB).GroupBy(block => (block.Item.Namespace ?? "") + "\n" + block.Item.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
            foreach (var block in fBlocks)
                if (block.Item is InstanceDB instance && byName.TryGetValue((instance.Namespace ?? "") + "\n" + instance.InstanceOfName, out var types) && types.Length == 1)
                    edges.Add((block.Path, types[0].Path));
            var rootNames = new HashSet<string>(groups.SelectMany(group => new[] { group.Value<string>("mainSafetyBlockName"), group.Value<string>("mainSafetyBlockInstanceDbName") })
                .Where(name => !string.IsNullOrEmpty(name)), StringComparer.OrdinalIgnoreCase);
            var roots = fBlocks.Where(block => rootNames.Contains(block.Item.Name)).Select(block => block.Path).ToArray();
            evidence["queriedBlocks"] = queried;
            evidence["unreadBlocks"] = new JArray(unread.OrderBy(path => path, StringComparer.Ordinal));
            evidence["warnings"] = analysis.Warnings;
            return SafetyEditRules.Usage(fBlocks.Select(block => block.Path), roots, edges, unread);
        }

        private static string BlockType(PlcBlock block) => block is FB ? "FB" : block is FC ? "FC" : block is OB ? "OB" : block is InstanceDB ? "InstanceDB" : block is GlobalDB ? "GlobalDB" : block is DataBlock ? "DB" : block.GetType().Name;

        private static JToken Read(Func<string> read, string name)
        {
            try { return read(); }
            catch (EngineeringException error) { return new JObject { ["unreadable"] = name, ["exceptionType"] = error.GetType().Name }; }
        }

        private static int? ReadNumber(Func<int> read, string name)
        {
            try { return read(); }
            catch (EngineeringException) { return null; }
        }
    }
}
