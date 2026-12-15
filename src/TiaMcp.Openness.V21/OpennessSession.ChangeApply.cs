using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Online;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaMcp.Model;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    // change_apply per kind: ApplyEngineeringMutation, the kind-specific writes and their readbacks.
    internal sealed partial class OpennessSession
    {
        private void ApplyEngineeringMutation(EngineeringChange change, Project project)
        {
            if (change.Kind == "hmi_engineering") { ApplyHmiEngineeringMutation(change, project); return; }
            if (change.Kind == "hmi_classic_import") { ApplyHmiEngineeringMutation(change, project); return; }
            if (change.Kind == "hmi_classic_screen_edit") { ApplyHmiEngineeringMutation(change, project); return; }
            if (change.Kind == "hmi_external_tag_create") { ApplyHmiEngineeringMutation(change, project); return; }
            if (change.Kind == "hmi_screen_create") { ApplyHmiEngineeringMutation(change, project); return; }
            if (change.Kind == "hmi_dynamization_create") { ApplyHmiEngineeringMutation(change, project); return; }
            if (change.Kind == "hmi_event_handler_create") { ApplyHmiEngineeringMutation(change, project); return; }
            if (change.Kind == "hmi_text_list_import") { ApplyHmiTextListImportMutation(change, project); return; }
            if (change.BatchMembers != null) { ApplyChangeBatch(change, project); return; }
            var payload = change.Payload;
            switch (change.Kind)
            {
                case "graphical_typed_edit":
                    ApplyTypedGraphical(change);
                    break;
                case "testsuite_application_import":
                    ApplyTestSuiteApplicationImport(change, project);
                    break;
                case "testsuite_system_import":
                    ApplyTestSuiteSystemImport(change, project);
                    break;
                case "project_simulation_enable":
                {
                    var settings = project.GetService<PlcSimulationSettingsProvider>() ?? throw new BridgeException("UnsupportedCapability", "Project has no PlcSimulationSettingsProvider service.");
                    settings.IsSimulationDuringBlockCompilationEnabled = payload.Value<bool>("enabled");
                    if (settings.IsSimulationDuringBlockCompilationEnabled != payload.Value<bool>("enabled")) throw new BridgeException("MutationVerificationFailed", "Project simulation setting did not match the requested value.");
                    break;
                }
                case "project_attributes_set":
                    ApplyAttributes(project, ChangeObject(payload, "attributes"), ProjectWriteAttributes);
                    change.Readbacks.Add(new JObject { ["role"] = "project-attributes", ["after"] = new JObject(ChangeObject(payload, "attributes").Properties().Select(p => new JProperty(p.Name, ChangeScalar(project.GetAttribute(p.Name))))) });
                    break;
                case "project_languages_set":
                    ApplyProjectLanguages(change, project);
                    break;
                case "source_upsert":
                    ApplySourceUpsert(change, payload);
                    break;
                case "block_import_xml":
                case "safety_import_xml":
                case "graph_import":
                case "graphical_operand_set":
                case "graphical_network_patch":
                case "graphical_network_insert":
                case "call_parameter_set":
                case "call_connection_set":
                    ApplyBlockXmlImport(change);
                    break;
                case "type_rename":
                case "type_delete":
                    ApplyTypeEdit(change);
                    break;
                case "tag_set":
                case "tag_delete":
                case "constant_set":
                case "constant_delete":
                    ApplyTagEdit(change);
                    break;
                case "tag_create":
                case "constant_create":
                {
                    var plc = SelectPlc(change.Selector);
                    TagCreate(change, plc, MutationTable(change, plc), true);
                    break;
                }
                case "safety_drive_tags":
                    Startdrive(() => { ApplySafetyDriveTags(change, project); return true; });
                    break;
                case "block_number_set":
                case "block_attributes_set":
                    ApplyBlockEdit(change);
                    break;
                case "instance_db_create":
                    ApplyInstanceDbCreate(change);
                    break;
                case "group_create":
                case "group_rename":
                case "group_delete":
                    GroupEdit(change, SelectPlc(change.Selector), true);
                    break;
                case "tag_table_create":
                case "tag_table_rename":
                case "tag_table_delete":
                    ApplyTagTableLifecycle(change);
                    break;
                case "software_unit_create":
                case "software_unit_relation_set":
                case "software_unit_publication_set":
                case "software_unit_delete":
                case "software_unit_rename":
                case "software_unit_create_from":
                    SoftwareUnitEdit(change, null);
                    break;
                case "plc_alarm_text_list_import":
                case "plc_alarm_instance_text_import":
                case "plc_alarm_class_import":
                case "plc_supervision_settings_import":
                case "plc_supervision_import":
                    ApplyPlcAlarmImport(change, project);
                    break;
                case "opcua_server_interface_import":
                case "opcua_server_interface_delete":
                case "opcua_server_interface_enable":
                case "opcua_reference_namespace_import":
                case "opcua_reference_namespace_delete":
                case "opcua_role_mapping_set":
                    ApplyOpcUaChange(change);
                    break;
                case "opcua_server_settings_set":
                    ApplyOpcUaServerSettings(change);
                    break;
                case "webserver_page_set":
                    ApplyWebServerPageSet(change);
                    break;
                case "webserver_user_pages_generate":
                    ApplyWebServerUserPages(change);
                    break;
                case "umac_role_set":
                    ApplyUmacRoleSet(change, project);
                    break;
                case "type_source_upsert":
                    ApplyTypeSourceUpsert(change);
                    break;
                case "plc_type_import_xml":
                    MutationTypeGroup(change, SelectPlc(change.Selector)).Types.Import(new FileInfo(change.InputPath), ImportOptions.Override);
                    VerifyExpectedTypesExist(change, SelectPlc(change.Selector));
                    break;
                case "tag_table_import_xml":
                    RejectFIoAddresses(SelectPlc(change.Selector), TagAddressRules.TagTableAddresses(EngineeringSources.ReadXml(File.ReadAllText(change.InputPath))));
                    MutationTagGroup(change, SelectPlc(change.Selector)).TagTables.Import(new FileInfo(change.InputPath), ImportOptions.Override);
                    if (change.ObjectNames.Any(name => !MutationTagGroup(change, SelectPlc(change.Selector)).TagTables.Any(table => string.Equals(table.Name, name, StringComparison.OrdinalIgnoreCase))))
                        throw new BridgeException("ImportVerificationFailed", "Not all expected tag tables exist in the selected destination after import.");
                    break;
                case "block_delete":
                    ApplyBlockDelete(change);
                    break;
                case "block_rename":
                    ApplyBlockRename(change, payload);
                    break;
                case "block_protect":
                case "block_unprotect":
                case "block_write_protection_set":
                    ApplyBlockProtection(change);
                    break;
                case "hardware_add":
                {
                    var device = project.Devices.CreateWithItem(payload.Value<string>("typeIdentifier"), payload.Value<string>("itemName"), payload.Value<string>("deviceName"));
                    if (payload.Value<bool?>("configureScratchSecurity") == true)
                        change.ScratchSecurity = ConfigureNewScratchCpu(project, device, change.Directory, payload.Value<bool?>("failsafeRuntimeAccess") == true);
                    break;
                }
                case "hardware_copy_device":
                    change.Readbacks.Add(new JObject { ["role"] = "device-copy-readback", ["copy"] = ApplyDeviceCopy(change, project) });
                    break;
                case "drive_copy_with_technology_objects":
                    ApplyDriveTechnologyCopy(change, project);
                    break;
                case "hardware_plug":
                    ApplyHardwarePlug(project, payload);
                    break;
                case "hardware_attributes":
                    ApplyAttributes(change.AttributeTarget, ChangeObject(payload, "attributes"), HardwareAttributeKindWrites);
                    break;
                case "hardware_address_set":
                {
                    ApplyHardwareAddress(change, project);
                    break;
                }
                case "hardware_move":
                {
                    var item = PrepareHardwareMove(change, project, null);
                    ((DeviceItem)item.Container).PlugMove(item, HardwareIndex(payload, "positionNumber"));
                    break;
                }
                case "hardware_channel_attributes":
                    ApplyHardwareChannel(change, project);
                    break;
                case "hardware_cpu_memory_bytes":
                    ApplyCpuMemoryBytes(change, project);
                    break;
                case "hardware_cpu_parameters":
                    ApplyCpuParameters(change, project);
                    break;
                case "safety_fparameter_set":
                    change.Readbacks.Add(new JObject { ["role"] = "f-parameter-readback", ["parameters"] = FParameterSet(change, project, true) });
                    break;
                case "safety_fio_status_block_generate":
                    ApplyFioStatusBlock(change);
                    break;
                case "network_io_assign":
                    ApplyIoAssignment(change, project);
                    break;
                case "connection_create":
                case "connection_delete":
                case "connection_set":
                    ConnectionEdit(change, project, null);
                    break;
                case "hardware_port_connect":
                case "hardware_port_disconnect":
                    ApplyPortLink(change, project);
                    break;
                case "hardware_replace":
                    ApplyHardwareReplace(change, project);
                    break;
                case "hardware_transfer_area_create":
                case "hardware_transfer_area_delete":
                    ApplyTransferArea(change, project);
                    break;
                case "network_mrp_set":
                    ApplyMrp(change, project);
                    break;
                case "hardware_shared_device_access":
                    ApplySharedDeviceAccess(change, project);
                    break;
                case "cax_import":
                    ApplyCaxImport(change, project);
                    break;
                case "hardware_delete":
                {
                    var item = ChangeHardware(project, payload).Item;
                    EnsureHardwareDeleteEligible(item);
                    item.Delete();
                    break;
                }
                case "network_configure":
                    ApplyNetworkConfigure(project, payload);
                    break;
                case "to_create":
                    ApplyTechnologyCreate(change, payload);
                    break;
                case "to_delete":
                {
                    var plc = SelectPlc(change.Selector);
                    DeleteTechnologySelection(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", payload);
                    break;
                }
                case "to_parameters":
                {
                    var technology = RequiredTechnologyObject(SelectPlc(change.Selector), payload);
                    ApplyTechnologyParameters(technology, ChangeObject(payload, "parameters"));
                    break;
                }
                case "to_connect":
                case "to_disconnect":
                    ApplyTechnologyConnection(change, project);
                    break;
                case "to_child_create":
                    ApplyTechnologyChildCreate(change);
                    break;
                case "to_copy":
                    ApplyTechnologyCopy(change, project);
                    break;
                case "drive_parameter_set":
                {
                    // A batch reads back per item (index, drive object, parameters); a single change keeps its parameter rows.
                    var readback = Startdrive(() => DriveParameterSet(change, project, true));
                    change.Readbacks.Add(new JObject { ["role"] = "drive-parameter-readback", [DriveParameterSetRules.IsBatch(change.Payload) ? "items" : "parameters"] = readback });
                    break;
                }
                case "drive_parameter_copy":
                    change.Readbacks.Add(new JObject { ["role"] = "drive-parameter-copy-readback", ["copy"] = Startdrive(() => DriveParameterCopy(change, project, true)) });
                    break;
                case "drive_telegram_set":
                    Startdrive(() => DriveTelegramSet(change, project, true));
                    break;
                case "drive_parameter_connect":
                    change.Readbacks.Add(new JObject { ["role"] = "drive-parameter-connect-readback", ["connections"] = Startdrive(() => DriveParameterConnect(change, project, true)) });
                    break;
                case "drive_motor_configure":
                    change.Readbacks.Add(new JObject { ["role"] = "drive-motor-readback", ["motor"] = Startdrive(() => DriveMotorConfigure(change, project, true)) });
                    break;
                case "drive_activation_set":
                case "drive_function_in_use_set":
                    ApplyDriveActivationKind(change, project);
                    break;
                case "drive_safety_checksum_recalculate":
                    ApplyDriveSafetyChecksum(change, project);
                    break;
                case "device_generation_change":
                    ApplyDeviceGeneration(change, project);
                    break;
                case "drive_replace_from_reference":
                    change.Readbacks.Add(new JObject { ["role"] = "drive-replace-readback", ["replace"] = ApplyDriveReplace(change, project) });
                    break;
                case "drive_address_band_move":
                    change.Readbacks.Add(new JObject { ["role"] = "drive-address-band-readback", ["band"] = ApplyDriveAddressBandMove(change, project) });
                    break;
                case "db_snapshot_create":
                case "db_snapshot_load_actual":
                    ApplyDbSnapshotChange(change);
                    break;
                case "simulation_download_online":
                    ApplySimulationDownloadOnline(change);
                    break;
                case "vci_workspace_create":
                case "vci_workspace_delete":
                case "vci_mapping_add":
                case "vci_mapping_remove":
                case "vci_synchronize":
                case "vci_conflict_resolve":
                    ApplyVciChange(change, project);
                    break;
                case "certificate_create":
                case "certificate_import":
                case "certificate_assign":
                case "certificate_delete":
                    ApplyCertificateChange(change, project);
                    break;
            }
        }

        private void ApplySourceUpsert(EngineeringChange change, JObject payload)
        {
            var plc = SelectPlc(change.Selector);
            VerifyBlockTargets(change, plc, false);
            RejectFIoBlockContent(plc, File.ReadAllText(change.InputPath), false);
            if (payload.Value<string>("language")?.ToUpperInvariant() == "SIMATIC_SD")
            {
                MutationBlockGroup(change, plc).Blocks.ImportFromDocuments(new DirectoryInfo(change.Directory), Path.GetFileNameWithoutExtension(change.InputPath), ImportDocumentOptions.None);
                change.Stages.Add("simatic_sd_imported");
                VerifyExpectedBlocksExist(change, plc);
                return;
            }
            // Batch members share the change id; each item's external source gets its own name. The source is removed again
            // right after generation, also when generation fails (TemporarySourceRules).
            string sourceName = TemporarySourceRules.Name(change.Id, change.BatchIndex);
            // Every listing reads the composition again from the group, as GenerateSourceFile does.
            var sources = MutationSources(change, plc);
            var group = MutationBlockGroup(change, plc);
            TemporarySourceRules.Run<PlcExternalSource>(sourceName, () => sources.ExternalSources, source => source.Name, source => source.Delete(), () =>
            {
                var source = sources.ExternalSources.CreateFromFile(sourceName, change.InputPath);
                change.Stages.Add("external_source_imported");
                if (group is PlcBlockUserGroup userGroup) source.GenerateBlocksFromSource(userGroup, GenerateBlockOption.None);
                else source.GenerateBlocksFromSource();
            }, row => RecordTemporarySource(change, row));
            VerifyExpectedBlocksExist(change, plc);
        }

        // The row joins the change's readbacks. A batch member's rows reach the parent with their index (WriteBatchItems),
        // which records the stage for all items; any other change records it here.
        private static void RecordTemporarySource(EngineeringChange change, JObject row)
        {
            change.Readbacks.Add(row);
            if (change.BatchIndex == null) RecordTemporarySourceStage(change);
        }

        private static void RecordTemporarySourceStage(EngineeringChange change)
        {
            string stage = TemporarySourceRules.Stage(change.Readbacks);
            if (stage != null) change.Stages.Add(stage);
        }

        private void ApplyBlockXmlImport(EngineeringChange change)
        {
            var plc = SelectPlc(change.Selector);
            bool safety = IsSafetyBlockChange(change);
            VerifyBlockTargets(change, plc, safety);
            if (safety) EnsureSafetyWritable(plc.Software);
            else RejectFIoBlockContent(plc, File.ReadAllText(change.InputPath), true);
            change.BlockImportDispatched = true;
            MutationBlockGroup(change, plc).Blocks.Import(new FileInfo(change.InputPath), ImportOptions.Override);
            change.BlockImportReturned = true;
            VerifyExpectedBlocksExist(change, plc);
            if (safety) change.SafetyAfter = ReadSafety(plc.Software);
        }

        // A standard block XML import that Blocks.Import itself refused (15 December: "No import will be performed", a LAD part
        // out of power-flow order) ended recovery_required and blocked every later prepare until a worker restart. Each target
        // that existed is exported again and must equal its before-export (RequireNativePreservation: provenance, formatting and
        // ID numbering ignored) in the same block path; each target that did not exist must still be absent. Then nothing of the
        // change was written, and it ends not_applied. Anything else, including a failed export, leaves recovery_required.
        // A block_import_xml batch is checked over every item that was dispatched; items written before the refused one are first
        // imported again from their before-exports (RollBackRefusedBatchImport), and the change then ends rolled_back.
        // Safety blocks (signatures, login) are not covered.
        // A native block import that threw before it returned; only such a change is checked by VerifyRefusedBlockImport.
        private static bool IsRefusedBlockImport(EngineeringChange change) => !IsSafetyBlockChange(change) && (change.BatchMembers == null
            ? change.BlockImportDispatched && !change.BlockImportReturned
            : change.Kind == "block_import_xml" && change.BatchMembers.Any(member => member.BlockImportDispatched && !member.BlockImportReturned));

        // Also run again by change_restore while the change is recovery_required (ChangeRestore), in a worker-owned or attached
        // instance: a project TIA still held after the refusal can be read back later without ending the worker. That recheck
        // only exports; it never imports (admission effect refusedImportReadback).
        private void VerifyRefusedBlockImport(EngineeringChange change)
        {
            if (!IsRefusedBlockImport(change)) return;
            var rows = new JArray();
            int attempt = change.Readbacks.Count(row => (row.Value<string>("role") ?? "").StartsWith("refused-import-", StringComparison.Ordinal));
            var members = change.BatchMembers?.Where(member => member.BlockImportDispatched).ToList() ?? new List<EngineeringChange> { change };
            try
            {
                var plc = SelectPlc(change.Selector);
                int index = 0;
                foreach (var member in members)
                {
                    var backedUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var backup in member.Backups.OfType<JObject>())
                    {
                        string name = backup.Value<string>("blockName"), before = backup["artifact"]?.Value<string>("path");
                        if (name == null || before == null || backup["role"] != null) throw new BridgeException("RecoveryRequired", "A target has no XML before-export.");
                        backedUp.Add(name);
                        var block = FindBlockByName(plc, name, true, member);
                        if (block.Path != backup.Value<string>("blockPath")) throw new BridgeException("RecoveryRequired", "The target " + name + " is at another path than before the import.");
                        if (ChangeFileHash(before) != backup["artifact"].Value<string>("sha256")) throw new BridgeException("RecoveryRequired", "The before-export of " + name + " changed.");
                        string after = Path.Combine(change.Directory, "after-refused-import-" + (attempt == 0 ? "" : attempt + "-") + index++ + ".xml");
                        block.Item.Export(new FileInfo(after), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                        if (member.BlockImportReturned)
                        {
                            // Imported again from this export, so compared as the content readback compares an import: TIA keeps no
                            // comment of an OB's Informative members and numbers UIds again (EngineeringSources.ImportedBlockDifference).
                            XElement Block(string path) => EngineeringSources.ReadXml(File.ReadAllText(path)).Root.Elements().First(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
                            string difference = EngineeringSources.ImportedBlockDifference(Block(before), Block(after));
                            if (difference != null) throw new BridgeException("RecoveryRequired", "The restored block " + name + " differs from its before-export: " + difference);
                        }
                        else EngineeringSources.RequireNativePreservation(EngineeringSources.ReadXml(File.ReadAllText(before)), EngineeringSources.ReadXml(File.ReadAllText(after)));
                        var row = new JObject { ["block"] = name, ["before"] = ChangeArtifact(before), ["after"] = ChangeArtifact(after), ["equal"] = true };
                        if (member.BatchIndex is int item) row["index"] = item;
                        rows.Add(row);
                    }
                    foreach (var name in member.BlockNames.Where(name => !backedUp.Contains(name)))
                    {
                        if (FindBlockByName(plc, name, false, member, false) != null) throw new BridgeException("RecoveryRequired", "The new block " + name + " exists after the refused import.");
                        var row = new JObject { ["block"] = name, ["absent"] = true };
                        if (member.BatchIndex is int item) row["index"] = item;
                        rows.Add(row);
                    }
                }
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                change.Readbacks.Add(new JObject { ["role"] = "refused-import-unverified", ["blocks"] = rows, ["chain"] = NativeFailureText.Chain(error) });
                return;
            }
            var refused = change.BatchMembers?.FirstOrDefault(member => member.BlockImportDispatched && !member.BlockImportReturned);
            int written = change.BatchMembers?.Count(member => member.BlockImportReturned) ?? 0;
            // The batch as a whole was dispatched and refused: change_restore still finds it a refused import (a readback)
            // once the failed apply has dropped its members.
            if (change.BatchMembers != null) change.BlockImportDispatched = true;
            if (written > 0)
            {
                change.Readbacks.Add(new JObject { ["role"] = "batch-import-rolled-back", ["blocks"] = rows, ["refusedIndex"] = refused?.BatchIndex, ["writtenItems"] = written,
                    ["note"] = "TIA refused items[" + refused?.BatchIndex + "]. The " + written + " item(s) written before it were imported again from their before-exports, and every target of the dispatched items now equals its before-export, so none of this change remains. The checkpoint save ran; the re-imports and the rollback compile are unsaved." });
                change.Stages.Add(ChangeMilestoneRules.BatchImportRolledBackStage);
                change.State = "rolled_back";
                return;
            }
            change.Readbacks.Add(new JObject { ["role"] = "refused-import-unchanged", ["blocks"] = rows,
                ["note"] = "TIA refused the import. Every existing target equals its before-export and every new target is absent, so nothing of this change was written. The checkpoint save ran, and the baseline compile unless it was reused; their results may be unsaved." });
            change.Stages.Add(ChangeMilestoneRules.RefusedImportUnchangedStage);
            change.State = "not_applied";
        }

        // Called once from the failed apply of a block_import_xml batch, inside its exclusive lease (as RecoverFailedClassicTagTableImport):
        // the items written before the refused one are imported again from their before-exports, in reverse order and into the group
        // they were imported into, then the PLC is compiled, because TIA exports (and fingerprints) an imported block only once it is
        // consistent. VerifyRefusedBlockImport then decides. BatchImportRollbackRules says which batches are covered; any other batch,
        // and any failure here, leaves recovery_required with the reason in the journal.
        private void RollBackRefusedBatchImport(EngineeringChange change)
        {
            if (!IsRefusedBlockImport(change) || change.BatchMembers == null || change.State != "recovery_required") return;
            var plan = BatchImportRollbackRules.Decide(change.BatchMembers.Select(member => new BatchImportRollbackRules.Member
            {
                Dispatched = member.BlockImportDispatched, Returned = member.BlockImportReturned, BlockNames = member.BlockNames,
                BackedUpBlocks = member.Backups.OfType<JObject>().Where(b => b["role"] == null).Select(b => b.Value<string>("blockName")).ToArray(),
            }).ToList());
            if (plan.Refusal != null) { change.Readbacks.Add(new JObject { ["role"] = "batch-import-rollback-not-covered", ["reason"] = plan.Refusal }); return; }
            if (plan.Written.Length == 0) return;
            var rows = new JArray();
            try
            {
                var plc = SelectPlc(change.Selector);
                change.Stages.Add("batch_import_rollback_started");
                WriteChangeJournal(change);
                foreach (int index in plan.Written.Reverse())
                {
                    var member = change.BatchMembers[index];
                    foreach (var backup in member.Backups.OfType<JObject>())
                    {
                        string name = backup.Value<string>("blockName"), before = backup["artifact"].Value<string>("path");
                        if (ChangeFileHash(before) != backup["artifact"].Value<string>("sha256")) throw new BridgeException("RecoveryRequired", "The before-export of " + name + " changed.");
                        MutationBlockGroup(member, plc).Blocks.Import(new FileInfo(before), ImportOptions.Override);
                        rows.Add(new JObject { ["index"] = index, ["block"] = name, ["imported"] = ChangeArtifact(before) });
                    }
                }
                DropBlockIndex(plc);
                change.Stages.Add("batch_import_rollback_imported");
                WriteChangeJournal(change);
                var compile = PlcCompilation.Compile(plc.Software.GetService<ICompilable>(), plc.Path, null, DeviceCompilation.ComparisonMessageBudget);
                change.Readbacks.Add(new JObject { ["role"] = "batch-import-rollback-compile", ["compile"] = compile });
                foreach (int index in plan.Written)
                    foreach (var name in change.BatchMembers[index].Backups.OfType<JObject>().Select(b => b.Value<string>("blockName")))
                        if (!FindBlockByName(plc, name, true, change.BatchMembers[index]).Item.IsConsistent)
                            throw new BridgeException("RecoveryRequired", "The restored block " + name + " is still inconsistent after the compile; see the batch-import-rollback-compile readback.");
                change.Stages.Add("batch_import_rollback_compiled");
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                change.RecoveryFailure = "The in-place rollback of the written items did not complete: " + error.Message;
                change.Readbacks.Add(new JObject { ["role"] = "batch-import-rollback-failed", ["blocks"] = rows, ["chain"] = NativeFailureText.Chain(error) });
            }
        }

        // Content readback of block_import_xml after compile (an imported block is exported reliably only once it is consistent):
        // every supplied block is exported again without DocumentInfo and compared by EngineeringSources.ImportedBlockDifference.
        // Equal blocks record block_import_content_verified (readbackVerified done). A difference, or an export TIA refuses, is
        // recorded in the readback row; the milestone then reports differs or exportFailed with the block and the first difference
        // (ChangeMilestoneRules). It never fails a change that TIA imported and compiled.
        // A batch compares every item's blocks with that item's own requested XML, in one readback row; each block row names its item.
        private void ReadBackImportedBlocks(EngineeringChange change)
        {
            var plc = SelectPlc(change.Selector);
            var supplied = (change.BatchMembers ?? new List<EngineeringChange> { change }).SelectMany(member => EngineeringSources.ReadXml(File.ReadAllText(member.InputPath)).Root.Elements()
                .Where(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal)).Select(element => (Member: member, Element: element))).ToList();
            var rows = new JArray();
            bool equal = supplied.Count > 0;
            for (int index = 0; index < supplied.Count; index++)
            {
                var (member, element) = supplied[index];
                string name = element.Element("AttributeList")?.Element("Name")?.Value;
                var row = new JObject { ["block"] = name };
                if (member.BatchIndex is int item) row["index"] = item;
                try
                {
                    string readback = Path.Combine(member.Directory, "after-import-" + index + ".xml");
                    FindBlockByName(plc, name, true, member).Item.Export(new FileInfo(readback), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                    row["artifact"] = ChangeArtifact(readback);
                    var exported = EngineeringSources.ReadXml(File.ReadAllText(readback)).Root.Elements()
                        .FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
                    string difference = exported == null ? "The export holds no block." : EngineeringSources.ImportedBlockDifference(element, exported);
                    row["equal"] = difference == null;
                    if (difference != null) row["firstDifference"] = difference;
                    var notKept = exported == null ? Array.Empty<string>() : EngineeringSources.InformativeCommentsNotKept(element, exported);
                    if (notKept.Length > 0) row["informativeCommentsNotKept"] = new JArray(notKept);
                }
                catch (Exception error) when (error is EngineeringException || error is IOException || error is System.Xml.XmlException || error is BridgeException)
                {
                    row["equal"] = false;
                    row["exportFailure"] = error.Message;
                }
                equal &= row.Value<bool>("equal");
                rows.Add(row);
            }
            change.Readbacks.Add(new JObject { ["role"] = ChangeMilestoneRules.ContentReadbackRole, ["blocks"] = rows, ["equal"] = equal,
                ["rule"] = "Export provenance (DocumentInfo), empty multilingual texts, comments of Informative interface members (an OB's start information, whose comment TIA does not import; informativeCommentsNotKept names them), formatting, attribute order and ID numbering are ignored, and so is the UId numbering inside a network (Access parts compared first, UIds numbered in document order, connectors following them); everything else, including the order of instructions and wires, must be equal." });
            if (equal) change.Stages.Add("block_import_content_verified");
            WriteChangeJournal(change);
        }

        private void ApplyTypeSourceUpsert(EngineeringChange change)
        {
            var plc = SelectPlc(change.Selector);
            string sourceName = TemporarySourceRules.Name(change.Id, null);
            var sources = MutationSources(change, plc);
            var group = MutationTypeGroup(change, plc);
            TemporarySourceRules.Run<PlcExternalSource>(sourceName, () => sources.ExternalSources, source => source.Name, source => source.Delete(), () =>
            {
                var source = sources.ExternalSources.CreateFromFile(sourceName, change.InputPath);
                change.Stages.Add("external_source_imported");
                if (group is PlcTypeUserGroup userGroup) source.GenerateBlocksFromSource(userGroup, GenerateBlockOption.None);
                else source.GenerateBlocksFromSource();
            }, row => RecordTemporarySource(change, row));
            VerifyExpectedTypesExist(change, plc);
        }

        private void ApplyBlockDelete(EngineeringChange change)
        {
            var plc = SelectPlc(change.Selector);
            bool safety = IsSafetyBlockChange(change);
            VerifyBlockTargets(change, plc, safety);
            var target = FindBlockByName(plc, change.BlockNames[0], true, change);
            // An F-block delete repeats its own checks (runtime groups, cross-references, the scan) against the current project.
            if (safety) { EnsureSafetyWritable(plc.Software); CheckSafetyBlockDelete(change, plc, target); }
            else CheckDeleteDependencies(change, plc, target.Item, target.Item.Name);
            target.Item.Delete();
            // A batch's block index no longer matches the project; the readback and the next item walk again.
            DropBlockIndex(plc);
            if (FindBlockByName(plc, change.BlockNames[0], false, change) != null) throw new BridgeException("MutationVerificationFailed", "Deleted block still exists.");
            // The readback found it gone: a batch's shared dependency scan drops its row (OpennessSession.BatchLookups.cs).
            NoteDependencyObjectDeleted(plc, target.Path);
        }

        private void ApplyBlockRename(EngineeringChange change, JObject payload)
        {
            var plc = SelectPlc(change.Selector);
            VerifyBlockTargets(change, plc, false);
            FindBlockByName(plc, change.BlockNames[0], true, change).Item.Name = payload.Value<string>("newName");
            // A batch's block index no longer matches the project; the readback and the next item walk again.
            DropBlockIndex(plc);
            if (FindBlockByName(plc, change.BlockNames[0], false, change) != null || FindBlockByName(plc, payload.Value<string>("newName"), false, change) == null)
                throw new BridgeException("MutationVerificationFailed", "Block rename did not produce the expected names.");
        }

        private void ApplyHardwarePlug(Project project, JObject payload)
        {
            var item = ChangeHardware(project, payload).Item;
            string identifier = payload.Value<string>("typeIdentifier");
            string name = payload.Value<string>("name");
            int position = payload.Value<int>("positionNumber");
            if (!item.CanPlugNew(identifier, name, position)) throw new BridgeException("IncompatibleHardware", "Requested plug position is no longer available.");
            item.PlugNew(identifier, name, position);
        }

        private void ApplyNetworkConfigure(Project project, JObject payload)
        {
            var node = ChangeNode(project, payload);
            PrepareAttributes(node, payload["attributes"] as JObject ?? new JObject(), NetworkWriteAttributes);
            if (payload.Value<bool?>("disconnect") == true) node.DisconnectFromSubnet();
            string subnetName = payload.Value<string>("subnetName");
            if (subnetName != null)
            {
                var subnet = project.Subnets.FirstOrDefault(s => string.Equals(s.Name, subnetName, StringComparison.OrdinalIgnoreCase));
                if (subnet == null) node.CreateAndConnectToSubnet(subnetName);
                // TIA refuses to reconnect a node to the subnet it is already on; the preview reports no subnet change.
                else if (!Equals(node.ConnectedSubnet, subnet)) node.ConnectToSubnet(subnet);
            }
            ApplyAttributes(node, payload["attributes"] as JObject ?? new JObject(), NetworkWriteAttributes);
        }

        private void ApplyTechnologyCreate(EngineeringChange change, JObject payload)
        {
            var plc = SelectPlc(change.Selector);
            if (FindTechnologyEntry(plc.Software.TechnologicalObjectGroup, plc.Path + "/technology", new JObject { ["name"] = payload["name"].DeepClone() }, false) != null) throw new BridgeException("ObjectExists", "Technology object already exists.");
            AdmitTechnologyVersion(plc, payload);
            var created = plc.Software.TechnologicalObjectGroup.TechnologicalObjects.Create(payload.Value<string>("name"), payload.Value<string>("typeIdentifier"), new Version(payload.Value<string>("version")));
            if (payload["parameters"] != null) ApplyTechnologyParameters(created, ChangeObject(payload, "parameters"));
        }

        private void CaptureTechnologyEvidence(EngineeringChange change)
        {
            if (!new[] { "to_create", "to_parameters", "to_connect", "to_disconnect", "to_child_create" }.Contains(change.Kind)) return;
            if (change.Kind == "to_connect" && TechnologyConnectionRules.IsArray(change.Payload)) { CaptureTechnologyConnectionEvidence(change); return; }
            // A batch reads every item's object back; the parent's payload holds only items.
            if (change.BatchMembers != null)
            {
                change.TechnologyAfter = new JObject { ["items"] = new JArray(change.BatchMembers.Select((member, index) =>
                {
                    CaptureTechnologyEvidence(member);
                    var row = member.TechnologyAfter ?? new JObject { ["unresolved"] = true };
                    row["index"] = index;
                    return (object)row;
                }).ToArray()) };
                return;
            }
            try
            {
                var plc = SelectPlc(change.Selector);
                var entry = RequiredTechnologyEntry(plc, change.Payload);
                var target = entry.Item;
                var budget = new ScanBudget(500);
                var warnings = new JArray();
                var parameters = new JArray((change.Payload["parameters"] as JObject ?? new JObject()).Properties().Select(property =>
                {
                    var parameter = target.Parameters.Find(property.Name);
                    return parameter == null || !string.Equals(parameter.Name, property.Name, StringComparison.Ordinal)
                        ? new JObject { ["name"] = property.Name, ["unresolved"] = true } : EngineeringParameterInfo(parameter);
                }));
                foreach (var warning in TechnologyParameterWarnings(parameters)) warnings.Add(warning.DeepClone());
                var connections = TechnologyConnections(target, budget, warnings, entry.Path, out var connectionCoverage, new TechnologyReferenceReader(plc.Project, plc.Path));
                change.TechnologyAfter = new JObject { ["name"] = target.Name, ["path"] = entry.Path,
                    ["ownerPath"] = entry.OwnerPath, ["composition"] = entry.Composition,
                    ["typeIdentifier"] = target.OfSystemLibElement, ["version"] = target.OfSystemLibVersion.ToString(),
                    ["requestedParameters"] = parameters, ["parametersComplete"] = TechnologyParametersComplete(parameters),
                    ["hardwareConnections"] = connections, ["hardwareConnectionCoverage"] = connectionCoverage, ["warnings"] = warnings, ["truncated"] = budget.Truncated };
            }
            catch (Exception error) { change.TechnologyAfter = new JObject { ["unresolved"] = true, ["reason"] = error.Message }; }
        }
    }
}
