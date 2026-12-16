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
    internal sealed partial class OpennessSession
    {
        private readonly Dictionary<string, EngineeringChange> _changes = new Dictionary<string, EngineeringChange>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _changeKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        // Per project path: the recovery archive later changes reuse (SessionArchiveRules); filled only with --enable-session-archive.
        private readonly Dictionary<string, SessionArchive> _sessionArchives = new Dictionary<string, SessionArchive>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Set by --enable-session-archive. Off by default: every change_apply writes its own recovery archive.</summary>
        internal bool SessionArchiveReuse { get; set; }
        private static readonly HashSet<string> HardwareWriteAttributes = new HashSet<string>(new[]
        {
            "Name", "Author", "Comment", "InformationText", "PlantDesignation", "LocationIdentifier", "AdditionalInformation",
            "ChannelActivation", "MeasuringType", "MeasuringRange", "InputDelay", "SubstituteValue", "DigitalInputDelay",
            // A PROFINET interface's InterfaceOperatingModes flags: "IoController, IoDevice" makes an S7-1500 CPU an I-device.
            "InterfaceOperatingMode"
        }, StringComparer.Ordinal);
        // What hardware_attributes writes: the reviewed subset plus the device-replacement options of an IO-controller PROFINET
        // interface (PnTopologyRules.ReplacementAttributes). Preservation manifests of the other hardware kinds keep capturing
        // HardwareWriteAttributes only. Declared after HardwareWriteAttributes: static fields of one file initialize in order.
        private static readonly HashSet<string> HardwareAttributeKindWrites = new HashSet<string>(HardwareWriteAttributes.Concat(PnTopologyRules.ReplacementAttributes), StringComparer.Ordinal);
        private static readonly HashSet<string> NetworkWriteAttributes = new HashSet<string>(new[]
        {
            "Address", "SubnetMask", "RouterAddress", "UseRouter", "UseIpProtocol", "IpProtocolSelection",
            "PnDeviceName", "PnDeviceNameAutoGeneration", "PnDeviceNameSetDirectly", "DhcpClientId"
        }, StringComparer.Ordinal);

        private JObject ChangePrepare(JObject args, CapturedStorageQualification capturedStorage = null)
        {
            var project = SelectProject(args);
            EnsureProjectOffline(project);
            RequireNoUnresolvedChange(project, null);
            EvictStalePreparedChanges();
            var kind = ChangeText(args, "kind", 64);
            var payload = args["payload"] as JObject ?? throw new BridgeException("InvalidRequest", "payload must be an object.");
            var id = Guid.NewGuid().ToString("N");
            var directory = Path.Combine(ArtifactDirectory(args), "change-" + id);
            // Old preparations no worker holds can never be applied; remove them (see StaleChangeDirectories for what is kept).
            // Only the Host's own changes directory asks for it; coordinator workspaces read their prepared inner journals later.
            if (args.Value<bool?>("pruneStalePreparations") == true)
                StaleChangeDirectories.Sweep(ArtifactDirectory(args), new HashSet<string>(_changes.Keys, StringComparer.Ordinal), DateTime.UtcNow);
            Directory.CreateDirectory(directory);
            var change = new EngineeringChange
            {
                Id = id, Kind = kind, Payload = (JObject)payload.DeepClone(), Directory = directory,
                ProjectPath = project.Path.FullName, ProjectName = project.Name,
                Selector = new JObject { ["projectName"] = project.Name, ["plcPath"] = args["plcPath"]?.DeepClone(), ["scopePath"] = args["scopePath"]?.DeepClone() },
                State = "preparing", Journal = Path.Combine(directory, "journal.json"),
                PreparedProcessId = _processId, CapturedStorageQualification = capturedStorage, ReuseProjectContent = FingerprintReuse
            };
#if SAFETY_FPARAMETER_DISCOVERY
            if (kind == "safety_fparameter_set" && args.Value<bool?>("fParameterDiscovery") == true) change.Selector["fParameterDiscovery"] = true;
#endif
            if (string.IsNullOrWhiteSpace(change.Selector.Value<string>("plcPath")))
                change.Selector["plcPath"] = ObjectIdentity.PlcPath(payload.Value<string>("scopePath") ?? args.Value<string>("scopePath"))
                    ?? ObjectIdentity.PlcPath(payload.Value<string>("blockPath") ?? payload.Value<string>("typePath") ?? payload.Value<string>("tagTablePath") ?? payload.Value<string>("technologyPath")
                        ?? payload.Value<string>("unitPath") ?? payload.Value<string>("objectPath")
                        ?? (payload["items"] as JArray)?.OfType<JObject>().SelectMany(item => new[] { item["scopePath"], item["tagTablePath"], item["blockPath"], item["typePath"] })
                            .FirstOrDefault(path => path?.Type == JTokenType.String)?.Value<string>());
            try
            {
                using (SharedMutationExclusive("TIA MCP: prepare offline change preview"))
                {
                    change.Preview = PrepareEngineeringMutation(change, project);
                    // Every change that shows safety signatures states that the person reviews and accepts it in TIA.
                    MarkSafetyAcceptance(change.Preview);
                    if (change.Kind == TagTableImportRules.Kind) PrepareScopedTagImport(change);
                    change.BaseFingerprint = MeasureChange(change, "prepare-fingerprint", () => EngineeringFingerprint(change, project));
                }
                change.Preview["changeId"] = id;
                change.Preview["kind"] = kind;
                change.Preview["project"] = ProjectInfo(project);
                change.Preview["isModified"] = project.IsModified;
                // Kept beside the hash-bound preview: it depends on this session's history, not on the requested change.
                change.UnsavedEditsAtPrepare = AssessUnsavedEdits(project, "prepare");
                change.Preview["payload"] = PreviewPayload(change);
                change.Preview["baseFingerprint"] = change.BaseFingerprint;
                change.Preview["fingerprintScope"] = "Project save state; hardware identities and network configuration; exposed software scopes, user-block identities/native fingerprints, type/tag-table metadata and selected mutation attributes. Protected blocks reached through native generated system groups use identity/modified/protection/consistency metadata instead of generated payload checksums; owning PLC safety signatures and runtime-group metadata are included. Unexposed vendor data and generated payload bytes are not covered.";
                if (change.Kind.StartsWith("opcua_", StringComparison.Ordinal)) change.Preview["fingerprintScope"] += " OPC UA kinds additionally cover each PLC's server interface group: user and SIMATIC interface names, enabled state and native modification time, reference namespaces, and role mappings with namespace permissions. Interface and namespace content is covered only through native modification times.";
                if (change.Kind == "hmi_classic_screen_edit") change.Preview["fingerprintScope"] = "Project path, last save time and unsaved-state flag, plus the declared native screen scope. PLC and hardware content is not fingerprinted. " + HmiPreservationRules.ClassicScreenExportNote;
                else if (IsCompileOnlyKind(change.Kind)) change.Preview["fingerprintScope"] = "Exact compiler target identity and project save state. Compiles current source without exporting inconsistent blocks; source content preservation is not claimed.";
                else if (change.Kind == TagTableImportRules.Kind) change.Preview["fingerprintScope"] = TagTableImportRules.Coverage;
                else if (IsHmiChangeKind(change.Kind)) change.Preview["fingerprintScope"] += " HMI engineering additionally requires a complete family-specific native content manifest across discovered project HMI targets; partial HMI export or explorer metadata hashes cannot authorize apply or recovery.";
                if (change.Kind.StartsWith("vci_", StringComparison.Ordinal)) change.Preview["fingerprintScope"] += " VCI kinds additionally cover every workspace group path, each workspace's root, language and library policy, and every mapping's native identity, directory, file name and format. Files below the workspace root are pinned separately by preview.vci.filesSha256 and rechecked before the checkpoint.";
                if (change.Kind.StartsWith("certificate_", StringComparison.Ordinal)) change.Preview["fingerprintScope"] += " Certificate kinds additionally cover the selected local store (certificate Id, subject common name, validity end, private-key presence flag) and every certificate reference read on its device. Certificate bytes and key material are not fingerprinted.";
                if (IsPlcAlarmKind(change.Kind)) change.Preview["fingerprintScope"] += " PLC alarm imports additionally hash a fresh native export of their artifact type for every PLC/software-unit owner, or the project; XLSX document properties are excluded and a nondeterministic export fails closed as StaleRevision.";
                if (change.Kind == "opcua_server_settings_set") change.Preview["fingerprintScope"] += " OPC UA server settings additionally cover every device item's pinned OPC UA server attribute values (server, port, automatic certificate acceptance, purchased license, alarms and conditions).";
                if (change.Kind == "webserver_page_set") change.Preview["fingerprintScope"] += " Web page settings additionally cover every web-capable CPU's WebserverActivate value, system web page flag and web application names, types and default flags.";
                if (change.Kind == "drive_parameter_set" || change.Kind == "drive_telegram_set" || change.Kind == "drive_motor_configure" || change.Kind == "drive_parameter_copy") change.Preview["fingerprintScope"] += " Drive kinds additionally cover the selected drive object's identity (hardware path, driveId, drive object count of its container, order number, firmware and parameter count) and the listed parameter values, the drive object's telegram rows or the data set's motor configuration entries; drive_parameter_copy covers the source and every target drive object, a drive_parameter_set with items every item's drive object and listed parameters.";
                if (change.Kind == "to_copy") change.Preview["fingerprintScope"] += " to_copy additionally covers the connection rows of the source and its children, every DB number in use (blocks of every scope) with its block path, the blocks holding a requested copy name and the technology group paths.";
                if (change.Kind == DriveActivationRules.ActivationKind || change.Kind == DriveActivationRules.FunctionKind) change.Preview["fingerprintScope"] += DriveActivationRules.FingerprintScope(change.Kind);
                if (change.Kind == DriveSafetyChecksumRules.Kind) change.Preview["fingerprintScope"] += DriveSafetyChecksumRules.FingerprintScope;
                if (change.Kind == DeviceGenerationRules.Kind) change.Preview["fingerprintScope"] += DeviceGenerationRules.FingerprintScope;
                if (change.Kind == DriveReplaceRules.Kind) change.Preview["fingerprintScope"] += DriveReplaceRules.FingerprintScope;
                if (change.Kind == DriveAddressBandRules.Kind) change.Preview["fingerprintScope"] += DriveAddressBandRules.FingerprintScope;
                if (change.Kind == DeviceCopyRules.Kind) change.Preview["fingerprintScope"] += " hardware_copy_device additionally covers every device path with its name and head module name and type, every subnet with its IO systems, every device user group path and the number of project-library master copies; the configured-hardware manifest covers every item.";
                if (change.Kind == DriveTechnologyCopyRules.Kind) change.Preview["fingerprintScope"] += " drive_copy_with_technology_objects additionally covers what hardware_copy_device covers, every technology object of the PLC with its connection slots (state and exact addresses) and encoder activation and channel parameters, every Startdrive telegram with its addresses, every DB number in use and the technology group paths.";
                if (change.Kind == "drive_parameter_connect") change.Preview["fingerprintScope"] += " drive_parameter_connect covers, per row, the target and source drive objects' identities, the target's current value (a BICO reference with its source identity) and the source parameter's identity.";
                if (change.Kind == "umac_role_set") change.Preview["fingerprintScope"] += " UMAC role changes additionally cover all custom and system roles with engineering and device function rights, and the role assignments and activation state of project, anonymous and UMC principals.";
                change.Preview["fingerprintCoverage"] = change.FingerprintCoverage?.DeepClone();
                change.Preview["targetScopePath"] = change.ScopePath;
                change.Preview["targetGroupPath"] = change.GroupPath;
                change.Preview["targetNamespace"] = change.Namespace;
                change.Preview["checkpoint"] = "Applying requires checkpointSave=true: current in-memory project edits are saved before a compressed recovery archive is created. No mutation proceeds without that archive.";
                change.Preview["compileAndSave"] = "Apply explicitly chooses compile and save. Save-after-change requires a successful compile. Compile does not validate machine behavior.";
                if (UsesCompileBaseline(change))
                    change.Preview["compileAndSave"] = "Apply explicitly chooses compile and save. With compile=true the same scope compiles before and after the mutation; the change fails on an introduced or worsened error, a changed compile scope or incomplete diagnostics (tag-table imports also fail on new or changed warnings of the imported tables). Unchanged findings may remain and are listed in compile.baselineComparison, as are warnings of other objects that the compile merely reports again (revealed); inspect compilerSucceeded. Compile does not validate machine behavior.";
                change.Preview["backups"] = change.Backups;
                if (args["intent"] is JObject intent)
                {
                    // #220: recorded and hash-bound with the preview; compared, never evaluated.
                    var recorded = IntentRules.Normalize(intent);
                    IntentRules.Compare(recorded, EarlierDecisions(args, change.ProjectPath));
                    if (recorded["conflicts"].HasValues)
                        ((JArray)change.Preview["warnings"]).Add("Confirmed intent conflicts with a decision of an earlier applied change in this project; review intent.conflicts before applying.");
                    change.Preview["intent"] = recorded;
                }
                else if (args["intent"] != null && args["intent"].Type != JTokenType.Null) throw new BridgeException("InvalidRequest", "intent must be an object.");
                change.PreviewHash = ChangeHash(change.Preview.ToString(Formatting.None));
                change.State = "prepared";
                WriteChangeJournal(change);
                _changes.Add(id, change);
                return ChangeView(change);
            }
            catch (Exception ex)
            {
                change.State = "prepare_failed";
                change.Failure = ex.Message;
                change.PrimaryFailure = ex.Message;
                WriteChangeJournal(change);
                // Nothing reads a failed preparation's inputs or backups; only its journal is kept.
                foreach (var pattern in new[] { "before-*.xml", "requested*" })
                    foreach (var file in Directory.EnumerateFiles(directory, pattern))
                        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private JObject ChangeApply(JObject args)
        {
            var change = GetEngineeringChange(args);
            var key = ChangeText(args, "idempotencyKey", 128);
            if (!string.Equals(ChangeText(args, "previewHash", 64), change.PreviewHash, StringComparison.Ordinal))
                throw new BridgeException("PreviewMismatch", "previewHash does not match the prepared content.");
            string existing;
            if (_changeKeys.TryGetValue(key, out existing) && existing != change.Id)
                throw new BridgeException("IdempotencyConflict", "This idempotency key belongs to another change.");
            if (change.IdempotencyKey != null)
            {
                if (change.IdempotencyKey != key) throw new BridgeException("IdempotencyConflict", "The change already has a different idempotency key.");
                if (ChangeMilestoneRules.IsResolvedOutcome(change.State)) return ChangeView(change);
                throw new BridgeException("RecoveryRequired", "This change was already attempted and cannot be retried. Inspect its journal and recover explicitly.", ChangeView(change));
            }
            if (change.State != "prepared") throw new BridgeException("InvalidChangeState", "Only a prepared change can be applied.");
            RequireChangeBool(args, "checkpointSave");
            bool compile = ExplicitChangeBool(args, "compile");
            bool save = ExplicitChangeBool(args, "save");
            if (!compile && IsCompileOnlyKind(change.Kind)) throw new BridgeException("InvalidRequest", "Compilation changes require compile=true.");
            if (!compile && change.Kind == "graphical_typed_edit") throw new BridgeException("InvalidRequest", "Typed graphical edits always require native compilation.");
            if (!compile && change.Kind == "source_upsert" && change.Payload.Value<string>("language")?.ToUpperInvariant() == "SIMATIC_SD") throw new BridgeException("InvalidRequest", "Native graphical document imports require compilation.");
            // The checksum recalculation never compiles: Startdrive drives have no compiler and a project compile would compile the safety program.
            if (compile && change.Kind == DriveSafetyChecksumRules.Kind)
                throw new BridgeException("InvalidRequest", DriveSafetyChecksumRules.Kind + " requires compile=false: Startdrive drive devices have no compiler service and a project compile would compile PLCs and their safety programs. save=true saves the recalculated project.");
            if (save && !compile && change.Kind != DriveSafetyChecksumRules.Kind) throw new BridgeException("InvalidRequest", "Saving applied changes requires compile=true.");
            if (IsHmiChangeKind(change.Kind) && (!compile || !save))
                throw new BridgeException("InvalidRequest", "HMI engineering requires compile=true and save=true; native readback and preservation remain mandatory.");
            if (change.Kind == "db_snapshot_load_actual" && (compile || save))
                throw new BridgeException("InvalidRequest", "Actual-value loads change no project content; use compile=false and save=false so the applied PLCSIM route is never saved.");
            if (change.Kind == "simulation_download_online" && (compile || save))
                throw new BridgeException("InvalidRequest", "The online download compiles the PLC itself before downloading; use compile=false and save=false so the applied PLCSIM route is never saved.");
            if (!compile && change.Kind == "to_create" && change.Payload["parameters"] != null)
                throw new BridgeException("InvalidRequest", "Technology creation with initial parameters requires compile=true.");
            if (!compile && change.Kind == "to_create" && change.Preview.Value<bool?>("firstMotionObject") == true)
                throw new BridgeException("CompileRequired", "The PLC's first motion technology object adds the know-how protected MC_Servo and MC_Interpolator OBs, which stay inconsistent without a compile, " +
                    "so the change could be neither fingerprinted nor restored in place. Apply it with compile=true; an unconnected real axis or encoder does not compile, so create a compilable one first " +
                    "(on an S7-1500, a TO_PositioningAxis with parameters {\"VirtualAxis.Mode\": 1}). Nothing was written.", new JObject { ["typeIdentifier"] = change.Payload["typeIdentifier"].DeepClone() });
            if (!compile && (change.Kind == "vci_synchronize" || change.Kind == "vci_conflict_resolve") && change.Payload.Value<string>("direction") == "WorkspaceToProject")
                throw new BridgeException("InvalidRequest", "Project-ward VCI synchronization changes PLC software and requires compile=true.");
            // network_configure kept its optional compile when it joined the hardware rules; remote-I/O fixtures defer it.
            if (!compile && ((HardwareEngineeringRules.Applies(change.Kind) && change.Kind != "network_configure") || IsPlcAlarmKind(change.Kind) || new[] { "block_rename", "block_delete", "to_delete", "hardware_delete", "type_rename", "type_delete", "tag_set", "tag_delete", "constant_set", "constant_delete", "tag_create", "constant_create", "block_number_set", "block_attributes_set", "instance_db_create", "group_create", "group_rename", "group_delete", "tag_table_create", "tag_table_rename", "tag_table_delete", "graphical_network_patch", "graphical_network_insert", "call_parameter_set", "call_connection_set", "hardware_address_set", "drive_telegram_set", "drive_address_band_move", "connection_create", "connection_delete", "connection_set", "graph_import", "to_connect", "to_disconnect",
                "software_unit_create", "software_unit_relation_set", "software_unit_publication_set", "software_unit_delete", "software_unit_rename", "software_unit_create_from", "webserver_page_set", "webserver_user_pages_generate", "umac_role_set" }.Concat(BlockProtectionKinds).Contains(change.Kind) || change.Kind.StartsWith("opcua_", StringComparison.Ordinal)))
                throw new BridgeException("InvalidRequest", "This engineering operation requires compile=true.");
            // An F-block change compiles every device, so the safety program is compiled and the signatures after are current.
            if (!compile && IsSafetyBlockChange(change)) throw new BridgeException("InvalidRequest", "F-block changes require compile=true: the safety program is compiled with the change, so the safety signatures after the change are current.");
            if (!compile && (change.Kind == FioStatusBlockKind || IsSafetyReviewedChange(change))) throw new BridgeException("InvalidRequest", "Safety changes require compile=true: the safety program is compiled with the change, so the safety signatures after the change are current.");
            if (change.Kind == "cax_import") RequireCaxImportRoute();
            var project = ProjectForChange(change);
            // Reuses the offline proof of this lease's mutation_begin (EnsureAdmittedProjectOffline), then drops it.
            EnsureAdmittedProjectOffline(project, change, "apply");
            _leaseOfflineProject = null;
            using (SharedMutationExclusive("TIA MCP: checkpoint and apply " + change.Kind))
            {
                string currentFingerprint = MeasureChange(change, "stale-revision-fingerprint", () => EngineeringFingerprint(change, project));
                if (currentFingerprint != change.BaseFingerprint)
                    throw new BridgeException("StaleRevision", "Project or affected objects changed since preparation. Prepare a new preview; no write was applied.",
                        new JObject { ["changeId"] = change.Id, ["preparedFingerprint"] = change.BaseFingerprint, ["currentFingerprint"] = currentFingerprint,
                            ["remediation"] = "Call change_prepare again with the same payload; the new preview is bound to the current state." });
                var compileOnlyPlc = change.Kind == "plc_compile" ? SelectPlc(change.Selector) : null;
                if (compileOnlyPlc != null) PlcCompilation.Prepare(change.Payload, change.Selector.Value<string>("plcPath"), compileOnlyPlc.Path, compileOnlyPlc.Software.GetService<ICompilable>());
                else if (IsCompileOnlyKind(change.Kind)) CompileOnlyScope(change, project);
                ValidatePreparedFiles(change);
                ValidateTypedDependencies(change);
                if (change.Kind.StartsWith("vci_", StringComparison.Ordinal)) VciRequireUnchangedFiles(change, project);
                if (change.Kind == "webserver_user_pages_generate") WebSourceUnchanged(change);
                // An unopenable credential must refuse before the checkpoint save, not after it.
                if (change.Preview["credentials"] != null) RequireRoutedCredentials(change);
                EngineeringPaths.ValidateProjectArchivePath(change.Directory, "before.zap21");
                // Another change may have failed after this one was prepared.
                RequireNoUnresolvedChange(project, change.Id);
                change.IdempotencyKey = key;
                _changeKeys[key] = change.Id;
                change.State = "checkpointing";
                // From here the worker saves and changes the project itself; the kept project content is dropped first.
                _projectContent.Clear();
                // True only while this apply holds a safety program login it made itself (SafetyLogin/SafetyLogoff).
                bool safetyLoggedOn = false;
                try
                {
                    // Inside the try: a failed journal write must still end in a resolvable state.
                    WriteChangeJournal(change);
                    // Before the checkpoint save: a refused login leaves the change not_applied, with nothing saved.
                    safetyLoggedOn = SafetyLogin(change);
                    InvalidateHmiObservations();
                    change.UnsavedEditsAtCheckpoint = AssessUnsavedEdits(project, "checkpoint");
                    if (change.Kind == "hmi_classic_screen_edit" || (FingerprintReuse && PlcBaselineReuseRules.Kinds.Contains(change.Kind))) change.SaveStateBeforeCheckpoint = ReadSaveState(project);
                    // Decided before the checkpoint save, which would hide edits made outside the chain. Hardware restores verify the retrieved
                    // project against this change's own before-manifest, so those kinds always write their own. An HMI change whose capture
                    // covers its selected HMI only reuses it and is verified against the chain's first change on that HMI (SessionArchiveRules).
                    _sessionArchives.TryGetValue(change.ProjectPath ?? "", out var sessionArchive);
                    var hmiScope = SelectedHmiScope(change);
                    string ownArchiveBasis = SessionArchiveRules.OwnArchiveBasis(SessionArchiveReuse, change.NeedsOwnArchive || (IsHmiChangeKind(change.Kind) && hmiScope == null) || HardwareEngineeringRules.Applies(change.Kind), sessionArchive,
                        ReadSaveState(project), () => File.Exists(sessionArchive.ArchivePath) && ChangeFileHash(sessionArchive.ArchivePath) == sessionArchive.ArchiveHash, hmiScope);
                    MeasureChange(change, "checkpoint-save", () => { project.Save(); return true; });
                    change.Stages.Add("prechange_project_saved");
                    if (ownArchiveBasis == null)
                    {
                        change.ArchivePath = sessionArchive.ArchivePath;
                        change.ArchiveHash = sessionArchive.ArchiveHash;
                        change.CheckpointArchive = new JObject { ["reused"] = true, ["createdByChangeId"] = sessionArchive.CreatedByChangeId, ["alsoRollsBack"] = new JArray(sessionArchive.ChangeIds) };
                        if (hmiScope != null)
                        {
                            var reference = SessionArchiveRules.HmiRecoveryReference(sessionArchive, hmiScope);
                            change.HmiRecoveryContentHash = reference.BeforeContentHash;
                            change.CheckpointArchive["hmiRecoveryReference"] = new JObject { ["changeId"] = reference.ChangeId, ["contentHash"] = reference.BeforeContentHash,
                                ["note"] = "A retrieval of this archive must show this HMI content: the \"before\" capture of the chain's first change on this HMI target. The in-place screen rollback uses this change's own before-exports." };
                        }
                        change.Stages.Add("recovery_archive_reused");
                    }
                    else
                    {
                        _sessionArchives.Remove(change.ProjectPath ?? "");
                        change.ArchivePath = Path.Combine(change.Directory, "before.zap21");
                        MeasureChange(change, "checkpoint-archive", () => { project.Archive(new DirectoryInfo(change.Directory), "before.zap21", ProjectArchivationMode.Compressed); return true; });
                        if (!File.Exists(change.ArchivePath)) throw new BridgeException("CheckpointFailed", "TIA did not produce the required recovery archive.");
                        change.ArchiveHash = ChangeFileHash(change.ArchivePath);
                        if (SessionArchiveReuse) change.CheckpointArchive = new JObject { ["reused"] = false, ["basis"] = ownArchiveBasis };
                        change.Stages.Add("recovery_archive_created");
                    }
                    change.State = "applying";
                    WriteChangeJournal(change);
                    if (compile && UsesCompileBaseline(change))
                    {
                        // The same scope compiles before and after, so unchanged unrelated findings do not fail the change (#221).
                        string refusal = null;
                        change.CompileBaseline = ReusablePlcBaselineCompile(change, project, out refusal) ?? MeasureChange(change, "baseline-compile", () => CompileEngineeringChange(change, project));
                        if (refusal != null) change.CompileBaseline["reuseRefused"] = refusal;
                        if (change.Kind == TagTableImportRules.Kind) change.TagTableEvidence["baselineCompile"] = change.CompileBaseline;
                        change.Stages.Add(change.Kind == TagTableImportRules.Kind ? "tag_table_baseline_compile_finished"
                            : change.CompileBaseline["reusedFrom"] != null ? "baseline_compile_reused" : "baseline_compile_finished");
                        WriteChangeJournal(change);
                        // Without complete baseline diagnostics only a clean compile can pass; the tag import refuses outright.
                        if (change.Kind == TagTableImportRules.Kind && !CompilationEvidenceRules.IsCompleted(change.CompileBaseline))
                            throw new BridgeException("CompileEvidenceIncomplete", "The baseline compiler did not return complete diagnostics. No tag import was dispatched.");
                    }
                    if (!IsCompileOnlyKind(change.Kind))
                    {
                        long attributeReadbacks = System.Threading.Interlocked.Read(ref _attributeReadbacks);
                        ApplyEngineeringMutation(change, project);
                        change.Stages.Add("mutation_applied");
                        if (System.Threading.Interlocked.Read(ref _attributeReadbacks) != attributeReadbacks) change.Stages.Add("attribute_readback_verified");
                        // Durable stage boundaries tell reconciliation how far an interrupted apply got.
                        WriteChangeJournal(change);
                    }
                    else change.Stages.Add("compile_only_requested");
                    CaptureTechnologyEvidence(change);
                    if (compile)
                    {
                        change.Compilation = CompileEngineeringChange(change, project);
                        // A screen edit's compile after the import that hit the exact path failure gets one retry (ClassicScreenCompileRules.RetriesFinalCompile).
                        if (change.Kind == "hmi_classic_screen_edit" && ClassicScreenCompileRules.RetriesFinalCompile(change.Compilation, change.Stages.Values<string>()))
                            change.Compilation = RetryClassicScreenFinalCompile(change, project);
                        // Every change compile is incremental (G-012): its warnings are never the complete list. Marked before any
                        // check below can fail the change, so a failed outcome carries the mark too.
                        CompilationEvidenceRules.MarkWarningCoverage(change.Compilation);
                        change.Stages.Add("compile_finished");
                        if (compileOnlyPlc != null)
                        {
                            var after = SelectPlc(change.Selector);
                            if (after.Path != compileOnlyPlc.Path || !Equals(after.Software, compileOnlyPlc.Software))
                                throw new BridgeException("CompileScopeChanged", "The selected PLC changed during compilation.");
                        }
                        // Set before the verdict so a failed outcome still reports the compiler result apart from the change state.
                        if (change.Compilation != null)
                        {
                            change.Compilation["compilerSucceeded"] = CompilationEvidenceRules.IsSuccessful(change.Compilation);
                            change.Compilation["unresolvedSymbols"] = UnresolvedSymbolRules.From(change.Compilation);
                            if (change.CompileBaseline != null) change.Compilation["baselineComparison"] = CompileBaselineRules.Compare(change.CompileBaseline, change.Compilation, change.BlockNames.Concat(change.ObjectNames));
                            // Report-only: a cut listing's real total, a cached answer, and for HMI kinds the baseline and the findings by owner.
                            ClassicScreenCompileRules.Annotate(change.Compilation);
                            if (change.HmiEvidence?["baselineCompile"] is JObject hmiBaseline)
                            {
                                change.Compilation["baseline"] = ClassicScreenCompileRules.BaselineSummary(hmiBaseline, change.HmiEvidence["baselineCompileFirstAttempt"] != null);
                                var findingDelta = ClassicScreenCompileRules.FindingDelta(hmiBaseline, change.Compilation, ClassicScreenCompileRules.ScopeOwnerNames(
                                    change.HmiEvidence["preImport"] as JObject ?? change.HmiBeforeManifest, change.Kind == "hmi_classic_screen_edit" ? ClassicScreenCompileRules.EditedScreenNames(change.Payload) : null));
                                if (findingDelta != null) change.Compilation["findingDelta"] = findingDelta;
                            }
                        }
                        // A text-list import or an admitted HMI kind must leave the compiler problems as the compile before the write found them;
                        // a Classic screen edit or tag-table import may also resolve some (HmiEngineeringRules.AllowsResolvedCompileProblems),
                        // and a screen edit that removes the last error may reveal warnings outside its screens (ClassicScreenCompileRules.NoNewProblems).
                        bool resolvedAllowed = HmiEngineeringRules.AllowsResolvedCompileProblems(change.Kind, change.HmiBeforeManifest);
                        JArray unmaskedWarnings = null, cappedTargets = null;
                        bool noNewHmiProblems = resolvedAllowed && ClassicScreenCompileRules.NoNewProblems(change.HmiEvidence["baselineCompile"] as JObject, change.Compilation,
                            change.Kind == "hmi_classic_screen_edit" ? ClassicScreenCompileRules.EditedScreenNames(change.Payload) : null, out unmaskedWarnings, out cappedTargets);
                        if (noNewHmiProblems && unmaskedWarnings.Count > 0) change.Compilation["unmaskedWarnings"] = unmaskedWarnings;
                        // A baseline cut at the compiler's display maximum was judged on counts, not rows; the result must say so.
                        if (noNewHmiProblems && cappedTargets.Count > 0) change.Compilation["cappedVerification"] = cappedTargets;
                        if (resolvedAllowed ? !noNewHmiProblems
                            : change.Kind == "hmi_text_list_import" || HmiEngineeringRules.IsAdmittedKind(change.Kind) ? !HmiTextListImportRules.CompileProblemsUnchanged(change.HmiEvidence["baselineCompile"] as JObject, change.Compilation)
                            : change.Kind == TagTableImportRules.Kind ? change.Compilation?["baselineComparison"]?.Value<bool>("verified") != true
                            : UsesCompileBaseline(change) ? change.Compilation == null || !CompileBaselineRules.Accepts(change.CompileBaseline, change.Compilation, (JObject)change.Compilation["baselineComparison"])
                            : !CompilationEvidenceRules.IsCompleted(change.Compilation))
                        {
                            string unavailable = change.Kind == "hmi_classic_screen_edit" ? ClassicScreenCompileRules.FinalCompileUnavailable(change.Compilation) : null;
                            if (unavailable != null) change.Compilation["compilerUnavailable"] = true;
                            throw new BridgeException(change.Compilation?.Value<int?>("errorCount") == 0 ? "CompileDiagnosticRegression" : "CompileFailed",
                                unavailable ?? "The change failed compiler verification: errors, new/changed warnings, or incomplete diagnostics. "
                                + (change.Kind == "hmi_classic_screen_edit" ? "Verified screen rollback is attempted; inspect the retained outcome." : "Inspect the retained outcome."));
                        }
                    }
                    if (IsHmiChangeKind(change.Kind)) VerifyHmiEngineeringPreservation(change, project);
                    if (change.Kind == "software_unit_create_from") RequireUnrenamedUnitMembers(change);
                    VerifyHardwarePreservation(change, project);
                    if (change.Kind == "source_upsert" && compile) CompareSourceRefresh(change);
                    if (change.Kind == TagTableImportRules.Kind) VerifyScopedTagImport(change);
                    if (new[] { "graphical_typed_edit", "graphical_operand_set", "graphical_network_patch", "graphical_network_insert", "call_parameter_set", "call_connection_set", "graph_import" }.Contains(change.Kind))
                    {
                        // A batch reads back every item's block against that item's own requested XML.
                        var targets = change.BatchMembers ?? new List<EngineeringChange> { change };
                        for (int index = 0; index < targets.Count; index++)
                        {
                            var target = targets[index];
                            var plc = SelectPlc(target.Selector);
                            string readback = Path.Combine(target.Directory, "after-structured-edit.xml");
                            FindBlockByName(plc, target.BlockNames[0], true, target).Item.Export(new FileInfo(readback), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                            var row = new JObject { ["role"] = "structured-edit-readback", ["artifact"] = ChangeArtifact(readback) };
                            if (change.BatchMembers != null) row["index"] = index;
                            change.Readbacks.Add(row);
                            try { EngineeringSources.RequireNativePreservation(EngineeringSources.ReadXml(File.ReadAllText(target.InputPath)), EngineeringSources.ReadXml(File.ReadAllText(readback))); }
                            catch (BridgeException error) when (change.BatchMembers != null) { throw new BridgeException(error.Code, "items[" + index + "]: " + error.Message, error.Details); }
                        }
                        change.Stages.Add("native_preservation_verified");
                    }
                    if (change.Kind == "graphical_typed_edit") VerifyTypedInstanceReadbacks(change);
                    if (change.Kind == "block_import_xml" && compile) ReadBackImportedBlocks(change);
                    if (save) { InvalidateHmiObservations(); MeasureChange(change, "changed-project-save", () => { project.Save(); return true; }); change.Stages.Add("changed_project_saved"); WriteChangeJournal(change); }
                    if (change.Kind == "hmi_classic_screen_edit")
                    {
                        // Opt-in (--enable-fingerprint-reuse): the save writes what the verified "after" capture read, and in every
                        // field apply so far (40 + 6) the two captures were equal, so the after-save capture is taken from it.
                        if (save && FingerprintReuse && change.HmiEvidence["after"] is JObject verifiedAfter) ReuseAfterCaptureAsSaved(change, verifiedAfter);
                        else VerifyHmiEngineeringPreservation(change, project, "after-save");
                    }
                    if (save) ReuseImportAfterCaptureAsSaved(change);
                    if (change.Kind == TagTableImportRules.Kind && save) VerifyScopedTagImport(change);
                    // A generated block can be present right after generation and gone after compile/save (R_TRIG/F_TRIG instance DBs, native probe w9p).
                    // A batch verifies each item in its own group.
                    if (change.Kind == "source_upsert")
                    {
                        foreach (var target in change.BatchMembers ?? new List<EngineeringChange> { change })
                            try { VerifyExpectedBlocksExist(target, SelectPlc(change.Selector)); }
                            catch (BridgeException error) when (target.BatchIndex is int index) { throw new BridgeException(error.Code, "items[" + index + "]: " + error.Message, error.Details); }
                        change.Stages.Add("source_blocks_verified_after_save");
                    }
                    if (change.Kind == "certificate_create") { VerifyCreatedCertificateAfterSave(change, project); change.Stages.Add("certificate_verified_after_save"); }
                    if (change.Kind == "instance_db_create") { VerifyInstanceDb(change, SelectPlc(change.Selector)); change.Stages.Add("instance_db_verified_after_save"); }
                    // A batch is read back item by item again after compile and save.
                    if (change.TagBatchTablePaths != null) { VerifyTagBatch(change, save ? "after-save" : "after-compile"); change.Stages.Add("tag_batch_verified_after_" + (save ? "save" : "compile")); }
                    // The login state is part of the safety state and the fingerprint, so a login this apply made ends before both are read.
                    SafetyLogoff(change, ref safetyLoggedOn);
                    if (IsSafetyBlockChange(change) || change.Kind == "plc_compile" || change.Kind == "safety_fparameter_set" || change.Kind == "safety_drive_tags" || change.Preview?["safetyTagRename"] != null || change.Preview?["safetyBefore"] != null) change.SafetyAfter = ReadSafety(SelectPlc(change.Selector).Software);
                    if (IsSafetyBlockChange(change) || IsSafetyReviewedChange(change)) WriteSafetyReview(change);
                    change.AfterFingerprint = change.Kind == "hmi_classic_screen_edit"
                        ? ClassicScreenCapturedFingerprint(change, project, change.HmiEvidence["after-save"] as JObject)
                        : MeasureChange(change, "after-fingerprint", () => EngineeringFingerprint(change, project, incremental: PlcBaselineReuseRules.Kinds.Contains(change.Kind) && !IsSafetyBlockChange(change)));
                    change.AdmittedProjectContent = null;
                    change.State = "applied";
                    change.AppliedHmiSessionGeneration = _hmiSessionGeneration;
                    if (save) KeepAppliedClassicCapture(change, project);
                    if (SessionArchiveReuse)
                    {
                        // Only an applied and saved change continues the chain, and the next change reuses it only from exactly this saved state.
                        // The coordinator's archive lies in its workspace and is the component's checkpoint: it starts no chain.
                        var left = save && !change.NeedsOwnArchive ? ReadSaveState(project) : null;
                        if (left?.Saved == true)
                        {
                            if (ownArchiveBasis != null) _sessionArchives[change.ProjectPath] = sessionArchive = new SessionArchive(change.ArchivePath, change.ArchiveHash, change.Id);
                            sessionArchive.ChangeIds.Add(change.Id);
                            sessionArchive.Left = left;
                            SessionArchiveRules.RecordHmiScope(sessionArchive, hmiScope);
                        }
                        else _sessionArchives.Remove(change.ProjectPath ?? "");
                    }
                    RecordToolLeftSaveState(project, "change_apply", change.Id, change.Kind);
                    WriteChangeJournal(change);
                }
                catch (Exception ex)
                {
                    SafetyLogoff(change, ref safetyLoggedOn);
                    _sessionArchives.Remove(change.ProjectPath ?? "");
                    // A failed change keeps its own copy of a shared archive, so archive retention of the first change cannot take its recovery.
                    if (change.CheckpointArchive?.Value<bool>("reused") == true && change.State != "checkpointing") CopySharedArchive(change);
                    // Until the state leaves checkpointing only the project save and the archive ran; nothing was mutated.
                    bool mutationReached = change.State != "checkpointing";
                    change.State = mutationReached ? "recovery_required" : "not_applied";
                    change.Failure = ex.Message;
                    change.PrimaryFailure = ex.Message;
                    // The failure's own evidence (for example the rows a preservation check found changed) is journaled with the change.
                    if ((ex as BridgeException)?.Details is JObject details) change.Readbacks.Add(new JObject { ["role"] = "failure-details", ["details"] = details.DeepClone() });
                    else change.Readbacks.Add(new JObject { ["role"] = "native-exception", ["chain"] = NativeFailureText.Chain(ex) });
                    CaptureTechnologyEvidence(change);
                    if (mutationReached) RecoverFailedClassicScreen(change, project);
                    if (mutationReached) RecoverFailedClassicTagTableImport(change, project);
                    if (mutationReached) RollBackRefusedBatchImport(change);
                    if (mutationReached) VerifyRefusedBlockImport(change);
                    if (change.State != "rolled_back" && change.State != "not_applied")
                        try { change.AfterFingerprint = EngineeringFingerprint(change, project); }
                        // The primary failure is reported either way; the journal names why no after-fingerprint was recorded.
                        catch (Exception fingerprint) { change.Readbacks.Add(new JObject { ["role"] = "after-fingerprint-failure", ["chain"] = NativeFailureText.Chain(fingerprint) }); }
                    else { change.AttributeTarget = null; change.TagBatchTargets = null; change.BatchMembers = null; }
                    change.AdmittedProjectContent = null;
                    change.Stages.Add("change_finished_with_failure");
                    // Once the checkpoint saved, the project's unsaved state is what this change and its rollback left.
                    if (change.Stages.Any(stage => (string)stage == "prechange_project_saved")) RecordToolLeftSaveState(project, "change_apply", change.Id, change.Kind);
                    WriteChangeJournal(change);
                    throw new BridgeException((ex as BridgeException)?.Code ?? "EngineeringError", ex.Message, ChangeView(change));
                }
            }
            // The decision log records the applied change but is not part of it: a failed append must not undo "applied".
            // A read-only log, or a directory in its place, raises UnauthorizedAccessException rather than IOException.
            try { RecordAppliedDecisions(change); }
            catch (Exception ex) when (IntentRules.IsLogWriteFailure(ex))
            {
                change.Readbacks.Add(new JObject { ["role"] = "intent-log-write-failure", ["message"] = ex.Message });
                try { WriteChangeJournal(change); } catch (Exception journal) when (IntentRules.IsLogWriteFailure(journal)) { /* The applied journal is already durable. */ }
            }
            return ChangeView(change);
        }

        // The capture scope of an HMI change that may share the session archive: a Classic screen edit (screens, templates and pop-ups of
        // the selected HMI) or a Classic tag-table import under the tag-tables-only policy. Every other HMI capture spans all HMI targets
        // of the project, which another chained change could have changed, so those kinds write their own archive (null).
        private static HmiScope SelectedHmiScope(EngineeringChange change)
        {
            string policy = change.HmiBeforeManifest?.Value<string>("scopePolicy");
            bool selected = change.Kind == "hmi_classic_screen_edit" && policy == HmiPreservationRules.ClassicScreenPolicy
                || change.Kind == ClassicImportReuseRules.Kind && policy == HmiPreservationRules.ClassicTagTablesOnlyPolicy;
            return selected ? new HmiScope(change.Id, change.Payload?["target"]?.Value<string>("hmiPath"), change.Kind, policy, change.HmiBeforeManifest.Value<string>("contentHash")) : null;
        }

        private static void CopySharedArchive(EngineeringChange change)
        {
            string own = Path.Combine(change.Directory, "before.zap21");
            try
            {
                File.Copy(change.ArchivePath, own);
                if (ChangeFileHash(own) != change.ArchiveHash) throw new IOException("The copied archive's hash differs.");
                change.CheckpointArchive["copiedFrom"] = change.ArchivePath;
                change.ArchivePath = own;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // The shared archive stays the recorded one; the journal says why there is no copy.
                change.CheckpointArchive["copyFailure"] = error.Message;
                try { File.Delete(own); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private JObject ChangeStatus(JObject args)
        {
            string id = ChangeText(args, "changeId", 64);
            if (ChangeIdRules.IsPrefix(id)) id = ChangeIdRules.Resolve(id, _changes.Keys.Concat(SavedChangeIds(args.Value<string>("artifactDirectory"), id)).ToList());
            if (_changes.TryGetValue(id, out var change)) return ChangeView(change, args.Value<bool?>("includeDetails") == true);
            if (!Guid.TryParseExact(id, "N", out _)) throw new BridgeException("InvalidRequest", "Persisted changeId must be a 32-character GUID.");
            string directory = ChangeText(args, "artifactDirectory", 4096);
            if (!Path.IsPathRooted(directory)) throw new BridgeException("InvalidRequest", "artifactDirectory must be absolute.");
            string journal = Path.Combine(Path.GetFullPath(directory), "change-" + id, "journal.json");
            if (!File.Exists(journal)) throw new BridgeException("ChangeNotFound", "No saved journal exists for this changeId.");
            if (new FileInfo(journal).Length > 64 * 1024 * 1024) throw new BridgeException("ResponseTooLarge", "Journal exceeds 64 MiB.");
            var data = JObject.Parse(File.ReadAllText(journal));
            if (data.Value<string>("kind") != "hmi_classic_screen_edit" && new FileInfo(journal).Length > 8 * 1024 * 1024)
                throw new BridgeException("ResponseTooLarge", "Non-screen journal exceeds 8 MiB.");
            var result = Envelope();
            result["changeId"] = id; result["journal"] = data; result["journalPath"] = journal;
            result["recoveredFromDisk"] = true; result["automaticRetryAllowed"] = false;
            // The same milestones (and a readback difference) as a live change; none for a step the journal shows in flight.
            if (ChangeMilestoneRules.FromJournal(data) is JObject progress) result["progress"] = progress;
            result["note"] = "Journal records the last durable observation. A crashed applying/checkpointing state has an uncertain outcome and must not be replayed.";
            return data.Value<string>("kind") == "hmi_classic_screen_edit" && args.Value<bool?>("includeDetails") != true ? ClassicScreenReceipts.Compact(result) : result;
        }

        // The ids of saved journals whose directory name starts with change-<prefix>; the prefix is hex only (ChangeIdRules.IsPrefix).
        private static IEnumerable<string> SavedChangeIds(string directory, string prefix)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory) || !Directory.Exists(directory)) return Enumerable.Empty<string>();
            return Directory.EnumerateDirectories(Path.GetFullPath(directory), "change-" + prefix + "*")
                .Select(path => Path.GetFileName(path).Substring("change-".Length))
                .Where(id => File.Exists(Path.Combine(directory, "change-" + id, "journal.json")));
        }

        private JObject ChangeRestore(JObject args)
        {
            var change = GetEngineeringChange(args);
            if (ChangeMilestoneRules.RestoreAlreadyDone(change.State, ChangeText(args, "previewHash", 64), change.PreviewHash)) return ChangeView(change);
            // A refused block import that could not be read back when it failed is read back now; equal targets end it not_applied
            // and release the project, also in an attached instance. Otherwise an owned instance goes on to the archive retrieval.
            string refusedImport = ChangeMilestoneRules.RefusedImportRestoreRoute(change.State, HasInPlaceRecheck(change), change.Stages);
            if (refusedImport == "readback") return ChangeView(change);
            if (refusedImport == "recheck")
            {
                var checkedProject = ProjectForChange(change);
                bool modifiedBefore;
                try { modifiedBefore = checkedProject.IsModified; }
                catch (Exception error) when (!(error is OutOfMemoryException)) { modifiedBefore = true; }
                VerifyRefusedBlockImport(change);
                RecheckClassicTagTableImport(change);
                // An export can leave a saved project modified; the next checkpoint must count that as this tool's.
                RecordIfThisReadModified(checkedProject, modifiedBefore, "change_restore");
                WriteChangeJournal(change);
                // A tag-table recheck may also find the prepared document in place: applied, not saved by this change.
                if (change.State != "recovery_required" || !_ownsPortal)
                    return change.State != "recovery_required" ? ChangeView(change) : throw new BridgeException("RecoveryRequired",
                        IsClassicTagTableImport(change)
                            ? "The tag tables could not be shown equal to the before capture or, apart from the target, to the prepared document (see the hmi-recheck-unverified readback). Import the retained before-export of the target table again by hand, or recover from the checkpoint archive, then call change_restore once more."
                            : "The targets of the refused import could not be shown unchanged (see the refused-import-unverified readback). Retry once TIA releases the project, or recover manually from the checkpoint archive.", ChangeView(change));
            }
            // A scoped fingerprint never authorizes replacing the whole project; only the imported tables are restored.
            if (change.Kind == TagTableImportRules.Kind) return RestoreScopedTagImport(change, args);
            if (change.FingerprintCoverage?["inconsistentBlocksMetadataOnly"] is JArray bystanders && bystanders.Count > 0)
                throw new BridgeException("ScopedRecoveryRequired", "Unrelated inconsistent blocks were covered by metadata only, so this change cannot authorize replacing the whole project. Use the retained archive for explicit manual recovery; nothing was saved or closed.",
                    new JObject { ["inconsistentBlocksMetadataOnly"] = bystanders.DeepClone(), ["recoveryArchive"] = change.ArchivePath });
            ChangeMilestoneRules.RequireRestorable(change.State, _ownsPortal,
                () => !string.IsNullOrEmpty(change.ArchivePath) && File.Exists(change.ArchivePath) && ChangeFileHash(change.ArchivePath) == change.ArchiveHash, () => ChangeView(change));
            // A change applied later on the same session archive would be discarded too; only the newest change of a chain restores it.
            var laterOnArchive = _changes.Values.Where(other => (other.State == "applied" || other.State == "recovery_required")
                && other.CheckpointArchive?["alsoRollsBack"] is JArray earlier && earlier.Values<string>().Contains(change.Id)).Select(other => other.Id).ToList();
            if (laterOnArchive.Count > 0)
                throw new BridgeException("StaleRevision", "Later changes were applied on this change's recovery archive; restoring it would discard them too. Restore the newest of them, which rolls back the whole chain.",
                    new JObject { ["laterChangesOnArchive"] = new JArray(laterOnArchive) });
            var project = ProjectForChange(change);
            EnsureProjectOffline(project);
            if (change.AfterFingerprint == null || EngineeringFingerprint(change, project) != change.AfterFingerprint)
                throw new BridgeException("StaleRevision", "Current state differs from the recorded outcome; automatic recovery would discard unreviewed edits.");
            // TIA limits the retrieved project directory to 143 characters. Check the
            // complete projected path before saving or closing the current project.
            string afterName = EngineeringPaths.NewRecoveryArchiveName(change.Directory);
            var recoveryDirectory = SharedMutationPlannedDestination("projectRecovery", () => EngineeringPaths.NewRecoveryDirectory(ArtifactDirectory(args), project.Name));
            Directory.CreateDirectory(recoveryDirectory);
            bool wasScratchProject = _scratchProject != null && project.Equals(_scratchProject);
            change.RecoveryDirectory = recoveryDirectory;
            _projectContent.Clear();
            _sessionArchives.Remove(change.ProjectPath ?? "");
            change.State = "restoring";
            WriteChangeJournal(change);
            try
            {
                // Preserve the failed/applied state before closing only our owned project.
                using (SharedMutationExclusive("TIA MCP: preserve current state for recovery"))
                {
                    if (EngineeringFingerprint(change, project) != change.AfterFingerprint)
                        throw new BridgeException("StaleRevision", "Project changed while recovery was acquiring exclusive access; no project was closed.");
                    project.Save();
                    change.Stages.Add("pre_recovery_project_saved");
                    project.Archive(new DirectoryInfo(change.Directory), afterName, ProjectArchivationMode.Compressed);
                    change.RecoveryPreviousArchive = Path.Combine(change.Directory, afterName);
                    change.Stages.Add("pre_recovery_archive_created");
                    WriteChangeJournal(change);
                }
                project.Close();
                _scratchProject = null;
                change.Stages.Add("previous_project_closed");
                WriteChangeJournal(change);
                var restored = _portal.Projects.Retrieve(new FileInfo(change.ArchivePath), new DirectoryInfo(recoveryDirectory));
                if (wasScratchProject) _scratchProject = restored;
                change.RecoveredProject = ProjectInfo(restored);
                if (OpcUaPayloadFields.ContainsKey(change.Kind)) _opcUaRoleCacheProcess = _processId;
                if (IsHmiChangeKind(change.Kind)) VerifyHmiEngineeringRecovery(change, restored);
                VerifyHardwareRecovery(change, restored);
                change.State = "restored";
                change.AttributeTarget = null;
                change.TagBatchTargets = null;
                change.BatchMembers = null;
                change.Stages.Add("checkpoint_retrieved_to_new_directory");
                WriteChangeJournal(change);
                return ChangeView(change);
            }
            catch (Exception ex)
            {
                change.State = "recovery_required";
                change.RecoveryFailure = "Archive recovery did not complete: " + ex.Message;
                WriteChangeJournal(change);
                throw new BridgeException("RecoveryRequired", change.RecoveryFailure, ChangeView(change));
            }
        }

        private static readonly string[] PersistedTextFields = { "xml", "source" };
        // Source/XML persisted as the prepared input file appears in the preview by length and hash only; the hash binds the preview to the content.
        private static JObject PreviewPayload(EngineeringChange change)
        {
            var payload = (JObject)change.Payload.DeepClone();
            // A source or block XML batch's items carry their own text, each persisted as that item's prepared input: by length and hash too.
            if ((change.Kind == "source_upsert" || change.Kind == "block_import_xml") && change.BatchMembers != null && payload["items"] is JArray items)
                foreach (var item in items.OfType<JObject>()) HashPersistedText(item);
            // A Classic screen reconciliation re-reads its exact request from the journal preview.
            if (change.InputPath == null || change.Kind == "hmi_classic_screen_edit") return payload;
            HashPersistedText(payload);
            return payload;
        }

        private static void HashPersistedText(JObject payload)
        {
            foreach (var name in PersistedTextFields)
                if (payload[name]?.Type == JTokenType.String)
                {
                    var bytes = Encoding.UTF8.GetBytes(payload.Value<string>(name));
                    using (var sha = SHA256.Create())
                        payload[name] = new JObject { ["bytes"] = bytes.Length, ["sha256"] = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() };
                }
        }

        // A prepared change nobody applied would otherwise live until detach. Past the TTL or the count the worker drops it; its journal stays
        // on disk, and applying it then answers ChangeNotFound, as after a detach.
        private void EvictStalePreparedChanges()
        {
            foreach (var id in PreparedChangeEviction.Select(_changes.Values.Select(change => (change.Id, change.State, change.PreparedUtc)), DateTime.UtcNow, PreparedChangeEviction.Ttl, PreparedChangeEviction.MaxPrepared))
                _changes.Remove(id);
            foreach (var key in _changeKeys.Where(p => !_changes.ContainsKey(p.Value)).Select(p => p.Key).ToList()) _changeKeys.Remove(key);
        }

        // Called on detach. Unresolved changes stay: if the same TIA process is attached again they still block a checkpoint save.
        // The rest stay readable from their journals through change_status.
        private void ReleaseResolvedChanges()
        {
            foreach (var id in _changes.Where(p => !ChangeMilestoneRules.IsUnresolved(p.Value.State)).Select(p => p.Key).ToList()) _changes.Remove(id);
            foreach (var key in _changeKeys.Where(p => !_changes.ContainsKey(p.Value)).Select(p => p.Key).ToList()) _changeKeys.Remove(key);
        }

        private EngineeringChange GetEngineeringChange(JObject args)
        {
            string id = ChangeText(args, "changeId", 64);
            if (!_changes.TryGetValue(id, out var change)) throw new BridgeException("ChangeNotFound", "Unknown changeId in this worker session. Saved journal files remain available after disconnect.");
            return change;
        }

        // A checkpoint save would persist an unresolved change's unsaved edits and make it unrestorable. Only the TIA process
        // that prepared it can still hold them; a new process starts from the saved files.
        private void RequireNoUnresolvedChange(Project project, string exceptId)
        {
            var unresolved = _changes.Values.FirstOrDefault(x => x.Id != exceptId && x.PreparedProcessId == _processId &&
                string.Equals(x.ProjectPath, project.Path.FullName, StringComparison.OrdinalIgnoreCase) &&
                ChangeMilestoneRules.IsUnresolved(x.State));
            if (unresolved != null)
                throw new BridgeException("RecoveryRequired", "Change " + unresolved.Id + " on this project is " + unresolved.State +
                    ". Inspect change_status and the retained recovery evidence before another edit. For recovery_required, change_restore can recover the archive in a worker-owned instance. Do not restart merely to clear an unverified change.", ChangeView(unresolved));
        }

        private Project ProjectForChange(EngineeringChange change)
        {
            ChangeMilestoneRules.RequireSameAttachment(change.PreparedProcessId, _processId);
            var project = SelectProject(change.Selector);
            ChangeMilestoneRules.RequireSameProject(project.Path.FullName, change.ProjectPath);
            return project;
        }

        private static void ValidatePreparedFiles(EngineeringChange change)
        {
            foreach (var member in change.HmiScreenMembers) ValidatePreparedFiles(member);
            // Batch items keep their own requested files (structured edits); each must be unchanged since its preview.
            if (change.BatchMembers != null) foreach (var member in change.BatchMembers) ValidatePreparedFiles(member);
            if (change.InputPath != null && (!File.Exists(change.InputPath) || ChangeFileHash(change.InputPath) != change.InputHash))
                throw new BridgeException("ArtifactChanged", "Prepared import/source artifact changed after preview.");
            if (change.TagTableEvidence?["before"] is JArray tables)
                foreach (var table in tables)
                {
                    var artifact = table["artifact"];
                    string file = artifact.Value<string>("path");
                    if (!File.Exists(file) || ChangeFileHash(file) != artifact.Value<string>("sha256"))
                        throw new BridgeException("ArtifactChanged", "Captured tag-table preservation evidence changed after preview.");
                }
            // A text-list import reads its TextLibrary file next to the configuration file; a SIMATIC SD import its .s7res.
            foreach (var file in change.Backups.OfType<JObject>().Where(b => b.Value<string>("role") == "hmi-text-list-candidate-library" || b.Value<string>("role") == "simatic-sd-resources").Select(b => (JObject)b["artifact"]))
                if (!File.Exists(file.Value<string>("path")) || ChangeFileHash(file.Value<string>("path")) != file.Value<string>("sha256"))
                    throw new BridgeException("ArtifactChanged", "Prepared companion file (TextLibrary candidate or .s7res) changed after preview.");
        }

        private JObject ChangeView(EngineeringChange change, bool includeDetails = false)
        {
            var view = Envelope();
            view["changeId"] = change.Id; view["state"] = change.State; view["previewHash"] = change.PreviewHash;
            view["preview"] = change.Preview?.DeepClone(); view["journalPath"] = change.Journal;
            view["stages"] = change.Stages.DeepClone(); view["compile"] = change.Compilation?.DeepClone();
            view["failure"] = change.Failure; view["afterFingerprint"] = change.AfterFingerprint;
            view["fingerprintCoverage"] = change.FingerprintCoverage?.DeepClone();
            view["primaryFailure"] = change.PrimaryFailure; view["recoveryFailure"] = change.RecoveryFailure;
            view["recoveryDirectory"] = change.RecoveryDirectory;
            view["recoveryArchive"] = change.ArchivePath;
            view["recoveryArchiveSha256"] = change.ArchiveHash;
            if (change.CheckpointArchive != null) view["checkpointArchive"] = change.CheckpointArchive.DeepClone();
            view["previousStateArchive"] = change.RecoveryPreviousArchive;
            view["recoveredProject"] = change.RecoveredProject?.DeepClone();
            view["safetyAfter"] = change.SafetyAfter?.DeepClone();
            if (IsSafetyBlockChange(change) || IsSafetyReviewedChange(change)) view["safetyReview"] = SafetyReviewView(change);
            if (change.Preview?["safetyAcceptance"] != null) view["safetyAcceptance"] = change.Preview["safetyAcceptance"].DeepClone();
            view["technologyAfter"] = change.TechnologyAfter?.DeepClone();
            view["readbacks"] = change.Readbacks.DeepClone();
            view["hmiEvidence"] = change.HmiEvidence?.DeepClone();
            if (change.TagTableEvidence != null) view["tagTableEvidence"] = change.TagTableEvidence.DeepClone();
            if (change.CompileBaseline != null) view["compileBaseline"] = change.CompileBaseline.DeepClone();
            if (change.Kind == "graphical_typed_edit") view["typedQualification"] = TypedChangeQualification(change);
            view["scratchSecurity"] = change.ScratchSecurity?.DeepClone();
            view["automaticRetryAllowed"] = false;
            view["phaseTimings"] = change.PhaseTimings.DeepClone();
            if (change.BatchProgress != null) view["batchProgress"] = change.BatchProgress.DeepClone();
            view["fingerprintContent"] = FingerprintContentView(change);
            view["progressPath"] = Path.Combine(change.Directory, "progress.json");
            view["progress"] = ChangeMilestoneRules.From(change.State, change.Stages, change.Compilation, change.Readbacks);
            view["projectSave"] = ProjectSaveView(change, (JObject)view["progress"]);
            return change.Kind == "hmi_classic_screen_edit" && !includeDetails ? ClassicScreenReceipts.Compact(view) : view;
        }

        // preview.isModified is fixed at change_prepare (the preview is hash-bound); this says what apply saved since.
        // Read from the progress milestones (checkpointSaved, saved), so every kind's save stages count the same way there and here.
        // unsavedEditsNotByThisTool is the latest UnsavedEditRules assessment: right before the checkpoint save once apply reached it, else at prepare.
        private static JObject ProjectSaveView(EngineeringChange change, JObject progress)
        {
            string Milestone(string name) => (progress?["milestones"] as JArray)?.OfType<JObject>().FirstOrDefault(m => m.Value<string>("milestone") == name)?.Value<string>("status");
            return new JObject {
                ["isModifiedAtPrepare"] = change.Preview?["isModified"]?.DeepClone(),
                ["savedBeforeApply"] = Milestone("checkpointSaved") == "done",
                ["savedAfterApply"] = Milestone("saved") == "done",
                ["unsavedEditsNotByThisTool"] = (change.UnsavedEditsAtCheckpoint ?? change.UnsavedEditsAtPrepare)?["unsavedEditsNotByThisTool"]?.DeepClone(),
                ["unsavedEdits"] = UnsavedEditsView(change),
                ["note"] = "preview.isModified is the state at change_prepare. savedBeforeApply is the checkpointSave of change_apply, which writes the in-memory edits before its recovery archive; savedAfterApply is its final save. unsavedEditsNotByThisTool true: that checkpoint saves (or saved) edits this tool did not make; null: undetermined, see unsavedEdits." };
        }

        private static JObject UnsavedEditsView(EngineeringChange change) => change.UnsavedEditsAtPrepare == null && change.UnsavedEditsAtCheckpoint == null ? null
            : new JObject { ["signal"] = UnsavedEditRules.Signal, ["atPrepare"] = change.UnsavedEditsAtPrepare?.DeepClone(), ["atCheckpoint"] = change.UnsavedEditsAtCheckpoint?.DeepClone() };

        // How often this change's fingerprints read the whole project and how often they reused the last read of the same saved state.
        private static JObject FingerprintContentView(EngineeringChange change)
        {
            var view = new JObject { ["fullReads"] = change.ProjectContentReads, ["reusedForSavedState"] = change.ProjectContentReuses, ["fullReadReasons"] = new JArray(change.ProjectContentMisses),
                ["nativeFingerprintMilliseconds"] = change.NativeFingerprintMilliseconds };
            if (change.IncrementalFingerprint != null) view["incrementalAfterFingerprint"] = change.IncrementalFingerprint.DeepClone();
            return view;
        }

        private static string DecisionLog(string changesDirectory) => Path.Combine(changesDirectory, "intent-decisions.jsonl");

        private IEnumerable<JObject> EarlierDecisions(JObject args, string projectPath)
        {
            string log = DecisionLog(ArtifactDirectory(args));
            if (!File.Exists(log)) return Enumerable.Empty<JObject>();
            return IntentRules.DecisionsOf(File.ReadAllLines(log), projectPath);
        }

        // Only decisions of applied changes become the project's confirmed record.
        private static void RecordAppliedDecisions(EngineeringChange change)
        {
            if (!(change.Preview?["intent"]?["decisions"] is JArray decisions) || decisions.Count == 0) return;
            File.AppendAllLines(DecisionLog(Path.GetDirectoryName(change.Directory)), decisions.OfType<JObject>().Select(d => IntentRules.Line(change.ProjectPath, change.Id, d)));
        }

        private static void WriteChangeJournal(EngineeringChange change)
        {
            var data = new JObject { ["changeId"] = change.Id, ["kind"] = change.Kind, ["state"] = change.State,
                ["updatedAtUtc"] = DateTime.UtcNow.ToString("O"), ["projectPath"] = change.ProjectPath,
                ["previewHash"] = change.PreviewHash, ["baseFingerprint"] = change.BaseFingerprint, ["afterFingerprint"] = change.AfterFingerprint,
                ["unsavedEdits"] = UnsavedEditsView(change),
                ["fingerprintCoverage"] = change.FingerprintCoverage?.DeepClone(),
                ["preview"] = change.Preview?.DeepClone(), ["idempotencyKey"] = change.IdempotencyKey,
                ["recoveryArchive"] = change.ArchivePath, ["recoveryArchiveSha256"] = change.ArchiveHash, ["checkpointArchive"] = change.CheckpointArchive?.DeepClone(),
                ["previousStateArchive"] = change.RecoveryPreviousArchive, ["stages"] = change.Stages.DeepClone(),
                ["readbacks"] = change.Readbacks.DeepClone(),
                ["hmiEvidence"] = change.HmiEvidence?.DeepClone(),
                ["tagTableEvidence"] = change.TagTableEvidence?.DeepClone(),
                ["compileBaseline"] = change.CompileBaseline?.DeepClone(),
                ["typedQualification"] = change.Kind == "graphical_typed_edit" ? TypedChangeQualification(change) : null,
                ["compile"] = change.Compilation?.DeepClone(), ["failure"] = change.Failure,
                ["primaryFailure"] = change.PrimaryFailure, ["recoveryFailure"] = change.RecoveryFailure,
                ["recoveryDirectory"] = change.RecoveryDirectory, ["recoveredProject"] = change.RecoveredProject?.DeepClone(),
                ["scratchSecurity"] = change.ScratchSecurity?.DeepClone(), ["safetyAfter"] = change.SafetyAfter?.DeepClone(), ["technologyAfter"] = change.TechnologyAfter?.DeepClone() };
            var temporary = change.Journal + ".new";
            data["phaseTimings"] = change.PhaseTimings.DeepClone();
            data["fingerprintContent"] = FingerprintContentView(change);
            File.WriteAllText(temporary, data.ToString(Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(change.Journal)) TiaMcp.Core.JournalFileReplacement.Replace(temporary, change.Journal); else File.Move(temporary, change.Journal);
            // A completed phase can precede the terminal state transition. Refresh
            // diagnostic progress after every journal commit, so progress.json carries the current state, terminal states included.
            try { SaveChangeProgress(change); } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { /* The durable journal remains authoritative. */ }
        }

        private sealed class EngineeringChange
        {
            internal readonly JArray PhaseTimings = new JArray();
            internal readonly List<EngineeringChange> HmiScreenMembers = new List<EngineeringChange>();
            internal bool HmiScreenTouched;
            internal readonly JArray TypedDependencies = new JArray();
            internal readonly JArray TypedInstanceCreations = new JArray();
            internal CapturedStorageQualification CapturedStorageQualification;
            internal JArray Readbacks = new JArray();
            internal string Id, Kind, Directory, Journal, State, ProjectPath, ProjectName, PreviewHash, BaseFingerprint, AfterFingerprint;
            internal string InputPath, InputHash, ArchivePath, ArchiveHash, IdempotencyKey, Failure, RecoveryPreviousArchive;
            internal string PrimaryFailure, RecoveryFailure, RecoveryDirectory, ScopePath, GroupPath, Namespace;
            // The resolved technology object a to_* edit targets (PrepareTechnologyEdit); a batch keys its distinct-target rule on it.
            internal string TechnologyPath;
            internal int? PreparedProcessId;
            internal DateTime PreparedUtc = DateTime.UtcNow;
            internal JObject Selector, Payload, Preview, Compilation, RecoveredProject, SafetyAfter, ScratchSecurity, TechnologyAfter, FingerprintCoverage;
            internal JObject HmiEvidence, HmiBeforeManifest, TagTableEvidence, CompileBaseline;
            // UnsavedEditRules assessments at change_prepare and right before the checkpoint save; outside the hash-bound preview.
            internal JObject UnsavedEditsAtPrepare, UnsavedEditsAtCheckpoint;
            // --enable-session-archive: whether the checkpoint reused the session archive, why not, and which earlier changes a restore also rolls back.
            internal JObject CheckpointArchive;
            // The component coordinator's typed step: its archive is the component's initial checkpoint and must be its own.
            internal bool NeedsOwnArchive;
            internal JArray HardwareBeforeManifest;
            internal string[] BlockNames = Array.Empty<string>();
            internal string[] ObjectNames = Array.Empty<string>();
            // source_upsert targets that were inconsistent at preparation: backed up as generated source, fingerprinted by metadata.
            internal HashSet<string> GeneratedSourceTargets;
            internal readonly JArray Backups = new JArray();
            internal readonly JArray Stages = new JArray();
            internal IEngineeringObject AttributeTarget;
            // tag_set with payload.items: the resolved table path per item, and the tags whose requested attributes the fingerprint covers.
            // Set for changes prepared in this session; other fingerprint callers (library changes, reconciliation replays) always read in full.
            internal bool ReuseProjectContent;
            internal int ProjectContentReads, ProjectContentReuses;
            // Why each full read did not reuse the kept read (FingerprintContentCache.MissReason, or reuseOff/otherTargetsWithInconsistentBlocks/safetyCoverageChanged).
            internal readonly List<string> ProjectContentMisses = new List<string>();
            // The project content of the last fingerprint while the change was prepared (the stale-revision check's), until the
            // after-fingerprint takes unchanged bystanders' native results from it (IncrementalFingerprintRules); then dropped.
            internal ProjectContent AdmittedProjectContent;
            internal JObject IncrementalFingerprint;
            // An HMI change on a reused session archive: the content hash a retrieval must show (SessionArchiveRules.HmiRecoveryReference).
            internal string HmiRecoveryContentHash;
            // hmi_classic_screen_edit with reuse on: the objects its pre-import and "after" captures export (ClassicScreenCaptureScope).
            internal HashSet<string> HmiCaptureScope;
            internal long NativeFingerprintMilliseconds;
            // A batch: the save state and the count of non-change worker operations when its items were checked at preparation.
            // Blocks.Import was called and did not return (VerifyRefusedBlockImport).
            internal bool BlockImportDispatched, BlockImportReturned;
            internal FingerprintSaveState BatchItemsCheckedState;
            internal long BatchItemsCheckedDrops;
            internal string[] TagBatchTablePaths;
            internal List<TagBatchTarget> TagBatchTargets;
            // payload.items on the kinds of ChangeBatchRules: one prepared member change per item.
            internal List<EngineeringChange> BatchMembers;
            // A batch item prepared again at apply, only for its checks: it writes no backup export.
            internal bool PreflightOnly;
            // A batch member's index in payload.items; null for a change that is not a batch member.
            internal int? BatchIndex;
            // source_upsert with payload.patch: the ordinary source_upsert payload the patch resolved to (source, language,
            // expectedBlockNames). The preview keeps the patch; the apply-time batch preflight reuses this.
            internal JObject EffectivePayload;
            // block_number_set: the block kind and number the change takes, which no other item of a batch may take.
            internal string BlockNumberKey;
            // A batch change: the item progress of the phase running now or finished last (ChangeBatchRules.ItemProgress).
            internal JObject BatchProgress;
            // hmi_classic_screen_edit only (ClassicScreenReuseRules): the save state right before the checkpoint save, and the
            // HMI session generation the change was applied in. In memory only; never part of the preview or the journal.
            internal FingerprintSaveState SaveStateBeforeCheckpoint;
            // hmi_classic_import/screen edit: the saved state the "before" capture was taken in (null when unsaved or changed during it), and the HMI session.
            internal FingerprintSaveState HmiPreparedSaveState;
            internal string HmiPreparedSessionGeneration;
            internal string AppliedHmiSessionGeneration;
        }
    }
}
