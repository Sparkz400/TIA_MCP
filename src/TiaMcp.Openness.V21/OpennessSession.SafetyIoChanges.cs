using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using TiaMcp.Model;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    // Safety-acknowledged changes around the F-I/O of the safety program (docs/guides/engineering-workflows.md#editing-the-safety-program):
    // the address of a tag the safety program uses (tag_set), the start address of an F-module (hardware_address_set) and the
    // regeneration of a runtime group's global F-I/O status block (safety_fio_status_block_generate). Each carries the safety login
    // route, the signatures before and after, a device compile and the review record; none accepts, validates or signs the safety program.
    internal sealed partial class OpennessSession
    {
        private const string FioStatusBlockKind = "safety_fio_status_block_generate";

        // The F-I/O check of the safety program now (SafetyIoRules.Check), from fresh exports of the user F-blocks in directory.
        private (JObject Check, SafetyProgramRules.Context Context, string[] Unread) SafetyProgramIo(PlcSelection plc, string directory, JArray warnings)
        {
            var administration = SafetyAdministrationFor(plc.Software) ?? throw new BridgeException("UnsupportedCapability", "No SafetyAdministration service is available on the selected PLC CPU.");
            Directory.CreateDirectory(directory);
            var context = SafetyReviewContext(plc, warnings, out _, out _);
            var blocks = ReviewedFBlocks(plc, administration, warnings, directory, context, false, out _);
            var unread = blocks.Where(block => block.Unread != null || block.Document == null).Select(block => block.Name).ToArray();
            var operands = blocks.Where(block => block.Unread == null && block.Document != null).SelectMany(block => SafetyProgramRules.IoOperands(SafetyProgramRules.Analyze(block.Document), context)).ToList();
            return (SafetyIoRules.Check(operands, context.Ranges, unread), context, unread);
        }

        // tag_set with safetyAcknowledged and LogicalAddress alone: a tag the safety program uses moves into F-I/O user data.
        private void PrepareSafetyTagAddress(EngineeringChange change, PlcSelection plc, PlcTag tag, string target, JObject preview)
        {
            var warnings = new JArray();
            var (check, context, unread) = SafetyProgramIo(plc, Path.Combine(change.Directory, "safety-operands"), warnings);
            var uses = ((JArray)check["operands"]).OfType<JObject>().Where(row => string.Equals(row.Value<string>("tagName"), tag.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
            var blocks = uses.SelectMany(row => row["blocks"].Values<string>()).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            if (SafetyTagRenameRules.AddressTagRefusal(tag.Name, tag.IsSafety, blocks.Length, unread) is string notUsed)
                throw new BridgeException("InvalidRequest", notUsed + " Nothing was prepared.", new JObject { ["memberName"] = tag.Name, ["unreadBlocks"] = new JArray(unread) });
            if (SafetyIoRules.AddressTargetRefusal(tag.LogicalAddress, target, context.Ranges, out var verdict) is string refusal)
                throw new BridgeException("SafetyBoundary", refusal + " Nothing was prepared.", new JObject { ["logicalAddress"] = target, ["verdict"] = verdict });
            PrepareSafetyLogin(change, plc, preview);
            preview["safetyBefore"] = ReadSafety(plc.Software);
            var others = context.Tags.Where(pair => !string.Equals(pair.Key, tag.Name, StringComparison.OrdinalIgnoreCase) && TagAddressRules.IoOverlaps(pair.Value.Address, target))
                .Select(pair => new JObject { ["name"] = pair.Key, ["logicalAddress"] = pair.Value.Address, ["isSafety"] = pair.Value.IsSafety }).ToArray();
            preview["safetyAddressChange"] = new JObject
            {
                ["kind"] = "tag", ["memberName"] = tag.Name, ["dataTypeName"] = tag.DataTypeName, ["isSafetyBefore"] = tag.IsSafety,
                ["before"] = tag.LogicalAddress, ["after"] = target, ["usedByFBlocks"] = new JArray(blocks),
                ["currentVerdict"] = SafetyIoRules.Classify(tag.LogicalAddress ?? "", context.Ranges), ["targetVerdict"] = verdict,
                ["otherTagsOnTarget"] = new JArray(others), ["unreadBlocks"] = new JArray(unread), ["warnings"] = warnings,
                ["compileRequired"] = true, ["acceptanceRequired"] = true,
            };
            ((JArray)preview["warnings"]).Add("Moves " + tag.Name + " from " + tag.LogicalAddress + " to " + target + ", into the user data of " + verdict["hardware"]?[0]?.Value<string>("moduleName") +
                ". Every F-block that uses the tag reads or writes the new address after the compile, and the safety program signatures change. Check the wiring and the F-I/O assignment, then review and accept the change in TIA.");
            if (others.Length > 0) ((JArray)preview["warnings"]).Add("Other tags already address " + target + ": " + string.Join(", ", others.Select(row => row.Value<string>("name"))) + ".");
        }

        private void ApplySafetyTagAddress(EngineeringChange change, PlcSelection plc, PlcTagTable table, PlcTag tag, JObject attrs)
        {
            string target = ChangeText(attrs, "LogicalAddress", 1024), previous = tag.LogicalAddress, dataType = tag.DataTypeName, name = tag.Name;
            // The hardware ranges again right before the write: the F-module must still hold the target in its user data.
            var warnings = new JArray();
            var ranges = SafetyIoRanges(plc, warnings, out _, out _);
            if (SafetyIoRules.AddressTargetRefusal(previous, target, ranges, out _) is string refusal)
                throw new BridgeException("SafetyBoundary", refusal + " Nothing was written.");
            ApplyAttributes(tag, attrs, new HashSet<string>(new[] { "LogicalAddress" }, StringComparer.Ordinal));
            var after = table.Tags.Find(name) ?? throw new BridgeException("MutationVerificationFailed", "The moved tag no longer reads back under its name. Recover from the checkpoint.");
            if (SafetyTagRenameRules.AddressReadbackRefusal(target, dataType, after.LogicalAddress, after.DataTypeName, after.IsSafety) is string readback)
                throw new BridgeException("SafetyVerificationFailed", readback + " Recover from the checkpoint.");
            change.Readbacks.Add(new JObject { ["role"] = "safety-address-change", ["kind"] = "tag", ["memberName"] = name, ["before"] = previous, ["after"] = after.LogicalAddress,
                ["dataTypeName"] = after.DataTypeName, ["isSafety"] = after.IsSafety });
            change.Stages.Add("safety_tag_address_verified");
        }

        // hardware_address_set with safetyAcknowledged: the address item lies in an F-module (Failsafe_FDestinationAddress on it or an
        // ancestor) on the selected F-PLC's F-source; a drive's PROFIsafe telegram stays excluded. Returns the F-module.
        private static DeviceItem RequireSafetyAddressModule(HardwareEntry item, PlcSelection plc)
        {
            DeviceItem module = null;
            for (var current = item.Item; current != null; current = current.Parent as DeviceItem)
            {
                bool fIo;
                try { fIo = IsFIo(current); } catch (Exception) { throw new BridgeException("UnresolvedSafetyOwnership", "The F-I/O metadata of " + current.Name + " is unreadable. Nothing was prepared."); }
                if (fIo) { module = current; break; }
            }
            if (module == null) throw new BridgeException("InvalidRequest", "safetyAcknowledged=true selects an address of an F-module, and " + item.Path + " lies in no F-module. Omit safetyAcknowledged.");
            if (SafetyHardwareRules.FirstSafety(item.Item, entry => entry.DeviceItems.Cast<DeviceItem>(), entry => entry.Parent as DeviceItem, IsDriveSafetyItem, entry => entry.Name) is string drive)
                throw new BridgeException("SafetyBoundary", "A drive's PROFIsafe telegram (" + drive + ") keeps its addresses from Startdrive; this route moves F-module addresses only. Nothing was prepared.");
            SafetyAdministrationFor(plc.Software, out var cpu);
            var central = cpu == null ? null : FailsafeValue(cpu, "Failsafe_CentralFSourceAddress");
            var source = FailsafeValue(module, "Failsafe_FSourceAddress");
            if (central?.Type != JTokenType.Integer || source?.Type != JTokenType.Integer || !JToken.DeepEquals(central, source))
                throw new BridgeException("UnresolvedSafetyOwnership", "The F-module " + module.Name + " is not on the F-source address of the selected F-PLC (or either is unreadable). Nothing was prepared.",
                    new JObject { ["centralFSourceAddress"] = central, ["fSourceAddress"] = source });
            return module;
        }

        private static bool IsDriveSafetyItem(DeviceItem item)
        {
            try { return Startdrive(() => HasSafetyTelegram(item)); }
            catch (BridgeException error) when (error.Code == "UnsupportedCapability") { return false; }
            catch (Exception) { return true; } // a drive whose telegrams cannot be read: a PROFIsafe telegram cannot be excluded
        }

        /// <summary>safetyAcknowledged on hardware_address_set: absent (a standard address) or true.</summary>
        private static bool SafetyAddressRequested(JObject payload)
        {
            if (payload?["safetyAcknowledged"] == null) return false;
            if (payload["safetyAcknowledged"].Type != JTokenType.Boolean || !payload.Value<bool>("safetyAcknowledged"))
                throw new BridgeException("InvalidRequest", "safetyAcknowledged must be true, or be omitted for a standard address.");
            return true;
        }

        // The preview of an F-module address change: what stays behind on the old range, what lies on the new one, the F-I/O DB and signatures.
        private void PrepareSafetyModuleAddress(EngineeringChange change, PlcSelection plc, HardwareEntry item, DeviceItem module, string ioType, int oldStart, int start, int lengthBits, JObject preview)
        {
            var warnings = new JArray();
            var (check, _, unread) = SafetyProgramIo(plc, Path.Combine(change.Directory, "safety-operands"), warnings);
            PrepareSafetyLogin(change, plc, preview);
            preview["safetyBefore"] = ReadSafety(plc.Software);
            var left = SafetyIoRules.OperandsIn(check, ioType, oldStart, lengthBits);
            preview["safetyAddressChange"] = new JObject
            {
                ["kind"] = "fModule", ["hardwarePath"] = item.Path, ["moduleName"] = module.Name, ["ioType"] = ioType, ["before"] = oldStart, ["after"] = start, ["lengthBits"] = lengthBits,
                ["fIoDbName"] = FailsafeValue(module, "Failsafe_FIODBName"), ["fIoDbNumber"] = FailsafeValue(module, "Failsafe_FIODBNumber"),
                ["fParameterSignaturesBefore"] = FParameterSignatures(module),
                ["operandsOnOldRange"] = left, ["operandsOnNewRange"] = SafetyIoRules.OperandsIn(check, ioType, start, lengthBits),
                ["unreadBlocks"] = new JArray(unread), ["warnings"] = warnings, ["compileRequired"] = true, ["acceptanceRequired"] = true,
            };
            ((JArray)preview["warnings"]).Add("Moves the " + ioType + " range of the F-module " + module.Name + " from " + oldStart + " to " + start + ". Its F-parameter signature with addresses " +
                "(Failsafe_FParameterSignatureWithAddresses) and the safety program signatures change; check whether TIA renames the F-I/O DB after the compile.");
            if (left.Count > 0) ((JArray)preview["warnings"]).Add("Safety-program operands stay on the old range and then point into whatever holds it: " +
                string.Join(", ", left.OfType<JObject>().Select(row => (row.Value<string>("tagName") ?? "(absolute)") + " " + row.Value<string>("logicalAddress"))) + ". Move them with tag_set and safetyAcknowledged.");
        }

        private void ReadBackSafetyModuleAddress(EngineeringChange change, HardwareEntry item, DeviceItem module, string ioType, int start)
        {
            change.Readbacks.Add(new JObject { ["role"] = "safety-address-change", ["kind"] = "fModule", ["hardwarePath"] = item.Path, ["moduleName"] = module.Name, ["ioType"] = ioType, ["after"] = start,
                ["fIoDbName"] = FailsafeValue(module, "Failsafe_FIODBName"), ["fIoDbNumber"] = FailsafeValue(module, "Failsafe_FIODBNumber"),
                ["fParameterSignaturesAfter"] = FParameterSignatures(module) });
            change.Stages.Add("safety_module_address_read_back");
        }

        // safety_fio_status_block_generate: { safetyAcknowledged: true, runtimeGroupName, safetyCredential?, vaultName? }.
        private static readonly string[] FioStatusBlockFields = { "safetyAcknowledged", "runtimeGroupName", SafetyEditRules.CredentialSlot, "vaultName" };

        private static RuntimeGroup FioStatusRuntimeGroup(PlcSelection plc, JObject payload)
        {
            string name = ChangeText(payload, "runtimeGroupName", 128);
            var administration = SafetyAdministrationFor(plc.Software) ?? throw new BridgeException("UnsupportedCapability", "No SafetyAdministration service is available on the selected PLC CPU.");
            var groups = administration.RuntimeGroups.Where(group => string.Equals(group.Name, name, StringComparison.Ordinal)).ToArray();
            if (groups.Length != 1)
                throw new BridgeException(groups.Length == 0 ? "ObjectNotFound" : "AmbiguousTarget", "runtimeGroupName must name exactly one F-runtime group of the PLC: " + name,
                    new JObject { ["runtimeGroups"] = new JArray(administration.RuntimeGroups.Select(group => group.Name)) });
            return groups[0];
        }

        private void PrepareFioStatusBlock(EngineeringChange change, JObject preview, JArray effects)
        {
            var payload = change.Payload;
            if (payload.Properties().FirstOrDefault(property => Array.IndexOf(FioStatusBlockFields, property.Name) < 0) is JProperty extra)
                throw new BridgeException("InvalidRequest", "payload takes safetyAcknowledged, runtimeGroupName and optionally safetyCredential with vaultName; " + extra.Name + " is not one of them.");
            RequireChangeBool(payload, "safetyAcknowledged");
            var plc = SelectPlc(change.Selector);
            var group = FioStatusRuntimeGroup(plc, payload);
            PrepareSafetyLogin(change, plc, preview);
            preview["safetyBefore"] = ReadSafety(plc.Software);
            preview["safetyFioStatusBlock"] = new JObject { ["runtimeGroup"] = group.Name, ["mainSafetyBlockName"] = group.MainSafetyBlockName,
                ["call"] = "RuntimeGroup.GenerateGlobalFIOStatusBlock", ["compileRequired"] = true, ["compileScope"] = "every device of the project, which compiles the safety program",
                ["acceptanceRequired"] = true, ["acceptance"] = SafetyEditRules.AcceptanceStatement };
            effects.Add(new JObject { ["plcPath"] = plc.Path, ["action"] = change.Kind, ["runtimeGroup"] = group.Name });
            ((JArray)preview["warnings"]).Add("Creates the global F-I/O status block of the F-runtime group " + group.Name + ", or overwrites it when it exists (TIA's \"regenerate the global F-I/O status block\"). " +
                "The block and the safety program signatures change after the F-compile. An overwritten block's previous version is in the checkpoint archive; the review record lists every block the call created or changed.");
        }

        private void ApplyFioStatusBlock(EngineeringChange change)
        {
            var plc = SelectPlc(change.Selector);
            var group = FioStatusRuntimeGroup(plc, change.Payload);
            var before = SafetyBlockSnapshot(plc);
            PlcBlock block = group.GenerateGlobalFIOStatusBlock() ?? throw new BridgeException("MutationVerificationFailed", "GenerateGlobalFIOStatusBlock returned no block. Recover from the checkpoint.");
            change.Stages.Add("fio_status_block_generated");
            var after = SafetyBlockSnapshot(plc);
            var row = new JObject { ["role"] = "fio-status-block", ["runtimeGroup"] = group.Name, ["name"] = block.Name, ["number"] = block.Number,
                ["programmingLanguage"] = block.ProgrammingLanguage.ToString(), ["existedBefore"] = before.Any(entry => string.Equals(entry.Name, block.Name, StringComparison.Ordinal)),
                ["blockChanges"] = SafetyEditRules.BlockListChanges(before, after) };
            if (!block.IsKnowHowProtected)
                try
                {
                    string file = Path.Combine(change.Directory, "fio-status-block-after.xml");
                    block.Export(new FileInfo(file), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                    row["afterArtifact"] = ChangeArtifact(file);
                }
                catch (EngineeringException error) { row["exportUnavailable"] = error.Message; } // a block TIA has not compiled yet does not export
            change.Readbacks.Add(row);
        }

        // Every block of the PLC by path with name, language, number and modification time: what the status block call created or changed.
        private static List<SafetyEditRules.BlockRow> SafetyBlockSnapshot(PlcSelection plc)
        {
            var budget = new ScanBudget(50000);
            var rows = new List<SafetyEditRules.BlockRow>();
            foreach (var block in AllBlocks(plc, budget))
            {
                var values = BatchedAttributeReads.Block(block.Item);
                rows.Add(new SafetyEditRules.BlockRow { Path = block.Path, Name = values.Name, Language = values.ProgrammingLanguage, Number = values.Number,
                    Modified = values.ModifiedDate.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) });
            }
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "The block walk around the F-I/O status block generation is incomplete.");
            return rows;
        }

        // The details of a non-block safety change for its review record (safety-change-review.v1 details).
        private static JArray SafetyChangeDetails(EngineeringChange change) => new JArray(change.Readbacks.OfType<JObject>()
            .Where(row => row.Value<string>("role") == "fio-status-block" || row.Value<string>("role") == "safety-address-change").Select(row => row.DeepClone()));

        // Changes whose review record is written although they name no F-block: the F-I/O status block and the safety address changes.
        private static bool IsSafetyReviewedChange(EngineeringChange change) => change.Preview?["safetyFioStatusBlock"] != null || change.Preview?["safetyAddressChange"] != null;
    }
}
